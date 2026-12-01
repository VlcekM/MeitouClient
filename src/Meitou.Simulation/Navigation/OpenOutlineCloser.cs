using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Closes a ruin's floor outline whose boundary walls stop at a doorway or a collapsed wall (docs/game/pathfinding.md, "Interiors"; engine
/// choice): the even-odd <see cref="NavGeometry.InsideOutline"/> would drop the doorway and sill behind such a gap. Each open end is carried
/// radially out from the hull's centre past the hull and the gaps are bridged along an outer circle, so the open chains make one closed outline.
/// A closed ring has no open end and is left as it is.
/// </summary>
static class OpenOutlineCloser
{
    /// <summary>
    /// Squared distance within which two cut points are one vertex (matched by distance, not by rounded grid keys, which can split a shared cut
    /// point across a rounding boundary).
    /// </summary>
    const float SnapSquared = 1e-4f;

    /// <summary>
    /// The least radius of the hull taken for the outer circle (units).
    /// </summary>
    const float MinHullRadius = 100;

    /// <summary>
    /// The outer circle's radius in hull radii.
    /// </summary>
    const float ReachFactor = 4;

    /// <summary>
    /// The longest arc one bridge segment spans (radians).
    /// </summary>
    const float ArcStep = MathF.PI / 4;

    /// <summary>
    /// The outline's cut points and, per point, the points it is joined to.
    /// </summary>
    sealed record Graph(List<Vector2> Points, List<List<int>> Links);

    /// <summary>
    /// An open chain of the outline, its ends ordered counter-clockwise round the hull's centre, with their angles.
    /// </summary>
    readonly record struct OpenChain(int Start, float StartAngle, int End, float EndAngle);

    /// <summary>
    /// The outer circle the bridges run on.
    /// </summary>
    readonly record struct Circle(Vector2 Centre, float Radius)
    {
        /// <summary>
        /// The angle of <paramref name="p"/> round the centre.
        /// </summary>
        public float Angle(Vector2 p) => StrictMathF.Atan2(p.Y - Centre.Y, p.X - Centre.X);

        /// <summary>
        /// The circle's point at <paramref name="angle"/>.
        /// </summary>
        public Vector2 At(float angle) => Centre + new Vector2(StrictMathF.Cos(angle), StrictMathF.Sin(angle)) * Radius;
    }

    /// <summary>
    /// Adds to <paramref name="segments"/> the spokes and arcs that close its open chains (points joined to one other only) outside
    /// <paramref name="hull"/>; nothing with fewer than two open ends.
    /// </summary>
    public static void Close(List<(Vector2 A, Vector2 B)> segments, Vector2[] hull)
    {
        var graph = GraphOf(segments);
        var ends = OpenEnds(graph);
        if (ends.Count < 2) return;

        var circle = OuterCircle(hull);
        var chains = Chains(graph, ends, circle);
        chains.Sort((x, y) => x.StartAngle.CompareTo(y.StartAngle));

        // Each gap runs from one chain's end to the next chain's start, counter-clockwise.
        for (int i = 0; i < chains.Count; i++)
        {
            var next = chains[(i + 1) % chains.Count];
            Bridge(segments, graph.Points[chains[i].End], chains[i].EndAngle, graph.Points[next.Start], next.StartAngle, circle);
        }
    }

    /// <summary>
    /// The segments' points, merged within <see cref="SnapSquared"/>, and their links; a segment whose ends merge is left out.
    /// </summary>
    static Graph GraphOf(List<(Vector2 A, Vector2 B)> segments)
    {
        var graph = new Graph(new List<Vector2>(segments.Count), new List<List<int>>(segments.Count));
        foreach (var (a, b) in segments)
        {
            int ia = PointOf(graph, a);
            int ib = PointOf(graph, b);
            if (ia == ib) continue;

            graph.Links[ia].Add(ib);
            graph.Links[ib].Add(ia);
        }

        return graph;
    }

    /// <summary>
    /// The index of the graph's point within <see cref="SnapSquared"/> of <paramref name="p"/>, added when there is none.
    /// </summary>
    static int PointOf(Graph graph, Vector2 p)
    {
        for (int i = 0; i < graph.Points.Count; i++)
        {
            if (Vector2.DistanceSquared(graph.Points[i], p) <= SnapSquared) return i;
        }

        graph.Points.Add(p);
        graph.Links.Add([]);
        return graph.Points.Count - 1;
    }

