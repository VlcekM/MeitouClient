using Meitou.Game.Rendering.Frame;
using System.Numerics;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using SharpMetal.Foundation;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// The grass in the Metal traced sun's scene (docs/render-shadows.md "Traced sun", docs/render-gi.md "Metal"): <see cref="TracedGrass"/>'s rules
/// (the patches near the eye nearest first, the budgets, the interior masks' cuts, the near patches' sway) with its expansion kernel
/// (<see cref="TracedGrass.Expand"/>), a bottom level a patch. The blades map of the lamps' tiles is not made: Metal's lamp shadows trace every pixel.
/// Render thread only.
/// </summary>
sealed unsafe class MetalTracedGrass(MetalContext ctx) : IDisposable
{
    #region State

    /// <summary>
    /// Each patch's structure, by its key.
    /// </summary>
    readonly Dictionary<object, Entry> _entries = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// This frame's patches near the eye, nearest first.
    /// </summary>
    List<FoliageRenderer.RayGrassPatch> _patches = [];

    /// <summary>
    /// Worker output buffer swapped into <see cref="_patches"/> on completion of <see cref="_gatherJob"/>.
    /// </summary>
    List<FoliageRenderer.RayGrassPatch> _gatherInto = [];

    /// <summary>
    /// Reusable render-thread grass snapshot for background <see cref="FoliageRenderer.RunRayGrass"/> tasks.
    /// </summary>
    readonly FoliageRenderer.RayGrassSnapshot _gatherSnapshot = new();

    /// <summary>
    /// Reusable distance sorter for background <see cref="FoliageRenderer.RunRayGrass"/> tasks.
    /// </summary>
    readonly KeySort<float, FoliageRenderer.RayGrassPatch> _gatherSort = new();

    /// <summary>
    /// Background patch gather/sort job in flight (null when idle).
    /// </summary>
    Task<(int CellX, int CellZ, float Range, int Stamp, int DropVersion, long Serial)>? _gatherJob;

    /// <summary>
    /// Monotonic generation incremented on <see cref="Release"/> to discard any in-flight gather from before reset.
    /// </summary>
    long _gatherSerial;

    /// <summary>
    /// Last <see cref="FoliageRenderer.RayGrassDropVersion"/> observed for immediate re-gather when grass buffers are dropped.
    /// </summary>
    int _patchDropVersion = -1;

    /// <summary>
    /// The patches in this frame's scene, with their sprites and how far they still stand below the ground.
    /// </summary>
    readonly List<(Entry Entry, uint Sprite, float Sunk, uint Coverage)> _shown = [];

    /// <summary>
    /// This frame's expansions: the patch, its entry, the blades and cards, the sway (a length of 0: at rest), whether its structure is built
    /// (else refitted) after them, and the page's masks.
    /// </summary>
    readonly List<(FoliageRenderer.RayGrassPatch Patch, Entry Entry, int Blades, int Cards, Vector4 Sway, bool Build, InteriorMaskCut[] Cuts)>
        _jobs = [];

    /// <summary>
    /// The masks that may hold a card of the page being placed.
    /// </summary>
    readonly List<InteriorMaskCut> _pageCuts = [];

