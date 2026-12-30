using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// What ragdolls fall onto in the world: the terrain heightmap, and the collision of the buildings and map features
/// (<see cref="ZoneGeometryGatherer.RagdollTriangles"/>), gathered per zone on a worker the first time the zone is asked to load (<see cref="ZoneRead"/>)
/// or a ragdoll moves near it and kept in 32-unit cells (<see cref="RagdollPhysics"/>' tiles) as coordinate columns (<see cref="ZoneCells"/>).
/// Until a zone is gathered its buildings are reported not ready, and the tile asks again. A <see cref="Synchronous"/> geometry gathers on the
/// asking thread instead, so what the world reads never depends on a worker's timing (docs/simulation.md "Threading": determinism runs use
/// synchronous services).
/// </summary>
public sealed class RagdollGeometry : IRagdollEnvironment, IDisposable
{
    /// <summary>
    /// Gathers (a zone's buildings, roofs, features or foliage) kept at most besides the requested and loaded zones' (<see cref="HoldZones"/>); the
    /// least recently asked for goes first (engine choice).
    /// </summary>
    const int MaxZones = 32;

    /// <summary>
    /// How far a building's collision may reach from its placement (the navmesh gatherer's reach).
    /// </summary>
    const float Reach = 600;

    /// <summary>
    /// What a zone's gather holds: the buildings' triangles, the roof groups', the exterior map features' (<see cref="Features"/>), or the foliage
    /// collision's (asked for by a mod's bodies only, <see cref="Foliage"/>).
    /// </summary>
    enum Kind
    {
        /// <summary>
        /// <see cref="ZoneGeometryGatherer.RagdollTriangles"/>.
        /// </summary>
        Buildings,
        /// <summary>
        /// <see cref="ZoneGeometryGatherer.RoofTriangles"/>.
        /// </summary>
        Roofs,
        /// <summary>
        /// <see cref="ZoneGeometryGatherer.FoliageTriangles"/>.
        /// </summary>
        Foliage,
        /// <summary>
        /// <see cref="ZoneGeometryGatherer.CutterPosts"/>.
        /// </summary>
        CutterPosts,
        /// <summary>
        /// <see cref="ZoneGeometryGatherer.FeatureTriangles"/> (collision group 14: rocks, cliffs, statues, bridges).
        /// </summary>
        Features,
        /// <summary>
        /// <see cref="ZoneGeometryGatherer.WalkableFoliageTriangles"/> (collision group 14: walkable foliage and resource rocks).
        /// </summary>
        WalkableFoliage,
    }

    /// <summary>
    /// The gathers a requested zone waits for before it loads (<see cref="ZoneRead"/>): its buildings, map features, foliage and group-14 walkable
    /// foliage.
    /// </summary>
    static readonly Kind[] ReadKinds = [Kind.Buildings, Kind.Features, Kind.Foliage, Kind.WalkableFoliage];

    /// <summary>
    /// Gathers the zones' building, feature and foliage collision (the navmesh's foliage left out); used under <see cref="_gatherLock"/>.
    /// </summary>
    readonly ZoneGeometryGatherer _gatherer;
    /// <summary>
    /// One cached zone gather and when it was last asked for (a tick of <see cref="_clock"/>), kept together so reads stay lock-free without a
    /// second dictionary write on every ask.
    /// </summary>
    sealed class ZoneEntry(Task<ZoneCells> task, long lastUsed)
    {
        /// <summary>
        /// The gather task; replaced under <see cref="_gatherLock"/> when a run-time building change gathers the zone again.
        /// </summary>
        public Task<ZoneCells> Task = task;
        /// <summary>
        /// The <see cref="_clock"/> tick when this zone was last asked for.
        /// </summary>
        public long LastUsed = lastUsed;

        /// <summary>
        /// An eviction removed this entry. A ray holding its cells looks up the zone afresh on its next piece.
        /// </summary>
        public volatile bool Evicted;
    }

