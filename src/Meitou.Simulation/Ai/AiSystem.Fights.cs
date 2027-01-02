using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The combat goals of an NPC's lists as priority-3 goals of the chooser (<c>chooseGoal</c> <c>FUN_140510ef0</c>, docs/game/ai-tasks.md "Combat
/// goals"): 16, 21, 144 and 34 attack whom their finder takes, 143, 15 and 288 the attacker of a squad mate or an ally in a fight (row 13,
/// <c>AI::findAttackerOf</c>). The think weighs them with every other goal (desire x finder factor x weight x crowding, x1.25 for the current one)
/// and writes only its own mind's request (<see cref="AiMind.FightTarget"/>); the serial step starts the fight.
/// </summary>
public sealed partial class AiSystem
{
    #region State

    /// <summary>
    /// Resolved in the serial step, read by the think (null before the first tick: no finder finds anything).
    /// </summary>
    AggroSystem? _aggro;

    /// <summary>
    /// Set by a think that asked for a fight (AiMind.FightTarget).
    /// </summary>
    /// <summary>
    /// Per-partition mailbox for slots asking to leave a fight or foreign task during parallel think.
    /// </summary>
    readonly SlotMailbox _leaveMailbox = new();

    /// <summary>
    /// Per-partition mailbox for slots asking to start a fight during parallel think.
    /// </summary>
    readonly SlotMailbox _fightMailbox = new();

    /// <summary>
    /// Reused scratch list for draining <see cref="_fightMailbox"/> in ascending slot order.
    /// </summary>
    readonly List<int> _fightRequests = [];

    /// <summary>
    /// Set by <see cref="AskFight"/> when a fight request is posted.
    /// </summary>
    int _fighting;

    /// <summary>
    /// Slots currently holding a Self preservation turret (<see cref="AiMind.Guard"/>), maintained by <see cref="ClaimGuards"/> so steady-state
    /// ticks avoid scanning every mind slot when no new guard request arrived.
    /// </summary>
    readonly List<int> _guardSlots = [];

    #endregion

    #region Hold's goal

