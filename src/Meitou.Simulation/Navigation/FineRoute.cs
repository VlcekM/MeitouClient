using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Threading;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The terrain between the coarse grid's points (docs/game/pathfinding.md "Long routes"): a grid of <see cref="Cell"/> units, the quads the navmesh
/// builder cuts the terrain into, open where the builder finds them walkable. <see cref="CoarseRoute"/> tests one line between two points 192 apart,
/// so it misses a canyon narrower than that and a way up beside a cliff, and a walker found out only when the ground there was loaded. Worked out a
/// zone at a time, when a route first comes there, and kept. Any thread may ask.
/// </summary>
internal sealed class FineRoute
{
    /// <summary>
    /// The edge of a cell in world units.
    /// </summary>
    public const int Cell = 2 * WorldLayout.SampleSpacing;

    /// <summary>
    /// Cells along a zone's edge.
    /// </summary>
    public const int PerZone = WorldLayout.ZoneSize / Cell;

    /// <summary>
    /// Zones along the world's edge.
    /// </summary>
    public const int Zones = WorldLayout.WorldSize / WorldLayout.ZoneSize;

    /// <summary>
    /// Cells along the world's edge.
    /// </summary>
    public const int Side = Zones * PerZone;

    /// <summary>
    /// The most cells one search looks at; a route that needs more is left to the coarse grid.
    /// </summary>
    public const int MostExpanded = 400_000;

    /// <summary>
    /// How far (units) from its start a route is planned finely; the coarse route goes on from there.
    /// </summary>
    public const float Reach = 24000;

    /// <summary>
    /// How much longer than the straight way the estimate of the way left may count.
    /// </summary>
    public const float HeuristicWeight = 1.2f;

    /// <summary>
    /// Bit mask for both walkable triangles of a cell.
    /// </summary>
    public const byte Flat = Low | High;

    /// <summary>
    /// The most cells looked at to tell that an end lies on closed-in ground.
    /// </summary>
    const int ClosedIn = 1500;

    /// <summary>
    /// What a step over a building costs, in cells: as on the coarse grid.
    /// </summary>
    const float Hindered = (CoarseRoute.ShutCost - 1) * CoarseRoute.Cell / Cell;

    /// <summary>
    /// What a step through a known dead end costs, in cells: more than any way round, so one is crossed only when no other way is left.
    /// </summary>
    const float DeadEnd = 100_000;

    /// <summary>
    /// A cell's triangle on its low X and high Z edges.
    /// </summary>
    const byte Low = 1;

    /// <summary>
    /// A cell's triangle on its low Z and high X edges.
    /// </summary>
    const byte High = 2;

    /// <summary>
    /// Set on a cell known to lie on ground that goes on for more than <see cref="ClosedIn"/> cells, so nobody has to look again.
    /// </summary>
    const byte Wide = 128;

    /// <summary>
    /// The most goals remembered in <see cref="_noWay"/>.
    /// </summary>
    const int MostNoWay = 4096;

    /// <summary>
    /// The most zones whose ground is kept, some 40 KB each.
    /// </summary>
    const int MostGround = 256;

    /// <summary>
    /// Height above water below which a zone is not marked unconditionally dry (accounts for coarse terrain heights).
    /// </summary>
    const float DryMargin = 40;

    /// <summary>
    /// World X/Z coordinate of cell (0, 0).
    /// </summary>
    const float Origin = -WorldLayout.HalfWorldSize;

    /// <summary>
    /// Cosine of <see cref="CoarseRoute.MaxSlopeDegrees"/>, the minimum vertical normal component of a walkable triangle.
    /// </summary>
    static readonly float Flattest = MathF.Cos(CoarseRoute.MaxSlopeDegrees * MathF.PI / 180);

    /// <summary>
    /// A path thread's search, kept between routes.
    /// </summary>
    [ThreadStatic]
    static Search? s_search;

    /// <summary>
    /// The simulation's terrain height, coarse far from the start: for the height of a route's points alone.
    /// </summary>
    readonly Func<float, float, float> _terrain;

    /// <summary>
    /// Reads the full terrain between two corners (world X/Z); null: <see cref="_terrain"/> is that.
    /// </summary>
    readonly Func<Vector2, Vector2, Func<float, float, float>?>? _ground;

    /// <summary>
    /// Block-level rough planner over this grid's cells.
    /// </summary>
    readonly FineRouteBlocks _blocks;

