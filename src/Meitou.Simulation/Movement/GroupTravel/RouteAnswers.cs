using System.Numerics;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// What becomes of a group's requests: a new shared route, a member back on it, or one on a way of its own.
/// </summary>
static class RouteAnswers
{
    /// <summary>
    /// Seconds between two reroutes of the whole group for a blocked member.
    /// </summary>
    const float RerouteSeconds = 10;

    /// <summary>
    /// Back on the shared route for less than this many seconds counts as another failure.
    /// </summary>
    const float BackForGood = 60;

    /// <summary>
    /// How far (units) a detailed stretch may lie from the rough guess it replaces and still be the same way.
    /// </summary>
    const float SameWay = 400;

    /// <summary>
    /// Reads the members' answers and has those on an older route ask for the way onto the new one. False: nobody is on the trip any more.
    /// </summary>
    public static bool Take(World world, RouteGroup group)
    {
        foreach (var m in group.Members)
        {
            if (m.Plan is not { } plan || !GroupRoutes.OnTrip(world, m, out int s)) continue;

            var cold = world.Characters.Cold(s)!;
            bool mine = cold.PathRequest == m.Request;
            var flags = (MoveFlags)world.Characters.Next[s].Flags;
            if (mine && (flags & MoveFlags.Pending) != 0) continue;

            m.Plan = null;
            bool taken = mine && !ReferenceEquals(cold.Path, plan.Before) && (flags & MoveFlags.HasPath) != 0;
            TakeOne(world, group, m, s, cold, plan, taken);
        }

        return MoveOntoNew(world, group);
    }

    /// <summary>
    /// One member's answer; <paramref name="taken"/>: it walks along it now.
    /// </summary>
    static void TakeOne(World world, RouteGroup group, RouteMember m, int slot, CharacterCold cold, RoutePlan plan, bool taken)
    {
        if (plan.Alone)
        {
            RouteRequests.NotBack(world, group, m, world.Characters.Next[slot].Position, again: m.Astray || Lately());
            m.Alone = m.Astray = true;
            return;
        }

        if (!taken)
        {
            bool failed = plan is FollowPlan && cold.PathRequest == m.Request;
            if (failed) RouteRequests.NoWay(world, group, m, world.Characters.Next[slot].Position);
            return;
        }

        m.NoWays = 0;

        if (plan.Leads)
        {
            Publish(world, group, m, slot, cold, fresh: plan is FollowPlan);
            return;
        }

        m.Version = m.Asked;
        bool own = plan is FollowPlan { Own: true };
        if (own) RouteRequests.NotBack(world, group, m, world.Characters.Next[slot].Position, again: m.Astray || Lately());
        else
        {
            if (m.Astray) m.BackTick = world.Tick;
            m.Alone = false;
        }

        m.Astray = own;

        bool Lately() => world.Tick - m.BackTick < BackForGood / world.TickSeconds;
    }

    /// <summary>
    /// Has the members on an older route ask for the way onto the present one. False: nobody is on the trip any more.
    /// </summary>
    static bool MoveOntoNew(World world, RouteGroup group)
    {
        bool any = false, shares = GroupRoutes.Shares(world);
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.OnTrip(world, m, out int s) || m.Alone) continue;

            any = true;
            if (GroupRoutes.AtDoor(world.Characters.Cold(s)!)) continue;
            if (!shares || group.Way is null || m.Version == group.Version || m == group.Leader) continue;
            if (m.Astray && m.FailedAt.Route == group.Route) continue;
            if (RouteRequests.WaitsForWay(world, group, m)) continue;

            ref var n = ref world.Characters.Next[s];
            if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || n.Task != (byte)CharacterTask.GoTo) continue;

            world.Characters.Cold(s)!.SplicePath = null;
            n.Flags |= (ushort)MoveFlags.NeedPath;
        }

        return any;
    }

    /// <summary>
    /// Makes the path a member has just taken the group's route. <paramref name="fresh"/>: it was found by a member the old one did not lead on.
    /// </summary>
    static void Publish(World world, RouteGroup group, RouteMember leader, int slot, CharacterCold cold, bool fresh)
    {
        Vector3[] head = [cold.PathStart, .. cold.Path];
        int exact = cold.PathExact == int.MaxValue ? int.MaxValue : cold.PathExact + 1;
        int leg = 1;
        bool goesOn = group.Extends && !fresh && group.Way is { } was && Keeps(head.AsSpan(0, Math.Min(exact, head.Length)), was.Points, SameWay, ref leg);
        if (!goesOn)
        {
            group.NewRoute = true;
            group.Route++;
        }

        group.Version++;
        group.Way = SharedWay.After(fresh ? null : group.Way, head, exact, group.Version);
        group.Leader = leader;
        group.LeadRequest = 0;
        leader.Version = group.Version;
        group.Road = cold.RoadRoute;
        group.RoadIndex = cold.RoadRoute is null ? 0 : MovementSystem.CurrentRoadIndex(world.Characters.Next[slot], cold);
        if (fresh) group.RerouteTick = world.Tick + (long)(RerouteSeconds / world.TickSeconds);
    }

    /// <summary>
    /// Whether every point lies within <paramref name="most"/> units of the path. <paramref name="leg"/>: where to look first, the leg the last
    /// point was near, since both go the same way.
    /// </summary>
    internal static bool Keeps(ReadOnlySpan<Vector3> points, Vector3[] path, float most, ref int leg)
    {
        foreach (var p in points)
        {
            bool near = false;
            for (int k = 0, i = Math.Min(leg, path.Length - 1); k < path.Length - 1 && !near; k++, i = i == path.Length - 1 ? 1 : i + 1)
            {
                leg = i;
                near = SharedWay.SegmentDistance(new(p.X, p.Z), new(path[i - 1].X, path[i - 1].Z), new(path[i].X, path[i].Z), out _) <= most;
            }

            if (!near) return false;
        }

        return true;
    }
}
