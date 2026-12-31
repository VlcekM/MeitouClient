using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The dead ends found in a world, kept in its save: steps of the coarse terrain grid (<see cref="CoarseRoute"/>) that a wall or cliff stands in the
/// way of, and places where a road does not lead on, each with the smallest radius known to be stopped there. Nothing is dropped when the map
/// changes: a route that would cross one has it looked at again (<see cref="Look"/>). Used on the path threads.
/// </summary>
sealed class DeadEnds
{
    /// <summary>
    /// How far round a step its two ends may be joined by a way for the step to be open.
    /// </summary>
    const float Beside = 450;

    /// <summary>
    /// The radii a new find is tried with below the walker's own: next to nothing, and a person's.
    /// </summary>
    static readonly float[] Sizes = [0.5f, 4];

    /// <summary>
    /// The most steps and roads kept.
    /// </summary>
    internal const int MostSteps = SaveDeadEnds.MostSteps, MostRoads = SaveDeadEnds.MostRoads;

    /// <summary>
    /// Held while the steps and roads are read or changed.
    /// </summary>
    readonly Lock _lock = new();

    /// <summary>
    /// By the step: its cell times 4 plus its direction, 0 to 3.
    /// </summary>
    readonly Dictionary<int, float> _steps = [];

    /// <summary>
    /// The steps by the zone they begin in, and the roads by the zone their way on led to: a look at a zone goes through its own only.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, HashSet<int>> _stepsIn = [];
    readonly Dictionary<ZoneCoordinate, List<SaveDeadEnds.RoadEnd>> _roadsIn = [];

    /// <summary>
    /// The file as it was written last; null: something has changed since.
    /// </summary>
    byte[]? _file;

    /// <summary>
    /// Counts the changes.
    /// </summary>
    int _edits;
    /// <summary>
    /// The roads that do not lead on.
    /// </summary>
    readonly List<SaveDeadEnds.RoadEnd> _roads = [];

    /// <summary>
    /// What a look at a saved place found.
    /// </summary>
    internal enum Found
    {
        Blocked, Open,

        /// <summary>
        /// The map there is not loaded.
        /// </summary>
        Unknown,

        /// <summary>
        /// One end lies on no ground, or on a scrap of it such as a ledge or a roof: it says nothing of the ground beside it.
        /// </summary>
        NoGround,
    }