    /// <summary>
    /// Each zone's cells: which of the two triangles can be walked (<see cref="Low"/>, <see cref="High"/>), and the wet state from bit 2 on.
    /// </summary>
    readonly byte[]?[] _zones = new byte[Zones * Zones][];

    /// <summary>
    /// The zones known to lie well over the water: the simulation's own heights are rougher than the ones read here.
    /// </summary>
    readonly bool[] _dry = new bool[Zones * Zones];

    /// <summary>
    /// When each zone was last asked for, by the count of zones worked out.
    /// </summary>
    readonly int[] _used = new int[Zones * Zones];

    /// <summary>
    /// Goals proven unreachable from a start piece on the terrain, cleared when terrain changes.
    /// </summary>
    readonly ConcurrentDictionary<(int StartPiece, int Goal), bool> _noWay = new();

    /// <summary>
    /// Cached delegate recording zone use for <see cref="Search.Used"/>.
    /// </summary>
    Action<int>? _noteUse;

    /// <summary>
    /// Counts the changes of the terrain: what was worked out from the ground before one is not kept after it.
    /// </summary>
    int _version;

    /// <summary>
    /// Monotonic counter of zones computed, used for LRU eviction in <see cref="DropOldest"/>.
    /// </summary>
    int _worked;

    /// <summary>
    /// Creates a fine terrain router over <paramref name="terrain"/> and optional full-detail <paramref name="ground"/> reader.
    /// </summary>
    public FineRoute(Func<float, float, float> terrain, Func<Vector2, Vector2, Func<float, float, float>?>? ground)
    {
        _terrain = terrain;
        _ground = ground;
        _blocks = new FineRouteBlocks(this);
    }

    /// <summary>
    /// Lock object shared with <see cref="FineRouteBlocks"/> for cache updates and invalidation.
    /// </summary>
    internal object Gate => _zones;

    /// <summary>
    /// Current terrain version; incremented on every <see cref="TerrainChanged"/>.
    /// </summary>
    internal int Version => Volatile.Read(ref _version);

    /// <summary>
    /// What the coarse grid knows of the steps between its cells.
    /// </summary>
    internal readonly record struct Hindrances(byte[] Crossing, IReadOnlyDictionary<int, byte>? Barred, Func<Vector3, bool>? Shut)
    {
        /// <summary>
        /// What going from one coarse cell to the one beside it costs on top, in cells: over a building, or through a dead end.
        /// </summary>
        public float Between(int from, int to)
        {
            if (from == to) return 0;

            int k = Array.IndexOf(CoarseRoute.Directions,
                (to % CoarseRoute.Side - from % CoarseRoute.Side, to / CoarseRoute.Side - from / CoarseRoute.Side));
            if (k < 0) return 0;
            if (Barred is not null && Barred.TryGetValue(from, out byte barred) && (barred & (1 << k)) != 0) return DeadEnd;

            return Crossing.Length > 0 && (Crossing[from] & (1 << k)) != 0 ? Hindered : 0;
        }
    }

    /// <summary>
    /// Drops what is known of the ground in a box whose terrain changed.
    /// </summary>
    public void TerrainChanged(Vector2 min, Vector2 max)
    {
        // In one go, the number last: a search that reads the new number finds the old ground gone, and the answer of any other is not kept.
        lock (_zones)
        {
            // Wide ground may be closed in by the change, however far off it goes on.
            foreach (var cells in _zones)
                for (int i = 0; cells is not null && i < cells.Length; i++) cells[i] &= unchecked((byte)~Wide);

            for (int z = ZoneOf(min.Y - Cell); z <= ZoneOf(max.Y + Cell); z++)
                for (int x = ZoneOf(min.X - Cell); x <= ZoneOf(max.X + Cell); x++)
                {
                    Volatile.Write(ref _zones[z * Zones + x], null);
                    Volatile.Write(ref _dry[z * Zones + x], false);
                }

            _blocks.Forget(min, max);
            Volatile.Write(ref _version, _version + 1);
            _noWay.Clear();
        }

        static int ZoneOf(float v) => IndexOf(v) / PerZone;
    }

