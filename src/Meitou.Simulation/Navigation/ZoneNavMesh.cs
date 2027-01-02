using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A built navigation mesh of one zone: convex polygons (up to six vertices, counter-clockwise seen from above) with their areas and neighbours. Kept
/// in world coordinates. <see cref="Neighbours"/> is parallel to the polygon's edges: edge <c>k</c> runs from vertex <c>k</c> to <c>k + 1</c>
/// (wrapping) and leads to polygon <c>Neighbours[k]</c>, or −1 where the mesh ends.
/// </summary>
public sealed class ZoneNavMesh
{
    /// <summary>
    /// The most vertices a polygon has.
    /// </summary>
    public const int MaxVerticesPerPolygon = 6;

    /// <summary>
    /// The zone's X in the zone grid.
    /// </summary>
    public required int ZoneX { get; init; }
    /// <summary>
    /// The zone's Z in the zone grid.
    /// </summary>
    public required int ZoneZ { get; init; }
    /// <summary>
    /// The vertices, world coordinates.
    /// </summary>
    public required Vector3[] Vertices { get; init; }
    /// <summary>
    /// Per polygon: vertex indices.
    /// </summary>
    public required int[][] Polygons { get; init; }
    /// <summary>
    /// Per polygon: the neighbour behind each edge, −1 for none.
    /// </summary>
    public required int[][] Neighbours { get; init; }
    /// <summary>
    /// Per polygon: its area (<see cref="NavArea"/>).
    /// </summary>
    public required byte[] Areas { get; init; }
    /// <summary>
    /// Per polygon: links across edges that face several polygons (the borders between tiles, where the two sides' vertices do not match), as pairs
    /// edge, polygon; null for most polygons. Such edges have <c>Neighbours</c> −1.
    /// </summary>
    public int[]?[]? Links { get; init; }
    /// <summary>
    /// Per polygon: false when the seed pass removed it.
    /// </summary>
    public required bool[] Kept { get; init; }
    /// <summary>
    /// The smallest world X and Z of the zone's box.
    /// </summary>
    public required Vector2 BoundsMin { get; init; }
    /// <summary>
    /// The largest world X and Z of the zone's box.
    /// </summary>
    public required Vector2 BoundsMax { get; init; }
    /// <summary>
    /// Instance ids of the buildings whose doors are in this mesh (<see cref="NavDoors"/>); null when there are none.
    /// </summary>
    public string[]? DoorIds { get; internal set; }
    /// <summary>
    /// Per polygon: the index into <see cref="DoorIds"/> for door polygons, −1 otherwise; null when there are no doors.
    /// </summary>
    public int[]? DoorOf { get; internal set; }
    /// <summary>
    /// The side points of the gates placed in this zone (<see cref="GateSide"/>, the gate-code pass's gate list); null when there are none.
    /// </summary>
    public GateSide[]? GateSides { get; internal set; }
    /// <summary>
    /// The placement keys of the buildings whose interiors this mesh holds; null when it has none.
    /// </summary>
    public string[]? BuildingIds { get; internal set; }
    /// <summary>
    /// Per polygon: the index into <see cref="BuildingIds"/> of the building whose interior it is, −1 for an exterior polygon; null when there are no
    /// interiors.
    /// </summary>
    public int[]? BuildingOf { get; internal set; }
    /// <summary>
    /// Where the zone's buildings with an interior read their own gate code (<see cref="BuildingCodePoint"/>); null when there are none.
    /// </summary>
    public BuildingCodePoint[]? CodePoints { get; internal set; }

    /// <summary>
    /// The narrow portals whose width was measured between the collision shapes at their ends (<see cref="NavPortalMeasure"/>); null for none.
    /// </summary>
    internal NavPortalWidths? PortalWidths { get; set; }

    /// <summary>
    /// The exterior's narrow portals (polygon and edge) that a kept set spreads through all the same, being part of an opening on a building's floor
    /// (<see cref="SeedPruner"/>); null for none. Of the whole mesh: a copy without its pruned polygons has none.
    /// </summary>
    internal HashSet<(int Polygon, int Edge)>? FloorRows { get; set; }

    /// <summary>
    /// The walkable collision triangles the polygons stand for, for exact heights (<see cref="NavSurfaces"/>); null when none were kept.
    /// </summary>
    public NavSurfaces? Surfaces { get; internal set; }
    /// <summary>
    /// Per polygon: the heights of its own surface on a grid (<see cref="HeightGrid"/>), null for one that lies on its plane; the array is null when
    /// none has any (docs/game/pathfinding.md, "Heights").
    /// </summary>
    public HeightGrid?[]? Heights { get; internal set; }
    /// <summary>
    /// The first polygon of the building interiors appended to the zone's exterior (<see cref="NavInteriors.Combine"/>), <see cref="int.MaxValue"/>
    /// when there are none: the exterior's polygons come first and their neighbours are exterior polygons. The seed flood tests portal widths on
    /// exterior edges only (<see cref="SeedPruner.MinPortalWidth"/>).
    /// </summary>
    public int InteriorStart { get; init; } = int.MaxValue;
    /// <summary>
    /// The zone's heightmap samples (exact terrain heights; the simulation's own grid is exact only near where the game started). Read when the zone
    /// loads, not cached.
    /// </summary>
    public Meitou.Data.World.HeightWindow? Terrain { get; internal set; }

    /// <summary>
    /// Polygon indices at unlinked border edges, by side (−X, −Z, +X, +Z). Each side is filled on first use by a path worker.
    /// </summary>
    readonly int[]?[] _unlinkedBorders = new int[4][];

    /// <summary>
    /// Border geometry in polygon and edge order, independent of which polygons the current seed flood keeps.
    /// </summary>
    readonly (int Polygon, int Edge)[]?[] _borders = new (int, int)[4][];

