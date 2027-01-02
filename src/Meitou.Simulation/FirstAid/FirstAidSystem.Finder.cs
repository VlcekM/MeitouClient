using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.FirstAid;

/// <summary>
/// The medic finders of the original (docs/game/ai-tasks.md "Medic jobs"): <c>FUN_14099f690</c> for the Medic (58) and Robotics (57) jobs and the NPC
/// <c>Medic</c> goal, <c>FUN_14099e240</c> for Splint Rigging (250). Both pick the patient with the highest score = need x nearness (x the relation
/// factor, x 0.05 for a patient another medic already works on); the medic itself is a candidate at its plain need. The give-up list
/// (<c>AITaskSystem.pathFailures</c>, +0x218: targets the AI could not path to, 20 s) is <see cref="CharacterCold.Ignored"/>, filled by the combat
/// chase and by the walk to a patient (<see cref="Schedule"/>). Engine stand-ins, because Meitou has no sensed list and no town walls: "sensed" is
/// the medic's sight range, "seen or heard" always holds, the blackboard's marked-for-death cage is never set, "the same town and building" is
/// <see cref="SightMap.LocationOf"/>.
/// </summary>
public sealed partial class FirstAidSystem
{
    #region The sweep

    /// <summary>
    /// Leave a full cell of slack for each actor: both the medic and candidate can move between the grid snapshot and the positions scored by
    /// this finder.
    /// </summary>
    const float PatientGridMargin = 200;
    /// <summary>
    /// The most a character may have moved since the grid snapshot for the margin to hold (each of the medic and the patient: 50 + 50 inside the
    /// 200).
    /// </summary>
    const float PatientGridJump = 50;
    /// <summary>
    /// A scratch list of the grid's patient candidates, one per thread: a server's look round runs the finders on the workers.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_patientCandidates;
    /// <summary>
    /// Finds the slots a server's grid snapshot cannot place (<see cref="Unplaced"/>) on the workers.
    /// </summary>
    readonly SlotFinder _unplaced = new();
    /// <summary>
    /// The slots the grid's snapshot cannot place, found once on the tick thread for a server's decision look round (<see cref="MedicJobRound"/>;
    /// null outside its proposals), whose finders read the state at the start of the look.
    /// </summary>
    List<int>? _unplacedInLook;
    /// <summary>
    /// A server's last answer of <see cref="_unplaced"/> and the tick and phase it was found in (<see cref="UnplacedNow"/>).
    /// </summary>
    (long Tick, TablePhase Phase, IReadOnlyList<int> Slots) _unplacedLast = (-1, default, []);

    // What one automatic sweep (SlowWorld) works out once instead of for every medic: nothing it reads changes while the sweep runs (a treatment only
    // sets a task).
    /// <summary>
    /// Whether a sweep is running (<see cref="BeginSweep"/> to <see cref="EndSweep"/>).
    /// </summary>
    bool _sweeping;
    /// <summary>
    /// The factions that own a cage, found once per sweep.
    /// </summary>
    readonly HashSet<int> _sweepCageFactions = [];

    /// <summary>
    /// Every character's organic and robot need by slot * 2 + robot. In a read-only goal round fighters score zero throughout.
    /// </summary>
    float[] _sweepNeeds = [];
    /// <summary>
    /// Which slots have scores in <see cref="_sweepNeeds"/> in the current single-player decision pass. An automatic sweep fills every slot.
    /// </summary>
    bool[] _decisionKnown = [];
    /// <summary>
    /// The slots covered by the current decision pass, zero outside a pass.
    /// </summary>
    int _decisionSlots;

    /// <summary>
    /// The slots with a need above 0, in slot order (see <see cref="_sweepNeeds"/>).
    /// </summary>
    readonly List<int> _sweepNeedy = [];

    /// <summary>
    /// The round's needy prisoners and possible owned slaves, in slot order. Only these can score without a kit (<see cref="KitNeed"/>).
    /// </summary>
    readonly List<int> _withoutKit = [];

    /// <summary>
    /// Below this count scan a patient list directly instead of querying the grid.
    /// </summary>
    const int GridFrom = 64;

    /// <summary>
    /// Positions for the read-only goal round. Serial treatment can move patients and uses the full list.
    /// </summary>
    readonly SpatialGrid _patients = new(AggroSystem.OutdoorSight);

    /// <summary>
    /// Whether this sweep can index the patients. Only a read-only round keeps positions, combat and captivity fixed.
    /// </summary>
    bool _readOnlySweep;

    /// <summary>
    /// The slots one job of the needs pass works out.
    /// </summary>
    const int NeedSlotsPerJob = 256;

    /// <summary>
    /// The world of the needs pass, set while its jobs run.
    /// </summary>
    World? _sweepWorld;

    /// <summary>
    /// Starts a sweep: every character's first-aid needs and the ones with a need (the passes skip a patient whose <see cref="KitNeed"/> is 0, so
    /// these are a medic's only candidates: one pass over the table instead of a grid query per medic) and the factions that own a cage (one pass
    /// over the fixtures instead of one per medic).
    /// </summary>
    internal void BeginSweep(World world, bool spatial = false)
    {
        var table = world.Characters;
        ReserveNeeds(table.HighWater);

        _readOnlySweep = spatial;
        _sweepWorld = world;
        world.ParallelFor((table.HighWater + NeedSlotsPerJob - 1) / NeedSlotsPerJob, World.ParallelFromJobs, NeedsJob);
        _sweepWorld = null;
        ListNeedy(table);
        if (UseGrid) _patients.BuildCurrent(table, _sweepNeedy);

        _sweepCageFactions.Clear();
        foreach (var cage in world.Fixtures.Cages) _sweepCageFactions.Add(cage.Owner);
        _sweeping = true;
    }

    /// <summary>
    /// Makes room for both kit scores of each slot.
    /// </summary>
    void ReserveNeeds(int slots)
    {
        if (_sweepNeeds.Length < slots * 2) _sweepNeeds = new float[Math.Max(slots * 2, _sweepNeeds.Length * 2)];
    }

    /// <summary>
    /// Job <paramref name="j"/> of the needs pass: the needs of its slots, each written to its own entries (a pure read of the character).
    /// </summary>
    void NeedsJob(int j)
    {
        var table = _sweepWorld!.Characters;
        var next = table.Next;
        int end = Math.Min((j + 1) * NeedSlotsPerJob, table.HighWater);
        for (int s = j * NeedSlotsPerJob; s < end; s++)
        {
            float organic = 0, robot = 0;
            if (next[s].Alive && table.Cold(s) is { } c && (!_readOnlySweep || !c.InCombat))
                (organic, robot) = AidNeeds(c);

            (_sweepNeeds[s * 2], _sweepNeeds[s * 2 + 1]) = (organic, robot);
        }
    }

    /// <summary>
    /// Whether this sweep has enough patients and fixed positions to query them by cell.
    /// </summary>
    bool UseGrid => _readOnlySweep && _sweepNeedy.Count >= GridFrom;

    /// <summary>
    /// Lists the slots with a need above 0, in slot order, from the needs pass.
    /// </summary>
    void ListNeedy(CharacterTable table)
    {
        _sweepNeedy.Clear();
        _withoutKit.Clear();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!(_sweepNeeds[s * 2] > 0 || _sweepNeeds[s * 2 + 1] > 0)) continue;

