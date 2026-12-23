using System.Numerics;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The snap of a building with snap sockets (<see cref="SnapSocket"/>; engine extension, docs/modding.md "Snap sockets"): the ghost, or a piece being
/// moved, takes the place and turn at which one of its sockets meets a free one of a building already standing or queued in the same place (the
/// terrain, or the same floor of the same building). A building without sockets is never looked at.
/// </summary>
static class SocketSnap
{
    /// <summary>
    /// How far across the ground from a socket the cursor, or the matching socket of the ghost, may be to snap to it (engine choice: under a third
    /// of a 5 m piece, so neighbouring sockets stay apart).
    /// </summary>
    const float Reach = 14;

    /// <summary>
    /// How far from the view ray a socket may be for the pointer to pick it in three dimensions (engine choice): a raised deck's edge, whose ground
    /// under the cursor lies far behind it.
    /// </summary>
    const float RayReach = 9;

    /// <summary>
    /// How much further the pointer may go before the ghost lets go of the socket it holds (engine choice), so it does not flicker at the edge.
    /// </summary>
    const float ReleaseMargin = 3;

    /// <summary>
    /// The most the ghost may be turned from facing a socket for its own end to pick that socket (engine choice); the cursor picks at any turn.
    /// </summary>
    const float MostTurn = MathF.PI / 4;

    /// <summary>
    /// The furthest two sockets may be apart to count as already joined (engine choice).
    /// </summary>
    const float JoinedWithin = 1;

    /// <summary>
    /// The most two footprints may overlap past the joint and still count as only touching there (engine choice).
    /// </summary>
    const float SeamTolerance = 0.25f;

    /// <summary>
    /// How far round the ghost's own sockets the level data's buildings are looked at (engine choice: past a large piece's sockets).
    /// </summary>
    const float LevelReach = 300;

    /// <summary>
    /// A socket of a building standing or queued, in the world: the building's record, place and turn, the socket, its point and the yaw out of it.
    /// </summary>
    readonly record struct Edge(string Record, Vector3 Position, Quaternion Rotation, SnapSocket Socket, Vector3 At, float Yaw);

    /// <summary>
    /// The held piece's place and turn on <paramref name="Edge"/>, and how good a match it is (smallest first): the socket already held, then the
    /// nearest to the view ray, then the nearest across the ground, then the least turn.
    /// </summary>
    readonly record struct Match(Edge Edge, Vector3 Position, Quaternion Rotation, (bool New, float Ray, float Flat, float Turn) Rank);

    /// <summary>
    /// The query at the best socket that lets it stand (the nearest when none does, so the ghost shows why) and the point it snapped to; null when
    /// none is in reach.
    /// </summary>
    /// <param name="query">The ghost where it would stand by itself.</param>
    /// <param name="buildingOf">A building's data by record id, null when unknown.</param>
    /// <param name="owner">Whose sites it may join; null for any (the level editor).</param>
    /// <param name="cursor">The point under the cursor; null when only the piece's own ends pick a socket (a piece being moved).</param>
    /// <param name="ray">The view ray under the cursor.</param>
    /// <param name="held">The point snapped to last frame, kept <see cref="ReleaseMargin"/> longer.</param>
    internal static (PlacementQuery Query, Vector3 At)? Find(PlacementQuery query, Func<string, BuildingBuildData?> buildingOf, int? owner,
        Vector3? cursor = null, (Vector3 Origin, Vector3 Direction)? ray = null, Vector3? held = null)
    {
        if (query.Building.SnapSockets.Count == 0) return null;

        var edges = Edges(query, buildingOf, owner);
        var matches = new List<Match>();
        foreach (var edge in edges)
        {
            foreach (var socket in query.Building.SnapSockets)
            {
                if (!edge.Socket.Takes(socket) || Rank(query, edge, socket, cursor, ray, held) is not { } rank || Taken(edge, edges)) continue;

                var rotation = Quaternion.Normalize(edge.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, LocalTurn(edge.Socket, socket)));
                var position = edge.At - Vector3.Transform(socket.Position * query.Building.Scale, rotation);
                matches.Add(new Match(edge, position, rotation, rank));
            }
        }
        if (matches.Count == 0) return null;

