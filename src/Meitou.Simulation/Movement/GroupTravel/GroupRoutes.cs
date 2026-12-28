using System.Numerics;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// One move order's members who start near each other share one route for the whole trip (docs/game/group-travel.md). One of them (the leader)
/// searches and extends it with the ordinary long-route rules; the others only search their way onto it and off its last turn. A member who finds
/// no way onto the route gets a new one searched from where it stands, and everybody moves onto that. Runs on the serial steps of a tick.
/// </summary>
sealed class GroupRoutes(PathService paths)
{
    /// <summary>
    /// How near each other members start, and how near their goals lie, to share a route.
    /// </summary>
    const float StartReach = 200, GoalReach = 80;

    /// <summary>
    /// The groups with a member still on the trip.
    /// </summary>
    readonly List<RouteGroup> _groups = [];

    /// <summary>
    /// Last tick's ghost positions and radii, published for the render thread's debug overlay.
    /// </summary>
    volatile (Vector3 At, float Radius)[] _ghostSnapshot = [];

    /// <summary>
    /// The groups under way.
    /// </summary>
    internal IReadOnlyList<RouteGroup> Groups => _groups;

    /// <summary>
    /// Last tick's ghost positions and radii (safe to read from the render thread).
    /// </summary>
    internal (Vector3 At, float Radius)[] GhostsSnapshot => _ghostSnapshot;

    /// <summary>
    /// Whether routes are shared in <paramref name="world"/>. Not on a server, whose players' own machines propose routes.
    /// </summary>
    internal static bool Shares(World world) => world.GroupTravel.SharedRoutes && world.Settings.Server is null;

    #region The tick

    /// <summary>
    /// Takes over a member's wish for a path. False: the character travels by itself, or opens a locked door on its way first, and gets the
    /// ordinary search.
    /// </summary>
    public bool TakesOver(World world, int slot, ref CharacterHot next, CharacterCold cold) =>
        !AtDoor(cold) && GroupOf(world, slot, next, cold) is { } group && RouteRequests.Ask(paths, world, group, slot, ref next, cold);

    /// <summary>
    /// Reads what became of the groups' requests, after the characters took their answers.
    /// </summary>
    public void TakeAnswers(World world)
    {
        for (int g = _groups.Count - 1; g >= 0; g--)
            if (!RouteAnswers.Take(world, _groups[g])) _groups.RemoveAt(g);
    }

    /// <summary>
    /// The groups' work of a tick, once every member has asked for its path.
    /// </summary>
    public void Tick(World world)
    {
        if (NavmeshWalkability.Of(world.Walkability) is not { } nav) return;

        if (!Shares(world))
        {
            nav.GroupZones = [];
            _ghostSnapshot = [];
            return;
        }

        foreach (var group in _groups)
        {
            if (group.Way is null) RouteRequests.Start(paths, world, group);
            if (world.GroupTravel.ChecksAhead) RouteCheck.LookAhead(paths, world, nav, group);
            GroupNeeds.WatchWater(paths, world, group);
            GroupNeeds.WatchDeadEnds(paths, world, group);
            RouteRequests.Rejoin(paths, world, group);
        }

        _ghostSnapshot = [.. Ghosts(world)];

        if (world.Tick % ZonesAhead.LookTicks == 0)
            nav.GroupZones = ZonesAhead.Of(world.GroupTravel.ChecksAhead ? Fronts(world, nav) : [], _groups.SelectMany(g => g.Memory.Waited));
    }

    /// <summary>
    /// The way ahead of each group's front, and how far its ghosts go along it.
    /// </summary>
    IEnumerable<(Vector3 At, Vector3[] Path, int Cursor, float Reach)> Fronts(World world, NavmeshWalkability nav)
    {
        foreach (var group in _groups)
        {
            if (Front(world, group) is not { } front) continue;

            int slot = front.Id.Slot;
            var hot = world.Characters.Next[slot];
            yield return (hot.Position, world.Characters.Cold(slot)!.Path, hot.PathCursor, RouteCheck.Reach(world.GroupTravel, hot.MaxSpeed, nav));
        }
    }

    /// <summary>
    /// Where each group's way is being tested, and the size it is tested for (the debug overlay).
    /// </summary>
    internal List<(Vector3 At, float Radius)> Ghosts(World world)
    {
        var shown = new List<(Vector3 At, float Radius)>();
        if (!Shares(world) || !world.GroupTravel.ChecksAhead) return shown;

        foreach (var group in _groups)
        {
            if (group.Checked is null || Front(world, group) is null) continue;

            foreach (var ghost in group.Ghosts) shown.Add((ghost.At, group.CheckRadius));
        }

        return shown;
    }

