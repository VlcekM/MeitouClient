using System.Numerics;
using Meitou.Data.World;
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
    /// What each group adds to them, so that many groups' ghosts keep ahead of their fronts too, and the most there are.
    /// </summary>
    const int StepsPerGroup = 6, MostStepsAtAll = 300;

    /// <summary>
    /// Seconds between two requests for the next stretch because the farthest ghost waits for it.
    /// </summary>
    const float ExtendSeconds = 1;

    /// <summary>
    /// The most spots a group keeps.
    /// </summary>
    const int MaxSnags = 64;

    /// <summary>
    /// The same without <see cref="GroupTravelRules.SmarterRoutes"/>.
    /// </summary>
    const int MaxSnagsPlain = 16;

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
    internal readonly record struct Check(Vector3 From, Vector3[] Path, int End, float Radius, float Reach)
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
    /// A tick's check of every group. The steps of a tick are shared: the farthest ghosts go first, since only they test ground nobody has tested.
    /// </summary>
    /// <param name="each">Does a step for every group, and drops one it fails for.</param>
    public static void LookAhead(PathService paths, World world, NavmeshWalkability nav, List<RouteGroup> groups,
        Action<IReadOnlyList<RouteGroup>, Action<RouteGroup>> each)
    {
        int looking = 0;
        each(groups, group =>
        {
            group.Spot = null;
            group.Look = null;
            group.Look = Begin(world, nav, group);
            if (group.Look is not null) looking++;
        });

        int left = Math.Min(MostSteps + StepsPerGroup * looking, MostStepsAtAll);
        // Too few for everybody: those whose farthest ghost is nearest get theirs first, wherever they are on the list.
        if (looking * 2 > left) groups = [.. groups.OrderBy(Lead)];
        each(groups, group =>
        {
            if (group.Look is not { } check) return;

            int most = Math.Max(1, left / Math.Max(1, looking--)), few = most;
            group.Spot ??= MoveFarthest(world, nav, group, check, ref few);
            left -= most - few;
        });

        // What some groups did not need goes to the farthest ghosts still on their way.
        each(groups, group =>
        {
            if (left > 0 && group is { Look: { } check, Spot: null }) group.Spot = MoveFarthest(world, nav, group, check, ref left);
        });

        each(groups, group =>
        {
            if (group.Look is not { } check || GroupRoutes.Front(world, group) is not { } front) return;

            int slot = front.Id.Slot;
            ref var n = ref world.Characters.Next[slot];
            if (group.Spot is { } far) GoRound(paths, world, nav, group, front, far);
            else if (AskNextStretch(world, nav, group, check, ref n, world.Characters.Cold(slot)!))
            {
                RouteRequests.Lead(paths, world, nav, group, front, slot, ref n, world.Characters.Cold(slot)!);
                group.Extends = true;
            }
            else
            {
                if (front.Version == group.Version && !front.Astray) group.NewRoute = false;
                if (MoveOthers(world, nav, group, check, n.PathCursor, ref left) is { } spot) GoRound(paths, world, nav, group, front, spot);
            }
        });

        static float Lead(RouteGroup g) => g is { Look: { } check, Ghosts: [var far, ..] } ? Vector3.DistanceSquared(far.At, check.From) : float.MaxValue;
    }

    /// <summary>
    /// What there is to test for a group this tick; null: nothing.
    /// </summary>
    static Check? Begin(World world, NavmeshWalkability nav, RouteGroup group)
    {
        if (group.Way is null || RouteRequests.LeadPending(world, group) || GroupRoutes.Front(world, group) is not { } front) return null;

        // Where the map was built anew since, the spot may be free.
        bool changed = !NavWorld.Is(group.SnagsWorld, nav.World);
        if (changed)
        {
            group.Snags.RemoveAll(s => MeshAt(nav, s.At) is { } now && !ReferenceEquals(now, s.Mesh));
            group.SnagsWorld = new(nav.World);
        }

        ref var n = ref world.Characters.Next[front.Id.Slot];
        var cold = world.Characters.Cold(front.Id.Slot)!;
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || n.PathCursor >= cold.Path.Length) return null;

        // Still on its way to a spot nobody gets past: looked at again on more ground, and once more when the spot is near.
        if (world.GroupTravel.SmarterRoutes && group.Snags.Count > 0 && BlockedWay.Ahead(group, RouteRequests.Rest(n, cold)) is { } spot)
        {
            bool near = spot.Along <= BlockedWay.NearFor(n.MaxSpeed, nav) && group.SnagNear != spot.At;
            if (near) group.SnagNear = spot.At;
            if (changed || near) group.Spot = spot.At;
        }

        return Prepare(world, nav, group, n, cold);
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

            // What was tested stays so; a second look that was under way begins again on the new path.
            group.Retest = null;
            bool more = group.Ghosts.Count > 0 && group.LookAgainTo > group.LookAgainFrom;
            (group.LookAgainFrom, group.LookAgainTo) = (0, more ? float.MaxValue : 0);
            group.Checked = cold.Path;
            group.CheckLengths = Ghost.Lengths(cold.Path);
        }

        int count = world.GroupTravel.Ghosts;
        group.CheckFront = n.PathCursor;
        while (group.Ghosts.Count < count) group.Ghosts.Add(new Ghost(n.Position, n.PathCursor));
        if (group.Ghosts.Count > count) group.Ghosts.RemoveRange(count, group.Ghosts.Count - count);

        float radius = group.Largest;

        // A larger member than the way was tested for, or a new path: the ghosts behind start over.
        if (radius > group.CheckRadius) (group.Retest, group.LookAgainFrom, group.LookAgainTo) = (null, 0, float.MaxValue);
        group.CheckRadius = radius;
        return new(n.Position, cold.Path, Math.Min(cold.PathExact, cold.Path.Length), radius, Reach(world.GroupTravel, n.MaxSpeed, nav));
    }

    /// <summary>
    /// Moves the farthest ghost on. A new spot that stops the largest member; null: none.
    /// </summary>
    static Vector3? MoveFarthest(World world, NavmeshWalkability nav, RouteGroup group, in Check check, ref int left)
    {
        var far = group.Ghosts[0];
        for (; left > 0 && far.Cursor < check.End && !check.Beyond(far); left--)
            if (Step(world, nav, group, check, far) is { } spot) return spot;

        return null;
    }

    /// <summary>
    /// Moves the other ghosts to their places between the farthest and the front. A new spot that stops the largest member; null: none.
    /// </summary>
    static Vector3? MoveOthers(World world, NavmeshWalkability nav, RouteGroup group, in Check check, int cursor, ref int left)
    {
        float start = Ghost.Way(check.Path, group.CheckLengths, cursor, check.From);
        float length = group.Ghosts[0].Way(check.Path, group.CheckLengths) - start;
        return LookAgain(world, nav, group, check, cursor, start, length, ref left);
    }

    /// <summary>
    /// Puts the other ghosts on their places: the farthest has just tested the way there. Where the map or a door on it changes, that part is walked
    /// again.
    /// </summary>
    static Vector3? LookAgain(World world, NavmeshWalkability nav, RouteGroup group, in Check check, int cursor, float start, float length, ref int left)
    {
        for (int i = group.Ghosts.Count - 1, leg = cursor; i > 0; i--)
            (group.Ghosts[i].At, group.Ghosts[i].Cursor) = On(group, check, ref leg, cursor, start + length * (group.Ghosts.Count - i) / group.Ghosts.Count);

        FindChanges(nav, group, check, cursor, start);
        if (group.LookAgainTo <= group.LookAgainFrom) return null;

        if (group.Retest is null)
        {
            int leg = cursor;
            var (at, to) = On(group, check, ref leg, cursor, MathF.Max(start, group.LookAgainFrom));
            group.Retest = new Ghost(at, to);
        }

        var again = group.Retest;
        for (float end = MathF.Min(group.LookAgainTo, start + length); left > 0; left--)
        {
            if (again.Cursor >= check.End || again.Way(check.Path, group.CheckLengths) >= end)
            {
                group.Retest = null;
                (group.LookAgainFrom, group.LookAgainTo) = (0, 0);
                return null;
            }

            if (Step(world, nav, group, check, again) is { } spot) return spot;
        }

        return null;
    }

    /// <summary>
    /// The place this far along the path, and the point after it; <paramref name="leg"/> only moves on.
    /// </summary>
    static (Vector3 At, int Cursor) On(RouteGroup group, in Check check, ref int leg, int cursor, float along)
    {
        while (leg < check.End - 1 && group.CheckLengths[leg] < along) leg++;
        var a = leg == cursor ? check.From : check.Path[leg - 1];
        float whole = Vector2.Distance(new(a.X, a.Z), new(check.Path[leg].X, check.Path[leg].Z));
        float on = whole < 0.01f ? 1 : Math.Clamp(1 - (group.CheckLengths[leg] - along) / whole, 0, 1);
        return (Vector3.Lerp(a, check.Path[leg], on), leg);
    }

    /// <summary>
    /// Has a stretch of the way walked again, with any other that is still to be.
    /// </summary>
    static void Again(RouteGroup group, float from, float to)
    {
        if (group.LookAgainTo <= group.LookAgainFrom) (group.LookAgainFrom, group.LookAgainTo) = (from, to);
        else
        {
            // Behind the walker of a second look under way: it goes back.
            if (group.Retest is { } again && from < again.Way(group.Checked!, group.CheckLengths)) group.Retest = null;
            (group.LookAgainFrom, group.LookAgainTo) = (group.Retest is null ? MathF.Min(from, group.LookAgainFrom) : group.LookAgainFrom, MathF.Max(to, group.LookAgainTo));
        }
    }

    /// <summary>
    /// How near the way a door that closes has to be to count.
    /// </summary>
    const float DoorReach = 80;

    /// <summary>
    /// Looks what has changed along the tested part of the way since this was last asked: a map built anew, or a door beside the way that closed.
    /// </summary>
    static void FindChanges(NavmeshWalkability nav, RouteGroup group, in Check check, int cursor, float start)
    {
        var (world, doors) = (nav.World, nav.Doors.Version);
        var far = group.Ghosts[0];
        var zone = WorldLayout.ZoneOf(far.At.X, far.At.Z);
        if (NavWorld.Is(group.TestedWorld, world) && group.TestedDoors == doors && group.TestedZone == zone) return;

        (group.TestedWorld, group.TestedDoors, group.TestedZone) = (new(world), doors, zone);
        var now = new Dictionary<ZoneCoordinate, (ZoneNavMesh? Mesh, float From, float To)>();
        int last = Math.Min(far.Cursor, check.End - 1);
        var a = check.From;
        float along = start;
        for (int i = cursor; i <= last; i++)
        {
            var b = i == last ? far.At : check.Path[i];
            float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            int parts = 1 + (int)(length / 100);
            for (int k = 0; k <= parts; k++)
            {
                var at = Vector3.Lerp(a, b, k / (float)parts);
                // The body reaches over a border too.
                for (int side = 0; side < 4; side++)
                {
                    var z = WorldLayout.ZoneOf(at.X + ((side & 1) * 2 - 1) * 40, at.Z + ((side & 2) - 1) * 40);
                    float on = along + length * k / parts;
                    if (!now.TryGetValue(z, out var seen)) now[z] = (world.Find(z), on - 100, on + 100);
                    else if (on + 100 > seen.To) now[z] = seen with { To = on + 100 };
                }
            }

            along += length;
            a = b;
        }

        var next = new Dictionary<ZoneCoordinate, (WeakReference<ZoneNavMesh>? Mesh, bool[]? Shut, float From, float To)>(now.Count);
        foreach (var (z, state) in now)
        {
            bool known = group.Tested.TryGetValue(z, out var then);
            bool sameMesh = known && SameMesh(then.Mesh, state.Mesh);
            if (known && !sameMesh) Again(group, state.From, state.To);

            bool[]? shut = null;
            if (state.Mesh?.DoorIds is { } ids)
            {
                shut = new bool[ids.Length];
                for (int d = 0; d < ids.Length; d++) shut[d] = nav.Doors.IsClosed(ids[d]);
                if (sameMesh && then.Shut is not null)
                    for (int d = 0; d < ids.Length; d++)
                        if (shut[d] && !then.Shut[d]) AtDoor(group, check, cursor, last, start, state.Mesh, d);
            }

            next[z] = (state.Mesh is { } m ? new(m) : null, shut, state.From, state.To);
        }

        group.Tested = next;

        static bool SameMesh(WeakReference<ZoneNavMesh>? previous, ZoneNavMesh? current) =>
            previous is null ? current is null : current is not null && previous.TryGetTarget(out var known) && ReferenceEquals(known, current);
    }

    /// <summary>
    /// Has the way walked again where it passes a door.
    /// </summary>
    static void AtDoor(RouteGroup group, in Check check, int cursor, int last, float start, ZoneNavMesh mesh, int door)
    {
        if (mesh.DoorOf is not { } of) return;

        float from = float.MaxValue, to = float.MinValue, along = start;
        var a = check.From;
        var far = group.Ghosts[0].At;
        for (int i = cursor; i <= last; i++)
        {
            var b = i == last ? far : check.Path[i];
            float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            int parts = 1 + (int)(length / (DoorReach / 2));
            for (int k = 0; k <= parts; k++)
            {
                var at = Vector3.Lerp(a, b, k / (float)parts);
                for (int p = 0; p < of.Length; p++)
                {
                    if (of[p] != door || mesh.DistanceXz(p, at.X, at.Z) > DoorReach) continue;

                    (from, to) = (MathF.Min(from, along + length * k / parts), MathF.Max(to, along + length * k / parts));
                    break;
                }
            }

            along += length;
            a = b;
        }

        if (from <= to) Again(group, from - DoorReach, to + DoorReach);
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

        return AddSnag(nav, group, spot, least, world.GroupTravel) ? spot : null;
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
    internal static bool AddSnag(NavmeshWalkability nav, RouteGroup group, Vector3 spot, float radius, GroupTravelRules rules)
    {
        int known = group.Snags.FindIndex(s => Vector3.Distance(s.At, spot) < 8);
        if (known >= 0)
        {
            if (radius < group.Snags[known].Radius) group.Snags[known] = group.Snags[known] with { Radius = radius };
            return false;
        }

        if (group.Snags.Count >= (rules.SmarterRoutes ? MaxSnags : MaxSnagsPlain)) return false;

        group.Snags.Add(new(spot, radius, MeshAt(nav, spot)));
        return true;
    }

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
        int leg = 1;
        while (good < before.Length && RouteAnswers.Keeps(before.AsSpan(good, 1), way, same, ref leg)) fork = before[good++];

        for (int i = group.Ghosts.Count - 1; i >= 0; i--)
        {
            var ghost = group.Ghosts[i];
            // The leg to a point off the new way is new too, unless the ghost still stands on both.
            if (ghost.Cursor > good || ghost.Cursor == good && !RouteAnswers.Keeps([ghost.At], way, same, ref leg)) ghost.At = fork;
            if (!ghost.MoveOnto(from, path)) ghost.Restart(from);
        }
    }

    #endregion
}
