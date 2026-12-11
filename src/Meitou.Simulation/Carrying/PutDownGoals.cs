using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// Goal 169 Putting down (<c>Put carried dude down when they can walk</c>, docs/game/carry-loot.md "Goal 169") as a goal of the one chooser: its
/// desire is <c>FUN_1405a0710</c> (<see cref="Desire"/>), its plan <c>[69, 169]</c> (list B <c>!47</c>, whose only provider is 69 Putting down, the
/// planner's carried step), so the carrier puts the woken body down through the plan step and the goal, which neither acts nor has an effect, is
/// then dropped. It holds nothing and starts nothing of its own.
/// </summary>
internal sealed class PutDownGoals(CarrySystem carry)
{
    /// <summary>
    /// The carry system, whose relation table the enemy test reads.
    /// </summary>
    readonly CarrySystem _carry = carry;

    /// <summary>
    /// Registers 169; its plan's step 69 is the planner's own (<see cref="DutyGoals.Register"/>).
    /// </summary>
    internal void Register(DutyGoals goals) => goals.Register(TaskType.PutDownCarriedDudeIfTheyCanWalk, new PuttingDown(this));

    /// <summary>
    /// <c>FUN_1405a0710</c> (<b>Verified</b>, decompile): 0 unless the character carries (<c>+0x348</c>) a character it resolves; then 1.0 when that body is
    /// not knocked out (<c>+0x5b9</c>), not dead (<c>+0x5bc</c>), not crippled (vfunc <c>0x360</c>, the crippled flag <c>+0x5b8</c>:
    /// <see cref="Bodies.MedicalState.Crawling"/>) and either chained (<c>+0x320</c>) or not regarded by the carrier as an enemy (vfunc <c>0x3e8</c>,
    /// <see cref="CarrySystem.WakesIntoPutDown"/>); else 0. Parallel: the carrier's own slot and the body's cold state, which serial steps write.
    /// </summary>
    internal float Desire(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { Carrying.IsNone: false } carrier) return 0;
        if (!table.TryResolveNext(carrier.Carrying, out int b) || table.Cold(b) is not { Medical: { } medical } body) return 0;
        if (medical.Unconscious || medical.Dead || medical.Crawling) return 0;

        return _carry.WakesIntoPutDown(world, slot, carrier, b, body) ? 1 : 0;
    }

    /// <summary>
    /// Goal 169 as <see cref="OwnGoalOf"/> adds it to a carrier's own list: the data's priority (3) and weight 1, all hours.
    /// </summary>
    static readonly AiGoal OwnGoal = new(
        new AiTask("", "PUT_DOWN_CARRIED_DUDE_IF_THEY_CAN_WALK", TaskType.PutDownCarriedDudeIfTheyCanWalk, TaskPriority.Urgent,
            TaskTargetType.Specific, TaskEndEvent.Nothing),
        0, 100, 1f);

    /// <summary>
    /// Meitou (<see cref="World.WokenCarryFix"/>, docs/game/carry-loot.md "Goal 169"): goal 169 as an entry of the own list of an NPC that carries
    /// a member of its own squad, null otherwise and where its lists weigh a 169 of their own. The original weighs 169 only where a package lists
    /// it, so a mate that came round under any other package rides on for good and, when it leads a raid, the raid never announces (#1702). The
    /// desire is 169's own (<see cref="Desire"/>), so the body is put down only awake and able to walk. Only the own squad: a captive or a body
    /// of another squad is carried on as the game does. A player-faction carrier is left to the player. A pure read: the carrier's own slot and
    /// the body's cold state.
    /// </summary>
    internal static AiGoal? OwnGoalOf(World world, int slot, CharacterCold cold, AiMind mind)
    {
        if (!world.WokenCarryFix || mind.Player || mind.PlayerSide || cold.Carrying.IsNone) return null;
        if (!world.Characters.TryResolveNext(cold.Carrying, out int b) || world.Characters.Cold(b) is not { } body) return null;
        if (cold.SquadId < 0 || body.SquadId != cold.SquadId) return null;

        return AiSystem.WeighsGoal(world, slot, TaskType.PutDownCarriedDudeIfTheyCanWalk) ? null : OwnGoal;
    }

    /// <summary>
    /// Goal 169's chooser side.
    /// </summary>
    sealed class PuttingDown(PutDownGoals owner) : IDutyGoal
    {
        /// <summary>
        /// The goal's desire (<see cref="PutDownGoals.Desire"/>).
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => owner.Desire(world, ask.Slot);

        /// <summary>
        /// Never reached with a body on the shoulder (the plan's step 69 comes first, and once the hands are empty the desire is 0); nothing to start.
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => false;

        /// <summary>
        /// Nothing to drop: the goal holds nothing.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why)
        {
        }
    }
}
