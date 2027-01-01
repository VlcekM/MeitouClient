using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A move or static-target order planned against the replica's streamed meshes. Only exit numbers go to the server.
/// </summary>
sealed class MovePrediction
{
    #region State

    /// <summary>
    /// The proposed exits by character.
    /// </summary>
    public Dictionary<CharacterId, byte[]> Routes { get; } = [];

    /// <summary>
    /// Local waypoints and the position they started at.
    /// </summary>
    readonly Dictionary<CharacterId, (Vector3 Start, List<Vector3> Path)> _paths = [];

    /// <summary>
    /// Planned start positions and local waypoints by character, for <see cref="WalkPrediction"/>.
    /// </summary>
    internal IReadOnlyDictionary<CharacterId, (Vector3 Start, List<Vector3> Path)> Paths => _paths;

    #endregion

    #region Planning

    /// <summary>
    /// Plans corridors for any supported <see cref="OrderCommand"/> (<see cref="MoveOrder"/> or a static-target order whose target is in
    /// <paramref name="latest"/>). Returns null when nothing can be planned.
    /// </summary>
    public static MovePrediction? PlanOrder(OrderCommand order, WorldSnapshot latest, WorldSnapshot shown, SeatEcho echo, IWalkability walk)
    {
        if (order is MoveOrder move) return Plan(move, latest, shown, echo, walk);
        if (NavmeshWalkability.Of(walk) is not { } nav) return null;
        if (StaticTargetOf(order, latest) is not { } resolved) return null;

        var goal = resolved.Target;
        if (!IsFinite(goal)) return null;
        if (walk.TryStand(goal.X, goal.Z, goal.Y, out float y)) goal.Y = y;

        var own = OwnCharacters(latest);
        var who = ResolveOrdered(resolved.Characters, latest, shown, echo, own, reverseImplicit: false);
        if (who.Count == 0) return null;
        if (resolved.SingleNearest && NearestStanding(who, own, goal) is { } nearest) who = [nearest];

        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 250;
        var prediction = new MovePrediction();
        int remaining = MoveRoutes.MaxBytes;
        for (int i = 0; i < who.Count && prediction.Routes.Count < MoveRoutes.MaxCharacters; i++)
        {
            if (Stopwatch.GetTimestamp() >= deadline) break;
            if (!own.TryGetValue(who[i], out var c) || c.Down || prediction.Routes.ContainsKey(c.Id)) continue;

            var from = StartOf(c, order.Queued);
            if (order is PickUpItemOrder && Simulation.Items.PickUps.InReach(from, goal)) continue;
            if (order is TalkOrder or OpenTrade && InteractionEcho.InTalkRange(from, c.Path.Count == 0, goal)) continue;

            var route = ClientCorridor.Plan(nav, from, goal, deadline, out var path);
            if (route is null || route.Length > remaining) continue;

            prediction.Routes.Add(c.Id, route);
            prediction._paths.Add(c.Id, (from, path));
            remaining -= route.Length;
        }

        return prediction.Routes.Count == 0 ? null : prediction;
    }

    /// <summary>
    /// Shares four milliseconds of search time across the formation. Unplanned members still receive the same order.
    /// </summary>
    public static MovePrediction? Plan(MoveOrder move, WorldSnapshot latest, WorldSnapshot shown, SeatEcho echo, IWalkability walk)
    {
        if (NavmeshWalkability.Of(walk) is not { } nav) return null;

        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 250;
        var own = OwnCharacters(latest);
        var who = ResolveOrdered(move.Characters, latest, shown, echo, own, reverseImplicit: true);
        if (who.Count == 0) return null;

        var kept = who.Select(id => move.Points?.ContainsKey(id) == true).ToArray();
        var spread = Formation.Scatter(who.Count, new Vector2(move.Target.X, move.Target.Z), kept);
        var prediction = new MovePrediction();
        int remaining = MoveRoutes.MaxBytes;
        for (int i = 0; i < who.Count && prediction.Routes.Count < MoveRoutes.MaxCharacters; i++)
        {
            if (Stopwatch.GetTimestamp() >= deadline) break;
            if (!own.TryGetValue(who[i], out var c) || c.Down || prediction.Routes.ContainsKey(c.Id)) continue;

            // A mounted rider travels above the navmesh. Only the server knows the flight path.
            if (latest.Rules.Christmas.Aboard(c.Id)) continue;

            var goal = kept[i] ? move.Points![c.Id] : new Vector3(spread[i].X, move.Target.Y, spread[i].Y);
            if (!IsFinite(goal)) continue;
            if (walk.TryStand(goal.X, goal.Z, goal.Y, out float y)) goal.Y = y;

            var from = StartOf(c, move.Queued);
            var route = ClientCorridor.Plan(nav, from, goal, deadline, out var path);
            if (route is null || route.Length > remaining) continue;

            prediction.Routes.Add(c.Id, route);
            prediction._paths.Add(c.Id, (from, path));
            remaining -= route.Length;
        }

        return prediction.Routes.Count == 0 ? null : prediction;
    }

