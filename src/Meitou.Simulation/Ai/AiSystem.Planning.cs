using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The AI's planning: the <see cref="PlanContext"/> each think plans through and the planner's targets.
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// Puts the way through a locked door (the lock system's, <see cref="Locks.LockSystem.StartDoorWay"/>) at the front of the NPC's kept plan as the
    /// step the original's planner adds there (docs/game/locks.md "Locked doors on the way": 78 / 80 unlocking, 81 / 287 bashing, 76 picking, 285
    /// cutting), on the door at <paramref name="door"/>: the plan step ends it by its finished test and list A and any choice may take over
    /// (<see cref="PlanSteps"/>). False when the character has no kept plan to put it in (no mind, a goal that is its own plan): the way is
    /// then a step of the task that runs its walk (<see cref="Locks.DoorWayHolder"/>).
    /// </summary>
    internal static bool TakeDoorStep(CharacterCold cold, TaskType row, Vector3 door)
    {
        if (row == TaskType.None || cold.Ai is not { Goal: { } goal } mind) return false;
        if (mind.Plan.Count == 0 || !PlanContext.Stepped(goal)) return false;

        if (!IsDoorWay(mind.Plan[0])) mind.Plan.Insert(0, new PlanStep(row, new PlanTarget(Targets.Door, door)));
        return true;
    }

    /// <summary>
    /// Whether the NPC's kept plan runs a door step now (<see cref="TakeDoorStep"/>): the lock system works the way only while it does.
    /// </summary>
    internal static bool RunsDoorStep(CharacterCold cold) => cold.Ai is { Plan: [var step, ..] } && IsDoorWay(step);

    /// <summary>
    /// Whether the NPC's kept plan runs its ditch step now: 93 Filling machine, or the walk to it, on the ditch storage (rows 113, 114, 242's
    /// <see cref="Targets.Store"/> target). The town duty system walks it there and puts the carried items in while it does
    /// (<see cref="AiMind.DitchRequest"/>).
    /// </summary>
    internal static bool RunsDitchStep(CharacterCold cold) => cold.Ai is { Plan: [var step, ..] } && IsDitchStep(step);

    /// <summary>
    /// Whether a plan step is the ditch's (<see cref="RunsDitchStep"/>).
    /// </summary>
    static bool IsDitchStep(in PlanStep step) =>
        step.Type is TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast or TaskType.FillMachine && step.Target.Kind == Targets.Store;

    /// <summary>
    /// Whether the kept plan runs its fetch step now: 92 Collecting resource, or the walk to it, on a loose item or a storage (row 94's
    /// <see cref="Targets.Loose"/> and <see cref="Targets.Supply"/> sources). The town duty system walks it there and takes the item while it does
    /// (<see cref="AiMind.FetchRequest"/>).
    /// </summary>
    internal static bool RunsFetchStep(CharacterCold cold) => FetchStepOf(cold) is not null;

    /// <summary>
    /// The source the kept plan's fetch step works on (<see cref="RunsFetchStep"/>): <see cref="PlanTarget.Item"/> a loose item's, else
    /// <see cref="PlanTarget.Fixture"/> the storage's id; null when it runs none.
    /// </summary>
    internal static PlanTarget? FetchStepOf(CharacterCold cold) => cold.Ai is { Plan: [var step, ..] } && IsFetchStep(step) ? step.Target : null;

    /// <summary>
    /// Whether a plan step is the fetch's (<see cref="RunsFetchStep"/>).
    /// </summary>
    static bool IsFetchStep(in PlanStep step) => step.Type is TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast or TaskType.CollectOutputResource
        && step.Target.Kind is Targets.Loose or Targets.Supply;

    /// <summary>
    /// The fetch took its item (serial, <see cref="Kidnap.TownDutySystem"/>): the fetch steps leave the kept plan's front, as the original's queue
    /// moves on when the walk and then the take end.
    /// </summary>
    internal static void FetchDone(CharacterCold cold)
    {
        if (cold.Ai is not { } mind) return;

        while (mind.Plan.Count > 1 && IsFetchStep(mind.Plan[0])) mind.Plan.RemoveAt(0);
    }

    /// <summary>
    /// A worker's 92 at a machine's output ended (serial, <see cref="Production.ProductionSystem"/>), so it takes once per task: with something taken
    /// the step leaves the kept plan's front, as the original's queue moves on when <c>Task_EmptyMachine</c> ends (<c>FUN_1400522c0</c>); with
    /// nothing taken the task failed (the failed flag <c>+0x26d</c>, <c>FUN_14001953d</c>), whose handler <c>FUN_14050d080</c> asks a replan.
    /// </summary>
    internal static void CollectDone(CharacterCold cold, bool taken)
    {
        if (cold.Ai is not { } mind) return;

        mind.CollectFrom = null;
        if (!taken)
        {
            mind.AskReplan();
            return;
        }

        if (mind.Plan is [{ Type: TaskType.CollectOutputResource }, _, ..]) mind.Plan.RemoveAt(0);
    }

    /// <summary>
    /// Whether a plan step is a way through a door (<see cref="TakeDoorStep"/>): one of its rows on a <see cref="Targets.Door"/> target. The same row
    /// planned by an engine goal on its finder's door (86 Opening up's 78 Unlocking door, a <see cref="PlanTarget.Found"/> target) is that goal's.
    /// </summary>
    static bool IsDoorWay(in PlanStep step) => IsDoorStep(step.Type) && step.Target.Kind == Targets.Door;

    /// <summary>
    /// The rows of a way through a door (<see cref="TakeDoorStep"/>).
    /// </summary>
    static bool IsDoorStep(TaskType type) => type is TaskType.UnlockDoor or TaskType.UnlockDoorHere or TaskType.BashDoor or TaskType.BashDoorHere
        or TaskType.PickLock or TaskType.CutLock;

    /// <summary>
    /// Kinds of <see cref="PlanTarget"/> the finders give.
    /// </summary>
    internal static class Targets
    {
        /// <summary>
        /// The target kinds: a spot, bed, seat, turret, town, work place, machine and store; the character a follow goal follows (its place is read
        /// live, <see cref="PlanContext.Followed"/>); the door a way through works (<see cref="TakeDoorStep"/>, the door read live from
        /// <see cref="CharacterCold.Bashing"/>); row 94's loose item and storage sources (<see cref="RunsFetchStep"/>; 11 is
        /// <see cref="PlanTarget.Found"/>).
        /// </summary>
        public const byte Spot = 1, Bed = 2, Seat = 3, Turret = 4, Town = 5, Work = 6, Machine = 7, Store = 8, Follow = 9, Door = 10, Loose = 12,
            Supply = 13;
    }

    /// <summary>
    /// How near a home's position counts as at home (units; engine stand-in for the original's inside-the-building test).
    /// </summary>
    const float HomeRadius = 20;

    /// <summary>
    /// The minimum reach (units) when the home has nest-camp furniture stood round it: a ruin has no interior, and <c>nest housecamp</c>
    /// scatters centres within <c>size radius</c> (60) and pieces further out around them (<see cref="CampHomeReach"/>).
    /// </summary>
    const float CampHomeRadius = 60;

    /// <summary>
    /// The lock-up goal standing for each secure bedtime goal record (<see cref="LockUpOf"/>), made once per record; the thinks read it in parallel.
    /// </summary>
    static readonly ConditionalWeakTable<AiGoal, AiGoal> LockUps = [];

    /// <summary>
    /// The steps the engine carries out besides a goal's own (docs/simulation.md "Planner"): moving and running (the goal's walk), travelling to the
    /// mission town (the travel goal's walk), standing at a node, shopping, sleeping, manning a turret, operating or pretending to (sitting at the
    /// seat), sheathing and getting out of bed, drawing a weapon, going home and getting near a target (walks of their own before the goal's
    /// act-out), and putting a carried body down (69, the only provider of <c>!47</c> for the goals that need empty hands). A plan ending in another
    /// step fails.
    /// </summary>
    static bool Carried(TaskType step) => step is TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast or TaskType.TravelToTargetTown
        or TaskType.TravelToTargetTownFast or TaskType.StandAtNode or TaskType.BuyShit or TaskType.PutDownObject
        or TaskType.UseBed or TaskType.UseBedOrder or TaskType.UseTurret or TaskType.OperateMachinery or TaskType.CollectOutputResource
        or TaskType.FillMachine or TaskType.PretendToOperateMachinery or TaskType.UnequipWeapon
        or TaskType.GetOutOfBed or TaskType.GetOutOfBedIfItsEmergency or TaskType.GetOutOfBedOnceHealed
        or TaskType.EquipWeapon or TaskType.EquipCrossbow or TaskType.GoHomebuilding or TaskType.GetNearTo
        or TaskType.EnterBuilding or TaskType.LeaveBuilding;

    /// <summary>
    /// The 155 Locking up goal a secure bedtime goal record (239) acts its lock-up out as (<see cref="PlanContext.LockUpBeforeBed"/>): its hours, tier,
    /// target and weight, the type 155.
    /// </summary>
    static AiGoal LockUpOf(AiGoal bedtime) =>
        LockUps.GetValue(bedtime, static g => g with { Task = g.Task with { Type = TaskType.LockAllMyDoors } });

    /// <summary>
    /// One character's view for the <see cref="TaskPlanner"/> (one per worker thread, bound per think): its states (docs/simulation.md "Planner"
    /// lists the stand-ins), the targets of the goals Meitou acts out, and the desires of the rows on the way.
    /// </summary>
    internal sealed class PlanContext : IPlanWorld
    {
        /// <summary>
        /// The worker thread's context (<see cref="Local"/>).
        /// </summary>
        [ThreadStatic] static PlanContext? s_local;
        /// <summary>
        /// The calling worker thread's context, made on its first use.
        /// </summary>
        public static PlanContext Local => s_local ??= new PlanContext();

        /// <summary>
        /// The AI system it is bound to.
        /// </summary>
        AiSystem _system = null!;
        /// <summary>
        /// The world it is bound to.
        /// </summary>
        World _world = null!;
        /// <summary>
        /// The mind of the bound character.
        /// </summary>
        AiMind _mind = null!;
        /// <summary>
        /// The blackboard of the bound character's squad.
        /// </summary>
        Blackboard _board = null!;
        /// <summary>
        /// The bound character's slot.
        /// </summary>
        int _slot;
        /// <summary>
        /// A scratch step list of the bound think.
        /// </summary>
        readonly List<PlanStep> _scratch = [];
        /// <summary>
        /// The engine-acted goal being planned, or whose kept plan runs (<see cref="DutyGoals"/>): the desires, finders and states of its plan's rows
        /// are asked of its system; null for any other goal.
        /// </summary>
        DutyGoals.Entry? _duty;
        /// <summary>
        /// The goal record <see cref="_duty"/> plans for (its targeting goes into the asks).
        /// </summary>
        AiGoal? _dutyGoal;
        /// <summary>
        /// The worker thread's functionality cache for the gate test of state 131 (<see cref="TownExit.HasGates"/>).
        /// </summary>
        readonly Dictionary<string, Meitou.Data.GameRecord?> _gateFunctions = new(StringComparer.Ordinal);

        /// <summary>
        /// State 131's reaches (<c>FUN_140506d30</c>, <b>Verified</b>): a gated town's point outside its gates (squared 62500,
        /// <c>DAT_1416e3460</c>), a character target that no longer resolves (22500, <c>DAT_1416e345c</c>) and the point before its building's door
        /// (10000, <c>DAT_14168dae4</c>), as distances.
        /// </summary>
        const float GatesReach = 250, LostTargetReach = 150, DoorReach = 100;
        /// <summary>
        /// State 131's share of an ungated town's radius (<c>DAT_141696c90</c>) and how far out its door point lies, A + (A − B) × 3
        /// (<c>DAT_14168a254</c>).
        /// </summary>
        const float TownShare = 0.4f, DoorBeyond = 3;

        /// <summary>
        /// The task repertoire it plans with, the original's <c>FUN_14060e840</c> order (<see cref="Repertoire.Of"/>: imprisoned 4, crippled 0x40,
        /// chained 0x10, human 1, else animal 0x20). The platoon repertoire (2) is not modelled.
        /// </summary>
        public int Category => _world.Characters.Cold(_slot) is { } c ? Repertoire.Of(_world, c) : Repertoire.Human;

        /// <summary>
        /// The repertoire whose rows provide <paramref name="state"/> (<see cref="Repertoire.ProvidersOf"/>: an animal that may leave its bed also
        /// plans the get-out-of-bed rows).
        /// </summary>
        public int ProviderCategory(TaskCondition state) =>
            _world.Characters.Cold(_slot) is { } c ? Repertoire.ProvidersOf(_world, c, Category, state) : Category;

        /// <summary>
        /// Restricted rows are offered: the character's faction is not the player's (the name is the old reading, kept; see
        /// <see cref="IPlanWorld.Squadless"/>).
        /// </summary>
        public bool Squadless => _restrictedOpen;
        /// <summary>
        /// Whether restricted rows are open (set by <see cref="Bind"/>: the character is not of the player's side).
        /// </summary>
        bool _restrictedOpen;

        /// <summary>
        /// Of the player's faction (the character or its faction): the side whose characters can be fully rested (state 72).
        /// </summary>
        bool _playerSide;

        /// <summary>
        /// Binds the context to the character at slot <paramref name="at"/> of <paramref name="w"/> and sets which rows are open to it.
        /// </summary>
        public PlanContext Bind(AiSystem s, World w, int at, AiMind m, Blackboard b)
        {
            (_system, _world, _slot, _mind, _board) = (s, w, at, m, b);

            // Restricted rows are open to every plan that is not the player faction's (FUN_14051bae0, Verified; the flagged search is the orders
            // step, not planned here).
            var cold = w.Characters.Cold(at);
            _playerSide = cold is not null && (cold.IsPlayer || cold.Faction >= 0 && s.Data.IsPlayerFaction(w, cold.Faction));
            _restrictedOpen = cold is not null && !_playerSide;

            // The kept plan's step tests (PlanSteps) ask an engine goal's system about its rows.
            _dutyGoal = m.Goal;
            _duty = m.Goal is { } goal ? s._duties?.EntryOf(goal.Task.Type) : null;
            return this;
        }

        /// <summary>
        /// The ask of the engine goal being planned (<see cref="_duty"/>) about <paramref name="row"/> and its target.
        /// </summary>
        DutyAsk AskDuty(TaskType row, in PlanTarget target) => new(_slot, _world.Characters.IdOf(_slot), _mind.Squad, _duty!.Type,
            _dutyGoal?.Task.Target ?? TaskTargetType.Specific, row, target);

        /// <summary>
        /// Plans a goal; true (and the plan in <see cref="AiMind.Plan"/>) when it has one whose first step the engine carries out; a failed plan leaves
        /// the mind's plan as it was. A goal without a TaskData row is its own plan; one whose list A already holds is left out when its class's
        /// finished test agrees (the scorer's done test), but for the <paramref name="current"/> goal, which the scorer does not test. With
        /// <paramref name="keepBody"/> a plan that begins by putting the carried body down (69) fails (<see cref="TierRungs.KeepsBody"/>).
        /// </summary>
        public bool TryPlan(AiGoal goal, float desire, bool current = false, bool keepBody = false)
        {
            // An engine-acted goal's plan asks its system about its rows (Desire, Find, BodyOrTownHolds); the bound goal's is put back after.
            var (duty, dutyGoal) = (_duty, _dutyGoal);
            (_duty, _dutyGoal) = (_system._duties?.EntryOf(goal.Task.Type), goal);
            bool planned = Plan(goal, desire, current, keepBody);
            (_duty, _dutyGoal) = (duty, dutyGoal);
            return planned;
        }

        /// <summary>
        /// The lock-up a secure bedtime (239) plans first while the home is not locked (87 allDoorsLocked false, docs/game/locks.md "Residents"): the
        /// original's planner reaches 87 through 155 Locking up, whose finder (<c>FUN_1408cb1c0</c>, <b>Verified</b>) ignores the hand it is given and
        /// takes the first door of the home that needs locking, so the sleeper's plan is <c>[163, 162, 155, 239]</c>: it locks the door, then goes to
        /// bed. Meitou acts that part out as the lock-up goal (<see cref="LockUpOf"/>, the warden's act-out) under 239's hours, tier and weight; once
        /// the house flag is set 239 plans to the bed. Null for another goal, a locked home, or when the lock-up plans nothing or is backed off.
        /// </summary>
        public AiGoal? LockUpBeforeBed(AiGoal goal, float desire)
        {
            if (goal.Task.Type != TaskType.GoHomeAndGoToBedSecure || _system._duties?.Has(TaskType.LockAllMyDoors) != true)
                return null;
            if (_world.Characters.Cold(_slot) is not { } cold || Locks.WardenGoals.AllDoorsLocked(_world, _slot, cold, _board))
                return null;
            if (_mind.BackedOff(TaskType.LockAllMyDoors, _world.Tick)) return null;

            var lockUp = LockUpOf(goal);
            return Kept(_mind, lockUp) || TryPlan(lockUp, desire) ? lockUp : null;
        }

        /// <summary>
        /// <see cref="TryPlan"/>'s plan.
        /// </summary>
        bool Plan(AiGoal goal, float desire, bool current, bool keepBody)
        {
            var type = goal.Task.Type;
            if (OwnPlan(goal) && !InRepertoire(type)) return false;

            // The assault is its own plan (engine choice): its finder's target is not a plan target, the combat system draws weapons and closes in,
            // and its only list B entry (!47, not carrying) is what Holds already requires of a character the AI runs. So are the combat goals
            // (engine choice): the desire already holds the finder's pick (and for the protect goals row 13's attacker), and the fight is the combat
            // system's. And the Medic goal: its desire holds the patient finder's score, and the treatment is the first aid system's.
            if (EngineActs(type))
            {
                _mind.Plan.Clear();
                _mind.Plan.Add(new PlanStep(type, default));
                return true;
            }

            // Self preservation (the planner's search over its providers 13, 35 and 234, AiSystem.SelfPreservationPlan): [35, 32] for the run,
            // [13, 32] on an attacker of its own (AI::findAttackerOf on itself, AiSystem.SelfDefencePick; the fight is the combat system's, as the
            // combat goals'), [146, 234, 32] on the turret 234's finder took (claimed in the serial step); with none the next goal is tried.
            if (type == TaskType.SelfPreservation) return PlanSelfPreservation(desire);

            // A follow goal aimed at the squad's mission (44 of a bodyguard contract) is its own plan too (engine choice): the row needs a target
            // and has no finder, its target being the goal's own, the contract's mission target, which is a character and no place to plan a
            // walk to. The following is the movement system's.
            if (TaskBehaviours.Of(type) == AiBehaviour.Follow && goal.Task.Target == TaskTargetType.SquadMission)
            {
                if (!_world.Characters.IsAlive(_board.MissionTarget)) return false;

                _mind.Plan.Clear();
                _mind.Plan.Add(new PlanStep(type, default));
                return true;
            }

            if (TaskDataTable.Of(type) is not { } row)
            {
                _mind.Plan.Clear();
                _mind.Plan.Add(new PlanStep(type, default));
                return true;
            }

            // The planner looks the root row up in the character's repertoire: a row it lacks plans nothing (docs/game/ai-tasks.md "Leaving the
            // night cage"), so an animal of a bar squad does not relax (214 is human only).
            if ((row.Category & Category) == 0) return false;

            var target = GoalTarget(row);
            if (row.Is(TaskDataFlags.NeedsTarget) && !row.Is(TaskDataFlags.Finder) && target.IsNone) return false;

            // A goal whose results hold is done when a fresh task of its class says it is finished (slot 4, FUN_14050df10). The scorer asks it of
            // a goal that is not the current one only.
            if (!current && TaskFinished.Fresh(_world, _slot, type, CharacterId.None) && ResultsHold(row, target)) return false;
            if (TaskPlanner.Local.Plan(row, desire, target, this, _mind.Plan, _scratch) <= 0) return false;
            if (_scratch[0].Type != type && !Carried(_scratch[0].Type) && _duty?.Acts(_scratch[0].Type) != true) return false;
            if (_duty is not null && GivesNothing(row)) return false;
            if (keepBody && _scratch[0].Type == TaskType.PutDownObject) return false;

            _mind.Plan.Clear();
            _mind.Plan.AddRange(_scratch);
            return true;
        }

        /// <summary>
        /// <c>TaskData::isResultsComplete</c> (<c>FUN_14060f570</c>, docs/game/ai-tasks.md "Desire and commitment") of a fresh candidate: every entry
        /// of list A holds; with an empty list A and an effect, its finder finds nothing, or (TaskData +0x120) its effect holds; with neither, false.
        /// </summary>
        bool ResultsHold(TaskDataRow row, in PlanTarget target)
        {
            if (row.Done.Length == 0) return row.Effect is { } effect && EffectResultsHold(row, effect, target);

            foreach (var c in row.Done)
            {
                if (!Holds(c, target)) return false;
            }

            return true;
        }

        /// <summary>
        /// The results of a row with an empty list A and an effect (<c>FUN_14060f570</c>): they hold when its finder finds nothing, else only with
        /// TaskData +0x120 set and its effect holding (<b>Verified</b> in the original 1.0.65 through the Kenshi harness on 137 Corpse disposal, +0x120
        /// set: they hold for a guard carrying nothing and not for one carrying a body, its finder having found the disposal both times).
        /// </summary>
        bool EffectResultsHold(TaskDataRow row, TaskCondition effect, in PlanTarget target)
        {
            bool found = row.Is(TaskDataFlags.Finder) && !Find(row, target).IsNone;
            if (!found) return true;

            return row.Is(TaskDataFlags.EffectFinderUnasked) && Holds(effect, target);
        }

        /// <summary>
        /// Whether the character's repertoire (<see cref="Category"/>) registers <paramref name="type"/>'s row: the planner's root test, which a plan of
        /// the engine's own (<see cref="OwnPlan"/>) passes too (docs/game/ai-tasks.md "Leaving the night cage": a cage's repertoire leaves out every
        /// fight and run row, 13 and 35 included, so a caged character plans no Self preservation). A type with no row (a code mod's) plans only
        /// outside the cage's repertoires (Meitou: a mod's goal is not acted out from a cage).
        /// </summary>
        bool InRepertoire(TaskType type)
        {
            int category = Category;
            if (TaskDataTable.Of(type) is { } row) return (row.Category & category) != 0;

            return (category & (Repertoire.Imprisoned | Repertoire.Chained)) == 0;
        }

        /// <summary>
        /// The scorer's drop of a goal that can run but neither acts nor has an effect, unless its row keeps such a job (TaskData <c>+0x14</c>;
        /// <c>FUN_14050df10</c>, <b>Verified</b>), asked of an engine goal (<see cref="DutyGoals"/>) whose plan is its own row alone: its act-out would
        /// have nothing to do (42 armed; never 254, whose list B states 153 and 154 never hold together).
        /// </summary>
        bool GivesNothing(TaskDataRow row) => _scratch.Count == 1 && _scratch[0].Type == row.Type && !row.Is(TaskDataFlags.KeepsJob)
            && !row.Is(TaskDataFlags.Acts) && row.Effect is null;

        /// <summary>
        /// The scorer's nothing-to-do drop of every scored candidate (<c>FUN_14050df10</c>, <b>Verified</b>: second list, requests, roles and own
        /// lists alike): one with a score above 0 whose row has no <c>+0x14</c>, no act and no effect is dropped while its whole list B holds
        /// (<c>FUN_14060f940</c>). Of the goals with a behaviour this is 14 Idleness (<c>!162 !157</c>) and 45 Bodyguard (<c>!16 !39</c>: kept, as a
        /// fight, only while its followed character or itself has a threat within 40; <see cref="FollowedThreatened"/> answers 16). An engine
        /// goal's drop is its plan's (<see cref="GivesNothing"/>: its list B states are its system's).
        /// </summary>
        public bool GivesNothingNow(AiGoal goal)
        {
            var type = goal.Task.Type;
            if (TaskDataTable.Of(type) is not { } row || row.Is(TaskDataFlags.KeepsJob) || row.Is(TaskDataFlags.Acts) || row.Effect is not null)
                return false;
            if (_system._duties?.Has(type) == true) return false;

            foreach (var need in row.Needs)
            {
                bool holds = need.State == StateType.IsAggressionTowards ? FollowedThreatened(goal) == need.Holds : Holds(need, default);
                if (!holds) return false;
            }

            return true;
        }

        /// <summary>
        /// State 16 for the scorer's drop (<see cref="GivesNothingNow"/>): the goal's target hand (<see cref="GoalFollowed"/>) has a threat within
        /// 40 (its <c>+0x2b0</c>, <c>FUN_14059de10</c>, <see cref="CharacterFacts.ImmediateThreat"/>).
        /// </summary>
        bool FollowedThreatened(AiGoal goal) =>
            GoalFollowed(goal) is >= 0 and var at && _system._combat is { } combat && CharacterFacts.ImmediateThreat(combat, _world, at);

        /// <summary>
        /// The slot of the goal's target hand (<see cref="Guarded"/>, the goal's <c>targeting</c>, as 45 Bodyguard's desire and pick read it); -1 for
        /// an empty hand or one not in the world.
        /// </summary>
        int GoalFollowed(AiGoal goal) =>
            _world.Characters.TryResolveNext(Guarded(goal.Task.Target, _mind.Squad, _board), out int at) ? at : -1;

        /// <summary>
        /// Whether goal <paramref name="type"/> is its own plan, acted out by an engine system (the assault, the combat goals, Medic:
        /// <see cref="TryPlan"/>).
        /// </summary>
        static bool EngineActs(TaskType type) => TaskBehaviours.Of(type) is AiBehaviour.Assault or AiBehaviour.Fight or AiBehaviour.Medic;

        /// <summary>
        /// Self preservation's plan (<see cref="AiSystem.SelfPreservationPlan"/>), its steps leaf first, each in the repertoire.
        /// </summary>
        bool PlanSelfPreservation(float desire)
        {
            var plan = _system.SelfPreservationPlan(_world, _slot, _mind, desire);
            TaskType[] steps = plan switch
            {
                SelfPlan.Run => [TaskType.RunAway],
                SelfPlan.Fight => [TaskType.AttackAttackersOf],
                SelfPlan.Turret => [TaskType.UseTurret, TaskType.ManATurretPlayerJob],
                _ => [],
            };
            if (steps.Length == 0 || !Array.TrueForAll(steps, InRepertoire)) return false;

            _mind.Plan.Clear();
            foreach (var step in steps) _mind.Plan.Add(new PlanStep(step, StepTarget(step)));
            _mind.Plan.Add(new PlanStep(TaskType.SelfPreservation, default));
            return true;
        }

        /// <summary>
        /// A Self preservation step's target: 146's the gun spot of the turret asked for; the others none.
        /// </summary>
        PlanTarget StepTarget(TaskType step) =>
            step == TaskType.UseTurret && _mind.GuardAsk is { Post: var turret }
                ? new PlanTarget(Targets.Turret, TurretSpot(_world, turret))
                : default;

        /// <summary>
        /// Whether goal <paramref name="goal"/>'s plan is the engine's own (<see cref="TryPlan"/>: the engine-run goals, Self preservation, a follow
        /// aimed at the squad's mission, a type without a TaskData row), made without the repertoire test of the planner's root row.
        /// </summary>
        public static bool OwnPlan(AiGoal goal)
        {
            var type = goal.Task.Type;
            if (EngineActs(type) || type == TaskType.SelfPreservation || TaskDataTable.Of(type) is null) return true;

            return TaskBehaviours.Of(type) == AiBehaviour.Follow && goal.Task.Target == TaskTargetType.SquadMission;
        }

        /// <summary>
        /// Whether a goal's plan is the planner's, run step by step (<see cref="PlanSteps"/>): not one of the plans of its own (<see cref="TryPlan"/>:
        /// the engine-run goals, Self preservation, a follow aimed at the squad's mission), and of a row that acts or has an effect (a row with
        /// neither, Idleness among them, makes no task: the original's update drops such a goal at once, <c>FUN_140511130</c>).
        /// </summary>
        public static bool Stepped(AiGoal goal)
        {
            var type = goal.Task.Type;
            if (EngineActs(type) || type == TaskType.SelfPreservation) return false;
            if (TaskBehaviours.Of(type) == AiBehaviour.Follow && goal.Task.Target == TaskTargetType.SquadMission) return false;

            return TaskDataTable.Of(type) is { } row && (row.Is(TaskDataFlags.Acts) || row.Effect is not null);
        }

        /// <summary>
        /// A goal row's own target: its finder's when it needs one and has none of its own; the followed character for a follow row without one
        /// (141, 171: state 59 reads the building the follower's walk heads into, <c>FUN_140793230</c> with the task's hand, else the mover's
        /// destination, which following puts by the followed character); else none.
        /// </summary>
        PlanTarget GoalTarget(TaskDataRow row)
        {
            if (row.Is(TaskDataFlags.NeedsTarget)) return row.Is(TaskDataFlags.Finder) ? default : Find(row, default);
            if (TaskBehaviours.Of(row.Type) != AiBehaviour.Follow) return default;

            return Followed() is >= 0 and var at ? new PlanTarget(Targets.Follow, _world.Characters.Next[at].Position) : default;
        }

        /// <summary>
        /// The slot of the character the bound one follows (its slave owner, else its squad leader, as <c>FollowFactor</c> resolves it); -1 for none.
        /// </summary>
        public int Followed()
        {
            var cold = _world.Characters.Cold(_slot)!;
            var target = Kidnap.ObedientSlave.OwnerOf(_world, cold) ?? Population.PopulationSystem.ActingLeaderOf(_world, _mind.Squad);
            return _world.Characters.TryResolveNext(target, out int at) && at != _slot ? at : -1;
        }

        /// <summary>
        /// States 59 DESTINATION_IS_ACCESSIBLE and 168 DESTINATION_IS_ACCESSIBLE_ANIMAL for the target's building (<see cref="DestinationBuilding"/>),
        /// providers folded in (<see cref="DestinationAccess.Accessible"/>): a walk into a building shut by another's locked doors does not plan.
        /// </summary>
        bool Accessible(in PlanTarget target, bool animalDefault) =>
            DestinationAccess.Accessible(_world, _slot, DestinationBuilding(target), animalDefault, _restrictedOpen);

        /// <summary>
        /// The building a target lies in (<c>FUN_140793230</c>): the followed character's; none for a town (a town's own place is outdoors); else the
        /// room at the target's point, a point with no floor height taken on the ground (a workplace, a store, the home); null outdoors. Engine
        /// reading: for a point the original reads the building of the mover's destination (Character <c>_destinationInsideBuilding</c>), which is
        /// the target's once the walk there is set.
        /// </summary>
        string? DestinationBuilding(in PlanTarget target)
        {
            if (target.Kind == Targets.Follow) return Followed() is >= 0 and var at ? _world.Sight.LocationBuildingOf(at) : null;
            if (target.IsNone || target.Kind == Targets.Town) return null;

            return DestinationAccess.BuildingAt(_world, target.Position);
        }

        /// <summary>
        /// 131 atPackageTarget (<c>FUN_140506d30</c>, <b>Verified</b>; row 215's list A), at the squad's package target (<see cref="PackageTarget"/>):
        /// a character as <see cref="AtCharacter"/>; a platoon (a war package's copied lead) holds, as the evaluator takes any hand that is not a
        /// character's for a town and finds none (<c>FUN_140792980</c> searches the towns' list); no target, or a town that is not there, holds; a
        /// town with gates
        /// (<see cref="TownExit.HasGates"/>) within 250 of its point outside the gates (Town vfunc 0x38, <see cref="TownExit"/>), any other within
        /// 0.4 of its radius.
        /// </summary>
        bool AtPackageTarget()
        {
            var (town, character, platoon) = _system.PackageTarget(_world, _mind.Squad, _board);
            if (platoon >= 0) return true;
            if (!character.IsNone) return AtCharacter(character);
            if (TownPlace(_system.Data, _world, town) is not { } placed) return true;

            var here = Flat(Me.Position);
            if (!TownExit.HasGates(_world, _system.Data, town))
                return Vector2.DistanceSquared(here, placed.Centre) < placed.Radius * TownShare * (placed.Radius * TownShare);

            var outside = _world.RaidGateFix && MissionFormation.Runs(_board, _system.PlatoonOf(_world, _mind.Squad))
                && _board.WarPoint is { } warPoint
                ? warPoint
                : TownExit.Of(_world, _system.Data, _system._locks?.Regions, town, _gateFunctions);
            if (_world.RaidGateFix && town.PlayerTown > 0 && _system._locks?.Regions is { } regions && regions.CodeAt(Me.Position) > 0
                && !TownExit.InsideWalls(_world, regions, outside))
                return false;

            return Vector2.DistanceSquared(here, outside) < GatesReach * GatesReach;
        }

        /// <summary>
        /// 131 for a character target: one that no longer resolves is the hand's own point, which the package hands leave at the origin; else (state
        /// 90 held, as <see cref="HeldTrue"/>, so the original's 1.1-radius test behind walls is not reached) at it when the building the target is in
        /// lets the character in as state 59's own test reads it (<see cref="DestinationAccess.OpenTo"/>; outdoors, or the same building, holds), else
        /// within 100 of the point 3 beyond that building's first door (<see cref="DoorFront"/>).
        /// </summary>
        bool AtCharacter(CharacterId who)
        {
            var here = Flat(Me.Position);
            if (!_world.Characters.TryResolveNext(who, out int at)) return here.LengthSquared() < LostTargetReach * LostTargetReach;

            var building = _world.Sight.LocationBuildingOf(at);
            if (building is null || DestinationAccess.OpenTo(_world, _slot, building)) return true;

            var inside = Flat(_world.Characters.Next[at].Position);
            return DoorFront(_world, building, inside, DoorBeyond) is { } front && Vector2.DistanceSquared(here, front) < DoorReach * DoorReach;
        }

        /// <summary>
        /// The desire of a row on the way (0 drops the node): a row an engine-acted goal's act-out carries out its system's (each computes the
        /// row's registered desire), else the row's registered desire (<see cref="RowDesires"/>: a constant, AI slot 48's roll or its own function).
        /// </summary>
        public float Desire(TaskDataRow row, in PlanTarget target)
        {
            if (_duty is { } duty && duty.Acts(row.Type)) return duty.Goal.Desire(_world, AskDuty(row.Type, target));

            var ask = new RowAsk(_slot, _world.Characters.Cold(_slot)!, _mind, _mind.Squad, _board, row.Type, target);
            return _system.Rows.Of(_world, this, ask);
        }

        /// <summary>
        /// The bound character's next hot row.
        /// </summary>
        ref CharacterHot Me => ref _world.Characters.Next[_slot];

        /// <summary>
        /// Whether the bound character is at a work target: at the workplace standing there (<see cref="AtWorkplace"/>), else within
        /// <paramref name="reach"/> of the point.
        /// </summary>
        bool AtWorkTarget(Vector3 at, float reach)
        {
            foreach (var b in Workplaces())
                if (b.Position.X == at.X && b.Position.Z == at.Z) return _system.AtWorkplace(_world, in Me, b);

            return AtWork(in Me, at, reach);
        }

        /// <summary>
        /// Whether the bound character is at a target: none counts as there, as does a walk there that ended on its own; a work target by its work
        /// range, a pretended piece by its reach (<see cref="AtPretendedSeat"/>), a shopper's counter by its use range
        /// (<see cref="Kidnap.TownDutySystem.AtStore"/>), else within the target kind's slack and on the target's floor.
        /// </summary>
        bool At(in PlanTarget t)
        {
            if (t.IsNone) return true;
            var p = Me.Position;
            var mind = _world.Characters.Cold(_slot)?.Ai;
            if (mind is not null && mind.ArrivedThere(Flat(t.Position), p)) return true;   // its walk there ended on its own (isAtLocation)
            if (t.Kind == Targets.Work) return AtWorkTarget(t.Position, mind?.WorkRange ?? WorkReach);
            if (t.Kind == Targets.Seat && PretendedSeat(t.Position) is { } piece) return AtPretendedSeat(piece);
            if (mind is { Behaviour: AiBehaviour.Shop, ShopCounter: { } counter } && mind.Target == t.Position)
                return Kidnap.TownDutySystem.AtStore(_world, in Me, counter);

            float slack = t.Kind switch
            {
                Targets.Store or Targets.Supply => StoreSlack,
                Targets.Turret => TurretSlack,
                Targets.Loose => Items.PickUps.PickUpReach,
                _ => _system.Settings.PostSlack,
            };
            if (Vector2.DistanceSquared(Flat(p), Flat(t.Position)) > slack * slack) return false;

            // A spot on a floor counts on that floor only (NaN: no floor).
            return float.IsNaN(t.Position.Y) || MathF.Abs(p.Y - t.Position.Y) <= FloorSlack;
        }

        /// <summary>
        /// The player's machine a <see cref="Targets.Machine"/> target stands at, or a <see cref="Targets.Work"/> target's machine: an outpost
        /// workplace's real machine (its site id), else the town work machine there (matched by position; read-only, the production tick is the only
        /// writer).
        /// </summary>
        internal Production.Machine? MachineAt(in PlanTarget t)
        {
            if (t.Kind is not (Targets.Machine or Targets.Work)) return null;
            if (t.Kind == Targets.Work && OutpostWorkplaceAt(t.Position) is { RuntimeKey: { } site })
                return _world.Machines.Find(site);

            foreach (var m in _world.Machines.All)
            {
                if (m.Position.X == t.Position.X && m.Position.Z == t.Position.Z
                    && (t.Kind == Targets.Machine || Production.ProductionSystem.IsTownWork(m.Site)))
                    return m;
            }

            return null;
        }

        /// <summary>
        /// The workplaces of the mind's work town, a site's or an outpost's (none outside a town; <see cref="WorkTownOf"/>).
        /// </summary>
        IEnumerable<Meitou.Data.World.TownBuilding> Workplaces() => _system.WorkplacesOf(WorkTownOf(_mind));

        /// <summary>
        /// The outpost workplace standing at <paramref name="at"/> when the board's town is an outpost; null otherwise.
        /// </summary>
        Meitou.Data.World.TownBuilding? OutpostWorkplaceAt(Vector3 at)
        {
            if (_board.Outpost <= 0) return null;

            foreach (var b in Workplaces())
                if (b.Position.X == at.X && b.Position.Z == at.Z) return b;

            return null;
        }

        /// <summary>
        /// The flat distance to a target (0 for none).
        /// </summary>
        float Distance(in PlanTarget t) => t.IsNone ? 0 : Vector2.Distance(Flat(Me.Position), Flat(t.Position));

        /// <summary>
        /// Whether the bound character is at a target and resting or idle.
        /// </summary>
        bool Settled(in PlanTarget t) => At(t) && (CharacterTask)Me.Task is CharacterTask.Rest or CharacterTask.Idle;

        /// <summary>
        /// A state's value for a target. States of rooms, doors, machines and fights the AI does not run into (it acts out goals only out of a fight,
        /// carrying nothing) have a fixed stand-in value; an unlisted state is false.
        /// </summary>
        public bool Holds(TaskCondition condition, in PlanTarget target)
        {
            var cold = _world.Characters.Cold(_slot)!;
            if (target.Kind == Targets.Door) return DoorHolds(condition, cold);

            // A finder's target of an engine goal (PlanTarget.Found): its system answers the target's states first, from the live character, fixture
            // or item (the original reads the target object; the plan holds only where the finder saw it).
            if (target.Kind == PlanTarget.Found && DutyState(condition.State, target) is { } own) return own == condition.Holds;

            bool value = condition.State switch
            {
                StateType.IsAtLocation or StateType.IsAtLocation46 or StateType.AtNode => At(target),
                StateType.DestinationIsAccessible => Accessible(target, animalDefault: false),
                StateType.DestinationIsAccessibleAnimal => Accessible(target, animalDefault: true),
                StateType.IsWithin10Meters => Distance(target) < Within10Meters,
                StateType.IsWithin50Meters => Distance(target) < Within50Meters,
                StateType.IsNearTo => Distance(target) <= 10,
                // 98 (FUN_1405a1940, Verified): a character target's state is its system's (DutyState); with no target, or one that is not a
                // character or building, true. So 135's effect !98 does not hold on a fresh candidate (root target none) and the goal plans.
                StateType.MachineOccupantIsAlive => true,
                // 62 (slot 149), 63 (slot 175) and 64 (62 or 63) of a machine target (FUN_1405974e0, FUN_1405a2ba0, FUN_1405a2e60, Verified); false
                // for any other target. 65 (any of the character's machines jammed) and 105 are not wired.
                StateType.MachineHasEmptyInputs => MachineAt(target)?.HasEmptyInputs == true,
                StateType.IsMachineOutputFull => MachineAt(target)?.OutputBlocked == true,
                StateType.IsMachineJammed => MachineAt(target)?.Jammed == true,
                // A seat target is the claimed piece: a workstation of the home's layout as the claim found it (TownPlaceClaims.Claim).
                StateType.BuildingHasPower => target.Kind == Targets.Seat
                    ? !_board.UnpoweredSeats.Contains(_slot)
                    : MachineAt(target) is not { } machine
                        || _world.SystemOf<Production.ProductionSystem>()?.MachinePowered(_world, machine) != false,
                StateType.GotInventoryRoomForResources => RoomForResources(target, cold),
                // 67 for the ditch target (a storage the finder found takes a carried item, FUN_1405a59a0): the character still carries something the
                // collection lists. For a machine target (row 93 at a town machine) it carries an item an input takes (FUN_1405a45f0); 66
                // (FUN_140597530): it carries the machine's output item.
                StateType.HaveSomeResourcesFor =>
                    target.Kind == Targets.Store && cold.Inventory is { } carried ? Production.ProductionSystem.Ditchable(_world, cold, carried).Any()
                    : MachineAt(target) is { } fillable && Production.ProductionSystem.CarriesInputOf(cold, fillable),
                StateType.HaveSomeResourcesFrom => ResourcesFrom(target, cold),
                // 89 (FUN_1405a2c90): it carries the machine's output and a storage takes it (FUN_14059acd0), so row 87's !89 plans 113, then 93 into
                // the ditch storage: the output is put away before the machine is worked again.
                StateType.HaveSomeResourcesFromThisMachineButWantThemGoneIfPossible => MachineAt(target) is { Output: { } made } m
                    && Production.ProductionSystem.CarriesOutputOf(cold, m)
                    && _world.SystemOf<Kidnap.TownDutySystem>()?.OutputStore(_world, _mind.Squad, cold, Me.Position, made.Recipe.Item) is not null,
                // 5: a weapon in hand that is not ranged, the fists among them; 156: a ranged one; 157: either (FUN_140596a30 / FUN_140596a70 /
                // FUN_14060e540, Verified).
                StateType.HasWeaponEquipped => cold.FistsDrawn || cold.DrawnWeapon != WeaponKinds.None && cold.DrawnWeapon != BowHold,
                StateType.HasWeaponEquipped156 => cold.DrawnWeapon == BowHold,
                StateType.HasWeaponEquipped157 => cold.FistsDrawn || cold.DrawnWeapon != WeaponKinds.None,
                // 162 iAmProne (FUN_140598bf0, Verified): the posture (vfunc 0x368) is not 0.
                StateType.IAmProne => !CharacterFacts.PostureZero(cold),
                StateType.HasWeapon => cold.Fighter is { Weapon: not null, Unarmed: false },
                StateType.IsCarryingSomething => !cold.Carrying.IsNone,
                _ => BodyOrTownHolds(condition.State, target, cold),
            };
            return value == condition.Holds;
        }

        /// <summary>
        /// 82 <c>gotInventoryRoomForResources</c> (<c>FUN_14059bd80</c>, <b>Verified</b>): room in the inventory or the worn backpack for a unit of
        /// the target's item: a machine's output item, a loose item's record. Engine reading for a storage (<see cref="Targets.Supply"/>), whose item
        /// the original reads through its vfunc <c>0x550</c>: the record fetched.
        /// </summary>
        bool RoomForResources(in PlanTarget target, CharacterCold cold)
        {
            string? record = target.Kind is Targets.Loose or Targets.Supply ? target.Record : MachineAt(target)?.Output?.Recipe.Item;
            return record is not null && _system.Rows.RoomFor(cold, record);
        }

        /// <summary>
        /// 66 <c>haveSomeResourcesFrom</c> (<c>FUN_140597530</c>, <b>Verified</b>): of a machine, the character carries its output item; of a loose
        /// item, the item is off the ground (the original reads the item's own in-inventory byte <c>+0xd8</c>); of a storage, engine reading as for
        /// 82: the character carries the record fetched.
        /// </summary>
        bool ResourcesFrom(in PlanTarget target, CharacterCold cold) => target.Kind switch
        {
            Targets.Loose => _world.GroundItems.Find(target.Item) is null,
            Targets.Supply => target.Record is { } record && Production.ProductionSystem.Carries(cold, record),
            _ => MachineAt(target) is { } emptiable && Production.ProductionSystem.CarriesOutputOf(cold, emptiable),
        };

        /// <summary>
        /// Row 94's source as the plan's target (<see cref="Production.FillSources.Find"/>): a loose item at its place, a storage (no floor) or a
        /// producer's workplace.
        /// </summary>
        static PlanTarget SourceTarget(Production.FillSource source)
        {
            var p = source.Position;
            return source.Kind switch
            {
                Production.FillSourceKind.Loose => new PlanTarget(Targets.Loose, p, Record: source.Record, Item: source.Item),
                Production.FillSourceKind.Storage => new PlanTarget(Targets.Supply, new Vector3(p.X, float.NaN, p.Z), Fixture: source.Store,
                    Record: source.Record),
                _ => new PlanTarget(Targets.Work, new Vector3(p.X, float.NaN, p.Z)),
            };
        }

        /// <summary>
        /// A state of a door step (<see cref="TakeDoorStep"/>) for the door its way through works: the door's own states (52 open, 53 and 54 / 55
        /// locked, the door here being that door, 56 broken) as <see cref="RowStates"/> reads them; every other state of the step's list B (at the
        /// door, the lock skill, tools, a weapon, its owner) is the way the lock system chose and works by (<see cref="Locks.LockSystem.WayThrough"/>,
        /// asked again each update; with no way left the way fails), held true.
        /// </summary>
        bool DoorHolds(TaskCondition condition, CharacterCold cold)
        {
            var state = condition.State switch
            {
                StateType.DoorIsOpenHere => StateType.DoorIsOpen,
                StateType.DoorIsLockedHere => StateType.IsDoorLocked,
                var other => other,
            };
            if (state is not (StateType.DoorIsOpen or StateType.IsDoorLocked or StateType.DoorIsBroken)) return true;

            return RowStates.Holds(_world, _slot, state, new RowTarget(CharacterId.None, cold.Bashing)) == condition.Holds;
        }

        /// <summary>
        /// The states of the body, its belongings, its home and town and its squad (<see cref="Holds"/> for the others); the rest are held
        /// true or false.
        /// </summary>
        bool BodyOrTownHolds(StateType state, in PlanTarget target, CharacterCold cold) => state switch
        {
            // 23 (FUN_140598860): the items or the worn backpack hold a first aid kit. 39 (the state-16 evaluator FUN_14059de10 asked of itself,
            // Observed): the immediate-threat flag (Character +0x2b0). 139 (FUN_140598e90): deep water (water state 3), 0 held in a bed or cage.
            // 103 (FUN_1409980c0): a leg down that could still be fixed.
            StateType.HaveFirstAidKit => FirstAid.FirstAidSystem.HoldsKit(cold, Items.ItemInfo.FirstAidKitFunction),
            StateType.IsAggressionTowardsMe => _system._combat is { } combat && CharacterFacts.ImmediateThreat(combat, _world, _slot),
            StateType.MeSwim => cold.WaterState == 3 && cold.InSomething == Locks.HeldState.None,
            StateType.MyLegsAreMessedUp => cold.Medical is { LegsMessedUp: true },
            // 121 (FUN_14059b7b0): the inventory or worn backpack holds an item stolen for it (goal 184's list A is !121; TownDutySystem acts it
            // out).
            StateType.CarryingExcessLoot => Kidnap.TownDutySystem.CarriesLoot(_world, cold),
            StateType.IsInBed => cold.InSomething == Locks.HeldState.Bed
                || (CharacterTask)Me.Task == CharacterTask.Rest && _mind.Behaviour == AiBehaviour.Sleep,
            // 123 IS_WORKING and 136 IS_WORKING_PRETEND share an evaluator that answers false (the thunk 14002fb1c, Verified), so 87 and 221 never
            // end by their list A.
            StateType.IsWorking or StateType.IsWorkingPretend => false,
            StateType.UsingTargetTurret or StateType.UsingAnyTurret => Settled(target),
            // 107 (FUN_14059a4b0, Verified) for a target that is not a building: inside its home building, false without a home (its empty hand is
            // no building's), so a squad whose house was sold does not lock up the bar it stands in.
            // A player-built home has no indoor volume in the sight map: within the home radius counts (engine choice).
            StateType.AmInsideTargetBuilding => _board.Home is { } inHome
                && (inHome.RuntimeKey is null ? _world.Sight.LocationBuildingOf(_slot) == inHome.Key
                    : Vector2.DistanceSquared(Flat(Me.Position), Flat(inHome.Position)) <= HomeRadius * HomeRadius),
            StateType.IsAtHome => AtHome(),
            // 95 (FUN_140997fe0): its status town is one of its faction's, a squad with no home town's too (the end of 127 Retreating fast).
            StateType.IsAtHomeTown => AtFactionTown(_system.Data, _world, HeldStatusTown(_system.Data, _world, cold, Me.Position), cold.Faction),
            // 36 and 94 (FUN_140507610): the squad's town with the home fallback against the status town; 32 (FUN_1405075d0) the town without it.
            StateType.AtDestinationTown or StateType.AtDestinationTown94 => SquadTown.Reached(_world, _system.Data, _slot, _mind.Squad, _board),
            StateType.HasDestinationTown => !SquadTown.Of(_world, _mind.Squad, _board, homeFallback: false).IsNone,
            StateType.AtATown => _system.TownAt(Me.Position) >= 0,
            // Any alarm of its town in reach (goal 210's own-faction filter is its desire's).
            StateType.AlarmsInTheVicinity => _system.AlarmOf(_world, _slot, TaskType.InvestigateAlarms) is not null,
            // FUN_140997c70: no leader, dead, down or crippled
            StateType.IsLeaderDown => SquadIntact.Down(_world.Characters, _mind.Squad.Leader)
                || _world.Characters.TryResolveNext(_mind.Squad.Leader, out int lead)
                && _world.Characters.Cold(lead) is { Medical.Crawling: true },
            // 72 of the character itself (its rows target it or a bed): never for one not of the player's faction, so an NPC's sleep rows
            // (98, 100, 175, 261) are never done.
            StateType.IsFullyRested => RowStates.FullyRested(_world, cold),
            StateType.HasOneWorkingArm => cold.Medical is not { } arms || arms.ArmWorks(left: true) || arms.ArmWorks(left: false),
            // 80 (evaluator 1405c7930, Verified): the medical left-arm byte +0x166; the lift rows 213, 240, 225, 246, 68 and 170 need it. States
            // 7 and 48 of those rows are the engine goals' that plan them (IDutyGoal.State).
            StateType.IsCarryingArmOk => cold.Medical is not { } carrier || Carrying.CarrySystem.LeftArmUsable(carrier),
            StateType.HasTwoWorkingArm => cold.Medical is not { } arms2 || arms2.BothArmsWork,
            // The turret goals' done test (149, 222, 234: list A "6*"): no enemy sensed, so guards man the turrets only while enemies come
            // (docs/simulation.md "AI", turrets).
            StateType.IsNoEnemiesInVicinity => !SensesEnemy(),
            // 26 IS_CROUCHING_OR_LYING (FUN_140599e90): false when crippled (a crawler: the flag is set with posture 2), else true staying low,
            // playing dead or in a bed; the two unidentified flag reads are not modelled.
            StateType.IsCrouchingOrLying => CharacterFacts.CrouchingOrLying(cold),
            // 141 (FUN_14060e640): the building to sleep in is private and a stranger stands in the home. 108 (FUN_14060e5e0): the same finder
            // without the public test.
            StateType.StrangersInHouseP => _system.StrangersInHouseP(_world, _mind.Squad, _slot),
            StateType.StrangersInHouse => _system.StrangersInHouse(_world, _mind.Squad, _slot),
            StateType.AllDoorsLocked => Locks.WardenGoals.AllDoorsLocked(_world, _slot, cold, _board),
            StateType.AtPackageTarget => AtPackageTarget(),
            // 76 (FUN_140792190): its announcement was delivered in the town it stands in and it says nothing now (129's list A).
            StateType.IsMessageDelivered => _system.MessageDelivered(_world, _slot),
            _ => DutyState(state, target) ?? HeldTrue(state),
        };

        /// <summary>
        /// A state the planner does not evaluate, as the engine-acted goal being planned answers it for its rows (<see cref="IDutyGoal.State"/>); null
        /// for any other goal or a state its system does not know.
        /// </summary>
        bool? DutyState(StateType state, in PlanTarget target) =>
            _duty is { } duty ? duty.Goal.State(_world, AskDuty(duty.Type, target), state) : null;

        /// <summary>
        /// States held true (moving, standing up, power, buildings, doors); an unlisted state is false.
        /// </summary>
        static bool HeldTrue(StateType state) => state switch
        {
            // Held true: moving, standing up, power and buildings; doors are the movement's and the lock-up round's (docs/simulation.md
            // "Planner"), but for the way into the destination (59, 168: Accessible).
            StateType.IsMovementAllowed or StateType.CanGetUp or StateType.IsBuildingComplete
                or StateType.MachineHasFreeOperatorSlot or StateType.IsReadyForAction
                or StateType.DoorIsOpen or StateType.DoorIsOpenHere or StateType.AtLocationBuildingDoor or StateType.AtCurrentLocationBuildingDoor
                or StateType.AtLocationBuildingDoorInside or StateType.AtLocationBuildingDoorOutside or StateType.LocationIsAccessible or StateType.DestinationNotBlockedByFortifications or StateType.AtLocationFortificationGate
                or StateType.DoorIsLockedAndImInside or StateType.DoorIsLockedAndImOutside or StateType.IsObjectMine
                or StateType.IsAlly or StateType.CrowdLimit8 or StateType.TargetStandingStill
                or StateType.IsMachineOutputEmpty or StateType.HasBuildingMaterials or StateType.BuildingHasBuildingMaterials => true,
            _ => false,
        };

        /// <summary>
        /// An enemy is sensed (the negation of <c>isNoEnemiesInVicinity</c>, <c>FUN_140597630</c>: AI <c>+0xbc</c> <c>numEnemies</c> non-zero,
        /// <b>Verified</b>): the character's senses as of its last look count an enemy (<see cref="CharacterFacts.Senses"/>); none before it.
        /// </summary>
        bool SensesEnemy() => CharacterFacts.Senses(_world, _slot) is { Enemies: > 0 };

        /// <summary>
        /// The target finders of the goals Meitou acts out (the spots, beds, seats, turrets and towns it already picks); none for the rest.
        /// </summary>
        public PlanTarget Find(TaskDataRow row, in PlanTarget from)
        {
            var type = row.Type;

            // A row an engine-acted goal's act-out carries out: its system's finder, which may find a character or a fixture.
            if (_duty is { } duty && duty.Acts(type)) return duty.Goal.Find(_world, AskDuty(type, from), out var found) > 0 ? found : default;

            switch (type)
            {
                case TaskType.MakeAnnouncementFast:
                    // Aimed at the squad's mission (targeting SQUAD_MISSION): the package target's town.
                    return _system.PackageTarget(_world, _mind.Squad, _board) is { Town.IsNone: false } aim
                        && TownPlace(_system.Data, _world, aim.Town) is { } place
                        ? new PlanTarget(Targets.Town, new Vector3(place.Centre.X, float.NaN, place.Centre.Y)) : default;
                case TaskType.StandAtShopkeeperNode or TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
                    or TaskType.StandAtGuardNodeHometownOutside or TaskType.StandAtGeneralNode or TaskType.StayInHome
                    or TaskType.HoldPosition:
                    // Staying home on its claimed chair, else at home.
                    bool staySeat = type == TaskType.StayInHome && _board.StaySeatClaims.Contains(_slot);
                    if (staySeat && _board.SeatClaims.TryGetValue(_slot, out var chair) && !_mind.SeatUnreachable)
                        return new PlanTarget(Targets.Seat, _mind.SeatHold?.Position ?? chair.Position);

                    if (_system.NodeGoalFindsNothing(_mind, _board, type)) return default;
                    return Spot(Targets.Spot, _system.SpotFor(_world, _slot, _mind, _board, AiBehaviour.Post, type));
                case TaskType.GoHomeAndGoToBed or TaskType.GoHomeAndGoToBedSecure:
                    // A character in a bed keeps it (the bed search FUN_1408cfe00, docs/game/locks.md "Bed search"): the target is where it lies.
                    if (_world.Characters.Cold(_slot) is { InSomething: Locks.HeldState.Bed })
                        return Spot(Targets.Bed, (Flat(Me.Position), true, Me.Position.Y, null, false));

                    if (_system.SpareBed(_world, _board, _mind, _slot) is { } spare)
                        return Spot(Targets.Bed, (Flat(spare.Position), true, spare.Position.Y, null, false));

                    if (!_system.HasBed(_world, _board, _mind, _slot)) return default;
                    return Spot(Targets.Bed, _system.SpotFor(_world, _slot, _mind, _board, AiBehaviour.Sleep, type));
                case TaskType.GoHomebuilding:
                    return Spot(Targets.Spot, _system.SpotFor(_world, _slot, _mind, _board, AiBehaviour.GoHome, type));
                case TaskType.WanderTown or TaskType.Shopping or TaskType.Wanderer:
                    {
                        var behaviour = TaskBehaviours.Of(type);
                        bool keeps = _mind.Goal?.Task.Type == type && _mind.Target is { } kept
                            && !(type == TaskType.WanderTown && _system.NoLongerOffered(_world, _board.HomeTown, kept));
                        var at = keeps ? _mind.Target : _system.TargetFor(_world, _world.Characters.IdOf(_slot), behaviour, _board.HomeTown, _mind);
                        if (at is not { } p) return default;
                        return new PlanTarget(type == TaskType.Wanderer ? Targets.Town : Targets.Spot,
                            type == TaskType.Wanderer ? p with { Y = float.NaN } : p);
                    }
                case TaskType.SitAround or TaskType.SitOnThrone:
                    // Reigning sits on a throne furniture, no target without one (FUN_1408cbd50)
                    return _board.SitClaims.TryGetValue(_slot, out var sit) && !_mind.SeatUnreachable
                        ? new PlanTarget(Targets.Seat, _mind.SitHold?.Position ?? sit.Spot.Position) : default;
                case TaskType.RelaxInTownPackage:
                    return _board.SeatClaims.TryGetValue(_slot, out var seat) && !_mind.SeatUnreachable
                        ? new PlanTarget(Targets.Seat, _mind.SeatHold?.Position ?? seat.Position) : default;
                case TaskType.AutoLabouringMines or TaskType.AutoLabouringMinesPretend:
                    // The building it works at: the one it walks to now, else the one whose slot it holds, else the pick it will make (the same roll,
                    // AiMind.WorkEpoch), its own slot counted free: a task that ended left the operators before the finder looks.
                    if (_mind.Behaviour == AiBehaviour.Work && _mind.Goal?.Task.Type == type && _mind.Target is { } current)
                        return new PlanTarget(Targets.Work, current);

                    if (_mind.Goal?.Task.Type == type && _mind.WorkPost is { } held)
                        return new PlanTarget(Targets.Work, new Vector3(held.Position.X, float.NaN, held.Position.Z));

                    return _system.PickWork(_world, _world.Characters.IdOf(_slot), WorkTownOf(_mind),
                            _mind.WorkEpoch + (_mind.WorkActive ? 1 : 0), type, held: _mind.WorkPost) is { } work
                        ? new PlanTarget(Targets.Work, new Vector3(work.Position.X, float.NaN, work.Position.Z)) : default;
                case TaskType.GetRidOfResourcesInMyInventory or TaskType.EmptyMachineOutputs or TaskType.DitchAllResources:
                    // Rows 114, 113 and 242 share the finder FUN_1405a59a0: the nearest storage taking a carried item (TownDutySystem.DitchStore, a
                    // read-only look here).
                    return _world.SystemOf<Kidnap.TownDutySystem>() is { } duties && _world.Characters.Cold(_slot) is { } carrier
                        && duties.DitchStore(_world, _mind.Squad, carrier, Me.Position, register: false) is var (_, spot)
                        ? new PlanTarget(Targets.Store, new Vector3(spot.X, float.NaN, spot.Y)) : default;
                case TaskType.WantToFillMachine:
                    // Row 94 (FUN_14059d9b0): a loose item, a storage or a producer holding what the target machine's inputs need.
                    return MachineAt(from) is { } wanting && _world.Characters.Cold(_slot) is { } filler
                        && Production.FillSources.Find(_world, _system.Data, wanting, filler, Me.Position, Workplaces()) is { } source
                        ? SourceTarget(source) : default;
                case TaskType.ManATurret or TaskType.ManATurretOnBuilding or TaskType.ManATurretPlayerJob or TaskType.UseTurret:
                    return _board.TurretClaims.TryGetValue(_slot, out int t) && (uint)t < (uint)_board.Turrets.Count
                        && _board.Turrets[t].Turret is { } turret
                        ? new PlanTarget(Targets.Turret, TurretSpot(_world, turret)) : default;
            }

            return default;
        }

        /// <summary>
        /// The claimed workstation or training dummy at <paramref name="at"/> that the character pretend-operates (staying home or sitting around);
        /// null for a chair or any other target.
        /// </summary>
        Data.World.HomeSpot? PretendedSeat(Vector3 at)
        {
            if (_board.SeatClaims.TryGetValue(_slot, out var stay) && Pretended(stay.Kind) && stay.Position == at) return stay;
            if (_board.SitClaims.TryGetValue(_slot, out var sit) && Pretended(sit.Spot.Kind) && sit.Spot.Position == at) return sit.Spot;
            return null;
        }

        /// <summary>
        /// <see cref="StateType.IsAtHome"/> (AI::isAtHome, FUN_1409996a0, <b>Verified</b>): inside a building of Ownerships +0x58, or outdoors in a
        /// town of it. Meitou checks Home and OwnHome (bar packages set Home to the bar while StayInHome uses OwnHome), each by
        /// <see cref="AtHomeBuilding"/>.
        /// </summary>
        bool AtHome()
        {
            if ((_board.Home is null && _board.OwnHome is null) || _mind.HomeUnreachable) return true;

            return (_board.Home is { } home && AtHomeBuilding(home))
                || (_board.OwnHome is { } ownHome && !ReferenceEquals(ownHome, _board.Home) && AtHomeBuilding(ownHome));
        }

        /// <summary>
        /// Whether the bound character is at <paramref name="home"/>: inside the town building, or within <see cref="HomeRadius"/>
        /// (<see cref="CampHomeReach"/> when nest-camp furniture stands around it). A player-built home has no indoor volume in the sight map.
        /// </summary>
        bool AtHomeBuilding(Data.World.TownBuilding home)
        {
            if (home.RuntimeKey is null && _world.Sight.LocationBuildingOf(_slot) == home.Key) return true;

            float radius = CampHomeReach(home);
            return Vector2.DistanceSquared(Flat(Me.Position), Flat(home.Position)) <= radius * radius;
        }

        /// <summary>
        /// The horizontal reach around <paramref name="home"/> that counts as at home: <see cref="HomeRadius"/>, or when nest-camp furniture
        /// stands around it at least <see cref="CampHomeRadius"/> and <see cref="WorkReach"/> past the farthest piece, so a resident walking to or
        /// using an outer piece never steps outside its own home and loops back (#1936).
        /// </summary>
        float CampHomeReach(Data.World.TownBuilding home)
        {
            var furniture = _world.NestBuildings.FurnitureOf(home.Key);
            if (furniture.Count == 0) return HomeRadius;

            float radius = CampHomeRadius;
            var origin = Flat(home.Position);

            for (int k = 0; k < furniture.Count; k++)
            {
                float reach = Vector2.Distance(origin, Flat(furniture[k].Position)) + WorkReach;
                if (reach > radius) radius = reach;
            }

            return radius;
        }

        /// <summary>
        /// Whether the bound character is at its claimed pretended piece (a workstation or training dummy): the test the act-out uses
        /// (<see cref="ReachesPiece"/>, docs/game/ai-tasks.md "Town goals").
        /// </summary>
        bool AtPretendedSeat(Data.World.HomeSpot piece) => _system.ReachesPiece(_world, in Me, piece);

        /// <summary>
        /// A spot as the act-out walks to it: one on a floor over a hole furniture cuts is at the nearest floor point (<see cref="GoToSpot"/>).
        /// </summary>
        PlanTarget Spot(byte kind, (Vector2 Target, bool Home, float? Floor, float? Yaw, bool Watch) s)
        {
            if (s.Floor is { } y && _world.Walkability.FloorNear(s.Target.X, s.Target.Y, y, FloorSlack) is { } floor) return new(kind, floor);
            return new(kind, new Vector3(s.Target.X, s.Floor ?? float.NaN, s.Target.Y));
        }
    }
}