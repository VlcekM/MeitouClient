using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Threading;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Long trips across zones whose navmesh is not loaded (a move order on the map): A* over a coarse grid of the whole world built from the terrain
/// alone. A step between two cells is barred where the terrain between them is steeper than <see cref="MaxSlopeDegrees"/>; cells under the water cost
/// the agent's water cost for their depth. A step that crosses a building's footprint (the level data's walls and buildings, and the player's:
/// <see cref="SetPlayerObstacles"/>) costs <see cref="BuildingCost"/> times as much, so routes go round towns and walls where open ground allows and
/// still through them where not (a coarse cell is wider than a gate). Foliage is not in it: the navmesh path near the walker refines the route as its
/// zones load (<see cref="NavmeshWalkability"/>). Engine choice, not the original's (which routes over its pre-built navmesh tiles,
/// docs/game/pathfinding.md). Thread-safety: the grid is built once on first use; queries are serialised (one search buffer).
/// </summary>
public sealed class CoarseRoute
{
    /// <summary>
    /// Cell edge in units: 24 cells a zone, 1536 a world side (engine choice: about 2.4 M cells, a cross-map search in well under a second).
    /// </summary>
    public const int Cell = 192;
    /// <summary>
    /// Cells along a world side (<see cref="WorldLayout.WorldSize"/> / <see cref="Cell"/>).
    /// </summary>
    public const int Side = WorldLayout.WorldSize / Cell;
    /// <summary>
    /// The terrain's walkable slope (the navmesh builder's terrain limit), tested between samples <see cref="SlopeStep"/> apart along every step.
    /// </summary>
    public const float MaxSlopeDegrees = 40;
    /// <summary>
    /// Spacing (units) of the slope samples: two heightmap samples.
    /// </summary>
    public const float SlopeStep = 2 * WorldLayout.SampleSpacing;
    /// <summary>
    /// The heuristic's weight (engine choice: slightly greedy, so open-ground trips expand few cells; routes are at most this much longer than the
    /// best).
    /// </summary>
    public const float HeuristicWeight = 1.2f;
    /// <summary>
    /// Cells expanded at most per search.
    /// </summary>
    public const int MaxExpanded = 3_000_000;
    /// <summary>
    /// The cost factor of a step across a building's footprint (engine choice: a 5.5k-unit wall is walked round, not crossed; finite, so a walled
    /// town is still reached).
    /// </summary>
    public const float BuildingCost = 40;

    /// <summary>
    /// The eight step directions, k = 0..7 (the first four forward, the next four their reverses). Direction k: (dx, dz). Bits 0..7 of a cell: the
    /// step in direction k is barred. Bit 8: under the water; bits 9..10: then its wet state 1..3 (Speed.WetStateOfDepth).
    /// </summary>
    static readonly (int Dx, int Dz)[] Directions = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
    /// <summary>
    /// Bit 8 of a cell: it lies under the water.
    /// </summary>
    const ushort Water = 1 << 8;
    /// <summary>
    /// The shift of a wet cell's wet state (bits 9..10).
    /// </summary>
    const int WetShift = 9;

    /// <summary>
    /// Heights of the route's points (any thread).
    /// </summary>
    readonly Func<float, float, float> _terrain;
    /// <summary>
    /// Makes the height function the grid is built from; dropped (null) once <see cref="Build"/> used it.
    /// </summary>
    Func<Func<float, float, float>>? _slopeTerrain;
    /// <summary>
    /// Makes the building footprints the crossings are built from; dropped (null) once <see cref="Build"/> used it.
    /// </summary>
    Func<IReadOnlyList<Vector2[]>>? _obstacles;
    /// <summary>
    /// The grid (barred steps and water bits per cell), built once by the first query or <see cref="Warm"/>.
    /// </summary>
    readonly Lazy<ushort[]> _cells;
    /// <summary>
    /// Bit k of a cell: the step in direction k crosses a building's footprint (filled with the grid). The player's buildings have their own layer,
    /// replaced whole when they change (empty: none).
    /// </summary>
    byte[] _crossings = [];
    /// <summary>
    /// The player's buildings' crossings (same layout as <see cref="_crossings"/>), replaced whole by <see cref="SetPlayerObstacles"/>.
    /// </summary>
    volatile byte[] _playerCrossings = [];
    /// <summary>
    /// The player's buildings' footprints the last <see cref="SetPlayerObstacles"/> gave, for <see cref="CrossesPlayerBuildings"/>.
    /// </summary>
    volatile Vector2[][] _playerHulls = [];