    /// <summary>
    /// Where a planned corridor starts: the end of the character's current path for a queued order, else its current position.
    /// </summary>
    static Vector3 StartOf(CharacterSnapshot c, bool queued) =>
        queued && c.Path.Count > 0 ? c.Path[^1] : c.Position;

    /// <summary>
    /// Own living/downed characters in <paramref name="snapshot"/> by id.
    /// </summary>
    static Dictionary<CharacterId, CharacterSnapshot> OwnCharacters(WorldSnapshot snapshot) =>
        snapshot.Characters.Where(c => c.IsPlayer && c.Faction == snapshot.Viewer.Faction).ToDictionary(c => c.Id);

    /// <summary>
    /// Resolves the ordered character ids, swapping carried members for their carriers as <c>OrderGiver.ToCarriers</c> does.
    /// </summary>
    static IReadOnlyList<CharacterId> ResolveOrdered(IReadOnlyList<CharacterId> characters, WorldSnapshot latest, WorldSnapshot shown,
        SeatEcho echo, Dictionary<CharacterId, CharacterSnapshot> own, bool reverseImplicit)
    {
        if (characters.Count > 0) return PlayerInterface.Takers(characters, own.GetValueOrDefault);

        // The server swaps a carried member for its carrier before it reverses an implicit move's selection (OrderGiver.ToCarriers).
        var ordered = echo.OrderedSelection(shown, own);
        var forward = PlayerInterface.Takers([.. Enumerable.Reverse(ordered)], own.GetValueOrDefault);
        return reverseImplicit ? [.. Enumerable.Reverse(forward)] : forward;
    }

    /// <summary>
    /// The character in <paramref name="who"/> nearest <paramref name="goal"/> in X/Z that stands free; null when none qualifies.
    /// </summary>
    static CharacterId? NearestStanding(IReadOnlyList<CharacterId> who, Dictionary<CharacterId, CharacterSnapshot> own, Vector3 goal)
    {
        CharacterId? best = null;
        float bestDistance = float.MaxValue;
        foreach (var id in who)
        {
            if (!own.TryGetValue(id, out var c) || c.Down || !c.CarriedBy.IsNone) continue;

            float dx = c.Position.X - goal.X, dz = c.Position.Z - goal.Z;
            float distance = dx * dx + dz * dz;
            if (distance >= bestDistance) continue;

            (best, bestDistance) = (id, distance);
        }

        return best;
    }

