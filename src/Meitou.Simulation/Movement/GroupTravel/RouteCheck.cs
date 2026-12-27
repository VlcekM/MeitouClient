using System.Numerics;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// Walks the largest member's body along the front's path a way ahead with the walkers' own step rules: one <see cref="Ghost"/> out to the set
/// distance, the others evenly between it and the front, so what changes behind the first is found too. Where one would be stopped, the group is
/// led round the spot before anyone gets there, when there is a way round.
/// </summary>
static class RouteCheck
{
    /// <summary>
    /// The steps a ghost may make in a tick.
    /// </summary>
    const int MostSteps = 60;

    /// <summary>
    /// Seconds between two requests for the next stretch because the farthest ghost waits for it.
    /// </summary>
    const float ExtendSeconds = 1;

    /// <summary>
    /// The most spots a group keeps.
    /// </summary>
    const int MaxSnags = 16;

    /// <summary>
    /// About the fastest a character gets (60 mph), in units per second.
    /// </summary>
    const float FastWalker = 268;

    /// <summary>
    /// One tick's check of a front's path.
    /// </summary>
    /// <param name="From">Where the front stands.</param>
    /// <param name="Path">Its path.</param>
    /// <param name="End">How many points of it are planned in detail.</param>
    /// <param name="Radius">The largest member's size.</param>
    /// <param name="Reach">How far ahead the ghosts go.</param>
    readonly record struct Check(Vector3 From, Vector3[] Path, int End, float Radius, float Reach)
    {
        /// <summary>
        /// Whether a ghost has gone far enough.
        /// </summary>
        public bool Beyond(Ghost ghost) => Vector3.DistanceSquared(ghost.At, From) > Reach * Reach;
    }

    /// <summary>
    /// How far the farthest ghost goes, for a front of this speed: far enough for a new route to be there in time at any game speed.
    /// </summary>
    internal static float Reach(GroupTravelRules rules, float speed, NavmeshWalkability nav) =>
        MathF.Max(rules.CheckMetres * 10, speed * nav.GameSpeed * 0.5f);

    /// <summary>
    /// How much of a road trip is planned in detail at once: enough for the ghosts.
    /// </summary>
    internal static float RoadStretch(GroupTravelRules rules, NavmeshWalkability nav) =>
        rules.ChecksAhead ? ZonesAhead.RoadFor(Reach(rules, FastWalker, nav)) : NavmeshWalkability.RoadHandover;

    /// <summary>
    /// A tick's check for one group.
    /// </summary>
    public static void LookAhead(PathService paths, World world, NavmeshWalkability nav, RouteGroup group)
    {
        if (group.Way is null || RouteRequests.LeadPending(world, group) || GroupRoutes.Front(world, group) is not { } front) return;

        // Where the map was built anew since, the spot may be free.
        group.Snags.RemoveAll(s => MeshAt(nav, s.At) is { } now && !ReferenceEquals(now, s.Mesh));

        int slot = front.Id.Slot;
        ref var n = ref world.Characters.Next[slot];
        var cold = world.Characters.Cold(slot)!;
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || n.PathCursor >= cold.Path.Length) return;

        var check = Prepare(world, nav, group, n, cold);
        if (MoveFarthest(world, nav, group, check) is { } far)
        {
            GoRound(paths, world, nav, group, front, far);
            return;
        }

        if (AskNextStretch(world, nav, group, check, ref n, cold))
        {
            RouteRequests.Lead(paths, world, nav, group, front, slot, ref n, cold);
            group.Extends = true;
            return;
        }

