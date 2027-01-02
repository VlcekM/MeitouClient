using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Profiling;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// A view's tables in the frame's constants, written by the CPU per view: the zones' patch ranges and the patch rows.
/// </summary>
public readonly record struct GrassTables(Transient Zones, int ZoneCount, Transient Patches, int PatchCount);

/// <summary>
/// What one view's grass cull wrote: the indirect draws (16 bytes each, the first <c>Counters[0]</c> of at most <see cref="MaxDraws"/> valid), the
/// counters (draws, blades), the patch table, and each draw's page bounds (<see cref="Bounds"/>, indexed by <c>gl_DrawID</c>).
/// </summary>
public readonly record struct GrassResult(GpuBuffer Draws, ulong DrawsOffset, GpuBuffer Counters, ulong CountersOffset, int MaxDraws,
    Transient Patches)
{
    /// <summary>
    /// Each ordered draw's page bounds (<c>x0, yMin, z0, yMax - yMin</c>, 16 bytes per draw, indexed by <c>gl_DrawID</c>).
    /// </summary>
    public GpuBufferBinding Bounds { get; init; }

    /// <summary>
    /// Nothing to draw: the cull did not run (no slots, no patches, or no scratch memory).
    /// </summary>
    public bool IsEmpty => MaxDraws == 0;
}

/// <summary>
/// The GPU grass store and cull (docs/renderer-native.md 5.4 and 5.6.2). Every grass page's blades live in one arena (a vertex buffer: the
/// instance data of the blade draws, <c>firstInstance</c> = the first blade), and every (page, patch) in a slot of a table the cull kernels read:
/// per view <see cref="Dispatch"/> records two compute kernels into <see cref="GpuFrame.PreFrame"/> that write one indirect draw per visible
/// slot, nearest page first, with the density's blade count. The CPU records one <see cref="IGpuCommandList.DrawIndirectCount"/>. Pages arrive and
/// leave as <see cref="FoliageRenderer"/> decides; their ranges and slots are freed after the frames in flight. Render thread only.
/// </summary>
public sealed unsafe class FoliageGrassGpu : IDisposable
{
    #region Kernels and lifetime

    /// <summary>
    /// The device the store and the kernels live on.
    /// </summary>
    readonly IGpuContext _ctx;
    /// <summary>
    /// The cull and order kernels (<see cref="FoliageGrassShaders"/>); null without <see cref="Supported"/>.
    /// </summary>
    readonly GpuProgram? _cull, _order;
    /// <summary>
    /// The kernels' compute pipelines.
    /// </summary>
    readonly GpuComputePipeline? _cullPipe, _orderPipe;
    /// <summary>
    /// Each kernel's storage-buffer bindings at set 0, in order (<see cref="Bindings"/>).
    /// </summary>
    readonly uint[] _cullBindings = [], _orderBindings = [];
    /// <summary>
    /// Whether this store owns the cull/order compute kernels and <see cref="_scratch"/> (handed off on resize so growing never recompiles shaders
    /// or reallocates the 64 MB scratch ring).
    /// </summary>
    bool _ownsKernels;

    /// <summary>
    /// Diagnostic opt-out for GPU-culled grass on Metal (<c>MEITOU_METAL_GPU_GRASS=0</c> or <c>false</c> falls back to the CPU grass path).
    /// </summary>
    static readonly bool MetalEnabled = Environment.GetEnvironmentVariable("MEITOU_METAL_GPU_GRASS") is not ("0" or "false");

    /// <summary>
    /// The pages hidden behind the last frame's surfaces are left out of the main view (docs/render-foliage.md; <c>MEITOU_GRASS_OCCLUSION=0</c>
    /// turns it off, for comparing).
    /// </summary>
    public static bool OcclusionCull { get; set; } = Environment.GetEnvironmentVariable("MEITOU_GRASS_OCCLUSION") != "0";

    /// <summary>
    /// The view block of the kernels: the planes, the eye and the counts (160 bytes), then the depth pyramid's vectors.
    /// </summary>
    const int ViewBytes = 160 + HizPyramid.ViewVectors * 16 + 16;

    /// <summary>
    /// The tick <see cref="Clock"/> counts from.
    /// </summary>
    static readonly long ClockStart = Environment.TickCount64;

    /// <summary>
    /// The seconds the slots' <see cref="GrassSlot.Born"/> and the cull's view count in (since the first use).
    /// </summary>
    public static float Clock => (Environment.TickCount64 - ClockStart) / 1000f;

    /// <summary>
    /// Whether the cull kernels exist (<see cref="Supported"/>): without them the store is only the blade arena and the CPU chooses the draws.
    /// </summary>
    public bool Kernels => _cull is not null;

    /// <summary>
    /// Compiles the kernels and makes the per-view memory when the device has them, then the blade arena (<paramref name="arenaBytes"/>), the slot
    /// table and its density counts (<paramref name="slotCapacity"/> slots) and the counters' read-backs.
    /// </summary>
    public FoliageGrassGpu(IGpuContext ctx, ulong arenaBytes, int slotCapacity) : this(ctx, arenaBytes, slotCapacity, null, false)
    {
    }

