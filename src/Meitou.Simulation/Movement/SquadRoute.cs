using System.Numerics;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement.GroupTravel;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement;

/// <summary>
/// One ground click. The first request in simulation order sets the route, whichever path worker answers first.
/// </summary>
internal sealed class SquadRoute
{
    /// <summary>
    /// Nearby starts and scattered goals only. Leave short adjustments to individual pathfinding.
    /// </summary>
    const float StartReach = 200, GoalReach = 80;

    /// <summary>
    /// The surface shared by the walkers.
    /// </summary>
    readonly NavmeshWalkability _nav;

    /// <summary>
    /// Clearance and water costs for the whole party.
    /// </summary>
    readonly NavAgent _agent;

    /// <summary>
    /// Start and goal of the reference walk.
    /// </summary>
    Vector3 _from, _to;

    /// <summary>
    /// One search on a path worker. Only the serial submission step sets it.
    /// </summary>
    Lazy<PathResult>? _path;

    /// <summary>
    /// Mesh and door state at submission. A later walker on changed ground searches afresh.
    /// </summary>
    NavWorld? _world;

    /// <summary>
    /// The door version paired with the mesh.
    /// </summary>
    int _doors;

    /// <summary>
    /// A seat-unique pace key, distinct from any explicit speed group.
    /// </summary>
    internal int RunGroup { get; }

    /// <summary>
    /// The groups that share a route for the whole trip, made as the walkers ask for their paths (<see cref="GroupRoutes"/>); null: only the first
    /// path is shared.
    /// </summary>
    internal List<RouteGroup>? Groups { get; private init; }

    /// <summary>
    /// The work of one request of such a group, which this only carries to its path thread; null: this is a click's own route.
    /// </summary>
    RoutePlan? Plan { get; init; }

    /// <summary>
    /// A route for one selection.
    /// </summary>
    SquadRoute(NavmeshWalkability nav, NavAgent agent, int runGroup)
    {
        _nav = nav;
        _agent = agent;
        RunGroup = runGroup;
    }

    /// <summary>
    /// Plan for the widest walker and the most costly crossing at each depth.
    /// </summary>
    internal static SquadRoute? For(World world, List<int> slots, PlayerSeat owner)
    {
        if (slots.Count < 2 || NavmeshWalkability.Of(world.Walkability) is not { } nav) return null;

        float radius = 0;
        WaterCost cost = default;
        foreach (int slot in slots)
        {
            var cold = world.Characters.Cold(slot)!;
            radius = MathF.Max(radius, CombatSteering.Radius(cold));
            var water = WaterCost.Of(cold);
            if (!water.IsSet) water = NavAgent.Human.Water;

            cost = new(MathF.Max(cost.Shallow, water.Shallow), MathF.Max(cost.Waist, water.Waist), MathF.Max(cost.Deep, water.Deep));
        }

        return new SquadRoute(nav, NavAdapter.AgentFor(radius, cost, 0), owner.TakeSpeedGroup()) { Groups = GroupRoutes.Shares(world) ? [] : null };
    }

    /// <summary>
    /// Carries <paramref name="plan"/> to the path thread that takes its request.
    /// </summary>
    internal static SquadRoute Carrying(RoutePlan plan) => new(plan.Nav, NavAgent.Human, -1) { Plan = plan };

    /// <summary>
    /// Establish the common endpoints before a worker can take the request.
    /// </summary>
    internal bool Register(Vector3 from, Vector3 to, float preference)
    {
        if (Vector3.DistanceSquared(from, to) < StartReach * StartReach) return false;

        if (_path is null)
        {
            _from = from;
            _to = to;
            _world = _nav.World;
            _doors = _nav.Doors.Version;
            _path = new Lazy<PathResult>(() => _nav.FindPath(from, to, _agent with { RoadPreference = preference }));
        }

        return Vector3.DistanceSquared(from, _from) <= StartReach * StartReach && Vector3.DistanceSquared(to, _to) <= GoalReach * GoalReach;
    }

    /// <summary>
    /// The plan it carries failed with an error.
    /// </summary>
    internal void Failed()
    {
        // The ordinary search answers for the plan now. A leader's answer is still everybody's route; anybody else is on a way of its own.
        if (Plan is FollowPlan follow) (follow.Own, follow.Leads) = (true, false);
    }

    /// <summary>
    /// Use the shared turns when reachable. Null lets the worker run the ordinary search, including squeeze and unreachable-goal handling.
    /// </summary>
    internal PathResult? PathFor(PathRequest request)
    {
        if (Plan is { } plan) return plan.Run(request);
        if (_world != _nav.World || _doors != _nav.Doors.Version || request.Radius > _agent.Radius) return null;

        var path = _path!.Value;
        if (!path.Found || path.IsDeadEnd || _world != _nav.World || _doors != _nav.Doors.Version) return null;
        if (request.From == _from && request.To == _to) return path;

        var agent = NavAdapter.AgentFor(request.Radius, request.Water, request.RoadPreference);
        if (path.RoadWaypoints is { Length: > 1 } stops)
        {
            // The exit proof and final stop belong to the reference walker's goal.
            var own = (RoadWaypoint[])stops.Clone();
            own[^1] = new(request.To, 0);

            return _nav.ContinueRoad(request.From, request.To, own, 0, default, agent);
        }

        if (path.Points.Count < 3 || path.Exact < 2) return null;

        return Connect(new NavQuery(_world, _nav.Doors), agent, request, path);
    }

    /// <summary>
    /// Reach the first turn and leave at the last one on the walker's own mesh paths. A provisional tail is refined as its zones load.
    /// </summary>
    PathResult? Connect(NavQuery query, NavAgent agent, PathRequest request, PathResult path)
    {
        var points = path.Points;
        var start = _nav.Exact(query, request.From, points[1], agent);
        if (!start.Found || !Meets(start.Points[^1], points[1])) return null;

        var joined = new List<Vector3>(start.Points);
        for (int i = 2; i < points.Count - 1; i++) joined.Add(points[i]);

        if (path.IsProvisional)
        {
            joined.Add(request.To);

            return new PathResult(joined) { Exact = path.Exact + start.Points.Count - 2 };
        }

        var end = _nav.Exact(query, points[^2], request.To, agent, skipClosedDoorStart: true);
        if (!end.Found || !Meets(end.Points[0], points[^2]) || !Meets(end.Points[^1], request.To)) return null;

        for (int i = 1; i < end.Points.Count; i++) joined.Add(end.Points[i]);

        return new PathResult(joined);
    }

    /// <summary>
    /// Reject a connector snapped to another surface. Allow a small difference in sampled ground height.
    /// </summary>
    static bool Meets(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) <= 1;
}