    /// <summary>
    /// Serialises the searches: there is one search buffer.
    /// </summary>
    readonly object _searchLock = new();
    /// <summary>
    /// The search buffer's cost so far per cell, allocated by the first search.
    /// </summary>
    float[]? _g;
    /// <summary>
    /// The search buffer's parent cell per cell, and the generation each cell was last touched in (a cell of an older generation is unvisited).
    /// </summary>
    int[]? _parent, _stamp;
    /// <summary>
    /// The current search's generation in <see cref="_stamp"/>; at <see cref="int.MaxValue"/> the stamps are cleared and it starts again at 1.
    /// </summary>
    int _generation;

    /// <param name="terrainHeight">Heights of the route's points; must be safe from any thread.</param>
    /// <param name="slopeTerrain">
    /// Makes the height function the grid is built from (once, then dropped): it should be exact to about <see cref="SlopeStep"/>, or cliffs smooth
    /// into ramps the walker cannot take. Null: <paramref name="terrainHeight"/>.
    /// </param>
    /// <param name="obstacles">Makes the building footprints (world X/Z polygons, convex) the grid is built with (once, then dropped). Null:
    /// none.</param>
    public CoarseRoute(
        Func<float, float, float> terrainHeight,
        Func<Func<float, float, float>>? slopeTerrain = null,
        Func<IReadOnlyList<Vector2[]>>? obstacles = null)
    {
        _terrain = terrainHeight;
        this._slopeTerrain = slopeTerrain;
        this._obstacles = obstacles;
        _cells = new Lazy<ushort[]>(Build, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Builds the grid now (it is otherwise built by the first <see cref="Find"/>, which then holds every path thread asking meanwhile: ~3 s).
    /// </summary>
    public void Warm() => _ = _cells.Value;

    /// <summary>
    /// Sets the player's buildings (footprints as for the constructor's obstacles), replacing the last set; the next search sees them.
    /// </summary>
    public void SetPlayerObstacles(IReadOnlyList<Vector2[]> hulls)
    {
        _playerCrossings = hulls.Count == 0 ? [] : Crossings(hulls);
        _playerHulls = [.. hulls.Where(h => h.Length >= 3)];
    }

    /// <summary>
    /// Whether the straight line from <paramref name="a"/> to <paramref name="b"/> (X/Z) meets one of the player's buildings' footprints: a road the
    /// player walled across (the level data's roads are laid through its own towns' gates, so only the player's buildings are tested).
    /// </summary>
    public bool CrossesPlayerBuildings(Vector3 a, Vector3 b)
    {
        var hulls = _playerHulls;
        if (hulls.Length == 0) return false;

        var from = new Vector2(a.X, a.Z);
        var to = new Vector2(b.X, b.Z);
        var min = Vector2.Min(from, to);
        var max = Vector2.Max(from, to);
        foreach (var hull in hulls)
            if (Overlaps(hull, min, max) && Meets(from, to, hull)) return true;

        return false;
    }

    /// <summary>
    /// Whether the hull's bounding box overlaps the box from <paramref name="min"/> to <paramref name="max"/>.
    /// </summary>
    static bool Overlaps(Vector2[] hull, Vector2 min, Vector2 max)
    {
        var lo = hull[0];
        var hi = hull[0];
        foreach (var p in hull)
        {
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }

        return lo.X <= max.X && hi.X >= min.X && lo.Y <= max.Y && hi.Y >= min.Y;
    }

    /// <summary>
    /// World X or Z of the grid's first cell edge (the world's -X/-Z edge).
    /// </summary>
    static float Origin => -WorldLayout.HalfWorldSize;
    /// <summary>
    /// The cell column or row of world coordinate <paramref name="v"/>, clamped into the grid.
    /// </summary>
    static int CellOf(float v) => Math.Clamp((int)MathF.Floor((v - Origin) / Cell), 0, Side - 1);
    /// <summary>
    /// The world X/Z centre of cell (<paramref name="x"/>, <paramref name="z"/>).
    /// </summary>
    static Vector2 Centre(int x, int z) => new(Origin + (x + 0.5f) * Cell, Origin + (z + 0.5f) * Cell);

    /// <summary>
    /// Builds the grid from the slope terrain (barred steps, the border, water depth bits) and, from the obstacles, <see cref="_crossings"/>; drops
    /// both factories.
    /// </summary>
    ushort[] Build()
    {
        var height = _slopeTerrain?.Invoke() ?? _terrain;
        _slopeTerrain = null;
        var result = new ushort[Side * Side];
        float rise = StrictMathF.Tan(MaxSlopeDegrees * MathF.PI / 180) * SlopeStep;
        Parallel.For(0, Side, z =>
        {
            for (int x = 0; x < Side; x++)
            {
                var c = Centre(x, z);
                float depth = WorldWater.Height - height(c.X, c.Y);
                ushort flags = depth > 0 ? (ushort)(Water | (Speed.WetStateOfDepth(depth) << WetShift)) : (ushort)0;
                // Directions 0..3 are tested here; 4..7 are the same steps seen from the other end.
                for (int k = 0; k < 4; k++)
                {
                    var (dx, dz) = Directions[k];
                    int nx = x + dx, nz = z + dz;
                    if (nx < 0 || nz < 0 || nx >= Side || nz >= Side)
                    {
                        flags |= (ushort)(1 << k);
                        continue;
                    }

                    if (TooSteep(height, c, Centre(nx, nz), rise)) flags |= (ushort)(1 << k);
                }
                result[z * Side + x] = flags;
            }
        });
        // The steps 4..7 from the cell at the other end.
        for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
                for (int k = 0; k < 4; k++)
                {
                    var (dx, dz) = Directions[k];
                    int nx = x + dx, nz = z + dz;
                    if (nx < 0 || nz < 0 || nx >= Side || nz >= Side) continue;
                    if ((result[z * Side + x] & (1 << k)) != 0) result[nz * Side + nx] |= (ushort)(1 << (k + 4));
                }
        for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++) result[z * Side + x] |= Border(x, z);
        _crossings = Crossings(_obstacles?.Invoke() ?? []);
        _obstacles = null;
        return result;
    }

    /// <summary>
    /// For every step, whether the segment between the two cell centres meets one of the footprints.
    /// </summary>
    static byte[] Crossings(IReadOnlyList<Vector2[]> hulls)
    {
        var result = new byte[Side * Side];
        foreach (var hull in hulls)
        {
            if (hull.Length < 3) continue;
            var min = new Vector2(float.MaxValue);
            var max = new Vector2(float.MinValue);
            foreach (var p in hull)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }

            // Every step with an end within a cell of the hull's box (a step reaches one cell out, the (-1, 1) one from the column to the right).
            int x0 = Math.Max(0, CellOf(min.X) - 1);
            int x1 = Math.Min(Side - 1, CellOf(max.X) + 1);
            int z0 = Math.Max(0, CellOf(min.Y) - 1);
            int z1 = CellOf(max.Y);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                    for (int k = 0; k < 4; k++)
                    {
                        var (dx, dz) = Directions[k];
                        int nx = x + dx, nz = z + dz;
                        if (nx < 0 || nz < 0 || nx >= Side || nz >= Side || !Meets(Centre(x, z), Centre(nx, nz), hull))
                            continue;
                        result[z * Side + x] |= (byte)(1 << k);
                        result[nz * Side + nx] |= (byte)(1 << (k + 4));
                    }
        }
        return result;
    }