    /// <summary>
    /// A store of another size that takes over <paramref name="from"/>'s blades and slots where they are (<see cref="Fits"/> must hold), so its
    /// pages keep drawing: the bytes are copied on the GPU before the frame's work, and what <paramref name="from"/> frees from now on is freed
    /// here (<see cref="Current"/>). Without <paramref name="from"/>, an empty store.
    /// </summary>
    public FoliageGrassGpu(IGpuContext ctx, ulong arenaBytes, int slotCapacity, FoliageGrassGpu? from)
        : this(ctx, arenaBytes, slotCapacity, from, from is not null)
    {
    }

    /// <summary>
    /// A store of another size that reuses <paramref name="from"/>'s compiled kernels and per-view scratch without recompiling or reallocating them,
    /// and copies its blades and slots when <paramref name="takeOver"/> is set.
    /// </summary>
    internal FoliageGrassGpu(IGpuContext ctx, ulong arenaBytes, int slotCapacity, FoliageGrassGpu? from, bool takeOver)
    {
        this._ctx = ctx;
        SlotCapacity = slotCapacity;
        if (from is { _ownsKernels: true, _cull: not null })
        {
            (_cull, _order, _cullPipe, _orderPipe) = (from._cull, from._order, from._cullPipe, from._orderPipe);
            (_cullBindings, _orderBindings, _scratch) = (from._cullBindings, from._orderBindings, from._scratch);
            _ownsKernels = true;
            from._ownsKernels = false;
        }
        else if (Supported(ctx))
        {
            string orderGlsl = ctx is GpuContext ? FoliageGrassShaders.OrderCompute : FoliageGrassShaders.OrderComputeMetal;
            _cull = ctx.Shaders.Compute(FoliageGrassShaders.CullCompute, "foliage grass cull");
            _order = ctx.Shaders.Compute(orderGlsl, "foliage grass order");
            _cullPipe = ctx.Pipelines.Get(new ComputePipelineDesc(_cull!.Value, "foliage grass cull"));
            _orderPipe = ctx.Pipelines.Get(new ComputePipelineDesc(_order!.Value, "foliage grass order"));
            _cullBindings = Bindings(ctx, _cull!.Value);
            _orderBindings = Bindings(ctx, _order!.Value);
            _scratch = new FrameScratch(ctx, "foliage grass scratch",
                BufferUse.Storage | BufferUse.Indirect | BufferUse.TransferSrc | BufferUse.TransferDst, 64ul << 20);
            _ownsKernels = true;
        }

        // Storage: the traced sun's kernel reads the blades (Gi.TracedGrass).
        // TransferSrc: a store of another size copies them (TakeOver).
        var arenaUse = BufferUse.Vertex | BufferUse.TransferDst | BufferUse.TransferSrc | (ctx is GpuContext || Kernels ? BufferUse.Storage : 0);
        _arena = takeOver && from is not null
            ? new BufferArena(ctx, arenaBytes, arenaUse, "foliage grass blades", from._arena)
            : new BufferArena(ctx, arenaBytes, arenaUse, "foliage grass blades");
        const BufferUse tableUse = BufferUse.Storage | BufferUse.TransferDst | BufferUse.TransferSrc;
        _slots = DeviceBuffer.Create(ctx, (ulong)slotCapacity * GrassSlot.Size, tableUse, "foliage grass slots");
        if (Kernels)
        {
            _counts = DeviceBuffer.Create(ctx, (ulong)slotCapacity * sizeof(int), tableUse, "foliage grass counts");
            _prefixes = new int[slotCapacity][];
        }
        _counted = new IGpuReadback?[ctx.FramesInFlight];
        _countedWritten = new int[ctx.FramesInFlight];
        if (takeOver && from is not null) TakeOver(from);
    }

    /// <summary>
    /// Whether the device can run the GPU grass (Vulkan push descriptors, indirect draws with a count, first instance and <c>gl_DrawID</c>;
    /// on Metal, requires <see cref="MetalEnabled"/> and <see cref="MetalGpuCull.Enabled"/> so <c>PreFrame</c> runs in its own command buffer).
    /// </summary>
    public static bool Supported(IGpuContext ctx)
    {
        if (ctx is GpuContext vk)
            return vk.Device.HasPushDescriptor && vk.Device.DrawIndirectCount && vk.Device.DrawIndirectFirstInstance
                && vk.Device.MultiDrawIndirect && vk.Device.ShaderDrawParameters;

#if MEITOU_METAL
        if (ctx is Rendering.Metal.MetalContext) return MetalEnabled && MetalGpuCull.Enabled;
#endif
        return false;
    }

    /// <summary>
    /// Frees the arena, the slot table, the read-backs, and (when still owned) the kernels and per-view memory.
    /// </summary>
    public void Dispose()
    {
        if (_ownsKernels)
        {
            if (_cull is { } cull)
            {
                _ctx.Pipelines.Forget(cull);
                _ctx.Shaders.Dispose(cull);
            }
            if (_order is { } order)
            {
                _ctx.Pipelines.Forget(order);
                _ctx.Shaders.Dispose(order);
            }
            _scratch?.Dispose();
            _ownsKernels = false;
        }
        _arena.Dispose();
        _slots.Dispose();
        _counts?.Dispose();
        foreach (var c in _counted) c?.Dispose();
    }

    /// <summary>
    /// A kernel's storage-buffer bindings at set 0, sorted; on Vulkan, throws when the device has no push descriptors.
    /// </summary>
    static uint[] Bindings(IGpuContext ctx, GpuProgram p)
    {
        if (ctx is GpuContext vk && !vk.Shaders.Backend(p).PushDescriptors)
            throw new InvalidOperationException($"{p.Name}: the grass cull pushes its descriptors, the device cannot");

        return [.. p.ComputeReflection!.Blocks
            .Where(b => b.Kind == Gpu.Shaders.BlockKind.StorageBuffer && b.Set == 0)
            .Select(b => (uint)b.Binding)
            .Order()];
    }

