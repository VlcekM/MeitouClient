using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Settings of the <see cref="CaptiveSystem"/>: engine choices unless a doc label says otherwise.
/// </summary>
public sealed record CaptiveSettings
{
    /// <summary>
    /// The captive goals' finders look for each character once in this many ticks (on its slot's turn) (engine: the original's finders run at each
    /// score, so a pick is at most this old).
    /// </summary>
    public int SweepEveryTicks { get; init; } = 30;
    /// <summary>
    /// A worker is at its cage within the cage's <c>use range</c> plus this; a walk that ended within <see cref="Slack"/> counts too (a cage inside a
    /// building).
    /// </summary>
    public float Reach { get; init; } = 15;
    /// <summary>
    /// How far from the cage a walk that ended still counts as there (<see cref="Reach"/>).
    /// </summary>
    public float Slack { get; init; } = 200;
    /// <summary>
    /// Walks that end away from the cage before the job is given up.
    /// </summary>
    public int Walks { get; init; } = 3;
    /// <summary>
    /// The length of the kill clip <c>chop down static</c> (the system builder passes the data's), and the share of it at which its blow lands
    /// (<b>Observed</b>: 0.55).
    /// </summary>
    public float ChopSeconds { get; init; } = 1.5f;
    /// <summary>
    /// The share of the kill clip at which its blow lands (<see cref="ChopSeconds"/>).
    /// </summary>
    public float BlowAt { get; init; } = 0.55f;
    /// <summary>
    /// The slave processing kneels this long before the captive is stripped and enslaved (<b>Observed</b>: 3 s, <c>Task_ProcessNewSlave</c>).
    /// </summary>
    public float ProcessSeconds { get; init; } = 3;
    /// <summary>
    /// Cage guards leave a caged member of their own faction who is no slave alone instead of making it a slave (Meitou option, off as the game: its
    /// finders have no faction test; <c>CaptiveSystem.Spared</c>, asked by the processing and gathering finders). Set while the game runs.
    /// </summary>
    public bool SpareOwnFaction { get; set; }
    /// <summary>
    /// Watching slaves (183) looks at the cages within this distance of the watcher (<b>Observed</b>: 180, <c>FUN_1408cd630</c>).
    /// </summary>
    public float WatchRange { get; init; } = 180;
    /// <summary>
    /// The weapon strip kneels this long (<b>Observed</b>: after 0.8 s, <c>Task_StripWeapons</c>).
    /// </summary>
    public float StripSeconds { get; init; } = 0.8f;
    /// <summary>
    /// The cuffing takes this long. <b>Engine choice</b>: the original's bar grows by 0.1 x a per-update float of the character
    /// (<c>FUN_140336e60</c>, taken as the frame time) and ends at 0.99, so about 10 s.
    /// </summary>
    public float CuffSeconds { get; init; } = 10;
    /// <summary>
    /// It stands within this distance of its slave and follows it when the slave moves on.
    /// </summary>
    public float ShoutReach { get; init; } = 40;
    /// <summary>
    /// The eater and its meal say their lines at most this often (game seconds); the original fires them every frame and its dialogue throttles them.
    /// </summary>
    public float BarkSeconds { get; init; } = 10;
    /// <summary>
    /// Keep a <see cref="CaptiveSystem.Log"/> (tests).
    /// </summary>
    public bool RecordLog { get; init; }
}

/// <summary>
/// What a <see cref="CaptiveJob"/> does to its captive.
/// </summary>
public enum CaptiveJobKind : byte
{
    /// <summary>
    /// Goals 135 / 282 by way of 134 (<c>Task_KillPrisoner</c>): blows until the captive dies.
    /// </summary>
    Kill,
    /// <summary>
    /// Goals 139 / 282 by way of 220 (<c>Task_EatPrisoner</c>): eaten part by part.
    /// </summary>
    Eat,
    /// <summary>
    /// Goals 183 / 260 by way of 182 (<c>Task_ProcessNewSlave</c>): stripped, dressed in slave clothing and enslaved.
    /// </summary>
    Process,
    /// <summary>
    /// Goals 173 / 217 / 245 by way of 174 (<c>Task_GetSlave</c>): taken out of the cage as the squad's slave.
    /// </summary>
    Gather,
    /// <summary>
    /// Goal 192: the leader walks to the shipping town.
    /// </summary>
    Deliver,
    /// <summary>
    /// The slave goal 172 (<c>Task_UseCage</c>): a slave walks into a free cage of its owner.
    /// </summary>
    CageSelf,
    /// <summary>
    /// Goal 167 (<c>Task_StripWeapons</c>, <c>Task_CuffTarget</c>): a downed character stripped, shackled and carried to a cage.
    /// </summary>
    Capture,
    /// <summary>
    /// Goal 168: a downed slave of the carrier's faction carried to a cage.
    /// </summary>
    Carry,
    /// <summary>
    /// Goal 188 (<c>Task_TalktoPlayer</c> with event 38): a slaver shouts at one of its slaves.
    /// </summary>
    Shout,
    /// <summary>
    /// Goal 276 Liberating prisoners by way of 110 (<c>Task_ReleasePrisoner</c>): a prisoner of a faction not allied to the worker's is let out.
    /// </summary>
    Liberate,
    /// <summary>
    /// Goals 230 / 233 by way of 220 (<c>Task_EatPrisoner</c>): a dead or downed body on the ground eaten where it lies (no cage).
    /// </summary>
    EatBody,
    /// <summary>
    /// Goal 232 by way of 231 (<c>Task_EatingCrops</c>): a player farm eaten plant by plant (<see cref="CaptiveJob.Cage"/> holds the farm's site id).
    /// </summary>
    EatCrops,
    /// <summary>
    /// Goal 237 by way of 236 (<c>Task_WorshipTarget</c>): a fogman bows at a cage where someone is being eaten.
    /// </summary>
    Worship,
    /// <summary>
    /// Race goal 278 (<c>Task_DogLimbRunningPlay</c>): a dog sprints about with a limb in its mouth.
    /// </summary>
    DogPlay,
    /// <summary>
    /// Race goal 279: a dog runs after an ally with a limb in its mouth (<see cref="CaptiveJob.Captive"/>).
    /// </summary>
    DogChase,
    /// <summary>
    /// Race goal 277 by way of 3 (<c>Task_Loot_AI</c>'s pick-up): an animal fetches a severed limb into its mouth.
    /// </summary>
    Fetch,
    /// <summary>
    /// Goals 194 / 218 by way of 159 (event 39 SLAVE_DELIVERY): the leader says the event to a slave pen's keeper in the town it stands in, whose
    /// dialogue hands its slaves over (DA 24).
    /// </summary>
    Sell,
    /// <summary>
    /// Goal 259 by way of 3 on a body (<c>Task_Loot_AI</c>): the food on a dead body its finder's second pass found is looted.
    /// </summary>
    LootFood,
}

/// <summary>
/// The phase of a job: walking to the captive, then working on it.
/// </summary>
public enum CaptivePhase : byte
{
    /// <summary>
    /// Walking to the captive.
    /// </summary>
    Walk,
    /// <summary>
    /// Working on it.
    /// </summary>
    Work,
    /// <summary>
    /// Lifting it (168's row 170).
    /// </summary>
    Lift
}

/// <summary>
/// One worker's job on one captive (serial state of the <see cref="CaptiveSystem"/>).
/// </summary>
public sealed class CaptiveJob
{
    /// <summary>
    /// What the job does.
    /// </summary>
    public required CaptiveJobKind Kind { get; init; }
    /// <summary>
    /// The character doing it.
    /// </summary>
    public required CharacterId Worker { get; init; }
    /// <summary>
    /// The character it is done on (none for a job without one).
    /// </summary>
    public required CharacterId Captive { get; init; }
    /// <summary>
    /// The cage the captive is in (or, for <see cref="CaptiveJobKind.Deliver"/> and <see cref="CaptiveJobKind.CageSelf"/>, the cage it goes into).
    /// </summary>
    public required string Cage { get; init; }
    /// <summary>
    /// The worker's faction when the job started.
    /// </summary>
    public required int Faction { get; init; }
    /// <summary>
    /// The placed town the job is in, -1: none (<see cref="Town"/>).
    /// </summary>
    public int Site { get => Town.Site; init => Town = CampaignTown.OfSite(value); }
    /// <summary>
    /// The town the job is in (its kill timer), a nest too.
    /// </summary>
    public CampaignTown Town { get; init; } = CampaignTown.None;
    /// <summary>
    /// The job's phase.
    /// </summary>
    public CaptivePhase Phase { get; set; }
    /// <summary>
    /// Game seconds in the phase.
    /// </summary>
    public float Time { get; set; }
    /// <summary>
    /// Walks started so far: a walk that ends short after the first is a lost walk (<see cref="CaptiveSystem.Lost"/>).
    /// </summary>
    public int Walks { get; set; }
    /// <summary>
    /// A goal's job whose walk ended short of its place (<see cref="CaptiveSystem.Lost"/>): its end is a lost walk on <see cref="LostKey"/>.
    /// </summary>
    internal bool LostWalk { get; set; }
    /// <summary>
    /// The ignore-map key of a lost walk's target (none: nothing is remembered).
    /// </summary>
    internal IgnoreKey? LostKey { get; set; }
    /// <summary>
    /// Blows struck (kill); the game second of the next line (eat); the job's steps since event 39 went out (sell).
    /// </summary>
    public int Blows { get; set; }
    /// <summary>
    /// Blows that beat an imprisoned captive down before a capture (196).
    /// </summary>
    public int Beats { get; set; }
    /// <summary>
    /// The second of the phase (<see cref="Time"/>) at which the worker says its next line.
    /// </summary>
    public float NextBark { get; set; }
    /// <summary>
    /// The second of the phase at which an eaten captive cries out again.
    /// </summary>
    public float NextCry { get; set; }
    /// <summary>
    /// The chooser's goal whose act-out the job is (<see cref="CaptiveGoals"/>).
    /// </summary>
    internal TaskType Goal { get; init; }
    /// <summary>
    /// The goal's finder target as the plan holds it.
    /// </summary>
    internal PlanTarget Target { get; init; }
    /// <summary>
    /// The ground item a fetch picks up (-1: none).
    /// </summary>
    internal int Item { get; init; } = -1;
    /// <summary>
    /// An order's job (<see cref="CaptiveSystem"/>'s 220 order), not a goal's: it runs while the order is the worker's queue front.
    /// </summary>
    internal bool Ordered { get; init; }
    /// <summary>
    /// An order's own reach (<see cref="Player.OrderEntry.Reach"/>) in place of <see cref="CaptiveSettings.Reach"/>; null: the settings'.
    /// </summary>
    internal float? Reach { get; init; }
    /// <summary>
    /// The provenance of the job's walks: an order's job walks as its order, a goal's as its goal.
    /// </summary>
    internal TaskSource Source => Ordered ? TaskSource.Order : TaskSource.Goal;

    /// <summary>
    /// Hashes the job's state.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add((int)Goal);
        h.Add(Item);
        h.Add((int)Kind);
        h.Add(Worker);
        h.Add(Captive);
        h.Add(Rng.StableHash(Cage));
        h.Add(Faction);
        h.Add(Site);
        if (Town.Site < 0 && !Town.IsNone) h.Add(CaptiveSystem.TimerKey(Town));   // only there, so the other worlds hash as before
        h.Add((int)Phase);
        h.Add(Time);
        h.Add(Walks);
        h.Add(Blows);
        h.Add(NextBark);
        if (NextCry != 0) h.Add(NextCry);
        if (Beats != 0) h.Add(Beats);
        if (Ordered) h.Add(0x4F726472);
        if (Reach is { } reach) h.Add(reach);
    }
}

/// <summary>
/// What happened in a captive job (<see cref="CaptiveEvent"/>).
/// </summary>
public enum CaptiveEventKind
{
    /// <summary>
    /// A job started.
    /// </summary>
    Started,
    /// <summary>
    /// The captive was killed.
    /// </summary>
    Killed,
    /// <summary>
    /// The captive was eaten.
    /// </summary>
    Eaten,
    /// <summary>
    /// The captive was made a slave (a capture's or a processing's).
    /// </summary>
    Enslaved,
    /// <summary>
    /// A slave was gathered from a cage into the squad.
    /// </summary>
    Gathered,
    /// <summary>
    /// A slave was put in a cage.
    /// </summary>
    Caged,
    /// <summary>
    /// The job ended without its work done.
    /// </summary>
    GaveUp,
    /// <summary>
    /// The captive was cuffed.
    /// </summary>
    Captured,
    /// <summary>
    /// The worker shouted at a slave.
    /// </summary>
    Shouted,
    /// <summary>
    /// The captive was released.
    /// </summary>
    Liberated
}