            _sweepNeedy.Add(s);
            if (_readOnlySweep && table.Cold(s) is { IsImprisoned: true } or { SlaveOwner: >= 0 }) _withoutKit.Add(s);
        }
    }

    /// <summary>
    /// Ends the sweep: the needs are worked out per medic again.
    /// </summary>
    internal void EndSweep() => _sweeping = false;

    /// <summary>
    /// Opens one serial decision pass. The look and the starts have separate scores because treatment and combat can run between them.
    /// Only patients in range of a medic incur a health read. Tasks, movement, fighting and kit eligibility are still checked per medic.
    /// </summary>
    internal void BeginDecisionChecks(int slots)
    {
        ReserveNeeds(slots);
        if (_decisionKnown.Length < slots) _decisionKnown = new bool[_sweepNeeds.Length / 2];
        else Array.Clear(_decisionKnown, 0, slots);

        _decisionSlots = slots;
    }

    /// <summary>
    /// Leaves the decision pass, including on an exception. Standalone job checks always read live needs.
    /// </summary>
    internal void EndDecisionChecks() => _decisionSlots = 0;

    /// <summary>
    /// Reads a nearby character's two scores on its first visit this pass. A zero in both cannot score in any of the nearby patient passes.
    /// </summary>
    bool DecisionPatient(CharacterTable table, int s)
    {
        if (!_decisionKnown[s])
        {
            if (table.Cold(s) is not { } patient) return false;

            (_sweepNeeds[s * 2], _sweepNeeds[s * 2 + 1]) = AidNeeds(patient);
            _decisionKnown[s] = true;
        }

        return _sweepNeeds[s * 2] > 0 || _sweepNeeds[s * 2 + 1] > 0;
    }

    /// <summary>
    /// Collects the slots a grid query finds.
    /// </summary>
    struct CandidateCollector(List<int> slots)
    {
        /// <summary>
        /// The slots found.
        /// </summary>
        public List<int> Slots = slots;
        /// <summary>
        /// Adds a found slot.
        /// </summary>
        public static void Add(int slot, ref CandidateCollector collector) => collector.Slots.Add(slot);
    }

    #endregion

    #region The pieces

    /// <summary>
    /// The square of the distance at which a patient weighs nothing (<c>FUN_140998b90</c>: 1 - d^2 / 3397386.5, about 1843 units, <b>Verified</b>
    /// constant, clamped to [floor, 1]); the floor is 0.4 for a patient in the medic's own building and 0 otherwise.
    /// </summary>
    public const float PatientFalloff2 = 3397386.5f;

    /// <summary>
    /// The nearness floor for a patient in the medic's building (<c>DAT_141696c90</c>, <b>Verified</b>).
    /// </summary>
    const float SameBuildingNearness = 0.4f;
    /// <summary>
    /// The hold-position leash: a medic on Hold weighs a patient farther than this (squared, <c>DAT_1416d4a28</c> 1600) from its hold point at 0.
    /// </summary>
    const float HoldLeash2 = 1600;
    /// <summary>
    /// The least score another faction's patient needs (<c>DAT_14168a318</c> as a double, <b>Verified</b>).
    /// </summary>
    const float StrangerMinScore = 0.1f;
    /// <summary>
    /// The weight of a patient another medic already works on (<c>DAT_141696c74</c>, <b>Verified</b>).
    /// </summary>
    const float TakenWeight = 0.05f;
    /// <summary>
    /// The least score at which a patient already on the sub-target list as this medic's own is taken at once (<c>DAT_14168c9f8</c> as a double,
    /// <b>Verified</b>).
    /// </summary>
    const float StickyMinScore = 0.001f;
    /// <summary>
    /// The floor of the score returned for such a patient (<c>DAT_1416bc15c</c> 0.95f, <b>Verified</b>).
    /// </summary>
    const float StickyFloor = 0.95f;
    /// <summary>
    /// The weight of a caged prisoner of the pass for owned cages (<c>DAT_141696c80</c>, <b>Verified</b>).
    /// </summary>
    const float CagedWeight = 0.25f;
    /// <summary>
    /// The splint finder's need weight: <c>needsSplint</c> (<c>FUN_140646400</c>) returns 0.1 (<c>DAT_14167fad0</c>) when a part qualifies, -0.1 for
    /// a dead patient, else 0 (<b>Verified</b> by disassembly).
    /// </summary>
    const float SplintWeight = 0.1f;

    /// <summary>
    /// The live relation table; null: no faction is allied, hostile or related to another (a patient of another faction scores the 0.05 minimum).
    /// </summary>
    public FactionRelations? Relations { get; set; }

    /// <summary>
    /// "A regards B as friendly" (Character slot 126, <c>isAlly</c> <c>FUN_1407923d0</c>): the dialogue system's rule (same faction, squad memory
    /// tags, faction allies); without it the same faction or allied factions.
    /// </summary>
    bool Allied(World world, int a, int b)
    {
        if (world.SystemOf<Dialogue.DialogueSystem>() is { } dialogue)
            return CharacterFacts.RegardsFriendly(dialogue, world, a, b);

        var (ac, bc) = (world.Characters.Cold(a)!, world.Characters.Cold(b)!);
        return ac.Faction == bc.Faction || Relations is { } r && r.Contains(ac.Faction) && r.Contains(bc.Faction) && r.IsAlly(ac.Faction, bc.Faction);
    }

    /// <summary>
    /// "A regards B as an enemy" (slot 125, <c>isEnemy</c> <c>FUN_14079c950</c> with its disguise flag set, as both finders pass it,
    /// <see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>).
    /// Without the relation table (no aggro part) only the squad memory makes an enemy here.
    /// </summary>
    bool EnemyOf(World world, int a, int b)
    {
        var (ac, bc) = (world.Characters.Cold(a)!, world.Characters.Cold(b)!);
        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        return Relations is null
            ? ac.Faction != bc.Faction && CharacterFacts.SquadMemoryEnemy(world, memory, a, ac, b, bc) == true
            : CharacterFacts.RegardsEnemy(world, memory, Relations, a, ac, b, bc, disguise: true);
    }

    /// <summary>
    /// The medic's <c>FUN_14059a670</c> (DC 55 I_SHOULD_HELP_THIS_GUY): same NPC class unless a bandit or traitorous, friendly, both honourable,
    /// loved; never hated.
    /// </summary>
    bool Helps(World world, int a, int b)
    {
        if (world.SystemOf<Dialogue.DialogueSystem>() is { } dialogue) return dialogue.Helps(world, a, b);
        var (ac, bc) = (world.Characters.Cold(a)!, world.Characters.Cold(b)!);
        return ac.NpcClass == bc.NpcClass && ac.NpcClass != FundamentalType.Bandit || Allied(world, a, b);
    }

    /// <summary>
    /// The medic squad's blackboard has the cage marked for death (<c>Blackboard.cageMarkedForDeath</c>, tested by <c>FUN_14032eb40</c>): a Kill or
    /// Eat job of one of the squad's members runs on it (<see cref="Kidnap.CaptiveSystem.Jobs"/>).
    /// </summary>
    static bool MarkedForDeath(World world, int squad, string cage)
    {
        if (squad < 0 || world.SystemOf<Kidnap.CaptiveSystem>() is not { } captives) return false;
        foreach (var j in captives.Jobs)
        {
            if (j.Kind is Kidnap.CaptiveJobKind.Kill or Kidnap.CaptiveJobKind.Eat && j.Cage == cage
                    && world.Characters.Cold(j.Worker.Slot) is { } worker && worker.SquadId == squad)
                return true;
        }

        return false;
    }

    /// <summary>
    /// A chained slave of the medic's faction (<c>FUN_14032e2a0</c>, <b>Verified</b>: owner handle set, chained flag <c>+0x320</c>, owner faction the
    /// medic's; no slave-state test, so an escaped slave still wearing shackles counts too).
    /// </summary>
    internal static bool OwnedChained(CharacterCold medic, CharacterCold patient) => patient.SlaveOwner >= 0
            && LockSystem.Chained(patient) && patient.SlaveOwner == medic.Faction;

    /// <summary>
    /// A patient chained to this very medic (<c>FUN_14032e1e0</c>: the chain flag and the chain's owner is the medic; Meitou's owner is
    /// <see cref="Kidnap.ObedientSlave.OwnerOf"/>).
    /// </summary>
    static bool ChainedTo(World world, CharacterId medic, CharacterCold patient) =>
        LockSystem.Chained(patient) && Kidnap.ObedientSlave.OwnerOf(world, patient) == medic;

    /// <summary>
    /// A chained slave on the medic squad's slave list (pass 3's candidates, <c>FUN_14099f690</c>: the platoon's ownerships): a slave member of the
    /// squad or one that obeys it (<see cref="CharacterCold.SlaveMaster"/>). Stand-in: a slave with no known master (one whose save named none that
    /// is in the world yet, <see cref="MasterUnknown"/>) counts for every squad of its owner faction.
    /// </summary>
    static bool SquadSlave(CharacterCold medic, CharacterCold slave) =>
        slave.SlaveState == 1 && LockSystem.Chained(slave)
        && (medic.SquadId >= 0 && (slave.SlaveMaster == medic.SquadId || slave.SquadId == medic.SquadId) || MasterUnknown(medic, slave)
                && slave.SlaveOwner == medic.Faction);

    /// <summary>
    /// A slave of no known master squad that is not the medic's squad mate: <see cref="SquadSlave"/>'s stand-in, which offers it to every squad of
    /// its owner faction.
    /// </summary>
    static bool MasterUnknown(CharacterCold medic, CharacterCold slave) => slave.SlaveMaster < 0 && slave.SquadId != medic.SquadId;

    /// <summary>
    /// The patient's need score for a kit type (<see cref="MedicalState.FirstAidNeed"/>); 0 for a body without a medical state.
    /// </summary>
    (float Organic, float Robot) AidNeeds(CharacterCold c) =>
        c.Medical is { } med && c.Race is { } race
            ? med.FirstAidNeeds(race,
                    MathF.Max(MedicalState.BloodCapacity(race, c.Stats?.Strength ?? 50, med.HasStatsObject, med.ScaleK, med.ScaleZ), 1),
                            med.ExtraBloodLoss)
            : (0, 0);

    /// <summary>
    /// A character's first-aid need for an organic or a robot kit (<paramref name="robotKit"/>); 0 without a medical state or race.
    /// </summary>
    float AidNeed(CharacterCold c, bool robotKit) =>
        c.Medical is { } med && c.Race is { } race
            ? med.FirstAidNeed(race, robotKit,
                    MathF.Max(MedicalState.BloodCapacity(race, c.Stats?.Strength ?? 50, med.HasStatsObject, med.ScaleK, med.ScaleZ), 1),
                            med.ExtraBloodLoss)
            : 0;

    /// <summary>
    /// What a patient needs of this medic (<c>FUN_140998200</c>, <b>Verified</b>): 0 while the patient fights; the organic need counts with an
    /// organic kit, the robot need with a robot kit (both without kits when the medic is not of the player's and the patient is imprisoned or its
    /// chained slave); a patient of another faction x 0.8 when allied, else x relation / 100, at least 0.05 (the original's further floor of 0.01 for
    /// a player medic needing a current task sits behind that minimum and never applies).
    /// </summary>
    float Need(World world, int medicSlot, int patientSlot, bool organicKit, bool robotKit, bool endsFight = false)
    {
        CharacterCold medic = world.Characters.Cold(medicSlot)!, patient = world.Characters.Cold(patientSlot)!;

        return WeightNeed(world, medicSlot, patientSlot, KitNeed(medic, patientSlot, patient, organicKit, robotKit), endsFight: endsFight);
    }

    /// <summary>
    /// Whether the patient's fight (CombatClass <c>+0x130</c>) keeps it from being treated. A new order ends the medic's own fight before the order is
    /// weighed: the update stops the running task first (<c>FUN_140511130</c>), and the fight's end clears the flag (<c>FUN_1406659b0</c> mode 2,
    /// <b>Verified</b>). Meitou weighs the order while that fight still runs, so with <paramref name="endsFight"/> a medic treating itself does not
    /// count as fighting (#4941).
    /// </summary>
    static bool FightsOn(int medicSlot, int patientSlot, CharacterCold patient, bool endsFight) =>
        patient.InCombat && !(endsFight && medicSlot == patientSlot);

    /// <summary>
    /// Applies the combat and faction weights to a kit need. The first two passes already checked the alliance.
    /// </summary>
    float WeightNeed(World world, int medicSlot, int patientSlot, float need, bool? allied = null, bool endsFight = false)
    {
        var medic = world.Characters.Cold(medicSlot)!;
        var patient = world.Characters.Cold(patientSlot)!;
        if (FightsOn(medicSlot, patientSlot, patient, endsFight)) return 0;

        if (medic.Faction != patient.Faction)
        {
            float factor = (allied ?? Allied(world, medicSlot, patientSlot)) ? 0.8f
                : Relations is { } r && r.Contains(medic.Faction) && r.Contains(patient.Faction) ? r.Get(medic.Faction, patient.Faction) * 0.01f
                : 0;
            need *= MathF.Max(factor, TakenWeight);
        }

        return need;
    }

    /// <summary>
    /// <see cref="Need"/> before the fight test and the faction factor. The passes test it before the expensive relation tests.
    /// A sweep reads each patient's two needs once. Outside a sweep the two scores still share one walk of the body.
    /// </summary>
    float KitNeed(CharacterCold medic, int patientSlot, CharacterCold patient, bool organicKit, bool robotKit)
    {
        if (!medic.IsPlayer && (patient.IsImprisoned || OwnedChained(medic, patient))) organicKit = robotKit = true;
        if (!organicKit && !robotKit) return 0;

        var (organic, robot) = _sweeping || patientSlot < _decisionSlots && _decisionKnown[patientSlot]
            ? (_sweepNeeds[patientSlot * 2], _sweepNeeds[patientSlot * 2 + 1])
            : AidNeeds(patient);

        return (organicKit ? organic : 0) + (robotKit ? robot : 0);
    }

    /// <summary>
    /// The nearness of a patient (<c>FUN_140998b90</c>, <b>Verified</b>): 0 when the medic holds position and the patient is over 40 units from its
    /// hold point; else 1 - d^2 / <see cref="PatientFalloff2"/> (3D), at most 1, at least 0.4 when both are in one building and 0 otherwise.
    /// </summary>
    float Nearness(World world, int medic, CharacterCold medicCold, int patient)
    {
        var next = world.Characters.Next;
        var d = next[medic].Position - next[patient].Position;
        float d2 = d.LengthSquared();
        if ((medicCold.Orders & CharacterOrders.Hold) != 0 && d2 > HoldLeash2)
        {
            var hold = Orders.HoldPointOf(medicCold, next[medic].Position);
            if (Vector3.DistanceSquared(hold, next[patient].Position) > HoldLeash2) return 0;
        }

        float floor = world.Sight.PlaceOf(medic) is >= 0 and var place && place == world.Sight.PlaceOf(patient) ? SameBuildingNearness : 0;
        return MathF.Max(MathF.Min(1 - d2 / PatientFalloff2, 1), floor);
    }

    /// <summary>
    /// The squad mates working on a patient other than the medic itself and the patient (<c>Blackboard::howManyGuysWorkingOnThisSubTarget</c>,
    /// <c>FUN_1402690e0</c>, <see cref="SquadGoals"/>).
    /// </summary>
    static int OthersOn(CharacterTable table, SquadGoals taken, int medic, int patient) =>
        taken.Working(table.Cold(medic)!.SquadId, table.IdOf(medic), GoalTarget.Of(table.IdOf(patient)));

    /// <summary>
    /// The patient is being eaten (<c>isGettingEaten</c>, +0x279 &amp; 7): passes 1, 2 and 4 of the medic finder skip it; pass 3, pass 5 and the
    /// splint finder do not.
    /// </summary>
    static bool Eaten(CharacterCold patient) => patient.Medical is { EatenCountdown: > 0 };

    /// <summary>
    /// The patients being treated now, in the squad's goal list (<see cref="SquadGoals"/>).
    /// </summary>
    void IGoalSource.Publish(World world, SquadGoals goals)
    {
        var table = world.Characters;
        foreach (int i in table.TaskSlots(CharacterTask.Treat))
        {
            if (table.Cold(i) is { TreatTarget.IsNone: false } c && table.TryResolveNext(c.TreatTarget, out int busy))
                goals.Add(c.SquadId, table.IdOf(i), GoalTarget.Of(table.IdOf(busy)));
        }
    }

    #endregion

    #region The finder

    /// <summary>
    /// The most medics of any squads that treat one patient at once under <see cref="World.MedicsPerPatientFix"/> (engine choice;
    /// docs/optional-fixes.md "A whole squad treats one prisoner").
    /// </summary>
    internal const int MedicsPerPatient = 2;

    /// <summary>
    /// The Medic / Robotics finder (<c>FUN_14099f690</c>; 58 passes <paramref name="robotics"/> false, 57 true) and the Medic button's one look.
    /// Gates: awake, not carried and not fighting; an NPC also waits while it carries someone, and one the AI does not weigh the goal for while its
    /// squad fights (stand-ins for the goal's desire <c>FUN_140998410</c>, <see cref="AiSystem.MedicDesire"/>: 0.01 under threat, 0.05 with
    /// enemies sensed, 0.1 while carrying someone, else 1). Returns the best patient's slot and score, -1 for none. A
    /// patient whose (medic, patient) pair is already on the sub-target list (<paramref name="taken"/>) is returned at once from pass 1 or 2 with a
    /// score of at least 0.95; passes 1, 2 and 4 skip a patient being eaten.
    /// <list type="number">
    /// <item><b>Allies</b> (sensed allies, not dead): not a robot race unless robotics; not carried by an enemy of the medic; not fighting; an NPC
    /// medic skips the maimed (<see cref="MedicalState.Maimed"/>). Score =
    /// <see cref="Need"/> x <see cref="Nearness"/>; the same faction always counts, another one at 0.1 and, for a player medic, only with Heal
    /// Allies; x 0.05 when another medic works on it. The medic itself scores its plain need (a robot race only for Robotics). The highest wins.</item>
    /// <item><b>Strangers</b>, when pass 1 found nobody: sensed neutral, knocked-out, imprisoned or crawling ones that are no enemy; not an animal or
    /// a robot race, not of a not-real faction, not fighting. A free one needs the medic's faction to <c>heal strangers</c>, to be down and to pass
    /// <c>FUN_14059a670</c> (same NPC class unless bandits, or allied); a prisoner needs a cage of the medic's faction and not to be a slave; a
    /// chained slave of the medic's faction counts too. Same building and town; a patient another medic works on is skipped. Meitou-only: a player
    /// medic with Heal Neutrals takes any free downed stranger not carried by an enemy, with Heal All enemies too, with Heal Players such a stranger
    /// of another played faction (<see cref="SquadAi.HealPlayers"/>); each of the three takes another played faction's animals as well.</item>
    /// <item><b>The squad's chained slaves</b> in sight (<see cref="SquadSlave"/>), <b>carried</b> patients of the medic's faction (only while the medic is in no town), then
    /// <b>prisoners in the cages</b> of the medic's faction in its place at a flat 0.25. Meitou-only: a player medic with
    /// <see cref="SquadAi.SkipCarried"/> skips a patient its own faction carries that is neither of its faction nor allied (in pass 2 too).</item>
    /// </list>
    /// </summary>
    internal (int Slot, float Score) FindPatient(World world, int i, SquadGoals taken, bool robotics, bool ordered = false)
    {
        var table = world.Characters;
        var next = table.Next;
        var cold = table.Cold(i)!;
        if (!MayLook(world, cold, ordered)) return (-1, 0);

        bool organic = HoldsKit(cold, ItemInfo.FirstAidKitFunction), robotic = HoldsKit(cold, ItemInfo.RobotKitFunction);
        if (cold.IsPlayer && !organic && !robotic) return (-1, 0);
        if (cold.Medical!.PlayingDead) return Itself(world, i, cold, robotics, organic, robotic);

        var options = SquadAiRules.For(world, cold);
        bool healAllies = (options & SquadAi.Heal) != 0;
        bool healAll = cold.IsPlayer && (options & SquadAi.HealAll) != 0, healNeutrals = healAll || cold.IsPlayer
                && (options & SquadAi.HealNeutrals) != 0;
        bool healPlayers = cold.IsPlayer && (options & SquadAi.HealPlayers) != 0;
        bool healCarried = !cold.IsPlayer || (options & SquadAi.SkipCarried) == 0;
        bool heals = Relations is { } rel && rel.Knows(cold.Faction) && rel.Record(cold.Faction).HealsStrangers;
        float range = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight), range2 = range * range;

        // the range gate first in both passes: it is the cheapest test and drops nearly every character of the big save before the path, ally and
        // enemy tests
        var origin = next[i].Position;
        var candidates = Candidates(world, i, origin, range, organic || robotic);
        var look = new MedicLook(world, i, cold, organic, robotic, robotics, origin, range2, candidates);
        int best = -1;
        float bestScore = 0;

        // Pass 1: allies.
        if ((organic || robotic) && Allies(look, taken, healAllies, ref best, ref bestScore)) return (best, bestScore);

        var self = Itself(world, i, cold, robotics, organic, robotic);
        if (bestScore < self.Score) (best, bestScore) = self;

        if (best >= 0) return (best, bestScore);

        // Pass 2: strangers, prisoners, chained slaves.
        bool ownsCages = OwnsCages(world, cold);
        if ((heals || ownsCages || organic || robotic) && Strangers(look, taken, heals, healAll, healNeutrals, healPlayers, healCarried, ref best,
                ref bestScore))
            return (best, bestScore);

        if (best >= 0) return (best, bestScore);

        // Pass 3: the squad's own chained slaves in sight.
        SquadSlaves(look, taken, ref best, ref bestScore);

        // Pass 4: someone of its faction carries a patient, only while the medic's current town (vfunc 0x78, its status town) is none.
        if (best < 0 && cold.StatusTown.IsNone) CarriedPatients(look, taken, healCarried, ref best, ref bestScore);

        // Pass 5 (FUN_14099f690, Verified): in its squad's home building (its location, on top included), the prisoners in that building's cages,
        // flat weight; skips unreachable/dead prisoners, no sub-target check so the squad treats together (#1335).
        CagedPrisoners(look, taken, ref best, ref bestScore);

        return best >= 0 ? (best, bestScore) : (-1, 0);
    }

    /// <summary>
    /// The medic as its own patient at its plain need (a robot race only for Robotics); slot -1 with no need. All a medic playing dead treats: its
    /// body lies as a whole ragdoll, which the original moves no step (<c>FUN_1405d00b0</c> updates no mover then), so it reaches no one else
    /// (Meitou does not walk it to another patient, engine choice).
    /// </summary>
    (int Slot, float Score) Itself(World world, int i, CharacterCold cold, bool robotics, bool organic, bool robotic)
    {
        float need = cold.Race!.IsRobot && !robotics ? 0 : Need(world, i, i, organic, robotic);
        return need > 0 ? (i, need) : (-1, 0);
    }

    /// <summary>
    /// One finder run's medic and what its passes share: its kits, its sight range (squared) and the characters to test.
    /// </summary>
    readonly record struct MedicLook(World World, int Slot, CharacterCold Cold, bool Organic, bool Robotic, bool Robotics, Vector3 Origin,
        float Range2, List<int> Candidates);

    /// <summary>
    /// The finder's gates on the medic: able, not fighting (unless ordered), free, with a working arm (the treatment rows' state 38,
    /// <see cref="HasWorkingArm"/>); an NPC also not while it carries someone.
    /// </summary>
    bool MayLook(World world, CharacterCold cold, bool ordered)
    {
        // A character carried awake treats no one, itself included, as with orders (engine choice, docs/simulation.md).
        if (!cold.CarriedBy.IsNone) return false;

        var row = ordered ? TaskType.FirstAidOrder : TaskType.JobMedic;
        if (!Awake(cold.Medical) || cold.Race is null || cold.Stats is null || cold.InCombat && !ordered
                || cold.IsImprisoned || !TaskStart.Eligible(world, cold, row) || !HasWorkingArm(cold))
            return false;

        // Nor while it carries someone (the goal's 0.1 then): the carrying goal (a kidnap, a rescue) keeps it, so a carrier does not walk off after a
        // patient with the body.
        if (!cold.IsPlayer && !cold.Carrying.IsNone) return false;

        return true;
    }

    /// <summary>
    /// The characters the passes test: the sweep's needy, else the grid's near ones (with those it cannot place), else every slot.
    /// </summary>
    List<int> Candidates(World world, int i, Vector3 origin, float range, bool hasKit)
    {
        if (!_sweeping) return Nearby(world, i, origin, range, includeFighters: false);
        if (_readOnlySweep && !hasKit && _withoutKit.Count < GridFrom) return _withoutKit;
        if (!UseGrid) return _sweepNeedy;

        // The grid holds this round's positions. Every pass rejects patients beyond the same radius in 3D.
        var candidates = s_patientCandidates ??= [];
        candidates.Clear();
        var local = new CandidateCollector(candidates);
        _patients.QueryWithin(origin.X, origin.Z, MathF.Abs(range), ref local, CandidateCollector.Add);
        candidates.Sort();
        return candidates;
    }

    /// <summary>
    /// The characters that may stand within <paramref name="range"/> of the medic at <paramref name="origin"/>, ascending. The list is the
    /// thread's own, valid until the next call. The splint finder alone takes fighters.
    /// </summary>
    List<int> Nearby(World world, int i, Vector3 origin, float range, bool includeFighters)
    {
        var table = world.Characters;
        var previous = table.Previous;
        var candidates = s_patientCandidates ??= [];
        candidates.Clear();

        // Keep the grid's original cell bounds for a modded vision multiplier that gives an invalid radius.
        if (world.Settings.Server is null && range >= 0 && float.IsFinite(range))
        {
            CollectNearby(table, origin, range * range, includeFighters, candidates);
            return candidates;
        }

        // The grid is last tick's snapshot: a medic that spawned or jumped since (a teleport into a cage) is searched by the full scan.
        bool useGrid = previous[i].Alive && (previous[i].Position - origin).LengthSquared() <= PatientGridJump * PatientGridJump;
        if (!useGrid)
        {
            for (int s = 0; s < table.HighWater; s++) candidates.Add(s);
            return candidates;
        }

        var collector = new CandidateCollector(candidates);
        world.Grid.Query(previous[i].Position.X, previous[i].Position.Z, range + PatientGridMargin, ref collector, CandidateCollector.Add);

        // What the snapshot cannot place: a character spawned, removed or moved farther than the margin allows since it was taken (spawns,
        // teleports into a cage or an interior) is added by its slot; every other one moved less than PatientGridJump, inside the margin.
        candidates.AddRange(_unplacedInLook ?? UnplacedNow(world));

        candidates.Sort();
        for (int k = candidates.Count - 1; k > 0; k--)
            if (candidates[k] == candidates[k - 1]) candidates.RemoveAt(k);

        return candidates;
    }

    /// <summary>
    /// A serial job can move a patient between two looks. Reading current positions once in slot order avoids dispatching a full search for
    /// moved slots and then sorting grid candidates at every job. The passes still apply their exact 3D tests.
    /// </summary>
    void CollectNearby(CharacterTable table, Vector3 origin, float range2, bool includeFighters, List<int> candidates)
    {
        var next = table.Next;
        var fighting = table.ColumnOf(ColdColumn.InCombat);
        for (int s = 0; s < next.Length; s++)
        {
            if (!includeFighters && fighting[s] != 0 || !next[s].Alive) continue;

            var d = next[s].Position - origin;
            if (d.X * d.X + d.Z * d.Z > range2) continue;
            if (s < _decisionSlots && !includeFighters && !DecisionPatient(table, s)) continue;

            candidates.Add(s);
        }
    }

    /// <summary>
    /// The slots the grid cannot place now, ascending (<see cref="Unplaced"/>). A server finds them once a phase, which holds dozens of looks: a
    /// patient placed elsewhere in the middle of one is found at the medic's next look.
    /// </summary>
    IReadOnlyList<int> UnplacedNow(World world)
    {
        if (world.Settings.Server is null) return _unplaced.Find(world, Unplaced);

        var phase = world.Characters.Phase;
        if (_unplacedLast.Tick != world.Tick || _unplacedLast.Phase != phase) _unplacedLast = (world.Tick, phase, _unplaced.Find(world, Unplaced));

        return _unplacedLast.Slots;
    }

    /// <summary>
    /// Readies a server's decision look round of the job finders on the tick thread (<see cref="MedicJobRound"/>): the slots the grid cannot place,
    /// and the cage list the finders read.
    /// </summary>
    internal void BeginJobRound(World world)
    {
        _unplacedInLook = [.. UnplacedNow(world)];
        _ = world.Fixtures.Cages;
    }

    /// <summary>
    /// Ends the proposals of a server's decision look round: the finders find the slots the grid cannot place for themselves again.
    /// </summary>
    internal void EndJobRound() => _unplacedInLook = null;

    /// <summary>
    /// Whether the grid's snapshot cannot place slot <paramref name="s"/>: it was spawned, removed or moved farther than <see cref="PatientGridJump"/>
    /// since the snapshot was taken. A pure read of the table's two states, so it may run on any thread.
    /// </summary>
    static bool Unplaced(CharacterTable table, int s) =>
        table.Previous[s].Alive != table.Next[s].Alive
        || (table.Previous[s].Position - table.Next[s].Position).LengthSquared() > PatientGridJump * PatientGridJump;

    /// <summary>
    /// Whether a character is out of every pass: the medic itself, dead or gone, without a race; or one the medic found no path to lately
    /// (AITaskSytem::isPathImpossible, <c>pathFailures</c> +0x218, FUN_1405b0290).
    /// </summary>
    static bool Skip(in MedicLook look, int s, CharacterCold other) => s == look.Slot || !look.World.Characters.Next[s].Alive
        || PursuitSystem.PathImpossible(look.Cold, look.World.Characters.IdOf(s), look.World.Tick) || other.Medical is not { Dead: false }
        || other.Race is null || look.World.ResidentLeash.RefusesPatient(look.World, look.Cold, s);

    /// <summary>
    /// The squared distance from the medic to a character.
    /// </summary>
    static float Dist2(in MedicLook look, int s)
    {
        var table = look.World.Characters;
        var d = table.Next[s].Position - table.Next[look.Slot].Position;
        return d.X * d.X + d.Y * d.Y + d.Z * d.Z;
    }

    /// <summary>
    /// Whether a character is of a player faction other than the medic's, started and not dissolved: Heal Players' patients
    /// (<see cref="SquadAi.HealPlayers"/>).
    /// </summary>
    static bool OtherPlayerFaction(World world, CharacterCold medic, CharacterCold other) =>
        other.Faction != medic.Faction && world.Players.Of(other.Faction) is { Exists: true, Dissolved: false };

    /// <summary>
    /// Whether a character is carried by an enemy of the medic.
    /// </summary>
    bool CarriedByEnemy(in MedicLook look, CharacterCold other) =>
        !other.CarriedBy.IsNone && look.World.Characters.TryResolveNext(other.CarriedBy, out int c) && look.World.Characters.Cold(c) is { } carrier
            && EnemyOf(look.World, look.Slot, c);

    /// <summary>
    /// Whether a character is carried by one of the medic's faction.
    /// </summary>
    static bool CarriedByOwn(in MedicLook look, CharacterCold other) =>
        look.World.Characters.TryResolveNext(other.CarriedBy, out int c) && look.World.Characters.Cold(c)?.Faction == look.Cold.Faction;

    /// <summary>
    /// Whether the medic's faction carries the character in <paramref name="slot"/>, of a faction neither its own nor allied: whom a player medic
    /// without Heal Carried leaves alone in passes 2 and 4 (Meitou-only, <see cref="SquadAi.SkipCarried"/>), Heal Neutrals or not.
    /// </summary>
    bool CarriedStranger(in MedicLook look, int slot, CharacterCold other) =>
        !other.CarriedBy.IsNone && other.Faction != look.Cold.Faction && CarriedByOwn(look, other) && !Allied(look.World, look.Slot, slot);

    /// <summary>
    /// Pass 1, the allies; true when the running pair was found, which is then the pick.
    /// </summary>
    bool Allies(in MedicLook look, SquadGoals taken, bool healAllies, ref int best, ref float bestScore)
    {
        var world = look.World;
        var table = world.Characters;
        var next = table.Next;
        int i = look.Slot;
        var cold = look.Cold;
        bool organic = look.Organic;
        bool robotic = look.Robotic;
        bool robotics = look.Robotics;
        float range2 = look.Range2;
        var origin = look.Origin;
        var candidates = look.Candidates;

        foreach (int s in candidates)
        {
            if (!next[s].Alive || (next[s].Position - origin).LengthSquared() > range2 || table.Cold(s) is not { } other || Skip(look, s, other))
                continue;

            float kitNeed = KitNeed(cold, s, other, organic, robotic);
            if (kitNeed <= 0) continue;   // Need's 0: before the relation tests
            if (!Allied(world, i, s) || EnemyOf(world, i, s) || other.Race!.IsRobot && !robotics || other.InCombat || Eaten(other)
                    || CarriedByEnemy(look, other) || Dist2(look, s) > range2)
                continue;

            if (!cold.IsPlayer && other.Medical!.Maimed) continue;

            // an NPC medic in a building needs the patient seen or heard (FUN_14099f690 :123-128)
            if (!cold.IsPlayer && world.Sight.PlaceOf(i) >= 0 && !SeenOrHeard(world, i, s)) continue;
            float need = WeightNeed(world, i, s, kitNeed, allied: true);
            if (need <= 0) continue;
            float score = need * Nearness(world, i, cold, s);
            bool same = other.Faction == cold.Faction;
            if (!same && !(score >= StrangerMinScore && (!cold.IsPlayer || healAllies))) continue;

            // the running pair: taken at once, nothing else is looked at
            if (score > StickyMinScore && taken.IsMine(table.IdOf(i), GoalTarget.Of(table.IdOf(s))))
            {
                best = s;
                bestScore = MathF.Max(score, StickyFloor);
                return true;
            }

            if (Crowded(look, taken, s)) continue;
            if (OthersOn(table, taken, i, s) > 0) score *= TakenWeight;
            if (score > bestScore)
            {
                best = s;
                bestScore = score;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the medic's faction owns a cage (the sweep's set, else a look through the fixtures).
    /// </summary>
    bool OwnsCages(World world, CharacterCold cold)
    {
        bool ownsCages = false;
        if (_sweeping) ownsCages = _sweepCageFactions.Contains(cold.Faction);
        else
        {
            foreach (var cage in world.Fixtures.Cages)
            {
                if (cage.Owner != cold.Faction) continue;

                ownsCages = true;
                break;
            }
        }

        return ownsCages;
    }

    /// <summary>
    /// Pass 2, the strangers, prisoners and chained slaves; true when the running pair was found, which is then the pick.
    /// </summary>
    bool Strangers(in MedicLook look, SquadGoals taken, bool heals, bool healAll, bool healNeutrals, bool healPlayers, bool healCarried,
        ref int best, ref float bestScore)
    {
        var world = look.World;
        var table = world.Characters;
        var next = table.Next;
        int i = look.Slot;
        var cold = look.Cold;
        bool organic = look.Organic;
        bool robotic = look.Robotic;
        bool robotics = look.Robotics;
        float range2 = look.Range2;
        var origin = look.Origin;
        var candidates = look.Candidates;

        foreach (int s in candidates)
        {
            if (!next[s].Alive || (next[s].Position - origin).LengthSquared() > range2 || table.Cold(s) is not { } other || Skip(look, s, other))
                continue;

            float kitNeed = KitNeed(cold, s, other, organic, robotic);
            if (kitNeed <= 0) continue;   // Need's 0: before the relation tests
            if (other.Race!.IsRobot && !robotics || Eaten(other) || other.InCombat || Dist2(look, s) > range2) continue;

            bool down = other.Medical!.Incapacitated || !other.CarriedBy.IsNone;
            bool meitou = (healNeutrals || healPlayers) && !other.IsImprisoned && down;
            // An animal only by the Meitou-only options, and only another player's; for Robotics one with robotic parts to repair, or the job, which
            // starts on no other pick (RoboticsPick), would leave the skeleton beside it.
            if (other.Animal is not null)
            {
                if (!meitou || !OtherPlayerFaction(world, cold, other) || CarriedByEnemy(look, other)) continue;
                if (robotics && KitNeed(cold, s, other, false, robotic) <= 0) continue;
            }

            bool enemy = EnemyOf(world, i, s);
            bool cagedNpc = other.IsImprisoned && !cold.IsPlayer;
            if (enemy && !healAll && !cagedNpc) continue;

            // Heal Neutrals / Heal All / Heal Players (Meitou-only): no faction, class or relation test; Heal Players only another player faction's
            bool byOption = meitou && (healNeutrals || OtherPlayerFaction(world, cold, other)) && !CarriedByEnemy(look, other);
            if (!byOption && Relations is { } r2 && r2.Knows(other.Faction) && r2.Record(other.Faction).NotReal) continue;

            bool allied = Allied(world, i, s);
            if (allied && !down && !other.IsImprisoned) continue;   // sensed as an ally only: pass 1's
            if (!healCarried && CarriedStranger(look, s, other)) continue;
            bool ok;
            bool shared = false;

            if (byOption) ok = true;
            else if (enemy && !cagedNpc) continue;
            else if (!other.IsImprisoned)
            {
                if (other.NpcClass == FundamentalType.Bandit && other.NpcClass != cold.NpcClass) continue;
                if (!Helps(world, i, s)) continue;   // FUN_14059a670
                ok = heals && down;
            }
            else
            {
                var (cage, tie) = CageOwnedBy(world, s, other, cold.Faction, HomeKey(world, cold));
                ok = (other.SlaveState != 1 || !LockSystem.Chained(other)) && !(cage is not null && MarkedForDeath(world, cold.SquadId, cage))
                    && (cage is null || tie != CageTie.None);
                shared = tie == CageTie.Faction;
            }

            // Chained to this very medic: accepted below slave state 2 whatever the rules above said; any other needs them
            // (FUN_14099f690:273-283, Verified).
            if (ChainedTo(world, table.IdOf(i), other) ? other.SlaveState >= 2 : !ok) continue;
            if (!other.IsImprisoned && !SeenOrHeard(world, i, s)) continue;   // a free stranger must be seen or heard (:247-248)

            // the location hands, on top included (FUN_14099f690, Verified)
            if (world.Sight.LocationOf(i) != world.Sight.LocationOf(s)) continue;
            float need = WeightNeed(world, i, s, kitNeed, allied);
            if (need <= 0) continue;
            float score = need * Nearness(world, i, cold, s);
            if (score > StickyMinScore && taken.IsMine(table.IdOf(i), GoalTarget.Of(table.IdOf(s))))
            {
                best = s;
                bestScore = MathF.Max(score, StickyFloor);
                return true;
            }

            if (Busy(table, taken, i, s, shared) || Crowded(look, taken, s) || score <= bestScore) continue;
            best = s;
            bestScore = score;
        }

        return false;
    }

    /// <summary>
    /// Whether pass 2 skips a patient because others work on it: squad mates (the original's list is per squad, <see cref="OthersOn"/>), or, for a
    /// prisoner its cage gives to every squad of the faction (<paramref name="shared"/>, <see cref="CageTie.Faction"/>), a medic of any squad.
    /// Engine choice, as for pass 3's slaves of no known master: the original ties a caged prisoner to the one squad whose home holds the cage, and
    /// without this every squad of the faction in sight treated the same prisoner at once (a camp's guards, 125 of them on two caged slaves).
    /// </summary>
    static bool Busy(CharacterTable table, SquadGoals taken, int medic, int patient, bool shared) =>
        shared ? taken.WorkingAny(table.IdOf(medic), GoalTarget.Of(table.IdOf(patient))) > 0 : OthersOn(table, taken, medic, patient) > 0;

    /// <summary>
    /// Whether an NPC medic skips patient <paramref name="patient"/> because <see cref="MedicsPerPatient"/> other medics already treat it
    /// (<see cref="World.MedicsPerPatientFix"/>, Meitou fix; docs/optional-fixes.md "A whole squad treats one prisoner"). A medic already treating
    /// it is not counted, so it keeps its patient; non-medic claims on the shared goal list (looters, carriers, captors) are not counted. The
    /// original has no such cap: a whole squad treats one caged prisoner (pass 5) or owned slave (pass 3). A player's medics are left to the player.
    /// </summary>
    static bool Crowded(in MedicLook look, SquadGoals taken, int patient)
    {
        if (!look.World.MedicsPerPatientFix || look.Cold.IsPlayer) return false;

        var table = look.World.Characters;
        var patientId = table.IdOf(patient);
        if (taken.WorkingAny(table.IdOf(look.Slot), GoalTarget.Of(patientId)) < MedicsPerPatient) return false;

        int medics = 0;
        foreach (int m in table.TaskSlots(CharacterTask.Treat))
        {
            if (m == look.Slot || m == patient || table.Cold(m)?.TreatTarget != patientId) continue;
            if (++medics >= MedicsPerPatient) return true;
        }

        return false;
    }

    /// <summary>
    /// Pass 3, the squad's own chained slaves in sight.
    /// </summary>
    void SquadSlaves(in MedicLook look, SquadGoals taken, ref int best, ref float bestScore)
    {
        var world = look.World;
        var table = world.Characters;
        var next = table.Next;
        int i = look.Slot;
        var cold = look.Cold;
        bool organic = look.Organic;
        bool robotic = look.Robotic;
        bool robotics = look.Robotics;
        float range2 = look.Range2;
        var candidates = look.Candidates;

        foreach (int s in candidates)
        {
            if (!next[s].Alive || Dist2(look, s) > range2 || table.Cold(s) is not { } other || Skip(look, s, other) || !SquadSlave(cold, other))
                continue;

            float kitNeed = KitNeed(cold, s, other, organic, robotic);
            if (kitNeed <= 0) continue;
            if (other.Race!.IsRobot && !robotics || other.InCombat) continue;

            // Engine choice: the stand-in offers a slave of unknown master to every squad of its faction, so once another squad treats it we leave it
            // to them (else a town's whole guard treats one prisoner, #356), while mates of the treating squad still swarm as in the original.
            if (MasterUnknown(cold, other) && taken.WorkingAny(table.IdOf(i), GoalTarget.Of(table.IdOf(s))) > 0
                    && OthersOn(table, taken, i, s) == 0)
                continue;
            if (Crowded(look, taken, s)) continue;
            float need = WeightNeed(world, i, s, kitNeed);
            if (need <= 0) continue;
            float score = need * Nearness(world, i, cold, s);
            if (score > bestScore)
            {
                best = s;
                bestScore = score;
            }
        }
    }

    /// <summary>
    /// Pass 4, the patients someone of the medic's faction carries (the caller holds it to a medic in no town); without <paramref name="healCarried"/>
    /// (Meitou-only, <see cref="SquadAi.SkipCarried"/> set) only those of its own or an allied faction.
    /// </summary>
    void CarriedPatients(in MedicLook look, SquadGoals taken, bool healCarried, ref int best, ref float bestScore)
    {
        var world = look.World;
        var table = world.Characters;
        var next = table.Next;
        int i = look.Slot;
        var cold = look.Cold;
        bool organic = look.Organic;
        bool robotic = look.Robotic;
        bool robotics = look.Robotics;
        float range2 = look.Range2;
        var candidates = look.Candidates;

        foreach (int s in candidates)
        {
            if (!next[s].Alive || Dist2(look, s) > range2 || table.Cold(s) is not { } other || Skip(look, s, other) || other.CarriedBy.IsNone
                    || other.Animal is not null || Eaten(other))
                continue;

            float kitNeed = KitNeed(cold, s, other, organic, robotic);
            if (kitNeed <= 0) continue;
            if (other.Race!.IsRobot && !robotics) continue;
            if (!CarriedByOwn(look, other)) continue;
            if (!SeenOrHeard(world, i, s)) continue;   // :363-365
            if (!healCarried && CarriedStranger(look, s, other) || Crowded(look, taken, s)) continue;

            float need = WeightNeed(world, i, s, kitNeed);
            if (need <= 0) continue;
            float score = need * Nearness(world, i, cold, s);
            if (score > bestScore)
            {
                best = s;
                bestScore = score;
            }
        }
    }

    /// <summary>
    /// Pass 5, the prisoners in the cages of the squad's home building while the medic is in it, at a flat weight.
    /// </summary>
    void CagedPrisoners(in MedicLook look, SquadGoals taken, ref int best, ref float bestScore)
    {
        var world = look.World;
        var table = world.Characters;
        int i = look.Slot;
        var cold = look.Cold;
        bool organic = look.Organic;
        bool robotic = look.Robotic;

        if (HomeKey(world, cold) is { } homeKey && world.Sight.LocationOf(i) is >= 0 and var at && world.Sight.PlaceKey(at) == homeKey)
        {
            foreach (var f in world.Fixtures.OfBuilding(homeKey))
            {
                if (f.Kind != FixtureKind.Cage || FixtureRegistry.IsFree(table, f) || !table.TryResolveNext(f.Occupant, out int s)
                        || table.Cold(s) is not { } other || Skip(look, s, other) || Crowded(look, taken, s))
                    continue;

                float need = Need(world, i, s, organic, robotic) * CagedWeight;
                if (need > bestScore)
                {
                    best = s;
                    bestScore = need;
                }
            }
        }
    }

    /// <summary>
    /// The sensed entry's seen or heard flag (+0x38, +0x39): the medic's sensed list holds the patient and it was sensed at the last look
    /// (<see cref="CharacterFacts.Perceives"/>).
    /// </summary>
    static bool SeenOrHeard(World world, int medic, int patient) => CharacterFacts.Perceives(world, medic, patient, now: true);

    /// <summary>
    /// How a prisoner's cage ties it to a medic's squad in pass 2: not at all, by the squad's home building (the original's test), or by the cage's
    /// faction alone (the stand-in for an outdoor cage or a squad without a home).
    /// </summary>
    enum CageTie
    {
        /// <summary>
        /// The cage is neither in the squad's home nor, failing a home or a building, its faction's.
        /// </summary>
        None,
        /// <summary>
        /// The cage stands in the squad's home building (<c>FUN_14099f690</c>, <b>Verified</b>).
        /// </summary>
        Home,
        /// <summary>
        /// Stand-in: an outdoor cage, or a squad without a home, and the cage is of the medic's faction. Every squad of the faction passes this test,
        /// where the original's ties the prisoner to one squad's home.
        /// </summary>
        Faction,
    }

    /// <summary>
    /// Whether the patient sits in a cage, and how that cage ties it to the medic's squad (<see cref="CageTie"/>): the cage's building against the
    /// squad's home <paramref name="homeKey"/>, else the cage's owner against <paramref name="faction"/>.
    /// </summary>
    static (string? Cage, CageTie Tie) CageOwnedBy(World world, int patient, CharacterCold patientCold, int faction, string? homeKey)
    {
        var id = world.Characters.IdOf(patient);
        if (patientCold.InWhat is { } cageId)
        {
            return world.Fixtures.Find(cageId) is { Kind: FixtureKind.Cage } found && found.Occupant == id
                ? (found.Id, CageMatches(found, faction, homeKey))
                : (null, CageTie.None);
        }

        foreach (var f in world.Fixtures.Cages)
        {
            if (f.Occupant == id) return (f.Id, CageMatches(f, faction, homeKey));
        }

        return (null, CageTie.None);
    }

    /// <summary>
    /// How <paramref name="cage"/> ties to the squad: by its home <paramref name="homeKey"/> for an indoor cage when the squad has a home, else by
    /// its owner <paramref name="faction"/>.
    /// </summary>
    static CageTie CageMatches(Fixture cage, int faction, string? homeKey)
    {
        if (cage.Building is not null && homeKey is not null) return cage.Building == homeKey ? CageTie.Home : CageTie.None;

        return cage.Owner == faction ? CageTie.Faction : CageTie.None;
    }

    /// <summary>
    /// The key of the medic squad's home building (the one it was given, else its squad's); null without one.
    /// </summary>
    static string? HomeKey(World world, CharacterCold cold) =>
        world.Squads.Find(cold.SquadId) is { } squad ? (squad.Ai?.OwnHome ?? squad.HomeBuilding)?.Key : null;

    /// <summary>
    /// Starts the Medic / Robotics job's (<paramref name="job"/>), an NPC's or the button's treatment of the best patient the finder gives; false
    /// when none. The button (<see cref="TaskSource.Order"/>, row 25) makes a fighting medic look too, and one that finds a patient leaves its fight
    /// (<see cref="TaskStart.Start"/>).
    /// </summary>
    bool HealSomeone(World world, int i, SquadGoals taken, bool robotics, TaskSource source, int job = -1)
    {
        bool ordered = source == TaskSource.Order;
        var (patient, _) = FindPatient(world, i, taken, robotics, ordered);
        if (patient < 0) return false;
        return StartJob(world, i, patient, taken,
                new TaskRequest(CharacterTask.Treat, ordered ? TaskType.FirstAidOrder : robotics ? TaskType.JobRepairRobot : TaskType.JobMedic,
                        source) { Job = job });
    }

    /// <summary>
    /// The Splint Rigging finder (<c>FUN_14099e240</c>, <b>Verified</b>; a pure read): X = min(medic skill, the quality of the splint kit it takes:
    /// its own inventory or backpack, the fewest charges; none: nothing); sensed allies not of a robot race, not carried by an enemy, of the medic's
    /// own faction only, whose <c>needsSplint</c>(X) holds weigh 0.1 x <see cref="Nearness"/> (x 0.05 when another medic works on it); the medic
    /// itself 0.1. A patient the medic already treats (a pair on the sub-target list) is taken at once. Returns the patient's slot, -1 for none.
    /// </summary>
    int FindSplint(World world, int i, SquadGoals taken) => SplintPick(world, i, taken).Slot;

    /// <summary>
    /// <see cref="FindSplint"/>'s pick and the finder's value, its weight (0 with no patient).
    /// </summary>
    (int Slot, float Score) SplintPick(World world, int i, SquadGoals taken)
    {
        var table = world.Characters;
        var next = table.Next;
        var cold = table.Cold(i)!;
        if (!cold.CarriedBy.IsNone) return (-1, 0);

        // no combat test: the original's finder has none (FUN_14099e240)
        if (cold.Medical is not { } own || !Awake(own) || cold.Race is not { } ownRace || cold.Stats is not { } stats || !HasWorkingArm(cold))
            return (-1, 0);
        if (OwnKit(cold, ItemInfo.SplintKitFunction) is not { } kit) return (-1, 0);   // the medic's own kit, as the order and the splint use

        // No fight test in the original finder (FUN_14099e240) and the job keeps a positive desire (FUN_140998410): a player's splint job runs during
        // a fight, as the Medic job does.
        if (!cold.IsPlayer && cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad && CharacterFacts.SquadFighting(table, squad))
            return (-1, 0);

        float skill = MathF.Min(stats[StatsEnumerated.Medic] * own.StatMultiplier(StatsEnumerated.Medic), Items.Info(kit.Item.Record)?.Quality ?? 0);
        if (own.PlayingDead) return own.NeedsSplint(ownRace, skill) ? (i, SplintWeight) : (-1, 0);   // it reaches no one else, see Itself

        float range = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight);
        int best = -1;
        float bestScore = 0;
        foreach (int s in Nearby(world, i, next[i].Position, range, includeFighters: true))
        {
            if (s == i || !next[s].Alive || PursuitSystem.PathImpossible(cold, table.IdOf(s), world.Tick)
                    || table.Cold(s) is not { Medical: { Dead: false } med, Race: { } race } other)
                continue;

            if (other.Faction != cold.Faction || race.IsRobot || !med.NeedsSplint(race, skill)) continue;
            if (world.ResidentLeash.RefusesPatient(world, cold, s)) continue;
            if (!other.CarriedBy.IsNone && table.TryResolveNext(other.CarriedBy, out int c) && table.Cold(c) is { } carrier && EnemyOf(world, i, c))
                continue;

            var d = next[s].Position - next[i].Position;
            if (d.LengthSquared() > range * range) continue;
            float score = SplintWeight * Nearness(world, i, cold, s);
            if (score > StickyMinScore && taken.IsMine(table.IdOf(i), GoalTarget.Of(table.IdOf(s)))) return (s, score);   // the running pair at once
            if (OthersOn(table, taken, i, s) > 0) score *= TakenWeight;
            if (score <= bestScore) continue;
            best = s;
            bestScore = score;
        }

        if (bestScore < SplintWeight && own.NeedsSplint(ownRace, skill)) return (i, SplintWeight);
        return (best, bestScore);
    }

    /// <summary>
    /// State 22 <c>needsFirstAid</c> (<c>FUN_14099d8f0</c>, <b>Verified</b>): a non-robot patient whose organic first aid need is above
    /// <see cref="MedicalState.AidNeedFloor"/>.
    /// </summary>
    public static bool NeedsFirstAid(World world, CharacterCold c) => OrganicAidNeed(world, c) > MedicalState.AidNeedFloor;

    /// <summary>
    /// The organic first aid need (<see cref="MedicalState.FirstAidNeed"/>, medical <c>+0xac</c>) of a non-robot character; 0 for a robot or one
    /// with no body.
    /// </summary>
    public static float OrganicAidNeed(World world, CharacterCold c)
    {
        if (c is not { Race: { IsRobot: false } race, Medical: { } med }) return 0;

        float capacity = MathF.Max(MedicalState.BloodCapacity(race, c.Stats?.Strength ?? 50, med.HasStatsObject, med.ScaleK, med.ScaleZ), 1);
        return med.FirstAidNeed(race, false, capacity, med.ExtraBloodLoss);
    }

    /// <summary>
    /// The planner's first step ahead of a lift that wants <c>!22</c> (row 25 First aid, the provider of the unmet state; its list B needs a first
    /// aid kit, state 23, and an arm, 38): the carrier treats the patient, the lift follows once the need is gone. False when it holds no kit or has
    /// no working arm, so the plan fails.
    /// </summary>
    internal static bool TreatBeforeLift(World world, int carrier, int patient)
    {
        var table = world.Characters;
        if (table.Cold(carrier) is not { Medical: { } arms } cold || !HoldsKit(cold, ItemInfo.FirstAidKitFunction)
                || !(arms.ArmWorks(left: true) || arms.ArmWorks(left: false)))
            return false;

        return StartJob(world, carrier, patient, SquadGoals.Of(world), new TaskRequest(CharacterTask.Treat, TaskType.FirstAidOrder, TaskSource.Goal));
    }

    /// <summary>
    /// The Splint Rigging job's treatment (row 250).
    /// </summary>
    static TaskRequest Splinting(int job) => new(CharacterTask.Treat, TaskType.SplintJob, TaskSource.Job) { Job = job };

    /// <summary>
    /// Starts a treatment of <paramref name="patient"/> (<paramref name="request"/> without its target); an NPC medic goes back afterwards to its
    /// standing task (<see cref="TaskStart.Standing"/>).
    /// </summary>
    static bool StartJob(World world, int i, int patient, SquadGoals taken, TaskRequest request)
    {
        var next = world.Characters.Next;
        var resume = TaskStart.ResumeOf(world, i, CharacterTask.Treat, TaskStart.Standing(world.Characters.Cold(i)!, (CharacterTask)next[i].Task));
        if (TaskStart.Start(world, i,
                request with { Target = new CharacterId(patient, next[patient].Generation), Resume = resume }) != StartResult.Started)
            return false;

        var table = world.Characters;
        if (table.Cold(i) is { } medic) taken.Add(medic.SquadId, table.IdOf(i), GoalTarget.Of(table.IdOf(patient)));
        return true;
    }

    #endregion
}