    /// <summary>
    /// The upload and compute commands: <see cref="IGpuFrame.PreFrame"/> when the cull kernels run (committed before the scene pass on both Vulkan
    /// and Metal), else the main frame list.
    /// </summary>
    IGpuCommandList UploadCommands => Kernels ? _ctx.Frame.PreFrame : _ctx.Frame.Commands;

    /// <summary>
    /// Orders a pass's work against the next one's (the engine's words; the backend's masks).
    /// </summary>
    static void Barrier(IGpuCommandList cmd, Access from, Access to) => cmd.Barrier([new GpuDependency(from, to)]);

    #endregion

    #region Blade arena

    /// <summary>
    /// Bytes of a packed blade: page-local UNORM16 (x, y, z) and packed UNORM8 (scale, yaw) in 4 ushorts (8 bytes).
    /// </summary>
    public const int BladeBytes = 8;
    /// <summary>
    /// The blade arena (a vertex buffer, see <see cref="BladeBuffer"/>).
    /// </summary>
    readonly BufferArena _arena;
    /// <summary>
    /// The arena as a vertex buffer: blade <c>i</c> is at byte <c>i * <see cref="BladeBytes"/></c>.
    /// </summary>
    public GpuBuffer BladeBuffer => _arena.Buffer.Handle;
    /// <summary>
    /// The arena's size in bytes.
    /// </summary>
    public ulong ArenaBytes => _arena.Buffer.Size;
    /// <summary>
    /// Bytes of the arena in use.
    /// </summary>
    public ulong ArenaUsed => _arena.Buffer.Size - _arena.FreeBytes;
    /// <summary>
    /// Pages that could not be placed (arena or slot table full) since the start.
    /// </summary>
    public long Misses { get; set; }

    /// <summary>
    /// Room for <paramref name="blades"/> blades; empty when the arena is full.
    /// </summary>
    public ArenaRange AllocateBlades(int blades) => _arena.Allocate((ulong)blades * BladeBytes, BladeBytes);

    /// <summary>
    /// The index of a range's first blade.
    /// </summary>
    public static uint FirstBlade(ArenaRange range) => (uint)(range.Offset / BladeBytes);

    /// <summary>
    /// Gives a range of blades back to the arena.
    /// </summary>
    public void FreeBlades(ArenaRange range) => _arena.Free(range);

    /// <summary>
    /// Writes blade data at <paramref name="byteStart"/> of a range (through the frame's upload buffer; needs an open frame).
    /// </summary>
    public void WriteBlades(ArenaRange range, int byteStart, ReadOnlySpan<byte> data)
    {
        using var batch = _ctx.Uploads.Begin();
        batch.Write(_arena.Buffer, range.Offset + (ulong)byteStart, data);
    }

    #endregion

    #region Slot table

    /// <summary>
    /// Blade counts per slot in the prefix table: one per density step and one more.
    /// </summary>
    public const int PrefixStride = FoliageGrassField.PrefixSteps + 1;
    /// <summary>
    /// The slot table (<see cref="GrassSlot"/> records). Its count is the number of blades actually resident.
    /// </summary>
    readonly DeviceBuffer _slots;

    /// <summary>
    /// One count per slot at the selected density. Only the GPU cull reads it.
    /// </summary>
    readonly DeviceBuffer? _counts;

    /// <summary>
    /// References to the pages' CPU checkpoints for changing density without keeping all 65 counts per slot on the GPU.
    /// </summary>
    int[]?[] _prefixes = [];

    /// <summary>
    /// Fraction of maximum density in the count table. Before its first dispatch the table is empty.
    /// </summary>
    float _density = float.NaN;

    /// <summary>
    /// Guards <see cref="_freeSlots"/> and the counts (slots are given back from deferred deletes).
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// Slots given back, handed out again before new ones.
    /// </summary>
    readonly List<int> _freeSlots = [];
    /// <summary>
    /// Slots freed while no frame was open (for instance when <see cref="FoliageRenderer.SetPlayerTowns"/> drops a zone between frames): their
    /// blade counts are zeroed in one batch before the next write, copy or dispatch (<see cref="FlushZeroes"/>).
    /// </summary>
    readonly List<int> _pendingZero = [];
    /// <summary>
    /// Whether the slot table has been cleared (<see cref="Initialise"/>).
    /// </summary>
    bool _initialised;
    /// <summary>
    /// The store that took over this one's blades and slots (<see cref="TakeOver"/>); null while this one is in use.
    /// </summary>
    FoliageGrassGpu? _successor;
    /// <summary>
    /// How many slots the table holds.
    /// </summary>
    public int SlotCapacity { get; }
    /// <summary>
    /// One more than the highest slot ever handed out: the kernels' range.
    /// </summary>
    public int SlotHigh { get; private set; }
    /// <summary>
    /// Slots handed out and not given back.
    /// </summary>
    public int SlotsUsed { get; private set; }

    /// <summary>
    /// Device bytes of the tables accompanying a blade arena.
    /// </summary>
    internal ulong TableBytes(int slots) => (ulong)slots * (ulong)(GrassSlot.Size + (Kernels ? sizeof(int) : 0));