    /// <summary>
    /// How many steps and roads are known.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_lock) return _steps.Count + _roads.Count;
        }
    }

    /// <summary>
    /// Whether a walker gets from one place on a route to the next, across the edge of two cells whose middles may have a wall between.
    /// </summary>
    public static bool Passes(NavmeshWalkability nav, Vector3 a, Vector3 b, float radius) =>
        Way(nav, OnGround(nav, a), OnGround(nav, b), Beside, radius, []) == Found.Open;

    static Vector3 OnGround(NavmeshWalkability nav, Vector3 p) => p with { Y = MathF.Max(nav.TerrainHeight(p.X, p.Z), WorldWater.Height) };

    /// <summary>
    /// Drops a step that a route gets across after all.
    /// </summary>
    public void Drop(int step)
    {
        lock (_lock) Remove(step);
    }

    /// <summary>
    /// Saves a step. The caller holds the lock, as for all of these.
    /// </summary>
    void Put(int step, float radius)
    {
        (_file, _edits) = (null, _edits + 1);
        if (!_steps.ContainsKey(step))
        {
            var zone = ZoneOf(step);
            if (!_stepsIn.TryGetValue(zone, out var there)) _stepsIn[zone] = there = [];
            there.Add(step);
        }

        _steps[step] = radius;
    }

    void Remove(int step)
    {
        if (!_steps.Remove(step)) return;

        (_file, _edits) = (null, _edits + 1);
        _stepsIn[ZoneOf(step)].Remove(step);
    }

    void Add(SaveDeadEnds.RoadEnd road)
    {
        (_file, _edits) = (null, _edits + 1);
        _roads.Add(road);
        var zone = WorldLayout.ZoneOf(road.To.X, road.To.Z);
        if (!_roadsIn.TryGetValue(zone, out var there)) _roadsIn[zone] = there = [];
        there.Add(road);
    }

    void Remove(SaveDeadEnds.RoadEnd road)
    {
        if (!_roads.Remove(road)) return;

        (_file, _edits) = (null, _edits + 1);
        _roadsIn[WorldLayout.ZoneOf(road.To.X, road.To.Z)].Remove(road);
    }

    static ZoneCoordinate ZoneOf(int step)
    {
        var c = Centre(step / 4);
        return WorldLayout.ZoneOf(c.X, c.Y);
    }

    /// <summary>
    /// The roads known not to lead on for this radius that end within <paramref name="reach"/> of a road's stretches.
    /// </summary>
    List<SaveDeadEnds.RoadEnd> RoadsNear(IReadOnlyList<RoadWaypoint> road, int from, float radius, float reach)
    {
        var zones = new HashSet<ZoneCoordinate>();
        for (int i = Math.Max(1, from); i < road.Count; i++)
        {
            var (a, b) = (road[i - 1].Position, road[i].Position);
            var min = WorldLayout.ZoneOf(MathF.Min(a.X, b.X) - reach, MathF.Min(a.Z, b.Z) - reach);
            var max = WorldLayout.ZoneOf(MathF.Max(a.X, b.X) + reach, MathF.Max(a.Z, b.Z) + reach);
            for (int z = min.Y; z <= max.Y; z++)
                for (int x = min.X; x <= max.X; x++) zones.Add(new(x, z));
        }

        return [.. zones.Where(_roadsIn.ContainsKey).SelectMany(z => _roadsIn[z]).Where(r => r.Radius <= radius)];
    }

    /// <summary>
    /// The save's file of dead ends; null when none is known.
    /// </summary>
    public byte[]? Write()
    {
        // Planning waits for the copy only, not for the sorting.
        int[] steps;
        float[] radii;
        SaveDeadEnds.RoadEnd[] roads;
        int edits;
        lock (_lock)
        {
            if (_file is { } same) return same;

            steps = [.. _steps.Keys];
            radii = [.. _steps.Values];
            roads = [.. _roads];
            edits = _edits;
        }

        Array.Sort(steps, radii);
        var file = new SaveDeadEnds(CoarseRoute.Side, [.. steps.Zip(radii)], roads).Write();
        lock (_lock)
            if (_edits == edits) _file = file;
        return file;
    }

    /// <summary>
    /// Takes the dead ends of a save's file, none when it is null; false: it cannot be read, and none are known. Those of a grid with other cells are
    /// dropped.
    /// </summary>
    public bool Load(byte[]? file)
    {
        var saved = SaveDeadEnds.Read(file);
        lock (_lock)
        {
            _steps.Clear();
            _roads.Clear();
            _stepsIn.Clear();
            _roadsIn.Clear();
            (_file, _edits) = (null, _edits + 1);
            if (saved is null) return false;
            if (saved.GridSide != CoarseRoute.Side) return true;

            foreach (var (step, radius) in saved.Steps)
                if (IsStep(step) && float.IsFinite(radius)) Put(step, radius);
            foreach (var road in saved.Roads)
                if (Places.Valid(road.End) && Places.Valid(road.To) && float.IsFinite(road.Radius)) Add(road);
        }

        return true;

        // A damaged file may hold anything.
        static bool IsStep(int step) => step >= 0 && step < CoarseRoute.Side * CoarseRoute.Side * 4
            && Next(step / 4, step % 4) is >= 0 and < CoarseRoute.Side * CoarseRoute.Side;
    }

    #region Steps

    /// <summary>
    /// The key of the step from <paramref name="cell"/> in the grid's direction <paramref name="k"/> (0 to 7), the same from both ends.
    /// </summary>
    public static int Key(int cell, int k) => k < 4 ? cell * 4 + k : Next(cell, k) * 4 + k - 4;

    /// <summary>
    /// The cell one step on in the grid's direction <paramref name="k"/>.
    /// </summary>
    public static int Next(int cell, int k) => cell + CoarseRoute.Directions[k].Dz * CoarseRoute.Side + CoarseRoute.Directions[k].Dx;

    /// <summary>
    /// The two cells of a step.
    /// </summary>
    static (int Cell, int Next) Cells(int step) => (step / 4, Next(step / 4, step % 4));

    /// <summary>
    /// The middle of a cell.
    /// </summary>
    static Vector2 Centre(int cell) => CoarseRoute.Centre(cell % CoarseRoute.Side, cell / CoarseRoute.Side);

    /// <summary>
    /// The middle of a cell on the ground, or on the water over it.
    /// </summary>
    static Vector3 Ground(NavmeshWalkability nav, int cell)
    {
        var c = Centre(cell);
        return new(c.X, MathF.Max(nav.TerrainHeight(c.X, c.Y), WorldWater.Height), c.Y);
    }

    /// <summary>
    /// Whether a step is saved as shut for this radius.
    /// </summary>
    public bool Shuts(int step, float radius)
    {
        lock (_lock) return _steps.TryGetValue(step, out float least) && least <= radius;
    }

    /// <summary>
    /// The saved steps that shut out this radius and begin in the zone of <paramref name="step"/>.
    /// </summary>
    public List<int> InZoneOf(int step, float radius)
    {
        lock (_lock) return _stepsIn.TryGetValue(ZoneOf(step), out var there) ? [.. there.Where(s => _steps[s] <= radius)] : [];
    }

    /// <summary>
    /// Looks whether a saved step is still shut for this radius. One that is open is dropped; one open only for those it was found with is kept for
    /// the larger ones. Unknown: the map there is not loaded; <paramref name="missing"/> has the zones.
    /// </summary>
    public Found Look(NavmeshWalkability nav, int step, float radius, ICollection<ZoneCoordinate> missing)
    {
        var (a, b) = Cells(step);
        var (from, to) = (Ground(nav, a), Ground(nav, b));
        var found = Way(nav, from, to, Beside, radius, missing);
        if (found == Found.Unknown) return found;
        if (found == Found.NoGround) found = Found.Blocked;

        float least;
        lock (_lock)
        {
            if (!_steps.TryGetValue(step, out least)) return found;

            if (found == Found.Open)
            {
                Remove(step);
                return found;
            }
        }

        if (least < radius && Way(nav, from, to, Beside, least, missing) == Found.Open)
        {
            lock (_lock)
                if (_steps.TryGetValue(step, out float now) && now < radius) Put(step, radius);
        }

        return found;
    }

    /// <summary>
    /// Saves the steps a search has found shut, of those with a wall and not only a closed door between: what the walker reached, seen from the place
    /// it wanted to get to with every door open, has to be out of reach too, and each step's own ends must not be joined close by.
    /// </summary>
    /// <param name="steps">The steps with their far cell, the one not reached.</param>
    public void Save(NavmeshWalkability nav, NavWorld world, Vector3 end, Vector3 to, float radius, IEnumerable<(int Step, int Far)> steps, bool road)
    {
        // A trip comes to the same dead end again and again: what is saved needs no search from the far side.
        List<(int Step, int Far)> fresh;
        lock (_lock)
        {
            fresh = [.. steps.Where(s => !_steps.TryGetValue(s.Step, out float least) || least > radius)];
            road = road && _roads.Count < MostRoads && !_roads.Exists(r => Vector3.Distance(r.To, to) < 100 && Vector3.Distance(r.End, end) < 100);
        }

        if (fresh.Count == 0 && !road) return;

        var agent = NavAdapter.AgentFor(radius, default, 0);
        var query = new NavQuery(world);
        var back = query.FindPathToward(to, end, agent);
        if (!back.Found || RoutePlan.Meets(back.Points[^1], end) || !NavQuery.LastSearchExhaustive) return;

        var ground = NavQuery.LastSearchReachedRanges();
        var none = new List<ZoneCoordinate>();
        if (road && Smallest(end, to, RoadReach(end, to)) is { } least)
            lock (_lock)
                if (_roads.Count < MostRoads && !_roads.Exists(r => Vector3.Distance(r.To, to) < 100 && Vector3.Distance(r.End, end) < 100))
                {
                    Add(new SaveDeadEnds.RoadEnd(end, to, least));
                }

        foreach (var (step, far) in fresh)
        {
            if (!world.TryFindPolygon(Ground(nav, far), CoarseRoute.Cell / 2, out var face, out _) || !NavKeyRange.Contains(ground, face.Key)) continue;

            var (a, b) = Cells(step);
            if (Smallest(Ground(nav, a), Ground(nav, b), Beside) is not { } size) continue;

            lock (_lock)
            {
                if (_steps.TryGetValue(step, out float before) ? before <= size : _steps.Count >= MostSteps) continue;

                Put(step, size);
            }
        }

        float? Smallest(Vector3 a, Vector3 b, float reach) =>
            Way(nav, a, b, reach, radius, none) == Found.Blocked ? SmallestOf(nav, a, b, reach, radius) : null;
    }

    /// <summary>
    /// The smallest radius with no way there, where this one has none.
    /// </summary>
    static float SmallestOf(NavmeshWalkability nav, Vector3 a, Vector3 b, float reach, float radius)
    {
        foreach (float size in Sizes)
            if (size < radius && Way(nav, a, b, reach, size, []) == Found.Blocked) return size;

        return radius;
    }

    /// <summary>
    /// Tests a step on the loaded map; one found shut is saved.
    /// </summary>
    public Found Test(NavmeshWalkability nav, int step, float radius, bool save)
    {
        var (a, b) = Cells(step);
        var (from, to) = (Ground(nav, a), Ground(nav, b));
        var found = Way(nav, from, to, Beside, radius, []);
        if (found != Found.Blocked || !save) return found;

        float size = SmallestOf(nav, from, to, Beside, radius);
        lock (_lock)
            if (_steps.TryGetValue(step, out float before) ? size < before : _steps.Count < MostSteps)
            {
                Put(step, size);
            }

        return found;
    }

    #endregion

    #region Roads

    /// <summary>
    /// How far from the middle of a road's dead end a way past it may go.
    /// </summary>
    static float RoadReach(Vector3 a, Vector3 b) => Vector3.Distance(a, b) / 2 + 600;

    /// <summary>
    /// Whether a saved dead end still shuts the road for this radius. One not on the loaded map counts as there.
    /// </summary>
    public bool ShutsRoad(NavmeshWalkability nav, IReadOnlyList<RoadWaypoint> road, int from, float radius, ICollection<ZoneCoordinate> missing)
    {
        SaveDeadEnds.RoadEnd[] known;
        lock (_lock) known = [.. RoadsNear(road, from, radius, 60)];
        foreach (var r in known)
        {
            bool on = false;
            for (int i = Math.Max(1, from); i < road.Count && !on; i++)
                on = SharedWay.SegmentDistance(new(r.To.X, r.To.Z), new(road[i - 1].Position.X, road[i - 1].Position.Z),
                    new(road[i].Position.X, road[i].Position.Z), out _) < 60;
            if (!on) continue;
            if (Way(nav, r.End, r.To, RoadReach(r.End, r.To), radius, missing) != Found.Open) return true;

            lock (_lock)
            {
                Remove(r);
            }
        }

        return false;
    }

    /// <summary>
    /// The cell a place counts as in: its own, or where something stands between it and the middle of that one, the nearest whose middle it gets to.
    /// </summary>
    public static int CellFor(NavmeshWalkability nav, Vector3 at, float radius)
    {
        int x = CoarseRoute.CellOf(at.X), z = CoarseRoute.CellOf(at.Z), own = z * CoarseRoute.Side + x;
        if (Way(nav, at, Ground(nav, own), Beside, radius, []) is Found.Open or Found.Unknown) return own;

        var near = from dz in Enumerable.Range(-1, 3)
            from dx in Enumerable.Range(-1, 3)
            where (dx, dz) != (0, 0) && x + dx >= 0 && z + dz >= 0 && x + dx < CoarseRoute.Side && z + dz < CoarseRoute.Side
            let cell = (z + dz) * CoarseRoute.Side + x + dx
            orderby Vector2.Distance(Centre(cell), new(at.X, at.Z))
            select cell;
        foreach (int cell in near)
            if (Way(nav, at, Ground(nav, cell), Beside, radius, []) == Found.Open) return cell;

        return own;
    }

    /// <summary>
    /// The steps of the cells round the one a step begins in.
    /// </summary>
    public static IEnumerable<int> Near(int step)
    {
        int x = step / 4 % CoarseRoute.Side, z = step / 4 / CoarseRoute.Side;
        for (int cz = z - 1; cz <= z + 1; cz++)
            for (int cx = x - 1; cx <= x + 1; cx++)
                for (int k = 0; k < 4; k++)
                {
                    var (dx, dz) = CoarseRoute.Directions[k];
                    if (Inside(cx, cz) && Inside(cx + dx, cz + dz)) yield return (cz * CoarseRoute.Side + cx) * 4 + k;
                }

        static bool Inside(int x, int z) => x >= 0 && z >= 0 && x < CoarseRoute.Side && z < CoarseRoute.Side;
    }

    /// <summary>
    /// The loaded map of the zone a step begins in.
    /// </summary>
    public static ZoneNavMesh? MeshOf(NavmeshWalkability nav, int step)
    {
        var c = Centre(step / 4);
        var zone = WorldLayout.ZoneOf(c.X, c.Y);
        // Zones come and go meanwhile: one and the same world for all of it.
        var world = nav.World;
        return world.Contains(zone) && world.TryFindPolygon(Ground(nav, step / 4), CoarseRoute.Cell, out var face, out _) ? world.Mesh(face.Zone) : null;
    }

    /// <summary>
    /// Whether the map a look at this step needs is loaded.
    /// </summary>
    public static bool Loaded(NavmeshWalkability nav, int step)
    {
        var (a, b) = Cells(step);
        var middle = (Centre(a) + Centre(b)) / 2;
        return Zones(new(middle.X, 0, middle.Y), Beside).All(nav.World.Contains);
    }

    /// <summary>
    /// Whether both ends of a step are on the loaded map, if not all the ground round it.
    /// </summary>
    public static bool EndsLoaded(NavmeshWalkability nav, int step)
    {
        var (a, b) = (Centre(step / 4), Centre(Next(step / 4, step % 4)));
        var world = nav.World;
        return world.Contains(WorldLayout.ZoneOf(a.X, a.Y)) && world.Contains(WorldLayout.ZoneOf(b.X, b.Y));
    }

    /// <summary>
    /// Whether what is loaded shows no way from one end of a step to the other. More of the map may still show one: not to be saved.
    /// </summary>
    public static bool SeemsShut(NavmeshWalkability nav, int step, float radius) =>
        Way(nav, Ground(nav, step / 4), Ground(nav, Next(step / 4, step % 4)), Beside, radius, null) == Found.Blocked;

    /// <summary>
    /// The zones of the world within reach of a place.
    /// </summary>
    static IEnumerable<ZoneCoordinate> Zones(Vector3 middle, float reach)
    {
        var min = WorldLayout.ZoneOf(middle.X - reach, middle.Z - reach);
        var max = WorldLayout.ZoneOf(middle.X + reach, middle.Z + reach);
        for (int z = min.Y; z <= max.Y; z++)
            for (int x = min.X; x <= max.X; x++)
                if (new ZoneCoordinate(x, z) is { IsInsideGrid: true } zone) yield return zone;
    }

    /// <summary>
    /// Whether a walker gets from a to b, every door open, without going farther than <paramref name="reach"/> from the middle.
    /// </summary>
    /// <param name="missing">Takes the zones that are not loaded; null: what is loaded has to do.</param>
    static Found Way(NavmeshWalkability nav, Vector3 a, Vector3 b, float reach, float radius, ICollection<ZoneCoordinate>? missing)
    {
        var world = nav.World;
        var middle = (a + b) / 2;
        bool loaded = true;
        foreach (var zone in Zones(middle, reach))
        {
            if (world.Contains(zone)) continue;

            if (missing is null) continue;

            loaded = false;
            if (!missing.Contains(zone)) missing.Add(zone);
        }

        if (!loaded) return Found.Unknown;

        if (!world.TryFindPolygon(a, CoarseRoute.Cell / 2, out _, out var from) || !world.TryFindPolygon(b, CoarseRoute.Cell / 2, out _, out var to))
            return Found.NoGround;

        var agent = NavAdapter.AgentFor(radius, default, 0) with { Guide = new CrossingRules { Middle = new(middle.X, middle.Z), Reach = reach } };
        var query = new NavQuery(world);
        var way = query.FindPathToward(from, to, agent);
        if (way.Found && RoutePlan.Meets(way.Points[^1], to)) return Found.Open;
        if (Scrap(from)) return Found.NoGround;

        _ = query.FindPathToward(to, from, agent);
        return Scrap(to) ? Found.NoGround : Found.Blocked;

        // Whether the ground the last search covered from here ends on nearly every side at once.
        bool Scrap(Vector3 at)
        {
            var ground = NavQuery.LastSearchReachedRanges();
            int sides = 0;
            for (int i = 0; i < 8; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.PI / 4);
                var p = new Vector3(at.X + 150 * cos, 0, at.Z + 150 * sin);
                p.Y = MathF.Max(nav.TerrainHeight(p.X, p.Z), WorldWater.Height);
                if (world.TryFindPolygon(p, 30, out var face, out _) && NavKeyRange.Contains(ground, face.Key)) sides++;
            }

            return sides < 2;
        }
    }

    #endregion
}
