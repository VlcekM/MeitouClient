using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// What a group has found out on its trip about ways that don't lead on. Long trips are planned over a coarse terrain grid that knows no walls or
/// cliffs, and a dead end is forgotten as soon as the walker has turned back from it. Here each step of that grid between ground the group reaches
/// and ground it doesn't is closed for the rest of the trip, for the size it was found with and larger; when no other way is left the grid search
/// crosses one again. Those that are walls for sure are also kept for later trips (<see cref="DeadEnds"/>); such a one is looked at again when a
/// route would cross it. Written and read on the path threads.
/// </summary>
sealed class WayMemory(DeadEnds saved)
{
    /// <summary>
    /// How far round the blocked place the ground is looked at.
    /// </summary>
    const float Around = 2500;

    /// <summary>
    /// The zones a trip may have loaded to look at saved dead ends, and the times one route is planned again because of them.
    /// </summary>
    const int MostZones = 24, MostLooks = 24;

    /// <summary>
    /// The most steps one way over the grid has tested against the detailed map.
    /// </summary>
    const int MostTests = 1500;

    /// <summary>
    /// Held while any of the below is read or changed.
    /// </summary>
    readonly Lock _lock = new();

    /// <summary>
    /// The steps closed for this trip, with the smallest radius each is closed for (<see cref="DeadEnds.Key"/>).
    /// </summary>
    readonly Dictionary<int, float> _closed = [];

    /// <summary>
    /// Saved steps looked at on this trip and found shut, with the radius and the map they were looked at with; null: not on the loaded map.
    /// </summary>
    readonly Dictionary<int, (float Radius, ZoneNavMesh? Mesh)> _looked = [];

    /// <summary>
    /// Steps along planned ways that were tested on the loaded map and are open, with the radius and the map.
    /// </summary>
    readonly Dictionary<int, (float Radius, ZoneNavMesh? Mesh)> _open = [];

    /// <summary>
    /// Steps at the edge of the loaded map that look shut from this side, until the rest of the ground there is loaded.
    /// </summary>
    readonly Dictionary<int, float> _seeming = [];

    /// <summary>
    /// Steps a finely planned way was found to get across (<see cref="Threads"/>), with the radius.
    /// </summary>
    readonly Dictionary<int, float> _threaded = [];

    /// <summary>
    /// The zones asked for so far, and those still waited for.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _asked = [], _waited = [];

    /// <summary>
    /// Cached sparse barred-step masks per cell for <see cref="_barredRadius"/> at <see cref="_barredChanges"/>; null when none are barred.
    /// </summary>
    Dictionary<int, byte>? _barred;

    /// <summary>
    /// The radius <see cref="_barred"/> was made for.
    /// </summary>
    float _barredRadius;

    /// <summary>
    /// Counts the changes of what is closed, and those <see cref="_barred"/> has in.
    /// </summary>
    int _changes, _barredChanges = -1;

    /// <summary>
    /// Counts the finds of newly closed ground.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// A road led into a dead end: the rest of the trip goes over open ground.
    /// </summary>
    public volatile bool OffRoads;

    /// <summary>
    /// Whether dead ends are kept for later trips (<see cref="GroupTravelRules.RemembersDeadEnds"/>).
    /// </summary>
    public volatile bool Saves;

    /// <summary>
    /// Whether a road is left where the way along it goes far round (<see cref="GroupTravelRules.SmarterRoutes"/>).
    /// </summary>
    public volatile bool LeavesShutRoads;

    /// <summary>
    /// Runs a search for a walker of this radius with what is known. <paramref name="shortOf"/>: where it ended when it could not get to where it was
    /// headed on the detailed map.
    /// </summary>
    public PathResult? Use(NavmeshWalkability nav, float radius, float roadStretch, Func<RouteGuide, PathResult?> search, out Vector3? shortOf)
    {
        var guide = new Search(this, radius, roadStretch);
        var found = search(guide);
        shortOf = guide.Short;
        if (!Saves) return found;

        foreach (var f in guide.Finds) saved.Save(nav, f.World, f.End, f.To, radius, f.Steps, road: found?.RoadWaypoints is not null);
        return found;
    }

    /// <summary>
    /// Whether a dead end found on an earlier trip shuts this road.
    /// </summary>
    public bool ShutsRoad(NavmeshWalkability nav, IReadOnlyList<RoadWaypoint> road, float radius)
    {
        if (!Saves) return false;

        var missing = new List<ZoneCoordinate>();
        bool shut = saved.ShutsRoad(nav, road, 0, radius, missing);
        AskFor(missing);
        return shut;
    }

