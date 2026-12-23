using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// A building standing or queued whose snap sockets a ghost may join: its data, place and turn, and a queued ghost's footprint boxes.
/// </summary>
readonly record struct SocketHost(BuildingBuildData Building, Vector3 Position, Quaternion Rotation, FootprintBox[]? Boxes = null);

/// <summary>
/// The snap of a building with snap sockets (<see cref="SnapSocket"/>; engine extension, docs/modding.md "Snap sockets"): the ghost, or a piece being
/// moved, takes the place and turn at which one of its sockets meets a free one of a building already standing or queued in the same place.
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
    /// How much nearer than it is the socket the ghost holds counts, so the ghost does not flicker between two or at the edge of reach (engine choice).
    /// </summary>
    const float HeldEase = 3;

    /// <summary>
    /// The most a socket may stand above or below the ghost's own to be picked across the ground (engine choice: under a level's height, over the
    /// rise of a slope along one piece); the view ray picks at any height.
    /// </summary>
    const float MostRise = 40;

    /// <summary>
    /// How far round the ghost's own sockets the level data's buildings are looked at (engine choice: past a large piece's sockets), and how far back
    /// along the pointer's view ray, for a raised edge seen at a low angle.
    /// </summary>
    const float LevelReach = 300, LevelViewReach = 1000;

    /// <summary>
    /// The most the ghost may be turned from facing a socket for its own end to pick that socket (engine choice); the cursor picks at any turn.
    /// </summary>
    const float MostTurn = MathF.PI / 4;

    /// <summary>
    /// The furthest two sockets may be apart to count as joined (engine choice).
    /// </summary>
    const float JoinedWithin = 1;

    /// <summary>
    /// The most two pieces may overlap past the joint and still count as only touching there (engine choice).
    /// </summary>
    const float SeamTolerance = 0.25f;

    /// <summary>
    /// How far a building's foot may stand from the raised surface under the cursor and still count as standing on it (engine choice).
    /// </summary>
    const float SurfaceReach = 8;

    /// <summary>
    /// What the pointer is on: the view ray under it and the point it meets.
    /// </summary>
    internal readonly record struct Pointer(Vector3 Origin, Vector3 Direction, Vector3 Hit);

    /// <summary>
    /// A socket of a host, in the world: its point and the yaw out of it.
    /// </summary>
    readonly record struct Edge(SocketHost Host, SnapSocket Socket, Vector3 At, float Yaw);

    /// <summary>
    /// The held piece's place and turn on <paramref name="Edge"/>, and how good a match it is (smallest first): the nearest to the view ray, then the
    /// nearest across the ground, then the least turn.
    /// </summary>
    readonly record struct Match(Edge Edge, Vector3 Position, Quaternion Rotation, (float Ray, float Flat, float Turn) Rank);

    #region Snapping

    /// <summary>
    /// The query at the best socket that lets it stand (the nearest when none does, so the ghost shows why) and the point it snapped to; null when
    /// none is in reach.
    /// </summary>
    /// <param name="query">The ghost where it would stand by itself.</param>
    /// <param name="hosts">The buildings it may join.</param>
    /// <param name="partsAt">A building's parts as they are at a place (a record may pick its meshes by where it stands).</param>
    /// <param name="pointer">The pointer; null when only the piece's own ends pick a socket (a piece being moved).</param>
    /// <param name="held">The point snapped to last frame, which counts as <see cref="HeldEase"/> nearer.</param>
    internal static (PlacementQuery Query, Vector3 At)? Find(PlacementQuery query, IEnumerable<SocketHost> hosts,
        Func<string, Vector3, IReadOnlyList<PlacedMesh>> partsAt, Pointer? pointer = null, Vector3? held = null)
    {
        var edges = Edges(hosts);
        var matches = new List<Match>();
        foreach (var edge in edges)
        {
            foreach (var socket in query.Building.SnapSockets)
            {
                if (!edge.Socket.Takes(socket) || Rank(query, edge, socket, pointer, held) is not { } rank || Taken(edge, edges)) continue;

                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, LocalTurn(edge.Socket, socket));
                var rotation = Quaternion.Normalize(PlacementCheck.Normalised(edge.Host.Rotation) * turn);
                var position = edge.At - Vector3.Transform(socket.Position * query.Building.Scale, rotation);
                matches.Add(new Match(edge, position, rotation, rank));
            }
        }
        if (matches.Count == 0) return null;

        matches.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        PlacementQuery? nearest = null;
        foreach (var match in matches)
        {
            var at = AtMatch(query, match, edges, partsAt);
            if (PlacementCheck.Evaluate(at) == PlacementFailure.None) return (at, match.Edge.At);

            nearest ??= at;
        }

        return (nearest!, matches[0].Edge.At);
    }

    /// <summary>
    /// The circle (X, Z) in which the level data's buildings can offer <paramref name="query"/> a socket: round the ghost and back along the view ray.
    /// </summary>
    internal static (Vector2 Centre, float Radius) LevelArea(PlacementQuery query, Pointer? pointer)
    {
        var ghost = new Vector2(query.Position.X, query.Position.Z);
        float reach = LevelReach + query.Building.SnapSockets.Max(s => s.Position.Length()) * query.Building.Scale;
        if (pointer is not { } view) return (ghost, reach);

        var back = new Vector2(view.Origin.X, view.Origin.Z) - ghost;
        back *= MathF.Min(1, LevelViewReach / MathF.Max(1, back.Length()));
        return (ghost + back / 2, reach + back.Length() / 2);
    }

    /// <summary>
    /// The query passing every piece of <paramref name="hosts"/> its own sockets meet where it stands, however it came there.
    /// </summary>
    internal static PlacementQuery Touching(PlacementQuery query, IEnumerable<SocketHost> hosts) => PassMet(query, Edges(hosts));

    /// <summary>
    /// The query at the joint's exact place and turn (leaning as the building it joins does), at the joint's height whatever the ground, passing
    /// every building it meets there. It keeps the raised surface or carrier's floor under the cursor only when the joined building stands on it too.
    /// </summary>
    static PlacementQuery AtMatch(PlacementQuery query, Match match, List<Edge> edges, Func<string, Vector3, IReadOnlyList<PlacedMesh>> partsAt)
    {
        bool raised = query.Carrier is not null
            || query.Surface is { } surface && MathF.Abs(surface - match.Edge.Host.Position.Y) <= SurfaceReach;
        return PassMet(query with
        {
            Position = match.Position,
            Rotation = match.Rotation,
            Yaw = PlacementCheck.YawOf(match.Rotation),
            Parts = partsAt(query.Building.Id, match.Position),
            Surface = raised ? match.Position.Y : null,
            PassThrough = raised ? query.PassThrough : null,
            StoodOn = null,
            Joined = true,
        }, edges);
    }

    #endregion

    #region Picking

    /// <summary>
    /// Every socket of <paramref name="hosts"/> in the world.
    /// </summary>
    static List<Edge> Edges(IEnumerable<SocketHost> hosts)
    {
        var edges = new List<Edge>();
        foreach (var host in hosts)
        {
            float yaw = PlacementCheck.YawOf(host.Rotation);
            foreach (var socket in host.Building.SnapSockets)
                edges.Add(new Edge(host, socket, InWorld(socket, host.Building, host.Position, host.Rotation), yaw + socket.Yaw));
        }

        return edges;
    }

    /// <summary>
    /// How well the held piece's <paramref name="socket"/> matches <paramref name="edge"/>, or null out of reach: by the pointer, or by that socket's
    /// own place on the unsnapped ghost while it roughly faces the edge.
    /// </summary>
    static (float Ray, float Flat, float Turn)? Rank(PlacementQuery query, Edge edge, SnapSocket socket, Pointer? pointer, Vector3? held)
    {
        float ease = held is { } at && Vector3.Distance(at, edge.At) < JoinedWithin ? HeldEase : 0;
        var end = InWorld(socket, query.Building, query.Position, query.Rotation);
        float turn = MathF.Abs(MathF.IEEERemainder(edge.Yaw + MathF.PI - socket.Yaw - query.Yaw, MathF.Tau));
        float rise = MathF.Abs(end.Y - edge.At.Y);

        float seen = pointer is { } view ? SeenFrom(view, edge.At) - ease : float.PositiveInfinity;
        if (seen > RayReach) seen = float.PositiveInfinity;

        float flat = float.PositiveInfinity;
        if (rise <= MostRise)
        {
            if (pointer is { } on) flat = BuildMode.FlatDistance(on.Hit, edge.At);
            if (turn <= MostTurn) flat = MathF.Min(flat, BuildMode.FlatDistance(end, edge.At));
        }
        flat -= ease;
        if (flat > Reach) flat = float.PositiveInfinity;

        bool outOfReach = float.IsPositiveInfinity(seen) && float.IsPositiveInfinity(flat);
        return outOfReach ? null : (MathF.Max(0, seen), MathF.Max(0, flat) + rise, turn);
    }

    /// <summary>
    /// The distance of <paramref name="point"/> from the pointer's view ray, infinite behind the camera and past what the ray meets.
    /// </summary>
    static float SeenFrom(Pointer pointer, Vector3 point)
    {
        var (distance, along) = GhostSnap.FromRay((pointer.Origin, pointer.Direction), point);
        return along > 0 && along <= Vector3.Distance(pointer.Origin, pointer.Hit) + RayReach ? distance : float.PositiveInfinity;
    }

    /// <summary>
    /// Whether another building's socket already meets this one.
    /// </summary>
    static bool Taken(Edge edge, List<Edge> edges)
    {
        foreach (var other in edges)
        {
            if (other.Host.Position != edge.Host.Position && Vector3.DistanceSquared(other.At, edge.At) < JoinedWithin * JoinedWithin
                && edge.Socket.Takes(other.Socket)) return true;
        }

        return false;
    }

    /// <summary>
    /// The held piece's turn from the edge's building at which its <paramref name="socket"/> faces <paramref name="host"/>.
    /// </summary>
    static float LocalTurn(SnapSocket host, SnapSocket socket) => MathF.IEEERemainder(host.Yaw + MathF.PI - socket.Yaw, MathF.Tau);

    /// <summary>
    /// The point of <paramref name="socket"/> on a building standing at <paramref name="position"/>, turned by <paramref name="rotation"/>.
    /// </summary>
    static Vector3 InWorld(SnapSocket socket, BuildingBuildData building, Vector3 position, Quaternion rotation) =>
        position + Vector3.Transform(socket.Position * building.Scale, PlacementCheck.Normalised(rotation));

    #endregion

    #region Pieces met at a joint

    /// <summary>
    /// The query passing the piece it snapped to and any other its far ends happen to close on (the last piece of a ring), each only where the two do
    /// no more than touch.
    /// </summary>
    static PlacementQuery PassMet(PlacementQuery query, List<Edge> edges)
    {
        var met = new List<SocketHost>();
        foreach (var socket in query.Building.SnapSockets)
        {
            var at = InWorld(socket, query.Building, query.Position, query.Rotation);
            foreach (var edge in edges)
            {
                if (Vector3.DistanceSquared(at, edge.At) < JoinedWithin * JoinedWithin && edge.Socket.Takes(socket) && OnlyTouches(query, edge))
                    met.Add(edge.Host);
            }
        }
        if (met.Count == 0) return query;

        return query with
        {
            Ignore = (record, position, rotation) =>
                met.Any(h => record == h.Building.Id && position == h.Position && rotation == h.Rotation)
                || query.Ignore?.Invoke(record, position, rotation) == true,
        };
    }

    /// <summary>
    /// Whether the ghost and the building it joins reach at most <see cref="SeamTolerance"/> past each other at the joint, by their collision or, for
    /// one without any, by its footprint boxes; a building with neither blocks nothing.
    /// </summary>
    static bool OnlyTouches(PlacementQuery query, Edge edge)
    {
        var outward = new Vector2(MathF.Sin(edge.Yaw), MathF.Cos(edge.Yaw));
        float? host = Furthest(query, edge.Host.Building.Id, edge.Host.Position, edge.Host.Rotation, edge.Host.Boxes, outward);
        float? ghost = Furthest(query, query.Building.Id, query.Position, query.Rotation, PlacementCheck.FootprintBoxes(query), -outward);
        return host is null || ghost is null || host + ghost <= SeamTolerance;
    }

    /// <summary>
    /// How far a building reaches along <paramref name="direction"/> (X, Z): its collision's footprint, else its footprint <paramref name="boxes"/>;
    /// null without either.
    /// </summary>
    static float? Furthest(PlacementQuery query, string record, Vector3 position, Quaternion rotation, FootprintBox[]? boxes, Vector2 direction)
    {
        if (query.Services.Footprint(record) is { } footprint) return footprint.Place(position, rotation).Max(p => Vector2.Dot(p, direction));
        if (boxes is not { Length: > 0 }) return null;

        var along = new Vector3(direction.X, 0, direction.Y);
        return boxes.Max(b => Vector3.Dot(b.Centre, along) + MathF.Abs(Vector3.Dot(b.Axes.X, along)) * b.Half.X
            + MathF.Abs(Vector3.Dot(b.Axes.Y, along)) * b.Half.Y + MathF.Abs(Vector3.Dot(b.Axes.Z, along)) * b.Half.Z);
    }

    #endregion
}
