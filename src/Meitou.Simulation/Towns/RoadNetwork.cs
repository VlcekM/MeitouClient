using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Towns;

/// <summary>
/// The road network off-screen squads travel by (docs/game/factions-squads-towns.md "Off-screen world", roads): each ROAD with 2 points or more and a
/// positive <c>length</c> is an edge between its <c>start</c> and <c>end</c> junctions, costing its <c>length</c>; roads naming one junction number
/// meet only where their ends lie within <see cref="JunctionReach"/> of each other. <see cref="Route"/> applies the original's rule for a trip; the
/// result is the points to walk through. Read-only once built, so any thread may ask.
/// </summary>
public sealed class RoadNetwork
{
    /// <summary>
    /// Trips this long or shorter go straight for off-screen squads (<b>Verified</b>, <c>AbstractMovementBase::setDestination</c>
    /// <c>0x14065fbf0</c>).
    /// </summary>
    public const float MinTrip = 10000;
    /// <summary>
    /// Trips this long or shorter go straight for loaded walkers (<b>Verified</b>, <c>CharMovement::setDestination</c> <c>0x140661270</c>).
    /// </summary>
    public const float LoadedMinTrip = 1000;
    /// <summary>
    /// How far from a trip's ends a road may be joined (<b>Verified</b>, X/Z).
    /// </summary>
    public const float JoinRange = 20000;
    /// <summary>
    /// The edge of a grid cell of the road segments (X/Z).
    /// </summary>
    const float Cell = 2000;
    /// <summary>
    /// Largest cell count flattened into a dense grid array (<see cref="_cells"/>); sparser networks fall back to <see cref="_grid"/>.
    /// </summary>
    const int MaxDenseCells = 65536;
    /// <summary>
    /// How near (X/Z) a road's end must lie to a junction of its <c>start</c> or <c>end</c> number to meet it there; farther, the number names another
    /// junction. Engine choice: the original keys its junctions by number alone (one map for the whole level, the road list loader
    /// <c>FUN_14045eb80</c>, <b>Verified</b>), but the base level gives some numbers to two places up to 150k apart (5: by Rot and 11486, -47327), so
    /// a route there hopped across the world on a road's short <c>length</c>. Roads that meet share their end point exactly in the level data
    /// (<b>Observed</b>: every other base and mod road end lies on its junction; the far ones are 1600 or more off).
    /// </summary>
    public const float JunctionReach = 100;

    /// <summary>
    /// A road: its ROAD record's id, its points (X/Z), each point's share of the way along it (0..1), its <c>length</c>, its <c>width</c> and its
    /// two junctions.
    /// </summary>
    sealed record Road(string Id, Vector2[] Points, float[] Along, float Length, float Width, int From, int To);

    /// <summary>
    /// One road segment placed in a grid cell, with its dense segment id (<c>0.._segmentCount - 1</c>) for stamp deduplication.
    /// </summary>
    readonly record struct CellSegment(int Road, int Segment, int Id);

    /// <summary>
    /// Reusable per-thread buffers for <see cref="Nearest"/> and <see cref="Search"/> so rejected road checks allocate nothing.
    /// </summary>
    sealed class QueryScratch
    {
        /// <summary>
        /// Last <see cref="SeenStamp"/> at which each segment id was visited.
        /// </summary>
        public int[] Seen = [];
        /// <summary>
        /// Monotonic stamp for <see cref="Seen"/>.
        /// </summary>
        public int SeenStamp;
        /// <summary>
        /// Best A* g-score per junction.
        /// </summary>
        public float[] Cost = [];
        /// <summary>
        /// Last <see cref="SearchStamp"/> at which <see cref="Cost"/> was written for each junction.
        /// </summary>
        public int[] CostStamp = [];
        /// <summary>
        /// Incoming road index (-1 for seed junctions) for each reached junction.
        /// </summary>
        public int[] Back = [];
        /// <summary>
        /// Last <see cref="SearchStamp"/> at which each junction was popped from <see cref="Open"/>.
        /// </summary>
        public int[] ClosedStamp = [];
        /// <summary>
        /// Monotonic stamp for <see cref="CostStamp"/> and <see cref="ClosedStamp"/>.
        /// </summary>
        public int SearchStamp;
        /// <summary>
        /// A* priority queue.
        /// </summary>
        public PriorityQueue<int, float> Open { get; } = new();
        /// <summary>
        /// Reconstructed road chain for <see cref="AppendRoutePoints"/>.
        /// </summary>
        public List<(int Road, int To)> Chain { get; } = [];
        /// <summary>
        /// Reusable inner-point buffer for <see cref="Route(Vector2, Vector2, float, float)"/>.
        /// </summary>
        public List<(Vector2 Point, float Width)> ScratchPoints { get; } = [];

