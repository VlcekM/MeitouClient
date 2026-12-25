using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// A building standing or queued whose snap sockets a ghost may join: its data, place and turn, a queued ghost's footprint boxes, and its standing id
/// and whether it comes from the level data.
/// </summary>
readonly record struct SocketHost(
    BuildingBuildData Building, Vector3 Position, Quaternion Rotation, FootprintBox[]? Boxes = null, string? Id = null, bool IsLevel = false);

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
    /// How much nearer than it is the socket the ghost holds counts, so it does not flicker between two or at the edge of reach (engine choice).
    /// </summary>
    const float HeldEase = 3;

    /// <summary>
    /// The most a socket may stand above or below the ghost's own to be picked across the ground (engine choice: under a level's height, over the
    /// rise of a slope along one piece); the view ray picks at any height.
    /// </summary>
    const float MostRise = 40;

    /// <summary>
    /// How far round the ghost's own sockets nearby buildings are looked at (engine choice: past a large piece's sockets), and how far back along the
    /// pointer's view ray, for a raised edge seen at a low angle.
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
    /// How far a building's foot may stand from the raised surface under it and still count as standing on it, and how far above the terrain a
    /// surface must sit to count as raised (matching <c>SurfaceMoveHit</c>'s climb threshold; engine choices).
    /// </summary>
    const float SurfaceReach = 8, RaisedMinHeight = 5, SurfaceProbeLift = 2;

    /// <summary>
    /// Position tolerance (world units) and quaternion dot threshold for matching a met host in <see cref="PlacementQuery.Ignore"/>.
    /// </summary>
    const float HostPositionTolerance = 1e-2f, HostRotationDot = 0.99999f;

    /// <summary>
    /// What the pointer is on: the view ray under it and the point it meets.
    /// </summary>
    internal readonly record struct Pointer(Vector3 Origin, Vector3 Direction, Vector3 Hit);

    /// <summary>
    /// Host lookups a snapped candidate needs at its new place: its parts, carrier floor, raised walkable surface, raised pass-through filter, indoor
    /// floor probe, and whether placement checks judge candidates (false in the level editor).
    /// </summary>
    internal readonly record struct SnapContext(
        Func<string, Vector3, IReadOnlyList<PlacedMesh>> PartsAt,
        Func<Vector3, Simulation.Carriers.CarrierId?>? CarrierAt = null,
        Func<Vector3, float?>? SurfaceBelow = null,
        Func<string, bool>? RaisedPassThrough = null,
        Func<Vector3, GhostFloor?>? FloorAt = null,
        bool CheckPlacement = true);

    /// <summary>
    /// The snapped query, the socket point it joined, and its already-evaluated placement verdict.
    /// </summary>
    internal readonly record struct SnapResult(PlacementQuery Query, Vector3 At, PlacementFailure Failure, string? Refusal);

    /// <summary>
    /// A socket of a host, in the world: its host's index, its point, its unit 3D outward direction, and its horizontal outward yaw.
    /// </summary>
    readonly record struct Edge(int HostIndex, SocketHost Host, SnapSocket Socket, Vector3 At, Vector3 Outward, float Yaw);

    /// <summary>
    /// The held piece's place and turn on <paramref name="Edge"/>, and how good a match it is (smallest first): the nearest to the view ray, then the
    /// nearest across the ground, then the least turn.
    /// </summary>
    readonly record struct Match(Edge Edge, Vector3 Position, Quaternion Rotation, (float Ray, float Flat, float Turn) Rank);

    #region Snapping

    /// <summary>
    /// The query at the best socket that lets it stand (the nearest when none does, so the ghost shows why; or the nearest directly when placement
    /// checks are off), the point it snapped to, and its placement verdict; null when none is in reach.
    /// </summary>
    /// <param name="query">The ghost where it would stand by itself.</param>
    /// <param name="hosts">The buildings it may join.</param>
    /// <param name="context">Host lookups at the snapped position and whether placement rules judge candidates.</param>
    /// <param name="pointer">The pointer; null when only the piece's own ends pick a socket (a piece being moved).</param>
    /// <param name="held">The point snapped to last frame, which counts as <see cref="HeldEase"/> nearer.</param>
    internal static SnapResult? Find(PlacementQuery query, IEnumerable<SocketHost> hosts, SnapContext context, Pointer? pointer = null,
        Vector3? held = null)
    {
        var edges = Edges(hosts);
        var matches = new List<Match>();
        foreach (var edge in edges)
        {
            bool? taken = null;
            foreach (var socket in query.Building.SnapSockets)
            {
                if (!edge.Socket.Takes(socket) || Rank(query, edge, socket, pointer, held) is not { } rank) continue;
                if (taken ??= Taken(edge, edges)) break;

                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, LocalTurn(edge.Socket, socket));
                var rotation = Quaternion.Normalize(PlacementCheck.Normalised(edge.Host.Rotation) * turn);
                var position = edge.At - Vector3.Transform(socket.Position * query.Building.Scale, rotation);
                matches.Add(new Match(edge, position, rotation, rank));
            }
        }
        if (matches.Count == 0) return null;

        matches.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        if (!context.CheckPlacement)
        {
            var first = AtMatch(query, matches[0], edges, context);
            return new SnapResult(first, matches[0].Edge.At, PlacementFailure.None, null);
        }

        SnapResult? nearest = null;
        foreach (var match in matches)
        {
            var at = AtMatch(query, match, edges, context);
            var failure = PlacementCheck.Evaluate(at, out string? refusal);
            if (failure == PlacementFailure.None) return new SnapResult(at, match.Edge.At, failure, refusal);

            nearest ??= new SnapResult(at, match.Edge.At, failure, refusal);
        }

        return nearest;
    }

    /// <summary>
    /// The circle (X, Z) in which nearby buildings can offer <paramref name="query"/> a socket: round the ghost and back along the view ray.
    /// </summary>
    internal static (Vector2 Centre, float Radius) LevelArea(PlacementQuery query, Pointer? pointer)
    {
        var ghost = new Vector2(query.Position.X, query.Position.Z);
        float maxSocket = 0;
        var sockets = query.Building.SnapSockets;
        for (int i = 0; i < sockets.Count; i++)
        {
            float length = sockets[i].Position.Length();
            if (length > maxSocket) maxSocket = length;
        }

        float reach = LevelReach + maxSocket * query.Building.Scale;
        if (pointer is not { } view) return (ghost, reach);

        var back = new Vector2(view.Origin.X, view.Origin.Z) - ghost;
        back *= MathF.Min(1, LevelViewReach / MathF.Max(1, back.Length()));
        return (ghost + back / 2, reach + back.Length() / 2);
    }

    /// <summary>
    /// The query passing every piece of <paramref name="hosts"/> its own sockets meet where it stands, however it came there, and keeping the joined
    /// slope check when at least one joint is met.
    /// </summary>
    internal static PlacementQuery Touching(PlacementQuery query, IEnumerable<SocketHost> hosts) =>
        PassMet(query, Edges(hosts), markJoined: true);

    /// <summary>
    /// The query at the joint's exact place and turn (leaning as the building it joins does), at the joint's height whatever the ground, passing
    /// every building it meets there. Re-probes its carrier, indoor floor details, and raised walkable surface at the snapped place.
    /// </summary>
    static PlacementQuery AtMatch(PlacementQuery query, Match match, List<Edge> edges, SnapContext context)
    {
        var carrier = context.CarrierAt is { } carrierAt ? carrierAt(match.Position) : null;
        var on = query.On;
        if (on is not null && match.Position != query.Position && context.FloorAt?.Invoke(match.Position) is { } probed
            && string.Equals(probed.Parent, on.Parent, StringComparison.Ordinal) && probed.Floor == on.Floor)
        {
            on = probed;
        }

        bool onWallTop = on is null && carrier is null && IsOnRaisedSurface(query, match, context);
        bool raised = carrier is not null || onWallTop;

        return PassMet(query with
        {
            Position = match.Position,
            Rotation = match.Rotation,
            Yaw = PlacementCheck.YawOf(match.Rotation),
            Parts = context.PartsAt(query.Building.Id, match.Position),
            On = on,
            Carrier = carrier,
            Surface = raised ? match.Position.Y : null,
            PassThrough = onWallTop ? query.PassThrough ?? context.RaisedPassThrough : carrier is not null ? query.PassThrough : null,
            StoodOn = null,
            Joined = true,
        }, edges);
    }

    /// <summary>
    /// Whether <paramref name="match"/> stands on a raised walkable surface outside the rooms (a wall top): at least <see cref="RaisedMinHeight"/>
    /// over the terrain and supported there by <see cref="SnapContext.SurfaceBelow"/> (falling back to <see cref="PlacementQuery.Surface"/> only
    /// when no surface probe is supplied).
    /// </summary>
    static bool IsOnRaisedSurface(PlacementQuery query, Match match, SnapContext context)
    {
        float ground = query.Services.Ground(match.Position.X, match.Position.Z);
        if (match.Position.Y <= ground + RaisedMinHeight) return false;
        if (context.SurfaceBelow is { } surfaceBelow)
        {
            return surfaceBelow(new Vector3(match.Position.X, match.Position.Y + SurfaceProbeLift, match.Position.Z)) is { } below
                && below > ground + RaisedMinHeight
                && MathF.Abs(below - match.Position.Y) <= SurfaceReach;
        }

        return query.Carrier is null && query.Surface is { } surface && MathF.Abs(surface - match.Edge.Host.Position.Y) <= SurfaceReach;
    }

    #endregion

    #region Picking

    /// <summary>
    /// Every socket of <paramref name="hosts"/> in the world.
    /// </summary>
    static List<Edge> Edges(IEnumerable<SocketHost> hosts)
    {
        var edges = new List<Edge>();
        int hostIndex = 0;
        foreach (var host in hosts)
        {
            var rotation = PlacementCheck.Normalised(host.Rotation);
            float fallbackYaw = PlacementCheck.YawOf(rotation);
            foreach (var socket in host.Building.SnapSockets)
            {
                var localOut = new Vector3(MathF.Sin(socket.Yaw), 0, MathF.Cos(socket.Yaw));
                var outward = Vector3.Normalize(Vector3.Transform(localOut, rotation));
                float horizSq = outward.X * outward.X + outward.Z * outward.Z;
                float yaw = horizSq > 1e-6f ? MathF.Atan2(outward.X, outward.Z) : fallbackYaw + socket.Yaw;
                edges.Add(new Edge(hostIndex, host, socket, InWorld(socket, host.Building, host.Position, rotation), outward, yaw));
            }
            hostIndex++;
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
        return outOfReach ? null : (seen, flat + rise, turn);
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
            if (other.HostIndex != edge.HostIndex && Vector3.DistanceSquared(other.At, edge.At) < JoinedWithin * JoinedWithin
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
    static PlacementQuery PassMet(PlacementQuery query, List<Edge> edges, bool markJoined = false)
    {
        List<SocketHost>? met = null;
        FootprintBox[]? ghostBoxes = null;
        foreach (var socket in query.Building.SnapSockets)
        {
            var at = InWorld(socket, query.Building, query.Position, query.Rotation);
            foreach (var edge in edges)
            {
                if (Vector3.DistanceSquared(at, edge.At) < JoinedWithin * JoinedWithin && edge.Socket.Takes(socket)
                    && OnlyTouches(query, edge, ref ghostBoxes))
                {
                    met ??= [];
                    met.Add(edge.Host);
                }
            }
        }
        if (met is null) return query;

        var previous = query.Ignore;
        return query with
        {
            Joined = query.Joined || markJoined,
            Ignore = (record, position, rotation) =>
                MatchesAny(met, record, position, rotation) || previous?.Invoke(record, position, rotation) == true,
        };
    }

    /// <summary>
    /// Whether <paramref name="record"/> at <paramref name="position"/> / <paramref name="rotation"/> is one of the met hosts. Level buildings are
    /// matched in X/Z because <see cref="PlacementServices.StaticAround"/> carries terrain-relative Y while
    /// <see cref="PlacementServices.PlacedAround"/> resolves absolute world Y.
    /// </summary>
    static bool MatchesAny(List<SocketHost> met, string record, Vector3 position, Quaternion rotation)
    {
        var norm = PlacementCheck.Normalised(rotation);
        for (int i = 0; i < met.Count; i++)
        {
            var h = met[i];
            if (!string.Equals(record, h.Building.Id, StringComparison.Ordinal)) continue;
            if (MathF.Abs(position.X - h.Position.X) > HostPositionTolerance || MathF.Abs(position.Z - h.Position.Z) > HostPositionTolerance)
                continue;
            if (!h.IsLevel && MathF.Abs(position.Y - h.Position.Y) > HostPositionTolerance) continue;
            if (MathF.Abs(Quaternion.Dot(norm, PlacementCheck.Normalised(h.Rotation))) > HostRotationDot) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the ghost and the building it joins reach at most <see cref="SeamTolerance"/> past each other along the joint's 3D outward direction
    /// (side-by-side) or along the host's up axis (stacked), by their collision, footprint boxes, or farm plant box; a building with none blocks
    /// nothing.
    /// </summary>
    static bool OnlyTouches(PlacementQuery query, Edge edge, ref FootprintBox[]? ghostBoxes)
    {
        if (SeparatedAlong(query, edge, edge.Outward, ref ghostBoxes)) return true;

        var up = Vector3.Transform(Vector3.UnitY, PlacementCheck.Normalised(edge.Host.Rotation));
        return SeparatedAlong(query, edge, up, ref ghostBoxes) || SeparatedAlong(query, edge, -up, ref ghostBoxes);
    }

    /// <summary>
    /// Whether the host lies behind and the ghost lies ahead of a plane perpendicular to <paramref name="direction"/>, overlapping by at most
    /// <see cref="SeamTolerance"/>.
    /// </summary>
    static bool SeparatedAlong(PlacementQuery query, Edge edge, Vector3 direction, ref FootprintBox[]? ghostBoxes)
    {
        float? host = FurthestHost(query, edge.Host, direction);
        if (host is null) return true;

        float? ghost = FurthestGhost(query, -direction, ref ghostBoxes);
        return ghost is null || host.Value + ghost.Value <= SeamTolerance;
    }

    /// <summary>
    /// How far <paramref name="host"/> reaches along unit 3D <paramref name="direction"/>: its collision, else its queued boxes, else its farm plant
    /// box; null without any of them.
    /// </summary>
    static float? FurthestHost(PlacementQuery query, SocketHost host, Vector3 direction)
    {
        if (query.Services.Footprint(host.Building.Id) is { } footprint)
            return FurthestFootprint(footprint, host.Position, host.Rotation, direction);
        if (host.Boxes is { Length: > 0 } boxes) return FurthestBoxes(boxes, direction);
        if (host.Id is { } id && query.Services.HasPlantBox(host.Building.Id)
            && query.Services.PlantBox(id, host.Building.Id, host.Position, host.Rotation) is { } plant)
            return FurthestBox(plant, direction);

        return null;
    }

    /// <summary>
    /// How far the ghost reaches along unit 3D <paramref name="direction"/>: its collision, else its footprint boxes (computed once on demand); null
    /// without either.
    /// </summary>
    static float? FurthestGhost(PlacementQuery query, Vector3 direction, ref FootprintBox[]? ghostBoxes)
    {
        if (query.Services.Footprint(query.Building.Id) is { } footprint)
            return FurthestFootprint(footprint, query.Position, query.Rotation, direction);

        ghostBoxes ??= PlacementCheck.FootprintBoxes(query);
        return ghostBoxes.Length > 0 ? FurthestBoxes(ghostBoxes, direction) : null;
    }

    /// <summary>
    /// Furthest reach of a <see cref="Simulation.Navigation.BuildingFootprint"/> along unit 3D <paramref name="direction"/>, using its 3D collision
    /// triangles when present and falling back to its 2D hull with vertical bounds.
    /// </summary>
    static float FurthestFootprint(Simulation.Navigation.BuildingFootprint footprint, Vector3 position, Quaternion rotation, Vector3 direction)
    {
        var rot = PlacementCheck.Normalised(rotation);
        var localDir = Vector3.Transform(direction, Quaternion.Conjugate(rot));
        float origin = Vector3.Dot(position, direction);

        var tris = footprint.Triangles;
        if (tris.Length > 0)
        {
            float max = float.NegativeInfinity;
            for (int i = 0; i < tris.Length; i++)
            {
                float d = Vector3.Dot(tris[i], localDir);
                if (d > max) max = d;
            }

            return origin + max;
        }

        var hull = footprint.Hull;
        float maxHull = hull.Length > 0 ? float.NegativeInfinity : 0;
        for (int i = 0; i < hull.Length; i++)
        {
            float d = hull[i].X * localDir.X + hull[i].Y * localDir.Z;
            if (d > maxHull) maxHull = d;
        }

        float yExt = MathF.Max(footprint.YMin * localDir.Y, footprint.YMax * localDir.Y);
        return origin + maxHull + yExt;
    }

    /// <summary>
    /// Furthest reach of <paramref name="boxes"/> along unit 3D <paramref name="direction"/>.
    /// </summary>
    static float FurthestBoxes(FootprintBox[] boxes, Vector3 direction)
    {
        float max = float.NegativeInfinity;
        for (int i = 0; i < boxes.Length; i++)
        {
            float d = FurthestBox(boxes[i], direction);
            if (d > max) max = d;
        }

        return max;
    }

    /// <summary>
    /// Furthest reach of one <see cref="FootprintBox"/> along unit 3D <paramref name="direction"/>.
    /// </summary>
    static float FurthestBox(FootprintBox box, Vector3 direction) =>
        Vector3.Dot(box.Centre, direction)
        + MathF.Abs(Vector3.Dot(box.Axes.X, direction)) * box.Half.X
        + MathF.Abs(Vector3.Dot(box.Axes.Y, direction)) * box.Half.Y
        + MathF.Abs(Vector3.Dot(box.Axes.Z, direction)) * box.Half.Z;

    #endregion
}
