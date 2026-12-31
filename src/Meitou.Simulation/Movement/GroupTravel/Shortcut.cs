using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// Leaves out a loop of the route: where a part well ahead passes close by the front, and a shorter way leads there, the group takes that way.
/// </summary>
/// <remarks>
/// It comes back onto the same route farther on, over ground that is loaded, so each one leaves less to walk and none can send the group back.
/// </remarks>
static class Shortcut
{
    /// <summary>
    /// How far ahead along the route (units) a part has to be, and how close to the front it has to pass.
    /// </summary>
    const float Ahead = 350, Near = 200;

    /// <summary>
    /// The most height (units) between the front and that part: more is another floor, or the foot of a cliff.
    /// </summary>
    const float Height = 150;

    /// <summary>
    /// Ticks between two looks at a group's route.
    /// </summary>
    const int LookTicks = 10;

    /// <summary>
    /// How far (units) the front walks on after a search that found nothing shorter before the next: twice as far after each one more, up to the
    /// most, for a route along the other side of a long wall.
    /// </summary>
    const float FirstWait = 150, MostWait = 600;

    /// <summary>
    /// Seconds after which a search that never ran (the walker has asked for something newer) is forgotten.
    /// </summary>
    const float SearchSeconds = 5;

    /// <summary>
    /// The most places on a route tried at once.
    /// </summary>
    const int MostPlaces = 3;

    /// <summary>
    /// Looks for a loop ahead of a group's front, and takes the shorter way once one is found.
    /// </summary>
    public static void Watch(PathService paths, World world, NavmeshWalkability nav, RouteGroup group)
    {
        if (group.Cut is null && (world.Tick + group.Members[0].Id.Slot) % LookTicks != 0) return;
        if (group.Way is null || RouteRequests.LeadPending(world, group) || GroupRoutes.Front(world, group) is not { Astray: false } front) return;

        int slot = front.Id.Slot;
        ref var n = ref world.Characters.Next[slot];
        var cold = world.Characters.Cold(slot)!;
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0) return;

        if (group.Cut is { } cut)
        {
            int targetLeg = cut.Done ? cut.FoundLeg : cut.Places[0].Leg;
            bool same = ReferenceEquals(cut.Before, cold.Path) && n.PathCursor < targetLeg;
            if (!cut.Done && same && world.Tick - group.CutTick < SearchSeconds / world.TickSeconds) return;

            group.Cut = null;
            if (cut is { Done: true, Found: { } found } && same)
            {
                group.CutWait = 0;
                RouteRequests.LeadBy(paths, world, group, front, slot, ref n, cold,
                    cut.ToWalk(GroupNeeds.Of(world, group), n.PathCursor, found));
                return;
            }

            group.CutWait = Math.Clamp(group.CutWait * 2, FirstWait, MostWait);
            return;
        }

        if (group.CutWait > 0 && Vector3.DistanceSquared(n.Position, group.CutAt) < group.CutWait * group.CutWait) return;

        var places = Places(n.Position, cold.Path, n.PathCursor, Math.Min(cold.PathExact, cold.Path.Length));
        if (places.Count == 0)
        {
            group.CutWait = 0;
            return;
        }

        bool road = MovementSystem.HasRoadRoute(n, cold);
        group.Cut = new ShortcutPlan
        {
            Nav = nav, Needs = GroupNeeds.Of(world, group), Before = cold.Path, Cursor = n.PathCursor, Exact = cold.PathExact, Places = [.. places],
            Road = road ? cold.RoadRoute : null, RoadIndex = cold.RoadIndex, RoadStops = road ? cold.RoadStopCursors : null,
            RoadExit = cold.RoadExitChecked,
        };
        (group.CutTick, group.CutAt) = (world.Tick, n.Position);
        RouteRequests.Ask(paths, world, front, slot, n, cold, group.Cut);
    }

    /// <summary>
    /// The places on the detailed part of a path worth a search, the farthest along first: where it passes close by <paramref name="at"/> again, and
    /// from there as far on as it is away, so the way there leads on instead of straight across.
    /// </summary>
    internal static List<(Vector3 At, int Leg)> Places(Vector3 at, Vector3[] path, int cursor, int end)
    {
        var places = new List<(Vector3, int)>();
        var flat = new Vector2(at.X, at.Z);
        float along = 0, best = float.MaxValue;
        (float Along, int Leg, float Start) pass = default;
        var a = at;
        for (int i = cursor; i < end; i++)
        {
            var b = path[i];
            var (from, to) = (new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
            float leg = Vector2.Distance(from, to), off = SharedWay.SegmentDistance(flat, from, to, out float t);
            bool close = along + leg * t >= Ahead && off <= Near && MathF.Abs(float.Lerp(a.Y, b.Y, t) - at.Y) <= Height;
            if (close && off < best) (best, pass) = (off, (along + leg * t, i, along));
            if (!close && best < float.MaxValue) Add();

            along += leg;
            a = b;
        }

        if (best < float.MaxValue) Add();
        places.Reverse();
        if (places.Count > MostPlaces) places.RemoveRange(MostPlaces, places.Count - MostPlaces);
        return places;

        void Add()
        {
            float to = pass.Along + best, start = pass.Start;
            for (int i = pass.Leg; i < end; i++)
            {
                var from = i == cursor ? at : path[i - 1];
                float leg = Vector2.Distance(new(from.X, from.Z), new(path[i].X, path[i].Z));
                if (start + leg >= to || i == end - 1)
                {
                    places.Add((Vector3.Lerp(from, path[i], leg > 0 ? Math.Clamp((to - start) / leg, 0, 1) : 1), i));
                    break;
                }

                start += leg;
            }

            best = float.MaxValue;
        }
    }
}