    /// <summary>
    /// The way from <paramref name="from"/> to <paramref name="to"/> over ground that can be walked, from turn to turn; null: none was found, or an
    /// end lies on ground closed in by cliffs.
    /// </summary>
    public List<Vector3>? Find(Vector3 from, Vector3 to, WaterCost water, Hindrances hindrances)
    {
        int start = Open(from), goal = Open(to);
        if (start < 0 || goal < 0) return null;

        if (hindrances.Shut is null && Clear(from, to, hindrances)) return [from, to];

        int version = Version;
        var search = s_search ??= new Search();
        search.Used = _noteUse ??= zone => Volatile.Write(ref _used[zone], Volatile.Read(ref _worked));
        int startPiece = _blocks.PieceOf(start);
        var asked = (startPiece, goal);
        if ((startPiece & 511) != 0 && _noWay.ContainsKey(asked)) return null;
        if (start != goal && IsClosedIn(search, goal, start)) return NoWay(terrainOnly: true);
        // Says nothing of a walker elsewhere in the zone, so it is not remembered.
        if (start != goal && IsClosedIn(search, start, goal)) return null;

        Span<float> wet = [1, MathF.Max(1, water[1]), MathF.Max(1, water[2]), MathF.Max(1, water[3])];
        var (gx, gz) = (goal % Side, goal / Side);
        // A near or open way is found at once. Else roughly first, block by block, then cell by cell along that way alone.
        bool along = false;
        int most = FineRouteBlocks.FirstLook, looks = 0;
        search.Rough.Costly.Clear();

    again:
        search.Begin();
        search.Put(start, -1, 0);
        search.Open.Enqueue(start, 0);
        int expanded = 0;
        bool found = false;
        while (search.Open.TryDequeue(out int cell, out _))
        {
            if (cell == goal)
            {
                found = true;
                break;
            }

            if (!search.Close(cell)) continue;
            if (++expanded > most && most < MostExpanded) break;
            if (expanded > MostExpanded) return NoWay(terrainOnly: false);

            SafePoint.Every(expanded);
            var (x, z) = (cell % Side, cell / Side);
            float so = search.CostOf(cell);
            byte ground = Ground(x, z);
            int coarse = CoarseOf(x, z);
            for (int k = 0; k < 8; k++)
            {
                var (dx, dz) = CoarseRoute.Directions[k];
                int nx = x + dx, nz = z + dz;
                if (!Steps(x, z, dx, dz) || (along && !search.Rough.OnTheWay(nx, nz))) continue;

                int next = nz * Side + nx;
                float cost = ((k & 1) == 0 ? 0.5f : 0.70710677f) * (wet[ground >> 2] + wet[Ground(nx, nz) >> 2]);
                int nextCoarse = CoarseOf(nx, nz);
                cost += hindrances.Between(coarse, nextCoarse);
                if (!search.Better(next, so + cost)) continue;
                if (hindrances.Shut is { } shut && IsShut(search, shut, next))
                {
                    cost *= CoarseRoute.ShutCost;
                    if (!search.Better(next, so + cost)) continue;
                }

                search.Put(next, cell, so + cost);
                search.Open.Enqueue(next, so + cost + HeuristicWeight * Left(nx, nz, gx, gz));
            }
        }

        if (!found && !along && (most == MostExpanded || expanded <= most)) return NoWay(terrainOnly: expanded <= most);
        if (!found && !along)
        {
            most = MostExpanded;
            var rough = _blocks.Roughly(search, start, goal, wet, hindrances);
            if (rough == false) return NoWay(terrainOnly: true);
            along = rough == true;
            goto again;
        }

        var cells = new List<int>();
        for (int c = found ? goal : -1; c >= 0; c = search.ParentOf(c)) cells.Add(c);
        // Over a building, through a dead end or shut ground: there may be a way without, off this one. Once nothing new is in the way, there is none.
        if (along && (!found || _blocks.Hinders(search, cells, hindrances)))
        {
            along = found && ++looks < FineRouteBlocks.MostLooks && _blocks.Roughly(search, start, goal, wet, hindrances) == true;
            goto again;
        }

        cells.Reverse();
        return Turns(from, to, cells, hindrances);

        List<Vector3>? NoWay(bool terrainOnly)
        {
            if ((startPiece & 511) != 0 && (terrainOnly || (hindrances.Barred is null && hindrances.Shut is null)))
            {
                if (_noWay.Count >= MostNoWay) _noWay.Clear();
                lock (_zones)
                    if (version == _version) _noWay[asked] = true;
            }

            return null;
        }
    }

