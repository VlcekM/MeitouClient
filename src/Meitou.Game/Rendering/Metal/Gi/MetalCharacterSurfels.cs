using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using SharpMetal.Foundation;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// Each traced part's surfel map on Metal (<see cref="CharacterLightShaders.SurfelList"/>, <see cref="CharacterLightShaders.SurfelWeights"/>): Vulkan's
/// <see cref="CharacterSurfels"/> with Metal's buffers, encoders and residency (a platform split: the same rules, the backends' own calls). Render
/// thread only.
/// </summary>
sealed unsafe class MetalCharacterSurfels(MetalContext ctx) : IDisposable
{
    /// <summary>
    /// A map unused this many frames goes.
    /// </summary>
    const int KeepFrames = 600;

    /// <summary>
    /// A part's map: its buffer, its vertices, its most surfels and where its vertices' entries start (words), when last used.
    /// </summary>
    internal sealed class Map
    {
        /// <summary>
        /// The map's words (<see cref="CharacterLightShaders.MapLayout"/>).
        /// </summary>
        public required MTLBuffer Buffer;

        /// <summary>
        /// The part's vertices and its most surfels.
        /// </summary>
        public required int Vertices, Bound;

        /// <summary>
        /// The word the vertices' entries start at.
        /// </summary>
        public required int MapBase;

        /// <summary>
        /// Whether its kernels are encoded (they run before anything later in the frame reads it).
        /// </summary>
        public bool Ready;

        /// <summary>
        /// Its surfels, once read back (-1 before: <see cref="Bound"/> stands in).
        /// </summary>
        public int Surfels = -1;

        /// <summary>
        /// The surfel slots a gather dispatches for it: its surfels once known, else its bound.
        /// </summary>
        public int Slots => Surfels >= 0 ? Math.Min(Surfels, Bound) : Bound;

        /// <summary>
        /// The frame it was last asked for.
        /// </summary>
        public long LastUsed;

        /// <summary>
        /// The surfel count's address.
        /// </summary>
        public ulong CountAddress => Buffer.GpuAddress;

        /// <summary>
        /// The surfel list's address.
        /// </summary>
        public ulong ListAddress => Buffer.GpuAddress + (ulong)(CharacterLightShaders.MapHeader + Vertices) * 4;

        /// <summary>
        /// The vertices' entries' address.
        /// </summary>
        public ulong EntriesAddress => Buffer.GpuAddress + (ulong)MapBase * 4;

        /// <summary>
        /// The surfels' members' address.
        /// </summary>
        public ulong MembersAddress => Buffer.GpuAddress + (ulong)CharacterLightShaders.MembersBase(MapBase, Vertices) * 4;
    }