        /// <summary>
        /// Advances and returns the next <see cref="SeenStamp"/>, growing <see cref="Seen"/> to <paramref name="segments"/> when needed.
        /// </summary>
        public int NextSeen(int segments)
        {
            if (Seen.Length < segments) Seen = new int[segments];
            if (++SeenStamp == int.MaxValue)
            {
                Array.Clear(Seen);
                SeenStamp = 1;
            }
            return SeenStamp;
        }

        /// <summary>
        /// Advances and returns the next <see cref="SearchStamp"/>, growing junction arrays to <paramref name="junctions"/> when needed.
        /// </summary>
        public int NextSearch(int junctions)
        {
            if (Cost.Length < junctions)
            {
                Cost = new float[junctions];
                CostStamp = new int[junctions];
                Back = new int[junctions];
                ClosedStamp = new int[junctions];
            }
            if (++SearchStamp == int.MaxValue)
            {
                Array.Clear(CostStamp);
                Array.Clear(ClosedStamp);
                SearchStamp = 1;
            }
            Open.Clear();
            return SearchStamp;
        }
    }

    /// <summary>
    /// Thread-local scratch space for concurrent <see cref="Route"/> calls.
    /// </summary>
    [ThreadStatic]
    static QueryScratch? s_scratch;

    /// <summary>
    /// The roads.
    /// </summary>
    readonly List<Road> _roads = [];
    /// <summary>
    /// The junctions' places.
    /// </summary>
    readonly List<Vector2> _junctions = [];
    /// <summary>
    /// The roads of each junction.
    /// </summary>
    readonly List<List<int>> _edges = [];
    /// <summary>
    /// The road segments crossing each grid cell (fallback when the bounding box exceeds <see cref="MaxDenseCells"/>).
    /// </summary>
    readonly Dictionary<(int, int), CellSegment[]> _grid = [];
    /// <summary>
    /// Dense row-major cell grid over <see cref="_lowX"/>..<see cref="_highX"/> and <see cref="_lowZ"/>..<see cref="_highZ"/>; null when sparse.
    /// </summary>
    readonly CellSegment[]?[]? _cells;
    /// <summary>
    /// Dense grid width in cells (<see cref="_highX"/> - <see cref="_lowX"/> + 1).
    /// </summary>
    readonly int _gridWidth;
    /// <summary>
    /// Total number of polyline segments across all roads.
    /// </summary>
    readonly int _segmentCount;
    /// <summary>
    /// Widest road <c>width</c> across all roads in this network.
    /// </summary>
    readonly float _maxWidth;
    /// <summary>
    /// The grid cells any road crosses lie within these (none when the low one passes the high one).
    /// </summary>
    int _lowX = int.MaxValue, _lowZ = int.MaxValue, _highX = int.MinValue, _highZ = int.MinValue;

    /// <summary>
    /// The number of roads.
    /// </summary>
    public int Count => _roads.Count;

    /// <summary>
    /// Widest road <c>width</c> in the network (0 when empty).
    /// </summary>
    public float MaxWidth => _maxWidth;

    /// <summary>
    /// Builds the network from the level's roads (a road with fewer than 2 points or no length is left out).
    /// </summary>
    public RoadNetwork(IEnumerable<RoadPath> paths)
    {
        var junctionsOf = new Dictionary<int, List<int>>();
        var rawGrid = new Dictionary<(int, int), List<CellSegment>>();

        int Junction(int number, Vector2 at)
        {
            if (!junctionsOf.TryGetValue(number, out var places)) junctionsOf[number] = places = [];

            foreach (int known in places)
                if (Vector2.Distance(_junctions[known], at) <= JunctionReach) return known;

            int j = _junctions.Count;
            places.Add(j);
            _junctions.Add(at);
            _edges.Add([]);
            return j;
        }

        int segId = 0;
        foreach (var path in paths)
        {
            if (path.Points.Count < 2 || path.Length <= 0) continue;

            var points = path.Points.Select(p => new Vector2(p.X, p.Z)).ToArray();
            var along = new float[points.Length];
            for (int i = 1; i < points.Length; i++) along[i] = along[i - 1] + Vector2.Distance(points[i - 1], points[i]);

            float total = along[^1];
            for (int i = 0; i < along.Length; i++) along[i] = total > 0 ? along[i] / total : 0;

            int from = Junction(path.Start, points[0]), to = Junction(path.End, points[^1]);
            int index = _roads.Count;
            float width = MathF.Max(0, path.Width);
            if (width > _maxWidth) _maxWidth = width;

            _roads.Add(new Road(path.StringId, points, along, path.Length, width, from, to));
            _edges[from].Add(index);
            if (to != from) _edges[to].Add(index);

            segId = AddSegments(rawGrid, index, points, segId);
        }

        _segmentCount = segId;
        if (_lowX > _highX || _lowZ > _highZ) return;

        _cells = DenseCells(rawGrid, out _gridWidth);
        if (_cells is not null) return;

        foreach (var (key, list) in rawGrid) _grid[key] = [.. list];
    }

