using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The owner of order 207 Escape cage, the player's Escape (docs/game/ai-tasks.md "Order givers", <b>Verified</b>): the caged character's menu verb
/// and the Alt quick click on a cage holding one of the player's (<c>FUN_1407fc6e0</c>) give it through <c>FUN_1407fa650</c> → <c>FUN_1407f9e20</c>
/// to every selected character, its queue cleared. Its act-out is <c>Task_GetOutOfCage</c>'s leave with the escape flag
/// (<see cref="FixtureRegistry.GetOut"/>), which ends at once. Row 207's list A <c>!79</c> makes it done for a character in no cage, and its list B
/// <c>!54</c> holds it while the cage is locked. The steps that give <c>!54</c> (<see cref="LockStep"/>) are 78 Unlocking door, a prisoner's row too,
/// on a cage that is the character's (#3477), 285 Cutting lock and 76 Lockpicking: it works the lock from inside, then leaves (#3631).
/// Stateless: one instance serves every world.
/// </summary>
internal sealed class CageEscape : IOrderOwner
{
    /// <summary>
    /// The one instance (<see cref="World.OrderOwnerOf"/>).
    /// </summary>
    public static CageEscape Instance { get; } = new();

    /// <summary>
    /// The order on the character in <paramref name="slot"/> itself.
    /// </summary>
    public static OrderEntry Order(World world, int slot) => new(TaskType.GetOutOfCageEscape, Instance) { Target = world.Characters.IdOf(slot) };

    /// <summary>
    /// Gone for a character in no cage (list A <c>!79</c> holds); blocked while its cage's lock keeps it in (list B <c>!54</c>,
    /// <see cref="FixtureRegistry.LocksIn"/>) and no step opens it, with that state's failure line; else it runs.
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var cold = world.Characters.Cold(slot)!;
        if (cold is not { InSomething: HeldState.Imprisoned, InWhat: { } cage }) return OrderCheck.Gone;
        if (world.Fixtures.Find(cage) is { } held && FixtureRegistry.LocksIn(world, held, cold) && LockStep(world, cold, held) is null)
            return OrderCheck.Blocked(Production.JobStuck.StateLine(StateType.IsDoorLocked));

        return OrderCheck.Run;
    }

    /// <summary>
    /// The step that opens the locked <paramref name="cage"/> from inside; null when none can run. 78 Unlocking door for a cage of the prisoner's own
    /// (<see cref="LockSystem.UnlocksOwnCage"/>), which a pole's chained repertoire lacks. Else, in every repertoire, 285 Cutting lock with a tool
    /// (122) before 76 Lockpicking with the skill (166), the higher desire first (1.0 and 0.1), both with an arm that works (38). These two are
    /// restricted providers, offered to a player's character because the plan is an order's (<c>FUN_140510920</c>, <b>Verified</b>).
    /// </summary>
    static TaskType? LockStep(World world, CharacterCold cold, Fixture cage)
    {
        if (LockSystem.UnlocksOwnCage(world, cold, cage)) return TaskType.UnlockDoor;
        if (!Lockpicking.CanWork(cold) || cage.Lock is not { } held) return null;
        if (Lockpicking.BestTool(cold) is not null) return TaskType.CutLock;

        return world.SystemOf<LockSystem>()?.Picking.Allowed(cold, held.Level) == true ? TaskType.PickLock : null;
    }

    /// <summary>
    /// The order goes on after its work on the lock (78, 285 or 76), a step of its plan, until the character is out.
    /// </summary>
    bool IOrderOwner.Repeats(World world, int slot, OrderEntry order) => world.Characters.Cold(slot)!.IsImprisoned;

    /// <summary>
    /// In a cage that locks it in, the work on its lock where it stands (<see cref="LockStep"/>). Else the leave: out of the cage at its
    /// exit spot with the escape flag, a pick of its lock dropped; the task the character was on ends, as the order's new task replaces it and ends
    /// at once. Nothing runs after it, so the order leaves the queue.
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        var cold = world.Characters.Cold(slot)!;
        if (cold.InWhat is { } cage && world.Fixtures.Find(cage) is { } held && FixtureRegistry.LocksIn(world, held, cold))
        {
            if (LockStep(world, cold, held) is not { } step) return;

            object? tools = step == TaskType.CutLock ? LockForce.Tools : null;
            TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Idle, step, TaskSource.Order) { Site = held.Id, Detail = tools });
            return;
        }

        if (world.Fixtures.GetOut(world, world.Characters.IdOf(slot), world.SystemOf<CrimeSystem>())) world.Characters.Cold(slot)!.PickingLock = null;
        TaskStart.End(world, slot, TaskEnd.Stopped);
    }
}
