using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// Shared multi-user furniture support on <see cref="ProductionSystem"/> (<see cref="FurnitureUse"/> and <see cref="IFurniturePolicy"/>,
/// docs/modding.md "Furniture use"): resolves each user's reserved node on machines, training dummies, and seats through <see cref="World.Furniture"/>,
/// holds waiting crews until ready, keeps shared clip clocks in step, and exposes <see cref="FurnitureUsers"/>.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// Default HUD goal text shown while an operator waits at a registered multi-user machine or training dummy for coworkers to arrive.
    /// </summary>
    public const string WaitingForCoworkers = "Waiting for coworkers";

    /// <summary>
    /// Flat distance within which a worker or sitter counts as standing directly on its reserved furniture node.
    /// </summary>
    const float DirectSpotReach = 2;

    /// <summary>
    /// Squared flat distance within which a finished walk's <see cref="CharacterHot.Goal"/> matches the worker's reserved furniture node.
    /// </summary>
    const float WalkGoalMatchSq = 1;

    /// <summary>
    /// The resolved node, world placement, facing, rule, and kind for one operator or sitter on registered shared furniture.
    /// </summary>
    readonly record struct WorkSpot(Vector3 At, float Yaw, int Node, FurnitureUse Use, FurnitureKind Kind);

    /// <summary>
    /// Registered shared furniture rules passed from <see cref="SimulationExtensions.Furniture"/>; wired onto <see cref="World.Furniture"/> when the
    /// world is created.
    /// </summary>
    public IReadOnlyDictionary<string, FurnitureUse>? Furniture { get; set; }

    /// <summary>
    /// The game database, read by <see cref="World"/> when configuring <see cref="World.Furniture"/>.
    /// </summary>
    internal Meitou.Data.GameDatabase Database => _db;

    /// <summary>
    /// Classifies a machine for <see cref="World.Furniture"/>.
    /// </summary>
    static FurnitureKind FurnitureKindOf(Machine m) =>
        m.Data.IsSeat ? FurnitureKind.Seat : m.Data.IsTraining ? FurnitureKind.Training : FurnitureKind.Machine;

    /// <summary>
    /// Whether <paramref name="m"/> participates in shared furniture node reservations (machines, training dummies, and seats; excludes turrets,
    /// automatic machines, and plain storages).
    /// </summary>
    static bool UsesFurnitureSpots(Machine m) =>
        m.Data.IsSeat || m.Data.IsTraining || (m.Data.Operable && !m.Data.IsAutomatic && m.Data.Function != ObjectRanges.TurretFunction);

    /// <summary>
    /// Whether character <paramref name="slot"/> has an existing or available allowed node on <paramref name="site"/> when its building record is
    /// registered in <see cref="World.Furniture"/>; always true for unregistered buildings and excluded machine kinds. Serial phases only.
    /// </summary>
    bool HasFurnitureSpot(World world, int slot, BuildSite site, Machine m)
    {
        if (!world.Furniture.HasRegistered || !UsesFurnitureSpots(m)) return true;
        if (world.Furniture.UseOf(site.Record) is not { } use) return true;
        var nodes = world.Furniture.NodesOf(_db, site.Record);
        if (nodes.Length == 0) return true;

        var kind = FurnitureKindOf(m);
        return world.Furniture.HasNodeFor(world, slot, site.Id, site.Record, kind, site.Owner, site.Position, site.Rotation, nodes, use,
            m.Data.MaxOperators, flatOnNode: kind != FurnitureKind.Seat, machine: m, excludeYieldingAi: kind == FurnitureKind.Seat);
    }

    /// <summary>
    /// <see cref="HasFurnitureSpot"/> for a seat whose <see cref="Machine"/> may not have been created yet (<see cref="CanSit"/>). Serial phases only.
    /// </summary>
    bool HasSeatSpot(World world, int slot, BuildSite site, MachineData data)
    {
        if (!world.Furniture.HasRegistered || world.Furniture.UseOf(site.Record) is not { } use) return true;
        var nodes = world.Furniture.NodesOf(_db, site.Record);
        if (nodes.Length == 0) return true;

        return world.Furniture.HasNodeFor(world, slot, site.Id, site.Record, FurnitureKind.Seat, site.Owner, site.Position, site.Rotation, nodes, use,
            data.MaxOperators, flatOnNode: false, machine: world.Machines.Find(site.Id), excludeYieldingAi: true);
    }

    /// <summary>
    /// Resolves character <paramref name="slot"/>'s reserved <see cref="WorkSpot"/> on <paramref name="site"/> when <paramref name="site"/> is
    /// registered in <see cref="World.Furniture"/> with at least one use node. Sets <paramref name="registered"/> to true whenever the piece is
    /// registered (even if no allowed node is available, so callers refuse cleanly instead of falling back onto vanilla origin placement).
    /// </summary>
    bool TryOwnSpot(World world, int slot, BuildSite site, Machine m, out WorkSpot spot, out bool registered, bool claim = true)
    {
        spot = default;
        registered = false;
        if (!world.Furniture.HasRegistered || !UsesFurnitureSpots(m)) return false;
        if (world.Furniture.UseOf(site.Record) is not { } use) return false;
        if (world.Characters.Cold(slot) is { } cold && FillsInputs(cold, m)) return false;

        var nodes = world.Furniture.NodesOf(_db, site.Record);
        if (nodes.Length == 0) return false;

        registered = true;
        var kind = FurnitureKindOf(m);
        int node = world.Furniture.HoldNode(world, slot, site.Id, site.Record, kind, site.Owner, site.Position, site.Rotation, nodes, use,
            m.Data.MaxOperators, flatOnNode: kind != FurnitureKind.Seat, claim: claim, machine: m, excludeYieldingAi: kind == FurnitureKind.Seat);
        if (node < 0) return false;

        if (kind == FurnitureKind.Seat)
        {
            var (seatPos, seatYaw) = FurnitureRegistry.SeatNodePose(site.Position, site.Rotation, TownBuildings.YawOf(site.Rotation),
                SeatFacing(world, site, m), in nodes[node], use.Node(node));
            spot = new WorkSpot(seatPos, seatYaw, node, use, kind);
            return true;
        }

        var worldNode = site.Position + Vector3.Transform(nodes[node].At, site.Rotation);

        var stand = new Vector3(worldNode.X, SpotHeight(world, site, worldNode), worldNode.Z);
        float workYaw = use.Node(node).FaceNode
            ? MathF.IEEERemainder(TownBuildings.YawOf(site.Rotation) + nodes[node].Yaw, MathF.Tau)
            : StrictMathF.Atan2(site.Position.X - stand.X, site.Position.Z - stand.Z);
        spot = new WorkSpot(stand, workYaw, node, use, kind);
        return true;
    }

    /// <summary>
    /// Standing height of a machine or training dummy work spot: ground height for outdoor floor-0 sites, room/navmesh floor height inside a
    /// building, else <see cref="SiteReach.FloorAt(IWalkability, Vector3)"/>.
    /// </summary>
    static float SpotHeight(World world, BuildSite site, Vector3 at)
    {
        if (SiteReach.OutdoorGround(site)) return world.Walkability.GroundHeight(at.X, at.Z, at.Y);
        if (SiteReach.InBuilding(site))
        {
            float? roomFloor = world.Sight.FloorHeightUnder(site, site.Position.Y + SiteReach.RoomFloorTolerance);
            return SiteReach.FloorAt(world.Walkability, new Vector3(at.X, site.Position.Y, at.Z), roomFloor);
        }

        return SiteReach.FloorAt(world.Walkability, at);
    }

    /// <summary>
    /// Whether operator or sitter <paramref name="slot"/> has arrived at its reserved <paramref name="spot"/>: directly on the node
    /// (<see cref="DirectSpotReach"/>), or stopped after a non-failed walk actually sent to that node within the building's stopped use range, on
    /// the right floor and in the same room (so a failed path or stale goal never teleports a character through a wall or gate).
    /// </summary>
    static bool AtWork(World world, int slot, in CharacterHot n, CharacterCold cold, BuildSite site, Machine m, in WorkSpot spot)
    {
        if (site.Hibernated) return false;
        if (site.Stowed)
        {
            return IsSeat(m) && SiteReach.Within(n, Gap(n.Position, spot.At), m.Data.UseRange)
                && MathF.Abs(n.Position.Y - spot.At.Y) < SiteReach.HeightLimit(door: false, inBuilding: true);
        }

        bool door = world.Fixtures.DoorsByBuilding[site.Id].Any(), inside = SiteReach.InBuilding(site);
        if (!SiteReach.SameFloorOutdoors(world, slot, n, site) && !SiteReach.AtHeight(n, site, spot.At.Y, door)) return false;
        if (inside && !InWorkRoom(world, site, n.Position, spot.At, out _)) return false;

        float gap = Gap(n.Position, spot.At);
        if (gap <= DirectSpotReach) return true;

        if (cold.PathFailed || !cold.OperateWalkSent || (n.Flags & (ushort)MoveFlags.OnItsWay) != 0) return false;

        var goal = new Vector2(spot.At.X, spot.At.Z);
        return Vector2.DistanceSquared(n.Goal, goal) < WalkGoalMatchSq && gap < m.Data.UseRange * 2;
    }

    /// <summary>
    /// Whether <paramref name="worker"/> stands in the same room as indoor work spot <paramref name="spot"/>: uses the navmesh interior tag when the
    /// spot has a walkable face nearby, falling back to <see cref="Perception.SightMap.InRoomOfSite"/> when furniture cuts a hole in the navmesh
    /// under the spot. <paramref name="usedRoomMap"/> marks an answer that can change independently of the navmesh.
    /// </summary>
    static bool InWorkRoom(World world, BuildSite site, Vector3 worker, Vector3 spot, out bool usedRoomMap)
    {
        string? spotInterior = world.Walkability.InteriorNear(spot, SiteReach.RoomFaceReach);
        usedRoomMap = spotInterior is null;
        if (spotInterior is not null)
            return string.Equals(world.Walkability.InteriorNear(worker, SiteReach.RoomFaceReach), spotInterior, StringComparison.Ordinal);

        return world.Sight.InRoomOfSite(site, world.Sight.PlaceAt(worker));
    }

    /// <summary>
    /// Places an operator or trainee cleanly on its reserved <paramref name="spot"/>, zeroing velocity and applying any per-node or policy clip.
    /// </summary>
    static void StandAtWork(World world, int slot, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, in WorkSpot spot)
    {
        n.Position = spot.At;
        n.Yaw = spot.Yaw;
        n.Velocity = default;
        cold.OperateClip = world.Furniture.ClipOf(world, world.Characters.IdOf(slot), site.Id, site.Record, spot.Kind, site.Owner, spot.Use,
            spot.Node, m.Data.Animation);
    }

    /// <summary>
    /// Holds an arrived operator or trainee at <paramref name="site"/> until <see cref="FurnitureUse.MinUsers"/> and every registered
    /// <see cref="IFurniturePolicy.CrewReady"/> pass. Job-list operators leave after <see cref="FurnitureUse.WaitSeconds"/> and note the site
    /// unreachable for <see cref="ConstructionSystem.UnreachableSeconds"/>; player orders keep waiting. Returns true while waiting (work pauses).
    /// </summary>
    bool AwaitsCoworkers(World world, int slot, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, in WorkSpot spot)
    {
        if (spot.Use.MinUsers <= 1 && !world.Furniture.HasPolicies)
        {
            cold.CoworkersSince = null;
            cold.WaitGoal = null;
            return false;
        }

        int arrived = Crew(world, site, m);
        if (world.Furniture.CrewReady(world, site.Id, site.Record, spot.Kind, site.Owner, arrived, spot.Use.MinUsers))
        {
            cold.CoworkersSince = null;
            cold.WaitGoal = null;
            return false;
        }

        StandAtWork(world, slot, ref n, cold, site, m, in spot);
        cold.OperateClipStart = null;
        cold.CoworkersSince ??= world.Tick;
        cold.WaitGoal = world.Furniture.WaitGoal(world, site.Id, site.Record, spot.Kind, site.Owner, arrived, spot.Use.MinUsers);

        bool fromJob = cold.Running is { Source: TaskSource.Job };
        if (fromJob && (world.Tick - cold.CoworkersSince.Value) * world.TickSeconds >= spot.Use.WaitSeconds)
        {
            cold.NoteUnreachable(site.Id, world.Tick + (long)MathF.Ceiling(ConstructionSystem.UnreachableSeconds / world.TickSeconds));
            End(world, slot);
        }

        return true;
    }

    /// <summary>
    /// How many active non-hauling operators have arrived at <paramref name="site"/> this tick (cached once per site per tick in
    /// <see cref="World.Furniture"/>).
    /// </summary>
    int Crew(World world, BuildSite site, Machine m)
    {
        if (world.Furniture.TryGetCrew(site.Id, world.Tick, out int cached)) return cached;

        var table = world.Characters;
        int count = 0;
        for (int s = 0; s < table.HighWater; s++)
        {
            ref readonly var other = ref table.Next[s];
            if (!other.Alive || other.Task != (byte)CharacterTask.Operate) continue;
            if (table.Cold(s) is not { HaulSite: null } c || !OperatesAt(c, site.Id, m) || !Able(c)) continue;

            bool at = TryOwnSpot(world, s, site, m, out var spot, out bool registered, claim: false)
                ? AtWork(world, s, in other, c, site, m, in spot)
                : !registered && AtSiteCached(world, s, in other, site, m);
            if (at) count++;
        }

        world.Furniture.SetCrew(site.Id, world.Tick, count);
        return count;
    }

    /// <summary>
    /// Fills <paramref name="users"/> (cleared first) with every active user of furniture <paramref name="siteId"/> (a machine, training dummy,
    /// seat, or bed fixture id), with its reserved node index (-1 when unregistered) and whether it has arrived. Serial phases only.
    /// </summary>
    public void FurnitureUsers(World world, string siteId, List<FurnitureUser> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel) throw new InvalidOperationException("furniture users are queried in the serial phases only");

        users.Clear();
        if (string.IsNullOrEmpty(siteId)) return;

        if (world.Fixtures.Find(siteId) is { Kind: FixtureKind.Bed } bed)
        {
            bool registeredBed = world.Furniture.HasRegistered && world.Furniture.UseOf(bed.RecordId) is not null;
            var sleepers = bed.Occupants;
            for (int k = 0; k < sleepers.Count; k++)
            {
                var sleeper = sleepers[k];
                if (!FixtureRegistry.Holds(table, bed, sleeper)) continue;
                int node = registeredBed ? world.Furniture.HeldNodeOf(bed.Id, sleeper) : -1;
                users.Add(new FurnitureUser(sleeper, node, Arrived: true));
            }

            return;
        }

        string id = CanonicalSiteId(world, siteId);
        if (Site(world, id) is not { } site) return;

        var m = world.Machines.Find(id);
        bool sharedSeat = world.Furniture.IsSharedSeat(site.Record);
        if (m is null && !sharedSeat) return;

        bool registered = m is not null && world.Furniture.HasRegistered && UsesFurnitureSpots(m) && world.Furniture.UseOf(site.Record) is not null;
        for (int s = 0; s < table.HighWater; s++)
        {
            ref readonly var n = ref table.Next[s];
            if (!n.Alive) continue;
            if (table.Cold(s) is not { } cold) continue;

            if (m is not null && n.Task == (byte)CharacterTask.Operate && OperatesAt(cold, id, m))
            {
                var charId = table.IdOf(s);
                WorkSpot spot = default;
                bool hasSpot = registered && TryOwnSpot(world, s, site, m, out spot, out _, claim: false);
                int node = hasSpot ? spot.Node : registered ? world.Furniture.HeldNodeOf(id, charId) : -1;
                bool arrived = cold.HaulSite is null
                    && (hasSpot ? AtWork(world, s, in n, cold, site, m, in spot) : !registered && AtSiteCached(world, s, in n, site, m));
                users.Add(new FurnitureUser(charId, node, arrived));
                continue;
            }

            if (sharedSeat && FurnitureRegistry.IsRestingCandidate(cold))
            {
                var mind = cold.Ai!;
                SharedSeatHold? held = mind.SeatHold?.Key == id ? mind.SeatHold : mind.SitHold?.Key == id ? mind.SitHold : null;
                if (held is not { } h) continue;

                var charId = table.IdOf(s);
                if (world.Furniture.HeldNodeOf(id, charId) != h.Node) continue;

                users.Add(new FurnitureUser(charId, h.Node, AiSystem.IsSeatedAt(in n, mind, h.Position)));
            }
        }
    }
}
