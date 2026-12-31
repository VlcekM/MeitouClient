using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using SharpMetal.Foundation;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// The hybrid GI's radiance cache on Metal (docs/render-gi.md "Hybrid GI", "Metal"): <see cref="GiCache"/>'s passes with the same shaders
/// (<see cref="GiCacheShaders"/>) over the Metal traced scene, the trace shading its hits with the probe update's inputs. Runs after the scene, before
/// the resolve. Metal's targets keep row 0 at the top, so the passes' position reconstruction turns its y round. Render thread only.
/// </summary>
sealed unsafe class MetalGiCache(MetalContext ctx, MetalProbeGi probes, int capacity) : IDisposable
{
    /// <summary>
    /// The number of slots reserved for this cache.
    /// </summary>
    internal int SlotCount => capacity;

    #region State

    /// <summary>
    /// The reconstruction's line that maps a pixel to NDC (rows bottom-up, as Vulkan's targets).
    /// </summary>
    const string NdcLine = "vec2 ndc = (vec2(px) + 0.5) / vSize.zw * 2.0 - 1.0;";

    /// <summary>
    /// The trace programs by relocated probes, cloud shadows, and traced sun map, made on first use.
    /// </summary>
    readonly Dictionary<(bool Relocate, bool Clouds, bool SunMap), (MetalProgram Program, GpuComputePipeline Pipeline)> _traces = [];

