using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Silk.NET.Vulkan;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Profiling;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The hybrid GI's radiance cache (the <c>gihybrid</c> switch's <c>cache</c> part, docs/render-gi.md "Hybrid GI"): world-space cells made by the GI
/// resolve's low texels, traced from their own surface points as the probe trace shades its hits (<see cref="GiCacheShaders.Trace"/>), and gathered
/// back per texel; the resolve takes the result in place of the probes' light (<see cref="GiResolveShaders.ResolveFor"/>). Runs after the scene,
/// before the resolve. Render thread only.
/// </summary>
sealed unsafe class GiCache(GpuContext ctx, GiScene scene, GiProbes probes, int capacity) : IDisposable
{
    #region Constants

    /// <summary>
    /// The table's slots (a power of two); a key takes one of 8 consecutive ones.
    /// </summary>
    public const int Capacity = 1 << 18;

    /// <summary>
    /// The number of slots allocated to this cache.
    /// </summary>
    public int SlotCount => capacity;

    /// <summary>
    /// Chooses the table size for a device's budget and the current memory pressure.
    /// </summary>
    internal static int CapacityFor(ulong budget, bool pressure) => pressure || budget is > 0 and <= (8ul << 30) ? Capacity / 2 : Capacity;

    /// <summary>
    /// The direction subsets a cell keeps, one traced a frame: a still scene's cells hold <see cref="Ring"/> × <see cref="RaysPerCell"/> rays; a
    /// change of light is followed in as many frames.
    /// </summary>
    public const int Ring = 16;

    /// <summary>
    /// The rays a listed cell traces a frame (the trace's workgroup).
    /// </summary>
    public const int RaysPerCell = 32;

    /// <summary>
    /// The subsets a new cell traces in its first frame; from as many on the resolve takes it fully (at 2, cells taken fully on 64 rays showed as
    /// blotches that changed from frame to frame).
    /// </summary>
    public const int FirstSubsets = 4;

    /// <summary>
    /// A subset traced again whose light moved by at most this share of the cell's counts towards the cell being settled
    /// (<see cref="GiCacheShaders"/>' <c>cellDue</c>).
    /// </summary>
    public const float SteadyShare = 0.02f;

    /// <summary>
    /// The finest cell's size (2 units: keeps close-up cells within the 4-pass à-trous denoiser radius and improves curved/corner fidelity without
    /// increasing cell count past 230 units from the eye).
    /// </summary>
    public const float FinestCell = 2;

    /// <summary>
    /// Cells across the picture's height at most (the cell size grows with the eye distance to keep about this many), in powers of two from
    /// <see cref="FinestCell"/> (64 with FinestCell=2 keeps 2-unit cells close-up and in interiors while matching 4-unit cells at gameplay distance).
    /// </summary>
    public const float CellsPerHeight = 64;

    /// <summary>
    /// Where in a level's distances the next coarser one starts to blend in (its fraction of the level).
    /// </summary>
    public const float LevelBlend = 0.6f;

    /// <summary>
    /// How far past the diagonal between two axes the second one still blends in (difference of the normal's two largest components).
    /// </summary>
    public const float AxisBlend = 0.2f;

    /// <summary>
    /// The share of their trilinear weight the found cells must keep through the plane and facing weights for the texel to take the cache fully
    /// (less: the probes mix in).
    /// </summary>
    public const float MatchFloor = 0.25f;

    /// <summary>
    /// The rays' least length, about a near probe cell: the probes are the radiance past it.
    /// </summary>
    public const float Reach = 150;

    /// <summary>
    /// The rays' length in cells where that is more than <see cref="Reach"/>: it grows with the eye distance as the cells do, so distant ground takes the
    /// shade of the hills and ruins round it, which stand between the far probes. Three times as many changed the picture no further.
    /// </summary>
    public const float ReachCells = 16;

    /// <summary>
    /// Beyond this eye distance no cells: about where the traced ground may end (<see cref="GiScene"/>'s coarse terrain); the resolve fades back to the probes over
    /// its last quarter.
    /// </summary>
    public const float Range = 14000;