    /// <summary>
    /// The number of polygons, kept and pruned.
    /// </summary>
    public int PolygonCount => Polygons.Length;

    /// <summary>
    /// The (edge, polygon) pairs of a polygon's <see cref="Links"/>, flattened.
    /// </summary>
    public ReadOnlySpan<int> LinksOf(int polygon) => Links is { } l && l[polygon] is { } a ? a : [];

    /// <summary>
    /// Whether the edge of a polygon is one of its <see cref="Links"/>.
    /// </summary>
    internal bool HasLink(int polygon, int edge) => NavGeometry.HasLink(LinksOf(polygon), edge);

    /// <summary>
    /// One bit per direct neighbour edge whose overlap spans the full edge. Four polygons per word, allocated only on queried meshes.
    /// </summary>
    int[]? _fullEdges;

    /// <summary>
    /// Whether a previous query found the full edge to the direct neighbour. Links to other polygons have their own overlaps.
    /// </summary>
    internal bool IsFullEdge(int polygon, int edge)
    {
        var words = Volatile.Read(ref _fullEdges);
        return words is not null && (Volatile.Read(ref words[polygon / 4]) & EdgeBit(polygon, edge)) != 0;
    }

    /// <summary>
    /// Records a geometric fact shared by path workers. Agent clearance and doors are still evaluated on every search.
    /// </summary>
    internal void RememberFullEdge(int polygon, int edge)
    {
        var words = Volatile.Read(ref _fullEdges);
        if (words is null)
        {
            var created = new int[(PolygonCount + 3) / 4];
            words = Interlocked.CompareExchange(ref _fullEdges, created, null) ?? created;
        }

        Interlocked.Or(ref words[polygon / 4], EdgeBit(polygon, edge));
    }

    /// <summary>
    /// A polygon has at most six edges, so its mask fits in one byte of the word.
    /// </summary>
    static int EdgeBit(int polygon, int edge) => 1 << ((polygon % 4) * 8 + edge);

    /// <summary>
    /// Per vertex, whether it is a wall vertex; made by the first <see cref="IsWallVertex"/>.
    /// </summary>
    bool[]? _wallVertices;

    /// <summary>
    /// Whether a vertex lies on the edge of the walkable surface (an obstacle, a drop, the end of the mesh): the places a footprint has to keep clear
    /// of. Edges along the zone border do not count (the next zone continues there).
    /// </summary>
    public bool IsWallVertex(int vertex)
    {
        var w = _wallVertices;
        if (w is null)
        {
            w = new bool[Vertices.Length];
            for (int p = 0; p < PolygonCount; p++)
            {
                var poly = Polygons[p];
                for (int k = 0; k < poly.Length; k++)
                {
                    if (Neighbours[p][k] >= 0 || HasLink(p, k)) continue;
                    if (OnZoneBorder(p, k)) continue;
                    w[poly[k]] = true;
                    w[poly[(k + 1) % poly.Length]] = true;
                }
            }
            _wallVertices = w;
        }
        return w[vertex];
    }

    /// <summary>
    /// Whether a polygon's edge lies on any of this zone's four border lines (both of its ends on one line of the zone's box), where the next
    /// zone goes on.
    /// </summary>
    internal bool OnZoneBorder(int polygon, int edge) =>
        OnBorderLine(polygon, edge, 1, 0)
        || OnBorderLine(polygon, edge, -1, 0)
        || OnBorderLine(polygon, edge, 0, 1)
        || OnBorderLine(polygon, edge, 0, -1);

    /// <summary>
    /// Whether a polygon's edge lies on this zone's border line facing (<paramref name="dx"/>, <paramref name="dz"/>): both of its ends on it.
    /// </summary>
    internal bool OnBorderLine(int polygon, int edge, int dx, int dz)
    {
        float line = dx > 0 ? BoundsMax.X : dx < 0 ? BoundsMin.X : dz > 0 ? BoundsMax.Y : BoundsMin.Y;
        var poly = Polygons[polygon];
        var a = Vertices[poly[edge]];
        var b = Vertices[poly[(edge + 1) % poly.Length]];
        return dx != 0 ? NavGeometry.OnLine(a.X, b.X, line) : NavGeometry.OnLine(a.Z, b.Z, line);
    }

    /// <summary>
    /// <see cref="Heights"/> from a list with one entry per polygon (null when every entry is).
    /// </summary>
    internal static HeightGrid?[]? HeightsOf(List<HeightGrid?> list) => list.Any(h => h is not null) ? [.. list] : null;

    /// <summary>
    /// This mesh with another kept set over the same polygons (the arrays are shared).
    /// </summary>
    internal ZoneNavMesh WithKept(bool[] kept) => new()
    {
        ZoneX = ZoneX,
        ZoneZ = ZoneZ,
        Vertices = Vertices,
        Polygons = Polygons,
        Neighbours = Neighbours,
        Areas = Areas,
        Links = Links,
        Kept = kept,
        BoundsMin = BoundsMin,
        BoundsMax = BoundsMax,
        DoorIds = DoorIds,
        DoorOf = DoorOf,
        GateSides = GateSides,
        BuildingIds = BuildingIds,
        BuildingOf = BuildingOf,
        CodePoints = CodePoints,
        FloorRows = FloorRows,
        PortalWidths = PortalWidths,
        Surfaces = Surfaces,
        Terrain = Terrain,
        Heights = Heights,
        InteriorStart = InteriorStart,
    };