    /// <summary>
    /// A free slot, or -1 when the table is full.
    /// </summary>
    public int AllocateSlot()
    {
        lock (_gate)
        {
            int slot;
            if (_freeSlots.Count > 0)
            {
                slot = _freeSlots[^1];
                _freeSlots.RemoveAt(_freeSlots.Count - 1);
            }
            else if (SlotHigh < SlotCapacity) slot = SlotHigh++;
            else return -1;
            SlotsUsed++;
            return slot;
        }
    }

    /// <summary>
    /// Writes a slot and its blade prefixes (<see cref="PrefixStride"/> counts; needs an open frame).
    /// </summary>
    public void WriteSlot(int slot, in GrassSlot record, ReadOnlySpan<int> prefix)
    {
        if (prefix.Length != PrefixStride) throw new ArgumentException($"{PrefixStride} prefix counts", nameof(prefix));
        WritePageSlot(slot, in record, prefix.ToArray());
    }

    /// <summary>
    /// Writes a page's slot, sharing its immutable CPU checkpoints with the cull.
    /// </summary>
    internal void WritePageSlot(int slot, in GrassSlot record, int[] prefix)
    {
        Initialise();
        FlushZeroes();
        using var batch = _ctx.Uploads.Begin();
        batch.Write(_slots, (ulong)slot * GrassSlot.Size, MemoryMarshal.AsBytes(new ReadOnlySpan<GrassSlot>(in record)));
        if (_counts is null) return;

        _prefixes[slot] = prefix;
        if (float.IsNaN(_density)) return;

        int shown = FoliageGrassField.PrefixCount(prefix, _density);
        batch.Write(_counts, (ulong)slot * sizeof(int), MemoryMarshal.AsBytes(new ReadOnlySpan<int>(in shown)));
    }

    /// <summary>
    /// On a density change all views, including motion, share one upload of the selected counts.
    /// </summary>
    void SelectDensity(int index, float fraction)
    {
        float density = (index + fraction) / FoliageGrassField.PrefixSteps;
        if (_counts is null || _density == density) return;

        var counts = ArrayPool<int>.Shared.Rent(SlotHigh);
        try
        {
            for (int i = 0; i < SlotHigh; i++)
                counts[i] = _prefixes[i] is { } p ? FoliageGrassField.PrefixCount(p, density) : 0;

            using var batch = _ctx.Uploads.Begin();
            Barrier(batch.Commands, Access.TransferDst | Access.StorageRead, Access.TransferDst);
            batch.Write(_counts, 0, MemoryMarshal.AsBytes(counts.AsSpan(0, SlotHigh)));
            _density = density;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
        }
    }

