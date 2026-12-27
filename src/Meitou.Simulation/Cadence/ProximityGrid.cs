using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Simulation.Cadence;

/// <summary>
/// A set of discs (a position and a radius each) answering "does any cover this point?" without a scan of all of them: the discs are put in square
/// cells as wide as the largest radius, so a point is covered only by a disc listed in its own cell or one of the eight round it. The answer equals
/// the scan's (<c>distance &lt;= radius</c> for some disc). A few discs are scanned instead, and a point in a cell with no disc round it is
/// turned away by one lookup, which is what most characters of a big world are. Refilled each tick by the far cadence (docs/simulation.md "Far cadence")
/// and the seats' views (<c>SeatEyes</c>); reuses its storage, so a tick allocates nothing once the sets have reached their size. Filled serially;
/// <see cref="Covers"/> only reads, so several threads may ask it between two fills.
/// </summary>
sealed class ProximityGrid
{
    #region Discs

    /// <summary>
    /// Whether the distance is measured on the ground plane (a town's radius) rather than in 3D (a character's reach).
    /// </summary>
    readonly bool _planar;

    /// <summary>
    /// The discs added since the last <see cref="Clear"/>: their centres, squared radii and the next disc of the same cell (-1 ends the chain).
    /// </summary>
    Vector3[] _centres = [];

    /// <summary>
    /// The squared radius of each disc.
    /// </summary>
    float[] _radii2 = [];

    /// <summary>
    /// The next disc listed in the same cell as each disc, -1 for the last.
    /// </summary>
    int[] _next = [];

    /// <summary>
    /// How many discs are held.
    /// </summary>
    int _count;

    /// <summary>
    /// The largest radius added, which sets the cell width.
    /// </summary>
    float _widest;

    /// <summary>
    /// A grid measuring distance in 3D, or on the ground plane when <paramref name="planar"/>.
    /// </summary>
    public ProximityGrid(bool planar = false) => _planar = planar;

    /// <summary>
    /// Whether no disc is held.
    /// </summary>
    public bool Empty => _count == 0;

    /// <summary>
    /// Empties the grid for a new fill.
    /// </summary>
    public void Clear()
    {
        _count = 0;
        _widest = 0;
        if (!_builtGrid) return;

        _first.Clear();
        Array.Clear(_reach);
        _builtGrid = false;
    }

    /// <summary>
    /// Adds a disc; <see cref="Build"/> lists it.
    /// </summary>
    public void Add(Vector3 centre, float radius)
    {
        if (_count == _centres.Length) Grow();

        _centres[_count] = centre;
        _radii2[_count] = radius * radius;
        _widest = MathF.Max(_widest, radius);
        _count++;
    }

    /// <summary>
    /// Makes the arrays twice the size.
    /// </summary>
    void Grow()
    {
        int size = Math.Max(16, _centres.Length * 2);
        Array.Resize(ref _centres, size);
        Array.Resize(ref _radii2, size);
        Array.Resize(ref _next, size);
    }

    #endregion

    #region Cells

    /// <summary>
    /// The first disc listed in each cell (<see cref="Key"/>); the rest follow through <see cref="_next"/>.
    /// </summary>
    readonly Dictionary<long, int> _first = [];

    /// <summary>
    /// A bit per <see cref="ReachBit"/> of the cells with a disc in them or in one of the eight round them: a point whose cell's bit is clear is
    /// covered by none. Two cells may share a bit, which only costs the point a look at its cells. Made with the first grid.
    /// </summary>
    ulong[] _reach = [];

    /// <summary>
    /// The bits of <see cref="_reach"/> (a power of two): several times the cells hundreds of scattered discs mark.
    /// </summary>
    const int ReachBits = 1 << 16;

    /// <summary>
    /// With no more discs than this, <see cref="Covers"/> scans them.
    /// </summary>
    const int ScanLimit = 4;

    /// <summary>
    /// The cell width: the largest radius with a margin that keeps rounding at a cell's edge from separating a disc and a point it covers, at
    /// least 1.
    /// </summary>
    float _cell = 1;

    /// <summary>
    /// Whether <see cref="_first"/> and <see cref="_reach"/> hold entries from the last <see cref="Build"/>.
    /// </summary>
    bool _builtGrid;

