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
    /// Takes the filed cells and their columns.
    /// </summary>
    ZoneCells(Dictionary<(int, int), CellRange> cells, float[] coords, int stride)
    {
        _cells = cells;
        _coords = coords;
        _stride = stride;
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
    /// The triangles filed under cell (<paramref name="x"/>, <paramref name="z"/>); false for a cell with none.
    /// </summary>
    public bool TryGetCell(int x, int z, out TriangleColumns run)
    {
        if (!_cells.TryGetValue((x, z), out var range))
        {
            run = default;
            return false;
        }

        run = new TriangleColumns(_coords, _stride, range.Start, range.Count);
        return true;
    }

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