    /// <summary>
    /// The two crossing layers and the array combining them: what <see cref="Combined"/> hands out again while both stay the same. The level data's
    /// crossings with the player's layer on top (a copy only while the player has buildings), cached per pair of arrays.
    /// </summary>
    sealed record Layers(byte[] Static, byte[] Player, byte[] Both);
    /// <summary>
    /// The last combination <see cref="Combined"/> made; null before the first.
    /// </summary>
    volatile Layers? _combined;
    /// <summary>
    /// The level layer with the player's layer or'd on: the level array itself while the player has no buildings, else a copy cached for the pair.
    /// </summary>
    byte[] Combined(byte[] level, byte[] player)
    {
        if (player.Length == 0) return level;
        if (_combined is { } c && ReferenceEquals(c.Static, level) && ReferenceEquals(c.Player, player)) return c.Both;
        var both = level.Length == 0 ? new byte[Side * Side] : (byte[])level.Clone();
        for (int i = 0; i < both.Length; i++) both[i] |= player[i];
        _combined = new Layers(level, player, both);
        return both;
    }

    /// <summary>
    /// Whether the segment a-b meets the convex polygon (either winding).
    /// </summary>
    static bool Meets(Vector2 a, Vector2 b, Vector2[] hull)
    {
        // Clip the segment's parameter range against each edge's half-plane.
        float area = 0;
        // Relative to a vertex: in world units the products are ~1e8 and the sum cancels in floats.
        for (int i = 1; i + 1 < hull.Length; i++) area += Cross(hull[i] - hull[0], hull[i + 1] - hull[0]);
        float sign = area >= 0 ? 1 : -1;
        float t0 = 0, t1 = 1;
        var d = b - a;
        for (int i = 0; i < hull.Length; i++)
        {
            var p = hull[i];
            var e = hull[(i + 1) % hull.Length] - p;
            // Inside: sign * cross(e, x - p) >= 0.
            float num = sign * Cross(e, a - p);
            float den = sign * Cross(e, d);
            if (MathF.Abs(den) < 1e-9f)
            {
                if (num < 0) return false;

                continue;
            }

            float t = -num / den;
            if (den > 0)
                t0 = MathF.Max(t0, t);
            else
                t1 = MathF.Min(t1, t);

            if (t0 > t1) return false;
        }
        return true;
    }

