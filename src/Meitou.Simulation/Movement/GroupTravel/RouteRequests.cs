using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The path requests of a group: who asks for what, and what the others do meanwhile.
/// </summary>
static class RouteRequests
{
    #region Asking

    /// <summary>
    /// Handles a member's wish for a path. False: the ordinary search is asked.
    /// </summary>
    public static bool Ask(PathService paths, World world, RouteGroup group, int slot, ref CharacterHot next, CharacterCold cold)
    {
        var me = group.Of(world.Characters.IdOf(slot))!;
        if (me.Alone || NavmeshWalkability.Of(world.Walkability) is not { } nav) return false;

        bool walking = (next.Flags & (ushort)MoveFlags.HasPath) != 0;
        // On an earlier order's way still, it has to keep its wish: that way ends at the old goal.
        bool onItsWay = walking && cold.PathGoal == next.Goal;
        int tries = Math.Max(cold.BlockedRepaths, cold.ProvisionalBlocked);
        if (LeadPending(world, group) && group.Leader != me)
        {
            Wait(ref next, onItsWay);
            return true;
        }

        // Nobody leads yet: whoever is nearest the goal does, once every member of the order has asked (Start).
        if (group.Way is null) return true;

        if (group.Leader == me && tries < 2)
        {
            Lead(paths, world, nav, group, me, slot, ref next, cold);

            // Ground on the way was loaded, or the rough part comes near.
            group.Extends = tries == 0 && walking;
            return true;
        }

        if (tries >= 2 && LeadsRoundSpot(paths, world, nav, group, me, slot, ref next, cold, walking)) return true;

        bool roughNear = next.PathCursor >= cold.PathExact || next.PathCursor >= cold.PathAskAhead;
        if (me.Version == group.Version && tries == 0 && walking && roughNear && FrontAsksOn(paths, world, nav, group, me, ref next)) return true;

        if (group.Leader is { } leader && leader != me && GroupRoutes.Active(world, leader, out int l)
            && (world.Characters.Next[l].Flags & (ushort)MoveFlags.NeedPath) != 0 && tries == 0)
        {
            // The leader is about to ask this very tick.
            Wait(ref next, onItsWay);
            return true;
        }

        Follow(paths, world, nav, group, me, slot, ref next, cold, tries);
        return true;
    }

    /// <summary>
    /// The way is there on the map and yet stops this member: marks the spot. True: the member tries to lead everybody round it.
    /// </summary>
    static bool LeadsRoundSpot(PathService paths, World world, NavmeshWalkability nav, RouteGroup group, RouteMember me, int slot,
        ref CharacterHot next, CharacterCold cold, bool walking)
    {
        var spot = StoppedAt(next, cold);
        if (walking && Bumped(world, nav, slot, next, cold, spot)) return false;

        if (!me.Stops.Exists(s => Vector3.Distance(s.At, spot) < 8)) me.Stops.Add((spot, Surroundings.Of(nav, spot)));
        if (!RouteCheck.AddSnag(nav, group, spot, CombatSteering.Radius(cold), world.GroupTravel) || !walking) return false;

        Lead(paths, world, nav, group, me, slot, ref next, cold, round: Rest(next, cold));
        return true;
    }

    /// <summary>
    /// The rough part of the way comes near: the front asks for the next stretch, for everybody. False: there is none, or it has asked already.
    /// </summary>
    static bool FrontAsksOn(PathService paths, World world, NavmeshWalkability nav, RouteGroup group, RouteMember me, ref CharacterHot next)
    {
        if (GroupRoutes.Front(world, group) is not { } front) return false;

        int slot = front.Id.Slot;
        ref var hot = ref world.Characters.Next[slot];
        var cold = world.Characters.Cold(slot)!;
        if ((hot.Flags & (ushort)MoveFlags.Pending) != 0) return false;

        if (front != me)
        {
            next.Flags = (ushort)(next.Flags & ~(ushort)MoveFlags.NeedPath);
            if ((hot.Flags & (ushort)MoveFlags.NeedPath) == 0) AskOn(ref hot, cold);
        }

        Lead(paths, world, nav, group, front, slot, ref hot, cold);
        group.Extends = true;
        return true;
    }