    /// <summary>
    /// Each zone's gathered triangles by 32-unit cell, buildings, roofs and foliage apart, as the task of a worker's gather; replaced once a
    /// run-time building change is gathered again (<see cref="Regather"/>), dropped by <see cref="Evict"/>.
    /// </summary>
    readonly ConcurrentDictionary<(ZoneCoordinate Zone, Kind Kind), ZoneEntry> _zones = new();
    /// <summary>
    /// One gather at a time: the gatherer is not thread-safe.
    /// </summary>
    readonly object _gatherLock = new();
    /// <summary>
    /// The gatherer's output before it is filed into cells, kept between gathers (used under <see cref="_gatherLock"/>).
    /// </summary>
    readonly List<Vector3> _gathered = [];
    /// <summary>
    /// This thread's points behind <see cref="RunVisitor{TVisitor}"/>.
    /// </summary>
    [ThreadStatic]
    static Vector3[]? s_points;
    /// <summary>
    /// Counts the asks; the newest has the highest number.
    /// </summary>
    long _clock;
    /// <summary>
    /// The buildings placed at run time, whose changes gather the zones they touch again; null: none.
    /// </summary>
    readonly NavRuntimeBuildings? _runtime;

    /// <summary>
    /// Guards <see cref="_clearSeen"/> and queueing of clear-triggered re-gathers so concurrent readers never observe an updated snapshot before
    /// re-gathers are queued.
    /// </summary>
    readonly object _clearGate = new();

    /// <summary>
    /// The <see cref="MapKind.Clear"/> patches last seen when gathering cached cells.
    /// </summary>
    MapPatches _clearSeen = MapPatches.Empty(MapKind.Clear);
    /// <summary>
    /// The counter behind <see cref="Generation"/>, bumped each time a run-time building change's triangles are in.
    /// </summary>
    int _generation;
    /// <summary>
    /// The requested and loaded zones (<see cref="HoldZones"/>), which <see cref="Evict"/> leaves; replaced whole, never changed in place.
    /// </summary>
    volatile HashSet<ZoneCoordinate> _held = [];
    /// <summary>
    /// 1 when <see cref="Evict"/> has work to look at: a zone was added, the loaded zones changed, or the last eviction left a zone still being
    /// gathered. Without it every collision ask counted the dictionary under all its locks.
    /// </summary>
    int _evictDue = 1;

    /// <summary>
    /// How long <see cref="EvictSoon"/> waits, in ms. A look goes through every zone, and while players spread out a zone starts or finishes
    /// gathering several times a tick.
    /// </summary>
    const int EvictDelayMs = 500;

    /// <summary>
    /// 1 while a wait of <see cref="EvictSoon"/> runs.
    /// </summary>
    int _evictQueued;

    /// <summary>
    /// Set by <see cref="Dispose"/> under <see cref="_gatherLock"/>: a gather again still queued then does nothing.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// The terrain bodies land on.
    /// </summary>
    readonly RagdollGround _ground;

    /// <summary>
    /// Whether a zone is gathered on the thread that first asks for it, and a run-time building change at once, rather than on a worker: no zone is
    /// ever reported not ready, so the sight rays, shots and zone loading read the same collision on every run (the headless probes).
    /// </summary>
    public bool Synchronous { get; }

    /// <param name="terrainHeight">
    /// The simulation's ground height, used only where the full heightmap cannot be opened: it is the coarse world grid away from the loaded area.
    /// </param>
    /// <param name="runtime">
    /// The buildings placed at run time (built, bought or ruined houses), which the zones' collision includes as the navmesh does; a change drops the
    /// zone's gathered collision and bumps <see cref="Generation"/>.
    /// </param>
    /// <param name="synchronous">
    /// <see cref="Synchronous"/>.
    /// </param>
    public RagdollGeometry(GameInstall install, GameDatabase db, WorldLevelData levels, Func<float, float, float> terrainHeight,
        NavRuntimeBuildings? runtime = null, bool synchronous = false)
    {
        Synchronous = synchronous;
        _gatherer = new ZoneGeometryGatherer(install, db, levels, CollisionCache.For(install), runtime) { IncludeFoliage = false };
        this._runtime = runtime;
        if (runtime is not null) runtime.Changed += Changed;

        _ground = new RagdollGround(install, terrainHeight);
    }

    /// <inheritdoc/>
    public int Generation => Volatile.Read(ref _generation);

    /// <inheritdoc/>
    public int GroundGeneration => _ground.Generation;

