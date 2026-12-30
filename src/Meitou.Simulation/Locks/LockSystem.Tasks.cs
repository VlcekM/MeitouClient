using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The lock system's task starts (docs/simulation.md "Task starts"): each order (and a warden's round) starts through <see cref="TaskStart.Start"/>
/// with its row, which the lock system handles whatever the walk that acts it out: pick lock 76, unlock / cut / break shackles 201 / 185 / 186
/// (putting shackles on, an engine stand-in for the original's inventory drag, has no row: <see cref="TaskType.None"/>), set free 110, get in 107,
/// open / close door 72 / 73, lock / unlock door 77 / 140 (a cage 78), cut / break lock 285 / 286, smash 226; a round (a warden goal's act-out, a gate guard's
/// door work) runs release 110, lock 77 or unlock 78.
/// </summary>
public sealed partial class LockSystem : ITaskOwner, ITaskHandler, IOrderOwner
{
    /// <summary>
    /// The rows the lock system handles.
    /// </summary>
    static readonly TaskType[] Rows =
    [
        TaskType.PickLock, TaskType.PickLockOnShackles, TaskType.CutShackles, TaskType.BruteForceShackles, TaskType.None, TaskType.ReleasePrisoner,
                TaskType.UseCage,
        TaskType.OpenDoor, TaskType.CloseDoor, TaskType.LockDoor, TaskType.UnlockDoor, TaskType.UnlockDoorPlayerOrder, TaskType.CutLock,
                TaskType.BruteForceLock,
        TaskType.BashDoorPlayerOrder,
    ];