    /// <summary>
    /// Enters road <paramref name="index"/>'s segments into every cell of <paramref name="rawGrid"/> their boxes touch, numbering them from
    /// <paramref name="segId"/> and widening the grid's bounds; the next free segment number.
    /// </summary>
    int AddSegments(Dictionary<(int, int), List<CellSegment>> rawGrid, int index, Vector2[] points, int segId)
    {
        for (int s = 0; s + 1 < points.Length; s++)
        {
            var entry = new CellSegment(index, s, segId++);
            var (a, b) = (points[s], points[s + 1]);

            for (int cx = CellOf(MathF.Min(a.X, b.X)); cx <= CellOf(MathF.Max(a.X, b.X)); cx++)
            {
                for (int cz = CellOf(MathF.Min(a.Y, b.Y)); cz <= CellOf(MathF.Max(a.Y, b.Y)); cz++)
                {
                    if (!rawGrid.TryGetValue((cx, cz), out var list)) rawGrid[(cx, cz)] = list = [];

                    list.Add(entry);
                    (_lowX, _highX) = (Math.Min(_lowX, cx), Math.Max(_highX, cx));
                    (_lowZ, _highZ) = (Math.Min(_lowZ, cz), Math.Max(_highZ, cz));
                }
            }
        }

        return segId;
    }

    /// <summary>
    /// The cells of <paramref name="rawGrid"/> as one array over the grid's bounds, <paramref name="gridWidth"/> cells a row; null (and 0) when
    /// the bounds span more than <see cref="MaxDenseCells"/>, where the cells stay in the dictionary.
    /// </summary>
    CellSegment[]?[]? DenseCells(Dictionary<(int, int), List<CellSegment>> rawGrid, out int gridWidth)
    {
        gridWidth = 0;
        long width = (long)_highX - _lowX + 1;
        long height = (long)_highZ - _lowZ + 1;
        if (width > MaxDenseCells || height > MaxDenseCells || width * height > MaxDenseCells) return null;

        gridWidth = (int)width;
        var cells = new CellSegment[]?[width * height];
        foreach (var ((cx, cz), list) in rawGrid) cells[(cz - _lowZ) * gridWidth + (cx - _lowX)] = [.. list];

        return cells;
    }

    /// <summary>
    /// The segments stored in grid cell (<paramref name="cx"/>, <paramref name="cz"/>), or null when empty or out of bounds.
    /// </summary>
    CellSegment[]? CellAt(int cx, int cz)
    {
        if (cx < _lowX || cx > _highX || cz < _lowZ || cz > _highZ) return null;
        if (_cells is not null) return _cells[(cz - _lowZ) * _gridWidth + (cx - _lowX)];
        return _grid.TryGetValue((cx, cz), out var list) ? list : null;
    }

    /// <summary>
    /// The grid cell of a coordinate.
    /// </summary>
    static int CellOf(float v) => (int)MathF.Floor(v / Cell);

    /// <summary>
    /// A road point a trip may join at: its road, its segment index, its share of the way along the road, the point and its distance.
    /// </summary>
    readonly record struct Spot(int Road, int Segment, float T, Vector2 Point, float Distance);

