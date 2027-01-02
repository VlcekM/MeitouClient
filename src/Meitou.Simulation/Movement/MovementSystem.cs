using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement.GroupTravel;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement;

/// <summary>
/// Movement on the walkability stand-in (docs/game/pathfinding.md "Movement") and the first tasks: wander within the squad's home
/// radius, go to (move orders), follow the squad leader.
/// <list type="bullet">
/// <item>Speed: the stat S in decimetres (world units) per second, capped by the speed mode (walk speed, 55, none); the character follows a path at
/// that speed at once (the nav agent, Observed), speeds up by 15 units/s per second only in combat (<see cref="Acceleration"/>, the combat steering),
/// and stops at once on arrival.</item>
/// <item>Push-out (out of a fight): each character, standing or walking, puts itself out of the deepest body overlapping its avoidance circle, the
/// two radii (footprint x size, 8 for two humans), by the original's share of the overlap, and its velocity is turned as the original's velocity
/// setter does (<see cref="NotePushOut"/>, <see cref="PushedVelocity"/>; docs/game/pathfinding.md "Bodies in the way").</item>
/// <item>Separation (fighters): the repulsion along self-other is nonzero only closer than R and proportional to 100 x (1 - d/R), over at most
/// 26 neighbours (Observed); R is the two radii (<see cref="SeparationRadius"/> for two humans), and the scale from that proportionality to a speed
/// is an engine choice (<see cref="SeparationStrength"/>).</item>
/// <item>Body contact (engine choice; the original only avoids the standing bodies round a character, no physical collision was found:
/// docs/game/pathfinding.md "Bodies in the way"): two standing bodies (<see cref="BodyShare"/> of their footprints) do not stay overlapped. Each
/// takes half of the overlap between its stepped position and the other's last position, averaged over the bodies it overlaps; a walker puts
/// itself out of one standing idle out of a fight, which does not give (a waiting follower does), nor does an imprisoned or bedded one. Two
/// walkers on their paths, out of a fight, are not solid to each other. Its own velocity into a body it already touches is dropped, so a crowd
/// pressing on does not squash its front; a walker blocked head-on by one body keeps <see cref="HeadOnSlide"/> of it along that body's edge, so it
/// does not stand behind a stander on its line for good. A
/// sitter is never moved, by contact or separation (the original pushes no sitter, Observed), and is not solid to others.
/// Downed, dead and carried bodies neither push (separation) nor block (contact, the walk's covered goal, root motion): the original's avoidance list
/// leaves them out (docs/game/pathfinding.md "Bodies in the way").</item>
/// <item>Paths: a character that wants one is flagged in Think; the Schedule step of the next tick asks the <see cref="PathService"/>;
/// an answer is applied in a serial step, so a path is never read while it is replaced.</item>
/// </list>
/// Water states cap or replace the top speed, inside S (<see cref="WaterStateAt"/>, <see cref="Bodies.TopSpeedDelay"/>). In water a fighter's
/// footwork is scaled too (x0.75 / 0.5 / 0.4), as by the RACE <c>combat move speed mult</c>, and then cut to the top speed. No slope term (the
/// original has none). Far trips take the roads in the path layer (<see cref="CharacterCold.RoadPreference"/>).
/// <item>Followers (the original's <c>Task_Follow</c>, docs/game/pathfinding.md "Squads travelling together"): a squad mate aims at its
/// <see cref="Formation.Layout"/> slot turned onto a heading that eases toward the leader's, one second ahead of the leader; anyone else keeps a
/// drawn 20..40 from its target. Its speed is the original's desired speed (<see cref="FollowSpeedFor"/>), capped by its top speed only (engine
/// choice: the original's cap by speed mode is Unknown, and only this lets it settle in its slot). Within <see cref="DirectDistance"/> it steers
/// straight at the aim, else it takes paths, and for <see cref="FollowPathSeconds"/> after a blocked step (engine choice). Not done: the original's
/// aim outside a building the follower cannot enter.</item>
/// <item>Turning: a walker out of combat faces the way it moves while its velocity follows the agent's acceleration (the original's model, Verified);
/// its drawn body turns after the facing at a limited rate (<see cref="AnimationSystem.FollowFacing"/>). Fighters keep the
/// heading limit <see cref="TurnRate"/> and the cosine cut (engine choice).</item> Queued move orders (row-29 entries of
/// <see cref="CharacterCold.OrderQueue"/>) and the formation (<see cref="Formation"/>) exist.
/// </summary>
public sealed partial class MovementSystem(PathService paths) : ITickSystem, IDisposable, ITaskOwner, ITaskHandler, IOrderOwner
{
    #region Orders and tasks

    /// <summary>
    /// How far above or below the given height the floor <see cref="GoToFloor"/> walks onto may be (engine choice: a storey is about 66).
    /// </summary>
    public const float FloorSlack = 20;

    /// <summary>
    /// How far above a loose item the floor <see cref="ItemApproach"/> walks to may be (engine choice: an item rests on its floor or on furniture
    /// over it, so only the floor's own unevenness; the level above is 38 or more over the one below at the Hub bar).
    /// </summary>
    const float ItemRise = 10;

    /// <summary>
    /// How far below a loose item the floor <see cref="ItemApproach"/> walks to may be (engine choice: a top shelf, 22.7 over its floor at #2802,
    /// below the next level; the original's pick-up reach has no height limit, docs/game/buildings-production.md "Work distance").
    /// </summary>
    const float ItemDrop = 30;

    /// <summary>
    /// How near a move order's point a building's navmesh lies to be the building the order is on (engine reading: the order carries the point
    /// under the cursor, not the clicked object the original passes).
    /// </summary>
    const float OrderBuildingReach = 10;

    /// <summary>
    /// The most slots a mod's formation keeps for one squad.
    /// </summary>
    public const int MaxModSlots = 256;

    /// <summary>
    /// Proposed client routes for non-move <see cref="OrderCommand"/>s arriving this tick, keyed by character.
    /// </summary>
    readonly Dictionary<CharacterId, byte[]> _incomingOrderRoutes = [];

    /// <summary>
    /// Cached per-faction formation options for one <see cref="Inputs"/> pass on a server, avoiding O(seats) scans per squad.
    /// </summary>
    readonly Dictionary<int, (bool Drag, bool Formations)> _factionFormations = [];

    /// <summary>
    /// Squads per parallel block in <see cref="RefreshFormations"/>.
    /// </summary>
    const int FormationBlockSize = 32;

    /// <summary>
    /// Cached delegate for parallel <see cref="RefreshFormationBlock"/> execution.
    /// </summary>
    Action<int>? _formationJob;

    /// <summary>
    /// Active state read by <see cref="RefreshFormationBlock"/> during <see cref="RefreshFormations"/>.
    /// </summary>
    (World World, Squad[] Squads, Dictionary<int, List<CharacterId>>? Owned,
        Dictionary<int, (bool Drag, bool Formations)>? FactionOptions) _formationPass;

    /// <summary>
    /// Takes and removes the incoming client route for <paramref name="id"/>, if one arrived with an order this tick.
    /// </summary>
    internal byte[]? TakeIncomingRoute(CharacterId id) => _incomingOrderRoutes.Remove(id, out var route) ? route : null;

    /// <summary>
    /// Takes the path answers in, then this tick's movement commands (repaths, sandbox settings, follow and move orders), and rebuilds the squads'
    /// formations that changed (serial).
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        _incomingOrderRoutes.Clear();
        ApplyAnswers(world);
        var table = world.Characters;

        foreach (var command in commands)
        {
            if (command is RepathCommand repath) Repath(world, repath);
            else if (command is SandboxMovement sandbox) ApplySandbox(table, sandbox);
            else if (command is FollowOrder follow) GiveFollow(world, follow);
            else if (command is MoveOrder order) GiveMove(world, order);
            else if (command is OrderCommand { Seat: > 0, Routes: { Count: > 0 } routes } && world.Settings.Server is not null)
                StoreIncomingRoutes(routes);
            else if (command is SquadFormationSlots slots) SetModSlots(world, slots);
        }

