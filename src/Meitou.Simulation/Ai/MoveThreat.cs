using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The run under threat of the walks the original's move helper drives (<c>FUN_1405c68a0</c>, docs/game/pathfinding.md "Running after a moving
/// target"). Each update the helper applies the mover's own mode, then mode 2 while its threat test holds, for a character of any faction;
/// the mover's own mode is not written, so the walker is back in it once the test fails.
/// </summary>
internal static class MoveThreat
{
    /// <summary>
    /// Whether the walker on task <paramref name="task"/> runs this tick: its walk is the helper's (<see cref="Drives"/>) and the test holds
    /// (<see cref="Holds"/>). Any thread, own slot.
    /// </summary>
    public static bool Runs(World world, int slot, byte task, CharacterCold cold) => Drives(task, cold) && Holds(world, slot, cold);

    /// <summary>
    /// The helper's test (<b>Verified</b>, decompile): the sensed others' aggression (<see cref="Perception.SenseBlock.Aggression"/>, AI
    /// <c>+0xb8</c>), its own goal's (<see cref="TaskAggression.OfGoal"/>, status <c>+0xac</c>) or the threat to its faction
    /// (<see cref="Perception.SenseBlock.ThreatToAllies"/>, AI <c>+0xb4</c>) is above 0.
    /// </summary>
    static bool Holds(World world, int slot, CharacterCold cold)
    {
        if (TaskAggression.OfGoal(cold) > 0) return true;

        return Bodies.CharacterFacts.Senses(world, slot) is { Aggression: > 0 } or { ThreatToAllies: > 0 };
    }

    /// <summary>
    /// Whether the helper is the last to set the walk's speed cap: a fight's movement (the combat class drives the mover), a follower (its
    /// update writes its own cap after the helper) and the engine's wander (no task of the original) are not its walks, nor is a walk on a row
    /// with a speed of its own (<see cref="OwnSpeed"/>). Every other walk is a <c>Task_Move</c> (an order's, or the approach a plan puts in
    /// front of an action) or another task whose update ends in the helper.
    /// </summary>
    static bool Drives(byte task, CharacterCold cold)
    {
        if (task is (byte)CharacterTask.Attack or (byte)CharacterTask.Follow or (byte)CharacterTask.Wander) return false;

        return !TownTravel.Runs(cold) && (cold.Running is not { } running || !OwnSpeed(running.Row));
    }

    /// <summary>
    /// The rows whose task class sets the mover's speed itself (<b>Verified</b>: the update slot of each class's vtable, by RTTI name). The
    /// patrols move through <c>FUN_1405c6b30</c>, which sets mode 0 and asks no test (22, 36). The travels and the walks home write the speed
    /// functor's cap after the helper (53, 130, 127, 128: <c>FUN_14033ae40</c>, <c>FUN_140338970</c>), and the formation its own modes or cap
    /// on every path (215, <c>FUN_140349e70</c>). The alarm moves the mover itself and sets mode 2 (209, 210, <c>FUN_140354260</c>); running
    /// away and the limb play do with a cap of 999 (35, 280, 278, <c>FUN_14034b440</c>, <c>FUN_140336820</c>); the stalker moves by the follow
    /// update (165, <c>FUN_14034c430</c>).
    /// </summary>
    static bool OwnSpeed(TaskType row) => row is TaskType.Patrol
        or TaskType.PatrolTown
        or TaskType.TravelToTargetTown
        or TaskType.TravelToTargetTownFast
        or TaskType.RunAwayHometown
        or TaskType.RetreatHometown
        or TaskType.TravelToTargetPackage
        or TaskType.InvestigateAlarms
        or TaskType.InvestigateAlarmsAlliesOnly
        or TaskType.RunAway
        or TaskType.RunAwayForced
        or TaskType.TownStalker
        or TaskType.PlayBecauseIHaveALimbInMouth;
}