    /// <summary>
    /// A copy without the pruned polygons (and the vertices only they used), neighbours renumbered; what the game keeps and caches. Arrays for the
    /// maps, no LINQ: it runs whenever a loaded zone's kept set changes, and a growing vertex dictionary and an iterator per polygon were most of its
    /// garbage.
    /// </summary>
    public ZoneNavMesh WithoutPruned()
    {
        var map = new int[PolygonCount];
        int count = 0;
        for (int p = 0; p < PolygonCount; p++) map[p] = Kept[p] ? count++ : -1;
        if (count == PolygonCount) return this;

        var vertexMap = new int[Vertices.Length];
        Array.Fill(vertexMap, -1);
        var vertices = new List<Vector3>();
        var heights = Heights is null ? null : new List<HeightGrid?>(count);
        var polygons = new int[count][];
        var neighbours = new int[count][];
        var areas = new byte[count];
        var doorOf = DoorOf is null ? null : new int[count];
        var buildingOf = BuildingOf is null ? null : new int[count];
        int[]?[]? links = null;
        for (int p = 0; p < PolygonCount; p++)
        {
            if (!Kept[p]) continue;
            int n = map[p];
            heights?.Add(Heights![p]);
            polygons[n] = KeptVertices(Polygons[p], vertexMap, vertices);
            neighbours[n] = Renumbered(Neighbours[p], map);
            areas[n] = Areas[p];
            if (doorOf is not null) doorOf[n] = DoorOf![p];
            if (buildingOf is not null) buildingOf[n] = BuildingOf![p];
            if (Links is not null && KeptLinks(LinksOf(p), map) is { } keptLinks)
            {
                links ??= new int[]?[count];
                links[n] = keptLinks;
            }
        }

        var kept = new bool[count];
        Array.Fill(kept, true);
        return new ZoneNavMesh
        {
            ZoneX = ZoneX,
            ZoneZ = ZoneZ,
            Vertices = [.. vertices],
            Polygons = polygons,
            Neighbours = neighbours,
            Areas = areas,
            Links = links,
            Kept = kept,
            BoundsMin = BoundsMin,
            BoundsMax = BoundsMax,
            DoorIds = DoorIds,
            DoorOf = doorOf,
            GateSides = GateSides,
            BuildingIds = BuildingIds,
            BuildingOf = buildingOf,
            CodePoints = CodePoints,
            PortalWidths = PortalWidths,
            Surfaces = Surfaces,
            Terrain = Terrain,
            Heights = heights is null ? null : HeightsOf(heights),
            InteriorStart = KeptInteriorStart(map),
        };
    }

    /// <summary>
    /// <see cref="InteriorStart"/> in the copy's numbering (<paramref name="map"/>: the copy's index per polygon, −1 if pruned).
    /// </summary>
    int KeptInteriorStart(int[] map)
    {
        if (InteriorStart >= PolygonCount) return InteriorStart;
        int kept = 0;
        for (int p = 0; p < InteriorStart; p++) if (map[p] >= 0) kept++;
        return kept;
    }

    /// <summary>
    /// A polygon's vertices in the copy's numbering, each vertex copied the first time a kept polygon uses it.
    /// </summary>
    int[] KeptVertices(int[] polygon, int[] vertexMap, List<Vector3> vertices)
    {
        var result = new int[polygon.Length];
        for (int k = 0; k < polygon.Length; k++)
        {
            int v = polygon[k];
            if (vertexMap[v] < 0)
            {
                vertexMap[v] = vertices.Count;
                vertices.Add(Vertices[v]);
            }
            result[k] = vertexMap[v];
        }
        return result;
    }

    /// <summary>
    /// <paramref name="neighbours"/> with each neighbour moved to its new number in <paramref name="map"/> (-1 stays -1).
    /// </summary>
    static int[] Renumbered(int[] neighbours, int[] map)
    {
        var result = new int[neighbours.Length];
        for (int k = 0; k < neighbours.Length; k++) result[k] = neighbours[k] >= 0 ? map[neighbours[k]] : -1;
        return result;
    }

    /// <summary>
    /// A polygon's links (pairs of edge and target) to kept polygons, renumbered; null when none is left.
    /// </summary>
    static int[]? KeptLinks(ReadOnlySpan<int> links, int[] map)
    {
        int keptPairs = 0;
        for (int i = 0; i < links.Length; i += 2) if (map[links[i + 1]] >= 0) keptPairs++;
        if (keptPairs == 0) return null;
        var result = new int[keptPairs * 2];
        int at = 0;
        for (int i = 0; i < links.Length; i += 2)
            if (map[links[i + 1]] >= 0)
            {
                result[at++] = links[i];
                result[at++] = map[links[i + 1]];
            }
        return result;
    }

    // ---- point queries ----

    /// <summary>
    /// Makes <see cref="Index"/> on first use (thread-safe).
    /// </summary>
    readonly Lazy<PointIndex> _index;

    /// <summary>
    /// The grid over the polygons' XZ boxes (64 units a cell, ascending polygon order in a cell); built on first use, independent of
    /// <see cref="Kept"/>.
    /// </summary>
    internal PointIndex Index => _index.Value;