    /// <summary>
    /// Asks for a member's way onto the shared route; <paramref name="tries"/> in a row were stopped here before.
    /// </summary>
    static void Follow(PathService paths, World world, NavmeshWalkability nav, RouteGroup group, RouteMember me, int slot,
        ref CharacterHot next, CharacterCold cold, int tries)
    {
        var plan = new FollowPlan
        {
            Nav = nav, Needs = GroupNeeds.Of(world, group), Before = cold.Path, Way = group.Way!, Skip = Math.Max(0, tries - 1),
            GuessFailed = tries >= 3 && tries % 2 == 1 && next.PathCursor >= cold.PathExact,
            MayLead = world.Tick >= group.RerouteTick && (!me.Astray || tries > 0), Avoid = StopsOf(nav, me),
            Climb = tries > MovementSystem.BlockedRepathLimit ? ++me.Climbs : 0, GoesOn = GoesOn(world, group, next, cold),
        };
        cold.SplicePath = null;
        cold.MoveRoute = null;
        me.Asked = group.Version;
        Submit(paths, world, me, slot, ref next, cold, Goal(world, next, cold), plan, null, 0, 0);
    }

    /// <summary>
    /// The first search of a group, from the member nearest the goal among those waiting for a path.
    /// </summary>
    internal static void Start(PathService paths, World world, RouteGroup group)
    {
        if (LeadPending(world, group) || NavmeshWalkability.Of(world.Walkability) is not { } nav) return;

        RouteMember? first = null;
        float least = float.MaxValue;
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.Active(world, m, out int s)) continue;

            ref readonly var n = ref world.Characters.Next[s];
            if ((n.Flags & (ushort)MoveFlags.NeedPath) == 0) continue;

