using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;
using SharpMetal.Foundation;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// The Metal traced scene (docs/render-gi.md "Metal"): what <see cref="GiScene"/> puts in Vulkan's, in Metal structures. The fine and coarse
/// terrain grids, the objects within <see cref="GiScene.ProbeRange"/> with their parts' textures, emitters and interior bits, and the foliage block,
/// each instance relative to <see cref="Origin"/> under <see cref="TracedSunShaders"/>' masks, its user ID its first <see cref="GeometryRecord"/>
/// (the shaders' custom index). The top level's user-ID instances index this frame's bottom levels.
/// Render thread only.
/// </summary>
internal sealed unsafe class MetalGiScene : IDisposable
{
    #region Scene

    /// <summary>
    /// The most instances and geometry records of a frame (<see cref="GiScene"/>'s).
    /// </summary>
    const int MaxInstances = GiScene.MaxInstances, MaxRecords = GiScene.MaxRecords;

    /// <summary>
    /// The bytes of a user-ID instance descriptor (<c>MTLAccelerationStructureUserIDInstanceDescriptor</c>).
    /// </summary>
    const int InstanceBytes = 68;

    /// <summary>
    /// The origin follows the eye in 64-unit steps once it is this far away; the objects are those round the eye snapped to this grid.
    /// </summary>
    const float OriginSlack = 1024, SelectionSnap = 128;

    /// <summary>
    /// The most bottom levels built in a frame; a structure unused this many updates is dropped.
    /// </summary>
    const int MaxBuildsPerFrame = 32, LiveBuildsPerFrame = 4, KeepFrames = 600;

    /// <summary>
    /// Shared per-frame GPU BLAS build cost budget (weighted triangle-equivalents across terrain, objects, foliage, grass, and characters).
    /// </summary>
    const int FrameBlasCostBudget = 65_000;

    /// <summary>
    /// The foliage the probes see: at least this radius (aligned with <see cref="FoliageSizes.LargeFrom"/>), within this range.
    /// </summary>
    const float FoliageMinSize = FoliageSizes.LargeFrom, FoliageRange = 4000;

    /// <summary>
    /// The top level is built again this many updates after its last build even when its instances are the same.
    /// </summary>
    const int TopRebuildEvery = 300;

    /// <summary>
    /// <c>MTLAccelerationStructureInstanceOptions</c>: no facing culling, opaque. Metal's default winding already takes a mesh's outward side (and
    /// the terrain grid's top) as the front, as Vulkan does: with its counter-clockwise option every object's outside was a back face to the
    /// probes, dark and counted as inside (the dark patches on a roof), and the grid was culled from above (**Verified**, ray statistics).
    /// </summary>
    const uint NoCulling = 1, Opaque = 4, NotOpaque = 8;

    /// <summary>
    /// The small foliage the traced sun adds: from this radius, at most this many instances (<see cref="GiScene"/>'s).
    /// </summary>
    const float SmallFoliageMinSize = 0.5f;

    /// <summary>
    /// See <see cref="SmallFoliageMinSize"/>.
    /// </summary>
    const int SmallFoliageInstances = 10000;

    /// <summary>
    /// The instances kept for the foliage block.
    /// </summary>
    const int FoliageReserve = 32768;

    /// <summary>
    /// The objects' share of the instances: the rest is the foliage's, small foliage included.
    /// </summary>
    const int ObjectInstances = MaxInstances - FoliageReserve - SmallFoliageInstances - TracedCharacters.MaxCharacters - TracedGrass.MaxInstances;

    /// <summary>
    /// True while the sun is traced: the scene holds the casters too (the objects to <see cref="Range"/>, the small foliage, the cut parts' maps).
    /// </summary>
    public bool Casters { get; set; }

    /// <summary>
    /// True while the characters' gathered light wants the characters in the scene (they are there with <see cref="Casters"/> too).
    /// </summary>
    public bool Characters { get; set; }

    /// <summary>
    /// How far the objects are traced while <see cref="Casters"/> (the shadows' range; at least the probes').
    /// </summary>
    public float Range { get; set; } = GiScene.ProbeRange;

    /// <summary>
    /// The frame's lens: pixels per radian at the render height (small casters count by their size on screen).
    /// </summary>
    public float PixelsPerRadian { get; set; } = 1080 / (2 * MathF.Tan(Data.World.KenshiCamera.FieldOfView / 2));

    /// <summary>
    /// The angle a small caster's bounds must span (<see cref="GiScene.CasterPixels"/> pixels at the frame's lens).
    /// </summary>
    float CasterAngle => 3f / (2 * MathF.Max(PixelsPerRadian, 1));

    /// <summary>
    /// The backend.
    /// </summary>
    readonly MetalContext _ctx;

    /// <summary>
    /// This frame's builds.
    /// </summary>
    readonly MetalBuilds _builds;

    /// <summary>
    /// The fine grid (512² quads 8 apart along the smooth ground) and the coarse one (256² quads 160 apart), as Vulkan's.
    /// </summary>
    readonly MetalTerrainGrid[] _terrain;

    /// <summary>
    /// The objects' and the foliage's bottom levels by mesh.
    /// </summary>
    readonly Dictionary<object, MetalBottomLevel> _meshes = [];

    /// <summary>
    /// Per frame slot: the instance descriptors, the records, the top level and its scratch, what it was built over.
    /// </summary>
    readonly Slot[] _slots;

    /// <summary>
    /// This frame's instance descriptors and records.
    /// </summary>
    readonly List<Instance> _instances = [];

    /// <summary>
    /// See <see cref="_instances"/>.
    /// </summary>
    readonly List<GeometryRecord> _records = [];

    /// <summary>
    /// What this frame's instances reach by address, once each.
    /// </summary>
    readonly HashSet<nint> _resident = [];

    /// <summary>
    /// This frame's bottom levels in the order the instances index them, and each one's index.
    /// </summary>
    readonly List<MTLAccelerationStructure> _bottoms = [];