    /// <summary>
    /// The zones to load so that saved dead ends can be looked at.
    /// </summary>
    public ZoneCoordinate[] Waited { get { lock (_lock) return [.. _waited]; } }

    /// <summary>
    /// Whether the zones waited for are all loaded now, so the way is worth planning again. True only once.
    /// </summary>
    public bool Arrived(NavWorld world)
    {
        lock (_lock)
        {
            if (_waited.Count == 0 || !_waited.All(world.Contains)) return false;

            _waited.Clear();
            foreach (var step in _looked.Where(l => l.Value.Mesh is null).Select(l => l.Key).ToList())
            {
                _looked.Remove(step);
                Changed(step);
            }

            _changes++;
            return true;
        }
    }

    /// <summary>
    /// Forgets what only seemed shut where all of the ground is loaded by now.
    /// </summary>
    void Settle(NavmeshWalkability nav)
    {
        lock (_lock)
        {
            if (_seeming.Count == 0) return;

            foreach (int step in _seeming.Keys.Where(s => DeadEnds.Loaded(nav, s)).ToList())
            {
                _seeming.Remove(step);
                Changed(step);
            }
        }
    }

    /// <summary>
    /// Has the host load these zones, up to the trip's most.
    /// </summary>
    void AskFor(List<ZoneCoordinate> zones)
    {
        lock (_lock)
            foreach (var zone in zones)
                if (_asked.Count < MostZones && _asked.Add(zone)) _waited.Add(zone);
    }

    /// <summary>
    /// Whether a path over the terrain grid crosses a step known to be closed for this radius.
    /// </summary>
    public bool Crosses(IReadOnlyList<Vector3> path, float radius)
    {
        foreach (int step in Steps(path))
            if (Closed(step, radius)) return true;

        return false;
    }

    /// <summary>
    /// The steps of the grid along a path, as the grid's own line check takes them.
    /// </summary>
    static IEnumerable<int> Steps(IReadOnlyList<Vector3> path) => Crossings(path).Select(c => c.Step);