    /// <summary>
    /// The most light one ray may bring, per channel (KenshiNative's firefly clamp).
    /// </summary>
    public const float SampleClamp = 16;

    /// <summary>
    /// The frames a cell no texel touches is kept for while the table is at most half full.
    /// </summary>
    public const int EvictAge = 600;

    /// <summary>
    /// The frame's camera and sizes (the resolve's reconstruction). <paramref name="TanY"/>: the whole view's, whatever window is drawn (the cells'
    /// sizes). <paramref name="JitterPixels"/>: the scene projection's sub-pixel jitter offset in render pixels, removed before reconstructing world
    /// positions from the jittered depth buffer so corner surfaces do not cross world cell boundaries across Halton jitter phases.
    /// </summary>
    public readonly record struct View(Vector3 Eye, Vector3 Right, Vector3 Up, Vector3 Back, Vector2 Tan, Vector2 Planes, int Width, int Height,
        int Divisor, int FullWidth, int FullHeight, float TanY, Vector2 JitterPixels = default);

    /// <summary>
    /// The trace's Params block: the probe trace's constants, the rays' reach and clamp, then the view.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct TraceConstants
    {
        /// <summary>
        /// The probe trace's constants of this frame (<see cref="GiProbes.HitInputs"/>).
        /// </summary>
        public GiProbes.Constants Probes;

        /// <summary>
        /// x <see cref="Reach"/>, y <see cref="SampleClamp"/>, z the smoothed rocks' deviation (<see cref="GiScene.FoliageLodParams"/>), w
        /// <see cref="ReachCells"/>.
        /// </summary>
        public Vector4 Reach;

        /// <summary>
        /// The per-frame view.
        /// </summary>
        public GiCacheView View;

        /// <summary>
        /// The traced sun map's eye origin (w: layer count) and per-layer texel sizes, used when <c>uShadowSunMap</c> replaces secondary sun rays.
        /// </summary>
        public Vector4 SunMapOrigin, SunMapTexels;

        /// <summary>
        /// The traced sun map's 3 world-to-layer tile matrices (<see cref="Shadows.ShadowPass.SunMapLookup"/>).
        /// </summary>
        public Matrix4x4 SunMapTile0, SunMapTile1, SunMapTile2;
    }

    #endregion

    #region Passes

    /// <summary>
    /// The trace programs by the frame's options (relocated probes, cloud shadows, traced sun map), made on first use.
    /// </summary>
    readonly Dictionary<(bool Relocate, bool Clouds, bool SunMap), (GpuProgram Program, GpuComputePipeline Pipeline)> _traces = [];

    /// <summary>
    /// The evict, touch, arguments, smooth and gather programs.
    /// </summary>
    GpuProgram _evict, _touch, _arguments, _smooth, _gather;

    /// <summary>
    /// The pipelines of <see cref="_evict"/>, <see cref="_touch"/>, <see cref="_arguments"/>, <see cref="_smooth"/> and <see cref="_gather"/>.
    /// </summary>
    GpuComputePipeline _evictPipeline, _touchPipeline, _argumentsPipeline, _smoothPipeline, _gatherPipeline;

    /// <summary>
    /// Whether the passes and the table's buffers were made.
    /// </summary>
    bool _made;