    /// <summary>
    /// The 2D cross product of <paramref name="a"/> and <paramref name="b"/> (z of the 3D one).
    /// </summary>
    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>
    /// Whether the terrain (the water surface where it is lower) between <paramref name="a"/> and <paramref name="b"/> rises or falls more than
    /// <paramref name="rise"/> per <see cref="SlopeStep"/> between any two samples.
    /// </summary>
    static bool TooSteep(Func<float, float, float> terrain, Vector2 a, Vector2 b, float rise)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / SlopeStep));
        float previous = MathF.Max(terrain(a.X, a.Y), WorldWater.Height);
        for (int i = 1; i <= steps; i++)
        {
            var p = Vector2.Lerp(a, b, i / (float)steps);
            float h = MathF.Max(terrain(p.X, p.Y), WorldWater.Height);   // the water surface is flat: swimming has no slope
            if (MathF.Abs(h - previous) > rise * (Vector2.Distance(a, b) / steps) / SlopeStep) return true;
            previous = h;
        }
        return false;
    }

    /// <summary>
    /// A route from <paramref name="from"/> to <paramref name="to"/>: the points where it turns (X/Z, Y the terrain or the water surface), both ends
    /// included; empty when the goal cannot be reached over the terrain (or the search ran out).
    /// </summary>
    public List<Vector3> Find(Vector3 from, Vector3 to, WaterCost water)
    {
        // A goal the slope test cuts off (a narrow ramp the coarse grid smooths into a cliff) is still routed to, over every slope: the navmesh near
        // the walker finds the real way up.
        var route = Find(from, to, water, slopes: true);
        return route.Count > 0 ? route : Find(from, to, water, slopes: false);
    }

    /// <summary>
    /// One search between the cells of <paramref name="from"/> and <paramref name="to"/>, with slope-barred steps kept closed when
    /// <paramref name="slopes"/> is set: the route's turns, empty when the goal is not reached.
    /// </summary>
    List<Vector3> Find(Vector3 from, Vector3 to, WaterCost water, bool slopes)
    {
        var map = _cells.Value;
        var crossing = Combined(_crossings, _playerCrossings);
        int sx = CellOf(from.X), sz = CellOf(from.Z), gx = CellOf(to.X), gz = CellOf(to.Z);
        int start = sz * Side + sx, goal = gz * Side + gx;
        // By wet state 1..3, never below dry ground.
        Span<float> waterCost = [1, MathF.Max(1, water[1]), MathF.Max(1, water[2]), MathF.Max(1, water[3])];
        List<int>? cellsOnRoute;
        lock (_searchLock)
        {
            cellsOnRoute = SearchCells(start, goal, gx, gz, map, crossing, waterCost, slopes);
        }

        if (cellsOnRoute is null) return [];

        cellsOnRoute.Reverse();
        return Turns(from, to, cellsOnRoute, map, crossing, slopes);
    }

    /// <summary>
    /// The A* search (one search buffer: the caller holds <c>_searchLock</c>). The cells from the goal back to the start, or null when the goal is
    /// not reached.
    /// </summary>
    List<int>? SearchCells(int start, int goal, int gx, int gz, ushort[] map, byte[] crossing, Span<float> waterCost, bool slopes)
    {
        _g ??= new float[Side * Side];
        _parent ??= new int[Side * Side];
        _stamp ??= new int[Side * Side];
        if (++_generation == int.MaxValue)
        {
            Array.Clear(_stamp);
            _generation = 1;
        }

        var open = new PriorityQueue<int, float>();
        _g[start] = 0;
        _parent[start] = -1;
        _stamp[start] = _generation;
        open.Enqueue(start, 0);
        int expanded = 0;
        bool found = false;
        while (open.TryDequeue(out int cell, out float f))
        {
            if (cell == goal)
            {
                found = true;
                break;
            }

            int cx = cell % Side, cz = cell / Side;
            float gc = _g[cell];
            if (f > gc + HeuristicWeight * Heuristic(cx, cz, gx, gz) + 1e-3f) continue;   // a stale entry
            if (++expanded > MaxExpanded) break;
            SafePoint.Every(expanded);
            ushort flags = map[cell];
            ushort barred = slopes ? flags : Border(cx, cz);
            for (int k = 0; k < 8; k++)
            {
                if ((barred & (1 << k)) != 0) continue;
                var (dx, dz) = Directions[k];
                int next = (cz + dz) * Side + cx + dx;
                float step = (k & 1) == 0 ? 1 : MathF.Sqrt(2);
                // Half the step in each cell; water cells cost the water factor.
                float cost = step * 0.5f * (waterCost[(flags >> WetShift) & 3] + waterCost[(map[next] >> WetShift) & 3]);
                if ((crossing[cell] & (1 << k)) != 0) cost *= BuildingCost;
                float gn = gc + cost;
                if (_stamp[next] == _generation && gn >= _g[next]) continue;
                _stamp[next] = _generation;
                _g[next] = gn;
                _parent[next] = cell;
                open.Enqueue(next, gn + HeuristicWeight * Heuristic(cx + dx, cz + dz, gx, gz));
            }
        }

        if (!found) return null;

        var cellsOnRoute = new List<int>();
        for (int c = goal; c >= 0; c = _parent[c]) cellsOnRoute.Add(c);
        return cellsOnRoute;
    }

    /// <summary>
    /// The route's points: the cells where it turns, with the real ends on it, then smoothed.
    /// </summary>
    List<Vector3> Turns(Vector3 from, Vector3 to, List<int> cellsOnRoute, ushort[] map, byte[] crossing, bool slopes)
    {
        // Keep only the cells where the route turns, then put the real ends on it.
        var route = new List<Vector3> { from };
        for (int i = 1; i + 1 < cellsOnRoute.Count; i++)
        {
            int a = cellsOnRoute[i - 1], b = cellsOnRoute[i], c = cellsOnRoute[i + 1];
            if (b - a == c - b) continue;

            var centre = Centre(b % Side, b / Side);
            route.Add(new Vector3(centre.X, MathF.Max(_terrain(centre.X, centre.Y), WorldWater.Height), centre.Y));
        }

        route.Add(to);
        return Smooth(route, slopes ? map : null, crossing);
    }

    /// <summary>
    /// The steps out of the world from a cell on its edge.
    /// </summary>
    static ushort Border(int x, int z) =>
        (ushort)((z == 0 ? 0b1110_0000 : 0) | (z == Side - 1 ? 0b0000_1110 : 0) | (x == 0 ? 0b0011_1000 : 0) | (x == Side - 1 ? 0b1000_0011 : 0));

    /// <summary>
    /// The octile distance between cell (<paramref name="x"/>, <paramref name="z"/>) and the goal cell, in cells.
    /// </summary>
    static float Heuristic(int x, int z, int gx, int gz)
    {
        int dx = Math.Abs(x - gx), dz = Math.Abs(z - gz);
        return Math.Max(dx, dz) + (MathF.Sqrt(2) - 1) * Math.Min(dx, dz);
    }

    /// <summary>
    /// Drops turning points the walker can skip: a straight line between the neighbours that crosses only open, dry cells and no building.
    /// </summary>
    static List<Vector3> Smooth(List<Vector3> route, ushort[]? map, byte[] crossing)
    {
        if (route.Count <= 2 || map is null) return route;
        var result = new List<Vector3> { route[0] };
        int anchor = 0;
        for (int i = 2; i < route.Count; i++)
        {
            if (Clear(route[anchor], route[i], map, crossing)) continue;
            result.Add(route[i - 1]);
            anchor = i - 1;
        }
        result.Add(route[^1]);
        return result;
    }

    /// <summary>
    /// Whether the straight line steps only between neighbouring dry cells without a barred step or a building crossing (walked cell by cell).
    /// </summary>
    static bool Clear(Vector3 a, Vector3 b, ushort[] map, byte[] crossing)
    {
        int x = CellOf(a.X), z = CellOf(a.Z), tx = CellOf(b.X), tz = CellOf(b.Z);
        float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        int samples = Math.Max(1, (int)MathF.Ceiling(length / (Cell * 0.5f)));
        for (int i = 1; i <= samples; i++)
        {
            var p = Vector3.Lerp(a, b, i / (float)samples);
            int nx = CellOf(p.X), nz = CellOf(p.Z);
            if (nx == x && nz == z) continue;
            int k = Array.IndexOf(Directions, (Math.Sign(nx - x), Math.Sign(nz - z)));
            if (Math.Abs(nx - x) > 1 || Math.Abs(nz - z) > 1 || k < 0) return false;
            if ((map[z * Side + x] & (1 << k)) != 0 || (crossing[z * Side + x] & (1 << k)) != 0
                || (map[nz * Side + nx] & Water) != 0)
                return false;
            (x, z) = (nx, nz);
        }
        return x == tx && z == tz;
    }
}