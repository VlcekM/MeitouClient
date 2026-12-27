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
    /// Units at the default grass distance (4 × 16 MB = 64 MB).
    /// </summary>
    const int DefaultGrassScale = 4;

    /// <summary>
    /// The largest <see cref="StoreScale"/>: 512 MB of packed blades (32 × 16 MB), a grass distance of about 2.8 times the default.
    /// </summary>
    const int MaxGrassStoreScale = 32;

    /// <summary>
    /// The share of the device's memory budget a larger store may take (an 11 GB card fits the largest, an 8 GB one 6 times the default).
    /// </summary>
    const ulong GrassStoreBudgetPercent = 8;

    /// <summary>
    /// Minimum milliseconds between memory-pressure shrinks of the grass store.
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
    /// The scale the store has, and the last one <see cref="VramGuard.Allows"/> refused (not asked again until the setting wants more).
    /// </summary>
    int _grassStoreScale, _grassStoreRefused;

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) of the last shrink, and when a smaller unguarded scale first held (0 when not pending).
    /// </summary>
    long _lastShrinkAt, _shrinkSince;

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

            return _colourPrograms[mode] = new ReflectedProgram(_gpu, Frame!, FoliageGrassShaders.GrassVertexGpu(),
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
        _grassStoreScale = 1;
        Store = new FoliageGrassGpu(gpu, GrassArenaBytes * (ulong)_grassStoreScale, GrassSlotCapacity * _grassStoreScale);
        MeshCpu = ArenaMesh(_grassProgram);
        MeshMotionCpu = ArenaMesh(_grassMotionProgram);
        if (!Store.Kernels) return;
        Frame = new NativeFrame(gpu, extraStorage: 2);
        GpuProgram = new ReflectedProgram(gpu, Frame, FoliageGrassShaders.GrassVertexGpu(), FoliageGrassShaders.GrassFragmentGpu(),
            "foliage grass gpu", FoliageShaders.InstanceLocation);
        MotionGpuProgram = new ReflectedProgram(gpu, Frame, FoliageGrassShaders.GrassMotionVertexGpu(),
            FoliageGrassShaders.GrassMotionFragmentGpu(), "foliage grass motion gpu", FoliageShaders.InstanceLocation);
        MeshGpu = ArenaMesh(GpuProgram);
        (MeshGpuDepth, MeshGpuEqual) = (ArenaMesh(GpuProgram), ArenaMesh(GpuProgram));
        MeshMotionGpu = ArenaMesh(MotionGpuProgram);
    }

    /// <summary>
    /// Resizes the grass store when the configured range or kept places change. Under pressure it sizes for the eye's effective range.
    /// The new store takes the pages over where they are (<see cref="Resize"/>), so a kept place coming or going leaves the grass drawn; only a
    /// shrink under pressure whose pages lie past the smaller store drops them, to be made again nearest first. A shrink without pressure waits
    /// until the pages fit.
    /// </summary>
    public void Grow(float grassRange, int areas, VramGuard? guard, Dictionary<ZoneCoordinate, FoliageZoneState> zones)
    {
        ulong budget = guard is { BudgetBytes: > 0 } g ? (ulong)g.BudgetBytes : _gpu.VideoMemoryBudget;
        bool guarded = guard?.Active == true;
        float range = guard is { Active: true } active ? grassRange * active.RangeScale : grassRange;
        int cap = StoreScale(range, guarded ? 1 : areas, budget), next = Math.Min(_grassStoreScale * 2, cap);
        CanGrow = _grassStoreScale < cap && !GpuContext.DiagNoGrow && !guarded && next > _grassStoreRefused;

        if (Full && _grassStoreScale < cap)
        {
            _shrinkSince = 0;
            if (!CanGrow) return;

            if (guard is { } vram && !vram.AllowsGrowth(GrassArenaBytes * (ulong)next))
            {
                _grassStoreRefused = next;
                Console.WriteLine($"foliage   grass store not grown to {GrassArenaBytes * (ulong)next >> 20} MB: memory budget (VramGuard)");
                return;
            }
            Resize(next, zones);
            Console.WriteLine($"foliage   grass store grown to {GrassArenaBytes * (ulong)next >> 20} MB " +
                $"for grass distance x {grassRange / FoliageRenderer.DefaultGrassRange:0.##}");
            return;
        }

        int shrinkTo = _grassStoreScale > cap ? cap
            : !guarded && !Full && _grassStoreScale > 1 && Fits(_grassStoreScale / 2) ? _grassStoreScale / 2
            : _grassStoreScale;

        if (shrinkTo >= _grassStoreScale)
        {
            _shrinkSince = 0;
            return;
        }

        long now = Environment.TickCount64;
        if (guard?.Pressure == true)
        {
            _shrinkSince = 0;
            if (_lastShrinkAt != 0 && now - _lastShrinkAt < PressureShrinkCooldownMs) return;
        }
        else if (!guarded)
        {
            if (_shrinkSince == 0) _shrinkSince = now;
            if (now - _shrinkSince < IdleShrinkHoldMs || !Fits(shrinkTo)) return;
        }
        else
        {
            _shrinkSince = 0;
            return;
        }

        bool kept = Resize(shrinkTo, zones);
        Console.WriteLine($"foliage   grass store shrunk to {GrassArenaBytes * (ulong)shrinkTo >> 20} MB" +
            (kept ? "" : " (memory pressure: pages made again)"));
        _grassStoreRefused = 0;
        _lastShrinkAt = now;
        _shrinkSince = 0;
    }

    /// <summary>
    /// Maximum <see cref="GrassArenaBytes"/> units a grass distance may grow to: at the default grass distance 4 units (64 MB), scaling with the
    /// square of the distance and <paramref name="areas"/> up to <see cref="MaxGrassStoreScale"/> (512 MB) and <see cref="GrassStoreBudgetPercent"/>
    /// percent of the memory budget.
    /// </summary>
    static int StoreScale(float grassRange, int areas, ulong budget)
    {
        int fits = budget > 0 ? (int)Math.Clamp(budget * GrassStoreBudgetPercent / 100 / GrassArenaBytes, 1, MaxGrassStoreScale) : MaxGrassStoreScale;

        // Each place kept loaded besides the eye's (Areas) holds its own pages: the store cap is that many times larger, within the same limits.
        const float defaultRange = FoliageRenderer.DefaultGrassRange;
        double ratio = grassRange * grassRange / (defaultRange * defaultRange) * areas * DefaultGrassScale;
        return Math.Min((int)Math.Ceiling(Math.Clamp(ratio, DefaultGrassScale, MaxGrassStoreScale)), fits);
    }

    /// <summary>
    /// Whether a store of <paramref name="scale"/> times the default can take the pages over where they are.
    /// </summary>
    bool Fits(int scale) => Store.Fits(GrassArenaBytes * (ulong)scale, GrassSlotCapacity * scale);

    /// <summary>
    /// The store replaced by one of <paramref name="scale"/> times the default: it takes the pages over where they fit (always for a larger one),
    /// otherwise every page is dropped. Returns whether the pages were kept.
    /// </summary>
    bool Resize(int scale, Dictionary<ZoneCoordinate, FoliageZoneState> zones)
    {
        bool keep = Fits(scale);
        if (!keep)
        {
            DropAllPages(zones);
            DropVersion++;
        }
        Replace(scale, keep);
        return keep;
    }

    /// <summary>
    /// Every page of <paramref name="zones"/> dropped for a new store: their jobs finish unread.
    /// </summary>
    static void DropAllPages(Dictionary<ZoneCoordinate, FoliageZoneState> zones)
    {
        foreach (var state in zones.Values)
        {
            foreach (var page in state.Pages.Values)
            {
                page.Dropped = true;
                if (page.Buffers is { } buffers)
                    for (int i = 0; i < buffers.Length; i++) buffers[i].Dropped = true;
                (page.PendingBlades, page.PendingPrefixes, page.Buffers) = (null, null, null);
            }
            state.Pages.Clear();
            state.GrassRunning = 0;   // their jobs finish unread
        }
    }

    /// <summary>
    /// The store replaced by one of <paramref name="scale"/> times the default, taking the old one's pages over when <paramref name="keep"/> (the
    /// old one disposed after the frames in flight).
    /// </summary>
    void Replace(int scale, bool keep)
    {
        var old = Store;
        _grassStoreScale = scale;
        Store = new FoliageGrassGpu(_gpu, GrassArenaBytes * (ulong)scale, GrassSlotCapacity * scale, old, takeOver: keep);
        if (!keep) Store.Misses = old.Misses;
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
    /// A page out of range: its queued uploads free what they made instead of attaching it, and its blades go back to the store.
    /// </summary>
    public void FreePage(FoliageGrassPage page)
    {
        Version++;
        DropVersion++;
        page.Dropped = true;   // an upload still queued for it frees what it made instead of attaching it
        page.PendingBlades = null;
        page.PendingPrefixes = null;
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
    /// A generated grass page into the store: its blade ranges and slots now (all or none: without room the blades wait in the page and
    /// <see cref="FoliageRenderer.UpdateGrass"/> tries again, <see cref="FoliageGrassGpu.Misses"/>), then the blades in steps of about 512 KB so no
    /// frame holds a whole page, then the slots, which make the page draw. Returns false when there was no room. (One method: the upload steps
    /// share the page's captured state.)
    /// </summary>
    public bool QueuePage(FoliageZoneState state, int key, FoliageGrassPage page, float[][] blades, int[] floats, int[][] prefixes)
    {
        var store = Store;
        var buffers = new FoliageGrassBuffer[blades.Length];
        if (!AllocateBuffers(store, buffers, floats, prefixes))
        {
            ReleaseBuffers(buffers.Where(b => b is not null).ToArray());
            if (page.PendingBlades is null) store.Misses++;
            (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (blades, floats, prefixes);
            return false;
        }
        (page.PendingBlades, page.PendingFloats, page.PendingPrefixes) = (null, null, null);
        if (state.GrassZone < 0) state.GrassZone = AllocZone();
        uint zone = (uint)state.GrassZone, serial = ++_grassPageSerial;
        float x0 = state.X0 + key % FoliageRenderer.PagesPerZone * FoliageRenderer.PageSize;
        float z0 = state.Z0 + key / FoliageRenderer.PagesPerZone * FoliageRenderer.PageSize;
        SpanHeights(state, page, blades, floats);
        float pageMinY = page.MinY, pageMaxY = page.MaxY;
        int slabBlades = (FoliageRenderer.SlabBytes / 4) / FoliageGrassGpu.BladeBytes;
        for (int i = 0; i < buffers.Length; i++)
        {
            var b = buffers[i];
            if (b.Count == 0) continue;
            var data = blades[i];
            int totalBlades = b.Count;
            for (int bladeStart = 0; bladeStart < totalBlades; bladeStart += slabBlades)
            {
                int start = bladeStart, count = Math.Min(slabBlades, totalBlades - bladeStart);
                _uploads.Enqueue(() =>
                {
                    if (page.Dropped) return;

                    ushort[] packed = ArrayPool<ushort>.Shared.Rent(count * 4);
                    try
                    {
                        PackBlades(data.AsSpan(start * FoliageGrassField.Stride, count * FoliageGrassField.Stride),
                            packed.AsSpan(0, count * 4), x0, z0, FoliageRenderer.PageSize, pageMinY, pageMaxY);
                        store.Current.WriteBlades(b.Range, start * FoliageGrassGpu.BladeBytes,
                            MemoryMarshal.AsBytes(packed.AsSpan(0, count * 4)));
                    }
                    finally
                    {
                        ArrayPool<ushort>.Shared.Return(packed);
                    }
                });
            }
        }
        _uploads.Enqueue(() =>
        {
            // Every blade write is done: the rented blades go back.
            foreach (var data in blades) if (data.Length > 0) ArrayPool<float>.Shared.Return(data);
            if (page.Dropped)
            {
                ReleaseBuffers(buffers);   // the page went out of range while its blades were being written
                return;
            }
            float born = FoliageGrassGpu.Clock;
            page.Born = Environment.TickCount64;
            for (int i = 0; i < buffers.Length; i++)
            {
                var b = buffers[i];
                if (b.Slot < 0) continue;
                store.Current.WriteSlot(b.Slot, new GrassSlot { X0 = x0, Z0 = z0, YMin = pageMinY, YMax = pageMaxY, FirstBlade = b.FirstBlade,
                    Count = (uint)b.Count, Zone = zone, Local = (uint)i, Tie = serial << 8 | (uint)i, Born = born }, b.Prefixes);
            }
            page.Buffers = buffers;
            state.GrassVersion++;
            Version++;
        });
        return true;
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
    static bool AllocateBuffers(FoliageGrassGpu store, FoliageGrassBuffer[] buffers, int[] floats, int[][] prefixes)
    {
        bool room = true;
        for (int i = 0; i < buffers.Length && room; i++)
        {
            var b = buffers[i] = new FoliageGrassBuffer { Count = floats[i] / FoliageGrassField.Stride, Prefixes = prefixes[i] };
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
        GpuProgram?.Dispose();
        foreach (var program in _colourPrograms.Values) program.Dispose();
        _colourPrograms.Clear();
        MotionGpuProgram?.Dispose();
        Frame?.Dispose();
        Store.Dispose();
    }

    #endregion
}
