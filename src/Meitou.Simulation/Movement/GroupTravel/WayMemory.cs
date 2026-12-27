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
            foreach (var step in _looked.Where(l => l.Value.Mesh is null).Select(l => l.Key).ToList()) _looked.Remove(step);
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
                _changes++;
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
    static IEnumerable<int> Steps(IReadOnlyList<Vector3> path)
    {
        for (int i = 1; i < path.Count; i++)
        {
            var (a, b) = (path[i - 1], path[i]);
            int x = CoarseRoute.CellOf(a.X), z = CoarseRoute.CellOf(a.Z);
            int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)) / (CoarseRoute.Cell * 0.5f)));
            for (int s = 1; s <= samples; s++)
            {
                var p = Vector3.Lerp(a, b, s / (float)samples);
                int nx = CoarseRoute.CellOf(p.X), nz = CoarseRoute.CellOf(p.Z);
                int k = Array.IndexOf(CoarseRoute.Directions, (nx - x, nz - z));
                if (k >= 0) yield return DeadEnds.Key(z * CoarseRoute.Side + x, k);
                (x, z) = (nx, nz);
            }
        }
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
            if (_changes == changes) (_barred, _barredRadius, _barredChanges) = (own, radius, changes);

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
    bool LookAlong(NavmeshWalkability nav, List<Vector3> route, float radius)
    {
        var steps = new HashSet<int>();
        foreach (int step in Steps(route))
            if (saved.Shuts(step, radius) && !Looked(step) && !steps.Contains(step)) steps.UnionWith(saved.InZoneOf(step, radius));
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
                    _closed.Remove(step);
                }

                _changes++;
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
        foreach (int step in Steps(way))
        {
            if (!DeadEnds.EndsLoaded(nav, step)) continue;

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
                _changes++;
            }

            return true;
        }

        var mesh = DeadEnds.MeshOf(nav, step);
        lock (_lock)
        {
            if (_open.TryGetValue(step, out var o) && o.Radius >= radius && ReferenceEquals(o.Mesh, mesh)) return false;
        }

        tests++;
        bool shut = saved.Test(nav, step, radius, Saves) == DeadEnds.Found.Blocked;
        lock (_lock)
        {
            if (!shut) _open[step] = (radius, mesh);
            else if (Saves) _looked[step] = (radius, mesh);
            else _closed[step] = radius;
            if (shut) _changes++;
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
            steps = RimOfReached(nav, world, end, to);
            search.Finds.Add((world, end, to, steps));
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
            }

            if (!added) return;

            Version++;
            _changes++;
        }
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
        public override List<Vector3> Rough(NavmeshWalkability nav, Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut)
        {
            int start = DeadEnds.CellFor(nav, from, radius), goal = DeadEnds.CellFor(nav, to, radius);
            int tests = 0;
            memory.Settle(nav);
            for (int look = 0; ; look++)
            {
                // The saved dead ends are left out of the first plan; only those it runs into are looked at.
                var route = nav.Coarse.Find(start, goal, from, to, water, shut, memory.BarredFor(radius));
                if (look >= MostLooks) return route;
                if (memory.Saves && memory.LookAlong(nav, route, radius)) continue;

                memory.Shut(nav, route, radius, ref tests, out bool more);
                if (!more) return route;
            }
        }
    }
}