    /// <summary>
    /// Goal 16 Attacking enemies as the Hold standing order adds it to a player-faction character's own list (<c>FUN_1405caa50</c> case 0xc,
    /// <b>Verified</b>: priority 3, weight 1.0 <c>DAT_14167c308</c>, hours 0 to 100, after the entries setupAI made, unless the list holds a 16,
    /// <c>FUN_140507440</c>; turned off, the list's 16 goes, <c>FUN_140507390</c>). Standing orders are the player faction's only (the function returns
    /// at its top for any other).
    /// </summary>
    internal static readonly AiGoal HoldAttackGoal =
        new(new AiTask("", "ATTACK_ENEMIES", TaskType.AttackEnemies, TaskPriority.Urgent, TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, 1f);

    /// <summary>
    /// The Hold entry of a player-faction mind's own list (<see cref="HoldAttackGoal"/>), null without it: there while the Hold toggle is on
    /// (CharStats <c>+0x12b</c>, which the standing order writes with the entry; sneaking leaves it, 16's desire is 0 then) and the list holds no 16 of
    /// its own. Derived from the toggle, so nothing more is kept, saved or hashed. A pure read.
    /// </summary>
    internal static AiGoal? HoldGoalOf(CharacterCold cold, AiMind mind)
    {
        if (!mind.Player || (cold.Orders & CharacterOrders.Hold) == 0) return null;

        foreach (var g in mind.RaceGoals)
        {
            if (g.Task.Type == TaskType.AttackEnemies) return null;
        }

        return HoldAttackGoal;
    }

    #endregion

    #region Desire

    /// <summary>
    /// Row 41's desire (<c>DAT_141682ad0</c>).
    /// </summary>
    const float MasterDesire = 2;

    /// <summary>
    /// A combat goal's desire before its finder (docs/game/ai-tasks.md "Combat goals" and "Desire and commitment"): 16 <c>scoreAttackEnemies</c> is 0
    /// while Passive, sneaking outside a fight or not standing; 15 / 288 <c>scoreProtectAllies</c> (<c>FUN_140599b90</c>, <b>Verified</b>) 0 while
    /// Passive (even in a fight), while sneaking and not in combat mode and for a slave holding job 187 (<see cref="HoldsJob187"/>), x0.5 while
    /// carrying (a carrier on a town errand); the desire of 15 / 288 is the finder's first ally above 0,
    /// uncapped (<see cref="ProtectScan"/>), and 143's the same (AI slot 14 asks 15's finder whatever the row; 143's own finder only multiplies),
    /// the rest 1 (144's 0.5 is its profile's). The finder's factor multiplies it (<see cref="FightPick"/>).
    /// A character that cannot fight wants none: no working fighter, or no working arm (row 4's desire 0, <see cref="SelfPreservation.AttackDesire"/>:
    /// every combat goal plans through 4); a crawler and a turret's gunner none but a protect goal, on row 4's terms (<see cref="ProtectsCrawling"/>).
    /// </summary>
    float FightDesire(World world, int slot, TaskType type, Squad squad, Blackboard? board, TaskTargetType targeting)
    {
        if (world.Characters.Cold(slot) is not { Fighter.CanAttack: true, Medical: { } medical } cold) return 0;
        if (Protects(type) ? !ProtectsCrawling(world, slot, cold) : medical.Crawling || cold.Gunning is not null) return 0;

        if (SelfPreservation.AttackDesire(cold, immediate: true) <= 0) return 0;

        bool passive = (cold.Orders & CharacterOrders.Passive) != 0;
        bool sneaking = (cold.Orders & CharacterOrders.Sneak) != 0 && !cold.InCombat;
        return type switch
        {
            TaskType.AttackEnemies => passive || sneaking || medical.Prone ? 0 : 1,
            TaskType.ProtectAllies or TaskType.ProtectAlliesStayInTown => ProtectGoalDesire(world, slot, type, squad, cold, passive || sneaking),
            // 143 registers the same desire, AI slot 14 (FUN_140599b90, Verified): it asks 15's finder, not 143's own squad scan.
            TaskType.ProtectOwnSquad => ProtectGoalDesire(world, slot, TaskType.ProtectAllies, squad, cold, passive || sneaking),
            // 41's desire is the constant 2 (AI slot 0x178, FUN_1406415d0, Verified): the slave's Slave list weighs it above the other fighting goals.
            TaskType.AttackEnemiesOfMySlavemaster => MasterDesire,
            TaskType.Bodyguard => BodyguardDesire(world, slot, squad, board, targeting),
            _ => 1,
        };
    }

    /// <summary>
    /// Whether a crawling character can take up a protect goal: rows 15 and 13 and their attack 4 are in the crippled repertoire (0x40), and no
    /// desire, finder or state of the chain tests posture but row 4's (<c>FUN_1405a4260</c>, <b>Verified</b>): a crippled character answers 0.1
    /// with a threat within 40 (Character <c>+0x2b0</c>) or when it is of the player's faction; an NPC without one 0 (unless its CharStats
    /// <c>+0x450</c> flags <c>FUN_1402b2b50</c> / <c>FUN_1402b2b90</c> or <c>FUN_140506960</c> hold, not modelled). Any other character can; a
    /// turret's gunner too, whose turret goal or job competes with them on its rung.
    /// </summary>
    bool ProtectsCrawling(World world, int slot, CharacterCold cold) =>
        cold.Medical is not { Crawling: true } || DecisionSystem.Decides(cold)
            || _combat is { } combat && Bodies.CharacterFacts.ImmediateThreat(combat, world, slot);

    /// <summary>
    /// The protect goals' desire: 0 for an idle character (passive or sneaking, or a slave holding job 187: a player character's list holds it, an
    /// NPC has a master's squad and its job not split off), else the finder's first ally value x0.5 while carrying (<see cref="FightDesire"/>).
    /// </summary>
    float ProtectGoalDesire(World world, int slot, TaskType type, Squad squad, CharacterCold cold, bool idle)
    {
        if (idle || HoldsJob187(cold)) return 0;

        return ProtectScan(world, slot, type, squad).First * (cold.Carrying.IsNone ? 1 : 0.5f);
    }

    /// <summary>
    /// A slave (state 1) holding job 187 (<c>FUN_140597380</c> with 0xbb in <c>FUN_140599b90</c>): a player character's list has it, an NPC has a
    /// master's squad and its job was not split off (<see cref="HoldsObedience"/>).
    /// </summary>
    static bool HoldsJob187(CharacterCold cold) => cold.SlaveState == 1 && (cold.IsPlayer || cold.SlaveMaster >= 0) && HoldsObedience(cold);

    /// <summary>
    /// 32 Self preservation's desire (AI slot 17 <c>FUN_140599d20</c>, <b>Verified</b>): the threat level
    /// (<see cref="Combat.CombatSystem.ThreatLevel"/>: 1 with a threat within 40, 0.7 with one within 181.7, else 0). Not the current goal, it is no
    /// candidate while no threat is on the senses' list (<see cref="Combat.CombatSystem.Threatened"/>): the scorer drops it before any plan, its list
    /// A <c>!159</c> holding, its finished test the base one and its effect test passing unasked (<c>FUN_14050df10</c>, <b>Verified</b>), so an
    /// <c>attackTarget</c> push alone (an alarm's investigator, a failed knock-out's target) weighs nothing; a crime's victim that witnesses the crime
    /// has the culprit on the list (<see cref="Perception.SenseBlock.Witnessed"/>). In its own fight the goal is kept while it is not
    /// done (its list A, a threat on its list at any distance, <c>FUN_140436720</c>; the plan step, <c>FUN_14050d970</c>): <b>engine</b>, a threat
    /// only beyond 181.7 keeps it at 0.7 at Meitou's re-think (the original does not weigh a running goal again).
    /// </summary>
    internal float SelfPreservationDesire(World world, int slot, AiMind mind)
    {
        if ((ThreatSource ?? _combat) is not { } source) return 0;

        bool holdsGoal = mind.Goal?.Task.Type == TaskType.SelfPreservation;
        if (!holdsGoal && !source.Threatened(world, slot)) return 0;

        float level = source.ThreatLevel(world, slot, out _);
        if (level > 0) return level;

        bool ownFight = holdsGoal && world.Characters.Cold(slot) is { InCombat: true } cold && OwnsFight(cold, mind);
        return ownFight && source.Threatened(world, slot) ? SelfPreservation.Attacking : 0;
    }

    #endregion

    #region Finders

    /// <summary>
    /// A combat goal's finder: its factor and the character it would fight (<see cref="CharacterId.None"/> with the factor 0). Attack goals:
    /// <see cref="AggroSystem.FindFoe"/>, factor 1 with a pick. Protect goals: <see cref="ProtectPick"/>. <paramref name="pending"/>: the fights the
    /// serial step started this tick, by target (<see cref="SendFights"/>). Reads only the last tick's state (any thread in the think).
    /// </summary>
    (float Factor, CharacterId Target) FightPick(World world, int slot, TaskType type, Squad squad, Blackboard? board,
        TaskTargetType targeting, IReadOnlyDictionary<int, int>? pending = null)
    {
        // An animal in a bed cannot plan any fight: the melee rows need it ready for action and standing, and no row of its repertoire gets it out of
        // the bed (docs/game/ai-tasks.md "Animals in beds").
        if (world.Characters.Cold(slot) is { } lying && Repertoire.StuckInBed(world, lying))
            return (0, CharacterId.None);

        if (type == TaskType.Bodyguard) return BodyguardPick(world, slot, squad, board, targeting, pending);
        if (Protects(type)) return ProtectPick(world, slot, type, squad, pending: pending);
        var foe = type switch
        {
            TaskType.SelfPreservation => SelfDefencePick(world, slot, pending),
            TaskType.AttackEnemies => _aggro?.FindFoe(world, slot, AggroSystem.FoeFinder.Enemies, pending),
            TaskType.AttackEnemiesAndNeutrals => _aggro?.FindFoe(world, slot, AggroSystem.FoeFinder.EnemiesAndNeutrals, pending),
            TaskType.TerritorialAggressionButDontLeaveHome => _aggro?.FindFoe(world, slot, AggroSystem.FoeFinder.Territory, pending),
            TaskType.AttackTroubleMakers => _aggro?.FindFoe(world, slot, AggroSystem.FoeFinder.TroubleMakers, pending),
            TaskType.AttackEnemiesOfMySlavemaster => _aggro?.FindFoe(world, slot, AggroSystem.FoeFinder.MasterEnemies, pending),
            _ => null,
        } ?? CharacterId.None;
        bool blocked = !foe.IsNone && (AttacksThroughRow(type) ? AttackRowBlocked(world, slot, foe) : SwimBarred(world, slot, foe));
        if (blocked) return (0, CharacterId.None);
        return (foe.IsNone ? 0 : 1, foe);
    }

    /// <summary>
    /// The attack goals whose plan is the melee row (4 Attacking, or 227 for an animal): 16, 21, 144 and 34 (docs/game/ai-tasks.md "Combat goals").
    /// </summary>
    static bool AttacksThroughRow(TaskType type) =>
        type is TaskType.AttackEnemies
            or TaskType.AttackEnemiesAndNeutrals
            or TaskType.TerritorialAggressionButDontLeaveHome
            or TaskType.AttackTroubleMakers;

    /// <summary>
    /// The attack goals whose finder takes an enemy in one place only, seen or heard now or not (<b>Verified</b>): 144 within 1.3 x the home town's
    /// radius (<c>FUN_14059fd70</c>), 34 in the looker's current town (<c>FUN_14099baa0</c>). Out of it they score 0, the running one too
    /// (<c>FUN_14050df10</c>), so the guard's next goal takes it back. A 144 without a home town has no such place and takes only an enemy seen or
    /// heard now (<c>FUN_14059fa70</c>, <b>Verified</b>); it goes by its finder as well.
    /// </summary>
    static bool BoundToPlace(TaskType type) => type is TaskType.TerritorialAggressionButDontLeaveHome or TaskType.AttackTroubleMakers;

    /// <summary>
    /// A combat goal's finder factor for the chooser (<see cref="FightPick"/>). The current goal whose fight runs (<see cref="OwnsFight"/>) is kept
    /// while its goal is not done (the original's plan step ends a goal only when its list A holds, its hours end or its row cannot run,
    /// <c>FUN_14050d970</c>, <b>Observed</b>; the running fight is the queued task its plan accepts): an attack goal while the looker senses an enemy
    /// (16's effect, state 6 <c>isNoEnemiesInVicinity</c>, <c>numEnemies</c>; engine reading for 21) and its fight has a target
    /// (<see cref="FightHasTarget"/>), or its finder still picks one; one bound to a place (<see cref="BoundToPlace"/>) only while its finder does,
    /// so a chase that leaves the place ends (#3985); a protect goal while its finder values a mate or ally above 0 (its own fight
    /// counts for 143: <c>FUN_14099a190</c>'s 0.01 floor), row 13 not asked again. A fight without a target is not kept by the enemy count: the
    /// scorer scores the current goal as desire x finder too (<c>FUN_14050df10</c> → <c>FUN_14060fd80</c>, <b>Observed</b>), a goal scoring 0
    /// is no candidate, and the pick (<c>FUN_140510650</c>) then plans another goal over the fight, which the plan step does not end; the count
    /// also holds enemies no longer seen or heard, which no finder picks, so the fighter stood in its stance until their entries decayed (#1035;
    /// docs/game/combat.md "Leaving a fight").
    /// </summary>
    float FightFactor(World world, int slot, TaskType type, AiMind mind, Blackboard board, TaskTargetType targeting)
    {
        if (mind.Goal?.Task.Type == type && world.Characters.Cold(slot) is { InCombat: true } cold && OwnsFight(cold, mind))
        {
            if (type == TaskType.Bodyguard) return BodyguardPick(world, slot, mind.Squad, board, targeting).Factor;
            if (Protects(type)) return ProtectPick(world, slot, type, mind.Squad, attacker: false).Factor;
            if (!BoundToPlace(type) && _aggro?.SensesOf(slot) is { Enemies: > 0 } && FightHasTarget(world, slot)) return 1;
        }

        return FightPick(world, slot, type, mind.Squad, board, targeting).Factor;
    }

    /// <summary>
    /// Whether the character's fight has a target as of the last tick; true without a combat system (nothing then tells a fight without one).
    /// </summary>
    bool FightHasTarget(World world, int slot)
    {
        if ((ThreatSource ?? _combat) is not { } source) return true;

        return source.TargetOf(slot, world.Characters.Previous[slot].Generation).Slot >= 0;
    }

    /// <summary>
    /// Row 13 Attacking attackers of under 32 Self preservation (<c>AI::findAttackerOf</c> on the character itself, <c>FUN_14099c3b0</c>,
    /// <b>Verified</b>; <see cref="Combat.CombatSystem.BestAttackerOf"/> with the character as both subject and looker: its engaged list, its threats
    /// list and its own target, at any distance, best by the target score): the attacker it fights, <see cref="CharacterId.None"/> when none, when it cannot fight
    /// (no working fighter) or when deep water bars the fight (<see cref="SwimBarred(World, int, CharacterId)"/>). A crawling character's
    /// attacker is taken too: row 13 and its 4 are in the crippled repertoire, and 4's desire is 0.1 for it (<c>FUN_1405a4260</c>); a crippled NPC's
    /// 32 runs before (<see cref="SelfPreservationPlans"/>). A turret's gunner takes no shooter (its turret row wants only a melee threat gone;
    /// <b>engine</b>, kept from the old answer). <paramref name="pending"/>: the fights the serial step started this tick. Reads only the last
    /// tick's state (any thread in the think).
    /// </summary>
    internal CharacterId SelfDefencePick(World world, int slot, IReadOnlyDictionary<int, int>? pending = null) =>
        SelfDefencePick(world, slot, pending, out _);

    /// <summary>
    /// <see cref="SelfDefencePick(World, int, IReadOnlyDictionary{int, int}?)"/>; <paramref name="noneFound"/>: row 13's finder ran and took no one
    /// (<c>findAttackerOf</c> answers 0), the engine's own refusals (deep water, Hold's post, a gunner's shooter) aside.
    /// </summary>
    CharacterId SelfDefencePick(World world, int slot, IReadOnlyDictionary<int, int>? pending, out bool noneFound)
    {
        noneFound = false;
        var table = world.Characters;
        if ((ThreatSource ?? _combat) is not { } source) return CharacterId.None;

        if (table.Cold(slot) is not { Fighter.CanAttack: true } cold) return CharacterId.None;

        int foe = source.BestAttackerOf(world, slot, slot, pending);
        noneFound = foe < 0;
        if (noneFound) return CharacterId.None;

        var id = new CharacterId(foe, table.Previous[foe].Generation);
        if (SwimBarred(world, slot, id) || !PassesHoldPost(world, slot, cold, foe, source.StateOf(id))) return CharacterId.None;
        return cold.Gunning is not null && source.StateOf(id).Ranged ? CharacterId.None : id;
    }

    /// <summary>
    /// 32 Self preservation's plan (the planner's search from 32's effect <c>!39</c>, <see cref="SelfPreservation.Choose"/>, docs/game/ai-tasks.md
    /// "Combat goals", <b>Verified</b>): 13's fight on an attacker of its own, 35's run, 146's turret that 234's finder took
    /// (<see cref="GuardTurretPick"/>, asked of the serial claim through <see cref="AiMind.GuardAsk"/>), or none. Reads only the last tick's state.
    /// </summary>
    internal SelfPlan SelfPreservationPlan(World world, int slot, AiMind mind, float desire)
    {
        mind.GuardAsk = null;
        if (world.Characters.Cold(slot) is not { Medical: { } medical } me) return SelfPlan.None;

        var nodes = FightNodes(world, slot, mind, me, medical, desire);
        nodes = GuardNodes(world, slot, mind, me, medical, nodes, out var turret);
        var plan = SelfPreservation.Choose(nodes);
        if (plan == SelfPlan.Turret) AskGuard(mind, turret!);
        return plan;
    }

    /// <summary>
    /// The search's fight and run inputs: the level, 13's attacker (<see cref="SelfDefencePick(World, int, IReadOnlyDictionary{int, int}?, out bool)"/>),
    /// rows 4 and 262 (none in deep water: their <c>!me swim</c>; an animal's 227 has no such test) and row 35 (a player-faction mind's with its
    /// vetoes, <see cref="PlayerSideRowRunDesire"/>).
    /// </summary>
    SelfNodes FightNodes(World world, int slot, AiMind mind, CharacterCold me, Bodies.MedicalState medical, float desire)
    {
        float run = mind.PlayerSide ? PlayerSideRowRunDesire(world, slot, me, medical) : SelfPreservation.RunDesire(me, SelfPreservation.Walled(world, slot));
        bool swimming = me is { WaterState: 3, InSomething: Locks.HeldState.None } && me.Fighter?.IsAnimal != true;
        bool immediate = desire >= 1, intact = mind.Squad.Ai is not { Intact: false };
        var pick = SelfDefencePick(world, slot, null, out bool noneFound);

        return new SelfNodes
        {
            Level = desire,
            Attacker = !noneFound,
            Refused = pick.IsNone && !noneFound,
            Melee = swimming ? 0 : SelfPreservation.MeleeDesire(me, immediate, mind.PlayerSide, intact),
            Shoot = swimming ? 0 : SelfPreservation.ShootDesire(me, immediate, intact),
            Run = run,
            CanRun = SelfPreservation.CanRunAt(me, run),
        };
    }

    /// <summary>
    /// A character on Hold (standing order 12, <see cref="Orders.Holding"/>; only the player's have it) takes on only an attacker its post test
    /// accepts (<see cref="Orders.HoldPost"/>), in its own defence and in an ally's (row 13 under 32 and under the protect goals), as when the decision
    /// step's sources ran them (<b>engine</b>, kept with the move of 32 and 15 to the chooser). Reads the last tick's positions.
    /// </summary>
    static bool PassesHoldPost(World world, int slot, CharacterCold cold, int foe, in CombatSlot state)
    {
        if (!Orders.Holding(cold)) return true;

        var prev = world.Characters.Previous;
        bool crawls = world.Characters.Cold(foe)?.Medical?.Crawling == true || state.AttackTech >= 0;
        var post = Orders.HoldPointOf(cold, prev[slot].Position);
        return Orders.HoldPost(prev[slot].Position, post, prev[foe].Position, prev[foe].Velocity, prev[foe].Yaw, crawls, true);
    }

    /// <summary>
    /// Asks the serial step for the fight of a combat goal or of Self preservation (<see cref="FightPick"/>; <see cref="SendFights"/>), whose pick
    /// resolves 45 Bodyguard's target hand by <paramref name="targeting"/> (the goal's). Writes only its own mind.
    /// </summary>
    void AskFight(World world, int slot, TaskType type, AiMind mind, TaskTargetType targeting)
    {
        mind.FightTarget = FightPick(world, slot, type, mind.Squad, BoardOf(mind, mind.Squad), targeting).Target;
        mind.FightGoal = type;
        mind.FightTargeting = targeting;
        if (!mind.FightTarget.IsNone)
        {
            PostSlot(_fightMailbox, slot);
            Interlocked.Exchange(ref _fighting, 1);
        }
    }

    /// <summary>
    /// Asks for the fight of a combat goal or of Self preservation chosen over the AI's own running fight of another goal (<see cref="AskFight"/>,
    /// <see cref="AiMind.FightOver"/>). The original plans a chosen goal that is not the current one, and the plan search starts the plan's first
    /// task at once, which replaces the running task unless it is the same row on the same target (<c>FUN_140510650</c> →
    /// <c>FUN_14050fe10</c> → <c>FUN_14050d540</c> → the driver's <c>FUN_1405c6ec0</c>, same task <c>FUN_140506b10</c>; <b>Verified</b>,
    /// docs/game/combat.md "Leaving a fight"): a fighter whose Self preservation has nothing left takes up 15 Protect allies on the attacker of
    /// an ally its fight's own choice cannot reach. Writes only its own mind.
    /// </summary>
    void AskFightOver(World world, int slot, TaskType type, AiMind mind, TaskTargetType targeting)
    {
        AskFight(world, slot, type, mind, targeting);
        mind.FightOver = !mind.FightTarget.IsNone;
    }

    /// <summary>
    /// The act-out of a combat goal or of Self preservation's fight by a character that is not fighting: the Moving step toward a pick beyond the
    /// melee row's reach (<see cref="ClosesIn"/>), else it stands while the serial step starts the fight on the finder's pick (Self preservation's:
    /// row 13's attacker of itself; the combat system walks it there and fights). One on its Moving step whose pick came in reach walks on until
    /// that start takes the walk over (the original's fight starts on the frame its target is within 500, the mover still running,
    /// <b>Observed</b>, docs/game/combat.md "Leaving a fight"). The request is its own mind's.
    /// </summary>
    void ActFight(World world, int slot, AiMind mind, TaskType type, TaskTargetType targeting)
    {
        AskFight(world, slot, type, mind, targeting);
        if (ClosesIn(world, slot, mind)) return;
        if (!mind.FightTarget.IsNone && ClosingIn(world.Characters.Cold(slot)!, mind)) return;

        Become(world, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// The Moving step in front of a goal's fight (row 1, whose list A gives state 41; the melee row 4 needs it in list B, docs/game/ai-tasks.md):
    /// with its pick beyond the row's reach (<see cref="BeyondAttackRow"/>) the character asks no fight and moves to the pick
    /// (<see cref="MoveMode"/>); the think that finds the pick in reach starts the fight. <b>Observed</b> (original 1.0.65, harness, player
    /// characters; docs/game/combat.md "Leaving a fight"). No step where fortifications block the way (<see cref="Fortified"/>). True while the step
    /// runs.
    /// </summary>
    bool ClosesIn(World world, int slot, AiMind mind)
    {
        if (!BeyondAttackRow(world, slot, mind.FightTarget, out int foe)) return false;
        if (Fortified(world, slot, foe)) return false;

        var table = world.Characters;
        mind.FightTarget = CharacterId.None;
        byte mode = MoveMode(world, table.Cold(slot)!, foe);
        GoToSpot(world, slot, mind, Flat(table.Previous[foe].Position), GiveUp.Target, mode, slack: Within50Meters);
        return true;
    }

    /// <summary>
    /// Whether the Moving step cannot run because fortifications block the way to the pick in <paramref name="foe"/>: row 1's list B holds 90
    /// DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS as the melee row 4's does (TaskData, <b>Verified</b>), so an NPC person's plan gets past a locked
    /// gate, or a closed one it would bash, only through 90's providers, the gate bash or the wall smash (docs/game/locks.md "Gates"). The fight
    /// starts at once instead, and the lock system's check sends it to bash or gives the pick up (<see cref="Combat.PursuitSystem.BashesFirst"/>);
    /// a walk there stood at the gate and set out again for hours (#2135: Hungry Bandits outside a player's outpost after its turret gunner).
    /// Reads the last tick's positions.
    /// </summary>
    bool Fortified(World world, int slot, int foe)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if (_locks is not { } locks || _combat is not { } fights || table.Cold(slot) is not { } me) return false;

        var state = fights.StateOf(new CharacterId(slot, prev[slot].Generation));
        return Combat.PursuitSystem.PlansThroughLocks(me, state) && locks.BlockedForFight(world, prev[slot].Position, foe, prev[foe].Position, me);
    }

    /// <summary>
    /// Whether the melee row of a person's fight on <paramref name="pick"/> lacks state 41 (<c>isWithin50Meters</c>: the ground-plane distance
    /// under 500): the plan then has the Moving step in front. A character that would shoot (its crossbow in the ranged mode, an NPC's always on,
    /// rows 262 / 263, which do not need 41) and an animal (row 227, <see cref="AttackRowBlocked"/>) are left out. Reads the last tick's positions.
    /// </summary>
    static bool BeyondAttackRow(World world, int slot, CharacterId pick, out int foe)
    {
        foe = -1;
        var table = world.Characters;
        if (pick.IsNone || !table.TryResolveNext(pick, out foe) || table.Cold(slot) is not { } me) return false;
        if (me.Fighter is { IsAnimal: true } || me.Fighter?.Crossbow is not null && Orders.RangedMode(me)) return false;

        var mine = Flat(table.Previous[slot].Position);
        var theirs = Flat(table.Previous[foe].Position);
        return System.Numerics.Vector2.Distance(mine, theirs) >= Within50Meters;
    }

    /// <summary>
    /// The speed mode of the Moving step toward the character in <paramref name="foe"/> (<c>Task_Move</c>, docs/game/pathfinding.md "Force
    /// speed" and "Running after a moving target", <b>Verified</b>): the mover's mode at the task's start (<see cref="MoveStart.Start"/>: a player
    /// character's own, an NPC's by its package, force speed and load), a run while the target moves faster than 20
    /// (<see cref="SpeedMode.Chasing"/>). The movement adds the run under threat each tick (<see cref="MoveThreat"/>: an attack goal's own
    /// aggression is above 0, so 16, 21 and 144 always run).
    /// </summary>
    static byte MoveMode(World world, CharacterCold cold, int foe) => SpeedMode.Chasing(world.Characters, foe, MoveStart.Start(cold));

    #endregion

    #region States

    /// <summary>
    /// The reaches of the states <c>isWithin10Meters</c> (40) and <c>isWithin50Meters</c> (41): world units are decimetres, so 100 and 500 (the exe's
    /// literals, docs/game/ai-tasks.md "States").
    /// </summary>
    internal const float Within10Meters = 100, Within50Meters = 500;

    /// <summary>
    /// The state tests of the melee row's list B that can fail without a plan step in front of them (docs/game/ai-tasks.md, TaskData rows 4 and 227,
    /// <b>Verified</b>; states 139 and 140 <c>FUN_140598e90</c> / <c>FUN_140598ec0</c>: water state 3 of the character, of the target): a person's
    /// row 4 needs neither itself nor its target deep in the water (<see cref="CombatSystem.SwimBarred"/>); an animal's row 227 has no swim test but
    /// refuses an imprisoned target (78) and needs it within 500 (41). The accessibility and readiness states (27, 59, 60, 90, 37, 69) are the
    /// engine's own checks.
    /// </summary>
    internal static bool AttackRowBlocked(World world, int slot, CharacterId foe)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } me || !table.TryResolveNext(foe, out int f) || table.Cold(f) is not { } target)
            return false;

