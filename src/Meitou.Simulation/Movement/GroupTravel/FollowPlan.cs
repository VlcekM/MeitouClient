using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// A follower's way onto the shared route and off its last turn to its own spot. When there is no way onto the route the member is truly cut off:
/// the group gets a new route from where it stands.
/// </summary>
sealed class FollowPlan : RoutePlan
{
    /// <summary>
    /// How many places on the route a far way round is tried to.
    /// </summary>
    const int FarTries = 6;

    /// <summary>
    /// The shared route.
    /// </summary>
    public required SharedWay Way { get; init; }

    /// <summary>
    /// Whether a new route found from here is for the whole group. Not right after another such route: two parts of a group on either side of a door
    /// that shut would each send the other round in turn. Such a member takes its own way.
    /// </summary>
    public bool MayLead { get; init; }

    /// <summary>
    /// How many route points to pass over when joining: the last tries to get onto it here were stopped.
    /// </summary>
    public int Skip { get; init; }

    /// <summary>
    /// Spots that stopped this member before, on ways it does not try again.
    /// </summary>
    public Vector3[] Avoid { get; init; } = [];

    /// <summary>
    /// The way it is on, kept when it still can't get onto the shared route; null: it needs a new one then.
    /// </summary>
    public PathResult? Otherwise { get; init; }

    /// <summary>
    /// Set by the path thread before its answer: the answer is a way of its own, not along the shared route.
    /// </summary>
    public volatile bool Own;

    /// <inheritdoc/>
    public override PathResult? Run(PathRequest r)
    {
        // The group's costs, not the member's own: a better or worse swimmer keeps to the same side of a river as the rest.
        var agent = NavAdapter.AgentFor(r.Radius, Needs.Water, 0);
        var query = new NavQuery(Nav.World, Nav.Doors);
        PathResult? best = null;
        float shortest = float.MaxValue;
        foreach (var (leg, on, distance) in Way.NearestLegs(r.From, 4))
        {
            // One that already joins it nearby is not improved on by a leg far off.
            if (best is not null && distance > 600) break;
            if (Join(query, agent, r, Math.Min(leg + Skip, Way.Points.Length - 1), on, distance) is not { } path || GivenUp(path, r)) continue;

            float length = SharedWay.Length(path.Points);
            if (length < shortest) (best, shortest) = (path, length);
        }

        if (best is not null) return best;
        if (FarJoin(query, agent, r) is { } far && !GivenUp(far, r)) return far;
        if (Otherwise is not null)
        {
            Own = true;
            return Otherwise;
        }

        if (Needs.Route(Nav, r, roads: false) is { } route)
        {
            Leads = MayLead && !GivenUp(route, r);
            Own = !Leads;
            return route;
        }

        return ByItself(r);
    }

    /// <summary>
    /// Whether a way goes through a spot that stopped this member before. The walker may still stand a body's radius from one.
    /// </summary>
    bool GivenUp(PathResult path, PathRequest r)
    {
        int exact = Math.Min(path.Exact, path.Points.Count);
        return Avoid.Any(spot => RouteNeeds.Passes(path.Points, exact, spot, r.Radius * 0.8f));
    }

    /// <summary>
    /// Whether a way keeps to the leg it joins: nowhere much farther from it than the member stands now or its own spot lies. One past the other side
    /// of a wall or lake does not.
    /// </summary>
    static bool Beside(IReadOnlyList<Vector3> way, Vector3 on, Vector3 target, float distance)
    {
        float most = distance + 60;
        foreach (var p in way)
            if (SharedWay.SegmentDistance(new(p.X, p.Z), new(on.X, on.Z), new(target.X, target.Z), out _) > most) return false;

        return true;
    }

    /// <summary>
    /// The shortest walk to any part of the route's detailed stretch, however far round, then along it.
    /// </summary>
    PathResult? FarJoin(NavQuery query, NavAgent agent, PathRequest r)
    {
        int end = Math.Min(Way.Exact, Way.Points.Length) - 1;
        PathResult? best = null;
        int joins = 0;
        float shortest = float.MaxValue;
        for (int k = 0, before = -1; k < FarTries && end > 0; k++)
        {
            int leg = end * k / (FarTries - 1);
            if (leg == before) continue;

            before = leg;
            var target = leg == Way.Points.Length - 1 ? r.To : Way.Points[leg];
            var way = Nav.Exact(query, r.From, target, agent);
            if (!way.Found || !Meets(way.Points[^1], target)) continue;

            float length = SharedWay.Length(way.Points);
            if (length < shortest) (best, shortest, joins) = (way, length, leg);
        }

        return best is null ? null : Along(query, agent, r, [.. best.Points], joins);
    }

    /// <summary>
    /// The way onto the route by its leg that ends at point <paramref name="leg"/>, nearest at <paramref name="on"/>; null: there is none near.
    /// </summary>
    PathResult? Join(NavQuery query, NavAgent agent, PathRequest r, int leg, Vector3 on, float distance)
    {
        var points = Way.Points;
        int last = points.Length - 1;

        // Everything ahead is still the rough guess: follow it from here; its detailed part comes with the leader's next stretch.
        if (leg >= Way.Exact) return new PathResult([r.From, .. points[leg..last], r.To]) { Exact = 1 };

        var target = leg == last ? r.To : points[leg];
        var way = Nav.Exact(query, r.From, target, agent);
        List<Vector3> joined;
        if (way.Found && Meets(way.Points[^1], target) && Beside(way.Points, on, target, distance))
            joined = [.. way.Points];
        else
        {
            // Something stands between it and that point: walk to the route first, then along it.
            var step = Nav.Exact(query, r.From, on, agent);
            if (!step.Found || !Meets(step.Points[^1], on) || SharedWay.Length(step.Points) > distance * 3 + 200) return null;

            var rest = Nav.Exact(query, step.Points[^1], target, agent);
            if (!rest.Found || !Meets(rest.Points[^1], target) || !Beside(rest.Points, on, target, 60)) return null;

            joined = [.. step.Points, .. rest.Points.Skip(1)];
        }

        return Along(query, agent, r, joined, leg);
    }

    /// <summary>
    /// A way that has reached route point <paramref name="leg"/>, led on along the route to the member's own spot.
    /// </summary>
    PathResult? Along(NavQuery query, NavAgent agent, PathRequest r, List<Vector3> joined, int leg)
    {
        var points = Way.Points;
        int last = points.Length - 1;
        if (leg == last) return new PathResult(joined);

        if (Way.IsProvisional)
        {
            for (int i = leg + 1; i < last; i++) joined.Add(points[i]);
            joined.Add(r.To);
            return new PathResult(joined) { Exact = joined.Count - (points.Length - Way.Exact) };
        }

        for (int i = leg + 1; i < last; i++) joined.Add(points[i]);
        var end = Nav.Exact(query, joined[^1], r.To, agent, skipClosedDoorStart: true);
        if (!end.Found) return null;

        joined.AddRange(end.Points.Skip(1));
        return new PathResult(joined);
    }
}
