using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// One request's work on a path thread. Holds copies only, never the world's live state.
/// </summary>
abstract class RoutePlan
{
    /// <summary>
    /// The map searched on.
    /// </summary>
    public required NavmeshWalkability Nav { get; init; }

    /// <summary>
    /// What a shared route has to suit.
    /// </summary>
    public required RouteNeeds Needs { get; init; }

    /// <summary>
    /// The character's path when the request was sent, to tell whether its answer was taken.
    /// </summary>
    public required Vector3[]? Before { get; init; }

    /// <summary>
    /// Whether the member is walking along a way to this goal that nothing stopped it on: it goes on when a search from where it stands finds none,
    /// since the group still has its route and the check ahead tests it.
    /// </summary>
    public bool GoesOn { get; init; }

    /// <summary>
    /// Set by the path thread before its answer: the answer is a new route for the whole group.
    /// </summary>
    public volatile bool Leads;

    /// <summary>
    /// Set by the path thread before its answer: nothing leads this member to the goal, so it goes as near as it can by itself.
    /// </summary>
    public volatile bool Alone;

    /// <summary>
    /// The path; null: the ordinary search answers.
    /// </summary>
    public abstract PathResult? Run(PathRequest r);

    /// <summary>
    /// The member's way by itself when it can't join the others: its own route, or the nearest it can get.
    /// </summary>
    protected PathResult? ByItself(PathRequest r)
    {
        Alone = true;
        var own = NavAdapter.AgentFor(r.Radius, r.Water, r.RoadPreference);
        if (Nav.FindPath(r.From, r.To, own) is { Found: true } solo) return solo;

        var near = new NavQuery(Nav.World, Nav.Doors).FindPathToward(r.From, r.To, own);
        return near.Found ? Nav.FromWalker(r.From, near) : null;
    }

    /// <summary>
    /// Whether two points are the same place on the same floor.
    /// </summary>
    internal static bool Meets(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new(a.X, a.Z), new(b.X, b.Z)) <= 1 && MathF.Abs(a.Y - b.Y) < 20;
}