    /// <summary>
    /// The nearest, clamped sampler the surface target and the depth are read with.
    /// </summary>
    readonly GpuSampler _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));

    /// <summary>
    /// The table's keys and touch stamps, the cells' frame sums, the cells, their ring of subsets, the control words (this frame's cells, the
    /// trace's dispatch, the cells held, this frame's touched count and smooth dispatch), this frame's traced list and this frame's touched list.
    /// </summary>
    DeviceBuffer? _keys, _stamps, _sums, _cells, _ring, _control, _active, _touched;

    /// <summary>
    /// The gathered image (rgb the light, a how much to take) and packed per-texel flat-surface cache (<c>R32Ui</c>, written by <see cref="RunTouch"/>
    /// and read by <see cref="RunGather"/>), both at the low target's size.
    /// </summary>
    GpuTexture? _output, _texelCache;

    /// <summary>
    /// The frames between the cells' traces, a cell's whole ring in about a second (the trace is most of the pass, docs/render-gi.md).
    /// </summary>
    readonly GiCachePace _pace = new(1.0);

    /// <summary>
    /// Runs the passes over <paramref name="depth"/> and <paramref name="surface"/> (the scene's, closed). When <paramref name="sunMap"/> is set,
    /// bounce hits sample <c>uShadowSunMap</c> instead of tracing secondary sun rays. Returns the gathered image (rgb the light, a how much to take),
    /// or null before the first probe update or the first traced scene.
    /// </summary>
    public GpuTexture? Run(GpuTexture depth, GpuTexture surface, in View v, bool relocate, bool clouds,
        Shadows.ShadowPass.SunMapLookup? sunMap = null)
    {
        if (scene.Top is null) return null;

        var images = stackalloc DescriptorImageInfo[11];
        if (!probes.HitInputs(images, out var probeConstants)) return null;

        var trace = Trace(relocate, clouds, sunMap is not null);
        MakePasses();
        EnsureOutput(v.Width, v.Height);
        _pace.Next(probes.LightingFast);
        var view = GiCacheView.For(v, _pace, scene.MovingObjectSpheres, probes.LightingFast, probes.ResetCache);
        var data = ctx.Frame.Constants.Write(new ReadOnlySpan<GiCacheView>(in view), 256);
        var viewBinding = GpuBinding.Uniform(8, new GpuBufferBinding(data.Handle, data.Offset, (ulong)sizeof(GiCacheView)));

        var cmd = (CommandList)ctx.BeginNative("gi cache");
        cmd.BeginLabel("gi cache");
        var passes = GiDiagnostics.Begin(ctx, cmd);
        if (_pace.Frame == 1) ClearTable(cmd);
        cmd.Barrier(BarrierBatch.Full);
        var computeSync = new GpuDependency(Access.StorageWrite, Access.StorageRead | Access.StorageWrite);
        var indirectSync = new GpuDependency(Access.StorageWrite, Access.StorageRead | Access.StorageWrite | Access.IndirectRead);
        RunEvict(cmd, viewBinding);
        cmd.Barrier([computeSync]);
        RunTouch(cmd, viewBinding, depth, surface, v);
        cmd.Barrier([computeSync]);
        RunArguments(cmd);
        cmd.Barrier([indirectSync]);
        var traced = GiDiagnostics.Begin(ctx, cmd);
        TraceCells(cmd, trace, images, probeConstants, view, clouds, sunMap);
        GiDiagnostics.End(ctx, traced, GiDiag.GpuGiCacheTrace, cmd);
        cmd.Barrier([computeSync]);
        RunSmooth(cmd, viewBinding);
        cmd.Barrier([computeSync]);
        RunGather(cmd, viewBinding, depth, surface, v);
        GiDiagnostics.End(ctx, passes, GiDiag.GpuGiCache, cmd);
        cmd.EndLabel();
        ctx.EndNative(cmd);
        return _output;
    }

    /// <summary>
    /// Frees the gathered image, the table's buffers and the programs.
    /// </summary>
    public void Dispose()
    {
        _output?.Dispose();
        _texelCache?.Dispose();
        foreach (var b in new[] { _keys, _stamps, _sums, _cells, _ring, _control, _active, _touched }) b?.Dispose();
        foreach (var t in _traces.Values) ReleaseProgram(t.Program);
        if (!_made) return;

        foreach (var p in new[] { _evict, _touch, _arguments, _smooth, _gather }) ReleaseProgram(p);
    }

    /// <summary>
    /// Releases a cache program and retires its pipelines after the last recorded frame.
    /// </summary>
    void ReleaseProgram(GpuProgram program)
    {
        ctx.Pipelines.Forget(program);
        ctx.Shaders.Dispose(program);
    }

    /// <summary>
    /// Whether the device supports the 32-wide zero-LDS subgroup trace.
    /// </summary>
    bool UseSubgroup32 => ctx.Device.HasWave32Subgroups;

    /// <summary>
    /// Logical specialization key for <see cref="Trace"/> variants so executable metrics and diffs keep distinct shaders apart across runs.
    /// </summary>
    internal static string TraceSpecialization(bool relocate, bool clouds, bool sunMap, int capacity) =>
        string.Create(CultureInfo.InvariantCulture,
            $"relocate={(relocate ? 1 : 0)},clouds={(clouds ? 1 : 0)},sunMap={(sunMap ? 1 : 0)},cap={capacity}");

    /// <summary>
    /// Logical specialization key for capacity-specialized cache passes (<see cref="GiCacheShaders.ForCapacity"/>).
    /// </summary>
    internal static string CapacitySpecialization(int capacity) =>
        string.Create(CultureInfo.InvariantCulture, $"cap={capacity}");

    /// <summary>
    /// The trace for the frame's options (<see cref="GiCacheShaders.Trace(bool, bool, bool, bool)"/>), made on first use.
    /// </summary>
    (GpuProgram Program, GpuComputePipeline Pipeline) Trace(bool relocate, bool clouds, bool sunMap)
    {
        if (_traces.TryGetValue((relocate, clouds, sunMap), out var built)) return built;

        bool subgroup32 = UseSubgroup32;
        (uint, DescriptorType)[] set0 =
        [
            (0, DescriptorType.AccelerationStructureKhr), (1, DescriptorType.StorageBuffer), (2, DescriptorType.StorageBuffer),
            (3, DescriptorType.UniformBuffer),
            (4, DescriptorType.CombinedImageSampler), (5, DescriptorType.CombinedImageSampler), (6, DescriptorType.CombinedImageSampler),
            (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler), (9, DescriptorType.CombinedImageSampler),
            (10, DescriptorType.CombinedImageSampler), (11, DescriptorType.CombinedImageSampler), (12, DescriptorType.CombinedImageSampler),
            (13, DescriptorType.StorageBuffer), (14, DescriptorType.StorageBuffer), (17, DescriptorType.StorageBuffer),
            (18, DescriptorType.CombinedImageSampler),
            .. clouds ? new (uint, DescriptorType)[] { (15, DescriptorType.CombinedImageSampler), (16, DescriptorType.CombinedImageSampler) } : [],
            .. sunMap ? new (uint, DescriptorType)[] { (19, DescriptorType.CombinedImageSampler) } : [],
        ];
        var source = GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate, clouds, subgroup32, sunMap), capacity);
        var program = ctx.Shaders.Compute(source, "gi cache trace", set0, subgroup32 ? 32u : 0u,
            TraceSpecialization(relocate, clouds, sunMap, capacity), GpuSetLayout.Bindless);
        return _traces[(relocate, clouds, sunMap)] = (program, ctx.Pipelines.Get(new ComputePipelineDesc(program, "gi cache trace")));
    }

    /// <summary>
    /// Makes the passes and the table's buffers on first use, the table empty.
    /// </summary>
    void MakePasses()
    {
        if (_made) return;

        _made = true;
        string cap = CapacitySpecialization(capacity);
        (_evict, _evictPipeline) = Pass(GiCacheShaders.ForCapacity(GiCacheShaders.Evict, capacity), "gi cache evict", cap);
        (_touch, _touchPipeline) = Pass(GiCacheShaders.ForCapacity(GiCacheShaders.Touch, capacity), "gi cache touch", cap);
        (_arguments, _argumentsPipeline) = Pass(GiCacheShaders.Arguments, "gi cache arguments");
        (_smooth, _smoothPipeline) = Pass(GiCacheShaders.ForCapacity(GiCacheShaders.Smooth, capacity), "gi cache smooth", cap);
        (_gather, _gatherPipeline) = Pass(GiCacheShaders.ForCapacity(GiCacheShaders.Gather, capacity), "gi cache gather", cap);
        _keys = Buffer((ulong)capacity * 4, "gi cache keys");
        _stamps = Buffer((ulong)capacity * 4, "gi cache stamps");
        _sums = Buffer((ulong)capacity * 32, "gi cache sums");
        _cells = Buffer((ulong)capacity * 64, "gi cache cells");
        _ring = Buffer((ulong)capacity * Ring * 4, "gi cache ring");
        _active = Buffer((ulong)capacity * 4, "gi cache list");
        _touched = Buffer((ulong)capacity * 4, "gi cache touched");
        _control = DeviceBuffer.Create(ctx, 48, BufferUse.Storage | BufferUse.Indirect | BufferUse.TransferDst, "gi cache control");
    }

    /// <summary>
    /// Starts the table empty in its first command list, before eviction and insertion.
    /// </summary>
    void ClearTable(CommandList cmd)
    {
        foreach (var buffer in new[] { _keys, _stamps, _sums, _cells, _control })
            cmd.FillBuffer(buffer!.Handle, 0, buffer.Size, 0);
    }

    /// <summary>
    /// A compute program from <paramref name="source"/> and its pipeline.
    /// </summary>
    (GpuProgram, GpuComputePipeline) Pass(string source, string name, string specialization = "")
    {
        var program = specialization.Length == 0
            ? ctx.Shaders.Compute(source, name)
            : ctx.Shaders.Compute(source, name, specialization);
        return (program, ctx.Pipelines.Get(new ComputePipelineDesc(program, name)));
    }

    /// <summary>
    /// A storage buffer of <paramref name="size"/> bytes that can be cleared.
    /// </summary>
    DeviceBuffer Buffer(ulong size, string name) => DeviceBuffer.Create(ctx, size, BufferUse.Storage | BufferUse.TransferDst, name);

    /// <summary>
    /// Makes <see cref="_output"/> again when its size is not <paramref name="width"/> × <paramref name="height"/>.
    /// </summary>
    void EnsureOutput(int width, int height)
    {
        if (_output is { } made && made.Desc.Width == width && made.Desc.Height == height) return;

        _output?.Dispose();
        _texelCache?.Dispose();
        var desc = new TextureDesc(InternalFormat.Rgba16F, width, height, Use: TextureUse.Storage | TextureUse.Sampled, Name: "gi cache");
        _output = ctx.CreateTexture(desc);
        _texelCache = ctx.CreateTexture(new TextureDesc(InternalFormat.R32Ui, width, height, Use: TextureUse.Storage | TextureUse.Sampled,
            Name: "gi cache texels"));
    }

    /// <summary>
    /// The whole of <paramref name="buffer"/> as storage at <paramref name="slot"/>.
    /// </summary>
    static GpuBinding Storage(uint slot, DeviceBuffer buffer) => GpuBinding.Storage(slot, new GpuBufferBinding(buffer.Handle, 0, buffer.Size));

    /// <summary>
    /// The evict pass (<see cref="GiCacheShaders.Evict"/>), a thread per slot.
    /// </summary>
    void RunEvict(CommandList cmd, in GpuBinding view)
    {
        var bindings = stackalloc GpuBinding[5];
        bindings[0] = Storage(0, _keys!);
        bindings[1] = Storage(1, _stamps!);
        bindings[2] = Storage(2, _control!);
        bindings[3] = Storage(3, _cells!);
        bindings[4] = view;
        cmd.BindPipeline(_evictPipeline);
        cmd.BindProgramResources(_evict, 0, new ReadOnlySpan<GpuBinding>(bindings, 5));
        cmd.Dispatch((uint)(capacity / 64));
    }

    /// <summary>
    /// The touch pass (<see cref="GiCacheShaders.Touch"/>), a thread per low texel.
    /// </summary>
    void RunTouch(CommandList cmd, in GpuBinding view, GpuTexture depth, GpuTexture surface, in View v)
    {
        var bindings = stackalloc GpuBinding[11];
        bindings[0] = GpuBinding.Sampled(0, new SampledTexture(_nearest, surface.View()));
        bindings[1] = GpuBinding.Sampled(1, new SampledTexture(_nearest, depth.View()));
        bindings[2] = Storage(2, _keys!);
        bindings[3] = Storage(3, _stamps!);
        bindings[4] = Storage(4, _sums!);
        bindings[5] = Storage(5, _cells!);
        bindings[6] = Storage(6, _control!);
        bindings[7] = Storage(7, _active!);
        bindings[8] = view;
        bindings[9] = Storage(9, _touched!);
        bindings[10] = GpuBinding.StorageImage(10, new SampledTexture(default, _texelCache!.View()));
        cmd.BindPipeline(_touchPipeline);
        cmd.BindProgramResources(_touch, 0, new ReadOnlySpan<GpuBinding>(bindings, 11));
        cmd.Dispatch((uint)((v.Width + 7) / 8), (uint)((v.Height + 7) / 8));
    }

    /// <summary>
    /// The trace's indirect dispatch from this frame's count of cells (<see cref="GiCacheShaders.Arguments"/>).
    /// </summary>
    void RunArguments(CommandList cmd)
    {
        var binding = Storage(0, _control!);
        cmd.BindPipeline(_argumentsPipeline);
        cmd.BindProgramResources(_arguments, 0, new ReadOnlySpan<GpuBinding>(in binding));
        cmd.Dispatch(1);
    }

    /// <summary>
    /// The trace of this frame's listed cells (<see cref="GiCacheShaders.Trace"/>), bound as the probe trace's hits are (<paramref name="images"/>,
    /// <paramref name="probeConstants"/>), one workgroup per cell through the indirect arguments.
    /// </summary>
    void TraceCells(CommandList cmd, (GpuProgram Program, GpuComputePipeline Pipeline) trace, DescriptorImageInfo* images,
        in GiProbes.Constants probeConstants, in GiCacheView view, bool clouds, Shadows.ShadowPass.SunMapLookup? sunMap)
    {
        var reach = new Vector4(Reach, SampleClamp, scene.FoliageLodParams.Z, ReachCells);
        var constants = new TraceConstants
        {
            Probes = probeConstants,
            Reach = reach,
            View = view,
            SunMapOrigin = sunMap?.Origin ?? default,
            SunMapTexels = sunMap?.Texels ?? default,
            SunMapTile0 = sunMap?.Tile0 ?? default,
            SunMapTile1 = sunMap?.Tile1 ?? default,
            SunMapTile2 = sunMap?.Tile2 ?? default,
        };
        var block = ctx.Frame.Constants.Write<TraceConstants>(new ReadOnlySpan<TraceConstants>(&constants, 1), 256);
        var top = scene.Top!.Handle;
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &top,
        };
        var records = new DescriptorBufferInfo(ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var uniform = new DescriptorBufferInfo(ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(TraceConstants));
        var buffers = stackalloc DescriptorBufferInfo[4];
        buffers[0] = Whole(_cells!);
        buffers[1] = Whole(_sums!);
        buffers[2] = Whole(_active!);
        buffers[3] = Whole(_ring!);

        var writes = stackalloc WriteDescriptorSet[20];
        var tiles = probes.TileImage;
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, PNext = &asWrite, DstBinding = 0, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
        };
        writes[1] = BufferWrite(1, DescriptorType.StorageBuffer, &records);
        writes[2] = BufferWrite(2, DescriptorType.StorageBuffer, &buffers[0]);
        writes[3] = BufferWrite(3, DescriptorType.UniformBuffer, &uniform);
        for (int i = 0; i < 9; i++) writes[4 + i] = ImageWrite((uint)(4 + i), &images[i]);
        writes[13] = BufferWrite(13, DescriptorType.StorageBuffer, &buffers[1]);
        writes[14] = BufferWrite(14, DescriptorType.StorageBuffer, &buffers[2]);
        writes[15] = BufferWrite(17, DescriptorType.StorageBuffer, &buffers[3]);
        writes[16] = ImageWrite(18, &tiles);
        int count = 17;
        if (clouds)
        {
            for (int i = 0; i < 2; i++) writes[count++] = ImageWrite((uint)(15 + i), &images[9 + i]);
        }
        DescriptorImageInfo sunMapInfo;
        if (sunMap is { } sm)
        {
            sunMapInfo = new DescriptorImageInfo(ctx.Device.SamplerAt(_nearest.Index), ctx.Device.ViewAt(sm.Texture.View().Index),
                ImageLayout.General);
            writes[count++] = ImageWrite(19, &sunMapInfo);
        }

        cmd.BindPipeline(trace.Pipeline);
        cmd.PushDescriptors(trace.Program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, count), GpuBindPoint.Compute);
        cmd.BindBindlessTable(trace.Program, 1, GpuBindPoint.Compute);
        cmd.DispatchIndirect(_control!.Handle, 4);
    }

    /// <summary>
    /// The whole of <paramref name="buffer"/> as a descriptor's buffer.
    /// </summary>
    DescriptorBufferInfo Whole(DeviceBuffer buffer) => new(ctx.Device.BufferAt(buffer.Handle.Index), 0, buffer.Size);

    /// <summary>
    /// A descriptor write of buffer <paramref name="info"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet BufferWrite(uint binding, DescriptorType type, DescriptorBufferInfo* info) =>
        new() { SType = StructureType.WriteDescriptorSet, DstBinding = binding, DescriptorCount = 1, DescriptorType = type, PBufferInfo = info };

    /// <summary>
    /// A descriptor write of combined image sampler <paramref name="info"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet ImageWrite(uint binding, DescriptorImageInfo* info) => new()
    {
        SType = StructureType.WriteDescriptorSet, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler,
        PImageInfo = info,
    };

    /// <summary>
    /// The world-space coplanar cell filter (<see cref="GiCacheShaders.Smooth"/>), dispatched indirectly over only the cells touched this frame.
    /// </summary>
    void RunSmooth(CommandList cmd, in GpuBinding view)
    {
        var bindings = stackalloc GpuBinding[5];
        bindings[0] = Storage(0, _keys!);
        bindings[1] = Storage(1, _control!);
        bindings[2] = Storage(2, _cells!);
        bindings[3] = Storage(4, _touched!);
        bindings[4] = view;
        cmd.BindPipeline(_smoothPipeline);
        cmd.BindProgramResources(_smooth, 0, new ReadOnlySpan<GpuBinding>(bindings, 5));
        cmd.DispatchIndirect(_control!.Handle, 24);
    }

    /// <summary>
    /// The gather pass (<see cref="GiCacheShaders.Gather"/>) into <see cref="_output"/>, a thread per low texel.
    /// </summary>
    void RunGather(CommandList cmd, in GpuBinding view, GpuTexture depth, GpuTexture surface, in View v)
    {
        var bindings = stackalloc GpuBinding[7];
        bindings[0] = GpuBinding.Sampled(0, new SampledTexture(_nearest, surface.View()));
        bindings[1] = GpuBinding.Sampled(1, new SampledTexture(_nearest, depth.View()));
        bindings[2] = Storage(2, _keys!);
        bindings[3] = Storage(5, _cells!);
        bindings[4] = GpuBinding.StorageImage(6, new SampledTexture(default, _output!.View()));
        bindings[5] = view;
        bindings[6] = GpuBinding.StorageImage(10, new SampledTexture(default, _texelCache!.View()));
        cmd.BindPipeline(_gatherPipeline);
        cmd.BindProgramResources(_gather, 0, new ReadOnlySpan<GpuBinding>(bindings, 7));
        cmd.Dispatch((uint)((v.Width + 7) / 8), (uint)((v.Height + 7) / 8));
    }

    #endregion
}
