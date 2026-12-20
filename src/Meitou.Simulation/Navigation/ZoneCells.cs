using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// One zone's gathered collision triangles of one kind (<see cref="RagdollGeometry"/>), filed under every 32-unit cell their plan bounds cover, each
/// cell's in gathering order, as nine coordinate columns (<see cref="TriangleColumns"/>) in one array of their exact size. Never changed once filed,
/// so read lock-free; a gather again or an eviction drops the whole object.
/// </summary>
internal sealed class ZoneCells
{
    /// <summary>
    /// The coordinate columns a triangle has: the X, Y and Z of its three corners.
    /// </summary>
    const int Columns = 9;
    /// <summary>
    /// Most cells the occupancy bits (<see cref="_occupied"/>) cover, 512 KB of them; filed cells spread wider are looked up in the dictionary alone
    /// (engine choice).
    /// </summary>
    const long MaxOccupancyCells = 1L << 22;

    /// <summary>
    /// A cell's run in the columns: its first entry and its triangles.
    /// </summary>
    struct CellRange
    {
        /// <summary>
        /// The run's first entry in every column.
        /// </summary>
        public int Start;
        /// <summary>
        /// The run's triangles (while filing: those filed so far).
        /// </summary>
        public int Count;
    }

    /// <summary>
    /// Each cell's run, by cell column and row.
    /// </summary>
    readonly Dictionary<(int, int), CellRange> _cells;
    /// <summary>
    /// The nine columns one after another, each <see cref="_stride"/> long.
    /// </summary>
    readonly float[] _coords;
    /// <summary>
    /// The entries a column has: every triangle once for each cell it is filed under.
    /// </summary>
    readonly int _stride;
    /// <summary>
    /// The lowest cell column with triangles (<see cref="int.MaxValue"/> for none).
    /// </summary>
    readonly int _minX;
    /// <summary>
    /// The highest cell column with triangles (<see cref="int.MinValue"/> for none).
    /// </summary>
    readonly int _maxX;
    /// <summary>
    /// The lowest cell row with triangles (<see cref="int.MaxValue"/> for none).
    /// </summary>
    readonly int _minZ;
    /// <summary>
    /// The highest cell row with triangles (<see cref="int.MinValue"/> for none).
    /// </summary>
    readonly int _maxZ;
    /// <summary>
    /// The rows the occupancy bits have a column (set with <see cref="_occupied"/>).
    /// </summary>
    readonly int _depth;
    /// <summary>
    /// One bit a cell within the bounds, by column then row, set for a cell with triangles: an empty cell is told without the dictionary. Null when
    /// the bounds cover more than <see cref="MaxOccupancyCells"/>.
    /// </summary>
    readonly ulong[]? _occupied;

    /// <summary>
    /// Takes the filed cells and their columns, and marks the cells with triangles.
    /// </summary>
    ZoneCells(Dictionary<(int, int), CellRange> cells, float[] coords, int stride)
    {
        _cells = cells;
        _coords = coords;
        _stride = stride;
        (_minX, _maxX, _minZ, _maxZ) = Bounds(cells);
        _occupied = Occupancy(cells, _minX, _maxX, _minZ, _maxZ, out _depth);
    }

    /// <summary>
    /// Files the triangles (three points each, world space) under every cell their plan bounds cover, in their order.
    /// </summary>
    public static ZoneCells File(List<Vector3> triangles)
    {
        var cells = new Dictionary<(int, int), CellRange>();
        int stride = Pass(triangles, cells, null, 0);
        Place(cells);

        var coords = new float[stride * Columns];
        Pass(triangles, cells, coords, stride);
        return new ZoneCells(cells, coords, stride);
    }

    /// <summary>
    /// The 32-unit cell (<see cref="RagdollSystem.TileSize"/>) of a world X or Z.
    /// </summary>
    public static int Cell(float v) => (int)MathF.Floor(v / RagdollSystem.TileSize);

