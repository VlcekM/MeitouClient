using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// What to do about a spot on the way that nobody gets past and that has no way round it to the same place: the search for another way starts at the
/// spot, so what was good of the way so far stays.
/// </summary>
static class BlockedWay
{
    /// <summary>
    /// How far before the spot the other way is joined, and how near two ways run to count as the same.
    /// </summary>
    const float Before = 30, Same = 40;

    /// <summary>
    /// How near the spot the group settles for a way that is partly a guess.
    /// </summary>
    const float Near = 150;

    /// <summary>
    /// The same for a front of this speed: half a second more, for the search.
    /// </summary>
    public static float NearFor(float speed, NavmeshWalkability nav) => Near + speed * nav.GameSpeed * 0.5f;

    /// <summary>
    /// The way on: the present one up to where a way forward leaves it; or straight to the nearest place of a way back and on along it, when that is
    /// known all the way or the spot is near; else the present one, until more ground is loaded. Null: none, and the spot is near.
    /// </summary>
    /// <param name="way">The present way from where the front stands, its detailed part led past the spot.</param>
    /// <param name="nearBy">How near the spot counts as near.</param>
    public static PathResult? Past(NavmeshWalkability nav, RouteNeeds needs, PathResult way, PathRequest r, float nearBy)
    {
        float size = needs.Radii[0];
        if (Spot(needs, way, size) is not { } along) return way;

        float stop = MathF.Max(0, along - Before - size);
        bool near = along <= nearBy;
        var (at, _) = Along(way.Points, stop);
        var other = needs.Route(nav, r with { From = at, RoadWaypoints = null, RoadStartIndex = 0 }, roads: true);
        if (other is not null && needs.Stopped(other, size)) other = null;
        if (other is null) return near ? null : way;

        // How far back along the present way it runs before it leaves it.
        float back = stop;
        int from = 1;
        var place = at;
        for (float d = stop; d >= 0; d -= Same / 2)
        {
            var (p, _) = Along(way.Points, d);
            if (Nearest(other.Points, p, from, out var on, out float far) is var i && far > Same) break;

            (back, from, place) = (d, i, on);
        }

        if (back > Same)
        {
            var (_, last) = Along(way.Points, back);
            return Joined([.. way.Points.Take(last), place], other, from);
        }

        // It leads back past the front.
        if (other.IsProvisional && !near) return way;

        var here = way.Points[0];
        int next = Nearest(other.Points, here, 1, out var nearest, out _);
        var head = nav.Exact(new NavQuery(nav.World, nav.Doors), here, nearest, NavAdapter.AgentFor(size, needs.Water, 0));
        return head.Found && RoutePlan.Meets(head.Points[^1], nearest) ? Joined(head.Points, other, next) : needs.Route(nav, r, roads: true);
    }

    /// <summary>
    /// How far along the detailed part of a way the first spot is that stops a walker of this size; null: none does.
    /// </summary>
    static float? Spot(RouteNeeds needs, PathResult way, float size) => First(needs.Snags, way, size)?.Along;

    /// <summary>
    /// The first spot on the detailed part of the front's way that stops the largest member; null: none.
    /// </summary>
    public static (float Along, Vector3 At)? Ahead(RouteGroup group, PathResult way) => First(group.Snags, way, group.Largest);

    /// <summary>
    /// The first spot along the detailed part of <paramref name="way"/> matching any snag for <paramref name="size"/>; null: none.
    /// </summary>
    static (float Along, Vector3 At)? First(IReadOnlyList<Snag> snags, PathResult way, float size)
    {
        int exact = Math.Min(way.Exact, way.Points.Count);
        float reach = MathF.Max(size, 6) + 4, along = 0;
        for (int i = 1; i < exact; i++)
        {
            var (a, b) = (way.Points[i - 1], way.Points[i]);
            float length = Vector3.Distance(a, b), first = float.MaxValue;
            var at = b;
            foreach (var s in snags)
                if (s.Radius <= size && RouteNeeds.Passes([a, b], 2, s.At, reach))
                {
                    SharedWay.SegmentDistance(new(s.At.X, s.At.Z), new(a.X, a.Z), new(b.X, b.Z), out float t);
                    if (t * length < first) (first, at) = (t * length, s.At);
                }

            if (first < float.MaxValue) return (along + first, at);

            along += length;
        }

        return null;
    }

    /// <summary>
    /// The place this far along a way, and the number of the point after it.
    /// </summary>
    static (Vector3 At, int Next) Along(IReadOnlyList<Vector3> way, float along)
    {
        for (int i = 1; i < way.Count; i++)
        {
            float length = Vector3.Distance(way[i - 1], way[i]);
            if (along <= length) return (length > 0 ? Vector3.Lerp(way[i - 1], way[i], along / length) : way[i], i);

            along -= length;
        }

        return (way[^1], way.Count - 1);
    }

    /// <summary>
    /// The place of a way nearest a point, from a leg on, and the number of the point after it.
    /// </summary>
    static int Nearest(IReadOnlyList<Vector3> way, Vector3 p, int from, out Vector3 at, out float distance)
    {
        (at, distance, int best) = (way[^1], float.MaxValue, way.Count - 1);
        for (int i = from; i < way.Count; i++)
        {
            SharedWay.SegmentDistance(new(p.X, p.Z), new(way[i - 1].X, way[i - 1].Z), new(way[i].X, way[i].Z), out float t);
            var on = Vector3.Lerp(way[i - 1], way[i], t);
            if (Vector3.Distance(on, p) is var d && d < distance) (at, distance, best) = (on, d, i);
        }

        return best;
    }

    /// <summary>
    /// The rest of a way from one of its points on, behind a new beginning in detail.
    /// </summary>
    static PathResult Joined(IReadOnlyList<Vector3> head, PathResult rest, int from)
    {
        int moved = head.Count - from;
        return rest with
        {
            Points = [.. head, .. rest.Points.Skip(from)],
            Exact = rest.IsProvisional ? Math.Max(head.Count, rest.Exact + moved) : int.MaxValue,
            RoadStopCursors = rest.RoadStopCursors is { } stops ? [.. stops.Select(s => Math.Max(0, Math.Max(head.Count - 2, s + moved)))] : null,
        };
    }
}