    /// <summary>
    /// The road point a trip joins at (<b>Verified</b>: the nearest projected point within <see cref="JoinRange"/>, scored by its distance less a
    /// pull of <paramref name="pull"/> towards <paramref name="direction"/>; engine reading: the pull times the point's forward distance). Searches
    /// expanding cell rings and stops once no outer ring can beat the best score found.
    /// </summary>
    Spot? Nearest(Vector2 at, Vector2 direction, float pull, QueryScratch scratch)
    {
        if (_lowX > _highX) return null;

        Spot? best = null;
        float bestScore = float.MaxValue;
        int stamp = scratch.NextSeen(_segmentCount);
        int[] seen = scratch.Seen;
        int r = (int)MathF.Ceiling(JoinRange / Cell);
        int x0 = CellOf(at.X), z0 = CellOf(at.Y);
        float minScale = 1 - pull;

        void ScanCell(int cx, int cz)
        {
            if (CellAt(cx, cz) is not { } list) return;

            for (int k = 0; k < list.Length; k++)
            {
                var seg = list[k];
                if (seen[seg.Id] == stamp) continue;

                seen[seg.Id] = stamp;
                var road = _roads[seg.Road];
                var (q, u, d) = Closest(road, seg.Segment, at);
                if (d > JoinRange) continue;

                float score = d - pull * Vector2.Dot(q - at, direction);
                if (score > bestScore) continue;
                if (score == bestScore && best is { } cur
                    && (seg.Road > cur.Road || seg.Road == cur.Road && seg.Segment >= cur.Segment))
                    continue;

                bestScore = score;
                best = new Spot(seg.Road, seg.Segment, road.Along[seg.Segment] + (road.Along[seg.Segment + 1] - road.Along[seg.Segment]) * u, q, d);
            }
        }

        for (int ring = 0; ring <= r; ring++)
        {
            if (ring > 0 && best is not null && MinRingDistance(at, x0, z0, ring) * minScale > bestScore + 1e-3f) break;

            if (ring == 0)
            {
                ScanCell(x0, z0);
                continue;
            }

            int xMin = Math.Max(x0 - ring, _lowX), xMax = Math.Min(x0 + ring, _highX);
            int zMin = Math.Max(z0 - ring, _lowZ), zMax = Math.Min(z0 + ring, _highZ);
            if (xMin > xMax || zMin > zMax) continue;

            if (z0 - ring >= _lowZ && z0 - ring <= _highZ)
                for (int cx = xMin; cx <= xMax; cx++) ScanCell(cx, z0 - ring);
            if (z0 + ring >= _lowZ && z0 + ring <= _highZ)
                for (int cx = xMin; cx <= xMax; cx++) ScanCell(cx, z0 + ring);

            int innerZ0 = Math.Max(z0 - ring + 1, _lowZ), innerZ1 = Math.Min(z0 + ring - 1, _highZ);
            if (x0 - ring >= _lowX && x0 - ring <= _highX)
                for (int cz = innerZ0; cz <= innerZ1; cz++) ScanCell(x0 - ring, cz);
            if (x0 + ring >= _lowX && x0 + ring <= _highX)
                for (int cz = innerZ0; cz <= innerZ1; cz++) ScanCell(x0 + ring, cz);
        }

        return best;
    }

    /// <summary>
    /// Lower bound on the horizontal distance from <paramref name="at"/> to any point in cell ring <paramref name="ring"/> around
    /// (<paramref name="x0"/>, <paramref name="z0"/>).
    /// </summary>
    static float MinRingDistance(Vector2 at, int x0, int z0, int ring)
    {
        float xLow = (x0 - (ring - 1)) * Cell, xHigh = (x0 + ring) * Cell;
        float zLow = (z0 - (ring - 1)) * Cell, zHigh = (z0 + ring) * Cell;
        return MathF.Max(0, MathF.Min(MathF.Min(at.X - xLow, xHigh - at.X), MathF.Min(at.Y - zLow, zHigh - at.Y)));
    }

    /// <summary>
    /// The way from <paramref name="from"/> to <paramref name="to"/> for a faction of <paramref name="roadPreference"/> (<b>Verified</b>, the
    /// original's off-screen mover): over <see cref="MinTrip"/> and with w = max(0, 1 - preference) below 1, it joins the roads near each end and
    /// takes them when the two legs, and the legs plus w × the road path's cost, are each no longer than the straight line. Returns the points to
    /// walk through (the join, the roads' points, the leave, then <paramref name="to"/>), or null to go straight.
    /// </summary>
    public List<Vector2>? Route(Vector2 from, Vector2 to, float roadPreference) => Route(from, to, roadPreference, MinTrip);

    /// <summary>
    /// Whether <see cref="Route(Vector2, Vector2, float, float)"/> takes the roads for this trip, without allocating a waypoint list.
    /// </summary>
    internal bool HasRoute(Vector2 from, Vector2 to, float roadPreference, float minTrip) =>
        TryFindRoute(from, to, roadPreference, minTrip, out _, out _, out _, out _, out _);