    /// <summary>
    /// Whether every zone in the box between two places is known to be dry.
    /// </summary>
    public bool IsDry(Vector3 a, Vector3 b)
    {
        for (int z = IndexOf(MathF.Min(a.Z, b.Z)) / PerZone, z1 = IndexOf(MathF.Max(a.Z, b.Z)) / PerZone; z <= z1; z++)
            for (int x = IndexOf(MathF.Min(a.X, b.X)) / PerZone, x1 = IndexOf(MathF.Max(a.X, b.X)) / PerZone; x <= x1; x++)
                if (!Volatile.Read(ref _dry[z * Zones + x])) return false;

        return true;
    }

    /// <summary>
    /// Whether a cell lies on loaded ground the walker cannot reach, asked once a search for each two by two of them.
    /// </summary>
    internal bool IsShut(Search search, Func<Vector3, bool> shut, int cell)
    {
        int block = (cell / Side & ~1) * Side + (cell % Side & ~1);
        if (search.KnownShut(block) is { } known) return known;

        return search.KeepShut(block, shut(At(cell)));
    }

    /// <summary>
    /// Whether a step to the next cell stays on open ground; a diagonal one goes by one of the cells beside it.
    /// </summary>
    internal bool Steps(int x, int z, int dx, int dz)
    {
        if ((uint)(x + dx) >= Side || (uint)(z + dz) >= Side) return false;
        if (dx == 0 || dz == 0) return Joins(x, z, dx, dz);

        return (Joins(x, z, dx, 0) && Joins(x + dx, z, 0, dz)) || (Joins(x, z, 0, dz) && Joins(x, z + dz, dx, 0));
    }

    /// <summary>
    /// A cell's ground (<see cref="_zones"/>).
    /// </summary>
    internal byte Ground(int x, int z)
    {
        int zone = z / PerZone * Zones + x / PerZone;
        var cells = Volatile.Read(ref _zones[zone]) ?? Look(zone);
        return (byte)(cells[z % PerZone * PerZone + x % PerZone] & ~Wide);
    }

    /// <summary>
    /// World point at the centre of <paramref name="cell"/> on terrain or water surface.
    /// </summary>
    internal Vector3 At(int cell)
    {
        var c = Centre(cell % Side, cell / Side);
        return new(c.X, MathF.Max(_terrain(c.X, c.Y), WorldWater.Height), c.Y);
    }

    /// <summary>
    /// Octile distance heuristic in cells from (<paramref name="x"/>, <paramref name="z"/>) to (<paramref name="gx"/>, <paramref name="gz"/>).
    /// </summary>
    internal static float Left(int x, int z, int gx, int gz)
    {
        int dx = Math.Abs(x - gx), dz = Math.Abs(z - gz);
        return Math.Max(dx, dz) + 0.41421357f * Math.Min(dx, dz);
    }

    /// <summary>
    /// Cell index along one axis for world coordinate <paramref name="v"/>.
    /// </summary>
    internal static int IndexOf(float v) => Math.Clamp((int)MathF.Floor((v - Origin) / Cell), 0, Side - 1);

    /// <summary>
    /// Coarse grid cell index containing fine cell (<paramref name="x"/>, <paramref name="z"/>).
    /// </summary>
    internal static int CoarseOf(int x, int z) =>
        (int)((z + 0.5f) * Cell / CoarseRoute.Cell) * CoarseRoute.Side + (int)((x + 0.5f) * Cell / CoarseRoute.Cell);

    /// <summary>
    /// The nearest open cell to a point, itself or within two of it; -1: none.
    /// </summary>
    int Open(Vector3 p)
    {
        int x = IndexOf(p.X), z = IndexOf(p.Z), best = -1;
        float least = float.MaxValue;
        for (int nz = Math.Max(0, z - 2); nz <= Math.Min(Side - 1, z + 2); nz++)
            for (int nx = Math.Max(0, x - 2); nx <= Math.Min(Side - 1, x + 2); nx++)
            {
                if ((Ground(nx, nz) & Flat) == 0) continue;

                float d = Vector2.DistanceSquared(Centre(nx, nz), new(p.X, p.Z));
                if (d < least) (least, best) = (d, nz * Side + nx);
            }

        return best;
    }

