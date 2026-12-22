using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Objects;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// Each traced part's surfel map on Vulkan (<see cref="CharacterLightShaders.SurfelList"/>, <see cref="CharacterLightShaders.SurfelWeights"/>):
/// made on the GPU a few parts a frame and kept while the part is traced and some time after. Each map's surfel count is
/// read back once its frame is done, so the gather dispatches its surfels, not their bound. Render thread only.
/// </summary>
sealed unsafe class CharacterSurfels : IDisposable
{
    /// <summary>
    /// Maps made a frame at most (each reads every surfel of its part for every vertex).
    /// </summary>
    internal const int BuildsAFrame = 4;

    /// <summary>
    /// A map unused this many frames goes.
    /// </summary>
    const int KeepFrames = 600;

    /// <summary>
    /// A part's map: its buffer and address, its vertices, its most surfels and where its vertices' entries start (words), when last used.
    /// </summary>
    internal sealed class Map
    {
        /// <summary>
        /// The map's words (<see cref="CharacterLightShaders.MapLayout"/>).
        /// </summary>
        public required DeviceBuffer Buffer;

        /// <summary>
        /// The buffer's device address.
        /// </summary>
        public required ulong Address;

        /// <summary>
        /// The part's vertices and its most surfels.
        /// </summary>
        public required int Vertices, Bound;

        /// <summary>
        /// The word the vertices' entries start at.
        /// </summary>
        public required int MapBase;

        /// <summary>
        /// Whether its kernels are recorded (they run before anything later in the frame reads it).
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
        public ulong CountAddress => Address;

        /// <summary>
        /// The surfel list's address.
        /// </summary>
        public ulong ListAddress => Address + (ulong)(CharacterLightShaders.MapHeader + Vertices) * 4;

        /// <summary>
        /// The vertices' entries' address.
        /// </summary>
        public ulong EntriesAddress => Address + (ulong)MapBase * 4;

        /// <summary>
        /// The surfels' members' address.
        /// </summary>
        public ulong MembersAddress => Address + (ulong)CharacterLightShaders.MembersBase(MapBase, Vertices) * 4;
    }

    /// <summary>
    /// The device.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The two kernels' programs.
    /// </summary>
    readonly GpuProgram _list, _weights;

    /// <summary>
    /// Their pipelines.
    /// </summary>
    readonly GpuComputePipeline _listPipeline, _weightsPipeline;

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
    /// The surfel counts copied out of the maps made in one frame, read once that frame is done: the buffer, its maps in order, the frame.
    /// </summary>
    readonly List<(IGpuReadback Buffer, Map[] Maps, long Frame)> _counts = [];