    /// <summary>
    /// The expansion kernel and its pipeline (made on first use).
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) _expand;

    /// <summary>
    /// The index buffer every patch shares (<see cref="TracedGrass.CardIndices"/>).
    /// </summary>
    MTLBuffer _indices;

    /// <summary>
    /// Bytes the entries' structures and vertices hold.
    /// </summary>
    long _bytes;

    /// <summary>
    /// The memory allowance for this update's grass patches.
    /// </summary>
    long _budget = TracedGrass.MaxBytes;

    /// <summary>
    /// The allowance's share left by the memory guard, which takes the grass structures' memory before it shortens any range (made on the first
    /// update).
    /// </summary>
    VramGuard.Yielder? _yielder;

    /// <summary>
    /// This update's number, how far the pages are traced, the tallest blade traced and the eye.
    /// </summary>
    long _frame;

    /// <summary>
    /// See <see cref="_frame"/>.
    /// </summary>
    float _range = TracedGrass.MinRange, _tallest;

    /// <summary>
    /// Cached gather key for <see cref="_patches"/> so <see cref="FoliageRenderer.RayGrass"/> only re-scans and sorts when the snapped cell,
    /// range, grass/texture stamp or rising-page state changes.
    /// </summary>
    int _patchCellX, _patchCellZ, _patchStamp;

    /// <summary>
    /// Last frame <see cref="GatherPatches"/> checked <see cref="FoliageRenderer.RayGrassStamp"/>.
    /// </summary>
    long _patchStampFrame = long.MinValue;

    /// <summary>
    /// See <see cref="_patchCellX"/>.
    /// </summary>
    float _patchRange;

    /// <summary>
    /// See <see cref="_patchCellX"/>.
    /// </summary>
    bool _patchesValid;

    /// <summary>
    /// Reusable list for O(N log N) farthest-entry eviction in <see cref="MakeRoom"/>.
    /// </summary>
    readonly List<(float DistSq, object Key, Entry Entry)> _evictable = [];

    /// <summary>
    /// See <see cref="_frame"/>.
    /// </summary>
    Vector3 _eye;

    /// <summary>
    /// A patch's structure and the vertices it is built over.
    /// </summary>
    sealed class Entry : IDisposable
    {
        /// <summary>
        /// The bottom level (null until built), its descriptor and, when it sways, its refit scratch.
        /// </summary>
        public MTLAccelerationStructure? Structure;

        /// <summary>
        /// See <see cref="Structure"/>.
        /// </summary>
        public MTLPrimitiveAccelerationStructureDescriptor Descriptor;

        /// <summary>
        /// See <see cref="Structure"/>.
        /// </summary>
        public MTLBuffer RefitScratch;

        /// <summary>
        /// The cards' corners, relative to <see cref="Corner"/>.
        /// </summary>
        public required MTLBuffer Vertices;

        /// <summary>
        /// The cards' geometry over <see cref="Vertices"/>.
        /// </summary>
        public required MTLAccelerationStructureTriangleGeometryDescriptor Geometry;

        /// <summary>
        /// The patch's record for the hit shaders (its sprite set each frame).
        /// </summary>
        public required GeometryRecord Record;

        /// <summary>
        /// The page's corner, the blades built over, the hash of the masks built with, whether it can be refitted (the patch sways).
        /// </summary>
        public required Vector3 Corner;

        /// <summary>
        /// See <see cref="Corner"/>.
        /// </summary>
        public required int Blades, CutHash;

        /// <summary>
        /// See <see cref="Corner"/>.
        /// </summary>
        public required bool Updatable;

        /// <summary>
        /// The update it was built in and last shown in.
        /// </summary>
        public long Built, LastUsed;

        /// <summary>
        /// The bytes it holds.
        /// </summary>
        public long Bytes => (long)Vertices.Length + (Structure is { } s ? (long)s.Size : 0);

        /// <summary>
        /// Releases the structure, its descriptors, its scratch and the vertices.
        /// </summary>
        public void Dispose()
        {
            Structure?.Dispose();
            if (Descriptor.NativePtr != IntPtr.Zero) Descriptor.Dispose();
            Geometry.Dispose();
            if (RefitScratch.NativePtr != IntPtr.Zero) RefitScratch.Dispose();
            Vertices.Dispose();
        }
    }

    #endregion

    #region Update

    /// <summary>
    /// The mask kernel's grass constants (<see cref="TracedGrass.RayParamsFor"/>; zero while nothing is traced).
    /// </summary>
    public Vector4 RayParams => _shown.Count == 0 ? default : TracedGrass.RayParamsFor(_reach, _tallest);

    /// <summary>
    /// The distance of the nearest patch of the frame without a structure (<see cref="float.MaxValue"/>: every one has its own).
    /// </summary>
    float _untraced = float.MaxValue;

    /// <summary>
    /// How far grass is traced in fact (<see cref="TracedGrass.ReachTowards"/>).
    /// </summary>
    float _reach = TracedGrass.MinRange;

    /// <summary>
    /// True when this update swayed a structure (the scene's top level is built again over it).
    /// </summary>
    public bool Moved { get; private set; }

    /// <summary>
    /// The patches near the eye shown: built when due and in budget (a built one whose blades or masks changed built again), the near ones' cards
    /// swayed and their structures refitted; the kernel first, then <paramref name="builds"/>. Returns the weighted BLAS build cost spent.
    /// </summary>
    public int Update(MetalBuilds builds, FoliageRenderer foliage, Vector3 eye, IReadOnlyList<InteriorMaskCut> cuts, float reach,
        int maxBuilds = TracedGrass.MaxBuilds, int maxBuildCost = TracedGrass.MaxBuildTriangles, bool allowUrgentOne = true)
    {
        _frame++;
        maxBuilds = Math.Clamp(maxBuilds, 0, TracedGrass.MaxBuilds);
        maxBuildCost = Math.Max(maxBuildCost, 0);
        _range = Math.Max(reach, TracedGrass.MinRange);
        _eye = eye;
        _yielder ??= new(() => _bytes);
        _yielder.Follow(foliage.Guard);
        _budget = TracedGrass.BudgetFor(ctx.VideoMemoryBudget, _yielder.Share);
        _reach = TracedGrass.ReachTowards(_reach, _range, _untraced);
        MakeRoom(-1);
        GatherPatches(foliage, eye);
        _shown.Clear();
        _jobs.Clear();
        _tallest = 0;

        int buildCost = ShowPatches(foliage, cuts, maxBuilds, maxBuildCost, allowUrgentOne);
        Moved = _jobs.Count > 0;
        if (Moved) ExpandAndFit(builds, foliage);
        Evict();
        return buildCost;
    }

    /// <summary>
    /// Refreshes <see cref="_patches"/> on <see cref="TracedGrass.GridSnap"/> cells (padded by <see cref="TracedGrass.GridPad"/>) via a background
    /// snapshot/sort task whenever the cell, range, or grass stamp changes (throttled on <c>stamp</c>-only changes inside the same cell).
    /// </summary>
    void GatherPatches(FoliageRenderer foliage, Vector3 eye)
    {
        if (_gatherJob is { IsCompleted: true })
        {
            var done = _gatherJob.Result;
            _gatherJob = null;
            if (done.Serial == _gatherSerial)
            {
                (_patches, _gatherInto) = (_gatherInto, _patches);
                (_patchCellX, _patchCellZ, _patchRange, _patchStamp, _patchDropVersion, _patchesValid) =
                    (done.CellX, done.CellZ, done.Range, done.Stamp, done.DropVersion, true);
                _patchStampFrame = _frame;
            }
        }
        if (_gatherJob is not null) return;

        int cellX = (int)MathF.Floor(eye.X / TracedGrass.GridSnap), cellZ = (int)MathF.Floor(eye.Z / TracedGrass.GridSnap);
        int dropVersion = foliage.RayGrassDropVersion;
        bool sameCellAndRange = _patchesValid && cellX == _patchCellX && cellZ == _patchCellZ && _range == _patchRange
            && dropVersion == _patchDropVersion;
        if (sameCellAndRange && _frame - _patchStampFrame < TracedGrass.StampCooldownFrames)
            return;

        var snappedEye = TracedGrass.GatherEye(cellX, cellZ, eye.Y);
        int stamp = foliage.RayGrassStamp(snappedEye, _range + TracedGrass.GridPad);
        _patchStampFrame = _frame;
        if (sameCellAndRange && stamp == _patchStamp)
            return;

        foliage.PrepareRayGrass(snappedEye, _range, TracedGrass.GridPad, _gatherSnapshot);
        var snapshot = _gatherSnapshot;
        var into = _gatherInto;
        var sort = _gatherSort;
        float range = _range;
        long serial = _gatherSerial;
        _gatherJob = Task.Run(() =>
        {
            FoliageRenderer.RunRayGrass(snapshot, into, sort);
            return (cellX, cellZ, range, stamp, dropVersion, serial);
        });
        if (_patchesValid) return;

        var first = _gatherJob.Result;
        _gatherJob = null;
        (_patches, _gatherInto) = (_gatherInto, _patches);
        (_patchCellX, _patchCellZ, _patchRange, _patchStamp, _patchDropVersion, _patchesValid) =
            (first.CellX, first.CellZ, first.Range, first.Stamp, first.DropVersion, true);
    }

    /// <summary>
    /// Each patch of the frame shown, a job for each built or swayed.
    /// </summary>
    int ShowPatches(FoliageRenderer foliage, IReadOnlyList<InteriorMaskCut> cuts, int maxBuilds, int maxBuildCost, bool allowUrgentOne)
    {
        int builds = 0, buildCost = 0, swayTriangles = 0;
        _untraced = float.MaxValue;
        float phase = foliage.RayGrassPhase;
        float farthest = _entries.Count < _patches.Count
            ? TracedGrass.FarthestResident(_entries, static e => e.Corner, _patchCellX, _patchCellZ, _patchRange)
            : float.MaxValue;

        foreach (var patch in _patches)
        {
            if (patch.Key is FoliageGrassBuffer { Dropped: true }) continue;
            bool exhausted = TracedGrass.BuildsExhausted(builds, maxBuilds, buildCost, maxBuildCost, allowUrgentOne);
            if (_shown.Count >= TracedGrass.MaxInstances || patch.Distance > farthest && exhausted)
            {
                _untraced = MathF.Min(_untraced, patch.Distance);
                break;
            }

            bool pending = exhausted && patch.Key is FoliageGrassBuffer { EverTraced: false };
            var entry = pending ? null : Current(patch, cuts, phase, maxBuilds, maxBuildCost, allowUrgentOne, ref builds, ref buildCost);
            if (entry is null)
            {
                _untraced = MathF.Min(_untraced, patch.Distance);
                continue;
            }

            _shown.Add((entry, patch.Sprite, patch.Sunk, patch.Coverage));
            _tallest = MathF.Max(_tallest, patch.Size.W);

            int cards = patch.Cross ? 2 : 1, swayCost = entry.Blades * cards * 2;
            int swayLimit = Math.Max(150_000, TracedGrass.MaxSwayTriangles - buildCost * 3);
            bool swayable = TracedGrass.Sways(patch, _eye) && entry.Updatable && entry.Built != _frame
                && entry.Blades == Math.Min(patch.Blades, TracedGrass.MaxBlades);
            if (!swayable || swayTriangles + swayCost > swayLimit) continue;

            swayTriangles += swayCost;
            var sway = new Vector4(patch.Sway, phase, FoliageRenderer.RayGrassFrequency, 0);
            _jobs.Add((patch, entry, entry.Blades, cards, sway, false, _pageCuts.Count == 0 ? [] : [.. _pageCuts]));
        }
        return buildCost;
    }

    /// <summary>
    /// The patch's entry: its own when its blades and masks are those it was built over, else a new one queued to be built when the frame's budget
    /// allows (the old one, or none, until then).
    /// </summary>
    Entry? Current(in FoliageRenderer.RayGrassPatch patch, IReadOnlyList<InteriorMaskCut> cuts, float phase, int maxBuilds, int maxBuildCost,
        bool allowUrgentOne, ref int builds, ref int buildCost)
    {
        int blades = Math.Min(patch.Blades, TracedGrass.MaxBlades);
        int hash = TracedGrass.CollectCuts(patch, cuts, _pageCuts);
        bool have = _entries.TryGetValue(patch.Key, out var entry);

        // As in TracedGrass.Current, protect the fallback from MakeRoom until the replacement is certain.
        if (have) entry!.LastUsed = _frame;

        // A patch come within the sway's reach is built again to be refittable.
        if (have && entry!.Blades == blades && entry.CutHash == hash && (entry.Updatable || !TracedGrass.Sways(patch, _eye)))
            return entry;

        int cards = patch.Cross ? 2 : 1, newTriangles = blades * cards * 2;
        int cost = TracedGrass.BuildCostFor(newTriangles, TracedGrass.Sways(in patch, _eye));
        if (builds >= maxBuilds || (buildCost + cost > maxBuildCost && !(allowUrgentOne && builds == 0))) return entry;
        if (_bytes >= _budget && !MakeRoom(patch.Distance)) return entry;

        builds++;
        buildCost += cost;
        if (have) Drop(patch.Key, entry!);

        var made = NewEntry(patch, blades, cards, hash);
        _entries[patch.Key] = made;
        if (patch.Key is FoliageGrassBuffer buffer) buffer.EverTraced = true;
        var sway = made.Updatable ? new Vector4(patch.Sway, phase, FoliageRenderer.RayGrassFrequency, 0) : default;
        _jobs.Add((patch, made, blades, cards, sway, true, [.. _pageCuts]));
        return made;
    }

    /// <summary>
    /// Reaps any entries orphaned by the grass store, then drops the farthest structures no nearer patch asked for this update in a single
    /// O(N log N) pass until memory is under <see cref="_budget"/>.
    /// </summary>
    bool MakeRoom(float distance)
    {
        foreach (var key in _entries.Keys.Where(k => k is FoliageGrassBuffer b && b.Dropped).ToList())
            Drop(key, _entries[key]);
        if (_bytes < _budget) return true;

        _evictable.Clear();
        float farSq = distance >= 0f ? distance * distance : -1f;
        foreach (var (key, e) in _entries)
        {
            if (e.LastUsed == _frame) continue;

            float dx = e.Corner.X - _eye.X, dz = e.Corner.Z - _eye.Z;
            float dSq = dx * dx + dz * dz;
            if (dSq > farSq) _evictable.Add((dSq, key, e));
        }

        _evictable.Sort(static (a, b) => b.DistSq.CompareTo(a.DistSq));
        for (int i = 0; i < _evictable.Count && _bytes >= _budget; i++)
            Drop(_evictable[i].Key, _evictable[i].Entry);

        return _bytes < _budget;
    }

    /// <summary>
    /// A vertex buffer for the patch's cards, its geometry and record (the structure is built after the kernel fills it).
    /// </summary>
    Entry NewEntry(in FoliageRenderer.RayGrassPatch patch, int blades, int cards, int hash)
    {
        EnsureIndices();
        int quads = blades * cards;
        ulong vertexBytes = (ulong)Math.Max(quads, 1) * TracedGrass.VerticesPerQuad * 12;
        var vertices = ctx.Device.NewBuffer(vertexBytes, MTLResourceOptions.ResourceStorageModePrivate);
        vertices.Label = (NSString)"metal traced grass vertices";
        var geometry = new MTLAccelerationStructureTriangleGeometryDescriptor
        {
            VertexBuffer = vertices,
            VertexStride = 12,
            VertexFormat = MTLAttributeFormat.Float3,
            IndexBuffer = _indices,
            IndexType = MTLIndexType.UInt32,
            TriangleCount = (ulong)quads * 2,
            Opaque = false,
        };
        var record = new GeometryRecord
        {
            Vertices = vertices.GpuAddress, Indices = _indices.GpuAddress, Stride = 12, Kind = GeometryRecord.Grass,
            AlphaThreshold = TracedGrass.SpriteThreshold,
        };
        var entry = new Entry
        {
            Vertices = vertices, Geometry = geometry, Record = record, Corner = patch.Corner, Blades = blades, CutHash = hash,
            Updatable = TracedGrass.Sways(patch, _eye), Built = _frame, LastUsed = _frame,
        };
        _bytes += entry.Bytes;
        return entry;
    }

    #endregion

    #region Kernel and structures

    /// <summary>
    /// The expansion kernel over every job, then each job's structure built or refitted (after the frame's other bottom levels).
    /// </summary>
    void ExpandAndFit(MetalBuilds builds, FoliageRenderer foliage)
    {
        builds.End();
        Expand(foliage);
        foreach (var job in _jobs)
        {
            var entry = job.Entry;
            if (job.Build) Build(builds, entry);
            else builds.Refit(entry.Structure!.Value, entry.Descriptor, entry.RefitScratch);
        }
    }

    /// <summary>
    /// The kernel once a job (<see cref="TracedGrass.Expand"/>: the arena's blades into the job's vertices, the page's masks cut away), the arena
    /// and the targets made resident.
    /// </summary>
    void Expand(FoliageRenderer foliage)
    {
        _expand = _expand.Program is null ? MakeExpand() : _expand;
        var (arena, _) = foliage.RayGrassBlades;
        var cmd = (MetalCommandList)ctx.BeginNative("traced grass");
        cmd.BindPipeline(_expand.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(ctx.BufferAt(arena), 0, 0);
        foreach (var (patch, entry, blades, cards, sway, _, cuts) in _jobs)
        {
            _pageCuts.Clear();
            _pageCuts.AddRange(cuts);
            var parameters = TracedGrass.ExpandParams(patch, blades, cards, sway, _pageCuts);
            var constants = ctx.Frame.AllocateConstants((ulong)sizeof(TracedGrass.Params), 256);
            *(TracedGrass.Params*)constants.Pointer = parameters;
            e.SetBuffer(entry.Vertices, 0, 1);
            e.SetBuffer(ctx.BufferAt(constants.Handle), constants.Offset, 2);
            cmd.Dispatch((uint)((blades + 63) / 64));
        }

        cmd.EndCompute();
        ctx.EndNative(cmd);
    }

    /// <summary>
    /// The structure of <paramref name="entry"/>: refittable when the patch sways, else built for fast rays (the old one after the frames in flight).
    /// </summary>
    void Build(MetalBuilds builds, Entry entry)
    {
        _bytes -= entry.Bytes;
        if (entry.Updatable)
            (entry.Structure, entry.Descriptor, entry.RefitScratch) = builds.Refittable("metal traced grass", [entry.Geometry]);
        else entry.Structure = builds.Bottom("metal traced grass", [entry.Geometry]);
        entry.Built = _frame;
        _bytes += entry.Bytes;
    }

    /// <summary>
    /// The expansion kernel.
    /// </summary>
    (MetalProgram, GpuComputePipeline) MakeExpand()
    {
        var shaders = (MetalShaders)ctx.Shaders;
        var program = shaders.ComputeDiscrete(TracedGrass.Expand, "metal traced grass");
        return (shaders.Backend(program), ctx.Pipelines.Get(new ComputePipelineDesc(program, "metal traced grass")));
    }

    /// <summary>
    /// The card indices every patch shares (two triangles a card over its corners in order).
    /// </summary>
    void EnsureIndices()
    {
        if (_indices.NativePtr != IntPtr.Zero) return;

        var list = TracedGrass.CardIndices();
        _indices = ctx.Device.NewBuffer((ulong)list.Length * 4, MTLResourceOptions.ResourceStorageModeShared);
        _indices.Label = (NSString)"metal traced grass indices";
        list.AsSpan().CopyTo(new Span<uint>((void*)_indices.Contents, list.Length));
    }

    #endregion

    #region Scene

    /// <summary>
    /// The shown patches' instances (relative to <paramref name="origin"/>, at their corners) and records, with this frame's sprites (a texture can
    /// move in the table): cut-outs, so not opaque.
    /// </summary>
    public void Emit(Action<MetalBottomLevel, Matrix4x4, byte, uint> add, List<GeometryRecord> records, Vector3 origin, int maxInstances,
        int maxRecords, Func<int> instances, uint options)
    {
        foreach (var (entry, sprite, sunk, coverage) in _shown)
        {
            if (entry.Structure is not { } structure) continue;
            if (instances() >= maxInstances || records.Count >= maxRecords) break;

            var record = entry.Record;
            record.AlphaTexture = sprite;
            record.Texture = coverage;
            var level = new MetalBottomLevel(structure, [record], [], [structure.NativePtr, entry.Vertices.NativePtr, _indices.NativePtr], []);
            add(level, Matrix4x4.CreateTranslation(entry.Corner - origin - new Vector3(0, sunk, 0)), TracedSunShaders.Grass, options);
            records.Add(record);
        }
    }

    /// <summary>
    /// The traced grass went off: its structures go (the kernel and the indices stay).
    /// </summary>
    public void Release()
    {
        _gatherSerial++;
        if (_gatherJob is not null)
        {
            _gatherJob.Wait();
            _gatherJob = null;
        }
        _patchesValid = false;
        _patches.Clear();
        _shown.Clear();
        foreach (var key in _entries.Keys.ToArray()) Drop(key, _entries[key]);
    }

    /// <summary>
    /// A line for the log.
    /// </summary>
    public string Describe() => $"{_entries.Count} grass structures ({_bytes >> 20} MB), {_shown.Count} traced";

    /// <summary>
    /// Drops entries orphaned by the grass store or unused for more than <see cref="TracedGrass.KeepFrames"/> updates.
    /// </summary>
    void Evict()
    {
        foreach (var key in _entries.Where(e => (e.Key is FoliageGrassBuffer b && b.Dropped)
            || _frame - e.Value.LastUsed > TracedGrass.KeepFrames).Select(e => e.Key).ToList())
            Drop(key, _entries[key]);
    }

    /// <summary>
    /// An entry's structure and vertices go (after the frames in flight).
    /// </summary>
    void Drop(object key, Entry entry)
    {
        _bytes -= entry.Bytes;
        ctx.DeferDelete(entry.Dispose);
        _entries.Remove(key);
    }

    /// <summary>
    /// Releases the structures and the indices.
    /// </summary>
    public void Dispose()
    {
        Release();
        _yielder?.Dispose();
        if (_indices.NativePtr != IntPtr.Zero) ctx.DeferDelete(_indices.Dispose);
    }

    #endregion
}