    #endregion

    #region Who belongs to a group

    /// <summary>
    /// Whether a member is still on the order's trip and has a way along the group's route; not while it opens a locked door.
    /// </summary>
    internal static bool Active(World world, RouteMember m, out int slot) =>
        OnTrip(world, m, out slot) && !m.Alone && !AtDoor(world.Characters.Cold(slot)!);

    /// <summary>
    /// Whether a character goes to a locked door on its way, or opens it: the lock system has its paths until it is through.
    /// </summary>
    internal static bool AtDoor(CharacterCold cold) => cold.DoorWay is not null;

    /// <summary>
    /// Whether a member is still on the order's trip.
    /// </summary>
    internal static bool OnTrip(World world, RouteMember m, out int slot)
    {
        slot = m.Id.Slot;
        var table = world.Characters;
        return table.TryResolveNext(m.Id, out slot) && table.Next[slot].Alive && table.Cold(slot) is { OrderMove: true } cold
            && ReferenceEquals(cold.OrderQueue.Front, m.Order);
    }

    /// <summary>
    /// The active member with the least way left on its path; one on a way of its own only when nobody else has a path.
    /// </summary>
    internal static RouteMember? Front(World world, RouteGroup group)
    {
        const float astray = 1e6f;
        RouteMember? front = null;
        float least = float.MaxValue;
        foreach (var m in group.Members)
        {
            if (!Active(world, m, out int s) || (world.Characters.Next[s].Flags & (ushort)MoveFlags.HasPath) == 0) continue;

            float left = Left(world.Characters.Next[s], world.Characters.Cold(s)!) + (m.Astray ? astray : 0);
            if (left < least) (front, least) = (m, left);
        }

        return front;
    }

    /// <summary>
    /// The length of the path a character has still to walk.
    /// </summary>
    static float Left(in CharacterHot n, CharacterCold cold)
    {
        float left = 0;
        var a = new Vector2(n.Position.X, n.Position.Z);
        for (int i = n.PathCursor; i < cold.Path.Length; i++)
        {
            var b = new Vector2(cold.Path[i].X, cold.Path[i].Z);
            left += Vector2.Distance(a, b);
            a = b;
        }

        return left;
    }

    /// <summary>
    /// The group of a character on a move order: the one it is in, or the one it joins at its first request. Null: it travels by itself.
    /// </summary>
    RouteGroup? GroupOf(World world, int slot, in CharacterHot next, CharacterCold cold)
    {
        if (!Shares(world) || !cold.IsPlayer || !cold.OrderMove || cold.OrderQueue.Front is not { } order) return null;
        if (order.RouteGroup is { } known) return known;
        if (order.SquadRoute is not { Groups: { } made } shared) return null;

        order.SquadRoute = null;
        var goal = new Vector3(next.Goal.X, 0, next.Goal.Y);
        var from = next.Position with { Y = 0 };
        if (Vector3.Distance(from, goal) < StartReach) return null;

        var group = NearGroup(world, made, from, goal);
        if (group is null)
        {
            group = new RouteGroup(goal, made, new WayMemory(world.DeadEnds));
            made.Add(group);
            _groups.Add(group);
        }

        // The order's shared running pace covers the first group only.
        if (made[0] == group) order.RunGroup = shared.RunGroup;

        group.Members.Add(new RouteMember(world.Characters.IdOf(slot), order, from));
        order.RouteGroup = group;
        return group;
    }

    /// <summary>
    /// The group of an order that someone setting off at <paramref name="from"/> belongs to; null: none. Near any member counts, so a squad strung
    /// out along its way is one group; whoever stands between two groups that have not set off makes them one.
    /// </summary>
    RouteGroup? NearGroup(World world, List<RouteGroup> made, Vector3 from, Vector3 goal)
    {
        var near = made.FindAll(g => Vector3.Distance(g.Goal, goal) <= GoalReach && g.Members.Exists(m => Vector3.Distance(m.Start, from) <= StartReach));
        var group = near.FirstOrDefault();
        foreach (var other in near.Skip(1))
        {
            if (group!.Way is not null || other.Way is not null) continue;
            if (RouteRequests.LeadPending(world, group) || RouteRequests.LeadPending(world, other)) continue;

            foreach (var m in other.Members) m.Order.RouteGroup = group;
            group.Members.AddRange(other.Members);
            made.Remove(other);
            _groups.Remove(other);
        }

        return group;
    }

    #endregion
}
