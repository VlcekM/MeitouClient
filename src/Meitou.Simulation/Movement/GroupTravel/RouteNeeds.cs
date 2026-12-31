using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// What a route must suit: the members' sizes (largest first), the slowest member's water costs, the closed buildings and the known snags.
/// </summary>
sealed record RouteNeeds(GroupTravelRules Rules, float[] Radii, WaterCost Water, IReadOnlySet<string> Barred, Snag[] Snags, WayMemory Memory)
{
    /// <summary>
    /// Whether the water on the way burns a member that swims in it (a region with acid water).
    /// </summary>
    public bool Burns { get; init; }

    /// <summary>
    /// The farthest from a snag that crossings are closed for a way round it.
    /// </summary>
    const float WideReach = 60;

    /// <summary>
    /// A route for the largest member that has one; the larger ones then go along it as far as they can. A route through a building that keeps a
    /// member out is swapped for one round it when there is one.
    /// </summary>
    /// <remarks>
    /// A search that runs into a dead end is made again with it remembered, so the group turns before it walks in; and it stays remembered.
    /// </remarks>
    /// <param name="current">The route the group is on, when nothing blocks it: another is only taken for a real gain. Null: any.</param>
    /// <param name="stretch">Only the next stretch of a route: the largest member has to get there, else the whole way is asked for.</param>
    public PathResult? Route(NavmeshWalkability nav, PathRequest r, bool roads, PathResult? current = null, bool stretch = false)
    {
        PathResult? found = null;
        float size = 0;
        foreach (float radius in stretch ? Radii.Take(1) : Radii.Length > 2 ? [Radii[0], Radii[^1], .. Radii[1..^1]] : Radii)
        {
            bool smallest = radius == Radii[^1];
            if (Planned(nav, r, roads, radius, out bool deadEnd) is not { } route)
            {
                // Where the smallest finds no way, nobody in between does.
                if (smallest) break;
                continue;
            }

            // For the largest even a way that only goes on into the unknown, unless a smaller member has a better one.
            if (found is null || !deadEnd) (found, size) = (route, radius);
            if (deadEnd ? smallest : !smallest || Radii.Length == 1) break;
        }

        if (found is null) return null;

        found = Refine(nav, found, NavAdapter.AgentFor(size, Water, 0));
        return current is not null ? RouteLoyalty.Choose(nav, this, current, found, size) : found;
    }

    /// <summary>
    /// Water that costs no more than land.
    /// </summary>
    public static readonly WaterCost FreeWater = WaterCost.Uniform(1);

    /// <summary>
    /// Whether a way through water may do where one round it does not: not where the water burns, nor where it slows nobody.
    /// </summary>
    public bool MaySwim => Rules.SmarterRoutes && !Burns && MathF.Max(Water.Shallow, MathF.Max(Water.Waist, Water.Deep)) > 1.01f;

    /// <summary>
    /// The route for one size, planned again round each dead end it runs into. <paramref name="deadEnd"/>: the last one still ends in one.
    /// </summary>
    PathResult? Planned(NavmeshWalkability nav, PathRequest r, bool roads, float radius, out bool deadEnd)
    {
        PathResult? found = null;
        deadEnd = false;
        for (int k = 0; k < 4; k++)
        {
            int known = Memory.Version;
            Vector3? shortOf = null;
            var next = Memory.Use(nav, radius, RouteCheck.RoadStretch(Rules, nav), guide => Search(nav, r, roads, radius, guide), out shortOf);
            if (next is null) break;

            found = next;
            deadEnd = shortOf is { } end && next.IsProvisional && RoutePlan.Meets(next.Points[Math.Max(0, next.Exact - 1)], end);
            // A road known to be shut from an earlier trip.
            if (!Memory.OffRoads && r.RoadWaypoints is null && next.RoadWaypoints is { } road && Memory.ShutsRoad(nav, road, radius))
            {
                Memory.OffRoads = true;
                continue;
            }

            // A road that ends at a dead end known before teaches nothing new, and is left all the same.
            bool roadEnds = Rules.SmarterRoutes && deadEnd && next.RoadWaypoints is not null;
            if (Memory.Version == known && !roadEnds || !next.IsProvisional) break;
            if (next.RoadWaypoints is not null) Memory.OffRoads = true;
        }

        return found;
    }

    /// <summary>
    /// One search for this size, along the road it is on when <paramref name="roads"/> is set; null: it leads nowhere.
    /// </summary>
    PathResult? Search(NavmeshWalkability nav, PathRequest r, bool roads, float radius, RouteGuide guide)
    {
        bool offRoads = Memory.OffRoads;
        var agent = NavAdapter.AgentFor(radius, Water, offRoads ? 0 : r.RoadPreference) with { Guide = guide };
        var found = roads && !offRoads && r.RoadWaypoints is { } stops
            ? nav.ContinueRoad(r.From, r.To, stops, r.RoadStartIndex, r.RoadExitChecked, agent)
            : nav.FindPath(r.From, r.To, agent);
        return found is { Found: true, IsDeadEnd: false } ? found : null;
    }

