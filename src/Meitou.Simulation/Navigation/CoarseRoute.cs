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
/// <see cref="SetPlayerObstacles(IReadOnlyList{Vector2[]}, IReadOnlyList{Vector2[]})"/>) costs <see cref="BuildingCost"/> times as much, so routes
/// go round towns and walls where open ground allows and still through them where not (a coarse cell is wider than a gate; a step through one of
/// the player's gates is free). Foliage is not in it: the navmesh path near the walker refines the route as its zones load
/// (<see cref="NavmeshWalkability"/>). Engine choice, not the original's (which routes over its pre-built navmesh tiles, docs/game/pathfinding.md).
/// Thread-safety: the grid is built once on first use; long queries are serialised on one search buffer, short ones (<see cref="ShortSearch"/>) on
/// another.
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
    /// The straight distance up to which a search is short and takes its own buffer (engine choice, the path service's short requests): a route
    /// across the world held the one buffer 3.8 s, unreached with the slopes barred, and again without, and a 66-unit path asked meanwhile waited
    /// for it while the squad's followers stood (<b>Observed</b>, #2052).
    /// </summary>
    public const float ShortSearch = 1000;
    /// <summary>
    /// The cost factor of a step across a building's footprint (engine choice: a 5.5k-unit wall is walked round, not crossed; finite, so a walled
    /// town is still reached).
    /// </summary>
    public const float BuildingCost = 40;
    /// <summary>
    /// The cost factor of a step the slope test bars, for a goal it cuts off (engine choice, as <see cref="BuildingCost"/>): such a route crosses the
    /// cliff once where it must and keeps to walkable ground otherwise. When every slope was free there, a trip off a plateau led straight over its
    /// edge, and its walker to the edge and back.
    /// </summary>
    public const float SteepCost = 40;
    /// <summary>
    /// The cost factor of a step into a cell the walker is known not to reach (<see cref="Find(Vector3, Vector3, WaterCost, Func{Vector3, bool})"/>).
    /// </summary>
    public const float ShutCost = 40;

    /// <summary>
    /// The eight step directions, k = 0..7 (the first four forward, the next four their reverses). Direction k: (dx, dz). Bits 0..7 of a cell: the
    /// step in direction k is barred. Bit 8: under the water; bits 9..10: then its wet state 1..3 (Speed.WetStateOfDepth).
    /// </summary>
    internal static readonly (int Dx, int Dz)[] Directions = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
    /// <summary>
    /// The rise over <see cref="SlopeStep"/> of the steepest walkable slope.
    /// </summary>
    internal static readonly float SteepestRise =StrictMathF.Tan(MaxSlopeDegrees * MathF.PI / 180) * SlopeStep;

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
    /// The grid (barred steps, water bits and slope-walkable components per cell), built once by the first query or <see cref="Warm"/>.
    /// </summary>
    readonly Lazy<GridState> _grid;
    /// <summary>
    /// The grid as the last <see cref="TerrainChanged"/> left it, replaced whole by each; null before the first.
    /// </summary>
    volatile GridState? _changedGrid;
    /// <summary>
    /// Serialises <see cref="TerrainChanged"/>.
    /// </summary>
    readonly object _terrainLock = new();
    /// <summary>
    /// Bit k of a cell: the step in direction k crosses a building's footprint (filled with the grid). The player's buildings have their own layer,
    /// replaced whole when they change (empty: none).
    /// </summary>
    byte[] _crossings = [];
    /// <summary>
    /// The player's buildings' crossings (same layout as <see cref="_crossings"/>), replaced whole by
    /// <see cref="SetPlayerObstacles(IReadOnlyList{Vector2[]}, IReadOnlyList{Vector2[]})"/>.
    /// </summary>
    volatile byte[] _playerCrossings = [];
    /// <summary>
    /// The player's buildings' footprints the last <see cref="SetPlayerObstacles(IReadOnlyList{Vector2[]}, IReadOnlyList{Vector2[]})"/> gave, for
    /// <see cref="CrossesPlayerBuildings"/>.
    /// </summary>
    volatile HullIndex _playerHulls = new([]);

    /// <summary>
    /// The search buffers of the long searches (allocated lazily on contention) and the short searches (<see cref="ShortSearch"/>); each serialises
    /// its own searches via its monitor lock.
    /// </summary>
    readonly SearchBuffer[] _longSearches = [new(), new()];
    /// <summary>
    /// The search buffer for short coarse searches (<see cref="ShortSearch"/>).
    /// </summary>
    readonly SearchBuffer _shortSearch = new();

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
        _fine = new FineRoute(terrainHeight, (min, max) => Ground?.Invoke(min, max));
        this._slopeTerrain = slopeTerrain;
        this._obstacles = obstacles;
        _grid = new Lazy<GridState>(Build, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Builds the grid now (it is otherwise built by the first <see cref="Find"/>, which then holds every path thread asking meanwhile: ~3 s).
    /// </summary>
    public void Warm() => _ = _grid.Value;

    /// <summary>
    /// The grid now: as built, or as the last <see cref="TerrainChanged"/> left it. A search takes it once.
    /// </summary>
    GridState CurrentGrid => _changedGrid ?? _grid.Value;

    /// <summary>
    /// Has the finely planned part work out all of its ground anew: what it was read from was not the full terrain.
    /// </summary>
    internal void ForgetGround() => _fine.TerrainChanged(new(-WorldLayout.HalfWorldSize), new(WorldLayout.HalfWorldSize));

    /// <summary>
    /// The ground between world X/Z <paramref name="min"/> and <paramref name="max"/> changed (a terrain patch, docs/game/terrain-patches.md): the
    /// barred steps and water bits of the cells there are worked out again from <paramref name="height"/>, which holds the new ground, and the next
    /// search sees them. Nothing before the grid is built, which is built from the ground as it is then.
    /// </summary>
    public void TerrainChanged(Vector2 min, Vector2 max, Func<float, float, float> height)
    {
        _fine.TerrainChanged(min, max);
        if (!_grid.IsValueCreated) return;

        // A step reaches one cell out, so the cells next to the change step into it.
        int x0 = Math.Max(0, CellOf(min.X) - 1), x1 = Math.Min(Side - 1, CellOf(max.X) + 1);
        int z0 = Math.Max(0, CellOf(min.Y) - 1), z1 = Math.Min(Side - 1, CellOf(max.Y) + 1);
        lock (_terrainLock)
        {
            var cells = (ushort[])CurrentGrid.Cells.Clone();
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++) cells[z * Side + x] = (ushort)((cells[z * Side + x] & 0xF0) | ForwardFlags(height, x, z));
            }

            SetReverseSteps(cells, Math.Max(0, x0 - 1), Math.Max(0, z0 - 1), Math.Min(Side - 1, x1 + 1), Math.Min(Side - 1, z1 + 1));
            _changedGrid = new GridState(cells, ComputeComponents(cells));
        }
    }

    /// <summary>
    /// Sets the player's buildings (footprints as for the constructor's obstacles) with no gateways, replacing the last set; the next search sees
    /// them.
    /// </summary>
    public void SetPlayerObstacles(IReadOnlyList<Vector2[]> hulls) => SetPlayerObstacles(hulls, []);

    /// <summary>
    /// Sets the player's buildings (footprints as for the constructor's obstacles) and their gateways' footprints, replacing the last set; the next
    /// search sees them. A step that meets a gateway's footprint crosses none of these buildings (engine choice): a coarse cell is wider than a
    /// gate, so a step through one can meet a wall piece beside or on it. A walker in a town walled in two rings, whose gates there each had a wall
    /// connector placed on them, left by the one gate with none, leading straight out, several thousand units round (<b>Observed</b>, #2703).
    /// </summary>
    public void SetPlayerObstacles(IReadOnlyList<Vector2[]> hulls, IReadOnlyList<Vector2[]> gateways)
    {
        _playerCrossings = hulls.Count == 0 ? [] : Crossings(hulls, gateways);
        _playerHulls = new HullIndex(hulls);
    }

    /// <summary>
    /// Whether the straight line from <paramref name="a"/> to <paramref name="b"/> (X/Z) meets one of the player's buildings' footprints: a road the
    /// player walled across (the level data's roads are laid through its own towns' gates, so only the player's buildings are tested).
    /// </summary>
    public bool CrossesPlayerBuildings(Vector3 a, Vector3 b) => _playerHulls.Meets(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// World X or Z of the grid's first cell edge (the world's -X/-Z edge).
    /// </summary>
    static float Origin => -WorldLayout.HalfWorldSize;
    /// <summary>
    /// The cell column or row of world coordinate <paramref name="v"/>, clamped into the grid.
    /// </summary>
    internal static int CellOf(float v) => Math.Clamp((int)MathF.Floor((v - Origin) / Cell), 0, Side - 1);
    /// <summary>
    /// The world X/Z centre of cell (<paramref name="x"/>, <paramref name="z"/>).
    /// </summary>
    internal static Vector2 Centre(int x, int z) => new(Origin + (x + 0.5f) * Cell, Origin + (z + 0.5f) * Cell);

    /// <summary>
    /// Builds the grid from the slope terrain (barred steps, the border, water depth bits, slope-walkable components) and, from the obstacles,
    /// <see cref="_crossings"/>; drops both factories.
    /// </summary>
    GridState Build()
    {
        var height = _slopeTerrain?.Invoke() ?? _terrain;
        _slopeTerrain = null;
        var result = new ushort[Side * Side];
        Parallel.For(0, Side, z =>
        {
            for (int x = 0; x < Side; x++) result[z * Side + x] = ForwardFlags(height, x, z);
        });

        SetReverseSteps(result, 0, 0, Side - 1, Side - 1);
        var components = ComputeComponents(result);
        // No gate of the level data's is opened: its towns are walked round where open ground allows, and its roads run through their gates.
        _crossings = Crossings(_obstacles?.Invoke() ?? [], []);
        _obstacles = null;
        return new GridState(result, components);
    }

    /// <summary>
    /// Labels each cell with its slope-walkable connected component id (undirected 8-neighbour graph over bits 0..7 of <paramref name="cells"/>), so
    /// queries between disconnected components skip expanding the grid before falling back to an unrestricted search.
    /// </summary>
    static int[] ComputeComponents(ushort[] cells)
    {
        int total = Side * Side;
        var components = new int[total];
        var queue = new int[total];
        int nextId = 0;

        for (int i = 0; i < total; i++)
        {
            if (components[i] != 0) continue;

            int id = ++nextId;
            components[i] = id;
            if ((cells[i] & 0xFF) == 0xFF) continue;

            int head = 0, tail = 0;
            queue[tail++] = i;
            while (head < tail)
            {
                int cell = queue[head++];
                ushort barred = cells[cell];
                int cx = cell % Side, cz = cell / Side;

                for (int k = 0; k < 8; k++)
                {
                    if ((barred & (1 << k)) != 0) continue;

                    var (dx, dz) = Directions[k];
                    int next = (cz + dz) * Side + cx + dx;
                    if (components[next] != 0) continue;

                    components[next] = id;
                    queue[tail++] = next;
                }
            }
        }

        return components;
    }

    /// <summary>
    /// Cell (<paramref name="x"/>, <paramref name="z"/>)'s water bits and its barred steps 0..3 (out of the world, or too steep on
    /// <paramref name="height"/>); the steps 4..7 are the same steps seen from the other end (<see cref="SetReverseSteps"/>).
    /// </summary>
    static ushort ForwardFlags(Func<float, float, float> height, int x, int z)
    {
        var c = Centre(x, z);
        float depth = WorldWater.Height - height(c.X, c.Y);
        ushort flags = depth > 0 ? (ushort)(Water | (Speed.WetStateOfDepth(depth) << WetShift)) : (ushort)0;
        for (int k = 0; k < 4; k++)
        {
            var (dx, dz) = Directions[k];
            int nx = x + dx, nz = z + dz;
            if (nx < 0 || nz < 0 || nx >= Side || nz >= Side || TooSteep(height, c, Centre(nx, nz), SteepestRise)) flags |= (ushort)(1 << k);
        }

        return flags;
    }

    /// <summary>
    /// Sets the barred steps 4..7 of the cells from column <paramref name="x0"/> and row <paramref name="z0"/> to <paramref name="x1"/> and
    /// <paramref name="z1"/> (inclusive) from the steps 0..3 of the cells at their other ends, and the steps out of the world.
    /// </summary>
    static void SetReverseSteps(ushort[] cells, int x0, int z0, int x1, int z1)
    {
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int flags = (cells[z * Side + x] & ~0xF0) | Border(x, z);
                for (int k = 0; k < 4; k++)
                {
                    var (dx, dz) = Directions[k];
                    int ox = x - dx, oz = z - dz;
                    if (ox >= 0 && oz >= 0 && ox < Side && oz < Side && (cells[oz * Side + ox] & (1 << k)) != 0) flags |= 1 << (k + 4);
                }

                cells[z * Side + x] = (ushort)flags;
            }
        }
    }

    /// <summary>
    /// For every step, whether the segment between the two cell centres meets one of the footprints <paramref name="hulls"/> and none of the
    /// <paramref name="gateways"/>' (a step through a gate is no crossing; the player's layer, as SetPlayerObstacles says).
    /// </summary>
    static byte[] Crossings(IReadOnlyList<Vector2[]> hulls, IReadOnlyList<Vector2[]> gateways)
    {
        var result = new byte[Side * Side];
        foreach (var hull in hulls)
        {
            foreach (var (cell, k, next) in StepsMeeting(hull))
            {
                result[cell] |= (byte)(1 << k);
                result[next] |= (byte)(1 << (k + 4));
            }
        }

        foreach (var gateway in gateways)
        {
            foreach (var (cell, k, next) in StepsMeeting(gateway))
            {
                result[cell] &= (byte)(0xFF ^ (1 << k));
                result[next] &= (byte)(0xFF ^ (1 << (k + 4)));
            }
        }

        return result;
    }

    /// <summary>
    /// The steps whose segment between the two cell centres meets the convex footprint <paramref name="hull"/>: the cell, the step's direction k
    /// (0..3) and the cell it leads to. None for a hull of fewer than three corners.
    /// </summary>
    static IEnumerable<(int Cell, int K, int Next)> StepsMeeting(Vector2[] hull)
    {
        if (hull.Length < 3) yield break;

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
                    yield return (z * Side + x, k, nz * Side + nx);
                }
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
    internal static bool Meets(Vector2 a, Vector2 b, Vector2[] hull)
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
    /// Whether the terrain between <paramref name="a"/> and <paramref name="b"/> rises or falls more than <paramref name="rise"/> per
    /// <see cref="SlopeStep"/> between any two samples. Between two samples under the water it does not: the surface is flat. A bank counts with the
    /// ground's real height on both sides of the water level, as the navmesh tests it (<see cref="ZoneGeometryGatherer"/>'s <c>AddTerrain</c>).
    /// </summary>
    internal static bool TooSteep(Func<float, float, float> terrain, Vector2 a, Vector2 b, float rise)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / SlopeStep));
        float previous = terrain(a.X, a.Y);
        for (int i = 1; i <= steps; i++)
        {
            var p = Vector2.Lerp(a, b, i / (float)steps);
            float h = terrain(p.X, p.Y);
            bool swims = MathF.Max(h, previous) <= WorldWater.Height;
            if (!swims && MathF.Abs(h - previous) > rise * (Vector2.Distance(a, b) / steps) / SlopeStep) return true;
            previous = h;
        }
        return false;
    }

    /// <summary>
    /// A route from <paramref name="from"/> to <paramref name="to"/>: the points where it turns (X/Z, Y the terrain or the water surface), both ends
    /// included; empty when the goal cannot be reached over the terrain (or the search ran out).
    /// </summary>
    public List<Vector3> Find(Vector3 from, Vector3 to, WaterCost water) => Find(from, to, water, shut: null);

    /// <summary>
    /// As <see cref="Find(Vector3, Vector3, WaterCost)"/>, round the cells whose centre <paramref name="shut"/> says the walker cannot reach
    /// (<see cref="ShutCost"/>; null: none).
    /// </summary>
    internal List<Vector3> Find(Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut) =>
        Find(CellOf(from.Z) * Side + CellOf(from.X), CellOf(to.Z) * Side + CellOf(to.X), from, to, water, shut, extraBarred: null);

    /// <summary>
    /// As <see cref="Find(Vector3, Vector3, WaterCost, Func{Vector3, bool})"/>, from the cell <paramref name="start"/> to <paramref name="goal"/> with
    /// additional direction bits in <paramref name="extraBarred"/> barred per cell (null: the grid as it is).
    /// </summary>
    internal List<Vector3> Find(int start, int goal, Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut,
        IReadOnlyDictionary<int, byte>? extraBarred)
    {
        if (Fine) return FindFine(start, goal, from, to, water, shut, extraBarred);

        return FindCoarse(start, goal, from, to, water, shut, extraBarred);
    }

    /// <summary>
    /// Whether routes are planned over the terrain between the grid's points as well (<see cref="FineRoute"/>).
    /// </summary>
    public bool Fine { get; set; }

    /// <summary>
    /// Reads the full terrain between two corners (world X/Z), for the routes planned finely; null: the terrain height the grid was made with.
    /// </summary>
    internal Func<Vector2, Vector2, Func<float, float, float>>? Ground { get; init; }

    /// <summary>
    /// How many places on the coarse route are tried as the end of the finely planned part: each try that fails may look at a lot of ground.
    /// </summary>
    const int MostTries = 3;

    /// <summary>
    /// The terrain between the grid's points.
    /// </summary>
    readonly FineRoute _fine;

    /// <summary>
    /// Whether the zones between two places are known to have no water, nor ground near its height.
    /// </summary>
    public bool IsDry(Vector3 a, Vector3 b) => _fine.IsDry(a, b);

    /// <summary>
    /// The way over the finer grid, for a long trip up to a place on the coarse route; the coarse route where the finer grid has none.
    /// </summary>
    List<Vector3> FindFine(int start, int goal, Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut,
        IReadOnlyDictionary<int, byte>? extraBarred)
    {
        _ = CurrentGrid;
        var hindrances = new FineRoute.Hindrances(Combined(_crossings, _playerCrossings), extraBarred, shut);
        if (Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) <= FineRoute.Reach * 1.25f)
            return _fine.Find(from, to, water, hindrances) ?? FindCoarse(start, goal, from, to, water, shut, extraBarred);

        var coarse = FindCoarse(start, goal, from, to, water, shut, extraBarred);
        float along = 0;
        int tries = 0;
        for (int i = 1; i < coarse.Count; i++)
        {
            float leg = Vector2.Distance(new(coarse[i - 1].X, coarse[i - 1].Z), new(coarse[i].X, coarse[i].Z));
            for (float d = MathF.Max(0, FineRoute.Reach - along); d < leg; d += Cell * 4)
            {
                var p = Vector3.Lerp(coarse[i - 1], coarse[i], d / leg);
                p.Y = MathF.Max(_terrain(p.X, p.Z), WorldWater.Height);
                if (_fine.Find(from, p, water, hindrances) is { } head) return [.. head, .. coarse.Skip(i)];
                if (++tries == MostTries || along + d > FineRoute.Reach * 1.25f) return coarse;
            }

            along += leg;
        }

        return coarse;
    }

    /// <summary>
    /// The way over the coarse grid alone.
    /// </summary>
    List<Vector3> FindCoarse(int start, int goal, Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut,
        IReadOnlyDictionary<int, byte>? extraBarred)
    {
        var grid = CurrentGrid;
        var cells = grid.Cells;
        int gx = goal % Side, gz = goal / Side;

        var shutCells = shut is null ? null : new ShutCells(shut, _terrain);

        // A goal the slope test cuts off (a narrow ramp the coarse grid smooths into a cliff) is still routed to, over the slopes at SteepCost: the
        // navmesh near the walker finds the real way up. Checking slope components first skips expanding the whole grid when no slope-walkable path
        // exists.
        if (grid.Components[start] == grid.Components[goal])
        {
            var route = Find(cells, start, goal, gx, gz, from, to, water, slopes: true, shutCells, extraBarred);
            if (route.Count > 0) return route;
        }

        return Find(cells, start, goal, gx, gz, from, to, water, slopes: false, shutCells, extraBarred);
    }

    /// <summary>
    /// One search between <paramref name="start"/> and <paramref name="goal"/>, with slope-barred steps kept closed when <paramref name="slopes"/> is
    /// set (else at <see cref="SteepCost"/>): the route's turns, empty when the goal is not reached.
    /// </summary>
    List<Vector3> Find(ushort[] map, int start, int goal, int gx, int gz, Vector3 from, Vector3 to, WaterCost water, bool slopes,
        ShutCells? shut, IReadOnlyDictionary<int, byte>? extraBarred)
    {
        var crossing = Combined(_crossings, _playerCrossings);
        // By wet state 1..3, never below dry ground.
        Span<float> waterCost = [1, MathF.Max(1, water[1]), MathF.Max(1, water[2]), MathF.Max(1, water[3])];
        var buffer = Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) <= ShortSearch ? Acquire(_shortSearch) : AcquireLong();
        try
        {
            var cellsOnRoute = SearchCells(buffer, start, goal, gx, gz, map, crossing, waterCost, slopes, shut, extraBarred);
            if (cellsOnRoute is null) return [];

            cellsOnRoute.Reverse();
            return Turns(from, to, cellsOnRoute, map, crossing, shut, extraBarred);
        }
        finally
        {
            Monitor.Exit(buffer);
        }
    }

    /// <summary>
    /// Acquires <paramref name="buffer"/>'s monitor lock and returns it.
    /// </summary>
    static SearchBuffer Acquire(SearchBuffer buffer)
    {
        Monitor.Enter(buffer);
        return buffer;
    }

    /// <summary>
    /// Acquires the first free long search buffer without blocking, or waits on the primary buffer when all are busy.
    /// </summary>
    SearchBuffer AcquireLong()
    {
        foreach (var candidate in _longSearches)
            if (Monitor.TryEnter(candidate)) return candidate;

        return Acquire(_longSearches[0]);
    }

    /// <summary>
    /// The A* search on <paramref name="b"/> (the caller holds its lock). The cells from the goal back to the start, or null when the goal is not
    /// reached.
    /// </summary>
    static List<int>? SearchCells(SearchBuffer b, int start, int goal, int gx, int gz, ushort[] map, byte[] crossing, Span<float> waterCost,
        bool slopes, ShutCells? shut, IReadOnlyDictionary<int, byte>? extraBarred)
    {
        int generation = b.Begin();
        var open = b.Open;
        b.G[start] = 0;
        b.Parent[start] = -1;
        b.Stamp[start] = generation;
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
            float gc = b.G[cell];
            if (f > gc + HeuristicWeight * Heuristic(cx, cz, gx, gz) + 1e-3f) continue;   // a stale entry
            if (++expanded > MaxExpanded) break;
            SafePoint.Every(expanded);
            ushort flags = map[cell];
            if (extraBarred is not null && extraBarred.TryGetValue(cell, out byte extra)) flags |= extra;
            ushort barred = slopes ? flags : Border(cx, cz);
            for (int k = 0; k < 8; k++)
            {
                if ((barred & (1 << k)) != 0) continue;
                var (dx, dz) = Directions[k];
                int next = (cz + dz) * Side + cx + dx;
                float step = (k & 1) == 0 ? 1 : MathF.Sqrt(2);
                // Half the step in each cell; water cells cost the water factor.
                float cost = step * 0.5f * (waterCost[(flags >> WetShift) & 3] + waterCost[(map[next] >> WetShift) & 3]);

                // The dearest of them, not their product: a way out that is all three would have the whole world searched for a way round first.
                float hindrance = (crossing[cell] & (1 << k)) != 0 ? BuildingCost : 1;
                if ((flags & (1 << k)) != 0) hindrance = MathF.Max(hindrance, SteepCost);
                if (shut is not null && shut.Contains(next)) hindrance = MathF.Max(hindrance, ShutCost);
                cost *= hindrance;

                float gn = gc + cost;
                if (b.Stamp[next] == generation && gn >= b.G[next]) continue;
                b.Stamp[next] = generation;
                b.G[next] = gn;
                b.Parent[next] = cell;
                open.Enqueue(next, gn + HeuristicWeight * Heuristic(cx + dx, cz + dz, gx, gz));
            }
        }

        if (!found) return null;

        var cellsOnRoute = b.Route;
        cellsOnRoute.Clear();
        for (int c = goal; c >= 0; c = b.Parent[c]) cellsOnRoute.Add(c);
        return cellsOnRoute;
    }

    /// <summary>
    /// The route's points: the cells where it turns, with the real ends on it, then smoothed.
    /// </summary>
    List<Vector3> Turns(Vector3 from, Vector3 to, List<int> cellsOnRoute, ushort[] map, byte[] crossing, ShutCells? shut,
        IReadOnlyDictionary<int, byte>? extraBarred)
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
        return Smooth(route, map, crossing, shut, extraBarred);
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
    /// Drops turning points the walker can skip: a straight line between the neighbours that crosses only open, dry cells, no building and
    /// none of the <paramref name="shut"/> cells.
    /// </summary>
    static List<Vector3> Smooth(List<Vector3> route, ushort[] map, byte[] crossing, ShutCells? shut,
        IReadOnlyDictionary<int, byte>? extraBarred)
    {
        if (route.Count <= 2) return route;
        var result = new List<Vector3> { route[0] };
        int anchor = 0;
        for (int i = 2; i < route.Count; i++)
        {
            if (Clear(route[anchor], route[i], map, crossing, shut, extraBarred)) continue;
            result.Add(route[i - 1]);
            anchor = i - 1;
        }
        result.Add(route[^1]);
        return result;
    }

    /// <summary>
    /// Whether the straight line steps only between neighbouring dry cells without a barred step, a building crossing or a
    /// <paramref name="shut"/> cell (walked cell by cell).
    /// </summary>
    static bool Clear(Vector3 a, Vector3 b, ushort[] map, byte[] crossing, ShutCells? shut, IReadOnlyDictionary<int, byte>? extraBarred)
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
            int fromCell = z * Side + x;
            ushort cellFlags = map[fromCell];
            if (extraBarred is not null && extraBarred.TryGetValue(fromCell, out byte extra)) cellFlags |= extra;
            if ((cellFlags & (1 << k)) != 0 || (crossing[fromCell] & (1 << k)) != 0
                || (map[nz * Side + nx] & Water) != 0 || shut?.Contains(nz * Side + nx) == true)
                return false;
            (x, z) = (nx, nz);
        }
        return x == tx && z == tz;
    }

    /// <summary>
    /// The cells one search is told the walker cannot reach, each asked about once.
    /// </summary>
    sealed class ShutCells(Func<Vector3, bool> shut, Func<float, float, float> terrain)
    {
        /// <summary>
        /// The answers so far by cell.
        /// </summary>
        readonly Dictionary<int, bool> _known = [];

        /// <summary>
        /// Whether the walker cannot reach <paramref name="cell"/>.
        /// </summary>
        public bool Contains(int cell)
        {
            if (_known.TryGetValue(cell, out bool known)) return known;

            var centre = Centre(cell % Side, cell / Side);
            var ground = new Vector3(centre.X, MathF.Max(terrain(centre.X, centre.Y), WorldWater.Height), centre.Y);
            return _known[cell] = shut(ground);
        }
    }

    /// <summary>
    /// Immutable grid snapshot pairing cell slope/water flags with slope-walkable connected component ids.
    /// </summary>
    sealed record GridState(ushort[] Cells, int[] Components);

    /// <summary>
    /// One search's working arrays over the whole grid, allocated by its first search (about 28 MB) and kept; one search at a time.
    /// </summary>
    sealed class SearchBuffer
    {
        /// <summary>
        /// The cost so far per cell.
        /// </summary>
        public float[] G { get; private set; } = [];
        /// <summary>
        /// The parent cell per cell.
        /// </summary>
        public int[] Parent { get; private set; } = [];
        /// <summary>
        /// The generation each cell was last touched in: a cell of an older generation is unvisited.
        /// </summary>
        public int[] Stamp { get; private set; } = [];
        /// <summary>
        /// The open queue reused between searches on this buffer.
        /// </summary>
        public PriorityQueue<int, float> Open { get; } = new();
        /// <summary>
        /// The traced route cell list reused between searches on this buffer.
        /// </summary>
        public List<int> Route { get; } = [];
        /// <summary>
        /// The current search's generation in <see cref="Stamp"/>; at <see cref="int.MaxValue"/> the stamps are cleared and it starts again at 1.
        /// </summary>
        int _generation;

        /// <summary>
        /// Starts a search: allocates the arrays on first use, clears the open queue and route scratch, and returns the new generation.
        /// </summary>
        public int Begin()
        {
            if (G.Length == 0) (G, Parent, Stamp) = (new float[Side * Side], new int[Side * Side], new int[Side * Side]);

            Open.Clear();
            Route.Clear();
            if (++_generation == int.MaxValue)
            {
                Array.Clear(Stamp);
                _generation = 1;
            }

            return _generation;
        }
    }
}