    /// <summary>
    /// Compiles the kernels.
    /// </summary>
    public CharacterSurfels(GpuContext ctx)
    {
        _ctx = ctx;
        _list = ctx.Shaders.Compute(CharacterLightShaders.SurfelList, "character surfel list", [(0, DescriptorType.StorageBuffer)]);
        _weights = ctx.Shaders.Compute(CharacterLightShaders.SurfelWeights, "character surfel weights", [(0, DescriptorType.StorageBuffer)]);
        _listPipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_list, "character surfel list"));
        _weightsPipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_weights, "character surfel weights"));
    }

    /// <summary>
    /// <paramref name="group"/>'s map once it is made (null before: requested again each frame until ready).
    /// </summary>
    public Map? For(GpuObjectPart group, int vertices, long frame)
    {
        if (!_maps.TryGetValue(group, out var map))
        {
            // A streamed mesh can retire before a later frame runs the kernels. Only queue work for this frame and retry visible parts next frame.
            if (_pending.Count >= BuildsAFrame) return null;

            int bound = CharacterLightShaders.SurfelBound(group, vertices);
            var (words, mapBase) = CharacterLightShaders.MapLayout(vertices, bound);
            var buffer = DeviceBuffer.Create(_ctx, (ulong)words * 4, BufferUse.Storage | BufferUse.RayInput | BufferUse.TransferDst | BufferUse.TransferSrc,
                "character surfel map");
            map = new Map { Buffer = buffer, Address = _ctx.Device.Address(buffer.Handle), Vertices = vertices, Bound = bound, MapBase = mapBase };
            _maps[group] = map;
            _pending.Add(group);
        }

        map.LastUsed = frame;
        return map.Ready ? map : null;
    }

    /// <summary>
    /// Whether maps wait to be made.
    /// </summary>
    public bool HasWork => _pending.Count > 0;

    /// <summary>
    /// Builds all maps requested this frame while their source meshes are resident.
    /// </summary>
    public void Build(CommandList cmd, long frame)
    {
        int count = _pending.Count;
        var made = new Map[count];
        cmd.BeginLabel("character surfel maps");
        _ctx.MarkStep(cmd, "gi scene, character surfels");
        for (int i = 0; i < count; i++) made[i] = Make(cmd, _pending[i], _maps[_pending[i]]);
        CopyCounts(cmd, made, frame);
        cmd.EndLabel();
        _pending.Clear();
    }

    /// <summary>
    /// The new maps' surfel counts copied to a readback buffer, read by <see cref="ReadCounts"/> once the frame is done.
    /// </summary>
    void CopyCounts(CommandList cmd, Map[] made, long frame)
    {
        var buffer = _ctx.CreateReadback((ulong)made.Length * 4, "character surfel counts");
        for (int i = 0; i < made.Length; i++)
            cmd.CopyBuffer(made[i].Buffer.Handle, buffer.Handle, new GpuBufferCopy(0, (ulong)i * 4, 4));
        cmd.Barrier(BarrierBatch.Full);
        _counts.Add((buffer, made, frame));
    }

    /// <summary>
    /// The surfel counts of the maps made in frames now done (the frames in flight and one more after).
    /// </summary>
    public void ReadCounts(long frame)
    {
        for (int k = _counts.Count - 1; k >= 0; k--)
        {
            var (buffer, maps, made) = _counts[k];
            if (frame - made <= _ctx.FramesInFlight) continue;

            var words = MemoryMarshal.Cast<byte, uint>(buffer.Read(0, (ulong)maps.Length * 4));
            for (int i = 0; i < maps.Length; i++) maps[i].Surfels = (int)words[i];
            buffer.Dispose();
            _counts.RemoveAt(k);
        }
    }

    /// <summary>
    /// One map: its words cleared, its surfels listed, then each vertex's entry.
    /// </summary>
    Map Make(CommandList cmd, GpuObjectPart group, Map map)
    {
        int level = CharacterLightShaders.SurfelLevel(group);
        var push = new CharacterLightShaders.MapPush
        {
            Vertices = _ctx.Device.Address(group.Vertices.Handle),
            Indices = _ctx.Device.Address(group.Indices.Handle) + (ulong)group.Offset[level] * 4,
            IndexCount = (uint)group.Count[level],
            VertexCount = (uint)map.Vertices,
            Bound = (uint)map.Bound,
            MapBase = (uint)map.MapBase,
        };
        cmd.FillBuffer(map.Buffer.Handle, 0, map.Buffer.Size, 0);
        cmd.Barrier(BarrierBatch.Full);
        Run(cmd, _list, _listPipeline, map, push, push.IndexCount);
        cmd.Barrier(BarrierBatch.Full);
        Run(cmd, _weights, _weightsPipeline, map, push, push.VertexCount);
        cmd.Barrier(BarrierBatch.Full);
        map.Ready = true;
        return map;
    }

    /// <summary>
    /// A map kernel over <paramref name="count"/> invocations.
    /// </summary>
    void Run(CommandList cmd, GpuProgram program, GpuComputePipeline pipeline, Map map, in CharacterLightShaders.MapPush push, uint count)
    {
        var info = new DescriptorBufferInfo(_ctx.Device.BufferAt(map.Buffer.Handle.Index), 0, map.Buffer.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &info,
        };
        cmd.BindPipeline(pipeline);
        cmd.PushDescriptors(program, 0, new ReadOnlySpan<WriteDescriptorSet>(&write, 1), GpuBindPoint.Compute);
        cmd.PushConstants(program, GpuStage.Compute, in push);
        cmd.Dispatch((count + 63) / 64);
    }

    /// <summary>
    /// The maps unused for <see cref="KeepFrames"/> go (after the frames in flight: the buffers' release waits for them).
    /// </summary>
    public void Evict(long frame)
    {
        _stale.Clear();
        foreach (var (group, map) in _maps)
            if (map.Ready && frame - map.LastUsed > KeepFrames) _stale.Add(group);

        foreach (var group in _stale)
        {
            _maps[group].Buffer.Dispose();
            _maps.Remove(group);
        }
    }

    /// <summary>
    /// The maps and the kernels go.
    /// </summary>
    public void Dispose()
    {
        foreach (var map in _maps.Values) map.Buffer.Dispose();
        foreach (var (buffer, _, _) in _counts) buffer.Dispose();
        _maps.Clear();
        _pending.Clear();
        _counts.Clear();
        _ctx.Shaders.Dispose(_list);
        _ctx.Shaders.Dispose(_weights);
    }
}