    /// <summary>
    /// See <see cref="_bottoms"/>.
    /// </summary>
    readonly Dictionary<nint, uint> _bottomIndex = [];

    /// <summary>
    /// The update count.
    /// </summary>
    long _frame;

    /// <summary>
    /// Remaining weighted BLAS build cost for the current frame, prior frame's character BLAS cost, and whether any BLAS built this frame.
    /// </summary>
    int _blasCostRemaining, _lastCharacterBlasCost;

    /// <summary>
    /// See <see cref="_blasCostRemaining"/>.
    /// </summary>
    bool _blasBuiltAny;

    /// <summary>
    /// Whether <see cref="Origin"/> was placed.
    /// </summary>
    bool _originSet;

    /// <summary>
    /// The traced scene's origin: instances are placed relative to it (the shaders trace from <c>world - origin</c>).
    /// </summary>
    public Vector3 Origin { get; private set; }

    /// <summary>
    /// This frame's top level (null before the first build).
    /// </summary>
    public MTLAccelerationStructure? Top { get; private set; }

    /// <summary>
    /// This frame's geometry records and their count.
    /// </summary>
    public MTLBuffer Records => _slots[_ctx.Frame.Slot].Records;

    /// <summary>
    /// What a trace of this frame reaches by address (bottom levels, the records' vertex and index buffers).
    /// </summary>
    public nint[] Resident { get; private set; } = [];

    /// <summary>
    /// The instances in this frame's top level.
    /// </summary>
    public int InstanceCount { get; private set; }

    /// <summary>
    /// A hash of this frame's terrain (its tiles' instances and records): equal while no tile was added, dropped or rebuilt and the origin held, so
    /// the sun map's cache of the ground holds (<see cref="TracedSunCache"/>).
    /// </summary>
    public ulong GroundHash { get; private set; }

    /// <summary>
    /// The still solids of each update compared with the last's, for the sun map's cache (noted while the sun is traced).
    /// </summary>
    public TracedSunChanges SunChanges { get; } = new();

    /// <summary>
    /// The foliage instances in this frame's top level.
    /// </summary>
    public int FoliageInstances { get; private set; }

    /// <summary>
    /// Makes the terrain grids and the slots' buffers and top levels (sized for <see cref="MaxInstances"/>).
    /// </summary>
    public MetalGiScene(MetalContext ctx)
    {
        _ctx = ctx;
        _builds = new MetalBuilds(ctx);
        var fine = new MetalTerrainGrid(ctx, "metal gi terrain fine", TracedSunShaders.FineTerrainCells, 8);
        var mid = new MetalTerrainGrid(ctx, "metal gi terrain mid", TracedSunShaders.MidTerrainCells, TracedSunShaders.MidTerrainSpacing,
            slack: 1f / 6f);
        _terrain = [fine, mid, new MetalTerrainGrid(ctx, "metal gi terrain coarse", TracedSunShaders.CoarseTerrainCells,
            TracedSunShaders.CoarseTerrainSpacing, mid)];
        _slots = new Slot[MetalContext.FrameRingDepth];
        for (int i = 0; i < _slots.Length; i++) _slots[i] = new Slot(ctx);
    }

    /// <summary>
    /// This frame's scene for <paramref name="eye"/>: the terrain grids, the objects and foliage near it (new bottom levels within the frame's budget),
    /// and the slot's top level when its instances changed.
    /// </summary>
    public void Update(Vector3 eye, HeightSnapshot heights, WorldObjectRenderer? objects, FoliageRenderer? foliage, WorldLamps? lamps,
        Characters.CharacterRenderer? characters, Vector3? focus = null)
    {
        _frame++;
        _blasBuiltAny = false;
        _blasCostRemaining = _frame <= 2 ? int.MaxValue / 4
            : Math.Max(TerrainTiles.TileBuildCost, FrameBlasCostBudget - _lastCharacterBlasCost);
        FoliageLodParams = (foliage?.RayLodParams ?? default) with { Z = Terrain.RockSmoothing.RayDeviation };
        _builds.Begin();
        MoveOrigin(eye);
        _instances.Clear();
        _records.Clear();
        _resident.Clear();
        _bottoms.Clear();
        _bottomIndex.Clear();

        AddTerrain(eye, heights);
        GroundHash = HashGround();
        if (objects is not null) AddObjects(eye, objects, lamps);
        if (foliage is not null) AddFoliageBlock(eye, focus, foliage);
        SunChanges.Finish();
        UpdateGrass(eye, foliage);
        UpdateCharacters(eye, characters);
        Evict();

        var slot = _slots[_ctx.Frame.Slot];
        CollectionsMarshal.AsSpan(_records).CopyTo(new Span<GeometryRecord>((void*)slot.Records.Contents, MaxRecords));
        BuildTop(slot);
        _builds.End();

        Top = slot.Top;
        Resident = [.. _resident];
        InstanceCount = _instances.Count;
    }

    /// <summary>
    /// The origin follows the eye in 64-unit steps, once it is <see cref="OriginSlack"/> away (the instances then stay the same while the eye walks).
    /// </summary>
    void MoveOrigin(Vector3 eye)
    {
        var d = Vector3.Abs(eye - Origin);
        if (_originSet && MathF.Max(d.X, MathF.Max(d.Y, d.Z)) <= OriginSlack) return;

        Origin = new Vector3(MathF.Round(eye.X / 64) * 64, MathF.Round(eye.Y / 64) * 64, MathF.Round(eye.Z / 64) * 64);
        _originSet = true;
    }

    /// <summary>
    /// The terrain grids' instances, each grid updated first: culled from below (a ray from under the ground passes up through it).
    /// </summary>
    void AddTerrain(Vector3 eye, HeightSnapshot heights)
    {
        foreach (var grid in _terrain)
        {
            grid.Update(_builds, eye, heights);
            if (grid.Built)
            {
                _movedFrame = _frame;
                _blasBuiltAny = true;
                _blasCostRemaining = Math.Max(0, _blasCostRemaining - TerrainTiles.TileBuildCost);
            }
            if (grid.Bottom is not { } bottom) continue;

            var mask = grid.Mask;
            Add(bottom, Matrix4x4.CreateTranslation(grid.Centre - Origin), mask, Opaque);
            _records.Add(bottom.Records[0]);
        }
    }