    /// <summary>
    /// Updates a live slot's world corner (<see cref="GrassSlot.X0"/>, <see cref="GrassSlot.Z0"/>) in place without touching its page-local blades
    /// (needs an open frame).
    /// </summary>
    public void MoveSlot(int slot, float x0, float z0)
    {
        if (!_ctx.Frame.Open || !_initialised) return;
        var corner = new Vector2(x0, z0);
        using var batch = _ctx.Uploads.Begin();
        batch.Write(_slots, (ulong)slot * GrassSlot.Size, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector2>(in corner)));
    }

    /// <summary>
    /// Stops a slot drawing (its blade count written as 0, or queued for the next open frame when freed between frames) and gives it back after
    /// the frames in flight.
    /// </summary>
    public void FreeSlot(int slot)
    {
        if (_successor is not null)
        {
            Current.FreeSlot(slot);
            return;
        }

        if (_counts is not null) _prefixes[slot] = null;

        if (_initialised)
        {
            if (_ctx.Frame.Open)
            {
                uint zero = 0;

                // The count is the sixth field of the record.
                using var batch = _ctx.Uploads.Begin();
                batch.Write(_slots, (ulong)slot * GrassSlot.Size + 20, MemoryMarshal.AsBytes(new ReadOnlySpan<uint>(in zero)));
            }
            else _pendingZero.Add(slot);
        }
        _ctx.DeferDelete(() => ReturnSlot(slot));
    }

    /// <summary>
    /// The store in use now: this one, or the one that took over its blades and slots (and so on).
    /// </summary>
    public FoliageGrassGpu Current
    {
        get
        {
            var store = this;
            while (true)
            {
                FoliageGrassGpu? next;
                lock (store._gate) next = store._successor;
                if (next is null) return store;
                store = next;
            }
        }
    }

    /// <summary>
    /// Whether a store of <paramref name="arenaBytes"/> and <paramref name="slotCapacity"/> slots can take this one's blades and slots over where
    /// they are (<see cref="FoliageGrassGpu(IGpuContext, ulong, int, FoliageGrassGpu?)"/>): every blade range and slot in use lies below them
    /// (always, for a store not smaller).
    /// </summary>
    public bool Fits(ulong arenaBytes, int slotCapacity)
    {
        if (!_arena.Fits(arenaBytes)) return false;
        lock (_gate)
        {
            if (SlotHigh <= slotCapacity) return true;
            int freeAbove = _freeSlots.Count(slot => slot >= slotCapacity);
            return freeAbove == SlotHigh - slotCapacity;
        }
    }

    /// <summary>
    /// A slot back in the free list once its frames have finished; once another store took this one's over, back there.
    /// </summary>
    void ReturnSlot(int slot)
    {
        FoliageGrassGpu? successor;
        lock (_gate)
        {
            successor = _successor;
            if (successor is null)
            {
                _freeSlots.Add(slot);
                SlotsUsed--;
            }
        }
        successor?.ReturnSlot(slot);
    }

    /// <summary>
    /// Takes <paramref name="from"/>'s slots and copies its slot table, density counts and blades on the GPU after the uploads already recorded
    /// and before the frame's work. The table past the copy starts as zeros.
    /// </summary>
    void TakeOver(FoliageGrassGpu from)
    {
        lock (from._gate)
        {
            SlotHigh = Math.Min(from.SlotHigh, SlotCapacity);
            SlotsUsed = from.SlotsUsed;
            _freeSlots.AddRange(from._freeSlots.Where(slot => slot < SlotHigh));
            Misses = from.Misses;
            from._successor = this;
        }

        from.FlushZeroes();
        using var batch = _ctx.Uploads.Begin();
        var cmd = batch.Commands;
        cmd.FillBuffer(_slots.Handle, 0, _slots.Size, 0);
        Barrier(cmd, Access.TransferDst, Access.TransferSrc | Access.TransferDst);
        if (from._initialised) CopyHead(cmd, from._slots, _slots);
        if (_counts is not null && from._counts is not null)
        {
            Array.Copy(from._prefixes, _prefixes, SlotHigh);
            from._prefixes = [];
            _density = from._density;
            if (!float.IsNaN(_density)) CopyHead(cmd, from._counts, _counts);
        }
        CopyHead(cmd, from._arena.Buffer, _arena.Buffer);
        Barrier(cmd, Access.TransferDst, Access.TransferSrc | Access.TransferDst);
        _initialised = true;
    }

    /// <summary>
    /// Copies the start of <paramref name="from"/> that fits into <paramref name="to"/>.
    /// </summary>
    static void CopyHead(IGpuCommandList cmd, DeviceBuffer from, DeviceBuffer to) =>
        cmd.CopyBuffer(from.Handle, to.Handle, new GpuBufferCopy(0, 0, Math.Min(from.Size, to.Size)));

    /// <summary>
    /// Writes 0 into the blade count of every slot freed between frames (<see cref="_pendingZero"/>) in one upload batch.
    /// </summary>
    void FlushZeroes()
    {
        if (_pendingZero.Count == 0) return;

        uint zero = 0;
        var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<uint>(in zero));
        using var batch = _ctx.Uploads.Begin();
        foreach (int slot in _pendingZero)
            batch.Write(_slots, (ulong)slot * GrassSlot.Size + 20, bytes);
        _pendingZero.Clear();
    }

    /// <summary>
    /// The slot table starts as zeros (every slot has no blades), written once by the first frame that needs it through the upload stream so it
    /// runs before the first slot writes on backends whose upload batches commit ahead of <see cref="IGpuFrame.PreFrame"/>.
    /// </summary>
    void Initialise()
    {
        if (_initialised) return;
        using var batch = _ctx.Uploads.Begin();
        var cmd = batch.Commands;
        cmd.FillBuffer(_slots.Handle, 0, _slots.Size, 0);
        Barrier(cmd, Access.TransferDst, Access.TransferSrc | Access.TransferDst);   // the slots are copied from and into after the fill
        _initialised = true;
    }

    #endregion

    #region Views

    /// <summary>
    /// The alignment of the tables and view constants in the frame's constants, in bytes.
    /// </summary>
    const ulong Align = 256;
    /// <summary>
    /// The most views a frame whose counters are copied for <see cref="LateDraws"/>.
    /// </summary>
    const int MaxViews = 64;
    /// <summary>
    /// Device memory per frame slot for the per-view keys, draws and counters; null without the kernels.
    /// </summary>
    readonly FrameScratch? _scratch;
    /// <summary>
    /// The frame slot of <see cref="_scratchFrame"/> (-1: none yet).
    /// </summary>
    int _scratchSlot = -1;
    /// <summary>
    /// The GPU frame the per-view state is for (-1: none yet; <see cref="NewFrame"/>).
    /// </summary>
    long _scratchFrame = -1;
    /// <summary>
    /// This frame's views so far (the next view's call number).
    /// </summary>
    int _viewIndex;
    /// <summary>
    /// The counters' read-back per frame slot (<see cref="MaxViews"/> × 16 bytes), made on first use.
    /// </summary>
    readonly IGpuReadback?[] _counted;
    /// <summary>
    /// How many views each slot's counters hold.
    /// </summary>
    readonly int[] _countedWritten;
    /// <summary>
    /// The draws and blades the view with this call number drew a frame ring ago (0 before): statistics for the CPU.
    /// </summary>
    public int LateDraws { get; private set; }
    /// <summary>
    /// See <see cref="LateDraws"/>: the blades.
    /// </summary>
    public long LateBlades { get; private set; }
    /// <summary>
    /// The per-view lists' memory (<see cref="FrameScratch"/>); null without the cull kernels.
    /// </summary>
    public FrameScratch? Scratch => _scratch;

    /// <summary>
    /// Copies the tables of a view into the frame's constants (valid for the frame).
    /// </summary>
    public GrassTables Prepare(ReadOnlySpan<GrassZoneRow> zones, ReadOnlySpan<GrassPatchRow> patches)
    {
        // A table is never empty memory (a binding must have a range).
        ReadOnlySpan<GrassZoneRow> zoneRows = zones.IsEmpty ? new GrassZoneRow[1] : zones;
        ReadOnlySpan<GrassPatchRow> patchRows = patches.IsEmpty ? new GrassPatchRow[1] : patches;
        Transient z = _ctx.Frame.WriteConstants(MemoryMarshal.AsBytes(zoneRows), Align);
        Transient p = _ctx.Frame.WriteConstants(MemoryMarshal.AsBytes(patchRows), Align);
        return new GrassTables(z, zones.Length, p, patches.Length);
    }

    /// <summary>
    /// Records the cull of one view into <see cref="GpuFrame.PreFrame"/>: <paramref name="planes"/> (at most 8), the eye along the ground, the page
    /// size, the density as the prefix step and the fraction into it (<see cref="DensityStep"/>); for the motion pass <paramref name="motionScale"/>
    /// (<see cref="GrassMotionReach"/>, 0: the patches' ranges only); <paramref name="occlusion"/>: the last frame's depth pyramid (empty: no
    /// occlusion test). The draws are read by this frame's draw.
    /// </summary>
    public GrassResult Dispatch(ReadOnlySpan<Vector4> planes, Vector2 eye, float pageSize, int prefixIndex, float fraction, in GrassTables tables,
        float motionScale = 0, in OcclusionView occlusion = default) =>
        Dispatch(planes, eye, pageSize, prefixIndex, fraction, in tables, motionScale, in occlusion, 0);

    /// <summary>
    /// <see cref="Dispatch(ReadOnlySpan{Vector4}, Vector2, float, int, float, in GrassTables, float, in OcclusionView)"/> with
    /// <paramref name="appearFade"/>: the seconds a page's blades take to rise once they are in (0: at once).
    /// </summary>
    public GrassResult Dispatch(ReadOnlySpan<Vector4> planes, Vector2 eye, float pageSize, int prefixIndex, float fraction, in GrassTables tables,
        float motionScale, in OcclusionView occlusion, float appearFade) =>
        Dispatch(planes, eye, pageSize, prefixIndex, fraction, in tables, motionScale, in occlusion, appearFade, 0);

    /// <summary>
    /// <see cref="Dispatch(ReadOnlySpan{Vector4}, Vector2, float, int, float, in GrassTables, float, in OcclusionView, float)"/> with
    /// <paramref name="bendMotionReach"/>: minimum motion-pass reach from the eye covering moving interactive grass blades (0: none).
    /// </summary>
    public GrassResult Dispatch(ReadOnlySpan<Vector4> planes, Vector2 eye, float pageSize, int prefixIndex, float fraction, in GrassTables tables,
        float motionScale, in OcclusionView occlusion, float appearFade, float bendMotionReach) =>
        Dispatch(planes, eye, pageSize, prefixIndex, fraction, in tables, motionScale, in occlusion, appearFade, bendMotionReach, 0);

    /// <summary>
    /// <see cref="Dispatch(ReadOnlySpan{Vector4}, Vector2, float, int, float, in GrassTables, float, in OcclusionView, float, float)"/> with
    /// <paramref name="reliefSink"/>: maximum world-unit root sink applied to patches while terrain tessellation displacement is active (0: off).
    /// </summary>
    public GrassResult Dispatch(ReadOnlySpan<Vector4> planes, Vector2 eye, float pageSize, int prefixIndex, float fraction, in GrassTables tables,
        float motionScale, in OcclusionView occlusion, float appearFade, float bendMotionReach, float reliefSink) =>
        Dispatch(planes, eye, pageSize, prefixIndex, fraction, in tables, motionScale, in occlusion, appearFade, bendMotionReach, reliefSink,
            int.MaxValue);

    /// <summary>
    /// <see cref="Dispatch(ReadOnlySpan{Vector4}, Vector2, float, int, float, in GrassTables, float, in OcclusionView, float, float, float)"/> with
    /// <paramref name="maxDrawsCap"/>: tight upper bound on visible slots used on Metal to bound indirect draw submission and zeroed tail length.
    /// </summary>
    public GrassResult Dispatch(ReadOnlySpan<Vector4> planes, Vector2 eye, float pageSize, int prefixIndex, float fraction, in GrassTables tables,
        float motionScale, in OcclusionView occlusion, float appearFade, float bendMotionReach, float reliefSink, int maxDrawsCap)
    {
        int n = SlotHigh;
        if (n == 0 || tables.PatchCount == 0) return default;
        if (_ctx is not GpuContext && tables.PatchCount > FoliageGrassShaders.MetalMaxPatches) return default;
        if (planes.Length > 8) throw new ArgumentException("at most 8 planes", nameof(planes));

        int maxDraws = _ctx is GpuContext ? n : Math.Min(n, Math.Clamp(maxDrawsCap, 0, FoliageGrassShaders.MetalMaxDraws));
        if (maxDraws == 0) return default;

        Initialise();
        FlushZeroes();
        SelectDensity(prefixIndex, fraction);
        CollectTimes();
        NewFrame();
        var scratch = this._scratch!;
        if (!(scratch.TryAllocate((ulong)n * 16, out var keysBuffer, out var keysOffset) && scratch.TryAllocate((ulong)n * 16, out var drawsBuffer,
                out var drawsOffset) &&
              scratch.TryAllocate(16, out var countersBuffer, out var countersOffset) &&
              scratch.TryAllocate((ulong)n * 4, out var firstsBuffer, out var firstsOffset) &&
              scratch.TryAllocate((ulong)n * 16, out var boundsBuffer, out var boundsOffset)))
            return default;
        var keys = (Buffer: keysBuffer, Offset: keysOffset);
        var draws = (Buffer: drawsBuffer, Offset: drawsOffset);
        var counters = (Buffer: countersBuffer, Offset: countersOffset);
        var boundsBinding = new GpuBufferBinding(boundsBuffer, boundsOffset, (ulong)n * 16);
        var viewData = WriteCullView(planes, eye, n, pageSize, motionScale, in occlusion);
        *(Vector4*)(viewData.Pointer + ViewBytes - 16) = new Vector4(Clock, appearFade, bendMotionReach, reliefSink);

        Span<GpuBufferBinding> b = stackalloc GpuBufferBinding[11];
        b[0] = new GpuBufferBinding(viewData.Handle, viewData.Offset, ViewBytes);
        b[1] = new GpuBufferBinding(_slots.Handle, 0, _slots.Size);
        b[2] = new GpuBufferBinding(_counts!.Handle, 0, _counts.Size);
        b[3] = new GpuBufferBinding(tables.Zones.Handle, tables.Zones.Offset, (ulong)Math.Max(tables.ZoneCount, 1) * 8);
        b[4] = new GpuBufferBinding(tables.Patches.Handle, tables.Patches.Offset, (ulong)tables.PatchCount * GrassPatchRow.Size64);
        b[5] = new GpuBufferBinding(keys.Buffer, keys.Offset, (ulong)n * 16);
        b[6] = new GpuBufferBinding(draws.Buffer, draws.Offset, (ulong)n * 16);
        b[7] = new GpuBufferBinding(counters.Buffer, counters.Offset, 16);
        b[8] = new GpuBufferBinding(firstsBuffer, firstsOffset, (ulong)n * 4);   // the draws' slot indices, in kernel 1's list order
        b[9] = occlusion.IsEmpty ? new GpuBufferBinding(_slots.Handle, 0, _slots.Size) : occlusion.Buffer;   // the pyramid (a stand-in without one)
        b[10] = boundsBinding;   // each ordered draw's page bounds (x0, yMin, z0, yMax - yMin)

        RecordCullKernels(b, n, draws, maxDraws, counters);
        return new GrassResult(draws.Buffer, draws.Offset, counters.Buffer, counters.Offset, maxDraws, tables.Patches) { Bounds = boundsBinding };
    }

    /// <summary>
    /// The kernels' view block with the planes, eye, counts, page size, motion scale and depth pyramid's vectors.
    /// </summary>
    Transient WriteCullView(ReadOnlySpan<Vector4> planes, Vector2 eye, int n, float pageSize, float motionScale,
        in OcclusionView occlusion)
    {
        var viewData = _ctx.Frame.AllocateConstants(ViewBytes, Align);
        var p = (Vector4*)viewData.Pointer;
        for (int i = 0; i < 8; i++) p[i] = i < planes.Length ? planes[i] : default;
        var rest = (uint*)(viewData.Pointer + 128);
        *(Vector2*)rest = eye;
        rest[2] = (uint)planes.Length;
        rest[3] = (uint)n;
        ((float*)rest)[4] = pageSize;
        ((float*)rest)[5] = motionScale;

        // The pyramid's vectors (6 vec4, 3 uvec4); zeros (level count 0) without one.
        var hz = (Vector4*)(viewData.Pointer + 160);
        for (int i = 0; i < HizPyramid.ViewVectors; i++) hz[i] = occlusion.IsEmpty ? default : occlusion.Vectors[i];
        return viewData;
    }

    /// <summary>
    /// Records <see cref="Dispatch"/>'s two kernels over <paramref name="n"/> slots with the bindings <paramref name="b"/>, timed, and the copy of
    /// their counters for a later frame's readback (<see cref="LateDraws"/>). On Metal, zeroes <paramref name="maxDraws"/> indirect slots ahead of
    /// the kernels so unused tail slots draw 0 vertices.
    /// </summary>
    void RecordCullKernels(ReadOnlySpan<GpuBufferBinding> b, int n, (GpuBuffer Buffer, ulong Offset) draws, int maxDraws,
        (GpuBuffer Buffer, ulong Offset) counters)
    {
        var cmd = UploadCommands;
        var stamps = (_ctx.Frame.Timestamps.Allocate(), _ctx.Frame.Timestamps.Allocate());
        FrameProfiler.PreStamp(cmd, StageClock.Uploads);
        cmd.BeginLabel("foliage grass");
        cmd.FillBuffer(counters.Buffer, counters.Offset, 16, 0);
        if (_ctx is not GpuContext && maxDraws > 0) cmd.FillBuffer(draws.Buffer, draws.Offset, (ulong)maxDraws * 16, 0);
        Barrier(cmd, Access.TransferDst, Access.StorageRead | Access.StorageWrite);
        cmd.Timestamp(_ctx.Frame.Timestamps, stamps.Item1, GpuStage.Compute);
        uint groups = (uint)((n + FoliageGrassShaders.Group - 1) / FoliageGrassShaders.Group);
        Run(cmd, _cull!.Value, _cullPipe!.Value, _cullBindings, b, groups);
        Barrier(cmd, Access.StorageWrite, Access.StorageRead);
        Run(cmd, _order!.Value, _orderPipe!.Value, _orderBindings, b, groups);
        Barrier(cmd, Access.StorageWrite, Access.IndirectRead | Access.StorageRead | Access.TransferSrc);
        cmd.Timestamp(_ctx.Frame.Timestamps, stamps.Item2, GpuStage.Compute);
        var ring = _counted[_scratchSlot] ??= _ctx.CreateReadback(MaxViews * 16, $"foliage grass counters {_scratchSlot}");
        if (_viewIndex < MaxViews)
        {
            if (_viewIndex < _countedWritten[_scratchSlot])
            {
                var v = MemoryMarshal.Cast<byte, uint>(ring.Read((ulong)_viewIndex * 16, 16));
                (LateDraws, LateBlades) = ((int)v[0], v[1]);
            }
            else (LateDraws, LateBlades) = (0, 0);
            cmd.CopyBuffer(counters.Buffer, ring.Handle, new GpuBufferCopy(counters.Offset, (ulong)_viewIndex * 16, 16));
            _viewIndex++;
        }
        cmd.EndLabel();
        FrameProfiler.PreStamp(cmd, StageClock.Cull);
        if (stamps.Item1.IsValid && stamps.Item2.IsValid) _pendingTimes.Add(stamps);
        Dispatched++;
    }

    /// <summary>
    /// The density setting as the prefix step and the fraction into it, as <see cref="FoliageGrassField.PrefixCount"/> takes them.
    /// </summary>
    public static (int Index, float Fraction) DensityStep(float fraction)
    {
        float at = Math.Clamp(fraction, 0, 1) * FoliageGrassField.PrefixSteps;
        int i = Math.Min((int)at, FoliageGrassField.PrefixSteps - 1);
        return (i, at - i);
    }

    /// <summary>
    /// Bytes <see cref="CopyForReadback"/> writes: the counters (16), then the draws.
    /// </summary>
    public static ulong ReadbackBytes(in GrassResult r) => 16 + (ulong)r.MaxDraws * 16;

    /// <summary>
    /// Copies a result (counters, then every draw slot) into <paramref name="target"/>, after the kernels (the tests read them back).
    /// </summary>
    public void CopyForReadback(in GrassResult r, ReadbackBuffer target) => CopyForReadback(in r, (IGpuReadback)target);

    /// <summary>
    /// Copies a result (counters, then every draw slot) into <paramref name="target"/>, after the kernels (the tests read them back).
    /// </summary>
    public void CopyForReadback(in GrassResult r, IGpuReadback target)
    {
        var cmd = UploadCommands;
        cmd.CopyBuffer(r.Counters, target.Handle, new GpuBufferCopy(r.CountersOffset, 0, 16));
        cmd.CopyBuffer(r.Draws, target.Handle, new GpuBufferCopy(r.DrawsOffset, 16, (ulong)r.MaxDraws * 16));
    }

    /// <summary>
    /// At a frame's first dispatch: notes how many views the last slot's counters hold and starts the count again for this frame's slot.
    /// </summary>
    void NewFrame()
    {
        var frame = _ctx.Frame;
        if (_scratchFrame == frame.Number) return;
        if (_scratchSlot >= 0) _countedWritten[_scratchSlot] = _viewIndex;
        (_scratchFrame, _scratchSlot, _viewIndex) = (frame.Number, frame.Slot, 0);
    }

    /// <summary>
    /// Binds a kernel's pipeline, its storage buffers (picked from <paramref name="b"/> by its bindings), then dispatches <paramref name="groups"/>
    /// groups.
    /// </summary>
    void Run(IGpuCommandList cmd, GpuProgram program, GpuComputePipeline pipe, uint[] bindings, ReadOnlySpan<GpuBufferBinding> b, uint groups)
    {
        cmd.BindPipeline(pipe);
        int count = bindings.Length;
        var list = stackalloc GpuBinding[count];
        for (int i = 0; i < count; i++)
        {
            ref readonly var bb = ref b[(int)bindings[i]];
            list[i] = GpuBinding.Storage(bindings[i], bb);
        }
        cmd.BindProgramResources(program, 0, new ReadOnlySpan<GpuBinding>(list, count));
        cmd.Dispatch(groups);
    }

    #endregion

    #region GPU timing

    /// <summary>
    /// The dispatches' timestamp pairs not yet read.
    /// </summary>
    readonly List<(QuerySlot Begin, QuerySlot End)> _pendingTimes = [];
    /// <summary>
    /// The dispatches' GPU time summed, in microseconds.
    /// </summary>
    public double GpuMicroseconds { get; private set; }
    /// <summary>
    /// The views whose GPU time was read.
    /// </summary>
    public long GpuTimedViews { get; private set; }
    /// <summary>
    /// Views dispatched so far.
    /// </summary>
    public long Dispatched { get; private set; }

    /// <summary>
    /// Reads the timestamps of earlier dispatches that are ready into the sums (and drops the ones too old to be read).
    /// </summary>
    void CollectTimes()
    {
        var q = _ctx.Frame.Timestamps;
        for (int i = 0; i < _pendingTimes.Count; i++)
        {
            var (b, e) = _pendingTimes[i];
            if (b.Frame + _ctx.FramesInFlight + 2 < _ctx.Frame.Number)
            {
                _pendingTimes.RemoveAt(i--);
                continue;
            }
            if (!q.TryRead(b, out ulong tb) || !q.TryRead(e, out ulong te)) continue;
            GpuMicroseconds += (te - tb) / 1000.0;
            GpuTimedViews++;
            _pendingTimes.RemoveAt(i--);
        }
    }

    #endregion
}