            float d = Vector2.Distance(new(n.Position.X, n.Position.Z), n.Goal);
            if (d < least) (first, least) = (m, d);
        }

        if (first is not null)
            Lead(paths, world, nav, group, first, first.Id.Slot, ref world.Characters.Next[first.Id.Slot], world.Characters.Cold(first.Id.Slot)!);
    }

    /// <summary>
    /// Leaves a wish for a path to be asked later.
    /// </summary>
    static void Wait(ref CharacterHot next, bool walking)
    {
        // One standing without a path keeps its wish and is looked at again next tick; one on its way walks on.
        if (walking) next.Flags = (ushort)(next.Flags & ~(ushort)MoveFlags.NeedPath);
    }

    /// <summary>
    /// Whether the leader's request is still under way.
    /// </summary>
    internal static bool LeadPending(World world, RouteGroup group)
    {
        if (group.LeadRequest == 0) return false;
        if (group.Leader is { } leader && GroupRoutes.Active(world, leader, out int s) && world.Characters.Cold(s)!.PathRequest == group.LeadRequest
            && (world.Characters.Next[s].Flags & (ushort)MoveFlags.Pending) != 0)
            return true;

        group.LeadRequest = 0;
        return false;
    }

    /// <summary>
    /// The goal of a character's walk, on the floor it was given for.
    /// </summary>
    static Vector3 Goal(World world, in CharacterHot next, CharacterCold cold)
    {
        bool onFloor = cold.GoalHeightAt == next.Goal && !float.IsNaN(cold.GoalHeight);
        float nearY = onFloor ? cold.GoalHeight : next.Position.Y;
        float y = MovementSystem.GoalHeight(world.Walkability, next.Goal, nearY, onFloor);

        // Over deep water the walkable map lies on the surface, where people swim, not on the bed: a way that ends there has got to the goal.
        if (world.GroupTravel.StopsNear && y < WorldWater.Height - Speed.DeepWaterDepth && y <= world.Walkability.TerrainHeight(next.Goal.X, next.Goal.Y) + NavmeshWalkability.WaterFloorReach)
            y = WorldWater.Height;
        return new(next.Goal.X, y, next.Goal.Y);
    }

    #endregion

    #region Leading

    /// <summary>
    /// The leader's request, as an ordinary walker makes it: the next stretch of its path, the way on along its road, or the whole way.
    /// </summary>
    internal static void Lead(PathService paths, World world, NavmeshWalkability nav, RouteGroup group, RouteMember me, int slot, ref CharacterHot next,
        CharacterCold cold, PathResult? round = null)
    {
        Vector3? splice = null;
        RoadWaypoint[]? road = null;
        int roadIndex = 0;
        if (round is null)
        {
            if (group.Leader != me && group.Road is { } taken) TakeOverRoad(group, taken, next, cold, Goal(world, next, cold));

            splice = MovementSystem.SpliceTarget(next, cold);
            if (cold.SpliceTo is not null && splice is { } onLeg)
                splice = onLeg with { Y = world.Walkability.TerrainHeight(onLeg.X, onLeg.Z) };
            if (splice is null) road = MovementSystem.NextRoadWaypoints(next, cold, out roadIndex);
        }

        var to = splice ?? Goal(world, next, cold);
        cold.MoveRoute = null;
        var needs = GroupNeeds.Of(world, group);
        group.Water = needs.Water;
        var others = new List<Vector3>();
        foreach (var m in group.Members)
            if (m != me && GroupRoutes.Active(world, m, out int s)) others.Add(world.Characters.Next[s].Position);

        // The whole way is planned again though nothing stops the walker: it only turns for a real gain.
        bool onItsWay = round is null && splice is null && road is null && IsOnItsWay(group, next, cold);
        var plan = new LeadPlan
        {
            Nav = nav, Needs = needs, Before = cold.Path, Round = round, NearBy = BlockedWay.NearFor(next.MaxSpeed, nav) + 20,
            Others = [.. others], Stretch = splice is not null,
            GoesOn = GoesOn(world, group, next, cold),
            Current = onItsWay ? Rest(next, cold) : null,
            Rough = splice is not null && cold.PathExact < cold.Path.Length && !MovementSystem.HasRoadRoute(next, cold)
                ? cold.Path[Math.Max(0, Math.Max(next.PathCursor, cold.PathExact) - 1)..] : null,
        };
        Submit(paths, world, me, slot, ref next, cold, to, plan, road, roadIndex, cold.EffectiveRoadPreference);
        if (splice is null) cold.SplicePath = null;
        else cold.SpliceRequest = cold.LastSplice = cold.PathRequest;

        me.Asked = group.Version + 1;
        group.Extends = false;
        group.Leader = me;
        group.LeadRequest = cold.PathRequest;
    }

    /// <summary>
    /// Whether a member of a group with a route is walking along a path to its goal that nothing stopped it on.
    /// </summary>
    static bool GoesOn(World world, RouteGroup group, in CharacterHot next, CharacterCold cold) =>
        world.GroupTravel.SmarterRoutes && IsOnItsWay(group, next, cold);

    static bool IsOnItsWay(RouteGroup group, in CharacterHot next, CharacterCold cold) =>
        group.Way is not null && cold.PathGoal == next.Goal && (next.Flags & (ushort)MoveFlags.HasPath) != 0
        && Math.Max(cold.BlockedRepaths, cold.ProvisionalBlocked) == 0 && next.PathCursor < cold.Path.Length;

    /// <summary>
    /// Has the front lead the group by a plan that is ready.
    /// </summary>
    internal static void LeadBy(PathService paths, World world, RouteGroup group, RouteMember me, int slot, ref CharacterHot next, CharacterCold cold,
        RoutePlan plan)
    {
        cold.MoveRoute = null;
        group.Water = plan.Needs.Water;
        Submit(paths, world, me, slot, ref next, cold, Goal(world, next, cold), plan, null, 0, cold.EffectiveRoadPreference);
        cold.SplicePath = null;
        me.Asked = group.Version + 1;
        group.Extends = false;
        group.Leader = me;
        group.LeadRequest = cold.PathRequest;
    }

    /// <summary>
    /// Has the path threads work on a plan whose answer the character does not wait for: it goes on as it is, and drops the answer.
    /// </summary>
    internal static void Ask(PathService paths, World world, RouteMember me, int slot, in CharacterHot next, CharacterCold cold, RoutePlan plan) =>
        paths.Submit(me.Id, MovementSystem.PathOwner(world, slot, cold), next.Position, Goal(world, next, cold), CombatSteering.Radius(cold),
            WaterCost.Of(cold), 0, null, squad: SquadRoute.Carrying(plan));

    /// <summary>
    /// Hands a plan to the path threads as the character's request.
    /// </summary>
    static void Submit(PathService paths, World world, RouteMember me, int slot, ref CharacterHot next, CharacterCold cold, Vector3 to, RoutePlan plan,
        RoadWaypoint[]? road, int roadIndex, float roadPreference)
    {
        var carrier = SquadRoute.Carrying(plan);
        cold.PathRequest = paths.Submit(me.Id, MovementSystem.PathOwner(world, slot, cold), next.Position, to, CombatSteering.Radius(cold),
            WaterCost.Of(cold), roadPreference, null, road, roadIndex, road is not null ? cold.RoadExitChecked : default, carrier,
            nearest: cold.OrderMove && plan is not LeadPlan { Stretch: true });
        me.Plan = plan;
        me.Request = cold.PathRequest;
        next.Flags = (ushort)((next.Flags & ~(ushort)MoveFlags.NeedPath) | (ushort)MoveFlags.Pending);
    }

    /// <summary>
    /// A new leader goes on along the old one's road from the stretch it is on.
    /// </summary>
    static void TakeOverRoad(RouteGroup group, RoadWaypoint[] road, in CharacterHot next, CharacterCold cold, Vector3 goal)
    {
        var at = new Vector2(next.Position.X, next.Position.Z);
        int index = Math.Min(group.RoadIndex, road.Length - 1);
        float best = float.MaxValue;
        for (int i = Math.Max(index, 1); i < road.Length; i++)
        {
            float d = SharedWay.SegmentDistance(at, new(road[i - 1].Position.X, road[i - 1].Position.Z), new(road[i].Position.X, road[i].Position.Z), out _);
            if (d < best) (best, index) = (d, i);
        }

        var own = (RoadWaypoint[])road.Clone();
        own[^1] = new(goal, 0);
        cold.RoadRoute = own;
        cold.RoadIndex = index;
        cold.RoadStopCursors = null;
        cold.RoadGoal = next.Goal;
        cold.RoadExitChecked = default;
        cold.SplicePath = null;
    }

    /// <summary>
    /// Has the front plan the whole way again; it is on a good one, so another has to be worth it.
    /// </summary>
    internal static bool PlanAgain(PathService paths, World world, NavmeshWalkability nav, RouteGroup group, RouteMember front)
    {
        int slot = front.Id.Slot;
        ref var n = ref world.Characters.Next[slot];
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0) return false;

        var cold = world.Characters.Cold(slot)!;
        cold.SplicePath = null;
        Lead(paths, world, nav, group, front, slot, ref n, cold);
        return true;
    }

    /// <summary>
    /// No more than this (units) of a winding way over open ground is planned in detail.
    /// </summary>
    const float LongestPlanned = 8000;

    /// <summary>
    /// Has a walker ask for the stretch past the detailed part of its way, <paramref name="end"/> points of which <paramref name="planned"/> units
    /// are ahead. False: the ground there is not loaded yet, or enough is planned.
    /// </summary>
    internal static bool AskPast(GroupTravelRules rules, NavmeshWalkability nav, ref CharacterHot n, CharacterCold cold, int end, float planned)
    {
        var path = cold.Path;
        bool road = MovementSystem.HasRoadRoute(n, cold);
        float most = road ? RouteCheck.RoadStretch(rules, nav) : MathF.Max(MovementSystem.SpliceReach, planned + 1500);
        if (planned > (road ? most * 0.8f : LongestPlanned)) return false;

        // The farthest place on the rough part with loaded ground all the way to it.
        Vector3? place = null;
        int before = 0;
        float left = most - planned - 50;
        for (int i = end; i < path.Length && left > 0; i++)
        {
            var (a, b) = (path[i - 1], path[i]);
            float leg = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            for (float d = MathF.Min(NavmeshWalkability.HandoverStep, leg); d <= left; d = MathF.Min(d + NavmeshWalkability.HandoverStep, leg))
            {
                var p = Vector3.Lerp(a, b, d / MathF.Max(leg, 1e-3f));
                if (!NavmeshWalkability.WellInside(nav.World, p))
                {
                    left = 0;
                    break;
                }

                (place, before) = (p, i);
                if (d >= leg) break;
            }

            left -= leg;
        }

        if (place is not { } to) return false;
        if (road)
        {
            AskOn(ref n, cold);
            return true;
        }

        if (cold.PathGoal != n.Goal) return false;

        // The rough part's legs can be thousands of units long, and a splice ends at a point of the path: it gets one there.
        if (Vector2.Distance(new(to.X, to.Z), new(path[before].X, path[before].Z)) > 1)
            cold.Path = [.. path.AsSpan(0, before), to with { Y = nav.TerrainHeight(to.X, to.Z) }, .. path.AsSpan(before)];
        cold.SplicePath = cold.Path;
        cold.SpliceEnd = before;
        cold.SpliceGoal = n.Goal;
        cold.SpliceTo = null;
        n.Flags |= (ushort)MoveFlags.NeedPath;
        return true;
    }

    /// <summary>
    /// Has a walker ask for the next stretch of its way: along its road, or by a splice of its path.
    /// </summary>
    static void AskOn(ref CharacterHot n, CharacterCold cold)
    {
        if (!MovementSystem.HasRoadRoute(n, cold))
        {
            MovementSystem.AskSplice(ref n, cold);
            return;
        }

        cold.SplicePath = null;
        n.Flags |= (ushort)MoveFlags.NeedPath;
    }

    #endregion

    #region Back onto the shared route

    /// <summary>
    /// Seconds before a member on a way of its own looks for the way back again: twice as long after each failure, up to the most.
    /// </summary>
    const float RejoinSeconds = 5, MostRejoinSeconds = 20;

    /// <summary>
    /// A group lasts until its trip ends: members on a way of their own look for the way back onto the shared route every few seconds.
    /// </summary>
    internal static void Rejoin(PathService paths, World world, RouteGroup group)
    {
        if (group.Way is not { } shared || LeadPending(world, group) || NavmeshWalkability.Of(world.Walkability) is not { } nav) return;

        foreach (var m in group.Members)
        {
            if (!m.Astray || m == group.Leader || world.Tick < Math.Min(m.RejoinTick, m.LookTick) || !GroupRoutes.OnTrip(world, m, out int s)) continue;
            if (GroupRoutes.AtDoor(world.Characters.Cold(s)!)) continue;

            ref var n = ref world.Characters.Next[s];
            m.LookTick = world.Tick + (long)(RejoinSeconds / world.TickSeconds);
            // Before its time only when something is different: the route, the map or doors where it failed, or what kept it off is not ahead any more.
            if (world.Tick < m.RejoinTick)
            {
                if (m.FailedAt.Route == group.Route && SameAsFailed(nav, m)
                    && !(m.Kept && !StopAhead(shared, m, n.Position))) continue;

                m.Failed = 0;
            }

            if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || (n.Flags & (ushort)MoveFlags.HasPath) == 0
                || n.Task != (byte)CharacterTask.GoTo) continue;

            var cold = world.Characters.Cold(s)!;
            m.RejoinTick = world.Tick + (long)(RejoinSeconds / world.TickSeconds);
            m.Asked = shared.Version;
            cold.SplicePath = null;
            var plan = new FollowPlan
            {
                Nav = nav, Needs = GroupNeeds.Of(world, group), Before = cold.Path, Way = shared, Otherwise = Rest(n, cold), Avoid = StopsOf(nav, m),
            };
            Submit(paths, world, m, s, ref n, cold, Goal(world, n, cold), plan, null, 0, 0);
        }
    }

    /// <summary>
    /// Whether the place of a member's last failed try is still as it was then; looked up again only after the map or a door changed.
    /// </summary>
    internal static bool SameAsFailed(NavmeshWalkability nav, RouteMember m)
    {
        var (world, doors) = (nav.World, nav.Doors.Version);
        if (NavWorld.Is(m.FailedSeen.World, world) && m.FailedSeen.Doors == doors) return true;
        if (m.FailedAt.Then != Surroundings.Of(nav, m.FailedAt.At)) return false;

        m.FailedSeen = (new(world), doors);
        return true;
    }

    /// <summary>
    /// The spots that stopped a member and are still as they were then.
    /// </summary>
    static Vector3[] StopsOf(NavmeshWalkability nav, RouteMember m)
    {
        var (world, doors) = (nav.World, nav.Doors.Version);
        if (NavWorld.Is(m.StopsSeen.World, world) && m.StopsSeen.Doors == doors) return [.. m.Stops.Select(s => s.At)];

        m.StopsSeen = (new(world), doors);
        m.Stops.RemoveAll(s => Surroundings.Of(nav, s.At) is { Mesh: not null } now && now != s.Then);
        return [.. m.Stops.Select(s => s.At)];
    }

    /// <summary>
    /// A member could not get onto the shared route, or not for long: it waits longer before the next try.
    /// </summary>
    internal static void NotBack(World world, RouteGroup group, RouteMember m, Vector3 at, bool again)
    {
        m.Failed = again ? m.Failed + 1 : 0;
        m.FailedSeen = default;
        float wait = MathF.Min(MostRejoinSeconds, RejoinSeconds * MathF.Pow(2, Math.Min(m.Failed, 10)));
        m.RejoinTick = world.Tick + (long)(wait / world.TickSeconds);
        var place = m.Stops.Count > 0 ? m.Stops[^1].At : at;
        m.FailedAt = (place, NavmeshWalkability.Of(world.Walkability) is { } nav ? Surroundings.Of(nav, place) : default, group.Route);
        m.Kept = group.Way is { } shared && StopAhead(shared, m, at);
    }

    /// <summary>
    /// The first wait after a search that found no way at all, in seconds: twice as long after each one more, up to <see cref="MostRejoinSeconds"/>.
    /// </summary>
    const float NoWaySeconds = 1;

    /// <summary>
    /// A search from where a member stands found no way at all. It asks again after a while, or once the route, the map or a door there changes:
    /// asking at once would search the same ground every tick.
    /// </summary>
    internal static void NoWay(World world, RouteGroup group, RouteMember m, Vector3 at)
    {
        float wait = MathF.Min(MostRejoinSeconds, NoWaySeconds * MathF.Pow(2, Math.Min(m.NoWays++, 10)));
        m.NoWayUntil = world.Tick + (long)(wait / world.TickSeconds);
        m.FailedSeen = default;
        m.FailedAt = (at, NavmeshWalkability.Of(world.Walkability) is { } nav ? Surroundings.Of(nav, at) : default, group.Route);
    }

    /// <summary>
    /// Whether a member found no way a moment ago and nothing has changed since.
    /// </summary>
    internal static bool WaitsForWay(World world, RouteGroup group, RouteMember m) =>
        world.Tick < m.NoWayUntil && m.FailedAt.Route == group.Route
        && NavmeshWalkability.Of(world.Walkability) is { } nav && SameAsFailed(nav, m);

    /// <summary>
    /// Whether the shared route, from where it is nearest to a member on, goes through a spot that stopped that member.
    /// </summary>
    static bool StopAhead(SharedWay shared, RouteMember m, Vector3 from)
    {
        if (m.Stops.Count == 0 || shared.NearestLegs(from, 1) is not [var (leg, on, _), ..]) return false;

        Vector3[] ahead = [on, .. shared.Points.AsSpan(leg)];
        return m.Stops.Exists(s => RouteNeeds.Passes(ahead, ahead.Length, s.At, 10));
    }

    #endregion

    #region Where a member is

    /// <summary>
    /// What is left of a character's path, from where it stands.
    /// </summary>
    internal static PathResult Rest(in CharacterHot n, CharacterCold cold)
    {
        Vector3[] points = [n.Position, .. cold.Path.AsSpan(Math.Min(n.PathCursor, cold.Path.Length - 1))];
        int exact = cold.PathExact == int.MaxValue ? int.MaxValue : Math.Max(1, cold.PathExact - n.PathCursor + 1);
        return new PathResult(points) { Exact = exact };
    }

    /// <summary>
    /// Where something stops a character: a body's radius ahead of it on its path.
    /// </summary>
    static Vector3 StoppedAt(in CharacterHot n, CharacterCold cold)
    {
        if (n.PathCursor >= cold.Path.Length) return n.Position;

        var to = cold.Path[n.PathCursor] - n.Position;
        float length = to.Length();
        return length < 1 ? n.Position : n.Position + to / length * MathF.Min(length, CombatSteering.Radius(cold));
    }

    /// <summary>
    /// How much farther than two bodies the neighbour grid is searched: it holds where everyone was a tick ago, and bodies differ in size.
    /// </summary>
    const float NearReach = 200;

    /// <summary>
    /// Whether another character's body is within <paramref name="reach"/> of a spot, at about the height of <paramref name="from"/>.
    /// </summary>
    static bool SomeoneAt(World world, int slot, Vector3 from, Vector3 spot, float reach)
    {
        var look = (World: world, Slot: slot, From: from, Spot: spot, Reach: reach, Near: false);
        world.Grid.QueryWithinWhile(spot.X, spot.Z, NearReach + reach, ref look,
            static (int s, ref (World World, int Slot, Vector3 From, Vector3 Spot, float Reach, bool Near) look) =>
            {
                var table = look.World.Characters;
                if (s == look.Slot || !table.IsAlive(table.IdOf(s)) || table.Cold(s) is not { } other) return true;

                var at = table.Next[s].Position;
                look.Near = MathF.Abs(at.Y - look.From.Y) < 40
                    && Vector2.Distance(new(at.X, at.Z), new(look.Spot.X, look.Spot.Z)) < CombatSteering.Radius(other) + look.Reach;
                return !look.Near;
            });
        return look.Near;
    }

    /// <summary>
    /// Whether a walker was stopped at a spot only because another character is in the way: one stands right by it, and the walker's body fits
    /// through otherwise. That one moves on, so the spot is not remembered.
    /// </summary>
    internal static bool Bumped(World world, NavmeshWalkability nav, int slot, in CharacterHot n, CharacterCold cold, Vector3 spot)
    {
        const float close = 10;
        if (n.PathCursor >= cold.Path.Length) return false;

        float radius = CombatSteering.Radius(cold);
        return SomeoneAt(world, slot, n.Position, spot, radius + close)
            && !new Ghost(n.Position, n.PathCursor).StopsAt(nav, cold.Path, Math.Min(cold.PathExact, cold.Path.Length), radius, spot);
    }

    #endregion
}
