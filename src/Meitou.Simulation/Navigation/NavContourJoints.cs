using System.Runtime.InteropServices;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Recast simplifies the boundary two regions share to a straight line between the points where a contour's neighbour changes, each contour by
/// its own changes. An obstacle that touches the boundary with a corner (a tree's cutter cell) changes the neighbour of the region it lies in
/// only: that contour keeps the corner, the other runs straight past it, and the triangle between them belongs to no polygon, a thin hole up
/// to a tile long that walkers path round (docs/game/pathfinding.md "Own builder", shared boundaries; #392, #415). This gives a contour every
/// point of its raw outline that another contour kept, before the polygons are made.
/// </summary>
internal static class NavContourJoints
{
    /// <summary>
    /// The bits of a contour vertex's flags holding the region across the edge that starts at it (Recast's RC_CONTOUR_REG_MASK); 0 is a wall.
    /// </summary>
    const int RegionMask = 0xffff;

    /// <summary>
    /// The flag of a vertex Recast removes after the polygons are made (RC_BORDER_VERTEX); an added point never carries it.
    /// </summary>
    const int BorderVertex = 0x10000;

    /// <summary>
    /// How many height cells apart two contour points at one cell corner still are one vertex (Recast welds a polygon mesh's vertices within 2).
    /// </summary>
    const int HeightWeld = 2;

    /// <summary>
    /// The bit Recast sets in the region of a tile's border cells (RC_BORDER_REG): an edge toward such a region lies on the tile's edge.
    /// </summary>
    const int BorderRegion = 0x8000;

    /// <summary>
    /// Adds to each contour of <paramref name="set"/>, along its edges toward other regions, the raw points that are vertices of the other contours.
    /// </summary>
    public static void Add(RcContourSet set)
    {
        if (set.conts.Count < 2) return;

        var counts = VertexCounts(set);
        var own = new Dictionary<(int X, int Y, int Z), int>();
        foreach (var contour in set.conts)
        {
            if (!HasEdge(contour, RegionMask)) continue;

            own.Clear();
            Count(contour, own);

            var raws = RawOutlines(set, contour);
            List<int>?[]? added = null;
            for (int i = 0; i < contour.nverts; i++)
            {
                if ((contour.verts[i * 4 + 3] & RegionMask) == 0) continue;
                if (Between(contour, i, raws, own, counts) is not { } points) continue;

                added ??= new List<int>?[contour.nverts];
                added[i] = points;
            }

            if (added is not null) Insert(contour, added);
        }
    }

    /// <summary>
    /// Gives each contour edge on the tile's edge the raw points of its outline that leave the straight edge in height by more than
    /// <paramref name="maxError"/> height cells, the farthest first and again on each side (engine choice). Recast simplifies a contour in X/Z
    /// only, so such an edge ran straight in height for up to a tile over a dip or up a ramp's foot, 10..20 off the ground: in the debug view it
    /// stood apart from the next tile's edge as a thin wedge, and their link was refused for the whole edge when its surfaces parted over a few
    /// units at one end (docs/game/pathfinding.md "Tile seams"; Squin's Watchtower, 18.35 at x -61632). The original's generator also simplifies
    /// a mesh's border by height (`maxBorderHeightError`, "Generator"), but builds each zone as one mesh, with no seams inside it.
    /// </summary>
    public static void KeepBorderHeights(RcContourSet set, int maxError)
    {
        var own = new Dictionary<(int X, int Y, int Z), int>();
        var run = new List<(int X, int Y, int Z)>();
        foreach (var contour in set.conts)
        {
            if (!HasEdge(contour, BorderRegion)) continue;

            own.Clear();
            Count(contour, own);

            var raws = RawOutlines(set, contour);
            List<int>?[]? added = null;
            for (int i = 0; i < contour.nverts; i++)
            {
                if ((contour.verts[i * 4 + 3] & BorderRegion) == 0) continue;
                if (HeightPoints(contour, i, raws, own, maxError, run) is not { } points) continue;

                added ??= new List<int>?[contour.nverts];
                added[i] = points;
            }

            if (added is not null) Insert(contour, added);
        }
    }