    /// <summary>
    /// A mesh whose point index is built on first use.
    /// </summary>
    public ZoneNavMesh() => _index = new Lazy<PointIndex>(() => new PointIndex(this), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// A grid over the polygons' X/Z boxes: for each cell the polygons whose box meets it, in ascending order.
    /// </summary>
    internal sealed class PointIndex
    {
        /// <summary>
        /// A grid cell's edge (units).
        /// </summary>
        public const float Cell = 64;
        /// <summary>
        /// The grid's columns (along X) and rows (along Z), from the mesh's box.
        /// </summary>
        public readonly int Columns, Rows;
        /// <summary>
        /// CSR cell start offsets (<c>Columns * Rows + 1</c>) into <see cref="CellPolys"/>.
        /// </summary>
        public readonly int[] CellOffsets;
        /// <summary>
        /// Flat polygon indices grouped by cell, row-major (z x <see cref="Columns"/> + x), ascending within each cell.
        /// </summary>
        public readonly int[] CellPolys;
        /// <summary>
        /// Each polygon's box on X/Z: smallest and largest corner.
        /// </summary>
        public readonly Vector2[] Min, Max;

        /// <summary>
        /// Bounds of all polygon boxes, including any geometry that projects past the zone border.
        /// </summary>
        readonly Vector2 _min = new(float.MaxValue), _max = new(float.MinValue);

        /// <summary>
        /// Indexes the polygons of <paramref name="m"/>: their boxes, then each cell's polygons in two passes (count, then fill) into a flat CSR buffer.
        /// </summary>
        public PointIndex(ZoneNavMesh m)
        {
            Columns = (int)MathF.Ceiling((m.BoundsMax.X - m.BoundsMin.X) / Cell) + 1;
            Rows = (int)MathF.Ceiling((m.BoundsMax.Y - m.BoundsMin.Y) / Cell) + 1;
            Min = new Vector2[m.PolygonCount];
            Max = new Vector2[m.PolygonCount];
            for (int p = 0; p < m.PolygonCount; p++)
            {
                var lo = new Vector2(float.MaxValue);
                var hi = new Vector2(float.MinValue);
                foreach (int i in m.Polygons[p])
                {
                    var v = m.Vertices[i];
                    lo = Vector2.Min(lo, new(v.X, v.Z));
                    hi = Vector2.Max(hi, new(v.X, v.Z));
                }
                Min[p] = lo;
                Max[p] = hi;
                _min = Vector2.Min(_min, lo);
                _max = Vector2.Max(_max, hi);
            }

            // Two passes over the boxes: count the polygons per cell, then fill one flat CSR buffer (ascending polygon order in every cell).
            int cellCount = Columns * Rows;
            CellOffsets = new int[cellCount + 1];
            for (int p = 0; p < m.PolygonCount; p++)
            {
                var (x0, x1, z0, z1) = CellRange(m, p);
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++) CellOffsets[z * Columns + x + 1]++;
            }

            int total = 0;
            for (int c = 0; c < cellCount; c++)
            {
                total += CellOffsets[c + 1];
                CellOffsets[c + 1] = total;
            }

            CellPolys = total == 0 ? [] : new int[total];
            var write = new int[cellCount];
            Array.Copy(CellOffsets, write, cellCount);
            for (int p = 0; p < m.PolygonCount; p++)
            {
                var (x0, x1, z0, z1) = CellRange(m, p);
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int c = z * Columns + x;
                        CellPolys[write[c]++] = p;
                    }
            }
        }

        /// <summary>
        /// Rejects a distant neighbour before clamping a search into its edge cells. Uses the same inclusive limits as the polygon test.
        /// </summary>
        public bool Outside(float x, float z, float reach) =>
            x < _min.X - reach || x > _max.X + reach || z < _min.Y - reach || z > _max.Y + reach;

        /// <summary>
        /// The polygons of cell <paramref name="cell"/>.
        /// </summary>
        public ReadOnlySpan<int> CellAt(int cell) => CellPolys.AsSpan(CellOffsets[cell], CellOffsets[cell + 1] - CellOffsets[cell]);

        /// <summary>
        /// The cells polygon <paramref name="p"/>'s box covers.
        /// </summary>
        (int X0, int X1, int Z0, int Z1) CellRange(ZoneNavMesh m, int p) =>
            (Col(Min[p].X - m.BoundsMin.X), Col(Max[p].X - m.BoundsMin.X), Row(Min[p].Y - m.BoundsMin.Y), Row(Max[p].Y - m.BoundsMin.Y));