    /// <summary>
    /// The evict, touch, arguments, smooth and gather passes (made with the buffers on first use).
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) _evict, _touch, _arguments, _smooth, _gather;

    /// <summary>
    /// The table's keys and touch stamps, the cells' frame sums, the cells, their ring of subsets, the control words (this frame's cells, the
    /// trace's dispatch, the cells held, this frame's touched count and smooth dispatch), this frame's traced list and this frame's touched list.
    /// </summary>
    MTLBuffer _keys, _stamps, _sums, _cells, _ring, _control, _active, _touched;

    /// <summary>
    /// Whether the passes and buffers were made.
    /// </summary>
    bool _made;

    /// <summary>
    /// The gathered image (rgb the light, a how much to take) and packed per-texel flat-surface cache (<c>R32Ui</c>), both at the low target's size.
    /// </summary>
    GpuTexture? _output, _texelCache;

    /// <summary>
    /// The nearest clamped sampler the surface target and the depth are read with.
    /// </summary>
    readonly GpuSampler _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));

    /// <summary>
    /// The frames between the cells' traces, a cell's whole ring in about half a second.
    /// </summary>
    readonly GiCachePace _pace = new(0.5);

    /// <summary>
    /// The trace's Params block: the probe trace's constants, the rays' reach and clamp, then the view (<see cref="GiCache"/>'s).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct TraceConstants
    {
        /// <summary>
        /// The probe update's constants.
        /// </summary>
        public GiProbes.Constants Probes;

        /// <summary>
        /// x the rays' reach, y the clamp.
        /// </summary>
        public Vector4 Reach;

        /// <summary>
        /// The view.
        /// </summary>
        public GiCacheView View;

        /// <summary>
        /// The traced sun map's eye origin (w: layer count) and per-layer texel sizes.
        /// </summary>
        public Vector4 SunMapOrigin, SunMapTexels;

        /// <summary>
        /// The traced sun map's 3 world-to-layer tile matrices.
        /// </summary>
        public Matrix4x4 SunMapTile0, SunMapTile1, SunMapTile2;
    }

    #endregion

    #region Run

    /// <summary>
    /// The passes over <paramref name="depth"/> and <paramref name="surface"/>; the gathered image, or null without a probe update this frame.
    /// </summary>
    public GpuTexture? Run(GpuTexture depth, GpuTexture surface, in GiCache.View v, bool relocate, bool clouds,
        Shadows.ShadowPass.SunMapLookup? sunMap = null)
    {
        if (probes.Scene.Top is null || !probes.UpdatedThisFrame) return null;

        MakePasses();
        EnsureOutput(v.Width, v.Height);
        var trace = Trace(relocate, clouds, sunMap is not null);
        _pace.Next(probes.LightingFast);
        var view = GiCacheView.For(v, _pace, [], probes.LightingFast, probes.ResetCache);   // the Metal scene holds no moving objects
        var viewBuffer = Upload(view);
        var traceBuffer = Upload(new TraceConstants
        {
            Probes = probes.LastConstants,
            Reach = new Vector4(GiCache.Reach, GiCache.SampleClamp, probes.Scene.FoliageLodParams.Z, GiCache.ReachCells),
            View = view,
            SunMapOrigin = sunMap?.Origin ?? default,
            SunMapTexels = sunMap?.Texels ?? default,
            SunMapTile0 = sunMap?.Tile0 ?? default,
            SunMapTile1 = sunMap?.Tile1 ?? default,
            SunMapTile2 = sunMap?.Tile2 ?? default,
        });

        var cmd = (MetalCommandList)ctx.BeginNative("gi cache");
        Evict(cmd, viewBuffer);
        Touch(cmd, viewBuffer, depth, surface, v);
        Arguments(cmd);
        cmd.EndCompute();
        TraceCells(cmd, trace, traceBuffer, sunMap);
        cmd.EndCompute();
        Smooth(cmd, viewBuffer);
        cmd.EndCompute();
        Gather(cmd, viewBuffer, depth, surface, v);
        cmd.EndCompute();
        ctx.EndNative(cmd);
        return _output;
    }

    /// <summary>
    /// <paramref name="value"/> in the frame's constants ring: its buffer and offset.
    /// </summary>
    (MTLBuffer Buffer, ulong Offset) Upload<T>(in T value) where T : unmanaged
    {
        var slice = ctx.Frame.AllocateConstants((ulong)sizeof(T), 256);
        *(T*)slice.Pointer = value;
        return (ctx.BufferAt(slice.Handle), slice.Offset);
    }

    #endregion

    #region Passes

    /// <summary>
    /// The evict pass, a thread per slot.
    /// </summary>
    void Evict(MetalCommandList cmd, (MTLBuffer Buffer, ulong Offset) view)
    {
        cmd.BindPipeline(_evict.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(_keys, 0, 0);
        e.SetBuffer(_stamps, 0, 1);
        e.SetBuffer(_control, 0, 2);
        e.SetBuffer(_cells, 0, 3);
        e.SetBuffer(view.Buffer, view.Offset, 8);
        cmd.Dispatch((uint)(capacity / 64));
    }

    /// <summary>
    /// The touch pass, a thread per low texel.
    /// </summary>
    void Touch(MetalCommandList cmd, (MTLBuffer Buffer, ulong Offset) view, GpuTexture depth, GpuTexture surface, in GiCache.View v)
    {
        cmd.BindPipeline(_touch.Pipeline);
        var e = cmd.ComputeEncoder();
        BindSurface(e, _touch.Program, depth, surface);
        e.SetBuffer(_keys, 0, 2);
        e.SetBuffer(_stamps, 0, 3);
        e.SetBuffer(_sums, 0, 4);
        e.SetBuffer(_cells, 0, 5);
        e.SetBuffer(_control, 0, 6);
        e.SetBuffer(_active, 0, 7);
        e.SetBuffer(view.Buffer, view.Offset, 8);
        e.SetBuffer(_touched, 0, 9);
        e.SetTexture(ctx.TextureAt(_texelCache!), 10);
        cmd.Dispatch((uint)((v.Width + 7) / 8), (uint)((v.Height + 7) / 8));
    }

    /// <summary>
    /// The trace's indirect dispatch from this frame's count of cells.
    /// </summary>
    void Arguments(MetalCommandList cmd)
    {
        cmd.BindPipeline(_arguments.Pipeline);
        cmd.ComputeEncoder().SetBuffer(_control, 0, 0);
        cmd.Dispatch(1);
    }

    /// <summary>
    /// The trace of this frame's listed cells, a threadgroup a cell through the indirect arguments, its hits shaded as the probe trace's.
    /// </summary>
    void TraceCells(MetalCommandList cmd, (MetalProgram Program, GpuComputePipeline Pipeline) trace, (MTLBuffer Buffer, ulong Offset) constants,
        Shadows.ShadowPass.SunMapLookup? sunMap)
    {
        var scene = probes.Scene;
        cmd.BindPipeline(trace.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetAccelerationStructure(scene.Top!.Value, 0);
        e.SetBuffer(scene.Records, 0, 1);
        e.SetBuffer(_cells, 0, 2);
        e.SetBuffer(constants.Buffer, constants.Offset, 3);
        e.SetBuffer(_sums, 0, 13);
        e.SetBuffer(_active, 0, 14);
        e.SetBuffer(_ring, 0, 17);
        probes.BindHitInputs(e, trace.Program);
        if (sunMap is { } sm) trace.Program.BindSampled(e, 19, ctx.Sampled(new SampledTexture(_nearest, sm.Texture.View())));
        cmd.BindBindlessTable(new GpuProgram(trace.Program.Info.Index, trace.Program.Info), Frame.NativeShaders.BindlessSet, GpuBindPoint.Compute);
        cmd.UseResources(scene.Resident, scene.Resident.Length);

        var threads = new MTLSize { width = GiCache.RaysPerCell, height = 1, depth = 1 };
        e.DispatchThreadgroups(_control, 4, threads);
    }

    /// <summary>
    /// The world-space coplanar cell filter, dispatched indirectly over only the cells touched this frame.
    /// </summary>
    void Smooth(MetalCommandList cmd, (MTLBuffer Buffer, ulong Offset) view)
    {
        cmd.BindPipeline(_smooth.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(_keys, 0, 0);
        e.SetBuffer(_control, 0, 1);
        e.SetBuffer(_cells, 0, 2);
        e.SetBuffer(_touched, 0, 4);
        e.SetBuffer(view.Buffer, view.Offset, 8);
        var threads = new MTLSize { width = 64, height = 1, depth = 1 };
        e.DispatchThreadgroups(_control, 24, threads);
    }

    /// <summary>
    /// The gather pass into <see cref="_output"/>, a thread per low texel.
    /// </summary>
    void Gather(MetalCommandList cmd, (MTLBuffer Buffer, ulong Offset) view, GpuTexture depth, GpuTexture surface, in GiCache.View v)
    {
        cmd.BindPipeline(_gather.Pipeline);
        var e = cmd.ComputeEncoder();
        BindSurface(e, _gather.Program, depth, surface);
        e.SetBuffer(_keys, 0, 2);
        e.SetBuffer(_cells, 0, 5);
        e.SetTexture(ctx.TextureAt(_output!), 6);
        e.SetBuffer(view.Buffer, view.Offset, 8);
        e.SetTexture(ctx.TextureAt(_texelCache!), 10);
        cmd.Dispatch((uint)((v.Width + 7) / 8), (uint)((v.Height + 7) / 8));
    }

    /// <summary>
    /// The surface target and the scene depth at bindings 0 and 1.
    /// </summary>
    void BindSurface(MTLComputeCommandEncoder e, MetalProgram program, GpuTexture depth, GpuTexture surface)
    {
        foreach (var (binding, texture) in (ReadOnlySpan<(int, GpuTexture)>)[(0, surface), (1, depth)])
            program.BindSampled(e, binding, ctx.Sampled(new SampledTexture(_nearest, texture.View())));
    }

    #endregion

    #region Making

    /// <summary>
    /// The trace for the frame's options, made on first use.
    /// </summary>
    (MetalProgram, GpuComputePipeline) Trace(bool relocate, bool clouds, bool sunMap)
    {
        if (_traces.TryGetValue((relocate, clouds, sunMap), out var made)) return made;

        return _traces[(relocate, clouds, sunMap)] = Pass(GiCacheShaders.Trace(relocate, clouds, subgroup32: false, sunMap), "metal gi cache trace");
    }

    /// <summary>
    /// The passes and the table's buffers, the table empty (no keys, no sums, never touched: the frames count from 1).
    /// </summary>
    void MakePasses()
    {
        if (_made) return;

        _made = true;
        _evict = Pass(GiCacheShaders.Evict, "metal gi cache evict");
        _touch = Pass(GiCacheShaders.Touch, "metal gi cache touch");
        _arguments = Pass(GiCacheShaders.Arguments, "metal gi cache arguments");
        _smooth = Pass(GiCacheShaders.Smooth, "metal gi cache smooth");
        _gather = Pass(GiCacheShaders.Gather, "metal gi cache gather");
        _keys = Buffer((ulong)capacity * 4, "metal gi cache keys");
        _stamps = Buffer((ulong)capacity * 4, "metal gi cache stamps");
        _sums = Buffer((ulong)capacity * 32, "metal gi cache sums");
        _cells = Buffer((ulong)capacity * 64, "metal gi cache cells");
        _ring = Buffer((ulong)capacity * GiCache.Ring * 4, "metal gi cache ring");
        _active = Buffer((ulong)capacity * 4, "metal gi cache list");
        _touched = Buffer((ulong)capacity * 4, "metal gi cache touched");
        _control = Buffer(48, "metal gi cache control");
    }

    /// <summary>
    /// Turns <paramref name="glsl"/>'s NDC reconstruction y round for top-down targets when present and substitutes <paramref name="capacity"/>.
    /// </summary>
    internal static string PrepareSource(string glsl, int capacity)
    {
        if (glsl.Contains(NdcLine, StringComparison.Ordinal))
            glsl = glsl.Replace(NdcLine, NdcLine + "\n    ndc.y = -ndc.y;", StringComparison.Ordinal);

        return GiCacheShaders.ForCapacity(glsl, capacity);
    }

    /// <summary>
    /// A discrete-set compute program (its reconstruction's y turned round) and its pipeline.
    /// </summary>
    (MetalProgram, GpuComputePipeline) Pass(string glsl, string name)
    {
        var shaders = (MetalShaders)ctx.Shaders;
        var program = shaders.ComputeDiscrete(PrepareSource(glsl, capacity), name);
        return (shaders.Backend(program), ctx.Pipelines.Get(new ComputePipelineDesc(program, name)));
    }

    /// <summary>
    /// A zeroed shared buffer of <paramref name="size"/> bytes.
    /// </summary>
    MTLBuffer Buffer(ulong size, string label)
    {
        var buffer = ctx.Device.NewBuffer(size, MTLResourceOptions.ResourceStorageModeShared);
        buffer.Label = (NSString)label;
        new Span<byte>((void*)buffer.Contents, checked((int)size)).Clear();
        return buffer;
    }

    /// <summary>
    /// <see cref="_output"/> made again when its size is not <paramref name="width"/> x <paramref name="height"/>.
    /// </summary>
    void EnsureOutput(int width, int height)
    {
        if (_output is { } made && made.Desc.Width == width && made.Desc.Height == height) return;

        if (_output is { } old) ctx.DeferDelete(() => ctx.ReleaseTexture(old));
        if (_texelCache is { } oldCache) ctx.DeferDelete(() => ctx.ReleaseTexture(oldCache));
        _output = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, width, height, Use: TextureUse.Storage | TextureUse.Sampled,
            Name: "metal gi cache"));
        _texelCache = ctx.CreateTexture(new TextureDesc(InternalFormat.R32Ui, width, height, Use: TextureUse.Storage | TextureUse.Sampled,
            Name: "metal gi cache texels"));
    }

    /// <summary>
    /// Frees the output and the buffers.
    /// </summary>
    public void Dispose()
    {
        if (_output is { } output) ctx.ReleaseTexture(output);
        if (_texelCache is { } texelCache) ctx.ReleaseTexture(texelCache);
        if (!_made) return;

        foreach (var b in (ReadOnlySpan<MTLBuffer>)[_keys, _stamps, _sums, _cells, _ring, _control, _active, _touched]) b.Dispose();
        foreach (var p in _traces.Values) ReleaseProgram(p.Pipeline);
        foreach (var p in new[] { _evict, _touch, _arguments, _smooth, _gather }) ReleaseProgram(p.Pipeline);
    }

    /// <summary>
    /// Drops the compiled program and its cached pipeline.
    /// </summary>
    void ReleaseProgram(GpuComputePipeline pipeline)
    {
        var program = pipeline.Desc.Program;
        ctx.Pipelines.Forget(program);
        ctx.Shaders.Dispose(program);
    }

    #endregion
}