    /// <summary>
    /// Gathers a changed zone again (every kind: a player's town also clears foliage), its old triangles answering until the new ones are in: a
    /// loaded zone never loses its collision, as the original's scene keeps a loaded zone's shapes while a new building's are made.
    /// </summary>
    void Changed(ZoneCoordinate zone)
    {
        Regather((zone, Kind.Buildings));
        Regather((zone, Kind.Roofs));
        Regather((zone, Kind.Foliage));
        Regather((zone, Kind.WalkableFoliage));
        Regather((zone, Kind.CutterPosts));
    }

    /// <summary>
    /// Gathers one kept zone's triangles again on a worker and puts them in place of the old ones, then bumps <see cref="Generation"/>; a zone not
    /// asked for yet is left to its first gather. The swap is made under the gather lock, so after two quick changes the later gather, which saw
    /// both, is the one kept.
    /// </summary>
    void Regather((ZoneCoordinate Zone, Kind Kind) key)
    {
        if (!_zones.ContainsKey(key)) return;

        if (Synchronous) GatherAgain(key);
        else
            _ = Task.Run(() => GatherAgain(key));
    }

    /// <summary>
    /// <see cref="Regather"/>'s gather: the new triangles in place of the old ones under the gather lock, then <see cref="Generation"/> bumped.
    /// </summary>
    void GatherAgain((ZoneCoordinate Zone, Kind Kind) key)
    {
        Task<ZoneCells>? replaced = null;
        lock (_gatherLock)
        {
            if (_disposed || !_zones.TryGetValue(key, out var entry)) return;

            replaced = Interlocked.Exchange(ref entry.Task, Task.FromResult(Gather(key.Zone, key.Kind)));
        }

        if (replaced is not null) ReleaseTask(replaced);
        Interlocked.Increment(ref _generation);
    }

    /// <summary>
    /// The terrain at full resolution (<see cref="RagdollGround.HeightAt"/>). Called from the simulation thread only.
    /// </summary>
    public float GroundHeight(float x, float z, float nearY) => _ground.HeightAt(x, z);

    /// <summary>
    /// Whether a point lies inside an intact building whose interior mask cuts the terrain (wired from <c>SightMap.InsideCutRoom</c>).
    /// </summary>
    public Func<Vector3, bool>? InsideCutInterior { get; set; }

    /// <inheritdoc/>
    public bool IsInsideCutInterior(Vector3 point) => InsideCutInterior?.Invoke(point) == true;

    /// <inheritdoc/>
    public bool BuildingTriangles(string id, Vector3 near, List<Vector3> triangles)
    {
        lock (_gatherLock)
        {
            return !_disposed && _gatherer.OwnRagdollTriangles(id, near, triangles);
        }
    }