        /// <summary>
        /// The column of an X offset from the mesh's box, clamped into the grid.
        /// </summary>
        public int Col(float v) => Math.Clamp((int)(v / Cell), 0, Columns - 1);
        /// <summary>
        /// The row of a Z offset from the mesh's box, clamped into the grid.
        /// </summary>
        public int Row(float v) => Math.Clamp((int)(v / Cell), 0, Rows - 1);
    }

    /// <summary>
    /// Appends the kept polygons that contain (x, z) seen from above.
    /// </summary>
    public void PolygonsAt(float x, float z, List<int> result)
    {
        if (!TryCell(x, z, out var ix, out var cell)) return;
        foreach (int p in cell)
            if (Covers(ix, p, x, z)) result.Add(p);
    }

    /// <summary>
    /// The height of the highest kept surface at (x, z); false when no kept polygon contains the point. <see cref="PolygonsAt"/> and
    /// <see cref="HeightAt"/> without the list.
    /// </summary>
    public bool TryHighestAt(float x, float z, out float height)
    {
        height = float.MinValue;
        if (!TryCell(x, z, out var ix, out var cell)) return false;
        bool any = false;
        foreach (int p in cell)
            if (Covers(ix, p, x, z))
            {
                height = Math.Max(height, HeightAt(p, x, z));
                any = true;
            }
        return any;
    }

    /// <summary>
    /// Appends the heights at (x, z) of every kept polygon containing the point (stacked floors give several).
    /// </summary>
    public void HeightsAt(float x, float z, List<float> heights)
    {
        if (!TryCell(x, z, out var ix, out var cell)) return;
        foreach (int p in cell)
            if (Covers(ix, p, x, z)) heights.Add(HeightAt(p, x, z));
    }

    /// <summary>
    /// The point index and the cell of (<paramref name="x"/>, <paramref name="z"/>); false (an empty cell) for a point more than 1 unit outside the
    /// mesh's box.
    /// </summary>
    bool TryCell(float x, float z, out PointIndex ix, out ReadOnlySpan<int> cell)
    {
        ix = _index.Value;
        cell = [];
        if (x < BoundsMin.X - 1 || x > BoundsMax.X + 1 || z < BoundsMin.Y - 1 || z > BoundsMax.Y + 1) return false;
        cell = ix.CellAt(ix.Row(z - BoundsMin.Y) * ix.Columns + ix.Col(x - BoundsMin.X));
        return true;
    }

    /// <summary>
    /// Whether kept polygon <paramref name="p"/> contains (<paramref name="x"/>, <paramref name="z"/>): its box first (1e-3 slack), then the
    /// exact test.
    /// </summary>
    bool Covers(PointIndex ix, int p, float x, float z) =>
        Kept[p] && x >= ix.Min[p].X - 1e-3f && x <= ix.Max[p].X + 1e-3f && z >= ix.Min[p].Y - 1e-3f && z <= ix.Max[p].Y + 1e-3f && Contains(p, x, z);

    /// <summary>
    /// The kept polygon nearest to (x, y, z) in XZ distance (ties and containing polygons by height), within <paramref name="maxDistance"/>, not one
    /// <paramref name="skip"/> rules out nor one whose height there is more than <paramref name="heightSlack"/> from <paramref name="y"/>; −1 when
    /// none.
    /// </summary>
    public int Nearest(float x, float y, float z, float maxDistance, out float distance, Func<int, bool>? skip = null,
        float heightSlack = float.PositiveInfinity) =>
        Nearest(x, y, z, maxDistance, out distance, skip, heightSlack, 0, null);

    /// <summary>
    /// Applies a local or world polygon filter directly so a world search needs no delegate per neighbouring zone. With
    /// <paramref name="in3D"/> the polygon nearest in 3D wins, one beside the point at its edge's own height (<see cref="Distance3D"/>).
    /// </summary>
    internal int Nearest(float x, float y, float z, float maxDistance, out float distance, Func<int, bool>? skip,
        float heightSlack, int zone, Func<NavRef, bool>? skipWorld, bool skipDoors = false, bool in3D = false)
    {
        var ix = _index.Value;
        distance = float.MaxValue;

        // A supplied filter can observe each visit. The built-in door test is pure, so first-cell scoring and early exits still apply.
        bool unfiltered = skip is null && skipWorld is null;
        if (unfiltered && ix.Outside(x, z, maxDistance)) return -1;

        int best = -1;
        float bestScore = float.MaxValue;
        int x0 = ix.Col(x - maxDistance - BoundsMin.X), x1 = ix.Col(x + maxDistance - BoundsMin.X);
        int z0 = ix.Row(z - maxDistance - BoundsMin.Y), z1 = ix.Row(z + maxDistance - BoundsMin.Y);
        for (int cz = z0; cz <= z1; cz++)
            for (int cx = x0; cx <= x1; cx++)
                foreach (int p in ix.CellAt(cz * ix.Columns + cx))
                {
                    if (!Kept[p] || skip?.Invoke(p) == true || skipWorld?.Invoke(new NavRef(zone, p)) == true) continue;

                    if (skipDoors && GateFaces.IsDoor(this, p)) continue;

                    // A polygon's box fills a rectangle of cells. Score it only at the first cell shared with the search rectangle.
                    if (unfiltered && (cx > x0 && ix.Col(ix.Min[p].X - BoundsMin.X) < cx || cz > z0 && ix.Row(ix.Min[p].Y - BoundsMin.Y) < cz))
                        continue;

                    if (x < ix.Min[p].X - maxDistance || x > ix.Max[p].X + maxDistance || z < ix.Min[p].Y - maxDistance
                            || z > ix.Max[p].Y + maxDistance)
                        continue;

                    float d = DistanceXz(p, x, z);
                    if (d > maxDistance) continue;

                    // Height can only increase the score. A tie keeps the first polygon.
                    float horizontal = in3D ? d : d * 4;
                    if (horizontal >= bestScore) continue;

                    float py = in3D
                        ? HeightBeside(p, x, z, d)
                        : HeightAt(p, Math.Clamp(x, ix.Min[p].X, ix.Max[p].X), Math.Clamp(z, ix.Min[p].Y, ix.Max[p].Y));
                    if (Math.Abs(py - y) > heightSlack) continue;

                    // XZ distance first, then how far the surface is from the wanted height.
                    float score = in3D ? Distance3D(d, py - y) : horizontal + Math.Abs(py - y);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = p;
                        distance = d;
                        if (unfiltered && score == 0) return best;
                    }
                }
        return best;
    }

    /// <summary>
    /// The signature before <c>heightSlack</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public int Nearest(float x, float y, float z, float maxDistance, out float distance, Func<int, bool>? skip) =>
        Nearest(x, y, z, maxDistance, out distance, skip, float.PositiveInfinity);

    /// <summary>
    /// The number of polygons the seed pass kept.
    /// </summary>
    public int KeptCount
    {
        get
        {
            int n = 0;
            foreach (var k in Kept) if (k) n++;
            return n;
        }
    }

    /// <summary>
    /// The vertex average of a polygon.
    /// </summary>
    public Vector3 Centre(int polygon)
    {
        var sum = Vector3.Zero;
        var p = Polygons[polygon];
        foreach (var i in p) sum += Vertices[i];
        return sum / p.Length;
    }

    /// <summary>
    /// Height of the polygon's surface at (x, z), assuming the point lies inside: its height samples there (<see cref="Heights"/>), else its fan over
    /// the corners.
    /// </summary>
    public float HeightAt(int polygon, float x, float z)
    {
        if (Heights?[polygon] is { } grid && TryGridHeight(grid, x, z, out float own)) return own;

        var p = Polygons[polygon];
        // The polygon is convex and nearly planar: interpolate over the fan triangle containing the point.
        var a = Vertices[p[0]];
        for (int k = 1; k + 1 < p.Length; k++)
        {
            var b = Vertices[p[k]];
            var c = Vertices[p[k + 1]];
            if (NavGeometry.Barycentric(x, z, a, b, c, out float u, out float v, out float w) && u >= -1e-4f && v >= -1e-4f && w >= -1e-4f)
                return u * a.Y + v * b.Y + w * c.Y;
        }
        // Outside every fan triangle (a point just beyond an edge): the nearest vertex height.
        float best = float.MaxValue, y = a.Y;
        foreach (var i in p)
        {
            float d = (Vertices[i].X - x) * (Vertices[i].X - x) + (Vertices[i].Z - z) * (Vertices[i].Z - z);
            if (d < best)
            {
                best = d;
                y = Vertices[i].Y;
            }
        }
        return y;
    }

    /// <summary>
    /// The polygon's height for a point (x, z) <paramref name="distance"/> away from it (<see cref="DistanceXz"/>): beside it the nearest edge's own,
    /// as its samples past the edge hold the surface next to it (a roof's edge over a stair read 24 too low, #4851).
    /// </summary>
    internal float HeightBeside(int polygon, float x, float z, float distance) =>
        distance > 0 ? NavWorld.OutlinePoint(this, polygon, new Vector3(x, 0, z)).Y : HeightAt(polygon, x, z);

    /// <summary>
    /// How far a polygon is from a point <paramref name="horizontal"/> beside it on the XZ plane and <paramref name="vertical"/> above or below it.
    /// </summary>
    internal static float Distance3D(float horizontal, float vertical) => MathF.Sqrt(horizontal * horizontal + vertical * vertical);

    /// <summary>
    /// A polygon's height at (x, z) from its <see cref="Heights"/> entry: the heightmap for <see cref="HeightGrid.OnTerrain"/>, the terrain
    /// triangles for <see cref="HeightGrid.OnTerrainTriangles"/> (both off <see cref="Terrain"/>, false without it), else its samples.
    /// </summary>
    bool TryGridHeight(HeightGrid grid, float x, float z, out float height)
    {
        height = 0;
        if (grid == HeightGrid.OnTerrainTriangles)
            return Terrain is { } triangles && NavTerrainTriangles.TryHeightAt(triangles, x, z, out height);

        if (grid != HeightGrid.OnTerrain) return grid.TryHeightAt(x, z, out height);

        if (Terrain is not { } terrain || !terrain.TryHeightAt(x, z, out float ground)) return false;

        height = MathF.Max(ground, Data.World.WorldWater.Height);
        return true;
    }

    /// <summary>
    /// Whether (x, z) lies inside the polygon seen from above.
    /// </summary>
    public bool Contains(int polygon, float x, float z)
    {
        var p = Polygons[polygon];
        for (int k = 0; k < p.Length; k++)
        {
            var a = Vertices[p[k]];
            var b = Vertices[p[(k + 1) % p.Length]];
            if ((b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X) < -1e-4f) return false;
        }
        return true;
    }

    /// <summary>
    /// Distance on the XZ plane from the point to the polygon (0 inside).
    /// </summary>
    internal float DistanceXz(int polygon, float x, float z)
    {
        if (Contains(polygon, x, z)) return 0;
        var poly = Polygons[polygon];
        float best = float.MaxValue;
        for (int k = 0; k < poly.Length; k++)
        {
            var a = Vertices[poly[k]];
            var b = Vertices[poly[(k + 1) % poly.Length]];
            best = Math.Min(best, NavGeometry.SegmentDistanceXz(x, z, a.X, a.Z, b.X, b.Z));
        }
        return best;
    }

    /// <summary>
    /// The polygons a polygon leads to inside this mesh: behind its edges, then across its <see cref="Links"/>.
    /// </summary>
    public IEnumerable<int> NeighboursOf(int polygon)
    {
        var edges = EdgesOf(polygon);
        while (edges.Next(out _, out int to)) yield return to;
    }

    /// <summary>
    /// Walks the ordinary neighbours and then the extra links, keeping the edge number without an iterator allocation.
    /// </summary>
    internal LocalEdges EdgesOf(int polygon) => new(Neighbours[polygon], Links?[polygon] ?? []);

    /// <summary>
    /// One walk over this mesh's edges, excluding links across zone borders.
    /// </summary>
    internal struct LocalEdges(int[] neighbours, int[] links)
    {
        /// <summary>
        /// Next ordinary edge to inspect.
        /// </summary>
        int _edge;

        /// <summary>
        /// Next pair of edge index and polygon in the extra links.
        /// </summary>
        int _link;

        /// <summary>
        /// Upper bound on exits including extra links, each stored as an edge and polygon pair.
        /// </summary>
        internal readonly int MaxCount => neighbours.Length + links.Length / 2;

        /// <summary>
        /// Gives the next edge with a polygon on its far side.
        /// </summary>
        internal bool Next(out int edge, out int to)
        {
            while (_edge < neighbours.Length)
            {
                edge = _edge++;
                to = neighbours[edge];
                if (to >= 0) return true;
            }

            if (_link + 1 < links.Length)
            {
                edge = links[_link++];
                to = links[_link++];
                return true;
            }

            edge = to = -1;
            return false;
        }
    }

    /// <summary>
    /// Polygon indices on the side facing the adjacent zone at (<paramref name="dx"/>, <paramref name="dz"/>), one per unlinked border edge.
    /// Only the geometry belongs to this mesh. The frontier checks the kept set and the loaded neighbours on each query.
    /// </summary>
    internal ReadOnlySpan<int> UnlinkedBorderPolygons(int dx, int dz)
    {
        ref var entry = ref _unlinkedBorders[SideIndex(dx, dz)];
        if (Volatile.Read(ref entry) is { } cached) return cached;

        var polygons = new List<int>();
        foreach (var (polygon, edge) in BorderEdges(dx, dz))
        {
            if (!HasLink(polygon, edge)) polygons.Add(polygon);
        }

        return Interlocked.CompareExchange(ref entry, polygons.ToArray(), null) ?? entry;
    }

    /// <summary>
    /// All edges on the given border with no ordinary neighbour. The kept set and extra links are checked separately by the caller.
    /// </summary>
    internal ReadOnlySpan<(int Polygon, int Edge)> BorderEdges(int dx, int dz)
    {
        ref var entry = ref _borders[SideIndex(dx, dz)];
        if (Volatile.Read(ref entry) is { } cached) return cached;

        var edges = new List<(int, int)>();
        for (int p = 0; p < PolygonCount; p++)
        {
            for (int k = 0; k < Polygons[p].Length; k++)
            {
                if (Neighbours[p][k] < 0 && OnBorderLine(p, k, dx, dz)) edges.Add((p, k));
            }
        }

        return Interlocked.CompareExchange(ref entry, edges.ToArray(), null) ?? entry;
    }

    /// <summary>
    /// Index of the side facing a cardinal neighbour, in the order -X, -Z, +X, +Z.
    /// </summary>
    static int SideIndex(int dx, int dz) => dx != 0 ? dx + 1 : dz + 2;
}

