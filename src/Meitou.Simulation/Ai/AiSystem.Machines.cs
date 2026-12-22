using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The NPC workers of the town machines (docs/game/buildings-production.md "NPC town machines"): goal 189 is real work, its plan's step
/// Task_OperateMachine (87), Task_EmptyMachine (92) or Task_FillMachine (93) at a town building; goal 190 pretends (221). The production system
/// applies what the think leaves in AiMind.WorkOperate / CollectFrom / FillTo.
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// The building the plan's current step works at: a machine step (87, 92, 93) or the walk to it names its own building (the fetch from another
    /// machine's output, rows 94 and 92, is at that machine), else the building the goal picked. <paramref name="planned"/> is the plan's
    /// <see cref="PlannedWork"/>, taken without another look through the town when the step is at it.
    /// </summary>
    TownBuilding? StepBuilding(AiMind mind, Population.CampaignTown town, TownBuilding? planned)
    {
        bool machineStep = mind.Step is TaskType.OperateMachinery or TaskType.CollectOutputResource or TaskType.FillMachine
            or TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast;
        if (!machineStep || mind.Plan[0].Target is not { Kind: Targets.Work } at) return mind.WorkBuilding;

        return planned is not null && StandsAt(planned, at.Position) ? planned : WorkplaceAt(town, at.Position) ?? mind.WorkBuilding;
    }

    /// <summary>
    /// The workplace of <paramref name="town"/> the kept plan operates, the target of its step 87 or 221, whatever step it runs now; null without
    /// such a step or for a building that is none of the town's workplaces.
    /// </summary>
    TownBuilding? PlannedWork(AiMind mind, Population.CampaignTown town)
    {
        var plan = mind.Plan;
        for (int k = plan.Count - 1; k >= 0; k--)
        {
            if (plan[k] is { Type: TaskType.OperateMachinery or TaskType.PretendToOperateMachinery, Target: { Kind: Targets.Work } at })
                return WorkplaceAt(town, at.Position);
        }

        return null;
    }

    /// <summary>
    /// The workplace of <paramref name="town"/> a plan's work target at <paramref name="spot"/> names (its X and Z); null for none.
    /// </summary>
    TownBuilding? WorkplaceAt(Population.CampaignTown town, Vector3 spot)
    {
        var workplaces = WorkplacesOf(town);
        for (int k = 0; k < workplaces.Count; k++)
        {
            if (StandsAt(workplaces[k], spot)) return workplaces[k];
        }

        return null;
    }

    /// <summary>
    /// Whether a plan's work target at <paramref name="spot"/> names <paramref name="building"/> (its X and Z).
    /// </summary>
    static bool StandsAt(TownBuilding building, Vector3 spot) => building.Position.X == spot.X && building.Position.Z == spot.Z;

    /// <summary>
    /// A worker of goal 189 at its building: with row 87 first in its plan it operates the machine, with row 92 first it empties the output, with row
    /// 93 it fills the inputs from what it carries. Goal 190 pretends (row 221), which operates the machine as 87 does: <c>Task_OperateMachine</c>
    /// for both, whose update reads no row (<c>FUN_14035bc90</c>, <b>Verified</b>).
    /// </summary>
    static void WorkAtMachine(AiMind mind, TaskType goal, TownBuilding? building)
    {
        if (building is null) return;
        if (goal == TaskType.AutoLabouringMinesPretend)
        {
            if (mind.Step == TaskType.PretendToOperateMachinery) mind.WorkOperate = building;
            return;
        }

        if (goal != TaskType.AutoLabouringMines) return;
        if (mind.Step == TaskType.OperateMachinery) mind.WorkOperate = building;
        else if (mind.Step == TaskType.CollectOutputResource) mind.CollectFrom = building;
        else if (mind.Step == TaskType.FillMachine) mind.FillTo = building;
    }
}