        matches.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        foreach (var match in matches)
        {
            var at = AtMatch(query, match, edges);
            if (PlacementCheck.Evaluate(at) == PlacementFailure.None) return (at, match.Edge.At);
        }

        return (AtMatch(query, matches[0], edges), matches[0].Edge.At);
    }

    /// <summary>
    /// The sockets of every building the ghost could join: <paramref name="owner"/>'s standing sites and the queued ghosts on the same floor of the
    /// same building (or on the terrain, or the same carrier), and on the terrain the level data's buildings. Furniture of the level data inside a
    /// building is not covered.
    /// </summary>
    static List<Edge> Edges(PlacementQuery query, Func<string, BuildingBuildData?> buildingOf, int? owner)
    {
        var edges = new List<Edge>();
        foreach (var site in query.Sites)
        {
            if (owner is { } faction && site.Owner != faction || site.Destroyed || site.Carrier != query.Carrier) continue;
            if (SamePlace(query, site.Parent, site.Floor)) Add(site.Record, site.Position, site.Rotation);
        }
        foreach (var queued in query.Queued)
            if (SamePlace(query, queued.Parent, queued.Floor)) Add(queued.Building.Id, queued.Position, queued.Rotation);

        if (query.On is null && query.Carrier is null)
        {
            float reach = LevelReach + query.Building.SnapSockets.Max(s => s.Position.Length()) * query.Building.Scale;
            foreach (var (_, record, position, rotation) in query.Services.PlacedAround(new Vector2(query.Position.X, query.Position.Z), reach,
                record => buildingOf(record) is { SnapSockets.Count: > 0 }))
                Add(record, position, rotation);
        }

        return edges;

        void Add(string record, Vector3 position, Quaternion rotation)
        {
            if (buildingOf(record) is not { SnapSockets: { Count: > 0 } sockets } building) return;

            float yaw = PlacementCheck.YawOf(rotation);
            foreach (var socket in sockets)
                edges.Add(new Edge(record, position, rotation, socket, position + Vector3.Transform(socket.Position * building.Scale, rotation),
                    yaw + socket.Yaw));
        }
    }

    /// <summary>
    /// Whether a building with this parent and floor stands where the ghost does: both on the terrain, or on the same floor of the same building.
    /// </summary>
    static bool SamePlace(PlacementQuery query, string? parent, int floor) =>
        string.Equals(parent, query.On?.Parent, StringComparison.Ordinal) && (parent is null || floor == query.Floor);

    /// <summary>
    /// How well the held piece's <paramref name="socket"/> matches <paramref name="edge"/>, or null out of reach: by the pointer, or by that socket's
    /// own place on the unsnapped ghost while it roughly faces the edge.
    /// </summary>
    static (bool New, float Ray, float Flat, float Turn)? Rank(PlacementQuery query, Edge edge, SnapSocket socket, Vector3? cursor,
        (Vector3 Origin, Vector3 Direction)? ray, Vector3? held)
    {
        bool current = held is { } at && Vector3.DistanceSquared(at, edge.At) < JoinedWithin * JoinedWithin;
        float margin = current ? ReleaseMargin : 0;
        float reach = Reach + margin, rayReach = RayReach + margin;
        float turn = MathF.Abs(MathF.IEEERemainder(edge.Yaw + MathF.PI - socket.Yaw - query.Yaw, MathF.Tau));

        float seen = ray is { } view ? RaySquared(view, edge.At) : float.PositiveInfinity;
        if (seen > rayReach * rayReach) seen = float.PositiveInfinity;

        float flat = cursor is { } point ? FlatSquared(point, edge.At) : float.PositiveInfinity;
        if (turn <= MostTurn)
        {
            var end = query.Position + Vector3.Transform(socket.Position * query.Building.Scale, query.Rotation);
            flat = MathF.Min(flat, FlatSquared(end, edge.At));
        }

        return float.IsPositiveInfinity(seen) && flat > reach * reach ? null : (!current, seen, flat, turn);
    }

    /// <summary>
    /// Whether another building's socket already meets this one.
    /// </summary>
    static bool Taken(Edge edge, List<Edge> edges)
    {
        foreach (var other in edges)
        {
            if (other.Position != edge.Position && Vector3.DistanceSquared(other.At, edge.At) < JoinedWithin * JoinedWithin
                && edge.Socket.Takes(other.Socket)) return true;
        }

        return false;
    }

    /// <summary>
    /// The held piece's turn from the edge's building at which its <paramref name="socket"/> faces <paramref name="host"/>.
    /// </summary>
    static float LocalTurn(SnapSocket host, SnapSocket socket) => MathF.IEEERemainder(host.Yaw + MathF.PI - socket.Yaw, MathF.Tau);

    /// <summary>
    /// The query at the joint's exact place and turn (leaning as the building it joins does), at the joint's height whatever the ground, passing
    /// every building it meets there.
    /// </summary>
    static PlacementQuery AtMatch(PlacementQuery query, Match match, List<Edge> edges)
    {
        var at = query with
        {
            Position = match.Position,
            Rotation = match.Rotation,
            Yaw = PlacementCheck.YawOf(match.Rotation),
            Surface = null,
            StoodOn = null,
            Joined = true,
        };
        var met = Met(at, edges);
        if (met.Count == 0) return at;

        return at with
        {
            Ignore = (record, position, rotation) => met.Any(e => record == e.Record && position == e.Position && rotation == e.Rotation)
                || query.Ignore?.Invoke(record, position, rotation) == true,
        };
    }

    /// <summary>
    /// The edges the snapped ghost's own sockets meet: the one it snapped to, and any other its far ends happen to close (the last piece of a ring),
    /// each only where the two footprints do no more than touch.
    /// </summary>
    static List<Edge> Met(PlacementQuery query, List<Edge> edges)
    {
        var met = new List<Edge>();
        foreach (var socket in query.Building.SnapSockets)
        {
            var at = query.Position + Vector3.Transform(socket.Position * query.Building.Scale, query.Rotation);
            foreach (var edge in edges)
                if (Vector3.DistanceSquared(at, edge.At) < JoinedWithin * JoinedWithin && edge.Socket.Takes(socket) && OnlyTouches(query, edge)) met.Add(edge);
        }

        return met;
    }

    /// <summary>
    /// Whether the footprints of the ghost and of the building it joins reach at most <see cref="SeamTolerance"/> past each other at the joint.
    /// </summary>
    static bool OnlyTouches(PlacementQuery query, Edge edge)
    {
        if (query.Services.Footprint(edge.Record) is not { } host || PlacementCheck.Hull(query) is not { } hull) return false;

        var outward = new Vector2(MathF.Sin(edge.Yaw), MathF.Cos(edge.Yaw));
        float hostEdge = host.Place(edge.Position, edge.Rotation).Max(p => Vector2.Dot(p, outward));
        return hostEdge - hull.Min(p => Vector2.Dot(p, outward)) <= SeamTolerance;
    }

    /// <summary>
    /// The squared distance across the ground.
    /// </summary>
    static float FlatSquared(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// The squared distance of <paramref name="point"/> from a view ray, infinite behind it.
    /// </summary>
    static float RaySquared((Vector3 Origin, Vector3 Direction) ray, Vector3 point)
    {
        var to = point - ray.Origin;
        float along = Vector3.Dot(ray.Direction, to);
        return along > 0 ? (to - ray.Direction * along).LengthSquared() : float.PositiveInfinity;
    }
}
