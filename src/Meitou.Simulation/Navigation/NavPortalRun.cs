using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// How wide the opening is that a portal edge is part of. A contour takes the corners its neighbours kept on the boundary they share
/// (<see cref="NavContourJoints"/>), so one opening can be several edges in a line: a ramp's foot met by two polygons of the floor it rises from
/// is two edges, each shorter than the opening (docs/game/pathfinding.md "Narrow portals").
/// </summary>
internal readonly struct NavPortalRun(IReadOnlyList<Vector3> vertices, IReadOnlyList<int[]> polygons, IReadOnlyList<int[]> neighbours)
{
    /// <summary>
    /// How far (units, in plan) off the edge's line the far end of the next edge may lie and still go straight on: on the line itself, but for
    /// rounding. Engine choice from a measure (docs/game/pathfinding.md "Narrow portals"): at 0.5 and 1 the kept set took ground the original's
    /// tiles lack through bent rows of short edges.
    /// </summary>
    const float StraightSlack = 0.05f;

    /// <summary>
    /// The most steps one end's walk takes, each a turn round a vertex into the next polygon or an edge along the line or row (engine choice).
    /// </summary>
    const int MaxSteps = 16;

    /// <summary>
    /// The width in plan of the opening that polygon <paramref name="p"/>'s edge <paramref name="k"/> is part of, counted up to
    /// <paramref name="enough"/>: the edge and, past each of its ends, the portal edges that go straight on from it, as far as they do on both of
    /// its sides. An end at a wall on either side adds nothing, so a neck between two obstacles keeps its own width.
    /// </summary>
    public float Width(int p, int k, float enough)
    {
        var poly = polygons[p];
        int end = (k + 1) % poly.Length;
        float width = Vector2.Distance(Flat(vertices[poly[k]]), Flat(vertices[poly[end]]));

        int q = neighbours[p][k];
        if (q < 0 || FacingEdge(q, p, vertices[poly[end]]) is not (>= 0 and var facing)) return width;

        // The facing polygon winds the same way, so its edge runs back: it starts where this one ends.
        int facingEnd = (facing + 1) % polygons[q].Length;
        width += MathF.Min(RunPast(p, end, forward: true, enough), RunPast(q, facing, forward: false, enough));
        if (width >= enough) return width;

        return width + MathF.Min(RunPast(p, k, forward: false, enough), RunPast(q, facingEnd, forward: true, enough));
    }

    /// <summary>
    /// The width in plan of the opening on a building's floor that polygon <paramref name="p"/>'s edge <paramref name="k"/> is part of, counted up
    /// to <paramref name="enough"/>: the straight distance between the ends of the row of portal edges it lies in, bends and all. A flight of stairs
    /// that stands at an angle to the cells meets its landing over such a row, each edge shorter than the flight is wide. The row goes on only
    /// between vertices within <paramref name="climb"/> of <paramref name="floors"/> (building floors), and an edge with a wall at both ends keeps
    /// its own length. 0 for an edge off them: on terrain and map features a bent row stands where the original's faces only touch
    /// (docs/game/pathfinding.md, "Portal rows on building floors").
    /// </summary>
    public float RowWidth(int p, int k, float enough, NavSurfaces floors, float climb)
    {
        var poly = polygons[p];
        int end = (k + 1) % poly.Length;
        var from = Flat(vertices[poly[k]]);
        var to = Flat(vertices[poly[end]]);
        if (!OnFloor(vertices[poly[k]], floors, climb) || !OnFloor(vertices[poly[end]], floors, climb)) return 0;

        float width = Vector2.Distance(from, to);
        int q = neighbours[p][k];
        if (width >= enough || q < 0 || FacingEdge(q, p, vertices[poly[end]]) is not (>= 0 and var facing)) return width;

        // The facing polygon winds the same way, so its edge runs back: the row's other end is walked along that polygon's outline.
        var farTo = RowEnd(p, end, from, from, enough, floors, climb);
        var farFrom = RowEnd(q, (facing + 1) % polygons[q].Length, to, farTo, enough, floors, climb);
        return MathF.Max(width, Vector2.Distance(farFrom, farTo));
    }

    /// <summary>
    /// Whether <paramref name="vertex"/> stands on or beside one of <paramref name="floors"/>, within <paramref name="climb"/> of its height.
    /// </summary>
    static bool OnFloor(Vector3 vertex, NavSurfaces floors, float climb) => floors.TryNear(vertex.X, vertex.Z, vertex.Y, climb, out _);

    /// <summary>
    /// The edge of polygon <paramref name="q"/> that leads into <paramref name="p"/> and starts at <paramref name="start"/> in plan; -1 for none.
    /// </summary>
    int FacingEdge(int q, int p, Vector3 start)
    {
        var poly = polygons[q];
        for (int f = 0; f < poly.Length; f++)
        {
            if (neighbours[q][f] == p && SameXz(vertices[poly[f]], start)) return f;
        }

        return -1;
    }

    /// <summary>
    /// The length of the portal edges that go straight on past <paramref name="polygon"/>'s vertex <paramref name="corner"/>, the end of one of
    /// its edges, on the polygon's side of that edge: walked along its outline (<paramref name="forward"/>) or against it, turning round each
    /// vertex through the polygons there until an edge lies on the line or has no polygon behind it (a wall). Counted up to
    /// <paramref name="enough"/>.
    /// </summary>
    float RunPast(int polygon, int corner, bool forward, float enough)
    {
        var poly = polygons[polygon];
        var pivot = Flat(vertices[poly[corner]]);
        var heading = Vector2.Normalize(pivot - Flat(vertices[poly[Step(poly, corner, !forward)]]));
        float run = 0;

        for (int step = 0; step < MaxSteps && run < enough; step++)
        {
            poly = polygons[polygon];
            int far = Step(poly, corner, forward);
            int behind = neighbours[polygon][forward ? corner : far];
            if (behind < 0) break;

            var farPoint = Flat(vertices[poly[far]]);
            if (Straight(pivot, heading, farPoint))
            {
                run += Vector2.Distance(pivot, farPoint);
                (pivot, corner) = (farPoint, far);
                continue;
            }

            // Round the vertex into the polygon behind the edge.
            corner = CornerAt(behind, vertices[poly[corner]]);
            if (corner < 0) break;

            polygon = behind;
        }

        return run;
    }

    /// <summary>
    /// Where the row of portal edges ends that goes on past <paramref name="polygon"/>'s vertex <paramref name="corner"/>, reached along its
    /// outline from <paramref name="previous"/>: at every vertex with polygons all round it the row takes the edge that turns least, and it ends at
    /// a vertex on a wall, where every edge would turn back, off the building floors, or <paramref name="enough"/> away from
    /// <paramref name="other"/>, its other end.
    /// </summary>
    Vector2 RowEnd(int polygon, int corner, Vector2 previous, Vector2 other, float enough, NavSurfaces floors, float climb)
    {
        var at = Flat(vertices[polygons[polygon][corner]]);
        for (int step = 0; step < MaxSteps && Vector2.DistanceSquared(at, other) < enough * enough; step++)
        {
            if (!NextEdge(ref polygon, ref corner, previous)) break;

            var next = vertices[polygons[polygon][corner]];
            if (!OnFloor(next, floors, climb)) break;

            (previous, at) = (at, Flat(next));
        }

        return at;
    }

    /// <summary>
    /// Turns round <paramref name="polygon"/>'s vertex <paramref name="corner"/> from the edge that came from <paramref name="previous"/> back to
    /// it, and takes the edge that turns least: its polygon and the corner at its far end. False when there is a wall at the vertex or no edge goes
    /// on.
    /// </summary>
    bool NextEdge(ref int polygon, ref int corner, Vector2 previous)
    {
        var pivot = vertices[polygons[polygon][corner]];
        var heading = Vector2.Normalize(Flat(pivot) - previous);
        (int around, int here) = (polygon, corner);
        (int Polygon, int Corner, float Along) best = (-1, -1, 0);
        for (int turn = 0; turn < MaxSteps; turn++)
        {
            var poly = polygons[around];
            int far = (here + 1) % poly.Length;
            var farPoint = Flat(vertices[poly[far]]);
            if (farPoint == previous)
            {
                if (best.Polygon < 0) return false;

                (polygon, corner) = (best.Polygon, best.Corner);
                return true;
            }

            int behind = neighbours[around][here];
            if (behind < 0) return false;

            float along = Vector2.Dot(Vector2.Normalize(farPoint - Flat(pivot)), heading);
            if (along > best.Along) best = (around, far, along);
            here = CornerAt(behind, pivot);
            if (here < 0) return false;

            around = behind;
        }

        return false;
    }

    /// <summary>
    /// The corner after <paramref name="corner"/> along the polygon's outline (<paramref name="forward"/>) or the one before it.
    /// </summary>
    static int Step(int[] poly, int corner, bool forward) => (corner + (forward ? 1 : poly.Length - 1)) % poly.Length;

    /// <summary>
    /// Whether <paramref name="point"/> lies ahead of <paramref name="pivot"/> on the line through it along <paramref name="heading"/>.
    /// </summary>
    static bool Straight(Vector2 pivot, Vector2 heading, Vector2 point)
    {
        var to = point - pivot;
        return Vector2.Dot(to, heading) > 0 && MathF.Abs(heading.X * to.Y - heading.Y * to.X) <= StraightSlack;
    }

    /// <summary>
    /// The corner of <paramref name="polygon"/> at <paramref name="at"/> in plan (an inner seam's two sides keep their own vertices); -1 for none.
    /// </summary>
    int CornerAt(int polygon, Vector3 at)
    {
        var poly = polygons[polygon];
        for (int c = 0; c < poly.Length; c++)
        {
            if (SameXz(vertices[poly[c]], at)) return c;
        }

        return -1;
    }

    /// <summary>
    /// Whether two points share X and Z.
    /// </summary>
    static bool SameXz(Vector3 a, Vector3 b) => a.X == b.X && a.Z == b.Z;

    /// <summary>
    /// A point's X and Z.
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
}