    /// <summary>
    /// As <see cref="Route(Vector2, Vector2, float, float)"/>, returning a thread-local scratch buffer of points paired with each road's <c>width</c>
    /// (ROAD <c>width</c>, <c>FUN_14045e760</c> road <c>+0x30</c>, used by <c>FUN_14045b850</c> as the X/Z arrival radius; 0 for
    /// <paramref name="to"/>) with zero heap allocation on both taken and rejected steady-state queries. Callers must consume the list synchronously
    /// query on this thread.
    /// </summary>
    internal List<(Vector2 Point, float Width)>? RouteWithWidths(Vector2 from, Vector2 to, float roadPreference, float minTrip)
    {
        if (!TryFindRoute(from, to, roadPreference, minTrip, out var entry, out var exit, out int bestJunction, out int stamp, out var scratch))
            return null;

        var er = _roads[entry.Road];
        var xr = _roads[exit.Road];
        var points = scratch.ScratchPoints;
        points.Clear();
        points.Add((entry.Point, er.Width));
        AppendRoutePoints(points, entry, exit, scratch.Back, scratch.CostStamp, stamp, bestJunction, scratch.Chain);
        points.Add((exit.Point, xr.Width));
        RemoveRetracing(points);
        points.Add((to, 0));
        return points;
    }

    /// <summary>
    /// As <see cref="Route(Vector2, Vector2, float)"/>, with <paramref name="minTrip"/> as the straight distance above which roads are tried
    /// (<see cref="LoadedMinTrip"/> for loaded characters, <see cref="MinTrip"/> for off-screen squads).
    /// </summary>
    public List<Vector2>? Route(Vector2 from, Vector2 to, float roadPreference, float minTrip)
    {
        var route = RouteWithWidths(from, to, roadPreference, minTrip);
        if (route is null) return null;

        var points = new List<Vector2>(route.Count);
        foreach (var waypoint in route) points.Add(waypoint.Point);

        return points;
    }

    /// <summary>
    /// Two roads can share a stretch before their named junction (791 and 814 at 3818). Fold the walk out and back over that stretch in place,
    /// including when the entry or exit lies partway along it. Keep the entry and the final off-road leg separate.
    /// </summary>
    static void RemoveRetracing(List<(Vector2 Point, float Width)> points)
    {
        int kept = 1;
        for (int i = 1; i < points.Count; i++)
        {
            var next = points[i];
            while (kept >= 2 && Retraces(points[kept - 2].Point, points[kept - 1].Point, next.Point)) kept--;

            if (next.Point != points[kept - 1].Point) points[kept++] = next;
        }

        points.RemoveRange(kept, points.Count - kept);
    }

    /// <summary>
    /// The shorter leg lies on the longer one, allowing for rounding a projected point at world coordinates.
    /// </summary>
    static bool Retraces(Vector2 a, Vector2 turn, Vector2 b)
    {
        if (Vector2.Dot(a - turn, b - turn) <= 0) return false;
        if (Vector2.DistanceSquared(a, turn) > Vector2.DistanceSquared(b, turn)) (a, b) = (b, a);

        return Navigation.NavGeometry.SegmentDistanceXz(a.X, a.Y, turn.X, turn.Y, b.X, b.Y) <= 0.02f;
    }

    /// <summary>
    /// Runs the road-taking rule and A* search without allocating the returned waypoint list; true when roads win, with the winning entry, exit,
    /// junction and scratch populated for <see cref="AppendRoutePoints"/>.
    /// </summary>
    bool TryFindRoute(Vector2 from, Vector2 to, float roadPreference, float minTrip, out Spot entry, out Spot exit, out int bestJunction,
        out int stamp, out QueryScratch scratch)
    {
        entry = default;
        exit = default;
        bestJunction = -1;
        stamp = 0;
        scratch = null!;

        float straight = Vector2.Distance(from, to);
        float w = MathF.Max(0, 1 - roadPreference);
        if (!float.IsFinite(straight) || straight <= 0 || straight <= minTrip || !float.IsFinite(w) || w >= 1 || _roads.Count == 0)
            return false;

        scratch = s_scratch ??= new QueryScratch();
        var dir = (to - from) / straight;
        float pull = Math.Clamp(w, 0.2f, 0.9f);
        if (Nearest(from, dir, pull, scratch) is not { } foundEntry || foundEntry.Distance > straight) return false;
        if (Nearest(to, -dir, pull, scratch) is not { } foundExit) return false;
        if (foundEntry.Road == foundExit.Road && foundEntry.Segment == foundExit.Segment) return false;

        float legs = foundEntry.Distance + foundExit.Distance;
        if (legs > straight) return false;

        float maxCost = w > 0 ? (straight - legs) / w * 1.0001f + 1e-2f : float.MaxValue;
        if (!Search(foundEntry, foundExit, maxCost, scratch, out float cost, out bestJunction, out stamp) || legs + w * cost > straight)
            return false;

        entry = foundEntry;
        exit = foundExit;
        return true;
    }