    /// <summary>
    /// Hands the visitor the triangles of the cells in the box (cell columns <paramref name="cx0"/> to <paramref name="cx1"/>, rows
    /// <paramref name="cz0"/> to <paramref name="cz1"/>), a cell at a time, column by column and each column's rows in order; the cells outside the
    /// filed bounds, which have none, are skipped unasked. Each cell's columns are made in place for the call, never copied through a result.
    /// </summary>
    public void Visit<TVisitor>(int cx0, int cx1, int cz0, int cz1, ref TVisitor visitor) where TVisitor : struct, ITriangleColumnsVisitor
    {
        int x1 = Math.Min(cx1, _maxX);
        int z0 = Math.Max(cz0, _minZ);
        int z1 = Math.Min(cz1, _maxZ);
        for (int x = Math.Max(cx0, _minX); x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                if (!TryGetRange(x, z, out var range)) continue;

                var run = new TriangleColumns(_coords, _stride, range.Start, range.Count);
                visitor.Visit(in run);
            }
        }
    }

    /// <summary>
    /// The run of a cell within the bounds; false for a cell with none, told by its occupancy bit where there are bits.
    /// </summary>
    bool TryGetRange(int x, int z, out CellRange range)
    {
        if (_occupied is not null && !Occupied(_occupied, Bit(x, z, _minX, _minZ, _depth)))
        {
            range = default;
            return false;
        }

        return _cells.TryGetValue((x, z), out range);
    }

    /// <summary>
    /// The lowest and highest cell column and row with triangles; the empty bounds (minimums above maximums) for none.
    /// </summary>
    static (int MinX, int MaxX, int MinZ, int MaxZ) Bounds(Dictionary<(int, int), CellRange> cells)
    {
        int minX = int.MaxValue;
        int maxX = int.MinValue;
        int minZ = int.MaxValue;
        int maxZ = int.MinValue;
        foreach (var (x, z) in cells.Keys)
        {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }

        return (minX, maxX, minZ, maxZ);
    }

    /// <summary>
    /// The occupancy bits of the cells within the bounds (<see cref="_occupied"/>) and their rows a column; null (and no rows) for no cells or
    /// bounds wider than <see cref="MaxOccupancyCells"/>.
    /// </summary>
    static ulong[]? Occupancy(Dictionary<(int, int), CellRange> cells, int minX, int maxX, int minZ, int maxZ, out int depth)
    {
        depth = 0;
        if (cells.Count == 0) return null;

        long rows = (long)maxZ - minZ + 1;
        long columns = (long)maxX - minX + 1;
        if (columns > MaxOccupancyCells / rows) return null;

        long size = columns * rows;

        depth = (int)rows;
        var bits = new ulong[(size + 63) >> 6];
        foreach (var (x, z) in cells.Keys)
        {
            long bit = Bit(x, z, minX, minZ, depth);
            bits[bit >> 6] |= 1UL << (int)bit;
        }

        return bits;
    }

    /// <summary>
    /// The occupancy bit of a cell within the bounds: by column from <paramref name="minX"/>, then by row from <paramref name="minZ"/>.
    /// </summary>
    static long Bit(int x, int z, int minX, int minZ, int depth) => ((long)x - minX) * depth + ((long)z - minZ);

    /// <summary>
    /// Whether occupancy bit <paramref name="bit"/> is set.
    /// </summary>
    static bool Occupied(ulong[] bits, long bit) => (bits[bit >> 6] & (1UL << (int)bit)) != 0;

    /// <summary>
    /// One pass over the triangles and the cells each covers: without <paramref name="coords"/> it counts each cell's triangles (adding the cells),
    /// with them it writes each triangle at its cell's next entry. Returns the entries (a triangle once a cell).
    /// </summary>
    static int Pass(List<Vector3> triangles, Dictionary<(int, int), CellRange> cells, float[]? coords, int stride)
    {
        int entries = 0;
        for (int t = 0; t + 2 < triangles.Count; t += 3)
        {
            Vector3 a = triangles[t];
            Vector3 b = triangles[t + 1];
            Vector3 c = triangles[t + 2];
            var lo = Vector3.Min(a, Vector3.Min(b, c));
            var hi = Vector3.Max(a, Vector3.Max(b, c));
            for (int x = Cell(lo.X); x <= Cell(hi.X); x++)
            {
                for (int z = Cell(lo.Z); z <= Cell(hi.Z); z++)
                {
                    ref var range = ref CollectionsMarshal.GetValueRefOrAddDefault(cells, (x, z), out _);
                    int at = range.Start + range.Count++;
                    if (coords is not null) Put(coords, stride, at, a, b, c);

                    entries++;
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// Gives each counted cell its first entry, one after another, and sets its count back to none for the filling pass.
    /// </summary>
    static void Place(Dictionary<(int, int), CellRange> cells)
    {
        int next = 0;
        foreach (var key in cells.Keys)
        {
            ref var range = ref CollectionsMarshal.GetValueRefOrNullRef(cells, key);
            range.Start = next;
            next += range.Count;
            range.Count = 0;
        }
    }

    /// <summary>
    /// Writes one triangle's corners at entry <paramref name="at"/> of the columns.
    /// </summary>
    static void Put(float[] coords, int stride, int at, Vector3 a, Vector3 b, Vector3 c)
    {
        coords[at] = a.X;
        coords[stride + at] = a.Y;
        coords[2 * stride + at] = a.Z;
        coords[3 * stride + at] = b.X;
        coords[4 * stride + at] = b.Y;
        coords[5 * stride + at] = b.Z;
        coords[6 * stride + at] = c.X;
        coords[7 * stride + at] = c.Y;
        coords[8 * stride + at] = c.Z;
    }
}
