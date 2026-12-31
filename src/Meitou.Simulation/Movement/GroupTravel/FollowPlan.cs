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
    /// The member was stopped on the rough part of the way more than once: the guess there is wrong, and joining it again would hand out the same
    /// one for ever. The whole way is planned anew from where it stands.
    /// </summary>
    public bool GuessFailed { get; init; }

    /// <summary>
    /// Above 0: still held up past the ordinary tries, for the how manyth time. Off the navmesh, no path can lead it out then (<see cref="ClimbDown"/>).
    /// </summary>
    public int Climb { get; init; }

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
        bool smart = Needs.Rules.SmarterRoutes;
        if (smart && Climb > 0 && ClimbDown(query, agent, r) is { } down) return down;

        PathResult? best = null;
        float shortest = float.MaxValue;
        foreach (var (leg, on, distance) in GuessFailed ? [] : Way.NearestLegs(r.From, 4))
        {
            // One that already joins it nearby is not improved on by a leg far off.
            if (best is not null && distance > 600) break;
            if (Join(query, agent, r, Math.Min(leg + Skip, Way.Points.Length - 1), on, distance) is not { } path || GivenUp(path, r)) continue;

            float length = SharedWay.Length(path.Points);
            if (length < shortest) (best, shortest) = (path, length);
        }

        // The shared route may go through water that this member's own search would walk far round.
        if (best is null && Needs.MaySwim)
        {
            var swimmer = NavAdapter.AgentFor(r.Radius, RouteNeeds.FreeWater, 0);
            foreach (var (leg, on, distance) in GuessFailed ? [] : Way.NearestLegs(r.From, 1))
                if (Join(query, swimmer, r, Math.Min(leg + Skip, Way.Points.Length - 1), on, distance) is { } path && !GivenUp(path, r)) best = path;
        }

        if (best is not null) return best;
        if (!GuessFailed && FarJoin(query, agent, r) is { } far && !GivenUp(far, r)) return far;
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

        // A squad ordered off while on a rock or a cliff's top: whoever finds no way from there goes after the ones who do.
        return (smart ? ClimbDown(query, agent, r) ?? StepOff(query, agent, r) : null) ?? (GoesOn ? PathResult.GoOn : ByItself(r));
    }

    /// <summary>
    /// The largest piece of ground, in polygons, that counts as a spot somebody only stepped onto by chance.
    /// </summary>
    const int SpotPolygons = 200;

    /// <summary>
    /// For a member on a small spot that the navmesh cuts off from the ground around it, at the foot of a cliff say: straight over to the nearest
    /// place of the route close by, then along it. It walked onto the spot, so it mostly walks off it too. Null: the ground it is on goes on.
    /// </summary>
    PathResult? StepOff(NavQuery query, NavAgent agent, PathRequest r)
    {
        if (Nav.Exact(query, r.From, r.To, agent).Found || !NavQuery.LastSearchExhaustive) return null;

        var spot = NavQuery.LastSearchReachedRanges();
        return spot.Sum(s => s.Length) <= SpotPolygons ? Over(query, agent, r, SpotReach, spot) : null;
    }

    /// <summary>
    /// How far (units) over the ground a member goes from such a spot to the route.
    /// </summary>
    const float SpotReach = 200;

    /// <summary>
    /// For a member off the navmesh (on ground too steep for it), which no path leads off: straight over the ground to a place on the route close by,
    /// each time another one, then along the route. Null: it is on the mesh, or the route is not near.
    /// </summary>
    PathResult? ClimbDown(NavQuery query, NavAgent agent, PathRequest r)
    {
        return NavmeshWalkability.IsOnMesh(query.World, r.From) ? null : Over(query, agent, r, 600, []);
    }

    /// <summary>
    /// Straight over the ground to a place on the route within <paramref name="reach"/> that does not lie on <paramref name="spot"/>, then along it.
    /// </summary>
    PathResult? Over(NavQuery query, NavAgent agent, PathRequest r, float reach, NavKeyRange[] spot)
    {
        const float apart = 40;
        var from = new Vector2(r.From.X, r.From.Z);
        var places = new List<(float Distance, int Leg, Vector3 At)>();
        int end = Math.Min(Way.Exact, Way.Points.Length);
        for (int i = 1; i < end; i++)
        {
            var (a, b) = (Way.Points[i - 1], Way.Points[i]);
            if (SharedWay.SegmentDistance(from, new(a.X, a.Z), new(b.X, b.Z), out _) > reach) continue;

            float leg = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            for (float d = MathF.Min(apart, leg); ; d = MathF.Min(d + apart, leg))
            {
                var at = Vector3.Lerp(a, b, leg > 0 ? d / leg : 1);
                at.Y = Nav.TerrainHeight(at.X, at.Z);
                float distance = Vector2.Distance(from, new(at.X, at.Z));
                if (distance > 1 && distance <= reach && NavmeshWalkability.IsOnMesh(query.World, at) && !OnSpot(at)) places.Add((distance, i, at));
                if (d >= leg) break;
            }
        }

        if (places.Count == 0) return null;

        places.Sort((x, y) => x.Distance.CompareTo(y.Distance));
        var (_, to, place) = places[Climb % places.Count];
        return Along(query, agent, r, [r.From, place, to == Way.Points.Length - 1 ? r.To : Way.Points[to]], to);

        bool OnSpot(Vector3 at) => spot.Length > 0 && query.World.TryFindPolygon(at, NavQuery.StartSnap, out var face, out _) && NavKeyRange.Contains(spot, face.Key);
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