    /// <summary>
    /// The A* between two road points (<b>Verified</b>: edges cost their road's <c>length</c>, the ends link to both junctions of their road at the
    /// share of its length, the two roads' own edges are not walked, the heuristic is the straight distance to the goal). Prunes states whose
    /// admissible <c>f = g + straight distance</c> cannot beat <paramref name="maxCost"/> (assuming road <c>length</c> is at least Euclidean span).
    /// True when a route within <paramref name="maxCost"/> exists.
    /// </summary>
    bool Search(Spot entry, Spot exit, float maxCost, QueryScratch scratch, out float bestCost, out int bestJunction, out int stamp)
    {
        var er = _roads[entry.Road];
        var xr = _roads[exit.Road];

        // Start and goal on one road: along it.
        bool sameRoad = entry.Road == exit.Road;
        float direct = sameRoad ? MathF.Abs(entry.T - exit.T) * er.Length : float.MaxValue;
        int searchStamp = scratch.NextSearch(_junctions.Count);
        stamp = searchStamp;
        float[] cost = scratch.Cost;
        int[] costStamp = scratch.CostStamp;
        int[] back = scratch.Back;
        int[] closedStamp = scratch.ClosedStamp;
        var open = scratch.Open;

        void Seed(int junction, float c)
        {
            if (costStamp[junction] == searchStamp && cost[junction] <= c) return;

            cost[junction] = c;
            costStamp[junction] = searchStamp;
            back[junction] = -1;
            open.Enqueue(junction, c + Vector2.Distance(_junctions[junction], exit.Point));
        }

        Seed(er.From, entry.T * er.Length);
        Seed(er.To, (1 - entry.T) * er.Length);
        float best = MathF.Min(direct, maxCost);
        bool found = sameRoad && float.IsFinite(direct) && direct <= maxCost;
        bestJunction = -1;

        while (open.TryDequeue(out int j, out float f))
        {
            if (f >= best) break;
            if (closedStamp[j] == stamp) continue;

            closedStamp[j] = stamp;
            float g = cost[j];

            // Reaching the exit road's junctions finishes along it.
            if (j == xr.From && g + exit.T * xr.Length < best)
                (best, bestJunction, found) = (g + exit.T * xr.Length, j, true);
            if (j == xr.To && g + (1 - exit.T) * xr.Length < best)
                (best, bestJunction, found) = (g + (1 - exit.T) * xr.Length, j, true);

            foreach (int index in _edges[j])
            {
                if (index == entry.Road || index == exit.Road) continue;

                var road = _roads[index];
                int other = road.From == j ? road.To : road.From;
                float c = g + road.Length;
                if (costStamp[other] == stamp && cost[other] <= c) continue;

                float fNext = c + Vector2.Distance(_junctions[other], exit.Point);
                if (fNext >= best) continue;

                cost[other] = c;
                costStamp[other] = stamp;
                back[other] = index;
                open.Enqueue(other, fNext);
            }
        }

        bestCost = best;
        return found;
    }

    /// <summary>
    /// Appends the points (and each road's <c>width</c>) of the route <see cref="Search"/> found onto <paramref name="points"/>: along the entry
    /// road to its junction, the chain of roads <paramref name="back"/> holds to <paramref name="bestJunction"/>, then along the exit road (along
    /// the one road when <paramref name="bestJunction"/> is -1).
    /// </summary>
    void AppendRoutePoints(List<(Vector2 Point, float Width)> points, Spot entry, Spot exit, int[] back, int[] costStamp, int stamp,
        int bestJunction, List<(int Road, int To)> chain)
    {
        var er = _roads[entry.Road];
        var xr = _roads[exit.Road];

        if (bestJunction < 0)
        {
            AddAlong(points, er, entry.T, exit.T);
            return;
        }

        // Back from the junction the exit road was reached at, to a seed junction.
        chain.Clear();
        for (int j = bestJunction; costStamp[j] == stamp && back[j] >= 0; j = _roads[back[j]].From == j ? _roads[back[j]].To : _roads[back[j]].From)
            chain.Add((back[j], j));

        chain.Reverse();
        int first = chain.Count > 0
            ? (_roads[chain[0].Road].From == chain[0].To ? _roads[chain[0].Road].To : _roads[chain[0].Road].From) : bestJunction;
        AddAlong(points, er, entry.T, first == er.From ? 0 : 1);

        foreach (var (index, end) in chain)
        {
            var road = _roads[index];
            AddAlong(points, road, road.To == end ? 0 : 1, road.To == end ? 1 : 0);
        }

        AddAlong(points, xr, bestJunction == xr.From ? 0 : 1, exit.T);
    }