    /// <summary>
    /// The points joined to one other only, in index order.
    /// </summary>
    static List<int> OpenEnds(Graph graph)
    {
        var ends = new List<int>();
        for (int i = 0; i < graph.Links.Count; i++)
        {
            if (graph.Links[i].Count == 1) ends.Add(i);
        }

        return ends;
    }

    /// <summary>
    /// The circle round the hull's mean point at <see cref="ReachFactor"/> times its radius (at least <see cref="MinHullRadius"/>).
    /// </summary>
    static Circle OuterCircle(Vector2[] hull)
    {
        var centre = hull.Aggregate(Vector2.Zero, (sum, p) => sum + p) / hull.Length;
        float radius = MinHullRadius;
        foreach (var p in hull) radius = MathF.Max(radius, Vector2.Distance(p, centre));
        return new Circle(centre, radius * ReachFactor);
    }

    /// <summary>
    /// The open chains from <paramref name="ends"/>, each once, oriented counter-clockwise by the angle of its middle point; a walk that meets a
    /// fork does not count.
    /// </summary>
    static List<OpenChain> Chains(Graph graph, List<int> ends, Circle circle)
    {
        var visited = new HashSet<int>();
        var chains = new List<OpenChain>();
        foreach (int start in ends)
        {
            if (!visited.Add(start)) continue;

            var path = Walk(graph, start);
            int end = path[^1];
            if (end == start || graph.Links[end].Count != 1 || !visited.Add(end)) continue;

            chains.Add(Oriented(graph, start, end, path[path.Count / 2], circle));
        }

        return chains;
    }

    /// <summary>
    /// The points from <paramref name="start"/> along the chain until a point not joined to exactly two (or the start again).
    /// </summary>
    static List<int> Walk(Graph graph, int start)
    {
        int prev = start;
        int cur = graph.Links[start][0];
        var path = new List<int> { start, cur };
        while (graph.Links[cur].Count == 2)
        {
            int next = graph.Links[cur][0] == prev ? graph.Links[cur][1] : graph.Links[cur][0];
            prev = cur;
            cur = next;
            path.Add(cur);
            if (cur == start) break;
        }

        return path;
    }

    /// <summary>
    /// The chain from <paramref name="a"/> to <paramref name="b"/> with its ends ordered so that <paramref name="middle"/> lies on the
    /// counter-clockwise sweep from its start to its end.
    /// </summary>
    static OpenChain Oriented(Graph graph, int a, int b, int middle, Circle circle)
    {
        float angleA = circle.Angle(graph.Points[a]);
        float angleB = circle.Angle(graph.Points[b]);
        bool middleOnSweep = PositiveDelta(angleA, circle.Angle(graph.Points[middle])) < PositiveDelta(angleA, angleB);
        return middleOnSweep ? new OpenChain(a, angleA, b, angleB) : new OpenChain(b, angleB, a, angleA);
    }

    /// <summary>
    /// Joins <paramref name="from"/> to <paramref name="to"/>: a spoke out to the circle, the arc counter-clockwise in steps of at most
    /// <see cref="ArcStep"/>, a spoke back in.
    /// </summary>
    static void Bridge(List<(Vector2 A, Vector2 B)> segments, Vector2 from, float fromAngle, Vector2 to, float toAngle, Circle circle)
    {
        var first = circle.At(fromAngle);
        segments.Add((from, first));

        float sweep = PositiveDelta(fromAngle, toAngle);
        int steps = Math.Max(1, (int)MathF.Ceiling(sweep / ArcStep));
        var prev = first;
        for (int s = 1; s < steps; s++)
        {
            var point = circle.At(fromAngle + sweep * s / steps);
            segments.Add((prev, point));
            prev = point;
        }

        segments.Add((prev, circle.At(toAngle)));
        segments.Add((circle.At(toAngle), to));
    }

    /// <summary>
    /// The counter-clockwise angle from <paramref name="from"/> to <paramref name="to"/>, in [0, 2π).
    /// </summary>
    static float PositiveDelta(float from, float to)
    {
        float d = to - from;
        while (d < 0) d += MathF.Tau;
        while (d >= MathF.Tau) d -= MathF.Tau;
        return d;
    }
}
