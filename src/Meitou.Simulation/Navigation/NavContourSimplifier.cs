using static DotRecast.Recast.RcRecast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Recast's wall-edge simplification with a list of offsets into the raw X/Y/Z/flags tuples instead of a second copy of the points.
/// Adapted from DotRecast's RcContours (zlib licence, THIRD_PARTY_NOTICES.md).
/// </summary>
internal readonly ref struct NavContourSimplifier(ReadOnlySpan<int> raw, List<int> selected)
{
    /// <summary>
    /// The used part of the rented point array, four integers per corner.
    /// </summary>
    readonly ReadOnlySpan<int> _raw = raw;

    /// <summary>
    /// Keeps portals, then adds corners for shape and wall length. Equal consecutive XZ points confuse the triangulator.
    /// </summary>
    public bool Select(float maxError, int maxEdgeLength)
    {
        selected.Clear();
        if (_raw.IsEmpty) return false;

        Seed();
        Split(maxError * maxError, 0);
        if (maxEdgeLength > 0) Split(0, maxEdgeLength);

        // Match Recast's single forward pass, including advancing after a removal.
        for (int i = 0; i < selected.Count; i++)
        {
            int a = selected[i];
            int b = selected[(i + 1) % selected.Count];
            if (_raw[a] == _raw[b] && _raw[a + 2] == _raw[b + 2]) selected.RemoveAt(i);
        }

        return selected.Count >= 3;
    }

    /// <summary>
    /// Copies selected vertices after removing the tile border. Each outgoing edge gets its neighbour from the next raw point.
    /// </summary>
    public int[] Vertices()
    {
        int[] points = new int[selected.Count * 4];
        for (int i = 0; i < selected.Count; i++)
        {
            int offset = selected[i];
            _raw.Slice(offset, 3).CopyTo(points.AsSpan(i * 4));
            points[i * 4 + 3] = _raw[(offset + 4) % _raw.Length + 3];
        }

        return points;
    }

    /// <summary>
    /// Start at each change of neighbour or area border on connected outlines. Otherwise start at the two extrema in XZ order.
    /// </summary>
    void Seed()
    {
        bool connected = false;
        int first = 0;
        int last = 0;
        for (int i = 0; i < _raw.Length; i += 4)
        {
            if ((_raw[i + 3] & RC_CONTOUR_REG_MASK) != 0) connected = true;
            if (_raw[i + 3] != _raw[(i + 4) % _raw.Length + 3]) selected.Add(i);
            if (Before(i, first)) first = i;
            if (Before(last, i)) last = i;
        }

        if (connected && selected.Count > 0) return;

        selected.Clear();
        selected.Add(first);
        selected.Add(last);
    }

    /// <summary>
    /// Splits an edge until it fits the error tolerance (first pass) or the maximum wall length (second pass).
    /// </summary>
    void Split(float squaredError, int maxEdgeLength)
    {
        int i = 0;
        while (i < selected.Count)
        {
            int a = selected[i];
            int b = selected[(i + 1) % selected.Count];
            int split = maxEdgeLength == 0 ? Farthest(a, b, squaredError) : WallMidpoint(a, b, maxEdgeLength);
            if (split < 0) i++;
            else selected.Insert(i + 1, split);
        }
    }

    /// <summary>
    /// Finds the first farthest point in XZ order so a shared edge traversed in reverse gets the same split.
    /// </summary>
    int Farthest(int a, int b, float squaredError)
    {
        int step = 4;
        if (!Before(a, b))
        {
            (a, b) = (b, a);
            step = _raw.Length - 4;
        }

        int i = (a + step) % _raw.Length;
        int flags = _raw[i + 3];
        if ((flags & RC_CONTOUR_REG_MASK) != 0 && (flags & RC_AREA_BORDER) == 0) return -1;

        int farthest = -1;
        while (i != b)
        {
            float distance = NavGeometry.SegmentDistanceSquaredXz(_raw[i], _raw[i + 2], _raw[a], _raw[a + 2], _raw[b], _raw[b + 2]);
            if (distance > squaredError)
            {
                farthest = i;
                squaredError = distance;
            }

            i = (i + step) % _raw.Length;
        }

        return farthest;
    }

    /// <summary>
    /// Splits only long wall edges, rounding an odd count of raw segments towards the endpoint earlier in XZ order.
    /// </summary>
    int WallMidpoint(int a, int b, int limit)
    {
        if ((_raw[(a + 4) % _raw.Length + 3] & RC_CONTOUR_REG_MASK) != 0) return -1;

        int dx = _raw[b] - _raw[a];
        int dz = _raw[b + 2] - _raw[a + 2];
        if (dx * dx + dz * dz <= limit * limit) return -1;

        int count = (b - a + _raw.Length) % _raw.Length / 4;
        if (count < 2) return -1;

        int middle = Before(a, b) ? count / 2 : (count + 1) / 2;
        return (a + middle * 4) % _raw.Length;
    }

    /// <summary>
    /// Lexicographic order in the horizontal plane.
    /// </summary>
    bool Before(int a, int b) => _raw[a] < _raw[b] || (_raw[a] == _raw[b] && _raw[a + 2] < _raw[b + 2]);
}