    /// <summary>
    /// Registers the lock system's rows.
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        foreach (var row in Rows) tasks.Register(row, this);
    }

    /// <summary>
    /// Whether the row is a lock order's (<see cref="World.CanOrder(TaskType, CharacterId, CharacterId, string?, System.Numerics.Vector3)"/>).
    /// </summary>
    internal static bool OwnsRow(TaskType row) => row != TaskType.None && Array.IndexOf(Rows, row) >= 0;

    /// <summary>
    /// The row of a shackle job.
    /// </summary>
    static TaskType RowOf(ShackleWork work) => work switch
    {
        ShackleWork.Pick => TaskType.PickLockOnShackles,
        ShackleWork.Cut => TaskType.CutShackles,
        ShackleWork.Break => TaskType.BruteForceShackles,
        _ => TaskType.None,
    };

    /// <summary>
    /// The row of a lock forced by <paramref name="force"/>.
    /// </summary>
    static TaskType RowOf(LockForce force) => force switch
    {
        LockForce.Tools => TaskType.CutLock,
        LockForce.Strength => TaskType.BruteForceLock,
        _ => TaskType.BashDoorPlayerOrder,
    };

    /// <summary>
    /// Gives the character a lock order's work (<see cref="PlayerOrders.Give"/>), which starts through <see cref="TaskStart.Start"/> as the act-out
    /// <paramref name="task"/>; false (and nothing given) when it cannot run (the row is not the character's): the order's picker then tries the next
    /// character. <paramref name="point"/> is the order's <see cref="OrderEntry.TaskPoint"/>.
    /// </summary>
    bool StartWork(World world, int slot, CharacterTask task, TaskType row, string? site, CharacterId? target = null, object? detail = null,
            bool queued = false, Vector3 point = default)
    {
        var order = WorkOrder(task, row, site, target, detail, point);
        if (!PlayerOrders.CanRun(world, slot, order).CanRun) return false;
        PlayerOrders.Give(world, slot, order, queued);
        return true;
    }

    /// <summary>
    /// Gives the character a lock order's work whether or not it can run yet (<see cref="PlayerOrders.Give"/>: it waits queued until it can), as the
    /// original's giver does.
    /// </summary>
    void GiveWork(World world, int slot, CharacterTask task, TaskType row, string? site, bool queued, Vector3 point) =>
        PlayerOrders.Give(world, slot, WorkOrder(task, row, site, null, null, point), queued);

    /// <summary>
    /// A lock order's entry: its row, fixture or character, act-out and the work's parameter, and its <see cref="OrderEntry.TaskPoint"/>.
    /// </summary>
    OrderEntry WorkOrder(CharacterTask task, TaskType row, string? site, CharacterId? target, object? detail, Vector3 point) => new(row, this)
    {
        Site = site, Target = target ?? CharacterId.None, Detail = new LockWork(task, detail), TaskPoint = point,
    };

    /// <summary>
    /// Lock work done where the character stands (<see cref="CharacterTask.Idle"/>: a prisoner on its own cage or shackles, a worker at its lock) is
    /// done once the character holds no work; a walk once it ended.
    /// </summary>
    bool ITaskHandler.Done(World world, int slot, CharacterTask task)
    {
        var table = world.Characters;
        if (table.Next[slot].Task != (byte)task) return true;
        if (task != CharacterTask.Idle) return false;
        var c = table.Cold(slot)!;
        return c is { PickingLock: null, Shackles: null, ForcingLock: null, DoorJob: null, DoorWalk: null, Freeing.IsNone: true, EnteringCage: null,
                BashOrdered: false };
    }

    /// <summary>
    /// A lock order's worker reached its work (serial): it stands and works where it stands, so its order's provenance now runs
    /// <see cref="CharacterTask.Idle"/>. The next start then ends the work through this handler (a move order given at the cage is no longer stopped
    /// by the work's own walk check), and the order queue sees it run until it is <see cref="ITaskHandler.Done"/>.
    /// </summary>
    static void AtWork(World world, int slot)
    {
        TaskStart.Stand(world.Characters, slot);
        var c = world.Characters.Cold(slot)!;
        if (c.Running is { Source: TaskSource.Order, Task: CharacterTask.GoTo } run
                && Array.IndexOf(Rows, run.Row) >= 0) c.Running = run with { Task = CharacterTask.Idle };
    }

    /// <summary>
    /// A lock order's act-out and the work's own parameters (<see cref="TaskRequest.Detail"/>).
    /// </summary>
    sealed record LockWork(CharacterTask Task, object? Detail);

    /// <summary>
    /// Saved: 1 a walk to the work, 2 in place (kind 0, the original's, is a walk). The work's parameter is the row's own: a shackle job and a forced
    /// lock are told by their rows (RowOf).
    /// </summary>
    int IOrderOwner.SaveKind(OrderEntry order) =>
        order.Detail is LockWork { Task: CharacterTask.GoTo or CharacterTask.Idle, Detail: null or ShackleWork or LockForce } work
                ? work.Task == CharacterTask.Idle ? 2 : 1 : -1;

    /// <summary>
    /// The order detail of a saved kind: in place or a walk, with the work its row names.
    /// </summary>
    object? IOrderOwner.LoadDetail(World world, CharacterId self, TaskType row, int kind, CharacterId target) =>
        new LockWork(kind == 2 ? CharacterTask.Idle : CharacterTask.GoTo, row switch
        {
            TaskType.PickLockOnShackles => ShackleWork.Pick,
            TaskType.CutShackles => ShackleWork.Cut,
            TaskType.BruteForceShackles => ShackleWork.Break,
            TaskType.CutLock => LockForce.Tools,
            TaskType.BruteForceLock => LockForce.Strength,
            TaskType.BashDoorPlayerOrder => LockForce.Smash,
            _ => null,
        });

    /// <summary>
    /// A lock order (the pickers choose who gets it from the conditions of the moment): a character's that is awake, not carried and free, or caged
    /// and working where it stands (its own cage or shackles, or another's in its reach); its fixture or character still there (else it is gone,
    /// <see cref="OrderVerdict.Gone"/>). What else the work needs is tested where it is done (the worker gives up there). The walk to a door
    /// (<see cref="StartDoor"/>) is anyone's, as the original's door tasks are (the walker's own <see cref="CharacterCold.DoorWalk"/>).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        var c = table.Cold(slot)!;
        if (order.Site is { } site && world.Fixtures.Find(site) is null || !order.Target.IsNone && !table.TryResolveNext(order.Target, out _))
            return OrderCheck.Gone;
        bool inPlace = ((LockWork)order.Detail!).Task == CharacterTask.Idle;
        return c.Medical is not { Incapacitated: true } && c.CarriedBy.IsNone && (inPlace || !c.IsImprisoned) ? OrderCheck.Run : OrderCheck.Blocked();
    }

    /// <summary>
    /// Starts the order's lock work.
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        var work = (LockWork)order.Detail!;
        TaskStart.Start(world, slot,
                new TaskRequest(work.Task, order.Row, TaskSource.Order) { Site = order.Site, Target = order.Target, Detail = work.Detail });
    }

    /// <summary>
    /// Starts a lock task: a round's next target, or the work its request names.
    /// </summary>
    void ITaskHandler.Start(World world, int slot, in TaskRequest request)
    {
        var table = world.Characters;
        var c = table.Cold(slot)!;
        if (request.Detail is Round round)
        {
            StartRound(world, slot, round, world.Fixtures.Find(request.Site!)!);
            return;
        }

        switch (request.Row)
        {
            case TaskType.PickLock or TaskType.OpenDoor
                    or TaskType.CloseDoor when world.Fixtures.Find(request.Site!) is { Kind: FixtureKind.Door } door:
                StartDoor(world, slot, door, request.Row == TaskType.PickLock);
                break;
            case TaskType.PickLock when world.Fixtures.Find(request.Site!) is { Kind: FixtureKind.Cage } cage:
                c.PickingLock = cage.Id;
                c.Shackles = null;
                c.DoorJob = null;
                if (!c.IsImprisoned) MovementSystem.GoToFloor(world, slot, cage.Position, MoveStart.Start(c));   // the cage's floor, not the one under it (#432)

                break;
            case TaskType.PickLock:
                // Another faction's locked container, with Alt (the original's FUN_1407fc6e0).
                var container = world.Fixtures.Find(request.Site!)!;
                c.Shackles = null;
                c.PickingLock = container.Id;
                MovementSystem.GoToFloor(world, slot, LockPoint(world, container, table.Next[slot].Position), MoveStart.Start(c));
                break;
            case TaskType.PickLockOnShackles or TaskType.CutShackles or TaskType.BruteForceShackles or TaskType.None:
                c.PickingLock = null;
                c.Shackles = new ShackleJob(request.Target, (ShackleWork)request.Detail!);
                if (c.IsImprisoned) break;   // a prisoner works where it stands
                // isAtLocation asks for one that is not moving (docs/game/locks.md)
                if (request.Target == table.IdOf(slot)) TaskStart.Stand(table, slot);
                else if (table.TryResolveNext(request.Target, out int w))
                    MovementSystem.GoToAt(table, slot, MovementSystem.FloorApproach(world, table.Next[w].Position), MoveStart.Start(c));
                break;
            case TaskType.ReleasePrisoner:
                ClearWork(c);
                c.Freeing = request.Target;
                MovementSystem.GoToFloor(world, slot, world.Fixtures.Find(request.Site!)!.Position, MoveStart.Start(c));
                break;
            case TaskType.UseCage:
                ClearWork(c);
                c.EnteringCage = request.Site;
                MovementSystem.GoToFloor(world, slot, world.Fixtures.Find(request.Site!)!.Position, MoveStart.Start(c));
                break;
            case TaskType.LockDoor or TaskType.UnlockDoor or TaskType.UnlockDoorPlayerOrder:
                StartDoorLock(world, slot, world.Fixtures.Find(request.Site!)!, request.Row == TaskType.LockDoor);
                break;
            case TaskType.CutLock or TaskType.BruteForceLock or TaskType.BashDoorPlayerOrder:
                StartForce(world, slot, world.Fixtures.Find(request.Site!)!, (LockForce)request.Detail!);
                break;
        }
    }

    /// <summary>
    /// Lock work another task replaces or the Stop order ends lets go of its lock, shackles, door, prisoner or cage (a gate guard's round ends by
    /// itself once its worker is on another task, a warden goal's with its goal).
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason)
    {
        var table = world.Characters;
        var c = table.Cold(slot)!;
        if (c.Running is { Source: TaskSource.Npc }) return;
        ClearWork(c);
        if (c.BashOrdered) (c.Bashing, c.BashOrdered) = (null, false);
        c.DoorWalk = null;
    }

    /// <summary>
    /// The walk to a door: opened or closed when reached (72 / 73), or its lock picked (76); another faction's locked door without Alt is only walked
    /// to, unless it lets the walker's faction through (<see cref="Player.PlayerRoster.MayPassDoor"/>).
    /// </summary>
    static void StartDoor(World world, int slot, Fixture door, bool pick)
    {
        var table = world.Characters;
        var walker = table.Cold(slot)!;
        var (at, _) = WorkSpot(world, door, Flat(table.Next[slot].Position));
        walker.Shackles = null;
        walker.PickingLock = null;
        walker.DoorJob = null;
        walker.DoorWalk = null;
        if (door.DoorBroken) return;
        if (door.Lock is { EffectivelyLocked: true } && door.Motion == DoorMotion.Closed && !world.Players.SideOwns(walker, door.Owner)
            && (pick || !world.Players.MayPassDoor(world, door, walker.Faction)))
        {
            if (pick) walker.PickingLock = door.Id;
        }
        else walker.DoorWalk = door.Id;
        MovementSystem.GoToFloor(world, slot, WorkPoint(world, door, at), MoveStart.Start(walker));
    }

    /// <summary>
    /// The walk to one of the player's doors or cages to lock (77) or unlock (140, a cage 78) it; a prisoner unlocks its cage where it stands.
    /// </summary>
    static void StartDoorLock(World world, int slot, Fixture door, bool locking)
    {
        var table = world.Characters;
        var walker = table.Cold(slot)!;
        var (at, _) = WorkSpot(world, door, Flat(table.Next[slot].Position));
        ClearWork(walker);
        DropDoorWay(ref table.Next[slot], walker);
        walker.Bashing = null;
        walker.BashOrdered = false;
        walker.DoorWalk = null;
        walker.DoorJob = new DoorLockJob(door.Id, locking);
        if (!walker.IsImprisoned) MovementSystem.GoToFloor(world, slot, WorkPoint(world, door, at), MoveStart.Start(walker));
    }

    /// <summary>
    /// The walk to a lock to cut (285) or break (286) it, or to a door to smash (226); a prisoner works its cage's lock where it stands.
    /// </summary>
    static void StartForce(World world, int slot, Fixture fixture, LockForce force)
    {
        var table = world.Characters;
        var walker = table.Cold(slot)!;
        var at = force == LockForce.Smash ? StandSpot(fixture, world.Fixtures.DoorSpotOf(fixture)!.Value)
                : WorkSpot(world, fixture, Flat(table.Next[slot].Position)).At;
        walker.PickingLock = null;
        walker.Shackles = null;
        walker.ForcingLock = null;
        walker.DoorJob = null;
        DropDoorWay(ref table.Next[slot], walker);
        walker.Bashing = null;
        walker.BashOrdered = false;
        walker.DoorWalk = null;
        if (force == LockForce.Smash) (walker.Bashing, walker.BashOrdered, walker.BashTime) = (fixture.Id, true, 0);
        else (walker.ForcingLock, walker.Force) = (fixture.Id, force);

        if (walker.IsImprisoned) return;
        var goal = fixture.Kind == FixtureKind.Container ? LockPoint(world, fixture, table.Next[slot].Position) : WorkPoint(world, fixture, at);
        MovementSystem.GoToFloor(world, slot, goal, MoveStart.Start(walker));
    }

    /// <summary>
    /// Where a walk from <paramref name="from"/> to the lock of <paramref name="container"/> ends: where a walk to open it does
    /// (<see cref="Items.ContainerAccess.WalkSpot"/>), so on its own floor under a gallery (#4416), when its lock is well in reach there
    /// (<see cref="WorkSpot"/>, less half the slack: a walk can end a step short); else its position.
    /// </summary>
    static Vector3 LockPoint(World world, Fixture container, Vector3 from)
    {
        if (Items.ContainerAccess.WalkSpot(world, container.Id, from) is not { } spot) return container.Position;

        var (at, reach) = WorkSpot(world, container, Flat(spot));
        return Vector2.Distance(Flat(spot), at) <= reach - Reach / 2 ? spot : container.Position;
    }
}