/// <summary>
/// One event of a captive job, for the log and the tests.
/// </summary>
public readonly record struct CaptiveEvent(long Tick, CaptiveEventKind Kind, CaptiveJobKind Job, CharacterId Worker, CharacterId Captive);

/// <summary>
/// What captors do with their captives (docs/simulation.md "Captives"; facts in docs/game/ai-tasks.md "Prisoner fate" and "Slave rows"). The original
/// runs these as package and race goals planned down to their tasks; each is a goal of the one chooser here (<see cref="CaptiveGoals"/>: the finders'
/// serial look, desires, states), and a goal the chooser starts is acted out as a job of its worker, worked serially in <c>SlowWorld</c> while the
/// goal holds the worker (<see cref="DutyGoals"/>) and done at the original's own end. A player-faction animal's race goals are the same goals, on
/// its chooser's rungs (<see cref="Ladder.OnRungs"/>).
/// <list type="bullet">
/// <item><b>Kill</b> (135 "Kill random prisoner"; 282 "Dinner time" eats instead): wanted when the town's kill timer has run out or all the faction's
/// cages there are full (<b>Observed</b>, AI slot 20 <c>FUN_14032e9b0</c>; the timer is set to now + uniform[1, 15) game hours when the town is first
/// asked about and whenever a captive dies of a kill or a meal, <c>FUN_14034a810</c>). The target is the best occupied cage (the cage finder's
/// weights and usable test, <c>FUN_1408d0770</c>,
/// <see cref="FateTarget"/>), its occupant alive; when that best cage holds a robot there is no target this ask;
/// the occupant says event 10 MARKED_FOR_DEATH to the worker. Its plan draws a weapon first (B list hasWeaponEquipped, <see cref="DrawWeapon"/>);
/// a person with none to draw draws its fists. At the cage it plays <c>chop down static</c> and strikes once per clip at
/// 0.55 of it (<see cref="CombatSystem.Execute"/>), the occupant crying event 11 SCREAMING_TORTURE each time, until it dies.</item>
/// <item><b>Eat</b> (139 "Eat random prisoner", wanted always; 282 at the kill rate): the same target; the eater sheathes its weapon (B list
/// !hasWeaponEquipped), plays <c>eat</c>, says event 52 EATING_SOMETHING_SOUNDS while the captive says 11, and the captive is eaten
/// (<see cref="MedicalState.BeingEaten"/>) until it dies.</item>
/// <item><b>Process</b> (260 "Watching for new slaves": an awake occupant of a cage of the town, not a slave, <c>FUN_1408cc110</c>; 183 "Watching
/// slaves": an occupant within 180 that needs processing, <c>FUN_1408cd630</c>; both only in cages of non-player factions): the worker kneels 3 s
/// (<c>medic</c>), then strips the captive's weapons and armour into its own backpack or inventory, marked stolen from the captive (locked shackles
/// stay), dresses it in its faction's <c>slave clothing</c> where the slot is free, says event 35 INTRODUCING_NEW_SLAVE (37 RECAPTURED_A_SLAVE for
/// one whose head is shaven already), makes it its faction's slave and shaves its head (<c>Task_ProcessNewSlave</c>, <b>Observed</b>; the head
/// <b>Verified</b>).</item>
/// <item><b>Capture / Carry / Shout</b> (167, 168, 188): see <c>CaptiveSystem.Capture.cs</c>. The slaves' own work (189, 190) is not a job but the
/// AI's <see cref="AiBehaviour.Work"/>.</item>
/// </list>
/// The jobs and the kill timers are not saved (the original keeps the timers in a global map it does not save, <b>Observed</b>); hashed only while
/// any exist.
/// </summary>
public sealed partial class CaptiveSystem(PopulationData data, CombatSystem? combat, CaptiveSettings? settings = null) : ITickSystem, IStateHashed,
        IGoalSource, IDutyGoalOwner
{
    #region State and the serial step

    /// <summary>
    /// The jobs under way, in the order they started.
    /// </summary>
    readonly List<CaptiveJob> _jobs = [];

    /// <summary>
    /// Counts of running jobs by worker or captive. Several jobs can name the same character, including as both worker and captive.
    /// </summary>
    readonly Dictionary<CharacterId, int> _busy = [];

    /// <summary>
    /// Counts of running jobs by cage or other place, including farms. Only the last job ending frees the place.
    /// </summary>
    readonly Dictionary<string, int> _taken = new(StringComparer.Ordinal);

    /// <summary>
    /// The captive goals of the chooser: the finders' picks, the desires and states, the starts and ends of their jobs.
    /// </summary>
    CaptiveGoals? _goalsOfChooser;

    /// <summary>
    /// The order owner of 220 Eat target alive (<see cref="OrderOwner"/>), made on first use.
    /// </summary>
    CaptiveOrders? _orders;

    /// <summary>
    /// The owner of the order 220 Eat target alive (docs/modding.md "Ordering characters"), made on first use.
    /// </summary>
    internal CaptiveOrders OrderOwner => _orders ??= new CaptiveOrders(this);

    /// <summary>
    /// The captive goals (<see cref="_goalsOfChooser"/>), made on first use.
    /// </summary>
    internal CaptiveGoals Goals => _goalsOfChooser ??= new CaptiveGoals(this, data);

    /// <summary>
    /// Prepares the captive goals' commitment-ended mailbox for <paramref name="partitions"/> partitions before parallel think.
    /// </summary>
    internal void PrepareCommitEndedMailbox(int partitions) => _goalsOfChooser?.PrepareCommitEndedMailbox(partitions);

    /// <summary>
    /// Records that <paramref name="slot"/>'s goal commitment ended during parallel think.
    /// </summary>
    internal void NoteCommitEnded(int partitionIndex, int slot) => _goalsOfChooser?.NoteCommitEnded(partitionIndex, slot);

    /// <summary>
    /// The engine goals of the world (the AI's), resolved at the first step that needs them.
    /// </summary>
    DutyGoals? _duties;

    /// <summary>
    /// The events of the jobs, while <see cref="CaptiveSettings.RecordLog"/> is on.
    /// </summary>
    readonly List<CaptiveEvent> _log = [];

    /// <summary>
    /// Refreshes a character's equipment after a job changed what it wears.
    /// </summary>
    readonly CharacterAssembly _assembly = new(data);

    /// <summary>
    /// The XP a meal still awake gains in toughness.
    /// </summary>
    readonly XpService _xp = new(data.Bodies.Constants, data.BodyOptions);

    /// <summary>
    /// The settings (the defaults when none were given).
    /// </summary>
    public CaptiveSettings Settings { get; } = settings ?? new CaptiveSettings();

    /// <summary>
    /// The length of the kill clip in game seconds (the system builder sets the data's <c>chop down static</c>;
    /// <see cref="CaptiveSettings.ChopSeconds"/> without animations).
    /// </summary>
    public float ChopSeconds { get; set; } = (settings ?? new CaptiveSettings()).ChopSeconds;

    /// <summary>
    /// The jobs under way.
    /// </summary>
    public IReadOnlyList<CaptiveJob> Jobs => _jobs;

    /// <summary>
    /// The events of the jobs (only while <see cref="CaptiveSettings.RecordLog"/> is on).
    /// </summary>
    public IReadOnlyList<CaptiveEvent> Log => _log;

    /// <summary>
    /// The serial step: the slavers restored now and then, the racks, every job stepped on, then the captive goals' finders on each character's turn.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (world.Beat(RestoreEveryTicks, TickPhases.SlaverRestore)) RestoreSlavers(world);
        StepRacks(world);
        StepJobs(world);
        OrderRunsFromRisers(world);

        // Each character is looked at once in SweepEveryTicks, on its slot's turn (slot mod the period), so the looks spread over the ticks
        // (docs/simulation.md "Spread sweeps"; the original runs its AI updates 8 characters a frame in turn, FUN_140786e30).
        Goals.Look(world, world.Every(Settings.SweepEveryTicks));
    }

    /// <summary>
    /// Registers the captive goals with the chooser (<see cref="CaptiveGoals.Register"/>).
    /// </summary>
    void IDutyGoalOwner.RegisterGoals(DutyGoals goals) => Goals.Register(goals);

    /// <summary>
    /// Steps every job on, in list order: a job is stepped only while its goal holds the worker (one it no longer holds is left to the AI's sweep,
    /// which ends it), and one over by its own rule is done (<see cref="DutyGoals.Done"/>).
    /// </summary>
    void StepJobs(World world)
    {
        var table = world.Characters;
        _duties ??= world.SystemOf<AiSystem>()?.Duties;
        for (int k = 0; k < _jobs.Count;)
        {
            var j = _jobs[k];
            int w = table.TryResolveNext(j.Worker, out int at) ? at : -1;
            if (j.Ordered && (w < 0 || !OrderOwner.Holds(world, w, j)))
            {
                RemoveJob(k);
                End(world, j, CaptiveEventKind.GaveUp);
                continue;
            }

            if (w < 0 || !j.Ordered && _duties?.Runs(world, w, j.Goal) != true || Step(world, j))
            {
                k++;
                continue;
            }

            RemoveJob(k);
            Finish(world, w, j);
        }
    }

    /// <summary>
    /// A goal's job is over by its own rule: the goal is done (its act-out's task stops), or for a lost walk ends as one
    /// (<see cref="DutyGoals.LostWalk"/>: its target ignored for 20 s), and the worker's finders look again, so its next choice sees what is left.
    /// </summary>
    void Finish(World world, int w, CaptiveJob j)
    {
        if (j.Ordered)
        {
            TaskStart.Stand(world.Characters, w);
            Goals.LookAt(world, w);
            return;
        }

        if (j.LostWalk) _duties!.LostWalk(world, w, j.Goal, j.LostKey);
        else _duties!.Done(world, w, j.Goal);

        Goals.LookAt(world, w);
    }

    /// <summary>
    /// Whether a goal's job lost its walk: called once its walk is over short of the place, true when it had started one (<see cref="CaptiveJob.Walks"/>
    /// above 0), marking the job so (<paramref name="key"/>, its target): the original's plan step ends a running step whose mover is idle away from
    /// its target and ignores that target for 20 s (<c>FUN_14050d970</c>, <b>Verified</b>; no tries). False before its first walk.
    /// </summary>
    internal static bool Lost(CaptiveJob j, IgnoreKey? key)
    {
        if (j.Walks == 0) return false;

        (j.LostWalk, j.LostKey) = (true, key);
        return true;
    }

    /// <summary>
    /// Whether the job's last walk (<see cref="WalkFor"/>) is over and the movement gave it up (no way there, blocked, a locked door:
    /// <see cref="WalkEnd.Failed"/>): then marked a lost walk on <paramref name="key"/> (<see cref="Lost"/>; false before its first walk).
    /// </summary>
    internal static bool OwnWalkLost(CharacterTable table, int w, CaptiveJob j, IgnoreKey? key) =>
        table.Next[w].Task != (byte)CharacterTask.GoTo && table.Cold(w)!.WalkEnd == WalkEnd.Failed && Lost(j, key);

    /// <summary>
    /// A walk of the job's worker on the job's row, counted in <see cref="CaptiveJob.Walks"/>.
    /// </summary>
    internal static void WalkFor(World world, CaptiveJob j, int w, Vector2 to, byte mode)
    {
        TaskStart.Walk(world, w, to, mode, RowOf(j.Kind), j.Source);
        j.Walks++;
    }

    /// <summary>
    /// A job whose own task's walk found no way (a lift's or a loot's, <see cref="CarrySystem.LiftWalkFails"/>): ends it (false, for the step) as a
    /// lost walk on <paramref name="key"/>, as the original's plan step answers any failed mover (<c>FUN_14050d970</c>, <b>Verified</b>).
    /// </summary>
    bool LostOwnWalk(World world, CaptiveJob j, IgnoreKey? key)
    {
        (j.LostWalk, j.LostKey) = (true, key);
        return End(world, j, CaptiveEventKind.GaveUp);
    }

    /// <summary>
    /// One tick of a loot run (<see cref="CaptiveJobKind.LootFood"/>): over once the loot task ends; a lost walk when no path gets the looter to its
    /// body (<see cref="CarrySystem.LootWalkFails"/>).
    /// </summary>
    bool StepLootFood(World world, CaptiveJob j, int w)
    {
        if (world.Characters.Next[w].Task != (byte)CharacterTask.Loot) return End(world, j, null);

        return world.SystemOf<CarrySystem>()?.LootWalkFails(world, w) != true || LostOwnWalk(world, j, IgnoreKey.Of(j.Captive));
    }

    /// <summary>
    /// The job a goal's act-out runs for <paramref name="worker"/> (null: none).
    /// </summary>
    internal CaptiveJob? JobOf(CharacterId worker, TaskType goal) =>
        JobIndex(worker, goal) is >= 0 and var k ? _jobs[k] : null;

    /// <summary>
    /// Index of the first matching job in start order, or -1.
    /// </summary>
    int JobIndex(CharacterId worker, TaskType goal)
    {
        if (!Busy(worker)) return -1;

        for (int k = 0; k < _jobs.Count; k++)
            if (_jobs[k].Worker == worker && _jobs[k].Goal == goal) return k;

        return -1;
    }

    /// <summary>
    /// Starts a goal's job (<see cref="CaptiveGoals"/>, serial): it is kept with the others and its start logged.
    /// </summary>
    internal void Begin(World world, CaptiveJob job)
    {
        _jobs.Add(job);
        ChangeClaims(job, 1);
        Note(world, CaptiveEventKind.Started, job);
    }

    /// <summary>
    /// Releases the job's claims before the next finder runs, including a fresh look on the same tick.
    /// </summary>
    void RemoveJob(int index)
    {
        ChangeClaims(_jobs[index], -1);
        _jobs.RemoveAt(index);
    }

    /// <summary>
    /// The worker, captive and place are fixed for the lifetime of a job. Keep their counts as jobs start and end.
    /// </summary>
    void ChangeClaims(CaptiveJob job, int change)
    {
        CountClaim(_busy, job.Worker, change);
        CountClaim(_busy, job.Captive, change);
        CountClaim(_taken, job.Cage, change);
    }

    /// <summary>
    /// Adds or releases one claim and keeps only keys still in use.
    /// </summary>
    static void CountClaim<TKey>(Dictionary<TKey, int> claims, TKey key, int change) where TKey : notnull
    {
        int count = claims.GetValueOrDefault(key) + change;
        if (count == 0) claims.Remove(key);
        else claims[key] = count;
    }

    /// <summary>
    /// A goal holding <paramref name="worker"/> ended by the chooser or what took the worker (<see cref="IDutyGoal.End"/>, serial): its job goes, given
    /// up, and its clip with it; a captive of a kill or a meal that died meanwhile still resets its town's kill timer (the task's end does,
    /// <c>FUN_140353990</c>). The task is left to whatever ended the goal.
    /// </summary>
    internal void Drop(World world, CharacterId worker, TaskType goal)
    {
        int index = JobIndex(worker, goal);
        if (index < 0) return;

        var j = _jobs[index];
        RemoveJob(index);
        var table = world.Characters;
        if (table.TryResolveNext(worker, out int w) && table.Cold(w) is { } wc)
        {
            if (j.Kind != CaptiveJobKind.Fetch) wc.ActionClip = null;
            else if (wc.PickingUpItem == j.Item) wc.PickingUpItem = null;
        }

        if (j.Kind is CaptiveJobKind.Kill or CaptiveJobKind.Eat && !j.Town.IsNone && table.TryResolveNext(j.Captive, out int c)
            && table.Cold(c)?.Medical is { Dead: true })
            ResetKill(world, j.Town);

        Note(world, CaptiveEventKind.GaveUp, j);
    }

    /// <summary>
    /// Hashes the goals' picks, the jobs and the kill timers (each only once any exist).
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        _goalsOfChooser?.Hash(ref hasher);
        if (_jobs.Count == 0 && _killAt.Count == 0) return;   // only once in use, so worlds without captives hash as before
        hasher.Add(0x43617074);
        hasher.Add(_jobs.Count);
        foreach (var j in _jobs) j.Hash(ref hasher);
        hasher.Add(_killAt.Count);
        foreach (var (site, at) in _killAt)
        {
            hasher.Add(site);
            hasher.Add(at);
        }

        hasher.Add(_timerRolls);
    }

    #endregion

    #region Jobs

    /// <summary>
    /// The ANIMATION records the jobs hold (<c>Task_KillPrisoner</c>, <c>Task_EatPrisoner</c>, <c>Task_ProcessNewSlave</c>, <b>Observed</b>).
    /// </summary>
    public const string ChopClip = "chop down static", EatClip = "eat", ProcessClip = "medic";

    /// <summary>
    /// EventTriggerEnum values the captive jobs fire (docs/game/dialogue.md "Enums").
    /// </summary>
    public const int MarkedForDeath = 10, ScreamingTorture = 11, IntroducingNewSlave = 35, RecapturedSlave = 37, SlaveDelivery = 39,
            EatingSounds = 52;

    /// <summary>
    /// Whether a job holds the character as its worker or its captive.
    /// </summary>
    internal bool Busy(CharacterId id) => _busy.ContainsKey(id);

    /// <summary>
    /// Whether a job is on the cage.
    /// </summary>
    internal bool Taken(string cage) => _taken.ContainsKey(cage);

    /// <summary>
    /// The distance from its target within which the job starts its work (at a cage, past the cage's <c>use range</c>): its order's own
    /// (<see cref="CaptiveJob.Reach"/>), else <see cref="CaptiveSettings.Reach"/>.
    /// </summary>
    float ReachOf(CaptiveJob j) => j.Reach ?? Settings.Reach;

    /// <summary>
    /// Whether the worker of a job on a body lying free is at it: within the job's reach (<see cref="ReachOf"/>), or within
    /// <see cref="CaptiveSettings.Slack"/> once a walk of the job ended (<paramref name="walking"/> false). Either way only on the body's floor
    /// (<see cref="CarrySystem.InReach"/>): the rows these jobs plan reach the body through <c>isAtLocation</c>, for a character
    /// <c>AI::isWithinChoppingRange</c> (<c>FUN_14059c6d0</c>, <b>Verified</b>: the flat distance and the same floor, or heights close enough), so
    /// one standing a level below it is not at it (#4564).
    /// </summary>
    bool AtBody(World world, CaptiveJob j, int w, int c, bool walking)
    {
        var next = world.Characters.Next;
        return CarrySystem.InReach(world, next[w], next[c], !walking && j.Walks > 0 ? MathF.Max(ReachOf(j), Settings.Slack) : ReachOf(j));
    }

    /// <summary>
    /// Sends the worker of a job on a body lying free to it, onto the floor it lies on (<see cref="MovementSystem.FloorApproach"/>).
    /// </summary>
    static void WalkToBody(World world, CaptiveJob j, int w, int c, byte mode) =>
        TaskStart.Walk(world, w, MovementSystem.FloorApproach(world, world.Characters.Next[c].Position), mode, RowOf(j.Kind), j.Source);

    /// <summary>
    /// The one way a worker of a job on a slave lying free gets to it, at its own pace: null once it stands there, else what the job's step returns,
    /// true while it walks and the job's end when the slave cannot be reached.
    /// </summary>
    bool? Approach(World world, CaptiveJob j, int w, int c, CharacterCold wc)
    {
        var table = world.Characters;
        bool walking = table.Next[w].Task == (byte)CharacterTask.GoTo;
        if (AtBody(world, j, w, c, walking))
        {
            TaskStart.Stand(table, w);
            return null;
        }

        if (walking && HeadsForBody(world, w, c)) return true;
        if (!walking && (Lost(j, IgnoreKey.Of(j.Captive)) || ++j.Walks > Settings.Walks)) return End(world, j, CaptiveEventKind.GaveUp);

        WalkToBody(world, j, w, c, MoveStart.OwnOr(wc, SpeedMode.Walk));
        return true;
    }

    /// <summary>
    /// Whether the walk the worker is on still ends at the body: at its own point, or at the floor point beside it that <see cref="WalkToBody"/>
    /// sent it to.
    /// </summary>
    static bool HeadsForBody(World world, int w, int c)
    {
        var goal = world.Characters.Next[w].Goal;
        var at = world.Characters.Next[c].Position;
        if (Vector2.Distance(goal, new Vector2(at.X, at.Z)) <= 5) return true;

        var floor = MovementSystem.FloorApproach(world, at);
        return Vector2.Distance(goal, new Vector2(floor.X, floor.Z)) <= 5;
    }

    /// <summary>
    /// Whether the worker walks the job's own walk: a GoTo whose running row is the job's (<see cref="RowOf"/>). A walk it was on when the job
    /// started, its AI's or an errand's, is not, so the job sends its own at once, as a goal taken up ends the plan before it (docs/game/ai-tasks.md
    /// "Precedence").
    /// </summary>
    static bool WalksOwn(CharacterTable table, int w, CaptiveJob j) =>
        table.Next[w].Task == (byte)CharacterTask.GoTo && table.Cold(w)?.Running?.Row == RowOf(j.Kind);

    /// <summary>
    /// The row a job's walks act out (<see cref="TaskStart.Walk(World, int, Vector3, byte, TaskType, TaskSource)"/>): the task its goal plans to
    /// (<see cref="CaptiveJobKind"/>).
    /// </summary>
    static TaskType RowOf(CaptiveJobKind kind) => kind switch
    {
        CaptiveJobKind.Kill => TaskType.KillCageOccupant,
        CaptiveJobKind.Eat or CaptiveJobKind.EatBody => TaskType.EatTargetAlive,
        CaptiveJobKind.Process => TaskType.ProcessAndStripNewSlave,
        CaptiveJobKind.Gather => TaskType.GetSlave,
        CaptiveJobKind.Deliver => TaskType.GoToSomewhereForDeliveringSlaves,
        CaptiveJobKind.Sell => TaskType.GiveAllMySlavesTo,
        CaptiveJobKind.CageSelf => TaskType.SlaveGetInMyMastersCage,
        CaptiveJobKind.Capture => TaskType.CaptureNewSlaves,
        CaptiveJobKind.Carry => TaskType.CarryWoundedSlaves,
        CaptiveJobKind.Shout => TaskType.WorkTheSlaves,
        CaptiveJobKind.Liberate => TaskType.LiberateAllThePrisoners,
        CaptiveJobKind.EatCrops => TaskType.EatCrops,
        CaptiveJobKind.Worship => TaskType.WorshipTarget,
        CaptiveJobKind.DogPlay => TaskType.PlayBecauseIHaveALimbInMouth,
        CaptiveJobKind.Fetch or CaptiveJobKind.LootFood => TaskType.Pickup,
        _ => TaskType.ChaseAllyDogsWithMouthLimbs,
    };

    /// <summary>
    /// The plan's equip step before 134 Kill prisoner (B list hasWeaponEquipped; 6 <c>Task_EquipBestWeapon</c> <c>FUN_140346c30</c>, <b>Verified</b>:
    /// the weapon on its back, then on its hip, else for a non-player any WEAPON item of its inventory), as the kill's start makes sure of it: a
    /// captor with a weapon in a weapon slot draws it; one carrying a melee weapon elsewhere puts it in a free slot first (<b>engine reading</b>: with
    /// no free slot the original's equip is not read). A person with none draws its fists (<see cref="DrawFists"/>). False only when row 6 cannot
    /// run: an animal with no weapon, or a person swimming or with no working arm; the start is then refused.
    /// </summary>
    internal bool DrawWeapon(CharacterCold cold)
    {
        if (cold.Fighter is null || cold.Inventory is not { } inv) return false;
        // A worn unarmed weapon in hand is not swapped for a packed one (engine extension, docs/characters.md "Worn unarmed weapons").
        if (cold.Fighter is { Unarmed: true, Weapon: null }
                && inv.All().FirstOrDefault(i => i.Type == FcsRecordType.Weapon && !InventoryCommands.IsEquipmentSection(i.Section)) is { } packed)
        {
            var owner = inv.Items.Contains(packed) ? inv : inv.Backpack?.Contents;
            int at = owner?.Items.IndexOf(packed) ?? -1;
            if (at >= 0)
            {
                owner!.Items.RemoveAt(at);
                if (InventoryCommands.TryEquip(inv, packed, cold)) _assembly.RefreshEquipment(cold);
                else owner.Items.Insert(at, packed);   // no free weapon slot: left where it was
            }
        }

        if (cold.Fighter is not { Unarmed: false } armed) return DrawFists(cold);
        cold.DrawnWeapon = CombatSystem.MeleeDrawn(armed);
        return true;
    }

    /// <summary>
    /// The fists of a person with no weapon to draw (<b>Verified</b>, docs/game/locks.md "Weapon in hand"): <c>Task_EquipBestWeapon</c> equips nothing
    /// and the equip handler holds the character's own FISTS weapon, so state 5 holds and 134's blows are the fists' (<c>Task_KillPrisoner</c>'s
    /// update reads no held weapon). Row 6's list B (!139 not swimming, 38 an arm that works) decides; an animal's hand is another field. False
    /// when row 6 cannot run.
    /// </summary>
    static bool DrawFists(CharacterCold cold)
    {
        if (cold.Fighter is { IsAnimal: true }) return false;
        if (DoorPlan.BasherHolds(StateType.MeSwim, cold) || !DoorPlan.BasherHolds(StateType.HasOneWorkingArm, cold)) return false;

        cold.DrawnWeapon = WeaponKinds.None;
        cold.FistsDrawn = true;
        return true;
    }

    #endregion

    #region Finders

    /// <summary>
    /// The kill timer of each town: the game hour from which a kill is wanted again (FUN_14034a810's map), by <see cref="TimerKey"/>.
    /// </summary>
    readonly SortedDictionary<int, double> _killAt = [];

    /// <summary>
    /// The kill timer rolls made so far (each one's salt, so two rolls of one town differ).
    /// </summary>
    int _timerRolls;

    /// <summary>
    /// The salt of the kill timer's roll.
    /// </summary>
    const ulong TimerSalt = 0x4B696C6C54696D72;

    /// <summary>
    /// The ex-slave's lowest slave level (FUN_1405a51e0).
    /// </summary>
    const float ExSlaveFloor = 0.01f;

    /// <summary>
    /// The game hour from which the town <paramref name="site"/> wants a kill again (null: not asked yet).
    /// </summary>
    public double? KillTimer(int site) => KillTimer(CampaignTown.OfSite(site));
    /// <summary>
    /// The game hour from which <paramref name="town"/>, a nest too, wants a kill again (null: not asked yet).
    /// </summary>
    public double? KillTimer(CampaignTown town) => _killAt.TryGetValue(TimerKey(town), out double at) ? at : null;

    /// <summary>
    /// A town's number among the kill timers: a placed town's site, a nest's and a player town's far above and below those.
    /// </summary>
    internal static int TimerKey(CampaignTown town) =>
        town.Site >= 0 ? town.Site : town.Nest > 0 ? 0x4E657374 + town.Nest : -1 - town.PlayerTown;

    /// <summary>
    /// The town's cages (registering its fixtures when nobody has yet).
    /// </summary>
    internal IEnumerable<Fixture> CagesOf(World world, int site) => CagesOf(world, data, site);

    /// <summary>
    /// The town's cages (registering its fixtures when nobody has yet).
    /// </summary>
    static IEnumerable<Fixture> CagesOf(World world, PopulationData data, int site)
    {
        if (!world.Fixtures.IsRegistered(site)) world.Fixtures.RegisterSite(world, data, site);
        foreach (var f in world.Fixtures.Cages)
            if (f.Site == site) yield return f;
    }

    /// <summary>
    /// The live character held in a cage, or -1.
    /// </summary>
    internal static int OccupantSlot(World world, Fixture f)
    {
        var table = world.Characters;
        if (FixtureRegistry.IsFree(table, f) || !table.TryResolveNext(f.Occupant, out int s) || table.Cold(s) is not { Medical: { Dead: false } })
            return -1;

        return s;
    }

    /// <summary>
    /// The town the kill and eat goals read: the town the worker stands in (the character status's town, `+0x88`: the kill rate's gate and its timer
    /// key, a nest too, <b>Verified</b> `FUN_14032e9b0`), else its squad's town (<b>engine reading</b>).
    /// </summary>
    internal CampaignTown FateTown(World world, int slot, Blackboard board) =>
        AiSystem.HeldStatusTown(data, world, slot) is { IsNone: false } here ? here : CampaignTown.OfSite(board.Town);

    /// <summary>
    /// The cage whose occupant a killer or eater takes (<c>FUN_1408d0d90</c> over the cage finder <c>FUN_1408d0770</c> in its occupied mode,
    /// <b>Verified</b>): <see cref="FixtureRegistry.FindCage"/> with <c>occupied</c>, over the candidates of the worker's town
    /// (<see cref="FixtureRegistry.CageCandidates"/>: its town, else its faction's nearest, plus its home's) with the faction and usable tests of the
    /// finder (a cage of another faction only when <see cref="FixtureRegistry.CanUse"/> passes) and the weights clamp(1 - d^2 / 4608^2, 1e-5, 1),
    /// x100 own faction, x100 in the worker's home. Not one whose occupant is dead or another job's. A robot occupant (RACE <c>robot</c>) does not
    /// leave the cage out: the finder wrapper tests it only on the best cage, and then there is no target this ask (<c>FUN_1408d0d90</c>,
    /// <b>Verified</b>). The wrapper remembers its choice (<see cref="AiMind.FateCage"/>, stored before the robot test): while the remembered cage
    /// holds a captive it is returned as it is (no weighting, no robot test, <paramref name="fresh"/> false: no event 10); once it holds none the
    /// memory is cleared and the search runs again. <b>Engine choice</b>: a dead occupant counts as none (the jobs work live captives only), and a
    /// remembered cage another job works is no target this ask.
    /// </summary>
    internal Fixture? FateTarget(World world, int slot, CharacterCold cold, string? home, out bool fresh, bool remember = true)
    {
        fresh = false;
        var table = world.Characters;
        var mind = cold.Ai;
        if (mind?.FateCage is { } id)
        {
            if (world.Fixtures.Find(id) is { } kept && OccupantSlot(world, kept) is >= 0 and var held)
                return Taken(kept.Id) || Busy(table.IdOf(held)) ? null : kept;

            if (remember) mind.FateCage = null;
        }

        var best = world.Fixtures.FindCageAmong(world, cold, table.Next[slot].Position, home, data,
            f => Taken(f.Id) || OccupantSlot(world, f) is not (>= 0 and var s) || Busy(table.IdOf(s)), occupied: true);
        if (best is null) return null;
        if (mind is not null && remember) mind.FateCage = best.Id;
        fresh = true;
        return table.Cold(table.TryResolveNext(best.Occupant, out int o) ? o : slot)!.Race is { IsRobot: true } ? null : best;
    }

    /// <summary>
    /// <see cref="CagesFull(World, PopulationData, int, CharacterCold)"/> of the towns this system runs in.
    /// </summary>
    public bool CagesFull(World world, int site, CharacterCold who) => CagesFull(world, data, site, who);

    /// <summary>
    /// Whether the cages are full (<see cref="CagesFull(World, PopulationData, int)"/>) for <paramref name="who"/> as if it stood in the placed town
    /// <paramref name="site"/>.
    /// </summary>
    public static bool CagesFull(World world, PopulationData data, int site, CharacterCold who) =>
        AllHeld(world, who, world.Fixtures.CagesAround(world, data, who, CampaignTown.OfSite(site)));

    /// <summary>
    /// The state CAGES_ARE_ALL_FULL of the character in <paramref name="slot"/> (<c>FUN_1405a1ab0</c>, <b>Verified</b>): every cage the building
    /// gatherer gives it (<c>FUN_1408cbea0</c> mask 0x100, <see cref="FixtureRegistry.CagesInReach"/>: the cages <see cref="FateTarget"/> chooses
    /// from) that <see cref="FixtureRegistry.CanUse"/> (<c>canIUseThisBuilding</c>) passes for it holds a live character, and there is at least one.
    /// </summary>
    internal static bool CagesFull(World world, PopulationData data, int slot)
    {
        var who = world.Characters.Cold(slot)!;
        return AllHeld(world, who, world.Fixtures.CagesInReach(world, data, who, world.Characters.Next[slot].Position));
    }

    /// <summary>
    /// Whether each of <paramref name="cages"/> that <paramref name="who"/> may use holds a live character, and there is at least one.
    /// </summary>
    static bool AllHeld(World world, CharacterCold who, IReadOnlyList<Fixture> cages)
    {
        bool any = false;
        foreach (var f in cages)
        {
            if (!world.Fixtures.CanUseGathered(world, who, f)) continue;
            if (OccupantSlot(world, f) < 0) return false;
            any = true;
        }

        return any;
    }

    /// <summary>
    /// The kill rate (AI slot 20, <c>FUN_14032e9b0</c>) of the character in <paramref name="slot"/>: the town's timer has run out, or all the cages
    /// it knows are full (<see cref="CagesFull(World, PopulationData, int)"/>). The first ask sets the timer.
    /// </summary>
    internal bool KillDue(World world, CampaignTown town, int slot)
    {
        double at = KillTimer(town) ?? ResetKill(world, town);
        return world.GameHours >= at || CagesFull(world, data, slot);
    }

    /// <summary>
    /// Sets the town's kill timer anew and returns it.
    /// </summary>
    double ResetKill(World world, CampaignTown town) => _killAt[TimerKey(town)] = NextKill(world, TimerKey(town));

    /// <summary>
    /// now + uniform[1, 15) game hours (<c>FUN_14034a810</c>).
    /// </summary>
    double NextKill(World world, int key) =>
        world.GameHours + 1 + 14 * Rng.Float(Rng.Hash(world.Seed, (ulong)(uint)key, RngPurpose.Slow, TimerSalt + (ulong)_timerRolls++));

    /// <summary>
    /// A captive a slaver processes (<c>FUN_1408cc110</c> for 260, <c>FUN_1408cd630</c> for 183, through <c>BuildingFinder_SlavesToProcess</c>,
    /// <b>Observed</b>): a cage of the town whose owner is not the player's faction and that the worker may use
    /// (<c>Ownerships::canIUseThisBuilding</c>, <see cref="Locks.FixtureRegistry.CanUse(World, CharacterCold, Locks.Fixture)"/>: its own faction, a
    /// non-enemy cage outdoors in its home town, one indoors in a public building, else an ally; <c>FUN_1408db510</c>), holding a live character no
    /// other job works. 260 takes an awake occupant that is no slave; 183 one on the worker's floor and in its building (or both outdoors) within
    /// <see cref="CaptiveSettings.WatchRange"/> in 3D, whose owner (if any) is an ally and that is not a slave of an owner that still looks one
    /// (<c>FUN_1408ca3d0</c>; its flag <c>0x3e0</c> is taken as slave state 1, <b>Unknown</b>). With <see cref="CaptiveSettings.SpareOwnFaction"/>
    /// neither takes an occupant of the worker's own faction that is no slave.
    /// </summary>
    internal Fixture? ProcessTarget(World world, int slot, CharacterCold cold, int site, bool watching)
    {
        var table = world.Characters;
        var at = table.Next[slot].Position;
        foreach (var f in CagesOf(world, site))
        {
            if (f.Owner < 0 || OccupantSlot(world, f) is not (>= 0 and var s)) continue;
            if (world.Players.Of(f.Owner) is not null || !world.Fixtures.CanUse(world, cold, f)) continue;
            if (Taken(f.Id) || Busy(table.IdOf(s))) continue;

            var c = table.Cold(s)!;
            if (Spared(cold, c)) continue;

            if (watching)
            {
                // The cage must be on the watcher's floor and in its building (two outdoor parties have the same, null, handle) and within 180 in 3D
                // (FUN_1408cd630). A cage placed in a house is in the house.
                if (world.Sight.FloorOfFixture(world, f) != world.Sight.FloorOf(slot, at)
                        || world.Sight.BuildingOfFixture(world, f) != world.Sight.BuildingOf(slot)
                    || Vector3.DistanceSquared(at, f.Position) > Settings.WatchRange * Settings.WatchRange) continue;
                // A slave of an allied owner that still looks one is left alone, as is any of an owner who is no ally; the rest are processed
                // (FUN_1408ca3d0).
                if (!NeedsProcessing(cold, c)) continue;
            }
            else if (c.SlaveState != 0 || c.Medical is { Incapacitated: true }) continue;
            return f;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="worker"/> leaves caged <paramref name="c"/> alone: <see cref="CaptiveSettings.SpareOwnFaction"/> is on and it is of
    /// the worker's own faction and no slave.
    /// </summary>
    bool Spared(CharacterCold worker, CharacterCold c) => Settings.SpareOwnFaction && c.SlaveState == 0 && c.Faction == worker.Faction;

    /// <summary>
    /// The first pass of the watchers' finder (183, <c>FUN_1408cd630</c>, <b>Verified</b>: it walks the watcher's sensed list, masks 0x60 / 0x110):
    /// the nearest (engine choice; the original takes the first) live character within sight range that the watcher senses
    /// (<see cref="CharacterFacts.Perceives"/>: one it has not seen or heard, a sneaking one or one in another building, is none, #649), in slave
    /// state 1 or 2, not carried, free or caged (the list's prisoner bit 9 is not masked out, so a caged slave in sight is taken wherever its cage
    /// stands; one in a bed is left out, engine choice), no animal, not another job's, and <see cref="NeedsProcessing"/>. The scan skips
    /// targets for which the restraining step cannot plan (<see cref="CanRestrainForProcessing"/>). No distance bound. -1: none.
    /// </summary>
    internal int FreeSlaveToProcess(World world, int slot, CharacterCold me)
    {
        var scan = new FreeScan { System = this, World = world, Self = slot, Me = me, Best = -1, BestD2 = float.MaxValue };
        var p = world.Characters.Next[slot].Position;
        world.Grid.Query(p.X, p.Z, AggroSystem.RangeOf(me, AggroSystem.OutdoorSight), ref scan, static (int v, ref FreeScan st) =>
        {
            var table = st.World.Characters;
            if (v == st.Self || !table.Next[v].Alive || table.Cold(v) is not { SlaveState: not 0, Medical: { Dead: false }, Race: not null } c
                    || !c.CarriedBy.IsNone || c.InSomething is not (HeldState.None or HeldState.Imprisoned)
                || c.Fighter is { IsAnimal: true } || c.Appearance?.Animal is not null) return;
            var id = table.IdOf(v);
            if (st.System.Busy(id) || !st.System.NeedsProcessing(st.Me, c) || !CanRestrainForProcessing(c)) return;

            if (!CharacterFacts.Perceives(st.World, st.Self, v)) return;

            float d2 = Vector3.DistanceSquared(table.Next[st.Self].Position, table.Next[v].Position);
            if (d2 < st.BestD2 || d2 == st.BestD2 && v < st.Best) (st.Best, st.BestD2) = (v, d2);
        });
        return scan.Best;
    }

    /// <summary>
    /// The state of <see cref="FreeSlaveToProcess"/>'s scan: the watcher, and the nearest slave found so far.
    /// </summary>
    struct FreeScan
    {
        /// <summary>
        /// The system scanning.
        /// </summary>
        public CaptiveSystem System;
        /// <summary>
        /// The world.
        /// </summary>
        public World World;
        /// <summary>
        /// The watcher's slot.
        /// </summary>
        public int Self;
        /// <summary>
        /// The watcher.
        /// </summary>
        public CharacterCold Me;
        /// <summary>
        /// The nearest slave so far (-1: none).
        /// </summary>
        public int Best;
        /// <summary>
        /// Its squared distance.
        /// </summary>
        public float BestD2;
    }

    /// <summary>
    /// The watchers' needs-processing test (<c>FUN_1408ca3d0</c>, <b>Verified</b>) for a live character that is no animal and not carried: one
    /// without an owner needs it; one whose owner is no ally of the watcher does not; one of an allied owner does when it is an escaped or ex-slave
    /// (state 2, 3), and a slave unless its head is shaven (Character vslot 124 <c>0x3e0</c>, <c>CharacterHuman::isHeadShaven</c>) and it looks like
    /// a slave (<see cref="LooksLikeASlave"/>). So a slave once processed, shaven and in its kit, is left alone. Its other test, that no other member
    /// of the platoon works the target (<c>FUN_1402690e0</c>), is the callers' <c>Busy</c>.
    /// </summary>
    bool NeedsProcessing(CharacterCold watcher, CharacterCold c) =>
        c.SlaveOwner < 0 || Allied(watcher.Faction, c.SlaveOwner) && (c.SlaveState is 2 or 3 || !c.Shaved || !LooksLikeASlave(watcher, c));

    /// <summary>
    /// Processing (182) requires a chained target. Restraining (166) can supply that state only when the target counts as down,
    /// including when it is in a cage (docs/game/ai-tasks.md, states 7 and 134).
    /// </summary>
    static bool CanRestrainForProcessing(CharacterCold target) => LockSystem.Chained(target) || CharacterFacts.TargetDown(target);

    /// <summary>
    /// The looks-like-a-slave test with the watcher's faction (<c>FUN_1405a6bb0</c>, <b>Verified</b>, docs/game/ai-tasks.md "Looks like a slave"): an
    /// animal passes and a law enforcer or a diplomat (NPC class 1, 5) fails; without the faction's <c>allow slaves weapons</c> a weapon in hand or
    /// in a weapon section fails it; the armour and legs sections must each hold nothing, a slave garment (<c>stigma</c> 6) or one of the faction's
    /// <c>slave clothing</c>; then the boots section passes with shackles in it, and empty only with shackles in the armour section on a shaven head,
    /// locked or not (<see cref="LockSystem.IsShackles"/>).
    /// </summary>
    internal bool LooksLikeASlave(CharacterCold watcher, CharacterCold c)
    {
        if (c.Fighter is { IsAnimal: true }) return true;
        if (c.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Diplomat) return false;
        var faction = (uint)watcher.Faction < (uint)data.Factions.Count ? data.FactionRecord(watcher.Faction) : null;
        if (faction is not { AllowSlavesWeapons: true } && !CharacterFacts.TargetUnarmed(c)) return false;

        string[] clothing = SlaveClothing(watcher.Faction);
        var armour = c.Inventory?.Items.Find(i => i.Section == "armour");
        if (!SlaveWear(armour, clothing) || !SlaveWear(c.Inventory?.Items.Find(i => i.Section == "legs"), clothing))
            return false;

        return c.Inventory?.Items.Find(i => i.Section == "boots") is { } boots ? LockSystem.IsShackles(boots) : LockSystem.IsShackles(armour) && c.Shaved;
    }

    /// <summary>
    /// An armour or legs piece a slave may wear: none, a slave garment (<c>stigma</c> 6) or one of the watcher's faction's <c>slave clothing</c>.
    /// </summary>
    bool SlaveWear(ItemInstance? item, string[] clothing) =>
        item is null || data.Db.Find(item.Record)?.GetInt("stigma", 0) == SlaveStigma || clothing.Contains(item.Record);

    /// <summary>
    /// The cage a liberator opens (276, <c>BuildingFinder_CagesToLiberate</c> <c>FUN_1408cf140</c>, <b>Verified</b> by decompile): of the cages in
    /// the 3 x 3 zone cells round the worker (<c>FUN_1409fc450</c>, <see cref="Data.World.WorldLayout.WithinOneZone"/>) whose town is its status
    /// town (<c>+0x88</c>, <see cref="AiSystem.StatusTownAt"/> as its next update writes it; a player outpost or a nest too), of any town when it has
    /// none (<c>FUN_1409fb880</c>, a null town passes every building; the cage's town as <see cref="CageTown"/>), the first in list order that
    /// <see cref="Liberable"/> passes; no distance test. The order is Meitou's (<b>engine choice</b>): the registry's, which is that of the towns'
    /// registration and the player's buildings' (built, or read from a save); the original's is its loaded-zone map's, then each zone's
    /// <c>set&lt;Building*&gt;</c> by address. Null: none (the finder's 0).
    /// </summary>
    internal Fixture? LiberateTarget(World world, int slot, CharacterCold cold)
    {
        var at = world.Characters.Next[slot].Position;
        var town = AiSystem.StatusTownNow(data, world, slot, cold);
        if (town.Site >= 0 && !world.Fixtures.IsRegistered(town.Site)) world.Fixtures.RegisterSite(world, data, town.Site);

        var asker = world.Characters.IdOf(slot);
        var goals = SquadGoals.Of(world);
        foreach (var f in world.Fixtures.Cages)
        {
            if (!Data.World.WorldLayout.WithinOneZone(at.X, at.Z, f.Position.X, f.Position.Z)) continue;
            if (!town.IsNone && CageTown(world, f) != town) continue;
            if (Liberable(world, asker, cold, f, goals)) return f;
        }

        return null;
    }

    /// <summary>
    /// Whether a liberator frees the cage's occupant (<c>FUN_1408db880</c>, <c>FUN_1408cf140</c>, <b>Verified</b> by decompile): a cage whose
    /// faction fails the relation test <c>FUN_1406b2630</c> (neither the worker's nor allied to it; a cage of no faction fails it too), not on
    /// the worker's path-impossible list (<c>FUN_1405b0290</c>, its lost walks), holding a live occupant that is not the worker's enemy, that its
    /// squad's long-term tags do not mark hated (<c>FUN_1405995d0</c>, & 0x2b0) and that no squad mate works (<c>FUN_1402690e0</c> on the squad's
    /// own blackboard; another squad's liberator may head for the same captive).
    /// </summary>
    bool Liberable(World world, CharacterId asker, CharacterCold cold, Fixture f, SquadGoals goals)
    {
        var table = world.Characters;
        if (f.Owner >= 0 && (f.Owner == cold.Faction || Allied(cold.Faction, f.Owner))) return false;
        if (cold.IsIgnored(new IgnoreKey(f.Id, default), world.Tick)) return false;
        if (OccupantSlot(world, f) is not (>= 0 and var s)) return false;

        var occupant = table.IdOf(s);
        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        bool enemy = table.TryResolveNext(asker, out int a)
            && CharacterFacts.RegardsEnemy(world, memory, data.Relations, a, cold, s, table.Cold(s)!, disguise: true);
        if (enemy) return false;
        if (Hates(world, cold, occupant)) return false;

        return goals.Working(cold.SquadId, asker, GoalTarget.Of(occupant)) == 0;
    }

    /// <summary>
    /// Whether the squad's long-term tags on <paramref name="who"/> mark it hated (<c>FUN_1405995d0</c>: STOLE_FROM_ME, MY_CAPTOR,
    /// DEFEATED_MY_SQUAD_ONCE or KILLED_MY_FRIEND).
    /// </summary>
    bool Hates(World world, CharacterCold cold, CharacterId who)
    {
        var memory = (_talk ??= world.SystemOf<Dialogue.DialogueSystem>())?.Memory.Find(world, cold.SquadId, who);
        return (memory?.Long & Dialogue.MemoryTag.HateMask) is > 0;
    }

    /// <summary>
    /// Whether a squad mate of the liberator works <paramref name="occupant"/> (276's start, as its finder's test).
    /// </summary>
    internal bool LiberateClaimed(World world, CharacterId asker, CharacterCold cold, CharacterId occupant) =>
        SquadGoals.Of(world).Working(cold.SquadId, asker, GoalTarget.Of(occupant)) > 0;

    /// <summary>
    /// The town a cage's building belongs to (<c>FUN_1400f6c20</c>, <see cref="Construction.TownLookup.KeyOf"/>): a placed town's cage its town, a
    /// nest camp's its nest, a player-built one its outpost, the town of the house it stands in, or the nearest one
    /// (<see cref="Construction.TownLookup.TownOf"/>); none when Meitou cannot name it.
    /// </summary>
    static CampaignTown CageTown(World world, Fixture f)
    {
        if (f.Site >= 0) return CampaignTown.OfSite(f.Site);
        if (f.Wild >= 0) return CampaignTown.OfNest(f.Wild);
        return world.Buildings.Find(f.Building) is { } site ? Construction.TownLookup.TownOf(world, site) : CampaignTown.None;
    }

    /// <summary>
    /// A character's "looks like a slave" level in 0..1 (status object +0xf4, shown by the inventory window's data panel and the status tooltip;
    /// <c>FUN_1405a51e0</c>, <b>Observed</b>, docs/game/ui-screens.md): a sum over its worn kit: the hat section empty 0.4 (when a character flag,
    /// <b>Unknown</b>, holds; taken as true), the body section empty 0.1 or holding a locked piece 1, the legs section empty 0.1, a locked piece 1 or
    /// the owner's slave clothing 0.5, the boots section empty 0.1 or a locked piece 1 (a lock in any other section counts nothing). An escaped slave
    /// (state 2) doubles it and keeps at least 0.1, an ex-slave (3) keeps at least 0.01; at most 1. Sections by the item slot ids: 3 head, 5 body
    /// (armour), 6 legs, 9 boots.
    /// </summary>
    public float LooksLikeSlaveLevel(CharacterCold c)
    {
        if (c.Inventory is not { } inv) return 0;
        string[] clothing = (uint)c.SlaveOwner < (uint)(data.Factions?.Count ?? 0) && data.Db.Find(data.Factions![c.SlaveOwner].Id) is { } owner
            ? [.. owner.GetReferences("slave clothing").Select(l => l.TargetStringId)] : [];
        var armour = inv.Items.FirstOrDefault(i => i.Section == "armour");
        var legs = inv.Items.FirstOrDefault(i => i.Section == "legs");
        var boots = inv.Items.FirstOrDefault(i => i.Section == "boots");

        // A locked piece counts 1 in the armour, legs and boots sections only (nothing in the head or any other section).
        float level = inv.Items.Any(i => i.Section == "head") ? 0 : 0.4f;
        level += armour is null ? 0.1f : armour.LockedOn ? 1 : 0;
        level += legs is null ? 0.1f : legs.LockedOn ? 1 : clothing.Contains(legs.Record) ? 0.5f : 0;
        level += boots is null ? 0.1f : boots.LockedOn ? 1 : 0;
        if (c.SlaveState == 2) level = MathF.Max(level * 2, 0.1f);
        else if (c.SlaveState == 3) level = MathF.Max(level, ExSlaveFloor);   // the ex-slave's level is floored, not doubled (FUN_1405a51e0)
        return MathF.Min(level, 1);
    }

    /// <summary>
    /// Whether two factions are allied: the same, or allies in the relations.
    /// </summary>
    internal bool Allied(int a, int b) => a >= 0 && b >= 0
            && (a == b || data.Relations.Knows(a) && data.Relations.Knows(b) && data.Relations.IsAlly(a, b));

    #endregion

    #region One job

    /// <summary>
    /// One tick of a job; false when it is over.
    /// </summary>
    bool Step(World world, CaptiveJob j)
    {
        var table = world.Characters;
        float dt = world.TickSeconds;
        j.Time += dt;

        // No job timer: a job ends by its own rule or when the chooser's goal no longer holds the worker (StepJobs).
        if (!table.TryResolveNext(j.Worker, out int w) || table.Cold(w) is not { } wc || wc.Medical is { Incapacitated: true } || wc.InCombat
            || wc.Fleeing || !wc.CarriedBy.IsNone)
        {
            return End(world, j, CaptiveEventKind.GaveUp);
        }

        return StepUncaged(world, j, w, wc) ?? StepAtCage(world, j, w, wc, dt);
    }

    /// <summary>
    /// One tick of a job that is not done at a cage (the logistics, the slave work, eating bodies or crops, worship, the dogs' games, processing a
    /// loose slave); null for a cage's job.
    /// </summary>
    bool? StepUncaged(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        if (j.Kind is CaptiveJobKind.Gather or CaptiveJobKind.Deliver or CaptiveJobKind.Sell or CaptiveJobKind.CageSelf)
            return StepLogistics(world, j, w, wc);

        if (j.Kind == CaptiveJobKind.Fetch) return wc.PickingUpItem == j.Item || End(world, j, null);
        if (j.Kind == CaptiveJobKind.LootFood) return StepLootFood(world, j, w);

        if (j.Kind is CaptiveJobKind.Capture or CaptiveJobKind.Carry or CaptiveJobKind.Shout)
            return StepSlaveWork(world, j, w, wc);

        if (j.Kind == CaptiveJobKind.EatBody) return StepEatBody(world, j, w, wc);
        if (j.Kind == CaptiveJobKind.EatCrops) return StepEatCrops(world, j, w, wc);
        if (j.Kind == CaptiveJobKind.Worship) return StepWorship(world, j, w, wc);
        if (j.Kind == CaptiveJobKind.DogPlay) return StepPlay(world, j, w, wc);
        if (j.Kind == CaptiveJobKind.DogChase) return StepChase(world, j, w);
        if (j.Kind == CaptiveJobKind.Process && j.Cage.Length == 0) return StepProcessLoose(world, j, w, wc);

        return null;
    }

    /// <summary>
    /// One tick of a job at a cage (kill, eat, liberate, process): over when the captive left the cage or died; the walk there, then facing the
    /// captive while it works.
    /// </summary>
    bool StepAtCage(World world, CaptiveJob j, int w, CharacterCold wc, float dt)
    {
        var table = world.Characters;
        var cage = world.Fixtures.Find(j.Cage);

        if (cage is null || !table.TryResolveNext(j.Captive, out int c) || table.Cold(c) is not { } cc || cc.InWhat != cage.Id || !cc.IsImprisoned
            || cc.Medical is not { Dead: false })
        {
            return Over(world, j, table.TryResolveNext(j.Captive, out int gone) && table.Cold(gone)?.Medical is { Dead: true });
        }

        if (j.Phase == CaptivePhase.Walk)
        {
            if (!Walk(world, j, w, cage, out bool arrived)) return End(world, j, CaptiveEventKind.GaveUp);
            if (!arrived) return true;

            TaskStart.Stand(table, w);
            j.Phase = CaptivePhase.Work;
            j.Time = 0;
            wc.ActionClip = j.Kind switch { CaptiveJobKind.Kill => ChopClip, CaptiveJobKind.Eat => EatClip, _ => ProcessClip };
        }

        // Facing the captive while it works.
        var to = table.Next[c].Position - table.Next[w].Position;
        if (to.X * to.X + to.Z * to.Z > 1e-4f) table.Next[w].Yaw = StrictMathF.Atan2(to.X, to.Z);

        return WorkAtCage(world, j, w, wc, c, cc, dt);
    }

    /// <summary>
    /// The work of a job at a cage, once there: the kill's blows, the eating, the release, the processing.
    /// </summary>
    bool WorkAtCage(World world, CaptiveJob j, int w, CharacterCold wc, int c, CharacterCold cc, float dt)
    {
        var table = world.Characters;

        switch (j.Kind)
        {
            case CaptiveJobKind.Kill:
                {
                    if (combat is null) return End(world, j, CaptiveEventKind.GaveUp);

                    // One blow per chop clip, at 0.55 of it.
                    if (j.Time < (j.Blows + Settings.BlowAt) * MathF.Max(ChopSeconds, 0.1f)) return true;
                    j.Blows++;
                    world.Defer(new Dialogue.DialogueEvent(j.Captive, j.Worker, ScreamingTorture) { Tick = world.Tick + 1 });
                    bool died = combat.Execute(world, w, c, j.Blows);
                    if (cc.Medical!.Incapacitated) TaskStart.Stand(table, c);
                    return died ? Over(world, j, true) : true;
                }
            case CaptiveJobKind.Eat:
                {
                    if (cc.Race is null || cc.Race.IsRobot) return End(world, j, CaptiveEventKind.GaveUp);
                    if (j.Time >= j.NextBark)
                    {
                        j.NextBark = j.Time + Settings.BarkSeconds;
                        world.Defer(new Dialogue.DialogueEvent(j.Worker, j.Captive, EatingSounds) { Tick = world.Tick + 1 });
                    }

                    return Eat(world, j, c, cc, dt) ? Over(world, j, true) : true;
                }
            case CaptiveJobKind.Liberate:
                {
                    // At once: Task_ReleasePrisoner frees the prisoner in its start and its update ends it (FUN_1403570a0 / FUN_140337c90, Verified).
                    if (world.Fixtures.Release(world, j.Captive)) world.Fixtures.NoteHeld(world, j.Captive, Locks.HeldCause.Released, j.Worker);
                    Note(world, CaptiveEventKind.Liberated, j);
                    return End(world, j, null);
                }
            case CaptiveJobKind.Process:
                {
                    if (j.Time < Settings.ProcessSeconds) return true;
                    Process(world, w, wc, c, cc);
                    Note(world, CaptiveEventKind.Enslaved, j);
                    return End(world, j, null);
                }
        }

        return true;
    }

    /// <summary>
    /// A watcher's job on a slave out of a cage (<see cref="FreeSlaveToProcess"/>): walks to it, kneels <see cref="CaptiveSettings.ProcessSeconds"/>
    /// and processes it (<see cref="Process"/>). The job ends when the slave is carried off, caged, dead or no longer a slave; one that walks off
    /// during the kneel is walked after (engine choice).
    /// </summary>
    bool StepProcessLoose(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(j.Captive, out int c) || table.Cold(c) is not { Medical: { Dead: false }, SlaveState: not 0 } cc
                || !cc.CarriedBy.IsNone || cc.InSomething != HeldState.None || !CanRestrainForProcessing(cc))
            return End(world, j, CaptiveEventKind.GaveUp);

        ref var n = ref table.Next[w];
        var to = new Vector2(table.Next[c].Position.X, table.Next[c].Position.Z);
        float d = Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), to);
        if (j.Phase == CaptivePhase.Work && d > Settings.Reach * 2)
            (j.Phase, wc.ActionClip) = (CaptivePhase.Walk, null);

        if (j.Phase == CaptivePhase.Walk)
        {
            if (Approach(world, j, w, c, wc) is { } step) return step;

            j.Phase = CaptivePhase.Work;
            j.Time = 0;
            wc.ActionClip = ProcessClip;
        }

        var face = table.Next[c].Position - n.Position;
        if (face.X * face.X + face.Z * face.Z > 1e-4f) n.Yaw = StrictMathF.Atan2(face.X, face.Z);
        if (j.Time < Settings.ProcessSeconds) return true;
        Process(world, w, wc, c, cc);
        Note(world, CaptiveEventKind.Enslaved, j);
        return End(world, j, null);
    }

    /// <summary>
    /// The walk to the cage, onto its floor (<see cref="MovementSystem.GoToFloor"/>): within its <c>use range</c> + the job's reach
    /// (<see cref="ReachOf"/>) it has arrived, or when a walk ended within <see cref="CaptiveSettings.Slack"/>; a walk that ended farther counts
    /// against <see cref="CaptiveSettings.Walks"/>. Either way only on the cage's level: the rows these jobs plan reach a cage through
    /// <c>isAtLocation</c>, which for a building is <c>AI::isWithinChoppingRange</c> (<c>FUN_14059c6d0</c>, <b>Verified</b>: the flat distance
    /// and the same floor, <see cref="FixtureRegistry.OnCageFloor"/> here), so one standing under a cage on an upper storey is not at it, and 107
    /// <c>Task_UseCage</c>'s start (<c>FUN_140358040</c>) puts it into the cage wherever it stands. Its own faction's shut doors on the way are
    /// unlocked first (the lock rounds' "keys", engine choice). False: give up.
    /// </summary>
    bool Walk(World world, CaptiveJob j, int w, Fixture cage, out bool arrived)
    {
        var table = world.Characters;
        ref var n = ref table.Next[w];
        float d = Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), new Vector2(cage.Position.X, cage.Position.Z));
        bool level = world.Fixtures.OnCageFloor(cage, n.Position, world.Walkability);
        bool walking = WalksOwn(table, w, j);
        arrived = level && (d <= cage.UseRange + ReachOf(j) || !walking && j.Walks > 0 && d <= Settings.Slack);
        if (arrived || walking) return true;
        if (Lost(j, new IgnoreKey(cage.Id, default))) return false;
        if (++j.Walks > Settings.Walks)
        {
            world.Fixtures.MarkUnreachable(world, cage, j.Faction);
            return false;
        }

        if (world.Fixtures.IsShut(cage.Building) && world.Fixtures.DoorOwner(cage.Building) == j.Faction)
            world.Fixtures.SetDoorsLocked(cage.Building, false);

        var at = FixtureRegistry.CageApproach(world, w, cage);
        TaskStart.Walk(world, w, at, MoveStart.OwnOr(table.Cold(w)!, SpeedMode.Walk), RowOf(j.Kind), j.Source);
        return true;
    }

    /// <summary>
    /// Whether a job holds <paramref name="id"/> as its captive. A plain loop: a lambda capturing the id made a closure per character the
    /// scan looked at.
    /// </summary>
    bool IsJobCaptive(CharacterId id)
    {
        foreach (var j in _jobs)
            if (j.Captive == id) return true;
        return false;
    }

    /// <summary>
    /// The captive died or is gone: a death resets the town's kill timer (<c>FUN_140353990</c>, the end of both the kill and the meal).
    /// </summary>
    bool Over(World world, CaptiveJob j, bool died)
    {
        if (died && !j.Town.IsNone) ResetKill(world, j.Town);
        return End(world, j, died ? j.Kind == CaptiveJobKind.Eat ? CaptiveEventKind.Eaten : CaptiveEventKind.Killed : CaptiveEventKind.GaveUp);
    }

    /// <summary>
    /// Ends a job: its clip goes (its goal's act-out is stopped by <see cref="DutyGoals.Done"/>).
    /// </summary>
    bool End(World world, CaptiveJob j, CaptiveEventKind? kind)
    {
        var table = world.Characters;
        if (table.TryResolveNext(j.Worker, out int w) && table.Cold(w) is { } wc) wc.ActionClip = null;

        if (kind is { } k) Note(world, k, j);
        return false;
    }

    /// <summary>
    /// Logs an event of the job (while <see cref="CaptiveSettings.RecordLog"/> is on).
    /// </summary>
    void Note(World world, CaptiveEventKind kind, CaptiveJob j)
    {
        if (Settings.RecordLog) _log.Add(new CaptiveEvent(world.Tick, kind, j.Kind, j.Worker, j.Captive));
    }

    #endregion

    #region Eating

    /// <summary>
    /// The amount of the toughness XP a meal still awake gains per update (<b>Observed</b>: 10, <c>FUN_1404356f0</c>).
    /// </summary>
    const float EatToughnessXp = 10;

    /// <summary>
    /// The salt of the crop eater's farm roll.
    /// </summary>
    const ulong CropSalt = 0x4372_6F70_4561_7421;

    /// <summary>
    /// How near the farm's origin an eater stops (engine choice: the original walks to the farm's work point, getPositionMarker).
    /// </summary>
    internal const float CropReach = 30;

    /// <summary>
    /// The eaters whose meal got up this tick, with it (<see cref="StepEatBody"/>), given order 35 after the job loop.
    /// </summary>
    readonly List<(CharacterId Eater, CharacterId Meal)> _risers = [];

    /// <summary>
    /// The meals of 230 and 233 (<c>AI::findCorpse_onGround</c> <c>FUN_1408cfde0</c> / <c>AI::findDeadOrKOBody_onGround</c> <c>FUN_1408ce680</c>,
    /// docs/game/ai-tasks.md), the nearest within the eater's sight (engine reading of its sensed list): 230 a dead body of a <c>carriable</c> race
    /// lying down, for an animal eater not a robot and not of its own race; 233 a dead or downed one not of an allied faction, not a robot and not of
    /// the eater's race. Not carried, not caged, and no other job's. -1: none. <see cref="CaptiveGoals.Bodies"/> supplies the slots to test in
    /// ascending order during a look. The nearer wins, and the higher slot of two as near.
    /// </summary>
    internal int BodyToEat(World world, int slot, CharacterCold cold, bool dead)
    {
        var table = world.Characters;
        var at = table.Next[slot].Position;
        float range = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight), best = range * range;
        bool animal = cold.Fighter is { IsAnimal: true } || cold.Appearance?.Animal is not null;
        var bodies = Goals.Bodies(world, at, range);
        int found = -1;
        int count = bodies?.Count ?? table.HighWater;
        for (int k = 0; k < count; k++)
        {
            int s = bodies?[k] ?? k;
            if (s == slot || bodies is null && !LooseBody(table, s)) continue;
            if (IsMeal(world, s, at, cold, dead, animal, ref best)) found = s;
        }

        return found;
    }

    /// <summary>
    /// Whether the body at <paramref name="s"/> could be anyone's meal: alive in the table with a medical state and a race, dead or down, not
    /// carried and held in nothing (the tests of <see cref="BodyToEat"/> that do not depend on the eater).
    /// </summary>
    internal static bool LooseBody(CharacterTable table, int s) =>
        table.Next[s].Alive
        && table.Cold(s) is { Medical.Incapacitated: true, Race: not null, CarriedBy.IsNone: true, InSomething: HeldState.None };

    /// <summary>
    /// Whether the body at <paramref name="s"/> is the eater's meal within <paramref name="best"/> (a squared distance from
    /// <paramref name="at"/>), which then becomes its distance (<see cref="BodyToEat"/>).
    /// </summary>
    bool IsMeal(World world, int s, Vector3 at, CharacterCold cold, bool dead, bool animal, ref float best)
    {
        var table = world.Characters;
        float d2 = Vector3.DistanceSquared(at, table.Next[s].Position);
        if (d2 > best) return false;

        var body = table.Cold(s)!;
        var (m, race) = (body.Medical!, body.Race!);
        if (dead)
        {
            if (!m.Dead || !race.Carriable || animal && (race.IsRobot || race.StringId == cold.Race?.StringId)) return false;
        }
        else if (race.IsRobot || race.StringId == cold.Race?.StringId || Allied(cold.Faction, body.Faction))
            return false;

        if (IsJobCaptive(table.IdOf(s))) return false;

        best = d2;
        return true;
    }

    /// <summary>
    /// A meal on the ground (220 on a 230 / 233 target): the eater walks to the body, then eats it with the <c>eat</c> clip as a caged one is eaten
    /// (<see cref="Eat"/>), barking event 52. The action has no dead test (<c>FUN_140353c50</c>, <b>Verified</b>): a corpse is bitten like a living
    /// body until its parts are gone and the passes run out, when it is removed; a living body until it dies. Carried away, caged or gone: over. A
    /// meal getting up (not a robot) is bitten once more, then the eater is ordered 35 Running away on it (<see cref="RunFrom"/>).
    /// </summary>
    bool StepEatBody(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(j.Captive, out int c) || table.Cold(c) is not { Medical: { } m, Race: { } race } cc || !cc.CarriedBy.IsNone
                || cc.InSomething != HeldState.None)
            return End(world, j, CaptiveEventKind.GaveUp);

        bool rising = !m.Dead && j.Phase == CaptivePhase.Work && !race.IsRobot && CharacterFacts.GettingUp(cc, world.Tick);
        if (!m.Dead && !m.Incapacitated && !rising) return End(world, j, CaptiveEventKind.GaveUp);

        ref var n = ref table.Next[w];
        var body = table.Next[c].Position;
        if (j.Phase == CaptivePhase.Walk)
        {
            bool walking = WalksOwn(table, w, j);
            if (!AtBody(world, j, w, c, walking))
            {
                if (walking) return true;
                if (Lost(j, IgnoreKey.Of(j.Captive)) || ++j.Walks > Settings.Walks)
                    return End(world, j, CaptiveEventKind.GaveUp);
                WalkToBody(world, j, w, c, SpeedMode.Run);
                return true;
            }

            TaskStart.Stand(table, w);
            j.Phase = CaptivePhase.Work;
            j.Time = 0;
            wc.DrawnWeapon = WeaponKinds.None;   // 220's B list: !hasWeaponEquipped
            wc.ActionClip = EatClip;
        }

        var to = body - n.Position;
        if (to.X * to.X + to.Z * to.Z > 1e-4f) n.Yaw = StrictMathF.Atan2(to.X, to.Z);
        if (j.Time >= j.NextBark)
        {
            j.NextBark = j.Time + Settings.BarkSeconds;
            world.Defer(new Dialogue.DialogueEvent(j.Worker, j.Captive, EatingSounds) { Tick = world.Tick + 1 });
        }

        bool corpse = m.Dead;
        bool eaten = Eat(world, j, c, cc, world.TickSeconds);
        if (rising && !m.Dead) return RunFrom(world, j);
        if (!eaten) return true;
        bool over = End(world, j, CaptiveEventKind.Eaten);

        // The meal over, the original destroys the character with the reason "eaten" (FUN_140799af0): the corpse goes at once, as the body system
        // removes a decayed one.
        if (corpse)
        {
            var id = table.IdOf(c);
            world.Uniques.Left(id);
            Trading.ItemsGone.Note(world, id);
            table.Remove(id);
        }

        return over;
    }

    /// <summary>
    /// <c>Task_EatPrisoner</c>'s update (<c>FUN_140353c50</c>, <b>Verified</b>) on a meal that is not a robot, not in a cage and getting up: after
    /// the bite the eater is given 35 on it, its queue cleared. The job ends here; the order is given after the job loop, as its clear lets every
    /// duty go.
    /// </summary>
    bool RunFrom(World world, CaptiveJob j)
    {
        _risers.Add((j.Worker, j.Captive));
        return End(world, j, CaptiveEventKind.GaveUp);
    }

    /// <summary>
    /// Gives each eater of <see cref="_risers"/> still in the world order 35 on its meal (serial, after the job loop), refreshing the eater's sense
    /// of the rising meal first so <see cref="FleeSystem"/> does not see a stale KO count and drop the run on the same tick.
    /// </summary>
    void OrderRunsFromRisers(World world)
    {
        if (_risers.Count == 0) return;

        var flee = world.SystemOf<FleeSystem>();
        var aggro = world.SystemOf<AggroSystem>();
        foreach (var (eater, meal) in _risers)
        {
            if (flee is null || !world.Characters.TryResolveNext(eater, out int s)) continue;
            if (aggro is not null && world.Characters.TryResolveNext(meal, out int m)) aggro.SenseStanding(world, s, m);
            flee.GiveRun(world, s, meal);
        }

        _risers.Clear();
    }

    /// <summary>
    /// The finder of 232 (<c>FUN_1408cb810</c>, docs/game/ai-tasks.md "Eating crops"): in the blackboard's target town
    /// (<see cref="SquadTown.Target"/>), else the eater's status town, whose faction its own does not coexist with (<see cref="EatsCropsOf"/>), a farm
    /// with food (<see cref="Production.ProductionSystem.HasFood"/>) drawn uniformly at random.
    /// Only a player town's are looked at: the towns' farms are machines too (<c>ProductionSystem.TownMachines</c>), but their eaters are <b>not
    /// modelled</b>. Null: none.
    /// </summary>
    internal string? CropsToEat(World world, int slot, CharacterCold cold, Blackboard board)
    {
        var town = SquadTown.Target(world, board) is { IsNone: false } target ? target : AiSystem.HeldStatusTown(data, world, slot);
        if (town.PlayerTown <= 0) return null;

        int owner = world.Players.OfOrFirst(world.Buildings.FindTown(town.PlayerTown)?.Owner ?? -1).Index;
        if (!EatsCropsOf(data.Relations, cold.Faction, owner)) return null;

        if (Goals.Farms(world, town.PlayerTown) is not { Count: > 0 } farms) return null;

        ulong key = (ulong)Rng.Key(world.Characters.IdOf(slot)) ^ (ulong)world.Tick;
        return farms[Rng.Int(Rng.Hash(world.Seed, key, RngPurpose.Slow, CropSalt), farms.Count)];
    }

    /// <summary>
    /// Whether an eater of faction <paramref name="eater"/> raids the farms of faction <paramref name="owner"/>: its own faction does not coexist
    /// with it (<c>FUN_1408cb810</c> over <c>FUN_1406b23c0</c>, <b>Verified</b>: no relation is read, so neutral raptors eat too). Engine choice for
    /// two human factions, which the original lacks: a player's animal eats only the crops of a hostile one.
    /// </summary>
    internal static bool EatsCropsOf(FactionRelations relations, int eater, int owner)
    {
        if (!relations.Knows(eater) || !relations.Knows(owner)) return false;
        if (relations.IsHuman(eater) && relations.IsHuman(owner)) return AggroSystem.IsEnemy(relations, eater, owner);

        return !relations.Coexists(eater, owner);
    }

    /// <summary>
    /// Whether <paramref name="worker"/> is currently carrying out a crop-eating job (<see cref="CaptiveJobKind.EatCrops"/>, <c>Task_EatingCrops</c>
    /// 231), checked by the Crop Theft witness branch.
    /// </summary>
    internal bool IsEatingCrops(CharacterId worker) => JobOf(worker, TaskType.FindCropsToEat) is { Kind: CaptiveJobKind.EatCrops };

    /// <summary>
    /// <c>Task_EatingCrops</c> (231): the eater walks to the farm, then each tick plays <c>eat</c>, is reported for crop theft (crime 14) against the
    /// farm's faction and eats (<see cref="Production.ProductionSystem.EatCrop"/>, one plant per game second). It stops when the farm has no food
    /// left (the original's B list, 143) or the job grows old.
    /// </summary>
    bool StepEatCrops(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        var table = world.Characters;
        if (world.Machines.Find(j.Cage) is not { Farm: { } farm } || !Production.ProductionSystem.HasFood(farm)
                || world.Buildings.Find(j.Cage) is not { } site)
            return End(world, j, null);

        ref var n = ref table.Next[w];
        float d = Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), new Vector2(site.Position.X, site.Position.Z));
        if (j.Phase == CaptivePhase.Walk)
        {
            bool walking = WalksOwn(table, w, j);
            if (d > Settings.Reach + CropReach && !(!walking && j.Walks > 0 && d <= Settings.Slack + CropReach))
            {
                if (walking) return true;
                if (Lost(j, new IgnoreKey(j.Cage, default)) || ++j.Walks > Settings.Walks)
                    return End(world, j, CaptiveEventKind.GaveUp);
                TaskStart.Walk(world, w, new Vector2(site.Position.X, site.Position.Z), SpeedMode.Run, RowOf(j.Kind), TaskSource.Goal);
                return true;
            }

            TaskStart.Stand(table, w);
            j.Phase = CaptivePhase.Work;
            j.Time = 0;
            wc.ActionClip = EatClip;
        }

        world.SystemOf<Crime.CrimeSystem>()?.SetPending(world, w, Crime.CrimeCode.CropTheft, world.Players.OfOrFirst(site.Owner).Index,
                CharacterId.None, Crime.CrimeSystem.MinTimer);
        if (!Production.ProductionSystem.EatCrop(farm, world.TickSeconds)) return End(world, j, null);
        world.Machines.Touch();
        return true;
    }

    /// <summary>
    /// The medical context of a captive the rack or a meal damages (toughness, strength, the seed and a per-character roll key).
    /// </summary>
    MedicalContext ContextOf(World world, int c, CharacterCold cc) => new(data.Bodies.Constants, data.BodyOptions, cc.Race!)
    {
        Toughness = cc.Stats?.ScaledToughness ?? 0,
        Strength = cc.Stats?.Strength ?? 50,
        HasStats = cc.Stats is not null,
        Seed = world.Seed,
        CharacterKey = Rng.Key(world.Characters.IdOf(c)),
    };

    /// <summary>
    /// What a medical update of a captive does outside the medical state: a death or knock-out stands it up, a lost limb does what every cut does
    /// (<see cref="LimbCut"/>). The limb's item drops when <paramref name="limbDrops"/>: the rack's does (<c>FUN_14029af90</c> severs with the item
    /// flag 1), an eaten one's does not (<c>FUN_140650370</c>: 0), <b>Verified</b> by decompile.
    /// </summary>
    void ApplyBodyEvents(World world, int c, MedicalState medical, List<MedicalEvent> events, bool limbDrops)
    {
        foreach (var e in events)
        {
            if (e.Kind is MedicalEventKind.Died or MedicalEventKind.KnockedOut) TaskStart.Stand(world.Characters, c);
            else if (e.Kind == MedicalEventKind.PartSevered) LimbCut.Apply(world, c, world.Characters.Cold(c)!, medical, e, _xp, limbDrops);
        }
    }

    /// <summary>
    /// One update of a meal (<see cref="MedicalState.BeingEaten"/>, at the captive's own rate); true when the captive died of it or otherwise.
    /// </summary>
    bool Eat(World world, CaptiveJob j, int c, CharacterCold cc, float dt)
    {
        var table = world.Characters;
        var medical = cc.Medical!;
        var ctx = ContextOf(world, c, cc);
        bool wasDead = medical.Dead;
        var events = new List<MedicalEvent>();

        // A living meal that is conscious or getting up cries event 11 at its eater and gains toughness XP, the generic continuous entry with amount
        // 10 (FUN_1404356f0: vfunc 0x358 isLiterallyUnconciousNotPretending false, or +0x278; Verified). So one knocked out screams at the bite that
        // finds it getting up, and one playing dead at the first. The original fires it at every bite and its dialogue refuses it while a line shows; the wait stands for that (engine
        // choice).
        if (!medical.Dead && !medical.OutCold)
        {
            if (j.Time >= j.NextCry)
            {
                j.NextCry = j.Time + Settings.BarkSeconds;
                world.Defer(new Dialogue.DialogueEvent(j.Captive, j.Worker, ScreamingTorture) { Tick = world.Tick + 1 });
            }

            if (cc.Stats is { } stats)
                _xp.Continuous(stats, cc.Race!, StatsEnumerated.Toughness, world.FrameSeconds(dt), EatToughnessXp, ExperienceSource.Injury);
        }

        float rate = MedicalState.EatRate(cc.Stats?.Toughness ?? 0, cc.Stats?.Scale ?? 1);
        bool vampiric = table.TryResolveNext(j.Worker, out int w) && table.Cold(w)?.Race is { Vampiric: true };

        // Each bite also sets playerWantsMeToGetUp (Character +0xec, FUN_140650370, Verified): queued for BodySystem's next tick so waking runs
        // before CombatSystem.BeforeAct, AnimationSystem.Act, CaptiveSystem.SlowWorld and RagdollSystem.SlowWorld instead of mid-SlowWorld.
        if (medical.Unconscious && !medical.Dead)
        {
            bool stayLow = Orders.Has(cc, CharacterOrders.Sneak);
            if (world.SystemOf<BodySystem>() is not null) medical.RequestStandUp(stayLow);
            else if (medical.PlayingDead) medical.StandUp(stayLow);
        }
        HealthObservers.Before(world, c);
        bool eaten = medical.BeingEaten(rate, dt, ctx, data.BodyOptions.Dismemberment != Dismemberment.Never, events, vampiric);
        HealthObservers.After(world, c, HealthChangeKind.Eaten);
        ApplyBodyEvents(world, c, medical, events, limbDrops: false);
        if (!wasDead) DeathObservers.Report(world, c, j.Worker, DeathSite.Eaten);   // the eater's bite killed it

        // "{1} has been eaten alive." to the human faction it is with (FUN_140856bc0: of it, or on an AI contract it employs).
        if (eaten && world.Players.WithWhom(world, cc) is { } side)
            side.Messages.Post(Loc.Tr("{1} has been eaten alive.", world.ShownName(cc, ShownPlace.Notice)));

        return wasDead ? eaten : medical.Dead;
    }

    #endregion

    #region Processing

    /// <summary>
    /// The record types a new slave is stripped of, in the original's order.
    /// </summary>
    static readonly FcsRecordType[] Stripped = [FcsRecordType.Weapon, FcsRecordType.Armour, FcsRecordType.Item, FcsRecordType.Container];

    /// <summary>
    /// The ARMOUR <c>stigma</c> of slave garments, which processing leaves on.
    /// </summary>
    const int SlaveStigma = 6;

    /// <summary>
    /// The processing of a new slave once the kneel is over (<c>Task_ProcessNewSlave</c>, <b>Verified</b>): it is stripped (<see cref="Strip"/>) and,
    /// only when its legs slot is empty then, dressed in each of the worker's faction's <c>slave clothing</c> it does not wear already. Event 35, or
    /// 37 for one whose head is shaven already, from the worker to it, and its head is shaven; it becomes the worker's faction's slave unless it has
    /// an owner already (it keeps that one), and its one-shot orders and perma-jobs are cleared. A captive without worn shackles is cuffed first
    /// (<see cref="Restrain"/>).
    /// </summary>
    void Process(World world, int w, CharacterCold wc, int c, CharacterCold cc)
    {
        var table = world.Characters;
        Restrain(world, wc, cc);
        if (cc.Inventory is { } inv)
        {
            string[] clothing = SlaveClothing(wc.Faction);
            Strip(world, table.Next[w].Position, inv, wc, StolenMark.Of(cc, table.IdOf(c)), clothing);
            if (!inv.Items.Any(i => i.Section == "legs")) Dress(inv, cc, clothing);
            _assembly.RefreshEquipment(cc);
        }

        _assembly.RefreshEquipment(wc);

        // Event 37 for a captive whose head is shaven already, a slave processed before, else 35 (FUN_14035aa20, Verified: Character vslot 124
        // isHeadShaven).
        world.Defer(new Dialogue.DialogueEvent(table.IdOf(w), table.IdOf(c), cc.Shaved ? RecapturedSlave : IntroducingNewSlave) { Tick = world.Tick
                + 1 });

        // The owner is set only when it had none that resolves (FUN_14032e430 behind FUN_14035aa20): a recaptured slave keeps its owner and its
        // master squad. Meitou's owner is a faction, and the master squad stands for the handle when it is known.
        bool owned = cc.SlaveOwner >= 0 && (cc.SlaveMaster < 0 || world.Squads.Find(cc.SlaveMaster) is not null);
        if (owned) FixtureRegistry.Enslave(world, cc, cc.SlaveOwner);
        else FixtureRegistry.Enslave(world, cc, wc.Faction, wc.SquadId);

        // Then its orders object is reset: the one-shot orders and the perma-jobs are destroyed (FUN_140507530, FUN_140507280) and job 187 is added
        // toward the owner (a player character's list; an NPC holds it in effect; both obey through AiSystem.ObeyedRoles).
        ObedientSlave.Reset(world, cc);

        // Then its head is shaven (CharacterHuman::shaveHead(true) in FUN_14035aa20, Verified); an animal has no head to shave.
        if (cc.Fighter is not { IsAnimal: true }) cc.Shaved = true;
        _assembly.MatchShave(cc);
        world.SystemOf<Dialogue.DialogueSystem>()?.Forgive(world, w, table.IdOf(c));
    }

    /// <summary>
    /// The plan's cuff before <see cref="Process"/>: 182 needs 134 <c>isChained</c>, which only 166 Restraining (<c>Task_CuffTarget</c>) gives, and
    /// its <c>setChainedMode</c> makes the cuffer the owner. So a human captive without worn shackles is chained
    /// (<see cref="CharacterAssembly.Chain"/>) and becomes a slave of the worker's faction and squad, whose medics then treat it in its cage
    /// (<c>FirstAidSystem.ChainedTo</c>). 166 also needs 7 <c>isTargetDown</c> (see <see cref="CanRestrainForProcessing"/>).
    /// </summary>
    void Restrain(World world, CharacterCold wc, CharacterCold cc)
    {
        if (cc.Fighter is { IsAnimal: true } || LockSystem.Chained(cc)) return;

        _assembly.Chain(cc);
        FixtureRegistry.Enslave(world, cc, wc.Faction, wc.SquadId);
    }

    /// <summary>
    /// The records of a faction's <c>slave clothing</c> (none for no faction).
    /// </summary>
    string[] SlaveClothing(int faction) =>
        (uint)faction < (uint)data.Factions.Count && data.Db.Find(data.FactionRecord(faction).Id) is { } record
            ? [.. record.GetReferences("slave clothing").Select(l => l.TargetStringId)]
            : [];

    /// <summary>
    /// The strip of <see cref="Process"/> (<c>FUN_14035aa20</c>, <b>Verified</b>): every item of the whole inventory of record type WEAPON, then
    /// ARMOUR, ITEM and CONTAINER goes to the worker (<see cref="HandOver"/>), except locked ones and ARMOUR whose <c>stigma</c> is 6 (slave
    /// garments); a backpack goes with its content. The ARMOUR pass also leaves on the worker's faction's <c>slave clothing</c>
    /// (<c>FUN_140343480</c>'s list argument), so a slave processed again keeps its kit and is not dressed anew (#356). Each item taken that has no
    /// owner yet becomes stolen from the captive, <paramref name="from"/> (<c>Item::notifyTheftFrom</c>, slot 106, <b>Verified</b>), so a worker
    /// whose package lists 184 Ditching loot takes the kit to a storage (#977). A worker whose faction has <c>allow slaves weapons</c> (faction
    /// byte <c>+0x30</c>, <b>Verified</b>) skips the WEAPON and ITEM passes: the slave keeps its weapons and goods.
    /// </summary>
    void Strip(World world, Vector3 at, Inventory inv, CharacterCold wc, StolenMark from, string[] clothing)
    {
        bool armed = AllowsSlavesWeapons(wc.Faction);
        foreach (var type in Stripped)
        {
            if (armed && type is FcsRecordType.Weapon or FcsRecordType.Item) continue;

            foreach (var item in inv.Items.ToList())
            {
                if (item.Type != type || item.LockedOn || type == FcsRecordType.Armour && Kept(item, clothing)) continue;

                inv.Items.Remove(item);
                item.Section = "main";
                if (item.Mark == StolenMark.None) item.Mark = from;
                HandOver(world, at, item, wc);
            }
        }
    }

    /// <summary>
    /// Whether a faction has <c>allow slaves weapons</c> (false for no faction).
    /// </summary>
    bool AllowsSlavesWeapons(int faction) => (uint)faction < (uint)data.Factions.Count && data.FactionRecord(faction).AllowSlavesWeapons;

    /// <summary>
    /// Where one stripped item goes (<c>FUN_14035aa20</c>, <c>FUN_140343480</c>): the worker's worn backpack first (<b>Verified</b>), else its
    /// inventory (<see cref="AddToInventory"/>); what neither takes is dropped on the ground at the worker, <paramref name="at"/> (the add's drop
    /// flag, the drop made by the inventory's owner: <c>FUN_140745c80</c>, <b>Verified</b>).
    /// </summary>
    static void HandOver(World world, Vector3 at, ItemInstance item, CharacterCold wc)
    {
        var into = wc.Inventory;
        if (InventoryCommands.FitsInBag(item, into?.Backpack) && into?.Backpack?.Contents is { } bag && bag.AddTo("backpack_content", item))
            return;
        if (into is not null && AddToInventory(into, item, wc)) return;

        world.GroundItems.Drop(item, at, 0);
    }

    /// <summary>
    /// The original's <c>Inventory::addItem</c> into the worker's inventory (<c>FUN_14074bd20</c>, <b>Verified</b>): the sections that are not the
    /// main grid and accept the item come first, so a free equipment slot of its type is filled (<see cref="InventoryCommands.TryEquip"/>; a bag
    /// the free bag slot, <see cref="InventoryCommands.TryWearBag"/>), then the main grid and bag (<see cref="Inventory.Add"/>). A worker with a
    /// full grid so wears the captive's backpack instead of dropping it (#1791).
    /// </summary>
    static bool AddToInventory(Inventory into, ItemInstance item, CharacterCold wc) =>
        InventoryCommands.TryEquip(into, item, wc)
        || InventoryCommands.TryWearBag(into, item, wc)
        || into.Add(item);

    /// <summary>
    /// An ARMOUR piece the strip leaves on: a slave garment (<c>stigma</c> 6) or one of the worker's faction's <c>slave clothing</c>.
    /// </summary>
    bool Kept(ItemInstance item, string[] clothing) =>
        data.Db.Find(item.Record)?.GetInt("stigma", 0) == SlaveStigma || clothing.Contains(item.Record);

    /// <summary>
    /// The dressing of <see cref="Process"/> (<c>FUN_1403560e0</c>): each piece of <paramref name="clothing"/> the captive does not wear already is
    /// made and put on.
    /// </summary>
    void Dress(Inventory inv, CharacterCold cc, string[] clothing)
    {
        foreach (string record in clothing)
        {
            if (inv.Items.Any(i => i.Record == record && InventoryCommands.IsEquipmentSection(i.Section))) continue;
            if (data.Items.Create(record, 1) is { } piece) InventoryCommands.TryEquip(inv, piece, cc);
        }
    }

    #endregion
}