    /// <summary>
    /// Whether the ground round <paramref name="cell"/> ends on every side within <see cref="ClosedIn"/> cells, without <paramref name="other"/>.
    /// </summary>
    bool IsClosedIn(Search search, int cell, int other)
    {
        if (IsWide(cell)) return false;

        int version = Version;
        search.Begin();
        var ahead = search.Ahead;
        var seen = search.Seen;
        ahead.Clear();
        seen.Clear();
        ahead.Enqueue(cell);
        seen.Add(cell);
        search.Put(cell, -1, 0);
        bool closed = true;
        int looked = 0;
        while (closed && ahead.TryDequeue(out int at))
        {
            SafePoint.Every(++looked);
            var (x, z) = (at % Side, at / Side);
            foreach (var (dx, dz) in CoarseRoute.Directions)
            {
                int next = (z + dz) * Side + x + dx;
                if (!Steps(x, z, dx, dz) || !search.Better(next, 0)) continue;

                search.Put(next, at, 0);
                seen.Add(next);
                if (next == other) return false;
                if (seen.Count <= ClosedIn && !IsWide(next))
                {
                    ahead.Enqueue(next);
                    continue;
                }

                KeepWide(seen, version);
                closed = false;
                break;
            }
        }

        return closed;
    }

    /// <summary>
    /// The turns of a way over the cells, legs drawn straight where the ground between is open.
    /// </summary>
    List<Vector3> Turns(Vector3 from, Vector3 to, List<int> cells, Hindrances hindrances)
    {
        var points = new List<Vector3> { from };
        for (int i = 1; i + 1 < cells.Count; i++)
            if (cells[i] - cells[i - 1] != cells[i + 1] - cells[i]) points.Add(At(cells[i]));

        points.Add(to);
        var route = new List<Vector3> { from };
        for (int i = 2, anchor = 0; i < points.Count; i++)
        {
            if (Clear(points[anchor], points[i], hindrances)) continue;

            route.Add(points[i - 1]);
            anchor = i - 1;
        }

        route.Add(to);
        return route;
    }