/// <summary>
/// The heights of one polygon's surface every <see cref="Step"/> units from (<see cref="X0"/>, <see cref="Z0"/>), row-major, NaN where the
/// heightfield had none of the polygon's own surface (docs/game/pathfinding.md, "Heights"). A tile's build keeps them as floats; the grids a built
/// mesh keeps are packed (<see cref="Pack"/>) into one buffer of 16-bit codes (a zone's exterior and each interior one, a zone read from the cache
/// one), each grid's codes spread evenly between its own lowest and highest height.
/// </summary>
public sealed class HeightGrid
{
    /// <summary>
    /// For a polygon lying on the terrain: its height is the zone's heightmap (<see cref="ZoneNavMesh.Terrain"/>, the water's height over the sea),
    /// no samples kept.
    /// </summary>
    public static readonly HeightGrid OnTerrain = new(0, 0, 1, 0, 0, []);

    /// <summary>
    /// For a polygon lying on the terrain triangles the navmesh is built from (<see cref="NavTerrainTriangles"/>, every second heightmap sample, over
    /// the sea the water's height): its height is theirs, read off <see cref="ZoneNavMesh.Terrain"/>, no samples kept.
    /// </summary>
    public static readonly HeightGrid OnTerrainTriangles = new(0, 0, 1, 0, 0, []);

