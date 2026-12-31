using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The leader's search: a new route, or the next stretch of the one it is on.
/// </summary>
sealed class LeadPlan : RoutePlan
{
    /// <summary>
    /// The path to lead round the known snags instead of searching for a new one; null: search.
    /// </summary>
    public PathResult? Round { get; init; }

    /// <summary>
    /// How near a spot that blocks the way the front settles for a way that is partly a guess (<see cref="BlockedWay"/>).
    /// </summary>
    public float NearBy { get; init; }

    /// <summary>
    /// The route the group is on, when it is planned again though nothing blocks it; null: any new one is taken.
    /// </summary>
    public PathResult? Current { get; init; }

    /// <summary>
    /// With a stretch: the rough part of the way it is on; null: it has none, or it is a road.
    /// </summary>
    public Vector3[]? Rough { get; init; }

    /// <summary>
    /// Whether this asks for a stretch of the way only: a point of it out of reach says nothing of the goal.
    /// </summary>
    public bool Stretch { get; init; }

    /// <summary>
    /// Where the other members stand.
    /// </summary>
    public required Vector3[] Others { get; init; }

    /// <inheritdoc/>
    public override PathResult? Run(PathRequest r)
    {
        Leads = true;
        if (Round is { } path)
        {
            // From where it stands, not where the old path began.
            var refined = Needs.Refine(Nav, path, NavAdapter.AgentFor(Needs.Radii[0], Needs.Water, 0));
            if (!Needs.Stopped(refined, Needs.Radii[0])) return refined;

            // No way round it to the same place: another way may do without that place.
            if (!Needs.Rules.SmarterRoutes) return Needs.Route(Nav, r, roads: true) ?? refined;

            var other = BlockedWay.Past(Nav, Needs, refined, r, NearBy) ?? Needs.Route(Nav, r, roads: true);
            if (ReferenceEquals(other, refined)) return refined;

            // A way known all the way to the goal is not given up for one that is partly a guess: the spot was only stepped on by a ghost so far.
            bool guess = !refined.IsProvisional && other is { IsProvisional: true };
            return guess ? refined : other ?? refined;
        }

        // The rough way past the stretch asked for runs into a wall on the map by now: the whole way is asked for next, instead of walking up to it.
        if (Rough is { } rough && Needs.Memory.Shut(Nav, rough, Needs.Radii[0], out _))
        {
            Leads = false;
            return PathResult.NotFound;
        }

        if (Needs.Route(Nav, r, roads: true, Current, Stretch) is { } route) return route;

        // No way from here. When another member has one, this one is cut off and another leads; when none has, the ordinary answer stands.
        Leads = false;
        if (Stretch) return null;
        if (GoesOn) return PathResult.GoOn;

        var agent = NavAdapter.AgentFor(Needs.Radii[^1], Needs.Water, 0);
        NavKeyRange[] ground = [];
        foreach (var other in Others)
        {
            // Someone on ground a search has just covered without getting there gets no further.
            if (ground.Length > 0 && Nav.InOneSearch(other, r.To) && Nav.World.TryFindPolygon(other, NavQuery.StartSnap, out var face, out _) && NavKeyRange.Contains(ground, face.Key)) continue;
            if (Nav.FindPath(other, r.To, agent) is { Found: true, IsDeadEnd: false }) return ByItself(r);

            ground = Nav.InOneSearch(other, r.To) && NavQuery.LastSearchExhaustive ? NavQuery.LastSearchReachedRanges() : [];
        }

        return null;
    }
}
