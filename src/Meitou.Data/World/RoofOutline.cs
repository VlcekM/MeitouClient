using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// Walk the boundary of the roof cells, keeping recessed corners and discarding holes and detached trim.
/// </summary>
static class RoofOutline
{
    /// <summary>
    /// Maximum deviation from a straight run, in cells. Smooth out grid steps and small projections.
    /// </summary>
    const float Tolerance = 3;

    /// <summary>
    /// Minimum height above the deck that preserves a narrow parapet beside a stair opening, world units.
    /// </summary>
    const float Parapet = 5;

    /// <summary>
    /// Follow exposed edges counter-clockwise and keep the largest enclosed roof.
    /// </summary>
    public static List<Vector2> Trace(float[] tops, int width, float deck)
    {
        var roof = Smooth(tops, width, deck);
        var edges = new HashSet<(int Start, int Step)>();
        int stride = width + 1;
        for (int i = 0; i < tops.Length; i++)
        {
            if (!roof[i]) continue;

            int x = i % width;
            int corner = i + i / width;
            if (i < width || !roof[i - width]) edges.Add((corner, 1));
            if (x == width - 1 || !roof[i + 1]) edges.Add((corner + 1, stride));
            if (i + width >= tops.Length || !roof[i + width]) edges.Add((corner + stride + 1, -1));
            if (x == 0 || !roof[i - 1]) edges.Add((corner + stride, -stride));
        }

        List<Vector2> largest = [];
        float largestArea = 0;
        while (edges.Count > 0)
        {
            var loop = Walk(edges, stride, out float area);
            if (area <= largestArea) continue;

            largestArea = area;
            largest = loop;
        }

        return Simplify(largest);
    }

    /// <summary>
    /// Exclude narrow beams projecting from the walls by majority vote in an eleven-cell square. A summed-area table makes
    /// the work per cell independent of the window size. Cells beyond the grid count as empty.
    /// </summary>
    static bool[] Smooth(float[] tops, int width, float deck)
    {
        const int radius = 5;
        const int side = 2 * radius + 1;
        int height = tops.Length / width;
        int stride = width + 1;
        var sums = Coverage(tops, width, height, deck);
        var roof = new bool[tops.Length];
        for (int y = 0; y < height; y++)
        {
            int bottom = Math.Max(0, y - radius) * stride;
            int top = Math.Min(height, y + radius + 1) * stride;
            for (int x = 0; x < width; x++)
            {
                int left = Math.Max(0, x - radius);
                int right = Math.Min(width, x + radius + 1);
                int count = sums[top + right] - sums[top + left] - sums[bottom + right] + sums[bottom + left];
                roof[y * width + x] = count > side * side / 2 || tops[y * width + x] > deck + Parapet;
            }
        }

        return roof;
    }

    /// <summary>
    /// Number of deck cells in each rectangle from the grid origin up to the given corner.
    /// </summary>
    static int[] Coverage(float[] tops, int width, int height, float deck)
    {
        int stride = width + 1;
        var sums = new int[stride * (height + 1)];
        for (int y = 0; y < height; y++)
        {
            int row = 0;
            for (int x = 0; x < width; x++)
            {
                if (tops[y * width + x] >= deck) row++;

                int above = y * stride + x + 1;
                sums[above + stride] = sums[above] + row;
            }
        }

        return sums;
    }

    /// <summary>
    /// At a corner shared by diagonally touching cells turn left to stay on the same cell. Holes have negative signed area.
    /// </summary>
    static List<Vector2> Walk(HashSet<(int Start, int Step)> edges, int stride, out float area)
    {
        var (start, step) = edges.First();
        int at = start;
        var loop = new List<Vector2>();
        area = 0;
        do
        {
            edges.Remove((at, step));
            var point = new Vector2(at % stride - 0.5f, at / stride - 0.5f);
            loop.Add(point);
            if (Math.Abs(step) == stride) area += point.X * Math.Sign(step);

            at += step;
            int left = Math.Abs(step) == 1 ? step * stride : -step / stride;
            if (edges.Contains((at, left))) step = left;
            else if (!edges.Contains((at, step))) step = -left;
        }
        while (at != start);

        return loop;
    }

    /// <summary>
    /// Start at a distant corner so the arbitrary first grid edge does not introduce an extra hook.
    /// </summary>
    static List<Vector2> Simplify(List<Vector2> loop)
    {
        if (loop.Count == 0) return [];

        int first = loop.IndexOf(loop.MaxBy(p => Vector2.DistanceSquared(p, loop[0])));
        var path = loop
            .Skip(first)
            .Concat(loop.Take(first + 1))
            .ToArray();
        var result = new List<Vector2>();
        Straighten(path, result);
        return result;
    }

    /// <summary>
    /// Split at the most distant point until a straight string can follow the edge within tolerance.
    /// </summary>
    static void Straighten(ReadOnlySpan<Vector2> path, List<Vector2> result)
    {
        var span = path[^1] - path[0];
        float length = span.LengthSquared();
        float worst = Tolerance * Tolerance;
        int split = 0;
        for (int i = 1; i < path.Length - 1; i++)
        {
            var delta = path[i] - path[0];
            float along = length == 0 ? 0 : Math.Clamp(Vector2.Dot(delta, span) / length, 0, 1);
            float error = (delta - span * along).LengthSquared();
            if (error <= worst) continue;

            worst = error;
            split = i;
        }

        if (split == 0)
        {
            result.Add(path[0]);
            return;
        }

        Straighten(path[..(split + 1)], result);
        Straighten(path[split..], result);
    }
}