        if (front.Version == group.Version && !front.Astray) group.NewRoute = false;
        if (MoveOthers(world, nav, group, check, n.PathCursor) is { } spot)
            GoRound(paths, world, nav, group, front, spot);
    }

    #region Ghosts

    /// <summary>
    /// Brings the ghosts onto the front's path of this tick.
    /// </summary>
    static Check Prepare(World world, NavmeshWalkability nav, RouteGroup group, in CharacterHot n, CharacterCold cold)
    {
        if (!ReferenceEquals(group.Checked, cold.Path))
        {
            if (group.Checked is { } before && !group.NewRoute) KeepGhosts(group, before, n.Position, cold.Path);
            else group.Ghosts.Clear();

            group.Checked = cold.Path;
            group.CheckLengths = Ghost.Lengths(cold.Path);
        }

        int count = world.GroupTravel.Ghosts;
        group.CheckFront = n.PathCursor;
        while (group.Ghosts.Count < count) group.Ghosts.Add(new Ghost(n.Position, n.PathCursor));
        if (group.Ghosts.Count > count) group.Ghosts.RemoveRange(count, group.Ghosts.Count - count);

        float radius = 0;
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.Active(world, m, out int s)) continue;

            radius = MathF.Max(radius, CombatSteering.Radius(world.Characters.Cold(s)!));
        }

        group.CheckRadius = radius;
        return new(n.Position, cold.Path, Math.Min(cold.PathExact, cold.Path.Length), radius, Reach(world.GroupTravel, n.MaxSpeed, nav));
    }

    /// <summary>
    /// Moves the farthest ghost on. A new spot that stops the largest member; null: none.
    /// </summary>
    static Vector3? MoveFarthest(World world, NavmeshWalkability nav, RouteGroup group, in Check check)
    {
        var far = group.Ghosts[0];
        for (int k = 0; k < MostSteps && far.Cursor < check.End && !check.Beyond(far); k++)
            if (Step(world, nav, group, check, far) is { } spot) return spot;

        return null;
    }

    /// <summary>
    /// Moves the other ghosts to their places between the farthest and the front. A new spot that stops the largest member; null: none.
    /// </summary>
    static Vector3? MoveOthers(World world, NavmeshWalkability nav, RouteGroup group, in Check check, int cursor)
    {
        float start = Ghost.Way(check.Path, group.CheckLengths, cursor, check.From);
        float length = group.Ghosts[0].Way(check.Path, group.CheckLengths) - start;
        for (int i = 1; i < group.Ghosts.Count; i++)
        {
            var ghost = group.Ghosts[i];
            float to = start + length * (group.Ghosts.Count - i) / group.Ghosts.Count;
            for (int k = 0; k < MostSteps && ghost.Cursor < check.End; k++)
            {
                if (to - ghost.Way(check.Path, group.CheckLengths) < Ghost.StepLength) break;
                if (Step(world, nav, group, check, ghost) is { } spot) return spot;
            }
        }

        return null;
    }

    /// <summary>
    /// One step of a ghost. The spot where it is stopped, when that is a new one; it is kept with the smallest member's size it stops.
    /// </summary>
    static Vector3? Step(World world, NavmeshWalkability nav, RouteGroup group, in Check check, Ghost ghost)
    {
        var (at, cursor) = (ghost.At, ghost.Cursor);
        if (ghost.Step(nav, check.Path, check.End, check.Radius, Ghost.StepLength) is not { } spot) return null;

        float least = check.Radius;
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.Active(world, m, out int s)) continue;

            float size = CombatSteering.Radius(world.Characters.Cold(s)!);
            if (size < least && new Ghost(at, cursor).StopsAt(nav, check.Path, check.End, size, spot)) least = size;
        }

        return AddSnag(nav, group, spot, least) ? spot : null;
    }

    #endregion

    #region What they find

    /// <summary>
    /// Has the front look for a way round <paramref name="spot"/>.
    /// </summary>
    static void GoRound(PathService paths, World world, NavmeshWalkability nav, RouteGroup group, RouteMember front, Vector3 spot)
    {
        int slot = front.Id.Slot;
        ref var hot = ref world.Characters.Next[slot];
        var cold = world.Characters.Cold(slot)!;
        RouteRequests.Lead(paths, world, nav, group, front, slot, ref hot, cold, RouteRequests.Rest(hot, cold));
    }

    /// <summary>
    /// The detailed part of the path ends short of the set distance: whether the next stretch is asked for now, the ground there being loaded, and
    /// not once the group is there.
    /// </summary>
    static bool AskNextStretch(World world, NavmeshWalkability nav, RouteGroup group, in Check check, ref CharacterHot n, CharacterCold cold)
    {
        var far = group.Ghosts[0];
        if (far.Cursor < check.End || check.End == 0 || check.End >= check.Path.Length || check.Beyond(far) || world.Tick < group.ExtendTick) return false;

        group.ExtendTick = world.Tick + (long)(ExtendSeconds / world.TickSeconds);
        float planned = group.CheckLengths[check.End - 1] - Ghost.Way(check.Path, group.CheckLengths, n.PathCursor, check.From);
        return RouteRequests.AskPast(world.GroupTravel, nav, ref n, cold, check.End, planned);
    }

    /// <summary>
    /// Keeps a spot that stops members of this size and larger; false: it is known, or there are too many.
    /// </summary>
    internal static bool AddSnag(NavmeshWalkability nav, RouteGroup group, Vector3 spot, float radius)
    {
        int known = group.Snags.FindIndex(s => Vector3.Distance(s.At, spot) < 8);
        if (known >= 0)
        {
            if (radius < group.Snags[known].Radius) group.Snags[known] = group.Snags[known] with { Radius = radius };
            return false;
        }

        if (group.Snags.Count >= MaxSnags) return false;

        group.Snags.Add(new(spot, radius, MeshAt(nav, spot)));
        return true;
    }

    /// <summary>
    /// The loaded map at a place; null: none.
    /// </summary>
    /// <summary>
    /// The loaded map at a place; null: none.
    /// </summary>
    static ZoneNavMesh? MeshAt(NavmeshWalkability nav, Vector3 at)
    {
        var world = nav.World;
        return world.TryFindPolygon(at, 100, out var face, out _) ? world.Mesh(face.Zone) : null;
    }

    #endregion

    #region A new path

    /// <summary>
    /// Takes the ghosts onto a new path: each goes on where it is as far as the way is the one already tested, and one past that goes back to where
    /// the new way begins.
    /// </summary>
    static void KeepGhosts(RouteGroup group, Vector3[] before, Vector3 from, Vector3[] path)
    {
        const float same = 15;
        Vector3[] way = [from, .. path];
        int good = Math.Min(group.CheckFront, before.Length);
        var fork = from;
        while (good < before.Length && RouteAnswers.Keeps(before.AsSpan(good, 1), way, same)) fork = before[good++];

        for (int i = group.Ghosts.Count - 1; i >= 0; i--)
        {
            var ghost = group.Ghosts[i];
            // The leg to a point off the new way is new too, unless the ghost still stands on both.
            if (ghost.Cursor > good || ghost.Cursor == good && !RouteAnswers.Keeps([ghost.At], way, same)) ghost.At = fork;
            if (!ghost.MoveOnto(from, path)) ghost.Restart(from);
        }
    }

    #endregion
}
