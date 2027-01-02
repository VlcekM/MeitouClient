using System.Buffers;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// The grass pages' storage (docs/renderer-native.md 5.4 and 5.6.2): every page's blades sit in one arena (<see cref="FoliageGrassGpu"/>), so a
/// blade draw is <c>Draw(vertices, blades, 0, firstBlade)</c> from one vertex binding. This keeps the store (grown with the grass distance), the
/// zones' numbers in its tables, the pages' way into it and back, and the blade programs' inputs over the arena; <see cref="FoliageRenderer"/>
/// walks the pages and draws them.
/// </summary>
sealed class FoliageGrassStore
{
    #region Store

    /// <summary>
    /// Bytes of one packed blade arena unit (16 MB at 8 bytes per blade, holding 2M blades) and slots of one cull-table unit;
    /// starts at 1 unit and doubles on demand up to the range's cap (<see cref="StoreScale"/>).
    /// </summary>
    const ulong GrassArenaBytes = 16ul << 20;

    /// <summary>
    /// Slots of one cull-table unit (4 units = 32,768 slots at the default 64 MB cap).
    /// </summary>
    const int GrassSlotCapacity = 8192;

    /// <summary>
    /// Units at the default grass distance and maximum density (4 × 16 MB = 64 MB).
    /// </summary>
    const int DefaultGrassScale = 4;

    /// <summary>
    /// The largest <see cref="StoreScale"/>: 512 MB of packed blades (32 × 16 MB), a grass distance of about 2.8 times the default.
    /// </summary>
    const int MaxGrassStoreScale = 32;

    /// <summary>
    /// Share of the device's memory budget available to the arena and the cull tables together.
    /// </summary>
    const ulong GrassStoreBudgetPercent = 8;

    /// <summary>
    /// Minimum milliseconds between pressure shrinks.
    /// </summary>
    const long PressureShrinkCooldownMs = 10_000;

    /// <summary>
    /// Milliseconds a smaller unguarded target scale must hold before shrinking the grass store.
    /// </summary>
    const long IdleShrinkHoldMs = 30_000;

    /// <summary>
    /// The context the store and the programs are made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The renderer's CPU-path blade programs (their inputs over the arena are made again with every store).
    /// </summary>
    readonly ReflectedProgram _grassProgram, _grassMotionProgram;

    /// <summary>
    /// Scale of the current blade arena.
    /// </summary>
    int _grassStoreScale;