    /// <summary>
    /// The road's points strictly between the shares <paramref name="t0"/> and <paramref name="t1"/> of it, in that direction, then its point at
    /// <paramref name="t1"/>, each paired with <paramref name="road"/>'s <c>width</c>.
    /// </summary>
    static void AddAlong(List<(Vector2 Point, float Width)> points, Road road, float t0, float t1)
    {
        float w = road.Width;
        if (t1 >= t0)
        {
            for (int i = 0; i < road.Points.Length; i++)
                if (road.Along[i] > t0 && road.Along[i] < t1) points.Add((road.Points[i], w));
        }
        else
        {
            for (int i = road.Points.Length - 1; i >= 0; i--)
                if (road.Along[i] < t0 && road.Along[i] > t1) points.Add((road.Points[i], w));
        }

        points.Add((PointAt(road, t1), w));
    }

    /// <summary>
    /// The point <paramref name="t"/> of the way along <paramref name="road"/>.
    /// </summary>
    static Vector2 PointAt(Road road, float t)
    {
        for (int i = 1; i < road.Points.Length; i++)
        {
            if (road.Along[i] >= t)
            {
                float span = road.Along[i] - road.Along[i - 1];
                return Vector2.Lerp(road.Points[i - 1], road.Points[i], span > 0 ? (t - road.Along[i - 1]) / span : 0);
            }
        }

        return road.Points[^1];
    }

    /// <summary>
    /// The number of junctions: the road ends, numbered from 0 in the order the roads first name them (roads naming one ROAD <c>start</c> or
    /// <c>end</c> number meet at one junction where their ends lie within <see cref="JunctionReach"/>; the junction's own number is not that record
    /// number).
    /// </summary>
    public int JunctionCount => _junctions.Count;

    /// <summary>
    /// Where junction <paramref name="junction"/> lies (X/Z): the end of the first road that named it.
    /// </summary>
    public Vector2 JunctionAt(int junction) => _junctions[junction];