    /// <summary>
    /// The code of a sample without a height.
    /// </summary>
    const ushort NoHeight = ushort.MaxValue;

    /// <summary>
    /// The highest code of a height: the grid's highest height.
    /// </summary>
    const int TopCode = ushort.MaxValue - 1;

    /// <summary>
    /// The heights as floats (a grid of a tile's build); null for a packed grid.
    /// </summary>
    readonly float[]? _values;

    /// <summary>
    /// The buffer a packed grid's codes are in (shared by the grids of a zone); null for a float grid.
    /// </summary>
    readonly ushort[]? _codes;

    /// <summary>
    /// First sample in a tile's float and ownership arrays or a zone's packed codes.
    /// </summary>
    readonly int _offset;

    /// <summary>
    /// A packed grid's lowest height, code 0.
    /// </summary>
    readonly float _low;

    /// <summary>
    /// A packed grid's height per code step: its height range over <see cref="TopCode"/>.
    /// </summary>
    readonly float _scale;

    /// <summary>
    /// A grid of <paramref name="columns"/> x <paramref name="rows"/> float heights.
    /// </summary>
    public HeightGrid(float x0, float z0, float step, int columns, int rows, float[] values)
    {
        (X0, Z0, Step, Columns, Rows) = (x0, z0, step, columns, rows);
        _values = values;
    }

    /// <summary>
    /// A polygon's slice of the tile's height and ownership buffers, valid through stitching and packing.
    /// </summary>
    internal HeightGrid(float x0, float z0, float step, int columns, int rows, float[] values, bool[] own, int offset)
        : this(x0, z0, step, columns, rows, values)
    {
        Own = own;
        _offset = offset;
    }

    /// <summary>
    /// Returns both temporary arrays shared by this tile's grids. Called once per tile after packing, unless kept for incremental rebuilds.
    /// </summary>
    internal void ReturnTileBuffers()
    {
        NavTilePool.Floats.Return(_values!);
        NavTilePool.Bools.Return(Own!);
    }

    /// <summary>
    /// Whether sample <paramref name="k"/> came from the polygon's own region.
    /// </summary>
    internal bool Owns(int k) => Own![_offset + k];

    /// <summary>
    /// A packed grid whose codes start at <paramref name="offset"/> in <paramref name="codes"/>.
    /// </summary>
    HeightGrid(float x0, float z0, float step, int columns, int rows, ushort[] codes, int offset, float low, float scale)
    {
        (X0, Z0, Step, Columns, Rows) = (x0, z0, step, columns, rows);
        (_codes, _offset, _low, _scale) = (codes, offset, low, scale);
    }

    /// <summary>
    /// The world X of the first sample.
    /// </summary>
    public float X0 { get; }
    /// <summary>
    /// The world Z of the first sample.
    /// </summary>
    public float Z0 { get; }
    /// <summary>
    /// Units between samples.
    /// </summary>
    public float Step { get; }
    /// <summary>
    /// Samples per row (along X).
    /// </summary>
    public int Columns { get; }
    /// <summary>
    /// Rows of samples (along Z).
    /// </summary>
    public int Rows { get; }
    /// <summary>
    /// The heights, row-major; NaN where the polygon's own surface had none. A packed grid decodes a new array on every call.
    /// </summary>
    public float[] Values => _values is { } values && values.Length == Columns * Rows ? values : Decoded();
    /// <summary>
    /// While the zone is built: per sample, whether it is a span of the polygon's own region (not the span nearest its plane); null once built or
    /// loaded.
    /// </summary>
    internal bool[]? Own { get; set; }

