using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation;

/// <summary>
/// Shifts live world coordinates atomically in serial simulation phases for floating-origin and endless-world mods.
/// Updates characters (including active paths, stale in-flight path invalidation, and order queues), squads, platoons,
/// non-hibernated player buildings with their machines and outposts, and ground items.
/// </summary>
public static class WorldShift
{
    /// <summary>
    /// Shifts live coordinates in <paramref name="world"/> by <paramref name="deltaXz"/> (world X, Z).
    /// Serial phases only; throws if called during the parallel phase or with non-finite coordinates.
    /// </summary>
    /// <param name="world">World to shift.</param>
    /// <param name="deltaXz">Horizontal shift applied to coordinates in world units.</param>
    /// <param name="groundHeight">
    /// Optional height lookup evaluated at each character's shifted (X, Z) and shifted town centres.
    /// When null, existing Y coordinates are preserved (keeping indoor upper-floor heights unchanged).
    /// </param>
    /// <param name="shiftBuilding">
    /// Optional predicate selecting which non-hibernated runtime buildings shift. When null, all non-hibernated runtime buildings shift.
    /// </param>
    /// <param name="shiftUnloadedPlatoons">
    /// When false (default), only loaded platoons shift so unloaded towns elsewhere on the map stay put.
    /// When true, unloaded platoons shift as well.
    /// </param>
    public static void ShiftCoordinates(
        World world,
        Vector2 deltaXz,
        Func<float, float, float>? groundHeight = null,
        Predicate<BuildSite>? shiftBuilding = null,
        bool shiftUnloadedPlatoons = false)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!float.IsFinite(deltaXz.X) || !float.IsFinite(deltaXz.Y))
            throw new ArgumentException("Coordinate shift must be finite.", nameof(deltaXz));
        if (world.Characters.Phase == TablePhase.Parallel)
            throw new InvalidOperationException("WorldShift.ShiftCoordinates may only run in serial phases.");
        if (deltaXz == Vector2.Zero) return;

        var delta3 = new Vector3(deltaXz.X, 0f, deltaXz.Y);
        ShiftBuildings(world, deltaXz, delta3, groundHeight, shiftBuilding);
        ShiftCharacters(world, deltaXz, delta3, groundHeight);
        ShiftSquads(world, deltaXz);
        ShiftPlatoons(world, deltaXz, shiftUnloadedPlatoons);
        ShiftGroundItems(world, delta3);
    }

    /// <summary>
    /// Shifts non-hibernated runtime buildings, their machines, and their non-twin, non-hibernated outposts.
    /// </summary>
    static void ShiftBuildings(
        World world,
        Vector2 deltaXz,
        Vector3 delta3,
        Func<float, float, float>? groundHeight,
        Predicate<BuildSite>? shiftBuilding)
    {
        var shiftedTowns = new HashSet<int>();
        bool anyChanged = false;
        foreach (var site in world.Buildings.All)
        {
            if (site.LevelPlacement is not null || site.Hibernated) continue;
            if (shiftBuilding is not null && !shiftBuilding(site)) continue;

            var newPos = site.Position + delta3;
            world.Buildings.Move(site, newPos, site.Rotation);
            world.Machines.Find(site.Id)?.MoveTo(newPos);
            world.Fixtures.RelocateBuilding(site);
            if (site.Town > 0) shiftedTowns.Add(site.Town);
            anyChanged = true;
        }

        foreach (var town in world.Buildings.Towns)
        {
            if (town.Twin || world.Buildings.IsTownHibernated(town.Number)) continue;
            if (shiftBuilding is not null && !shiftedTowns.Contains(town.Number)) continue;

            float nx = town.Position.X + deltaXz.X;
            float nz = town.Position.Z + deltaXz.Y;
            float ny = groundHeight?.Invoke(nx, nz) ?? town.Position.Y;
            town.Position = new Vector3(nx, ny, nz);
            anyChanged = true;
        }

        if (anyChanged) world.Buildings.Changed();
    }

    /// <summary>
    /// Shifts live characters' hot state, active paths, in-flight path watermarks, movement goals, and order queues.
    /// </summary>
    static void ShiftCharacters(World world, Vector2 deltaXz, Vector3 delta3, Func<float, float, float>? groundHeight)
    {
        var table = world.Characters;
        var prev = table.PreviousMutable;
        var next = table.Next;
        bool anyShifted = false;

        for (int s = 0; s < table.HighWater; s++)
        {
            bool prevAlive = prev[s].Alive;
            bool nextAlive = next[s].Alive;
            if ((!prevAlive && !nextAlive) || table.Cold(s) is not { } cold) continue;

            if (prevAlive) ShiftHot(ref prev[s], cold, deltaXz, delta3, groundHeight);
            if (nextAlive) ShiftHot(ref next[s], cold, deltaXz, delta3, groundHeight);
            ShiftCold(cold, deltaXz, delta3);
            anyShifted = true;
        }

        if (anyShifted) table.NoteWorldShifted();
    }

    /// <summary>
    /// Shifts one hot buffer slot without touching cold state.
    /// </summary>
    static void ShiftHot(
        ref CharacterHot hot,
        CharacterCold cold,
        Vector2 deltaXz,
        Vector3 delta3,
        Func<float, float, float>? groundHeight)
    {
        hot.Position += delta3;
        if (groundHeight is not null)
            hot.Position.Y = groundHeight(hot.Position.X, hot.Position.Z);

        bool wasMoving = ((MoveFlags)hot.Flags & MoveFlags.AnyPath) != 0;
        hot.Flags = (ushort)(hot.Flags & ~(ushort)MoveFlags.Pending);
        if (wasMoving)
        {
            hot.Goal += deltaXz;
            if (cold.Path.Length == 0)
                hot.Flags = (ushort)((hot.Flags & ~(ushort)MoveFlags.HasPath) | (ushort)MoveFlags.NeedPath);
        }
    }

    /// <summary>
    /// Shifts one character's cold pathfinding, road route, and order state once per live slot.
    /// </summary>
    static void ShiftCold(CharacterCold cold, Vector2 deltaXz, Vector3 delta3)
    {
        cold.OrderQueue.ShiftPoints(delta3);
        for (int i = 0; i < cold.SecondList.Count; i++)
            cold.SecondList[i] = OrderQueue.ShiftEntry(cold.SecondList[i], delta3);

        if (cold.Path.Length > 0)
        {
            var shifted = new Vector3[cold.Path.Length];
            for (int i = 0; i < cold.Path.Length; i++) shifted[i] = cold.Path[i] + delta3;
            cold.Path = shifted;
        }

        if (cold.RoadRoute is { Length: > 0 } road)
        {
            var shiftedRoad = new RoadWaypoint[road.Length];
            for (int i = 0; i < road.Length; i++)
                shiftedRoad[i] = road[i] with { Position = road[i].Position + delta3 };
            cold.RoadRoute = shiftedRoad;
        }
        if (cold.RoadGoal != Vector2.Zero) cold.RoadGoal += deltaXz;
        if (cold.PathGoal != Vector2.Zero) cold.PathGoal += deltaXz;
        if (cold.WalkAnchor != Vector3.Zero) cold.WalkAnchor += delta3;
        if (cold.FollowLast != Vector3.Zero) cold.FollowLast += delta3;
        if (cold.SaidLocked is { } sl) cold.SaidLocked = (sl.Door, sl.Where + delta3);

        cold.PathStart += delta3;
        // Advance applied watermark past any pre-shift async path/splice queries so stale replies cannot overwrite shifted paths.
        cold.PathApplied = Math.Max(cold.PathApplied, Math.Max(cold.PathRequest, cold.SpliceRequest));
        cold.PathRequest = 0;
        cold.SpliceRequest = 0;
        cold.SplicePath = null;
        cold.MoveRoute = null;
        cold.SpliceGoal += deltaXz;
        cold.GoalHeightAt += deltaXz;
        if (cold.HoldPoint is { } hp) cold.HoldPoint = hp + delta3;
        if (cold.CentreOfMovement is { } cm) cold.CentreOfMovement = cm + delta3;
        if (cold.PursuitGoal != Vector3.Zero) cold.PursuitGoal += delta3;
        if (cold.BlockedAt != Vector2.Zero) cold.BlockedAt += deltaXz;
        cold.NearEnd = default;
        if (cold.GivenUpGoal != Vector2.Zero) cold.GivenUpGoal += deltaXz;
        if (cold.DoorWay is { } dw) cold.DoorWay = (dw.Goal + deltaXz, dw.Mode);
        if (cold.DoorSpot is { } ds) cold.DoorSpot = ds + delta3;
    }

    /// <summary>
    /// Shifts live squads' home centres and patrol points.
    /// </summary>
    static void ShiftSquads(World world, Vector2 deltaXz)
    {
        foreach (var sq in world.Squads.All)
        {
            sq.HomeCentre += deltaXz;
            if (sq.PatrolOrigin is { } origin) sq.PatrolOrigin = origin + deltaXz;
            if (sq.PatrolPoint is { } pp) sq.PatrolPoint = pp + deltaXz;
        }
    }

    /// <summary>
    /// Shifts loaded platoons (and unloaded platoons when <paramref name="shiftUnloaded"/> is true).
    /// </summary>
    static void ShiftPlatoons(World world, Vector2 deltaXz, bool shiftUnloaded)
    {
        foreach (var p in world.Platoons.All)
        {
            if (!shiftUnloaded && p.State != PlatoonState.Loaded) continue;

            p.Position += deltaXz;
            if (p.Saved is { PatrolOrigin: { } origin } saved) saved.PatrolOrigin = origin + deltaXz;
            if (p.Point is { } pt) p.Point = pt + deltaXz;
            if (p.CampaignGoal is { } cg) p.CampaignGoal = cg + deltaXz;
            if (p.RouteGoal is { } rg) p.RouteGoal = rg + deltaXz;
            if (p.ModGoal is { } mg) p.ModGoal = mg + deltaXz;
            if (p.Route is { } rt)
            {
                for (int i = 0; i < rt.Count; i++) rt[i] += deltaXz;
            }
        }
    }

    /// <summary>
    /// Shifts all loose ground items in one batched move.
    /// </summary>
    static void ShiftGroundItems(World world, Vector3 delta3)
    {
        var all = world.GroundItems.All;
        if (all.Count == 0) return;

        var moves = new GroundItemMove[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            var item = all[i];
            var rot = item.Rotation.LengthSquared() < 1e-12f ? Quaternion.Identity : item.Rotation;
            moves[i] = new GroundItemMove(item.Id, item.Position + delta3, rot);
        }

        world.GroundItems.Move(moves);
    }
}