    /// <summary>
    /// Whether all components of <paramref name="point"/> are finite.
    /// </summary>
    static bool IsFinite(Vector3 point) => float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);

    #endregion

    #region Static targets

    /// <summary>
    /// Resolves the characters, target world position, and whether the server picks only the single nearest character for a static-target order;
    /// null when <paramref name="order"/> is not a supported static-target order or its target is not in <paramref name="snapshot"/>.
    /// </summary>
    static (IReadOnlyList<CharacterId> Characters, Vector3 Target, bool SingleNearest)? StaticTargetOf(OrderCommand order, WorldSnapshot snapshot) =>
        order switch
        {
            OpenContainerOrder o when LockedOwner(snapshot, o.Fixture) is { } owner => owner != snapshot.Viewer.Faction
                && ContainerOrSite(snapshot, o.Fixture) is { } p ? (o.Characters, p, false) : null,
            OpenContainerOrder o when ContainerOrSite(snapshot, o.Fixture) is { } p => (o.Characters, p, true),
            PickUpItemOrder o when GroundItem(snapshot, o.Item) is { } p => (o.Characters, p, true),
            PickLockOrder o when PickLockTarget(snapshot, o) is { } p => (o.Characters, p, false),
            DoorOrder o when Door(snapshot, o.Door) is { } p => (o.Characters, p, false),
            DoorLockOrder o when DoorOrCage(snapshot, o.Door) is { } p => (o.Characters, p, true),
            ForceLockOrder o when LockFixture(snapshot, o.Fixture) is { } p => (o.Characters, p, o.Force != LockForce.Strength),
            UseBedOrder o when Bed(snapshot, o.Bed) is { } p => (o.Characters, p, true),
            UseTurretOrder o when Site(snapshot, o.Site) is { } p => (o.Characters, p, true),
            OperateOrder o when Site(snapshot, o.Site) is { } p => (o.Characters, p, false),
            DisposeCorpseOrder o when Site(snapshot, o.Site) is { } p => (o.Characters, p, false),
            TalkOrder o when CharacterPosition(snapshot, o.Target) is { } p => ([o.Talker], p, false),
            OpenTrade o when CharacterPosition(snapshot, o.Trader) is { } p => ([o.Customer], p, false),
            _ => null,
        };

    /// <summary>
    /// World position of character <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? CharacterPosition(WorldSnapshot snapshot, CharacterId id)
    {
        for (int i = 0; i < snapshot.Characters.Count; i++)
            if (snapshot.Characters[i].Id == id) return snapshot.Characters[i].Position;

        return null;
    }

    /// <summary>
    /// World position of a container fixture or machine site <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? ContainerOrSite(WorldSnapshot snapshot, string id)
    {
        foreach (var c in snapshot.Containers)
            if (c.Id == id) return c.Position;

        return Site(snapshot, id);
    }

    /// <summary>
    /// The owning faction of container <paramref name="id"/> in <paramref name="snapshot"/> while it is locked (-1: nobody's), null for an open one or
    /// none: every ordered character goes to another's locked one, nobody to the player's own.
    /// </summary>
    static int? LockedOwner(WorldSnapshot snapshot, string id)
    {
        foreach (var c in snapshot.Containers)
            if (c.Id == id) return c.Locked ? c.Owner : null;

        return null;
    }

    /// <summary>
    /// World position of ground item <paramref name="itemId"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? GroundItem(WorldSnapshot snapshot, int itemId)
    {
        foreach (var item in snapshot.GroundItems)
            if (item.Id == itemId) return item.Position;

        return null;
    }

    /// <summary>
    /// World position of a <see cref="PickLockOrder"/>'s cage or prisoner in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? PickLockTarget(WorldSnapshot snapshot, PickLockOrder order)
    {
        if (order.Cage is { } cageId) return Cage(snapshot, cageId);

        foreach (var cage in snapshot.Cages)
            if (cage.Occupant == order.Prisoner) return cage.Position;

        foreach (var c in snapshot.Characters)
            if (c.Id == order.Prisoner) return c.Position;

        return null;
    }

    /// <summary>
    /// World position of door <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? Door(WorldSnapshot snapshot, string id)
    {
        foreach (var d in snapshot.DoorPicks)
            if (d.Id == id) return d.Position;

        return null;
    }

    /// <summary>
    /// World position of cage <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? Cage(WorldSnapshot snapshot, string id)
    {
        foreach (var c in snapshot.Cages)
            if (c.Id == id) return c.Position;

        return null;
    }

    /// <summary>
    /// World position of door or cage <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? DoorOrCage(WorldSnapshot snapshot, string id) => Door(snapshot, id) ?? Cage(snapshot, id);

    /// <summary>
    /// World position of a lockable fixture (door, container, or cage) <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? LockFixture(WorldSnapshot snapshot, string id)
    {
        if (Door(snapshot, id) is { } door) return door;
        foreach (var c in snapshot.Containers)
            if (c.Id == id) return c.Position;

        return Cage(snapshot, id);
    }

    /// <summary>
    /// World position of bed <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? Bed(WorldSnapshot snapshot, string id)
    {
        foreach (var b in snapshot.Beds)
            if (b.Id == id) return b.Position;

        return null;
    }

    /// <summary>
    /// World position of building or work site <paramref name="id"/> in <paramref name="snapshot"/>; null when absent.
    /// </summary>
    static Vector3? Site(WorldSnapshot snapshot, string id)
    {
        foreach (var b in snapshot.Buildings)
            if (b.Id == id) return b.Position;
        foreach (var w in snapshot.WorkSites)
            if (w.Id == id) return w.Position;
        foreach (var s in snapshot.Sites)
            if (s.Id == id) return s.Position;

        return null;
    }

    #endregion

    #region Preview

    /// <summary>
    /// Previews the route until the server moves the character. Moving only the current interpolation endpoint would replay the step each frame pair.
    /// </summary>
    public WorldSnapshot Show(WorldSnapshot snapshot)
    {
        CharacterSnapshot[]? shown = null;
        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            if (!_paths.TryGetValue(c.Id, out var plan) || c.Down || c.Position != plan.Start || plan.Path.Count == 0) continue;

            shown ??= [.. snapshot.Characters];
            var copy = c.Copy();
            copy.Path = plan.Path;
            copy.PathExact = int.MaxValue;

            shown[i] = copy;
        }

        return shown is null ? snapshot : snapshot with { Characters = shown };
    }

    #endregion
}