    /// <summary>
    /// Whether this grid is one of the markers (<see cref="OnTerrain"/>, <see cref="OnTerrainTriangles"/>), which keep no samples.
    /// </summary>
    internal bool IsMarker => ReferenceEquals(this, OnTerrain) || ReferenceEquals(this, OnTerrainTriangles);

    /// <summary>
    /// The height at (x, z) between the four samples round it, those that have none left out; false when none of the four has one.
    /// </summary>
    public bool TryHeightAt(float x, float z, out float height)
    {
        float u = Math.Clamp((x - X0) / Step, 0, Columns - 1), v = Math.Clamp((z - Z0) / Step, 0, Rows - 1);
        int i = Math.Min((int)u, Math.Max(0, Columns - 2)), j = Math.Min((int)v, Math.Max(0, Rows - 2));
        float fu = Math.Clamp(u - i, 0, 1), fv = Math.Clamp(v - j, 0, 1);
        int i1 = Math.Min(i + 1, Columns - 1), j1 = Math.Min(j + 1, Rows - 1);
        float sum = 0, weight = 0, plain = 0;
        int found = 0;
        Add(Sample(j * Columns + i), (1 - fu) * (1 - fv));
        Add(Sample(j * Columns + i1), fu * (1 - fv));
        Add(Sample(j1 * Columns + i), (1 - fu) * fv);
        Add(Sample(j1 * Columns + i1), fu * fv);
        height = weight > 1e-4f ? sum / weight : found > 0 ? plain / found : 0;
        return found > 0;

        void Add(float h, float w)
        {
            if (float.IsNaN(h)) return;
            sum += h * w;
            weight += w;
            plain += h;
            found++;
        }
    }

    /// <summary>
    /// The height of sample <paramref name="k"/> (row-major), NaN where it has none.
    /// </summary>
    internal float Sample(int k) => _values is { } values ? values[_offset + k] : Decode(_codes![_offset + k]);

    /// <summary>
    /// A packed grid's height of a code.
    /// </summary>
    float Decode(ushort code) => code == NoHeight ? float.NaN : _low + code * _scale;

    /// <summary>
    /// A packed grid's heights as a new float array.
    /// </summary>
    float[] Decoded()
    {
        var values = new float[Columns * Rows];
        for (int k = 0; k < values.Length; k++) values[k] = Sample(k);

        return values;
    }

    /// <summary>
    /// Replaces every float grid of <paramref name="grids"/> (one per polygon of a mesh) with a packed one, all of them sharing one buffer of codes:
    /// one array a mesh rather than one a polygon. A height comes back within its grid's height range / (2 x <see cref="TopCode"/>) of the float
    /// (docs/game/pathfinding.md, "Polygon heights").
    /// </summary>
    internal static void Pack(HeightGrid?[] grids)
    {
        var codes = new ushort[SampleCount(grids)];
        int offset = 0;
        for (int p = 0; p < grids.Length; p++)
        {
            if (grids[p] is not { _values: { } values } grid || grid.IsMarker) continue;

            int length = grid.Columns * grid.Rows;
            var span = codes.AsSpan(offset, length);
            Encode(values.AsSpan(grid._offset, length), span, out float low, out float scale);
            grids[p] = new HeightGrid(grid.X0, grid.Z0, grid.Step, grid.Columns, grid.Rows, codes, offset, low, scale);
            offset += length;
        }
    }

    /// <summary>
    /// A packed grid over <paramref name="codes"/> (a zone's buffer) from <paramref name="offset"/>, as <see cref="NavMeshCache"/> reads it.
    /// </summary>
    internal static HeightGrid Packed(float x0, float z0, float step, int columns, int rows, ushort[] codes, int offset, float low, float scale) =>
        new(x0, z0, step, columns, rows, codes, offset, low, scale);

    /// <summary>
    /// The samples the grids of <paramref name="grids"/> that keep samples (not the markers) hold together.
    /// </summary>
    internal static int SampleCount(HeightGrid?[] grids)
    {
        int count = 0;
        foreach (var grid in grids)
        {
            if (grid is not null && !grid.IsMarker) count += grid.Columns * grid.Rows;
        }

        return count;
    }

    /// <summary>
    /// This grid's codes with their lowest height and height per code step, as <see cref="NavMeshCache"/> writes them; a float grid is encoded
    /// into a new array.
    /// </summary>
    internal ReadOnlySpan<ushort> Codes(out float low, out float scale)
    {
        if (_codes is { } codes)
        {
            (low, scale) = (_low, _scale);
            return codes.AsSpan(_offset, Columns * Rows);
        }

        var encoded = new ushort[Columns * Rows];
        Encode(_values.AsSpan(_offset, encoded.Length), encoded, out low, out scale);
        return encoded;
    }

    /// <summary>
    /// The codes of <paramref name="values"/>: <see cref="NoHeight"/> for NaN, else spread evenly from 0 at the lowest height to
    /// <see cref="TopCode"/> at the highest, rounded to the nearest.
    /// </summary>
    static void Encode(ReadOnlySpan<float> values, Span<ushort> codes, out float low, out float scale)
    {
        float high = float.MinValue;
        low = float.MaxValue;
        foreach (float v in values)
        {
            if (float.IsNaN(v)) continue;

            low = MathF.Min(low, v);
            high = MathF.Max(high, v);
        }

        if (high < low) low = high = 0;
        scale = (high - low) / TopCode;

        for (int k = 0; k < values.Length; k++)
        {
            if (float.IsNaN(values[k])) codes[k] = NoHeight;
            else codes[k] = scale > 0 ? (ushort)Math.Clamp((int)MathF.Round((values[k] - low) / scale), 0, TopCode) : (ushort)0;
        }
    }
}