    /// <summary>
    /// The two kernels and their pipelines (made on first use).
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) _list, _weights;

    /// <summary>
    /// The maps by part.
    /// </summary>
    readonly Dictionary<GpuObjectPart, Map> _maps = [];

    /// <summary>
    /// The parts asked for whose maps are not made yet, in order.
    /// </summary>
    readonly List<GpuObjectPart> _pending = [];

    /// <summary>
    /// The parts whose maps went unused too long.
    /// </summary>
    readonly List<GpuObjectPart> _stale = [];

    /// <summary>
    /// The surfel counts copied out of the maps made in one update, read once its frame is done: the shared buffer, its maps in order, the update.
    /// </summary>
    readonly List<(MTLBuffer Buffer, Map[] Maps, long Frame)> _counts = [];

    /// <summary>
    /// <paramref name="group"/>'s map once it is made (null before: requested again each frame until ready).
    /// </summary>
    public Map? For(GpuObjectPart group, int vertices, long frame)
    {
        if (!_maps.TryGetValue(group, out var map))
        {
            // A streamed mesh can retire before a later frame runs the kernels. Only queue work for this frame and retry visible parts next frame.
            if (_pending.Count >= CharacterSurfels.BuildsAFrame) return null;

            int bound = CharacterLightShaders.SurfelBound(group, vertices);
            var (words, mapBase) = CharacterLightShaders.MapLayout(vertices, bound);
            var buffer = ctx.Device.NewBuffer((ulong)words * 4, MTLResourceOptions.ResourceStorageModePrivate);
            buffer.Label = (NSString)"metal character surfel map";
            map = new Map { Buffer = buffer, Vertices = vertices, Bound = bound, MapBase = mapBase };
            _maps[group] = map;
            _pending.Add(group);
        }

        map.LastUsed = frame;
        return map.Ready ? map : null;
    }

    /// <summary>
    /// Builds all maps requested this frame while their source meshes are resident.
    /// </summary>
    public void Build(long frame)
    {
        if (_pending.Count == 0) return;

        Make();
        int count = _pending.Count;
        var made = new Map[count];
        var cmd = (MetalCommandList)ctx.BeginNative("character surfel maps");
        for (int i = 0; i < count; i++) made[i] = Make(cmd, _pending[i], _maps[_pending[i]]);
        CopyCounts(cmd, made, frame);
        ctx.EndNative(cmd);
        _pending.Clear();
    }

    /// <summary>
    /// The new maps' surfel counts copied to a shared buffer, read by <see cref="ReadCounts"/> once the frame is done.
    /// </summary>
    void CopyCounts(MetalCommandList cmd, Map[] made, long frame)
    {
        var buffer = ctx.Device.NewBuffer((ulong)made.Length * 4, MTLResourceOptions.ResourceStorageModeShared);
        buffer.Label = (NSString)"metal character surfel counts";
        var blit = cmd.OpenBlit();
        for (int i = 0; i < made.Length; i++) blit.CopyFromBuffer(made[i].Buffer, 0, buffer, (ulong)i * 4, 4);
        cmd.EndBlit();
        _counts.Add((buffer, made, frame));
    }

    /// <summary>
    /// The surfel counts of the maps made in updates now done (the frames in flight and one more after).
    /// </summary>
    public void ReadCounts(long frame)
    {
        for (int k = _counts.Count - 1; k >= 0; k--)
        {
            var (buffer, maps, made) = _counts[k];
            if (frame - made <= MetalContext.FrameRingDepth) continue;

            var words = new ReadOnlySpan<uint>((void*)buffer.Contents, maps.Length);
            for (int i = 0; i < maps.Length; i++) maps[i].Surfels = (int)words[i];
            buffer.Dispose();
            _counts.RemoveAt(k);
        }
    }

    /// <summary>
    /// The two kernels (first use).
    /// </summary>
    void Make()
    {
        if (_list.Program is not null) return;

        var shaders = (MetalShaders)ctx.Shaders;
        _list = Kernel(shaders, CharacterLightShaders.SurfelList, "metal character surfel list");
        _weights = Kernel(shaders, CharacterLightShaders.SurfelWeights, "metal character surfel weights");
    }

    /// <summary>
    /// A kernel and its pipeline.
    /// </summary>
    (MetalProgram, GpuComputePipeline) Kernel(MetalShaders shaders, string glsl, string name)
    {
        var program = shaders.ComputeDiscrete(glsl, name);
        return (shaders.Backend(program), ctx.Pipelines.Get(new ComputePipelineDesc(program, name)));
    }

    /// <summary>
    /// One map: its words cleared, its surfels listed, then each vertex's entry (an encoder each: the next reads what the last wrote).
    /// </summary>
    Map Make(MetalCommandList cmd, GpuObjectPart group, Map map)
    {
        int level = CharacterLightShaders.SurfelLevel(group);
        var vertices = ctx.BufferAt(group.Vertices.Handle);
        var indices = ctx.BufferAt(group.Indices.Handle);
        var push = new CharacterLightShaders.MapPush
        {
            Vertices = vertices.GpuAddress,
            Indices = indices.GpuAddress + (ulong)group.Offset[level] * 4,
            IndexCount = (uint)group.Count[level],
            VertexCount = (uint)map.Vertices,
            Bound = (uint)map.Bound,
            MapBase = (uint)map.MapBase,
        };
        cmd.OpenBlit().FillBuffer(map.Buffer, new NSRange { location = 0, length = map.Buffer.Length }, 0);
        cmd.EndBlit();
        nint[] sources = [vertices.NativePtr, indices.NativePtr];
        Run(cmd, _list, map, push, push.IndexCount, sources);
        Run(cmd, _weights, map, push, push.VertexCount, sources);
        map.Ready = true;
        return map;
    }

    /// <summary>
    /// A map kernel over <paramref name="count"/> invocations, the part's buffers it reads by address made resident.
    /// </summary>
    void Run(MetalCommandList cmd, (MetalProgram Program, GpuComputePipeline Pipeline) kernel, Map map, CharacterLightShaders.MapPush push,
        uint count, nint[] sources)
    {
        cmd.BindPipeline(kernel.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(map.Buffer, 0, 0);
        e.SetBytes((nint)(&push), (ulong)sizeof(CharacterLightShaders.MapPush), MslTranslator.PushConstantBinding);
        cmd.UseResources(sources, sources.Length, MTLResourceUsage.Read);
        cmd.Dispatch((count + 63) / 64);
        cmd.EndCompute();
    }

    /// <summary>
    /// The maps unused for <see cref="KeepFrames"/> go (after the frames in flight).
    /// </summary>
    public void Evict(long frame)
    {
        _stale.Clear();
        foreach (var (group, map) in _maps)
            if (map.Ready && frame - map.LastUsed > KeepFrames) _stale.Add(group);

        foreach (var group in _stale)
        {
            var buffer = _maps[group].Buffer;
            ctx.DeferDelete(buffer.Dispose);
            _maps.Remove(group);
        }
    }

    /// <summary>
    /// The maps go.
    /// </summary>
    public void Dispose()
    {
        foreach (var map in _maps.Values) map.Buffer.Dispose();
        foreach (var (buffer, _, _) in _counts) buffer.Dispose();
        _maps.Clear();
        _pending.Clear();
        _counts.Clear();
    }
}
