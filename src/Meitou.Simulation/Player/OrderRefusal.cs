using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Player;

/// <summary>
/// The order giver's own check (<c>FUN_1405d1940</c>, docs/game/ai-tasks.md "Order givers"): an order the character lacks the arm or the kit for is
/// refused before the giver touches the queue, so the character says why and goes on with the orders it has. The one place these lines are chosen;
/// Talk To's check of a dumb talker is the dialogue system's.
/// </summary>
static class OrderRefusal
{
    /// <summary>
    /// The line <paramref name="cold"/> refuses an order of the row <paramref name="given"/> with (<see cref="OrderEntry.GivenAs"/>); null when the
    /// check passes. A pure read.
    /// </summary>
    internal static string? Line(CharacterCold cold, TaskType given)
    {
        switch (given)
        {
            case TaskType.MeleeAttack or TaskType.FocusedMeleeAttack or TaskType.AttackEnemies or TaskType.AttackEnemiesAndNeutrals
                or TaskType.RangedAttack or TaskType.RangedAttackFocused:
                return HasArm(cold) ? null : Loc.Tr("My arm is broken!");
            case TaskType.LiftPerson or TaskType.FindAndRescue or TaskType.FindAndRescueIfTheresBeds or TaskType.LiftObjectButHealFirst
                or TaskType.LiftPersonSnatchingAllowed or TaskType.LiftPersonPlayerOrder:
                return cold.Medical is not { } medical || CarrySystem.LeftArmUsable(medical)
                    ? null
                    : Loc.Tr("I can't carry anyone with this arm.");
            case TaskType.FirstAidOrder or TaskType.JobMedic:
                return FirstAidSystem.HoldsKit(cold, ItemInfo.FirstAidKitFunction) ? null : Loc.Tr("I don't have a medkit.");
            case TaskType.SplintOrder or TaskType.SplintJob:
                return FirstAidSystem.HoldsKit(cold, ItemInfo.SplintKitFunction) ? null : Loc.Tr("I don't have a splint kit.");
            case TaskType.FirstAidRobot or TaskType.JobRepairRobot:
                return FirstAidSystem.HoldsKit(cold, ItemInfo.RobotKitFunction) ? null : Loc.Tr("I don't have a repair kit.");
            default:
                return null;
        }
    }

    /// <summary>
    /// Whether an arm works for a fight. An animal fights without arms.
    /// </summary>
    static bool HasArm(CharacterCold cold) =>
        cold.Medical is not { } medical || SquadRegistry.IsAnimal(cold) || SelfPreservation.OneArm(medical);
}