    /// <summary>
    /// As <see cref="Steps"/>, each with the places on the path before and after it.
    /// </summary>
    static IEnumerable<(int Step, Vector3 Before, Vector3 After)> Crossings(IReadOnlyList<Vector3> path)
    {
        for (int i = 1; i < path.Count; i++)
        {
            var (a, b) = (path[i - 1], path[i]);
            int x = CoarseRoute.CellOf(a.X), z = CoarseRoute.CellOf(a.Z);
            int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)) / (CoarseRoute.Cell * 0.5f)));
            var before = a;
            for (int s = 1; s <= samples; s++)
            {
                var p = Vector3.Lerp(a, b, s / (float)samples);
                int nx = CoarseRoute.CellOf(p.X), nz = CoarseRoute.CellOf(p.Z);
                int k = Array.IndexOf(CoarseRoute.Directions, (nx - x, nz - z));
                if (k >= 0) yield return (DeadEnds.Key(z * CoarseRoute.Side + x, k), before, p);
                (x, z, before) = (nx, nz, p);
            }
        }
    }

    /// <summary>
    /// The steps whose state changed since <see cref="_barred"/> was made; null: too many, or not known which.
    /// </summary>
    HashSet<int>? _stale = [];

    /// <summary>
    /// Notes a change of what is closed at a step. The caller holds the lock.
    /// </summary>
    void Changed(int step)
    {
        _changes++;
        if (_stale is { Count: < 500 }) _stale.Add(step);
        else _stale = null;
    }

    /// <summary>
    /// The masks as they were, with the steps changed since put right in a copy: a search may still be reading the old ones. Null: they have to be
    /// made anew.
    /// </summary>
    Dictionary<int, byte>? Patched(float radius)
    {
        Dictionary<int, byte> own;
        List<(int Step, bool Shut, bool Ask)> changed;
        int changes;
        lock (_lock)
        {
            if (_stale is null || _barredChanges < 0 || _barredRadius != radius) return null;

            own = _barred is null ? [] : new(_barred);
            changes = _changes;
            changed = [.. _stale.Select(s => (s, (_closed.TryGetValue(s, out float c) && c <= radius) || (_seeming.TryGetValue(s, out c) && c <= radius), _looked.ContainsKey(s)))];
        }

        foreach (var (step, shut, ask) in changed)
        {
            bool bars = shut || (ask && saved.Shuts(step, radius));
            int cell = step / 4, k = step % 4;
            Put(cell, 1 << k);
            Put(DeadEnds.Next(cell, k), 1 << (k + 4));

            void Put(int at, int bit)
            {
                int mask = own.GetValueOrDefault(at);
                mask = bars ? mask | bit : mask & ~bit;
                if (mask == 0) own.Remove(at);
                else own[at] = (byte)mask;
            }
        }

        lock (_lock)
            if (_changes == changes)
            {
                (_barred, _barredChanges) = (own.Count == 0 ? null : own, changes);
                _stale = [];
            }

        return own;
    }

    /// <summary>
    /// The sparse per-cell direction masks of closed steps: this trip's, and the saved ones already looked at. Null when none are closed.
    /// </summary>
    IReadOnlyDictionary<int, byte>? BarredFor(float radius)
    {
        int changes;
        int[] lookedKeys;
        Dictionary<int, byte>? own = null;
        lock (_lock)
        {
            if (_closed.Count == 0 && _looked.Count == 0 && _seeming.Count == 0) return null;
            if (_barredRadius == radius && _barredChanges == _changes) return _barred;
        }

        if (Patched(radius) is { } patched) return patched.Count == 0 ? null : patched;

        lock (_lock)
        {
            changes = _changes;
            foreach (var (step, least) in _closed)
                if (least <= radius) Bar(ref own, step);
            foreach (var (step, least) in _seeming)
                if (least <= radius) Bar(ref own, step);
            lookedKeys = _looked.Count > 0 ? [.. _looked.Keys] : [];
        }

        foreach (int step in lookedKeys)
            if (saved.Shuts(step, radius)) Bar(ref own, step);

        lock (_lock)
            if (_changes == changes) (_barred, _barredRadius, _barredChanges, _stale) = (own, radius, changes, []);

        return own;

        static void Bar(ref Dictionary<int, byte>? map, int step)
        {
            map ??= [];
            int cell = step / 4, k = step % 4;
            map[cell] = (byte)(map.GetValueOrDefault(cell) | (1 << k));
            int next = DeadEnds.Next(cell, k);
            map[next] = (byte)(map.GetValueOrDefault(next) | (1 << (k + 4)));
        }
    }

    /// <summary>
    /// Looks at the saved dead ends a route crosses that this trip has not looked at yet, with the others of the same zones. Those still there, or
    /// not on the loaded map, are closed from now on. False: there are none, the route stands.
    /// </summary>
    bool LookAlong(NavmeshWalkability nav, List<Vector3> route, float radius, ref int tests)
    {
        var steps = new HashSet<int>();
        foreach (var (step, before, after) in Crossings(route))
        {
            if (!saved.Shuts(step, radius) || Looked(step) || steps.Contains(step) || Threads(nav, step, before, after, radius, ref tests)) continue;

            // A finely planned way may lead through between the others of the zone.
            if (nav.Coarse.Fine) steps.Add(step);
            else steps.UnionWith(saved.InZoneOf(step, radius));
        }

        if (steps.Count == 0) return false;

        var missing = new List<ZoneCoordinate>();
        foreach (int step in steps)
        {
            if (Looked(step)) continue;

            var found = saved.Look(nav, step, radius, missing);
            lock (_lock)
            {
                if (found != DeadEnds.Found.Open) _looked[step] = (radius, found == DeadEnds.Found.Unknown ? null : DeadEnds.MeshOf(nav, step));
                else
                {
                    // Open now, so what this trip took over from it is too.
                    _looked.Remove(step);
                    if (_closed.Remove(step)) _learned.Clear();
                }

                Changed(step);
            }
        }

        AskFor(missing);
        return true;

        // A zone built anew since has to be looked at again; one unloaded since has not.
        bool Looked(int step)
        {
            lock (_lock)
                if (!_looked.TryGetValue(step, out var l) || l.Radius != radius) return false;
                else if (l.Mesh is null ? !DeadEnds.Loaded(nav, step) : DeadEnds.MeshOf(nav, step) is not { } now || ReferenceEquals(now, l.Mesh)) return true;

            return false;
        }
    }

    /// <summary>
    /// Tests the steps a way over the grid takes against the detailed map, as far as that is loaded, and closes those with a wall between, with the
    /// rest of the wall: the grid knows nothing of it, and would lead a group that has just come round it straight back. True: it crosses a closed
    /// one.
    /// </summary>
    public bool Shut(NavmeshWalkability nav, IReadOnlyList<Vector3> way, float radius, out bool found)
    {
        int tests = 0;
        return Shut(nav, way, radius, ref tests, out found);
    }

    /// <summary>
    /// As <see cref="Shut(NavmeshWalkability, IReadOnlyList{Vector3}, float, out bool)"/>, sharing the probe count <paramref name="tests"/> across
    /// calls so one search is bounded by <see cref="MostTests"/>.
    /// </summary>
    bool Shut(NavmeshWalkability nav, IReadOnlyList<Vector3> way, float radius, ref int tests, out bool found)
    {
        bool crosses = found = false;
        foreach (var (step, before, after) in Crossings(way))
        {
            if (!DeadEnds.EndsLoaded(nav, step)) continue;
            if (Threads(nav, step, before, after, radius, ref tests)) continue;

            if (!Closed(step, radius))
            {
                if (tests >= MostTests) break;
                if (!CloseIfShut(nav, step, radius, ref tests)) continue;

                found = true;
                CloseWall(nav, step, radius, ref tests);
            }

            crosses = true;
        }

        return crosses;
    }

    /// <summary>
    /// Whether a finely planned way gets across a step where it takes it, though a wall may stand between the middles of its two cells, as beside a
    /// narrow canyon. Such a step is open for the trip and no longer saved; a walk that ends there still closes it.
    /// </summary>
    bool Threads(NavmeshWalkability nav, int step, Vector3 before, Vector3 after, float radius, ref int tests)
    {
        if (!nav.Coarse.Fine || !DeadEnds.Loaded(nav, step)) return false;

        lock (_lock)
        {
            if (_closed.TryGetValue(step, out float least) && least <= radius) return false;
            if (_threaded.TryGetValue(step, out float known) && known >= radius) return true;
        }

        if (tests >= MostTests) return false;

        tests++;
        if (!DeadEnds.Passes(nav, before, after, radius)) return false;

        lock (_lock)
        {
            _threaded[step] = radius;
            _looked.Remove(step);
            _seeming.Remove(step);
            Changed(step);
        }

        if (Saves) saved.Drop(step);
        return true;
    }

    /// <summary>
    /// Whether a step is known to be closed for this radius.
    /// </summary>
    bool Closed(int step, float radius)
    {
        bool looked;
        lock (_lock)
        {
            if (_closed.TryGetValue(step, out float least) && least <= radius || _seeming.TryGetValue(step, out least) && least <= radius)
                return true;

            looked = _looked.ContainsKey(step);
        }

        return looked && saved.Shuts(step, radius);
    }

    /// <summary>
    /// Closes the shut steps next to a closed one, and those next to them, until <paramref name="tests"/> reaches its limit.
    /// </summary>
    void CloseWall(NavmeshWalkability nav, int step, float radius, ref int tests)
    {
        var walls = new Queue<int>([step]);
        while (walls.TryDequeue(out int wall) && tests < MostTests)
        {
            foreach (int near in DeadEnds.Near(wall))
                if (!Closed(near, radius) && DeadEnds.EndsLoaded(nav, near) && CloseIfShut(nav, near, radius, ref tests)) walls.Enqueue(near);
        }
    }

    /// <summary>
    /// Tests a step against the detailed map, unless it was found open there before, and closes it when it is shut.
    /// </summary>
    bool CloseIfShut(NavmeshWalkability nav, int step, float radius, ref int tests)
    {
        if (!DeadEnds.Loaded(nav, step))
        {
            tests++;
            if (!DeadEnds.SeemsShut(nav, step, radius)) return false;

            lock (_lock)
            {
                _seeming[step] = radius;
                Changed(step);
            }

            return true;
        }

        var mesh = DeadEnds.MeshOf(nav, step);
        lock (_lock)
        {
            if (_threaded.TryGetValue(step, out float threaded) && threaded >= radius) return false;
            if (_open.TryGetValue(step, out var o) && o.Radius >= radius && ReferenceEquals(o.Mesh, mesh)) return false;
        }

        tests++;
        bool shut = saved.Test(nav, step, radius, Saves) == DeadEnds.Found.Blocked;
        lock (_lock)
        {
            if (!shut) _open[step] = (radius, mesh);
            else if (Saves) _looked[step] = (radius, mesh);
            else _closed[step] = radius;
            if (shut) Changed(step);
        }

        return shut;
    }

    /// <summary>
    /// The way to <paramref name="to"/> ended at <paramref name="end"/>: closes the steps between reached and unreached ground there.
    /// </summary>
    void Learn(NavmeshWalkability nav, NavWorld world, Vector3 end, Vector3 to, Search search)
    {
        List<(int Step, int Far)> steps;
        if (NavQuery.LastSearchExhaustive)
        {
            // The same ground reached on the same map from about the same end: there is nothing on its rim that is not known.
            steps = [];
            if (IsNews(world, end, to, search.Radius))
            {
                steps = RimOfReached(nav, world, end, to);
                search.Finds.Add((world, end, to, [.. steps]));
            }

            // In a canyon narrower than a cell no middle lies on its ground, so its rim has no step there: the way straight on is closed for the trip.
            if (nav.Coarse.Fine) steps.AddRange(StraightOn(end, to));
        }
        else
        {
            // The search gave up before it had seen all the ground: only the way straight on from the nearest point is known not to lead there.
            // Not saved.
            steps = StraightOn(end, to);
        }

        lock (_lock)
        {
            bool added = false;
            foreach (var (step, _) in steps)
            {
                if (_closed.TryGetValue(step, out float least) && least <= search.Radius) continue;

                added = true;
                _closed[step] = search.Radius;
                _threaded.Remove(step);
                Changed(step);
            }

            if (!added) return;

            Version++;
        }
    }

    /// <summary>
    /// The walks that fell short whose rim was looked at: the ground reached, the cells of the end and the goal, and the radius.
    /// </summary>
    readonly HashSet<(int Ground, int End, int To, float Radius)> _learned = [];

    /// <summary>
    /// The map <see cref="_learned"/> belongs to, held weakly so replaced snapshots are not kept alive.
    /// </summary>
    WeakReference<NavWorld>? _learnedWorld;

    /// <summary>
    /// The most walks remembered in <see cref="_learned"/>.
    /// </summary>
    const int MostLearned = 64;

    /// <summary>
    /// Whether the last search reached ground this trip has not looked at the rim of, and remembers it.
    /// </summary>
    bool IsNews(NavWorld world, Vector3 end, Vector3 to, float radius)
    {
        var ground = new HashCode();
        foreach (var range in NavQuery.LastSearchReachedRanges()) ground.Add(range);
        var walk = (ground.ToHashCode(), CellOf(end), CellOf(to), radius);
        lock (_lock)
        {
            // One map at a time: what is known of an older one is not asked for again.
            bool same = NavWorld.Is(_learnedWorld, world);
            if (!same || _learned.Count >= MostLearned) _learned.Clear();
            if (!same) _learnedWorld = new(world);
            return _learned.Add(walk);
        }

        static int CellOf(Vector3 p) => CoarseRoute.CellOf(p.Z) * CoarseRoute.Side + CoarseRoute.CellOf(p.X);
    }

    /// <summary>
    /// The cells places count as in (<see cref="DeadEnds.CellFor"/>), on the map they were looked up on, which is held weakly: a group
    /// may not look anything up for long after it was replaced.
    /// </summary>
    readonly Dictionary<(Vector3 At, float Radius), int> _cells = [];
    WeakReference<NavWorld>? _cellsWorld;

    /// <summary>
    /// <see cref="DeadEnds.CellFor"/>, looked up once for each place while the map stays the same.
    /// </summary>
    int CellFor(NavmeshWalkability nav, Vector3 at, float radius)
    {
        var world = nav.World;
        lock (_lock)
        {
            bool same = NavWorld.Is(_cellsWorld, world);
            if (!same || _cells.Count > 64) _cells.Clear();
            if (!same) _cellsWorld = new(world);
            if (_cells.TryGetValue((at, radius), out int known)) return known;
        }

        int cell = DeadEnds.CellFor(nav, at, radius);
        lock (_lock)
            if (NavWorld.Is(_cellsWorld, world) && ReferenceEquals(nav.World, world)) _cells[(at, radius)] = cell;
        return cell;
    }

    /// <summary>
    /// The steps between ground the last search reached and ground it did not, around a way's end and where it was to lead, each with the cell on
    /// the far side.
    /// </summary>
    static List<(int Step, int Far)> RimOfReached(NavmeshWalkability nav, NavWorld world, Vector3 end, Vector3 to)
    {
        var ground = NavQuery.LastSearchReachedRanges();
        int x0 = CoarseRoute.CellOf(MathF.Min(end.X, to.X) - Around), x1 = CoarseRoute.CellOf(MathF.Max(end.X, to.X) + Around);
        int z0 = CoarseRoute.CellOf(MathF.Min(end.Z, to.Z) - Around), z1 = CoarseRoute.CellOf(MathF.Max(end.Z, to.Z) + Around);
        var known = new Dictionary<int, bool?>();
        var steps = new List<(int Step, int Far)>();
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                for (int k = 0; k < 4; k++)
                {
                    var (dx, dz) = CoarseRoute.Directions[k];
                    int nx = x + dx, nz = z + dz;
                    if (nx < 0 || nz < 0 || nx >= CoarseRoute.Side || nz >= CoarseRoute.Side) continue;

                    int cell = z * CoarseRoute.Side + x, next = nz * CoarseRoute.Side + nx;
                    if (Reached(cell) is { } here && Reached(next) is { } there && here != there) steps.Add((DeadEnds.Key(cell, k), here ? next : cell));
                }
            }
        }

        return steps;

        // Null where the map is not loaded or has no ground.
        bool? Reached(int cell)
        {
            if (known.TryGetValue(cell, out var before)) return before;

            var c = CoarseRoute.Centre(cell % CoarseRoute.Side, cell / CoarseRoute.Side);
            bool? found = null;
            if (world.Contains(WorldLayout.ZoneOf(c.X, c.Y)))
            {
                var at = new Vector3(c.X, MathF.Max(nav.TerrainHeight(c.X, c.Y), WorldWater.Height), c.Y);
                if (world.TryFindPolygon(at, CoarseRoute.Cell / 2, out var face, out _)) found = NavKeyRange.Contains(ground, face.Key);
            }

            return known[cell] = found;
        }
    }

    /// <summary>
    /// The step that leads straight on from a way's end; none when it stays in the same cell.
    /// </summary>
    static List<(int Step, int Far)> StraightOn(Vector3 end, Vector3 to)
    {
        var way = new Vector2(to.X - end.X, to.Z - end.Z);
        var on = new Vector2(end.X, end.Z) + Vector2.Normalize(way) * MathF.Min(way.Length(), CoarseRoute.Cell);
        int cx = CoarseRoute.CellOf(end.X), cz = CoarseRoute.CellOf(end.Z);
        int k = Array.IndexOf(CoarseRoute.Directions, (CoarseRoute.CellOf(on.X) - cx, CoarseRoute.CellOf(on.Y) - cz));
        return k >= 0 ? [(DeadEnds.Key(cz * CoarseRoute.Side + cx, k), 0)] : [];
    }

    /// <summary>
    /// One search of the trip: it learns from the walks that fall short, and plans over the grid with the known steps closed.
    /// </summary>
    sealed class Search(WayMemory memory, float radius, float roadStretch) : RouteGuide
    {
        /// <summary>
        /// Where the last walk towards a place it could not reach ended.
        /// </summary>
        public Vector3? Short { get; private set; }

        /// <summary>
        /// The size it is for.
        /// </summary>
        public float Radius => radius;

        /// <summary>
        /// The walls it found, for the save: the map, the end of the walk, where that was headed, and the steps with the cell not reached.
        /// </summary>
        public List<(NavWorld World, Vector3 End, Vector3 To, List<(int Step, int Far)> Steps)> Finds { get; } = [];

        /// <inheritdoc/>
        public override float RoadStretch => roadStretch;

        /// <inheritdoc/>
        public override void Walked(NavmeshWalkability nav, NavWorld world, Vector3 to, PathResult path)
        {
            if (!path.Found || path.Points.Count == 0) return;

            var end = path.Points[^1];
            if (Vector2.Distance(new(end.X, end.Z), new(to.X, to.Z)) <= NavQuery.GoalSnap) return;

            Short = end;
            memory.Learn(nav, world, end, to, this);
        }

        /// <inheritdoc/>
        public override bool LeavesRoad()
        {
            if (!memory.LeavesShutRoads) return false;

            return memory.OffRoads = true;
        }

        /// <inheritdoc/>
        public override List<Vector3> Rough(NavmeshWalkability nav, Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut)
        {
            int start = memory.CellFor(nav, from, radius), goal = memory.CellFor(nav, to, radius);
            int tests = 0;
            memory.Settle(nav);
            for (int look = 0; ; look++)
            {
                // The saved dead ends are left out of the first plan; only those it runs into are looked at.
                var route = nav.Coarse.Find(start, goal, from, to, water, shut, memory.BarredFor(radius));
                if (look >= MostLooks) return route;
                if (memory.Saves && memory.LookAlong(nav, route, radius, ref tests)) continue;

                memory.Shut(nav, route, radius, ref tests, out bool more);
                if (!more) return route;
            }
        }
    }
}