    /// <summary>
    /// Reused buffer for <see cref="WorldObjectRenderer.RayInstances"/>.
    /// </summary>
    readonly List<ObjectStreamer.Instance> _nearObjects = [];

    /// <summary>
    /// Reused sort buffer for <see cref="AddObjects"/> when object candidates exceed <see cref="ObjectInstances"/>.
    /// </summary>
    readonly List<(ObjectStreamer.Instance Instance, float Key)> _sortedObjects = [];

    /// <summary>
    /// The objects within <see cref="GiScene.ProbeRange"/> of the eye snapped to <see cref="SelectionSnap"/>, while instances and records last.
    /// </summary>
    void AddObjects(Vector3 eye, WorldObjectRenderer objects, WorldLamps? lamps)
    {
        var snapped = new Vector3(MathF.Round(eye.X / SelectionSnap), MathF.Round(eye.Y / SelectionSnap), MathF.Round(eye.Z / SelectionSnap))
            * SelectionSnap;

        float range = Casters ? MathF.Max(Range, GiScene.ProbeRange) : GiScene.ProbeRange;
        objects.RayInstances(snapped, range + SelectionSnap * 0.87f, _nearObjects);
        if (_nearObjects.Count > ObjectInstances)
        {
            _sortedObjects.Clear();
            foreach (var inst in _nearObjects)
            {
                float surfaceDist = MathF.Max(Vector3.Distance(inst.Centre, snapped) - inst.Radius, 0f);
                float key = surfaceDist <= GiScene.ProbeRange + SelectionSnap ? surfaceDist * 1e-6f : surfaceDist / MathF.Max(inst.Radius, 1f);
                _sortedObjects.Add((inst, key));
            }
            _sortedObjects.Sort(static (a, b) => a.Key.CompareTo(b.Key));
            foreach (var (inst, _) in _sortedObjects)
                if (!TryAddMetalObject(inst, objects, lamps)) break;
            return;
        }

        foreach (var inst in _nearObjects)
            if (!TryAddMetalObject(inst, objects, lamps)) break;
    }

    /// <summary>
    /// Adds one object instance to the Metal scene while instances and records remain; false when full.
    /// </summary>
    bool TryAddMetalObject(ObjectStreamer.Instance inst, WorldObjectRenderer objects, WorldLamps? lamps)
    {
        if (_instances.Count >= ObjectInstances) return false;

        var entry = ObjectEntry(inst.Gpu!);
        if (entry is null) return true;
        if (_records.Count + entry.Records.Length > MaxRecords) return false;

        entry.LastUsed = _frame;
        AddObject(inst, entry, objects, lamps);
        return true;
    }

    /// <summary>
    /// An object's instance and its parts' records with this frame's textures, emitter and interior bits; a part cut by its map makes the instance
    /// report candidates.
    /// </summary>
    void AddObject(ObjectStreamer.Instance inst, MetalBottomLevel entry, WorldObjectRenderer objects, WorldLamps? lamps)
    {
        var world = inst.Transform;
        world.Translation -= Origin;
        uint first = (uint)_records.Count;
        bool hidden = objects.RayHidden(inst);
        uint interior = (objects.RayInterior(inst) ? 1u : 0u) | (hidden ? 2u : 0u);
        uint emitter = lamps?.Emitter(inst.Placed.PlacementId) ?? 0;
        bool cut = false;

        for (int k = 0; k < entry.Records.Length; k++)
        {
            var record = entry.Records[k];
            record.Texture = objects.RayTexture(inst.Materials!, entry.Parts[k]);
            record.Emitter = emitter;
            record.Interior = interior;
            (record.SunMap, record.SunCut) = objects.RayCut(inst.Materials!, entry.Parts[k]);
            cut |= record.SunCut > 0;
            _records.Add(record);
        }

        // Cut-out and floor-view-hidden instances report candidates so sun and lamp queries can test or skip them without forcing every visible caster non-opaque.
        Add(entry, world, TracedSunShaders.Objects, cut || hidden ? NoCulling | NotOpaque : NoCulling, first);
        if (Casters) NoteStill(entry, (int)first, inst.Centre, inst.Radius);
    }

    /// <summary>
    /// The last instance, of <paramref name="bottom"/> with its records from <paramref name="first"/> on, among the sun map's still solids
    /// (<see cref="SunChanges"/>): its descriptor without its first record and its structure's place in the list (which move as the list does), its
    /// structure, and its records.
    /// </summary>
    void NoteStill(MetalBottomLevel bottom, int first, Vector3 centre, float radius)
    {
        var i = _instances[^1];
        (i.UserId, i.Structure) = (0, 0);
        ulong placement = TracedSunCache.Mix(TracedSunCache.Seed, MemoryMarshal.AsBytes(new ReadOnlySpan<Instance>(in i)));
        placement = (placement ^ (ulong)bottom.Structure.NativePtr) * 1099511628211;
        var records = CollectionsMarshal.AsSpan(_records)[first..];
        SunChanges.Note(TracedSunChanges.Key(placement, records), centre, radius);
    }

    /// <summary>
    /// The mesh's bottom level, built now when the frame's budget allows (null: not yet, or nothing to trace).
    /// </summary>
    MetalBottomLevel? ObjectEntry(GpuObjectMesh gpu)
    {
        int level = Math.Clamp(gpu.MinLevel, 0, Math.Max(gpu.LevelCount - 1, 0));
        var source = gpu.Manual.Length > level && gpu.Manual[level] is { } manual ? manual : gpu;
        int sourceLevel = ReferenceEquals(source, gpu) ? level : 0;

        if (_meshes.TryGetValue(gpu, out var entry))
        {
            if (BuiltFrom(entry, source)) return entry;

            Drop(gpu, entry);
        }

        int meshBudget = _frame <= 2 ? MaxBuildsPerFrame : LiveBuildsPerFrame;
        if (_builds.Count >= meshBudget) return null;

        return BuildObject(gpu, source, sourceLevel);
    }

