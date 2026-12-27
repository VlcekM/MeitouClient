using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Shadows;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// The traced sun on Metal (docs/render-shadows.md "Traced sun", docs/render-gi.md "Metal"): Vulkan's kernels (<see cref="TracedSunShaders.Quarter"/>,
/// <see cref="TracedSunShaders.Fill"/>, <see cref="PenumbraFilter"/>'s planes and filter, <see cref="TracedSunVolume"/>'s sun map) over the Metal
/// traced scene. The kernels map pixels to NDC with Vulkan's bottom-up rows, so the caller's inverse takes NDC with y turned round. Render thread only.
/// </summary>
sealed unsafe class MetalTracedSun(MetalContext ctx) : IDisposable
{
    #region State

    /// <summary>
    /// The longest solid ray (<see cref="TracedSunPass"/>'s), matching KenshiNative's 20,000-unit sun ray.
    /// </summary>
    const float RayLength = 20000;

    /// <summary>
    /// The rays' mask, the scratch (the first quarter of the rays, then the filter's), its result and the depth's planes, at the render size.
    /// </summary>
    GpuTexture? _mask, _scratch, _filtered, _planes;

    /// <summary>
    /// The mask classify/trace, planes, filter and sun-map kernels (made on first use).
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) _resetPass, _argumentsPass, _quarterPass,
        _fillClassifyPass, _fillPass, _fillGrassPass, _planesPass, _filterPass, _volumePass;

    /// <summary>
    /// Whether the kernels were made.
    /// </summary>
    bool _made;

    /// <summary>
    /// The filter's empty list of cells (it filters the whole picture), and the compacted worklist control buffer (32 bytes).
    /// </summary>
    MTLBuffer _noLists, _control;

    /// <summary>
    /// Compacted pixel/block worklist for <see cref="TracedSunShaders"/>; resized when render pixel count grows.
    /// </summary>
    MTLBuffer _work;

    /// <summary>
    /// Pixel capacity currently allocated in <see cref="_work"/>.
    /// </summary>
    int _workCapacity;

    /// <summary>
    /// The nearest clamped sampler every input is read with.
    /// </summary>
    readonly GpuSampler _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));

    /// <summary>
    /// The filtered mask of the last <see cref="Run"/> (red: what of the sun reaches the pixel).
    /// </summary>
    public GpuTexture? Filtered => _filtered;

    /// <summary>
    /// The rays' raw mask of the last <see cref="Run"/>.
    /// </summary>
    public GpuTexture? Mask => _mask;

    /// <summary>
    /// The mask kernels' constants (<see cref="TracedSunShaders"/>' <c>Params</c>).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MaskParams
    {
        /// <summary>
        /// NDC, jittered as the frame was, to the position relative to the eye.
        /// </summary>
        public Matrix4x4 Inverse;

        /// <summary>
        /// The eye relative to the traced origin (w the sun's tangent), towards the sun (w the ray's length), the size (w a pixel's width per unit of
        /// depth), the grass's ray constants, the foliage's generated levels, the fine and the middle terrain grids' squares, the grass's height map and its lift
        /// (zero: Metal has no map, so every ray near grass asks the grass).
        /// </summary>
        public Vector4 Eye, Sun, Size, Grass, Lod, Fine, Mid, GrassMap, GrassLift;
    }

    /// <summary>
    /// The penumbra kernels' constants (<see cref="PenumbraFilter"/>'s <c>Params</c>).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct FilterParams
    {
        /// <summary>
        /// NDC to the position relative to the eye.
        /// </summary>
        public Matrix4x4 Inverse;

        /// <summary>
        /// The size (z a pixel's width per unit of depth, w the pass), the options, the area filtered.
        /// </summary>
        public Vector4 Size, Options, Area;

        /// <summary>
        /// The cells worked on (unused over the whole picture).
        /// </summary>
        public fixed uint Cells[64];
    }

    #endregion

    #region Rays

    /// <summary>
    /// The rays towards the sun into the mask (a quarter of the pixels, then those it leaves open), then the penumbra filter into <see cref="Filtered"/>. <paramref name="inverse"/>: NDC (y up from
    /// row 0, as the kernels compute it) to the position relative to the eye; <paramref name="pixelSlope"/>: a pixel's width per unit of depth.
    /// </summary>
    public void Run(MetalGiScene scene, GpuTexture depth, GpuTexture surface, GpuTexture term, in Matrix4x4 inverse, Vector3 eye, Vector3 toSun,
        float pixelSlope)
    {
        if (scene.Top is null) return;

        int width = term.Desc.Width, height = term.Desc.Height;
        Make();
        EnsureTargets(width, height);
        var cmd = (MetalCommandList)ctx.BeginNative("traced sun");
        Trace(cmd, scene, depth, surface, term, inverse, eye, toSun, pixelSlope, width, height);
        Penumbra(cmd, depth, surface, _mask!, _scratch!, _filtered!, inverse, pixelSlope, named: false);
        cmd.EndCompute();
        ctx.EndNative(cmd);
    }

    /// <summary>
    /// The penumbra filter (<see cref="PenumbraFilter"/>) from <paramref name="raw"/> through <paramref name="scratch"/> into
    /// <paramref name="filtered"/>, the depth's planes made first; <paramref name="named"/>: the blue channel names what the others hold (the lamps').
    /// </summary>
    internal void Penumbra(MetalCommandList cmd, GpuTexture depth, GpuTexture surface, GpuTexture raw, GpuTexture scratch, GpuTexture filtered,
        in Matrix4x4 inverse, float pixelSlope, bool named)
    {
        int width = raw.Desc.Width, height = raw.Desc.Height;
        Make();
        EnsurePlanes(width, height);
        Planes(cmd, depth, inverse, pixelSlope, width, height);
        Filter(cmd, depth, surface, raw, scratch, inverse, pixelSlope, 0, named, width, height);
        Filter(cmd, depth, surface, scratch, filtered, inverse, pixelSlope, 1, named, width, height);
    }

    /// <summary>
    /// The compacted mask passes: classify and trace a quarter of the pixels into the scratch, then classify and trace the remaining pixels
    /// (and grass-only pixels) into the mask.
    /// </summary>
    void Trace(MetalCommandList cmd, MetalGiScene scene, GpuTexture depth, GpuTexture surface, GpuTexture term, in Matrix4x4 inverse, Vector3 eye,
        Vector3 toSun, float pixelSlope, int width, int height)
    {
        EnsureWork(width, height);
        var p = new MaskParams
        {
            Inverse = inverse,
            Eye = new Vector4(eye - scene.Origin, TracedSunPass.DiscTangent),
            Sun = new Vector4(Vector3.Normalize(toSun), RayLength),
            Size = new Vector4(width, height, 0, pixelSlope),
            Grass = scene.GrassRayParams,
            Lod = scene.FoliageLodParams,
            Fine = scene.FineTerrainSquare,
            Mid = scene.MidTerrainSquare,
        };
        var threads32 = new MTLSize { width = 32, height = 1, depth = 1 };

        ControlPass(cmd, _resetPass);
        QuarterPass(cmd, scene, depth, surface, term, p, _scratch!);
        cmd.Dispatch((uint)((width + 15) / 16), (uint)((height + 7) / 8));

        FillClassifyPass(cmd, depth, surface, term, _scratch!, p, _mask!);
        cmd.Dispatch((uint)((width + 7) / 8), (uint)((height + 7) / 8));
        ControlPass(cmd, _argumentsPass);
        TracePass(cmd, _fillPass, scene, depth, surface, p, _mask!, 4, threads32);
        TracePass(cmd, _fillGrassPass, scene, depth, surface, p, _mask!, 20, threads32);
    }

    /// <summary>
    /// Dispatches a 1-thread control kernel (<see cref="_resetPass"/> or <see cref="_argumentsPass"/>) over <see cref="_control"/>.
    /// </summary>
    void ControlPass(MetalCommandList cmd, (MetalProgram Program, GpuComputePipeline Pipeline) pass)
    {
        cmd.BindPipeline(pass.Pipeline);
        cmd.ComputeEncoder().SetBuffer(_control, 0, 9);
        cmd.Dispatch(1);
    }

    /// <summary>
    /// Binds the direct 8 x 4 <see cref="_quarterPass"/> into <paramref name="output"/>.
    /// </summary>
    void QuarterPass(MetalCommandList cmd, MetalGiScene scene, GpuTexture depth, GpuTexture surface, GpuTexture term, in MaskParams p,
        GpuTexture output)
    {
        cmd.BindPipeline(_quarterPass.Pipeline);
        var e = cmd.ComputeEncoder();
        var program = _quarterPass.Program;
        BindSampled(e, program, 0, depth);
        BindSampled(e, program, 1, surface);
        BindSampled(e, program, 2, term);
        e.SetTexture(ctx.TextureAt(output), 3);
        e.SetAccelerationStructure(scene.Top!.Value, 4);
        e.SetBuffer(scene.Records, 0, 5);
        SetConstants(e, p, 6);
        e.SetBuffer(scene.Records, 0, 7);
        cmd.BindBindlessTable(new GpuProgram(program.Info.Index, program.Info), Frame.NativeShaders.BindlessSet, GpuBindPoint.Compute);
        cmd.UseResources(scene.Resident, scene.Resident.Length);
    }

    /// <summary>
    /// Binds <see cref="_fillClassifyPass"/> into <paramref name="output"/>.
    /// </summary>
    void FillClassifyPass(MetalCommandList cmd, GpuTexture depth, GpuTexture surface, GpuTexture term, GpuTexture quarter, in MaskParams p,
        GpuTexture output)
    {
        cmd.BindPipeline(_fillClassifyPass.Pipeline);
        var e = cmd.ComputeEncoder();
        var program = _fillClassifyPass.Program;
        BindSampled(e, program, 0, depth);
        BindSampled(e, program, 1, surface);
        BindSampled(e, program, 2, term);
        e.SetTexture(ctx.TextureAt(output), 3);
        SetConstants(e, p, 6);
        BindSampled(e, program, 8, quarter);
        e.SetBuffer(_control, 0, 9);
        e.SetBuffer(_work, 0, 10);
    }

    /// <summary>
    /// Binds and indirectly dispatches a 32-wide compacted trace kernel (<see cref="_quarterPass"/>, <see cref="_fillPass"/> or
    /// <see cref="_fillGrassPass"/>).
    /// </summary>
    void TracePass(MetalCommandList cmd, (MetalProgram Program, GpuComputePipeline Pipeline) pass, MetalGiScene scene, GpuTexture depth,
        GpuTexture surface, in MaskParams p, GpuTexture output, ulong argsOffset, MTLSize threads)
    {
        cmd.BindPipeline(pass.Pipeline);
        var e = cmd.ComputeEncoder();
        var program = pass.Program;
        BindSampled(e, program, 0, depth);
        BindSampled(e, program, 1, surface);
        e.SetTexture(ctx.TextureAt(output), 3);
        e.SetAccelerationStructure(scene.Top!.Value, 4);
        e.SetBuffer(scene.Records, 0, 5);
        SetConstants(e, p, 6);
        e.SetBuffer(scene.Records, 0, 7);   // in the grass map's place, never read without a map
        e.SetBuffer(_control, 0, 9);
        e.SetBuffer(_work, 0, 10);
        cmd.BindBindlessTable(new GpuProgram(program.Info.Index, program.Info), Frame.NativeShaders.BindlessSet, GpuBindPoint.Compute);
        cmd.UseResources(scene.Resident, scene.Resident.Length);
        e.DispatchThreadgroups(_control, argsOffset, threads);
    }

    /// <summary>
    /// Every pixel's plane from the depth (the filter's taps keep to the pixel's own surface).
    /// </summary>
    void Planes(MetalCommandList cmd, GpuTexture depth, in Matrix4x4 inverse, float pixelSlope, int width, int height)
    {
        cmd.BindPipeline(_planesPass.Pipeline);
        var e = cmd.ComputeEncoder();
        BindSampled(e, _planesPass.Program, 0, depth);
        e.SetTexture(ctx.TextureAt(_planes!), 4);
        SetConstants(e, new FilterParams { Inverse = inverse, Size = new Vector4(width, height, pixelSlope, 0) }, 5);
        cmd.Dispatch((uint)((width + 7) / 8), (uint)((height + 7) / 8));
    }

    /// <summary>
    /// One filter pass from <paramref name="input"/> into <paramref name="output"/>: along rows (<paramref name="pass"/> 0) or columns (1).
    /// </summary>
    void Filter(MetalCommandList cmd, GpuTexture depth, GpuTexture surface, GpuTexture input, GpuTexture output, in Matrix4x4 inverse,
        float pixelSlope, int pass, bool named, int width, int height)
    {
        var p = new FilterParams
        {
            Inverse = inverse, Size = new Vector4(width, height, pixelSlope, pass), Options = new Vector4(named ? 1 : 0, 0, 0, 0),
            Area = new Vector4(0, 0, width, height),
        };
        cmd.BindPipeline(_filterPass.Pipeline);
        var e = cmd.ComputeEncoder();
        var program = _filterPass.Program;
        BindSampled(e, program, 0, depth);
        BindSampled(e, program, 1, surface);
        BindSampled(e, program, 2, input);
        BindSampled(e, program, 3, _planes!);
        e.SetTexture(ctx.TextureAt(output), 4);
        SetConstants(e, p, 5);
        e.SetBuffer(_noLists, 0, 6);
        cmd.Dispatch((uint)((width + 7) / 8), (uint)((height + 7) / 8));
    }

    #endregion

    #region Sun map

    /// <summary>
    /// This frame's movers, as the scene gives them and as the sun map's cache takes them.
    /// </summary>
    readonly List<(Vector3 Centre, float Radius)> _movers = [];

    /// <summary>
    /// The same, as world spheres.
    /// </summary>
    readonly List<Vector4> _moverSpheres = [];

    /// <summary>
    /// The shadow pass's sun map for what draws no traced pixel: rays from a plane towards the sun, one per texel of the nested squares, the distance
    /// to the first caster (<see cref="TracedSunVolume"/>).
    /// </summary>
    public void RunVolume(MetalGiScene scene, ShadowPass shadow)
    {
        if (scene.Top is null || shadow.TracedVolume is not { } volume) return;

        Make();
        _movers.Clear();
        _moverSpheres.Clear();
        scene.CollectMovers(_movers);
        foreach (var (centre, radius) in _movers) _moverSpheres.Add(new Vector4(centre, radius));
        var p = TracedSunVolume.Params.For(shadow, scene.Origin, scene.GroundHash, scene.SunChanges, CollectionsMarshal.AsSpan(_moverSpheres));

        var cmd = (MetalCommandList)ctx.BeginNative("traced sun volume");
        cmd.BindPipeline(_volumePass.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetAccelerationStructure(scene.Top!.Value, 0);
        e.SetBuffer(scene.Records, 0, 1);
        SetConstants(e, p, 2);
        e.SetTexture(ctx.TextureAt(volume), 3);
        e.SetTexture(ctx.TextureAt(shadow.SunMapCache!.Texture), 4);
        var program = _volumePass.Program;
        cmd.BindBindlessTable(new GpuProgram(program.Info.Index, program.Info), Frame.NativeShaders.BindlessSet, GpuBindPoint.Compute);
        cmd.UseResources(scene.Resident, scene.Resident.Length);
        const uint groups = (ShadowPass.SunMapTexels + 7) / 8;
        cmd.Dispatch(groups, groups, ShadowPass.SunMapLayers);
        cmd.EndCompute();
        ctx.EndNative(cmd);
    }

    #endregion

    #region Making

    /// <summary>
    /// The kernels and the empty list, on first use.
    /// </summary>
    void Make()
    {
        if (_made) return;

        _made = true;
        _resetPass = Compute(TracedSunShaders.Reset, "metal traced sun reset");
        _argumentsPass = Compute(TracedSunShaders.Arguments, "metal traced sun arguments");
        _quarterPass = Compute(TracedSunShaders.Quarter, "metal traced sun quarter");
        _fillClassifyPass = Compute(TracedSunShaders.FillClassify, "metal traced sun fill classify");
        _fillPass = Compute(TracedSunShaders.Fill, "metal traced sun fill");
        _fillGrassPass = Compute(TracedSunShaders.FillGrass, "metal traced sun fill grass");
        _planesPass = Compute(PenumbraFilter.PlanesSource, "metal penumbra planes");
        _filterPass = Compute(PenumbraFilter.Source, "metal penumbra filter");
        _volumePass = Compute(TracedSunVolume.Source, "metal traced sun volume");
        _noLists = ctx.Device.NewBuffer(16, MTLResourceOptions.ResourceStorageModePrivate);
        _control = ctx.Device.NewBuffer(32, MTLResourceOptions.ResourceStorageModePrivate);
    }

    /// <summary>
    /// Ensures <see cref="_work"/> holds at least <paramref name="width"/> x <paramref name="height"/> packed coordinates.
    /// </summary>
    void EnsureWork(int width, int height)
    {
        int pixels = Math.Max(width * height, 1);
        if (_workCapacity >= pixels) return;

        if (_workCapacity > 0)
        {
            var old = _work;
            ctx.DeferDelete(() => old.Dispose());
        }
        _work = ctx.Device.NewBuffer((ulong)pixels * sizeof(uint), MTLResourceOptions.ResourceStorageModePrivate);
        _workCapacity = pixels;
    }

    /// <summary>
    /// A discrete-set compute program and its pipeline.
    /// </summary>
    (MetalProgram, GpuComputePipeline) Compute(string glsl, string name)
    {
        var shaders = (MetalShaders)ctx.Shaders;
        var program = shaders.ComputeDiscrete(glsl, name);
        return (shaders.Backend(program), ctx.Pipelines.Get(new ComputePipelineDesc(program, name)));
    }

    /// <summary>
    /// The mask, scratch, filtered and planes targets at <paramref name="width"/> x <paramref name="height"/> (made again when it changes).
    /// </summary>
    void EnsureTargets(int width, int height)
    {
        if (_mask is { } made && made.Desc.Width == width && made.Desc.Height == height) return;

        Release();
        _mask = Target(width, height, "metal traced sun mask");
        _scratch = Target(width, height, "metal traced sun penumbra");
        _filtered = Target(width, height, "metal traced sun filtered");
    }

    /// <summary>
    /// The depth's planes at <paramref name="width"/> x <paramref name="height"/> (made again when it changes).
    /// </summary>
    void EnsurePlanes(int width, int height)
    {
        if (_planes is { } made && made.Desc.Width == width && made.Desc.Height == height) return;

        if (_planes is { } old) ctx.DeferDelete(() => ctx.ReleaseTexture(old));
        _planes = Target(width, height, "metal penumbra planes");
    }

    /// <summary>
    /// A half-float storage target.
    /// </summary>
    GpuTexture Target(int w, int h, string name) =>
        ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, w, h, Use: TextureUse.Storage | TextureUse.Sampled, Name: name));

    /// <summary>
    /// <paramref name="value"/> at buffer index <paramref name="binding"/> (copied into the encoder).
    /// </summary>
    static void SetConstants<T>(MTLComputeCommandEncoder e, in T value, ulong binding) where T : unmanaged
    {
        fixed (T* p = &value) e.SetBytes((nint)p, (ulong)sizeof(T), binding);
    }

    /// <summary>
    /// <paramref name="texture"/> through the nearest sampler at <paramref name="binding"/>.
    /// </summary>
    void BindSampled(MTLComputeCommandEncoder e, MetalProgram program, int binding, GpuTexture texture)
    {
        program.BindSampled(e, binding, ctx.Sampled(new SampledTexture(_nearest, texture.View())));
    }

    /// <summary>
    /// Releases the targets (after the frames in flight).
    /// </summary>
    void Release()
    {
        foreach (var t in (ReadOnlySpan<GpuTexture?>)[_mask, _scratch, _filtered])
            if (t is { } texture) ctx.DeferDelete(() => ctx.ReleaseTexture(texture));
        _mask = _scratch = _filtered = null;
    }

    /// <summary>
    /// Releases the targets and the list.
    /// </summary>
    public void Dispose()
    {
        Release();
        if (_planes is { } planes) ctx.ReleaseTexture(planes);
        if (_workCapacity > 0) _work.Dispose();
        if (_made)
        {
            _noLists.Dispose();
            _control.Dispose();
        }
    }

    #endregion
}