    /// <summary>
    /// Lists the added discs in their cells; call after the last <see cref="Add"/>, before <see cref="Covers"/>.
    /// </summary>
    public void Build()
    {
        if (_count <= ScanLimit) return;

        _builtGrid = true;
        if (_reach.Length == 0) _reach = new ulong[ReachBits / 64];
        _cell = MathF.Max(_widest * 1.001f, 1);
        for (int i = 0; i < _count; i++)
        {
            ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_first, Key(_centres[i]), out bool listed);
            _next[i] = listed ? head : -1;
            head = i;
            if (!listed) MarkReach(CellOf(_centres[i].X), CellOf(_centres[i].Z));
        }
    }

    /// <summary>
    /// Marks the cell (<paramref name="column"/>, <paramref name="row"/>) and its eight neighbours as reached.
    /// </summary>
    void MarkReach(int column, int row)
    {
        for (int x = column - 1; x <= column + 1; x++)
        for (int z = row - 1; z <= row + 1; z++)
        {
            int bit = ReachBit(x, z);
            _reach[bit >> 6] |= 1UL << (bit & 63);
        }
    }

    /// <summary>
    /// Whether the cell (<paramref name="column"/>, <paramref name="row"/>) may be reached by a disc (<see cref="_reach"/>).
    /// </summary>
    bool MayReach(int column, int row)
    {
        int bit = ReachBit(column, row);
        return (_reach[bit >> 6] & 1UL << (bit & 63)) != 0;
    }

    /// <summary>
    /// The bit of a cell in <see cref="_reach"/>.
    /// </summary>
    static int ReachBit(int x, int z) => (int)(((uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u) >> 16) & ReachBits - 1;

    /// <summary>
    /// The cell of a point, as one key.
    /// </summary>
    long Key(Vector3 at) => Key(CellOf(at.X), CellOf(at.Z));

    /// <summary>
    /// The cell column or row of a coordinate.
    /// </summary>
    int CellOf(float coordinate) => (int)MathF.Floor(coordinate / _cell);

    /// <summary>
    /// A cell's column and row as one key.
    /// </summary>
    static long Key(int x, int z) => (long)x << 32 | (uint)z;

    #endregion

    #region Query

    /// <summary>
    /// Squared distance to the nearest centre, capped at the square of the largest radius. An empty grid has no distance limit.
    /// </summary>
    internal float NearestSquared(Vector3 at)
    {
        if (_count == 0) return float.PositiveInfinity;

        float best = _widest * _widest;
        if (_count <= ScanLimit)
        {
            for (int i = 0; i < _count; i++) best = Math.Min(best, DistanceSquared(_centres[i], at));
            return best;
        }

        int column = CellOf(at.X), row = CellOf(at.Z);
        if (!MayReach(column, row)) return best;

        for (int x = column - 1; x <= column + 1; x++)
        for (int z = row - 1; z <= row + 1; z++)
        {
            if (!_first.TryGetValue(Key(x, z), out int disc)) continue;

            for (; disc >= 0; disc = _next[disc]) best = Math.Min(best, DistanceSquared(_centres[disc], at));
        }

        return best;
    }

    /// <summary>
    /// Whether any disc covers <paramref name="at"/>: the point is within its radius of the centre (<c>&lt;=</c>).
    /// </summary>
    public bool Covers(Vector3 at)
    {
        if (_count == 0) return false;
        if (_count <= ScanLimit) return ScanCovers(at);

        int column = CellOf(at.X), row = CellOf(at.Z);
        if (!MayReach(column, row)) return false;

        long center = Key(column, row);

        // Test the point's own cell first: covered points almost always match a disc in their own cell without checking neighbours.
        if (_first.TryGetValue(center, out int own) && AnyCovers(own, at)) return true;

        for (int x = column - 1; x <= column + 1; x++)
        for (int z = row - 1; z <= row + 1; z++)
            if ((x != column || z != row) && _first.TryGetValue(Key(x, z), out int disc) && AnyCovers(disc, at)) return true;

        return false;
    }

    /// <summary>
    /// <see cref="Covers"/> by looking at every disc.
    /// </summary>
    bool ScanCovers(Vector3 at)
    {
        for (int i = 0; i < _count; i++)
            if (DistanceSquared(_centres[i], at) <= _radii2[i]) return true;

        return false;
    }

    /// <summary>
    /// Whether the disc <paramref name="disc"/> or a later one of its cell's chain covers <paramref name="at"/>.
    /// </summary>
    bool AnyCovers(int disc, Vector3 at)
    {
        for (; disc >= 0; disc = _next[disc])
            if (DistanceSquared(_centres[disc], at) <= _radii2[disc]) return true;

        return false;
    }

    /// <summary>
    /// The squared distance, on the ground plane for a planar grid.
    /// </summary>
    float DistanceSquared(Vector3 a, Vector3 b)
    {
        if (!_planar) return Vector3.DistanceSquared(a, b);

        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    #endregion
}