    /// <summary>
    /// The roads (indices below <see cref="Count"/>) that end at junction <paramref name="junction"/>, in road order; a road from a junction to
    /// itself is listed once.
    /// </summary>
    public ReadOnlySpan<int> RoadsAt(int junction) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_edges[junction]);

    /// <summary>
    /// Road <paramref name="road"/>: its ROAD record's id, its two junctions and its <c>length</c>, the cost a trip pays for it.
    /// </summary>
    public RoadInfo RoadAt(int road)
    {
        var r = _roads[road];
        return new RoadInfo(r.Id, r.From, r.To, r.Length);
    }

    /// <summary>
    /// Road <paramref name="road"/>'s points (X/Z), from its first junction to its second.
    /// </summary>
    public ReadOnlySpan<Vector2> PointsOf(int road) => _roads[road].Points;

    /// <summary>
    /// Road <paramref name="road"/>'s <c>width</c> in world units (0 when unset).
    /// </summary>
    public float WidthOf(int road) => _roads[road].Width;

    /// <summary>
    /// Whether <paramref name="at"/> (X/Z) falls within <paramref name="margin"/> beyond any road's half-width (<c>width * 0.5 + margin</c>).
    /// </summary>
    public bool TooCloseToRoad(Vector2 at, float margin)
    {
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(margin) || margin < 0) return false;

        float reach = margin + _maxWidth * 0.5f;
        var (x0, x1) = Cells(at.X, reach, _lowX, _highX);
        var (z0, z1) = Cells(at.Y, reach, _lowZ, _highZ);
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (CellAt(cx, cz) is not { } list) continue;

                for (int k = 0; k < list.Length; k++)
                {
                    var seg = list[k];
                    var road = _roads[seg.Road];
                    if (Closest(road, seg.Segment, at).Distance < road.Width * 0.5f + margin) return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Fills <paramref name="into"/> (cleared first) with the road indices whose grid cells touch the X/Z box
    /// [<paramref name="minX"/>, <paramref name="maxX"/>] x [<paramref name="minZ"/>, <paramref name="maxZ"/>], each once, in road order.
    /// </summary>
    public void RoadsInBounds(float minX, float minZ, float maxX, float maxZ, List<int> into)
    {
        into.Clear();
        if (_lowX > _highX || _lowZ > _highZ || minX > maxX || minZ > maxZ) return;

        int x0 = Math.Max(_lowX, CellOf(minX)), x1 = Math.Min(_highX, CellOf(maxX));
        int z0 = Math.Max(_lowZ, CellOf(minZ)), z1 = Math.Min(_highZ, CellOf(maxZ));
        if (x0 > x1 || z0 > z1) return;

        var seen = new HashSet<int>();
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (CellAt(cx, cz) is not { } list) continue;

                for (int k = 0; k < list.Length; k++)
                {
                    int r = list[k].Road;
                    if (seen.Add(r)) into.Add(r);
                }
            }
        }

        into.Sort();
    }

    /// <summary>
    /// The point of any road nearest to <paramref name="at"/> within <paramref name="within"/> (X/Z), with its road, its share of the way along it
    /// from its first junction (0..1) and its distance; null when no road comes that close, or for a point or distance that is not finite or a
    /// distance below 0. It looks at the grid cells the distance covers that hold roads, so a large one costs more, up to the whole network.
    /// </summary>
    public RoadPoint? NearestRoad(Vector2 at, float within)
    {
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(within) || within < 0) return null;

        RoadPoint? best = null;
        var (x0, x1) = Cells(at.X, within, _lowX, _highX);
        var (z0, z1) = Cells(at.Y, within, _lowZ, _highZ);
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (CellAt(cx, cz) is not { } list) continue;

                for (int k = 0; k < list.Length; k++)
                {
                    var seg = list[k];
                    var (point, u, d) = Closest(_roads[seg.Road], seg.Segment, at);
                    if (d > within || best is { } b && (d > b.Distance || d == b.Distance && seg.Road >= b.Road)) continue;

                    var road = _roads[seg.Road];
                    best = new RoadPoint(seg.Road, road.Along[seg.Segment] + (road.Along[seg.Segment + 1] - road.Along[seg.Segment]) * u, point, d);
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Fills <paramref name="into"/> (cleared first) with the roads that pass within <paramref name="radius"/> of <paramref name="at"/> (X/Z), each
    /// once, in road order: the roads a place of that radius sits on. Nothing for a point or radius that is not finite or a radius below 0. It looks
    /// at the grid cells the radius covers that hold roads, as <see cref="NearestRoad"/>.
    /// </summary>
    public void RoadsNear(Vector2 at, float radius, List<int> into)
    {
        into.Clear();
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(radius) || radius < 0) return;

        var (x0, x1) = Cells(at.X, radius, _lowX, _highX);
        var (z0, z1) = Cells(at.Y, radius, _lowZ, _highZ);
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (CellAt(cx, cz) is not { } list) continue;

                for (int k = 0; k < list.Length; k++)
                {
                    var seg = list[k];
                    if (!into.Contains(seg.Road) && Closest(_roads[seg.Road], seg.Segment, at).Distance <= radius) into.Add(seg.Road);
                }
            }
        }

        into.Sort();
    }

    /// <summary>
    /// The grid cells from <paramref name="at"/> - <paramref name="reach"/> to <paramref name="at"/> + <paramref name="reach"/> on one axis, kept
    /// within the cells roads cross (<paramref name="low"/> to <paramref name="high"/>); an empty range (low above high) when they miss.
    /// </summary>
    static (int Low, int High) Cells(float at, float reach, int low, int high)
    {
        float from = MathF.Floor((at - reach) / Cell), to = MathF.Floor((at + reach) / Cell);
        if (low > high || to < low || from > high) return (1, 0);

        return ((int)MathF.Max(from, low), (int)MathF.Min(to, high));
    }

    /// <summary>
    /// The point of segment <paramref name="segment"/> of <paramref name="road"/> nearest to <paramref name="at"/>, its share of the segment and its
    /// distance.
    /// </summary>
    static (Vector2 Point, float Share, float Distance) Closest(Road road, int segment, Vector2 at)
    {
        var (a, b) = (road.Points[segment], road.Points[segment + 1]);
        var ab = b - a;
        float len2 = ab.LengthSquared();
        float u = len2 > 0 ? Math.Clamp(Vector2.Dot(at - a, ab) / len2, 0, 1) : 0;
        var q = a + ab * u;
        return (q, u, Vector2.Distance(at, q));
    }
}

/// <summary>
/// A road of the <see cref="RoadNetwork"/> (docs/modding.md "Roads"): its ROAD record's id, the junctions it joins
/// (<see cref="RoadNetwork.JunctionAt"/>) and its <c>length</c>, the cost a trip pays for it.
/// </summary>
public readonly record struct RoadInfo(string Id, int From, int To, float Length);

/// <summary>
/// A point on a road of the <see cref="RoadNetwork"/> (<see cref="RoadNetwork.NearestRoad"/>): the road, its share of the way along it from its first
/// junction (0..1), the point (X/Z) and its distance from the point asked about.
/// </summary>
public readonly record struct RoadPoint(int Road, float Along, Vector2 Point, float Distance);