        var owned = OwnedSlaves(world);
        var factionOptions = GatherFormationOptions(world);
        RefreshFormations(world, owned, factionOptions);
    }

    /// <summary>
    /// Rebuilds changed squad formations across all squads, in parallel blocks when large. Each squad writes only its own formation fields.
    /// </summary>
    void RefreshFormations(World world, Dictionary<int, List<CharacterId>>? owned,
        Dictionary<int, (bool Drag, bool Formations)>? factionOptions)
    {
        var squads = world.Squads.Values;
        if (squads.Length < FormationBlockSize * 2 || world.Settings.Threads <= 1)
        {
            for (int i = 0; i < squads.Length; i++)
                RefreshFormation(world, squads[i], owned?.GetValueOrDefault(squads[i].Id), factionOptions);
            return;
        }

        _formationPass = (world, squads, owned, factionOptions);
        try
        {
            world.ParallelFor((squads.Length + FormationBlockSize - 1) / FormationBlockSize, parallelFrom: 2,
                _formationJob ??= RefreshFormationBlock);
        }
        finally
        {
            _formationPass = default;
        }
    }

    /// <summary>
    /// Runs <see cref="RefreshFormation"/> for one disjoint block of squads in <see cref="_formationPass"/>.
    /// </summary>
    void RefreshFormationBlock(int job)
    {
        var (world, squads, owned, factionOptions) = _formationPass;
        int end = Math.Min((job + 1) * FormationBlockSize, squads.Length);
        for (int i = job * FormationBlockSize; i < end; i++)
        {
            var squad = squads[i];
            RefreshFormation(world, squad, owned?.GetValueOrDefault(squad.Id), factionOptions);
        }
    }

    /// <summary>
    /// Precomputes per-faction <see cref="World.FormationDragFor"/> and <see cref="World.SquadFormationsFor"/> in one pass over seats on a server
    /// (null in singleplayer where host switches apply directly).
    /// </summary>
    Dictionary<int, (bool Drag, bool Formations)>? GatherFormationOptions(World world)
    {
        if (world.Settings.Server is null) return null;

        _factionFormations.Clear();
        bool hostDrag = world.FormationDrag;
        bool hostFormations = world.SquadFormations;
        foreach (var seat in world.Players.Seats)
        {
            bool drag = seat.Id == 0 ? hostDrag : !seat.Away && seat.FormationDrag;
            bool formations = seat.Id == 0 ? hostFormations : !seat.Away && seat.SquadFormations;
            if (!drag && !formations) continue;

            int faction = seat.Faction.Index;
            _factionFormations.TryGetValue(faction, out var cur);
            _factionFormations[faction] = (cur.Drag || drag, cur.Formations || formations);
        }

        return _factionFormations;
    }

    /// <summary>
    /// The slaves of other squads by the master squad they obey (<see cref="CharacterCold.SlaveMaster"/>), in slot order: the original's formation
    /// gives each member's record the slaves whose owner it is, wherever their platoon (<c>FUN_14026db30</c>; Meitou's owner is the master squad's
    /// leader, <see cref="Kidnap.ObedientSlave.OwnerOf"/>); null when there are none.
    /// </summary>
    static Dictionary<int, List<CharacterId>>? OwnedSlaves(World world)
    {
        var table = world.Characters;
        Dictionary<int, List<CharacterId>>? owned = null;
        foreach (int s in table.Slots(ColdColumn.SlaveState, 1))
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { SlaveState: 1, SlaveMaster: >= 0 } c || c.SquadId == c.SlaveMaster) continue;

            owned ??= [];
            if (!owned.TryGetValue(c.SlaveMaster, out var list)) owned[c.SlaveMaster] = list = [];
            list.Add(table.IdOf(s));
        }

        return owned;
    }

    /// <summary>
    /// Registers the walk, follow, idle and wander tasks.
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        tasks.Register(CharacterTask.GoTo, this);
        tasks.Register(CharacterTask.Follow, this);
        tasks.Register(CharacterTask.Idle, this);
        tasks.Register(CharacterTask.Wander, this);
    }

    /// <summary>
    /// A move order (29) needs an awake character (one out cold keeps it queued, and the wake's get-up order wipes it, <see cref="Combat.BodyOrders"/>);
    /// out of a building shut to it (<see cref="Locks.LockSystem.IsShutTo"/>), a way
    /// out (state 60, <see cref="Locks.LockSystem.CanLeave"/>: "I can't get out of here."), and into one, a way in (state 59,
    /// <see cref="Locks.LockSystem.CanEnter"/>: "I can't get there."), the states' failure texts in the condition table <c>FUN_140610250</c>, in the
    /// order the move row lists them; a follow order (31, 45) a target that is there, and an awake, free character (not caged or carried).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        if (order.IsMove)
        {
            if (table.Cold(slot)!.Medical?.Incapacitated == true) return OrderCheck.Blocked();
            if (world.SystemOf<Locks.LockSystem>() is not { } locks) return OrderCheck.Run;

            if (!locks.CanLeave(world, slot, new Vector2(order.Point.X, order.Point.Z)))
                return OrderCheck.Blocked(Loc.Tr("I can't get out of here."));
            return locks.CanEnter(world, slot, order.Point) ? OrderCheck.Run : OrderCheck.Blocked(Loc.Tr("I can't get there."));
        }
        if (!table.TryResolveNext(order.Target, out int led) || led == slot) return OrderCheck.Gone;

        bool free = table.Cold(slot) is { IsImprisoned: false, Medical.Incapacitated: false, CarriedBy.IsNone: true };
        if (!free) return OrderCheck.Blocked();

        // A follow row whose plan starts with 13 and finds no attacker to fight fails its plan: the order waits (FollowDefence).
        bool fails = FollowDefence.Wanted(world, slot, order.Row, order.Target) && FollowDefence.Foe(world, slot, order.Row, order.Target).IsNone;
        return fails ? OrderCheck.Blocked() : OrderCheck.Run;
    }

    /// <summary>
    /// A sleeper gets up first; then the move's walk or the follow starts (<see cref="ITaskHandler.Start"/>), and a follow whose plan starts with
    /// 13 fights the attacker from the next tick (<see cref="FollowDefence.Start"/>).
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        if (Locks.BedSystem.CanLeave(world, table.Cold(slot)!)) world.Fixtures.LeaveBed(world, table.IdOf(slot));

        var result = TaskStart.Start(world, slot, order.IsMove
            ? new TaskRequest(CharacterTask.GoTo, TaskType.MoveCusOrdered, TaskSource.Order) { Point = order.Point }
            : new TaskRequest(CharacterTask.Follow, order.Row, TaskSource.Order) { Target = order.Target });

        if (order.IsMove)
        {
            var cold = table.Cold(slot)!;
            if (result == StartResult.Started && cold.OrderMove) cold.MoveRoute = order.MoveRoute;

            order.MoveRoute = null;
            return;
        }

        var foe = FollowDefence.Foe(world, slot, order.Row, order.Target);
        if (!foe.IsNone) FollowDefence.Start(world, slot, foe, order.Row, TaskSource.Order);
    }

    /// <summary>
    /// A started follow order not yet running its own row (<see cref="PlayerOrders.FollowRowRuns"/>: given while its character was threatened) is
    /// planned again once its follow runs and its list B fails on 16 or 39 (<see cref="FollowDefence.Due"/>): its task ends and it starts again,
    /// with 13 first.
    /// </summary>
    bool IOrderOwner.StillHolds(World world, int slot, OrderEntry order) =>
        order.IsMove || !FollowDefence.Due(world, slot, world.Characters.Cold(slot)!);

    /// <summary>
    /// A move order's walk (row 29: <see cref="CharacterCold.OrderMove"/>, the Hold point follows it) to <see cref="TaskRequest.Point"/>'s floor, or
    /// a follow of <see cref="TaskRequest.Target"/> (<see cref="CharacterCold.FollowOrder"/>; row 45 guards it). An order's follow breaks a circle of
    /// followers back to the character (<see cref="BreakCircle(World, CharacterId)"/>). An engine walk goes to
    /// <see cref="TaskRequest.Goal"/> as given (<see cref="GoTo"/>); an engine's idle, wander or follow of the squad's leader (no target) stops the
    /// character on it.
    /// </summary>
    void ITaskHandler.Start(World world, int slot, in TaskRequest request)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;

        if (request.Task == CharacterTask.GoTo)
        {
            if (request.Goal is { } goal)
            {
                GoTo(table, slot, goal, request.Mode ?? MoveStart.Start(cold));
                return;
            }

            GoToFloor(world, slot, request.Point, request.Mode ?? MoveStart.Start(cold));
            cold.OrderMove = request.Row == TaskType.MoveCusOrdered;
            return;
        }

        Stop(table, slot);

        if (request.Task != CharacterTask.Follow || request.Target.IsNone)
        {
            // A standing task, or following the squad's leader (an engine start): the character stops and takes it up.
            table.SetTask(slot, request.Task);
            return;
        }

        cold.FollowOrder = request.Target;
        cold.FollowPathTime = 0;
        cold.FollowHeading = Vector2.Zero;
        table.SetTask(slot, CharacterTask.Follow);
        table.Next[slot].TaskTime = 0;
        if (request.Source == TaskSource.Order) BreakCircle(world, table.IdOf(slot));
    }

    /// <summary>
    /// A walk or a follow holds nothing: the next start sets the movement (the follow's <see cref="CharacterCold.FollowOrder"/> stays for the task it
    /// goes back to).
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason) { }

    /// <summary>
    /// Where the path is known to lead: the end of its navmesh part. A provisional route (the goal unreachable over the loaded zones: a medic shut in
    /// a locked house) runs on from the reachable point nearest the goal to the goal itself, so its last waypoint is the goal; the medic waited at
    /// that point for ever. A path to a locked door on the way is not the walk's last: the walk leads to its goal, as far as is known.
    /// </summary>
    public static Vector3 PathEnd(CharacterCold cold, in CharacterHot n) =>
        cold.DoorSpot is not null ? new Vector3(n.Goal.X, cold.GoalHeightAt == n.Goal ? cold.GoalHeight : n.Position.Y, n.Goal.Y)
        : cold.PathExact >= cold.Path.Length ? cold.Path[^1] : cold.PathExact > 0 ? cold.Path[cold.PathExact - 1] : n.Position;

    /// <summary>
    /// <see cref="GoTo"/> onto the floor at <paramref name="at"/>'s height (serial phases only). Furniture cuts holes in a building's floor mesh and
    /// a goal there resolves to the storey above or the ground below, so the goal moves to the nearest floor point
    /// (<see cref="IWalkability.FloorNear"/>) and keeps its height. Returns the X/Z goal.
    /// </summary>
    public static Vector2 GoToFloor(World world, int slot, Vector3 at, byte mode)
    {
        var floor = world.Walkability.FloorNear(at.X, at.Z, at.Y, FloorSlack) ?? at;
        var flat = new Vector2(floor.X, floor.Z);
        GoTo(world.Characters, slot, flat, mode);
        var cold = world.Characters.Cold(slot)!;
        (cold.GoalHeight, cold.GoalHeightAt) = (floor.Y, flat);
        return flat;
    }

    /// <summary>
    /// Where a walker goes to reach a body at <paramref name="at"/>: a floor point (<see cref="FloorWithin"/>) within <see cref="FloorSlack"/> of its
    /// height. One lying on furniture (a counter, a table) is over the hole the furniture cuts in the floor, where a walker's height snaps to the
    /// level above or below (<b>Observed</b>: a body 16 over the Hub bar's floor, under its upper floor 38 over it, was walked to upstairs and never
    /// reached).
    /// </summary>
    public static Vector3 FloorApproach(World world, Vector3 at) => FloorWithin(world, at, FloorSlack, FloorSlack);

    /// <summary>
    /// Where a walker goes to take a loose item at <paramref name="at"/>: the floor it lies on or over, a floor point (<see cref="FloorWithin"/>) at
    /// most <see cref="ItemRise"/> above it and <see cref="ItemDrop"/> below it. The one way a walk to a loose item finds its floor; never walk to the
    /// item's own point, which the path's goal search puts on whichever level is nearest in height (<b>Observed</b>: an item on a Vault shelf 11 over
    /// its floor was walked to on the level below, #901; one on a top shelf 22.7 over its floor and 20.3 under the floor above was walked to
    /// upstairs, #2802).
    /// </summary>
    public static Vector3 ItemApproach(World world, Vector3 at) => FloorWithin(world, at, ItemRise, ItemDrop);

    /// <summary>
    /// A floor point (<see cref="IWalkability.FloorNear"/>) at most <paramref name="rise"/> above <paramref name="at"/> and <paramref name="drop"/>
    /// below it, asked at its height and then lower, so the highest such floor wins; <paramref name="at"/> itself when there is none. For one in a
    /// room (<see cref="RoomRound"/>), a floor point outside it is taken only when the search finds none in it (engine choice, #4272: the ground
    /// outside was nearer to a shelf at the wall than the room's floor, so the character ran out and took the item through the wall).
    /// </summary>
    static Vector3 FloorWithin(World world, Vector3 at, float rise, float drop)
    {
        const float slack = FloorSlack;
        int room = RoomRound(world, at);
        Vector3? outside = null;
        for (float lower = 0; lower <= slack; lower += slack / 2)
        {
            if (world.Walkability.FloorNear(at.X, at.Z, at.Y - lower, slack) is not { } floor) continue;

            bool inRange = floor.Y <= at.Y + rise && floor.Y >= at.Y - drop;
            if (room < 0 || InRoom(world, room, floor))
            {
                if (inRange) return floor;
                continue;
            }

            if (inRange) outside ??= floor;
            if (FloorInRoom(world, room, at, lower, rise, drop) is { } inside) return inside;
        }

        return outside ?? at;
    }

    /// <summary>
    /// The search of <see cref="FloorWithin"/> at <paramref name="lower"/> below <paramref name="at"/> for points in <paramref name="room"/> only;
    /// null when there is none. Apart, as its test allocates: only a point at a wall needs it.
    /// </summary>
    static Vector3? FloorInRoom(World world, int room, Vector3 at, float lower, float rise, float drop) =>
        FloorRings.First(world.Walkability, at with { Y = at.Y - lower }, FloorSlack, IWalkability.FloorSearch,
            floor => floor.Y <= at.Y + rise && floor.Y >= at.Y - drop && InRoom(world, room, floor));

    /// <summary>
    /// The room (<see cref="Perception.SightMap.PlaceAt"/>) a point is in; for one lying over the surface under it, on furniture, also a room within
    /// <see cref="Locks.FixtureRegistry.StoreRoomMargin"/>, as a shelf at the wall reaches out of its room's volume (#4272); -1 for none.
    /// </summary>
    static int RoomRound(World world, Vector3 at)
    {
        var over = at with { Y = at.Y + Construction.SiteReach.RoomFloorTolerance };
        if (world.Sight.PlaceAt(over) is >= 0 and var room) return room;

        bool lies = at.Y - world.Walkability.GroundHeight(at.X, at.Z, at.Y) <= Construction.SiteReach.RoomFloorTolerance;
        return lies ? -1 : world.Sight.RoomNear(over, Locks.FixtureRegistry.StoreRoomMargin);
    }

    /// <summary>
    /// Whether a floor point is in <paramref name="room"/> (looked for just over it: a floor can lie a hair under its room's volume).
    /// </summary>
    static bool InRoom(World world, int room, Vector3 floor) =>
        world.Sight.NearRoom(room, floor with { Y = floor.Y + Construction.SiteReach.RoomFloorTolerance }, 0);

    /// <summary>
    /// Sends a character to a point at a speed mode (serial phases only). A path it is following is kept until the new one
    /// arrives, so a new order given on the move (holding the right button) does not stop it for the ticks the path takes.
    /// </summary>
    public static void GoTo(CharacterTable table, int slot, Vector2 target, byte mode)
    {
        Aim(table, slot, target, mode);
        table.SetTask(slot, CharacterTask.GoTo);
    }

    /// <summary>
    /// <see cref="GoTo"/> without the task (serial phases only): an act-out with a task of its own walks on it (<see cref="CharacterTask.Talk"/>).
    /// </summary>
    public static void Aim(CharacterTable table, int slot, Vector2 target, byte mode)
    {
        ref var n = ref table.Next[slot];
        var cold = table.Cold(slot)!;
        cold.OrderMove = false;
        cold.MoveRoute = null;
        cold.ArrivalFacing = null;
        cold.ArriveWithin = 0;
        cold.BlockedRepaths = 0;
        cold.BlockedRetryTick = 0;
        cold.StalledTicks = 0;
        cold.WalkEnd = WalkEnd.None;
        n.Goal = target;
        n.Mode = mode;
        n.Flags = (ushort)((n.Flags & ~(ushort)MoveFlags.Pending) | (ushort)MoveFlags.NeedPath);
        cold.PathRequest = 0;
        cold.SplicePath = null;
        ClearRoad(cold);
    }

    /// <summary>
    /// <see cref="Aim"/> at a point with its height (serial phases only): the walk keeps the point's floor (<see cref="CharacterCold.GoalHeight"/>),
    /// as the original hands its path search the goal at its own height (docs/game/pathfinding.md "Geometry and queries"). Without it a goal under
    /// a stacked floor resolves to the walker's own storey. Returns the X/Z goal.
    /// </summary>
    public static Vector2 AimAt(CharacterTable table, int slot, Vector3 at, byte mode)
    {
        var flat = new Vector2(at.X, at.Z);
        Aim(table, slot, flat, mode);
        var cold = table.Cold(slot)!;
        (cold.GoalHeight, cold.GoalHeightAt) = (at.Y, flat);
        return flat;
    }

    /// <summary>
    /// <see cref="GoTo"/> a point with its height (serial phases only; <see cref="AimAt"/>). Returns the X/Z goal.
    /// </summary>
    public static Vector2 GoToAt(CharacterTable table, int slot, Vector3 at, byte mode)
    {
        var flat = AimAt(table, slot, at, mode);
        table.SetTask(slot, CharacterTask.GoTo);
        return flat;
    }

    /// <summary>
    /// Starts a follow job's follow for <paramref name="slot"/> on <paramref name="target"/> (<see cref="CharacterCold.FollowOrder"/>): an awake,
    /// free character (not the target itself) drops what it does and follows the target; a sleeper gets up first. Called directly by the job
    /// runner (never through <see cref="World.Ordered"/>, which would filter another player's character out as seat 0 in multiplayer).
    /// </summary>
    internal static void Follow(World world, int slot, CharacterId target, TaskSource source, int job, TaskType row)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(target, out int led) || slot == led
            || table.Cold(slot) is not { IsImprisoned: false, Medical.Incapacitated: false, CarriedBy.IsNone: true } cold)
        {
            return;
        }

        if (Locks.BedSystem.CanLeave(world, cold)) world.Fixtures.LeaveBed(world, table.IdOf(slot));

        TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Follow, row, source) { Job = job, Target = target });
    }

    /// <summary>
    /// A follow row (31, 45, 289) whose fight was a step of it (<see cref="TaskStart.Start"/> keeps the row's provenance over a goal's or reaction's
    /// fight) is over: the character stands idle out of the fight and its provenance still names the row with the fight as its task.
    /// </summary>
    internal static bool FightStepOver(CharacterTable table, int slot, CharacterCold cold) =>
        cold.Running is { Task: CharacterTask.Attack } run && Production.PermaJobs.Follows(run.Row)
        && table.Next[slot].Task == (byte)CharacterTask.Idle && !cold.InCombat;

    /// <summary>
    /// The follow row takes its follow up again where its fight left it (serial; the decision step, for an order or a job: the original's plan goes
    /// on with the row's follow after 13): its walk is asked anew under the row's provenance. False, with the row dropped (no provenance, no
    /// <see cref="CharacterCold.FollowOrder"/>), when the followed character is gone.
    /// </summary>
    internal static bool FollowAgain(World world, int slot, CharacterCold cold)
    {
        var table = world.Characters;

        if (cold.FollowOrder.IsNone || !table.TryResolveNext(cold.FollowOrder, out _))
        {
            cold.Running = null;
            cold.FollowOrder = CharacterId.None;
            return false;
        }

        cold.Running = cold.Running! with { Task = CharacterTask.Follow };
        TaskStart.Step(table, slot, CharacterTask.Follow);
        table.Next[slot].TaskTime = 0;
        cold.FollowPathTime = 0;
        return true;
    }

    /// <summary>
    /// The original drops what would close a circle back to the character just ordered to follow or guard (<paramref name="ordered"/>;
    /// <c>FUN_1405c8c10</c>, run by the order giver <c>FUN_1405c8da0</c> after it adds a one-shot order or a job 31 or 45, <b>Verified</b>;
    /// docs/game/animals.md "Following"). Walking the chain from the ordered character (a character once at most), whoever it reaches loses its
    /// one-shot follow of the ordered character and every Staying close / Bodyguard job on it; the walk goes on through the target of the one-shot
    /// follow and of each such job. The jobs are only looked at while the character has a Staying close 31 job (so an animal's 289 and its Bodyguard
    /// are not walked).
    /// </summary>
    internal static void BreakCircle(World world, CharacterId ordered)
    {
        if (world.Characters.TryResolveNext(ordered, out int start))
            BreakCircle(world, ordered, start, new List<int>(4));
    }

    /// <summary>
    /// Drops a character's path and makes it stand (serial phases only); its order queue is the queue's (<see cref="PlayerOrders"/>).
    /// </summary>
    public static void Stop(CharacterTable table, int slot)
    {
        ref var n = ref table.Next[slot];
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        table.SetTask(slot, CharacterTask.Idle);
        n.PathCursor = 0;
        var cold = table.Cold(slot)!;
        cold.PathRequest = 0;
        cold.MoveRoute = null;
        ClearRoad(cold);
        cold.FollowHeading = Vector2.Zero;
        cold.WalkEnd = WalkEnd.None;   // stopped from outside: neither arrived nor failed
    }

    /// <summary>
    /// <see cref="RepathCommand"/>: the walkers whose way leads through a zone whose mesh changed splice in the new part or ask for the whole way
    /// again. Walkers with a request already in flight keep their queue place when specific zones go live and splice on arrival if needed. Those left
    /// on a hill hidden inside a building while its mesh was missing are set on the floor, also when they stand still (<see cref="SeatOnFloor"/>).
    /// </summary>
    void Repath(World world, RepathCommand repath)
    {
        var table = world.Characters;
        if (repath.Zones is { } batch && Paths.Pending > 0)
        {
            if (_pendingRepaths.Count >= MaxPendingRepaths) _pendingRepaths.RemoveAt(0);
            _pendingRepaths.Add((Paths.Submitted, batch));
        }

        for (int s = 0; s < table.Next.Length; s++)
        {
            ref var c = ref table.Next[s];
            if (!c.Alive) continue;

            if (repath.Zones is null || repath.Zones.Contains(WorldLayout.ZoneOf(c.Position.X, c.Position.Z)))
                SeatOnFloor(world.Walkability, ref c, table.Cold(s)!);
            if (!Walks(c.Task) || (c.Flags & (ushort)(MoveFlags.Pending | MoveFlags.HasPath)) == 0) continue;

            var cold = table.Cold(s)!;
            bool onRoad = HasRoadRoute(c, cold);

            // A walker whose way on does not lead through a changed zone keeps its path (a long walk loads zones ahead all the way, and each
            // would otherwise turn every walker about). A road walker whose exact head does not cross the changed zone keeps walking it so
            // distant zone loads 4000 ahead do not burst every road walker; its continuation at PathExact plans into the new zone. One with a
            // request already queued or in flight keeps its queue position and is checked in ApplyAnswers when that answer returns.
            if (repath.Zones is { } zones)
            {
                if ((c.Flags & (ushort)(MoveFlags.Pending | MoveFlags.NeedPath)) != 0) continue;

                if (onRoad)
                {
                    if (c.PathCursor < cold.PathExact && !Crosses(c.Position, cold.Path, c.PathCursor, zones, cold.PathExact))
                        continue;
                }
                else if (!Crosses(c.Position, cold.Path, c.PathCursor, zones))
                {
                    continue;
                }
            }

            // One following a path for its current goal splices in the part through the new meshes and walks on meanwhile. One walking an old
            // path while waiting for a new goal keeps asking for the whole way to the new goal instead of splicing the old path.
            if ((c.Flags & (ushort)MoveFlags.HasPath) != 0)
            {
                c.Flags = (ushort)(c.Flags & ~(ushort)MoveFlags.Pending);
                cold.PathRequest = 0;
                if (onRoad || cold.PathGoal != LegGoal(c, cold))
                {
                    cold.SplicePath = null;
                    c.Flags |= (ushort)MoveFlags.NeedPath;
                }
                else
                {
                    AskSplice(ref c, cold, repath.Zones);
                }
                continue;
            }

            c.Flags = (ushort)((c.Flags & ~(ushort)(MoveFlags.Pending | MoveFlags.HasPath)) | (ushort)MoveFlags.NeedPath);
            c.PathCursor = 0;
            cold.PathRequest = 0;
        }
    }

    /// <summary>
    /// <see cref="SandboxMovement"/>: a character's speed mode or fixed speed for a sandbox scenario.
    /// </summary>
    static void ApplySandbox(CharacterTable table, SandboxMovement sandbox)
    {
        if (table.TryResolveNext(sandbox.Character, out int target))
        {
            var tc = table.Cold(target)!;
            if (sandbox.Mode is { } mode) tc.ModeOverride = mode;

            if (sandbox.Speed is { } fixedSpeed) tc.SpeedOverride = MathF.Max(fixedSpeed, 0);
        }
    }

    /// <summary>
    /// <see cref="FollowOrder"/>: row 45 Bodyguard or 31 Staying close to each of the characters (the selection when empty) but the target. A
    /// Follow regroups the ordered characters' speed groups as a move does (it goes through the same giver, <c>FUN_1407f9e20</c>); a Bodyguard
    /// does not (the original always adds it through the job giver <c>FUN_1407f5a90</c>).
    /// </summary>
    void GiveFollow(World world, FollowOrder follow)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(follow.Target, out int led)) return;

        var slots = new List<int>();
        foreach (var id in world.Ordered(follow, follow.Characters))
            if (table.TryResolveNext(id, out int s)) slots.Add(s);

        if (!follow.Guard && world.SystemOf<Player.PlayerSystem>() is null && world.Players.SeatOf(follow) is { } seat)
            Player.OrderGiver.AssignSpeedGroup(world, seat, slots);

        var row = follow.Guard ? TaskType.Bodyguard : TaskType.StayCloseToTarget;
        foreach (int s in slots)
            if (s != led) PlayerOrders.Give(world, s, new OrderEntry(row, this) { Target = follow.Target }, follow.Queued);
    }

    /// <summary>
    /// <see cref="MoveOrder"/>: each of the characters (the selection when empty) gets a move to its point (<see cref="MovePoints"/>), with its
    /// facing on arrival when <see cref="MoveOrder.Facings"/> lists it; a prisoner keeps it queued, a sleeper gets up.
    /// </summary>
    void GiveMove(World world, MoveOrder order)
    {
        var table = world.Characters;

        // An empty list orders the selection (the UI sends orders for whatever is selected when the click happens), the last selected first: the
        // original's order loop (FUN_1407f9e20) walks PlayerInterface's selectedCharacters set from its head, where each new one goes, so the
        // clicked point goes to the last one selected (docs/game/pathfinding.md "Speed and orders").
        var who = world.Ordered(order, order.Characters);
        if (order.Characters.Count == 0) who = [.. Enumerable.Reverse(who)];
        var slots = new List<int>();
        var own = new List<Vector3?>();
        var facings = new List<float?>();

        foreach (var id in who)
        {
            if (!table.TryResolveNext(id, out int found)) continue;
            if (world.Christmas.Aboard(id))
            {
                if (world.Christmas.Rider == id) world.Sleigh.Direct(id, order.Seat, TargetOf(order, id), order.Queued);
                continue;
            }

            if (WaitsInCage(world, found, TargetOf(order, id), order.Queued) is not null) continue;

            slots.Add(found);
            own.Add(order.Points is { } given && given.TryGetValue(id, out var mine) ? mine : null);
            facings.Add(FacingOf(order, id));
        }

        if (slots.Count == 0) return;

        var points = MovePoints(world, slots, order.Target, own);
        if (!order.Queued) PrepareFloors(world, points);

        if (world.SystemOf<Player.PlayerSystem>() is null && world.Players.SeatOf(order) is { } seat)
            Player.OrderGiver.AssignSpeedGroup(world, seat, slots);

        var routes = world.Settings.Server is not null && order.Seat > 0 ? order.Routes : null;
        var squad = order.Points is not { Count: > 0 } && world.Players.SeatOf(order) is not null ? SquadRoute.For(world, slots) : null;

        for (int k = 0; k < slots.Count; k++)
        {
            int slot = slots[k];
            var route = routes?.GetValueOrDefault(new CharacterId(slot, table.Next[slot].Generation));
            GiveMoveTo(world, slot, points[k], order.Queued, facings[k], route, squad);
        }
    }

    /// <summary>
    /// Warm the navmesh's floor cache for a group order. An off-floor destination can need every sample of the search. Only the independent
    /// reads run together. GoToFloor still resolves against the current mesh when the order actually starts, in the original slot order.
    /// </summary>
    static void PrepareFloors(World world, Vector3[] points)
    {
        if (points.Length < 2 || world.Settings.Threads <= 1) return;
        if (Navigation.NavmeshWalkability.Of(world.Walkability) is not { } nav) return;

        world.ParallelFor(points.Length, i =>
        {
            var point = points[i];
            nav.FloorNear(point.X, point.Z, point.Y, FloorSlack);
        });
    }

    /// <summary>
    /// Records <paramref name="routes"/> from an arriving non-move <see cref="OrderCommand"/> for <see cref="PlayerOrders.Give"/> to consume this tick.
    /// </summary>
    void StoreIncomingRoutes(IReadOnlyDictionary<CharacterId, byte[]> routes)
    {
        foreach (var (id, route) in routes) _incomingOrderRoutes[id] = route;
    }

    /// <summary>
    /// The yaw <paramref name="order"/> turns <paramref name="id"/> to on arrival (<see cref="MoveOrder.Facings"/>); null: none.
    /// </summary>
    static float? FacingOf(MoveOrder order, CharacterId id) =>
        order.Facings is { } facings && facings.TryGetValue(id, out float yaw) && float.IsFinite(yaw) ? yaw : null;

    /// <summary>
    /// Where <paramref name="order"/> sends <paramref name="id"/>: its own point (<see cref="MoveOrder.Points"/>), else the order's target.
    /// </summary>
    static Vector3 TargetOf(MoveOrder order, CharacterId id) =>
        order.Points is { } own && own.TryGetValue(id, out var mine) ? mine : order.Target;

    /// <summary>
    /// One character's move order to <paramref name="target"/> as <see cref="MoveOrder"/> gives it (<see cref="World.GiveOrder"/>): queued in its
    /// cage, or out of its bed and on to its point; the check <see cref="PlayerOrders.Give"/> answers.
    /// </summary>
    internal OrderCheck GiveMove(World world, int slot, Vector3 target, bool queued) =>
        WaitsInCage(world, slot, target, queued) ?? GiveMoveTo(world, slot, MovePoints(world, [slot], target)[0], queued);

    /// <summary>
    /// A prisoner stays in its cage (row 29 is not registered for the imprisoned or chained): the order waits in its queue, and its check is
    /// returned. Null for any other character, which gets out of its bed first (an order gets a sleeper up).
    /// </summary>
    OrderCheck? WaitsInCage(World world, int slot, Vector3 target, bool queued)
    {
        var cold = world.Characters.Cold(slot)!;
        if (!TaskStart.Eligible(world, cold, TaskType.MoveCusOrdered)) return PlayerOrders.Give(world, slot, MoveEntry(target), queued);

        if (cold.InSomething == Locks.HeldState.Bed) world.Fixtures.LeaveBed(world, world.Characters.IdOf(slot));
        return null;
    }

    /// <summary>
    /// The move to <paramref name="point"/> (shift + right click: after the order in hand), turning to <paramref name="facing"/> there when given;
    /// the character follows no one from then.
    /// </summary>
    OrderCheck GiveMoveTo(World world, int slot, Vector3 point, bool queued, float? facing = null, byte[]? route = null,
        SquadRoute? squad = null)
    {
        world.Characters.Cold(slot)!.FollowOrder = CharacterId.None;
        var entry = MoveEntry(point, facing, route);
        entry.SquadRoute = squad;

        return PlayerOrders.Give(world, slot, entry, queued);
    }

    /// <summary>
    /// A move order's entry: the point is both its goal and its task point; <paramref name="facing"/> the yaw it turns to there.
    /// </summary>
    OrderEntry MoveEntry(Vector3 point, float? facing = null, byte[]? route = null) =>
        new(TaskType.MoveCusOrdered, this) { Point = point, TaskPoint = point, Facing = facing, MoveRoute = route };

    /// <summary>
    /// The characters' points of a move order (order 0x1d in <c>FUN_1407f9e20</c>, <b>Verified</b>): an animal that the building the order is on
    /// keeps out and that is not inside it goes past the building's first door, or to the point itself for a building without a door, and draws
    /// no scatter; one with a point of its own in <paramref name="own"/> (<see cref="MoveOrder.Points"/>) goes there and draws none either; the
    /// others take <see cref="Formation.Scatter"/> in order.
    /// </summary>
    static Vector3[] MovePoints(World world, List<int> slots, Vector3 target, List<Vector3?>? own = null)
    {
        string? building = world.Walkability.InteriorNear(target, OrderBuildingReach);
        var points = new Vector3[slots.Count];
        var kept = new bool[slots.Count];
        for (int k = 0; k < slots.Count; k++)
            if (building is not null && KeptOutPoint(world, slots[k], building, target) is { } past) (points[k], kept[k]) = (past, true);

        // A character the order gives a point of its own (MoveOrder.Points, an engine extension) goes there and draws no scatter.
        for (int k = 0; k < slots.Count; k++)
            if (!kept[k] && own?[k] is { } mine) (points[k], kept[k]) = (mine, true);

        var spread = Formation.Scatter(slots.Count, new Vector2(target.X, target.Z), kept);
        for (int k = 0; k < slots.Count; k++)
            if (!kept[k]) points[k] = new Vector3(spread[k].X, target.Y, spread[k].Y);

        return points;
    }

    /// <summary>
    /// Where a move order on <paramref name="building"/> sends a character the building keeps out (<see cref="Locks.AnimalEntry.KeptOut(
    /// CharacterCold, bool, bool)"/>) from outside it: past its first door (<see cref="Locks.DoorPoints.PastFirstDoor"/>), else the order's
    /// point; null for any other character.
    /// </summary>
    static Vector3? KeptOutPoint(World world, int slot, string building, Vector3 target)
    {
        if (world.Characters.Cold(slot) is not { } c || !SquadRegistry.IsAnimal(c) || world.Sight.BuildingOf(slot) == building) return null;
        if (Locks.LockSystem.FirstDoor(world, building) is { } door)
            return Locks.AnimalEntry.KeptOut(c, door) ? Locks.DoorPoints.PastFirstDoor(world, door) ?? target : null;

        var record = world.SystemOf<Ai.AiSystem>()?.BuildingRecordOf(world, building, target);
        return record is not null && Locks.AnimalEntry.KeptOut(c, Locks.AnimalEntry.Allows(record), record.GetBool("cavernous")) ? target : null;
    }

    /// <summary>
    /// Rebuilds a squad's <see cref="Squad.FormationSlots"/> when its formation, head, members or their roles changed (serial). The head is the
    /// leader, or the squad mate the leader follows (the original's task-31 head). The slaves are its slave members and <paramref name="owned"/>, the
    /// slaves of other squads that obey it. The draws are keyed by the squad and the key, so a rebuild of the same squad gives the same slots.
    /// </summary>
    static void RefreshFormation(World world, Squad squad, List<CharacterId>? owned,
        Dictionary<int, (bool Drag, bool Formations)>? factionOptions)
    {
        var table = world.Characters;
        squad.ForceSpeed = world.ForcedSpeeds is { Count: > 0 } forced && forced.TryGetValue(squad.TemplateId, out byte force)
            ? force : Squad.NoForceSpeed;
        var head = FormationHead(table, squad);
        int type = SquadAiKeys.FormationOf(world, squad.Faction, null);
        ulong key = Rng.Mix((ulong)type ^ Rng.Key(head) << 2 ^ squad.ModFormationVersion << 40);
        foreach (var m in squad.Members) key = Rng.Mix(key ^ Rng.Key(m) ^ (ulong)(table.IsAlive(m) ? table.Cold(m.Slot)!.Role : 7) << 56);
        if (owned is not null) foreach (var o in owned) key = Rng.Mix(key ^ Rng.Key(o) ^ 8UL << 56);
        var options = FormationOptions(world, squad, factionOptions);
        var follow = ShapeFollow(squad, options);
        if (follow is { } shaped) key = Rng.Mix(key ^ ShapeKey(table, squad, shaped));

        var outsideHead = options is not null ? OutsideHeadOf(table, squad) : CharacterId.None;
        (FormationShape Shape, bool Ahead, float Gap)? outsideShape = !outsideHead.IsNone && options is { } chosen
            ? OwnShape(squad, chosen.Advanced)
            : null;
        if (outsideShape is { } behind) key = Rng.Mix(key ^ OutsideKey(table, squad, outsideHead, behind));
        if (key == squad.FormationKey) return;

        squad.FormationKey = key;
        RebuildFormation(world, squad, owned, head, type, follow);
        LayOutsideSlots(table, squad, outsideHead, outsideShape);
    }

    /// <summary>
    /// Builds the slots and the random draw delegate only when the squad's formation key changes.
    /// </summary>
    static void RebuildFormation(World world, Squad squad, List<CharacterId>? owned, CharacterId head, int type,
        (FormationShape Shape, bool Ahead, float Gap)? follow)
    {
        var table = world.Characters;
        squad.FormationHead = head;
        if (head.IsNone || !table.IsAlive(head))
        {
            squad.FormationSlots = [];
            return;
        }

        FormationMember Of(CharacterId id)
        {
            var c = table.Cold(id.Slot)!;
            return new FormationMember(id, c.Role, c.Animal is not null,
                Formation.RadiusScale * (c.FootprintRadius > 0 ? c.FootprintRadius : CombatTuning.DefaultFootprint));
        }

        var others = new List<FormationMember>();
        var slaves = new List<FormationMember>();

        foreach (var m in squad.Members)
        {
            if (m == head || !table.IsAlive(m)) continue;

            var member = Of(m);
            (member.Role == (int)SquadRole.Slave ? slaves : others).Add(member);
        }

        if (owned is not null) foreach (var o in owned) slaves.Add(Of(o) with { Role = (int)SquadRole.Slave });

        ulong draws = 0, seed = Rng.Hash(world.Seed, (ulong)squad.Id, RngPurpose.Formation, squad.FormationKey);
        squad.FormationSlots = Formation.Layout((SquadFormation)type, Of(head), others, slaves,
            () => Rng.Float(Rng.Hash(seed, 0, RngPurpose.Formation, draws++)));
        LayShapeSlots(table, squad, head, follow);
        LayModSlots(squad, head);
    }

    /// <summary>
    /// The formation settings that hold for a player squad (Formation drag, and whether Advanced squad formations is on too); null when Formation
    /// drag is off for its faction or the squad is no player's.
    /// </summary>
    static (bool Drag, bool Advanced)? FormationOptions(World world, Squad squad, Dictionary<int, (bool Drag, bool Formations)>? factionOptions)
    {
        if (squad.Faction < 0 || !world.Players.IsPlayed(squad.Faction)) return null;
        if (factionOptions is not null)
            return factionOptions.TryGetValue(squad.Faction, out var opts) && opts.Drag ? (true, opts.Formations) : null;

        return world.FormationDrag ? (true, world.SquadFormations) : null;
    }

    /// <summary>
    /// How a player squad follows in its own shape (docs/game/formations.md "Following"), null when it follows in the faction formation: with
    /// Formation drag on (<paramref name="options"/>), a squad a drag spaced follows at that gap, and with Advanced squad formations also one whose
    /// shape is not a line or whose leader walks ahead.
    /// </summary>
    static (FormationShape Shape, bool Ahead, float Gap)? ShapeFollow(Squad squad, (bool Drag, bool Advanced)? options)
    {
        if (options is not { } chosen) return null;

        bool own = chosen.Advanced && (squad.Shape != FormationShape.Line || squad.LeaderAhead);
        if (!own && squad.FormationGap < 0) return null;

        return OwnShape(squad, chosen.Advanced);
    }

    /// <summary>
    /// A squad's own shape, leader-ahead choice and gap: with Advanced squad formations off, a line at the drag's gap.
    /// </summary>
    static (FormationShape Shape, bool Ahead, float Gap) OwnShape(Squad squad, bool advanced)
    {
        var shape = advanced ? squad.Shape : FormationShape.Line;
        float gap = squad.FormationGap >= 0 ? Math.Min(squad.FormationGap, SquadSpacing.MaxGap) : FollowSlots.Gap;
        return (shape, advanced && squad.LeaderAhead, gap);
    }

    /// <summary>
    /// A key of a squad's shape, gap (to 0.1) and leader-ahead choice and its members' body radii (to 0.1), so its formation is rebuilt when one
    /// changes.
    /// </summary>
    static ulong ShapeKey(CharacterTable table, Squad squad, (FormationShape Shape, bool Ahead, float Gap) follow)
    {
        ulong key = Rng.Mix(0x5ca1ab1eUL ^ (ulong)follow.Shape << 8 ^ (follow.Ahead ? 1UL : 0) << 16 ^ (ulong)(int)MathF.Round(follow.Gap * 10) << 24);
        foreach (var m in squad.Members)
            if (table.IsAlive(m)) key = Rng.Mix(key ^ Rng.Key(m) ^ (ulong)(int)MathF.Round(BodyRadius(table, m) * 10) << 48);
        return key;
    }

    /// <summary>
    /// A character's body radius in a shape: its footprint times its size (<see cref="Combat.CombatSteering.Radius"/>).
    /// </summary>
    static float BodyRadius(CharacterTable table, CharacterId id) => Combat.CombatSteering.Radius(table.Cold(id.Slot));

    /// <summary>
    /// The character of another squad most of <paramref name="squad"/>'s living outside-following members are following now (the leader's choice,
    /// then squad order, on a tie), or <see cref="CharacterId.None"/> when none follows one. With Formation drag on, they keep the squad's own
    /// shape behind it (docs/game/formations.md "Following another squad") instead of each walking to the original's drawn distance from it
    /// (<see cref="PlainAim"/>), which bunched a squad of bodyguards round the one they guard.
    /// </summary>
    static CharacterId OutsideHeadOf(CharacterTable table, Squad squad)
    {
        var first = CharacterId.None;
        bool multiple = false;

        foreach (var m in squad.Members)
        {
            if (OutsideTarget(table, squad, m) is not { } target) continue;

            if (first.IsNone)
                first = target;
            else if (target != first)
            {
                multiple = true;
                break;
            }
        }

        if (first.IsNone || !multiple) return first;

        var counts = new Dictionary<CharacterId, int>();
        foreach (var m in squad.Members)
            if (OutsideTarget(table, squad, m) is { } target) counts[target] = counts.GetValueOrDefault(target) + 1;

        int most = 0;
        foreach (int c in counts.Values) if (c > most) most = c;

        if (!squad.Leader.IsNone && OutsideTarget(table, squad, squad.Leader) is { } led && counts.GetValueOrDefault(led) == most)
            return led;

        foreach (var m in squad.Members)
            if (OutsideTarget(table, squad, m) is { } target && counts[target] == most) return target;

        return first;
    }

    /// <summary>
    /// Whom a living member follows now when that is a living character outside its squad, else null.
    /// </summary>
    static CharacterId? OutsideTarget(CharacterTable table, Squad squad, CharacterId member)
    {
        if (!table.IsAlive(member) || table.Next[member.Slot].Task != (byte)CharacterTask.Follow) return null;

        var target = table.Cold(member.Slot)!.FollowOrder;
        return !target.IsNone && table.IsAlive(target) && table.Cold(target.Slot)!.SquadId != squad.Id ? target : null;
    }

    /// <summary>
    /// A key of an outside follow: whom, who follows it, and the shape they keep (<see cref="ShapeKey"/>).
    /// </summary>
    static ulong OutsideKey(CharacterTable table, Squad squad, CharacterId head, (FormationShape Shape, bool Ahead, float Gap) shape)
    {
        ulong key = Rng.Mix(0x0b5e55edUL ^ Rng.Key(head) ^ (ulong)(int)MathF.Round(BodyRadius(table, head) * 10) << 48);
        foreach (var m in squad.Members)
            if (OutsideTarget(table, squad, m) == head) key = Rng.Mix(key ^ Rng.Key(m));
        return Rng.Mix(key ^ ShapeKey(table, squad, shape));
    }

    /// <summary>
    /// Lays the slots of the members following a character of another squad (<see cref="OutsideHeadOf"/>): the squad's own shape behind it
    /// (<see cref="FollowSlots.Behind"/>), the leader at its front or alone ahead of it as chosen. Each slot is measured from that character
    /// (<see cref="Squad.OutsideHead"/>); a follower adds the depth of that character's own squad (<see cref="TrailDepth"/>). Without one, none.
    /// </summary>
    static void LayOutsideSlots(CharacterTable table, Squad squad, CharacterId head, (FormationShape Shape, bool Ahead, float Gap)? outside)
    {
        squad.OutsideHead = CharacterId.None;
        squad.OutsideSlots = null;
        if (head.IsNone || outside is not { } behind) return;

        var members = new List<CharacterId>();
        foreach (var m in squad.Members)
            if (OutsideTarget(table, squad, m) == head) members.Add(m);
        if (members.Count == 0) return;

        var (shape, ahead, gap) = behind;
        float[] radii = [.. members.Select(m => BodyRadius(table, m))];
        var slots = FollowSlots.Behind(shape, BodyRadius(table, head), radii, members.IndexOf(squad.Leader), ahead, gap);
        for (int i = 0; i < members.Count; i++) squad.FormationSlots[members[i]] = slots[i];

        squad.OutsideHead = head;
        squad.OutsideSlots = members.ToHashSet();
    }

    /// <summary>
    /// How far past <paramref name="followed"/>'s back its own squad's followers reach, so a squad following it marches one gap behind all of them:
    /// the deepest slot of its squad's members following it (<see cref="Squad.FormationSlots"/> from its <see cref="Squad.FormationHead"/>) minus
    /// <paramref name="followed"/>'s body radius; 0 when none extends past it or it is not the one its squad forms on. Reads the last tick's tasks,
    /// so it is the same whatever order the followers think in.
    /// </summary>
    static float TrailDepth(World world, CharacterId followed)
    {
        var table = world.Characters;
        if (table.Cold(followed.Slot) is not { SquadId: >= 0 } cold || world.Squads.Find(cold.SquadId) is not { } theirs) return 0;
        if (theirs.FormationHead != followed) return 0;

        float headBack = BodyRadius(table, followed);
        float back = headBack;
        foreach (var (member, slot) in theirs.FormationSlots)
        {
            if (member == followed || theirs.OutsideSlots?.Contains(member) == true || !table.IsAlive(member)) continue;
            if (table.Previous[member.Slot].Task != (byte)CharacterTask.Follow) continue;
            if (Followed(world, theirs, table.Cold(member.Slot)!) != followed) continue;

            back = MathF.Max(back, slot.X + BodyRadius(table, member));
        }

        return back - headBack;
    }

    /// <summary>
    /// Lays a squad's own shape (<see cref="ShapeFollow"/>) over the faction formation's: the head at the origin, each other living member at its
    /// slot of <see cref="FollowSlots"/>, in squad order; <see cref="Squad.ShapeSlots"/> names them. Without a shape, none.
    /// </summary>
    static void LayShapeSlots(CharacterTable table, Squad squad, CharacterId head, (FormationShape Shape, bool Ahead, float Gap)? follow)
    {
        squad.ShapeSlots = null;
        if (follow is not { } shaped) return;

        var members = new List<CharacterId> { head };
        foreach (var m in squad.Members)
            if (m != head && table.IsAlive(m) && squad.FormationSlots.ContainsKey(m)) members.Add(m);
        if (members.Count < 2) return;

        var slots = FollowSlots.Of(shaped.Shape, [.. members.Select(m => BodyRadius(table, m))], 0, shaped.Ahead, shaped.Gap);
        for (int i = 1; i < members.Count; i++) squad.FormationSlots[members[i]] = slots[i];
        squad.ShapeSlots = members.Skip(1).ToHashSet();
    }

    /// <summary>
    /// A mod's formation for a squad (<see cref="SquadFormationSlots"/>): kept on the squad when it exists and every slot is finite, a copy of at
    /// most <see cref="MaxModSlots"/> slots; the formation is rebuilt with it at this step's refresh. Null or empty slots drop it.
    /// </summary>
    static void SetModSlots(World world, SquadFormationSlots command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad) return;
        if (command.Slots is { } given && given.Values.Any(v => !float.IsFinite(v.X) || !float.IsFinite(v.Y))) return;

        var slots = command.Slots is { Count: > 0 } some ? some.Take(MaxModSlots).ToDictionary(p => p.Key, p => p.Value) : null;
        squad.ModFormationSlots = slots;
        squad.ModFormationVersion++;
    }

    /// <summary>
    /// Lays a mod's slots (<see cref="Squad.ModFormationSlots"/>) over the faction formation's: each listed follower that has a slot takes the mod's;
    /// the head stays at the formation's origin.
    /// </summary>
    static void LayModSlots(Squad squad, CharacterId head)
    {
        if (squad.ModFormationSlots is not { } mod) return;

        foreach (var (id, slot) in mod)
            if (id != head && squad.FormationSlots.ContainsKey(id)) squad.FormationSlots[id] = slot;
    }

    /// <summary>
    /// The character a squad's formation is laid out from: its leader, or the squad mate the leader follows.
    /// </summary>
    static CharacterId FormationHead(CharacterTable table, Squad squad)
    {
        var leader = squad.Leader;
        if (leader.IsNone || !table.IsAlive(leader)) return leader;

        var followed = table.Cold(leader.Slot)!.FollowOrder;
        bool followsMate = table.Next[leader.Slot].Task == (byte)CharacterTask.Follow && !followed.IsNone && squad.Members.Contains(followed)
            && table.IsAlive(followed);
        return followsMate ? followed : leader;
    }

    /// <summary>
    /// One character of the chain walk (<see cref="BreakCircle(World, CharacterId)"/>).
    /// </summary>
    static void BreakCircle(World world, CharacterId ordered, int slot, List<int> seen)
    {
        var table = world.Characters;

        // Engine guard: the original has none on the job walk; a chain is cut at 64 characters like the one-shot walk was.
        if (seen.Count >= 64 || seen.Contains(slot)) return;

        seen.Add(slot);
        var cold = table.Cold(slot)!;

        // The one-shot follow (a running follow job's FollowOrder is the job's, handled with the jobs).
        var order = cold.FollowOrder;
        bool jobRuns = Production.PermaJobs.ListJob(cold, (CharacterTask)table.Next[slot].Task) is { } running
            && Production.PermaJobs.Follows(running.Row);

        if (!order.IsNone && !jobRuns)
        {
            if (order == ordered)
            {
                cold.FollowOrder = CharacterId.None;
                if (table.Next[slot].Task == (byte)CharacterTask.Follow) TaskStart.Stand(table, slot);
            }
            else if (table.TryResolveNext(order, out int next)) BreakCircle(world, ordered, next, seen);
        }

        if (!cold.Jobs.Exists(j => j.Type == TaskType.StayCloseToTarget)) return;

        for (int k = 0; k < cold.Jobs.Count; k++)
        {
            var job = cold.Jobs[k];
            if (job.Type is not (TaskType.StayCloseToTarget or TaskType.Bodyguard)) continue;

            if (job.Character == ordered)
            {
                Production.ProductionSystem.RemoveJob(world, slot, k);
                k--;
            }
            else if (!job.Character.IsNone && table.TryResolveNext(job.Character, out int next))
                BreakCircle(world, ordered, next, seen);
        }
    }

    #endregion

    #region Paths

    /// <summary>
    /// The path service the walkers ask (owned: <see cref="Dispose"/> stops it).
    /// </summary>
    public PathService Paths { get; } = paths;

    /// <summary>
    /// How far (units) a player's order with no path at all may stand in for one by walking straight at its goal (a few metres, the width of a room:
    /// one shoved into furniture is that close). A goal further off is off the mesh as a rule, and walking at it would go on for ever, so the order
    /// is dropped (engine choice; what the original does is unknown).
    /// </summary>
    public const float StraightOrderReach = 64;

    /// <summary>
    /// Seconds between a follower's path requests, and the wait after a failed one.
    /// </summary>
    public const float RepathSeconds = 0.5f, FailedPathWait = 2;

    /// <summary>
    /// Number of negative owner buckets NPCs stripe across on a server so thousands of NPCs are neither capped to one seat's per-tick path limit nor
    /// starved 1-vs-N against active player seats, and newly spawned high-slot squads are not trapped behind low-slot residents.
    /// </summary>
    const int ServerNpcPathBuckets = 8;

    /// <summary>
    /// Seconds between the requests of a walker on the provisional part of a long route (<see cref="PathResult.Exact"/>), which ask for the path
    /// again as zones load ahead of it, and how many times running it may be stopped there by ground the route did not know before it gives up
    /// (engine choices).
    /// </summary>
    public const float ProvisionalRepathSeconds = 2;

    /// <summary>
    /// How many times running a walker on the provisional part may be stopped there before it gives up (<see cref="ProvisionalRepathSeconds"/>).
    /// </summary>
    public const int ProvisionalBlockedLimit = 5;

    /// <summary>
    /// How many times running a walker stopped on the navmesh part of its path (no ground it can stand on ahead) asks for the path again from where
    /// it stands before it drops it (engine choice: from a slightly different spot the path can start elsewhere, docs/game/pathfinding.md "Own
    /// builder"). A block while a request is in flight does not count: the walker stands until the answer comes. A player's move order
    /// (<see cref="CharacterCold.OrderMove"/>) is not dropped for it (<see cref="BlockedRetrySeconds"/>).
    /// </summary>
    public const int BlockedRepathLimit = 3;

    /// <summary>
    /// Seconds between the requests of a move-order walker still blocked past <see cref="BlockedRepathLimit"/> /
    /// <see cref="ProvisionalBlockedLimit"/>: it keeps the order, stands and asks again from where it stands (the original's agent asks again after 5
    /// s off its path and never gives the walk up; docs/game/pathfinding.md "Walls").
    /// </summary>
    public const float BlockedRetrySeconds = 5;

    /// <summary>
    /// How far (units) a walker may be off a leg of its new path to enter the path there (<see cref="Join"/>; engine choice: a stride).
    /// </summary>
    public const float JoinSlack = ArriveRadius;

    /// <summary>
    /// Maximum lateral distance (units) from a new path leg and maximum cut probe distance when joining a path answered after the walker moved on
    /// (<see cref="JoinMoved"/>; engine choice: prevents U-turns back to stale start points when a moving repath diverges slightly from the old path).
    /// </summary>
    const float MaxMovedGap = 60, MaxMovedCut = 200;

    /// <summary>
    /// Spacing (units) of the points a path is tested at for the zones it crosses (<see cref="Crosses"/>; engine choice, well under a zone).
    /// </summary>
    const float ZoneProbeStep = 100;

    /// <summary>
    /// Maximum number of recent zone-load repath batches kept for in-flight requests (<see cref="_pendingRepaths"/>).
    /// </summary>
    const int MaxPendingRepaths = 32;

    /// <summary>
    /// Recent zone-load batches (each paired with the highest path request id submitted before it) checked when in-flight requests return, so
    /// unrelated zone loads do not cancel pending requests and send them to the back of the queue.
    /// </summary>
    readonly List<(long MaxRequestId, IReadOnlySet<ZoneCoordinate> Zones)> _pendingRepaths = [];

    /// <summary>
    /// The system owns its path service (the host hands it over at construction), so disposing the system stops the path thread.
    /// </summary>
    public void Dispose() => Paths.Dispose();

    /// <summary>
    /// Asks the path service for the paths wanted (serial), after gathering the speed groups.
    /// </summary>
    public void Schedule(World world)
    {
        _incomingOrderRoutes.Clear();
        Fights ??= world.Systems.OfType<CombatSystem>().FirstOrDefault();
        _carriers = world.CarrierSpaces;
        var table = world.Characters;
        var next = table.Next;
        _groupSpeeds.Gather(world);
        _groupPace.Gather(world, _groupRoutes.Groups);
        MeasureBodies(table);
        Paths.BeginTick(world.Settings.Server);
        _ = world.Fixtures.DoorPicks;   // the door spots and the doors by building, for the followers of a leader shut in (Think reads them)
        _ = world.Fixtures.DoorsByBuilding;

        if (world.Tick % RestLookTicks == 0) RestNearGoal(world);
        long dropTicks = Math.Max(1L, (long)(Navigation.ZoneRooms.DropSeconds / world.TickSeconds));
        if (world.Tick % dropTicks == 0 && Navigation.NavmeshWalkability.Of(world.Walkability) is { } nav)
            Navigation.ZoneRooms.DropUnused(nav.World);
        Paths.BeginBatch();
        try
        {
            SubmitWanted(world, table, next);
        }
        finally
        {
            Paths.EndBatch();
        }

        // The synchronous service has the answers already.
        if (Paths.IsSynchronous) ApplyAnswers(world);
        _groupRoutes.Tick(world);
    }

    /// <summary>
    /// Seconds without getting anywhere after which a move order ends near the last point of a way that stops short of its goal (engine choice).
    /// </summary>
    internal const float RestSeconds = 10;

    /// <summary>
    /// How near (units) the end of a shortened path a walker must be for <see cref="RestSeconds"/> to count (engine choice).
    /// </summary>
    internal const float RestNear = 100;

    /// <summary>
    /// Ticks between two <see cref="RestNearGoal"/> checks (engine choice).
    /// </summary>
    const int RestLookTicks = 15;

    /// <summary>
    /// A move order to a place that cannot be reached leads to the nearest place that can (<see cref="NavmeshWalkability.StopsNear"/>), and that may
    /// lie in a corner or a crowd where not everybody fits: a walker that stops getting anywhere close to it is there. One that waits for a path,
    /// opens a door, fights or lies on the ground is not counted.
    /// </summary>
    static void RestNearGoal(World world)
    {
        if (Navigation.NavmeshWalkability.Of(world.Walkability) is not { StopsNear: true }) return;

        var table = world.Characters;
        var next = table.Next;
        for (int i = 0; i < next.Length; i++)
        {
            ref var n = ref next[i];
            if (table.Cold(i) is not { IsPlayer: true } cold) continue;

            if (!n.Alive || n.Task != (byte)CharacterTask.GoTo || !cold.OrderMove)
            {
                if (cold.NearEnd.Tick != 0) cold.NearEnd = default;
                continue;
            }

            var at = new Vector2(n.Position.X, n.Position.Z);
            bool walks = (n.Flags & (ushort)(MoveFlags.HasPath | MoveFlags.NeedPath | MoveFlags.Pending)) == (ushort)MoveFlags.HasPath
                && !cold.InCombat && cold.DoorSpot is null && cold.CarriedBy.IsNone && world.Tick >= cold.StaggeredUntil
                && world.Tick >= cold.GettingUpUntil && cold.PathGoal == n.Goal && cold.PathExact >= cold.Path.Length && cold.Path is [.., var end]
                && Vector2.DistanceSquared(new(end.X, end.Z), n.Goal) > Navigation.NavQuery.GoalSnap * Navigation.NavQuery.GoalSnap
                && Vector2.DistanceSquared(new(end.X, end.Z), at) < RestNear * RestNear;
            if (!walks || cold.NearEnd.Tick == 0 || Vector2.DistanceSquared(at, cold.NearEnd.At) > ArriveRadius * ArriveRadius)
            {
                cold.NearEnd = (at, walks ? world.Tick : 0);
                continue;
            }

            if ((world.Tick - cold.NearEnd.Tick) * world.TickSeconds < RestSeconds) continue;

            cold.NearEnd = default;
            FinishWalk(world, i);
        }
    }

    /// <summary>
    /// Submits the path of every character that wants one, in slot order; one whose goal is on a carrier's closed floor gives up its walk instead, and
    /// one with a locked door on its way out, or into its own house, opens it first (<see cref="Locks.LockSystem.DoorFirst"/>).
    /// </summary>
    void SubmitWanted(World world, CharacterTable table, Span<CharacterHot> next)
    {
        var locks = world.SystemOf<Locks.LockSystem>();
        for (int i = 0; i < next.Length; i++)
        {
            if (!next[i].Alive || (next[i].Flags & (ushort)MoveFlags.NeedPath) == 0) continue;

            var cold = table.Cold(i)!;
            if (cold.Aboard is not null) continue;   // one on a carrier's closed floor walks where its mod has it, not a path
            if (WaitsAfterGivingUp(world, next[i], cold)) continue;
            if (_carriers!.Floors.Count > 0 && _carriers.ClosedAt(next[i].Goal))
            {
                // Nothing outside a carrier's closed floor reaches it (Carriers.CarrierSpaces.ClosedAt): no way there.
                FailWalk(world, i);
                continue;
            }

            if (locks?.DoorFirst(world, i) == true) continue;

            SubmitPath(world, i, ref next[i], cold);
        }
    }

    /// <summary>
    /// Submits the first request with the order's route if it still goes to that goal. A road route continuation carries the remaining road
    /// waypoints; a splice or retry needs its own search.
    /// </summary>
    void SubmitPath(World world, int slot, ref CharacterHot next, CharacterCold cold)
    {
        // From the height of a hill hidden inside a building the search would start outside.
        SeatOnFloor(world.Walkability, ref next, cold);
        if (_groupRoutes.TakesOver(world, slot, ref next, cold)) return;

        // The goal's floor: the height the order was given at (a follower's leader on another storey), else the character's own (a wander or
        // follow goal on its level); the leaf's foot for the leg to a locked door on the way.
        var goal = LegGoal(next, cold);
        bool toDoor = cold.DoorSpot is not null;
        bool onFloor = toDoor || cold.GoalHeightAt == next.Goal && !float.IsNaN(cold.GoalHeight);
        float nearY = cold.DoorSpot?.Y ?? (onFloor ? cold.GoalHeight : next.Position.Y);
        var splice = SpliceTarget(next, cold);
        if (cold.SpliceTo is not null && splice is { } onLeg)
            splice = onLeg with { Y = world.Walkability.TerrainHeight(onLeg.X, onLeg.Z) };
        var to = splice ?? new Vector3(goal.X, GoalHeight(world.Walkability, goal, nearY, onFloor), goal.Y);

        int roadStartIndex = 0;
        var roadWaypoints = splice is null ? NextRoadWaypoints(next, cold, out roadStartIndex) : null;
        var route = splice is null && roadWaypoints is null && !toDoor ? cold.MoveRoute : null;
        cold.MoveRoute = null;

        // The squad's shared route leads to the order's goal: the walk after the door takes it.
        SquadRoute? squad = null;
        if (!toDoor && cold.OrderMove && cold.OrderQueue.Front is { SquadRoute: { } shared } order)
        {
            order.SquadRoute = null;
            if (splice is null && roadWaypoints is null && shared.Register(next.Position, to, cold.EffectiveRoadPreference) && route is null)
                squad = shared;
        }

        cold.PathRequest = Paths.Submit(new CharacterId(slot, next.Generation), PathOwner(world, slot, cold), next.Position, to,
            CombatSteering.Radius(cold), WaterCost.Of(cold), cold.EffectiveRoadPreference, route, roadWaypoints, roadStartIndex,
            roadWaypoints is not null ? cold.RoadExitChecked : default, squad,
            nearest: cold.OrderMove && !toDoor && splice is null);

        if (splice is null) cold.SplicePath = null;
        else cold.SpliceRequest = cold.LastSplice = cold.PathRequest;

        next.Flags = (ushort)((next.Flags & ~(ushort)MoveFlags.NeedPath) | (ushort)MoveFlags.Pending);
    }

    /// <summary>
    /// Clears any committed road route state on <paramref name="cold"/>.
    /// </summary>
    static void ClearRoad(CharacterCold cold)
    {
        cold.RoadRoute = null;
        cold.RoadIndex = 0;
        cold.RoadStopCursors = null;
        cold.RoadExitChecked = default;
    }

    /// <summary>
    /// Snapshots <paramref name="cold"/>'s current road waypoint progress into <see cref="CharacterCold.RoadIndex"/> and clears the path-bound
    /// <see cref="CharacterCold.RoadStopCursors"/> before the path cursor resets (for example on a combat stagger restart or an older path answer
    /// for the same goal), so the next continuation resumes from the current node instead of rewinding to index 0.
    /// </summary>
    internal static void FreezeRoadProgress(in CharacterHot n, CharacterCold cold)
    {
        if (!HasRoadRoute(n, cold)) return;

        cold.RoadIndex = CurrentRoadIndex(in n, cold);
        cold.RoadStopCursors = null;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> holds an active road route matching <paramref name="n"/>'s current walk goal.
    /// </summary>
    internal static bool HasRoadRoute(in CharacterHot n, CharacterCold cold) =>
        cold.RoadRoute is { Length: > 0 } && Walks(n.Task) && cold.RoadGoal == LegGoal(n, cold);

    /// <summary>
    /// The one place a walk's paths lead to: the spot at a locked door it opens first (<see cref="CharacterCold.DoorSpot"/>), else the walk's goal.
    /// A path is asked for, followed and spliced by this, never by <see cref="CharacterHot.Goal"/>, which stays what the walk's owner set.
    /// </summary>
    internal static Vector2 LegGoal(in CharacterHot n, CharacterCold cold) => cold.DoorSpot is { } door ? new Vector2(door.X, door.Z) : n.Goal;

    /// <summary>
    /// Committed road waypoints and current continuation start index (<paramref name="startIndex"/>) for <paramref name="cold"/> without copying
    /// the array, or null when no road route applies or the walker is within <see cref="Navigation.NavmeshWalkability.RoadLeaveDistanceSq"/> of
    /// its final goal.
    /// </summary>
    internal static RoadWaypoint[]? NextRoadWaypoints(in CharacterHot n, CharacterCold cold, out int startIndex)
    {
        startIndex = 0;
        if (!HasRoadRoute(n, cold))
        {
            ClearRoad(cold);
            return null;
        }

        // Within sqrt(300000) (~547.7) X/Z of the final goal, leave the road for the final goal (CharMovement::update 0x14065ffa0).
        var pos = new Vector2(n.Position.X, n.Position.Z);
        if (Vector2.DistanceSquared(pos, LegGoal(n, cold)) < Navigation.NavmeshWalkability.RoadLeaveDistanceSq)
        {
            ClearRoad(cold);
            return null;
        }

        var road = cold.RoadRoute!;
        int idx = CurrentRoadIndex(n, cold);

        // Advance past any intermediate road waypoint already within its road's width (FUN_14045b850).
        while (idx + 1 < road.Length && road[idx].Width > 0
            && Vector2.DistanceSquared(pos, new(road[idx].Position.X, road[idx].Position.Z)) < road[idx].Width * road[idx].Width)
            idx++;

        startIndex = idx;
        return road;
    }

    /// <summary>
    /// Index in <see cref="CharacterCold.RoadRoute"/> of the waypoint the character is currently heading toward, read from
    /// <see cref="CharacterCold.RoadIndex"/>, <see cref="CharacterCold.RoadStopCursors"/> and <see cref="CharacterHot.PathCursor"/> so hairpin
    /// bends, stagger restarts, older answers and provisional advances keep exact progress.
    /// </summary>
    internal static int CurrentRoadIndex(in CharacterHot n, CharacterCold cold)
    {
        var road = cold.RoadRoute!;
        var stops = cold.RoadStopCursors;
        int baseIdx = Math.Clamp(cold.RoadIndex, 0, road.Length - 1);
        if (stops is null) return baseIdx;
        if (n.PathCursor >= cold.PathExact)
            return Math.Min(baseIdx + stops.Length + (n.PathCursor - cold.PathExact), road.Length - 1);
        if (stops.Length == 0) return baseIdx;

        for (int k = 0; k < stops.Length; k++)
            if (n.PathCursor <= stops[k]) return Math.Min(baseIdx + k, road.Length - 1);

        return Math.Min(baseIdx + stops.Length, road.Length - 1);
    }

    /// <summary>
    /// Whose turn a character's path request takes in the queue: on a server its seat's number (or one of <see cref="ServerNpcPathBuckets"/> shared
    /// NPC buckets striped by slot); in singleplayer direct player orders, autonomous player characters (jobs, followers) and NPCs each take turns so
    /// dense crowds do not starve player orders.
    /// </summary>
    internal static int PathOwner(World world, int slot, CharacterCold cold)
    {
        if (world.Settings.Server is not null)
            return world.Players.SeatFor(cold)?.Id ?? (PathService.NpcOwner - (slot & (ServerNpcPathBuckets - 1)));
        if (!cold.IsPlayer) return PathService.NpcOwner;

        bool directOrder = cold.OrderMove || cold.Running is { Source: TaskSource.Order };
        return directOrder ? PathService.PlayerOrderOwner : PathService.PlayerOwner;
    }

    /// <summary>
    /// The height a path is asked to: the surface at the goal on the floor <paramref name="nearY"/> is on. For a goal given with its floor
    /// (<paramref name="onFloor"/>: an order's height, a building site's) with no surface there within reach of that floor, the floor's own height,
    /// not another floor's: where the goal's floor is cut away under a floor above (a row of prisoner cages), the floor above was taken and the walk
    /// ended on it (#1108).
    /// </summary>
    internal static float GoalHeight(IWalkability walk, Vector2 goal, float nearY, bool onFloor)
    {
        if (!onFloor) return walk.GroundHeight(goal.X, goal.Y, nearY);
        return walk.TryStand(goal.X, goal.Y, nearY, out float y) ? y : nearY;
    }

    /// <summary>
    /// Whether a walk waits before asking for its path: one sent again to the goal a walk was just given up at (<see cref="GiveUpWalk"/>), until
    /// <see cref="BlockedRetrySeconds"/> have passed since. The AI sends a failed errand again at its next think (a patrol leader the same tick),
    /// and each try is a whole search (<b>Observed</b>, #1054: a pack beast herd's leader blocked where it stood asked for its 4,800-unit patrol
    /// path every other tick, 20-130 ms a search). A player's move order asks at once.
    /// </summary>
    static bool WaitsAfterGivingUp(World world, in CharacterHot n, CharacterCold cold) =>
        world.Tick < cold.GivenUpRetryTick && n.Task == (byte)CharacterTask.GoTo && !cold.OrderMove && cold.DoorSpot is null
        && Vector2.DistanceSquared(n.Goal, cold.GivenUpGoal) < 1;

    /// <summary>
    /// Books a walk the movement system gives up, so that one sent to the same goal again waits (<see cref="WaitsAfterGivingUp"/>).
    /// </summary>
    static void GiveUpWalk(World world, in CharacterHot n, CharacterCold cold)
    {
        cold.GivenUpGoal = n.Goal;
        cold.GivenUpRetryTick = world.Tick + (long)MathF.Ceiling(BlockedRetrySeconds / world.TickSeconds);
    }

    /// <summary>
    /// Takes the path service's answers (serial): the answer to a walker's latest request, or a found path newer than the one it follows.
    /// </summary>
    void ApplyAnswers(World world)
    {
        var table = world.Characters;
        bool allDone = Paths.Pending == 0;

        foreach (var answer in Paths.Drain())
        {
            if (!table.TryResolveNext(answer.Character, out int slot)) continue;

            var cold = table.Cold(slot)!;
            ref var n = ref table.Next[slot];

            if (cold.PathRequest != answer.Id)
            {
                TakeOlderAnswer(world.Walkability, ref n, cold, answer);
                continue;
            }

            n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.Pending);
            if (TakeSpliceAnswer(world.Walkability, ref n, cold, answer))
            {
                if (answer.Path.Found) RepathIfCrossedLoaded(ref n, cold, answer.Id);
                continue;
            }

            if (answer.Path.Found)
            {
                cold.PathFailed = false;
                TakePath(world.Walkability, ref n, cold, answer.Path);
                RepathIfCrossedLoaded(ref n, cold, answer.Id);
            }
            else if (answer.Path.GoesOn && Walks(n.Task) || RetryAfterZoneLoad(in n, cold, answer.Id))
            {
                n.Flags |= (ushort)MoveFlags.NeedPath;
            }
            else if (!ReferenceEquals(answer.Path, PathResult.GoOn) || (n.Flags & (ushort)MoveFlags.HasPath) == 0)
            {
                NoPathFound(world, slot, ref n, cold, answer.Path.Unreachable);
            }
        }

        if (allDone && _pendingRepaths.Count > 0) _pendingRepaths.Clear();
        _groupRoutes.TakeAnswers(world);
    }

    /// <summary>
    /// If any zone went live after <paramref name="requestId"/> was submitted and the returned path crosses it, asks for a splice or road
    /// continuation while the walker already moves along the returned path.
    /// </summary>
    void RepathIfCrossedLoaded(ref CharacterHot n, CharacterCold cold, long requestId)
    {
        if (_pendingRepaths.Count == 0 || !Walks(n.Task) || (n.Flags & (ushort)MoveFlags.HasPath) == 0) return;

        bool onRoad = HasRoadRoute(n, cold);
        for (int k = 0; k < _pendingRepaths.Count; k++)
        {
            var (maxId, zones) = _pendingRepaths[k];
            if (requestId > maxId) continue;

            if (onRoad)
            {
                if (n.PathCursor < cold.PathExact && !Crosses(n.Position, cold.Path, n.PathCursor, zones, cold.PathExact)) continue;

                cold.SplicePath = null;
                n.Flags |= (ushort)MoveFlags.NeedPath;
                return;
            }

            if (!Crosses(n.Position, cold.Path, n.PathCursor, zones)) continue;

            AskSplice(ref n, cold, zones);
            return;
        }
    }

    /// <summary>
    /// Whether a failed search submitted as <paramref name="requestId"/> may have missed a zone that went live at its start or goal while in flight.
    /// </summary>
    bool RetryAfterZoneLoad(in CharacterHot n, CharacterCold cold, long requestId)
    {
        if (_pendingRepaths.Count == 0 || !Walks(n.Task)) return false;

        var fromZone = WorldLayout.ZoneOf(n.Position.X, n.Position.Z);
        var goal = LegGoal(n, cold);
        var toZone = WorldLayout.ZoneOf(goal.X, goal.Y);
        for (int k = 0; k < _pendingRepaths.Count; k++)
        {
            var (maxId, zones) = _pendingRepaths[k];
            if (requestId <= maxId && (zones.Contains(fromZone) || zones.Contains(toZone))) return true;
        }

        return false;
    }

    /// <summary>
    /// The answer to an older request: the character was given another goal since. Orders given again every tick (a held right button) are each
    /// replaced before their path comes, so a found path newer than the one followed is still taken while the latest request is on its way.
    /// </summary>
    internal static void TakeOlderAnswer(IWalkability walk, ref CharacterHot n, CharacterCold cold, PathAnswer answer)
    {
        bool waiting = (n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0;
        if (!answer.Path.Found || !waiting || !Walks(n.Task) || answer.Id <= cold.PathApplied || answer.Id == cold.LastSplice)
            return;

        TakePath(walk, ref n, cold, answer.Path, adoptRoad: false);
        cold.PathApplied = answer.Id;
    }

    /// <summary>
    /// Whether the task walks a path to a goal of its own: a walk, or a talk act-out walking up to its target (<see cref="Aim"/>).
    /// </summary>
    static bool Walks(byte task) => task is (byte)CharacterTask.GoTo or (byte)CharacterTask.Talk;

    /// <summary>
    /// The latest request found no path: a player's short order walks straight at its goal (not one on ground its own cannot reach,
    /// <paramref name="unreachable"/>: behind a wall or a locked door it would walk through them), any other walk is dropped and waits.
    /// </summary>
    static void NoPathFound(World world, int slot, ref CharacterHot n, CharacterCold cold, bool unreachable)
    {
        // A player ordered out of a spot no path can leave (shut in a hollow the navmesh does not cross, or shoved into one) walks straight
        // at the order's goal instead of losing the order: the ordinary step test still refuses what it cannot walk, and EscapesToward above
        // clears the step out of a hole that cuts the mesh. Only a short order with a goal on the mesh: a goal off it (a click that hit
        // nothing, an order restored from a save) would be walked at for ever, through walls, so it keeps the drop.
        var goal = LegGoal(n, cold);
        float toGoal = new Vector2(goal.X - n.Position.X, goal.Y - n.Position.Z).Length();
        bool shortHop = toGoal <= StraightOrderReach && world.Walkability.IsWalkable(goal.X, goal.Y, n.Position.Y);

        if (cold.IsPlayer && n.Task == (byte)CharacterTask.GoTo && shortHop && !unreachable)
        {
            cold.PathFailed = false;
            ClearRoad(cold);
            cold.Path = [new Vector3(goal.X, n.Position.Y, goal.Y)];
            cold.PathStart = n.Position;
            cold.PathGoal = goal;
            cold.PathExact = int.MaxValue;
            n.PathCursor = 0;
            n.Flags |= (ushort)MoveFlags.HasPath;
            return;
        }

        // No way there: the old path (an order given on the move) is dropped too.
        bool following = (n.Flags & (ushort)MoveFlags.HasPath) != 0;
        cold.PathFailed = true;
        ClearRoad(cold);
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.HasPath);
        n.PathCursor = 0;
        n.TaskTime = FailedPathWait;
        if (cold.DoorSpot is not null) return;   // no way to the door on its way: the lock system fails the walk (LockSystem.ReachDoor)

        if (n.Task == (byte)CharacterTask.GoTo)
        {
            LogDropped(world, n, cold, following ? "no path found on asking again (the path it followed is dropped)" : "no path found");
            GiveUpWalk(world, n, cold);
            EndWalk(cold, WalkEnd.Failed);
            PlayerOrders.WalkFailed(cold);
            TaskStart.Step(world.Characters, slot, CharacterTask.Idle);
        }
    }

    /// <summary>
    /// Follows a found path from its point after the start (the start is where the walker stood when it asked), entering it at <see cref="Join"/>.
    /// </summary>
    static void TakePath(IWalkability walk, ref CharacterHot n, CharacterCold cold, PathResult path, bool adoptRoad = true)
    {
        cold.Path = [.. path.Points.Skip(1)];
        cold.PathStart = path.Points[0];
        cold.PathGoal = adoptRoad ? LegGoal(n, cold) : new Vector2(float.NaN, float.NaN);
        cold.PathExact = path.IsProvisional ? path.Exact - 1 : int.MaxValue;
        if (adoptRoad)
        {
            if (Walks(n.Task) && path.RoadWaypoints is not null)
            {
                cold.RoadRoute = path.RoadWaypoints;
                cold.RoadIndex = path.RoadStartIndex;
                cold.RoadStopCursors = path.RoadStopCursors;
                cold.RoadGoal = cold.PathGoal;
                cold.RoadExitChecked = path.RoadExitChecked;
            }
            else
            {
                ClearRoad(cold);
            }
        }
        else if (HasRoadRoute(n, cold))
        {
            FreezeRoadProgress(in n, cold);
        }
        else
        {
            ClearRoad(cold);
        }
        if (LeadsOn(path)) cold.ProvisionalBlocked = 0;

        n.PathCursor = Join(walk, n.Position, path.Points[0], cold.Path, held: cold.BlockedRepaths > 0);
        cold.PathAskAhead = AskAheadFrom(cold.PathStart, cold.Path, cold.PathExact);
        n.Flags |= (ushort)MoveFlags.HasPath;
    }

    /// <summary>
    /// Whether <paramref name="path"/> is more than a stride back to the spot the walker was stopped at: it has no provisional part, or its navmesh
    /// part goes farther than <see cref="ArriveRadius"/> from its start. One pushed about at the nearest point it reaches is given such short ways
    /// back, which are no way on: its stops count on (<see cref="ProvisionalBlockedLimit"/>).
    /// </summary>
    static bool LeadsOn(PathResult path)
    {
        if (!path.IsProvisional) return path.Points.Count > 1;

        var start = new Vector2(path.Points[0].X, path.Points[0].Z);
        for (int i = 1; i < path.Exact && i < path.Points.Count; i++)
        {
            if (Vector2.Distance(start, new Vector2(path.Points[i].X, path.Points[i].Z)) > ArriveRadius) return true;
        }

        return false;
    }

    /// <summary>
    /// The point of a new path a walker heads for first. A path asked for on the move (the provisional part of a long route asks every few seconds)
    /// starts where the walker stood then; it has walked on meanwhile, and heading for the path's first point would turn it back and round (engine
    /// choice). So the end of the leg nearest it, among the legs within the distance it has come, when it is within <see cref="JoinSlack"/> of that
    /// leg and can step toward its end; for a walker that moved past <see cref="JoinSlack"/> while waiting, <see cref="JoinMoved"/> widens the search
    /// with a full wall-and-surface cut check; else 0. One <paramref name="held"/> is tested more closely (<see cref="CanCut"/>).
    /// </summary>
    static int Join(IWalkability walk, Vector3 at, Vector3 start, Vector3[] path, bool held)
    {
        var here = new Vector2(at.X, at.Z);
        float moved = Vector2.Distance(new Vector2(start.X, start.Z), here);
        float reach = moved + JoinSlack;
        int join = NearestLeg(here, start, path, reach, JoinSlack);

        if (join > 0 && CanCut(walk, at, path[join], held)) return join;
        if (moved <= JoinSlack) return 0;

        return JoinMoved(walk, at, here, start, path, reach, held);
    }

    /// <summary>
    /// Fallback for <see cref="Join"/> when the walker moved beyond <see cref="JoinSlack"/> before its path answer arrived and the new path diverges
    /// by more than <see cref="JoinSlack"/>: picks the nearest leg within <see cref="MaxMovedGap"/> and enters at its end when
    /// <see cref="CanCut"/> clears the line up to <see cref="MaxMovedCut"/>.
    /// </summary>
    static int JoinMoved(IWalkability walk, Vector3 at, Vector2 here, Vector3 start, Vector3[] path, float reach, bool held)
    {
        int join = NearestLeg(here, start, path, reach, MathF.Min(reach, MaxMovedGap));
        if (join <= 0) return 0;

        float dist = Vector2.Distance(here, new Vector2(path[join].X, path[join].Z));
        return CanCut(walk, at, path[join], held, MathF.Min(dist, MaxMovedCut)) ? join : 0;
    }

    /// <summary>
    /// The end of the leg of <paramref name="path"/> (from <paramref name="start"/>) nearest <paramref name="here"/>, among the legs that begin within
    /// <paramref name="reach"/> along it and lie nearer than <paramref name="gap"/>; 0 when none does.
    /// </summary>
    static int NearestLeg(Vector2 here, Vector3 start, Vector3[] path, float reach, float gap)
    {
        var a = new Vector2(start.X, start.Z);
        float along = 0, best = gap;
        int leg = 0;

        for (int k = 0; k < path.Length && along <= reach; k++)
        {
            var b = new Vector2(path[k].X, path[k].Z);
            float distance = SegmentDistance(here, a, b);
            if (distance < best) (best, leg) = (distance, k);
            along += Vector2.Distance(a, b);
            a = b;
        }

        return leg;
    }

    /// <summary>
    /// The distance from <paramref name="p"/> to the segment from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lengthSquared = ab.LengthSquared();
        float t = lengthSquared < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / lengthSquared, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>
    /// Asks for the path again (partition-safe: the character's own state), at most every <see cref="ProvisionalRepathSeconds"/> unless
    /// <paramref name="now"/>.
    /// </summary>
    static void Reroute(World world, ref CharacterHot n, CharacterCold cold, bool now = false)
    {
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || !now && world.Tick < cold.ProvisionalRepathTick)
            return;

        cold.ProvisionalRepathTick = world.Tick + (long)MathF.Ceiling(ProvisionalRepathSeconds / world.TickSeconds);

        // Blocked or on a committed road route: ask for a road continuation (or full search when off-road); on a non-road provisional part, splice
        // the stretch ahead (MovementSystem.Splice.cs).
        if (now || HasRoadRoute(n, cold))
        {
            cold.SplicePath = null;
            n.Flags |= (ushort)MoveFlags.NeedPath;
        }
        else
        {
            AskSplice(ref n, cold);
        }
    }

    /// <summary>
    /// Whether the way from <paramref name="at"/> along <paramref name="path"/> from <paramref name="cursor"/> on enters one of
    /// <paramref name="zones"/>.
    /// </summary>
    static bool Crosses(Vector3 at, Vector3[] path, int cursor, IReadOnlySet<ZoneCoordinate> zones, int limit = int.MaxValue)
    {
        var a = new Vector2(at.X, at.Z);
        if (zones.Contains(WorldLayout.ZoneOf(a.X, a.Y))) return true;

        int end = Math.Min(path.Length, limit);
        for (int i = cursor; i < end; i++)
        {
            var b = new Vector2(path[i].X, path[i].Z);
            float length = Vector2.Distance(a, b);

            for (float d = ZoneProbeStep; d < length + ZoneProbeStep; d += ZoneProbeStep)
            {
                var p = Vector2.Lerp(a, b, MathF.Min(d, length) / MathF.Max(length, 1e-3f));
                if (zones.Contains(WorldLayout.ZoneOf(p.X, p.Y))) return true;
            }

            a = b;
        }

        return false;
    }

    /// <summary>
    /// A walker blocked on its path (no surface to step on, no request in flight) asks for the path again from where it stands, up to
    /// <see cref="ProvisionalBlockedLimit"/> times on the provisional part of a long route (the terrain-only route met a wall or a building) and
    /// <see cref="BlockedRepathLimit"/> on its navmesh part. Past that a player's move order keeps its path and asks again every
    /// <see cref="BlockedRetrySeconds"/>; false: the walk is given up (<see cref="DropBlocked"/>).
    /// </summary>
    static bool AsksAgainBlocked(World world, ref CharacterHot n, CharacterCold cold)
    {
        bool provisional = n.PathCursor >= cold.PathExact;
        if (!provisional && cold.BlockedRepaths == 0) cold.BlockedAt = new Vector2(n.Position.X, n.Position.Z);

        bool within = provisional ? ++cold.ProvisionalBlocked <= ProvisionalBlockedLimit : ++cold.BlockedRepaths <= BlockedRepathLimit;
        if (!within && !cold.OrderMove) return false;

        if (within || world.Tick >= cold.BlockedRetryTick)
        {
            if (!within && cold.BlockedRetryTick == 0) LogHeld(world, n, cold, provisional);

            cold.BlockedRetryTick = within ? 0 : world.Tick + (long)MathF.Ceiling(BlockedRetrySeconds / world.TickSeconds);
            Reroute(world, ref n, cold, now: true);
        }

        return true;
    }

    /// <summary>
    /// Whether a walker has left the spot its blocks are counted at (<see cref="CharacterCold.BlockedAt"/>) by more than a stride. A waypoint
    /// passed there is no way on: a path asked for at a block starts where the walker stands, so its first point is reached without a step
    /// (<b>Observed</b>, #1054: a follower blocked at the second point of each new path counted 1 again and asked for a path every tick).
    /// </summary>
    static bool LeftBlockedSpot(in CharacterHot p, CharacterCold cold) =>
        Vector2.DistanceSquared(new Vector2(p.Position.X, p.Position.Z), cold.BlockedAt) > ArriveRadius * ArriveRadius;

    /// <summary>
    /// A follower blocked while steering straight at its slot (no path of its own): it takes paths for <see cref="FollowPathSeconds"/>, the next
    /// asked as soon as its <see cref="RepathSeconds"/> allow (<see cref="AskFollowPath"/>). Not a blocked walk: a leftover path it is not walking
    /// is not counted, and it does not wait <see cref="FailedPathWait"/> (<b>Observed</b>, #2052's save: blocked near 84437, 10262, a squad mate
    /// stood 2 s, neither steering nor asking, before it took a path). True when it was such a follower.
    /// </summary>
    static bool SteersBlocked(ref CharacterHot n, CharacterCold cold)
    {
        if (n.Task != (byte)CharacterTask.Follow || (n.Flags & (ushort)MoveFlags.HasPath) != 0) return false;

        cold.FollowPathTime = FollowPathSeconds;
        return true;
    }

    /// <summary>
    /// A blocked walk given up (<see cref="AsksAgainBlocked"/>): the path is dropped and the walker waits before trying again; a follower takes
    /// paths for a while.
    /// </summary>
    static void DropBlocked(World world, int slot, ref CharacterHot n, CharacterCold cold, float x, float z)
    {
        if (n.Task == (byte)CharacterTask.Follow) cold.FollowPathTime = FollowPathSeconds;

        if (FailOwnWalk(ref n, cold)) return;

        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.HasPath);
        cold.OperateWalkSent = false;
        n.TaskTime = FailedPathWait;
        if (n.Task != (byte)CharacterTask.GoTo) return;

        string why = n.PathCursor >= cold.PathExact
            ? $"blocked {cold.ProvisionalBlocked} times on the provisional long-range part (limit {ProvisionalBlockedLimit})"
            : $"blocked {cold.BlockedRepaths} times on the navmesh part (limit {BlockedRepathLimit})";
        LogDropped(world, n, cold, $"{why}, waypoint {n.PathCursor} of {cold.Path.Length}, stuck stepping to {x:0}, {z:0}");
        GiveUpWalk(world, n, cold);
        EndWalk(cold, WalkEnd.Failed);
        PlayerOrders.WalkFailed(cold);
        TaskStart.Step(world.Characters, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// A talk act-out's or a lift's own walk given up (blocked past the limit, stopped at a locked door) fails as a walk does: the path is dropped,
    /// the walker waits before asking again, and its owner reads the failure (<see cref="Dialogue.DialogueOrders"/>,
    /// <see cref="Carrying.CarrySystem.LiftWalkFails"/>; the original's plan step takes any failed mover as a lost walk, <c>FUN_14050d970</c>,
    /// <b>Verified</b>). False for any other task.
    /// </summary>
    internal static bool FailOwnWalk(ref CharacterHot n, CharacterCold cold)
    {
        if (n.Task is not ((byte)CharacterTask.Talk or (byte)CharacterTask.PickUp)) return false;

        FailPath(ref n, cold);
        return true;
    }

    /// <summary>
    /// The path is dropped and noted as failed (<see cref="CharacterCold.PathFailed"/>), the next request <see cref="FailedPathWait"/> away; the
    /// character keeps its task, whose owner reads the failure (a fight's chase: <see cref="Combat.PursuitSystem"/> gives the target up).
    /// </summary>
    internal static void FailPath(ref CharacterHot n, CharacterCold cold)
    {
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.HasPath);
        cold.OperateWalkSent = false;
        n.TaskTime = FailedPathWait;
        cold.PathFailed = true;
        ClearRoad(cold);
    }

    /// <summary>
    /// A player's move order held blocked past the try limit (<see cref="AsksAgainBlocked"/>): logged once per stretch of blocks
    /// (docs/game/pathfinding.md "Dropped orders").
    /// </summary>
    static void LogHeld(World world, in CharacterHot n, CharacterCold cold, bool provisional)
    {
        string part = provisional ? "provisional long-range part" : "navmesh part";
        Console.WriteLine(
            $"order     {cold.Name} blocked on the {part} at tick {world.Tick}, keeps its move and asks again every {BlockedRetrySeconds:0} s; " +
            $"at {n.Position.X:0}, {n.Position.Y:0}, {n.Position.Z:0}, goal {n.Goal.X:0}, {n.Goal.Y:0}");
    }

    /// <summary>
    /// A walk ended, followed to its end or given up: a character the AI plans for thinks again at its next turn, not at its cadence (the original
    /// ends a running walk step by its per-frame test and plans again at once, <c>FUN_14050f0b0</c>, <c>FUN_14050d970</c>).
    /// </summary>
    static void EndWalk(CharacterCold cold, WalkEnd how)
    {
        cold.WalkEnd = how;
        ClearRoad(cold);
        if (cold.Ai is { } mind) mind.Replan = true;
    }

    /// <summary>
    /// A player's move order dropped: why and where, in the log (docs/game/pathfinding.md "Dropped orders"). Other characters' drops are not logged.
    /// </summary>
    static void LogDropped(World world, in CharacterHot n, CharacterCold cold, string why)
    {
        if (!cold.IsPlayer) return;

        Console.WriteLine($"order     {cold.Name} dropped its move at tick {world.Tick}: {why}; " +
            $"at {n.Position.X:0}, {n.Position.Y:0}, {n.Position.Z:0}, goal {n.Goal.X:0}, {n.Goal.Y:0}");
    }

    #endregion

    #region Following

    /// <summary>
    /// How fast a formation follower's heading eases toward its leader's, per second, while the leader moves (the original's 0.5).
    /// </summary>
    public const float HeadingEase = 0.5f;

    /// <summary>
    /// A leader slower than this counts as standing (its follower's speed bands then apply).
    /// </summary>
    public const float StandingSpeed = 0.1f;

    /// <summary>
    /// Seconds a follower blocked on its way straight to its slot takes paths instead (engine choice).
    /// </summary>
    public const float FollowPathSeconds = 3;

    /// <summary>
    /// A follower on paths (far off, or blocked) farther than this from its slot asks for a path to it.
    /// </summary>
    public const float FollowSlack = 14;

    /// <summary>
    /// A follower nearer its aim than this steers straight at it; farther, it takes paths (the original's 50).
    /// </summary>
    public const float DirectDistance = 50;

    /// <summary>
    /// The squared distance within which a follower steers straight at its aim (the original's 50), and beyond which it always takes paths (100).
    /// </summary>
    const float DirectNear2 = DirectDistance * DirectDistance, DirectFar2 = 100 * 100;

    /// <summary>
    /// The door aim of a follower shut out (docs/game/pathfinding.md "Following"): the door's two points DoorDepth either side of the leaf (door
    /// data +0x3bc / +0x3c8), the aim 1.1 of their distance past the outer one, the formation slot shrunk to 0.2.
    /// </summary>
    const float DoorDepth = 15, DoorPast = 1.1f, DoorSlotScale = 0.2f;

    /// <summary>
    /// The follow and wander tasks' decisions of the partition's characters (parallel): a follower's aim, speed and path requests, a wanderer's
    /// next place.
    /// </summary>
    public void Think(World world, Partition part)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;

        foreach (int i in world.Awake(part))
        {
            float dt = world.StepSeconds(i);   // a far character's step covers the ticks since its last (the far cadence, World.StepTicks)
            ref var n = ref next[i];
            var task = (CharacterTask)n.Task;
            var flags = (MoveFlags)n.Flags;
            var cold = table.Cold(i)!;
            if (cold.Medical is { Incapacitated: true }) continue;

            bool busy = (flags & MoveFlags.AnyPath) != 0;

            if (task == CharacterTask.Follow) ThinkFollow(world, i, dt, ref n, cold, flags, busy);
            else if (task == CharacterTask.Wander) ThinkWander(world, i, dt, ref n, cold, busy);
        }
    }

    /// <summary>
    /// The original's desired speed of a follower <paramref name="away"/> from its aim (docs/game/pathfinding.md "Squads travelling together"):
    /// behind a moving leader the distance itself, less while it faces away from the leader's heading (down to a tenth); beside a standing one 0
    /// within 20, then 10-20, 20-30 and 30-999 at 50, 200 and 500 (linear in the distance squared).
    /// </summary>
    public static float FollowSpeedFor(float away, bool leaderMoving, Vector2 leaderDir, Vector2 ownDir)
    {
        float d2 = away * away;
        if (d2 < 1) return 0;
        if (leaderMoving) return away * MathF.Max(0.1f, 0.5f + 0.5f * Vector2.Dot(leaderDir, ownDir));
        if (d2 >= 40000) return 30 + 969 * Math.Clamp((d2 - 40000) / 210000, 0, 1);
        if (d2 >= 2500) return 20 + 10 * Math.Clamp((d2 - 2500) / 37500, 0, 1);
        if (d2 >= 400) return 10 + 10 * Math.Clamp((d2 - 400) / 2100, 0, 1);

        return 0;
    }

    /// <summary>
    /// How near a follower at a mod's formation slot (<see cref="SquadFormationSlots"/>) closes on it beside a standing leader (engine choice).
    /// </summary>
    public const float ModSlotSettle = 2;

    /// <summary>
    /// The speed a follower at a mod's slot walks the last stretch to it (the standing bands' least, 10).
    /// </summary>
    public const float ModSlotSettleSpeed = 10;

    /// <summary>
    /// A follower's speed at a mod's formation slot: the original's (<paramref name="speed"/>, <see cref="FollowSpeedFor"/>), except that beside a
    /// standing leader it does not stop within 20 of its aim but walks on at <see cref="ModSlotSettleSpeed"/> until within
    /// <see cref="ModSlotSettle"/>. The original's stand-off suits its own formations, 22 or more apart; a mod's tighter shape (a box 12 apart)
    /// came to rest a stand-off short of its places, the followers bunched behind the leader instead of round it (engine choice).
    /// </summary>
    public static float ModSlotSpeed(float speed, float away, bool leaderMoving) =>
        !leaderMoving && speed <= 0 && away >= ModSlotSettle ? ModSlotSettleSpeed : speed;

    /// <summary>
    /// A follower's step of <see cref="Think"/>: its aim by the one it follows, its speed and sneaking, and whether it steers straight there or
    /// asks for a path.
    /// </summary>
    void ThinkFollow(World world, int i, float dt, ref CharacterHot n, CharacterCold cold, MoveFlags flags, bool busy)
    {
        var table = world.Characters;
        var prev = table.Previous;

        // A follow order whose target is gone ends: the character stands where it is.
        if (!cold.FollowOrder.IsNone && !table.IsAlive(cold.FollowOrder))
        {
            cold.FollowOrder = CharacterId.None;
            TaskStart.Step(table, i, CharacterTask.Idle);
            return;
        }

        var squad = cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId) : null;
        var leader = Followed(world, squad, cold);

        if (leader.IsNone || !table.IsAlive(leader) || (leader.Slot == i && squad?.Leader == table.IdOf(i)))
        {
            TaskStart.Step(table, i, CharacterTask.Wander);
            return;
        }

        // It stands in for its leader, who is down (carried, often by itself): it follows nobody and waits for its think to give it the leader's
        // goals.
        if (leader.Slot == i) return;

        // It carries its leader: the squad follows it, it does not follow itself. Nor does the original's: a carried character is down (isDown), the
        // follow rows need it standing (state 7), so no Task_Follow runs and no hold point is written.
        if (table.Cold(leader.Slot)?.CarriedBy == table.IdOf(i)) return;

        var lead = prev[leader.Slot];
        var self = table.IdOf(i);
        var leadAt = new Vector2(lead.Position.X, lead.Position.Z);
        var leadDir = Direction(lead.Velocity);
        float leadSpeed = new Vector2(lead.Velocity.X, lead.Velocity.Z).Length();
        var here = new Vector2(n.Position.X, n.Position.Z);
        var formation = FormationOf(world, squad, cold, self, leader);
        (Vector2 slotPos, Vector2? door, float aimHeight) = SlotOf(world, formation, self, leader) is { } slot
            ? FormationAim(world, i, dt, n.Position, cold, slot, leader.Slot, lead.Position, leadAt, leadDir, leadSpeed)
            : (PlainAim(here, leadAt, lead.Yaw, PlainDistance(world.Seed, self, leader)), null, lead.Position.Y);

        // The hold point takes the formation aim, an animal's door aim included, not the wait outside a locked building: that wait is Meitou's (see
        // ShutOutAim).
        CarryHoldPoint(cold, slotPos, aimHeight);
        bool shutOut = door is not null;
        if (door is { } outside) slotPos = outside;

        // A slot with no surface on the leader's floor: the follower aims at the leader itself (see OffLeadersFloor).
        if (!shutOut && OffLeadersFloor(world.Walkability, slotPos, lead.Position)) slotPos = leadAt;

        // A leader on another storey (the Hub Storm House's roof above it): the follower's own floor under its slot would be "there", so it
        // takes a path to the leader itself, on the leader's floor, and the climb counts in its distance (engine choice; the original's
        // Task_Follow on stacked floors is Unknown).
        float climb = MathF.Abs(lead.Position.Y - n.Position.Y);
        bool otherFloor = !shutOut && climb > FloorSlack
            && MathF.Abs(world.Walkability.GroundHeight(leadAt.X, leadAt.Y, n.Position.Y) - lead.Position.Y) > FloorSlack;
        if (otherFloor) slotPos = leadAt;

        float away = Vector2.Distance(here, slotPos) + (otherFloor ? climb : 0);

        // The catch-up factor reads the two movement vectors (+0xd0 / +0xd8 normalised), not the facings (FUN_14033b350, Verified).
        cold.FollowSpeed = FollowSpeedFor(away, leadSpeed > StandingSpeed, leadDir, Direction(prev[i].Velocity));
        if (formation?.HasOwnSlot(self) == true)
            cold.FollowSpeed = ModSlotSpeed(cold.FollowSpeed, away, leadSpeed > StandingSpeed);
        n.Mode = lead.Mode;
        CopySneak(table, lead, leader.Slot, cold);

        n.TaskTime -= dt;
        if (cold.FollowPathTime > 0) cold.FollowPathTime = MathF.Max(cold.FollowPathTime - dt, 0);

        bool direct = FollowDirect(cold, away, n.Position, new Vector2(prev[i].Velocity.X, prev[i].Velocity.Z).Length());

        if (direct && !otherFloor && cold.FollowPathTime <= 0) SteerStraight(ref n, cold, slotPos, busy);
        else AskFollowPath(ref n, cold, flags, busy, slotPos, away, otherFloor ? lead.Position.Y : aimHeight);
    }

    /// <summary>
    /// Whether a follower's slot has no surface within <see cref="FloorSlack"/> of the leader's interior floor, the test the
    /// other-storey rule makes (engine choice). A slot over a lab's shaft beside its ramp had its path end on the level below, 31 down: the follower
    /// walked down until the leader counted as on another storey, climbed back towards it and turned again, and the squad jostled on the ramp for
    /// good; steering straight at the slot, one walked off the ramp's edge (<b>Observed</b>, #2051's save, the Ancient Lab's ramp). Outdoor slopes
    /// keep their slots: a terrain height difference is not another storey (#2125).
    /// </summary>
    static bool OffLeadersFloor(IWalkability walk, Vector2 slot, Vector3 leader) =>
        walk.InteriorNear(leader, FloorSlack) is not null
        && MathF.Abs(walk.GroundHeight(slot.X, slot.Y, leader.Y) - leader.Y) > FloorSlack;

    /// <summary>
    /// A plain follower keeps its drawn distance from the target, on its own side or behind the target when they coincide.
    /// </summary>
    static Vector2 PlainAim(Vector2 here, Vector2 target, float yaw, float distance)
    {
        var offset = here - target;
        var direction = offset.LengthSquared() > 1e-6f ? Vector2.Normalize(offset) : -new Vector2(StrictMathF.Sin(yaw), StrictMathF.Cos(yaw));
        return target + direction * distance;
    }

    /// <summary>
    /// A follower's aim becomes its hold point on every step (<c>Task_Follow</c>'s update <c>FUN_14033b350</c> writes it whether holding or not,
    /// sneaking too, <b>Verified</b>): a bodyguard on Hold takes its post along. A person's aim is the followed character's position plus a flat
    /// offset (the formation slot, <c>FUN_1403335c0</c>, or the drawn distance, <c>FUN_140333500</c>), so at its height; the door aim of that
    /// formation branch is an animal's only (the follower's slot 101 is 1 for every person, <see cref="AnimalDoorAim"/>), at the door point's
    /// height. Turning Hold on resets the point to where the character stands, so it is written only while the Hold toggle is on. The update's early returns write nothing; none reaches a holder here:
    /// Meitou follows only characters, a removed one ends the follow first as the unresolved handle does, and the lost-target end needs a follower
    /// outside the player's faction (<c>FUN_14033a700</c>), while Hold is the player's.
    /// </summary>
    static void CarryHoldPoint(CharacterCold cold, Vector2 aim, float y)
    {
        if ((cold.Orders & CharacterOrders.Hold) != 0) cold.HoldPoint = new Vector3(aim.X, y, aim.Y);
    }

    /// <summary>
    /// A squad mate's aim: its slot turned onto its eased heading, one second of the leader's travel ahead of the leader; for an animal kept out of
    /// the building the leader is in, the door aim instead (<see cref="AnimalDoorAim"/>, the original's own aim, so the hold point takes it too);
    /// and, when the leader is shut in from it, where it waits outside the door instead (<see cref="ShutOutAim"/>), else null; with the aim's
    /// height (the leader's, or the door point's).
    /// </summary>
    static (Vector2 Aim, Vector2? ShutOut, float Height) FormationAim(World world, int i, float dt, Vector3 at, CharacterCold cold, Vector2 slot, int leader,
        Vector3 leaderAt, Vector2 leadAt, Vector2 leadDir, float leadSpeed)
    {
        var heading = cold.FollowHeading;

        if (leadSpeed > 0)
        {
            heading += (leadDir - heading) * MathF.Min(1, HeadingEase * dt);
            heading = heading.LengthSquared() > 1e-8f ? Vector2.Normalize(heading) : leadDir;
            cold.FollowHeading = heading;
        }

        var turned = Formation.ToWorld(slot, heading == Vector2.Zero ? -Vector2.UnitX : heading);
        if (AnimalDoorAim(world, leader, cold) is { } door)
        {
            var aim = new Vector2(door.X, door.Z) + turned * DoorSlotScale;
            return (aim, aim, door.Y);
        }

        var slotPos = leadAt + heading * leadSpeed + turned;
        if (ShutOutAim(world, leader, i, leaderAt, at) is { } outside) return (slotPos, outside + turned * DoorSlotScale, leaderAt.Y);

        return (slotPos, null, leaderAt.Y);
    }

    /// <summary>
    /// The door aim of the formation (<c>FUN_1403335c0</c>, <b>Verified</b>): when the building the leader is in keeps the follower out
    /// (<see cref="Locks.AnimalEntry.KeptOut(CharacterCold, Locks.Fixture)"/>: an animal whose slot 101 fails, in a building without
    /// <c>allow animals</c>), the point past its first door (<see cref="Locks.DoorPoints.PastFirstDoor"/>); null when the branch does not run (no
    /// such building, no door).
    /// </summary>
    static Vector3? AnimalDoorAim(World world, int leader, CharacterCold cold)
    {
        if (!SquadRegistry.IsAnimal(cold) || world.Sight.BuildingOf(leader) is not { } inside) return null;
        if (Locks.LockSystem.FirstDoor(world, inside) is not { } first || !Locks.AnimalEntry.KeptOut(cold, first)) return null;

        return Locks.DoorPoints.PastFirstDoor(world, first);
    }

    /// <summary>
    /// Task_Follow sets the follower's sneaking each update (FUN_14033b350, Verified): on while the leader sneaks out of a fight and the follower
    /// regards it as friendly (vfunc 0x3f0; here: the same faction or an allied one, as Carry.Friendly reads it), off otherwise. Dropping it leaves
    /// the posture alone (its setter <c>FUN_1405ca9a0</c> resets the mover, not the posture, Verified), so one staying low follows on low. A leader
    /// that follows someone itself may change its own flag in this same parallel pass, so its followers are left as they are (engine choice, keeps
    /// the step deterministic).
    /// </summary>
    void CopySneak(CharacterTable table, in CharacterHot lead, int leader, CharacterCold cold)
    {
        if (lead.Task == (byte)CharacterTask.Follow || table.Cold(leader) is not { } leaderCold) return;

        bool sneak = (leaderCold.Orders & CharacterOrders.Sneak) != 0 && !leaderCold.InCombat
            && (leaderCold.Faction == cold.Faction || Fights?.Relations is { } rel && rel.Knows(cold.Faction) && rel.Knows(leaderCold.Faction)
                && rel.IsAlly(cold.Faction, leaderCold.Faction));

        if (sneak)
        {
            Orders.SneakOn(cold);   // its own slot: the replan request writes only its own mind
        }
        else
        {
            cold.Orders &= ~CharacterOrders.Sneak;
        }
    }

    /// <summary>
    /// Near its aim: Move steers it straight there (a path it had is dropped).
    /// </summary>
    static void SteerStraight(ref CharacterHot n, CharacterCold cold, Vector2 slotPos, bool busy)
    {
        n.Goal = slotPos;

        if (busy)
        {
            n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
            n.PathCursor = 0;
            cold.PathRequest = 0;
        }
    }

    /// <summary>
    /// A follower on paths farther than <see cref="FollowSlack"/> from its aim asks for a path to it, at most every <see cref="RepathSeconds"/> and
    /// when its goal moved, on the aim's floor (<paramref name="floorY"/>: the leader's height, or the door point's), as the original's aim is the
    /// leader's position plus a flat offset. A goal with no surface within reach of that floor ends on the surface nearest it (<see cref="GoalHeight"/>),
    /// not on the follower's level: resolved from the follower's height, a slot in the sunken building its leader stands in was taken on the ground or
    /// roof above it, the follower climbed towards it until the leader counted as on another storey, walked back down towards the leader and turned
    /// round again (engine choice; <b>Observed</b>, #1951 and #1981: Traders Guild guards outside Slave Master Haga's house).
    /// </summary>
    static void AskFollowPath(ref CharacterHot n, CharacterCold cold, MoveFlags flags, bool busy, Vector2 slotPos, float away, float floorY)
    {
        if (away > FollowSlack && (flags & (MoveFlags.NeedPath | MoveFlags.Pending)) == 0 && n.TaskTime <= 0
            && (!busy || Vector2.DistanceSquared(slotPos, n.Goal) > 20 * 20))
        {
            n.Goal = slotPos;
            (cold.GoalHeight, cold.GoalHeightAt) = (floorY, slotPos);

            n.Flags |= (ushort)MoveFlags.NeedPath;
            n.TaskTime = RepathSeconds;
        }
    }

    /// <summary>
    /// A wanderer's step of <see cref="Think"/>: once its wait is over, a new place in its squad's home (or its post's) circle.
    /// </summary>
    static void ThinkWander(World world, int i, float dt, ref CharacterHot n, CharacterCold cold, bool busy)
    {
        n.Mode = SpeedMode.Walk;
        if (busy) return;

        n.TaskTime -= dt;
        if (n.TaskTime > 0) return;

        var squad = cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId) : null;
        var centre = squad is not null ? squad.HomeCentre : new Vector2(n.Position.X, n.Position.Z);
        float radius = squad is not null ? squad.HomeRadius : 100;
        if (cold.Ai is { WanderRadius: > 0 } mind)
            (centre, radius) = (mind.WanderCentre, mind.WanderRadius);   // milling about its post (Ai.AiBehaviour.Mill)

        ulong roll = Rng.Hash(world.Seed, Rng.Key(world.Characters.IdOf(i)), RngPurpose.Wander, (ulong)world.Tick);
        n.Goal = Rng.PointInDisc(roll, centre, radius);
        n.Flags |= (ushort)MoveFlags.NeedPath;
    }

    /// <summary>
    /// Whom a follower keeps its slot by: the target of its <see cref="FollowOrder"/>, a contract's mission target (Ai.AiMind.FollowTarget), its
    /// owner (a slave's: Task_FollowLeader, the owner first, <c>FUN_14033b160</c>; Meitou's owner is the leader of the master squad,
    /// <see cref="Kidnap.ObedientSlave.OwnerOf"/>), else its squad's leader.
    /// </summary>
    static CharacterId Followed(World world, Squad? squad, CharacterCold cold) =>
        !cold.FollowOrder.IsNone ? cold.FollowOrder : cold.Ai is { FollowTarget.IsNone: false } follows ? follows.FollowTarget
        : Kidnap.ObedientSlave.OwnerOf(world, cold) is { } owner ? owner
        : squad is not null ? Population.PopulationSystem.ActingLeaderOf(world, squad)
        : CharacterId.None;

    /// <summary>
    /// The squad whose formation a follower takes its slot in (<c>Task_Follow</c>'s formation test <c>FUN_14033b160</c> and its spot
    /// <c>FUN_14033b220</c>, <b>Verified</b>): its owner's platoon when it follows its owner (a slave's master squad,
    /// <see cref="Kidnap.ObedientSlave.OwnerOf"/>), else its own when the followed one is in it; null for none.
    /// </summary>
    static Squad? FormationOf(World world, Squad? squad, CharacterCold cold, CharacterId self, CharacterId followed)
    {
        if (Kidnap.ObedientSlave.OwnerOf(world, cold) == followed && world.Squads.Find(cold.SlaveMaster) is { } master) return master;
        if (squad is null) return null;

        // A member of a squad keeping its own shape behind a character of another squad (Formation drag, an engine extension).
        if (squad.OutsideHead == followed && squad.OutsideSlots?.Contains(self) == true) return squad;

        return squad.Members.Contains(followed) ? squad : null;
    }

    /// <summary>
    /// A follower's slot in <paramref name="formation"/>, null for none; a slot behind a character of another squad (<see cref="Squad.OutsideHead"/>)
    /// goes back by that character's own squad's depth (<see cref="TrailDepth"/>).
    /// </summary>
    static Vector2? SlotOf(World world, Squad? formation, CharacterId self, CharacterId followed)
    {
        if (formation is null || !formation.FormationSlots.TryGetValue(self, out var slot)) return null;
        if (formation.OutsideHead != followed || formation.OutsideSlots?.Contains(self) != true) return slot;

        return slot + new Vector2(TrailDepth(world, followed), 0);
    }

    /// <summary>
    /// A velocity's horizontal unit direction (zero stays zero, as Ogre's normalise leaves it).
    /// </summary>
    static Vector2 Direction(Vector3 velocity)
    {
        var flat = new Vector2(velocity.X, velocity.Z);
        return flat.LengthSquared() > 0 ? Vector2.Normalize(flat) : Vector2.Zero;
    }

    /// <summary>
    /// Whether a follower steers straight at its aim (<c>Task_Follow</c> flag <c>+0xac</c>, FUN_14033b350, <b>Verified</b>): set within 50; between
    /// 50 and 100 it stays set only while the distance it moved since the last update exceeds its speed squared (else it drops and paths); cleared
    /// beyond 100. The distance moved is kept for the next update.
    /// </summary>
    static bool FollowDirect(CharacterCold cold, float away, Vector3 position, float speed)
    {
        float d2 = away * away;
        if (d2 < DirectNear2) cold.FollowDirect = true;
        else if (cold.FollowDirect && (d2 >= DirectFar2 || Vector3.Distance(position, cold.FollowLast) <= speed * speed))
            cold.FollowDirect = false;

        cold.FollowLast = position;
        return cold.FollowDirect;
    }

    /// <summary>
    /// How far a follower that is not its target's squad mate keeps from it: 20..40, drawn per follower and target (the original draws it when the
    /// follow task is made).
    /// </summary>
    static float PlainDistance(ulong seed, CharacterId self, CharacterId target) =>
        20 + 20 * Rng.Float(Rng.Hash(seed, Rng.Key(self), RngPurpose.Formation, Rng.Key(target)));

    /// <summary>
    /// Where a squad mate waits while its leader is inside a building that is shut to it (engine choice, <see cref="Locks.LockSystem.IsShutTo"/>; the
    /// original's door aim in <c>1403335c0</c> is an animal's that may not enter, <see cref="AnimalDoorAim"/>): outside the door nearest to it,
    /// A + (A − B) × 1.1 with A the door's outer point and B its inner. Null when the leader is not shut in from it.
    /// </summary>
    static Vector2? ShutOutAim(World world, int leader, int self, Vector3 leaderAt, Vector3 at)
    {
        if (world.Sight.BuildingOf(leader) is not { } inside || world.Sight.BuildingOf(self) == inside) return null;
        if (!Locks.LockSystem.IsShutTo(world, world.Characters.Cold(self)!, inside)) return null;

        Locks.Fixture? nearest = null;
        float best = float.MaxValue;

        foreach (var door in world.Fixtures.DoorsByBuilding[inside])
        {
            if (door.Spot is not { } spot) continue;

            float d = Vector3.DistanceSquared(spot.Centre, at);
            if (d < best) (best, nearest) = (d, door);
        }

        if (nearest?.Spot is not { } s) return null;

        var outward = new Vector2(s.Normal.X, s.Normal.Z);
        if (Vector2.Dot(outward, new Vector2(leaderAt.X - s.Centre.X, leaderAt.Z - s.Centre.Z)) > 0)
            outward = -outward;   // away from the leader inside

        var centre = new Vector2(s.Centre.X, s.Centre.Z);
        Vector2 a = centre + outward * DoorDepth, b = centre - outward * DoorDepth;
        return a + (a - b) * DoorPast;
    }

    #endregion

    #region Stepping

    /// <summary>
    /// The fights the steering reads (null: no fight steering, as in worlds without combat; the world's combat system unless set).
    /// </summary>
    public CombatSystem? Fights { get; set; }
    /// <summary>
    /// The spaces the mods' carriers make (<see cref="World.CarrierSpaces"/>; set at <see cref="Schedule"/>).
    /// </summary>
    Carriers.CarrierSpaces? _carriers;

    /// <summary>
    /// Speed gained per second in combat steering (docs/game/pathfinding.md).
    /// </summary>
    public const float Acceleration = 15;

    /// <summary>
    /// Maximum horizontal sub-hop length for <see cref="TryStandAlong"/> on multi-tick cadence steps: at the 40-degree max walkable slope, 12 units
    /// rises at most 10.1 units, staying within <see cref="Navigation.NavmeshWalkability.StandRise"/> and <c>StandDrop</c>.
    /// </summary>
    const float MaxStandStep = 12f;

    /// <summary>
    /// R of the separation steering between two humans (radius 4 each); a pair's R is its two radii, footprint x size (<see cref="AddSeparation"/>).
    /// </summary>
    public const float SeparationRadius = 8;

    /// <summary>
    /// Speed in units/s of a repulsion of magnitude 100 (engine choice).
    /// </summary>
    public const float SeparationStrength = 0.15f;

    /// <summary>
    /// How many neighbours the separation counts at most (Observed).
    /// </summary>
    public const int MaxSeparationContributions = 26;

    /// <summary>
    /// The most a push-out moves a character in one tick, in world units: the original's 1 nav-agent unit (agent space is a tenth of the world's,
    /// <c>FUN_1401476f0</c>).
    /// </summary>
    public const float PushOutCap = 10;

    /// <summary>
    /// The least overlap share a push-out acts on, in world units (the original's 0.001 agent units, <c>FUN_1401476f0</c>).
    /// </summary>
    const float PushOutLeast = 0.01f;

    /// <summary>
    /// The factor on the push-out of a prone character (crawling or staying low: the original's <c>getProneState</c> not 0, <c>FUN_1401476f0</c>).
    /// </summary>
    const float PronePushOut = 0.02f;

    /// <summary>
    /// The cosine between a walker's velocity and the way out of the body it overlaps under which the velocity is turned aside (the original's
    /// velocity setter <c>FUN_140147ca0</c>).
    /// </summary>
    const float HeadOnCosine = -0.8f;

    /// <summary>
    /// The share of its own perpendicular added to a velocity turned aside, away from the body (<see cref="HeadOnCosine"/>; <c>FUN_140147ca0</c>).
    /// </summary>
    const float HeadOnTurn = 0.5f;

    /// <summary>
    /// The least push-out, in world units, the velocity setter adds along the way out to the velocity (the original's 0.01 agent units,
    /// <c>FUN_140147ca0</c>).
    /// </summary>
    const float VelocityPushLeast = 0.1f;

    /// <summary>
    /// The turns in degrees a refused footwork step is tried at, smallest first (<see cref="SlideStep"/>; engine choice).
    /// </summary>
    static readonly float[] SlideTurns = [30, 60];

    /// <summary>
    /// The least share of its drive a walker blocked by one body head-on keeps along that body's edge (<see cref="Blocked"/>; engine choice).
    /// </summary>
    const float HeadOnSlide = 0.1f;

    /// <summary>
    /// The share of the footprint radius a body is solid over (engine choice: 2.4 units for a human, about half the shoulders' width).
    /// </summary>
    public const float BodyShare = 0.6f;

    /// <summary>
    /// The reach of a walker's waypoint tests: half of it passes a corner it can cut (more when fast, <see cref="CornerPass"/>), all of it one its
    /// velocity has carried past; a closing walk and an occupied goal are tested within it.
    /// </summary>
    public const float ArriveRadius = 10;

    /// <summary>
    /// The farthest a fast walker passes a corner it can cut from (<see cref="CornerPass"/>; engine choice: a slow-accelerating race's stopping
    /// distance would otherwise cut corners from far off).
    /// </summary>
    const float CornerPassMost = 3 * ArriveRadius;

    /// <summary>
    /// How near (units) a walker comes to a corner it may not cut (<see cref="CanCut"/>) before it turns for the next waypoint (engine choice: about
    /// a step).
    /// </summary>
    public const float CornerReach = 2;

    /// <summary>
    /// How near (units) a walker comes to a corner it may not cut whose next leg climbs or drops more than <see cref="CorridorSlack"/> before it
    /// turns for the next waypoint (<see cref="CornerReachOf"/>; engine choice).
    /// </summary>
    public const float StairCornerReach = 0.5f;

    /// <summary>
    /// How near (units) a walker comes to a corner before it turns for the next waypoint while a wall stands in the way to that one
    /// (<see cref="WallAhead"/>; engine choice).
    /// </summary>
    const float WallCornerReach = 0.1f;

    /// <summary>
    /// How far a walker's height may be from its path's before the step looks for a layer at the path's height (<see cref="CorridorHeight"/>).
    /// </summary>
    const float CorridorSlack = 4;

    /// <summary>
    /// The radius (units) of the circle a step is swept with against the mesh's walls (<see cref="CrossesWall"/>): next to none, so only a step that
    /// crosses a wall's edge counts, not one that passes near it (engine choice: Meitou's paths run nearer the walls than a walker's radius, and
    /// sweeping that circle stopped a third of the walks it was tried on).
    /// </summary>
    const float CutClearance = 0.05f;

    /// <summary>
    /// How often (units) a cut is tested for one whose step was already refused (<see cref="CanCut"/>): a walker setting off from a stand steps
    /// about this far in a tick (engine choice).
    /// </summary>
    const float HeldProbeStep = 0.25f;

    /// <summary>
    /// How far (units) along its path's leg each way from beside the walker the leg is tested for the wall its step crosses (<see cref="NextPoint"/>).
    /// </summary>
    const float LegReach = 4;

    /// <summary>
    /// How near the terrain a walker off the mesh must stand to count as on the bare ground, and how far to each side its slope is measured
    /// (<see cref="OnSteepTerrain"/>, engine choice).
    /// </summary>
    const float OnTerrainSlack = 2, SlopeProbe = 4;

    /// <summary>
    /// The rise per unit of the navmesh's terrain slope limit, for <see cref="OnSteepTerrain"/>.
    /// </summary>
    static readonly float SteepRise = Navigation.ZoneGeometryGatherer.TerrainSlopeRise;

    /// <summary>
    /// How near the last point of a path counts as arrived (<b>Verified</b>, the nav agent's <c>FUN_140144440</c>: 0.01 squared Havok units, 1 unit);
    /// the agent brakes into it (<see cref="PathAcceleration(CharacterCold)"/>), so a walker stops on its goal rather than a stride short of it.
    /// </summary>
    public const float FinalArrive = 1;

    /// <summary>
    /// How near in height a walker at the last point of its path must be to arrive when not on the point's own layer (<b>Verified</b>, the nav
    /// agent's <c>FUN_140144440</c>: 1 Havok unit, 10 units; <see cref="OnEndFloor"/>).
    /// </summary>
    public const float FinalRise = 10;

    /// <summary>
    /// How far short of a corner the nav agent's braking starts beyond its stopping distance, and the length its turn term stands for (both 0.1 and 1
    /// Havok unit).
    /// </summary>
    const float CornerMargin = 1, CornerLength = 10;

    /// <summary>
    /// The speed a turn onto a stair is taken at (units/s; engine choice: a turning radius at <see cref="PathAcceleration(CharacterCold)"/> of a few units, inside
    /// a stair's width).
    /// </summary>
    const float StairTurnSpeed = 30;

    /// <summary>
    /// How far ahead (units along the path) a walker looks for a turn onto a stair (<see cref="StairEntrySpeed"/>; engine choice).
    /// </summary>
    const float StairLookAhead = 40;

    /// <summary>
    /// The <see cref="CharacterCold.ArriveWithin"/> of a walk to a spot (engine choice: a barman stands at his node behind the counter, not a stride
    /// off it).
    /// </summary>
    public const float SpotArrive = 2;

    /// <summary>
    /// A wanderer waits this many seconds (uniform) after reaching a place.
    /// </summary>
    public const float WaitMin = 3, WaitMax = 10;

    /// <summary>
    /// Radians per second the heading of a path follower turns at most (engine choice: a Kenshi recording turns a standing character about 100
    /// degrees in 0.15 s before it runs; docs/game/pathfinding.md "Turning").
    /// </summary>
    public const float TurnRate = 4 * MathF.PI;

    /// <summary>
    /// The original's update time of a character out of view (<b>Verified</b>, docs/game/game-loop.md "Update time off screen"): the time the mover
    /// integrates since the character's last update (<c>+0xc0</c>, handed to the mover as <c>+0xc4</c>) gets the frame time once in the character
    /// loop (<c>FUN_140786e30</c>) and again in the visibility pass (<c>FUN_1405c9f60</c>) while the character is not in view (<c>+0x1a9</c>), so it
    /// moves twice as far. In view, or in a world with no camera (<see cref="World.View"/> null, as headless and tests), the time is the tick's.
    /// </summary>
    public const float OffViewTime = 2;

    /// <summary>
    /// The speed caps of the characters in <see cref="SpeedMode.Group"/>, gathered in <see cref="Schedule"/>.
    /// </summary>
    readonly GroupSpeeds _groupSpeeds = new();

    /// <summary>
    /// The routes shared by the members of a move order.
    /// </summary>
    readonly GroupRoutes _groupRoutes = new(paths);

    /// <summary>
    /// The pace of those who share one.
    /// </summary>
    readonly GroupPace _groupPace = new();

    /// <summary>
    /// The groups under way (tests and the debug overlay).
    /// </summary>
    internal GroupRoutes GroupRoutes => _groupRoutes;

    /// <summary>
    /// One character's step through <see cref="Move"/>, handed from stage to stage.
    /// </summary>
    struct StepState
    {
        /// <summary>
        /// The most its speed changes, in units per second squared.
        /// </summary>
        public float Acceleration;

        /// <summary>
        /// The step's time (seconds).
        /// </summary>
        public float Dt;

        /// <summary>
        /// The speed it moves at.
        /// </summary>
        public float Speed;

        /// <summary>
        /// The way it moves (a unit vector, or zero).
        /// </summary>
        public Vector2 Dir;

        /// <summary>
        /// Maximum travel of a direct follow step, the square root of the distance to its aim (zero for other steps).
        /// </summary>
        public float FollowStepLimit;

        /// <summary>
        /// Its heading was set this step.
        /// </summary>
        public bool Facing;

        /// <summary>
        /// It moves at the nav agent's velocity, along a path or toward a follow aim.
        /// </summary>
        public bool AgentWalk;

        /// <summary>
        /// The path direction of a nav agent walk.
        /// </summary>
        public Vector2 Wanted;

        /// <summary>
        /// The speed it wants.
        /// </summary>
        public float Desired;

        /// <summary>
        /// It reached the end of its path.
        /// </summary>
        public bool Finished;

        /// <summary>
        /// It closes on its spot (<see cref="CharacterCold.ArriveWithin"/>).
        /// </summary>
        public bool Closing;

        /// <summary>
        /// Its water state.
        /// </summary>
        public int Water;

        /// <summary>
        /// A fighter in its footwork, moved by the fight steering.
        /// </summary>
        public bool Steering;
    }

    /// <summary>
    /// The largest footprint (<see cref="Footprint"/>) and the fastest ground speed of anyone alive last tick (<see cref="MeasureBodies"/>).
    /// </summary>
    float _largestFootprint, _fastest;

    /// <summary>
    /// The separation query's state (<see cref="AddSeparation"/>).
    /// </summary>
    struct SeparationState
    {
        /// <summary>
        /// The characters.
        /// </summary>
        public CharacterTable Table;

        /// <summary>
        /// The stepping character's slot.
        /// </summary>
        public int Self;

        /// <summary>
        /// The stepping character's footprint radius.
        /// </summary>
        public float Own;

        /// <summary>
        /// The seconds of the step, which the step of a neighbour that steps first is taken to last (<see cref="SteppedAway"/>).
        /// </summary>
        public float Dt;

        /// <summary>
        /// Neighbours counted.
        /// </summary>
        public int Count;

        /// <summary>
        /// The sum of their repulsions.
        /// </summary>
        public Vector2 Sum;

        /// <summary>
        /// The deepest push-out among the bodies in its avoidance list (<see cref="NotePushOut"/>), in world units; 0 when none.
        /// </summary>
        public float PushDepth;

        /// <summary>
        /// The way out of the body of <see cref="PushDepth"/>, a unit vector.
        /// </summary>
        public Vector2 PushWay;

        /// <summary>
        /// The neighbours counted, for the body contact.
        /// </summary>
        public Neighbours Near;
    }

    /// <summary>
    /// The slots of up to <see cref="MaxSeparationContributions"/> neighbours.
    /// </summary>
    [InlineArray(MaxSeparationContributions)]
    struct Neighbours
    {
        /// <summary>
        /// The first slot.
        /// </summary>
        int _first;
    }

    /// <summary>
    /// The covered-goal query's state (<see cref="GoalOccupied"/>).
    /// </summary>
    struct OccupiedState
    {
        /// <summary>
        /// The characters.
        /// </summary>
        public CharacterTable Table;

        /// <summary>
        /// The walker's slot.
        /// </summary>
        public int Self;

        /// <summary>
        /// The goal, X and Z.
        /// </summary>
        public Vector2 Goal;

        /// <summary>
        /// The goal's height.
        /// </summary>
        public float GoalY;

        /// <summary>
        /// A body covers the goal.
        /// </summary>
        public bool Found;
    }

    /// <summary>
    /// Steps the partition's characters (parallel: each writes only its own state): along a path, at a follow aim or by the fight steering, pushed
    /// by its neighbours and held to what it can stand on.
    /// </summary>
    public void Move(World world, Partition part)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;

        foreach (int i in world.Awake(part))
        {
            // A far character's step covers the ticks since its last (the far cadence, World.StepTicks); one off screen moves on twice the time.
            var cold = table.Cold(i)!;
            float dt = world.StepSeconds(i) * OffViewTimeFactor(world, i, cold, prev[i].Position);
            MoveCharacter(world, i, dt, in prev[i], ref next[i], cold);
        }
    }

    /// <summary>
    /// The nav agent's acceleration in units per second squared (<b>Verified</b>, <c>FUN_140147ca0</c>): the RACE <c>pathfind acceleration</c> (Havok
    /// units) x 10. A walker's speed moves toward the wanted one by at most this x dt, and near its last point it is held to sqrt(2 x this x the
    /// distance left), so it stops there.
    /// </summary>
    public static float PathAcceleration(CharacterCold cold) => (cold.Race?.PathfindAcceleration ?? HumanAcceleration) * 10;

    /// <summary>
    /// The human races' <c>pathfind acceleration</c>, also of a race without one.
    /// </summary>
    const float HumanAcceleration = 24;

    /// <summary>
    /// As <see cref="PathAcceleration(CharacterCold)"/>, a human's for all of a player's characters when <paramref name="world"/>'s rules say so
    /// (<see cref="GroupTravelRules.SameAcceleration"/>; not on a server, whose players' machines foresee the race's own).
    /// </summary>
    static float PathAcceleration(World world, CharacterCold cold) =>
        cold.IsPlayer && world.GroupTravel.SameAcceleration && world.Settings.Server is null ? HumanAcceleration * 10 : PathAcceleration(cold);

    /// <summary>
    /// The fastest a walker <paramref name="dist"/> from its last point may go this tick and still stop on it at <paramref name="acceleration"/>:
    /// sqrt(2 a d) for the distance left after the tick's step (v = -a dt + sqrt((a dt)^2 + 2 a d)), never more than the distance in one tick.
    /// The original's agent, stepped every frame, follows sqrt(2 a d) to a stop (<b>Observed</b>, docs/game/pathfinding.md); taken at the tick's
    /// start, the 30 Hz step lagged it and the walker reached its goal at a jog and stopped dead (#742).
    /// </summary>
    static float StopSpeed(float dist, float acceleration, float dt)
    {
        float step = acceleration * dt;
        return -step + MathF.Sqrt(step * step + 2 * acceleration * dist);
    }

    /// <summary>
    /// The water state of a character (<see cref="Speed.WaterState"/>, a race's own characters only, not a carried body): the original reads the
    /// height it stands at, which in water is the seabed, while here a character on the water keeps the navmesh's flat water surface for its height,
    /// so the depth is taken from what it stands on below (<see cref="IWalkability.WaterBed"/>: a floor just under it, else the terrain) while it is
    /// at the surface (<see cref="Speed.WaterSlack"/> over the water level; a deck or floor higher up counts as dry). The race's size scale is taken
    /// as 1 (what humans have, <b>Observed</b>).
    /// </summary>
    internal static int WaterStateAt(IWalkability walk, Vector3 at, CharacterCold cold)
    {
        if (cold.Race is not { } race || !cold.CarriedBy.IsNone) return 0;

        float standY = at.Y <= WorldWater.Height + Speed.WaterSlack ? MathF.Min(at.Y, walk.WaterBed(at.X, at.Z, at.Y)) : at.Y;
        return Speed.WaterState(standY, 1, race.Swims);
    }

    /// <summary>
    /// The heading turned from <paramref name="yaw"/> towards <paramref name="wanted"/> by at most <see cref="TurnRate"/> x <paramref name="dt"/>,
    /// and the speed scaled by the cosine of the turn still to make (zero beyond 90 degrees: the character turns where it stands).
    /// </summary>
    public static (Vector2 Dir, float Speed) Turn(float yaw, Vector2 wanted, float speed, float dt, float rate = TurnRate)
    {
        float target = StrictMathF.Atan2(wanted.X, wanted.Y);
        float delta = MathF.IEEERemainder(target - yaw, MathF.Tau);
        float max = rate * dt;
        float heading = MathF.Abs(delta) <= max ? target : yaw + MathF.CopySign(max, delta);
        float left = MathF.IEEERemainder(target - heading, MathF.Tau);
        var (sin, cos) = StrictMathF.SinCos(heading);
        return (new Vector2(sin, cos), speed * MathF.Max(0, StrictMathF.Cos(left)));
    }

    /// <summary>
    /// One character's step of <see cref="Move"/>: <paramref name="p"/> its last tick's state, <paramref name="n"/> the one it writes.
    /// </summary>
    void MoveCharacter(World world, int i, float dt, in CharacterHot p, ref CharacterHot n, CharacterCold cold)
    {
        if (HeldStill(world, p, ref n, cold) || OnDeck(p, ref n, cold, dt)) return;

        TrackOrderPoints(ref n, cold);
        var s = new StepState
        {
            Dt = dt,
            Acceleration = PathAcceleration(world, cold),
            Speed = MathF.Sqrt(p.Velocity.X * p.Velocity.X + p.Velocity.Z * p.Velocity.Z),
        };
        s.Water = WaterStateAt(world.Walkability, p.Position, cold);
        cold.WaterState = (byte)s.Water;

        // A fighter in its footwork: the fight steering's velocity, facing its target (docs/game/combat.md "Fight steering").
        s.Steering = Fights is not null && cold.Steer is { Active: true } && n.Task == (byte)CharacterTask.Attack;

        if (s.Steering)
        {
            SteerFight(world, i, ref n, cold, ref s);
        }
        else if (((MoveFlags)n.Flags & MoveFlags.HasPath) != 0 && n.PathCursor < cold.Path.Length)
        {
            WalkPath(world, i, p, ref n, cold, ref s);
        }
        else if (((MoveFlags)n.Flags & MoveFlags.HasPath) != 0)
        {
            s.Finished = true;
        }
        else if (n.Task == (byte)CharacterTask.Follow && ((MoveFlags)n.Flags & MoveFlags.AnyPath) == 0 && cold.FollowPathTime <= 0
            && cold.FollowSpeed > 0 && cold.FollowDirect)
        {
            // Only a follower near its aim steers straight (Task_Follow's +0xac); one farther off waits for its path, else it steered at the
            // goal of its last path or its saved spot, and two whose spots lay together jammed there shoulder to shoulder (#1980).
            SteerToAim(p, n, cold, ref s);
        }

        // A steering fighter's velocity is the steering's.
        if (!s.Steering)
        {
            if (s.Finished) FinishPath(world, i, ref n, cold, ref s);
            else Drive(world.Characters.Previous, p, ref n, cold, ref s);
        }

        Dodge(p, ref n, cold, ref s);
        StepBody(world, i, p, ref n, cold, ref s);
        if (n.Task == (byte)CharacterTask.GoTo && !cold.IsPlayer && !cold.OrderMove && !cold.InCombat)
            CheckWalkProgress(world, i, p.Position, ref n, cold, ref s);

        if (s.Steering && cold.Steer is { LeadSeconds: > 0 }) FacePursuitStep(in p, ref n);

        n.Velocity = new Vector3(s.Dir.X * s.Speed, 0, s.Dir.Y * s.Speed);
        n.Animation = (ushort)(s.Speed < 1 ? 0 : s.Speed <= n.WalkSpeed + 1 ? 1 : 2);
        n.AnimationTime = n.Animation == p.Animation ? p.AnimationTime + dt : 0;
    }

    /// <summary>
    /// Body contact can cancel a step and sliding can leave a walker in the same spot without a refused step. Count that as a block after
    /// five seconds of trying, using the same retries as a wall. Count simulation time even when off-screen movement is sped up.
    /// </summary>
    static void CheckWalkProgress(World world, int slot, Vector3 from, ref CharacterHot n, CharacterCold cold, ref StepState step)
    {
        // A provisional path can refresh every two seconds. Pause the count while waiting so refreshes cannot keep a stuck walk alive.
        if (((MoveFlags)n.Flags & MoveFlags.AnyPath) != MoveFlags.HasPath || n.PathCursor >= cold.Path.Length) return;
        if (step.Desired * BlockedRetrySeconds <= FinalArrive) return;

        if (cold.StalledTicks == 0) cold.WalkAnchor = from;

        if (Vector3.DistanceSquared(cold.WalkAnchor, n.Position) >= FinalArrive * FinalArrive)
        {
            cold.StalledTicks = 0;
            return;
        }

        cold.StalledTicks += world.StepTicks(slot);
        if (cold.StalledTicks * world.TickSeconds < BlockedRetrySeconds) return;

        cold.StalledTicks = 0;
        var target = cold.Path[n.PathCursor];
        Hold(world, slot, ref n, cold, ref step, target.X, target.Z);
    }

    /// <summary>
    /// A chaser leading a runner faces the step it took after body contact and navmesh sliding. If held in place, it keeps its prior heading.
    /// </summary>
    static void FacePursuitStep(in CharacterHot previous, ref CharacterHot next)
    {
        var step = new Vector2(next.Position.X - previous.Position.X, next.Position.Z - previous.Position.Z);
        next.Yaw = step.LengthSquared() > 1e-6f ? StrictMathF.Atan2(step.X, step.Y) : previous.Yaw;
    }

    /// <summary>
    /// A character in a moving carrier's way steps out of it sideways at its top speed, facing that way, whatever it was doing
    /// (<see cref="Carriers.CarrierSpaces.Away"/>; engine choice). Its path is kept.
    /// </summary>
    void Dodge(in CharacterHot p, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        if (_carriers?.Away(p.Position, CombatSteering.Radius(cold)) is not { } away) return;

        (s.Dir, s.Speed, s.Closing) = (away, MathF.Max(s.Speed, p.MaxSpeed), false);
        n.Yaw = StrictMathF.Atan2(away.X, away.Y);
    }

    /// <summary>
    /// Whether the character stands on a carrier's closed floor (<see cref="Carriers.CarrierPlace"/>): its mod carries it and walks it after this
    /// step, so the step only shows the walk it gave (its speed, clip and facing) for the animation's speed (the distance moved).
    /// </summary>
    static bool OnDeck(in CharacterHot p, ref CharacterHot n, CharacterCold cold, float dt)
    {
        if (cold.Aboard is not { } place) return false;

        var walk = place.Walk;
        float speed = walk.Length();
        n.Velocity = walk;
        n.Position = p.Position + walk * dt;
        if (speed > 1e-3f) n.Yaw = StrictMathF.Atan2(walk.X, walk.Z);
        n.Animation = (ushort)(speed < 1 ? 0 : speed <= n.WalkSpeed + 1 ? 1 : 2);
        n.AnimationTime = n.Animation == p.Animation ? p.AnimationTime + dt : 0;
        cold.AgentSpeed = speed;
        return true;
    }

    /// <summary>
    /// Whether the character takes no step this tick (its velocity zeroed): held by a mod, lying down, placed this tick, staggered, getting up
    /// or held still by a clip, held in its cage or bed, or asked to stand still by a medic.
    /// </summary>
    static bool HeldStill(World world, in CharacterHot p, ref CharacterHot n, CharacterCold cold)
    {
        if (cold.ModHold is not null)
        {
            // Held by a mod: the mod puts it there every tick (Carriers.CharacterHold).
            n.Velocity = Vector3.Zero;
            n.Animation = 0;
            cold.AgentSpeed = 0;
            return true;
        }

        if (cold.Medical is { Incapacitated: true })
        {
            // Lying down (knocked out or dead): no steering, no pushing; the body system has already dropped the orders.
            n.Velocity = Vector3.Zero;
            n.Animation = 0;
            cold.AgentSpeed = 0;
            return true;
        }

        if (n.Position != p.Position)
        {
            // Placed earlier this tick (a debug teleport): a step from last tick's position would put it back, as a neighbour's push does to one
            // in a crowd.
            n.Velocity = Vector3.Zero;
            cold.AgentSpeed = 0;
            return true;
        }

        if (n.Task != (byte)CharacterTask.Attack && cold.StaggeredUntil > world.Tick || CharacterFacts.GettingUp(cold, world.Tick)
            || n.Task != (byte)CharacterTask.Attack && cold.Animation is { HoldsStill: true } && ((MoveFlags)n.Flags & MoveFlags.AnyPath) != 0)
        {
            // A stagger outside a fight stops the movement while the stumble clip plays (Character::_startStumble), and getting up after a
            // knockout in or out of one (Task_GetUp), and while a clip with <c>disables movement</c> plays (a bow, a reload;
            // AnimationClass::isCurrentlyIncapableOfWaypointMovemode); the order's path is kept and resumed.
            n.Velocity = Vector3.Zero;
            cold.AgentSpeed = 0;
            return true;
        }

        if (cold.IsImprisoned || cold.InSomething == Locks.HeldState.Bed && n.Task == (byte)CharacterTask.Sleep)
        {
            // Held in its cage or bed (put there by the fixture registry): no path, no steering, not pushed. Its position is left as it is: one
            // laid in this tick's inputs is already at its spot in Next.
            n.Velocity = Vector3.Zero;
            n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
            cold.AgentSpeed = 0;
            return true;
        }

        return false;
    }

    /// <summary>
    /// The points a player's move order sets on every step: the Hold point and the centre of movement.
    /// </summary>
    static void TrackOrderPoints(ref CharacterHot n, CharacterCold cold)
    {
        // An order move on Hold makes its destination the hold point on every step (Task_Move update FUN_140354600, Verified): a queued move as
        // it starts, and over the position Hold was turned on at mid-walk.
        if (n.Task == (byte)CharacterTask.GoTo && cold.OrderMove && Orders.Holding(cold))
            cold.HoldPoint = new Vector3(n.Goal.X, n.Position.Y, n.Goal.Y);

        // Every player order sets the centre of movement to its point (Character::addOrder -> AI::setCenterOfMovement); it matters only while the
        // mode is not ROAM_FAR.
        if (n.Task == (byte)CharacterTask.GoTo && cold.OrderMove && cold.Manoeuvre != ManoeuvreMode.RoamFar)
            cold.CentreOfMovement = new Vector3(n.Goal.X, n.Position.Y, n.Goal.Y);
    }

    /// <summary>
    /// A fighter in its footwork moves at the fight steering's velocity and faces its target.
    /// </summary>
    void SteerFight(World world, int i, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        bool strafing = cold.Animation?.Strafing ?? false;
        var v = CombatSteering.Velocity(world, Fights!, i, cold, cold.Steer!, n.MaxSpeed, strafing, s.Speed > 0.01f, out var face);

        // In water the steering's caller scales it by the water state (x0.75 / 0.5 / 0.4 in states 1-3, FUN_14065dba0; docs/game/combat.md
        // "Fight steering").
        if (s.Water > 0) v *= s.Water switch { 1 => 0.75f, 2 => 0.5f, _ => 0.4f };

        // Then it cuts the velocity to the top speed (the animation's max speed, FUN_14065ffa0), after the race's combat move speed mult: a race
        // whose mult is over 1 chases no faster than it runs (#1584).
        float vs = v.Length();
        if (vs > n.MaxSpeed) (v, vs) = (v * (n.MaxSpeed / vs), n.MaxSpeed);

        (s.Dir, s.Speed) = vs > 1e-4f ? (v / vs, vs) : (Vector2.Zero, 0f);

        if (face != Vector2.Zero)
        {
            // The logical heading takes the look-at direction at once (combatMovementUpdate FUN_1402af1e0 writes the unit vector to the
            // target into the movement's heading +0xd0 every tick, docs/game/combat.md "Fight steering"); only the drawn body turns at a rate
            // (AnimationSystem.FollowFacing).
            s.Facing = true;
            n.Yaw = StrictMathF.Atan2(face.X, face.Y);
        }
    }

    /// <summary>
    /// A path walker passes the waypoints it has reached and heads for the next at its wanted speed, braking into the last point and for corners.
    /// </summary>
    void WalkPath(World world, int i, in CharacterHot p, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        var walk = world.Walkability;
        float pass = CornerPass(p, s.Acceleration);

        // A waypoint reached is passed in the same tick: the walker heads on for the next one rather than standing a tick at each.
        Vector3 waypoint;
        Vector2 to;
        float dist;
        bool last, reached, offFloor = false;

        do
        {
            waypoint = cold.Path[n.PathCursor];
            to = new Vector2(waypoint.X - p.Position.X, waypoint.Z - p.Position.Z);
            dist = to.Length();
            last = n.PathCursor == cold.Path.Length - 1;
            s.Closing = last && cold.ArriveWithin > 0 && dist <= ArriveRadius;

            // The last point taken by another body: the walker stops short instead of pushing in (the original's agent, FUN_1401476f0).
            bool occupied = last && dist <= ArriveRadius && GoalOccupied(world, i, waypoint);
            var next = last ? waypoint : cold.Path[n.PathCursor + 1];
            bool climbs = MathF.Abs(next.Y - p.Position.Y) > CorridorSlack;
            // Fast runners keep the tighter stair-foot pass (#1671); slow or crowded walkers test Cuts out to ArriveRadius so push-out
            // cannot trap them (#2386).
            bool fast = p.Velocity.X * p.Velocity.X + p.Velocity.Z * p.Velocity.Z > StairTurnSpeed * StairTurnSpeed;
            float cornerPass = !climbs ? pass
                : fast ? MathF.Min(pass, ArriveRadius * 0.5f)
                : ArriveRadius;
            bool near = dist <= (last ? cold.ArriveWithin > 0 ? cold.ArriveWithin : FinalArrive : cornerPass);
            if (last)
            {
                bool there = occupied || near;
                reached = there && OnEndFloor(walk, p.Position, waypoint);
                offFloor = there && !reached;
            }
            else
            {
                reached = CornerPassed(walk, p, n, cold, to, dist, near, climbs, pass, s.Dt, s.Acceleration)
                    && !BackOntoMesh(walk, p.Position, n, cold, dist);
            }

            if (reached)
            {
                n.PathCursor++;
                if (cold.BlockedRepaths != 0 && LeftBlockedSpot(p, cold)) cold.BlockedRepaths = 0;

                if (last) s.Finished = true;
            }
        }
        while (reached && !last);

        if (offFloor)
        {
            LeftUnderEnd(world, i, ref n, cold, ref s);
            return;
        }

        if (!reached)
        {
            s.Dir = to / dist;
            s.Desired = PathSpeed(world, i, p, n, cold);

            // Braking into the last point, never past it.
            if (last) s.Desired = MathF.Min(s.Desired, StopSpeed(dist, s.Acceleration, s.Dt));
            else if (!cold.InCombat)
            {
                if (CornerTested(p, to, dist, cold.Path[n.PathCursor + 1]) is { } tested)
                {
                    (s.Dir, s.Desired) = CornerBrake(p.Velocity, tested, s.Dir, s.Desired, s.Acceleration);

                    // A multi-tick far/middle cadence step would otherwise overshoot past a turning waypoint into a wall or oscillate around it.
                    if (world.StepTicks(i) > 1 && s.Dt > 0 && s.Desired * s.Dt > dist) s.Desired = dist / s.Dt;
                }

                // One blocked there, or come past it, that must come right up to its corner brakes into it, or it steps past and back.
                if ((cold.BlockedRepaths > 0 || BeyondCorner(LegStart(n, cold), waypoint, to)) && dist <= ArriveRadius
                    && WallAhead(walk, p.Position, cold.Path[n.PathCursor + 1]))
                    s.Desired = MathF.Min(s.Desired, StopSpeed(dist, s.Acceleration, s.Dt));
            }

            if (!cold.InCombat)
                s.Desired = MathF.Min(s.Desired, StairEntrySpeed(p, cold, n.PathCursor, dist, s.Acceleration));
        }

        // On the provisional part of a long route: ask again (the zones ahead may have loaded), following this one until the answer comes. Once
        // well before it too, so a way on that leads elsewhere is taken from there and not back from the navmesh part's end.
        if (n.PathCursor >= cold.PathExact)
        {
            Reroute(world, ref n, cold);
        }
        else if (n.PathCursor >= cold.PathAskAhead)
        {
            cold.PathAskAhead = int.MaxValue;
            Reroute(world, ref n, cold);
        }
    }

    /// <summary>
    /// Whether a walker has passed the corner it heads for (a path point but the last), <paramref name="dist"/> away along
    /// <paramref name="to"/>: <paramref name="near"/> it and touching it or able to cut to the next point (<see cref="Cuts"/>), carried past it
    /// (<see cref="CarriedPast"/>), with the next point at its feet (<see cref="AtFeet"/>), past it on open ground (<see cref="PastOnGround"/>), or
    /// beside a short leg it need not walk (<see cref="ShortLegPassed"/>).
    /// </summary>
    static bool CornerPassed(IWalkability walk, in CharacterHot p, in CharacterHot n, CharacterCold cold, Vector2 to, float dist, bool near,
        bool climbs, float pass, float dt, float acceleration)
    {
        var corner = cold.Path[n.PathCursor];
        var next = cold.Path[n.PathCursor + 1];

        bool touches = dist <= CornerReachOf(p, climbs, dt) && (dist <= WallCornerReach || !WallAhead(walk, p.Position, next));
        bool held = cold.BlockedRepaths > 0;

        return near && (touches || Cuts(walk, p.Position, next, climbs, pass, held))
            || CarriedPast(walk, p, to, dist, next, climbs, pass, held)
            || AtFeet(p.Position, next)
            || PastOnGround(walk, p.Position, LegStart(n, cold), corner, next, dist, OvershootReach(n.MaxSpeed, acceleration), held)
            || near && ShortLegPassed(walk, p.Position, cold, n.PathCursor, pass);
    }

    /// <summary>
    /// Whether a walker in a hole in the mesh, a step of it already refused, must first come right up to its path's first point
    /// <paramref name="dist"/> away, where the path starts on the mesh beside the hole (engine choice): it may leave the hole only toward a point at
    /// its own height (<see cref="EscapesToward"/>), and a stair's next point is not. One pushed 1.7 off the side of a stair passed the first point
    /// where it stood, and every step along the stair was refused (#4464).
    /// </summary>
    static bool BackOntoMesh(IWalkability walk, Vector3 at, in CharacterHot n, CharacterCold cold, float dist)
    {
        if (n.PathCursor != 0 || cold.BlockedRepaths == 0 || dist <= FinalArrive || walk.IsWalkable(at.X, at.Z, at.Y)) return false;

        var start = cold.Path[0];
        return walk.TryStand(start.X, start.Z, at.Y, out _);
    }

    /// <summary>
    /// Whether a walker lies beyond <paramref name="corner"/> along the leg to it from <paramref name="before"/>, <paramref name="to"/> being the way
    /// back to the corner.
    /// </summary>
    static bool BeyondCorner(Vector3 before, Vector3 corner, Vector2 to) => (corner.X - before.X) * to.X + (corner.Z - before.Z) * to.Y < 0;

    /// <summary>
    /// Whether a walker near the corner <paramref name="cursor"/> may leave out the short leg after it: the next point is within
    /// <paramref name="pass"/> on the walker's own floor too, and the walker can cut straight to the point after that one (<see cref="Cuts"/>),
    /// on the same floor as well: the foot of a stair or ramp is walked to, as a climb's corner is passed only close by.
    /// Engine choice: the original's agent passes every portal whose line it has crossed (<c>FUN_140144330</c>, <b>Verified</b>,
    /// docs/game/pathfinding.md), and Meitou's path keeps no portals. Without it a runner in an L-House's doorway, whose path
    /// turned square along the door's side for 5 units, ran past the corner with the wall's end between it and the next point, turned back and
    /// passed the corner again, eight times over (#3663).
    /// </summary>
    static bool ShortLegPassed(IWalkability walk, Vector3 at, CharacterCold cold, int cursor, float pass)
    {
        if (cursor + 2 >= cold.Path.Length) return false;

        var next = cold.Path[cursor + 1];
        var way = new Vector2(next.X - at.X, next.Z - at.Z);
        if (way.LengthSquared() > pass * pass || MathF.Abs(next.Y - at.Y) > CorridorSlack) return false;

        var after = cold.Path[cursor + 2];
        return MathF.Abs(after.Y - at.Y) <= CorridorSlack && Cuts(walk, at, after, false, pass, cold.BlockedRepaths > 0);
    }

    /// <summary>
    /// Whether the first <see cref="ArriveRadius"/> of the straight way from <paramref name="at"/> to <paramref name="next"/>, the point past the
    /// corner a walker heads for, crosses a wall (<see cref="CrossesWall"/>): it is still beside the way through, not at it. A corner passed there,
    /// a step from a wall's end, left the walker sliding along the wrong side of the wall, and every path asked again began with the same corner.
    /// </summary>
    static bool WallAhead(IWalkability walk, Vector3 at, Vector3 next)
    {
        var way = new Vector2(next.X - at.X, next.Z - at.Z);
        float length = way.Length();
        if (length > ArriveRadius) way *= ArriveRadius / length;

        return CrossesWall(walk, at, way);
    }

    /// <summary>
    /// Whether a walker at its path's end on X/Z stands on the end's floor: within <see cref="FinalRise"/> of its height, or on the layer the end is on
    /// there (the same surface found from either height). The original's agent arrives only on the goal's own face or within 1 Havok unit of its
    /// height (<c>FUN_140144440</c>, <b>Verified</b>, decompile; the constant from the exe); Meitou's path keeps no faces, so the layer stands in
    /// for the face (engine reading).
    /// </summary>
    static bool OnEndFloor(IWalkability walk, Vector3 at, Vector3 end)
    {
        if (MathF.Abs(at.Y - end.Y) < FinalRise) return true;

        float own = walk.GroundHeight(end.X, end.Z, at.Y);
        return MathF.Abs(own - walk.GroundHeight(end.X, end.Z, end.Y)) < FinalRise;
    }

    /// <summary>
    /// A walker at its path's end on X/Z but on another floor (under it or over it; the original's agent does not arrive there either) stands and
    /// asks for the whole way again from where it is, at most every <see cref="ProvisionalRepathSeconds"/> (engine choice: counted as arrived, a
    /// follower that had walked off a ramp stood on the level below, under its leader, for good, <b>Observed</b> on #2051's save). Each asking
    /// counts as a blocked step's (<see cref="AsksAgainBlocked"/>), so one whose new path ends over it again is given up as a blocked walk is
    /// (<see cref="DropBlocked"/>; <b>Observed</b>, #2202's load order, Sho-Battai: a turret guard under its turret's embrasure, which the mesh
    /// then lacked, was given a path that began on the embrasure over it every 2 s, and stood there walking for good).
    /// </summary>
    static void LeftUnderEnd(World world, int slot, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        (s.Dir, s.Desired) = (Vector2.Zero, 0);

        bool asked = (n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0;
        if (asked || world.Tick < cold.ProvisionalRepathTick) return;

        if (!AsksAgainBlocked(world, ref n, cold)) DropBlocked(world, slot, ref n, cold, n.Position.X, n.Position.Z);
    }

    /// <summary>
    /// The most a walker heading for waypoint <paramref name="cursor"/> (<paramref name="dist"/> away) may run so that it can brake to
    /// <see cref="StairTurnSpeed"/> by a corner ahead whose next leg climbs or drops more than <see cref="CorridorSlack"/> and turns more than
    /// 30 degrees off its heading; unbounded with none (engine choice, #1671: a fast walker took a stair's foot at the speed
    /// <see cref="CornerBrake"/> allows a level corner, turned too wide and ran off the stair's side onto the floor beside it, then on under the
    /// stair).
    /// </summary>
    static float StairEntrySpeed(in CharacterHot p, CharacterCold cold, int cursor, float dist, float acceleration)
    {
        float speed2 = p.Velocity.X * p.Velocity.X + p.Velocity.Z * p.Velocity.Z;
        if (speed2 <= StairTurnSpeed * StairTurnSpeed) return float.MaxValue;

        // The leg it is on, from where it is, then the legs on from each corner ahead.
        var heading = new Vector2(p.Velocity.X, p.Velocity.Z) / MathF.Sqrt(speed2);
        if (TurnsOntoStair(heading, p.Position, cold.Path[cursor])) return StairTurnSpeed;

        float along = dist;
        for (int k = cursor; k + 1 < cold.Path.Length && along <= StairLookAhead; k++)
        {
            Vector3 a = cold.Path[k];
            Vector3 b = cold.Path[k + 1];
            if (TurnsOntoStair(heading, a, b)) return MathF.Sqrt(StairTurnSpeed * StairTurnSpeed + 2 * acceleration * along);

            along += Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        }

        return float.MaxValue;
    }

    /// <summary>
    /// Whether the leg from <paramref name="a"/> to <paramref name="b"/> climbs or drops more than <see cref="CorridorSlack"/> and lies more than
    /// 30 degrees off <paramref name="heading"/> (<see cref="StairEntrySpeed"/>).
    /// </summary>
    static bool TurnsOntoStair(Vector2 heading, Vector3 a, Vector3 b)
    {
        var leg = new Vector2(b.X - a.X, b.Z - a.Z);
        float length = leg.Length();
        return MathF.Abs(b.Y - a.Y) > CorridorSlack && length > 1e-3f && Vector2.Dot(heading, leg / length) < StrictMathF.Cos(MathF.PI / 6);
    }

    /// <summary>
    /// How near a walker passes a waypoint but the last it can cut (<see cref="CanCut"/>): half <see cref="ArriveRadius"/>, or its stopping distance
    /// and <see cref="CornerMargin"/> when longer, up to <see cref="CornerPassMost"/> (engine choice, #429: passed before <see cref="CornerBrake"/>
    /// engages, a fast walker no longer brakes at every corner it can round).
    /// </summary>
    static float CornerPass(in CharacterHot p, float acceleration)
    {
        float speed2 = p.Velocity.X * p.Velocity.X + p.Velocity.Z * p.Velocity.Z;
        float stopping = speed2 / (2 * acceleration) + CornerMargin;
        return Math.Clamp(stopping, ArriveRadius * 0.5f, CornerPassMost);
    }

    /// <summary>
    /// The speed a path walker wants: its mode's cap (an NPC carrier's walk raised to a jog, a squad's force speed raising it, a run while the
    /// move helper's threat test holds, <see cref="Ai.MoveThreat"/>) or a follower's own speed,
    /// within its top speed (the mover's S, which carries the sneaking cap and the water state, <see cref="Bodies.TopSpeedDelay"/>), then capped in
    /// its footwork, by its group, by a campaign's pace and by the code mods' speed caps (<see cref="SpeedCaps"/>); a crawler's speed is part of S.
    /// </summary>
    float PathSpeed(World world, int i, in CharacterHot p, in CharacterHot n, CharacterCold cold)
    {
        byte mode = cold.ModeOverride ?? n.Mode;

        // An NPC carrier in walk mode is raised to jog; a player's carrier keeps the mode it was given (#995; docs/game/pathfinding.md
        // "Force speed").
        if (mode == SpeedMode.Walk && !cold.Carrying.IsNone && !cold.IsPlayer && !CarriesOutAtWalk(cold)) mode = SpeedMode.Run;

        // Its squad template's force speed 0..2 replaces the AI's mode (FUN_140332390 never lowers an explicit task mode, so only a raise
        // is applied; docs/game/pathfinding.md "Force speed").
        if (!cold.IsPlayer && cold.Ai?.Squad is { ForceSpeed: < Squad.NoForceSpeed } forcing && mode < forcing.ForceSpeed)
            mode = forcing.ForceSpeed;

        // The move helper sets mode 2 after the mover's own on every update while its threat test holds, for a player character too
        // (FUN_1405c68a0, Verified; Observed in the original for a player character on a move order; docs/game/pathfinding.md "Running after
        // a moving target"). A group walker keeps its group's cap: the setter gives modes 2 and 3 the same 999.
        if (mode < SpeedMode.Free && cold.ModeOverride is null && Ai.MoveThreat.Runs(world, i, n.Task, cold)) mode = SpeedMode.Free;

        float top = n.MaxSpeed;
        float desired = cold.SpeedOverride > 0
            ? cold.SpeedOverride
            : n.Task == (byte)CharacterTask.Follow
                ? MathF.Min(top, cold.FollowSpeed)   // a follower's own desired speed, not its mode's cap
                : MathF.Min(top, SpeedMode.Cap(mode, n.WalkSpeed));

        // A fighter in its footwork closes in at a shuffle (docs/game/combat.md "Combat stance"); a path chase (states 10/11) runs in plain mode 0.
        if (cold.InCombat && !cold.CombatRunning && n.Task == (byte)CharacterTask.Attack && cold.Steer is not { ChaseTarget: >= 0 })
            desired = MathF.Min(desired, CombatTuning.FootworkSpeed);

        // Pursuit requests Free speed. Apply the group's cap after footwork without overriding a forced movement mode.
        bool groupedFight = n.Task == (byte)CharacterTask.Attack && cold.ModeOverride is null && GroupSpeeds.KeepsCombatPace(world, cold);
        if ((mode == SpeedMode.Group || groupedFight) && cold.SpeedOverride <= 0 && n.Task != (byte)CharacterTask.Follow)
            desired = MathF.Min(desired, _groupPace.Of(i, cold) ?? _groupSpeeds.Of(world, i, cold, p.Position));

        // A campaign member near its formation's destination keeps to the campaign leader's pace (215, Ai.MissionFormation); a travel step to the
        // functor's speed (Ai.TownTravel).
        bool formation = cold.Running is { Row: TaskType.TravelToTargetPackage } || Ai.TownTravel.Runs(cold);
        if (cold.PaceCap is { } pace && formation && n.Task == (byte)CharacterTask.GoTo && !cold.InCombat) desired = MathF.Min(desired, pace);

        return ModCapped(cold, desired);
    }

    /// <summary>
    /// Whether the character's task is the carry-out of its home (224 <c>Task_TakeIntruderOutside</c>): its update sets the mover's mode itself
    /// and goes through neither reader that raises a carrier's walk to a jog, so it walks (<c>FUN_1403355e0</c>, <b>Verified</b>;
    /// <b>Observed</b>, original 1.0.65, #1024 save: mode 0 at the race's walk speed from the lift to the drop); or a travel to town, whose speed
    /// functor raises only a mode 0 and which the AI gives its mode in full (<see cref="Ai.TownTravel.Runs"/>). The carry-out of town (274) is
    /// not one: its own update writes mode 2 (<see cref="Ai.MoveStart.ThrowOut"/>).
    /// </summary>
    internal static bool CarriesOutAtWalk(CharacterCold cold) =>
        cold.Running is { Row: TaskType.TakeIntruderOutside } || Ai.TownTravel.Runs(cold);

    /// <summary>
    /// <paramref name="desired"/> held at the code mods' lowest speed cap out of combat (<see cref="SpeedCaps"/>, engine API).
    /// </summary>
    static float ModCapped(CharacterCold cold, float desired) => cold.SpeedCapsOrNull?.Apply(desired, cold.InCombat) ?? desired;

    /// <summary>
    /// A follower near its aim (Think set it as the goal) steers its nav agent toward it with the task's speed cap and per-step travel limit.
    /// </summary>
    static void SteerToAim(in CharacterHot p, in CharacterHot n, CharacterCold cold, ref StepState s)
    {
        var gap = new Vector2(n.Goal.X - p.Position.X, n.Goal.Y - p.Position.Z);
        float dist = gap.Length();

        if (dist > 1e-3f)
        {
            s.Dir = gap / dist;
            s.Desired = ModCapped(cold, MathF.Min(cold.FollowSpeed, n.MaxSpeed));
            s.FollowStepLimit = MathF.Sqrt(dist);
        }
    }

    /// <summary>
    /// A walk that cannot reach its goal (across a carrier's closed floor's edge, docs/modding.md "Carriers"): failed as one with no path found is
    /// (dropped, the walker waits before asking again, a move order ends). Serial phases.
    /// </summary>
    public static void FailWalk(World world, int i)
    {
        ref var n = ref world.Characters.Next[i];
        n.Flags = (ushort)(n.Flags & ~(ushort)(MoveFlags.NeedPath | MoveFlags.Pending));
        NoPathFound(world, i, ref n, world.Characters.Cold(i)!, unreachable: true);
    }

    /// <summary>
    /// A walk a mod gave (over a carrier's closed floor, docs/modding.md "Carriers") reached its goal: ended as a path's end is, its path flags
    /// cleared. Serial phases.
    /// </summary>
    public static void FinishWalk(World world, int i)
    {
        ref var n = ref world.Characters.Next[i];
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        var s = new StepState();
        FinishPath(world, i, ref n, world.Characters.Cold(i)!, ref s);
    }

    /// <summary>
    /// The end of a path: the walker stops, and its task goes on (the move order leaves the queue, a fighter or a medic asks for its next path
    /// soon, a follower at once, a wanderer waits).
    /// </summary>
    static void FinishPath(World world, int i, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.HasPath);
        n.PathCursor = 0;
        s.Speed = 0;
        cold.AgentSpeed = 0;
        if (cold.DoorSpot is not null) return;   // at the door on its way, not at its goal: the lock system goes on (LockSystem.ReachDoor)

        // The end of an old path while the new one is on its way (an order given on the move) leaves the task to the new path.
        bool replaced = ((MoveFlags)n.Flags & (MoveFlags.NeedPath | MoveFlags.Pending)) != 0;

        if (!replaced && n.Task == (byte)CharacterTask.GoTo)
        {
            EndWalk(cold, WalkEnd.Finished);

            // The move order leaves the queue; a queued move after it (shift + right click) starts: a path to it is asked for next tick.
            if (!PlayerOrders.Arrived(cold, ref n)) TaskStart.Step(world.Characters, i, CharacterTask.Idle);
        }
        else if (!replaced && n.Task is (byte)CharacterTask.Attack or (byte)CharacterTask.Treat)
        {
            // A fighter or a medic at the end of its path to a moving target asks for the next one soon (PursuitSystem, FirstAidSystem.Schedule,
            // whose re-path timer is TaskTime): the wanderer's wait left a medic standing while its patient was carried off (#1572).
            n.TaskTime = PursuitSystem.RepathSeconds;
        }
        else if (!replaced && n.Task == (byte)CharacterTask.Follow)
        {
            // A follower takes no wait: Task_Follow hands its mover the aim on every update (FUN_14033b350, Verified), so it asks for its next path
            // as soon as its aim is off (AskFollowPath). The wanderer's 3-10 s wait left squad mates standing while their leader walked on, up to
            // 1,000 behind (Observed, #2166's save in the game host).
            n.TaskTime = 0;
        }
        else if (!replaced)
        {
            ulong roll = Rng.Hash(world.Seed, Rng.Key(world.Characters.IdOf(i)), RngPurpose.Think, (ulong)world.Tick);
            n.TaskTime = WaitMin + Rng.Float(roll) * (WaitMax - WaitMin);
        }
    }

    /// <summary>
    /// The speed and way a walker moves at: a fighter's ramped steering speed, a near follower's desired speed, else the nav agent's velocity; then
    /// its facing.
    /// </summary>
    static void Drive(ReadOnlySpan<CharacterHot> prev, in CharacterHot p, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        // A path is followed by the nav agent, whose speed moves toward the wanted one at its race's acceleration (PathAcceleration); a
        // fighter goes at its steering speed, which ramps by 15 / s up to its top speed and is kept between ticks (CharacterCold.SteerSpeed),
        // not restarted when a path ends.
        if (cold.InCombat && s.FollowStepLimit == 0)
        {
            CombatSteering.RampSpeed(cold, MathF.Max(n.MaxSpeed, s.Desired), s.Dt);
            s.Speed = cold.AgentSpeed = MathF.Min(s.Desired, cold.SteerSpeed);
        }
        else if (n.Task == (byte)CharacterTask.Follow && ((MoveFlags)n.Flags & MoveFlags.AnyPath) == 0 && s.Desired == 0)
        {
            s.Speed = cold.AgentSpeed = 0;
        }
        else
        {
            // The agent's velocity vector moves toward the wanted one (path direction x wanted speed) by at most acceleration x dt
            // (FUN_140147ca0), so a turn costs the speed the change of direction takes; the facing is the path direction, not the velocity's.
            var velocity = new Vector2(p.Velocity.X, p.Velocity.Z);
            var gap = s.Dir * s.Desired - velocity;
            float change = gap.Length(), most = s.Acceleration * s.Dt;
            velocity = change <= most ? s.Dir * s.Desired : velocity + gap * (most / change);
            s.Speed = cold.AgentSpeed = velocity.Length();
            s.Wanted = s.Dir;
            s.AgentWalk = true;
            s.Dir = s.Speed > 1e-4f ? velocity / s.Speed : Vector2.Zero;
        }

        Face(prev, p, ref n, cold, ref s);
    }

    /// <summary>
    /// The walker's facing: an agent walker faces the way it moves, a fighter in its footwork its target, anyone else turns toward its way at
    /// <see cref="TurnRate"/>.
    /// </summary>
    static void Face(ReadOnlySpan<CharacterHot> prev, in CharacterHot p, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        if (s.AgentWalk)
        {
            // The facing is the way the agent moves (its velocity), at once: the body faces its motion through a turn instead of sliding
            // sideways along the arc; the drawn body follows the facing at its own rate (AnimationSystem.FollowFacing). Standing up to speed,
            // it faces the path direction.
            var along = s.Dir != Vector2.Zero ? s.Dir : s.Wanted;

            if (along != Vector2.Zero)
            {
                s.Facing = true;
                n.Yaw = StrictMathF.Atan2(along.X, along.Y);
            }
        }
        else if (s.Dir != Vector2.Zero && FaceOf(prev, n, cold) is { } face)
        {
            // In its footwork a fighter walks its path whichever way it lies and turns to face its target (the side steps, docs/animation.md
            // "Side steps").
            s.Facing = true;
            n.Yaw = StrictMathF.Atan2(face.X, face.Y);
        }
        else if (s.Dir != Vector2.Zero)
        {
            (s.Dir, s.Speed) = Turn(p.Yaw, s.Dir, s.Speed, s.Dt);
            n.Yaw = StrictMathF.Atan2(s.Dir.X, s.Dir.Y);   // also while it turns on the spot
        }
    }

    /// <summary>
    /// The step itself: the walker's drive plus the separation push and the body contact, its own step alone where the push leaves it nowhere to
    /// stand, then placed where it can stand (<see cref="Place"/>).
    /// </summary>
    void StepBody(World world, int i, in CharacterHot p, ref CharacterHot n, CharacterCold cold, ref StepState s)
    {
        var walk = world.Walkability;
        float dt = s.Dt;
        if (s.FollowStepLimit > 0 && s.Speed * dt > s.FollowStepLimit) dt = s.FollowStepLimit / s.Speed;

        // A sitter is not moved at all; skip the grid query when seated since push is discarded completely.
        bool seated = Seated(n, cold);

        // Separation from the neighbours of the last tick, visited in the grid's fixed order.
        // Those within its radius + 40, as the original's avoidance list (FUN_14085a070): a smaller body finds a larger one round it and gives way.
        var push = new SeparationState { Table = world.Characters, Self = i, Own = Footprint(cold), Dt = dt };
        if (!seated) world.Grid.QueryWithin(p.Position.X, p.Position.Z, SeparationReach(push.Own, dt), ref push, AddSeparation);

        // One closing on its spot is not held off by the separation of a fighter.
        bool fights = s.Steering || cold.InCombat;
        if (s.Closing || seated || !fights) push.Sum = Vector2.Zero;

        // Out of a fight each one puts itself out of the deepest body it overlaps, standing or walking, as the original's agent does
        // (docs/game/pathfinding.md "Bodies in the way"); a fighter keeps the separation, which the steering needs.
        var outOf = seated || fights ? Vector2.Zero : PushOut(cold, push);
        var velocity = s.Dir * s.Speed;
        if (outOf != Vector2.Zero) velocity = PushedVelocity(velocity, push.PushWay, outOf.Length());

        var at = new Vector2(p.Position.X, p.Position.Z);
        bool walker = s.AgentWalk && !cold.InCombat;
        var drive = s.Closing || seated ? velocity : Blocked(world, cold, ref push, at, velocity, walker);
        var step = (drive + push.Sum * SeparationStrength) * dt + outOf;
        var shove = s.Closing || seated ? Vector2.Zero : Contact(world, i, cold, ref push, at + step, walker);
        step += shove;
        float x = p.Position.X + step.X, z = p.Position.Z + step.Y, y = 0;
        bool stands = false;

        // Pushed by its neighbours where it cannot stand (over a hole furniture cuts in a floor): its own step alone.
        var pushed = step;
        bool moved = push.Sum != Vector2.Zero || shove != Vector2.Zero || outOf != Vector2.Zero;
        if (moved && !(stands = walk.TryStand(x, z, p.Position.Y, out y)))
        {
            step = s.Dir * s.Speed * dt;
            (x, z) = (p.Position.X + step.X, p.Position.Z + step.Y);
        }

        // In its footwork, a step that cannot be stood on is turned along what refuses it (#923).
        if (s.Steering && step != Vector2.Zero && !stands && !walk.TryStand(x, z, p.Position.Y, out _)
            && (SlideStep(walk, p.Position, pushed) ?? SlideStep(walk, p.Position, step)) is { } slid)
        {
            step = slid;
            (x, z) = (p.Position.X + step.X, p.Position.Z + step.Y);
            stands = walk.TryStand(x, z, p.Position.Y, out y);
        }

        if (step == Vector2.Zero) return;

        if (CrossesWall(walk, p.Position, step))
        {
            if (!OffTheWall(walk, p.Position, n, cold, ref s, ref step, dt))
            {
                Hold(world, i, ref n, cold, ref s, x, z);
                return;
            }

            (x, z, stands) = (p.Position.X + step.X, p.Position.Z + step.Y, false);
        }

        Place(world, i, p, ref n, cold, ref s, x, y, z, stands);
    }

    /// <summary>
    /// Whether <paramref name="step"/> from <paramref name="from"/> crosses a wall of the mesh: an edge that leads nowhere, which the original's agent
    /// never crosses, every move of it being swept against them (<see cref="IWalkability.Slide"/>, docs/game/pathfinding.md "Walls"). The stand
    /// test alone lets a step through a thin wall, which has floors within <c>EdgeTolerance</c> of it on both sides, or off a ledge (#1602).
    /// </summary>
    static bool CrossesWall(IWalkability walk, Vector3 from, Vector2 step) => walk.Slide(from, step, CutClearance) != step;

    /// <summary>
    /// A walker's step that would cross a wall (<see cref="CrossesWall"/>), made to keep to its side as the original's agent, which slides along the
    /// wall it meets (docs/game/pathfinding.md "Walls"): a steering fighter keeps a step over a connected surface (a stair over a lower ground edge)
    /// and otherwise slides along the wall (<see cref="SteerOffTheWall"/>); a path walker pushed through a wall takes its own step alone, and when
    /// that crosses a wall its path's leg beside it does not (shoved off its path onto a floor beside it), it slides along the wall. False when that
    /// slide gains nothing toward its next point (or nothing at all while steering): it stands and, on a path, asks for the path again from where it
    /// is, as the original's agent off its path's faces does. A path step whose leg crosses the wall too is made as before (engine choice: the walls
    /// within <c>SnapRange</c> of the walker's height take in the ground beside a stair, which the path walks over).
    /// </summary>
    static bool OffTheWall(IWalkability walk, Vector3 from, in CharacterHot n, CharacterCold cold, ref StepState s, ref Vector2 step, float dt)
    {
        var own = s.Dir * s.Speed * dt;
        if (s.Steering) return SteerOffTheWall(walk, from, own, ref step);

        if (step != own && !CrossesWall(walk, from, own))
        {
            step = own;
            return true;
        }

        if (NextPoint(walk, n, cold, from) is not { } next) return true;

        var slid = walk.Slide(from, own, CutClearance);
        if (Vector2.Dot(slid, new Vector2(next.X - from.X, next.Z - from.Z)) <= 0) return false;

        step = slid;
        return true;
    }

    /// <summary>
    /// A steering fighter's step that crosses a wall (<see cref="CrossesWall"/>): allowed when it walks across a connected surface (e.g. a stair over
    /// a lower ground edge within <c>SnapRange</c>); otherwise slid along the wall with <see cref="CutClearance"/> (falling back to the unpushed step
    /// <paramref name="own"/> when the push pins it dead-on), so combat footwork and separation cannot push fighters through thin walls or into the
    /// edge band behind them.
    /// </summary>
    static bool SteerOffTheWall(IWalkability walk, Vector3 from, Vector2 own, ref Vector2 step)
    {
        float tx = from.X + step.X, tz = from.Z + step.Y;
        if (walk.TryStand(tx, tz, from.Y, out float ty) && walk.IsOnSurface(tx, tz, ty) && walk.LineOfSight(from, new Vector3(tx, ty, tz)))
            return true;

        var slid = walk.Slide(from, step, CutClearance);
        if (slid.LengthSquared() <= 1e-8f && step != own) slid = walk.Slide(from, own, CutClearance);
        if (slid.LengthSquared() <= 1e-8f) return false;

        step = slid;
        return true;
    }

    /// <summary>
    /// The point at the cursor of the navmesh part of the walker's path when the stretch of the leg to it (from <see cref="CharacterCold.PathStart"/>
    /// or the point before) beside the walker at <paramref name="at"/>, <see cref="LegReach"/> each way, crosses no wall; null otherwise.
    /// </summary>
    static Vector3? NextPoint(IWalkability walk, in CharacterHot n, CharacterCold cold, Vector3 at)
    {
        if ((n.Flags & (ushort)MoveFlags.HasPath) == 0 || n.PathCursor >= cold.Path.Length || n.PathCursor >= cold.PathExact) return null;

        var to = cold.Path[n.PathCursor];
        var start = LegStart(n, cold);
        var leg = new Vector2(to.X - start.X, to.Z - start.Z);
        float length = leg.Length();
        if (length < 1e-3f) return to;

        float t = Math.Clamp(Vector2.Dot(new Vector2(at.X - start.X, at.Z - start.Z), leg) / (length * length), 0, 1);
        float t0 = MathF.Max(0, t - LegReach / length), t1 = MathF.Min(1, t + LegReach / length);
        var near = Vector3.Lerp(start, to, t0);
        return CrossesWall(walk, near, leg * (t1 - t0)) ? null : to;
    }

    /// <summary>
    /// A refused step from <paramref name="from"/> turned along what refuses it, as the original's agent turns the rest of a step along the wall it
    /// meets (docs/game/pathfinding.md "Walls"): the step turned by each of <see cref="SlideTurns"/> (degrees) to the left and then the right,
    /// shortened by the turn's cosine, the first whose end point can be stood on; null when none can. Off the mesh (bare terrain too steep for it)
    /// there are no wall edges to slide along, only end points that cannot be stood on, so the turns stand in for the wall's direction (engine choice).
    /// </summary>
    internal static Vector2? SlideStep(IWalkability walk, Vector3 from, Vector2 step)
    {
        if (step == Vector2.Zero) return null;

        foreach (float turn in SlideTurns)
        {
            float angle = turn * (MathF.PI / 180);
            float cos = StrictMathF.Cos(angle), sin = StrictMathF.Sin(angle);
            var left = new Vector2(step.X * cos - step.Y * sin, step.X * sin + step.Y * cos) * cos;
            if (walk.TryStand(from.X + left.X, from.Z + left.Y, from.Y, out _)) return left;

            var right = new Vector2(step.X * cos + step.Y * sin, -step.X * sin + step.Y * cos) * cos;
            if (walk.TryStand(from.X + right.X, from.Z + right.Y, from.Y, out _)) return right;
        }

        return null;
    }

    /// <summary>
    /// Measures the largest body and the fastest mover of the last tick, which bound the separation query (<see cref="SeparationReach"/>). Serial.
    /// </summary>
    void MeasureBodies(CharacterTable table)
    {
        float largest = 0, fastest2 = 0;
        var prev = table.Previous;

        for (int i = 0; i < prev.Length; i++)
        {
            ref readonly var row = ref prev[i];
            if (!row.Alive) continue;

            largest = MathF.Max(largest, Footprint(table.Cold(i)));
            fastest2 = MathF.Max(fastest2, row.Velocity.X * row.Velocity.X + row.Velocity.Z * row.Velocity.Z);
        }

        (_largestFootprint, _fastest) = (largest, MathF.Sqrt(fastest2));
    }

    /// <summary>
    /// How far a body of radius <paramref name="own"/> stepping for <paramref name="dt"/> seconds looks for others: the original's avoidance list
    /// (<see cref="CombatSteering.FlockReach"/>), but no farther than the largest body can touch it after the fastest one's step, since
    /// <see cref="AddSeparation"/> turns everyone farther away. A crowd otherwise put a hundred bodies through it for the few in touch.
    /// </summary>
    float SeparationReach(float own, float dt)
    {
        const float rounding = 0.1f;
        return own + MathF.Min(CombatSteering.FlockReach, _largestFootprint + _fastest * dt + rounding);
    }

    /// <summary>
    /// One neighbour of the separation query (<see cref="StepBody"/>): its repulsion within the two footprints, and its slot for the body contact.
    /// </summary>
    static void AddSeparation(int other, ref SeparationState s)
    {
        if (other == s.Self) return;

        var all = s.Table.Previous;
        var selfPos = all[s.Self].Position;
        var otherPos = all[other].Position;

        // One on another floor is out of the avoidance list, which holds only bodies within 20 in height (FUN_14085a070).
        if (MathF.Abs(selfPos.Y - otherPos.Y) >= CombatSteering.FlockHeight) return;

        var them = s.Table.Cold(other);
        var d = new Vector2(selfPos.X - otherPos.X, selfPos.Z - otherPos.Z);
        float len2 = d.LengthSquared();
        float reach = s.Own + Footprint(them);
        float reach2 = reach * reach;

        if (other <= s.Self && len2 >= reach2) return;

        float len = MathF.Sqrt(len2);

        // One stepping before this one is tested where its step puts it (SteppedAway).
        var stepped = other > s.Self ? d - SteppedAway(all[other], them, d, len, reach, s) : d;
        if (len >= reach && stepped.LengthSquared() >= reach2) return;

        // A carried body is on its carrier's shoulder and a downed or dead one lies out of the flocking list: neither is in anyone's way
        // (docs/game/pathfinding.md "Bodies in the way").
        if (them is not null && (!them.CarriedBy.IsNone || them.Medical is { Incapacitated: true })) return;

        NotePushOut(other, them, stepped, reach, ref s);
        if (len >= reach || s.Count >= MaxSeparationContributions) return;

        s.Near[s.Count++] = other;

        // Exactly on top of each other: the lower slot is pushed one way, the other the opposite.
        s.Sum += (len > 1e-4f ? d / len : (s.Self < other ? Vector2.UnitX : -Vector2.UnitX)) * (100 * (1 - len / reach));
    }

    /// <summary>
    /// How far the step of this tick takes a neighbour that steps before the stepping character, <paramref name="d"/> from it: its velocity over
    /// the step, and its own push-out out of the stepper when it takes one (not a fighter or a sitter, <see cref="StepBody"/>). The original steps
    /// its characters one after another and each agent tests the bodies round it where they stand at that moment: the first of two tests the
    /// other where the last frame left it, and the second tests the first after its step and its push-out, so of two walkers abreast one gives
    /// way and the other keeps its line (<b>Observed</b>, the original frame by frame, docs/game/pathfinding.md "Bodies in the way"). Meitou
    /// steps all at once from the last tick's state, so the order is the slots', the higher first (engine choice: the order the pair of #2115
    /// stepped in). Tested against the last tick alone both gave way: abreast both were turned off their lines and ended facing each other.
    /// </summary>
    static Vector2 SteppedAway(in CharacterHot other, CharacterCold? them, Vector2 d, float len, float reach, in SeparationState s)
    {
        var step = new Vector2(other.Velocity.X, other.Velocity.Z) * s.Dt;
        if (len >= reach || len <= PushOutLeast || them is null || them.InCombat || Seated(other, them)) return step;

        float depth = PushDepth(reach - len, Footprint(them), s.Own, reach);
        if (depth < PushOutLeast) return step;

        return step - d / len * (them.Medical is { Prone: true } ? depth * PronePushOut : depth);
    }

    /// <summary>
    /// The push-out a body of radius <paramref name="own"/> takes out of one of radius <paramref name="theirs"/> it overlaps by
    /// <paramref name="overlap"/> (the original's <c>FUN_1401476f0</c>): the overlap times 0.5 + (the other's radius - its own) / the two radii,
    /// so two humans each take half and the smaller body gives way, at most <see cref="PushOutCap"/>.
    /// </summary>
    static float PushDepth(float overlap, float own, float theirs, float reach) =>
        MathF.Min(overlap * (0.5f + (theirs - own) / reach), PushOutCap);

    /// <summary>
    /// One body overlapping the stepping character's avoidance circle (the two radii, <paramref name="reach"/>), kept when its push-out is the
    /// deepest yet (the original's <c>FUN_1401476f0</c>, docs/game/pathfinding.md "Bodies in the way", <see cref="PushDepth"/>).
    /// One in a bed or cage or sitting is not in the list. Exactly on top of it, the push-out is its radius, the lower slot out one way.
    /// <paramref name="d"/>: the way to the stepper from the body, where its step puts one that steps first (<see cref="SteppedAway"/>).
    /// </summary>
    static void NotePushOut(int other, CharacterCold? them, Vector2 d, float reach, ref SeparationState s)
    {
        if (them is not null && (them.InSomething != Locks.HeldState.None || Seated(s.Table.Previous[other], them))) return;

        float len = d.Length();
        if (len >= reach) return;

        float theirs = Footprint(them);
        bool onTop = MathF.Abs(d.X) <= PushOutLeast && MathF.Abs(d.Y) <= PushOutLeast;
        float depth = onTop ? theirs : PushDepth(reach - len, s.Own, theirs, reach);
        if (depth <= s.PushDepth) return;

        s.PushDepth = depth;
        s.PushWay = len > 1e-4f ? d / len : s.Self < other ? Vector2.UnitX : -Vector2.UnitX;
    }

    /// <summary>
    /// A character's own push-out out of the deepest body it overlaps (<see cref="NotePushOut"/>), added to its position this tick: the original's
    /// agent does it for itself, standing or walking, so overlapping bodies part and then stay. Prone it takes <see cref="PronePushOut"/> of it.
    /// </summary>
    static Vector2 PushOut(CharacterCold cold, in SeparationState push)
    {
        if (push.PushDepth < PushOutLeast) return Vector2.Zero;

        float depth = cold.Medical is { Prone: true } ? push.PushDepth * PronePushOut : push.PushDepth;
        return push.PushWay * depth;
    }

    /// <summary>
    /// The velocity of one pushed out of a body (<see cref="PushOut"/>), as the original's velocity setter turns it (<c>FUN_140147ca0</c>): one
    /// heading nearly straight into the body (cosine under <see cref="HeadOnCosine"/>) gains <see cref="HeadOnTurn"/> of its own perpendicular on
    /// the side away from it, and every pushed one gains the push-out (at least <see cref="VelocityPushLeast"/>) along the way out.
    /// </summary>
    static Vector2 PushedVelocity(Vector2 velocity, Vector2 way, float depth)
    {
        float into = Vector2.Dot(velocity, way);
        if (into < 0 && into < HeadOnCosine * velocity.Length())
        {
            var side = new Vector2(velocity.Y, -velocity.X);
            velocity += side * (Vector2.Dot(side, way) < 0 ? -HeadOnTurn : HeadOnTurn);
        }

        return velocity + way * MathF.Max(depth, VelocityPushLeast);
    }

    /// <summary>
    /// Puts the walker at its stepped point (<paramref name="x"/>, <paramref name="z"/>) when it can stand there, or steps it out of a hole in the
    /// mesh; else it stands, and a blocked walker asks for its path again or gives the walk up.
    /// </summary>
    static void Place(World world, int i, in CharacterHot p, ref CharacterHot n, CharacterCold cold, ref StepState s, float x, float y, float z,
        bool stands)
    {
        var walk = world.Walkability;

        // One already off every surface near its height (a stale height) is not held there: it steps down onto what is below, unless it walks out
        // of a hole along its path (below). On multi-tick far/middle cadence steps, a single step up or down a gentle walkable hill can exceed
        // StandRise/StandDrop; step height along the segment in <= MaxStandStep hops before treating the step as blocked.
        if (!stands) stands = walk.TryStand(x, z, p.Position.Y, out y);
        if (!stands && world.StepTicks(i) > 1 && TryStandAlong(walk, p.Position, x, z, out float hopped)) (stands, y) = (true, hopped);

        // On its navmesh path, a drop or climb beyond the stand limits that the corridor itself takes (a stair top short of a floor's edge)
        // is stepped: the layer is looked for at the path's height there (docs/game/pathfinding.md "Heights").
        if (!stands && !s.Steering && CorridorHeight(n, cold, x, z) is { } along && MathF.Abs(along - p.Position.Y) > CorridorSlack)
            stands = walk.TryStand(x, z, along, out y);

        bool offSurface = !stands && !walk.IsWalkable(p.Position.X, p.Position.Z, p.Position.Y);
        bool hasFloorNear = offSurface && walk.FloorNear(p.Position.X, p.Position.Z, p.Position.Y, FloorSlack) is not null;

        // Shoved into something that cuts a hole in the mesh (a market stall), it walks out along its path toward the surface the path starts
        // on, at its own height, also over a floor below the hole (a chest on an upper floor, #460). From the hole's edge, where it still stands,
        // only once a step there was refused and its path asked again: one merely pushed to the side of a table first gets a path round it.
        // One stranded far off the mesh is in no hole: at its own height it would walk through the mountain it stands on (#4858).
        // A combat-steering fighter deep inside a hole steps out in any direction that reaches its floor within FloorSearch.
        bool inHole = !stands && !walk.IsOnSurface(p.Position.X, p.Position.Z, p.Position.Y);
        bool held = offSurface || cold.BlockedRepaths > 0;
        bool strandedFar = inHole && OffMeshLeg(n, cold) > Navigation.NavQuery.StrandedNearReach && OnTerrain(walk, p.Position);
        bool escaping = inHole && held && !strandedFar && (s.Steering
            ? hasFloorNear && EscapesSteering(walk, p.Position, s.Dir)
            : EscapesToward(walk, n, cold, p.Position, x, z));
        if (escaping) y = p.Position.Y;

        // On bare terrain too steep for the mesh (a cliff face, #894) it follows the ground toward its path, also where its own spot counts as a
        // surface (the terrain at its height under a mesh slope far above, #886) but no step off it does; so does one stranded far off the mesh.
        bool descending = !escaping && !stands && held && !s.Steering
            && (DescendsToward(walk, n, cold, p.Position, x, z) || LeavesStranding(walk, n, cold, p.Position, x, z));
        if (descending) y = walk.TerrainHeight(x, z);

        // A stale height (off every surface near its height, with no floor of its own height nearby) steps onto whatever walkable layer is at (x, z).
        // A walker deep inside a furniture hole on a building floor has a floor at its height nearby (FloorNear) and holds there until it escapes
        // onto that floor, rather than dropping to a floor below or rising to terrain above.
        if (stands || escaping || descending || offSurface && !hasFloorNear && walk.IsWalkable(x, z))
        {
            n.Position = new Vector3(x, y, z);
            if (s.Speed > 0.1f && !s.Facing) n.Yaw = StrictMathF.Atan2(s.Dir.X, s.Dir.Y);
        }
        else
        {
            Hold(world, i, ref n, cold, ref s, x, z);
        }
    }

    /// <summary>
    /// Steps <see cref="IWalkability.TryStand"/> along the horizontal segment from <paramref name="from"/> to (<paramref name="x"/>,
    /// <paramref name="z"/>) in sub-hops of at most <see cref="MaxStandStep"/> units so large multi-tick cadence steps follow walkable slopes without
    /// exceeding per-step rise/drop bounds.
    /// </summary>
    static bool TryStandAlong(IWalkability walk, Vector3 from, float x, float z, out float y)
    {
        float dx = x - from.X, dz = z - from.Z;
        float dist2 = dx * dx + dz * dz;
        if (dist2 <= MaxStandStep * MaxStandStep)
        {
            y = 0;
            return false;
        }

        int hops = (int)MathF.Ceiling(MathF.Sqrt(dist2) / MaxStandStep);
        float curY = from.Y;
        for (int h = 1; h <= hops; h++)
        {
            float t = (float)h / hops;
            if (!walk.TryStand(from.X + dx * t, from.Z + dz * t, curY, out curY))
            {
                y = 0;
                return false;
            }
        }

        y = curY;
        return true;
    }

    /// <summary>
    /// A walker whose step is refused (no surface to stand on at (<paramref name="x"/>, <paramref name="z"/>), or a wall in the way): it stands this
    /// tick, and one blocked on its path asks for the path again or gives the walk up (<see cref="AsksAgainBlocked"/>).
    /// </summary>
    static void Hold(World world, int i, ref CharacterHot n, CharacterCold cold, ref StepState s, float x, float z)
    {
        s.Speed = 0;   // into a wall or off the ground: it stands this tick
        if (s.Steering) return;

        // Blocked with a path already asked for: it stands until the answer comes, so each answer counts as one try below, not each tick waited.
        s.Dir = Vector2.Zero;
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0) return;

        if (SteersBlocked(ref n, cold)) return;

        // Blocked: it asks for the path again, or gives the walk up.
        if (!AsksAgainBlocked(world, ref n, cold)) DropBlocked(world, i, ref n, cold, x, z);
    }

    /// <summary>
    /// Whether a walker in a hole in the mesh or at its edge (shoved into something that cuts the hole) may step to (<paramref name="x"/>,
    /// <paramref name="z"/>): only nearer its path's current point, and only when that point is a surface it can stand on, so it walks out and never
    /// further in (docs/game/pathfinding.md "Own builder", shoved into furniture).
    /// </summary>
    static bool EscapesToward(IWalkability walk, in CharacterHot n, CharacterCold cold, Vector3 from, float x, float z) =>
        NearerPathPoint(n, cold, from, x, z) is { } point && walk.TryStand(point.X, point.Z, from.Y, out _);

    /// <summary>
    /// Whether a combat-steering fighter deep inside a hole may step in <paramref name="dir"/>: only when a walkable surface at its own height lies
    /// ahead within <see cref="IWalkability.FloorSearch"/>, so it steps out of the hole onto its floor without walking off a ledge.
    /// </summary>
    static bool EscapesSteering(IWalkability walk, Vector3 from, Vector2 dir)
    {
        if (dir == Vector2.Zero) return false;
        for (float d = 2; d <= IWalkability.FloorSearch; d += 2)
            if (walk.TryStand(from.X + dir.X * d, from.Z + dir.Y * d, from.Y, out _)) return true;
        return false;
    }

    /// <summary>
    /// Whether a walker standing on the bare terrain where it is too steep for the mesh (a cliff face) may follow the terrain to
    /// (<paramref name="x"/>, <paramref name="z"/>): only nearer its path's current point, and only when that point is a surface at the point's own
    /// height, however far above or below the walker it lies (docs/game/pathfinding.md "Shoved into furniture").
    /// </summary>
    static bool DescendsToward(IWalkability walk, in CharacterHot n, CharacterCold cold, Vector3 from, float x, float z) =>
        OnSteepTerrain(walk, from) && NearerPathPoint(n, cold, from, x, z) is { } point && walk.TryStand(point.X, point.Z, point.Y, out _);

    /// <summary>
    /// Whether a walker on the bare terrain whose path starts beyond the start snap (<see cref="Navigation.NavQuery.StrandedStartReach"/>: made on a
    /// ridge the mesh leaves out, #1995) may follow the terrain to (<paramref name="x"/>, <paramref name="z"/>) on its first leg, at any slope: only
    /// nearer that leg's end, the mesh point it starts on, as the original's walker went straight down to the ground (docs/game/pathfinding.md
    /// "Own builder").
    /// </summary>
    static bool LeavesStranding(IWalkability walk, in CharacterHot n, CharacterCold cold, Vector3 from, float x, float z)
    {
        return OffMeshLeg(n, cold) > Navigation.NavQuery.StartSnap && OnTerrain(walk, from)
            && NearerPathPoint(n, cold, from, x, z) is { } point && walk.TryStand(point.X, point.Z, point.Y, out _);
    }

    /// <summary>
    /// The length (X/Z) of the walker's path's first leg while it is on it, which for one off the mesh leads to the mesh; 0 past it or without a path.
    /// </summary>
    static float OffMeshLeg(in CharacterHot n, CharacterCold cold)
    {
        if (n.PathCursor != 0 || cold.Path.Length == 0) return 0;

        var first = cold.Path[0];
        return Vector2.Distance(new Vector2(cold.PathStart.X, cold.PathStart.Z), new Vector2(first.X, first.Z));
    }

    /// <summary>
    /// The walker's path's current point when the step to (<paramref name="x"/>, <paramref name="z"/>) comes nearer it than
    /// <paramref name="from"/>; null without a path or when the step does not.
    /// </summary>
    static Vector3? NearerPathPoint(in CharacterHot n, CharacterCold cold, Vector3 from, float x, float z)
    {
        if ((n.Flags & (ushort)MoveFlags.HasPath) == 0 || n.PathCursor >= cold.Path.Length) return null;

        var point = cold.Path[n.PathCursor];
        var aim = new Vector2(point.X, point.Z);
        return Vector2.Distance(new Vector2(x, z), aim) < Vector2.Distance(new Vector2(from.X, from.Z), aim) ? point : null;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is on the terrain itself (<see cref="OnTerrain"/>) where it is
    /// steeper than the navmesh's terrain slope limit (<see cref="Navigation.ZoneGeometryGatherer.TerrainSlopeDegrees"/>), measured
    /// <see cref="SlopeProbe"/> to each side.
    /// </summary>
    static bool OnSteepTerrain(IWalkability walk, Vector3 at)
    {
        if (!OnTerrain(walk, at)) return false;

        float dx = walk.TerrainHeight(at.X + SlopeProbe, at.Z) - walk.TerrainHeight(at.X - SlopeProbe, at.Z);
        float dz = walk.TerrainHeight(at.X, at.Z + SlopeProbe) - walk.TerrainHeight(at.X, at.Z - SlopeProbe);
        float rise = MathF.Sqrt(dx * dx + dz * dz) / (2 * SlopeProbe);
        return rise > SteepRise;
    }

    /// <summary>
    /// How far (units) a cut is tested over open ground (engine choice). A leg that climbs is tested whole for the stairs it may lead up, but over
    /// hills it can be thousands of units long, and one walker's step took up to 10 ms at such a corner.
    /// </summary>
    const float OpenGroundCut = 300;

    /// <summary>
    /// Whether a leg ends on open ground. One that ends on a stair or a floor is tested whole: from beside the foot of a long stair the way to its top
    /// runs over the ground for hundreds of units before it meets the stair's side.
    /// </summary>
    static bool LeadsToOpenGround(IWalkability walk, Vector3 end) =>
        walk.TryStand(end.X, end.Z, end.Y, out float y) && OnOpenGround(walk, end with { Y = y });

    /// <summary>
    /// Whether <paramref name="at"/> is on the terrain or the water over it, not on a floor, a stair or a ramp.
    /// </summary>
    static bool OnOpenGround(IWalkability walk, Vector3 at) =>
        OnTerrain(walk, at with { Y = at.Y <= WorldWater.Height + OnTerrainSlack ? MathF.Min(at.Y, walk.TerrainHeight(at.X, at.Z)) : at.Y });

    /// <summary>
    /// Whether a walker at <paramref name="from"/> can step straight toward <paramref name="to"/> for <paramref name="probe"/> units (at least
    /// <see cref="ArriveRadius"/>), its height carried on as each step's is: a corner is cut early only then (engine choice; Observed: zone 22.10, a
    /// walker beside a door stair's foot cut its corner up the stair's side and stood there), never onto another layer than the leg's own
    /// (<see cref="LeavesLeg"/>), and never across a wall (<see cref="CrossesWall"/>: off a ramp's side or through a thin wall's end, #1602).
    /// One <paramref name="held"/> (a step of it already refused) is tested every <see cref="HeldProbeStep"/> over the first
    /// <see cref="ArriveRadius"/>, as closely as it steps from a stand (engine choice, #4577: a follower stood with a gap in the mesh under half a
    /// unit wide before its feet, which the test at every unit missed: it left out the first two points of each new path, which led round the gap,
    /// and its first step landed in it, for good).
    /// Past <see cref="OpenGroundCut"/> the test ends on open ground, when the leg does too.
    /// </summary>
    static bool CanCut(IWalkability walk, Vector3 from, Vector3 to, bool held, float probe = ArriveRadius)
    {
        var leg = new Vector2(to.X - from.X, to.Z - from.Z);
        float length = leg.Length();
        if (length < 1e-3f) return true;

        float y = from.Y;
        float most = MathF.Min(length, MathF.Max(probe, ArriveRadius));
        // On a climbing leg, test walls at each step's carried surface height so walls underneath an elevated platform or stair do not
        // reject the cut (#2386).
        bool flat = MathF.Abs(to.Y - from.Y) <= CorridorSlack;
        if (flat && CrossesWall(walk, from, leg * (most / length))) return false;

        float px = from.X, pz = from.Z;
        bool? toGround = null;
        for (float d = held ? HeldProbeStep : 1; d <= most; d += held && d < ArriveRadius ? HeldProbeStep : 1)
        {
            float t = d / length;
            float x = from.X + leg.X * t, z = from.Z + leg.Y * t;
            if (!flat && CrossesWall(walk, new(px, y, pz), new(x - px, z - pz))) return false;
            if (!walk.TryStand(x, z, y, out y) || LeavesLeg(walk, x, z, y, float.Lerp(from.Y, to.Y, t))) return false;
            (px, pz) = (x, z);
            if (d >= OpenGroundCut && (toGround ??= LeadsToOpenGround(walk, to)) && OnOpenGround(walk, new(x, y, z))) return true;
        }

        if (!flat)
        {
            float t = most / length;
            float ex = from.X + leg.X * t, ez = from.Z + leg.Y * t;
            if ((ex - px) * (ex - px) + (ez - pz) * (ez - pz) > 1e-6f
                && CrossesWall(walk, new(px, y, pz), new(ex - px, ez - pz))) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the agent's velocity has carried it past a corner <paramref name="dist"/> away (<paramref name="to"/> it), within
    /// <see cref="ArriveRadius"/>: it turns at its acceleration, not at once, so such a corner is behind it and is not circled. Only while the
    /// velocity heads on toward the next point and the corner can be cut toward it (<see cref="Cuts"/>; engine choice, #1671: a stair's foot and
    /// first step behind a walker that came at them the other way were passed, and it ran on along the ground under the stair toward the point
    /// below its top, or, running fast, off the stair's side).
    /// </summary>
    static bool CarriedPast(IWalkability walk, in CharacterHot p, Vector2 to, float dist, Vector3 next, bool climbs, float pass,
        bool held)
    {
        if (dist > ArriveRadius || to.X * p.Velocity.X + to.Y * p.Velocity.Z >= 0) return false;

        var ahead = new Vector2(next.X - p.Position.X, next.Z - p.Position.Z);
        return ahead.X * p.Velocity.X + ahead.Y * p.Velocity.Z > 0 && Cuts(walk, p.Position, next, climbs, pass, held);
    }

    /// <summary>
    /// Whether a walker at <paramref name="at"/> on open ground stands past the corner it heads for, <paramref name="dist"/> away: within
    /// <paramref name="reach"/> of it (<see cref="OvershootReach"/>) and beyond the line through it square to the path's mean heading there (of the leg from
    /// <paramref name="before"/> and the leg on to <paramref name="next"/>). The original's agent passes a corner once its X/Z position has
    /// crossed the portal's line, at no radius and with no cut test (<c>FUN_140144330</c>, <b>Verified</b>, docs/game/pathfinding.md). Meitou's
    /// path keeps no portals, so that line stands in for the portal's (engine choice), and only where the walker, the corner and the next point
    /// are all on the terrain (<see cref="OnTerrain"/>): one layer lies there, so one past the line is through the portal, which one beside a
    /// stair's foot is not (#1671). Without it a corner whose cut is refused (<see cref="Cuts"/>) is passed only by touching it
    /// (<see cref="CornerReachOf"/>), which walkers held apart by their footprints cannot all do: two or three circled it for good (#3008). One
    /// farther than <see cref="ArriveRadius"/> past it, a fast runner that turned wide, also needs a clear way toward the next point
    /// (<see cref="CanCut"/>, up to <see cref="MaxMovedCut"/>: its path keeps no corridor to follow from there); it stopped, ran back to the corner
    /// and turned round again.
    /// </summary>
    static bool PastOnGround(IWalkability walk, Vector3 at, Vector3 before, Vector3 corner, Vector3 next, float dist, float reach,
        bool held)
    {
        if (dist > reach) return false;

        var into = new Vector2(corner.X - before.X, corner.Z - before.Z);
        var onward = new Vector2(next.X - corner.X, next.Z - corner.Z);
        if (into.LengthSquared() < 1e-6f || onward.LengthSquared() < 1e-6f) return false;

        var heading = Vector2.Normalize(into) + Vector2.Normalize(onward);
        if (Vector2.Dot(new Vector2(at.X - corner.X, at.Z - corner.Z), heading) <= 0) return false;
        if (!OnTerrain(walk, at) || !OnTerrain(walk, corner) || !OnTerrain(walk, next)) return false;

        return dist <= ArriveRadius || CanCut(walk, at, next, held, MaxMovedCut);
    }

    /// <summary>
    /// How far past a corner a walker of top speed <paramref name="maxSpeed"/> is still taken to have passed it (<see cref="PastOnGround"/>): the way
    /// it needs to stop, past <see cref="ArriveRadius"/>.
    /// </summary>
    static float OvershootReach(float maxSpeed, float acceleration) => ArriveRadius + maxSpeed * maxSpeed / (2 * acceleration);

    /// <summary>
    /// Where the leg to the walker's next path point starts: the point before it, or where the path was asked from
    /// (<see cref="CharacterCold.PathStart"/>).
    /// </summary>
    static Vector3 LegStart(in CharacterHot n, CharacterCold cold) => n.PathCursor > 0 ? cold.Path[n.PathCursor - 1] : cold.PathStart;

    /// <summary>
    /// Whether <paramref name="at"/> is on the terrain itself (within <see cref="OnTerrainSlack"/>), not on a building's floor, a stair or a
    /// walkway.
    /// </summary>
    internal static bool OnTerrain(IWalkability walk, Vector3 at) => MathF.Abs(at.Y - walk.TerrainHeight(at.X, at.Z)) <= OnTerrainSlack;

    /// <summary>
    /// Sets one that stands on a hill hidden inside a building on its floor (<see cref="WalkableSpots.HiddenHillFloor"/>). One that something else
    /// holds in its place (a bed, a cage, a carrier, a mod) stays there, and so does one knocked out or dead: the ragdoll has its place, and it gets
    /// up on the floor.
    /// </summary>
    static void SeatOnFloor(IWalkability walk, ref CharacterHot n, CharacterCold cold)
    {
        if (cold is not { InSomething: Locks.HeldState.None, CarriedBy.IsNone: true, Aboard: null, ModHold: null }) return;
        if (cold.Medical is { Incapacitated: true }) return;

        if (WalkableSpots.HiddenHillFloor(walk, n.Position) is { } floor) n.Position = n.Position with { Y = floor };
    }

    /// <summary>
    /// Whether a walker at <paramref name="from"/> may cut a corner toward <paramref name="next"/> (<see cref="CanCut"/>): tested for twice its
    /// <paramref name="pass"/> on a level leg, along the whole leg on one that <paramref name="climbs"/> or drops more than <see cref="CorridorSlack"/>
    /// (engine choice, #1671: from beside a stair's foot the first 17 units toward its top run on the ground beside the stair, where no layer lies
    /// at the leg's rise, and a fast walker passed the stair's first step there and ran on under the stair and the floor above). For a fast walker
    /// (above <see cref="StairTurnSpeed"/>), such a corner is also passed only within half <see cref="ArriveRadius"/>, so it brakes into a stair's
    /// foot (<see cref="CornerBrake"/>) rather than rounding it wide and off the stair's side; slower or crowded walkers test it out to
    /// <see cref="ArriveRadius"/> so push-out cannot trap them (#2386). One <paramref name="held"/> is tested more closely.
    /// </summary>
    static bool Cuts(IWalkability walk, Vector3 from, Vector3 next, bool climbs, float pass, bool held) =>
        CanCut(walk, from, next, held, climbs ? float.PositiveInfinity : 2 * pass);

    /// <summary>
    /// Whether a cut's step at (<paramref name="x"/>, <paramref name="z"/>), standing at <paramref name="y"/>, has left the leg it cuts along: off the
    /// leg's straight height <paramref name="along"/> by more than <see cref="CorridorSlack"/> while another layer is there at that height (engine
    /// choice, #1414: town guards cut a stair's foot across the ground beside it, walked on under the stair and into the storey below their upstairs
    /// goal before turning back). Terrain that bulges off the straight height has no such layer and is cut as before.
    /// </summary>
    static bool LeavesLeg(IWalkability walk, float x, float z, float y, float along)
    {
        if (MathF.Abs(y - along) <= CorridorSlack) return false;

        return walk.TryStand(x, z, along, out float own) && MathF.Abs(own - along) <= CorridorSlack && MathF.Abs(own - y) > CorridorSlack;
    }

    /// <summary>
    /// The height of the walker's navmesh path at (x, z): the leg to its next point, the point's height projected along it; null off a path or on its
    /// provisional part (engine choice: the walker's own height alone is held to <c>StandDrop</c>, and a 17-unit stair top below a floor's edge,
    /// which the mesh joins over a slope of ~2 units, stopped walkers there, Observed: Ancient Lab with TwoStorey, zone 28.60).
    /// </summary>
    static float? CorridorHeight(in CharacterHot n, CharacterCold cold, float x, float z)
    {
        if (((MoveFlags)n.Flags & MoveFlags.HasPath) == 0 || n.PathCursor >= cold.Path.Length || n.PathCursor >= cold.PathExact)
            return null;

        var b = cold.Path[n.PathCursor];
        if (n.PathCursor == 0) return b.Y;

        var a = cold.Path[n.PathCursor - 1];
        var leg = new Vector2(b.X - a.X, b.Z - a.Z);
        float length2 = leg.LengthSquared();
        float t = length2 < 1e-6f ? 1 : Math.Clamp(((x - a.X) * leg.X + (z - a.Z) * leg.Y) / length2, 0, 1);
        return a.Y + (b.Y - a.Y) * t;
    }

    /// <summary>
    /// The nav agent's braking for the corner it heads for (<b>Verified</b>, <c>FUN_140147fd0</c> with the corner from <c>FUN_140146a60</c>;
    /// docs/game/pathfinding.md): once the tested point along its heading is within its stopping distance (<see cref="CornerMargin"/> added), its
    /// wanted speed drops to sqrt(2 a <see cref="CornerLength"/> |sin θ|), θ between its velocity and the way to that point; when even the wanted
    /// speed fits under that, it steers square across its velocity toward the point's side at that speed. The tested point is the one past the
    /// corner (engine reading, #429): tested against the corner itself, every head-on approach braked toward a stop.
    /// </summary>
    static (Vector2 Dir, float Desired) CornerBrake(Vector3 moving, Vector2 tested, Vector2 dir, float desired, float acceleration)
    {
        var velocity = new Vector2(moving.X, moving.Z);
        float speed = velocity.Length();
        float length = tested.Length();
        if (speed <= 1e-4f || length <= 1e-4f) return (dir, desired);

        var heading = velocity / speed;
        if (Vector2.Dot(tested, heading) - CornerMargin >= speed * speed / (2 * acceleration)) return (dir, desired);

        var across = new Vector2(heading.Y, -heading.X);
        float lateral = Vector2.Dot(across, tested / length);
        float limit = 2 * acceleration * CornerLength * MathF.Abs(lateral);
        if (desired * desired <= limit) return (lateral < 0 ? -across : across, desired);

        return (dir, MathF.Sqrt(limit));
    }

    /// <summary>
    /// The point <see cref="CornerBrake"/> tests, as the way to it from the walker: the one past the corner (#429), or the corner itself where the
    /// path turns back there by more than a right angle (the past point behind the walker: steered square across toward it, the walker zigzagged
    /// short of a ramp's top landing, #1570); none where the past point lies back at the walker (<see cref="TurnsAhead"/>).
    /// </summary>
    static Vector2? CornerTested(in CharacterHot p, Vector2 to, float dist, Vector3 next)
    {
        var past = PastCorner(p, next);
        if (Vector2.Dot(past, to) < 0) return to;

        return TurnsAhead(past, dist) ? past : null;
    }

    /// <summary>
    /// The way from the walker to the point past the corner it heads for.
    /// </summary>
    static Vector2 PastCorner(in CharacterHot p, Vector3 past) => new(past.X - p.Position.X, past.Z - p.Position.Z);

    /// <summary>
    /// Whether the point past the corner lies ahead of the walker for <see cref="CornerBrake"/> to test: one nearer than the corner, or within
    /// <see cref="ArriveRadius"/>, lies back at the walker (a path doubling back to its feet, #1387), and steering square across toward it circles
    /// it for good (engine choice; the original's corner is an end of the first portal the agent has not crossed, <c>FUN_140144330</c>).
    /// </summary>
    static bool TurnsAhead(Vector2 past, float dist)
    {
        float length2 = past.LengthSquared();
        return length2 >= dist * dist && length2 > ArriveRadius * ArriveRadius;
    }

    /// <summary>
    /// How near a walker comes to a corner it may not cut (<see cref="Cuts"/>) before it turns for the next waypoint: <see cref="CornerReach"/>,
    /// but where the next leg <paramref name="climbs"/> or drops, half its step of this tick, <see cref="StairCornerReach"/> at least and
    /// <see cref="CornerReach"/> at most, so it cannot step past the corner without passing it. The path's corner at a stair's foot lies on the
    /// edge the stair is entered by, and a walker turning from beside it crosses that edge's line past its end (engine choice; <b>Observed</b>,
    /// #2202's load order, Sho-Battai's Storm House: turning 1.8 from the corner 4 before the stair's first step, a walker met the stair's side
    /// 0.04 past the foot, slid along it on the floor and stood under its goal on the roof).
    /// </summary>
    static float CornerReachOf(in CharacterHot p, bool climbs, float dt)
    {
        if (!climbs) return CornerReach;

        float step = MathF.Sqrt(p.Velocity.X * p.Velocity.X + p.Velocity.Z * p.Velocity.Z) * dt;
        return Math.Clamp(step * 0.5f, StairCornerReach, CornerReach);
    }

    /// <summary>
    /// Whether a path point lies at the walker's feet: within <see cref="CornerReach"/> on the ground plane and <see cref="CorridorSlack"/> in
    /// height. The waypoint before such a point is passed, not walked to and back (engine choice, #1387).
    /// </summary>
    static bool AtFeet(Vector3 at, Vector3 point)
    {
        var flat = new Vector2(point.X - at.X, point.Z - at.Z);
        return flat.LengthSquared() <= CornerReach * CornerReach && MathF.Abs(point.Y - at.Y) <= CorridorSlack;
    }

    /// <summary>
    /// The factor on a character's step time: <see cref="OffViewTime"/> out of view (<see cref="MedicalClock.InView"/>, so never for one immune to
    /// off-screen mode: the player's characters, NPCs fighting one of them, a campaign leader); 1 in a world never told a camera. The flag is the
    /// one the frame's update pass set (<see cref="BodySystem.InViewThisFrame"/>), so the movement and the animation agree; asked anew for a
    /// character the pass did not see.
    /// </summary>
    internal static float OffViewTimeFactor(World world, int slot, CharacterCold cold, Vector3 at)
    {
        if (world.View is null) return 1;

        int generation = world.Characters.Previous[slot].Generation;
        bool inView = world.SystemOf<BodySystem>()?.InViewThisFrame(slot, generation) ?? MedicalClock.InView(world, slot, cold, at);
        return inView ? 1 : OffViewTime;
    }

    /// <summary>
    /// The solid radius of a body: <see cref="BodyShare"/> of its footprint (a human's when it has no race data).
    /// </summary>
    static float BodyRadius(CharacterCold cold) => BodyShare * Footprint(cold);

    /// <summary>
    /// A body's radius, its footprint (a human's when it has no race data) times its size k: the original's <c>getRadius</c>, which its
    /// avoidance circle takes (docs/game/pathfinding.md "Bodies in the way"), so a young Bonedog counts less than its race's 10.
    /// </summary>
    static float Footprint(CharacterCold? cold) =>
        (cold?.FootprintRadius > 0 ? cold.FootprintRadius : CombatTuning.DefaultFootprint) * (cold?.Medical?.ScaleK ?? 1);

    /// <summary>
    /// How far a character stepped to <paramref name="at"/> is put out of the standing bodies among its separation neighbours (partition-safe: the
    /// last tick's state of the others): half of each overlap with the other's last position, all of it against one held in a bed or cage, averaged
    /// over the bodies it overlaps (a sum overshoots in a packed crowd and the whole crowd shakes). Lying, sitting and carried bodies are not in the
    /// way (a walker only steers past a sitter, so a ring of sitters cannot wall it in), and a carried or bedded one is not moved. Not where the
    /// other's velocity takes it: in a jam that is where it wants to go, not where it gets to. <paramref name="walker"/>: it walks a path out of
    /// a fight (<see cref="InTheWay"/>).
    /// </summary>
    static Vector2 Contact(World world, int self, CharacterCold cold, ref SeparationState near, Vector2 at, bool walker)
    {
        if (!cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None || cold.ModHold is not null || cold.Aboard is not null)
            return Vector2.Zero;

        var table = world.Characters;
        var all = table.Previous;
        float mine = BodyRadius(cold);
        var shove = Vector2.Zero;
        int contacts = 0;

        for (int k = 0; k < near.Count; k++)
        {
            int other = near.Near[k];
            if (table.Cold(other) is not { } them || them.Medical is { Incapacitated: true }) continue;

            ref readonly var o = ref all[other];
            if (!InTheWay(o, them, walker)) continue;

            var d = at - new Vector2(o.Position.X, o.Position.Z);
            float len = d.Length(), reach = mine + BodyRadius(them);
            if (len >= reach) continue;

            var normal = len > 1e-4f ? d / len : self < other ? Vector2.UnitX : -Vector2.UnitX;
            shove += normal * ((reach - len) * (them.InSomething != Locks.HeldState.None ? 1 : 0.5f));
            contacts++;
        }

        return contacts > 1 ? shove / contacts : shove;
    }

    /// <summary>
    /// The velocity a character steps by without the part of it into a standing body it already touches (engine choice), so the ranks behind a
    /// blocked one do not press it into those in front and a crowd does not squash; what is left slides it round them. The bodies counted are
    /// <see cref="Contact"/>'s. A <paramref name="walker"/> blocked by one body head-on keeps at least <see cref="HeadOnSlide"/> of its drive along
    /// that body's edge.
    /// </summary>
    static Vector2 Blocked(World world, CharacterCold cold, ref SeparationState near, Vector2 at, Vector2 drive, bool walker)
    {
        if (drive == Vector2.Zero || !cold.CarriedBy.IsNone || cold.ModHold is not null || cold.Aboard is not null) return drive;

        var table = world.Characters;
        var all = table.Previous;
        float mine = BodyRadius(cold);
        var wanted = drive;
        int blocking = 0;

        for (int k = 0; k < near.Count; k++)
        {
            int other = near.Near[k];
            if (table.Cold(other) is not { } them || them.Medical is { Incapacitated: true }) continue;

            ref readonly var o = ref all[other];
            if (!InTheWay(o, them, walker)) continue;

            var d = at - new Vector2(o.Position.X, o.Position.Z);
            float len = d.Length();
            if (len >= mine + BodyRadius(them) || len < 1e-4f) continue;

            var normal = d / len;
            float into = -Vector2.Dot(drive, normal);
            if (into <= 0) continue;

            drive += normal * into;
            blocking++;
        }

        return blocking == 1 && walker ? HeadOn(wanted, drive) : drive;
    }

    /// <summary>
    /// The drive left to a walker blocked by one body (<see cref="Blocked"/>), kept at <see cref="HeadOnSlide"/> of the <paramref name="wanted"/>
    /// one at least, on the side it has (a quarter turn when it has none). Head-on nothing is left along the body's edge to slide it round, so
    /// without this it could stand behind one standing on its line for good.
    /// </summary>
    static Vector2 HeadOn(Vector2 wanted, Vector2 rest)
    {
        float least = HeadOnSlide * wanted.Length();
        if (rest.LengthSquared() >= least * least) return rest;

        var side = rest.LengthSquared() > 1e-8f ? Vector2.Normalize(rest) : Vector2.Normalize(new Vector2(-wanted.Y, wanted.X));
        return side * least;
    }

    /// <summary>
    /// Whether the standing body of <paramref name="them"/> is in a stepping character's way (<see cref="Contact"/>, <see cref="Blocked"/>): not a
    /// sitter's, and for a <paramref name="walker"/> (on a path, out of a fight) not that of another one walking its own path out of a fight. The
    /// original's walkers only push each other apart (docs/game/pathfinding.md "Bodies in the way"); solid to each other, two columns meeting on
    /// a stair stood still and a carrier among them made a unit a second (#1024).
    /// </summary>
    static bool InTheWay(in CharacterHot o, CharacterCold them, bool walker) =>
        !Seated(o, them) && !(walker && !them.InCombat && ((MoveFlags)o.Flags & MoveFlags.HasPath) != 0);

    /// <summary>
    /// Whether another standing character's footprint covers <paramref name="goal"/> (last tick's positions).
    /// </summary>
    static bool GoalOccupied(World world, int self, Vector3 goal)
    {
        var state = new OccupiedState { Table = world.Characters, Self = self, Goal = new Vector2(goal.X, goal.Z), GoalY = goal.Y };
        world.Grid.Query(goal.X, goal.Z, 30, ref state, CoversGoal);
        return state.Found;
    }

    /// <summary>
    /// One character near the goal (<see cref="GoalOccupied"/>): a standing one whose footprint covers it.
    /// </summary>
    static void CoversGoal(int other, ref OccupiedState s)
    {
        if (s.Found || other == s.Self || !s.Table.Previous[other].Alive || s.Table.Cold(other) is not { CarriedBy.IsNone: true } c
            || c.Medical is { Incapacitated: true })
        {
            return;
        }

        var at = s.Table.Previous[other].Position;
        if (MathF.Abs(at.Y - s.GoalY) >= CombatSteering.FlockHeight) return;

        float r = CombatTuning.Footprint(c);
        if (Vector2.DistanceSquared(new Vector2(at.X, at.Z), s.Goal) < r * r) s.Found = true;
    }

    /// <summary>
    /// Sitting (resting, on a chair or the floor, or on a seat it uses) with no path to follow: the original does not push sitters (Observed in
    /// play).
    /// </summary>
    static bool Seated(in CharacterHot h, CharacterCold c) => ((MoveFlags)h.Flags & MoveFlags.HasPath) == 0
        && (h.Task == (byte)CharacterTask.Rest
            || h.Task == (byte)CharacterTask.Operate && c.Running is { Implicit: true, Row: TaskType.SitAround } run
            && run.Runs(CharacterTask.Operate));

    /// <summary>
    /// The way to the target a fighter in its footwork faces (<see cref="CharacterCold.FaceSlot"/>, the last tick's place), or null.
    /// </summary>
    static Vector2? FaceOf(ReadOnlySpan<CharacterHot> prev, in CharacterHot n, CharacterCold cold)
    {
        int t = cold.FaceSlot;
        if (t < 0 || t >= prev.Length || !prev[t].Alive || n.Task != (byte)CharacterTask.Attack || !cold.InCombat || cold.CombatRunning
            || cold.Steer is { ChaseTarget: >= 0 })
        {
            return null;
        }

        var d = new Vector2(prev[t].Position.X - n.Position.X, prev[t].Position.Z - n.Position.Z);
        return d.LengthSquared() > 1e-4f ? Vector2.Normalize(d) : null;
    }

    #endregion
}