    /// <summary>
    /// Earliest retry of a refused enlargement, and whether that refusal was already logged (0 until the first refusal).
    /// </summary>
    long _retryAfter;

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) of the last shrink, and when a smaller unguarded scale first held (0 when not pending).
    /// </summary>
    long _lastShrinkAt, _shrinkSince;

    /// <summary>
    /// The capacity above the default distance can give up space before ranges shorten, even when the requested distance is far beyond the cap.
    /// </summary>
    readonly VramGuard.Yielder _yielder;

    /// <summary>
    /// Fraction of maximum density to upload. Jobs still generate the full sequence to preserve its density checkpoints and height bounds.
    /// </summary>
    public float Density { get; private set; } = 1;

    /// <summary>
    /// The store (replaced by a larger one when the grass distance grows, <see cref="Grow"/>).
    /// </summary>
    public FoliageGrassGpu Store { get; private set; }

    /// <summary>
    /// The native frame of the GPU blade programs (set 0 with the patch table as an extra storage binding); null without the kernels.
    /// </summary>
    public NativeFrame? Frame { get; }

    /// <summary>
    /// The GPU path's blade programs (null without the kernels).
    /// </summary>
    public ReflectedProgram? GpuProgram { get; }

    /// <summary>
    /// <see cref="GpuProgram"/> for this frame's lighting specialization (<see cref="LeanLighting.Mode"/>), each variant made on first use.
    /// </summary>
    public ReflectedProgram ColourProgram
    {
        get
        {
            var mode = LeanLighting.Mode;
            if (mode == LightingMode.Full) return GpuProgram!;
            if (_colourPrograms.TryGetValue(mode, out var program)) return program;

            return _colourPrograms[mode] = new ReflectedProgram(_gpu, Frame!, FoliageGrassShaders.GrassVertexGpu(drawId: _gpu is GpuContext),
                FoliageGrassShaders.GrassFragmentGpu(mode), "foliage grass gpu" + LeanLighting.Suffix(mode), FoliageShaders.InstanceLocation);
        }
    }

    /// <summary>
    /// Specialized GPU blade colour programs cached by <see cref="LightingMode"/>.
    /// </summary>
    readonly Dictionary<LightingMode, ReflectedProgram> _colourPrograms = [];

    /// <summary>
    /// The GPU path's blade program of the motion pass (null without the kernels).
    /// </summary>
    public ReflectedProgram? MotionGpuProgram { get; }

    /// <summary>
    /// The blade programs' vertex layout over the arena (instance rate: Rgba16 at 0, stride 8), and their pipelines per segment: the CPU path's
    /// colour program.
    /// </summary>
    public FoliageNativeMesh MeshCpu;

    /// <summary>
    /// The CPU path's motion program over the arena.
    /// </summary>
    public FoliageNativeMesh MeshMotionCpu;

    /// <summary>
    /// The GPU path's colour program over the arena.
    /// </summary>
    public FoliageNativeMesh MeshGpu;

    /// <summary>
    /// The GPU path's colour program over the arena for the depth-first pair (<see cref="FoliageRenderer.GrassDepthFirst"/>): its depth draw, and
    /// its colour draw where the depth is its own (pipelines of their own segment kinds).
    /// </summary>
    public FoliageNativeMesh MeshGpuDepth, MeshGpuEqual;

    /// <summary>
    /// The GPU path's motion program over the arena.
    /// </summary>
    public FoliageNativeMesh MeshMotionGpu;

    /// <summary>
    /// The store for the grass distance <paramref name="grassRange"/> and <paramref name="areas"/> places kept loaded, and the GPU path's programs
    /// where the device runs its kernels.
    /// </summary>
    public FoliageGrassStore(IGpuContext gpu, ReflectedProgram grassProgram, ReflectedProgram grassMotionProgram, Queue<Action> uploads,
        float grassRange, int areas)
    {
        (_gpu, _grassProgram, _grassMotionProgram, _uploads) = (gpu, grassProgram, grassMotionProgram, uploads);
        _yielder = new VramGuard.Yielder(ExtraBytes);
        _grassStoreScale = 1;
        Store = new FoliageGrassGpu(gpu, GrassArenaBytes * (ulong)_grassStoreScale, GrassSlotCapacity * _grassStoreScale);
        MeshCpu = ArenaMesh(_grassProgram);
        MeshMotionCpu = ArenaMesh(_grassMotionProgram);
        if (!Store.Kernels) return;
        bool drawId = gpu is GpuContext;
        Frame = new NativeFrame(gpu, extraStorage: 2);
        GpuProgram = new ReflectedProgram(gpu, Frame, FoliageGrassShaders.GrassVertexGpu(drawId), FoliageGrassShaders.GrassFragmentGpu(),
            "foliage grass gpu", FoliageShaders.InstanceLocation);
        MotionGpuProgram = new ReflectedProgram(gpu, Frame, FoliageGrassShaders.GrassMotionVertexGpu(drawId),
            FoliageGrassShaders.GrassMotionFragmentGpu(), "foliage grass motion gpu", FoliageShaders.InstanceLocation);
        MeshGpu = ArenaMesh(GpuProgram);
        (MeshGpuDepth, MeshGpuEqual) = (ArenaMesh(GpuProgram), ArenaMesh(GpuProgram));
        MeshMotionGpu = ArenaMesh(MotionGpuProgram);
    }

    /// <summary>
    /// Sizes the store for the requested range and density. Under pressure only the eye's range counts.
    /// </summary>
    public void Grow(float grassRange, float density, int areas, VramGuard? guard)
    {
        _yielder.Follow(guard);
        if (density != Density)
        {
            Density = density;
            Version++;
        }

        ulong budget = guard is { BudgetBytes: > 0 } g ? (ulong)g.BudgetBytes : _gpu.VideoMemoryBudget;
        bool guarded = guard?.Active == true;
        float range = guard is { Active: true } active ? grassRange * active.RangeScale : grassRange;
        int cap = StoreScale(range, guarded ? 1 : areas, budget);
        int next = Math.Min(_grassStoreScale * 2, cap);
        long now = Environment.TickCount64;
        bool cooling = _lastShrinkAt != 0 && now - _lastShrinkAt < PressureShrinkCooldownMs;
        CanGrow = _grassStoreScale < cap && !GpuContext.DiagNoGrow && !guarded && !cooling;
        if (CanGrow && _retryAfter != 0 && guard is not null)
            CanGrow = guard.CanRetryGrowth(_retryAfter, now, StoreBytes(next));

        if (Full && _grassStoreScale < cap)
        {
            _shrinkSince = 0;
            if (CanGrow) Expand(next, grassRange, guard, now);
            return;
        }

        int shrinkTo = Math.Min(_grassStoreScale, cap);
        if (!guarded && !Full && _grassStoreScale > 1 && Fits(_grassStoreScale / 2))
            shrinkTo = Math.Min(shrinkTo, _grassStoreScale / 2);

        if (!cooling) Shrink(shrinkTo, now, guard);
    }

    /// <summary>
    /// Growth briefly needs the entire replacement alongside the old store, including the slot and count tables.
    /// </summary>
    void Expand(int next, float grassRange, VramGuard? guard, long now)
    {
        ulong bytes = GrassArenaBytes * (ulong)next;
        if (guard is not null && !guard.AllowsGrowth(StoreBytes(next)))
        {
            if (_retryAfter == 0)
                Console.WriteLine($"foliage   grass store not grown to {bytes >> 20} MB: memory budget (VramGuard)");

            _retryAfter = now + VramGuard.GrowthRetryMs;
            CanGrow = false;
            return;
        }

        Replace(next, Slots(next));
        float distance = grassRange / FoliageRenderer.DefaultGrassRange;
        Console.WriteLine($"foliage   grass store grown to {bytes >> 20} MB for grass distance x {distance:0.##}");
    }

    /// <summary>
    /// An idle shrink waits for a stable target. A pressure shrink can immediately reclaim a free tail. A page at the end of the arena
    /// can be the nearest page to the eye after a density increase, so neither shrink evicts by address.
    /// </summary>
    void Shrink(int shrinkTo, long now, VramGuard? guard)
    {
        if (shrinkTo >= _grassStoreScale || guard is { Active: true, Pressure: false })
        {
            _shrinkSince = 0;
            return;
        }

        if (guard?.Pressure != true)
        {
            if (_shrinkSince == 0) _shrinkSince = now;
            if (now - _shrinkSince < IdleShrinkHoldMs) return;
        }

        // Under pressure try the smallest safe store if the requested replacement would need too much temporary memory.
        if (guard is { Pressure: true } && !HasOverlapRoom(guard, shrinkTo)) shrinkTo = 1;
        shrinkTo = FittingScale(shrinkTo);
        if (shrinkTo >= _grassStoreScale) return;

        if (guard is not null)
        {
            if (!HasOverlapRoom(guard, shrinkTo)) return;

            ulong bytes = StoreBytes(shrinkTo);
            if (!(guard.Pressure ? guard.Allows(bytes) : guard.AllowsGrowth(bytes))) return;
        }

        Replace(shrinkTo, Slots(shrinkTo));
        Console.WriteLine($"foliage   grass store shrunk to {Store.ArenaBytes >> 20} MB");
        _lastShrinkAt = now;
        _shrinkSince = 0;
    }

    /// <summary>
    /// Old and new buffers overlap until frames in flight finish. Skip repeated reservations until the sampled headroom is sufficient.
    /// </summary>
    bool HasOverlapRoom(VramGuard guard, int scale)
    {
        double ceiling = guard.Pressure ? VramGuard.Ceiling : VramGuard.GrowthCeiling;
        return guard.BudgetBytes <= 0 || StoreBytes(scale) <= (ceiling - guard.Fraction) * guard.BudgetBytes;
    }

    /// <summary>
    /// The requested area at full density, then its resident fraction. Applying the density after the distance cap keeps an extreme range
    /// from refilling all the space saved by leaving out the unused blades.
    /// </summary>
    int StoreScale(float grassRange, int areas, ulong budget)
    {
        const float defaultRange = FoliageRenderer.DefaultGrassRange;
        double ratio = grassRange * grassRange / (defaultRange * defaultRange) * areas * DefaultGrassScale;
        double extra = Math.Clamp(ratio, DefaultGrassScale, MaxGrassStoreScale) - DefaultGrassScale;
        int scale = Math.Max(1, (int)Math.Ceiling((DefaultGrassScale + extra * _yielder.Share) * Density));
        if (budget == 0) return scale;

        ulong limit = budget * GrassStoreBudgetPercent / 100;
        while (scale > 1 && StoreBytes(scale) > limit) scale--;
        return scale;
    }

    /// <summary>
    /// Smallest store at or above the target that keeps all live ranges and slots, including pending uploads and deferred frees.
    /// Usually the last unit is busy. Check it first so a blocked shrink costs one arena lookup and no page walk.
    /// </summary>
    int FittingScale(int target)
    {
        int high = _grassStoreScale - 1;
        if (target > high || !Fits(high)) return _grassStoreScale;

        while (target < high)
        {
            int middle = (target + high) / 2;
            if (Fits(middle)) high = middle;
            else target = middle + 1;
        }
        return target;
    }

    /// <summary>
    /// Blade arena and cull tables of a proposed replacement.
    /// </summary>
    ulong StoreBytes(int scale) => GrassArenaBytes * (ulong)scale + Store.TableBytes(Slots(scale));

    /// <summary>
    /// Report only releasable capacity above the default distance. When the tail is occupied the guard can shorten ranges instead.
    /// </summary>
    long ExtraBytes()
    {
        int minimum = Math.Max(1, (int)Math.Ceiling(DefaultGrassScale * Density));
        return (_grassStoreScale - FittingScale(minimum)) * (long)GrassArenaBytes;
    }

    /// <summary>
    /// At lower density the same pages need fewer blades but still one slot per nonempty patch.
    /// </summary>
    int Slots(int scale)
    {
        int units = Density <= 0 ? 1 : (int)Math.Ceiling(Math.Min(MaxGrassStoreScale, scale / Density));
        int slots = GrassSlotCapacity * units;

        // A density increase can grow the arena while the same pages still occupy their previous slots.
        return scale > _grassStoreScale ? Math.Max(Store.SlotCapacity, slots) : slots;
    }

    /// <summary>
    /// Whether a smaller store can take the pages over where they are.
    /// </summary>
    bool Fits(int scale) => Store.Fits(GrassArenaBytes * (ulong)scale, Slots(scale));

    /// <summary>
    /// The replacement takes the old store's pages over. Dispose the old one after the frames in flight.
    /// </summary>
    void Replace(int scale, int slots)
    {
        var old = Store;
        _retryAfter = 0;
        _grassStoreScale = scale;
        Store = new FoliageGrassGpu(_gpu, GrassArenaBytes * (ulong)scale, slots, old);
        MeshCpu = ArenaMesh(_grassProgram);
        MeshMotionCpu = ArenaMesh(_grassMotionProgram);
        if (GpuProgram is not null && MotionGpuProgram is not null)
        {
            MeshGpu = ArenaMesh(GpuProgram);
            (MeshGpuDepth, MeshGpuEqual) = (ArenaMesh(GpuProgram), ArenaMesh(GpuProgram));
            MeshMotionGpu = ArenaMesh(MotionGpuProgram);
        }
        Full = false;
        StoreVersion++;
        Version++;
        _gpu.DeferDelete(old.Dispose);
    }

    /// <summary>
    /// A blade program's inputs over the arena: location 0 holds page-local UNORM16 (x, y, z) and packed UNORM8 (scale, yaw) in 4 ushorts, per
    /// instance.
    /// </summary>
    FoliageNativeMesh ArenaMesh(ReflectedProgram p)
    {
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        var arena = Store.BladeBuffer;
        attributes[0] = new LegacyProgram.Attribute(new GpuBufferBinding(arena, 0), InternalFormat.Rgba16, FoliageGrassGpu.BladeBytes, true);
        return new FoliageNativeMesh { Layout = p.Layout(attributes), Vertices = p.Buffers(attributes, p.Own) };
    }

    #endregion

    #region Pages

    /// <summary>
    /// The renderer's upload queue (render thread, within a frame budget).
    /// </summary>
    readonly Queue<Action> _uploads;

    /// <summary>
    /// Replacements for resident pages after a density increase. These go ahead of distant pages already in the normal queue.
    /// </summary>
    public Queue<Action> Replacements { get; } = new();

    /// <summary>
    /// Numbers the pages placed (the slots' tie-break).
    /// </summary>
    uint _grassPageSerial;

    /// <summary>
    /// One past the highest zone number given out.
    /// </summary>
    int _grassZoneHigh;

    /// <summary>
    /// Zone numbers given back.
    /// </summary>
    readonly Stack<int> _freeGrassZones = [];

    /// <summary>
    /// Bumped only when the backing <see cref="Store"/> is replaced (<see cref="Replace"/>).
    /// </summary>
    public int StoreVersion { get; private set; }

    /// <summary>
    /// Bumped by every change the page walk (<see cref="FoliageRenderer.UpdateGrass"/>) reads besides the eye and the kept points: a zone laid out
    /// or dropped, a page freed or attached, the store replaced.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Bumped whenever any grass page buffer is dropped or the arena is replaced without keeping pages, so traced grass invalidates stale
    /// caches immediately.
    /// </summary>
    public int DropVersion { get; private set; }

    /// <summary>
    /// The store had no room for the last page tried (<see cref="TryQueuePage"/>).
    /// </summary>
    public bool Full { get; set; }

    /// <summary>
    /// A full store will be replaced by a larger one (<see cref="Grow"/>, as of its last call).
    /// </summary>
    public bool CanGrow { get; private set; }

    /// <summary>
    /// A page was tried while the store was full this frame (cleared each frame by the page walk).
    /// </summary>
    public bool TriedFull { get; set; }

    /// <summary>
    /// The renderer is being disposed: the pages are freed with the store, not one by one.
    /// </summary>
    public bool Disposing { get; private set; }

    /// <summary>
    /// One past the highest zone number given out (the size of the view's zone table).
    /// </summary>
    public int ZoneHigh => _grassZoneHigh;

    /// <summary>
    /// Something the page walk reads changed (a zone laid out or dropped).
    /// </summary>
    public void Changed() => Version++;

    /// <summary>
    /// Gives a zone's number in the tables back (when it is dropped).
    /// </summary>
    public void ReleaseZone(FoliageZoneState state)
    {
        if (state.GrassZone < 0) return;
        _freeGrassZones.Push(state.GrassZone);
        state.GrassZone = -1;
    }

    /// <summary>
    /// <see cref="QueuePage"/>, but while the store is full only one page a frame is tried; the others keep their blades and wait. Every page tried
    /// in a full store scans the arena's free list under its lock and gives back what it took: with a longer grass distance than the store holds
    /// (the Ultra tier's x 2, four times the pages) thousands of pages were retried every frame, 15 ms of the render thread.
    /// </summary>
    public void TryQueuePage(FoliageZoneState state, int key, FoliageGrassPage page, float[][] blades, int[] floats, int[][] prefixes)
    {
        if (Full && TriedFull)
        {
            if (page.PendingBlades is null) Store.Misses++;
            (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (blades, floats, prefixes);
            return;
        }
        TriedFull |= Full;
        Full = !QueuePage(state, key, page, blades, floats, prefixes);
    }

    /// <summary>
    /// A page out of range gives all its reservations back, including uploads still queued.
    /// </summary>
    public void FreePage(FoliageGrassPage page)
    {
        Version++;
        DropVersion++;
        page.Dropped = true;   // pending upload steps will skip their writes
        if (page.Uploading is { } uploading) ReleaseBuffers(uploading);
        page.Uploading = null;

        if (page.PendingBlades is { } pending) ReturnBlades(pending);
        (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (null, null, null);

        if (page.Buffers is null) return;
        ReleaseBuffers(page.Buffers);
        page.Buffers = null;
    }

    /// <summary>
    /// A page's blade ranges and slots back to the grass store (after the frames in flight).
    /// </summary>
    public void ReleaseBuffers(FoliageGrassBuffer[] buffers)
    {
        if (Disposing) return;
        DropVersion++;
        foreach (var b in buffers)
        {
            b.Dropped = true;
            if (b.Store?.Current != Store) continue;
            if (b.Slot >= 0) Store.FreeSlot(b.Slot);
            if (!b.Range.IsEmpty) Store.FreeBlades(b.Range);
            b.Slot = -1;
            b.Range = default;
        }
    }

    /// <summary>
    /// The next zone number (a given-back one first).
    /// </summary>
    int AllocZone() => _freeGrassZones.Count > 0 ? _freeGrassZones.Pop() : _grassZoneHigh++;

    /// <summary>
    /// Reserves all patches together. Without room they wait on the page for the nearest-first exchange to retry them.
    /// </summary>
    public bool QueuePage(FoliageZoneState state, int key, FoliageGrassPage page, float[][] blades, int[] floats, int[][] prefixes)
    {
        // The slider may have come back down while the denser page was generating or waiting for room.
        if (page.Buffers is not null && !page.NeedsBlades(Density))
        {
            ReturnBlades(blades);
            (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (null, null, null);
            return true;
        }

        var buffers = new FoliageGrassBuffer[blades.Length];
        bool thin = page.CanThin;
        if (!AllocateBuffers(Store, buffers, Density, prefixes, thin))
        {
            ReleaseBuffers(buffers.Where(b => b is not null).ToArray());

            // Keep the existing prefix drawing until growth or the nearest-page exchange makes room for its replacement.
            if (page.PendingBlades is null) Store.Misses++;
            (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (blades, floats, prefixes);
            return false;
        }

        (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (null, null, null);
        page.Uploading = buffers;
        if (state.GrassZone < 0) state.GrassZone = AllocZone();

        var corner = PageCorner(state, key);
        SpanHeights(state, page, blades, floats);
        var uploads = page.Buffers is null ? _uploads : Replacements;
        for (int i = 0; i < buffers.Length; i++)
            QueueBlades(uploads, page, buffers[i], blades[i], corner);

        float density = Density;
        uint serial = ++_grassPageSerial;
        uploads.Enqueue(() =>
        {
            ReturnBlades(blades);
            if (page.Dropped) return;

            page.Thinned = thin;
            AttachPage(state, key, page, buffers, density, serial);
        });
        return true;
    }

    /// <summary>
    /// The page's origin at packing or attachment time. A shift in between leaves its page-local packed blades unchanged.
    /// </summary>
    static (float X, float Z) PageCorner(FoliageZoneState state, int key) =>
        (state.X0 + key % FoliageRenderer.PagesPerZone * FoliageRenderer.PageSize,
         state.Z0 + key / FoliageRenderer.PagesPerZone * FoliageRenderer.PageSize);

    /// <summary>
    /// The blades in steps of about 512 KB so no frame has to upload a whole large patch.
    /// </summary>
    void QueueBlades(Queue<Action> uploads, FoliageGrassPage page, FoliageGrassBuffer buffer, float[] data, (float X, float Z) corner)
    {
        int slabBlades = (FoliageRenderer.SlabBytes / 4) / FoliageGrassGpu.BladeBytes;
        for (int bladeStart = 0; bladeStart < buffer.Count; bladeStart += slabBlades)
        {
            int start = bladeStart, count = Math.Min(slabBlades, buffer.Count - bladeStart);
            uploads.Enqueue(() =>
            {
                if (page.Dropped) return;

                ushort[] packed = ArrayPool<ushort>.Shared.Rent(count * 4);
                try
                {
                    PackBlades(data.AsSpan(start * FoliageGrassField.Stride, count * FoliageGrassField.Stride),
                        packed.AsSpan(0, count * 4), corner.X, corner.Z, FoliageRenderer.PageSize, page.MinY, page.MaxY);
                    Store.WriteBlades(buffer.Range, start * FoliageGrassGpu.BladeBytes, MemoryMarshal.AsBytes(packed.AsSpan(0, count * 4)));
                }
                finally
                {
                    ArrayPool<ushort>.Shared.Return(packed);
                }
            });
        }
    }

    /// <summary>
    /// All blade writes are done. Replace the old buffers and keep the original rise time on a density change.
    /// </summary>
    void AttachPage(FoliageZoneState state, int key, FoliageGrassPage page, FoliageGrassBuffer[] buffers, float density, uint serial)
    {
        if (page.Buffers is { } old) ReleaseBuffers(old);

        long now = Environment.TickCount64;
        if (page.Born == 0) page.Born = now;
        float born = FoliageGrassGpu.Clock - (now - page.Born) / 1000f;
        var (x0, z0) = PageCorner(state, key);

        for (int i = 0; i < buffers.Length; i++)
        {
            var b = buffers[i];
            if (b.Slot < 0) continue;

            var slot = new GrassSlot
            {
                X0 = x0, Z0 = z0, YMin = page.MinY, YMax = page.MaxY, FirstBlade = b.FirstBlade,
                Count = (uint)b.Count, Zone = (uint)state.GrassZone, Local = (uint)i, Tie = serial << 8 | (uint)i, Born = born
            };
            Store.WritePageSlot(b.Slot, in slot, b.Prefixes);
        }

        page.Buffers = buffers;
        page.Density = density;
        page.Uploading = null;
        state.GrassVersion++;
        Version++;
    }

    /// <summary>
    /// The last upload is done or a waiting page was dropped.
    /// </summary>
    static void ReturnBlades(float[][] blades)
    {
        foreach (var data in blades)
            if (data.Length > 0) ArrayPool<float>.Shared.Return(data);
    }

    /// <summary>
    /// Packs <see cref="FoliageGrassField.Stride"/>-float blades (<c>x, y, z, scale, yaw</c>) into 4 ushorts each: page-local UNORM16
    /// <c>(x, y, z)</c> and UNORM8 <c>(scale | yaw &lt;&lt; 8)</c>.
    /// </summary>
    static void PackBlades(ReadOnlySpan<float> src, Span<ushort> dst, float x0, float z0, float pageSize, float minY, float maxY)
    {
        float invSize = 65535f / pageSize;
        float ySpan = maxY - minY;
        float invY = ySpan > 0f ? 65535f / ySpan : 0f;
        const float invTau = 255f / MathF.Tau;
        int blades = src.Length / FoliageGrassField.Stride;
        for (int i = 0; i < blades; i++)
        {
            int s = i * FoliageGrassField.Stride, d = i * 4;
            dst[d] = (ushort)Math.Clamp((int)((src[s] - x0) * invSize + 0.5f), 0, 65535);
            dst[d + 1] = (ushort)Math.Clamp((int)((src[s + 1] - minY) * invY + 0.5f), 0, 65535);
            dst[d + 2] = (ushort)Math.Clamp((int)((src[s + 2] - z0) * invSize + 0.5f), 0, 65535);
            int qScale = Math.Clamp((int)(src[s + 3] * 255f + 0.5f), 0, 255);
            int qYaw = Math.Clamp((int)(src[s + 4] * invTau + 0.5f), 0, 255);
            dst[d + 3] = (ushort)(qScale | (qYaw << 8));
        }
    }

    /// <summary>
    /// The heights the page's blades span into <see cref="FoliageGrassPage.MinY"/> and <see cref="FoliageGrassPage.MaxY"/>: the roots' (the second
    /// float of a blade), and the tallest quad of the patches above the highest.
    /// </summary>
    static void SpanHeights(FoliageZoneState state, FoliageGrassPage page, float[][] blades, int[] floats)
    {
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity, tallest = 0;
        for (int i = 0; i < blades.Length; i++)
        {
            if (floats[i] == 0) continue;

            var data = blades[i];
            for (int at = 1; at < floats[i]; at += FoliageGrassField.Stride)
            {
                float h = data[at];
                if (h < minY) minY = h;
                if (h > maxY) maxY = h;
            }

            if (i < state.Patches.Count) tallest = MathF.Max(tallest, state.Patches[i].Grass.QuadMaxHeight);
        }

        (page.MinY, page.MaxY) = (minY, maxY + tallest);
    }

    /// <summary>
    /// Each patch's blade range and slot in <paramref name="store"/> (all or none: false at the first that finds no room, the ones made so far in
    /// <paramref name="buffers"/>).
    /// </summary>
    static bool AllocateBuffers(FoliageGrassGpu store, FoliageGrassBuffer[] buffers, float density, int[][] prefixes, bool thin)
    {
        bool room = true;
        for (int i = 0; i < buffers.Length && room; i++)
        {
            int count = FoliageGrassField.PrefixCount(prefixes[i], density);
            var b = buffers[i] = new FoliageGrassBuffer { Count = thin ? (count + 1) / 2 : count, Prefixes = prefixes[i] };
            if (b.Count == 0) continue;
            b.Store = store;
            b.Range = store.AllocateBlades(b.Count);
            if (b.Range.IsEmpty)
            {
                room = false;
                break;
            }
            b.FirstBlade = FoliageGrassGpu.FirstBlade(b.Range);
            b.Slot = store.AllocateSlot();
            if (b.Slot < 0) room = false;
        }
        return room;
    }

    #endregion

    #region Lifetime

    /// <summary>
    /// The renderer's disposal began: the pages are freed with the store, not given back one by one.
    /// </summary>
    public void BeginDispose() => Disposing = true;

    /// <summary>
    /// Disposes the GPU path's programs, their frame and the store.
    /// </summary>
    public void Dispose()
    {
        Disposing = true;
        _yielder.Dispose();
        GpuProgram?.Dispose();
        foreach (var program in _colourPrograms.Values) program.Dispose();
        _colourPrograms.Clear();
        MotionGpuProgram?.Dispose();
        Frame?.Dispose();
        Store.Dispose();
    }

    #endregion
}
