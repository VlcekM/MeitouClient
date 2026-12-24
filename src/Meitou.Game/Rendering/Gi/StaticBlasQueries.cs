using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// Batches compacted-size queries for the static mesh builds of each frame slot.
/// </summary>
internal sealed class StaticBlasQueries(GpuContext ctx, int capacity = 16) : IDisposable
{
    /// <summary>
    /// The queries, stored in consecutive ranges by frame slot.
    /// </summary>
    QueryPool _pool;

    /// <summary>
    /// The mesh builds corresponding to each slot's queries.
    /// </summary>
    readonly List<(object Key, AccelerationStructure Blas, string Name)>[] _pending =
        Enumerable.Range(0, ctx.Device.Frames.Count).Select(_ => new List<(object, AccelerationStructure, string)>()).ToArray();

    /// <summary>
    /// Static mesh builds queued during the current frame until <see cref="Flush"/> records their queries in one batch.
    /// </summary>
    readonly List<(object Key, AccelerationStructure Blas, string Name)> _queued = [];

    /// <summary>
    /// The frame that recorded each slot's pending queries.
    /// </summary>
    readonly long[] _recordedFrame = new long[ctx.Device.Frames.Count];

    /// <summary>
    /// Whether this frame has space for another query.
    /// </summary>
    public bool HasRoom => _pending[ctx.Frame.Slot].Count == 0 && _queued.Count < capacity;

    /// <summary>
    /// Queues a static mesh built in the current frame so its compacted size is queried in one batch by <see cref="Flush"/>.
    /// </summary>
    public void Enqueue(object key, AccelerationStructure blas, string name)
    {
        if (!HasRoom) return;
        _queued.Add((key, blas, name));
    }

    /// <summary>
    /// Records one barrier, one query-pool reset and one batched compacted-size write for all static builds queued this frame.
    /// </summary>
    public unsafe void Flush(Func<IGpuCommandList> open)
    {
        int count = _queued.Count;
        if (count == 0) return;

        int slot = ctx.Frame.Slot;
        var pending = _pending[slot];
        if (pending.Count > 0)
        {
            _queued.Clear();
            return;
        }

        if (_pool.Handle == 0) CreatePool();

        var cmd = (CommandList)open();
        var device = ctx.Device;
        uint firstQuery = (uint)(slot * capacity);
        var handles = stackalloc AccelerationStructureKHR[count];
        for (int i = 0; i < count; i++) handles[i] = _queued[i].Blas.Handle;

        device.Vk.CmdResetQueryPool(cmd.Handle, _pool, firstQuery, (uint)count);
        cmd.Barrier(AccelerationStructure.BuildToTrace);
        device.AccelerationStructures!.CmdWriteAccelerationStructuresProperties(cmd.Handle, (uint)count, handles,
            QueryType.AccelerationStructureCompactedSizeKhr, _pool, firstQuery);

        pending.AddRange(_queued);
        _queued.Clear();
        _recordedFrame[slot] = ctx.Frame.Number;
    }

    /// <summary>
    /// Reads the previous builds of the current frame slot, whose fence was waited before recording began.
    /// </summary>
    public IEnumerable<(object Key, AccelerationStructure Blas, string Name, ulong Size)> Read()
    {
        int slot = ctx.Frame.Slot;
        var list = _pending[slot];
        if (list.Count == 0 || !ctx.FrameCompleted(_recordedFrame[slot])) yield break;

        var sizes = ReadSizes(slot, list.Count);
        for (int i = 0; i < sizes.Length; i++)
        {
            var (key, blas, name) = list[i];
            yield return (key, blas, name, sizes[i]);
        }

        list.Clear();
    }

    /// <summary>
    /// Installs a smaller copy, retires the old storage after its GPU users finish and returns the bytes saved.
    /// </summary>
    public static long Compact(ref AccelerationStructure blas, Func<IGpuCommandList> open, ulong size, string name)
    {
        if (size == 0 || size >= blas.Bytes) return 0;

        var previous = blas;
        blas = previous.Compact((CommandList)open(), size, name);
        previous.Dispose();

        return (long)(previous.Bytes - blas.Bytes);
    }

    /// <summary>
    /// Defers destruction until all submitted compacted-size queries have completed.
    /// </summary>
    public unsafe void Dispose()
    {
        if (_pool.Handle == 0) return;

        var device = ctx.Device;
        var pool = _pool;
        device.Frames.DeferDelete(() => device.Vk.DestroyQueryPool(device.Device, pool, null));
        _pool = default;
    }

    /// <summary>
    /// Makes enough queries for all frame slots.
    /// </summary>
    unsafe void CreatePool()
    {
        var device = ctx.Device;
        var info = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo,
            QueryType = QueryType.AccelerationStructureCompactedSizeKhr,
            QueryCount = (uint)(_pending.Length * capacity),
        };

        VulkanException.Check(device.Vk.CreateQueryPool(device.Device, &info, null, out _pool), "vkCreateQueryPool(BLAS sizes)");
    }

    /// <summary>
    /// Retrieves the available 64-bit sizes without waiting on the GPU.
    /// </summary>
    unsafe ulong[] ReadSizes(int slot, int count)
    {
        var device = ctx.Device;
        var sizes = new ulong[count];

        fixed (ulong* output = sizes)
        {
            var result = device.Vk.GetQueryPoolResults(device.Device, _pool, (uint)(slot * capacity), (uint)count,
                (nuint)(count * sizeof(ulong)), output, sizeof(ulong), QueryResultFlags.Result64Bit);
            if (result == Result.NotReady) return [];
            device.Check(result, "vkGetQueryPoolResults(BLAS sizes)");
        }

        return sizes;
    }
}
