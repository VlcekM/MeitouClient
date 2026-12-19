using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// What ragdolls fall onto in the world: the terrain heightmap, and the collision of the buildings and map features
/// (<see cref="ZoneGeometryGatherer.RagdollTriangles"/>), gathered per zone on a worker the first time the zone is asked to load (<see cref="ZoneRead"/>)
/// or a ragdoll moves near it and kept in 32-unit cells (<see cref="RagdollPhysics"/>' tiles). Until a zone is gathered its buildings are reported
/// not ready, and the tile asks again. A <see cref="Synchronous"/> geometry gathers on the asking thread instead, so what the world reads never
/// depends on a worker's timing (docs/simulation.md "Threading": determinism runs use synchronous services).
/// </summary>
public sealed class RagdollGeometry : IRagdollEnvironment, IDisposable
{
    /// <summary>
    /// Gathers (a zone's buildings, roofs or foliage) kept at most besides the requested and loaded zones' (<see cref="HoldZones"/>); the least
    /// recently asked for goes first (engine choice).
    /// </summary>
    const int MaxZones = 24;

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
    }

    /// <summary>
    /// The gathers a requested zone waits for before it loads (<see cref="ZoneRead"/>): its buildings, map features and foliage.
    /// </summary>
    static readonly Kind[] ReadKinds = [Kind.Buildings, Kind.Features, Kind.Foliage];

    /// <summary>
    /// Gathers the zones' building, feature and foliage collision (the navmesh's foliage left out); used under <see cref="_gatherLock"/>.
    /// </summary>
    readonly ZoneGeometryGatherer _gatherer;
    /// <summary>
    /// One cached zone gather and when it was last asked for (a tick of <see cref="_clock"/>), kept together so reads stay lock-free without a
    /// second dictionary write on every ask.
    /// </summary>
    sealed class ZoneEntry(Task<Dictionary<(int, int), List<Vector3>>> task, long lastUsed)
    {
        /// <summary>
        /// The gather task; replaced under <see cref="_gatherLock"/> when a run-time building change gathers the zone again.
        /// </summary>
        public Task<Dictionary<(int, int), List<Vector3>>> Task = task;
        /// <summary>
        /// The <see cref="_clock"/> tick when this zone was last asked for.
        /// </summary>
        public long LastUsed = lastUsed;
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
    /// Counts the asks; the newest has the highest number.
    /// </summary>
    long _clock;
    /// <summary>
    /// The buildings placed at run time, whose changes gather the zones they touch again; null: none.
    /// </summary>
    readonly NavRuntimeBuildings? _runtime;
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
        _gatherer = new ZoneGeometryGatherer(install, db, levels, new CollisionCache(install), runtime) { IncludeFoliage = false };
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
        lock (_gatherLock)
        {
            if (_disposed || !_zones.TryGetValue(key, out var entry)) return;

            Volatile.Write(ref entry.Task, Task.FromResult(Gather(key.Zone, key.Kind)));
        }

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
    /// The groups 23..26 triangles (<see cref="ZoneGeometryGatherer.RoofTriangles"/>), gathered and kept per zone like <see cref="Buildings"/>.
    /// </summary>
    public bool Roofs(Vector3 min, Vector3 max, List<Vector3> triangles)
    {
        var add = new Appender(triangles);
        return Collect(min, max, Kind.Roofs, ref add);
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
    /// Hands the visitor the gathered cells' own triangle lists, uncopied (<see cref="IRagdollEnvironment.VisitBuildings"/>): a gathered cell is
    /// never changed, a gather again replaces the zone's cells whole.
    /// </summary>
    public bool VisitBuildings<TVisitor>(Vector3 min, Vector3 max, bool roofs, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        Collect(min, max, roofs ? Kind.Roofs : Kind.Buildings, ref visitor);

    /// <summary>
    /// Hands the visitor the gathered map-feature cells' own triangle lists, uncopied (<see cref="IRagdollEnvironment.VisitFeatures"/>).
    /// </summary>
    public bool VisitFeatures<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        Collect(min, max, Kind.Features, ref visitor);

    /// <summary>
    /// Hands the visitor the gathered foliage-collision cells' own triangle lists, uncopied (<see cref="IRagdollEnvironment.VisitFoliage"/>).
    /// </summary>
    public bool VisitFoliage<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor =>
        Collect(min, max, Kind.Foliage, ref visitor);

    /// <summary>
    /// Adds each run of triangles to a list (<see cref="Buildings"/>, <see cref="Roofs"/>, <see cref="Foliage"/>).
    /// </summary>
    readonly struct Appender(List<Vector3> triangles) : ITriangleVisitor
    {
        /// <summary>
        /// Adds the run to the list.
        /// </summary>
        public void Visit(ReadOnlySpan<Vector3> run) => triangles.AddRange(run);
    }

    /// <summary>
    /// Hands the visitor the gathered triangles of the cells between the corners, from every zone within <see cref="Reach"/> of them, starting a
    /// gather for a zone not asked for yet; false while one of those zones is still being gathered.
    /// </summary>
    bool Collect<TVisitor>(Vector3 min, Vector3 max, Kind kind, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor
    {
        bool ready = true;
        int cx0 = Cell(min.X);
        int cx1 = Cell(max.X - 1e-3f);
        int cz0 = Cell(min.Z);
        int cz1 = Cell(max.Z - 1e-3f);
        var (first, last) = ZoneSpan(min, max);
        for (int zy = first.Y; zy <= last.Y; zy++)
        {
            for (int zx = first.X; zx <= last.X; zx++)
            {
                var zone = new ZoneCoordinate(zx, zy);
                if (!zone.IsInsideGrid) continue;

                var task = Ask(zone, kind);
                if (!task.IsCompletedSuccessfully)
                {
                    ready &= !task.IsFaulted && task.IsCompleted;
                    continue;
                }

                VisitCells(task.Result, cx0, cx1, cz0, cz1, ref visitor);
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
        Volatile.Write(ref _evictDue, 1);
    }

    /// <summary>
    /// The first and last zone whose buildings may reach the box: a building's triangles are kept with the zone it is placed in and may reach into
    /// the next one, so the zones within <see cref="Reach"/> of it.
    /// </summary>
    static (ZoneCoordinate First, ZoneCoordinate Last) ZoneSpan(Vector3 min, Vector3 max) =>
        (WorldLayout.ZoneOf(min.X - Reach, min.Z - Reach), WorldLayout.ZoneOf(max.X + Reach, max.Z + Reach));

    /// <summary>
    /// The zone's gather, started on a worker (done here when <see cref="Synchronous"/>) when it was not asked for yet, and marked as just used.
    /// </summary>
    Task<Dictionary<(int, int), List<Vector3>>> Ask(ZoneCoordinate zone, Kind kind)
    {
        var key = (zone, kind);
        if (_zones.TryGetValue(key, out var hit))
        {
            long now = Volatile.Read(ref _clock);
            if (Volatile.Read(ref hit.LastUsed) != now) Volatile.Write(ref hit.LastUsed, Interlocked.Increment(ref _clock));
            return Volatile.Read(ref hit.Task);
        }

        // A static lambda handed this geometry is one cached delegate; the method group Start was a new delegate on every ask.
        var entry = _zones.GetOrAdd(key, static (k, geometry) => geometry.Start(k), this);
        return Volatile.Read(ref entry.Task);
    }

    /// <summary>
    /// A new zone's gather (on the calling thread when <see cref="Synchronous"/>); the zone count grew, so <see cref="Evict"/> looks again.
    /// </summary>
    ZoneEntry Start((ZoneCoordinate Zone, Kind Kind) key)
    {
        Volatile.Write(ref _evictDue, 1);
        long now = Interlocked.Increment(ref _clock);
        var task = Synchronous ? Task.FromResult(Gather(key.Zone, key.Kind)) : Task.Run(() => Gather(key.Zone, key.Kind));
        return new ZoneEntry(task, now);
    }

    /// <summary>
    /// Hands the visitor the triangles of the cells in the box (cell columns <paramref name="cx0"/> to <paramref name="cx1"/>, rows
    /// <paramref name="cz0"/> to <paramref name="cz1"/>) from one gathered zone, a cell at a time.
    /// </summary>
    static void VisitCells<TVisitor>(Dictionary<(int, int), List<Vector3>> cells, int cx0, int cx1, int cz0, int cz1, ref TVisitor visitor)
        where TVisitor : struct, ITriangleVisitor
    {
        for (int x = cx0; x <= cx1; x++)
        {
            for (int z = cz0; z <= cz1; z++)
            {
                if (cells.TryGetValue((x, z), out var cell)) visitor.Visit(CollectionsMarshal.AsSpan(cell));
            }
        }
    }

    /// <summary>
    /// The 32-unit cell (<see cref="RagdollSystem.TileSize"/>) of a world X or Z.
    /// </summary>
    static int Cell(float v) => (int)MathF.Floor(v / RagdollSystem.TileSize);

    /// <summary>
    /// Gathers one zone's triangles of <paramref name="kind"/> and files each under every cell its plan bounds cover.
    /// </summary>
    Dictionary<(int, int), List<Vector3>> Gather(ZoneCoordinate zone, Kind kind)
    {
        var all = new List<Vector3>();
        lock (_gatherLock)
        {
            if (kind == Kind.Roofs)
                _gatherer.RoofTriangles(zone, all);
            else if (kind == Kind.Foliage)
                _gatherer.FoliageTriangles(zone, all);
            else if (kind == Kind.CutterPosts)
                _gatherer.CutterPosts(zone, all);
            else if (kind == Kind.Features)
                _gatherer.FeatureTriangles(zone, all);
            else
                _gatherer.RagdollTriangles(zone, all);
        }

        var cells = new Dictionary<(int, int), List<Vector3>>();
        for (int t = 0; t + 2 < all.Count; t += 3)
        {
            Vector3 a = all[t];
            Vector3 b = all[t + 1];
            Vector3 c = all[t + 2];
            var lo = Vector3.Min(a, Vector3.Min(b, c));
            var hi = Vector3.Max(a, Vector3.Max(b, c));
            for (int x = Cell(lo.X); x <= Cell(hi.X); x++)
            {
                for (int z = Cell(lo.Z); z <= Cell(hi.Z); z++)
                {
                    if (!cells.TryGetValue((x, z), out var list)) cells[(x, z)] = list = [];

                    list.Add(a);
                    list.Add(b);
                    list.Add(c);
                }
            }
        }

        return cells;
    }

    /// <summary>
    /// Drops the least recently asked for gathered zones past <see cref="MaxZones"/> (only finished ones, never a requested or loaded one).
    /// </summary>
    void Evict()
    {
        if (Interlocked.Exchange(ref _evictDue, 0) == 0) return;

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
            if (Volatile.Read(ref entry.Task).IsCompleted && _zones.TryRemove(zone, out _)) spare--;
        }

        // A zone still being gathered could not go: look again on the next ask.
        if (spare > 0) Volatile.Write(ref _evictDue, 1);
    }

    /// <summary>
    /// Unhooks from the run-time buildings and waits for the gathers still running.
    /// </summary>
    public void Dispose()
    {
        if (_runtime is not null) _runtime.Changed -= Changed;

        foreach (var entry in _zones.Values)
        {
            try
            {
                Volatile.Read(ref entry.Task).Wait();
            }
            catch (AggregateException)
            {
                // A failed gather has nothing to wait for.
            }
        }

        _ground.Dispose();
        lock (_gatherLock)
        {
            _disposed = true;
            _gatherer.Dispose();
        }
    }
}