        if (me.Fighter?.IsAnimal != true) return CombatSystem.SwimBarred(me, target, focused: false);

        if (target.IsImprisoned) return true;

        var mine = Flat(table.Previous[slot].Position);
        var theirs = Flat(table.Previous[f].Position);
        return System.Numerics.Vector2.Distance(mine, theirs) >= Within50Meters;
    }

    /// <summary>
    /// The other fights' plans (13 Attacking attackers of under Self preservation and the protect goals, 41's) reach the melee row through state 7,
    /// whose providers 4, 5 and 61 all need the target out of deep water (<see cref="CombatSystem.SwimBarred"/>): no plan on such a foe.
    /// </summary>
    static bool SwimBarred(World world, int slot, CharacterId foe)
    {
        var table = world.Characters;
        return table.Cold(slot) is { } me && table.TryResolveNext(foe, out int f) && CombatSystem.SwimBarred(me, table.Cold(f), focused: false);
    }

    /// <summary>
    /// State 12 <c>isAlliesFighting</c> (<c>FUN_14099a350</c>, <b>Verified</b>): any entry of the looker's senses tagged ALLY and not KO (sense
    /// filter 1, 8; seen, heard or remembered) whose fight threat (<c>FUN_14099a190</c>, <see cref="Combat.CombatSystem.FightThreat"/>) is above 0.
    /// Row 244 Grabbing food needs it false; only the food errand (<see cref="Kidnap.TownDutySystem"/>) asks it, the planner's rows 13, 15, 288 and
    /// 234 have their own finders (<see cref="ProtectPick"/>), so <c>PlanContext.Holds</c> leaves the state false.
    /// </summary>
    internal bool AlliesFighting(World world, int slot)
    {
        var prev = world.Characters.Previous;
        if (_combat is not { } fights || _aggro is not { } look || look.SensesOf(slot) is not { } senses) return false;
        foreach (var e in senses.Entries)
        {
            int a = e.Target;
            if (a == slot || (e.Tags & (SenseTag.Ally | SenseTag.Ko)) != SenseTag.Ally) continue;
            if ((uint)a >= (uint)prev.Length || !prev[a].Alive || prev[a].Generation != e.Generation) continue;
            if (fights.FightThreat(world, a, look.SensesOf(a)) > 0) return true;
        }

        return false;
    }

    #endregion

    #region Protect goals

    /// <summary>
    /// The x0.1 on an owned character's fight threat (<c>DAT_14167fad0</c>).
    /// </summary>
    const float OwnedFactor = 0.1f;

    /// <summary>
    /// Whether a combat goal defends someone (its plan row is 13 Attacking attackers of, a defence) rather than attacking (row 4 / 16).
    /// </summary>
    static bool Protects(TaskType type) =>
        type is TaskType.ProtectOwnSquad or TaskType.ProtectAllies or TaskType.ProtectAlliesStayInTown or TaskType.Bodyguard;

    /// <summary>
    /// The protect goals' finders and their plan row 13 (docs/game/ai-tasks.md "Combat goals", <b>Verified</b> finders): 143 PROTECT_OWN_SQUAD
    /// (<c>FUN_14099d510</c>) values each squad mate that is the looker or that its last look sensed now (seen or heard, <c>FUN_140855960</c> with
    /// flag 1), 15 / 288 PROTECT_ALLIES (<c>FUN_14099ca10</c>, the same for both) each entry of its senses tagged ALLY (same faction or relation 50
    /// or more), not down, seen or heard now, a slave or escaped slave only where the looker may help one (<see cref="SlaveHelpAllowed"/>), by its
    /// fight threat (<c>FUN_14099a190</c>, <see cref="Combat.CombatSystem.FightThreat"/>), weighed by distance and Help Allies for a player-faction
    /// looker only (<see cref="ScanAllies"/>). The best (the first on a tie), capped at 1.2, is the factor (<see cref="ProtectPick"/>). 143 falls back
    /// to the looker's owned characters at x0.1 (<see cref="OwnedFallback"/>), 15 / 288 to theirs (<see cref="OwnedScan"/>). The first entry above
    /// 0 comes back too: 15 / 288's desire (<c>FUN_140599b90</c> asks the finder to stop at it, uncapped). Reads only the last tick's state (any
    /// thread in the think).
    /// </summary>
    internal (int Best, float Value, float First) ProtectScan(World world, int slot, TaskType type, Squad squad)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if (_combat is not { } fights || _aggro is not { } look || look.SensesOf(slot) is not { } senses || table.Cold(slot) is not { } me)
            return (-1, 0, 0);

        int best = -1;
        float value = 0, first = 0;
        if (type == TaskType.ProtectOwnSquad)
        {
            foreach (var m in squad.Members)
            {
                if ((uint)m.Slot >= (uint)prev.Length || !prev[m.Slot].Alive || prev[m.Slot].Generation != m.Generation
                    || m.Slot != slot && !senses.Knows(m, now: true))
                    continue;

                float v = fights.FightThreat(world, m.Slot, look.SensesOf(m.Slot));
                if (v > value) (best, value) = (m.Slot, v);
            }

            if (best < 0) (best, value, first) = OwnedFallback(world, slot, squad, fights, look, senses);
        }
        else
        {
            (best, value, first) = ScanAllies(world, slot, me, fights, look, senses);
            if (best < 0) (best, value, first) = OwnedScan(world, slot, squad, fights, look, senses);
        }

        return (best, value, first);
    }

    /// <summary>
    /// The first loop of 15 / 288's finder (<c>FUN_14099ca10</c>, <b>Verified</b>): over the sensed entries tagged ALLY, not KO or imprisoned, seen
    /// or heard at the last look, alive, a slave or escaped slave only where the looker may help one (<see cref="SlaveHelpAllowed"/>, asked once,
    /// for the first), each worth its fight threat (<see cref="CombatSystem.FightThreat"/>), weighed for a player-faction looker
    /// (<see cref="PlayerFactionWeigh"/>); 0 or less skips it. The best (the first on a tie), and the first above 0, which the desire
    /// <c>FUN_140599b90</c> takes (the finder called to stop at it, uncapped).
    /// </summary>
    (int Best, float Value, float First) ScanAllies(World world, int slot, CharacterCold me, CombatSystem fights, AggroSystem look, SenseBlock senses)
    {
        var table = world.Characters;
        var prev = table.Previous;
        bool player = me.IsPlayer || data.IsPlayerFaction(world, me.Faction);
        var guardTown = world.TownProtectsShopsFix && !player
            ? Crime.CrimeSystem.GuardHomeTown(world, data.Relations, data, me, prev[slot].Position)
            : CampaignTown.None;
        int best = -1;
        float value = 0, first = 0;
        bool slaveChecked = false, slaveAllowed = false;
        foreach (var e in senses.Entries)
        {
            int a = e.Target;
            if (a == slot || !e.Now || (e.Tags & (SenseTag.Ko | SenseTag.Imprisoned)) != 0 || (uint)a >= (uint)prev.Length
                || !prev[a].Alive || prev[a].Generation != e.Generation || table.Cold(a) is not { } ally)
                continue;

            bool isAlly = (e.Tags & SenseTag.Ally) != 0;
            if (!isAlly && (guardTown.IsNone || (e.Tags & SenseTag.Enemy) != 0
                || !Crime.CrimeSystem.TownProtectsCharacter(world, data.Relations, data, ally, guardTown, me.Faction)))
            {
                continue;
            }

            if (ally.SlaveState is 1 or 2)
            {
                if (!slaveChecked) (slaveChecked, slaveAllowed) = (true, SlaveHelpAllowed(world, look, me, prev[slot].Position));
                if (!slaveAllowed) continue;
            }

            float v = fights.FightThreat(world, a, look.SensesOf(a));
            if (player) v = PlayerFactionWeigh(world, slot, a, me, ally, v);
            if (v <= 0) continue;

            if (first <= 0) first = v;
            if (v > value) (best, value) = (a, v);
        }

        return (best, value, first);
    }

    /// <summary>
    /// A player-faction looker's weighing of an ally in 15 / 288's finder (<c>FUN_14099ca10</c>, its branch for a looker whose faction is the
    /// player's, <c>+0x250</c>; <b>Verified</b>): the threat x <c>clamp((1000 - d^2) / 990, 0.1, 1)</c> by the squared distance d^2 between the two
    /// (<c>FUN_1409b2380</c> with 10, 1000 and 0.1: 1 within 3.2 units, 0.1 from 30); an ally of another faction counts only with the Help Allies
    /// option the looker follows (<see cref="SquadAi.Help"/>, <c>DAT_142134690 + 0x111</c>; <see cref="SquadAiRules.For"/>), and then
    /// squared. An NPC looker skips the branch: no distance factor,
    /// and an ally of any faction counts at its threat.
    /// </summary>
    static float PlayerFactionWeigh(World world, int slot, int other, CharacterCold me, CharacterCold ally, float threat)
    {
        var prev = world.Characters.Previous;
        float distanceSquared = System.Numerics.Vector3.DistanceSquared(prev[slot].Position, prev[other].Position);
        float v = threat * Math.Clamp((distanceSquared - 1000f) / (10f - 1000f), 0.1f, 1f);
        if (ally.Faction == me.Faction) return v;

        return (SquadAiRules.For(world, me) & SquadAi.Help) != 0 ? v * v : 0;
    }

    /// <summary>
    /// The slave-defender gate of 15 / 288's finder (<c>FUN_140997e80</c>, <b>Verified</b>): whether the helper standing at <paramref name="at"/> may
    /// come to the defence of a slave or escaped slave: its faction is a bandit one, or it is in no town (its status town), or that town's owner books no bounties
    /// (a lawful town's people leave slaves to their fate). True without towns or relations.
    /// </summary>
    bool SlaveHelpAllowed(World world, AggroSystem look, CharacterCold helper, System.Numerics.Vector3 at)
    {
        var relations = look.Relations;
        if (relations is null) return true;
        if (relations.Knows(helper.Faction) && relations.Record(helper.Faction).FundamentalType == Meitou.Data.Gameplay.FundamentalType.Bandit)
            return true;

        var town = HeldStatusTown(data, world, helper, at);
        if (town.Site < 0) return true;

        int owner = data.FactionOfSite(town.Site);
        return !(relations.Knows(owner) && relations.Record(owner).BooksBounties);
    }

    /// <summary>
    /// The second loop of 15 / 288's finder (<c>FUN_14099ca10</c>, <b>Verified</b>), run only when no sensed ally had a value above 0: the characters
    /// of the Ownerships list (<c>FUN_1407956a0(character) + 0x10</c>; for a squad of NPCs the slaves it owns,
    /// <see cref="CharacterCold.SlaveMaster"/>; what fills it is <b>Observed</b> from the medic finder's slave pass) that the looker senses now, that
    /// are not down and below slave state 2, valued at their fight threat x 0.1 (<c>DAT_14167fad0</c>), not those whose own target is an ally of the
    /// looker (<c>FUN_140998790</c>, relation 50). The best, the first above 0 for the desire's stop-at-first call.
    /// </summary>
    (int Best, float Value, float First) OwnedScan(World world, int slot, Squad squad, CombatSystem fights, AggroSystem look, SenseBlock senses)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int best = -1;
        float value = 0, first = 0;
        var entries = senses.Entries;
        for (int k = 0; k < entries.Count; k++)
        {
            var e = entries[k];
            if (!e.Now) continue;
            int s = e.Target;
            if (s == slot || (uint)s >= (uint)prev.Length || !prev[s].Alive || prev[s].Generation != e.Generation) continue;
            if (table.Cold(s) is not { SlaveState: < 2, SlaveMaster: >= 0 } owned || owned.SlaveMaster != squad.Id) continue;
            if (CharacterFacts.Down(owned) || TargetsAnAlly(world, slot, s)) continue;
            float v = fights.FightThreat(world, s, look.SensesOf(s)) * OwnedFactor;
            if (v > value) (best, value) = (s, v);
            if (first == 0 && v > 0) first = v;
        }

        return (best, value, first);
    }

    /// <summary>
    /// 143's fallback when no squad mate scores (<c>FUN_14099d510</c>, <b>Verified</b>): the looker's Ownerships list, the characters the looker
    /// senses now (no state or down filter, unlike 15 / 288's <see cref="OwnedScan"/>), by their fight threat x 0.1 (<see cref="OwnedFactor"/>); the
    /// best (the first on a tie), the first above 0 for the stop-at-first call.
    /// </summary>
    (int Best, float Value, float First) OwnedFallback(World world, int slot, Squad squad, CombatSystem fights, AggroSystem look, SenseBlock senses)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int best = -1;
        float value = 0, first = 0;
        var entries = senses.Entries;
        for (int k = 0; k < entries.Count; k++)
        {
            var e = entries[k];
            if (!e.Now) continue;
            int s = e.Target;
            if (s == slot || (uint)s >= (uint)prev.Length || !prev[s].Alive || prev[s].Generation != e.Generation) continue;
            if (table.Cold(s) is not { SlaveMaster: >= 0 } owned || owned.SlaveMaster != squad.Id) continue;
            float v = fights.FightThreat(world, s, look.SensesOf(s)) * OwnedFactor;
            if (v > value) (best, value) = (s, v);
            if (first == 0 && v > 0) first = v;
        }

        return (best, value, first);
    }

    /// <summary>
    /// Whether the character in <paramref name="owned"/> fights someone whose faction is the looker's or its ally (relation 50; <c>FUN_140998790</c>
    /// over <c>FUN_1406b2630</c>).
    /// </summary>
    bool TargetsAnAlly(World world, int looker, int owned)
    {
        var fights = _combat;
        var id = new CharacterId(owned, world.Characters.Previous[owned].Generation);
        if (fights?.TargetOf(owned, id.Generation) is not { Slot: >= 0 } t) return false;

        if ((uint)t.Slot >= (uint)world.Characters.HighWater || world.Characters.Cold(t.Slot) is not { } target)
            return false;

        if (world.Characters.Cold(looker) is not { } me) return false;

        if (target.Faction == me.Faction) return true;

        return data.Relations.Knows(target.Faction) && data.Relations.Knows(me.Faction) && data.Relations.IsAlly(me.Faction, target.Faction);
    }

    /// <summary>
    /// The protect goals' finder factor and their plan row 13 (<see cref="ProtectScan"/> is the finder). The best's value, capped at 1.2, is the
    /// factor; then row 13 (<c>AI::findAttackerOf</c>, <see cref="Combat.CombatSystem.BestAttackerOf"/>) takes that one's attacker within 150 of it
    /// that is not the looker's ally, best by the target score; none, one deep water bars (<see cref="SwimBarred(World, int, CharacterId)"/>), or
    /// one a holding looker's post test refuses (<see cref="PassesHoldPost"/>) fails the plan (factor 0). Without <paramref name="attacker"/> only
    /// the finder's value (row 13 not asked, the target none). Reads only the last tick's state (any thread in the think).
    /// </summary>
    (float Factor, CharacterId Target) ProtectPick(
        World world, int slot, TaskType type, Squad squad, bool attacker = true, IReadOnlyDictionary<int, int>? pending = null)
    {
        var (best, value, _) = ProtectScan(world, slot, type, squad);
        var prev = world.Characters.Previous;
        if (best < 0 || _combat is not { } fights) return (0, CharacterId.None);
        if (!attacker) return (MathF.Min(value, CombatSystem.ProtectCap), CharacterId.None);
        int foe = fights.BestAttackerOf(world, best, slot, pending);
        if (foe < 0) return (0, CharacterId.None);

        var id = new CharacterId(foe, prev[foe].Generation);
        bool barred = SwimBarred(world, slot, id) || world.Characters.Cold(slot) is not { } me
            || !PassesHoldPost(world, slot, me, foe, fights.StateOf(id))
            || SuppressesAllyTownFight(world, slot, me, squad, best, foe);
        return barred ? (0, CharacterId.None) : (MathF.Min(value, CombatSystem.ProtectCap), id);
    }

    /// <summary>
    /// Whether <see cref="World.NoNpcAllyTownFights"/> stops an NPC in <paramref name="slot"/> from attacking <paramref name="foe"/> to defend a
    /// human-faction ally <paramref name="ally"/>: true when the looker is an NPC resident of a non-player town whose owner is (or is allied with)
    /// <paramref name="foe"/>'s NPC faction and not hostile to the looker's faction, so one player's crime in a city does not drag resident NPCs
    /// (such as Shinobi Thieves) and town guards into a brawl.
    /// </summary>
    bool SuppressesAllyTownFight(World world, int slot, CharacterCold me, Squad squad, int ally, int foe)
    {
        if (!world.NoNpcAllyTownFights || me.IsPlayer || data.IsPlayerFaction(world, me.Faction)) return false;

        var table = world.Characters;
        if (table.Cold(ally) is not { } ac || (!ac.IsPlayer && !data.IsPlayerFaction(world, ac.Faction))) return false;
        if (table.Cold(foe) is not { } fc || fc.IsPlayer || data.IsPlayerFaction(world, fc.Faction)) return false;
        if (!data.Relations.Knows(me.Faction) || !data.Relations.Knows(fc.Faction) || data.Relations.IsHostile(me.Faction, fc.Faction)) return false;

        var town = SquadTown.OwnedHome(world, squad) ?? CampaignTown.None;
        if (town.IsNone) town = HeldStatusTown(data, world, me, table.Previous[slot].Position);
        if (town.Site < 0) return false;

        int townOwner = data.FactionOfSite(town.Site);
        if (townOwner < 0 || !data.Relations.Knows(townOwner)) return false;

        return fc.Faction == townOwner || data.Relations.IsAlly(townOwner, fc.Faction);
    }

    /// <summary>
    /// 45 Bodyguard's desire (AI slot 44 <c>FUN_1405991c0</c>, <b>Verified</b>): 1 when its target hand (the goal's <c>targeting</c>:
    /// <see cref="TaskTargetType.Leader"/> the squad leader, <see cref="TaskTargetType.SquadMission"/> the contract's mission target, which
    /// <c>FUN_1402704e0</c> fills) is the character itself or one its last look sensed now (seen or heard), else 0.
    /// </summary>
    float BodyguardDesire(World world, int slot, Squad squad, Blackboard? board, TaskTargetType targeting)
    {
        var guarded = Guarded(targeting, squad, board);
        if (guarded.IsNone) return 0;
        if (world.Characters.IdOf(slot) == guarded) return 1;

        return _aggro?.SensesOf(slot) is { } senses && senses.Knows(guarded, now: true) ? 1 : 0;
    }

    /// <summary>
    /// 45 Bodyguard's plan (row 45, list B !16 !39, <b>Verified</b>): with neither its target hand (as the desire) nor itself under a melee threat
    /// (state 16 on the hand's character, 39 on itself: <see cref="CharacterFacts.ImmediateThreat"/>) the goal neither acts nor has an effect and
    /// the scorer drops it (factor 0); else row 13 Attacking attackers of, the only provider of !16 and !39, on the goal's target: that character's
    /// attacker (<c>AI::findAttackerOf</c>, <see cref="Combat.CombatSystem.BestAttackerOf"/> with the looker counted), none or one deep water bars
    /// failing the plan. Reads only the last tick's state (any thread in the think).
    /// </summary>
    (float Factor, CharacterId Target) BodyguardPick(World world, int slot, Squad squad, Blackboard? board, TaskTargetType targeting,
        IReadOnlyDictionary<int, int>? pending = null)
    {
        var table = world.Characters;
        var guarded = Guarded(targeting, squad, board);
        if (_combat is not { } fights || !table.TryResolveNext(guarded, out int lead)) return (0, CharacterId.None);

        bool threatened = CharacterFacts.ImmediateThreat(fights, world, lead) || CharacterFacts.ImmediateThreat(fights, world, slot);
        if (!threatened) return (0, CharacterId.None);

        int foe = fights.BestAttackerOf(world, lead, slot, pending);
        if (foe < 0) return (0, CharacterId.None);

        var id = new CharacterId(foe, table.Previous[foe].Generation);
        return SwimBarred(world, slot, id) ? (0, CharacterId.None) : (1, id);
    }

    /// <summary>
    /// The character a 45 Bodyguard goal guards, from its target hand (<c>FUN_1402704e0</c>, <b>Verified</b>): targeting
    /// <see cref="TaskTargetType.Leader"/> the squad leader (<c>FUN_14079aea0</c>), <see cref="TaskTargetType.SquadMission"/> the contract's
    /// mission target (<c>FUN_140269b60</c>, <see cref="Blackboard.MissionTarget"/>, none without a mission); none for the rest (the base data's
    /// 45 goals are all LEADER or SQUAD_MISSION).
    /// </summary>
    static CharacterId Guarded(TaskTargetType targeting, Squad squad, Blackboard? board) => targeting switch
    {
        TaskTargetType.Leader => squad.Leader,
        TaskTargetType.SquadMission => board?.MissionTarget ?? CharacterId.None,
        _ => CharacterId.None,
    };

    #endregion

    #region Starting and ending fights

    /// <summary>
    /// The targets of the fights SendFights started in its pass, with how many (derived, not hashed).
    /// </summary>
    readonly Dictionary<int, int> _pendingFights = [];

    /// <summary>
    /// The goal causes made so far (<see cref="GoalCause"/>), one string per row.
    /// </summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<TaskType, string> GoalCauses = new();

    /// <summary>
    /// The cause the event log gives an AI goal's fight (<see cref="AttackOrder.Cause"/>): its goal row.
    /// </summary>
    static string GoalCause(TaskType goal) => GoalCauses.GetOrAdd(goal, MakeGoalCause);

    /// <summary>
    /// The cause text of a goal row.
    /// </summary>
    static string MakeGoalCause(TaskType goal) =>
        goal == TaskType.SelfPreservation
            ? "self preservation: it was threatened"
            : $"its goal {TaskDataTable.Of(goal)?.Text ?? goal.ToString()} ({(int)goal})";

    /// <summary>
    /// Starts the fights the thinks asked for (serial, slot order; docs/game/ai-tasks.md "Combat goals"): an attack goal's as a goal's attack (row
    /// 16), a protect goal's and Self preservation's as a defence (row 13; a self-defence is not in the aggro log), both of the goal's provenance,
    /// for the next tick; the fight is the AI's own (<see cref="AiMind.FightFrom"/>), so the character thinks in it. A character fighting by then
    /// (but for a goal chosen over its own fight, <see cref="AskFightOver"/>, whose pick is not that fight's task target), or
    /// whose pick is gone or down, starts none (it thinks again). Each character asks for one fight at most, so none joins two in a tick. The squad
    /// mates of one that starts are asked to think at the next tick, when its fight holds a target, so 143 finds it at once
    /// (<see cref="Announce"/>). A fight that ended without a choice (<c>CombatSystem.OwnFight</c>) and is asked again on the same target by the
    /// think its end asked for (<see cref="AiMind.Replanned"/>), the character on no other task since, is that fight going on (engine choice: the
    /// original's task ends and its plan starts it again within its update): it starts, but is no news (no log entry, voice, event or mates'
    /// think), so a goal whose pick the in-fight choice does not hold does not announce itself at every pick interval. The original's choosers
    /// run one character after another, and a fight's start puts the fighter on its target's engaged list at once (<c>setAttackTarget</c>), which the
    /// next chooser's target score reads (<c>FUN_14059e300</c>: minus the candidate's attackers; <b>Observed</b>); the thinks here read the last
    /// tick's fights, so every mate picking from one sighting would take the same target. So once a fight is started here, a later starter of this
    /// pass picks again with the fights started so far counted as attackers of their targets.
    /// </summary>
    void SendFights(World world)
    {
        if (!_fightMailbox.Drain(_fightRequests)) return;

        var table = world.Characters;
        _pendingFights.Clear();
        for (int k = 0; k < _fightRequests.Count; k++)
        {
            int s = _fightRequests[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s) is not { Ai: { } mind } cold || mind.FightTarget.IsNone) continue;
            var foe = mind.FightTarget;
            var goal = mind.FightGoal;
            bool over = mind.FightOver;
            mind.FightTarget = CharacterId.None;
            mind.FightOver = false;
            if (!table.Next[s].Alive || cold.InCombat && !over) continue;
            var board = BoardOf(mind, mind.Squad);
            var again = _pendingFights.Count > 0
                ? FightPick(world, s, goal, mind.Squad, board, mind.FightTargeting, _pendingFights).Target
                : CharacterId.None;
            if (!again.IsNone) foe = again;

            if (!table.TryResolveNext(foe, out int f) || table.Cold(f) is not { Medical.Incapacitated: false }) continue;

            // Over a running fight: the same row on the same target is the running task, kept.
            if (over && cold.Running is { Task: CharacterTask.Attack } run && run.Target == foe) continue;

            // Its own fight on this target ended, this think is the one that end asked for and nothing else was started since: the same fight
            // goes on, no news.
            bool resumes = mind.Replanned && !cold.InCombat && OwnsFight(cold, mind) && cold.Running!.Target == foe;
            bool self = goal == TaskType.SelfPreservation, protects = self || Protects(goal);
            world.Defer(new AttackOrder([table.IdOf(s)], foe)
            {
                Tick = world.Tick + 1, Source = TaskSource.Goal, Defensive = protects, Cause = GoalCause(goal), Resumes = resumes,
            });
            mind.FightFrom = world.Tick + 1;
            _pendingFights[f] = _pendingFights.GetValueOrDefault(f) + 1;
            if (!resumes) Announce(world, s, f, mind, self);
        }
    }

    /// <summary>
    /// A goal's fight that is news (<see cref="SendFights"/>): logged with the aggro system's fights (a self-defence is no combat goal's fight:
    /// not in the aggro log), and the squad mates out of a fight are asked to think.
    /// </summary>
    void Announce(World world, int slot, int foe, AiMind mind, bool self)
    {
        var table = world.Characters;
        if (!self) _aggro?.GoalFight(world, slot, foe);
        foreach (var m in mind.Squad.Members)
        {
            if (m.Slot != slot && table.TryResolveNext(m, out int ms) && table.Cold(ms) is { InCombat: false, Ai: { } mate })
                mate.Replan = true;
        }
    }

    /// <summary>
    /// Ends the fights whose fighter's think chose a goal that is no fight (<see cref="InFight"/>), and the treatments and the tasks a
    /// player-faction character's goal waits on that a winner outscored (<see cref="LeaveTask"/>; serial, slot order): the task ends as any task's
    /// start ends it (<see cref="TaskStart.Become"/>, the character idle), and the character thinks at the next tick, which acts the chosen goal out.
    /// </summary>
    void LeaveFights(World world)
    {
        if (!_leaveMailbox.Drain(_requestSlots)) return;

        var table = world.Characters;
        for (int k = 0; k < _requestSlots.Count; k++)
        {
            int s = _requestSlots[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s) is not { Ai: { LeaveFight: true } mind } cold) continue;
            mind.LeaveFight = false;
            if (table.Next[s].Alive && Leaves(table.Next[s], cold, mind))
                TaskStart.Become(world, s, CharacterTask.Idle, TaskType.Idle, TaskSource.Goal);
            mind.Replan = true;
        }
    }

    /// <summary>
    /// Whether the task the think asked to leave is still there to end: a fight, its own Fixing Legs treatment, an NPC's treatment an engine system
    /// runs (<see cref="TakenOver"/>), or a player-faction character's task that is not the AI's, an NPC's job's task (an order given since stays).
    /// </summary>
    static bool Leaves(in CharacterHot n, CharacterCold cold, AiMind mind)
    {
        if (cold.InCombat || TreatsOwnLegs(n, cold)) return true;
        if (!mind.PlayerSide && TakenOver(n, cold) && cold.Running is not { Source: TaskSource.Order }) return true;

        bool foreign = mind.PlayerSide || cold.Running is { Source: TaskSource.Job };
        return foreign && cold.Running is not { Source: TaskSource.Order } && !PlayerSideHold.OwnsTask(n, cold, mind);
    }

    #endregion

    #region Turret guard

    /// <summary>
    /// The pick's lowest winning score (<c>DAT_1416a1b78</c>), its nearest counted distance (<c>DAT_1416ad4b0</c>), the reach on Hold
    /// (<c>DAT_141685344</c>), the gun range's factor (<c>DAT_1416b1640</c>) and the weight of an enemy behind the gun (<c>DAT_14167fad0</c>).
    /// </summary>
    const float TurretPickFloor = 1e-6f, TurretPickNear = 25, TurretHoldReach = 40, TurretReachFactor = 1.1f, TurretBehind = 0.1f;

    /// <summary>
    /// Set by a think that asked for a turret (<see cref="AiMind.GuardAsk"/>), so the serial step claims them (<see cref="ClaimGuards"/>).
    /// </summary>
    int _guarding;

    /// <summary>
    /// How many minds hold a turret (<see cref="AiMind.Guard"/>; serial, derived from the minds): while any does, the serial step looks for the
    /// ones whose plan left it.
    /// </summary>
    int _guards;

    /// <summary>
    /// The placed buildings that are turrets, for the finder in a player town (built by the serial step, <see cref="ClaimGuardsIfAny"/>).
    /// </summary>
    readonly PlacedTurrets _placedTurrets = new();

    /// <summary>
    /// The search's turret inputs (<see cref="SelfPreservation.Choose"/>): row 234's desire (slot 35 on the character itself, <see cref="TurretDesire"/>;
    /// a repertoire without 234 or 146 makes none), its list B 38, the turret its finder takes (<see cref="GuardTurretPick"/>), row 146's desire
    /// on that turret and its list B <c>!158</c>. The same for every faction; the desire and the finder's pick hold the player faction's own rules.
    /// </summary>
    SelfNodes GuardNodes(World world, int slot, AiMind mind, CharacterCold me, Bodies.MedicalState medical, SelfNodes nodes, out GuardTurret? turret)
    {
        turret = null;
        if (!TaskStart.Eligible(world, me, TaskType.ManATurretPlayerJob) || !TaskStart.Eligible(world, me, TaskType.UseTurret)) return nodes;

        float guard = TurretDesire(world, slot);
        if (guard <= 0) return nodes;

        bool arm = SelfPreservation.OneArm(medical);
        turret = arm ? GuardTurretPick(world, slot, me, mind) : null;
        float gunner = turret is { } t ? TurretDesire(world, slot, t.Position) : 0;
        bool immediate = (ThreatSource ?? _combat)?.ImmediateThreat(world, slot) == true;
        return nodes with { Guard = guard, GuardArm = arm, TurretFound = turret is not null, Gunner = gunner, GunnerRuns = !immediate };
    }

    /// <summary>
    /// Row 234's finder on the character itself (<c>FUN_1408ccfa0</c>, <b>Verified</b>; docs/game/ai-tasks.md "Combat goals"): of the turrets of
    /// its status town that pass (<see cref="GuardCandidates"/>), the pick <c>FUN_1408db140</c> takes the nearest (<c>FUN_1409faf80</c>) for a
    /// character outside the player's faction and <see cref="PlayerTurretPick"/> for one of it; null with none. Reads only the last tick's state
    /// and the serial claims.
    /// </summary>
    GuardTurret? GuardTurretPick(World world, int slot, CharacterCold me, AiMind mind)
    {
        var here = world.Characters.Previous[slot].Position;
        var status = HeldStatusTown(data, world, me, here);
        var found = GuardCandidates(world, slot, me, mind, status);
        if (found.Count == 0) return null;
        if (data.IsPlayerFaction(world, me.Faction)) return PlayerTurretPick(world, slot, me, found);

        var best = found[0];
        foreach (var t in found)
            if (Vector3.DistanceSquared(here, t.Position) < Vector3.DistanceSquared(here, best.Position)) best = t;

        return best;
    }

    /// <summary>
    /// The turrets 234's finder may take in the character's status town (<see cref="CharacterCold.StatusTown"/>, worked out from where it stands
    /// when it holds none): a town's turret buildings (<see cref="GuardCandidate"/>) or a player town's placed ones
    /// (<see cref="PlacedCandidate"/>), in their lists' order; a nest has none.
    /// </summary>
    List<GuardTurret> GuardCandidates(World world, int slot, CharacterCold me, AiMind mind, CampaignTown status)
    {
        var found = new List<GuardTurret>();
        if (status.Site < 0 && status.PlayerTown <= 0) return found;

        int owner = status.Owner(world, data);
        if (status.Site >= 0)
        {
            foreach (var b in data.Turrets(status.Site))
                if (GuardCandidate(world, slot, me, mind, status, owner, b)) found.Add(new GuardTurret(status.Site, b.Key, b.Turret!.Value, b));

            return found;
        }

        foreach (var t in _placedTurrets.All)
            if (PlacedCandidate(world, slot, me, mind, status, owner, t)) found.Add(new GuardTurret(-1, t.Site.Id, t.Post, null));

        return found;
    }

    /// <summary>
    /// Whether 234's finder takes turret <paramref name="b"/> of the status town (<c>FUN_1408daf70</c>, <b>Verified</b>): in the zone cells within
    /// one of the character's (<c>FUN_1409fc450</c>); inside or mounted on its Ownerships' home building when that names one
    /// (<see cref="OwnershipsHome"/>; Building slot 59 <c>FUN_140547530</c> against the <c>+0x38</c> hand, one that is gone included); manned by
    /// nobody else (<c>FUN_1400f7c90</c>); its path not impossible (<c>FUN_1405b0290</c>); held by no squad mate (<c>FUN_1402690e0</c>,
    /// <see cref="HeldByMate"/>); usable (the town is of its faction, or <c>canIUseThisBuilding</c>,
    /// <see cref="Locks.FixtureRegistry.CanUse(World, CharacterCold, int, Locks.FixtureRegistry.UsedBuilding?)"/>).
    /// </summary>
    bool GuardCandidate(World world, int slot, CharacterCold me, AiMind mind, CampaignTown status, int owner, TownBuilding b)
    {
        if (b.Turret is not { } post) return false;
        if (!InFinderCells(world, slot, b.Position)) return false;

        if (OwnershipsHome(world, me, mind) is { } home && (b.InsideOf ?? post.MountedOn) != home) return false;
        if (_combat?.TurretTakenByOther(b.Key, slot) == true || me.IsUnreachable(b.Key, world.Tick)) return false;
        if (HeldByMate(world, slot, mind, status.Site, b.Key)) return false;
        if (owner == me.Faction) return true;

        var used = new Locks.FixtureRegistry.UsedBuilding(status, status.Site, b.Key, b.InsideOf is not null, false);
        return world.Fixtures.CanUse(world, me, BuildingOwner(world, b, owner), used);
    }

    /// <summary>
    /// <see cref="GuardCandidate"/>'s tests for a placed turret of the player town the character's status names: a finished building that
    /// stands, of that town (<see cref="PlacedTurrets.Entry.Town"/>); its container the building it stands in or is mounted on
    /// (<see cref="Construction.BuildSite.Container"/>). A broken one
    /// passes: the original's accept test reads no broken flag.
    /// </summary>
    bool PlacedCandidate(World world, int slot, CharacterCold me, AiMind mind, CampaignTown status, int owner, PlacedTurrets.Entry t)
    {
        var site = t.Site;
        if (t.Town != status.PlayerTown || !Stands(world, site)) return false;
        if (!InFinderCells(world, slot, site.Position)) return false;

        if (OwnershipsHome(world, me, mind) is { } home && !PlacedIn(world, site, home)) return false;
        if (_combat?.TurretTakenByOther(site.Id, slot) == true || me.IsUnreachable(site.Id, world.Tick)) return false;
        if (HeldByMate(world, slot, mind, -1, site.Id)) return false;
        if (owner == me.Faction) return true;

        var used = new Locks.FixtureRegistry.UsedBuilding(status, -1, site.Parent ?? site.Id, site.Parent is not null, false);
        return world.Fixtures.CanUse(world, me, site.Owner, used);
    }

    /// <summary>
    /// Whether a place lies in the zone cells within one of the character's (<c>FUN_1409fc450</c>).
    /// </summary>
    static bool InFinderCells(World world, int slot, Vector3 at)
    {
        var here = world.Characters.Previous[slot].Position;
        var cell = WorldLayout.ZoneOf(here.X, here.Z);
        var other = WorldLayout.ZoneOf(at.X, at.Z);

        return Math.Abs(other.X - cell.X) <= 1 && Math.Abs(other.Y - cell.Y) <= 1;
    }

    /// <summary>
    /// Whether a placed building is finished and still in the registry.
    /// </summary>
    static bool Stands(World world, Construction.BuildSite site) =>
        site is { Complete: true, Destroyed: false } && ReferenceEquals(world.Buildings.Find(site.Id), site);

    /// <summary>
    /// Whether a placed building stands in or is mounted on building <paramref name="home"/> (a placed building's id, a level building's
    /// instance id or a town building's key).
    /// </summary>
    internal static bool PlacedIn(World world, Construction.BuildSite site, string home) =>
        site.Container is { } parent && (parent == home || world.Buildings.Find(home)?.LevelPlacement?.InstanceId == parent);

    /// <summary>
    /// The key of the home building a character's Ownerships names (<c>Character::getOwnerships</c> <c>FUN_1407956a0</c>, its <c>+0x38</c> hand,
    /// <b>Verified</b>): the human faction's for one of its characters (<see cref="Player.PlayerFaction.Home"/>), else its squad's; null with none.
    /// </summary>
    static string? OwnershipsHome(World world, CharacterCold me, AiMind mind) =>
        world.Players.Of(me.Faction) is { } side ? side.Home : mind.Squad.Ai?.Home?.Key;

    /// <summary>
    /// The pick for a character of the player's faction (<c>FUN_1408db140</c>, <b>Verified</b>, decompile and constants): over its sensed
    /// entries tagged ENEMY and neither down nor dead (<c>FUN_140853960(4, 0x18)</c>) and every candidate, the highest
    /// (<see cref="TurretWeight"/> x <see cref="TurretReach"/>)^2 above 1e-6; with none, a candidate drawn at random (<c>FUN_1409b3b40</c>).
    /// </summary>
    GuardTurret PlayerTurretPick(World world, int slot, CharacterCold me, List<GuardTurret> found)
    {
        GuardTurret? best = null;
        float bestScore = TurretPickFloor;
        bool hold = (me.Orders & CharacterOrders.Hold) != 0;
        var prev = world.Characters.Previous;
        foreach (var e in _aggro?.SensesOf(slot)?.Entries ?? [])
        {
            if ((e.Tags & (SenseTag.Enemy | SenseTag.Ko)) != SenseTag.Enemy || (uint)e.Target >= (uint)prev.Length) continue;
            if (!prev[e.Target].Alive || prev[e.Target].Generation != e.Generation) continue;

            foreach (var t in found)
            {
                float score = TurretScore(world, t, e.Target, prev[e.Target].Position, hold);
                if (score > bestScore) (best, bestScore) = (t, score);
            }
        }

        if (best is not null || found.Count == 1) return best ?? found[0];

        ulong roll = Rng.Hash(world.Seed, Rng.Key(world.Characters.IdOf(slot)), RngPurpose.Think, SeedSalts.TurretPick ^ (ulong)world.Tick << 16);
        return found[Rng.Int(roll, found.Count)];
    }

    /// <summary>
    /// A turret's score against one enemy: (weight x reach)^2, the reach measured to the gun's range x 1.1 (GunClass <c>+8</c>), or to 40 for a
    /// character on Hold (the <c>+0x450</c> object's <c>+0x12b</c>).
    /// </summary>
    float TurretScore(World world, GuardTurret t, int foe, Vector3 foeAt, bool hold)
    {
        float weight = TurretWeight(world, t, foe, foeAt);
        if (weight <= 0) return 0;

        string? record = t.Building?.BuildingId ?? world.Buildings.Find(t.Key)?.Record;
        float range = record is null ? 0 : _combat?.TurretGuns?.Get(record)?.Gun.Range ?? 0;
        float both = weight * TurretReach(t.Position, foeAt, hold ? TurretHoldReach : range * TurretReachFactor);

        return both * both;
    }

    /// <summary>
    /// The turret's weight for an enemy (the gun's slot 6 <c>FUN_1404348e0</c>, <b>Verified</b> decompile; the subtraction's order
    /// <b>Observed</b>): 1 for one before the gun (the building's facing, <c>+0x458</c>, against the way to it, <c>FUN_1409b1960</c>); behind it,
    /// 0.1 for one outdoors or on a roof (location type 0xb or vfunc <c>0x1e0</c>), and for one indoors 0.1 when the turret stands in the same
    /// building (slot 59) on the same floor, else 0.
    /// </summary>
    static float TurretWeight(World world, GuardTurret t, int foe, Vector3 foeAt)
    {
        var forward = new Vector3(StrictMathF.Sin(t.Post.Yaw), 0, StrictMathF.Cos(t.Post.Yaw));
        if (Vector3.Dot(forward, foeAt - t.Position) > 0) return 1;
        if (!world.Sight.Inside(foe)) return TurretBehind;

        var site = t.Building is null ? world.Buildings.Find(t.Key) : null;
        string? container = t.Building is { } b ? b.InsideOf ?? t.Post.MountedOn : site?.Container;
        if (container is null || world.Sight.BuildingOf(foe) != container) return 0;

        int floor = site?.Floor ?? world.Sight.FloorAt(container, t.Position);
        return world.Sight.FloorOf(foe, foeAt) == floor ? TurretBehind : 0;
    }

    /// <summary>
    /// How well a turret reaches a place (<c>FUN_140435cf0</c>, <b>Verified</b>): 0 nearer than 25, else 1 - distance / range, never below 0.
    /// </summary>
    static float TurretReach(Vector3 turret, Vector3 foe, float range)
    {
        float d = Vector3.Distance(turret, foe);
        if (d < TurretPickNear || range <= 0) return 0;

        return MathF.Max(0, 1 - d / range);
    }

    /// <summary>
    /// Whether a squad mate holds the turret of key <paramref name="key"/>: its town turret claim (<see cref="Blackboard.TurretClaims"/>) or its
    /// Self preservation turret (<see cref="AiMind.Guard"/>, written by the serial claim only).
    /// </summary>
    static bool HeldByMate(World world, int slot, AiMind mind, int site, string key)
    {
        if (mind.Squad.Ai is { } board && site >= 0 && board.Town == site)
        {
            foreach (var (s, t) in board.TurretClaims)
                if (s != slot && (uint)t < (uint)board.Turrets.Count && board.Turrets[t].Key == key) return true;
        }

        foreach (var m in mind.Squad.Members)
        {
            if (m.Slot == slot || world.Characters.Cold(m.Slot) is not { Ai: { } mate }) continue;
            if (mate.Guard is { } held && held.Key == key) return true;
        }

        return false;
    }

    /// <summary>
    /// Asks the serial step to claim the turret for the mind's plan [146, 234, 32]. Writes only its own mind.
    /// </summary>
    void AskGuard(AiMind mind, GuardTurret turret)
    {
        mind.GuardAsk = turret;
        Interlocked.Exchange(ref _guarding, 1);
    }

    /// <summary>
    /// Brings the placed turrets' list up to the building registry, then runs the serial claim (<see cref="ClaimGuards"/>) when a think asked
    /// for a turret or a mind holds one.
    /// </summary>
    void ClaimGuardsIfAny(World world)
    {
        _placedTurrets.Refresh(world, data.Db);
        bool asked = Interlocked.Exchange(ref _guarding, 0) != 0;
        if (asked || _guards > 0) ClaimGuards(world, scanAll: asked);
    }

    /// <summary>
    /// The serial claim (slot order; the original's AI updates run one character after another, so a later squad mate's finder sees the earlier
    /// one's blackboard entry): a turret asked for and held by no squad mate is the mind's (<see cref="AiMind.Guard"/>), else none (its next think
    /// picks again); a held turret whose mind no longer plans 146 under 32, or whose placed building is gone, is let go. When
    /// <paramref name="scanAll"/> is false, only <see cref="_guardSlots"/> are revisited.
    /// </summary>
    void ClaimGuards(World world, bool scanAll)
    {
        var table = world.Characters;
        if (!scanAll)
        {
            int write = 0;
            for (int i = 0; i < _guardSlots.Count; i++)
            {
                int s = _guardSlots[i];
                if (s >= table.HighWater || !table.Next[s].Alive || table.Cold(s) is not { Ai: { } mind }) continue;

                UpdateGuardSlot(world, s, mind);
                if (mind.Guard is not null) _guardSlots[write++] = s;
            }

            if (write < _guardSlots.Count) _guardSlots.RemoveRange(write, _guardSlots.Count - write);
            _guards = _guardSlots.Count;
            return;
        }

        _guardSlots.Clear();
        foreach (int s in table.Slots(ColdColumn.Mind))
        {
            if (table.Cold(s) is not { Ai: { } mind }) continue;

            UpdateGuardSlot(world, s, mind);
            if (mind.Guard is not null) _guardSlots.Add(s);
        }

        _guards = _guardSlots.Count;
    }

    /// <summary>
    /// Updates one mind's held or requested Self preservation turret (<see cref="ClaimGuards"/>).
    /// </summary>
    void UpdateGuardSlot(World world, int s, AiMind mind)
    {
        if (mind.Guard is { } kept && (!GuardsTurret(mind) || Gone(world, kept))) mind.Guard = null;
        if (mind.Guard is { } moved) mind.Guard = Moved(world, moved);

        if (mind.GuardAsk is { } ask)
        {
            mind.GuardAsk = null;
            mind.Guard = HeldByMate(world, s, mind, ask.Site, ask.Key) ? null : ask;
        }
    }

    /// <summary>
    /// A held placed turret with its post where its building stands now (Meitou: a turret a carrier carries moves,
    /// docs/modding.md "Carriers"); as it is when its building has not moved or is a town's.
    /// </summary>
    GuardTurret Moved(World world, GuardTurret turret)
    {
        if (turret.Building is not null || world.Buildings.Find(turret.Key) is not { } site) return turret;
        if (site.Position == turret.Post.Position || Combat.PlacedTurrets.PostOf(data.Db, site) is not { } post) return turret;

        return turret with { Post = post };
    }

    /// <summary>
    /// Whether a held turret is a placed building that no longer stands (a town's turret buildings stay).
    /// </summary>
    static bool Gone(World world, GuardTurret turret) =>
        turret.Building is null && world.Buildings.Find(turret.Key) is not { Complete: true, Destroyed: false };

    /// <summary>
    /// Whether the mind's current plan is Self preservation's turret: [146, 234, 32].
    /// </summary>
    internal static bool GuardsTurret(AiMind mind) => mind is { Behaviour: AiBehaviour.SelfPreserve, Step: TaskType.UseTurret };

    /// <summary>
    /// Self preservation's 146: runs to the gun of the turret the claim gave it and stands there facing its way, where the turret step mans it
    /// (the goal's post in <see cref="Combat.CombatSystem"/>); without one yet it stands. The move to a turret building runs (mode 2; the move-task
    /// start <c>FUN_140332390</c>, as <see cref="ActTurret"/>).
    /// </summary>
    void ActGuardTurret(World world, int slot, AiMind mind)
    {
        if (mind.Guard is not { Post: var turret })
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        if (!GoToTurret(world, slot, mind, turret)) return;

        world.Characters.Next[slot].Yaw = turret.Yaw;
        Become(world, slot, CharacterTask.Idle);
    }

    #endregion
}