    /// <summary>
    /// Clears <see cref="BorderVertex"/> on every vertex of <paramref name="set"/>, so the polygons keep them. Recast drops such a vertex on the
    /// tile's edge after the polygons are made; where two regions meet there, the edge of the one beside it then runs off the edge line to the
    /// next vertex, and a piece of an interior cut by a zone border touched the other piece at one point only (docs/game/pathfinding.md, "Zone
    /// borders", #1720). On a tile seam the corner dropped was where the ground turned in height, so the polygons fanned from the line to a corner
    /// a cell or two in and stood near vertical (Squin's Watchtower, 18.35 at x -61632, "Tile seams").
    /// </summary>
    public static void KeepBorderVertices(RcContourSet set)
    {
        foreach (var contour in set.conts)
        {
            for (int i = 0; i < contour.nverts; i++)
                contour.verts[i * 4 + 3] &= ~BorderVertex;
        }
    }

    /// <summary>
    /// How many contour vertices of <paramref name="set"/> stand at each point (cells).
    /// </summary>
    static Dictionary<(int X, int Y, int Z), int> VertexCounts(RcContourSet set)
    {
        var counts = new Dictionary<(int X, int Y, int Z), int>();
        foreach (var contour in set.conts)
            Count(contour, counts);

        return counts;
    }

    /// <summary>
    /// Skip the outline lookup and vertex map when no edge can receive an extra point in this pass.
    /// </summary>
    static bool HasEdge(RcContour contour, int mask)
    {
        if (contour.nverts < 3) return false;

        for (int i = 0; i < contour.nverts; i++)
            if ((contour.verts[i * 4 + 3] & mask) != 0) return true;

        return false;
    }

    /// <summary>
    /// Counts the vertices of <paramref name="contour"/> into <paramref name="counts"/>.
    /// </summary>
    static void Count(RcContour contour, Dictionary<(int X, int Y, int Z), int> counts)
    {
        for (int i = 0; i < contour.nverts; i++)
        {
            var point = Point(contour.verts, i);
            counts[point] = counts.GetValueOrDefault(point) + 1;
        }
    }

    /// <summary>
    /// The raw outlines the vertices of <paramref name="contour"/> were picked from: its own, and those of its region's holes, whose vertices
    /// Recast merged into it (a merged hole keeps its raw points and no vertices).
    /// </summary>
    static List<(int[] Points, int Count)> RawOutlines(RcContourSet set, RcContour contour)
    {
        var raws = new List<(int[] Points, int Count)> { (contour.rverts, contour.nrverts) };
        foreach (var other in set.conts)
        {
            if (other.nverts == 0 && other.reg == contour.reg && other.rverts is not null) raws.Add((other.rverts, other.nrverts));
        }

        return raws;
    }