    /// <summary>
    /// Whether the straight line between two points keeps to open, dry ground and crosses nothing the coarse grid knows of.
    /// </summary>
    bool Clear(Vector3 a, Vector3 b, Hindrances hindrances)
    {
        int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)) / (Cell * 0.5f)));
        var (x, z) = (IndexOf(a.X), IndexOf(a.Z));
        for (int i = 1; i <= samples; i++)
        {
            var p = Vector3.Lerp(a, b, i / (float)samples);
            var (nx, nz) = (IndexOf(p.X), IndexOf(p.Z));
            if (nx == x && nz == z) continue;
            if (Ground(nx, nz) != Flat || !Steps(x, z, nx - x, nz - z) || hindrances.Between(CoarseOf(x, z), CoarseOf(nx, nz)) > 0) return false;

            (x, z) = (nx, nz);
        }

        return true;
    }

    /// <summary>
    /// Whether the triangles on either side of the edge between two cells can both be walked.
    /// </summary>
    bool Joins(int x, int z, int dx, int dz)
    {
        bool up = dx > 0 || dz < 0;
        return (Ground(x, z) & (up ? High : Low)) != 0 && (Ground(x + dx, z + dz) & (up ? Low : High)) != 0;
    }

    /// <summary>
    /// Whether <paramref name="cell"/> is already marked as lying on wide ground.
    /// </summary>
    bool IsWide(int cell)
    {
        var (x, z) = (cell % Side, cell / Side);
        return Volatile.Read(ref _zones[z / PerZone * Zones + x / PerZone]) is { } cells
            && (cells[z % PerZone * PerZone + x % PerZone] & Wide) != 0;
    }

    /// <summary>
    /// Marks cells found to lie on wide ground, unless some terrain has changed since <paramref name="version"/>.
    /// </summary>
    void KeepWide(List<int> seen, int version)
    {
        lock (_zones)
        {
            if (version != _version) return;

            foreach (int cell in seen)
            {
                var (x, z) = (cell % Side, cell / Side);
                if (_zones[z / PerZone * Zones + x / PerZone] is { } cells) cells[z % PerZone * PerZone + x % PerZone] |= Wide;
            }
        }
    }

    /// <summary>
    /// Works out a zone's cells. Two threads may both do it: they find the same.
    /// </summary>
    byte[] Look(int zone)
    {
        // Each takes a while.
        SafePoint.Every(0);
        int x0 = zone % Zones * PerZone, z0 = zone / Zones * PerZone;
        int version = Version;
        var low = new Vector2(Origin + x0 * Cell, Origin + z0 * Cell);
        var height = _ground?.Invoke(low, low + new Vector2(PerZone * Cell)) ?? _terrain;
        const int row = PerZone + 1;
        var heights = new float[row * row];
        for (int z = 0; z < row; z++)
            for (int x = 0; x < row; x++)
                heights[z * row + x] = height(Origin + (x0 + x) * Cell, Origin + (z0 + z) * Cell);

        float lowest = float.MaxValue;
        foreach (float h in heights) lowest = MathF.Min(lowest, h);
        var cells = new byte[PerZone * PerZone];
        for (int z = 0; z < PerZone; z++)
        {
            for (int x = 0; x < PerZone; x++)
            {
                float a = heights[z * row + x], b = heights[z * row + x + 1], c = heights[(z + 1) * row + x], d = heights[(z + 1) * row + x + 1];
                float depth = WorldWater.Height - (a + b + c + d) / 4;
                (a, b, c, d) = (Dry(a), Dry(b), Dry(c), Dry(d));

                // The quad's triangles (a, c, d) and (a, d, b), as the builder cuts it.
                int open = (Walkable(d - c, c - a) ? Low : 0) | (Walkable(b - a, d - b) ? High : 0);
                cells[z * PerZone + x] = (byte)(open | (depth > 0 ? Speed.WetStateOfDepth(depth) << 2 : 0));
            }
        }

        lock (_zones)
            if (version == _version)
            {
                Volatile.Write(ref _zones[zone], cells);
                Volatile.Write(ref _dry[zone], lowest > WorldWater.Height + DryMargin);
                DropOldest(zone);
            }

        return cells;

        static float Dry(float height) => MathF.Max(height, WorldWater.Height);
        static bool Walkable(float alongX, float alongZ) => Cell >= Flattest * MathF.Sqrt(Cell * Cell + alongX * alongX + alongZ * alongZ);
    }

    /// <summary>
    /// Drops the ground of the zones no search has been to for the longest, when there are too many. The caller holds the lock.
    /// </summary>
    void DropOldest(int added)
    {
        Volatile.Write(ref _used[added], Interlocked.Increment(ref _worked));
        int held = _zones.Count(z => z is not null);
        if (held <= MostGround) return;

        var oldest = Enumerable.Range(0, _zones.Length)
            .Where(z => _zones[z] is not null)
            .OrderBy(z => Volatile.Read(ref _used[z]))
            .Take(MostGround / 4)
            .ToArray();
        foreach (int zone in oldest)
        {
            Volatile.Write(ref _zones[zone], null);
            _blocks.DropZone(zone);
        }
    }

    /// <summary>
    /// World X/Z centre of fine cell (<paramref name="x"/>, <paramref name="z"/>).
    /// </summary>
    static Vector2 Centre(int x, int z) => new(Origin + (x + 0.5f) * Cell, Origin + (z + 0.5f) * Cell);

    /// <summary>
    /// The cells a search has come to, a zone's at a time.
    /// </summary>
    internal sealed class Search
    {
        /// <summary>
        /// The most zones' nodes kept between searches, 6 MB.
        /// </summary>
        const int MostKept = 24;

        /// <summary>
        /// Per-zone node tables allocated for the current search.
        /// </summary>
        readonly Dictionary<int, Node[]> _zones = [];

        /// <summary>
        /// Recycled node tables held for subsequent searches.
        /// </summary>
        readonly Stack<Node[]> _spare = new();

        /// <summary>
        /// Current search stamp (even; <c>_stamp + 1</c> marks a closed node).
        /// </summary>
        int _stamp;

        /// <summary>
        /// Last accessed zone index, cached for fast lookup.
        /// </summary>
        int _zone = -1;

        /// <summary>
        /// Node array for <see cref="_zone"/>.
        /// </summary>
        Node[] _nodes = [];

        /// <summary>
        /// A* open priority queue shared with <see cref="FineRouteBlocks.Roughly"/>.
        /// </summary>
        public PriorityQueue<int, float> Open { get; } = new();

        /// <summary>
        /// BFS queue used by <see cref="IsClosedIn"/>.
        /// </summary>
        public Queue<int> Ahead { get; } = new();

        /// <summary>
        /// Visited cell list used by <see cref="IsClosedIn"/>.
        /// </summary>
        public List<int> Seen { get; } = [];

        /// <summary>
        /// Scratch state for block-level rough searches.
        /// </summary>
        public FineRouteBlocks.RoughSearch Rough { get; } = new();

        /// <summary>
        /// Callback invoked when a zone is touched during a search.
        /// </summary>
        public Action<int>? Used { get; set; }

        /// <summary>
        /// Per-cell A* search entry.
        /// </summary>
        struct Node
        {
            /// <summary>
            /// Best known g-cost to this cell.
            /// </summary>
            public float Cost;

            /// <summary>
            /// Predecessor cell index (-1 for the start cell).
            /// </summary>
            public int Parent;

            /// <summary>
            /// Search stamp recording whether this cell is open (<c>_stamp</c>) or closed (<c>_stamp + 1</c>).
            /// </summary>
            public int Stamp;

            /// <summary>
            /// Search stamp recording cached shut-ground result for this cell's 2x2 block.
            /// </summary>
            public int Shut;
        }

        /// <summary>
        /// Resets scratch state for a new search, recycling zone arrays when too many accumulated.
        /// </summary>
        public void Begin()
        {
            Open.Clear();
            _stamp += 2;
            // Some 130 zones' worth is 34 MB: a long way round is not kept for ever.
            if (_zones.Count <= MostKept && _stamp < int.MaxValue - 4) return;

            // The nodes of a few go to the next search, for other zones: their stamps are old.
            foreach (var nodes in _zones.Values)
                if (_spare.Count < MostKept) _spare.Push(nodes);
            _zones.Clear();
            _zone = -1;
            if (_stamp < int.MaxValue - 4) return;

            _spare.Clear();
            _stamp = 2;
        }

        /// <summary>
        /// Marks a cell as looked at; false: it was already.
        /// </summary>
        public bool Close(int cell)
        {
            ref var node = ref Of(cell);
            if (node.Stamp == _stamp + 1) return false;

            node.Stamp = _stamp + 1;
            return true;
        }

        /// <summary>
        /// Whether <paramref name="cost"/> improves on the best known open cost for <paramref name="cell"/>.
        /// </summary>
        public bool Better(int cell, float cost)
        {
            ref var node = ref Of(cell);
            return node.Stamp < _stamp || (node.Stamp == _stamp && cost < node.Cost);
        }

        /// <summary>
        /// Records <paramref name="parent"/> and <paramref name="cost"/> for <paramref name="cell"/>.
        /// </summary>
        public void Put(int cell, int parent, float cost)
        {
            ref var node = ref Of(cell);
            (node.Cost, node.Parent, node.Stamp) = (cost, parent, _stamp);
        }

        /// <summary>
        /// What this search was told of whether a cell is shut; null: it has not asked.
        /// </summary>
        public bool? KnownShut(int cell)
        {
            int shut = Of(cell).Shut;
            return shut < _stamp ? null : shut > _stamp;
        }

        /// <summary>
        /// Caches whether <paramref name="cell"/> is shut for the current search.
        /// </summary>
        public bool KeepShut(int cell, bool shut)
        {
            Of(cell).Shut = shut ? _stamp + 1 : _stamp;
            return shut;
        }

        /// <summary>
        /// Best known g-cost of <paramref name="cell"/>.
        /// </summary>
        public float CostOf(int cell) => Of(cell).Cost;

        /// <summary>
        /// Predecessor cell of <paramref name="cell"/>.
        /// </summary>
        public int ParentOf(int cell) => Of(cell).Parent;

        /// <summary>
        /// Node slot for <paramref name="cell"/>, allocating or popping its zone table on first touch.
        /// </summary>
        ref Node Of(int cell)
        {
            int x = cell % Side, z = cell / Side, zone = z / PerZone * Zones + x / PerZone;
            if (zone != _zone)
            {
                if (!_zones.TryGetValue(zone, out var nodes))
                    _zones[zone] = nodes = _spare.TryPop(out var spare) ? spare : new Node[PerZone * PerZone];
                (_zone, _nodes) = (zone, nodes);
                Used?.Invoke(zone);
            }

            return ref _nodes[z % PerZone * PerZone + x % PerZone];
        }
    }
}