    /// <inheritdoc/>
    public bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles)
    {
        var add = new Appender(triangles);
        return Collect(min, max, Kind.Buildings, ref add);
    }

    /// <summary>
    /// The foliage collision's triangles (<see cref="ZoneGeometryGatherer.FoliageTriangles"/>) and the cutters' posts
    /// (<see cref="ZoneGeometryGatherer.CutterPosts"/>), each gathered and kept per zone like <see cref="Buildings"/>, the first time they are asked
    /// for.
    /// </summary>
    public bool Foliage(Vector3 min, Vector3 max, List<Vector3> triangles)
    {
        var add = new Appender(triangles);
        bool ready = Collect(min, max, Kind.Foliage, ref add);
        return Collect(min, max, Kind.CutterPosts, ref add) && ready;
    }

    /// <summary>
    /// The shelters' groups 23..26 triangles (<see cref="ZoneGeometryGatherer.RoofTriangles"/>), gathered and kept per zone like <see cref="Buildings"/>.
    /// </summary>
    public bool Roofs(Vector3 min, Vector3 max, List<Vector3> triangles)
    {
        var add = new Appender(triangles);
        return Collect(min, max, Kind.Roofs, ref add);
    }

    /// <summary>
    /// The group-14 foliage collision triangles (<see cref="ZoneGeometryGatherer.WalkableFoliageTriangles"/>), gathered and kept per zone like
    /// <see cref="Buildings"/>.
    /// </summary>
    public bool WalkableFoliage(Vector3 min, Vector3 max, List<Vector3> triangles)
    {
        var add = new Appender(triangles);
        return Collect(min, max, Kind.WalkableFoliage, ref add);
    }

    /// <summary>
    /// The map features' collision triangles (<see cref="ZoneGeometryGatherer.FeatureTriangles"/>, group 14), gathered and kept per zone like
    /// <see cref="Buildings"/>.
    /// </summary>
    public bool Features(Vector3 min, Vector3 max, List<Vector3> triangles)
    {
        var add = new Appender(triangles);
        return Collect(min, max, Kind.Features, ref add);
    }

    /// <summary>
    /// Hands the visitor the gathered cells' triangles a cell at a time (<see cref="IRagdollEnvironment.VisitBuildings"/>), copied out of the cells'
    /// columns into a list of the thread's: a gathered cell is never changed, a gather again replaces the zone's cells whole.
    /// </summary>
    public bool VisitBuildings<TVisitor>(Vector3 min, Vector3 max, bool roofs, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        VisitRuns(min, max, roofs ? Kind.Roofs : Kind.Buildings, ref visitor);

    /// <summary>
    /// Hands the visitor the gathered map-feature cells' triangles a cell at a time, copied (<see cref="IRagdollEnvironment.VisitFeatures"/>).
    /// </summary>
    public bool VisitFeatures<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        VisitRuns(min, max, Kind.Features, ref visitor);

    /// <summary>
    /// Hands the visitor the gathered foliage-collision cells' triangles a cell at a time, copied (<see cref="IRagdollEnvironment.VisitFoliage"/>).
    /// </summary>
    public bool VisitFoliage<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        VisitRuns(min, max, Kind.Foliage, ref visitor);

    /// <summary>
    /// Hands the visitor the gathered group-14 foliage cells' triangles a cell at a time, copied
    /// (<see cref="IRagdollEnvironment.VisitWalkableFoliage"/>).
    /// </summary>
    public bool VisitWalkableFoliage<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        VisitRuns(min, max, Kind.WalkableFoliage, ref visitor);

    /// <summary>
    /// One ray's readers. Consecutive pieces usually ask for the same zones. Hold the gathered cells until the ray ends, checking for a new
    /// gather on every piece. No result or reference to pooled data survives the ray.
    /// </summary>
    internal ref struct RayCells
    {
        /// <summary>
        /// The buildings or roofs along this ray.
        /// </summary>
        Layer _buildings;

        /// <summary>
        /// The map features along this ray.
        /// </summary>
        Layer _features;

        /// <summary>
        /// All foliage or just walkable foliage along this ray.
        /// </summary>
        Layer _foliage;

        /// <summary>
        /// The preceding piece's zone rectangle, shared by every collision kind.
        /// </summary>
        ZoneCoordinate _first, _last;

        /// <summary>
        /// The held-zone snapshot at the preceding piece. A change starts a fresh run even inside the same rectangle.
        /// </summary>
        HashSet<ZoneCoordinate>? _held;

        /// <summary>
        /// Whether every zone of the rectangle is protected from eviction in <see cref="_held"/>.
        /// </summary>
        bool _allHeld;

        /// <summary>
        /// Visits one piece in the same order as the point visitors. The ray uses the same geometry and collision kinds throughout.
        /// </summary>
        internal bool VisitColumns<TVisitor>(RagdollGeometry geometry, Vector3 min, Vector3 max, bool roofs, bool features, bool foliage,
            bool walkableFoliage, ref TVisitor visitor) where TVisitor : struct, ITriangleColumnsVisitor
        {
            var box = new CellBox(min, max, true);
            bool repeat = RepeatsHeld(geometry._held, box);
            bool ready = geometry.CollectLayer(box, roofs ? Kind.Roofs : Kind.Buildings, ref _buildings, ref visitor, ref repeat);
            if (features) ready &= geometry.CollectLayer(box, Kind.Features, ref _features, ref visitor, ref repeat);
            if (foliage) ready &= geometry.CollectLayer(box, Kind.Foliage, ref _foliage, ref visitor, ref repeat);
            else if (walkableFoliage)
                ready &= geometry.CollectLayer(box, Kind.WalkableFoliage, ref _foliage, ref visitor, ref repeat);

            return ready;
        }

        /// <summary>
        /// A run through the same held zones asks for the same entries in the same order. Touching them once leaves that order intact and keeps
        /// parallel sight rays from contending on the eviction clock at every piece. Unheld zones still record every use.
        /// </summary>
        bool RepeatsHeld(HashSet<ZoneCoordinate> held, in CellBox box)
        {
            if (ReferenceEquals(_held, held) && _first == box.First && _last == box.Last) return _allHeld;

            _held = held;
            _first = box.First;
            _last = box.Last;
            _allHeld = true;
            for (int y = _first.Y; y <= _last.Y; y++)
                for (int x = _first.X; x <= _last.X; x++)
                    if (!held.Contains(new ZoneCoordinate(x, y))) _allHeld = false;

            return false;
        }

        /// <summary>
        /// Drops this ray's references, including on an early hit.
        /// </summary>
        internal void Dispose()
        {
            _buildings.Release();
            _features.Release();
            _foliage.Release();
        }
    }

    /// <summary>
    /// <see cref="Collect"/> for a visitor of points: each cell's columns copied into this thread's points first.
    /// </summary>
    bool VisitRuns<TVisitor>(Vector3 min, Vector3 max, Kind kind, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor
    {
        var runs = new RunVisitor<TVisitor>(visitor);
        bool ready = Collect(min, max, kind, ref runs);
        visitor = runs.Inner;

        return ready;
    }

    /// <summary>
    /// Hands a visitor of points (<see cref="ITriangleVisitor"/>) each run of columns as points, three a triangle, in this thread's
    /// <see cref="s_points"/>.
    /// </summary>
    struct RunVisitor<TVisitor>(TVisitor inner) : ITriangleColumnsVisitor where TVisitor : struct, ITriangleVisitor
    {
        /// <summary>
        /// The visitor handed the points, copied back to the caller's once the visit is done.
        /// </summary>
        public TVisitor Inner = inner;

        /// <summary>
        /// Copies the run into the thread's points and hands them on.
        /// </summary>
        public void Visit(in TriangleColumns run)
        {
            var points = Points(run.Count * 3);
            run.CopyTo(points);
            Inner.Visit(points);
        }
    }

    /// <summary>
    /// The first <paramref name="length"/> of this thread's points (<see cref="s_points"/>), grown when too short.
    /// </summary>
    static Span<Vector3> Points(int length)
    {
        if (s_points is null || s_points.Length < length)
            s_points = new Vector3[Math.Max(length, 2 * (s_points?.Length ?? 0))];

        return s_points.AsSpan(0, length);
    }

    /// <summary>
    /// Adds each run of triangles to a list as points, three a triangle (<see cref="Buildings"/>, <see cref="Roofs"/>, <see cref="Foliage"/>).
    /// </summary>
    readonly struct Appender(List<Vector3> triangles) : ITriangleColumnsVisitor
    {
        /// <summary>
        /// Adds the run to the list.
        /// </summary>
        public void Visit(in TriangleColumns run)
        {
            int at = triangles.Count;
            CollectionsMarshal.SetCount(triangles, at + run.Count * 3);
            run.CopyTo(CollectionsMarshal.AsSpan(triangles)[at..]);
        }
    }

    /// <summary>
    /// Re-gathers cached building, roof and feature cells whose 3 x 3 ring touches a changed <see cref="MapKind.Clear"/> patch.
    /// </summary>
    void RefreshClear()
    {
        if (_runtime is null) return;
        var clear = _runtime.Terrain.Maps.Clear;
        if (ReferenceEquals(clear, Volatile.Read(ref _clearSeen))) return;

        lock (_clearGate)
        {
            if (Volatile.Read(ref _disposed) || ReferenceEquals(clear, _clearSeen)) return;
            var zones = new HashSet<ZoneCoordinate>();
            NavSystem.AddClearZones(zones, clear, _clearSeen);
            foreach (var zone in zones)
            {
                Regather((zone, Kind.Buildings));
                Regather((zone, Kind.Roofs));
                Regather((zone, Kind.Features));
            }
            Volatile.Write(ref _clearSeen, clear);
        }
    }

    /// <summary>
    /// Bounds shared by all collision kinds for one piece. Flat physics queries take every height.
    /// </summary>
    readonly record struct CellBox(ZoneCoordinate First, ZoneCoordinate Last, int X0, int X1, int Z0, int Z1, float MinY, float MaxY)
    {
        /// <summary>
        /// Includes every zone within <see cref="Reach"/> of the box since a building may reach into the next zone.
        /// </summary>
        internal CellBox(Vector3 min, Vector3 max, bool cullHeight)
            : this(WorldLayout.ZoneOf(min.X - Reach, min.Z - Reach), WorldLayout.ZoneOf(max.X + Reach, max.Z + Reach),
                ZoneCells.Cell(min.X), ZoneCells.Cell(max.X - 1e-3f), ZoneCells.Cell(min.Z), ZoneCells.Cell(max.Z - 1e-3f),
                cullHeight ? min.Y : float.NegativeInfinity, cullHeight ? max.Y : float.PositiveInfinity)
        {
        }
    }

    /// <summary>
    /// One collision kind's readers. A 32-unit piece plus the reach either side touches at most two zones on each axis. Larger queries replace
    /// slots as they go.
    /// </summary>
    [InlineArray(4)]
    struct Layer
    {
        /// <summary>
        /// The first reader of the inline array.
        /// </summary>
        Reader _first;

        /// <summary>
        /// Releases all four slots of this collision kind.
        /// </summary>
        internal void Release()
        {
            for (int i = 0; i < 4; i++) this[i].Release();
        }
    }

    /// <summary>
    /// A single reader reference held while the zone and its completed gather are unchanged.
    /// </summary>
    struct Reader
    {
        /// <summary>
        /// The zone this slot holds.
        /// </summary>
        ZoneCoordinate _zone;

        /// <summary>
        /// The source of the current gather for this zone.
        /// </summary>
        ZoneEntry? _entry;

        /// <summary>
        /// The successful gather whose cells this slot holds.
        /// </summary>
        Task<ZoneCells>? _task;

        /// <summary>
        /// Reuses only completed, still current cells. Pending gathers are asked again on the next piece. A changed reader resumes marking use
        /// for the whole remainder of the piece, keeping the later entries more recent than the changed one.
        /// </summary>
        internal ZoneCells? Read(RagdollGeometry owner, ZoneCoordinate zone, Kind kind, ref bool ready, ref bool repeat)
        {
            if (_task is { } held && _zone == zone && _entry is { Evicted: false } current && ReferenceEquals(held, Volatile.Read(ref current.Task)))
            {
                if (!repeat) owner.Touch(current);
                return held.Result;
            }

            repeat = false;
            Release();

            var entry = owner.Entry(zone, kind);
            var task = Volatile.Read(ref entry.Task);
            if (!task.IsCompletedSuccessfully)
            {
                ready &= !task.IsFaulted && task.IsCompleted;
                return null;
            }

            var cells = task.Result;
            if (!cells.TryAddRef())
            {
                ready = false;
                return null;
            }

            (_zone, _entry, _task) = (zone, entry, task);
            return cells;
        }

        /// <summary>
        /// Returns the reader reference before reusing the slot or ending the query.
        /// </summary>
        internal void Release()
        {
            _task?.Result.Release();
            _task = null;
        }
    }

    /// <summary>
    /// One flat query of the cells between the corners. The static physics tiles need all heights.
    /// </summary>
    bool Collect<TVisitor>(Vector3 min, Vector3 max, Kind kind, ref TVisitor visitor) where TVisitor : struct, ITriangleColumnsVisitor
    {
        Layer layer = default;
        bool repeat = false;
        try
        {
            return CollectLayer(new CellBox(min, max, false), kind, ref layer, ref visitor, ref repeat);
        }
        finally
        {
            layer.Release();
        }
    }

    /// <summary>
    /// Visits every zone within reach of the box, starting a gather for a zone not asked for yet. False while one is still being gathered.
    /// </summary>
    bool CollectLayer<TVisitor>(in CellBox box, Kind kind, ref Layer layer, ref TVisitor visitor, ref bool repeat)
        where TVisitor : struct, ITriangleColumnsVisitor
    {
        RefreshClear();
        bool ready = true;
        for (int zy = box.First.Y; zy <= box.Last.Y; zy++)
        {
            for (int zx = box.First.X; zx <= box.Last.X; zx++)
            {
                var zone = new ZoneCoordinate(zx, zy);
                if (!zone.IsInsideGrid) continue;

                int slot = (zx & 1) + 2 * (zy & 1);
                var cells = layer[slot].Read(this, zone, kind, ref ready, ref repeat);
                cells?.Visit(box.X0, box.X1, box.Z0, box.Z1, box.MinY, box.MaxY, ref visitor);
            }
        }

        Evict();
        return ready;
    }

    /// <summary>
    /// Whether the zone's building, map-feature and foliage triangles are gathered (a failed gather counts, with none), starting the gathers when not
    /// asked for yet. The foliage is waited for too because bolts meet it (<see cref="VisitFoliage"/>): a loaded zone's flight then never depends on
    /// whether a worker had finished, as the original's physics scene holds a zone's foliage once the zone is loaded.
    /// </summary>
    public bool ZoneRead(ZoneCoordinate zone)
    {
        RefreshClear();
        bool read = true;
        foreach (var kind in ReadKinds) read &= Ask(zone, kind).IsCompleted;

        return read;
    }

    /// <summary>
    /// The gathers <see cref="ZoneRead"/> waits for that are not done for the zone (one not asked for counts), as lower-case kind names joined by
    /// commas, empty when none; asks for nothing (the log of a zone that stays unloaded).
    /// </summary>
    internal string ZoneReadPending(ZoneCoordinate zone)
    {
        var pending = new List<string>(ReadKinds.Length);
        foreach (var kind in ReadKinds)
        {
            if (!_zones.TryGetValue((zone, kind), out var entry) || !Volatile.Read(ref entry.Task).IsCompleted)
                pending.Add(kind.ToString().ToLowerInvariant());
        }

        return string.Join(", ", pending);
    }

    /// <summary>
    /// Keeps the requested and loaded zones' gathered triangles from <see cref="Evict"/>, as the original keeps a building's collision while its
    /// zone is requested or loaded: a requested zone asked for only at each look could otherwise be dropped as soon as its gather finished, and
    /// never load (#1860).
    /// </summary>
    public void HoldZones(IReadOnlyCollection<ZoneCoordinate> zones)
    {
        _held = [.. zones];
        EvictSoon();
    }

    /// <summary>
    /// The zone's latest gather, started on demand.
    /// </summary>
    Task<ZoneCells> Ask(ZoneCoordinate zone, Kind kind) => Volatile.Read(ref Entry(zone, kind).Task);

    /// <summary>
    /// The zone's gather, started on a worker (done here when <see cref="Synchronous"/>) when it was not asked for yet, and marked as just used.
    /// </summary>
    ZoneEntry Entry(ZoneCoordinate zone, Kind kind)
    {
        var key = (zone, kind);
        if (_zones.TryGetValue(key, out var hit))
        {
            Touch(hit);
            return hit;
        }

        // A static lambda handed this geometry is one cached delegate; the method group Start was a new delegate on every ask.
        return _zones.GetOrAdd(key, static (k, geometry) => geometry.Start(k), this);
    }

    /// <summary>
    /// Marks an entry as most recently used for eviction. Consecutive pieces through the same held zones count as one ask.
    /// </summary>
    void Touch(ZoneEntry entry)
    {
        long now = Volatile.Read(ref _clock);
        if (Volatile.Read(ref entry.LastUsed) == now) return;

        Volatile.Write(ref entry.LastUsed, Interlocked.Increment(ref _clock));
    }

    /// <summary>
    /// A new zone's gather (on the calling thread when <see cref="Synchronous"/>); the zone count grew, so <see cref="Evict"/> looks again.
    /// </summary>
    ZoneEntry Start((ZoneCoordinate Zone, Kind Kind) key)
    {
        EvictSoon();
        long now = Interlocked.Increment(ref _clock);
        var task = Synchronous ? Task.FromResult(Gather(key.Zone, key.Kind)) : Task.Run(() => Gather(key.Zone, key.Kind));
        return new ZoneEntry(task, now);
    }

    /// <summary>
    /// Gathers one zone's triangles of <paramref name="kind"/> and files each under every cell its plan bounds cover
    /// (<see cref="ZoneCells.File"/>), in the list kept between gathers.
    /// </summary>
    ZoneCells Gather(ZoneCoordinate zone, Kind kind)
    {
        lock (_gatherLock)
        {
            _gathered.Clear();
            if (kind == Kind.Roofs)
                _gatherer.RoofTriangles(zone, _gathered);
            else if (kind == Kind.Foliage)
                _gatherer.FoliageTriangles(zone, _gathered);
            else if (kind == Kind.WalkableFoliage)
                _gatherer.WalkableFoliageTriangles(zone, _gathered);
            else if (kind == Kind.CutterPosts)
                _gatherer.CutterPosts(zone, _gathered);
            else if (kind == Kind.Features)
                _gatherer.FeatureTriangles(zone, _gathered);
            else
                _gatherer.RagdollTriangles(zone, _gathered);

            return ZoneCells.File(_gathered);
        }
    }

    /// <summary>
    /// Has <see cref="Evict"/> look again: at once when <see cref="Synchronous"/> (what it holds must not depend on the clock), else once
    /// <see cref="EvictDelayMs"/> from now however often it is asked meanwhile.
    /// </summary>
    void EvictSoon()
    {
        if (Synchronous)
        {
            Volatile.Write(ref _evictDue, 1);
            return;
        }

        if (Interlocked.Exchange(ref _evictQueued, 1) != 0) return;

        _ = Task.Delay(EvictDelayMs).ContinueWith(_ =>
        {
            Volatile.Write(ref _evictQueued, 0);
            Volatile.Write(ref _evictDue, 1);
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Drops the least recently asked for gathered zones past <see cref="MaxZones"/> (only finished ones, never a requested or loaded one).
    /// </summary>
    void Evict()
    {
        if (Volatile.Read(ref _evictDue) == 0 || Interlocked.Exchange(ref _evictDue, 0) == 0) return;

        // Its own method: the lambdas' closure over the held zones is made at method entry, which here was every collision ask.
        EvictSpare(_held);
    }

    /// <summary>
    /// <see cref="Evict"/>'s work once due: drops the least recently asked for finished zones past <see cref="MaxZones"/>, leaving
    /// <paramref name="held"/>'s.
    /// </summary>
    void EvictSpare(HashSet<ZoneCoordinate> held)
    {
        int spare = _zones.Count - MaxZones - _zones.Keys.Count(k => held.Contains(k.Zone));
        if (spare <= 0) return;

        foreach (var (zone, entry) in _zones.Where(u => !held.Contains(u.Key.Zone)).OrderBy(u => Volatile.Read(ref u.Value.LastUsed)).Take(spare).ToList())
        {
            if (Volatile.Read(ref entry.Task).IsCompleted && _zones.TryRemove(zone, out var removed))
            {
                removed.Evicted = true;
                ReleaseTask(Volatile.Read(ref removed.Task));
                spare--;
            }
        }

        // A zone still being gathered could not go.
        if (spare > 0) EvictSoon();
    }

    /// <summary>
    /// Releases the cache owner reference on <paramref name="task"/>'s <see cref="ZoneCells"/> immediately when completed, or as soon as it finishes.
    /// </summary>
    static void ReleaseTask(Task<ZoneCells> task)
    {
        if (task.IsCompleted)
        {
            if (task.IsCompletedSuccessfully) task.Result.Release();
            return;
        }

        _ = task.ContinueWith(static t =>
        {
            if (t.IsCompletedSuccessfully) t.Result.Release();
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Unhooks from the run-time buildings and waits for the gathers still running.
    /// </summary>
    public void Dispose()
    {
        if (_runtime is not null) _runtime.Changed -= Changed;

        foreach (var entry in _zones.Values)
        {
            var task = Volatile.Read(ref entry.Task);
            try
            {
                task.Wait();
            }
            catch (AggregateException)
            {
                // A failed gather has nothing to wait for.
            }

            if (task.IsCompletedSuccessfully) task.Result.Release();
        }

        _ground.Dispose();
        lock (_gatherLock)
        {
            _disposed = true;
            _gatherer.Dispose();
        }
    }
}