/// <summary>
/// Looks for a way to a part of the route farther on that is shorter than the route itself.
/// </summary>
sealed class ShortcutPlan : RoutePlan
{
    /// <summary>
    /// What a way has to save (units, its water counted as the group's time through it).
    /// </summary>
    const float LeastGain = 100;

    /// <summary>
    /// The point of the path the front walks to, and how many points of it are planned in detail.
    /// </summary>
    public required int Cursor { get; init; }

    public required int Exact { get; init; }

    /// <summary>
    /// Where the way may come back onto the path, each with the index of the point after it; the farthest first.
    /// </summary>
    public required (Vector3 At, int Leg)[] Places { get; init; }

    /// <summary>
    /// The road trip the front is on; null: none.
    /// </summary>
    public RoadWaypoint[]? Road { get; init; }

    public int RoadIndex { get; init; }

    public int[]? RoadStops { get; init; }

    public RoadExitProof RoadExit { get; init; }

    /// <summary>
    /// What the first search found, when this one is to be walked: that is taken where the front has got past the way there. Null: this only looks.
    /// </summary>
    public PathResult? Earlier { get; init; }

    /// <summary>
    /// The route with the way in it; null: there is none shorter. To be read once <see cref="Done"/> is set.
    /// </summary>
    public PathResult? Found { get; private set; }

    /// <summary>
    /// The leg index <see cref="Found"/> rejoins at; 0 when none was found.
    /// </summary>
    public int FoundLeg { get; private set; }

    /// <summary>
    /// Set by the path thread when it has looked.
    /// </summary>
    public bool Done => Volatile.Read(ref _done);

    /// <summary>
    /// Backing flag for <see cref="Done"/>.
    /// </summary>
    bool _done;

    /// <summary>
    /// The plan for the walk itself, from where the front is by now.
    /// </summary>
    public ShortcutPlan ToWalk(RouteNeeds needs, int cursor, PathResult found) => new()
    {
        Nav = Nav, Needs = needs, Before = Before, Cursor = cursor, Exact = Exact, Places = Places,
        Road = Road, RoadIndex = RoadIndex, RoadStops = RoadStops, RoadExit = RoadExit, Earlier = found,
    };

    /// <inheritdoc/>
    public override PathResult? Run(PathRequest r)
    {
        if (Earlier is { } earlier)
        {
            Leads = true;
            return Shorter(r.From, out _) ?? earlier;
        }

        Found = Shorter(r.From, out int foundLeg);
        FoundLeg = foundLeg;
        Volatile.Write(ref _done, true);
        // Nobody waits for this answer.
        return PathResult.NotFound;
    }

    /// <summary>
    /// The route from here with the shorter way in it; null: there is none.
    /// </summary>
    PathResult? Shorter(Vector3 from, out int foundLeg)
    {
        foundLeg = 0;
        var agent = NavAdapter.AgentFor(Needs.Radii[0], Needs.Water, 0);
        var query = new NavQuery(Nav.World, Nav.Doors);
        foreach (var (at, leg) in Places)
        {
            if (leg < Cursor) continue;

            var way = Nav.Exact(query, from, at, agent);
            if (!way.Found || !Reaches(way.Points[^1], at, leg)) continue;

            way = Needs.Refine(Nav, new PathResult(way.Points), agent);
            if (Needs.Stopped(way, Needs.Radii[0])) continue;

            Vector3[] now = [from, .. Before.AsSpan(Cursor, leg - Cursor), at];
            if (RouteLoyalty.Cost(Nav, Needs.Water, now, false) - RouteLoyalty.Cost(Nav, Needs.Water, way.Points, false) >= LeastGain)
            {
                foundLeg = leg;
                return Joined(way.Points, leg);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a way's end is the place on the path it was to lead to, on the same floor. A long leg over open ground runs well over or under it
    /// between its ends.
    /// </summary>
    bool Reaches(Vector3 end, Vector3 at, int leg)
    {
        if (Meets(end, at)) return true;

        return Vector2.DistanceSquared(new(end.X, end.Z), new(at.X, at.Z)) <= 1 && MathF.Abs(end.Y - at.Y) < 100
            && OnGround(end) && OnGround(Before![leg]) && (leg == 0 || OnGround(Before[leg - 1]));

        bool OnGround(Vector3 p) => MathF.Abs(MathF.Max(Nav.TerrainHeight(p.X, p.Z), WorldWater.Height) - p.Y) < 20;
    }

    /// <summary>
    /// The way, then the path from point <paramref name="leg"/> on, with its road.
    /// </summary>
    PathResult Joined(IReadOnlyList<Vector3> way, int leg)
    {
        // The walker's path leaves out where it starts, so a point of it is one less than in the route.
        int moved = way.Count - 1 - leg;
        return new PathResult([.. way, .. Before!.AsSpan(leg)])
        {
            Exact = Exact == int.MaxValue ? int.MaxValue : Exact + moved + 1,
            RoadWaypoints = Road,
            RoadStartIndex = RoadIndex,
            RoadStopCursors = RoadStops is { } stops ? [.. stops.Select(s => Math.Max(way.Count - 2, s + moved))] : null,
            RoadExitChecked = RoadExit,
        };
    }
}
