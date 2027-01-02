using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Moves the corners of an interior's edges that are joined to the exterior onto the exterior's facing edge (engine choice; docs/game/pathfinding.md
/// "Welded joins"). The two meshes are cut apart at one surface but rasterised and outlined each on its own, so the edges of a join came out up to
/// a cell and a half apart in plan and several units in height where the cut crosses a slope: on a Watchtower's door stair (18.35
/// `29-rebirth-INGAME`) the exterior's last stair polygon and the interior's first stood apart as a wedge in the debug view. The original cuts both
/// with the same exact planes, so its join has no gap. Only the interior's corners move: the exterior's are shared with its tiles and the next zone.
/// An interior corner on a border line of the zone stays on that line, or the floor beyond the border would no longer meet it.
/// </summary>
internal static class InteriorSeamWeld
{
    /// <summary>
    /// How far (units) in plan an interior corner may move: the hull joins' distance, both edges being cut on the same line.
    /// </summary>
    const float Reach = NavInteriors.HullJoinDistance;

    /// <summary>
    /// How far (units) in height an interior corner may move: the climb, so a corner never moves onto a surface a walker could not step to.
    /// </summary>
    const float Rise = 5;

    /// <summary>
    /// Moves the corners of the interior polygons (from <paramref name="exteriorCount"/> on) on edges linked to an exterior polygon onto that
    /// polygon's facing edge, where every interior polygon at the corner stays convex. <paramref name="lo"/> and <paramref name="hi"/> are the zone's
    /// bounds (X, Z).
    /// </summary>
    public static void Weld(List<Vector3> v, List<int[]> polygons, List<List<int>?> links, int exteriorCount, int exteriorVertices, Vector2 lo,
        Vector2 hi)
    {
        var moves = new Dictionary<int, (Vector3 To, float Distance)>();
        for (int p = exteriorCount; p < polygons.Count; p++)
        {
            if (links[p] is not { } l) continue;

            for (int i = 0; i + 1 < l.Count; i += 2)
            {
                if (l[i + 1] < exteriorCount) Propose(v, polygons[p], l[i], polygons[l[i + 1]], exteriorVertices, moves, lo, hi);
            }
        }

        if (moves.Count == 0) return;

        var users = Users(polygons, exteriorCount, moves.Keys);
        foreach (var (corner, (to, _)) in moves)
            Move(v, polygons, users[corner], corner, to);
    }

    /// <summary>
    /// Proposes, for both corners of edge <paramref name="edge"/> of interior polygon <paramref name="pa"/>, the nearest point on the facing edge of
    /// exterior polygon <paramref name="pb"/> within <see cref="Reach"/> and <see cref="Rise"/>: one of its ends when near, else the point beside it.
    /// </summary>
    static void Propose(List<Vector3> v, int[] pa, int edge, int[] pb, int exteriorVertices, Dictionary<int, (Vector3 To, float Distance)> moves,
        Vector2 lo, Vector2 hi)
    {
        int ia = pa[edge];
        int ib = pa[(edge + 1) % pa.Length];
        if (ia < exteriorVertices || ib < exteriorVertices) return;

        for (int k = 0; k < pb.Length; k++)
        {
            var b0 = v[pb[k]];
            var b1 = v[pb[(k + 1) % pb.Length]];
            if (!NavGeometry.FacingOverlap(v[ia], v[ib], b0, b1, Reach, out _, out _, out _, out _)) continue;

            Offer(moves, ia, v[ia], Target(v[ia], b0, b1, lo, hi));
            Offer(moves, ib, v[ib], Target(v[ib], b0, b1, lo, hi));
        }
    }

    /// <summary>
    /// Where corner <paramref name="a"/> goes on the edge from <paramref name="b0"/> to <paramref name="b1"/>: the nearer end when within
    /// <see cref="Reach"/> in plan, else the nearest point of the edge; null when that is beyond <see cref="Reach"/> or <see cref="Rise"/>, or off a
    /// border line of the zone (<paramref name="lo"/>, <paramref name="hi"/>) the corner lies on.
    /// </summary>
    static Vector3? Target(Vector3 a, Vector3 b0, Vector3 b1, Vector2 lo, Vector2 hi)
    {
        var end = PlanDistance(a, b0) <= PlanDistance(a, b1) ? b0 : b1;
        var to = PlanDistance(a, end) <= Reach ? end : Nearest(a, b0, b1);
        if (LeavesBorder(a.X, to.X, lo.X, hi.X) || LeavesBorder(a.Z, to.Z, lo.Y, hi.Y)) return null;

        return PlanDistance(a, to) <= Reach && MathF.Abs(a.Y - to.Y) <= Rise ? to : null;
    }

    /// <summary>
    /// Whether a coordinate on one of the zone's two border lines (<paramref name="lo"/>, <paramref name="hi"/>) would move off that line.
    /// </summary>
    static bool LeavesBorder(float from, float to, float lo, float hi) =>
        NavGeometry.OnLine(from, from, lo) && !NavGeometry.OnLine(to, to, lo) || NavGeometry.OnLine(from, from, hi) && !NavGeometry.OnLine(to, to, hi);

    /// <summary>
    /// The point of the edge from <paramref name="b0"/> to <paramref name="b1"/> nearest <paramref name="a"/> in plan, at the edge's height there.
    /// </summary>
    static Vector3 Nearest(Vector3 a, Vector3 b0, Vector3 b1)
    {
        var d = new Vector2(b1.X - b0.X, b1.Z - b0.Z);
        float len2 = d.LengthSquared();
        float t = len2 < 1e-9f ? 0 : Math.Clamp(((a.X - b0.X) * d.X + (a.Z - b0.Z) * d.Y) / len2, 0, 1);
        return Vector3.Lerp(b0, b1, t);
    }

    /// <summary>
    /// Keeps <paramref name="to"/> as the move of corner <paramref name="corner"/> (now at <paramref name="from"/>) when it is the nearest offered
    /// so far.
    /// </summary>
    static void Offer(Dictionary<int, (Vector3 To, float Distance)> moves, int corner, Vector3 from, Vector3? to)
    {
        if (to is not { } target) return;

        float distance = Vector3.Distance(from, target);
        if (moves.TryGetValue(corner, out var offered) && offered.Distance <= distance) return;

        moves[corner] = (target, distance);
    }

    /// <summary>
    /// The plan distance between two points.
    /// </summary>
    static float PlanDistance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>
    /// The interior polygons using each of <paramref name="corners"/>.
    /// </summary>
    static Dictionary<int, List<int>> Users(List<int[]> polygons, int exteriorCount, IEnumerable<int> corners)
    {
        var users = corners.ToDictionary(c => c, _ => new List<int>());
        for (int p = exteriorCount; p < polygons.Count; p++)
        {
            foreach (int c in polygons[p])
            {
                if (users.TryGetValue(c, out var list)) list.Add(p);
            }
        }

        return users;
    }

    /// <summary>
    /// Moves corner <paramref name="corner"/> to <paramref name="to"/> unless one of the polygons using it would stop being convex.
    /// </summary>
    static void Move(List<Vector3> v, List<int[]> polygons, List<int> users, int corner, Vector3 to)
    {
        var from = v[corner];
        v[corner] = to;
        if (users.All(p => Convex(v, polygons[p]))) return;

        v[corner] = from;
    }

    /// <summary>
    /// Whether the polygon turns one way at every corner on the X/Z plane (a straight corner counts), with some area.
    /// </summary>
    static bool Convex(List<Vector3> v, int[] poly)
    {
        var plan = poly.Select(i => new Vector2(v[i].X, v[i].Z)).ToArray();
        float area = NavGeometry.SignedArea(plan);
        if (MathF.Abs(area) < 1e-3f) return false;

        for (int k = 0; k < plan.Length; k++)
        {
            var a = plan[k];
            var b = plan[(k + 1) % plan.Length];
            var c = plan[(k + 2) % plan.Length];
            float turn = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            if (turn * area < -1e-4f) return false;
        }

        return true;
    }
}
