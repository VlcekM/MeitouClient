using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A replica describes a corridor by local exit numbers. Only the server chooses the endpoints, walker dimensions and final waypoints.
/// </summary>
internal static class ClientCorridor
{
    /// <summary>
    /// The path worker reuses the bounded set of visited polygons between proposals.
    /// </summary>
    [ThreadStatic]
    static HashSet<long>? s_seen;

    /// <summary>
    /// Estimate a player human's costs with the player faction discount. The server checks the actual character's dimensions, water costs and road
    /// preference.
    /// </summary>
    static readonly NavAgent Player = NavAgent.Human with { Water = WaterCost.Uniform(NavAgent.Human.Water.Min * 0.5f), RoadPreference = 0.3f };

    /// <summary>
    /// Both ends on the same immutable view of the loaded meshes.
    /// </summary>
    readonly record struct Ends(NavRef Start, Vector3 From, NavRef Goal, Vector3 To);

    /// <summary>
    /// Leaves unloaded ground, recovery from off the mesh and escape from shut doors to the normal path service.
    /// </summary>
    static Ends? Resolve(NavQuery query, Vector3 from, Vector3 to)
    {
        var world = query.World;
        if (!world.Contains(WorldLayout.ZoneOf(from.X, from.Z)) || !world.Contains(WorldLayout.ZoneOf(to.X, to.Z))) return null;
        if (!NavmeshWalkability.IsOnMesh(world, from)) return null;
        if (!world.TryFindPolygon(from, NavQuery.StartSnap, out var start, out var a)) return null;
        if (query.IsDoorClosed(world.Mesh(start.Zone), start.Polygon)) return null;
        if (!world.TryFindGoalPolygon(to, out var goal, out var b)) return null;

        return new Ends(start, a, goal, b);
    }

    /// <summary>
    /// Direct neighbours (including wall slots), T junctions, then seams. No client number ever indexes a zone or polygon.
    /// </summary>
    static NavRef? Exit(NavWorld world, NavRef face, int index)
    {
        var mesh = world.Mesh(face.Zone);
        var neighbours = mesh.Neighbours[face.Polygon];
        if (index < neighbours.Length) return new NavRef(face.Zone, neighbours[index]);

        index -= neighbours.Length;
        var local = mesh.LinksOf(face.Polygon);
        if (index < local.Length / 2) return new NavRef(face.Zone, local[index * 2 + 1]);

        index -= local.Length / 2;
        var seams = world.LinksOf(face);
        return index < seams.Length ? seams[index].To : null;
    }

    /// <summary>
    /// Searches on the replica within the order's time budget. Trips that the road network takes are left to the server so client previews never
    /// bypass road routing. The preview stays local.
    /// </summary>
    internal static byte[]? Plan(NavmeshWalkability nav, Vector3 from, Vector3 to, long deadline, out List<Vector3> preview)
    {
        preview = [];
        if (Vector3.DistanceSquared(from, to) > RoadNetwork.LoadedMinTrip * RoadNetwork.LoadedMinTrip
            && nav.Roads?.HasRoute(new(from.X, from.Z), new(to.X, to.Z), Player.RoadPreference, 0) == true)
            return null;

        var query = new NavQuery(nav.World, nav.Doors);
        if (Resolve(query, from, to) is not { } ends) return null;

        var corridor = query.Propose(ends.Start, ends.From, ends.Goal, ends.To, Player, deadline);
        if (corridor is null || corridor.Polygons.Count > MoveRoutes.MaxSteps + 1) return null;

        var faces = corridor.Polygons;
        var route = new byte[faces.Count - 1];
        for (int i = 0; i < route.Length; i++)
        {
            int index = 0;
            while (Exit(query.World, faces[i], index) is { } next && next != faces[i + 1]) index++;
            if (index > byte.MaxValue || Exit(query.World, faces[i], index) is null) return null;

            route[i] = (byte)index;
        }

        preview = query.Pull(corridor, Player);
        if (preview.Count > 1) preview.RemoveAt(0);

        return route;
    }

    /// <summary>
    /// Reconstructs every crossing against current server geometry. Reject cycles, expensive detours (twice direct distance plus one door), and
    /// trips the road network takes (returning the thread-local road route in <paramref name="roadVia"/> so <see cref="PathService"/> does not
    /// search the road network a second time).
    /// </summary>
    internal static PathResult? Validate(IWalkability walkability, PathRequest request, byte[] route,
        out List<(Vector2 Point, float Width)>? roadVia, out bool roadsChecked)
    {
        roadVia = null;
        roadsChecked = false;
        if (route.Length > MoveRoutes.MaxSteps || NavmeshWalkability.Of(walkability) is not { } nav) return null;
        if (request.RoadPreference > 0 && Vector3.DistanceSquared(request.From, request.To) > RoadNetwork.LoadedMinTrip * RoadNetwork.LoadedMinTrip)
        {
            roadsChecked = true;
            if (nav.Roads?.RouteWithWidths(new(request.From.X, request.From.Z), new(request.To.X, request.To.Z), request.RoadPreference, 0)
                is { } via)
            {
                roadVia = via;
                return null;
            }
        }

        int version = nav.Doors.Version;
        var query = new NavQuery(nav.World, nav.Doors);
        if (Resolve(query, request.From, request.To) is not { } ends) return null;

        var agent = NavAdapter.AgentFor(request.Radius, request.Water, request.RoadPreference);
        var faces = new List<NavRef>(route.Length + 1) { ends.Start };
        var seen = s_seen ??= [];
        seen.Clear();
        seen.Add(ends.Start.Key);

        var at = ends.From;
        float cost = 0;
        foreach (byte index in route)
        {
            if (Exit(query.World, faces[^1], index) is not { Polygon: >= 0 } next || !seen.Add(next.Key)) return null;
            if (!query.TryCross(faces[^1], next, agent, ends.To, ref at, ref cost)) return null;

            faces.Add(next);
        }

        if (faces[^1] != ends.Goal) return null;

        cost += Vector3.Distance(at, ends.To) * query.TravelFactor(ends.Goal, agent);
        if (!float.IsFinite(cost) || cost > Vector3.Distance(ends.From, ends.To) * 2 + NavQuery.OpenDoorCost) return null;

        var points = query.Pull(new NavQuery.Corridor(faces, ends.From, ends.To, 0), agent);
        if (!ReferenceEquals(query.World, nav.World) || version != nav.Doors.Version) return null;

        return nav.FromWalker(request.From, new PathResult(points));
    }
}