    /// <summary>
    /// A mesh's bottom level from <paramref name="source"/>'s parts at <paramref name="level"/>, a record per part.
    /// </summary>
    MetalBottomLevel? BuildObject(GpuObjectMesh gpu, GpuObjectMesh source, int level)
    {
        var geometries = new List<MTLAccelerationStructureTriangleGeometryDescriptor>();
        var records = new List<GeometryRecord>();
        var parts = new List<int>();
        var resident = new List<nint>();
        int triangles = 0;

        for (int p = 0; p < source.Parts.Count; p++)
        {
            var part = source.Parts[p];
            if (part.Count.Length <= level || part.Count[level] < 3) continue;

            int partTris = part.Count[level] / 3;
            triangles += partTris;
            var vertices = _ctx.BufferAt(part.Vertices.Handle);
            var indices = _ctx.BufferAt(part.Indices.Handle);
            ulong offset = (ulong)part.Offset[level] * 4;
            geometries.Add(Geometry(vertices, (ulong)part.Stride, indices, offset, partTris, opaque: true));
            records.Add(new GeometryRecord
            {
                Vertices = vertices.GpuAddress, Indices = indices.GpuAddress + offset, Stride = (uint)part.Stride, Kind = GeometryRecord.Object,
            });
            parts.Add(p);
            resident.Add(vertices.NativePtr);
            resident.Add(indices.NativePtr);
        }

        int cost = triangles * 2 + geometries.Count * 2_500;
        if (_frame > 2 && _blasBuiltAny && cost > _blasCostRemaining)
        {
            foreach (var g in geometries) g.Dispose();
            return null;
        }
        var sources = source.Parts.Select(p => (object)p.Vertices).Prepend(source).ToArray();
        var built = Keep(gpu, "metal gi object", geometries, records, parts, resident, sources);
        if (built is not null)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - cost);
        }
        return built;
    }

    /// <summary>
    /// Builds <paramref name="geometries"/> into a bottom level kept under <paramref name="key"/>; null when there are none.
    /// </summary>
    MetalBottomLevel? Keep(object key, string name, List<MTLAccelerationStructureTriangleGeometryDescriptor> geometries, List<GeometryRecord> records,
        List<int> parts, List<nint> resident, object[] sources)
    {
        if (geometries.Count == 0) return null;

        var structure = _builds.Bottom(name, geometries);
        foreach (var g in geometries) g.Dispose();
        resident.Insert(0, structure.NativePtr);
        var entry = new MetalBottomLevel(structure, [.. records], [.. parts], [.. resident.Distinct()], []) { Sources = sources, LastUsed = _frame };
        _meshes[key] = entry;
        return entry;
    }

    /// <summary>
    /// A triangle geometry: positions at the start of each vertex of <paramref name="vertices"/>, 32-bit indices from <paramref name="indexOffset"/>.
    /// </summary>
    static MTLAccelerationStructureTriangleGeometryDescriptor Geometry(MTLBuffer vertices, ulong stride, MTLBuffer indices, ulong indexOffset,
        int triangles, bool opaque) => new()
    {
        VertexBuffer = vertices,
        VertexStride = stride,
        VertexFormat = MTLAttributeFormat.Float3,
        IndexBuffer = indices,
        IndexBufferOffset = indexOffset,
        IndexType = MTLIndexType.UInt32,
        TriangleCount = (ulong)triangles,
        Opaque = opaque,
    };

    /// <summary>
    /// Whether <paramref name="entry"/> was built from <paramref name="source"/> and its current parts' vertex buffers.
    /// </summary>
    static bool BuiltFrom(MetalBottomLevel entry, GpuObjectMesh source)
    {
        var s = entry.Sources;
        if (s.Length != source.Parts.Count + 1 || !ReferenceEquals(s[0], source)) return false;

        for (int i = 0; i < source.Parts.Count; i++)
            if (!ReferenceEquals(s[i + 1], source.Parts[i].Vertices)) return false;

        return true;
    }

    /// <summary>
    /// An instance of <paramref name="bottom"/> placed by <paramref name="world"/> (relative to the origin), its first record
    /// <paramref name="firstRecord"/> (the current count when omitted), and what it reaches made resident.
    /// </summary>
    void Add(MetalBottomLevel bottom, in Matrix4x4 world, byte mask, uint options, uint? firstRecord = null)
    {
        if (!_bottomIndex.TryGetValue(bottom.Structure.NativePtr, out uint index))
        {
            index = (uint)_bottoms.Count;
            _bottomIndex[bottom.Structure.NativePtr] = index;
            _bottoms.Add(bottom.Structure);
        }

        _instances.Add(Instance.Of(world, options, mask, firstRecord ?? (uint)_records.Count, index));
        foreach (var r in bottom.Resident) _resident.Add(r);
    }

    #endregion

    #region Foliage block

    /// <summary>
    /// The fewest updates between two gatherings that only newly resident plants ask for.
    /// </summary>
    const int AppearRebuildFrames = 15;

    /// <summary>
    /// The foliage block: rebuilt now and then (the foliage does not move), not every frame (the walk over every zone is not cheap).
    /// </summary>
    readonly List<(MetalBottomLevel Entry, Matrix4x4 World, FoliageRayMesh Mesh, byte Mask, Vector4 Sphere)> _foliage = [];

    /// <summary>
    /// The unique foliage meshes referenced by <see cref="_foliage"/>, checked each frame for buffer disposal without global invalidations.
    /// </summary>
    readonly HashSet<FoliageRayMesh> _foliageMeshes = [];

    /// <summary>
    /// The candidates of a rebuild.
    /// </summary>
    readonly List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> _rayFoliage = [];

    /// <summary>
    /// The small foliage candidates collected alongside <see cref="_rayFoliage"/> in a single zone scan.
    /// </summary>
    readonly List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> _raySmallFoliage = [];

    /// <summary>
    /// The eye, update and residency stamp the block was gathered at, and whether every mesh had its structure.
    /// </summary>
    (Vector3 Eye, long Frame, ulong Stamp, bool Complete) _foliageState = (default, long.MinValue / 2, 0, false);

    /// <summary>
    /// Whether the block was gathered with <see cref="Casters"/>, the caster angle its small foliage was chosen with, and its range.
    /// </summary>
    (bool Casters, float Angle, float Range) _foliageCasters;

    /// <summary>
    /// Anchors the foliage gather centre to <paramref name="focus"/> clamped within <see cref="Data.World.KenshiCamera.MaxDistance"/> of
    /// <paramref name="eye"/>.
    /// </summary>
    static Vector3 FoliageAnchor(Vector3 eye, Vector3? focus, out float gap)
    {
        if (focus is not { } target)
        {
            gap = 0f;
            return eye;
        }

        float dist = Vector3.Distance(eye, target);
        if (dist > Data.World.KenshiCamera.MaxDistance)
        {
            gap = Data.World.KenshiCamera.MaxDistance;
            return eye + (target - eye) * (Data.World.KenshiCamera.MaxDistance / dist);
        }

        gap = dist;
        return target;
    }

    /// <summary>
    /// How far the anchor may move from where the block was gathered for <paramref name="gatherRange"/> before it is gathered again; small
    /// foliage is gathered as seen from anywhere that close (<see cref="GiScene"/>'s travel slack, without its commit cells).
    /// </summary>
    static float FoliageMoveLimitFor(float gatherRange) => MathF.Min(2048f, MathF.Max(512f, gatherRange * 0.12f));

    /// <summary>
    /// Clamped foliage gather distance for <paramref name="casters"/> and <paramref name="range"/>, capped to <paramref name="foliage"/>'s actual
    /// draw reach so fog view-distance changes never trigger spurious rebuilds.
    /// </summary>
    static float FoliageGatherRange(bool casters, float range, FoliageRenderer foliage) =>
        MathF.Min(casters ? MathF.Max(FoliageRange, range) : FoliageRange, MathF.Max(foliage.FarReach, FoliageRange));

    /// <summary>
    /// Whether any GPU buffer backing a mesh in <see cref="_foliage"/> has been disposed.
    /// </summary>
    bool HasDisposedFoliage()
    {
        foreach (var mesh in _foliageMeshes)
            if (!mesh.IsAlive) return true;
        return false;
    }

    /// <summary>
    /// Whether a structure the cached foliage block still names is no longer in <see cref="_meshes"/>.
    /// </summary>
    bool HasMissingFoliageStructures()
    {
        foreach (var mesh in _foliageMeshes)
            if (!_meshes.ContainsKey(mesh.Key)) return true;
        return false;
    }

    /// <summary>
    /// The foliage block's instances, with this frame's textures in their records (rebuilt when stale: on the first update, when the eye moved past
    /// the hysteresis threshold, when a mesh in the block was unloaded, when plants in range became resident, soon after a block that lacked meshes).
    /// </summary>
    void AddFoliageBlock(Vector3 eye, Vector3? focus, FoliageRenderer foliage)
    {
        var anchor = FoliageAnchor(eye, focus, out float anchorGap);
        var s = _foliageState;
        float gatherRange = FoliageGatherRange(Casters, Range, foliage);
        float moveLimit = FoliageMoveLimitFor(_foliageCasters.Range);
        bool stale = s.Frame < 0
            || MathF.Abs(gatherRange - _foliageCasters.Range) > MathF.Max(1000f, 0.10f * _foliageCasters.Range)
            || Vector3.DistanceSquared(anchor, s.Eye) > moveLimit * moveLimit
            || HasDisposedFoliage() || HasMissingFoliageStructures() || !s.Complete && _frame - s.Frame >= 2 || _foliageCasters.Casters != Casters
            || _frame - s.Frame >= AppearRebuildFrames && foliage.RayStamp(s.Eye, _foliageCasters.Range) != s.Stamp
            || Casters && MathF.Abs(CasterAngle - _foliageCasters.Angle) > 0.15f * _foliageCasters.Angle;
        if (stale) RebuildFoliage(anchor, anchorGap, foliage);

        foreach (var mesh in _foliageMeshes) foliage.RefreshRayTextures(mesh);

        int count = 0;
        foreach (var (entry, world, mesh, mask, sphere) in _foliage)
        {
            if (_instances.Count >= MaxInstances || _records.Count + entry.Records.Length > MaxRecords) break;

            entry.LastUsed = _frame;
            AddFoliage(entry, world, mesh, mask);
            if (Casters) NoteStill(entry, _records.Count - entry.Records.Length, new Vector3(sphere.X, sphere.Y, sphere.Z), sphere.W);
            count++;
        }

        FoliageInstances = count;
    }

    /// <summary>
    /// One foliage instance and its records with this frame's textures (refreshed once per unique mesh in <see cref="AddFoliageBlock"/>).
    /// </summary>
    void AddFoliage(MetalBottomLevel entry, Matrix4x4 world, FoliageRayMesh mesh, byte mask)
    {
        uint first = (uint)_records.Count;

        for (int k = 0; k < entry.Records.Length; k++)
        {
            var record = entry.Records[k];
            (record.Texture, record.AlphaTexture) = mesh.Textures[entry.Parts[k]];
            _records.Add(record);
        }

        world.Translation -= Origin;
        Add(entry, world, mask, NoCulling, first);
    }

    /// <summary>
    /// Trees, bushes and rocks big enough to matter for the probes, nearest first while the budget lasts.
    /// </summary>
    void RebuildFoliage(Vector3 anchor, float anchorGap, FoliageRenderer foliage)
    {
        bool sortTop = !_foliageState.Complete;
        int extra = sortTop ? 2048 : 0;
        _foliage.Clear();
        _foliageMeshes.Clear();
        _rayFoliage.Clear();

        // The traced sun's trees reach as far as its shadows (clamped to draw reach), nearest first while the budget lasts; the probes' rays are shorter than either.
        float range = FoliageGatherRange(Casters, Range, foliage);
        ulong stamp = foliage.RayStamp(anchor, range);
        _raySmallFoliage.Clear();
        if (Casters)
        {
            foliage.RayInstancesPair(anchor, range, FoliageMinSize, SmallFoliageMinSize, CasterAngle,
                _rayFoliage, FoliageReserve + extra, _raySmallFoliage, SmallFoliageInstances + extra, FoliageMoveLimitFor(range) + anchorGap, sortTop);
        }
        else foliage.RayInstances(anchor, range, FoliageMinSize, _rayFoliage, limit: FoliageReserve + extra, sortTop: sortTop);

        bool complete = GatherFoliage(_rayFoliage, TracedSunShaders.Foliage, FoliageReserve);

        // The foliage the probes leave out, for the sun alone (a bush casts a shadow as a tree does): the largest on screen first.
        if (Casters) complete &= GatherFoliage(_raySmallFoliage, TracedSunShaders.SmallFoliage, FoliageReserve + SmallFoliageInstances);

        _foliageState = (anchor, _frame, stamp, complete);
        _foliageCasters = (Casters, CasterAngle, range);
    }

    /// <summary>
    /// The candidates of <paramref name="source"/> into the block under <paramref name="mask"/> while it holds fewer than <paramref name="room"/>;
    /// false when a mesh's structure was not built yet.
    /// </summary>
    bool GatherFoliage(List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> source, byte mask, int room)
    {
        bool complete = true;

        foreach (var (mesh, transform, _, sphere, _) in source)
        {
            if (_foliage.Count >= room) break;

            var entry = FoliageEntry(mesh);
            if (entry is null)
            {
                complete = false;
                continue;
            }

            var world = transform;
            world.M14 = 0;
            _foliageMeshes.Add(mesh);
            _foliage.Add((entry, world, mesh, mask, sphere));
        }

        return complete;
    }

    /// <summary>
    /// A foliage mesh's bottom level (its key is the resident mesh, which a reload replaces); cut-out parts (leaves) are not opaque: the trace tests
    /// their alpha at each candidate hit.
    /// </summary>
    MetalBottomLevel? FoliageEntry(FoliageRayMesh mesh)
    {
        if (_meshes.TryGetValue(mesh.Key, out var entry)) return entry;
        int meshBudget = _frame <= 2 ? MaxBuildsPerFrame : LiveBuildsPerFrame;
        if (_builds.Count >= meshBudget) return null;

        var geometries = new List<MTLAccelerationStructureTriangleGeometryDescriptor>();
        var records = new List<GeometryRecord>();
        var parts = new List<int>();
        var resident = new List<nint>();
        int triangles = 0;

        for (int p = 0; p < mesh.Parts.Length; p++)
        {
            var part = mesh.Parts[p];
            if (part.IndexCount < 3) continue;

            int partTris = part.IndexCount / 3;
            triangles += partTris;
            var vertices = _ctx.BufferAt(part.Vertices.Handle);
            var indices = _ctx.BufferAt(part.Indices.Handle);
            ulong first = (ulong)part.FirstIndex * 4;
            geometries.Add(Geometry(vertices, GpuVertex.ObjectSize, indices, first, partTris, part.AlphaThreshold <= 0));
            records.Add(new GeometryRecord
            {
                Vertices = vertices.GpuAddress, Indices = indices.GpuAddress + first, Stride = GpuVertex.ObjectSize, AlphaThreshold = part.AlphaThreshold,
                Kind = mesh.Rock ? GeometryRecord.Terrain : GeometryRecord.Foliage,
            });
            parts.Add(p);
            resident.Add(vertices.NativePtr);
            resident.Add(indices.NativePtr);
        }

        int cost = triangles * 2 + geometries.Count * 2_500;
        if (_frame > 2 && _blasBuiltAny && cost > _blasCostRemaining)
        {
            foreach (var g in geometries) g.Dispose();
            return null;
        }
        var built = Keep(mesh.Key, "metal gi foliage", geometries, records, parts, resident, [mesh.Key]);
        if (built is not null)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - cost);
        }
        return built;
    }

    #endregion

    #region Grass

    /// <summary>
    /// How far from the eye the grass is traced (<see cref="TracedGrass"/>): where the traced sun's share ends, set before <see cref="Update"/>.
    /// </summary>
    public float GrassReach { get; set; } = TracedGrass.MinRange;

    /// <summary>
    /// Whether the traced sun sees grass at all (<c>PostOptions.TracedGrass</c>; with the casters).
    /// </summary>
    public bool GrassShadows { get; set; }

    /// <summary>
    /// The drawn interior masks' boxes: the grass in them casts nothing.
    /// </summary>
    public IReadOnlyList<InteriorMaskCut> InteriorCuts { get; set; } = [];

    /// <summary>
    /// The traced sun's grass (made the first frame that traces it).
    /// </summary>
    MetalTracedGrass? _grass;

    /// <summary>
    /// The mask kernel's grass constants (<see cref="TracedGrass.RayParams"/>; zero without traced grass).
    /// </summary>
    public Vector4 GrassRayParams => Casters && GrassShadows && _grass is not null ? _grass.RayParams : default;

    /// <summary>
    /// The foliage's generated levels as the traced sun's rays take them (<see cref="FoliageRenderer.RayLodParams"/>), from the last
    /// <see cref="Update"/>.
    /// </summary>
    public Vector4 FoliageLodParams { get; private set; }

    /// <summary>
    /// The fine terrain grid's square relative to the traced origin (<c>Square</c>; the mask's <c>fine</c>): the coarse grid counts from where a ray
    /// leaves it.
    /// </summary>
    public Vector4 FineTerrainSquare => _terrain[0].Square(Origin);

    /// <summary>
    /// The middle terrain grid's square relative to the traced origin (the mask's <c>mid</c>).
    /// </summary>
    public Vector4 MidTerrainSquare => _terrain[1].Square(Origin);

    /// <summary>
    /// The grass near the eye while the scene holds the casters and the grass's shadows are on: built and swayed, its instances after the foliage
    /// (cut-outs); dropped otherwise.
    /// </summary>
    void UpdateGrass(Vector3 eye, FoliageRenderer? foliage)
    {
        if (!Casters || !GrassShadows || foliage is null)
        {
            _grass?.Release();
            return;
        }

        _grass ??= new MetalTracedGrass(_ctx);
        int grassCostBudget = _frame <= 2 ? TracedGrass.MaxBuildTriangles : _blasCostRemaining;
        int grassCountBudget = _frame <= 2 ? TracedGrass.MaxBuilds
            : Math.Clamp(_blasCostRemaining / 6000 + (!_blasBuiltAny ? 1 : 0), 0, TracedGrass.MaxBuilds);
        int spent = _grass.Update(_builds, foliage, eye, InteriorCuts, GrassReach, grassCountBudget, grassCostBudget,
            allowUrgentOne: !_blasBuiltAny);
        if (spent > 0)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - spent);
        }
        _grass.Emit((level, world, mask, options) => Add(level, world, mask, options), _records, Origin, MaxInstances, MaxRecords,
            () => _instances.Count, NoCulling | NotOpaque);
    }

    #endregion

    #region Characters

    /// <summary>
    /// The characters the traced sun, the lamps and the characters' light see (made the first time they are wanted).
    /// </summary>
    MetalTracedCharacters? _people;

    /// <summary>
    /// The characters in the scene, when it holds them (their gathered light's jobs).
    /// </summary>
    internal MetalTracedCharacters? People => _people;

    /// <summary>
    /// How many characters the scene holds this frame.
    /// </summary>
    public int CharactersShown => _people?.Shown ?? 0;

    /// <summary>
    /// What moves in the scene, as the spheres it fits in: the characters (the Metal scene holds no moving objects).
    /// </summary>
    public void CollectMovers(List<(Vector3 Centre, float Radius)> into) => _people?.CollectSpheres(into);

    /// <summary>
    /// The characters while the scene holds the casters or <see cref="Characters"/>: skinned, their structures refitted, their instances last;
    /// dropped otherwise.
    /// </summary>
    void UpdateCharacters(Vector3 eye, Characters.CharacterRenderer? characters)
    {
        if (!(Casters || Characters) || characters is null)
        {
            _people?.Release();
            _lastCharacterBlasCost = 0;
            return;
        }

        _people ??= new MetalTracedCharacters(_ctx);
        _people.Update(_builds, characters, eye, Range, CasterAngle);
        _lastCharacterBlasCost = _people.Shown > 0
            ? Math.Min(_people.Shown * 1_500 + (_people.Moved ? 8_000 : 0), 45_000)
            : 0;
        _people.Emit((level, world, mask, options) => Add(level, world, mask, options), _records, Origin, MaxInstances, MaxRecords,
            () => _instances.Count);
    }

    #endregion

    #region Top level

    /// <summary>
    /// Last frame in which a character or swaying grass bottom-level structure moved, so every frame-ring slot's top level rebuilds at least once
    /// after any motion rather than reusing stale bounds on alternate slots.
    /// </summary>
    long _movedFrame = -1;

    /// <summary>
    /// The slot's top level over this frame's instances, built again only when they differ from its last build's (or every
    /// <see cref="TopRebuildEvery"/> updates).
    /// </summary>
    void BuildTop(Slot slot)
    {
        if ((_people?.Moved ?? false) || (_grass?.Moved ?? false)) _movedFrame = _frame;
        var bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_instances));
        bool unchanged = slot.Built is { } built && built.Length == bytes.Length && bytes.SequenceEqual(built)
            && SameBottoms(slot.BuiltBottoms);
        bool same = unchanged && _frame - slot.BuiltFrame < TopRebuildEvery && slot.BuiltFrame >= _movedFrame;
        if (same) return;

        bytes.CopyTo(new Span<byte>((void*)slot.Instances.Contents, MaxInstances * InstanceBytes));

        // The matrix layout stays unset: column major is its default, and macOS 14 lacks the setter (an unrecognised selector).
        var descriptor = new MTLInstanceAccelerationStructureDescriptor
        {
            InstanceCount = (ulong)_instances.Count,
            InstanceDescriptorBuffer = slot.Instances,
            InstanceDescriptorStride = InstanceBytes,
            InstanceDescriptorType = MTLAccelerationStructureInstanceDescriptorType.UserID,
            InstancedAccelerationStructures = MetalBuilds.ArrayOf(_bottoms.Select(b => b.NativePtr)),
            Usage = MTLAccelerationStructureUsage.PreferFastIntersection,
        };
        _builds.Top(slot.Top, descriptor, slot.Scratch);
        descriptor.Dispose();   // it holds every bottom level it lists: one never released kept the dropped ones allocated
        slot.Built = bytes.ToArray();
        RememberBottoms(ref slot.BuiltBottoms);
        slot.BuiltFrame = _frame;
    }

    /// <summary>
    /// Whether <paramref name="built"/> holds the same bottom-level handles as <see cref="_bottoms"/> in the same order.
    /// </summary>
    bool SameBottoms(nint[]? built)
    {
        if (built is null || built.Length != _bottoms.Count) return false;

        for (int i = 0; i < built.Length; i++)
            if (built[i] != _bottoms[i].NativePtr) return false;

        return true;
    }

    /// <summary>
    /// Copies this frame's bottom-level handles into <paramref name="built"/> so later frames detect any replaced structure at the same index.
    /// </summary>
    void RememberBottoms(ref nint[]? built)
    {
        if (built is null || built.Length != _bottoms.Count) built = new nint[_bottoms.Count];

        for (int i = 0; i < _bottoms.Count; i++) built[i] = _bottoms[i].NativePtr;
    }

    /// <summary>
    /// <see cref="GroundHash"/> over the instances and records so far: the terrain's, which come first.
    /// </summary>
    ulong HashGround()
    {
        var hash = TracedSunCache.Mix(TracedSunCache.Seed, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_instances)));
        return TracedSunCache.MixRecords(hash, CollectionsMarshal.AsSpan(_records));
    }

    /// <summary>
    /// A user-ID instance descriptor (<c>MTLAccelerationStructureUserIDInstanceDescriptor</c>, 68 bytes): the transform as four columns of three
    /// floats, the options, the mask, the intersection function offset, the bottom level's index and the user ID.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Instance
    {
        /// <summary>
        /// The transform's columns.
        /// </summary>
        public fixed float Transform[12];

        /// <summary>
        /// The options, the mask, the intersection function table offset, the bottom level's index and the user ID (the instance's first record).
        /// </summary>
        public uint Options, Mask, FunctionOffset, Structure, UserId;

        /// <summary>
        /// An instance of <paramref name="structure"/> placed by <paramref name="m"/> (a row-vector matrix: its rows are Metal's columns).
        /// </summary>
        public static Instance Of(in Matrix4x4 m, uint options, byte mask, uint userId, uint structure)
        {
            var i = new Instance { Options = options, Mask = mask, UserId = userId, Structure = structure };
            ReadOnlySpan<float> t = [m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43];
            for (int k = 0; k < 12; k++) i.Transform[k] = t[k];

            return i;
        }
    }

    /// <summary>
    /// A frame slot's buffers and top level.
    /// </summary>
    sealed class Slot : IDisposable
    {
        /// <summary>
        /// The instance descriptors and the records (shared memory, written by the CPU for this slot's frame).
        /// </summary>
        public readonly MTLBuffer Instances, Records;

        /// <summary>
        /// The top level (sized for every instance) and its build scratch.
        /// </summary>
        public readonly MTLAccelerationStructure Top;

        /// <summary>
        /// See <see cref="Top"/>.
        /// </summary>
        public readonly MTLBuffer Scratch;

        /// <summary>
        /// The instances the top level was last built over, and the update.
        /// </summary>
        public byte[]? Built;

        /// <summary>
        /// The bottom-level handles the top level was last built over, in index order.
        /// </summary>
        public nint[]? BuiltBottoms;

        /// <summary>
        /// See <see cref="Built"/>.
        /// </summary>
        public long BuiltFrame;

        /// <summary>
        /// Makes the buffers and a top level sized for <see cref="MaxInstances"/>.
        /// </summary>
        public Slot(MetalContext ctx)
        {
            Instances = ctx.Device.NewBuffer((ulong)(MaxInstances * InstanceBytes), MTLResourceOptions.ResourceStorageModeShared);
            Records = ctx.Device.NewBuffer((ulong)(MaxRecords * GeometryRecord.Size), MTLResourceOptions.ResourceStorageModeShared);
            Instances.Label = (NSString)"metal gi instances";
            Records.Label = (NSString)"metal gi records";
            var sizing = new MTLInstanceAccelerationStructureDescriptor
            {
                InstanceCount = MaxInstances,
                InstanceDescriptorBuffer = Instances,
                InstanceDescriptorStride = InstanceBytes,
                InstanceDescriptorType = MTLAccelerationStructureInstanceDescriptorType.UserID,
                Usage = MTLAccelerationStructureUsage.PreferFastIntersection,
            };
            var sizes = ctx.Device.AccelerationStructureSizes(sizing);
            sizing.Dispose();
            Top = ctx.Device.NewAccelerationStructure(sizes.accelerationStructureSize);
            Top.Label = (NSString)"metal gi top";
            Scratch = ctx.Device.NewBuffer(Math.Max(sizes.buildScratchBufferSize, 1), MTLResourceOptions.ResourceStorageModePrivate);
        }

        /// <summary>
        /// Releases the buffers and the top level.
        /// </summary>
        public void Dispose()
        {
            Instances.Dispose();
            Records.Dispose();
            Top.Dispose();
            Scratch.Dispose();
        }
    }

    #endregion

    #region Eviction

    /// <summary>
    /// Drops the structures not in the scene for <see cref="KeepFrames"/> updates (after the frames in flight). A structure the cached foliage
    /// block still names stays, even on frames that leave the world foliage out.
    /// </summary>
    void Evict()
    {
        var held = new HashSet<MetalBottomLevel>();
        foreach (var item in _foliage) held.Add(item.Entry);

        var stale = _meshes.Where(e => _frame - e.Value.LastUsed > KeepFrames && !held.Contains(e.Value)).Select(e => e.Key).ToList();
        foreach (var key in stale) Drop(key, _meshes[key]);
    }

    /// <summary>
    /// Forgets <paramref name="entry"/> and frees it after the frames in flight.
    /// </summary>
    void Drop(object key, MetalBottomLevel entry)
    {
        _movedFrame = _frame;
        _meshes.Remove(key);
        _ctx.DeferDelete(entry.Dispose);
    }

    /// <summary>
    /// A line describing the scene, for the log.
    /// </summary>
    public string Describe() =>
        $"{InstanceCount} instances ({FoliageInstances} foliage), {_meshes.Count} structures ({_builds.Bytes / (1024 * 1024)} MB built), "
        + $"terrain {string.Join(" + ", _terrain.Select(t => t.Describe()))}{(_people is { } p ? ", " + p.Describe() : "")}"
        + (_grass is { } g ? ", " + g.Describe() : "");

    /// <summary>
    /// Frees the grids, the structures and the slots.
    /// </summary>
    public void Dispose()
    {
        foreach (var t in _terrain) t.Dispose();
        _people?.Dispose();
        _grass?.Dispose();
        foreach (var e in _meshes.Values) e.Dispose();
        _meshes.Clear();
        foreach (var s in _slots) s.Dispose();
    }

    #endregion
}