    /// <summary>
    /// The raw points (x, y, z, flags each) between vertex <paramref name="i"/> of <paramref name="contour"/> and the next that other contours
    /// have as vertices, in order; null when there are none or the edge follows no raw outline (a bridge to a hole).
    /// </summary>
    static List<int>? Between(RcContour contour, int i, List<(int[] Points, int Count)> raws, Dictionary<(int X, int Y, int Z), int> own,
        Dictionary<(int X, int Y, int Z), int> counts)
    {
        var from = Point(contour.verts, i);
        var to = Point(contour.verts, (i + 1) % contour.nverts);
        int flags = contour.verts[i * 4 + 3] & ~BorderVertex;
        foreach (var (points, count) in raws)
        {
            for (int start = 0; start < count; start++)
            {
                if (Point(points, start) != from) continue;

                if (TryRun(points, count, start, to, own, counts, flags, out var found)) return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Walks the raw outline from <paramref name="start"/> to <paramref name="to"/> and answers the points on the way that other contours have
    /// as vertices, with <paramref name="flags"/>. False when one of the contour's own vertices comes first (another pass of the outline through
    /// the start). A successful run can still have no points to insert.
    /// </summary>
    static bool TryRun(int[] points, int count, int start, (int X, int Y, int Z) to, Dictionary<(int X, int Y, int Z), int> own,
        Dictionary<(int X, int Y, int Z), int> counts, int flags, out List<int>? found)
    {
        found = null;
        for (int step = 1; step < count; step++)
        {
            var point = Point(points, (start + step) % count);
            if (point == to) return true;
            if (own.ContainsKey(point)) return false;
            if (!SharedCorner(point, own, counts)) continue;

            Append(ref found, point, flags);
        }

        return false;
    }

    /// <summary>
    /// Whether another contour has a vertex at <paramref name="point"/>'s cell corner within <see cref="HeightWeld"/> of its height, and the
    /// contour itself (<paramref name="own"/>) none.
    /// </summary>
    static bool SharedCorner((int X, int Y, int Z) point, Dictionary<(int X, int Y, int Z), int> own, Dictionary<(int X, int Y, int Z), int> counts)
    {
        bool shared = false;
        for (int dy = -HeightWeld; dy <= HeightWeld; dy++)
        {
            var at = (point.X, point.Y + dy, point.Z);
            if (own.ContainsKey(at)) return false;

            shared |= counts.ContainsKey(at);
        }

        return shared;
    }

    /// <summary>
    /// The raw points (x, y, z, flags each) between vertex <paramref name="i"/> of <paramref name="contour"/> and the next that keep the edge
    /// within <paramref name="maxError"/> height cells of its outline, in order; null when it needs none or follows no raw outline.
    /// </summary>
    static List<int>? HeightPoints(RcContour contour, int i, List<(int[] Points, int Count)> raws, Dictionary<(int X, int Y, int Z), int> own,
        int maxError, List<(int X, int Y, int Z)> run)
    {
        var from = Point(contour.verts, i);
        var to = Point(contour.verts, (i + 1) % contour.nverts);
        foreach (var (points, count) in raws)
        {
            for (int start = 0; start < count; start++)
            {
                if (Point(points, start) != from || !RawRun(points, count, start, to, own, run)) continue;

                List<int>? found = null;
                KeepHeights(CollectionsMarshal.AsSpan(run), from, to, maxError, contour.verts[i * 4 + 3] & ~BorderVertex, ref found);
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Fills the tile's scratch list with the raw points after <paramref name="start"/> up to <paramref name="to"/>. False when one of the
    /// contour's own vertices comes first (another pass of the outline through the start).
    /// </summary>
    static bool RawRun(int[] points, int count, int start, (int X, int Y, int Z) to, Dictionary<(int X, int Y, int Z), int> own,
        List<(int X, int Y, int Z)> run)
    {
        run.Clear();
        for (int step = 1; step < count; step++)
        {
            var point = Point(points, (start + step) % count);
            if (point == to) return true;
            if (own.ContainsKey(point)) return false;

            run.Add(point);
        }

        return false;
    }

    /// <summary>
    /// Adds to <paramref name="found"/>, in order, the point of <paramref name="run"/> farthest in height from the line from
    /// <paramref name="from"/> to <paramref name="to"/> when it is more than <paramref name="maxError"/> off, and so on each side of it.
    /// </summary>
    static void KeepHeights(ReadOnlySpan<(int X, int Y, int Z)> run, (int X, int Y, int Z) from, (int X, int Y, int Z) to, int maxError, int flags,
        ref List<int>? found)
    {
        int worst = -1;
        float worstError = maxError;
        float length = MathF.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z));
        for (int k = 0; k < run.Length; k++)
        {
            var p = run[k];
            float t = length < 1e-4f ? 0 : MathF.Sqrt((p.X - from.X) * (p.X - from.X) + (p.Z - from.Z) * (p.Z - from.Z)) / length;
            float error = MathF.Abs(p.Y - float.Lerp(from.Y, to.Y, t));
            if (error <= worstError) continue;

            worst = k;
            worstError = error;
        }

        if (worst < 0) return;

        var kept = run[worst];
        KeepHeights(run[..worst], from, kept, maxError, flags, ref found);
        Append(ref found, kept, flags);
        KeepHeights(run[(worst + 1)..], kept, to, maxError, flags, ref found);
    }

    /// <summary>
    /// Most edges need no added vertex. Allocate their output only when keeping the first one.
    /// </summary>
    static void Append(ref List<int>? found, (int X, int Y, int Z) point, int flags)
    {
        found ??= [];
        found.Add(point.X);
        found.Add(point.Y);
        found.Add(point.Z);
        found.Add(flags);
    }

    /// <summary>
    /// Rebuilds the vertices of <paramref name="contour"/> with the points of <paramref name="added"/> after the vertex each list belongs to.
    /// </summary>
    static void Insert(RcContour contour, List<int>?[] added)
    {
        var verts = new List<int>(contour.nverts * 4);
        for (int i = 0; i < contour.nverts; i++)
        {
            verts.AddRange(contour.verts.AsSpan(i * 4, 4));
            if (added[i] is { } points) verts.AddRange(points);
        }

        contour.verts = [.. verts];
        contour.nverts = verts.Count / 4;
    }

    /// <summary>
    /// Point <paramref name="i"/> of a contour's vertex or raw point array (cells).
    /// </summary>
    static (int X, int Y, int Z) Point(int[] points, int i) => (points[i * 4], points[i * 4 + 1], points[i * 4 + 2]);
}