    /// <summary>
    /// The path with its detailed part led round snags and closed buildings. Where no way round all snags exists, round those that stop the next
    /// largest member too; as it was where there is none either.
    /// </summary>
    public PathResult Refine(NavmeshWalkability nav, PathResult path, NavAgent agent)
    {
        if (Snags.Length == 0 && Barred.Count == 0) return path;

        int exact = Math.Min(path.Exact, path.Points.Count);
        if (exact < 2) return path;

        // Both when a way round both exists, else round the buildings, else round the snags.
        int before = -1;
        foreach (float size in Radii.Prepend(float.MaxValue))
        {
            Snag[] snags = [.. Snags.Where(s => s.Radius <= size)];
            if (snags.Length == before) continue;

            before = snags.Length;
            if (Round(nav, path, exact, agent, snags, buildings: true) is { } both) return both;
            if (snags.Length > 0 && Barred.Count > 0 && Round(nav, path, exact, agent, snags, buildings: false) is { } round) return round;
        }

        return Round(nav, path, exact, agent, [], buildings: true) ?? path;
    }

    /// <summary>
    /// Whether the detailed part of a path goes through a spot that stops a walker of this radius.
    /// </summary>
    public bool Stopped(PathResult path, float radius)
    {
        int exact = Math.Min(path.Exact, path.Points.Count);
        return Snags.Any(s => s.Radius <= radius && Passes(path.Points, exact, s.At, MathF.Max(radius, 6) + 4));
    }

    /// <summary>
    /// The path led round what is asked for: <paramref name="path"/> itself when nothing of it is in the way, null when there is no way round.
    /// </summary>
    PathResult? Round(NavmeshWalkability nav, PathResult path, int exact, NavAgent agent, Snag[] snags, bool buildings)
    {
        var (from, to) = (path.Points[0], path.Points[exact - 1]);
        float body = MathF.Max(agent.Radius, 6);
        var rules = new CrossingRules { SnagReach = body };

        // A building the trip starts or ends in stays open.
        var open = new[] { nav.InteriorNear(from, 5), nav.InteriorNear(to, 5) };
        var points = path.Points;
        int count = exact;
        for (int k = 0; k < 6; k++)
        {
            int known = rules.Buildings.Count;
            if (buildings) AddBarred(nav, points, count, open, rules.Buildings);
            bool entered = rules.Buildings.Count > known;

            bool snagged = snags.Any(s => Passes(points, count, s.At, body + 4));
            if (!entered && !snagged) return k == 0 ? path : Joined(path, points, exact);

            // The narrow place round a snag can be one long polygon, its crossings farther from the spot than a body.
            if (snagged && rules.Snags.Count == 0) rules.Snags.AddRange(snags.Select(s => s.At));
            else if (snagged && rules.SnagReach >= WideReach) return null;
            else if (snagged) rules.SnagReach = MathF.Min(WideReach, rules.SnagReach * 3);

            var query = new NavQuery(nav.World, nav.Doors);
            var round = nav.Exact(query, from, to, agent with { Guide = rules });
            if (!round.Found || !RoutePlan.Meets(round.Points[^1], to)) return null;

            (points, count) = (round.Points, round.Points.Count);
        }

        return null;
    }

    /// <summary>
    /// The path with its detailed part replaced.
    /// </summary>
    static PathResult Joined(PathResult old, IReadOnlyList<Vector3> head, int exact)
    {
        Vector3[] points = [.. head, .. old.Points.Skip(exact)];
        // Its road stops all count as reached at the end of the new part.
        return old with
        {
            Points = points,
            Exact = old.Exact >= old.Points.Count ? int.MaxValue : head.Count,
            RoadStopCursors = old.RoadStopCursors is { } stops ? [.. stops.Select(_ => head.Count - 2)] : null,
        };
    }

    /// <summary>
    /// Whether the first <paramref name="count"/> points' legs come within <paramref name="reach"/> of a spot on its floor.
    /// </summary>
    internal static bool Passes(IReadOnlyList<Vector3> points, int count, Vector3 spot, float reach)
    {
        for (int i = 1; i < count; i++)
            if (SharedWay.SegmentDistance(new(spot.X, spot.Z), new(points[i - 1].X, points[i - 1].Z), new(points[i].X, points[i].Z), out float t) <= reach
                && MathF.Abs(float.Lerp(points[i - 1].Y, points[i].Y, t) - spot.Y) < 40)
                return true;

        return false;
    }

    /// <summary>
    /// Adds the buildings the path goes through that keep a member out, but for the <paramref name="open"/> ones.
    /// </summary>
    void AddBarred(NavmeshWalkability nav, IReadOnlyList<Vector3> points, int count, string?[] open, HashSet<string> into)
    {
        if (Barred.Count == 0) return;

        for (int i = 1; i < count; i++)
        {
            float length = Vector3.Distance(points[i - 1], points[i]);
            for (float d = 0; d <= length; d += 10)
                if (nav.InteriorNear(Vector3.Lerp(points[i - 1], points[i], length > 0 ? d / length : 0), 5) is { } inside
                    && Barred.Contains(inside) && !open.Contains(inside))
                    into.Add(inside);
        }
    }
}

/// <summary>
/// A spot that stops walkers of this radius and larger though the map has a way there, and the zone's map it was found on.
/// </summary>
sealed record Snag(Vector3 At, float Radius, ZoneNavMesh? Mesh);
