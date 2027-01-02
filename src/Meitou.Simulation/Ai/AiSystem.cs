using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// Settings of the <see cref="AiSystem"/>; the defaults are the game's (engine choices unless a doc label says otherwise).
/// </summary>
public sealed class AiSettings
{
    /// <summary>
    /// A character thinks every this many ticks (staggered by slot), and at once when its squad starts another package.
    /// </summary>
    public int ThinkEveryTicks { get; init; } = 15;

    /// <summary>
    /// Ticks between two package choices of a squad.
    /// </summary>
    public int PackageEveryTicks { get; init; } = 30;

    /// <summary>
    /// A character farther than this from its spot (node, bed, post) walks back to it.
    /// </summary>
    public float PostSlack { get; init; } = 12;

    /// <summary>
    /// The score of the goal being acted out is multiplied by this (<b>Observed</b>, docs/game/ai.md "Scoring"), so a near tie does not flip.
    /// </summary>
    public float Continuity { get; init; } = 1.25f;

    /// <summary>
    /// The original's <c>attacks</c> (settings.cfg "Town attacks frequency": 0 Bombardment, 1 High, 2 Normal, 3 Fewer, 4 Rare, 5 Never; default 2): how
    /// long a squad waits after its faction's last passing-by assault on the player's towns (docs/game/ai.md "Package classes"); Never stops them.
    /// </summary>
    public int TownAttacks { get; set; } = 2;
}

/// <summary>
/// Starts a contract package on a squad for some game hours, aimed at <see cref="Target"/> (docs/game/ai.md "Dialogue and AI": dialogue's <c>AI
/// contract</c>, the target the conversation's partner).
/// </summary>
public sealed record StartContract(int SquadId, string PackageId, float Hours, CharacterId? Target = null) : SimCommand
{
    /// <summary>
    /// The contract's assault takes <see cref="Target"/> wherever it is, not only within the manoeuvre mode's reach (engine API for code mods, not
    /// in the original; <see cref="Blackboard.MissionAnyRange"/>).
    /// </summary>
    public bool AnyRange { get; init; }
}

/// <summary>
/// Ends a squad's running contract now, as its hours running out would (engine API for code mods, not in the original;
/// <see cref="Blackboard.EndContract"/>): the slots choose again, and a <see cref="StartContract"/> after it in the same tick starts the same
/// contract afresh. Ignored for a squad without one.
/// </summary>
public sealed record EndContract(int SquadId) : SimCommand;

/// <summary>
/// Replaces a squad's packages with one (dialogue's <c>change AI</c>).
/// </summary>
public sealed record ChangeAi(int SquadId, string PackageId) : SimCommand;

/// <summary>
/// Replaces a squad's packages with <paramref name="Packages"/>, each in its slot (engine API for code mods, not in the original; the original
/// adds packages by priority with <c>Blackboard::_addPackage</c>): the board tries the highest slot first, a slot's packages in the order given
/// (docs/game/ai.md "Blackboard update"), and chooses at once. <see cref="ChangeAi"/> is the one-package case (slot 0). Taken by an NPC squad and
/// by a player's squad while it is autonomous, as <see cref="ChangeAi"/>; an empty list or a package id the data lacks refuses the whole command
/// (a log line). Saved with the squad (docs/formats/save.md "NPC platoons", <c>meitou packages</c>). A running contract keeps running.
/// </summary>
public sealed record SetSquadPackages(int SquadId, IReadOnlyList<SquadPackage> Packages) : SimCommand;

/// <summary>
/// One package of <see cref="SetSquadPackages"/>: its AI_PACKAGE string id and the board slot it goes in (higher is tried first; 0 to 1000).
/// </summary>
public readonly record struct SquadPackage(int Slot, string PackageId)
{
    /// <summary>
    /// The highest slot a package may take.
    /// </summary>
    public const int MaxSlot = 1000;
}

/// <summary>
/// A workplace's operator slots (<see cref="AiSystem.WorkSlots"/>): how many hold one and how many its functionality's <c>max operators</c> allows
/// (<see cref="int.MaxValue"/> for a building without a functionality).
/// </summary>
public readonly record struct WorkplaceSlots(int Held, int Max)
{
    /// <summary>
    /// Whether one more operator fits.
    /// </summary>
    public bool Free => Held < Max;
}

/// <summary>
/// Sends a wandering trader squad to the player town <see cref="PlayerTown"/> for a stay of <see cref="Hours"/> game hours (engine API for code
/// mods, not in the original): its next town and stay as the trader's start would pick them; the stay counts from its first step in that town
/// after the command, also when it is there already. Ignored unless the squad runs a wandering trader package, or for hours that are not finite;
/// it leaves a town that is not public at once, as any trader does.
/// </summary>
public sealed record VisitTown(int SquadId, int PlayerTown, float Hours) : SimCommand;

/// <summary>
/// The AI (docs/simulation.md "AI"; the original's in docs/game/ai.md). Every squad that is not the player's gets a <see cref="Blackboard"/> that
/// picks the package of its template's <c>AI packages</c> by slot and package class (none: empty role lists); each member thinks on its own cadence:
/// it scores the goals of its role list, its own <c>AI Goals</c> (race and faction) and the default idle goal by tier (urgent, then non-urgent, then fluff; the first tier with a positive score wins), weight, hour window,
/// crowding and continuity, acts out the winner through <see cref="TaskBehaviours"/> (in its home building's nodes and beds where it has one); its
/// combat goals are goals of the same choice (AiSystem.Fights.cs), which <see cref="AggroSystem"/>'s look asks it to weigh again when it senses a new
/// enemy. Every NPC with a mind runs the whole chooser on its turn, whatever it is doing, but fleeing, carried, down or held by its order
/// (<see cref="ThinkNpc"/>); in its own fight it chooses but acts out nothing (<see cref="InFight"/>), and over a task an engine system runs the
/// winner takes it over by that task's rules (<see cref="ActOverEngineTask"/>). Off screen a platoon's stand-in follows its package's job
/// (<see cref="PopulationSystem"/>, <see cref="PlatoonJobs"/>).
/// <list type="bullet">
/// <item><c>Think</c> (parallel): the choice and the act-out write only the character's own state (its task, goal, path flags and
/// <see cref="AiMind"/>); they read the squad's blackboard, which only the serial steps change.</item>
/// <item><c>Inputs</c> (serial): contracts. <c>SlowWorld</c> (serial): blackboards, homes and minds for new squads; on the package cadence the
/// intact test, the package choice, the patrol's progress and the crowding counts.</item>
/// </list>
/// </summary>
public sealed partial class AiSystem(PopulationData data, AiSettings? settings = null) : ITickSystem, IStateHashed, IDutyRelease
{
    #region Settings and wiring

    /// <summary>
    /// Walks to a spot in a row that may end elsewhere before it gives the spot up.
    /// </summary>
    public const int MaxFailedWalks = 3;

    /// <summary>
    /// How near a turret's gunner spot counts as arrived (units): well inside the turret's <c>use range</c>, which is 10 for the base game's turrets.
    /// </summary>
    public const float TurretSlack = 3;

    /// <summary>
    /// How near a ditch target counts as at it for the planner (units; the errand walks the rest, <see cref="Kidnap.TownDutySystem"/>).
    /// </summary>
    const float StoreSlack = 20;

    /// <summary>
    /// The live relation table (the population data's).
    /// </summary>
    FactionRelations Relations => data.Relations;

    /// <summary>
    /// The settings (the defaults when none were given).
    /// </summary>
    public AiSettings Settings { get; } = settings ?? new AiSettings();

    /// <summary>
    /// The population data the squads, towns and packages come from.
    /// </summary>
    internal PopulationData Data => data;

    /// <summary>
    /// <see cref="Rows"/>, made on first use (it holds no state, so two threads making one each is harmless).
    /// </summary>
    RowDesires? _rows;

    /// <summary>
    /// The desires of the rows on the way of a plan (<see cref="RowDesires"/>).
    /// </summary>
    internal RowDesires Rows => _rows ??= new RowDesires(this);

    /// <summary>
    /// The gate codes of the lock system (<see cref="Locks.LockSystem.Regions"/>), for the towns' waypoints; null before the serial step found it.
    /// </summary>
    internal Locks.IGateRegions? GateRegions => _locks?.Regions;

    /// <summary>
    /// The travel rows' act-out (53, 130, <see cref="TownTravel"/>).
    /// </summary>
    readonly TownTravel _travel = new(data);

    /// <summary>
    /// The owner of the NPC orders the dialogue and a building purchase give (19, 22, 67, 101, 248, 280).
    /// </summary>
    EngineOrders? _npcOrders;

    /// <summary>
    /// The owner of the NPC orders the dialogue and a building purchase give (<see cref="EngineOrders"/>).
    /// </summary>
    internal IOrderOwner NpcOrders => _npcOrders ??= new EngineOrders(this, data);

    /// <summary>
    /// The towns' alarms the investigators answer (<see cref="AiBehaviour.Investigate"/>); null: none are raised.
    /// </summary>
    public Crime.CrimeSystem? Crimes { get; set; }

    /// <summary>
    /// The squads' memory (the dialogue system's): the contract packages' update tags their mission target in it (<see cref="TagMissionTarget"/>).
    /// </summary>
    public Dialogue.SquadMemory? Memory { get; set; }

    /// <summary>
    /// The combat system, for the threats Self preservation reads (<see cref="Combat.CombatSystem.ThreatLevel"/>) and its fight's attacker (row 13);
    /// null: the world's, once the serial step has found it (none: nothing threatens anyone).
    /// </summary>
    public Combat.CombatSystem? ThreatSource { get; set; }

    /// <summary>
    /// The package-class rules, bound to the squad being updated (<see cref="Rules"/>).
    /// </summary>
    readonly Rules _rules = new();

    /// <summary>
    /// The lock system, for the gate codes (resolved in the serial step).
    /// </summary>
    Locks.LockSystem? _locks;

    /// <summary>
    /// What the code mods add (their goal and job types, docs/modding.md "Chooser goals and jobs"); null: none. Set before the world is made.
    /// </summary>
    public SimulationExtensions? Extensions { get; set; }

    /// <summary>
    /// Think periods a character weighs an engine or mod goal at 0 after its start was refused (<see cref="AiMind.Backoffs"/>).
    /// </summary>
    const int BackoffThinks = 4;

    /// <summary>
    /// The goals the engine's systems and the code mods act out in this world (<see cref="BindGoals"/>); null without any, and then no engine-goal
    /// path of the think or the serial step runs.
    /// </summary>
    DutyGoals? _duties;

    /// <summary>
    /// The goals the engine's systems and the code mods act out (<see cref="DutyGoals"/>), for those systems' serial steps; null without any.
    /// </summary>
    internal DutyGoals? Duties => _duties;

    /// <summary>
    /// The travel task of rows 53 and 130 (<see cref="TownTravel"/>), for an engine goal's act-out that carries one (192's 53).
    /// </summary>
    internal TownTravel Travel => _travel;

    /// <summary>
    /// Takes up the goals the world's systems act out (<see cref="IDutyGoalOwner"/>) and the code mods' goals their systems registered
    /// (<paramref name="mods"/>, <see cref="IChooserOwner"/>), once when the world is made (<see cref="World"/>'s constructor); nothing is built when
    /// there is none.
    /// </summary>
    internal void BindGoals(IReadOnlyList<ITickSystem> systems, IReadOnlyList<ModGoalClaim> mods)
    {
        _duties = DutyGoals.Build(systems, mods, data);
        _dialogue = systems.OfType<Dialogue.DialogueSystem>().FirstOrDefault();
    }

    /// <summary>
    /// The world's dialogue (<see cref="BindGoals"/>), whose delivered announcements state 76 reads (<see cref="MessageDelivered"/>); null without
    /// one.
    /// </summary>
    Dialogue.DialogueSystem? _dialogue;

    /// <summary>
    /// <c>isMessageDelivered</c> (state 76) of the character at <paramref name="slot"/> (<see cref="Dialogue.DialogueSystem.MessageDelivered"/>):
    /// false without a dialogue. Any phase: the dialogue's serial steps write what it reads.
    /// </summary>
    internal bool MessageDelivered(World world, int slot) => _dialogue?.MessageDelivered(world, world.Characters.IdOf(slot)) == true;

    /// <summary>
    /// An order takes the character (<see cref="IDutyRelease"/>): an engine or mod goal holding it ends (<see cref="DutyEnd.Order"/>).
    /// </summary>
    void IDutyRelease.ReleaseForOrder(World world, int slot) => _duties?.Release(world, slot, DutyEnd.Order);

    /// <summary>
    /// Whether a player-faction mind weighs goal <paramref name="type"/> of its own lists: its type is on the chooser's rungs
    /// (<see cref="Ladder.OnRungs"/>) or a code mod's registered goal type. Any phase: neither changes while the world runs.
    /// </summary>
    internal bool OnRungs(TaskType type) => Ladder.OnRungs.Contains(type) || _duties?.IsMod(type) == true;

    /// <summary>
    /// An order on the character's body (a stumble, a get-up) starts (serial, <see cref="PlayerOrders"/>): the original's AI update after it plans
    /// anew, so an engine goal holding the character ends (<see cref="DutyEnd.Replanned"/>; no duty goal commits, docs/game/ai-tasks.md "Desire and
    /// commitment").
    /// </summary>
    internal void ReplanDuty(World world, int slot) => _duties?.Release(world, slot, DutyEnd.Replanned);

    /// <summary>
    /// An order starts on a character the sources decide (serial, <see cref="OrderStep.TakeOver"/>): the engine goal its chooser picked ends, for the
    /// order (<see cref="DutyEnd.Order"/>) or, for an order on its body (<paramref name="interrupts"/>), for a replan; the order's pick beats every
    /// goal at the order step.
    /// </summary>
    internal void ReleaseChosen(World world, int slot, bool interrupts) =>
        _duties?.Release(world, slot, interrupts ? DutyEnd.Replanned : DutyEnd.Order);

    #endregion

    #region Think

    /// <summary>
    /// The blackboard a player-faction mind of a squad with none of its own chooses under: no package, no town, nothing claimed.
    /// </summary>
    internal static readonly Blackboard EmptyBoard = new([]);

    /// <summary>
    /// Every character's default goal (docs/game/ai.md "Default tasks per character", Observed): IDLE at the fluff tier, weight 0.1.
    /// </summary>
    public static readonly AiGoal Idle =
        new(new AiTask("", "IDLE", TaskType.Idle, TaskPriority.Fluff, TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, 0.1f);

    /// <summary>
    /// Every character's other default goal (<c>Character::setupAI</c>, <b>Verified</b>; docs/game/ai-tasks.md "Self preservation"):
    /// SELF_PRESERVATION, urgent, aimed at itself, weight 1, all hours. The entries of the role and race lists (30 races list it) are the same goal
    /// and are left out of the scoring, so it counts once.
    /// </summary>
    public static readonly AiGoal SelfPreservationGoal =
        new(new AiTask("", "SELF_PRESERVATION", TaskType.SelfPreservation, TaskPriority.Urgent, TaskTargetType.Self, TaskEndEvent.Nothing),
            0, 100, 1f);

    /// <summary>
    /// Set by a fighter's think that chose a goal that is no fight (AiMind.LeaveFight).
    /// </summary>
    int _leaving;

    /// <summary>
    /// Every character's <c>followMe</c>, stamped in the schedule step for the think to read (<see cref="FollowDesire"/>).
    /// </summary>
    readonly FollowMe _followMe = new();

    /// <summary>
    /// Partition index currently running <see cref="Think"/> on this thread (-1 outside parallel think), used by <see cref="SlotMailbox"/> posts.
    /// </summary>
    [ThreadStatic]
    static int s_thinkPartition;

    /// <summary>
    /// Cached reference to <see cref="Aggro.FleeSystem"/> for posting flight requests from parallel think.
    /// </summary>
    Aggro.FleeSystem? _flee;

    /// <summary>
    /// Cached reference to <see cref="Kidnap.CaptiveSystem"/> for posting commitment-end notifications from parallel think.
    /// </summary>
    Kidnap.CaptiveSystem? _captives;

    /// <summary>
    /// Posts <paramref name="slot"/> to <paramref name="mailbox"/> using the active think partition when inside <see cref="Think"/>, else serially.
    /// </summary>
    internal static void PostSlot(SlotMailbox mailbox, int slot)
    {
        int part = s_thinkPartition;
        if (part >= 0) mailbox.Post(part, slot);
        else mailbox.PostSerial(slot);
    }

    /// <summary>
    /// Posts a flight request for <paramref name="slot"/> to <see cref="Aggro.FleeSystem"/>'s mailbox.
    /// </summary>
    void RequestFlight(AiMind mind, int slot, FleeAsk ask)
    {
        mind.FleeRequest = ask;
        if (_flee is { } flee)
        {
            int part = s_thinkPartition;
            if (part >= 0) flee.PostFlightRequest(part, slot);
            else flee.PostFlightRequestSerial(slot);
        }
    }

    /// <summary>
    /// Records that <paramref name="slot"/>'s commitment ended during this tick's think so <see cref="Kidnap.CaptiveGoals"/> re-looks at it.
    /// </summary>
    internal void NoteCommitEnded(int slot)
    {
        if (_captives is { } captives) captives.NoteCommitEnded(s_thinkPartition, slot);
    }

    /// <summary>
    /// The serial schedule step: drops the blackboards' lapsed requests (<see cref="BoardRequests"/>), stamps every character's <c>followMe</c>
    /// and every squad's relaxing leader (<see cref="RelaxWithLeader"/>) before the parallel think, gives every member of a player's squad that lacks one its player-faction mind (<see cref="PlayerSideMinds"/>) and
    /// every new member of a squad with a board its mind (<see cref="NewMinds"/>), and stamps the work towns of the players' squads
    /// (<see cref="StampWorkTowns"/>).
    /// </summary>
    public void Schedule(World world)
    {
        int partitions = world.PartitionCount;
        _shopMailbox.Prepare(partitions);
        _fightMailbox.Prepare(partitions);
        _placeMailbox.Prepare(partitions);
        _bedMailbox.Prepare(partitions);
        _putDownMailbox.Prepare(partitions);
        _assaultMailbox.Prepare(partitions);
        _announceMailbox.Prepare(partitions);
        _leaveMailbox.Prepare(partitions);
        _duties?.PrepareStartMailbox(partitions);
        (_firstAid ??= world.SystemOf<FirstAid.FirstAidSystem>())?.PrepareGoalTreatmentMailbox(partitions);
        (_flee ??= world.SystemOf<Aggro.FleeSystem>())?.PrepareFlightMailbox(partitions);
        (_captives ??= world.SystemOf<Kidnap.CaptiveSystem>())?.PrepareCommitEndedMailbox(partitions);

        int turns = world.Settings.Server is null ? 1 : ServerSquadTurns;
        int turn = (int)(world.Tick % turns);
        world.Squads.OnTurn(turns, turn, _turnSquads);
        foreach (var squad in _turnSquads)
        {
            if (squad.Requests is { Count: > 0 } requests) requests.Lapse(world.Tick);
            RelaxWithLeader.Stamp(world, squad);
        }

        _followMe.Stamp(world);

        long squadVersion = world.Characters.SquadVersion;
        foreach (var squad in _turnSquads)
        {
            bool isPlayers = IsPlayers(world, squad);
            var stamp = (squadVersion, squad.Members.Count, squad.Ai is not null, isPlayers);
            if (squad.MindAttachStamp != stamp)
            {
                if (isPlayers) PlayerSideMinds(world, squad);
                NewMinds(world, squad);
                squad.MindAttachStamp = stamp;
            }

            // Not under the stamp: a member's slave state and the town it stands in change with the squad as it was.
            if (isPlayers) StampWorkTowns(world, squad);
        }
    }

    /// <summary>
    /// The ticks over which a server's schedule looks at every squad once (its board, minds and held seats): each squad on its own tick.
    /// </summary>
    const int ServerSquadTurns = 4;

    /// <summary>
    /// The squads whose turn this tick is (<see cref="SquadRegistry.OnTurn"/>). A scratch list.
    /// </summary>
    readonly List<Squad> _turnSquads = [];

    /// <summary>
    /// After all systems' serial schedules, checks the AI's held seats before the chooser or movement can use them; on a server a squad's on one
    /// tick in <see cref="ServerSquadTurns"/>.
    /// </summary>
    internal void RevalidateSeats(World world)
    {
        if (world.Settings.Server is null) RevalidateSeats(world, 1, 0);
        else RevalidateSeats(world, ServerSquadTurns, (int)(world.Tick % ServerSquadTurns));
    }

    /// <summary>
    /// Checks the held seats of the squads whose turn of <paramref name="turns"/> is <paramref name="turn"/>
    /// (<see cref="TownPlaceClaims.RevalidateSeats"/>).
    /// </summary>
    void RevalidateSeats(World world, int turns, int turn)
    {
        // Shared furniture can call mod policies while reserving nodes. Finish that pass before reading the operators back.
        if (world.Furniture.HasSharedSeats)
        {
            world.IdleSeats.StampOperators(world);
            StampJobWork(world);
        }
        else
        {
            _liveJobWork.Clear();
            world.IdleSeats.StampOperators(world, this);
        }

        _claims.RevalidateSeats(world, turns, turn);
        if (world.Furniture.HasSharedSeats) world.Furniture.RefreshSeatClocks(world);
    }

    /// <summary>
    /// The parallel think: each character with a mind, on its turn or when asked (its look's <see cref="ChooserRow.Due"/>, its replan bit, an order
    /// that held it until now), runs the chooser (<see cref="ThinkOne"/>; writes its own slot only), told whether the original's replan request is
    /// pending (<see cref="AiMind.ReplanAsked"/>, used up here as the original's update uses <c>+0x1b0</c>, but not while no update runs).
    /// </summary>
    public void Think(World world, Partition part)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int every = world.Every(Settings.ThinkEveryTicks);
        int hour = world.Hour;
        s_thinkPartition = part.Index;
        try
        {
            foreach (int i in world.Awake(part))
            {
                if (table.Cold(i) is not { Ai: { Squad: var squad } mind } cold || BoardOf(mind, squad) is not { } board) continue;

                if (world.ResidentLeash.Returning(cold)) continue;

                // Cheapest test first: most characters are not due this tick (a far character's step covers several ticks: due when its turn fell in
                // them, as World.Turn; the think's turn is anchored at Tick + slot, the sweeps' at Tick - slot, so a slot's aggro look and its think
                // interleave). One whose order held it until now thinks at once (DecisionSystem.Ordered: its queue may have emptied since).
                var row = world.Decisions.RowOf(world, i);
                if (mind.PlayerSide && row is not { Due: true }) continue;   // its chooser runs with its look only

                bool asked = mind.Replan || cold.OrderWins || row is { Due: true };
                if (!asked && mind.Version == board.Version && !world.ThinkTurn(i, every)) continue;

                // The original's update skips the AI while the character is carried or down (FUN_1405d00b0), so its replan request waits for the first
                // update after it.
                bool down = DecisionSystem.Down(cold);
                bool replan = mind.ReplanAsked && !down;
                mind.Replan = false;
                mind.Replanned = replan;
                if (!down) mind.ReplanAsked = false;
                if (row is not null) row.Thought = true;
                ThinkOne(world, i, cold, mind, squad, board, row, hour, replan);
            }
        }
        finally
        {
            s_thinkPartition = -1;
        }
    }

    /// <summary>
    /// The blackboard a mind chooses under: a player-faction mind's its squad's while that squad is autonomous and has one
    /// (<see cref="PlayerSideBoard"/>), any other its squad's (null before it has one).
    /// </summary>
    internal static Blackboard? BoardOf(AiMind mind, Squad squad) => mind.PlayerSide ? PlayerSideBoard(squad) : squad.Ai;

    /// <summary>
    /// The blackboard a player-faction mind chooses under: an autonomous squad's own (its package, home and town; Meitou only,
    /// <see cref="SquadAutonomy"/>), else the board of its faction's <c>AI fallback</c> packages (<see cref="Squad.FallbackAi"/>,
    /// <see cref="StepFallbackBoard"/>), else the empty one (a player's platoon of a faction with no fallback runs no package).
    /// </summary>
    internal static Blackboard PlayerSideBoard(Squad squad) =>
        squad is { Autonomous: true, Ai: { } board } ? board : squad.FallbackAi ?? EmptyBoard;

    /// <summary>
    /// The role list a player-faction mind's tiers score: the list for its role of its autonomous squad's package, else of its faction's fallback
    /// package (<see cref="PlayerSideBoard"/>; none without either). An obeying slave's master's Slave list is the job passes'
    /// (<see cref="ObeyedRoles"/>).
    /// </summary>
    internal static IReadOnlyList<AiGoal> PlayerSideRoles(World world, Squad squad, CharacterId id, CharacterCold cold) =>
        PackageRoles(world, squad, PlayerSideBoard(squad), id, cold);

    /// <summary>
    /// The list of <paramref name="board"/>'s running package a member plans with for its role (<see cref="RoleOf(World, Squad, CharacterId,
    /// CharacterCold)"/>): the role's list, widened with the leader's Relaxing goal while the leader relaxes under the Fixes setting
    /// (<see cref="RelaxWithLeader"/>). An obeying slave's master's Slave list (<see cref="ObeyedRoles"/>) goes before it where the caller weighs one.
    /// </summary>
    internal static IReadOnlyList<AiGoal> PackageRoles(World world, Squad squad, Blackboard board, CharacterId id, CharacterCold cold)
    {
        var role = RoleOf(world, squad, id, cold);
        return board.RelaxWithLeader.Of(world, role) ?? board.Roles[(int)role];
    }

    /// <summary>
    /// One character's chooser (<see cref="Ladder"/>), one ladder per think: first the order step for everyone, whose pick (an order that runs or can
    /// start) ends it; then a player-faction mind's ladder with the sources (<see cref="ThinkPlayer"/>; an autonomous squad's member too, its roles
    /// its package's), or an NPC's (<see cref="ThinkNpc"/>).
    /// </summary>
    void ThinkOne(World world, int i, CharacterCold cold, AiMind mind, Squad squad, Blackboard board, ChooserRow? row, int hour, bool replan)
    {
        if (world.Decisions.OrderStep(row) is { } order)
        {
            row!.Pick = order;

            // No continuity for its goal at the next choice; an engine goal holding it ends at the order's start (OrderStep.TakeOver).
            if (mind.PlayerSide && mind.Duty is null) LeaveGoal(cold, mind);
            return;
        }

        var id = world.Characters.IdOf(i);
        if (mind.PlayerSide)
        {
            ThinkPlayer(world, i, id, cold, mind, squad, board, row, hour, replan);
            return;
        }

        var roles = PackageRoles(world, squad, board, id, cold);
        ThinkNpc(world, i, id, cold, mind, squad, board, roles, hour, row, replan);
    }

    /// <summary>
    /// The ladder of a player-faction character (<see cref="Ladder.Run"/> with its look's sources and the AI's rungs: its autonomous squad's package
    /// roles, else none, <see cref="PlayerSideRoles"/>; the own lists' types on the rungs or of a code mod, 32): a source's pick is started in the serial pass and
    /// ends the AI's goal (<see cref="LeaveChoice"/>); a goal's is acted out as an NPC's is (<see cref="ActChosen"/>) while nothing else holds the
    /// character (<see cref="PlayerSideHold.Free"/>), else only Self preservation acts (<see cref="ActSelfPreservation"/>). The default task and
    /// the mover reset leave its task as it is (the Idleness source stands for them); own-list 14 with a plan (sheathing) is acted out. None while it
    /// is down (no chooser runs) or without this tick's look.
    /// </summary>
    void ThinkPlayer(World world, int i, CharacterId id, CharacterCold cold, AiMind mind, Squad squad, Blackboard board, ChooserRow? row, int hour,
        bool replan)
    {
        if (DecisionSystem.Down(cold) || row is null) return;

        var roles = PlayerSideRoles(world, squad, id, cold);
        var tiers = TierRungs.Local.Bind(this, world, i, id, mind, squad, board, roles, hour, replan);
        var pick = Ladder.Run(world.Decisions.Steps, row, tiers, cold.Jobs.Count > 0);
        row.Pick = pick;
        if (pick.Goal is not { } goal || ReferenceEquals(goal, Idle) && !StepsBeforeIdle(mind)) LeaveChoice(cold, mind);
        else if (PlayerSideHold.Free(cold)) ActChosen(world, i, cold, mind, goal, board, row);
        else ActSelfPreservation(world, i, cold, mind, goal, board);
    }

    /// <summary>
    /// The mind's plan for 14 Idleness runs a step before its own row (7 Sheathing weapon): the default task and the mover reset plan none.
    /// </summary>
    static bool StepsBeforeIdle(AiMind mind) => mind.Plan.Count > 0 && mind.Plan[0].Type != TaskType.Idle;

    /// <summary>
    /// A source of the look won over a player-faction mind's goal, or nothing did: the engine goal holding it ends in the serial step of the same
    /// tick (<see cref="DutyGoals.Leave"/>: its act-out stops, before the serial pass starts the source), and the goal is no longer the current one
    /// (no continuity at the next choice).
    /// </summary>
    void LeaveChoice(CharacterCold cold, AiMind mind)
    {
        if (mind.Duty is not null) _duties!.Leave(mind);
        LeaveGoal(cold, mind);
    }

    /// <summary>
    /// The goal is no longer the mind's current one: its work stops (<see cref="StopWork"/>), goal, plan and behaviour cleared.
    /// </summary>
    static void LeaveGoal(CharacterCold cold, AiMind mind)
    {
        if (mind.WorkActive) StopWork(cold, mind);
        if (mind.Goal is null) return;

        mind.Goal = null;
        mind.Plan.Clear();
        mind.Behaviour = AiBehaviour.None;
    }

    /// <summary>
    /// The goal the ladder picked for a character the AI holds or a player-faction character, acted out on the one path (as the original's chooser
    /// installs a goal whoever the character belongs to): a winner over the engine goal holding it ends that goal in the serial step and is acted
    /// out at the next tick; in a fight the fight goes on or ends (<see cref="InFight"/>); else its act-out (<see cref="Act"/>: the behaviour's task,
    /// an engine goal's start asked of its system, a fight or flight asked of the serial steps). Writes only its own slot.
    /// </summary>
    void ActChosen(World world, int i, CharacterCold cold, AiMind mind, AiGoal goal, Blackboard board, ChooserRow? row)
    {
        if (row is not null && world.Decisions.Tracing) row.Winner = GoalName(goal);

        if (mind.Duty is { } duty && !DutyGoals.Same(duty, goal)) _duties!.Leave(mind);
        else if (cold.InCombat) InFight(world, i, mind, goal, board);
        else Act(world, i, mind, goal, board);
    }

    /// <summary>
    /// A player-faction character something else holds (a flight, a conversation, a cage, <see cref="PlayerSideHold.Free"/>): only 32 Self preservation
    /// acts, its fight on its attacker (row 13, <see cref="AskFight"/>; the fight's start replaces the task) or its run; in a fight the fight goes
    /// on. Any other goal is left (an engine goal holding it ends by the sweep: no goal may hold it).
    /// </summary>
    void ActSelfPreservation(World world, int i, CharacterCold cold, AiMind mind, AiGoal goal, Blackboard board)
    {
        if (!ReferenceEquals(goal, SelfPreservationGoal))
        {
            LeaveGoal(cold, mind);
            return;
        }

        mind.Goal = goal;
        mind.Behaviour = AiBehaviour.SelfPreserve;
        mind.Version = board.Version;
        if (cold.InCombat) return;   // its fight goes on

        if (mind.Step == TaskType.RunAway) RequestFlight(mind, i, FleeAsk.Threat);
        else if (mind.Step != TaskType.UseTurret) AskFight(world, i, TaskType.SelfPreservation, mind, goal.Task.Target);
    }

    /// <summary>
    /// A goal's trace name: its number and TaskData text ("32 Self preservation").
    /// </summary>
    internal static string GoalName(AiGoal goal) => $"{(int)goal.Task.Type} {TaskDataTable.Of(goal.Task.Type)?.Text ?? goal.Task.Name}";

    /// <summary>
    /// An NPC's think after the order step: the full ladder (<see cref="ChooseOnLadder"/>) whatever task it is on, as the original's chooser runs on
    /// every AI update of a character with a platoon (<c>FUN_1405112b0</c>, <b>Verified</b>), but while no chooser runs (<see cref="ChooserRuns"/>).
    /// The winner is acted out as the AI's (<see cref="ActChosen"/>) on a task the AI runs, from the cage (<see cref="ActCaged"/>), or over a task an
    /// engine system runs (<see cref="ActOverEngineTask"/>).
    /// </summary>
    void ThinkNpc(World world, int i, CharacterId id, CharacterCold cold, AiMind mind, Squad squad, Blackboard board, IReadOnlyList<AiGoal> roles,
        int hour, ChooserRow? row, bool replan)
    {
        ref var n = ref world.Characters.Next[i];
        bool caged = ThinksCaged(cold);
        if (!caged && !ChooserRuns(cold)) return;

        // Whether the AI runs its task, asked before the ladder: a replan request's clear changes the goal the hold reads.
        bool held = !caged && (Holds(n, cold) || RunsListJob(n, cold));
        if (!held) KeepPlan(mind);

        var pick = ChooseOnLadder(world, i, id, cold, mind, squad, board, roles, hour, row, replan);
        if (pick.Goal is not { } goal)
        {
            if (pick.Source >= 0 || pick.Second >= 0) TakeSource(cold, mind, row, pick, !caged && (held || TakenOver(n, cold)));
            if (!held) RestorePlan(mind);
            return;
        }

        if (held) ActChosen(world, i, cold, mind, goal, board, row);
        else if (caged ? !ActCaged(world, i, mind, goal, board) : !ActOverEngineTask(world, i, cold, mind, goal, board, row)) RestorePlan(mind);
    }

    /// <summary>
    /// Keeps the plan of the current goal before the ladder of a character the AI does not hold: the ladder plans its winner into the mind
    /// (<see cref="PlanContext.TryPlan"/>), and a winner not acted out (<see cref="ActOverEngineTask"/>, <see cref="ActCaged"/>) must not leave its
    /// plan under the goal that goes on.
    /// </summary>
    static void KeepPlan(AiMind mind)
    {
        var kept = PlanScratch;
        kept.Clear();
        kept.AddRange(mind.Plan);
    }

    /// <summary>
    /// Puts back the plan <see cref="KeepPlan"/> kept: the winner was not taken up. A goal a replan request cleared (<see cref="TierRungs.Begin"/>)
    /// keeps no plan.
    /// </summary>
    static void RestorePlan(AiMind mind)
    {
        mind.Plan.Clear();
        if (mind.Goal is not null) mind.Plan.AddRange(PlanScratch);
    }

    /// <summary>
    /// Whether an NPC's chooser runs out of a cage: not while carried, knocked out or dead (<c>FUN_1405d00b0</c>, <b>Verified</b>); Meitou: not while
    /// its order holds it (the order step picked it). A runner's chooser runs: its run is its goal's task (<see cref="FleeSystem"/>).
    /// </summary>
    static bool ChooserRuns(CharacterCold cold) =>
        !cold.IsImprisoned && cold.CarriedBy.IsNone && cold.Medical is not { Incapacitated: true } && !DecisionSystem.Ordered(cold);

    /// <summary>
    /// The full ladder for a mind (<see cref="Ladder.Run"/> with its look's sources and the AI's rungs), after the back-offs that ran out are pruned; the
    /// pick is the row's for the serial pass.
    /// </summary>
    LadderPick ChooseOnLadder(World world, int i, CharacterId id, CharacterCold cold, AiMind mind, Squad squad, Blackboard board,
        IReadOnlyList<AiGoal> roles, int hour, ChooserRow? row, bool replan)
    {
        if (mind.Backoffs is not null) mind.PruneBackoff(world.Tick);

        var tiers = TierRungs.Local.Bind(this, world, i, id, mind, squad, board, roles, hour, replan);
        var pick = Ladder.Run(world.Decisions.Steps, row, tiers, cold.Jobs.Count > 0);
        if (row is not null) row.Pick = pick;
        return pick;
    }

    /// <summary>
    /// A source's or a second-list entry's pick: with <paramref name="takes"/> the serial pass starts it, and after a source's the goal is no longer
    /// the current one (the original's update clears a goal that runs no task after the choice, <c>FUN_140511130</c>); else it starts nothing and the
    /// task goes on: an engine's task (<see cref="TakenOver"/>), or the cage, where the start would bypass the cage's repertoire.
    /// </summary>
    void TakeSource(CharacterCold cold, AiMind mind, ChooserRow? row, LadderPick pick, bool takes)
    {
        if (!takes)
        {
            if (row is not null) row.Pick = LadderPick.None(0);
            return;
        }

        if (pick.Source >= 0) LeaveChoice(cold, mind);
    }

    /// <summary>
    /// Whether any winner of the ladder may take over the task an engine system runs for the NPC: a treatment out of a fight (a medic job's at its
    /// rung, or the act-out of its Medic, splint or Fixing Legs goal). The engine's other tasks (a fight it did not start, a crime's, a lift, a
    /// dialogue's, an errand's walk) stand for an order or a goal Meitou does not put on a rung, so only a combat goal or Self preservation takes them
    /// over (<see cref="ActOverEngineTask"/>).
    /// </summary>
    static bool TakenOver(in CharacterHot n, CharacterCold cold) => !cold.InCombat && n.Task == (byte)CharacterTask.Treat;

    /// <summary>
    /// The winner over a task an engine system runs (the AI does not hold the NPC, <see cref="Holds"/>). In a fight it did not start: a combat goal
    /// or Self preservation becomes the fight's goal (<see cref="InFight"/>: the fight goes on, its run asks the flee step); any other winner leaves
    /// the fight to its starter. Elsewhere: a combat goal's fight or a run is asked of the serial steps, whose start replaces the task
    /// (<see cref="ActOverTask"/>), a run's goal taken up first (<see cref="Install"/>); the goal whose act-out runs goes on; on its own Fixing Legs treatment a goal below the urgent tier leaves it (the
    /// treatment runs until the leg is bandaged, <b>Observed</b>); another winner over a treatment ends it in the serial step and acts at the next
    /// tick (<see cref="LeaveTask"/>); over the engine's other tasks it waits (<see cref="TakenOver"/>). Whether the winner was taken up as the
    /// current goal (its plan stays).
    /// </summary>
    bool ActOverEngineTask(World world, int i, CharacterCold cold, AiMind mind, AiGoal goal, Blackboard board, ChooserRow? row)
    {
        if (row is not null && world.Decisions.Tracing) row.Winner = GoalName(goal);

        var type = goal.Task.Type;
        var behaviour = TaskBehaviours.Of(type);
        bool fights = behaviour is AiBehaviour.Fight or AiBehaviour.SelfPreserve or AiBehaviour.Flee;
        if (cold.InCombat)
        {
            if (fights || type == TaskType.AssaultFortificationsPreferGates) InFight(world, i, mind, goal, board);
            return fights || type == TaskType.AssaultFortificationsPreferGates;
        }

        // A run is its goal's task from its first tick (FleeSystem.FlightGoes), so the goal becomes current first, as the chooser installs it with its
        // plan's task; the run's start replaces the engine's task as any start does.
        if (fights)
        {
            bool runs = AsksRun(mind, behaviour);
            if (runs) behaviour = Install(world, i, mind, goal, board, type, behaviour);
            ActOverTask(world, i, mind, type, behaviour, goal.Task.Target);
            return runs;
        }

        if (mind.Goal is { } current && DutyGoals.Same(current, goal)) return true;

        ref var n = ref world.Characters.Next[i];
        if (TakenOver(n, cold) && !(TreatsOwnLegs(n, cold) && goal.Task.Priority < TaskPriority.Urgent)) LeaveTask(i, mind);
        return false;
    }

    /// <summary>
    /// The winner of an NPC in its cage (<see cref="CagedMind"/>; the cage's repertoire limits what plans, <see cref="PlanContext.TryPlan"/>): acted
    /// out only when a system acts it out from the cage (an engine goal); with any other winner it stays held with no goal, as the cage leaves it
    /// nothing to do. A winner over the engine goal holding it ends that goal in the serial step. Writes only its own slot. Whether the winner was
    /// taken up (or the goal cleared).
    /// </summary>
    bool ActCaged(World world, int slot, AiMind mind, AiGoal goal, Blackboard board)
    {
        bool duty = _duties!.Has(goal.Task.Type);
        if (mind.Duty is { } held && (!duty || !DutyGoals.Same(held, goal)))
        {
            _duties.Leave(mind);
            return false;
        }

        if (duty) Act(world, slot, mind, goal, board);
        else LieOnWithNoGoal(mind, board);
        return true;
    }

    /// <summary>
    /// Whether the NPC runs its list job's task (<see cref="TaskSource.Job"/>) out of a fight and free (<see cref="PlayerSideHold.Free"/>, no order
    /// holding it): the chooser runs over it as over any task (<c>FUN_140510ef0</c> has no faction or task test), so a priority-3 goal or a higher
    /// job takes over, and a goal that wins ends the job's task first (<see cref="ActOverTask"/>). A pure read of its own state.
    /// </summary>
    internal static bool RunsListJob(in CharacterHot n, CharacterCold cold) => FreeForJobs(cold) && OnJobTask(n, cold);

    /// <summary>
    /// Out of a fight, free (<see cref="PlayerSideHold.Free"/>) and held by no order.
    /// </summary>
    static bool FreeForJobs(CharacterCold cold) => !cold.InCombat && PlayerSideHold.Free(cold) && !DecisionSystem.Ordered(cold);

    /// <summary>
    /// Whether the character's task is a job's (list or implicit) that its provenance still runs.
    /// </summary>
    static bool OnJobTask(in CharacterHot n, CharacterCold cold) => cold.Running is { Source: TaskSource.Job } run && run.Runs((CharacterTask)n.Task);

    /// <summary>
    /// Whether the character's chooser runs in its cage (<see cref="CagedMind"/>) while systems act engine goals out (<see cref="DutyGoals"/>).
    /// </summary>
    bool ThinksCaged(CharacterCold cold) => _duties is not null && CagedMind(cold);

    /// <summary>
    /// An NPC held in a cage whose chooser runs (docs/game/ai-tasks.md "Leaving the night cage", <b>Verified</b>: the cage sets the imprisoned or
    /// chained repertoire, so only the rows registered for it plan): a full mind of its own, awake, not carried and held by no order.
    /// </summary>
    internal static bool CagedMind(CharacterCold cold) =>
        cold is { IsImprisoned: true, IsPlayer: false, Ai.Player: false }
        && cold.CarriedBy.IsNone && cold.Medical is not { Incapacitated: true } && !DecisionSystem.Ordered(cold);

    /// <summary>
    /// Whether an engine goal may hold the character (<see cref="DutyGoals"/>): the AI runs it (<see cref="Holds"/>), or it thinks in its cage
    /// (<see cref="CagedMind"/>) on no task but the act-out's (<see cref="OnDuty"/>), so a goal acted out from the cage (getting out, its shackles)
    /// starts and holds there.
    /// </summary>
    internal static bool MayHoldDuty(in CharacterHot n, CharacterCold cold) =>
        Holds(n, cold) || CagedMind(cold) && (cold.Ai!.Duty is null || OnDuty(cold, cold.Ai));

    /// <summary>
    /// The choice of a character in its own fight (<see cref="OwnsFight"/>): the current combat goal or Self preservation's fight (row 13) keeps
    /// the fight running (the fight is its plan's task: no new start; the combat system re-targets); another of them chosen over the AI's own fight
    /// is planned, and its plan's first task starts over the running one (<see cref="FightOver"/>); Self
    /// preservation's run (35) or a goal 35 asks the flee step, which stops the fight (a new goal 35 rolls its commitment); any other goal, Self
    /// preservation's turret (146) among them, ends the fight in the serial step, and the character thinks again at the next tick to act it out (docs/game/ai-tasks.md "Combat goals"). Writes only
    /// its own mind.
    /// </summary>
    void InFight(World world, int slot, AiMind mind, AiGoal goal, Blackboard board)
    {
        var behaviour = TaskBehaviours.Of(goal.Task.Type);
        bool guards = behaviour == AiBehaviour.SelfPreserve && mind.Step == TaskType.UseTurret;
        if (guards || behaviour is not (AiBehaviour.Fight or AiBehaviour.SelfPreserve or AiBehaviour.Flee))
        {
            mind.LeaveFight = true;
            PostSlot(_leaveMailbox, slot);
            Interlocked.Exchange(ref _leaving, 1);
            return;
        }

        bool taken = mind.Goal?.Task.Type != goal.Task.Type;
        CommitInFight(world, slot, mind, goal);
        mind.Goal = goal;
        mind.Behaviour = behaviour;
        mind.Version = board.Version;
        if (AsksRun(mind, behaviour))
            RequestFlight(mind, slot, behaviour == AiBehaviour.SelfPreserve ? FleeAsk.Threat : FleeAsk.Enemies);
        else if (taken && world.Characters.Cold(slot) is { } cold && OwnsFight(cold, mind))
            FightOver(world, slot, mind, goal);
    }

    /// <summary>
    /// A combat goal chosen over the AI's own fight starts its plan's first task over it: the fight on its pick (<see cref="AskFightOver"/>), or,
    /// its pick beyond the melee row's reach (<see cref="BeyondAttackRow"/>), the Moving step, for which the serial step ends the fight
    /// (<see cref="LeaveFights"/>) and the next tick's think walks (<see cref="ClosesIn"/>).
    /// </summary>
    void FightOver(World world, int slot, AiMind mind, AiGoal goal)
    {
        AskFightOver(world, slot, goal.Task.Type, mind, goal.Task.Target);
        if (!BeyondAttackRow(world, slot, mind.FightTarget, out _)) return;

        mind.FightTarget = CharacterId.None;
        mind.FightOver = false;
        mind.LeaveFight = true;
        PostSlot(_leaveMailbox, slot);
        Interlocked.Exchange(ref _leaving, 1);
    }

    /// <summary>
    /// Whether the character is on the treatment of itself that its Fixing Legs goal started (row 269, <see cref="AiBehaviour.HealLegs"/>).
    /// </summary>
    internal static bool TreatsOwnLegs(in CharacterHot n, CharacterCold cold) =>
        n.Task == (byte)CharacterTask.Treat && cold.Running is { Task: CharacterTask.Treat, Row: TaskType.HealMyLegs };

    /// <summary>
    /// Whether the character's provenance is the act-out of the engine goal holding it (<see cref="AiMind.Duty"/>): no task, the task its start left
    /// running (<see cref="AiMind.DutyTick"/>), or a goal's task (<see cref="TaskSource.Goal"/>) started since, which only the act-out starts while the
    /// goal holds the character. Any other start since (an engine reaction, an NPC engine start, an order) took the character over.
    /// </summary>
    internal static bool OnDuty(CharacterCold cold, AiMind mind) =>
        cold.Running is not { } run || run.Tick == mind.DutyTick || run.Tick > mind.DutyTick && run.Source == TaskSource.Goal;

    /// <summary>
    /// Whether the character's fight is the AI's own: the one the serial step started for its combat goal (<see cref="AiMind.FightFrom"/>), still
    /// running. A fight the combat system or another system started (a self-defence, a duty's, a dialogue's, an assault's) is not.
    /// </summary>
    internal static bool OwnsFight(CharacterCold cold, AiMind mind) =>
        mind.FightFrom != 0 && cold.Running is { Task: CharacterTask.Attack } run && run.Tick == mind.FightFrom;

    /// <summary>
    /// The HUD's Goal text: the goal's name while the AI holds the character; "Running away" (35's name, <c>Task_Runaway</c>) for a character on the
    /// flee step, whichever of Self preservation, a goal 35 or a broken squad started it, rather than its walk's "Moving"; "Stumbling" while a stagger's
    /// order 147 runs its stumble (<see cref="Combat.BodyOrders"/>); "Fixing Legs" on its own Fixing Legs treatment (<see cref="TreatsOwnLegs"/>);
    /// null for the rest (the HUD then names the movement task).
    /// </summary>
    public static string? ActivityText(in CharacterHot n, CharacterCold cold, long tick = 0) =>
        Combat.BodyOrders.Stumbles(cold, tick) ? TaskBehaviours.Text(TaskType.StumbleTaskForced)
        : cold is { Fleeing: true, Medical.Incapacitated: not true } ? TaskBehaviours.Text(TaskType.RunAway)
        : cold.Ai is not null && TreatsOwnLegs(n, cold) ? TaskBehaviours.Text(TaskType.HealMyLegs)
        : cold.Ai is { Goal: { } goal } && Holds(n, cold) ? GoalText(goal) : null;

    /// <summary>
    /// The HUD's Goal text with the code mods' jobs: <see cref="ActivityText(in CharacterHot, CharacterCold, long)"/>, else waiting for coworkers at a
    /// registered multi-user piece (<see cref="CoworkersText"/>), else the name a mod registered (<c>ModContext.AddJobType</c>, in
    /// <paramref name="modJobs"/>) for the mod job the character runs (<see cref="ModJobText"/>), else the row of the operating it runs
    /// (<see cref="OperateRowText"/>) or of its lock work (<see cref="LockRowText"/>); null for the rest.
    /// </summary>
    internal static string? ActivityText(in CharacterHot n, CharacterCold cold, long tick, IReadOnlyDictionary<TaskType, string>? modJobs) =>
        ActivityText(n, cold, tick) ?? CoworkersText(n, cold) ?? ModJobText(cold, modJobs) ?? OperateRowText(n, cold) ?? LockRowText(n, cold);

    /// <summary>
    /// The HUD's Goal text while an operator waits at a registered multi-user machine or training dummy for coworkers to arrive; null otherwise.
    /// </summary>
    static string? CoworkersText(in CharacterHot n, CharacterCold cold) =>
        n.Task == (byte)CharacterTask.Operate && cold.CoworkersSince is not null
            ? cold.WaitGoal ?? Production.ProductionSystem.WaitingForCoworkers
            : null;

    /// <summary>
    /// The TaskData text of the order or job row a character on the operate task runs (the original's goal is that row, AI <c>+0x1c0</c>,
    /// docs/game/ui-screens.md "Selected character"): one task stands for several rows, so 97 reads Training and 146 Turret gunner where the
    /// movement task's name would say Operating machine for all; null on any other task.
    /// </summary>
    static string? OperateRowText(in CharacterHot n, CharacterCold cold)
    {
        if (n.Task != (byte)CharacterTask.Operate || cold.Running is not { } run || !run.Runs(CharacterTask.Operate)) return null;

        return TaskBehaviours.Text(run.Row);
    }

    /// <summary>
    /// The TaskData text of the lock system's order a character runs (<see cref="Locks.LockSystem.OwnsRow"/>): Lockpicking, Cutting lock, Breaking
    /// shackles. Its act-out is a walk and then standing at the lock, which by themselves would read Moving and then Aimless; null on any other task.
    /// </summary>
    static string? LockRowText(in CharacterHot n, CharacterCold cold) =>
        cold.Running is { } run && run.Runs((CharacterTask)n.Task) && Locks.LockSystem.OwnsRow(run.Row) ? TaskBehaviours.Text(run.Row) : null;

    /// <summary>
    /// The registered name of the code mod's job the character runs (docs/modding.md "Mod jobs"): the provenance of a task of its job list
    /// (<see cref="TaskSource.Job"/>) whose job, else whose row, is a type <paramref name="modJobs"/> names; null otherwise. Not tested against the
    /// task now: a mod's walk that stands at its spot (<see cref="TaskStart.Stand"/>) keeps its provenance while the character stands idle.
    /// </summary>
    static string? ModJobText(CharacterCold cold, IReadOnlyDictionary<TaskType, string>? modJobs)
    {
        if (modJobs is null || cold.Running is not { Source: TaskSource.Job } run) return null;

        string? listed = (uint)run.Job < (uint)cold.Jobs.Count ? modJobs.GetValueOrDefault(cold.Jobs[run.Job].Type) : null;
        return listed ?? modJobs.GetValueOrDefault(run.Row);
    }

    /// <summary>
    /// A goal's HUD text: the TaskData display text (<see cref="TaskBehaviours.Text"/>), or for a code mod's type (from 1000 up) its AI_TASK
    /// record's name.
    /// </summary>
    static string GoalText(AiGoal goal) =>
        (int)goal.Task.Type >= SimulationExtensions.FirstModCode && goal.Task.Name.Length > 0 ? goal.Task.Name : TaskBehaviours.Text(goal.Task.Type);

    /// <summary>
    /// Whether the AI runs the character now: it has a mind and nothing else holds it (a fight it did not start, a flight its goal did not start, an
    /// order, being carried, a trade, a knock-out). In its own fight it thinks as anyone does (on the cadence and the replan triggers) and may leave
    /// it for another goal (<see cref="InFight"/>); on its own flight too (<see cref="RunsOwnFlight"/>). An NPC's order that runs holds it
    /// (<see cref="DecisionSystem.Ordered"/>); one that is blocked does not. An NPC carrying a body is held as anyone outside a fight, and an engine
    /// goal's act-out (<see cref="AiMind.Duty"/>) is the AI's own: it runs the character while that act-out runs. A player-faction mind
    /// (<see cref="AiMind.PlayerSide"/>) is held only by the goal its chooser picked, on a task that is the AI's own (<see cref="PlayerSideHold.Holds"/>):
    /// a source's pick, an order's task or a job's is not the AI's.
    /// </summary>
    public static bool Holds(in CharacterHot n, CharacterCold cold)
    {
        if (cold.Ai is not { } mind || !PlayerSideHold.Free(cold) || DecisionSystem.Ordered(cold)) return false;
        if (cold.Fleeing && !RunsOwnFlight(cold, mind)) return false;   // a broken squad's run: the engine's
        if (mind.PlayerSide) return PlayerSideHold.Holds(n, cold, mind);

        // An engine goal holds it (DutyGoals): the AI runs it while its act-out runs, carrying included (the act-out's own body), not in a fight.
        if (mind.Duty is not null) return !cold.InCombat && OnDuty(cold, mind);

        // An NPC carrying a body is the AI's as anyone is (only the carried one loses its chooser, docs/game/ai-tasks.md "Precedence"): a goal
        // that needs empty hands (list B !47) puts the body down first (plan step 69); not in a fight.
        if (cold.InCombat) return cold.Carrying.IsNone && n.Task == (byte)CharacterTask.Attack && OwnsFight(cold, mind);
        return (CharacterTask)n.Task switch
        {
            CharacterTask.Idle or CharacterTask.Wander or CharacterTask.Follow => true,
            // The walks to its spots, and lying or sitting there, are the AI's own, and so are the walks of its plan steps.
            CharacterTask.GoTo => mind.Behaviour is AiBehaviour.Post or AiBehaviour.Sleep or AiBehaviour.Sit or AiBehaviour.GoHome
                or AiBehaviour.Patrol or AiBehaviour.Turret or AiBehaviour.TownNode or AiBehaviour.Shop or AiBehaviour.Relax
                or AiBehaviour.ToTown or AiBehaviour.Travel or AiBehaviour.Work or AiBehaviour.Investigate
                or AiBehaviour.PatrolTown || RunsDitchStep(cold) || RunsFetchStep(cold)
                || RunsDoorStep(cold) && cold.DoorWay is not null || RunsOwnFlight(cold, mind)
                || ClosingIn(cold, mind) || RunsWalkStep(cold, mind),
            CharacterTask.Rest => mind.Behaviour is AiBehaviour.Sleep or AiBehaviour.Sit or AiBehaviour.Relax,
            // In the bed it went to (or lying in one when loaded, before its first think, or laid in by a carrier while it was down: no task of
            // its own keeps it there, and its goal of before then is stale), its think lets it lie on or gets it out (Act).
            CharacterTask.Sleep => cold.InSomething == Locks.HeldState.Bed
                && (mind.Behaviour == AiBehaviour.Sleep || mind.Goal is null || cold.Running?.Runs(CharacterTask.Sleep) != true),
            _ => false,
        };
    }

    /// <summary>
    /// Whether the character walks the Moving step in front of its goal's fight (<see cref="ClosesIn"/>): its goal's walk under a combat goal, or
    /// under Self preservation on its fight step.
    /// </summary>
    static bool ClosingIn(CharacterCold cold, AiMind mind)
    {
        bool fights = mind.Behaviour == AiBehaviour.Fight
            || mind.Behaviour == AiBehaviour.SelfPreserve && mind.Step is not (TaskType.RunAway or TaskType.UseTurret);

        return fights && cold.Running is { Task: CharacterTask.GoTo, Source: TaskSource.Goal } run && run.Row == mind.Goal?.Task.Type;
    }

    /// <summary>
    /// Whether the character walks a plan step (<c>LeaveBuilding</c>, <c>GetNearTo</c>) or its turret guard walk (<see cref="ActGuardTurret"/>)
    /// under a goal whose behaviour does not otherwise hold <see cref="CharacterTask.GoTo"/>.
    /// </summary>
    static bool RunsWalkStep(CharacterCold cold, AiMind mind)
    {
        bool walks = mind.Step is TaskType.LeaveBuilding or TaskType.GetNearTo
            || mind.Behaviour == AiBehaviour.SelfPreserve && GuardsTurret(mind);

        return walks && cold.Running is { Task: CharacterTask.GoTo, Source: TaskSource.Goal } run && run.Row == mind.Goal?.Task.Type;
    }

    /// <summary>
    /// Whether the character runs the flight its goal started (<see cref="FleeSystem"/>: row 35 of a goal's provenance, under 32 or a goal 35).
    /// </summary>
    internal static bool RunsOwnFlight(CharacterCold cold, AiMind mind) =>
        cold is { Fleeing: true, Running: { Source: TaskSource.Goal, Row: TaskType.RunAway } }
        && mind is { Goal: not null, Behaviour: AiBehaviour.SelfPreserve or AiBehaviour.Flee };

    /// <summary>
    /// Job 187 Obedient Slave (<c>FUN_14050e5b0</c>, docs/game/ai-tasks.md "Obedient Slave"): a slave (state 1) not sneaking, the jobs switch on,
    /// that holds the job (a player character's list, <see cref="Kidnap.ObedientSlave.HasJob"/>; an NPC holds it in effect, Meitou keeping no
    /// perma-job list for it, <see cref="CharacterCold.ObedienceLost"/> standing for its removal by a split) has its master squad's
    /// <c>Slave AI Goals</c> as the 187 branch's goals, which the chooser's job passes score before its own tiers (<see cref="TierRungs.PickJobPass"/>),
    /// whatever its squad role: a guard enslaved by its own squad stops guarding while a Slave goal plans (#991). The engine goals' looks and the
    /// seat claims take it as the list the slave plans with. Null: no master squad, an empty Slave list, or no job.
    /// </summary>
    internal static IReadOnlyList<AiGoal>? ObeyedRoles(World world, Squad squad, CharacterCold cold) =>
        HoldsObedience(cold) && Kidnap.ObedientSlave.Obeys(cold) && (cold.Orders & CharacterOrders.Jobs) != 0 && cold.SlaveMaster >= 0
            ? Kidnap.ObedientSlave.SlaveList(world.Squads.Find(cold.SlaveMaster)) : null;

    /// <summary>
    /// Whether the character holds job 187: a player character's list has it, an NPC's was not split off (<see cref="ObeyedRoles"/>).
    /// </summary>
    static bool HoldsObedience(CharacterCold cold) => cold.IsPlayer ? Kidnap.ObedientSlave.HasJob(cold) : !cold.ObedienceLost;

    /// <summary>
    /// The role list a member takes (docs/game/ai.md "Goal loading", docs/game/ai-tasks.md "Precedence" step 4): the squad's effective leader
    /// (<see cref="PopulationSystem.ActingLeaderOf"/>, <c>FUN_140792b90</c>: a member standing in for a leader who is down) and the leader take the
    /// leader's, the others theirs by squad role. Public for code mods; a pure read, safe in any phase.
    /// </summary>
    public static AiRole RoleOf(World world, Squad squad, CharacterId id, CharacterCold cold) =>
        PopulationSystem.ActingLeaderOf(world, squad) == id ? AiRole.Leader : RoleOf(squad, id, cold);

    /// <summary>
    /// The role list a member takes by its place in the squad alone: the stored leader the leader's, else by its squad role, whoever stands in for a
    /// leader who is down (<see cref="RoleOf(World, Squad, CharacterId, CharacterCold)"/>, which the chooser uses). Kept for code mods.
    /// </summary>
    public static AiRole RoleOf(Squad squad, CharacterId id, CharacterCold cold) =>
        squad.Leader == id || cold.Role == (int)SquadRole.Leader ? AiRole.Leader
        : cold.Role == (int)SquadRole.Squad2 ? AiRole.Squad2
        : cold.Role == (int)SquadRole.Slave ? AiRole.Slave
        : AiRole.Squad;

    /// <summary>
    /// Whether the chooser weighs goal <paramref name="type"/> for the character at <paramref name="slot"/> now: its role's list of its squad's
    /// running package, or the slave list of the squad it obeys, or its race's <c>AI Goals</c> hold the type in the hour's window. False without a
    /// mind or a squad blackboard. A player-faction mind (<see cref="AiMind.PlayerSide"/>) weighs a type of its own lists that is on the chooser's
    /// rungs or of a code mod's type (<see cref="OnRungs"/>), its autonomous squad's package list (<see cref="PlayerSideRoles"/>) and, obeying, its
    /// master's Slave list (<see cref="ObeyedRoles"/>). For code mods (docs/modding.md "Chooser goals and jobs"): whether a goal of theirs is still
    /// weighed for a character they act it out for (unlike <see cref="ListsGoal"/>, the hour's window counts). Serial phases, or the character's own
    /// partition.
    /// </summary>
    public static bool WeighsGoal(World world, int slot, TaskType type)
    {
        if (world.Characters.Cold(slot) is { Ai: { PlayerSide: true } side } player) return PlayerSideWeighs(world, slot, player, side, type);
        if (world.Characters.Cold(slot) is not { Ai: { Squad: var squad, Player: false } mind } cold) return false;

        if (squad.Ai is not { } board) return false;

        int hour = world.Hour;

        var roles = ObeyedRoles(world, squad, cold) ?? PackageRoles(world, squad, board, world.Characters.IdOf(slot), cold);
        return Lists(roles, type, hour) || Lists(mind.RaceGoals, type, hour);
    }

    /// <summary>
    /// <see cref="WeighsGoal"/> for a player-faction mind: a type its master's Slave list holds while it obeys, its autonomous squad's package list
    /// for its role, or one on the chooser's rungs or of a code mod's type that its own lists hold, in the hour's window.
    /// </summary>
    static bool PlayerSideWeighs(World world, int slot, CharacterCold cold, AiMind mind, TaskType type)
    {
        int hour = world.Hour;
        if (Lists(ObeyedRoles(world, mind.Squad, cold), type, hour)) return true;
        if (Lists(PlayerSideRoles(world, mind.Squad, world.Characters.IdOf(slot), cold), type, hour)) return true;

        return world.SystemOf<AiSystem>()?.OnRungs(type) == true && Lists(mind.RaceGoals, type, hour);
    }

    /// <summary>
    /// Evaluates <see cref="WeighsGoal"/> for every type in <paramref name="types"/> (up to 32) in a single pass over the character's role and race
    /// lists, returning a bitmask with bit <c>i</c> set when <paramref name="types"/>[i] is weighed in the current hour.
    /// </summary>
    internal static uint WeighsMask(World world, int slot, ReadOnlySpan<TaskType> types)
    {
        int hour = world.Hour;
        if (world.Characters.Cold(slot) is { Ai: { PlayerSide: true } side } player)
        {
            uint mask = MarkTypes(ObeyedRoles(world, side.Squad, player), types, hour);
            mask |= MarkTypes(PlayerSideRoles(world, side.Squad, world.Characters.IdOf(slot), player), types, hour);
            if (side.RaceGoals.Count > 0 && world.SystemOf<AiSystem>() is { } ai)
            {
                uint race = MarkTypes(side.RaceGoals, types, hour);
                for (int b = 0; race != 0 && b < types.Length; b++)
                {
                    uint bit = 1u << b;
                    if ((race & bit) != 0 && ai.OnRungs(types[b])) mask |= bit;
                }
            }

            return mask;
        }

        if (world.Characters.Cold(slot) is not { Ai: { Squad: var squad, Player: false } mind } cold || squad.Ai is not { } board)
            return 0;

        var roles = ObeyedRoles(world, squad, cold) ?? PackageRoles(world, squad, board, world.Characters.IdOf(slot), cold);
        return MarkTypes(roles, types, hour) | MarkTypes(mind.RaceGoals, types, hour);
    }

    /// <summary>
    /// Sets bit <c>i</c> for every <paramref name="types"/>[i] present in <paramref name="goals"/> during <paramref name="hour"/>.
    /// </summary>
    static uint MarkTypes(IReadOnlyList<AiGoal>? goals, ReadOnlySpan<TaskType> types, int hour)
    {
        if (goals is null || goals.Count == 0) return 0;

        uint mask = 0;
        for (int k = 0; k < goals.Count; k++)
        {
            var g = goals[k];
            var type = g.Task.Type;
            int index = types.IndexOf(type);
            if (index >= 0 && (mask & (1u << index)) == 0 && g.InWindow(hour)) mask |= 1u << index;
        }

        return mask;
    }

    /// <summary>
    /// Whether <paramref name="goals"/> hold <paramref name="type"/> in <paramref name="hour"/>'s window.
    /// </summary>
    static bool Lists(IReadOnlyList<AiGoal>? goals, TaskType type, int hour)
    {
        if (goals is null) return false;

        for (int k = 0; k < goals.Count; k++)
        {
            if (goals[k].Task.Type == type && goals[k].InWindow(hour)) return true;
        }

        return false;
    }

    #endregion

    #region Choosing a goal

    /// <summary>
    /// The factor on the followed character's <c>followMe</c> in the following desire (<c>DAT_14167e8d8</c>, <see cref="FollowDesire"/>).
    /// </summary>
    const float FollowShare = 0.5f;

    /// <summary>
    /// The current committed goal's floor while its commitment lasts and its cap after (<c>DAT_141696c90</c>, <c>DAT_141696c74</c>).
    /// </summary>
    const float CommitFloor = 0.4f, CommitCap = 0.05f;

    /// <summary>
    /// 253's desire ramp (<c>FUN_140597900</c>, <b>Verified</b>): 0 within <see cref="EscapeNear"/> x f of the followed character, 1 from
    /// <see cref="EscapeFar"/> x f (<c>DAT_1416b3ac8</c>, <c>DAT_1416abee4</c>).
    /// </summary>
    const float EscapeNear = 70, EscapeFar = 200;

    /// <summary>
    /// The followed mover runs (<c>FUN_14065ee70</c>, <b>Verified</b>) above this share of its top speed (<c>DAT_141696c84</c>), heading for a
    /// destination over <see cref="EscapeAhead"/> from the follower (squared 2500, <c>DAT_1416aef20</c>) and over <see cref="EscapeAway"/> times
    /// farther (squared, <c>DAT_1416b3bf0</c>) than the mover itself is.
    /// </summary>
    const float EscapeRunShare = 0.85f, EscapeAhead = 50, EscapeAway = 1.2f;

    /// <summary>
    /// The kept plan a walk's new plan is checked against (<see cref="FollowWalk"/>), one per worker thread: <see cref="PlanScratch"/> holds the
    /// plan the think keeps over its ladder meanwhile.
    /// </summary>
    [ThreadStatic] static List<PlanStep>? s_walkScratch;

    /// <summary>
    /// The plan step before the choice (<see cref="PlanSteps"/>): the current goal's running step ends by its own tests and the next starts; with no
    /// step left the goal goes, committed or not (the original keeps a committed goal over the next update only for a choice limited to the tiers
    /// above it, then clears it, <c>FUN_14050d7d0</c>, <c>FUN_140511130</c>; one think here does both), so the choice that follows plans afresh. A
    /// walk or a stand is first aimed where the act-out goes (<see cref="FollowsWalk"/>).
    /// </summary>
    internal void EndStep(World world, int slot, CharacterId id, AiMind mind, Squad squad, Blackboard board, PlanContext plans, int hour)
    {
        if (mind.Goal is not { } current || !PlanContext.Stepped(current)) return;
        if (Displaced(world, slot, mind)
            || current.Task.Type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
                or TaskType.StandAtGuardNodeHometownOutside
            && (mind.HomeGuardPostLost || NodeGoalFindsNothing(mind, board, current.Task.Type)))
        {
            mind.HomeGuardPostLost = false;
            mind.Plan.Clear();
            mind.Goal = null;
            return;
        }

        if (FollowsWalk(mind)) FollowWalk(world, slot, id, mind, squad, board, plans, current);
        if (!PlanSteps.Run(world, slot, mind, plans, current, hour)) mind.Goal = null;
    }

    /// <summary>
    /// The kept plan of a walk made again (<see cref="FollowsWalk"/>): a plan whose running step is now another (the walk no longer needed) starts
    /// that step, rolling the task's timer as the original's next task start does (<see cref="StartTask"/>). A new plan that would turn a running
    /// walk back home (<see cref="TurnsBackHome"/>) is dropped and the walk goes on: the original never makes a running plan again
    /// (<see cref="Kept"/>), so a walk that leaves its home's reach on the way to its spot is not turned round. <b>Observed</b> headless on #2182's
    /// save: a squatter's walk round its ruin to its stool left the reach, 43 Staying home planned 19 Going home, whose walk back in planned the
    /// stool again, and it paced between the two.
    /// </summary>
    void FollowWalk(World world, int slot, CharacterId id, AiMind mind, Squad squad, Blackboard board, PlanContext plans, AiGoal current)
    {
        var type = current.Task.Type;
        var before = mind.Step;
        var kept = s_walkScratch ??= [];
        kept.Clear();
        kept.AddRange(mind.Plan);

        float desire = Desire(world, TaskBehaviours.Of(type), type, TaskProfiles.Of(type), squad, board, mind, id, current.Task.Target);
        plans.TryPlan(current, desire, current: true);
        if (mind.Walking && TurnsBackHome(kept, mind.Plan))
        {
            mind.Plan.Clear();
            mind.Plan.AddRange(kept);
            return;
        }

        if (mind.Step != before) StartTask(world, slot, mind);
    }

    /// <summary>
    /// Whether a walk's plan made again (<see cref="FollowWalk"/>) puts 19 Going home after its walk where the <paramref name="kept"/> one walks
    /// elsewhere. A walk given up (no longer under way) is planned again freely, as is one whose spot moved or that is no longer needed.
    /// </summary>
    static bool TurnsBackHome(List<PlanStep> kept, List<PlanStep> made) =>
        kept.Count > 1 && IsWalk(kept[0].Type) && kept[1].Type != TaskType.GoHomebuilding
        && made.Count > 1 && IsWalk(made[0].Type) && made[1].Type == TaskType.GoHomebuilding;

    /// <summary>
    /// Whether a plan step is a walk: 1 Moving or 67 Running.
    /// </summary>
    static bool IsWalk(TaskType step) => step is TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast;

    /// <summary>
    /// Whether the task running now is an engine reaction's or an NPC engine start's (<see cref="TaskFinished.EngineRow"/>) and not a step of the
    /// current planned goal's plan, started since that goal was taken up (<see cref="AiMind.GoalTick"/>: an engine stand the act-out keeps, as its
    /// task is the same, is not news): in the original that task is its own goal's or job's, so the goal Meitou keeps is no longer the current one
    /// (no continuity) and its plan is over.
    /// </summary>
    static bool Displaced(World world, int slot, AiMind mind)
    {
        if (mind.Goal is not { } current || !PlanContext.Stepped(current)) return false;
        if (world.Characters.Cold(slot)?.Running is not { Tick: var since } || since < mind.GoalTick) return false;
        if (TaskFinished.EngineRow(world, slot) is not { } row || row == current.Task.Type) return false;

        foreach (var step in mind.Plan)
            if (step.Type == row) return false;
        return true;
    }

    /// <summary>
    /// The pick's keep (<c>FUN_140510650</c>, <b>Verified</b>): a candidate that is the current goal (<c>FUN_140506c00</c>: same type and target)
    /// while a step of its plan runs is taken as it is, its plan not made again.
    /// </summary>
    internal static bool Kept(AiMind mind, AiGoal candidate) =>
        mind.Goal is { } current && current.Task.Type == candidate.Task.Type && current.Task.Target == candidate.Task.Target
        && mind.Plan.Count > 0 && PlanContext.Stepped(current);

    /// <summary>
    /// Whether the kept plan runs a walk, or the stand at a node it walked to (51): such a plan is made again (engine choice): Meitou has no walk or stand
    /// task of the plan's own, the goal's act-out walks to its spot and stands there (<see cref="ActOut"/>), and the spots it picks move with the
    /// package cadence's claims (seats, turrets, town posts) and the guard's visitor spot, so the walk follows where the act-out goes; a failed plan
    /// keeps the one it has. Once another step runs, the plan is kept as it is.
    /// </summary>
    static bool FollowsWalk(AiMind mind) => IsWalk(mind.Step) || mind.Step == TaskType.StandAtNode;

    /// <summary>
    /// A candidate goal's score: its desire times its weight and its crowd factor (<see cref="TaskProfile.Crowd"/> per member already on it), the
    /// running goal's continuity, a committed goal's floor or ceiling, and the continuity again below 1 while its running task is not finished.
    /// </summary>
    internal float Score(World world, AiGoal g, TaskProfile profile, float desire, Squad squad, Blackboard board, AiMind mind, CharacterId id)
    {
        float score = FreshScore(g, profile, desire, squad, board, id);
        if (IsCurrent(world, g, mind, id.Slot))
        {
            score *= Settings.Continuity;

            // A goal it committed to holds at least 0.4 until the commitment runs out, whatever its desire, then at most 0.05 (FUN_14050df10,
            // Verified: DAT_141696c90, DAT_141696c74).
            if (profile.Commits) score = world.GameHours < mind.CommitUntil ? MathF.Max(score, CommitFloor) : MathF.Min(score, CommitCap);

            // While the running task's class says it is not finished (its slot 4, TaskFinished), a score below 1 is raised once more
            // (FUN_14050df10, Verified).
            if (score < 1 && TaskFinished.Unfinished(world, id.Slot, mind.Step)) score *= Settings.Continuity;
            score = HeldScore(world, g.Task.Type, mind, id, score);
        }

        return score;
    }

    /// <summary>
    /// A goal's score while it is not the current one: its desire times its weight and its crowd factor. The first part of <see cref="Score"/>.
    /// </summary>
    static float FreshScore(AiGoal g, TaskProfile profile, float desire, Squad squad, Blackboard board, CharacterId id)
    {
        int crowd = profile.Crowd == 1 ? 0
            : board.CrowdOf(g.Task.Type, TaskDataTable.Of(g.Task.Type)?.Is(TaskDataFlags.NeedsTarget) ?? false,
                CrowdTarget(g.Task.Target, squad, board, id), id);
        return desire * g.Weight * (crowd > 0 ? StrictMathF.Pow(profile.Crowd, crowd) : 1);
    }

    /// <summary>
    /// What goal <paramref name="g"/> would score if it were taken up anew with the game's desire <paramref name="desire"/>: that desire after the
    /// code mods' filters, times weight and crowd, and neither the current goal's raise nor its held score. 0 or less: not wanted.
    /// </summary>
    internal static float ScoreAnew(World world, AiGoal g, float desire, Squad squad, Blackboard board, CharacterId id)
    {
        var filters = world.Decisions.DesireFilters;
        if (filters.Active) desire = filters.Pass(world, id, g.Task.Type, GoalDesireKind.Goal, desire);
        return desire <= 0 ? 0 : FreshScore(g, TaskProfiles.Of(g.Task.Type), desire, squad, board, id);
    }

    /// <summary>
    /// The current goal's score after the desire filters' held-score asks (<see cref="GoalDesireKind.HeldScore"/>), kept on the mind for its next
    /// think; as it is without a filter. The think's own partition.
    /// </summary>
    static float HeldScore(World world, TaskType type, AiMind mind, CharacterId id, float score)
    {
        var filters = world.Decisions.DesireFilters;
        if (!filters.Active) return score;

        float held = mind.HeldScore.Type == type ? mind.HeldScore.Score : float.NaN;
        score = filters.Pass(world, id, type, GoalDesireKind.HeldScore, score, held: held);
        mind.HeldScore = (type, score);
        return score;
    }

    /// <summary>
    /// Whether <paramref name="g"/> is the current goal for the scorer: the mind's goal, the same type and target, not displaced by an engine task
    /// (<see cref="Displaced"/>).
    /// </summary>
    static bool IsCurrent(World world, AiGoal g, AiMind mind, int slot) =>
        mind.Goal is { } current && current.Task.Type == g.Task.Type && current.Task.Target == g.Task.Target && !Displaced(world, slot, mind);

    /// <summary>
    /// Whether the scorer's commitment floor holds <paramref name="g"/> above 0 (<see cref="Score"/>): it is the current goal, commits and its
    /// commitment has not run out, so a desire of 0 still scores <see cref="CommitFloor"/> (<c>FUN_14050df10</c>, <b>Verified</b>).
    /// </summary>
    internal static bool HeldByCommitment(World world, AiGoal g, TaskProfile profile, AiMind mind, int slot) =>
        profile.Commits && world.GameHours < mind.CommitUntil && IsCurrent(world, g, mind, slot);

    /// <summary>
    /// The character a goal is aimed at, as its <c>TaskInfo</c> entry holds it (<c>FUN_140269e90</c> copies the goal's target hand): the member
    /// itself for SELF, the leader for LEADER, the contract's mission target for SQUAD_MISSION; none for the rest (SPECIFIC and HOME_GATE are the
    /// same for every member of the squad here).
    /// </summary>
    internal static CharacterId CrowdTarget(TaskTargetType targeting, Squad squad, Blackboard board, CharacterId who) => targeting switch
    {
        TaskTargetType.Self => who,
        TaskTargetType.Leader => squad.Leader,
        TaskTargetType.SquadMission => board.MissionTarget,
        _ => CharacterId.None,
    };

    /// <summary>
    /// How much the character wants a goal: its type's desire (<see cref="TaskProfiles"/>; a type with a desire function of its own, 1), times what
    /// the goal's target finder found (docs/game/ai-tasks.md "Town goals", Observed: 0 when it found nothing). Going home is 0.5 while away from the
    /// home town and 0 in it (docs/game/perception.md 7.2, Observed); a goal the AI cannot act out is 0, but an engine-acted
    /// one's, a code mod's among them (<see cref="DutyDesire"/>).
    /// </summary>
    internal float Desire(World world, AiBehaviour behaviour, TaskType type, TaskProfile profile, Squad squad, Blackboard board, AiMind mind,
        CharacterId self, TaskTargetType targeting)
    {
        float desire = GameDesire(world, behaviour, type, profile, squad, board, mind, self, targeting, out bool found);
        var filters = world.Decisions.DesireFilters;
        if (!found || !filters.Active) return desire;

        return filters.Pass(world, self, type, GoalDesireKind.Goal, desire);
    }

    /// <summary>
    /// <see cref="Desire"/> as the game weighs it, before the code mods' desire filters; <paramref name="found"/> false for a bed goal whose bed
    /// search found no bed (no filter is asked: it has nothing to act on).
    /// </summary>
    float GameDesire(World world, AiBehaviour behaviour, TaskType type, TaskProfile profile, Squad squad, Blackboard board, AiMind mind,
        CharacterId self, TaskTargetType targeting, out bool found)
    {
        found = true;
        if (behaviour == AiBehaviour.None)
        {
            return _duties is not null && _duties.Has(type) ? DutyDesire(_duties, world, type, squad, mind, self, targeting) : 0;
        }

        // Going to bed: the bed search is its target finder, whose factor is 0 when it finds no bed (FUN_1408cfe00, Verified), so the goal is not
        // wanted.
        if (type is TaskType.GoHomeAndGoToBed or TaskType.GoHomeAndGoToBedSecure && !HasBed(world, board, mind, self.Slot))
        {
            found = false;
            return 0;
        }

        float desire = profile.Desire switch
        {
            TaskProfiles.Random => RandomDesire(world, self, type),
            TaskProfiles.Special => 1,
            var d => d,
        };
        return desire * FinderFactor(world, behaviour, type, squad, board, mind, self, targeting);
    }

    /// <summary>
    /// AI slot 48's desire (<c>FUN_1406415e0</c>, <b>Verified</b>): 0.01 + 0.4 x a fresh roll, drawn per character, tick and row.
    /// </summary>
    internal static float RandomDesire(World world, CharacterId self, TaskType type) =>
        0.01f + 0.4f * Rng.Float(Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, SeedSalts.AiDesire ^ (ulong)world.Tick << 9 ^ (ulong)type));

    /// <summary>
    /// An engine-acted goal's desire (<see cref="DutyGoals.Desire"/>: the registering system's desire times its finder's factor, or a
    /// code mod's; the type's default profile adds no commitment and no crowding); 0 for a type whose start the system refused, until its
    /// back-off ends. A player-faction mind (<see cref="AiMind.PlayerSide"/>) weighs the goals its
    /// tiers score: its autonomous squad's package roles, its own lists' only on the rungs or of a code mod's type (<see cref="OnRungs"/>).
    /// </summary>
    static float DutyDesire(DutyGoals goals, World world, TaskType type, Squad squad, AiMind mind, CharacterId self, TaskTargetType targeting) =>
        mind.BackedOff(type, world.Tick)
            ? 0
            : goals.Desire(world, new DutyAsk(self.Slot, self, squad, type, targeting, type, default));

    /// <summary>
    /// What a goal's target finder found, by its behaviour (0 when it found nothing, or when the goal is not wanted now): the factor on its type's
    /// desire (<see cref="Desire"/>).
    /// </summary>
    float FinderFactor(World world, AiBehaviour behaviour, TaskType type, Squad squad, Blackboard board, AiMind mind, CharacterId self,
        TaskTargetType targeting)
    {
        return behaviour switch
        {
            AiBehaviour.Follow => FollowFactor(world, squad, board, self, targeting, type),
            // Going to bed and sleeping on the ground have row 98's desire (AI slot 30): the registry gives rows 98, 153, 175, 239 and 261 the same
            // desire (FUN_140319a60, Verified); 153's and 239's bed finder (FUN_1408cfe00) gives 1 with a bed, the gate above 0 without.
            AiBehaviour.Sleep => SleepingDesire(world, board, self.Slot),
            AiBehaviour.GoHome => AtHomeTown(world, squad, board, self) ? 0 : GoHomeDesire(world, self),
            // Static guard's finder (FUN_14099edd0, Verified; 38 and 268 both register it, 268 with the indoors flag; 157 has its own, FUN_14099f1a0)
            // returns 0.5 on its normal exit; only its visitor branch (the guard post nearest a neutral stranger in the home) returns 1.
            // Staying home needs a free piece of the home's staying furniture claimed for this member (TownPlaceClaims.ClaimSeats): without one,
            // returning 1 sends seatless squadmates to clump idle on the hut origin instead of letting them fall through to wandering or patrolling
            // (#2498).
            AiBehaviour.Post when type == TaskType.StayInHome =>
                board.StaySeatClaims.Contains(self.Slot) && !mind.SeatUnreachable ? 1 : 0,
            AiBehaviour.Post when type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly =>
                GuardFactor(world, self, board, mind),
            // A turret is only wanted by a member that found one (the nearest unused one to it in <see cref="TownPlaceClaims.ClaimTurrets"/>):
            // the finder's factor times the desire of AI slot 35.
            AiBehaviour.Turret => board.TurretClaims.ContainsKey(self.Slot)
                ? board.TurretFactors.GetValueOrDefault(self.Slot, 1) * TurretDesire(world, self.Slot) : 0,
            AiBehaviour.TownNode => WanderDesire(world, board, world.Characters.Previous[self.Slot].Position),
            // Row 36 has no finder: its update strolls round the squad's town, or where the character stands without one (Task_PatrolTown,
            // docs/game/ai-tasks.md).
            AiBehaviour.PatrolTown => 1,
            // Shopping is wanted while its list has something left to buy today (FUN_140999620), and there is a shop to go to.
            // The finder's factor follows its pick: 1 for a shop, 0.4 for any other public building, 0 when it finds none (FUN_1409997f0).
            AiBehaviour.Shop => ShopDesire(world, self, mind, board.Town),
            // A worker needs a mine, bench or refinery in its town (the finders return 0 without one).
            AiBehaviour.Work => WorkWanted(world, self, mind, WorkTownOf(mind), type) ? 1 : 0,
            // Relaxing needs a free seat of the package's bar, sitting around a free chair of the home (claimed in
            // <see cref="TownPlaceClaims.ClaimSeats"/>); the original's finder returns 0 without one (FUN_1408caf00).
            AiBehaviour.Relax => board.BarTable >= 0 && board.SeatClaims.ContainsKey(self.Slot) && !mind.SeatUnreachable ? 1 : 0,
            // Reigning (255): AI slot 67 (FUN_140597c20, Verified), 1 only for the leader of the character's squad, else 0.
            AiBehaviour.Sit when type == TaskType.SitOnThrone && squad.Leader != self => 0,
            AiBehaviour.Sit => board.SitClaims.ContainsKey(self.Slot) && !mind.SeatUnreachable ? 1 : 0,
            AiBehaviour.ToTown => TownAt(world.Characters.Previous[self.Slot].Position) >= 0 ? 0 : 1,
            // 215 under a war package: AI slot 57, the constant 1 (FUN_140319a60, Verified); its list A ends it (the planner's 131).
            AiBehaviour.Travel when type == TaskType.TravelToTargetPackage && MissionFormation.Runs(board, PlatoonOf(world, squad)) => 1,
            // 39 (AI slot 19), 53 and 130 (slot 57): the constant 1 and no finder (FUN_140319a60, Verified); their plans decide (states 32, 36, 94).
            AiBehaviour.Travel when type != TaskType.TravelToTargetPackage => 1,
            // 215 elsewhere: to the package's mission town while not in it.
            AiBehaviour.Travel => board.RefugeeTarget >= 0 ? 1
                : board.Destination.IsNone || CurrentTown(world, world.Characters.Previous[self.Slot].Position) == board.Destination ? 0 : 1,
            // Only while an alarm of its town is in reach (the row's done state !ALARMS_IN_THE_VICINITY).
            AiBehaviour.Investigate => AlarmOf(world, self.Slot, type) is null ? 0 : 1,
            // Crouching is wanted always (it holds the pose while it runs); standing up (its effects !24 !25 !26) only while crouched, times its
            // desire FUN_140317bd0 (1 while it can get up, RowDesires.CanGetUp).
            AiBehaviour.Crouch => type == TaskType.Crouch ? 1 : StandUpDesire(world.Characters.Cold(self.Slot)),
            AiBehaviour.Assault => AssaultDesire(world, type, board, self, targeting),
            // Self preservation: the threat level (AI slot 17); Running away: row 35's own (AI slot 55), a goal of the packages that list it.
            AiBehaviour.SelfPreserve => SelfPreservationDesire(world, self.Slot, mind),
            AiBehaviour.Flee => mind.PlayerSide ? PlayerSideRunDesire(world, self.Slot)
                : world.Characters.Cold(self.Slot) is { } runner ? SelfPreservation.RunDesire(runner, SelfPreservation.Walled(world, self.Slot)) : 0,
            // A combat goal: its own desire's zeros and factors, times its finder's factor (an attack goal's 1 with a target, a protect goal's fight
            // threat; AiSystem.Fights.cs).
            AiBehaviour.Fight => FightDesire(world, self.Slot, type, mind.Squad, board, targeting) is var want and > 0
                ? want * FightFactor(world, self.Slot, type, mind, board, targeting)
                : 0,
            // The Medic goal: its desire while the serial sweep's finder has a patient. The finder counts as 1 whatever the patient's need (Verified
            // live, docs/game/ai-tasks.md "Medic jobs"): the need only picks the patient.
            AiBehaviour.Medic => mind.MedicScore > 0 && world.Characters.IsAlive(mind.MedicPatient) ? MedicDesire(world, self.Slot) : 0,
            // Fixing Legs (269) has no finder: its own desire (FUN_1409983b0); the planner tests its list B (kit, arm, water, threat, weapon).
            AiBehaviour.HealLegs => HealLegsDesire(world, self.Slot),
            _ => 1,
        };
    }

    /// <summary>
    /// 28 Standing as a goal: wanted only while crouched, at its desire (<c>FUN_140317bd0</c>, <b>Verified</b>: 1.0 while it can get up,
    /// <see cref="RowDesires.CanGetUp"/>).
    /// </summary>
    static float StandUpDesire(CharacterCold? cold) => cold is { Crouched: true } && RowDesires.CanGetUp(cold) ? 1 : 0;

    /// <summary>
    /// The assault goals 101 and 248: the finder's factor, 1 while a member of the mission target's squad passes its tests (<c>FUN_140793eb0</c>),
    /// else 0; 248's times its desire, AI slot 32 (<c>FUN_140598a40</c>, <b>Verified</b>: 0 while it stands in no town and has an ownership town,
    /// <see cref="Crime.ArrestGoals.ArrestsHere"/>), 101's being slot 19's 1.0.
    /// </summary>
    float AssaultDesire(World world, TaskType type, Blackboard board, CharacterId self, TaskTargetType targeting)
    {
        if (targeting != TaskTargetType.SquadMission || AssaultTargetFor(world, self.Slot, board).IsNone) return 0;
        if (type != TaskType.DefeatSquadLimitChaseRange) return 1;

        return world.Characters.Cold(self.Slot) is { } cold && Crime.ArrestGoals.ArrestsHere(world, self.Slot, cold) ? 1 : 0;
    }

    /// <summary>
    /// The Medic goal's desire (<c>FUN_140998410</c>, <b>Verified</b> by disassembly): 0.01 while the medic's senses hold a threat towards it (AI
    /// <c>+0xb0</c>), else 0.05 while they count an enemy (<c>+0xbc</c>, <c>numEnemies</c>), else 0.1 while it carries someone, else 1. Its own
    /// senses, not its squad's fights.
    /// </summary>
    internal static float MedicDesire(World world, int slot)
    {
        if (Bodies.CharacterFacts.Senses(world, slot) is { } senses)
        {
            if (senses.ThreatToMe > 0) return 0.01f;
            if (senses.Enemies > 0) return 0.05f;
        }

        return world.Characters.Cold(slot) is { Carrying.IsNone: false } ? 0.1f : 1;
    }

    /// <summary>
    /// Following's desire (AI slot 15, <c>FUN_1405a33f0</c>, <b>Verified</b>; rows 31, 40, 44, 141 and 289 register it): 0.5 times the followed
    /// character's <c>followMe</c> (<see cref="FollowMe"/>, as stamped this tick), so a member follows a patrolling or travelling leader (1) at 0.5
    /// and one standing about or asleep (0.1) at 0.05. Other follow rows want 1.
    /// </summary>
    internal float FollowDesire(TaskType type, CharacterId target) =>
        type is TaskType.StayCloseToTarget or TaskType.GetNearTo or TaskType.FollowPlayerOrder or TaskType.FollowSquadleader or TaskType.Unnamed289
            ? FollowShare * _followMe.Of(target.Slot)
            : 1;

    /// <summary>
    /// <see cref="FollowDesire"/> of a row on the way, whose target may not resolve: 1.0 then (<c>FUN_1405a33f0</c>, <b>Verified</b>).
    /// </summary>
    internal float FollowDesireOf(World world, TaskType type, CharacterId target) =>
        world.Characters.IsAlive(target) ? FollowDesire(type, target) : 1;

    /// <summary>
    /// Following needs a living target other than self: the contract's mission target, else the slave owner or squad leader, as movement resolves
    /// it. A slave that leads its own squad can therefore follow its master.
    /// </summary>
    float FollowFactor(World world, Squad squad, Blackboard board, CharacterId self, TaskTargetType targeting, TaskType type)
    {
        var cold = world.Characters.Cold(self.Slot)!;
        var target = targeting == TaskTargetType.SquadMission
            ? board.MissionTarget
            : Kidnap.ObedientSlave.OwnerOf(world, cold) ?? PopulationSystem.ActingLeaderOf(world, squad);
        if (target.IsNone || target == self || !world.Characters.IsAlive(target)) return 0;

        return type == TaskType.FollowUrgentEscape ? EscapeDesire(world, self.Slot, target.Slot) : FollowDesire(type, target);
    }

    /// <summary>
    /// 253 Following (urgent escape)'s desire (AI slot 16, <c>FUN_140597900</c>, <b>Verified</b>): the follower's distance d to the followed
    /// character on the ramp (d - 70 f) / (130 f), clamped to [0, 1], where f is 1 while the followed character runs away from the follower
    /// (<see cref="RunsAway"/>) and 2 otherwise: a runner is kept within 70 to 200, anyone else within 140 to 400. Reads the last tick's state.
    /// </summary>
    static float EscapeDesire(World world, int slot, int followed)
    {
        var prev = world.Characters.Previous;
        float f = RunsAway(prev[followed], Flat(prev[slot].Position)) ? 1 : 2;
        float d = Vector3.Distance(prev[slot].Position, prev[followed].Position);
        return Math.Clamp((d - EscapeNear * f) / ((EscapeFar - EscapeNear) * f), 0, 1);
    }

    /// <summary>
    /// The followed mover's escape test (<c>FUN_14065ee70</c>, <b>Verified</b>): its current speed (CharMovement <c>+0xb8</c>, the velocity) above
    /// 0.85 of its top speed (<c>+0xb4</c>, <see cref="CharacterHot.MaxSpeed"/>), its destination (<c>+0xdc</c>, <see cref="CharacterHot.Goal"/>)
    /// over 50 from the follower and, squared, over 1.2 times the mover's own squared distance to it. Engine reading: flat distances, the
    /// destination having no height here.
    /// </summary>
    static bool RunsAway(in CharacterHot mover, Vector2 from)
    {
        float speed = new Vector2(mover.Velocity.X, mover.Velocity.Z).Length();
        if (speed <= mover.MaxSpeed * EscapeRunShare) return false;

        float toGoal = Vector2.DistanceSquared(from, mover.Goal);
        float toMover = Vector2.DistanceSquared(from, Flat(mover.Position));
        return toGoal > EscapeAhead * EscapeAhead && toGoal > EscapeAway * toMover;
    }

    /// <summary>
    /// Going home while away (AI slot 56, <c>FUN_1405a3710</c>, Verified): 0.5, but 0.01 for a slave (state 1) that is not with the player
    /// (<c>FUN_140856bc0</c>, <see cref="Player.PlayerRoster.WithHuman"/>).
    /// </summary>
    internal static float GoHomeDesire(World world, CharacterId self)
    {
        // 0 shut in behind a locked gate of town walls (FUN_1402eb070 to code 0 is 3, Verified).
        if (world.SystemOf<Locks.LockSystem>() is { } walls && walls.WallsLocked(world, world.Characters.Previous[self.Slot].Position)) return 0;
        if (world.Characters.Cold(self.Slot) is not { SlaveState: 1 } c) return 0.5f;
        bool withPlayer = world.Players.WithHuman(world, c) || world.Players.Of(c.SlaveOwner) is not null;
        return withPlayer ? 0.5f : 0.01f;
    }

    /// <summary>
    /// Whether a character is in its squad's home town: a placed home by the character's status town
    /// (<see cref="HeldStatusTown(PopulationData, World, CharacterCold, Vector3)"/>), never by the home's radius: a character that leaves a player
    /// town keeps that town out to 1.5 x its radius, and where the home's radius reaches into it, hired mercenaries stopped at the home's edge,
    /// neither on the way home nor in their bar (#3553). An outpost as home goes by its radius (engine choice: a placed town's radius hides an
    /// outpost inside it as status town). False wherever it stands for a <see cref="Homeless"/> squad; true when the character is not alive, or its
    /// home town is not placed here (a nest's).
    /// </summary>
    internal bool AtHomeTown(World world, Squad squad, Blackboard board, CharacterId self)
    {
        if (!world.Characters.IsAlive(self)) return true;

        // FUN_1405a3710 wants the way home when the status town is none or not the Ownerships home town (+0x30): with no home town, everywhere.
        if (Homeless(world, squad, board)) return false;
        if (HomePlace(world, board) is not { } town) return true;
        var at = world.Characters.Previous[self.Slot].Position;
        if (town.Town.Site >= 0) return HeldStatusTown(data, world, world.Characters.Cold(self.Slot)!, at) == town.Town;

        var p = Flat(at);
        return Vector2.DistanceSquared(p, town.Centre) <= town.Radius * town.Radius;
    }

    /// <summary>
    /// Whether an NPC squad has no Ownerships home town (<see cref="SquadTown.Home"/>: no site, outpost or nest), as the squad a slave bought free
    /// or a character split off by dialogue leads: the split's new platoon (<c>FUN_1405ce4e0</c> -> <c>FUN_1407f4420</c>) is made with no save
    /// record and its Ownerships constructor (<c>FUN_1407cb9d0</c>) writes +0x30 null (<b>Verified</b>). The player's squads are left out.
    /// </summary>
    static bool Homeless(World world, Squad squad, Blackboard board) =>
        !world.Players.IsPlayed(squad.Faction) && SquadTown.Home(world, squad, board).IsNone;

    /// <summary>
    /// Where the squad's home town (<see cref="Blackboard.HomeTown"/>: its site, or the outpost an autonomous squad's player-built home stands in)
    /// stands; null without one.
    /// </summary>
    PlacedTown? HomePlace(World world, Blackboard board) => TownPlace(data, world, board.HomeTown);

    #endregion

    #region Town places and targets

    /// <summary>
    /// The towns' places for the AI's squads (<see cref="TownPlaces"/>), by town site; rebuilt on the package cadence.
    /// </summary>
    readonly TownPlaceIndex _townPlaces = new(data);

    /// <summary>
    /// The desire and the target ask on every worker: one scratch list each.
    /// </summary>
    [ThreadStatic] static List<TownBuilding>? s_sellingScratch;

    /// <summary>
    /// The sites a faction's town squads live in, for a homeless character's town search (<see cref="HousedSites"/>): one scratch set per worker.
    /// </summary>
    [ThreadStatic] static HashSet<int>? s_housedScratch;

    /// <summary>
    /// BuildingDesignation BD_BAR.
    /// </summary>
    internal const int DesignationBar = 3;

    /// <summary>
    /// BUILDING <c>node type</c> NODE_GENERAL.
    /// </summary>
    const int NodeGeneral = 1;

    /// <summary>
    /// The finder factor of a building the shopper picked (<c>FUN_1409997f0</c>, <b>Verified</b>): 1 for one with BF_SHOP furniture inside, 0.4 for
    /// any other public building.
    /// </summary>
    const float ShopNoCounterFactor = 0.4f;

    /// <summary>
    /// The nearest town whose <see cref="TownSite.Radius"/> holds a point (as the game's position lookup, <c>FUN_140928890</c>), -1 when none.
    /// </summary>
    internal int TownAt(Vector3 p)
    {
        var at = Flat(p);
        int best = -1;
        float bestD = float.MaxValue;
        for (int s = 0; s < data.Sites.Count; s++)
        {
            var site = data.Sites[s];
            float r = site.Radius, d = Vector2.DistanceSquared(at, Flat(site.Position));
            if (d <= r * r && d < bestD) (best, bestD) = (s, d);
        }

        return best;
    }

    /// <summary>
    /// The places of town <paramref name="site"/> (<see cref="TownPlaceIndex.Of"/>).
    /// </summary>
    TownPlaces Places(int site) => _townPlaces.Of(site);

    /// <summary>
    /// Whether a home spot is a general node (<see cref="NodeGeneral"/>).
    /// </summary>
    static bool IsGeneralNode(HomeSpot s) => s.NodeType == NodeGeneral;

    /// <summary>
    /// The character's roll of this tick for the target of a town goal of <paramref name="behaviour"/>.
    /// </summary>
    static ulong TargetRoll(World world, CharacterId self, AiBehaviour behaviour) =>
        Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, SeedSalts.AiTarget ^ (ulong)world.Tick << 8 ^ (ulong)behaviour);

    /// <summary>
    /// Where a town goal goes (docs/game/ai-tasks.md "Town goals"): wandering in town, a random general node of a random public building of the town
    /// in the walker's zone (<b>Verified</b>, <c>FUN_1409fc6c0</c>, <c>FUN_140999a60</c>: one without such a node gives no target), in an outpost
    /// the squad has as its town a public building there itself (<see cref="TownPlaceIndex.Of(CampaignTown)"/>); shopping, a
    /// random shop of the town that sells what its list wants, else a random public building (<see cref="ShopFor"/>), at a shop counter in it
    /// (<see cref="ShopVisit"/>); the wanderer, the nearest town that is no nest marker. Null when there is none.
    /// </summary>
    Vector3? TargetFor(World world, CharacterId self, AiBehaviour behaviour, CampaignTown town, AiMind mind)
    {
        ulong roll = TargetRoll(world, self, behaviour);
        switch (behaviour)
        {
            case AiBehaviour.TownNode:
                {
                    // Wandering: a random general node of the drawn building, none: no target and no redraw (FUN_140999a60, FUN_14038c2f0).
                    // A building the player built (an outpost's) has no nodes: the building itself, its origin on any floor, and not one the
                    // player has locked since the places were built (engine choice).
                    var b = PickFrom(Unlocked(world, _townPlaces.WanderIn(town, world.Characters.Previous[self.Slot].Position)), roll);
                    if (b is { RuntimeKey: not null }) return new Vector3(b.Position.X, float.NaN, b.Position.Z);

                    return b is null ? null : RandomNode(b, IsGeneralNode, roll);
                }
            case AiBehaviour.Shop:
                return ShopVisit(world, self, town.Site, mind)?.At;
            case AiBehaviour.ToTown:
                {
                    var at = Flat(world.Characters.Previous[self.Slot].Position);
                    int best = -1;
                    float bestD = float.MaxValue;
                    for (int s = 0; s < data.Sites.Count; s++)
                    {
                        // Every town type but a nest marker (the finder's type filter 10, FUN_140927f10: type 8 is taken only by a filter of exactly
                        // 8).
                        if (data.Sites[s].Town is { Type: TownType.NestMarker } or { Removed: true }) continue;
                        float d = Vector2.DistanceSquared(at, Flat(data.Sites[s].Position));
                        if (d < bestD) (best, bestD) = (s, d);
                    }

                    return best < 0 ? null : data.Sites[best].Position;
                }
        }

        return null;
    }

    /// <summary>
    /// A random spot of <paramref name="building"/> that <paramref name="accept"/>s, its position; null when it has none.
    /// </summary>
    static Vector3? RandomNode(TownBuilding building, Func<HomeSpot, bool> accept, ulong roll)
    {
        int nodes = 0;
        foreach (var s in building.Spots) if (accept(s)) nodes++;
        if (nodes == 0) return null;
        int pick = Rng.Int(Rng.Mix(roll), nodes);
        foreach (var s in building.Spots)
            if (accept(s) && pick-- == 0) return s.Position;
        return null;
    }

    /// <summary>
    /// A building of <paramref name="from"/> picked by <paramref name="roll"/> (uniform); null when the list is empty.
    /// </summary>
    static TownBuilding? PickFrom(IReadOnlyList<TownBuilding> from, ulong roll) => from.Count == 0 ? null : from[Rng.Int(roll, from.Count)];

    /// <summary>
    /// 37 Wandering town's desire: 1 while the squad's town has a building to wander to from <paramref name="at"/> (<see cref="Unlocked"/>) or
    /// one occupied, else 0.
    /// </summary>
    float WanderDesire(World world, Blackboard board, Vector3 at)
    {
        bool any = Unlocked(world, _townPlaces.WanderIn(board.HomeTown, at)).Count > 0 || OccupiedBuildings(world, board).Any();
        return any ? 1 : 0;
    }

    /// <summary>
    /// The buildings of <paramref name="from"/> a wanderer may still go to: a placed town's list as it is; from an outpost's (stand-ins of buildings
    /// the player built, <see cref="TownBuilding.RuntimeKey"/>) those whose doors the player has not all locked since the places were built
    /// (<see cref="TownPlaceIndex"/>; the AI-run squad keeps to the player's locks, <see cref="SquadAutonomy.KeepsPlayerLocks"/>).
    /// </summary>
    static IReadOnlyList<TownBuilding> Unlocked(World world, IReadOnlyList<TownBuilding> from)
    {
        if (from.Count == 0 || from[0].RuntimeKey is null) return from;

        return from.Where(b => !world.Fixtures.AllDoorsLocked(b.RuntimeKey!)).ToArray();
    }

    /// <summary>
    /// Whether <paramref name="target"/>, a wanderer's target in an outpost (a building the player built, walked to at its origin on any floor),
    /// is no longer offered: its building has left <paramref name="town"/>'s places (made private, locked or pulled down by the last refresh,
    /// <see cref="TownPlaceIndex"/>) or the player has locked all its doors since. The target is given up and drawn again, so no walk goes on to
    /// a locked door (engine choice; the squad keeps to the player's locks, <see cref="Unlocked"/>).
    /// </summary>
    bool NoLongerOffered(World world, CampaignTown town, Vector3 target)
    {
        if (town.PlayerTown <= 0 || !float.IsNaN(target.Y)) return false;

        foreach (var zone in _townPlaces.Of(town).Wander.Values)
            foreach (var b in zone)
            {
                if (b.Position.X == target.X && b.Position.Z == target.Z)
                    return world.Fixtures.AllDoorsLocked(b.RuntimeKey!);
            }

        return true;
    }

    /// <summary>
    /// The shop goal 118 goes to (<c>FUN_1409997f0</c>, <b>Verified</b>): a random shop of the town selling an item function of the first entry on
    /// the character's list that has one, the entries taken in order and those already bought skipped (<c>FUN_1409fc070</c>); none sells one: a
    /// random public building of the town (<c>FUN_1409fc1b0</c>, <see cref="TownPlaces.Public"/>; not only a shop). The random pick is made only when
    /// <paramref name="randomAllowed"/> (<see cref="RandomShopping"/>): in a town of the player's faction only a shop selling what the list wants is
    /// found (the list finder runs before that test, <c>FUN_1409997f0</c>, <b>Verified</b>). The goal's factor is <see cref="ShopFactor"/>.
    /// </summary>
    static TownBuilding? ShopFor(TownPlaces places, AiMind mind, ulong roll, bool randomAllowed)
    {
        var shops = places.Shops;
        var selling = s_sellingScratch ??= [];
        for (int k = 0; shops.Count > 0 && k < mind.Shopping.Count; k++)
        {
            int function = mind.Shopping.OpenFunction(k);
            if (function < 0) continue;
            selling.Clear();
            foreach (var shop in shops)
                if (places.Stock.TryGetValue(shop, out ulong mask) && ShoppingList.Stocks(mask, function)) selling.Add(shop);
            if (selling.Count > 0) return selling[Rng.Int(roll, selling.Count)];
        }

        return randomAllowed && places.Public.Count > 0 ? places.Public[Rng.Int(roll, places.Public.Count)] : null;
    }

    /// <summary>
    /// Goal 118's desire (<c>FUN_140999620</c>): 0 once nothing is left on the list today in the shopper's town (<see cref="ShopTown"/>), else the
    /// factor of the shop it would go to (<see cref="ShopFactor"/>; 0 with none).
    /// </summary>
    float ShopDesire(World world, CharacterId self, AiMind mind, int town)
    {
        var (places, key, random) = ShopTown(world, self.Slot, town);
        if (!mind.Shopping.Pending(ShoppingList.DayOf(world.GameHours), world.Hour, key)) return 0;

        return ShopFor(places, mind, TargetRoll(world, self, AiBehaviour.Shop), random) is { } picked ? ShopFactor(world, places, picked) : 0;
    }

    /// <summary>
    /// The town goal 118 shops in, with its places, its key in the shopping list (<see cref="ShoppingList.KeyOf"/>) and whether its random pick
    /// runs (<see cref="RandomShopping"/>). The original's goal takes the shopper's status town and finds nothing without one
    /// (<c>FUN_1409997f0</c> reads status <c>+0x88</c> and returns 0 when it is empty, <b>Verified</b>, disassembly;
    /// <see cref="CharacterCold.StatusTown"/>; a character that holds none has it worked out from where it stands, as the status pass does on
    /// entering a town, so one the pass has not reached yet shops too). So a shopper shops where it
    /// stands, never in a town it is away from: at an outpost's shops (<see cref="TownPlaceIndex.OutpostShops"/>) with no random pick (a town of
    /// the player's faction), in a placed town at that town's. A shopper of the player's faction (an autonomous squad) is left out: the original
    /// plans no goals for the player's squads, and its buying in an outpost would only move the player's goods between the player's own counter
    /// and character; Meitou keeps the squad's town <paramref name="town"/> for it.
    /// </summary>
    (TownPlaces Places, int Key, bool Random) ShopTown(World world, int slot, int town)
    {
        var cold = world.Characters.Cold(slot);
        if (cold is null || data.IsPlayerFaction(world, cold.Faction)) return (Places(town), town, RandomShopping(world, town));

        var status = HeldStatusTown(data, world, cold, world.Characters.Previous[slot].Position);
        if (status.PlayerTown > 0) return (_townPlaces.OutpostShops(status.PlayerTown), ShoppingList.KeyOf(status), false);
        if (status.Site >= 0) return (Places(status.Site), status.Site, RandomShopping(world, status.Site));

        return (TownPlaceIndex.None, -1, false);
    }

    /// <summary>
    /// Whether the random pick of goal 118 runs in <paramref name="town"/>: its finder <c>FUN_1409fc1b0</c> is called only when the faction of the
    /// shopper's town has no player flag (<c>+0x250</c> clear, <c>FUN_1409997f0</c>, <b>Verified</b>), i.e. the town is not the player's faction's.
    /// </summary>
    bool RandomShopping(World world, int town) =>
        !(data.FactionOfSite(town) is >= 0 and var owner
            && data.IsPlayerFaction(world, owner));

    #endregion

    #region Patrol

    /// <summary>
    /// The scatter of a patrol order with no town (<c>FUN_1405c6b30</c>, <c>DAT_1416f190c</c>) and the least scatter of any (<c>DAT_14168dcf4</c>).
    /// </summary>
    const float PatrolScatter = 1250;

    /// <summary>
    /// The least scatter of a town patrol's points (<see cref="PatrolScatter"/>).
    /// </summary>
    const float PatrolScatterMin = 500;

    /// <summary>
    /// How far round a drawn patrol point the navmesh is searched for the face whose building is tested (<c>FUN_14065eaa0</c>, <c>DAT_14168dc94</c>,
    /// <b>Verified</b>).
    /// </summary>
    const float PatrolFaceReach = 300;

    /// <summary>
    /// Acts out 36 Patrolling town (<c>Task_PatrolTown</c>, docs/game/ai-tasks.md "Town goals"): strolls to a point drawn round its squad's town
    /// (<see cref="PatrolArea"/>, <see cref="PatrolPoint"/>) and, once the walk is over, forgets it, so the next think draws another, as the
    /// original's update sends a new move each time the last one ended.
    /// </summary>
    void Patrol(World world, int slot, AiMind mind, Blackboard board)
    {
        if (mind.Target is null)
        {
            var (centre, scatter) = PatrolArea(world, mind.Squad, board, world.Characters.Previous[slot].Position);
            mind.Target = PatrolPoint(world, slot, centre, scatter);
        }

        if (mind.Target is not { } point)
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        if (!GoToSpot(world, slot, mind, Flat(point), GiveUp.Target, SpeedMode.Walk, height: float.IsNaN(point.Y) ? null : point.Y)) return;
        Become(world, slot, CharacterTask.Idle);
        mind.Target = null;
    }

    /// <summary>
    /// The area order of 36 Patrolling town (<c>Task_PatrolTown</c> through <c>FUN_1405c6b30</c>, docs/game/ai-tasks.md "Town goals",
    /// <b>Verified</b>): the squad's town hand (<see cref="SquadTown.Of"/> with the home fallback) at a scatter of half the town's radius, at least
    /// 500; a nest squad's home town is its nest (the original's <c>Nest</c> is a town: #771, Meitou had its members random-walk kilometres away);
    /// with none, the character's own position at 1250. The centre's height is the town's (a nest's, which Meitou keeps flat, the character's).
    /// </summary>
    (Vector3 Centre, float Scatter) PatrolArea(World world, Squad squad, Blackboard board, Vector3 from)
    {
        if (Progression.HubPedestrians.StreetOf(squad) is { } street)
            return (street.Position, street.Scatter ?? PatrolScatter);

        var town = SquadTown.Of(world, squad, board, homeFallback: true);
        if (town.Site >= 0)
        {
            var site = data.Sites[town.Site];
            return (site.Position, MathF.Max(PatrolScatterMin, site.Radius * 0.5f));
        }

        if (town.PlayerTown > 0 && world.Buildings.FindTown(town.PlayerTown) is { } player)
        {
            return (player.Position, MathF.Max(PatrolScatterMin, player.Radius * 0.5f));
        }

        if (town.Nest > 0 && world.SystemOf<PopulationSystem>() is { } population && population.WildCentreOf(town.Nest - 1) is { } centre
            && population.WildSites[town.Nest - 1].Nest is { } nest)
        {
            return (new Vector3(centre.X, from.Y, centre.Y), MathF.Max(PatrolScatterMin, nest.Radius * 0.5f));
        }

        return (from, PatrolScatter);
    }

    /// <summary>
    /// Where 36 Patrolling town walks next (<c>setPatrolInput</c>, docs/game/factions-squads-towns.md "Patrol draws"): the area's centre moved by
    /// up to half the scatter in X and Z; of up to 10 draws the first on walkable ground whose nearest navmesh face is outdoors or in a building the
    /// walker may stroll into (<see cref="MayPatrolInto"/>). Null when every draw fails: no walk this think.
    /// </summary>
    Vector3? PatrolPoint(World world, int slot, Vector3 centre, float scatter)
    {
        var self = world.Characters.IdOf(slot);
        ulong roll = TargetRoll(world, self, AiBehaviour.PatrolTown);
        for (int i = 0; i < 10; i++)
        {
            roll = Rng.Mix(roll);
            float x = centre.X + (Rng.Float(roll) - 0.5f) * scatter;
            roll = Rng.Mix(roll);
            float z = centre.Z + (Rng.Float(roll) - 0.5f) * scatter;
            if (!world.Walkability.IsWalkable(x, z)) continue;

            var face = new Vector3(x, centre.Y, z);
            if (world.Walkability.InteriorNear(face, PatrolFaceReach) is { } building && !MayPatrolInto(world, slot, building, face))
                continue;

            return new Vector3(x, float.NaN, z);
        }

        return null;
    }

    /// <summary>
    /// Whether a patrol draw on <paramref name="building"/>'s interior navmesh at <paramref name="at"/> stands (<c>FUN_14065eaa0</c>,
    /// <b>Verified</b>): the building has an open door (<see cref="Locks.FixtureRegistry.HasOpenDoor"/>, the original's <c>FUN_1405499a0</c>), is
    /// open to the walker (<see cref="OpenToPatrol"/>), and an animal walker is let in as well (<see cref="AdmitsAnimal"/>).
    /// </summary>
    bool MayPatrolInto(World world, int slot, string building, Vector3 at)
    {
        if (!world.Fixtures.HasOpenDoor(building) || !OpenToPatrol(world, slot, building)) return false;

        return world.Characters.Cold(slot) is not { } c || !SquadRegistry.IsAnimal(c) || AdmitsAnimal(world, c, building, at);
    }

    /// <summary>
    /// The building is public, or its owner faction is the walker's own or an ally, or the player's (<c>FUN_14065eaa0</c>).
    /// </summary>
    bool OpenToPatrol(World world, int slot, string building)
    {
        if (world.Fixtures.IsPublic(building)) return true;

        int owner = world.Fixtures.OwnerOf(building);
        if (owner < 0) return false;

        int faction = world.Characters.Cold(slot)?.Faction ?? -1;
        if (data.IsPlayerFaction(world, owner)) return true;

        return faction >= 0 && Relations.Knows(faction) && Relations.Knows(owner) && Relations.IsAlly(faction, owner);
    }

    /// <summary>
    /// The animal terms of a patrol draw indoors (<c>FUN_14065eaa0</c>, <b>Verified</b>): both CharacterAnimal slot 101
    /// (<see cref="Locks.AnimalEntry.MayEnter"/>) and <c>FUN_140547500</c> (<see cref="Locks.AnimalEntry.Allows"/>) let it in.
    /// </summary>
    bool AdmitsAnimal(World world, CharacterCold c, string building, Vector3 at) =>
        BuildingRecordOf(world, building, at) is { } record && Locks.AnimalEntry.Allows(record)
        && Locks.AnimalEntry.MayEnter(c, record.GetBool("cavernous"));

    /// <summary>
    /// The BUILDING record of the building of key <paramref name="building"/>: a player building's, else the town building's (the town at
    /// <paramref name="at"/> looked in first); null when none is known.
    /// </summary>
    internal GameRecord? BuildingRecordOf(World world, string building, Vector3 at)
    {
        if (world.Buildings.Find(building) is { } site) return data.Db.Find(site.Record);

        int town = TownAt(at);
        if (town >= 0 && TownBuildingRecord(data.Sites[town], building) is { } near) return near;
        foreach (var other in data.Sites)
            if (TownBuildingRecord(other, building) is { } found) return found;

        return null;
    }

    /// <summary>
    /// The record of the town building of key <paramref name="building"/> in <paramref name="site"/>; null when the town has none.
    /// </summary>
    GameRecord? TownBuildingRecord(TownSite site, string building)
    {
        foreach (var b in site.Buildings)
            if (b.Key == building) return data.Db.Find(b.BuildingId);

        return null;
    }

    #endregion

    #region Work

    /// <summary>
    /// The operator slots of each workplace held by AI workers and code mods in the current cadence pass (derived, not hashed).
    /// </summary>
    readonly Dictionary<TownBuilding, int> _workTaken = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Explicit operators (<see cref="Production.ProductionSystem.ForEachJobOperator{TState}"/>) on each town or outpost workplace, stamped serially
    /// before parallel think (<see cref="StampJobWork"/>; derived, not hashed).
    /// </summary>
    readonly Dictionary<TownBuilding, int> _liveJobWork = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The operator slots the code mods hold for their workers (<see cref="HoldWorkSlot"/>); made on first use, null while no mod held one.
    /// </summary>
    ModWorkHolds? _modWork;

    /// <summary>
    /// The mods' held slots, made on first use over the AI's own taken count.
    /// </summary>
    ModWorkHolds ModWork => _modWork ??= new(_townPlaces, _workTaken, b => HasFreeSlot(b));

    /// <summary>
    /// Holds an operator slot of workplace <paramref name="building"/> (<see cref="TownBuilding.Key"/>, as <see cref="WorkSlots"/>) for the mod's
    /// worker <paramref name="worker"/>: counted in <see cref="WorkplaceSlots.Held"/> at once and in every package cadence pass after, so the AI's
    /// workers do not take it (the original's hired operator holds the machine's slot). One hold a worker: holding another building moves it; the
    /// same one again changes nothing. False, holding nothing new, for a worker not alive, a building that is no workplace the AI looked at, or
    /// one with no free slot. Released by <see cref="ReleaseWorkSlot"/> or when the worker leaves the world or dies. Not saved: a mod holds again
    /// after a load (<c>IWorldReady</c>). Serial phases only (throws in a parallel one).
    /// </summary>
    public bool HoldWorkSlot(World world, string building, CharacterId worker) => ModWork.Hold(world, building, worker);

    /// <summary>
    /// Lets go of the slot <see cref="HoldWorkSlot"/> holds for <paramref name="worker"/>; false when it holds none. Serial phases only.
    /// </summary>
    public bool ReleaseWorkSlot(World world, CharacterId worker) => ModWork.Release(world, worker);

    /// <summary>
    /// The operator slots of workplace <paramref name="building"/> (docs/modding.md "Workplace slots"): its <see cref="TownBuilding.Key"/> (a town
    /// building's <c>x.y:instance</c>, a player-built one's site id). <see cref="WorkplaceSlots.Held"/> counts the AI workers holding it, explicit
    /// operators on the town or outpost machine and the mods' workers (<see cref="HoldWorkSlot"/>); null for a building that is no workplace of a
    /// town or outpost the AI looked at. Read only, in the serial phases.
    /// </summary>
    public WorkplaceSlots? WorkSlots(string building)
    {
        ArgumentNullException.ThrowIfNull(building);
        if (_townPlaces.FindWorkplace(building) is not { } b) return null;

        return new WorkplaceSlots(TakenCount(b), _work.MaxOperatorsOf(b));
    }

    /// <summary>
    /// The work data of the buildings and home pieces (reach, clip, functionality, hunger rate, operator slots), cached by string id.
    /// </summary>
    readonly WorkFunctionality _work = new(data);

    /// <summary>
    /// How near a worker stands to a building without a functionality <c>use range</c> (units, engine choice).
    /// </summary>
    internal const float WorkReach = 30;

    /// <summary>
    /// BuildingFunction BF_MINE.
    /// </summary>
    const int MineFunction = 1;

    /// <summary>
    /// How near a worker must come to its building's position: the functionality's <c>use range</c> (the original's <c>UseableStuff</c> reach,
    /// <c>maxUseRange</c>, docs/game/buildings-production.md "Work distance"), <see cref="WorkReach"/> for a building without one.
    /// </summary>
    internal float WorkRangeOf(TownBuilding b) => _work.RangeOf(b);

    /// <summary>
    /// Where a worker walks to at a workplace and what its reach is measured from: the building's use node nearest <paramref name="from"/>, its
    /// position without one (<see cref="WorkFunctionality.MarkerOf"/>).
    /// </summary>
    internal Vector3 WorkMarker(World world, TownBuilding b, Vector3 from) => _work.MarkerOf(b, from, world.Walkability);

    /// <summary>
    /// A worker is at its workplace: within the building's work range of its marker from where the worker stands (<see cref="WorkMarker"/>,
    /// <see cref="AtWork"/>), no wall between (<see cref="BehindWall"/>).
    /// </summary>
    internal bool AtWorkplace(World world, in CharacterHot n, TownBuilding b) =>
        AtWork(in n, WorkMarker(world, b, n.Position), WorkRangeOf(b)) && !BehindWall(world, b, n.Position);

    /// <summary>
    /// Whether the wall of the house workplace <paramref name="b"/> stands in is between it and a worker at <paramref name="at"/>
    /// (<see cref="Construction.SiteReach.ThroughWall(World, Construction.BuildSite, Vector3)"/>; an outpost's machine by its site).
    /// </summary>
    static bool BehindWall(World world, TownBuilding b, Vector3 at) =>
        b.RuntimeKey is { } id && world.Buildings.Find(id) is { } site
            ? Construction.SiteReach.ThroughWall(world, site, at)
            : Construction.SiteReach.ThroughWall(world, b.Position, at, b.Key);

    /// <summary>
    /// A worker is within <paramref name="reach"/> of <paramref name="point"/>, or twice that once it has stopped (the original's arrival doubles
    /// the reach of a character that is not moving, docs/game/buildings-production.md "Work distance"), so one held off by the building's
    /// collision short of the reach has arrived there.
    /// </summary>
    internal static bool AtWork(in CharacterHot n, Vector3 point, float reach)
    {
        float dx = n.Position.X - point.X, dz = n.Position.Z - point.Z;
        bool stopped = n.Velocity.X * n.Velocity.X + n.Velocity.Z * n.Velocity.Z <= 1;
        float r = stopped ? 2 * reach : reach;
        return dx * dx + dz * dz <= r * r;
    }

    /// <summary>
    /// Whether a worker walking or standing is so near <paramref name="point"/> that it could work from there (<see cref="AtWork"/> at a standstill):
    /// the wall between is asked for only then, not on the way across the town.
    /// </summary>
    static bool NearWork(in CharacterHot n, Vector3 point, float reach)
    {
        float dx = n.Position.X - point.X, dz = n.Position.Z - point.Z;
        return dx * dx + dz * dz <= 4 * reach * reach;
    }

    /// <summary>
    /// The machine events and held tool of standing work at a functionality's clip (<see cref="CharacterCold.ActionWork"/>); null without a
    /// functionality or clip.
    /// </summary>
    internal static WorkEvents? StandingWork(string? functionality, string? clip, string? tool) =>
        functionality is not null && clip is not null ? new WorkEvents(functionality, clip, tool) : null;

    /// <summary>
    /// The building a worker works at (the finders of goals 189 / 190: a random building of the town with a function in
    /// <see cref="TownPlaceIndex.WorkFunctions"/>, slot 2 of the building finder <c>FUN_1409fb020</c>); the roll is the character's and its
    /// <paramref name="epoch"/> of picks (<see cref="AiMind.WorkEpoch"/>), so asking twice names the same one. Null: the town has none. 189
    /// (<paramref name="type"/>, real work) takes only the workplaces it can run (<see cref="RealWork"/>); 190 (pretend) any. The workplace whose
    /// operator slot the character itself holds (<paramref name="held"/>) counts as free for it (<c>couldIOperate</c> passes for a current operator).
    /// The town is a site, or an outpost an autonomous squad lives in (<see cref="Blackboard.HomeTown"/>).
    /// </summary>
    TownBuilding? PickWork(World world, CharacterId self, CampaignTown town, int epoch, TaskType type = TaskType.AutoLabouringMinesPretend,
        TownBuilding? held = null)
    {
        if (!WorkAllowed(world, self.Slot, town)) return null;
        if (AssignedWorkOf(world, self) is { } assigned)
            return HasFreeSlot(assigned, held) && WorksAt(world, assigned, type) ? assigned : null;

        var list = WorkplacesFor(town, type);
        if (world.JobScoreFilters.Active) return ScoredWork.Pick(this, world, self, list, epoch, type, held);

        int free = 0;
        foreach (var b in list) if (HasFreeSlot(b, held) && FarmNeedsWork(world, b)) free++;
        if (free == 0) return null;
        int pick = Rng.Int(Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, SeedSalts.AiTarget ^ (ulong)epoch << 20 ^ 0x57), free);
        foreach (var b in list)
            if (HasFreeSlot(b, held) && FarmNeedsWork(world, b) && pick-- == 0) return b;
        return null;
    }

    /// <summary>
    /// The work building assigned to the squad of <paramref name="self"/> (<see cref="Squad.AssignedWork"/>, docs/modding.md "Job choice") as a
    /// workplace the AI looked at; null without one. Any thread (reads only).
    /// </summary>
    TownBuilding? AssignedWorkOf(World world, CharacterId self) =>
        world.Characters.Cold(self.Slot) is { SquadId: >= 0 } cold ? AssignedWorkOf(world.Squads.Find(cold.SquadId)) : null;

    /// <summary>
    /// <see cref="AssignedWorkOf(World, CharacterId)"/> of <paramref name="squad"/>.
    /// </summary>
    TownBuilding? AssignedWorkOf(Squad? squad) => squad?.AssignedWork is { } key ? _townPlaces.FindWorkplace(key) : null;

    /// <summary>
    /// Whether <paramref name="building"/> is not a growing watered farm (<c>FarmBuilding::dontNeedWorkRightNow</c>, <c>FUN_1400f6e00</c>).
    /// Checked at pick time so <see cref="TownPlaceIndex.FindWorkplace"/> and mod work-slot lookups still see every workplace.
    /// </summary>
    internal static bool FarmNeedsWork(World world, TownBuilding building) =>
        Production.ProductionSystem.TownWorkOf(world, building) is not { } m || !Production.ProductionSystem.FarmNeedsNoWork(m);

    /// <summary>
    /// Whether a worker on <paramref name="type"/> may work at <paramref name="building"/>: not a growing watered farm, and 189 only where it can
    /// really work (<see cref="RealWork"/>).
    /// </summary>
    static bool WorksAt(World world, TownBuilding building, TaskType type) =>
        FarmNeedsWork(world, building) && (type != TaskType.AutoLabouringMines || RealWork(world, building));

    /// <summary>
    /// Whether a mind holds a workplace that is still within capacity and one its goal <paramref name="type"/> may work at.
    /// </summary>
    bool HoldsWork(World world, AiMind mind, CampaignTown town, TaskType type) =>
        mind.WorkPost is { } post && MayHoldWork(world, mind, town, type, post);

    /// <summary>
    /// Whether a mind may hold an operator slot of <paramref name="building"/>: one no other holds is free there, and its goal
    /// <paramref name="type"/> may work at it.
    /// </summary>
    bool MayHoldWork(World world, AiMind mind, CampaignTown town, TaskType type, TownBuilding building) =>
        HasFreeSlot(building, mind.WorkPost)
        && FarmNeedsWork(world, building)
        && (AssignedWorkOf(mind.Squad) is { } assigned
            ? ReferenceEquals(building, assigned) : WorkplacesFor(town, type).Contains(building));

    /// <summary>
    /// Total operator slots held on <paramref name="building"/> across AI workers, code mods and explicit operators.
    /// </summary>
    int TakenCount(TownBuilding building) => _workTaken.GetValueOrDefault(building) + _liveJobWork.GetValueOrDefault(building);

    /// <summary>
    /// Whether a workplace has an operator slot no one holds in this cadence pass (73 <c>machineHasFreeOperatorSlot</c>; the finder's
    /// <c>couldIOperate</c>, docs/game/ai-tasks.md "Worker"): fewer holders than its <c>max operators</c>.
    /// </summary>
    internal bool HasFreeSlot(TownBuilding building, TownBuilding? held = null) =>
        TakenCount(building) - (ReferenceEquals(building, held) ? 1 : 0) < _work.MaxOperatorsOf(building);

    /// <summary>
    /// The operator slots of 189 / 190 (docs/game/ai-tasks.md "Worker"): a member whose goal is one of them holds one at the workplace its plan
    /// works at (<see cref="PlannedWork"/>), as the original's operator is on the machine its task runs at, while that is within capacity and one
    /// its goal may work at; else it holds one with a free slot drawn as <see cref="PickWork"/> draws, and plans again to it. A member on another
    /// goal lets its slot go. Serial, on the package cadence, after every squad's kept slots are reserved (<see cref="ReserveWork"/>); an NPC mind's
    /// work town is stamped first (<see cref="WorkTownAt"/>; a player-faction mind's every tick, <see cref="StampWorkTown"/>).
    /// </summary>
    void ClaimWork(World world, Squad squad)
    {
        foreach (var id in squad.Members)
        {
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold)
                continue;
            if (!mind.PlayerSide) mind.WorkTown = WorkTownAt(world, s, cold);
            var type = mind.Goal?.Task.Type;

            // A player-faction member on a player job holds no AI work slot (its job's machine counts it).
            bool onJob = mind.Player && OnJobTask(world.Characters.Next[s], cold);
            bool works = type is TaskType.AutoLabouringMines or TaskType.AutoLabouringMinesPretend && !onJob;
            var town = WorkTownOf(mind);
            var at = works ? PlannedWork(mind, town) ?? mind.WorkBuilding : null;
            var wanted = at ?? mind.WorkPost;
            bool keeps = works && wanted is not null && MayHoldWork(world, mind, town, type!.Value, wanted);
            if (keeps && ReferenceEquals(wanted, mind.WorkPost)) continue;
            if (mind.WorkPost is { } left) _workTaken[left] = _workTaken.GetValueOrDefault(left) - 1;
            mind.WorkPost = keeps ? wanted : works ? PickWork(world, id, town, mind.WorkEpoch, type!.Value) : null;
            if (mind.WorkPost is { } got) _workTaken[got] = _workTaken.GetValueOrDefault(got) + 1;
            if (at is not null && !ReferenceEquals(at, mind.WorkPost)) FailWork(cold, mind);
        }
    }

    /// <summary>
    /// Counts explicit operators (<see cref="Production.ProductionSystem.ForEachJobOperator{TState}"/>) on every town and outpost workplace in
    /// <see cref="_liveJobWork"/>. Serial phases only; read by <see cref="HasFreeSlot"/> during parallel think.
    /// </summary>
    void StampJobWork(World world)
    {
        _liveJobWork.Clear();
        if (world.Machines.Count == 0) return;

        Production.ProductionSystem.ForEachJobOperator(world, this, static (ai, site) =>
        {
            ai.CountLiveJobWork(Production.ProductionSystem.WorkplaceKey(site));
        });
    }

    /// <summary>
    /// Adds one explicit operator to <see cref="_liveJobWork"/> when its workplace key names a known town or outpost workplace.
    /// </summary>
    internal void CountLiveJobWork(string key)
    {
        if (_townPlaces.FindWorkplace(key) is not { } building) return;

        CollectionsMarshal.GetValueRefOrAddDefault(_liveJobWork, building, out _)++;
    }

    /// <summary>
    /// An AI worker cannot work where its plan has it: the machine refused it (<c>tryOperate</c>, slot <c>0x4f8</c>), or its slot there is gone.
    /// Its task fails, as <c>Task_OperateMachine</c>'s start does on the refusal (<c>FUN_14035b430</c> sets the failed flag <c>+0x26d</c>); that
    /// flag's handler (<c>FUN_14050d080</c>) zeroes the goal's timer and asks a replan, so the plan goes with the task and the next think plans
    /// afresh, to a workplace with a free slot or another goal (<b>Verified</b>).
    /// </summary>
    static void FailWork(CharacterCold cold, AiMind mind)
    {
        cold.Operating = false;
        StopWork(cold, mind);
        mind.WorkOperate = null;
        mind.WorkBuilding = null;
        mind.Target = null;
        mind.Walking = false;
        mind.CommitUntil = 0;
        mind.AskReplan();
    }

    /// <summary>
    /// The machine an AI worker works at refused it (no free operator slot): it lets its workplace slot go and its task fails
    /// (<see cref="FailWork"/>).
    /// </summary>
    internal static void AbandonWork(CharacterCold cold, AiMind mind)
    {
        mind.WorkPost = null;
        FailWork(cold, mind);
    }

    /// <summary>
    /// The workplaces the members hold, reserved for every squad before any claims (as the seats, <see cref="TownPlaceClaims.Reserve"/>; a player's
    /// squad's slaves too, <see cref="ClaimSlaveWork"/>), and explicit operators on town and outpost machines (<see cref="StampJobWork"/>).
    /// </summary>
    void ReserveWork(World world)
    {
        StampJobWork(world);

        foreach (var squad in world.Squads.All)
        {
            foreach (var id in squad.Members)
            {
                if (world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s)?.Ai?.WorkPost is { } post)
                    _workTaken[post] = _workTaken.GetValueOrDefault(post) + 1;
            }
        }

        _modWork?.Reserve(world);
    }

    /// <summary>
    /// The workplaces of <paramref name="town"/> a worker on <paramref name="type"/> may pick: <see cref="RealWork"/> for 189, all of them for 190.
    /// </summary>
    IReadOnlyList<TownBuilding> WorkplacesFor(CampaignTown town, TaskType type)
    {
        bool real = type == TaskType.AutoLabouringMines;
        if (town.Site < 0) return _townPlaces.OutpostWorkplaces(town.PlayerTown, real);

        return real ? _townPlaces.RealWorkOf(town.Site) : Places(town.Site).Workplaces;
    }

    /// <summary>
    /// The workplaces of <paramref name="town"/>: a site's, or an outpost's player-built ones (<see cref="TownPlaceIndex.OutpostWorkplaces"/>).
    /// </summary>
    internal IReadOnlyList<TownBuilding> WorkplacesOf(CampaignTown town) => WorkplacesFor(town, TaskType.AutoLabouringMinesPretend);

    /// <summary>
    /// The BuildingFunction of a building record (<see cref="WorkFunctionality.FunctionOf"/>).
    /// </summary>
    internal int FunctionOf(string record) => _work.FunctionOf(record);

    /// <summary>
    /// Whether 189 can really work at a workplace (docs/game/ai-tasks.md "Worker"). Its act-out, 87 Operating machine, needs !62
    /// <c>machineHasEmptyInputs</c>, and with an empty input the plan must fill the machine from a source of its input, so the original's workers
    /// keep to the workplaces they can run. A mine has no input; a refinery counts only with a machine running there with its inputs, as the
    /// original's workers keep off unfed ones (<b>Observed</b>, docs/game/ai-tasks.md "Worker": Rebirth's slaves on 189 work the quarries, never
    /// the four unfed Manual Stone Processors). A research bench has no empty input (no StorageBuilding cast,
    /// <c>FUN_1402adb10</c>, so state 62 is false) and a crafting bench none while no queued craft binds its inputs (<see cref="BenchRuns"/>). An
    /// outpost's workplace (the player's own machine, <see cref="TownBuilding.RuntimeKey"/>) and a town's machine also need power (state 93).
    /// </summary>
    internal static bool RealWork(World world, TownBuilding building) => RealWork(world, building, null);

    /// <summary>
    /// <see cref="RealWork(World, TownBuilding)"/> using a pre-built first-match <paramref name="machinesByPos"/> map when available.
    /// </summary>
    internal static bool RealWork(World world, TownBuilding building, Dictionary<(float X, float Z), Production.Machine>? machinesByPos)
    {
        if (building.RuntimeKey is { } site && world.SystemOf<Production.ProductionSystem>()?.Powered(world, site) != true)
            return false;

        if (building.Function == MineFunction) return true;
        if (machinesByPos is not null)
        {
            if (machinesByPos.TryGetValue((building.Position.X, building.Position.Z), out var matched))
                return !matched.HasEmptyInputs && Powered(world, matched);

            return BenchRuns(world, building);
        }

        foreach (var m in world.Machines.All)
            if (m.Position.X == building.Position.X && m.Position.Z == building.Position.Z) return !m.HasEmptyInputs && Powered(world, m);
        return BenchRuns(world, building);
    }

    /// <summary>
    /// State 93 <c>BUILDING_HAS_POWER</c> of the machine (<see cref="Production.ProductionSystem.MachinePowered"/>), a start condition of 87 and 221.
    /// </summary>
    static bool Powered(World world, Production.Machine m) => world.SystemOf<Production.ProductionSystem>()?.MachinePowered(world, m) != false;

    /// <summary>
    /// A research or crafting bench with no machine made yet whose machine would start with no input to fill: none of its recipe's inputs draws
    /// anything (a research bench has none; a crafting bench's sections draw nothing until a craft is queued, ProductionSystem.Bind), so 87 can
    /// run there.
    /// </summary>
    static bool BenchRuns(World world, TownBuilding building) =>
        building.Function is TownBuildings.ResearchFunction or TownBuildings.CraftingFunction
        && world.SystemOf<Production.ProductionSystem>()?.Data(building.BuildingId) is { } data
        && data.Inputs.All(i => i.Rate <= 0);

    /// <summary>
    /// The player-flag gate of the building finders of goals 189 / 190 (<c>FUN_1408cac60</c> / <c>FUN_1408cadb0</c>, <b>Verified</b>): the town's
    /// owner and the character must agree on being the player's faction; a player-faction character in a town that is not the player's works only as
    /// an owned slave (slave state 1).
    /// </summary>
    bool WorkAllowed(World world, int slot, CampaignTown town)
    {
        if (data.PlayerFactionOf(world) < 0 || world.Characters.Cold(slot) is not { } cold) return true;
        bool townIsPlayer = data.IsPlayerFaction(world, town.Owner(world, data));
        bool charIsPlayer = data.IsPlayerFaction(world, cold.Faction);
        return townIsPlayer == charIsPlayer || charIsPlayer && cold.SlaveState == 1;
    }

    /// <summary>
    /// At its work building's <paramref name="marker"/> (<see cref="AtWork"/>): the walk there is over.
    /// </summary>
    static bool ArrivedAtWork(in CharacterHot n, AiMind mind, Vector3 marker)
    {
        if (!AtWork(in n, marker, mind.WorkRange)) return false;
        mind.Walking = false;
        mind.FailedWalks = 0;
        return true;
    }

    /// <summary>
    /// At a piece it pretend-operates (221, <see cref="PretendOperate"/>): staying home at a workstation or training dummy of the home, sitting
    /// around at a training dummy (275 leads to 221 too), or relaxing at an outdoor table with a clip (214 operates it, row 87).
    /// </summary>
    static bool PretendsAtHome(Blackboard board, int slot, AiBehaviour behaviour, TaskType type) =>
        behaviour is AiBehaviour.Sit or AiBehaviour.Relax && PretendedClaim(board, slot, type) is not null;

    /// <summary>
    /// The piece a goal of <paramref name="type"/> pretend-operates (<see cref="PretendsAtHome"/>): staying home's claimed workstation or training
    /// dummy, relaxing's outdoor table with a clip (<see cref="TownPlaceClaims"/> claims it as a workstation), sitting around's claimed dummy; null
    /// for any other claim or goal.
    /// </summary>
    static HomeSpot? PretendedClaim(Blackboard board, int slot, TaskType type)
    {
        if (type is TaskType.StayInHome or TaskType.RelaxInTownPackage)
            return board.SeatClaims.TryGetValue(slot, out var claim) && Pretended(claim.Kind) ? claim : null;

        bool dummy = type == TaskType.SitAround && board.SitClaims.TryGetValue(slot, out var sitting) && sitting.Spot.Kind == HomeSpotKind.Training;
        return dummy ? board.SitClaims[slot].Spot : null;
    }

    /// <summary>
    /// A piece operated in pretence (<c>Task_OperateMachine</c>, 221): a workstation or a training dummy.
    /// </summary>
    static bool Pretended(HomeSpotKind kind) => kind is HomeSpotKind.Workstation or HomeSpotKind.Training;

    /// <summary>
    /// At a workstation or training dummy, pretending to operate it (effect 136 IS_WORKING_PRETEND, row 221; <c>Task_OperateMachine</c>
    /// <c>FUN_14035bc90</c> treats a dummy as any machine): the piece's work clip and hunger rate, as the real operating, with its functionality's
    /// <c>animation events</c> on the clip (docs/audio.md "Machine work"); the production pass gives its XP and work step
    /// (<see cref="Production.ProductionSystem"/> <c>HomePretenders</c>).
    /// </summary>
    void PretendOperate(World world, int slot, AiMind mind, HomeSpot piece)
    {
        var clip = _work.PieceClipOf(piece);
        mind.WorkActive = true;
        mind.WorkClip = clip;
        mind.WorkFunctionality = _work.PieceFunctionalityOf(piece);
        mind.WorkHungerRate = piece.HungerRate;
        mind.PretendAt = piece;
        if (world.Characters.Cold(slot) is not { } worker) return;

        worker.ActionClip = clip;
        worker.ActionWork = StandingWork(mind.WorkFunctionality, clip, _work.ToolOf(mind.WorkFunctionality));
    }

    #endregion

    #region Acting out a goal

    /// <summary>
    /// The hand hold of a drawn crossbow.
    /// </summary>
    static readonly WeaponKinds BowHold = HandHold.OfCategory((int)Meitou.Data.Gameplay.Combat.WeaponCategory.Bow).Weapon;

    /// <summary>
    /// The radius of the ring a resident back from its town's time unloaded is put on round its spot (units; half a human's separation radius).
    /// </summary>
    const float ResumeRing = 4;

    /// <summary>
    /// A scratch copy of a plan, one per worker thread (<see cref="PlanAnew"/>).
    /// </summary>
    [ThreadStatic] static List<PlanStep>? s_planScratch;
    /// <summary>
    /// The calling worker thread's plan scratch, made on its first use.
    /// </summary>
    static List<PlanStep> PlanScratch => s_planScratch ??= [];

    /// <summary>
    /// Acts out a goal: sets the movement task it maps to, unless the character is already doing it.
    /// </summary>
    void Act(World world, int slot, AiMind mind, AiGoal goal, Blackboard board)
    {
        var table = world.Characters;

        // Nothing but the default task for one lying in its bed: it lies on with no goal, as one loaded there (Holds). The original's update
        // clears a goal left with no plan (FUN_140511130), and its default 14 plans no task in a bed (its list B !162 !157 holds and the row
        // neither acts nor has an effect, so no row needs !83 and Getting out of bed is never planned; then the mover reset, which leaves the bed
        // alone): its sleepers whose hours ended lie on with no goal or order (docs/game/ai-tasks.md "Precedence", Verified). A first aid's request
        // to stand still (62) plans no getting up either (its list B, !swim and !39, holds no bed state, TaskDataTable): the patient lies on.
        bool staysPut = ReferenceEquals(goal, Idle) || goal.Task.Type == TaskType.StandStill;
        if (staysPut && table.Cold(slot)!.InSomething == Locks.HeldState.Bed)
        {
            LieOnWithNoGoal(mind, board);
            return;
        }

        var type = goal.Task.Type;
        var behaviour = TaskBehaviours.Of(type);
        if (behaviour == AiBehaviour.None && _duties is not null && _duties.Has(type)) behaviour = AiBehaviour.Duty;

        behaviour = Install(world, slot, mind, goal, board, type, behaviour);

        var self = table.Cold(slot)!;

        // An animal in a bed has no row that gets it out (116, 208, 257 are not registered for its repertoire): every goal that moves or fights fails
        // to plan, so it lies on with no goal (docs/game/ai-tasks.md "Animals in beds", Verified). Checked before the foreign-task path so a player
        // animal lying in a bed on a Sleep task never drops it to Idle via ActOverTask.
        if (behaviour != AiBehaviour.Sleep && Repertoire.StuckInBed(world, self))
        {
            LieOnWithNoGoal(mind, board);
            return;
        }

        // A player-faction character on a task that is not the AI's (a job's, the engine's), an NPC on its job's: the think starts nothing over it
        // on its own slot.
        bool foreign = mind.PlayerSide || OnJobTask(table.Next[slot], self);
        if (foreign && !PlayerSideHold.OwnsTask(table.Next[slot], self, mind))
        {
            ActOverTask(world, slot, mind, type, behaviour, goal.Task.Target);
            return;
        }

        // Another goal gets it out of its bed (the get-up step's own think, or the goal's act-out where the plan has none); it stands where it lay.
        if (behaviour != AiBehaviour.Sleep && table.Cold(slot)!.InSomething == Locks.HeldState.Bed
            && !world.Fixtures.GetOutOfBed(world, table.IdOf(slot)))
        {
            Become(world, slot, CharacterTask.Idle);   // Task_GetOutOfBed plays the bed clip backwards first
            mind.Replan = true;
            return;
        }

        // Leaving a resting/seated behaviour (Sit, Relax, Sleep) or a walk whose new behaviour does not hold GoTo, while waiting on a plan step
        // (UnequipWeapon, EquipWeapon, LeaveBuilding, GetNearTo, or a dropped door step): stand right away so a step before ActOut never leaves the
        // character in Rest with SitClip cleared or in a stale GoTo with Holds false (issue #1927).
        if (!PlanStep(world, slot, mind, type, ref behaviour))
        {
            var task = (CharacterTask)table.Next[slot].Task;
            if (task == CharacterTask.Rest && self.InSomething != Locks.HeldState.Bed
                || task == CharacterTask.GoTo && !Holds(table.Next[slot], self))
            {
                Become(world, slot, CharacterTask.Idle);
            }

            return;
        }
        if (behaviour is not (AiBehaviour.Sleep or AiBehaviour.Sit or AiBehaviour.Relax)
            && table.Next[slot].Task == (byte)CharacterTask.Rest
            && self.InSomething != Locks.HeldState.Bed)
        {
            Become(world, slot, CharacterTask.Idle);
        }
        if (mind.Resume && Resume(world, slot, mind, board, type)) return;

        ActOut(world, slot, mind, goal, board, type, behaviour);
    }

    /// <summary>
    /// The goal becomes the mind's current one (<see cref="TakeUp"/>, <see cref="Adopt"/>), planned again when taken up anew
    /// (<see cref="PlanAnew"/>). Returns the behaviour.
    /// </summary>
    AiBehaviour Install(World world, int slot, AiMind mind, AiGoal goal, Blackboard board, TaskType type, AiBehaviour behaviour)
    {
        var profile = TaskProfiles.Of(type);
        bool fresh = TakeUp(world, slot, mind, goal, type, profile);
        behaviour = Adopt(world, slot, mind, goal, board, type, behaviour, fresh);
        if (!fresh) return behaviour;

        PlanAnew(world, slot, mind, goal, board, profile);
        StartTask(world, slot, mind);
        return behaviour;
    }

    /// <summary>
    /// Whether the goal's act-out is a run (<see cref="FleeSystem"/>): a goal 35, or Self preservation on its step 35.
    /// </summary>
    static bool AsksRun(AiMind mind, AiBehaviour behaviour) =>
        behaviour == AiBehaviour.Flee || behaviour == AiBehaviour.SelfPreserve && mind.Step == TaskType.RunAway;

    /// <summary>
    /// A player-faction character's goal over a task that is not the AI's, an NPC's over its job's (<see cref="PlayerSideHold.OwnsTask"/>; the
    /// think's own-slot starts end no handler, <see cref="TaskStart.StartOwn"/>): a fight (<see cref="AskFightOverTask"/>) or a run is asked of the serial
    /// steps, whose start replaces the task as any start does; any other goal (Self preservation's turret among them) has the serial step end the
    /// task (<see cref="LeaveFights"/>: the character idle, the task's handler ended) and is acted out at the next tick, from its own stand.
    /// </summary>
    void ActOverTask(World world, int slot, AiMind mind, TaskType type, AiBehaviour behaviour, TaskTargetType targeting)
    {
        if (behaviour == AiBehaviour.SelfPreserve && GuardsTurret(mind)) LeaveTask(slot, mind);
        else if (behaviour == AiBehaviour.Fight || behaviour == AiBehaviour.SelfPreserve && mind.Step != TaskType.RunAway)
            AskFightOverTask(world, slot, mind, type, targeting);
        else if (behaviour is AiBehaviour.SelfPreserve or AiBehaviour.Flee)
            RequestFlight(mind, slot, behaviour == AiBehaviour.SelfPreserve ? FleeAsk.Threat : FleeAsk.Enemies);
        else LeaveTask(slot, mind);
    }

    /// <summary>
    /// A combat goal's fight, or Self preservation's, over a task that is not the AI's: asked of the serial step from where the character stands,
    /// or, its pick beyond the melee row's reach (<see cref="BeyondAttackRow"/>), the plan's Moving step first (docs/game/combat.md "Leaving a
    /// fight"): no fight is asked, the serial step ends the task (<see cref="LeaveTask"/>) and the next tick's think walks from the character's own
    /// stand (<see cref="ClosesIn"/>). A task that step would leave running (<see cref="Leaves"/>: an order's, an engine system's other than a
    /// treatment) keeps the ask from where it stands.
    /// </summary>
    void AskFightOverTask(World world, int slot, AiMind mind, TaskType type, TaskTargetType targeting)
    {
        AskFight(world, slot, type, mind, targeting);
        if (!BeyondAttackRow(world, slot, mind.FightTarget, out _)) return;

        var table = world.Characters;
        if (!Leaves(table.Next[slot], table.Cold(slot)!, mind)) return;

        mind.FightTarget = CharacterId.None;
        LeaveTask(slot, mind);
    }

    /// <summary>
    /// A player-faction character's goal waits for the task it is on to end: the serial step of the same tick ends it (<see cref="LeaveFights"/>),
    /// and the character thinks again at the next tick. Writes only its own mind.
    /// </summary>
    void LeaveTask(int slot, AiMind mind)
    {
        mind.LeaveFight = true;
        PostSlot(_leaveMailbox, slot);
        Interlocked.Exchange(ref _leaving, 1);
    }

    /// <summary>
    /// The character goes on with no goal (one lying in a bed, one in a cage whose winner the AI does not act out): its plan, goal and behaviour
    /// cleared, as of the board's version.
    /// </summary>
    static void LieOnWithNoGoal(AiMind mind, Blackboard board)
    {
        mind.Plan.Clear();
        mind.Goal = null;
        mind.Behaviour = AiBehaviour.None;
        mind.Version = board.Version;
    }

    /// <summary>
    /// Whether the goal is taken up anew, and then its start over: a fresh target and node roll, the spots given up tried again, and for a goal it
    /// commits to a fresh commitment.
    /// </summary>
    static bool TakeUp(World world, int slot, AiMind mind, AiGoal goal, TaskType type, TaskProfile profile)
    {
        var table = world.Characters;

        // A goal taken up anew starts over: a fresh target and, for a goal it commits to, a fresh commitment. A planned goal stays the current one only
        // while its plan runs (Kept); once the plan is over it is no longer current (EndStep), so choosing it again is anew. A goal that is its own
        // plan and is chosen again stays current: the pick keeps a current goal whose task runs without setting it again (FUN_140510650, Verified),
        // so its commitment ends by its timers (TierRungs.Begin).
        bool fresh = mind.Goal is not { } before || before.Task.Type != type || before.Task.Target != goal.Task.Target;
        if (!fresh) return false;

        mind.GoalTick = world.Tick;
        mind.Walking = false;
        mind.FailedWalks = 0;
        mind.Target = null;
        TownTravel.Leave(mind);
        mind.Announced = false;   // a new Task_MakeAnnouncement: its said flag (+0x78) and arrival line flag (+0x7a) start clear
        mind.ArrivalSaid = false;

        // a renewed goal draws its node anew
        mind.NodeRoll = Rng.Hash(world.Seed, Rng.Key(table.IdOf(slot)), RngPurpose.Think, SeedSalts.NodePick ^ (ulong)++mind.NodeEpoch);
        mind.GuardVisitorHeld = type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
            ? mind.GuardVisitorAt
            : null;
        mind.HomeGuardPostLost = false;

        // A spot given up is tried again from wherever the character is now (engine choice: the walk may have failed from the old place only).
        mind.HomeUnreachable = false;
        if (type is not (TaskType.RelaxInTownPackage or TaskType.SitAround or TaskType.SitOnThrone)) mind.SeatUnreachable = false;

        if (profile.Commits) Commit(world, slot, mind, type);
        return true;
    }

    /// <summary>
    /// A committing goal becomes current: its commitment ends <see cref="TaskProfile.CommitMin"/> plus a uniform share of
    /// <see cref="TaskProfile.CommitRange"/> game hours from now (docs/game/ai-tasks.md "Desire and commitment").
    /// </summary>
    static void Commit(World world, int slot, AiMind mind, TaskType type) =>
        mind.CommitUntil = TaskProfiles.CommitEnd(world, slot, type, SeedSalts.AiCommit);

    /// <summary>
    /// A step of the current goal starts (the task start <c>FUN_14050d540</c> -> <c>FUN_14050d130</c>, <b>Verified</b>): when its commit step
    /// (<see cref="CommitStep"/>) commits, the task's timer (<see cref="AiMind.TaskCommitUntil"/>) runs from now for that row's
    /// <see cref="TaskProfile.CommitMin"/> plus a uniform share of <see cref="TaskProfile.CommitRange"/>; else it is left as it is.
    /// </summary>
    internal static void StartTask(World world, int slot, AiMind mind)
    {
        if (CommitStep(mind) is { } type) RollTaskTimer(world, slot, mind, type);
    }

    /// <summary>
    /// Rolls the task's timer (<see cref="AiMind.TaskCommitUntil"/>) from now for <paramref name="type"/>'s commitment when that row commits
    /// (<c>FUN_14050d130</c>, <b>Verified</b>); else leaves it as it is.
    /// </summary>
    static void RollTaskTimer(World world, int slot, AiMind mind, TaskType type)
    {
        if (!TaskProfiles.Of(type).Commits) return;

        mind.TaskCommitUntil = TaskProfiles.CommitEnd(world, slot, type, SeedSalts.AiTaskCommit);
    }

    /// <summary>
    /// The row whose commitment the running task carries (<c>FUN_14050cff0</c>, <b>Verified</b>): the running step, or the next queued one when the
    /// running row does not commit and the next has an effect (a goal row: the walk to a goal's place carries the goal's commitment). A goal that is
    /// its own plan is its own task. None without a goal or a step.
    /// </summary>
    internal static TaskType? CommitStep(AiMind mind)
    {
        if (mind.Goal is not { } goal) return null;
        if (!PlanContext.Stepped(goal)) return goal.Task.Type;
        if (mind.Plan.Count == 0) return null;

        var running = mind.Plan[0].Type;
        if (mind.Plan.Count == 1 || TaskProfiles.Of(running).Commits) return running;

        var next = mind.Plan[1].Type;
        return TaskDataTable.Of(next)?.Effect is not null ? next : running;
    }

    /// <summary>
    /// Whether the running task's commitment ends it now (<c>FUN_14050f0b0</c>, <b>Verified</b>): its commit step commits with TaskData
    /// <c>+0x21</c> (<see cref="TaskProfile.EndsWithTask"/>) and the task's timer has passed.
    /// </summary>
    internal static bool TaskCommitOver(World world, AiMind mind) =>
        CommitStep(mind) is { } type && TaskProfiles.Of(type) is { Commits: true, EndsWithTask: true }
        && world.GameHours >= mind.TaskCommitUntil;

    /// <summary>
    /// A goal installed in a fight (<see cref="InFight"/>) that commits and was not the current one rolls its commitment, as one acted out does
    /// (<see cref="TakeUp"/>): the original sets it whenever a committing goal becomes current. The fight is the goal's own task, so the task's
    /// timer is rolled for the goal's row (<see cref="RollTaskTimer"/>), as its start would.
    /// </summary>
    static void CommitInFight(World world, int slot, AiMind mind, AiGoal goal)
    {
        var type = goal.Task.Type;
        var profile = TaskProfiles.Of(type);
        if (!profile.Commits) return;
        if (mind.Goal is { } before && before.Task.Type == type && before.Task.Target == goal.Task.Target) return;

        Commit(world, slot, mind, type);
        RollTaskTimer(world, slot, mind, type);
    }

    /// <summary>
    /// A planned goal taken up anew is planned again once its start is made (a fresh target and node roll, the spots given up tried again), so the plan
    /// it keeps (<see cref="Kept"/>) walks to where its act-out goes: the scorer clears a candidate's target before it is chosen and its finder draws
    /// it anew (<c>FUN_14050df10</c>). The choice's plan stays if this one fails.
    /// </summary>
    void PlanAnew(World world, int slot, AiMind mind, AiGoal goal, Blackboard board, TaskProfile profile)
    {
        if (!PlanContext.Stepped(goal)) return;

        var type = goal.Task.Type;
        float desire = Desire(world, TaskBehaviours.Of(type), type, profile, mind.Squad, board, mind, world.Characters.IdOf(slot), goal.Task.Target);
        var kept = PlanScratch;
        kept.Clear();
        kept.AddRange(mind.Plan);
        if (PlanContext.Local.Bind(this, world, slot, mind, board).TryPlan(goal, desire)) return;

        mind.Plan.Clear();
        mind.Plan.AddRange(kept);
    }

    /// <summary>
    /// The mind takes the goal and its behaviour (staying home on a claimed chair sits); what the last goal left is cleared: the wander radius, the
    /// sitting clip, the work it stopped and the follow target. Returns the behaviour.
    /// </summary>
    AiBehaviour Adopt(World world, int slot, AiMind mind, AiGoal goal, Blackboard board, TaskType type, AiBehaviour behaviour, bool fresh)
    {
        var table = world.Characters;

        // Staying home sits on the chair its squad claimed for it (the original's 43 operates home furniture, chairs among it); without one, or at a
        // workstation without power (221 has no plan there once home: state 93), it stands at home.
        if (type == TaskType.StayInHome && board.StaySeatClaims.Contains(slot) && !mind.SeatUnreachable && !board.UnpoweredSeats.Contains(slot))
            behaviour = AiBehaviour.Sit;
        if (behaviour == AiBehaviour.Investigate && (fresh || mind.Behaviour != AiBehaviour.Investigate))
            mind.LookAbout = Crime.CrimeSystem.FirstLookAboutSeconds;

        mind.Goal = goal;
        mind.Behaviour = behaviour;
        mind.Version = board.Version;
        mind.WanderRadius = 0;
        mind.ClearSeatPose();   // set again below while it stays on its chair
        if (behaviour is not (AiBehaviour.Relax or AiBehaviour.Sit) && table.Cold(slot) is { } coldClear)
            Production.FurnitureRegistry.ClearSeatClipStart(in table.Next[slot], coldClear);

        if (mind.WorkActive && behaviour != AiBehaviour.Work && !PretendsAtHome(board, slot, behaviour, type)) StopWork(table.Cold(slot), mind);

        mind.FollowTarget = CharacterId.None;   // set again below for a follow goal aimed at the squad's mission
        return behaviour;
    }

    /// <summary>
    /// It stopped working: the next pick is a new one, and the work clip (with its work events and the body's work hunger rate) goes.
    /// </summary>
    static void StopWork(CharacterCold? worker, AiMind mind)
    {
        mind.WorkActive = false;
        mind.WorkEpoch++;

        worker?.EndStandingWork(mind);
        mind.WorkClip = null;
        mind.WorkFunctionality = null;
    }

    /// <summary>
    /// The steps of the plan before the goal's own act-out: getting out of bed, sheathing and drawing (one think each), putting a carried body
    /// down, the walks home, out of the home and near the target, the ditch request, and a way through a locked door (the lock system's, <see cref="TakeDoorStep"/>). False when the
    /// step took the think (the act-out waits); <paramref name="behaviour"/> may become the walk home. A row the engine goal <paramref name="type"/>'s
    /// system registered (<see cref="DutyGoals.Register"/>: 78, 156, 200, 93 in some goals' plans) is that act-out's, never one of these, but a way
    /// through a door the lock system put in front of the plan (<see cref="IsDoorWay"/>).
    /// </summary>
    bool PlanStep(World world, int slot, AiMind mind, TaskType type, ref AiBehaviour behaviour)
    {
        var table = world.Characters;
        if (behaviour == AiBehaviour.Duty && _duties!.EntryOf(type)?.Acts(mind.Step) == true && !IsDoorWay(mind.Plan[0])) return true;

        // Steps of the plan before the goal's own act-out: getting out of bed, sheathing (one think each); the walk and the rest are the goal's.
        switch (mind.Step)
        {
            case TaskType.GetOutOfBed or TaskType.GetOutOfBedIfItsEmergency or TaskType.GetOutOfBedOnceHealed:
                Become(world, slot, CharacterTask.Idle);
                StepDone(mind);
                return false;
            case TaskType.UnequipWeapon:
                table.Cold(slot)!.DrawnWeapon = WeaponKinds.None;
                StepDone(mind);
                return false;
            case TaskType.EquipWeapon or TaskType.EquipCrossbow:
                EquipStep(world, slot, mind);
                return false;
            case TaskType.PutDownObject:
                // 69 Putting down before a goal that needs empty hands (list B !47): the serial step has the carry system put the body down
                // (PutDownForSteps); the step ends by its list A (!48 !47) once the hands are empty.
                Become(world, slot, CharacterTask.Idle);
                mind.PutDownRequest = true;
                PostSlot(_putDownMailbox, slot);
                Interlocked.Exchange(ref _puttingDown, 1);
                return false;
            case TaskType.GoHomebuilding:
            case TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast when mind.Plan.Count > 1 && mind.Plan[1].Type == TaskType.GoHomebuilding:
                // 19 Going home before the goal (43 Staying home and the like away from home): 19 does not act, so its walk step (1) runs first.
                if (mind.WorkActive) StopWork(table.Cold(slot), mind);
                behaviour = AiBehaviour.GoHome;
                break;
            case TaskType.TravelToTargetTown or TaskType.TravelToTargetTownFast:
                // 53 / 130 Task_TravelToTargetTown before the goal (39's and 36's plans): the travel walk (TownTravel), until its list A holds.
                behaviour = AiBehaviour.Travel;
                break;
            case TaskType.EnterBuilding:
                // 156 Task_EnterBuilding: the walk into its home building (the GoHome walk), done once inside.
                behaviour = AiBehaviour.GoHome;
                break;
            case TaskType.LeaveBuilding when mind.Squad.Ai?.Home is { } leaving && world.Sight.LocationBuildingOf(slot) == leaving.Key:
                // 200 Task_LeaveBuilding: to 1.1 of the door's span past its outer point (A + (A - B) x 1.1) of the home's first door, until outside.
                if (LeavePoint(world, leaving) is { } outside
                    && !GoToSpot(world, slot, mind, outside, GiveUp.Target, SpeedMode.Walk, slack: 10))
                {
                    return false;
                }

                break;
            case TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast or TaskType.FillMachine when mind.Plan[0].Target.Kind == Targets.Store:
                // Step 93 into the ditch target (rows 113, 114, 242), and the walk to it: the town duty system walks there and puts the carried items
                // in while the step runs (RunsDitchStep), then the AI plans again. Its walk under way goes on.
                if (Kidnap.TownDutySystem.Ditches(table.Next[slot], table.Cold(slot)!)) return false;

                mind.DitchRequest = true;
                Interlocked.Exchange(ref _ditchOrFetch, 1);
                Become(world, slot, CharacterTask.Idle);
                return false;
            case TaskType.MoveOnFreeWill or TaskType.MoveOnFreeWillFast or TaskType.CollectOutputResource when IsFetchStep(mind.Plan[0]):
                // Step 92 from row 94's loose item or storage, and the walk to it: the town duty system walks there and takes the item while the step
                // runs (RunsFetchStep), then the AI plans again. Its walk or pick-up under way goes on.
                if (Kidnap.TownDutySystem.Fetches(table.Next[slot], table.Cold(slot)!)) return false;

                mind.FetchRequest = true;
                Interlocked.Exchange(ref _ditchOrFetch, 1);
                Become(world, slot, CharacterTask.Idle);
                return false;
            case TaskType.UnlockDoor or TaskType.UnlockDoorHere or TaskType.BashDoor or TaskType.BashDoorHere or TaskType.PickLock
                or TaskType.CutLock:
                // A way through a locked door (TakeDoorStep): the lock system works it while the step runs; one it dropped or failed is over.
                if (table.Cold(slot)!.DoorWay is null) mind.Plan.RemoveAt(0);
                return false;
            case TaskType.GetNearTo when !mind.Plan[0].Target.IsNone:
                // 40 Following to within 10 of the plan's target, then the goal's own act-out.
                if (!GoToSpot(world, slot, mind, Flat(mind.Plan[0].Target.Position), GiveUp.Target, SpeedMode.Walk, slack: 10)) return false;

                break;
        }

        return true;
    }

    /// <summary>
    /// Task_EquipBestWeapon (6 melee only, 264 ranged only; <c>FUN_140346c30</c>, Verified): the matching weapon it carries comes out, else a
    /// person's fists (<see cref="CharacterCold.FistsDrawn"/>); the step is done.
    /// </summary>
    void EquipStep(World world, int slot, AiMind mind)
    {
        var table = world.Characters;
        var armed = table.Cold(slot)!;
        bool ranged = mind.Step == TaskType.EquipCrossbow;
        if (armed.Fighter is { } fighter)
            armed.DrawnWeapon = !ranged ? Combat.CombatSystem.MeleeDrawn(fighter) : fighter.Crossbow is not null ? BowHold : WeaponKinds.None;

        // Neither the back nor the hip gave one: an NPC of a non-player faction takes the first matching weapon of its inventory (s08-f09). A worn
        // unarmed weapon in hand is the melee weapon it chose (engine extension, docs/characters.md "Worn unarmed weapons").
        bool worn = !ranged && armed.Fighter?.Weapon is not null;
        if (armed.DrawnWeapon == WeaponKinds.None && !worn && DrawFromInventory(world, armed, ranged) && armed.Fighter is { } rebuilt)
            armed.DrawnWeapon = !ranged ? Combat.CombatSystem.MeleeDrawn(rebuilt) : rebuilt.Crossbow is not null ? BowHold : WeaponKinds.None;

        // Nothing matching drawn: the original equips the person's own FISTS weapon instead (docs/game/locks.md "Weapon in hand"). An animal's
        // hand is another field, not read here.
        if (armed.DrawnWeapon == WeaponKinds.None && armed.Fighter is not { IsAnimal: true }) armed.FistsDrawn = true;

        StepDone(mind);
    }

    /// <summary>
    /// Back from its town's time unloaded (<see cref="AiMind.Resume"/>, cleared here): it is already where the plan's walk ends, put there by the
    /// serial step when that is walkable. True when it is to be placed (the act-out waits).
    /// </summary>
    bool Resume(World world, int slot, AiMind mind, Blackboard board, TaskType type)
    {
        // Back from its town's time unloaded: it is already where the plan's walk ends (docs/simulation.md "Off-screen tier", residents'
        // schedule).
        mind.Resume = false;
        if (!IsWalk(mind.Step) || mind.Plan[0].Target.IsNone) return false;

        var end = mind.Plan[0].Target.Position;
        float ring = ResumeRing;

        // At a piece it pretend-operates the walk ends within the piece's reach of its marker (AtPiece), not on the piece.
        if (mind.Plan[0].Target.Kind == Targets.Seat && PretendedClaim(board, slot, type) is { } piece)
            (end, ring) = (_work.PieceMarkerOf(piece, world.Characters.Next[slot].Position, world.Walkability), _work.PieceRangeOf(piece));

        // On a ring round the spot by member (engine choice): members sharing a bed or node are not put on one point, where separation would
        // throw them off it.
        float angle = mind.MemberIndex * 2.39996f;
        end += new Vector3(StrictMathF.Sin(angle), 0, StrictMathF.Cos(angle)) * ring;
        var walk = world.Walkability;
        var at = !float.IsNaN(end.Y) && walk.FloorNear(end.X, end.Z, end.Y, FloorSlack) is { } floor ? floor
            : new Vector3(end.X, float.IsNaN(end.Y) ? walk.GroundHeight(end.X, end.Z) : end.Y, end.Z);

        // Only onto walkable ground and never past another's locked door: a spot it could not walk to either is left to the walk and its give-up
        // rule, and a lock to the walk that opens it. The serial step puts it there (after the movement, which steps from the last tick's place),
        // and it thinks again on the next tick, from the spot.
        if (!walk.IsWalkable(at.X, at.Z, at.Y) || LockedOut(world, slot, at)) return false;

        mind.PlaceAt = at;
        mind.Version = -1;
        PostSlot(_placeMailbox, slot);
        Interlocked.Exchange(ref _placing, 1);
        Become(world, slot, CharacterTask.Idle);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies in a building the character is not in whose locked doors are neither its own to unlock nor let it through
    /// (<see cref="Locks.LockSystem.WayThrough"/>).
    /// </summary>
    static bool LockedOut(World world, int slot, Vector3 at) =>
        DestinationAccess.BuildingAt(world, at) is { } inside && inside != world.Sight.LocationBuildingOf(slot) && world.Fixtures.IsShut(inside)
        && (world.SystemOf<Locks.LockSystem>()?.WayThrough(world, slot, inside) is not { } way || !Locks.LockSystem.Admits(way));

    /// <summary>
    /// The goal's own act-out by its behaviour (docs/game/ai-tasks.md): the task it maps to, the walk to its spot and what it does there.
    /// </summary>
    void ActOut(World world, int slot, AiMind mind, AiGoal goal, Blackboard board, TaskType type, AiBehaviour behaviour)
    {
        var table = world.Characters;
        // Only 215's formation and the travel steps cap the pace; a travel step's detour goes with the step.
        if (behaviour != AiBehaviour.Travel) table.Cold(slot)!.PaceCap = null;
        if (behaviour != AiBehaviour.Travel) TownTravel.Leave(mind);

        switch (behaviour)
        {
            case AiBehaviour.Mill:
                // Idleness is Task_Blank in the original: it stands where it is (the mover reset, CharMovement vslot 0x98 FUN_14065fc70, Verified);
                // no stroll.
                Become(world, slot, CharacterTask.Idle);
                break;
            case AiBehaviour.Follow:
                mind.FollowTarget = goal.Task.Target == TaskTargetType.SquadMission ? board.MissionTarget : CharacterId.None;
                Become(world, slot, CharacterTask.Follow);
                break;
            case AiBehaviour.Patrol:
                ActPatrol(world, slot, mind, board);
                break;
            case AiBehaviour.Sleep when table.Cold(slot)!.InSomething == Locks.HeldState.Bed:
                SleepInBed(world, slot, type);
                break;
            case AiBehaviour.Post:
            case AiBehaviour.Sleep:
            case AiBehaviour.GoHome:
                ActAtSpot(world, slot, mind, board, type, behaviour);
                break;
            case AiBehaviour.TownNode:
            case AiBehaviour.ToTown:
                ActInTown(world, slot, mind, board, behaviour);
                break;
            case AiBehaviour.Shop:
                ActShop(world, slot, mind, board);
                break;
            case AiBehaviour.PatrolTown:
                Patrol(world, slot, mind, board);
                break;
            case AiBehaviour.Work:
                ActWork(world, slot, mind, board, type);
                break;
            case AiBehaviour.Investigate:
                Investigate(world, slot, mind, board, type);
                break;
            case AiBehaviour.Assault:
                ActAssault(world, slot, mind, board);
                break;
            case AiBehaviour.Medic:
                ActMedic(world, slot, mind);
                break;
            case AiBehaviour.HealLegs:
                ActHealLegs(world, slot, mind);
                break;
            case AiBehaviour.Duty:
                ActDuty(world, slot, mind, goal);
                break;
            case AiBehaviour.SelfPreserve when GuardsTurret(mind):
                ActGuardTurret(world, slot, mind);
                break;
            case AiBehaviour.Fight:
            case AiBehaviour.SelfPreserve when mind.Step != TaskType.RunAway:
                ActFight(world, slot, mind, type, goal.Task.Target);
                break;
            case AiBehaviour.SelfPreserve:
            case AiBehaviour.Flee:
                // Task_Runaway: the serial flee step takes the request, stops a fight and starts the first run (FleeSystem), then hops until it is
                // safe. Stand from an old walk if not fleeing yet, so a cancelled flee request never leaves GoTo with Holds false.
                if (!table.Cold(slot)!.Fleeing && table.Next[slot].Task == (byte)CharacterTask.GoTo)
                    Become(world, slot, CharacterTask.Idle);
                RequestFlight(mind, slot, behaviour == AiBehaviour.SelfPreserve ? FleeAsk.Threat : FleeAsk.Enemies);
                break;
            case AiBehaviour.Travel:
                ActTravel(world, slot, mind, board, type);
                break;
            case AiBehaviour.Announce:
                ActAnnounce(world, slot, mind);
                break;
            case AiBehaviour.Relax:
            case AiBehaviour.Sit:
                ActSeated(world, slot, mind, board, type);
                break;
            case AiBehaviour.Crouch:
                // It stands where it is; the animation system plays the clip and sets the stance.
                Become(world, slot, CharacterTask.Idle);
                break;
            case AiBehaviour.Turret:
                ActTurret(world, slot, mind, board);
                break;
        }
    }

    /// <summary>
    /// A sleeper already in its bed: the goal takes the sleep as its own.
    /// </summary>
    static void SleepInBed(World world, int slot, TaskType type)
    {
        var table = world.Characters;

        // Lying in its bed. One loaded there, or laid in by the walk's end, sleeps by no start of this goal: the goal takes the sleep as its
        // own (the original's sleeper runs its plan's 98 Task_UseBed).
        if (table.Cold(slot)!.Running is not { Source: TaskSource.Goal } own || !own.Runs(CharacterTask.Sleep))
        {
            TaskStart.StartOwn(world, slot, new TaskRequest(CharacterTask.Sleep, type, TaskSource.Goal));
            SquadAutonomy.Stamp(world, slot);
        }
    }

    /// <summary>
    /// An assault: it stands, the member to attack picked for the serial step.
    /// </summary>
    void ActAssault(World world, int slot, AiMind mind, Blackboard board)
    {
        // Stands until the serial step sends the attack on the member picked (the combat system walks it there).
        Become(world, slot, CharacterTask.Idle);
        mind.AssaultTarget = AssaultTargetFor(world, slot, board);
        if (!mind.AssaultTarget.IsNone)
        {
            PostSlot(_assaultMailbox, slot);
            Interlocked.Exchange(ref _assaulting, 1);
        }
    }

    /// <summary>
    /// A medic: it stands, asking the serial step for a patient.
    /// </summary>
    void ActMedic(World world, int slot, AiMind mind)
    {
        // Stands while the serial step starts the treatment of the patient its finder gives then (FirstAidSystem.SendGoalTreatments).
        Become(world, slot, CharacterTask.Idle);
        mind.MedicAsk = true;
        _firstAid?.PostGoalTreatment(s_thinkPartition, slot);
        Interlocked.Exchange(ref _treating, 1);
    }

    /// <summary>
    /// An engine-acted goal (<see cref="AiBehaviour.Duty"/>): the one holding the character goes on as its system acts it out; a goal chosen anew
    /// stands on its row while the serial step asks the system to start it (<see cref="DutyGoals"/>); a code mod's on row 14
    /// (<see cref="StandOnIdleRow"/>).
    /// </summary>
    void ActDuty(World world, int slot, AiMind mind, AiGoal goal)
    {
        if (mind.Duty is { } running && DutyGoals.Same(running, goal)) return;

        if (_duties!.IsMod(goal.Task.Type)) StandOnIdleRow(world, slot);
        else Become(world, slot, CharacterTask.Idle);

        _duties.Ask(mind, slot, s_thinkPartition);
    }

    /// <summary>
    /// The travel goals: a travel step (53, 130: 39's, 36's and the travel goals' own plans) is <see cref="TownTravel"/>'s walk; 39 in its town
    /// stands; 215 under a campaign's war package is the formation's walk (<see cref="ActFormation"/>), elsewhere a trip to the mission town's
    /// centre.
    /// </summary>
    void ActTravel(World world, int slot, AiMind mind, Blackboard board, TaskType type)
    {
        if (type == TaskType.TravelToTargetPackage && PlatoonOf(world, mind.Squad) is { } platoon && MissionFormation.Runs(board, platoon))
        {
            ActFormation(world, slot, mind, board, platoon);
            return;
        }

        if (mind.Step is TaskType.TravelToTargetTown or TaskType.TravelToTargetTownFast)
        {
            _travel.Act(this, world, slot, mind, board, mind.Step);
            return;
        }

        // 39 in its town: its plan is the row alone, which neither acts nor has an effect, so no task starts (FUN_14050d540) and it stands.
        if (type == TaskType.WanderingTrader)
        {
            world.Characters.Cold(slot)!.PaceCap = null;
            TownTravel.Leave(mind);
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        // 215 outside a war package: to the mission town's centre; the goal is no longer wanted once inside the town (Desire).
        world.Characters.Cold(slot)!.PaceCap = null;
        TownTravel.Leave(mind);
        if (DestinationCentre(world, board) is not { } town) Become(world, slot, CharacterTask.Idle);
        else if (GoToSpot(world, slot, mind, town, GiveUp.Target, SpeedMode.Walk)) Become(world, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// A package's speed mode (vtable slot 3, <b>Verified</b> per class): 4 (no change) for the base package, patrols, bars, cannibals at home,
    /// prisoner gathering, the trader, occupation, the war base and <c>Contract_Timed</c>; 2 for <c>RetreatAndRefresh</c>,
    /// <c>GoOutOnPatrol_Running</c>, <c>Contract_UntilExSlave</c>, <c>Contract_UntilOutOfDanger</c>, the passing assault and the war assaults; 1
    /// for <c>Contract_HiredAlly</c>, both base defences, the cannibal retreats and the refugee; 0 for the slaver shipping. A class Meitou does not
    /// build reads 4 (engine choice).
    /// </summary>
    internal static int PackageSpeed(AiPackage package) => PackageClasses.Of(package.Signal) switch
    {
        PackageClass.Retreat or PackageClass.PatrolRunning or PackageClass.PassingAssault => 2,
        PackageClass.WarAssault or PackageClass.WarAssaultCannibal => 2,
        PackageClass.CannibalRetreat or PackageClass.Refugee or PackageClass.CampaignDefend => 1,
        PackageClass.SlaverShipping => 0,
        PackageClass.Contract => package.Signal switch
        {
            12 or 15 => 1,
            UntilExSlaveSignal or UntilOutOfDangerSignal => 2,
            _ => 4,
        },
        _ => 4,
    };

    /// <summary>
    /// The running package starts again (its vtable <c>+0x30</c>, as a travel step with no town calls it): its class's start
    /// (<see cref="Rules.Started"/>; the base class's sets nothing Meitou keeps, its mission town being the home town).
    /// </summary>
    internal void RestartPackage(World world, Squad squad)
    {
        if (squad.Ai is not { Current: { } running } board) return;

        var kind = board.Contract is not null ? PackageClasses.OfOverride(running.Signal) : PackageClasses.Of(running.Signal);
        _rules.Bind(this, world, squad);
        _rules.Started(board, running, kind);
    }

    /// <summary>
    /// The running package's path-impossible call (vtable <c>+0x10</c>, <b>Verified</b> per class): the trader starts again (<c>FUN_140286730</c>, a
    /// new town); the bar classes' (<c>FUN_140295990</c>) only move a hand between their own maps, and every other class's does nothing
    /// (<c>FUN_140285870</c>).
    /// </summary>
    internal void PathImpossible(World world, Squad squad)
    {
        if (squad.Ai is { CurrentClass: PackageClass.WanderingTrader }) RestartPackage(world, squad);
    }

    /// <summary>
    /// A patrol (<c>Task_Patrol</c>'s move, docs/game/factions-squads-towns.md "Patrol task"): the leader walks to the patrol point exactly, which
    /// the population's patrol step keeps in <see cref="Squad.PatrolPoint"/> and redraws once it is reached; until the first is drawn it stands.
    /// The others follow. Under a running patrol package the leader runs (<c>GoOutOnPatrol_Running</c>'s speed mode 2, <c>FUN_140289cb0</c>; the
    /// other packages' 4 changes nothing).
    /// </summary>
    static void ActPatrol(World world, int slot, AiMind mind, Blackboard board)
    {
        var table = world.Characters;
        bool leader = PopulationSystem.ActingLeaderOf(world, mind.Squad) == table.IdOf(slot);
        if (!leader)
        {
            Become(world, slot, CharacterTask.Follow);
            return;
        }

        // Until the first point is drawn, and once the move to this one is over (arrived, given up or stopped: Task_Patrol's update draws the next
        // when its mover is idle, reached or failed, FUN_1405c6b30 mode 1), it stands until the population draws again, the next tick
        // (PopulationSystem.PatrolWaiting).
        if (mind.Squad.PatrolPoint is not { } point || PatrolMoveOver(table.Next[slot], point))
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        WalkTo(world, slot, point, board.CurrentClass == PackageClass.PatrolRunning ? SpeedMode.Run : SpeedMode.Walk);
    }

    /// <summary>
    /// Whether a patrol leader's move to <paramref name="point"/> is over: its walk went there (the goal it keeps) and it walks no more, so it
    /// arrived, gave the walk up (no way there, blocked) or was stopped (<c>FUN_1405c6b30</c> mode 1 goes on when <c>CharMovement</c> slot
    /// <c>0x50</c>, <c>0x60</c> or <c>0xd8</c> holds, <b>Verified</b>; read as a failed path, an arrival and no path, <b>Observed</b>).
    /// </summary>
    internal static bool PatrolMoveOver(in CharacterHot leader, Vector2 point) =>
        leader.Task != (byte)CharacterTask.GoTo && Vector2.DistanceSquared(leader.Goal, point) < 1;

    /// <summary>
    /// The speed mode of the walk to a spot: the mover's own on the step 156 Entering building, which writes the running package's mode into it
    /// first (<see cref="MoveStart.EnterBuilding"/>); a jog on the fast rows home, else a walk.
    /// </summary>
    static byte SpotMode(CharacterCold cold, AiMind mind, TaskType type)
    {
        if (mind.Step == TaskType.EnterBuilding) return MoveStart.EnterBuilding(cold);

        return type is TaskType.RunAwayHometown or TaskType.TravelToTargetTownFast ? SpeedMode.Run : SpeedMode.Walk;
    }

    /// <summary>
    /// The walk to its spot (a post, a bed, home; going to bed without a bed spot at home an occupier's bed of the town it holds), then resting or
    /// standing there, laid in its bed by the serial step, facing out of the gate or its node's way.
    /// </summary>
    void ActAtSpot(World world, int slot, AiMind mind, Blackboard board, TaskType type, AiBehaviour behaviour)
    {
        var table = world.Characters;

        // Going to bed without a bed spot at home: an occupier's bed of the town it holds, else the NPC bed search.
        var spare = behaviour == AiBehaviour.Sleep && type is TaskType.GoHomeAndGoToBed or TaskType.GoHomeAndGoToBedSecure
            ? SpareBed(world, board, mind, slot) : null;
        var (target, home, floor, facing, watch) = spare is not null
            ? (Flat(spare.Position), true, spare.Position.Y, (float?)null, false)
            : SpotFor(world, slot, mind, board, behaviour, type);
        byte speed = SpotMode(table.Cold(slot)!, mind, type);
        bool there = GoToSpot(world, slot, mind, target, home ? GiveUp.Home : GiveUp.Post, speed, height: floor);

        // The walk home is over, arrived or given up: the next one finds its town anew, as a new task of the original's (RetreatPoint).
        if (behaviour == AiBehaviour.GoHome && (there || !mind.Walking)) mind.Target = null;
        if (!there) return;

        bool liesDown = type == TaskType.SleepOnFloor && table.Next[slot].Task != (byte)CharacterTask.Rest;
        Become(world, slot, behaviour == AiBehaviour.Sleep ? CharacterTask.Rest : CharacterTask.Idle);

        // At its home's bed: the serial step lies it in (Task_UseBed via 98 Sleeping); resting on the floor stays the fallback when no
        // bed is free.
        if (behaviour == AiBehaviour.Sleep && home && floor is not null && (spare?.Id ?? HomeBedOf(world, board, mind, slot, type)) is { } bed)
        {
            mind.BedAt = bed;
            PostSlot(_bedMailbox, slot);
            Interlocked.Exchange(ref _bedding, 1);
        }

        if (watch && mind.Step == TaskType.StandAtNode) Watch(world, slot, facing);
        else if (facing is { } yaw) table.Next[slot].Yaw = yaw;   // at a node, facing its way
        else if (liesDown) table.Next[slot].Yaw = SleepFacing(world, slot);
    }

    /// <summary>
    /// The heading a floor sleeper (175 Sleeping on ground) lies down facing: Task_SleepOnFloor's start (<c>FUN_140348170</c>, <b>Verified</b>)
    /// draws x and z each uniform in -1..1 and turns the character to that direction at once (CharMovement vfunc <c>0x30</c> faceDirection,
    /// <c>FUN_140665250</c>, which writes the heading), so a pack lying down where it spawned faces every way.
    /// </summary>
    static float SleepFacing(World world, int slot)
    {
        var id = world.Characters.IdOf(slot);
        ulong roll = Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Think, SeedSalts.AiSleepFacing ^ (ulong)world.Tick << 8);
        float x = 2 * Rng.Float(roll) - 1;
        float z = 2 * Rng.Float(Rng.Mix(roll)) - 1;

        return StrictMathF.Atan2(x, z);
    }

    /// <summary>
    /// Whether a character standing at the spot watches who it senses: a shopkeeper node or a guard post (node types 0 and 2, <c>FUN_14034d7c0</c>).
    /// </summary>
    static bool Watches(HomeSpot spot) => spot.Kind is HomeSpotKind.Shopkeeper or HomeSpotKind.Guard;

    /// <summary>
    /// <c>Task_StandAtNode</c>'s update at a shopkeeper node or a guard post (<c>FUN_140354b90</c> -> <c>FUN_14034d7c0</c>, <b>Verified</b>): it looks
    /// at the first sensed character it watches (<see cref="Watched"/>), else faces the node's way (the barman over his counter). The look
    /// (Character vfunc <c>0x3b0</c>, <c>FUN_1405c9e70</c>) turns a human's head while the place is within 90 degrees of its heading
    /// (<c>AnimationClassHuman</c> vfunc <c>0xb8</c>, <c>FUN_1405b8430</c>, the <c>head turning</c> clip), else its body (<c>CharMovement</c> vfunc
    /// <c>0x38</c>), and an animal's not at all (the base <c>AnimationClass</c> slot returns 1). The head turn is not simulated: the body keeps its
    /// heading.
    /// </summary>
    static void Watch(World world, int slot, float? nodeYaw)
    {
        var table = world.Characters;
        ref var self = ref table.Next[slot];

        if (Watched(world, slot) is not { } at)
        {
            if (nodeYaw is { } yaw) self.Yaw = yaw;
            return;
        }
        if (SquadRegistry.IsAnimal(table.Cold(slot)!)) return;

        var gap = at - self.Position;
        if (gap.X * gap.X + gap.Z * gap.Z < 1e-4f) return;

        float toward = StrictMathF.Atan2(gap.X, gap.Z);
        if (MathF.Abs(Session.Interp.WrapAngle(toward - self.Yaw)) > MathF.PI / 2) self.Yaw = toward;
    }

    /// <summary>
    /// Where the first sensed character a node watcher looks at stands (<c>FUN_140853960</c> with masks 6 and 0x688, <b>Verified</b>): tagged neutral
    /// or enemy, not down (bit 3), not of NPC class law enforcement or military (bit 7), not imprisoned (bit 9) and not of the watcher's faction
    /// (bit 10); its place now when heard at the last look (entry <c>+0x39</c>), else where it was last sensed. The entries are taken in slot order
    /// (the original's list is a hash container's); null for none.
    /// </summary>
    static Vector3? Watched(World world, int slot)
    {
        if (world.SystemOf<AggroSystem>()?.SensesOf(slot) is not { } senses) return null;

        var table = world.Characters;
        int faction = table.Cold(slot)!.Faction;
        foreach (var e in senses.Entries)
        {
            if ((e.Tags & (SenseTag.Neutral | SenseTag.Enemy)) == 0 || (e.Tags & (SenseTag.Ko | SenseTag.Imprisoned)) != 0) continue;
            if (!table.TryResolveNext(new CharacterId(e.Target, e.Generation), out int t) || table.Cold(t) is not { } tc) continue;
            if (tc.Faction == faction || tc.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Military) continue;

            return e.Heard ? table.Previous[t].Position : e.Place;
        }

        return null;
    }

    /// <summary>
    /// The town goals' walk to their target (a node, an outpost's building, the town): the target is found once per goal.
    /// </summary>
    void ActInTown(World world, int slot, AiMind mind, Blackboard board, AiBehaviour behaviour)
    {
        var table = world.Characters;

        // An outpost's building no longer offered since the walker drew it (locked, private, gone): drawn again (engine choice; the squad keeps
        // to the player's locks).
        bool withdrawn = behaviour == AiBehaviour.TownNode && mind.Target is { } drawn && NoLongerOffered(world, board.HomeTown, drawn);
        if (withdrawn) mind.Target = null;

        mind.Target ??= TargetFor(world, table.IdOf(slot), behaviour, board.HomeTown, mind)
            ?? (behaviour == AiBehaviour.TownNode ? OccupiedSpot(world, board, table.IdOf(slot)) : null);

        if (mind.Target is not { } goTo) Become(world, slot, CharacterTask.Idle);
        // a building the player built: near its origin, on any floor
        else if (GoToSpot(world, slot, mind, Flat(goTo), GiveUp.Target, SpeedMode.Walk,
            float.IsNaN(goTo.Y) ? WorkReach : 0, behaviour == AiBehaviour.ToTown || float.IsNaN(goTo.Y) ? null : goTo.Y))
        {
            Become(world, slot, CharacterTask.Idle);
        }
    }

    /// <summary>
    /// The workers' goals (189, 190): the workplace its plan works at (else the one whose slot it holds, else a pick) and its clip, functionality
    /// and hunger rate; at the building (or the plan step's), facing it at its work clip, working the machine.
    /// </summary>
    void ActWork(World world, int slot, AiMind mind, Blackboard board, TaskType type)
    {
        var table = world.Characters;
        ref var n = ref table.Next[slot];
        mind.WorkOperate = null;
        mind.CollectFrom = null;
        mind.FillTo = null;

        // The plan's workplace, whose slot it holds from the next claim on (ClaimWork), wins over the target it had.
        var town = WorkTownOf(mind);
        var planned = PlannedWork(mind, town);
        var workplace = planned ?? mind.WorkPost;
        if (workplace is not null && mind.Target is { } aim && (aim.X != workplace.Position.X || aim.Z != workplace.Position.Z)) mind.Target = null;
        if (mind.Target is null) PickWorkplace(world, slot, mind, workplace, type);

        var stepAt = StepBuilding(mind, town, planned);
        Vector3? working = stepAt is not null && stepAt != mind.WorkBuilding
            ? new Vector3(stepAt.Position.X, float.NaN, stepAt.Position.Z) : mind.Target;
        var aimed = stepAt is not null && stepAt != mind.WorkBuilding ? stepAt : mind.WorkBuilding;
        mind.WorkRange = aimed is null ? WorkReach : WorkRangeOf(aimed);

        if (working is not { } workAt)
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        // It walks to the building's use node nearest it, and its reach is measured from there (getPositionMarker).
        var marker = aimed is null ? workAt : WorkMarker(world, aimed, n.Position);
        if (aimed is not null && NearWork(in n, marker, mind.WorkRange) && BehindWall(world, aimed, n.Position))
        {
            GoRoundTo(world, slot, mind, marker, GiveUp.Target);
            return;
        }

        if (!ArrivedAtWork(in n, mind, marker) && !GoToSpot(world, slot, mind, Flat(marker), GiveUp.Target, SpeedMode.Walk, mind.WorkRange))
            return;

        // At the building: facing it, at its work clip.
        Become(world, slot, CharacterTask.Idle);
        var face = workAt - n.Position;
        if (face.X * face.X + face.Z * face.Z > 1e-4f) n.Yaw = StrictMathF.Atan2(face.X, face.Z);

        bool farmIdle = stepAt is not null && mind.Step is TaskType.OperateMachinery or TaskType.PretendToOperateMachinery
            && !FarmNeedsWork(world, stepAt);
        if (table.Cold(slot) is { } workerCold)
        {
            if (farmIdle)
            {
                workerCold.EndStandingWork(mind);
            }
            else
            {
                workerCold.ActionClip = mind.WorkClip;
                workerCold.ActionWork = StandingWork(mind.WorkFunctionality, mind.WorkClip, _work.ToolOf(mind.WorkFunctionality));
            }
        }

        WorkAtMachine(mind, type, stepAt);
    }

    /// <summary>
    /// A worker without a target takes up work again (a new pick when it was working): at <paramref name="workplace"/>, else at one picked, with the
    /// building's clip, functionality, hunger rate and owner.
    /// </summary>
    void PickWorkplace(World world, int slot, AiMind mind, TownBuilding? workplace, TaskType type)
    {
        var table = world.Characters;
        if (mind.WorkActive) mind.WorkEpoch++;

        mind.WorkActive = true;
        var town = WorkTownOf(mind);
        if ((workplace ?? PickWork(world, table.IdOf(slot), town, mind.WorkEpoch, type)) is not { } building) return;

        mind.Target = new Vector3(building.Position.X, float.NaN, building.Position.Z);
        mind.WorkClip = _work.ClipOf(building);
        mind.WorkFunctionality = _work.FunctionalityOf(building);
        mind.WorkHungerRate = _work.HungerRateOf(building);
        mind.WorkBuilding = building;
        mind.WorkOwner = town.Owner(world, data);
    }

    /// <summary>
    /// Task_InvestigateAlarms: within 100 of the alarm it stops and faces it (the serial step counts the look-about down); else it runs to 30 short
    /// of it, on its side.
    /// </summary>
    void Investigate(World world, int slot, AiMind mind, Blackboard board, TaskType type)
    {
        ref var n = ref world.Characters.Next[slot];

        if (AlarmOf(world, slot, type) is not { } alarm)
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        var gap = n.Position - alarm.Position;

        if (gap.LengthSquared() <= Crime.CrimeSystem.AlarmLookRange * Crime.CrimeSystem.AlarmLookRange)
        {
            if (mind.Walking || n.Task == (byte)CharacterTask.Rest) Become(world, slot, CharacterTask.Idle);

            mind.Walking = false;
            if (gap.X * gap.X + gap.Z * gap.Z > 1e-4f) n.Yaw = StrictMathF.Atan2(-gap.X, -gap.Z);

            return;
        }

        var side = Flat(gap);
        var spot = Flat(alarm.Position)
            + (side.LengthSquared() > 1e-4f ? Vector2.Normalize(side) : Vector2.UnitX) * Crime.CrimeSystem.AlarmApproach;
        GoToSpot(world, slot, mind, spot, GiveUp.Target, SpeedMode.Free);   // the update sets the mover's mode 2 (FUN_140354260, Verified)
    }

    /// <summary>
    /// The alarm an investigator answers (<see cref="Crime.CrimeSystem.InvestigatedAlarm"/>): the nearest in reach of the town it stands in,
    /// for goal 210 only its own faction's (<see cref="Crime.CrimeSystem.AlarmFor"/>). The town is worked out only with an alarm in reach. A guard
    /// (<c>Task_InvestigateAlarms</c> <c>FUN_140354260</c>) and a sleeper (<c>FUN_1405a0b50</c>) both read their own status town's alarms.
    /// </summary>
    internal Crime.TownAlarm? AlarmOf(World world, int slot, TaskType type)
    {
        var at = world.Characters.Previous[slot].Position;
        if (Crimes is not { } crimes || !crimes.AnyAlarmNear(at) || world.Characters.Cold(slot) is not { } cold) return null;

        return crimes.InvestigatedAlarm(world, slot, cold, type, at);
    }

    /// <summary>
    /// Relaxing and sitting: at its claimed seat (a chair or throne, else a node; a training dummy is stood at), on the chair's origin facing its
    /// way, a workstation pretend-operated.
    /// </summary>
    void ActSeated(World world, int slot, AiMind mind, Blackboard board, TaskType type)
    {
        mind.PretendAt = null;
        bool sittingClaim = type is TaskType.SitAround or TaskType.SitOnThrone;
        if (!SeatClaimOf(world, slot, mind, board, sittingClaim, out bool claim, out var claimed)) return;

        var cold = world.Characters.Cold(slot)!;
        var hold = mind.SharedSeatOf(sittingClaim);
        if (claim && hold is not null && !Production.FurnitureRegistry.IsRestingCandidate(cold))
        {
            AbandonSeat(world, slot, sitting: sittingClaim);
            return;
        }

        bool chair = claimed.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat;
        bool pretended = Pretended(claimed.Kind);
        if (!claim || !AtClaimedSeat(world, slot, mind, claimed, hold, chair, pretended))
        {
            LeaveSeatPose(world, slot, cold);
            return;
        }

        if (chair) SitOnChair(world, slot, mind, cold, claimed, hold);
        if (pretended) PretendOperate(world, slot, mind, claimed);
        Become(world, slot, pretended || StandsAtTable(board, type) ? CharacterTask.Idle : CharacterTask.Rest);
    }

    /// <summary>
    /// <see cref="ActSeated"/>'s claimed seat (a chair or throne, else a node; a training dummy is stood at): <paramref name="claim"/> says whether
    /// the character has one. False: the claim was given up here and the character already acted, because the idle-seat filters refuse the piece
    /// now, or a character took the player-built piece by an order or job since the claim.
    /// </summary>
    bool SeatClaimOf(World world, int slot, AiMind mind, Blackboard board, bool sittingClaim, out bool claim, out HomeSpot claimed)
    {
        var id = world.Characters.IdOf(slot);
        if (!sittingClaim)
        {
            claim = board.SeatClaims.TryGetValue(slot, out claimed);
            if (!claim || !board.SeatClaimBuildings.TryGetValue(slot, out var building)) return true;
            if (world.IdleSeats.Allows(world, id, building, claimed)) return true;

            AbandonSeat(world, slot, sitting: false);
            return false;
        }

        claim = board.SitClaims.TryGetValue(slot, out var sitting);
        claimed = claim ? sitting.Spot : default;
        if (!claim) return true;

        if (!world.IdleSeats.Allows(world, id, sitting.Building, claimed))
        {
            AbandonSeat(world, slot, sitting: true);
            return false;
        }

        // A piece the player built that a character took by an order or job since the claim: given up at once, so two never share it.
        if (TownPlaceClaims.TakenByOrder(world, sitting))
        {
            mind.SeatUnreachable = true;
            Become(world, slot, CharacterTask.Idle);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the character of <see cref="ActSeated"/> is at its claimed piece, walking there otherwise: a pretend-operated one by
    /// <see cref="AtPiece"/>, a seat by <see cref="AtSeat"/>, at its held node when the seat is shared.
    /// </summary>
    bool AtClaimedSeat(World world, int slot, AiMind mind, HomeSpot claimed, SharedSeatHold? hold, bool chair, bool pretended)
    {
        if (pretended) return AtPiece(world, slot, mind, claimed);

        return AtSeat(world, slot, mind, claimed, hold?.Position ?? claimed.Position, chair);
    }

    /// <summary>
    /// A character of <see cref="ActSeated"/> with no seat, or not at it yet: its sitting clip's start is cleared and it stops resting.
    /// </summary>
    void LeaveSeatPose(World world, int slot, CharacterCold cold)
    {
        ref var n = ref world.Characters.Next[slot];
        Production.FurnitureRegistry.ClearSeatClipStart(in n, cold);
        if (n.Task == (byte)CharacterTask.Rest) Become(world, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// Puts the character of <see cref="ActSeated"/> on its chair or throne: on its node of a shared seat, with that node's clip on the seat's
    /// shared clock, else on the seat's origin.
    /// </summary>
    static void SitOnChair(World world, int slot, AiMind mind, CharacterCold cold, HomeSpot claimed, SharedSeatHold? hold)
    {
        ref var n = ref world.Characters.Next[slot];
        if (hold is { } h)
        {
            n.Position = h.Position;
            n.Yaw = world.BenchFacingFix ? h.Yaw : h.FaithfulYaw;
            mind.SitClip = h.Clip;
            cold.OperateClipStart = world.Furniture.ReadSeatClock(h.Key, world.Tick) ?? cold.OperateClipStart ?? world.Tick;
        }
        else
        {
            // On the seat's origin, with no offset, facing its way (docs/game/ai-tasks.md "Chairs"): the sitting clip carries the pose.
            n.Position = claimed.Position;
            n.Yaw = world.BenchFacingFix ? claimed.Yaw : claimed.FaithfulYaw;
            mind.SitClip = claimed.SitClip;
            Production.FurnitureRegistry.ClearSeatClipStart(in n, cold);
        }

        mind.SitTool = claimed.SitTool;
        mind.SitHungerRate = claimed.HungerRate;
    }

    /// <summary>
    /// Abandons the AI's own seat task, standing up or cancelling its walk, without touching a player's order or a mod's explicit task.
    /// Privacy is not a pathfinding failure: the chooser may take another seat as soon as the next claim is available.
    /// </summary>
    internal static void AbandonSeat(World world, int slot, bool sitting)
    {
        TownPlaceClaims.ReleaseAiHold(world, slot, sitting);

        if ((uint)slot >= (uint)world.Characters.HighWater || !world.Characters.Next[slot].Alive
            || world.Characters.Cold(slot) is not { Ai: { } mind, Running: { Source: TaskSource.Goal } running } cold) return;

        ref readonly var n = ref world.Characters.Next[slot];
        var type = mind.Goal?.Task.Type;
        if (running.Row != type || !running.Runs((CharacterTask)n.Task) || !Holds(in n, cold)) return;
        if (mind.PlayerSide && !mind.Owns(running)) return;
        bool ownsSeat = sitting ? type is TaskType.SitAround or TaskType.SitOnThrone
            : (type is TaskType.RelaxInTownPackage or TaskType.StayInHome) && (mind.Behaviour is AiBehaviour.Relax or AiBehaviour.Sit);
        if (!ownsSeat) return;

        mind.ClearSeatPose();
        if (mind.WorkActive) StopWork(cold, mind);
        mind.PretendAt = null;
        mind.Walking = false;
        mind.Replan = true;
        Become(world, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// Whether relaxing stands at its spot: at an outdoor table, which has no seats. Row 214 operates the piece (row 87): one whose functionality
    /// names a clip is pretend-operated at it (a Campfire's <c>medic</c>, #2196), one with none (a <c>table</c>) is stood at, so the relaxer does
    /// not sit down there. Sitting cleared the finished walk's arrival short of the piece, so it walked and sat again every 15 ticks (#1758).
    /// </summary>
    static bool StandsAtTable(Blackboard board, TaskType type) => type == TaskType.RelaxInTownPackage && board.Home is { IsOutdoorTable: true };

    /// <summary>
    /// Whether an autonomous AI sitter is physically resting on <paramref name="seatAt"/> (the one arrival test shared by <see cref="AtSeat"/> and
    /// <see cref="Production.ProductionSystem.FurnitureUsers"/>).
    /// </summary>
    internal static bool IsSeatedAt(in CharacterHot n, AiMind mind, Vector3 seatAt) =>
        n.Task == (byte)CharacterTask.Rest && !mind.Walking
        && Vector2.DistanceSquared(Flat(n.Position), Flat(seatAt)) < 1
        && MathF.Abs(n.Position.Y - seatAt.Y) <= FloorSlack;

    /// <summary>
    /// Walks to a claimed seat or node; true once there: on its chair already (moved onto it by <see cref="ActSeated"/>, off the floor point the
    /// walk ended at), else at the spot. A chair is a building target, so a walk that ended short of it is no arrival: it must end within the
    /// seat's <c>use range</c> and on its floor (docs/game/ai-tasks.md "Chairs"), else it counts as a failed walk; before, a walk that ended on the
    /// floor above sat it down through the floor (#2024).
    /// </summary>
    bool AtSeat(World world, int slot, AiMind mind, HomeSpot seat, Vector3 seatAt, bool chair)
    {
        ref var n = ref world.Characters.Next[slot];
        if (chair && IsSeatedAt(in n, mind, seatAt)) return true;

        float reach = chair ? _work.PieceRangeOf(seat) : 0;
        return GoToSpot(world, slot, mind, Flat(seatAt), GiveUp.Seat, SpeedMode.Walk, height: seatAt.Y, reach: reach);
    }

    /// <summary>
    /// Walks to a workstation or training dummy it pretend-operates; true once there, then facing it. Row 221 runs <c>Task_OperateMachine</c> as 87
    /// does, so it stands as a town worker at a workplace (docs/game/buildings-production.md "Work distance"): it walks to the piece's use node
    /// nearest it (the piece's origin without one) and is there within the functionality's <c>use range</c> of it, twice that once stopped, at the
    /// piece's height and with no wall between (<see cref="ReachesPiece"/>); not on the origin, where it stood in a campfire (#1151). A walk that
    /// ended out of that reach or on another floor failed, as a chair's (<see cref="AtSeat"/>): a thief trained under a dummy one level up (#4293).
    /// </summary>
    bool AtPiece(World world, int slot, AiMind mind, HomeSpot piece)
    {
        ref var n = ref world.Characters.Next[slot];
        if (!ReachesPiece(world, in n, piece))
        {
            var marker = _work.PieceMarkerOf(piece, n.Position, world.Walkability);
            float reach = _work.PieceRangeOf(piece);
            if (NearWork(in n, marker, reach) && Construction.SiteReach.ThroughWall(world, piece.Position, n.Position))
            {
                GoRoundTo(world, slot, mind, marker, GiveUp.Seat);
                return false;
            }

            if (!GoToSpot(world, slot, mind, Flat(marker), GiveUp.Seat, SpeedMode.Walk, reach, marker.Y, arrive: reach, reach: reach)) return false;
        }

        mind.Walking = false;
        mind.FailedWalks = 0;
        var face = piece.Position - n.Position;
        if (face.X * face.X + face.Z * face.Z > 1e-4f) n.Yaw = StrictMathF.Atan2(face.X, face.Z);
        return true;
    }

    /// <summary>
    /// Whether a character is where it pretend-operates <paramref name="piece"/> from: within the piece's reach of its marker (<see cref="AtWork"/>),
    /// at the piece's height, and not outside the wall of the house it stands in
    /// (<see cref="Construction.SiteReach.ThroughWall(World, Vector3, Vector3)"/>).
    /// </summary>
    bool ReachesPiece(World world, in CharacterHot n, HomeSpot piece)
    {
        var marker = _work.PieceMarkerOf(piece, n.Position, world.Walkability);
        return MathF.Abs(n.Position.Y - marker.Y) < Construction.SiteReach.HeightLimit(false, piece.Piece is not null)
            && AtWork(in n, marker, _work.PieceRangeOf(piece))
            && !Construction.SiteReach.ThroughWall(world, piece.Position, n.Position);
    }

    /// <summary>
    /// Walks a worker outside a house's wall to <paramref name="marker"/> inside, onto the spot itself: a walk that may end anywhere within the
    /// work reach would end at the wall. One that ended short of the spot counts as failed (<see cref="GoToSpot"/>).
    /// </summary>
    void GoRoundTo(World world, int slot, AiMind mind, Vector3 marker, GiveUp giveUp) =>
        GoToSpot(world, slot, mind, Flat(marker), giveUp, SpeedMode.Walk, height: marker.Y, reach: MovementSystem.SpotArrive);

    /// <summary>
    /// A turret guard: runs to the gun of the turret its squad claimed for it, facing its way; without one it stands. The move-task start
    /// (<c>FUN_140332390</c>, <b>Verified</b>) sets an NPC's move to run (mode 2) when its target is a building whose use task (vfunc <c>0x418</c>) is
    /// 146, which <c>TurretBuilding</c> returns (<c>FUN_140440550</c>).
    /// </summary>
    void ActTurret(World world, int slot, AiMind mind, Blackboard board)
    {
        var table = world.Characters;

        if (board.TurretClaims.TryGetValue(slot, out int t) && (uint)t < (uint)board.Turrets.Count && board.Turrets[t].Turret is { } turret)
        {
            if (GoToTurret(world, slot, mind, turret))
            {
                table.Next[slot].Yaw = turret.Yaw;   // at the gun, facing its way
                Become(world, slot, CharacterTask.Idle);
            }
        }
        else Become(world, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// Walks a gunner to its turret's spot (<see cref="TurretSpot"/>); true once it is there, or stands within the turret's reach
    /// (<see cref="StandsAtTurret"/>).
    /// </summary>
    bool GoToTurret(World world, int slot, AiMind mind, in TurretPost turret)
    {
        if (StandsAtTurret(world, world.Characters.Next[slot], turret))
        {
            mind.Walking = false;
            mind.FailedWalks = 0;
            return true;
        }

        var spot = TurretSpot(world, turret);

        return GoToSpot(world, slot, mind, Flat(spot), GiveUp.Post, SpeedMode.Free, TurretSlack, spot.Y);
    }

    /// <summary>
    /// Whether a character that is not on a walk stands within a turret's reach (<see cref="Combat.TurretReach.Within"/>, the range doubled as for
    /// one that has stopped): the original's arrival at a turret (<c>isAtLocation</c>'s object branch), which its gunner step then mans from
    /// (<see cref="Combat.TurretManning"/> asks the same), so one whose walk ended under its turret's embrasure is not walked there again. A
    /// gunner on its walk goes on to its spot (engine choice: the original's stops where its walk enters the range).
    /// </summary>
    internal static bool StandsAtTurret(World world, in CharacterHot n, in TurretPost turret) =>
        n.Task != (byte)CharacterTask.GoTo && Combat.TurretReach.Within(world, n.Position, turret, stopped: true);

    /// <summary>
    /// The height 156 Entering building walks to: the home's own (its ground floor), so the walk ends in its room and not on a level over the home's
    /// point that is no indoor volume, where 107 never holds (<b>engine choice</b>; <b>Observed</b>, #1369's save: a Bughouse member stood there all
    /// night, its lock-up never started). Null for the other walks home.
    /// </summary>
    static float? EnterFloor(AiMind mind, TownBuilding home) => mind.Step == TaskType.EnterBuilding ? home.Position.Y : null;

    /// <summary>
    /// Where a goal is acted out: a node of the home building by goal (shopkeeper, guard, throne, general; any node when the home has none of that
    /// kind), a bed for sleep (the home itself when it has no bed), the home or the town for going home; else (no home, or its spots kept failing)
    /// the character's post. True in <c>Home</c> when the spot is the home's; <c>Floor</c> is the height of a node or bed (so the walk ends on the
    /// floor it is on, not on the ground below); <c>Yaw</c> the way a node faces, which the character turns to on arriving; <c>Watch</c> when the
    /// spot is a shopkeeper node or a guard post, where the character watches who it senses (<see cref="Watch"/>).
    /// </summary>
    (Vector2 Target, bool Home, float? Floor, float? Yaw, bool Watch) SpotFor(World world, int slot, AiMind mind, Blackboard board,
        AiBehaviour behaviour, TaskType type)
    {
        if (behaviour == AiBehaviour.GoHome)
        {
            // Retreating (128) and Retreating fast (127) walk to the home town's waypoint outside its gates (FUN_14033dd70 -> Town vfunc 0x38), never
            // to a building.
            if (type is TaskType.RetreatHometown or TaskType.RunAwayHometown && RetreatPoint(world, slot, mind, board) is { } waypoint)
                return (waypoint, true, null, null, false);

            var goHome = type == TaskType.StayInHome ? board.OwnHome ?? board.Home : board.Home;
            if (goHome is { } h && !mind.HomeUnreachable) return (Flat(h.Position), true, EnterFloor(mind, h), null, false);
            if (HomePlace(world, board) is { } town) return (town.Centre, true, null, null, false);
            return (mind.Squad.HomeCentre, true, null, null, false);
        }

        // 157 Static town guard: the post of its town it holds (ClaimTownPosts). One that just took the goal has none until the next claims and
        // makes for its home's nodes meanwhile (engine choice).
        if (type == TaskType.StandAtGuardNodeHometownOutside && !mind.HomeUnreachable && mind.TownPost is { Spot: var post })
            return (Flat(post.Position), true, post.Position.Y, post.Yaw, true);

        if (!mind.HomeUnreachable && GateSpot(board, mind, type) is { } guard)
            return (Flat(guard.Position), true, guard.Position.Y, guard.Yaw, Watches(guard));

        // Staying home is in the squad's own home, whatever building a bar package made its home (FUN_1408cbc00 lists the home building's furniture).
        var at = type == TaskType.StayInHome ? board.OwnHome : board.Home;
        if (at is not { } home || mind.HomeUnreachable || type == TaskType.HoldPosition)
            return (mind.Post, false, null, null, false);

        // Going to bed: the first free bed of the home no squad mate claimed (HomeBedClaims); without one it sleeps in the house.
        if (type is TaskType.GoHomeAndGoToBed or TaskType.GoHomeAndGoToBedSecure)
        {
            return HomeBedClaims.Of(world, board, mind, slot) is { } bed
                ? (Flat(bed.Position), true, bed.Position.Y, null, false)
                : (Flat(home.Position), true, null, null, false);
        }

        HomeSpotKind kind = behaviour == AiBehaviour.Sleep ? HomeSpotKind.Bed : type switch
        {
            TaskType.StandAtShopkeeperNode => HomeSpotKind.Shopkeeper,
            TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
                or TaskType.StandAtGuardNodeHometownOutside => HomeSpotKind.Guard,
            _ => HomeSpotKind.General,
        };
        ulong roll = kind == HomeSpotKind.Bed ? 0 : mind.NodeRoll;   // a floor sleeper's bed spot stays round robin

        if (type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly)
        {
            return mind.HomeGuardPost is { } claimed && claimed.Building == home
                ? (Flat(claimed.Spot.Position), true, claimed.Spot.Position.Y, claimed.Spot.Yaw, Watches(claimed.Spot))
                : (mind.Post, false, null, null, false);
        }

        // Only a restored Hub shop can work a market stall. Its squad, shop hours and stock still belong to its furnished home.
        if (kind == HomeSpotKind.Shopkeeper && world.Projects.CounterOf(home) is { } booth)
            return (Flat(booth.Position), true, booth.Position.Y, booth.Yaw, true);

        if (Pick(home, kind, mind.MemberIndex, roll) is { } spot)
            return (Flat(spot.Position), true, spot.Position.Y, spot.IsNode ? spot.Yaw : null, Watches(spot));

        // Guard posts fall back to general nodes (docs/game/ai-tasks.md "Town goals"); the counter is the shopkeeper's, so only its goal falls back
        // onto it.
        if (kind == HomeSpotKind.Guard && Pick(home, HomeSpotKind.General, mind.MemberIndex, roll) is { } general)
            return (Flat(general.Position), true, general.Position.Y, general.Yaw, false);

        // The node goals (shopkeeper, guard, general) find a node of their own type and nothing else (FUN_14099ec70, FUN_14099f280: an empty hand,
        // see NodeGoalFindsNothing); the others stand at any node.
        if (kind != HomeSpotKind.Bed && !IsNodeGoal(type)
            && Pick(home, null, mind.MemberIndex, roll, kind != HomeSpotKind.Shopkeeper) is { } any)
            return (Flat(any.Position), true, any.Position.Y, any.Yaw, Watches(any));

        // No bed: it sleeps in the house; a node goal without nodes stays at its own post, except staying home.
        if (kind == HomeSpotKind.Bed || type == TaskType.StayInHome) return (Flat(home.Position), true, null, null, false);
        return (mind.Post, false, null, null, false);
    }

    /// <summary>
    /// Where Task_GoHomeTown / Task_GoHomeTownFast walk (<c>FUN_14033dd70</c>, <b>Verified</b>): the platoon's object hand (<c>+0xb8</c> of its
    /// platoon, never set here) if it resolves, else the point outside the gates (<see cref="TownExit"/>, Town vfunc <c>0x38</c>) of the
    /// ownerships' home town, else, for a <see cref="Homeless"/> squad, of the town <see cref="HomelessTown"/> finds for the character; null
    /// otherwise. The homeless one's is kept in <see cref="AiMind.Target"/> while the goal runs: the task finds it once, at its start
    /// (<c>FUN_140338910</c>, <b>Verified</b>), and found again on the way, two far corners took turns as the farthest town and turned it back.
    /// </summary>
    Vector2? RetreatPoint(World world, int slot, AiMind mind, Blackboard board)
    {
        var squad = mind.Squad;
        if (squad.Town >= 0 && squad.Town < data.Sites.Count)
            return TownExit.Of(world, data.Sites[squad.Town], _locks?.Regions);
        if (!Homeless(world, squad, board)) return null;
        if (mind.Target is { } kept) return Flat(kept);
        if (HomelessTown(world, slot) is not { } town) return null;

        var point = TownExit.Of(world, town, _locks?.Regions);
        mind.Target = new Vector3(point.X, float.NaN, point.Y);
        return point;
    }

    /// <summary>
    /// The town a character of a squad with no home town makes for (<c>FUN_140997f00</c> -> <c>FUN_1409279a0</c> over the town list's towns,
    /// <b>Verified</b>): the one nearest it (flat) that its faction (AI vfunc <c>0x8</c>, <c>AI::getFaction</c>) owns or lives in
    /// (<see cref="Hosts"/>; any town for no faction, which <c>FUN_1409279a0</c> skips the test for), else the one farthest from it, whoever's.
    /// Engine choice: the placed towns only, player towns left out.
    /// </summary>
    TownSite? HomelessTown(World world, int slot)
    {
        var at = Flat(world.Characters.Previous[slot].Position);
        int faction = world.Characters.Cold(slot)?.Faction ?? -1;
        var housed = HousedSites(world, faction);
        TownSite? nearest = null, farthest = null;
        float nearestD = float.MaxValue, farthestD = 0;
        foreach (var site in data.Sites)
        {
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;

            float d = Vector2.DistanceSquared(at, Flat(site.Position));
            if (d > farthestD) (farthest, farthestD) = (site, d);
            if (d < nearestD && (faction < 0 || Hosts(data, site.Index, faction, housed))) (nearest, nearestD) = (site, d);
        }

        return nearest ?? farthest;
    }

    /// <summary>
    /// State 95 <c>isAtHomeTown</c> (<c>FUN_140997fe0</c>, <b>Verified</b>): the character's status town <paramref name="status"/> is set and is
    /// <paramref name="faction"/>'s (Town vfunc <c>0x2c0</c>, <see cref="Hosts"/>), whatever its squad's home town; a nest is its own faction's, a
    /// player town nobody else's. The planner's state and the arrest's town need (<see cref="Crime.ArrestSystem"/>) ask it.
    /// </summary>
    internal static bool AtFactionTown(PopulationData towns, World world, CampaignTown status, int faction)
    {
        if (status.Nest > 0) return status.Owner(world, towns) == faction;

        return status.Site >= 0 && Hosts(towns, status.Site, faction, HousedSites(world, faction));
    }

    /// <summary>
    /// The sites a town squad of <paramref name="faction"/> lives in (<see cref="Squad.TownOwn"/>), in the worker's scratch set. A slaver's slaves
    /// are no residents (<c>Town::_setMainResident</c> is given the <c>residents</c> templates only, <b>Verified</b>; the original's saves list no
    /// Outlaw among the <c>factions here</c> of its towns with pens, <b>Observed</b>), nor is a captive split off its squad
    /// (<see cref="PopulationSystem.SplitOff"/>), so one freed there is not at home and leaves (#4344).
    /// </summary>
    static HashSet<int> HousedSites(World world, int faction)
    {
        var sites = s_housedScratch ??= [];
        sites.Clear();
        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != faction || !squad.TownOwn || squad.SlaveCreated) continue;
            if (world.Platoons.Find(squad.PlatoonId) is { } p && (p.SlaveCreated || PopulationSystem.SplitOff(p))) continue;

            sites.Add(squad.Town);
        }

        return sites;
    }

    /// <summary>
    /// Whether placed town <paramref name="site"/> is <paramref name="faction"/>'s (Town vfunc <c>0x2c0</c> <c>Town::hasResidentHQ</c>,
    /// <c>FUN_140952060</c>, <b>Verified</b>): its own faction, else one of its set of factions <c>+0xe8</c>, which the town's population fills with
    /// the <c>faction</c> of each resident it houses (<c>Town::_setMainResident</c>, <c>FUN_14092e4b0</c>) and of each of its bar squad entries
    /// (<c>FUN_1409fcd20</c>), the town's own faction for a template with none (here the <paramref name="housed"/> sites of its town squads).
    /// </summary>
    static bool Hosts(PopulationData towns, int site, int faction, HashSet<int> housed) =>
        (faction >= 0 && towns.FactionOfSite(site) == faction) || housed.Contains(site);

    /// <summary>
    /// The goals that stand at a node of the home building by its type: 20 shopkeeper, 47 general and the guard posts (<c>FUN_14099ec70</c>,
    /// <c>FUN_14099f280</c>).
    /// </summary>
    static bool IsNodeGoal(TaskType type) => type is TaskType.StandAtShopkeeperNode or TaskType.StandAtGeneralNode
        or TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly or TaskType.StandAtGuardNodeHometownOutside;

    /// <summary>
    /// Whether a node goal finds no node: the character has no home building, or its home has none of the goal's type (a guard post retries with
    /// general nodes, nothing else does; 38 / 268 also find none when every guard and general node of the home is held by others, so
    /// <c>FUN_14099e920</c> returns null and <c>FUN_14050f800</c> refuses the plan). A character whose home is out of reach keeps its post. 157
    /// Static town guard looks in its town, not its home (<see cref="TownGuardFindsNothing"/>).
    /// </summary>
    bool NodeGoalFindsNothing(AiMind mind, Blackboard board, TaskType type)
    {
        if (type == TaskType.StandAtGuardNodeHometownOutside) return TownGuardFindsNothing(mind, board);
        if (!IsNodeGoal(type) || mind.HomeUnreachable) return false;
        if (board.Home is not { } home) return true;
        if (GuardsGatePost(board, type)) return mind.GatePost is null && board.GatePostsFree <= 0;
        if (type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly)
            return mind.HomeGuardPost is not { Building: var held } || held != home;

        var kind = type == TaskType.StandAtShopkeeperNode ? HomeSpotKind.Shopkeeper : HomeSpotKind.General;
        return Pick(home, kind, 0) is null;
    }

    /// <summary>
    /// Whether 157 Static town guard finds no post (<c>FUN_14099f1a0</c>): the character holds none, of its town or of its home gate, and its town
    /// has none free, as a town whose buildings have no doors (a Hive Village: its soldiers went home on 157 instead of patrolling, #4126).
    /// </summary>
    bool TownGuardFindsNothing(AiMind mind, Blackboard board) =>
        mind.TownPost is null
        && GateSpot(board, mind, TaskType.StandAtGuardNodeHometownOutside) is null
        && !_claims.HasFreePost(_townPlaces.Of(board.HomeTown).Posts);

    /// <summary>
    /// The <paramref name="index"/>-th spot of a kind (null: any node, <see cref="HomeSpot.IsNode"/>, shopkeeper nodes left out with
    /// <paramref name="notCounter"/>) of a building, uniformly at random by the goal's <paramref name="roll"/> (<see cref="AiMind.NodeRoll"/>; the
    /// node finders draw uniformly and keep the pick until the goal is renewed), else round robin; null when it has none.
    /// </summary>
    internal static HomeSpot? Pick(TownBuilding home, HomeSpotKind? kind, int index, ulong roll = 0, bool notCounter = false)
    {
        bool Takes(HomeSpot s) => kind is { } k ? s.Kind == k : s.IsNode && !(notCounter && s.Kind == HomeSpotKind.Shopkeeper);
        int count = 0;
        foreach (var s in home.Spots) if (Takes(s)) count++;
        if (count == 0) return null;
        int want = roll != 0 ? Rng.Int(roll, count) : index % count;
        foreach (var s in home.Spots)
            if (Takes(s) && want-- == 0) return s;
        return null;
    }

    /// <summary>
    /// The fixture id of the home bed <see cref="SpotFor"/> sends a sleeper to: going to bed, the one <see cref="HomeBedClaims.Of"/> finds; sleeping
    /// on the floor, the bed spot it rests at (<see cref="BedSpotOf"/>). Null without one.
    /// </summary>
    static string? HomeBedOf(World world, Blackboard board, AiMind mind, int slot, TaskType type) =>
        type is TaskType.GoHomeAndGoToBed or TaskType.GoHomeAndGoToBedSecure
            ? HomeBedClaims.Of(world, board, mind, slot)?.Id
            : BedSpotOf(board, mind);

    /// <summary>
    /// The fixture id of the bed spot <see cref="SpotFor"/> sends a sleeper on the floor (175) to (the <see cref="Pick"/> of its home's beds,
    /// numbered as <c>FixtureRegistry</c> numbers them); null without one.
    /// </summary>
    static string? BedSpotOf(Blackboard board, AiMind mind)
    {
        if (board.Home is not { } home || mind.HomeUnreachable) return null;
        int count = 0;
        foreach (var s in home.Spots) if (s.Kind == HomeSpotKind.Bed) count++;
        return count == 0 ? null : $"{home.Key}@bed{(mind.MemberIndex % count).ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// The bed a sleeper whose home has no BF_BED bed goes to (153/239 Go home go to bed, docs/game/locks.md "Bed search, other characters"): an
    /// occupier's bed of the town it holds, else the NPC bed search (a free bed of its home building, else within the 3x3 zones around it, filtered
    /// to its current status town when set). A squad without a town takes only its own or an ally's beds within
    /// <see cref="Locks.FixtureRegistry.BedSearchRange"/>, standing in for the original's allied BF_BED buildings in the zones around it (engine
    /// choice for the range). Null after giving up the walk, when the home has its own beds (<see cref="HomeBedClaims"/>) or when no bed is found.
    /// The townless limit is the search's verdict, so a bed filter (<see cref="Locks.IBedFilter"/>) may admit a bed beyond it.
    /// </summary>
    internal Locks.Fixture? SpareBed(World world, Blackboard board, AiMind mind, int slot, HashSet<string>? taken = null)
    {
        // FindBed searches the home first. After three failed walks it would send the sleeper straight back, bypassing its squad's claims.
        if (mind.HomeUnreachable || HomeBedClaims.HasBeds(world, board, mind, slot)) return null;
        if (board.Home is { } built && SquadAutonomy.HomeBed(world, built, mind, slot) is { } own) return own;

        // The serial pass excludes earlier claims. Between passes a sleeper keeps its target while it remains eligible.
        board.BedClaims.TryGetValue(slot, out var claim);
        bool Skip(Locks.Fixture bed)
        {
            if (taken is not null) return taken.Contains(bed.Id);
            if (mind.Player || mind.Squad.Members.Count < 2) return false;

            return claim is not null ? bed.Id != claim : HomeBedClaims.ClaimedByMate(board, slot, bed.Id);
        }

        if (board.Home is null && OccupiedBed(world, board, mind, slot) is { } occupied && !Skip(occupied))
            return occupied;

        if (world.Characters.Cold(slot) is not { } self) return null;
        if (mind.Squad.Town >= 0) return world.Fixtures.FindBed(world, slot, data.Relations, Skip);

        var at = Flat(world.Characters.Next[slot].Position);
        var relations = data.Relations;
        bool Beyond(Locks.Fixture f) => Locks.FixtureRegistry.OutOfTownlessReach(at, self.Faction, relations, f);
        return world.Fixtures.FindBed(world, slot, relations, Skip, Beyond);
    }

    /// <summary>
    /// Whether a sleeper has a bed to go to: lying in one, a free bed of its home no squad mate claimed (<see cref="HomeBedClaims.Of"/>), or a
    /// <see cref="SpareBed"/>. A home whose beds are all taken has none: the search takes no other candidates.
    /// </summary>
    bool HasBed(World world, Blackboard board, AiMind mind, int slot) =>
        world.Characters.Cold(slot)?.InSomething == Locks.HeldState.Bed
        || HomeBedClaims.Of(world, board, mind, slot) is not null
        || SpareBed(world, board, mind, slot) is not null;

    #endregion

    #region Walking

    /// <summary>
    /// What a character gives up when its walks to a spot keep failing: its home's spots (it uses its post), its post (where it stands becomes it),
    /// the target, or relaxing at its bar seat.
    /// </summary>
    enum GiveUp : byte
    {
        /// <summary>
        /// Its home: its spots are given up (<see cref="AiMind.HomeUnreachable"/>), so it uses its post.
        /// </summary>
        Home,
        /// <summary>
        /// Its post: where it stands becomes its post.
        /// </summary>
        Post,
        /// <summary>
        /// The target (<see cref="AiMind.Target"/> is cleared).
        /// </summary>
        Target,
        /// <summary>
        /// Relaxing at its bar seat (<see cref="AiMind.SeatUnreachable"/>).
        /// </summary>
        Seat
    }

    /// <summary>
    /// How far above or below a spot's floor a character may stand and still be at it (units).
    /// </summary>
    internal const float FloorSlack = 6;

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// Where 200 Task_LeaveBuilding walks (docs/game/ai-tasks.md): A + (A − B) × 1.1 of the building's first door with a known leaf, A and B its
    /// points 15 either side of the leaf (engine reading of which is outer: the side away from the building's origin). Null: no door known.
    /// </summary>
    internal static Vector2? LeavePoint(World world, TownBuilding building) =>
        DoorFront(world, building.Key, new Vector2(building.Position.X, building.Position.Z), 1.1f);

    /// <summary>
    /// A + (A − B) × <paramref name="beyond"/> of the first door of building <paramref name="building"/> with a known leaf (<see cref="DoorExit"/>),
    /// the outer side the one away from <paramref name="inside"/>; null: no door known.
    /// </summary>
    internal static Vector2? DoorFront(World world, string building, Vector2 inside, float beyond)
    {
        foreach (var door in world.Fixtures.DoorsByBuilding[building])
        {
            if (world.Fixtures.DoorSpotOf(door) is not { } s) continue;
            return DoorExit(new Vector2(s.Centre.X, s.Centre.Z), new Vector2(s.Normal.X, s.Normal.Z), inside, beyond);
        }

        return null;
    }

    /// <summary>
    /// The point outside a door that <c>FUN_140296a40</c> yields (<b>Verified</b>): A + (A - B) x 1.1 with A and B the points 15 either side of the
    /// leaf along its normal; the outer side is the one away from the building's origin (engine reading). Shared by the leave-building task and the
    /// intruder carry-out; state 131 takes the same points 3 out (<paramref name="beyond"/>).
    /// </summary>
    internal static Vector2 DoorExit(Vector2 leafCentre, Vector2 normal, Vector2 building, float beyond = 1.1f)
    {
        if (Vector2.Dot(normal, leafCentre - building) < 0) normal = -normal;
        Vector2 a = leafCentre + normal * 15, b = leafCentre - normal * 15;
        return a + (a - b) * beyond;
    }

    /// <summary>
    /// Walks the character to a spot; true when it is there (and not walking). A walk that ends away from the spot counts as failed; after
    /// <see cref="MaxFailedWalks"/> in a row it gives the spot up as <paramref name="giveUp"/> says. <paramref name="slack"/> overrides
    /// <see cref="AiSettings.PostSlack"/> where the spot must be exact (a turret's gun); <paramref name="height"/> is the floor the spot is on, so
    /// the path reaches a floor or walkway above the ground; a spot over a hole furniture cuts in that floor is walked to beside it, on the floor
    /// (<see cref="IWalkability.FloorNear"/>); <paramref name="arrive"/> (with a height) ends that walk within it of the spot rather than on it.
    /// <paramref name="reach"/> makes the spot a building's (<c>isAtLocation</c>'s object branch): a finished walk arrives only within that reach of
    /// it and on its floor (<see cref="InReach"/>), not wherever the path ended.
    /// </summary>
    bool GoToSpot(World world, int slot, AiMind mind, Vector2 target, GiveUp giveUp, byte mode, float slack = 0, float? height = null,
        float arrive = 0, float reach = 0)
    {
        var walk = world.Walkability;
        var table = world.Characters;
        if (height is { } spotY && walk.FloorNear(target.X, target.Y, spotY, FloorSlack) is { } onFloor)
            (target, height) = (Flat(onFloor), onFloor.Y);

        ref var n = ref table.Next[slot];
        var here = new Vector2(n.Position.X, n.Position.Z);
        float within = slack > 0 ? slack : Settings.PostSlack;

        // A spot on a floor counts as reached on that floor only, not on the ground below it.
        bool away = Vector2.DistanceSquared(here, target) > within * within || height is { } y && MathF.Abs(n.Position.Y - y) > FloorSlack;
        if (n.Task != (byte)CharacterTask.Idle) mind.ArrivedAt = null;   // it moved on: the finished path no longer says where it is

        // A player character whose walk an order or job took: the walk that ended since is not this one's (neither arrival nor failure).
        if (mind.Walking && SquadAutonomy.WalkTaken(table.Cold(slot)!, mind)) mind.Walking = false;

        if (mind.Walking && n.Task != (byte)CharacterTask.GoTo)
        {
            // The walk is over: arrived, or it ended elsewhere (no way there, or a fight took it).
            mind.Walking = false;
            WalkOver(table, slot, mind, target, away, InReach(in n, target, height, reach));
            if (mind.FailedWalks >= MaxFailedWalks)
            {
                mind.FailedWalks = 0;
                switch (giveUp)
                {
                    case GiveUp.Home:
                        mind.HomeUnreachable = true;
                        break;
                    case GiveUp.Post:
                        mind.Post = here;
                        break;
                    case GiveUp.Target:
                        mind.Target = null;
                        break;
                    case GiveUp.Seat:
                        mind.SeatUnreachable = true;
                        break;
                }

                return false;   // the next think picks the new spot
            }
        }

        bool ended = mind.ArrivedThere(target, n.Position) && InReach(in n, target, height, reach);
        if (away && ended) return true;   // its path ended there and it has not been moved off since: arrived
        if (away)
        {
            WalkTo(world, slot, target, mode == SpeedMode.Walk ? MoveStart.OwnOr(table.Cold(slot)!, mode) : mode);
            mind.ArrivedAt = null;
            if (height is { } floor && n.Task == (byte)CharacterTask.GoTo)
            {
                // A spot on a floor (a node, seat or gun) is walked onto, not to a stride off it; one with a reach of its own ends within it.
                var cold = table.Cold(slot)!;
                (cold.GoalHeight, cold.GoalHeightAt) = (floor, target);
                cold.ArriveWithin = arrive > 0 ? arrive : MovementSystem.SpotArrive;
            }

            mind.Walking = true;
            return false;
        }

        return n.Task != (byte)CharacterTask.GoTo;   // arriving: the movement system ends the walk
    }

    /// <summary>
    /// Whether a walk to a building's spot that ended here arrived (<c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>, docs/game/ai-tasks.md
    /// "Chairs"): within <paramref name="reach"/> of the spot flat, twice that when stopped, and on its floor (<see cref="FloorSlack"/> of
    /// <paramref name="height"/>). Always true without a reach: a point's finished walk arrives wherever it ended.
    /// </summary>
    static bool InReach(in CharacterHot n, Vector2 target, float? height, float reach)
    {
        if (reach <= 0) return true;

        bool level = height is not { } y || MathF.Abs(n.Position.Y - y) <= FloorSlack;
        return level && AtWork(in n, new Vector3(target.X, n.Position.Y, target.Y), reach);
    }

    /// <summary>
    /// Books a walk to <paramref name="target"/> that is over (<c>isAtLocation</c> <c>FUN_1405a2450</c>: a finished path is arrival whatever the
    /// distance). One the movement followed to its last point (<see cref="WalkEnd.Finished"/>) with no fight or flight taking it arrives; one it gave
    /// up (<see cref="WalkEnd.Failed"/>: no way there, blocked, a locked door) or a fight or flight took counts toward <see cref="MaxFailedWalks"/>,
    /// and one it gave up ends the goal's commitment; one another system stopped (a captive job's or lock round's stand) is neither, so the next
    /// act-out walks again. A finished walk that ended out of a building's reach (<paramref name="inReach"/> false) failed too.
    /// </summary>
    static void WalkOver(CharacterTable table, int slot, AiMind mind, Vector2 target, bool away, bool inReach)
    {
        if (!away)
        {
            mind.FailedWalks = 0;
            return;
        }

        var cold = table.Cold(slot)!;
        bool fought = cold.InCombat || cold.Fleeing;
        if (!fought && cold.WalkEnd == WalkEnd.None) return;
        if (!fought && cold.WalkEnd == WalkEnd.Finished && table.Next[slot].Task == (byte)CharacterTask.Idle && inReach)
        {
            mind.ArrivedAt = target;
            mind.ArrivedFrom = table.Next[slot].Position;
            mind.FailedWalks = 0;
            return;
        }

        mind.FailedWalks++;

        // A walk the movement gave up is the original's plan step finding the mover idle away from its place: the failed flag, whose handler zeroes
        // the goal's timer (FUN_14050d970, FUN_14050d080, Verified), so the commitment is over. Its replan stays the give-up rule's retries.
        if (!fought && cold.WalkEnd == WalkEnd.Failed) mind.CommitUntil = 0;
    }

    /// <summary>
    /// The stand while a mod's goal waits for its start: idle on row 14 Idleness, not on the goal's row, so the mod's task handler for a row of that
    /// number is never ended for a stand it did not start. Kept when it already stands so.
    /// </summary>
    static void StandOnIdleRow(World world, int slot)
    {
        if (world.Characters.Next[slot].Task == (byte)CharacterTask.Idle && world.Characters.Cold(slot)!.Running is { Row: TaskType.Idle }) return;

        TaskStart.StartOwn(world, slot, new TaskRequest(CharacterTask.Idle, TaskType.Idle, TaskSource.Goal));
    }

    /// <summary>
    /// Switches to a standing task (wander, follow, idle, rest), dropping a walk in progress; nothing when it is doing it already. A goal's start on
    /// the character's own slot (<see cref="TaskStart.StartOwn"/>: the think runs in parallel), as the row of the goal it acts out.
    /// </summary>
    internal static void Become(World world, int slot, CharacterTask task)
    {
        if (world.Characters.Next[slot].Task == (byte)task) return;
        TaskStart.StartOwn(world, slot, new TaskRequest(task, GoalRow(world, slot), TaskSource.Goal));
        SquadAutonomy.Stamp(world, slot);
    }

    /// <summary>
    /// A one-think step carried out leaves the plan, as the original's queue moves on when a task ends: a plan its committed goal keeps
    /// (<see cref="Choose"/>) goes on to the next step instead of doing this one again at every think. A plan made anew no longer has the step,
    /// whose state now holds.
    /// </summary>
    static void StepDone(AiMind mind)
    {
        if (mind.Plan.Count > 1) mind.Plan.RemoveAt(0);
    }

    /// <summary>
    /// Sends it walking (or running) to a point, unless it is going there already (<see cref="TaskStart.StartOwn"/>, as <see cref="Become"/>). A
    /// walk out of a building shut to it that it has no way out of is not planned (state 60, <see cref="Locks.LockSystem.CanLeave"/>): it
    /// stands, the walk neither arrived nor failed, so the next act-out asks again.
    /// </summary>
    internal static void WalkTo(World world, int slot, Vector2 to, byte mode)
    {
        if (world.SystemOf<Locks.LockSystem>() is { } locks && !locks.CanLeave(world, slot, to))
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        ref var n = ref world.Characters.Next[slot];
        if (n.Task == (byte)CharacterTask.GoTo && Vector2.DistanceSquared(n.Goal, to) < 1
            && (n.Flags & (ushort)MoveFlags.OnItsWay) != 0)
        {
            n.Mode = mode;
            return;
        }

        TaskStart.StartOwn(world, slot, new TaskRequest(CharacterTask.GoTo, GoalRow(world, slot), TaskSource.Goal) { Goal = to, Mode = mode });
        SquadAutonomy.Stamp(world, slot);
    }

    /// <summary>
    /// The row of the goal the character acts out (14 Idleness without one).
    /// </summary>
    static TaskType GoalRow(World world, int slot) => world.Characters.Cold(slot)?.Ai?.Goal?.Task.Type ?? TaskType.Idle;

    #endregion

    #region Placing and bedding

    /// <summary>
    /// Per-partition mailbox for slots with a pending <see cref="AiMind.PlaceAt"/>.
    /// </summary>
    readonly SlotMailbox _placeMailbox = new();

    /// <summary>
    /// Per-partition mailbox for slots with a pending <see cref="AiMind.BedAt"/>.
    /// </summary>
    readonly SlotMailbox _bedMailbox = new();

    /// <summary>
    /// Per-partition mailbox for slots with a pending <see cref="AiMind.PutDownRequest"/>.
    /// </summary>
    readonly SlotMailbox _putDownMailbox = new();

    /// <summary>
    /// Reused scratch list for draining serial request mailboxes in ascending slot order.
    /// </summary>
    readonly List<int> _requestSlots = [];

    /// <summary>
    /// Set by a think that left a resident to be placed (<see cref="AiMind.PlaceAt"/>); the serial step looks for them only then.
    /// </summary>
    int _placing;

    /// <summary>
    /// Set by a think that left a sleeper to be laid in its bed (<see cref="AiMind.BedAt"/>).
    /// </summary>
    int _bedding;

    /// <summary>
    /// Set by a think whose plan's step 69 Putting down is due (<see cref="AiMind.PutDownRequest"/>).
    /// </summary>
    int _puttingDown;

    /// <summary>
    /// Set by a think that filed a <see cref="AiMind.DitchRequest"/> or <see cref="AiMind.FetchRequest"/> for <see cref="Kidnap.TownDutySystem"/>.
    /// </summary>
    int _ditchOrFetch;

    /// <summary>
    /// Returns whether any think filed a ditch or fetch request since the last call, clearing the flag.
    /// </summary>
    internal bool TakeDitchOrFetchRequests() => Interlocked.Exchange(ref _ditchOrFetch, 0) != 0;

    /// <summary>
    /// How far (X/Z) from where it stands a sleeper takes another free bed of its home when its own is taken (units; engine choice).
    /// </summary>
    const float BedReach = 30;

    /// <summary>
    /// Puts the residents back from their town's time unloaded on the spots their thinks chose (serial, after the movement).
    /// </summary>
    void Place(CharacterTable table)
    {
        if (!_placeMailbox.Drain(_requestSlots)) return;

        for (int k = 0; k < _requestSlots.Count; k++)
        {
            int s = _requestSlots[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s)?.Ai is not { PlaceAt: { } at } mind) continue;
            mind.PlaceAt = null;
            TaskStart.Stand(table, s);
            ref var n = ref table.Next[s];
            n.Position = at;
            n.Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// The plan steps 69 Putting down the thinks asked (<see cref="AiMind.PutDownRequest"/>; serial, slot order): the carry system puts the body
    /// down (<c>Task_PutDownObject</c>, the put-down order's task) for a carrier the AI still holds with that step at its plan's front.
    /// </summary>
    void PutDownForSteps(World world)
    {
        if (!_putDownMailbox.Drain(_requestSlots)) return;

        var table = world.Characters;
        var carry = world.SystemOf<Carrying.CarrySystem>();
        for (int k = 0; k < _requestSlots.Count; k++)
        {
            int s = _requestSlots[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s) is not { Ai: { PutDownRequest: true } mind } cold) continue;
            mind.PutDownRequest = false;
            if (carry is null || !table.Next[s].Alive || !Holds(table.Next[s], cold)) continue;
            if (mind.Plan is not [{ Type: TaskType.PutDownObject }, ..]) continue;

            carry.BeginPutDown(world, s, TaskSource.Goal);
        }
    }

    /// <summary>
    /// Lies the sleepers that reached their bed spot in it (serial: beds are shared). A taken bed gives way to the nearest free bed of the same
    /// building within <see cref="BedReach"/>; with none free it keeps resting on the floor there (engine choice).
    /// </summary>
    void LieDown(World world)
    {
        if (!_bedMailbox.Drain(_requestSlots)) return;

        var table = world.Characters;
        for (int k = 0; k < _requestSlots.Count; k++)
        {
            int s = _requestSlots[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s) is not { Ai: { BedAt: { } id } mind } cold) continue;
            mind.BedAt = null;
            ref var n = ref table.Next[s];
            if (!n.Alive || mind.Behaviour != AiBehaviour.Sleep || n.Task != (byte)CharacterTask.Rest
                || world.Fixtures.Find(id) is not { } bed)
                continue;

            var here = new Vector2(n.Position.X, n.Position.Z);
            bool Near(Locks.Fixture f) => Vector2.DistanceSquared(here, Flat(f.Position)) <= BedReach * BedReach;
            if (!Locks.FixtureRegistry.IsFree(table, bed) || !Locks.FixtureRegistry.CanUseBed(world, s, bed) || !Near(bed))
            {
                Locks.Fixture? best = null;
                float bestD = float.MaxValue;
                foreach (var f in world.Fixtures.OfBuilding(bed.Building))
                {
                    if (f.Kind != Locks.FixtureKind.Bed || !Locks.FixtureRegistry.IsFree(table, f) || !Locks.FixtureRegistry.CanUseBed(world, s, f)
                        || !Near(f))
                        continue;
                    float d = Vector2.DistanceSquared(here, Flat(f.Position));
                    if (d < bestD) (best, bestD) = (f, d);
                }

                if (best is null) continue;
                bed = best;
            }

            if (cold.InSomething == Locks.HeldState.None) world.Fixtures.EnterBed(world, table.IdOf(s), bed);
        }
    }

    #endregion

    #region Serial step

    /// <summary>
    /// The turrets, seats, sitting-around pieces and town guard posts the members claim on the package cadence.
    /// </summary>
    readonly TownPlaceClaims _claims = new(data);

    /// <summary>
    /// The beds of their home the sleepers claim on the package cadence.
    /// </summary>
    readonly HomeBedClaims _beds = new();

    /// <summary>
    /// The player's squads the AI runs: their switch and home commands and their homes.
    /// </summary>
    readonly SquadAutonomy _autonomy = new(data);

    /// <summary>
    /// The commands: a trader's visit and a contract's end, an autonomous squad's switch and home (<see cref="SquadAutonomy.Apply"/>; a home in a
    /// town not looked at yet has its places found), then the contract and AI change commands (<see cref="TakePackage"/>).
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is VisitTown visit)
            {
                Visit(world, visit);
                continue;
            }

            if (command is EndContract end)
            {
                world.Squads.Find(end.SquadId)?.Ai?.EndContract();
                continue;
            }

            if (_autonomy.Apply(world, command, out var named))
            {
                if (named?.Ai is { Town: >= 0 } settled && !_townPlaces.Has(settled.Town)) FindPlacesOf(world, settled.Town);
            }
            else TakePackage(world, command);
        }
    }

    /// <summary>
    /// A contract or AI change command: the squad takes the package, attached first when the AI does not run it yet. A player's squad takes one
    /// only while it is autonomous (<see cref="Squad.Autonomous"/>).
    /// </summary>
    void TakePackage(World world, SimCommand command)
    {
        if (command is SetSquadPackages set)
        {
            TakePackages(world, set);
            return;
        }

        var (squadId, packageId) = command switch
        {
            StartContract s => (s.SquadId, s.PackageId),
            ChangeAi a => (a.SquadId, a.PackageId),
            _ => (-1, ""),
        };
        if (world.Squads.Find(squadId) is not { } squad || data.Ai.Package(packageId) is not { } package) return;
        if (!Attached(world, squad)) return;

        _rules.Bind(this, world, squad);
        if (command is StartContract c) squad.Ai!.StartContract(package, world.GameHours, c.Hours, _rules, c.Target, c.AnyRange);
        else squad.Ai!.Replace(package, _rules);
    }

    /// <summary>
    /// Whether the squad has a board to take a package, attaching one first when the AI does not run it yet; false for a player's squad that is
    /// not autonomous.
    /// </summary>
    bool Attached(World world, Squad squad)
    {
        if (squad.Ai is not null) return true;
        if (IsPlayers(world, squad) && !squad.Autonomous) return false;

        Attach(world, squad);
        return true;
    }

    /// <summary>
    /// A <see cref="SetSquadPackages"/>: the squad's slots become the packages given and the board chooses at once; refused whole (a log line)
    /// for an empty list, a slot out of range or a package the data lacks.
    /// </summary>
    void TakePackages(World world, SetSquadPackages set)
    {
        if (world.Squads.Find(set.SquadId) is not { } squad) return;
        if (SquadPackagesOf(set) is not { } packages)
        {
            string why = $"no packages, a slot outside 0..{SquadPackage.MaxSlot} or an unknown package";
            Console.Error.WriteLine($"ai        SetSquadPackages for squad {set.SquadId} refused: {why}");
            return;
        }
        if (!Attached(world, squad)) return;

        _rules.Bind(this, world, squad);
        squad.Ai!.ReplaceAll(packages, _rules);
    }

    /// <summary>
    /// The packages of a <see cref="SetSquadPackages"/> as the data has them; null when the list is empty or holds a slot out of range or an
    /// unknown id.
    /// </summary>
    List<SlottedPackage>? SquadPackagesOf(SetSquadPackages set)
    {
        if (set.Packages is not { Count: > 0 } list) return null;

        var packages = new List<SlottedPackage>(list.Count);
        foreach (var (slot, id) in list)
        {
            if (slot is < 0 or > SquadPackage.MaxSlot || id is null || data.Ai.Package(id) is not { } package) return null;
            packages.Add(new SlottedPackage(slot, package));
        }

        return packages;
    }

    /// <summary>
    /// A <see cref="VisitTown"/>: the trader's next town is the player town and its stay the given hours, from state 0 (on the way), the stay's clock
    /// waiting for its arrival. The town it last left is forgotten, so a visit back to it is a stop too. A visit to a twin goes to its placed town
    /// (<see cref="Population.TownTwins"/>), the town a character there stands in.
    /// </summary>
    void Visit(World world, VisitTown visit)
    {
        if (!float.IsFinite(visit.Hours) || world.Buildings.FindTown(visit.PlayerTown) is not { } town) return;
        if (world.Squads.Find(visit.SquadId) is not { Ai: { CurrentClass: PackageClass.WanderingTrader } board }) return;

        int site = Population.TownTwins.SiteOf(data, town);
        board.Destination = site >= 0 ? CampaignTown.OfSite(site) : CampaignTown.OfPlayer(visit.PlayerTown);
        board.TraderWait = Math.Max(0, visit.Hours);
        board.TraderState = 0;
        board.TraderLeft = CampaignTown.None;
        board.VisitArrivalPending = true;
    }

    /// <summary>
    /// The serial step: the requests the thinks left (placing, beds, shopping, assaults, fights, treatments, captive jobs, leaving fights), then on
    /// the package cadence each squad's package, crowd and claims (a squad that appears at once), then the squad merges.
    /// </summary>
    public void SlowWorld(World world)
    {
        SendRequests(world);
        world.Profile.Part("ai requests");
        var cadence = new PackageCadence(world, Settings.PackageEveryTicks);

        // Each town's turrets are claimed once per cadence, by the squads in squad order (derived, not hashed).
        if (cadence.Reserves)
        {
            RevalidateSeats(world, 1, 0);
            ReserveClaims(world, cadence);
        }
        else if (cadence.Spread)
        {
            RevalidateSeats(world, cadence.Period, cadence.Slice);   // the squads due below
            RefreshPlaces(world, cadence);
        }

        foreach (var squad in world.Squads.All)
        {
            bool due = cadence.Due(squad);

            if (squad.Ai is null)
            {
                if (due) ClaimSlaveWork(world, squad);
                if (AttachNew(world, squad, due)) UpdateSquad(world, squad);
                else StepStay(world, squad, due);

                continue;
            }
            else if (!due)
            {
                // The rest is looked at on the package cadence only (and when the squad appears).
                if (squad.Ai.CrowdMoved) CountCrowd(world, squad, squad.Ai);
                continue;
            }

            UpdateSquad(world, squad);
        }

        world.Profile.Part("ai squads");
        if (_merges.Count > 0) ApplyMerges(world);
    }

    /// <summary>
    /// The requests the thinks left with a flag (placing, beds, shopping, assaults, fights, treatments, leaving fights), and the captive jobs, in
    /// that order; the systems they need are looked up once.
    /// </summary>
    void SendRequests(World world)
    {
        var table = world.Characters;
        if (Interlocked.Exchange(ref _placing, 0) != 0) Place(table);
        if (Interlocked.Exchange(ref _bedding, 0) != 0) LieDown(world);
        if (Interlocked.Exchange(ref _puttingDown, 0) != 0) PutDownForSteps(world);
        if (Interlocked.Exchange(ref _shopping, 0) != 0) BuyForShoppers(world);

        _combat ??= world.SystemOf<Combat.CombatSystem>();
        _aggro ??= world.SystemOf<AggroSystem>();
        _locks ??= world.SystemOf<Locks.LockSystem>();

        if (Interlocked.Exchange(ref _assaulting, 0) != 0) SendAssaults(world);
        if (Interlocked.Exchange(ref _fighting, 0) != 0) SendFights(world);
        ClaimGuardsIfAny(world);
        if (Interlocked.Exchange(ref _treating, 0) != 0) (_firstAid ??= world.SystemOf<FirstAid.FirstAidSystem>())?.SendGoalTreatments(world);
        if (Interlocked.Exchange(ref _announcing, 0) != 0) SendAnnouncements(world);

        _travel.Step(this, world);
        _duties?.Step(world, world.Every(Settings.ThinkEveryTicks) * BackoffThinks);
        if (Interlocked.Exchange(ref _leaving, 0) != 0) LeaveFights(world);
    }

    /// <summary>
    /// The cadence pass's claims start again: the seats, posts and workplaces the members hold are reserved for every squad first, and the towns'
    /// places are found again (<see cref="RefreshPlaces"/>) between the two reservations.
    /// </summary>
    void ReserveClaims(World world, PackageCadence cadence)
    {
        _claims.Reserve(world, cadence.Spread);
        _workTaken.Clear();
        world.Profile.Part("ai claims");
        RefreshPlaces(world, cadence);
        ReserveWork(world);
        world.Profile.Part("ai work reserve");
    }

    /// <summary>
    /// The towns' places are found again: all of them on the beat, or with the cadence spread this tick's slice of them
    /// (<see cref="TownPlaceIndex.RefreshSlice"/>).
    /// </summary>
    void RefreshPlaces(World world, PackageCadence cadence)
    {
        if (cadence.Spread) _townPlaces.RefreshSlice(world, this, cadence.Slice, cadence.Period);
        else _townPlaces.Refresh(world, this);

        world.Profile.Part("ai town places");
    }

    /// <summary>
    /// A squad without a board: the first time it is seen, and again on the cadence, one the AI runs gets its board (and its town's places). True
    /// when it was attached now.
    /// </summary>
    bool AttachNew(World world, Squad squad, bool cadence)
    {
        bool first = _looked.Add(squad.Id);
        if (!first && !cadence) return false;

        if (!Runs(world, squad)) return false;

        Attach(world, squad);
        if (squad.Ai!.Town >= 0 && !_townPlaces.Has(squad.Ai.Town)) FindPlacesOf(world, squad.Ai.Town);

        return true;
    }

    /// <summary>
    /// The places of town <paramref name="site"/>, which a squad just attached to it needs: the town's alone with the cadence spread, else all.
    /// </summary>
    void FindPlacesOf(World world, int site)
    {
        if (new PackageCadence(world, Settings.PackageEveryTicks).Spread) _townPlaces.AddTown(world, this, site);
        else _townPlaces.Refresh(world, this);
    }

    /// <summary>
    /// A squad the AI does not run (a player's): the town and hour its save held, the first time it is looked at since the load (as
    /// <c>FUN_140272c20</c> reads them into every platoon's blackboard), then its town step on the cadence.
    /// </summary>
    void StepStay(World world, Squad squad, bool cadence)
    {
        if (squad.SavedTown is not null) RestoreStay(world, squad);
        if (cadence) UpdateStay(world, squad);
    }

    /// <summary>
    /// Gives a loaded squad the town stay its save holds. Its own method, as its lambda's captures are allocated on entry, for every squad a tick.
    /// </summary>
    static void RestoreStay(World world, Squad squad)
    {
        if (squad.SavedTown is { } saved && world.Saved is { } placed)
            (squad.StayTown, squad.StaySince) = saved.Applied(squad.StayTown, h => Saving.CurrentTownSave.TownOf(world, placed, h), world);

        squad.SavedTown = null;
    }

    /// <summary>
    /// One squad's turn on the package cadence: its board's state and package (a campaign's phase package), the contract end talk, the
    /// minds and crowd of its members, and the claims (turrets, seats, home beds, sitting, work, town, gate and home guard posts) and gate.
    /// </summary>
    void UpdateSquad(World world, Squad squad)
    {
        var board = squad.Ai!;
        if (squad.Autonomous) _autonomy.Refresh(world, squad, board);

        board.Intact = IsIntact(world, squad, board);
        UpdateInTown(world, squad, board);
        _rules.Bind(this, world, squad);

        var platoon = PlatoonOf(world, squad);
        if (platoon?.Campaign is { } campaign && PhasePackage(world, platoon, campaign) is { } phase) InstallPhasePackage(world, board, phase);

        board.Update(_rules, world.GameHours);
        StepWar(world, squad, board);
        StepPackage(world, squad, board, campaign: platoon?.Campaign is not null);
        if (board.BarWaits) _rules.RetryTable(board);

        // A contract that ended: its leader says the package's contract end talk to the employer (event 30, FUN_14026a110).
        if (board.TakeEnded() is { Package: { ContractEndTalk: { } talk } ended, Target: var employer } && !squad.Leader.IsNone)
        {
            world.Defer(new Dialogue.DialogueEvent(squad.Leader, employer, Dialogue.DialogueSystem.ContractJobEnded, talk)
                { Tick = world.Tick + 1, EndedContract = ended.Id });
        }

        // Every loaded platoon acts out its package's goals in the original, so its members get full minds, a campaign's and a held one's too.
        for (int k = 0; k < squad.Members.Count; k++) GiveMindIfNone(world, squad, board, k);

        CountCrowd(world, squad, board);

        squad.Resume = false;
        _claims.ClaimTurrets(world, board, squad);
        _claims.ClaimSeats(world, board, squad);
        _beds.Claim(world, board, squad, this);
        _claims.ClaimSitting(world, board, squad, _townPlaces);
        ClaimWork(world, squad);
        FindGate(world, board, squad);
        _claims.ClaimTownPosts(world, board, squad, _townPlaces);
        _claims.ClaimGatePosts(world, board, squad);
        _claims.ClaimHomeGuardPosts(world, board, squad, _townPlaces, Settings.PostSlack);
    }

    /// <summary>
    /// Member <paramref name="k"/> of a squad the AI moves gets its mind. An autonomous squad's members keep their player-faction minds
    /// (<see cref="PlayerSideMinds"/>); a prisoner it keeps has none.
    /// </summary>
    void GiveMindIfNone(World world, Squad squad, Blackboard board, int k)
    {
        if (squad.Autonomous || !world.Characters.TryResolveNext(squad.Members[k], out int s)) return;

        if (world.Characters.Cold(s)!.Ai is null or { PlayerSide: true }) GiveMind(world, squad, board, k, s);
    }

    /// <summary>
    /// The squad's crowd counted from its members' goals now: on the package cadence, and in the serial step after a think that moved a crowded
    /// goal (<see cref="Blackboard.CrowdMoved"/>). The original's goal setter writes the member's entry at once (<c>FUN_14050caf0</c> to
    /// <c>FUN_140269e90</c>, <b>Verified</b>): counted on the cadence alone, a whole squad took the Medic goal together and left it together, over
    /// and over, before a bandage was on (#4238).
    /// </summary>
    static void CountCrowd(World world, Squad squad, Blackboard board)
    {
        board.CrowdMoved = false;
        board.Crowd.Clear();
        board.CrowdEntries.Clear();
        for (int k = 0; k < squad.Members.Count; k++)
            if (world.Characters.TryResolveNext(squad.Members[k], out int s)) Crowd(squad, board, k, world.Characters.Cold(s)!);
    }

    /// <summary>
    /// Member <paramref name="k"/>'s goal counts in the squad's crowd.
    /// </summary>
    static void Crowd(Squad squad, Blackboard board, int k, CharacterCold cold)
    {
        if (cold.Ai?.Goal is not { } g) return;

        board.Crowd[g.Task.Type] = board.Crowd.GetValueOrDefault(g.Task.Type) + 1;
        board.CrowdEntries.Add(new CrowdEntry(squad.Members[k], g.Task.Type, CrowdTarget(g.Task.Target, squad, board, squad.Members[k])));
    }

    /// <summary>
    /// Member <paramref name="k"/> (slot <paramref name="s"/>) gets a mind of the squad's package and its own lists (<see cref="OwnGoals"/>).
    /// </summary>
    void GiveMind(World world, Squad squad, Blackboard board, int k, int s)
    {
        var table = world.Characters;
        var cold = table.Cold(s)!;
        var p = table.Next[s].Position;
        cold.Ai = new AiMind
        {
            Squad = squad,
            MemberIndex = k,
            Post = OccupierPost(world, board, k) ?? new Vector2(p.X, p.Z),
            RaceGoals = OwnGoals(squad, board, cold),
            Resume = squad.Resume,
            Shopping = ShoppingList.Make(data.Db, cold.RecordId, world.Seed, Rng.Key(table.IdOf(s))),
        };
    }

    /// <summary>
    /// A character that joined a squad with a board since that squad's last cadence (spawned, split off, recruited) gets the mind the cadence would
    /// give it (<see cref="MindAndCrowd"/>) at once: the original builds every character's AI at its creation and sets it
    /// up at its spawn (<c>FUN_14062af50</c>; <c>setupAI</c> <c>FUN_140621b70</c> from <c>FUN_140581770</c>, <b>Verified</b>), so it reacts to a
    /// hit from its first update. Serial, in the schedule step before the look and the think, squads and members in order; its goal counts in the
    /// crowd from the next cadence.
    /// </summary>
    void NewMinds(World world, Squad squad)
    {
        if (squad.Ai is not { } board || squad.Autonomous) return;   // an autonomous squad's members keep player-faction minds (PlayerSideMinds)

        var table = world.Characters;
        var minds = table.ColumnOf(ColdColumn.Mind);
        for (int k = 0; k < squad.Members.Count; k++)
        {
            if (!table.TryResolveNext(squad.Members[k], out int s) || minds[s] != 0 || !table.Next[s].Alive || table.Cold(s) is null) continue;

            GiveMind(world, squad, board, k, s);
        }
    }

    #endregion

    #region Player-faction minds

    /// <summary>
    /// <c>Character::setupAI</c>'s 243 Getting food of a player-faction character, an animal too (priority 3, weight 0.5, all hours;
    /// <c>FUN_140621b70</c>, <b>Verified</b>).
    /// </summary>
    static readonly AiGoal GettingFood =
        new(new AiTask("", "AQUIRE_FOOD_AT_HOMEBASE", TaskType.AquireFoodAtHomebase, TaskPriority.Urgent, TaskTargetType.Specific, TaskEndEvent.Nothing),
            0, 100, 0.5f);

    /// <summary>
    /// <c>Character::setupAI</c>'s 259 Picking up food of a player-faction animal (priority 3, weight 0.5, all hours; <c>FUN_140621b70</c>,
    /// <b>Verified</b>).
    /// </summary>
    static readonly AiGoal PickingUpFood =
        new(new AiTask("", "EAT_FOOD_ON_GROUND", TaskType.EatFoodOnGround, TaskPriority.Urgent, TaskTargetType.Specific, TaskEndEvent.Nothing),
            0, 100, 0.5f);

    /// <summary>
    /// Every member of a player's squad (<see cref="IsPlayers"/>) gets a player-faction mind (<see cref="AiMind.PlayerSide"/>) when it has none of
    /// that squad, an autonomous squad's members too (their roles are its package's, <see cref="PlayerSideRoles"/>); the squad's fallback board is
    /// made and stepped (<see cref="StepFallbackBoard"/>). Serial, before the look and the think, so every player-faction character with a squad
    /// runs the chooser.
    /// </summary>
    void PlayerSideMinds(World world, Squad squad)
    {
        StepFallbackBoard(squad);
        for (int k = 0; k < squad.Members.Count; k++) GivePlayerSideMind(world, squad, k);
    }

    /// <summary>
    /// A player's squad runs its faction's <c>AI fallback</c> packages: the Platoon constructor adds them to every platoon, the player's too
    /// (<c>FUN_1407ee2d0</c> → <c>FUN_140271fd0</c>), and the chooser's tiers read the running package's role lists with no player test
    /// (<c>FUN_140510d60</c>; <b>Verified</b>, docs/game/ai.md "Other records that touch the AI"). Its board of them (<see cref="Squad.FallbackAi"/>)
    /// is made when it has none for the squad's faction, then stepped without the class rules (<see cref="Blackboard.Update"/>: a lone slot-0
    /// package runs, of several a plain one): Meitou acts out none of a player's squad's packages but their role lists. None while the faction
    /// lists no fallback, as the base data's player faction.
    /// </summary>
    void StepFallbackBoard(Squad squad)
    {
        if (squad.FallbackFaction != squad.Faction)
        {
            var fallback = PlayerFactionId(squad.Faction) is { } id ? data.Ai.Fallback(id) : [];
            squad.FallbackAi = fallback.Count == 0 ? null : new Blackboard(fallback.Select(p => new SlottedPackage(0, p)));
            squad.FallbackFaction = squad.Faction;
        }

        squad.FallbackAi?.Update();
    }

    /// <summary>
    /// The FACTION record a player-faction character or squad of <paramref name="faction"/> takes its lists from: its own, else the base player
    /// faction's (multiplayer clan factions are made at runtime with no record of their own).
    /// </summary>
    string? PlayerFactionId(int faction) => data.FactionId(faction) ?? data.FactionId(data.PlayerFaction);

    /// <summary>
    /// Member <paramref name="k"/> gets its player-faction mind when it is of the player's faction (<c>+0x250</c>; not a prisoner the squad keeps),
    /// unless it holds one of this squad; an engine goal of the mind it had lets go first. Its shopping list serves an autonomous squad's package
    /// goal 118.
    /// </summary>
    void GivePlayerSideMind(World world, Squad squad, int k)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(squad.Members[k], out int s) || !table.Next[s].Alive || table.Cold(s) is not { } cold) return;
        if (!cold.IsPlayer && (cold.Faction < 0 || !data.IsPlayerFaction(world, cold.Faction))) return;   // setupAI's branch: the faction's
        if (cold.Ai is { PlayerSide: true } held && ReferenceEquals(held.Squad, squad)) return;

        if (cold.Ai?.Duty is not null) _duties?.Release(world, s, DutyEnd.Replanned);
        var p = table.Next[s].Position;
        cold.Ai = new AiMind
        {
            Squad = squad,
            MemberIndex = k,
            Post = new Vector2(p.X, p.Z),
            Player = true,
            PlayerSide = true,
            RaceGoals = PlayerOwnGoals(cold),
            Shopping = ShoppingList.Make(data.Db, cold.RecordId, world.Seed, Rng.Key(table.IdOf(s))),
        };
    }

    /// <summary>
    /// A player-faction character's own lists (<c>setupAI</c>, <b>Verified</b>): its faction's <c>AI Goals</c> (the player platoon runs no contract),
    /// then 243 Getting food unless held; an animal then its race's <c>AI Goals</c> and 259 Picking up food unless held, without 230.
    /// <c>setupAI</c> first puts 14 Idleness (priority 1, weight 0.1) and 32 Self preservation (priority 3, weight 1.0, itself) in every
    /// character's own list; Meitou weighs them outside it: 32 as every mind's urgent candidate (<see cref="SelfPreservationGoal"/>), 14 as the
    /// default task and the mover's IDLE (<see cref="Idle"/>), not as a priority-1 candidate. The scored 14 is dropped while its list B
    /// <c>!162 !157</c> holds; it survives while the character is prone or holds a weapon, and plans only the sheathing of a standing one.
    /// </summary>
    IReadOnlyList<AiGoal> PlayerOwnGoals(CharacterCold cold)
    {
        string? faction = PlayerFactionId(cold.Faction);
        var factionGoals = data.Ai.OwnGoals(null, faction, withFaction: true);
        bool animal = Factions.SquadRegistry.IsAnimal(cold);
        var own = new List<AiGoal>(animal ? data.Ai.OwnGoals(cold.Race?.StringId, faction, withFaction: true) : factionGoals);
        if (!own.Exists(g => g.Task.Type == GettingFood.Task.Type)) own.Insert(factionGoals.Count, GettingFood);
        if (!animal) return own;

        own.RemoveAll(g => g.Task.Type == TaskType.EatARandomDeadBody);
        if (!own.Exists(g => g.Task.Type == PickingUpFood.Task.Type)) own.Add(PickingUpFood);

        return own;
    }

    #endregion

    #region Gates

    /// <summary>
    /// How far from a gate's leaf its gate guard stands (Observed, <c>Task_ManTheGate</c>: the door's point 15 along its normal).
    /// </summary>
    const float GateGuardOut = 15;

    /// <summary>
    /// The side shifts of a gateway door's guard posts along cross(way out, up), in the order they are made (<c>FUN_14038b650</c>: +19, then -38,
    /// -15 and +68 from the one before).
    /// </summary>
    static readonly float[] GatePostShifts = [19, -19, -34, 34];

    /// <summary>
    /// Sets <see cref="Blackboard.Gate"/>: the cached home (<see cref="Blackboard.GateHome"/>) when it is a gate, else, for a squad with a gate
    /// guard, the town's gate nearest the squad (the original's <c>HOME_GATE</c> chain, docs/game/ai-tasks.md "Town goals"); its first door's leaf,
    /// from the door gate (none headless). Kept while the gate stays the same.
    /// </summary>
    void FindGate(World world, Blackboard board, Squad squad)
    {
        board.GateHome ??= board.OwnHome;   // the HOME_GATE hand is cached on its first resolve and never follows a later change of the home
        var town = board.HomeTown;
        TownBuilding? gate = board.GateHome is { IsGate: true } home ? home : null;
        if (gate is null && board.Crowd.ContainsKey(TaskType.ManTheGate))
            gate = NearestGate(town, Flat(squad.Position));

        if (gate is null)
        {
            board.Gate = null;
            return;
        }

        bool inside = gate.RuntimeKey is not null || (squad.Conduct & SquadConduct.GateInside) != 0;
        if (board.Gate is { } kept && kept.Building == gate && kept.Inside == inside) return;
        var centre = town.IsNone ? Flat(gate.Position) : TownExit.Centre(world, data, town);
        board.Gate = PostOf(world, gate, centre, inside);
    }

    /// <summary>
    /// The gate of <paramref name="town"/> nearest <paramref name="at"/> (the fallback of <see cref="FindGate"/>): a placed town's building with
    /// <c>is wall gate</c>, or an outpost's complete wall gate the player built (<see cref="TownPlaceIndex.OutpostGates"/>, an outpost a squad has
    /// as its town; Meitou only, the original plans no goals for the player's squads); null for no town or a town without one.
    /// </summary>
    TownBuilding? NearestGate(CampaignTown town, Vector2 at)
    {
        if (town.IsNone) return null;

        TownBuilding? gate = null;
        float best = float.MaxValue;
        var buildings = town.Site >= 0 ? data.Sites[town.Site].Buildings : _townPlaces.OutpostGates(town.PlayerTown);
        foreach (var b in buildings)
        {
            float d = Vector2.DistanceSquared(Flat(b.Position), at);
            if (b.IsGate && d < best) (gate, best) = (b, d);
        }

        return gate;
    }

    /// <summary>
    /// The post of <paramref name="gate"/> (see <see cref="FindGate"/>) for a town centred at <paramref name="town"/>; null: no door, or its leaf's
    /// place not known. <paramref name="inside"/>: its guards stand on the town's side (<b>engine choice</b> for a gate the player built, an
    /// outpost's: a guard posted outside would pass through it and so unlock and open the player's gate on its way).
    /// </summary>
    internal static GatePost? PostOf(World world, TownBuilding gate, Vector2 town, bool inside = false)
    {
        Locks.Fixture? door = null;
        foreach (var f in world.Fixtures.OfBuilding(gate.Key))
            if (f.Kind == Locks.FixtureKind.Door && (door is null || f.DoorIndex < door.DoorIndex)) door = f;
        if (door is null || world.Fixtures.DoorSpotOf(door) is not { } leaf) return null;

        var post = new GatePost(gate, leaf.Centre with { Y = leaf.Foot }, GuardSide(leaf, town, inside), leaf.HalfWidth, inside);
        return post with { Posts = GatePosts(world.Walkability, post) };
    }

    /// <summary>
    /// The unit X/Z way through <paramref name="leaf"/> its guards face: towards the door's outer marker (<see cref="Locks.DoorSpot.Outward"/>, as
    /// the original's gate guard and gate posts take it); for a guard posted <paramref name="inside"/>, and for a leaf whose markers are not known,
    /// away from <paramref name="town"/>, the town's centre (<b>engine choice</b>).
    /// </summary>
    static Vector2 GuardSide(Locks.DoorSpot leaf, Vector2 town, bool inside)
    {
        var outward = new Vector2(leaf.Outward.X, leaf.Outward.Z);
        if (!inside && outward.LengthSquared() > 1e-6f) return Vector2.Normalize(outward);

        var way = Vector2.Normalize(new Vector2(leaf.Normal.X, leaf.Normal.Z));
        return Vector2.Dot(way, Flat(leaf.Centre) - town) < 0 ? -way : way;
    }

    /// <summary>
    /// A gate door's guard posts (<c>FUN_14038b650</c>, <b>Verified</b>, docs/game/ai-tasks.md "Gate posts"): the outer point pushed out by 1.1
    /// times the distance between the door's points (48 from the leaf), shifted along cross(way out, up) by each of <see cref="GatePostShifts"/>,
    /// on the ground there and facing out. A guard posted inside gets them on the town's side.
    /// </summary>
    static HomeSpot[] GatePosts(IWalkability walk, GatePost gate)
    {
        float reach = Locks.DoorPoints.Offset + 2 * Locks.DoorPoints.Offset * Locks.DoorPoints.OuterFactor;
        var way = gate.Inside ? -gate.Out : gate.Out;
        var centre = Flat(gate.Door) + way * reach;
        var side = new Vector2(-way.Y, way.X);
        float yaw = StrictMathF.Atan2(gate.Out.X, gate.Out.Y);
        var posts = new HomeSpot[GatePostShifts.Length];
        for (int i = 0; i < posts.Length; i++)
        {
            var at = centre + side * GatePostShifts[i];
            var spot = new Vector3(at.X, walk.GroundHeight(at.X, at.Y, gate.Door.Y), at.Y);
            posts[i] = new HomeSpot(HomeSpotKind.Guard, spot, yaw) { NodeType = 2 };
        }

        return posts;
    }

    /// <summary>
    /// Whether a member of <paramref name="board"/>'s squad stands at a post of the gate it guards for goal <paramref name="type"/>: its home is
    /// that gate and the goal is a home guard post goal (38, 268: a gateway's posts are in the gate's own node list, which the home search reads,
    /// <c>FUN_14038b650</c>), or 157 Static town guard while it holds no town post (<b>engine choice</b>: it stands where the home's guard goals do).
    /// A gate whose layout has nodes of its own (none in the base data) is a home like any other (<b>engine choice</b>).
    /// </summary>
    internal static bool GuardsGatePost(Blackboard board, TaskType type) =>
        board.Gate is { Posts.Count: > 0 } gate && board.Home == gate.Building && !HasNodes(gate.Building)
        && type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
            or TaskType.StandAtGuardNodeHometownOutside;

    /// <summary>
    /// Whether <paramref name="building"/>'s layout puts a node a goal may stand at in it.
    /// </summary>
    static bool HasNodes(TownBuilding building)
    {
        foreach (var s in building.Spots) if (s.IsNode) return true;
        return false;
    }

    /// <summary>
    /// Where a gate's gate guard stands: <see cref="GateGuardOut"/> out from its leaf, or in from it for a guard posted inside
    /// (<see cref="GatePost.Inside"/>; it still faces out).
    /// </summary>
    internal static Vector3 FrontOf(GatePost gate)
    {
        float side = gate.Inside ? -GateGuardOut : GateGuardOut;
        return gate.Door + new Vector3(gate.Out.X, 0, gate.Out.Y) * side;
    }

    /// <summary>
    /// Where a guard of a gate it lives in stands (the gate guard stands at <see cref="FrontOf"/>, <see cref="Locks.GateGoals"/>): the gate post it
    /// holds (<see cref="AiMind.GatePost"/>). Null for other goals, without a post, and for 157 while it holds a town post.
    /// </summary>
    internal static HomeSpot? GateSpot(Blackboard board, AiMind mind, TaskType type)
    {
        if (!GuardsGatePost(board, type) || board.Gate is not { } gate) return null;
        if (type == TaskType.StandAtGuardNodeHometownOutside && mind.TownPost is not null) return null;
        if (mind.GatePost is not { } held || held.Gate != gate.Building || held.Index >= gate.Posts.Count) return null;

        return gate.Posts[held.Index];
    }

    #endregion

    #region Turrets

    /// <summary>
    /// How many directions round a turret's usage node <see cref="NodeStand"/> tries at each distance.
    /// </summary>
    const int NodeStandDirections = 16;

    /// <summary>
    /// Within this (squared 2.25e6) of the character the turret finder's pick has factor 1; within 600 in melee mode it has 0.8.
    /// </summary>
    const float TurretNear = 1500, TurretNearMelee = 600;

    /// <summary>
    /// The turret goals' (149, 222, 234) finder factor for the turret found at distance <paramref name="d2"/> squared (<c>FUN_1408ccc70</c>,
    /// <b>Verified</b> from the registry and decompile): 1.0 within 1500, else 0.3; in melee combat mode 0.8 within 600, else 0.05.
    /// </summary>
    internal static float TurretFactor(float d2, bool melee) =>
        melee ? d2 <= TurretNearMelee * TurretNearMelee ? 0.8f : 0.05f : d2 <= TurretNear * TurretNear ? 1 : 0.3f;

    /// <summary>
    /// The hunger level below which a turret goal's desire drops to <see cref="TurretHungry"/> with an empty stomach and no enemy sensed
    /// (<c>DAT_1416efdd4</c>).
    /// </summary>
    const float TurretHungerBelow = 2.1f;

    /// <summary>
    /// A turret goal's desire for a hungry character (<c>DAT_141696c90</c>).
    /// </summary>
    const float TurretHungry = 0.4f;

    /// <summary>
    /// The least and largest squared distance an NPC's turret cut allows (<c>DAT_14168dae4</c>, <c>DAT_1416888b4</c>), and its factor on the
    /// nearest enemy's squared distance (<c>DAT_1416852f0</c>).
    /// </summary>
    const float TurretCutMin = 10000, TurretCutMax = 1e6f, TurretCutFactor = 1.2f;

    /// <summary>
    /// A player-faction character's turret cut with a 234 job or a 146 queued (<c>DAT_1416888b0</c>), and with Ranged alone (<c>DAT_1416e3460</c>).
    /// </summary>
    const float TurretCutJob = 1e8f, TurretCutRanged = 62500;

    /// <summary>
    /// AI slot 35 (<c>FUN_140598080</c>, <b>Verified</b>, decompile and constants), the desire of the turret rows 149, 222, 234 and 146: 0 when
    /// carrying, or Passive outside melee combat mode; for a character of the player's faction 1 with a 146 in its order queue, else 0 with neither
    /// a 234 job nor Ranged; 0 when its target is a building (<paramref name="building"/>, the turret of a 146; <c>FUN_140792910</c> resolves
    /// building hands only, so 149 and 222 with <c>targeting</c> 0 and 234 on the character itself have no cut) farther in squared distance than the
    /// cut: an NPC's clamp(the nearest enemy's x 1.2, 1e4, 1e6) (<see cref="SenseBlock.NearestEnemy"/>), a player-faction one's 1e8 with the job,
    /// 62500 on Ranged alone; then 2 with an enemy sensed while it mans a turret (Character <c>+0x260</c>, the turret hand <c>TurretBuilding</c>
    /// slot 150 <c>FUN_140434d20</c> writes from <c>Task_UseTurret</c>'s update; Meitou: <see cref="CharacterCold.Gunning"/>), 0.4 hungry (hunger
    /// below 2.1, stomach empty) with none sensed, else 1.
    /// </summary>
    internal float TurretDesire(World world, int slot, Vector3? building = null)
    {
        if (world.Characters.Cold(slot) is not { } cold || !cold.Carrying.IsNone) return 0;
        if (PassiveOffMelee(world, slot, cold)) return 0;

        var senses = _aggro?.SensesOf(slot);
        float cut = TurretCut(senses);
        if (data.IsPlayerFaction(world, cold.Faction))
        {
            if (!PlayerSideTurretWanted(cold, out bool queued, out bool job)) return 0;
            if (queued) return 1;

            cut = job ? TurretCutJob : TurretCutRanged;
        }

        if (building is { } at && Vector3.DistanceSquared(world.Characters.Previous[slot].Position, at) > cut) return 0;

        int enemies = senses?.Enemies ?? 0;
        if (enemies > 0 && cold.Gunning is not null) return 2;

        bool hungry = cold.Medical is { Hunger: < TurretHungerBelow, Fed: <= 0 };
        return hungry && enemies == 0 ? TurretHungry : 1;
    }

    /// <summary>
    /// An NPC's turret cut: clamp(the nearest enemy's squared distance x 1.2, 1e4, 1e6); no enemy (the float maximum) gives 1e6.
    /// </summary>
    static float TurretCut(SenseBlock? senses) =>
        Math.Clamp((senses?.NearestEnemy ?? float.MaxValue) * TurretCutFactor, TurretCutMin, TurretCutMax);

    /// <summary>
    /// Passive (standing order 13, the <c>+0x450</c> object's <c>+0x12c</c>) and not in melee combat mode (<c>FUN_140436610</c>).
    /// </summary>
    static bool PassiveOffMelee(World world, int slot, CharacterCold cold)
    {
        if ((cold.Orders & CharacterOrders.Passive) == 0) return false;

        var table = world.Characters;
        return world.SystemOf<Combat.CombatSystem>() is not { } combat || !combat.IsInCombatMode(table, table.IdOf(slot), cold, melee: true, ranged: false);
    }

    /// <summary>
    /// Slot 35's player-faction gate: a 146 in the order queue (<c>FUN_140507c10</c>, <paramref name="queued"/>: the desire is 1 at once), else a
    /// 234 job (<c>FUN_140507200</c>; <paramref name="job"/>, either of the two) or Ranged (<see cref="Orders.RangedMode"/>); without any the desire is 0.
    /// </summary>
    static bool PlayerSideTurretWanted(CharacterCold cold, out bool queued, out bool job)
    {
        queued = cold.OrderQueue.Any(o => o.Row == TaskType.UseTurret);
        job = queued || cold.Jobs.Exists(j => j.Type == TaskType.ManATurretPlayerJob);

        return job || Orders.RangedMode(cold);
    }

    /// <summary>
    /// Where a turret is manned: within its <c>use range</c> of its usage node, where the original's gunner stops on the way to that node
    /// (<see cref="NodeStand"/>; docs/game/combat.md "Manning"). A turret without a node, or with no walkable ground round it, keeps the search
    /// round its gun: the first of a few distances behind it whose ground is walkable at the turret's height, else beside or before it, else the
    /// nearest roof or walkway floor within reach, else the turret's own position (keeping its height so a roof turret never falls back to the
    /// ground below it).
    /// </summary>
    internal static Vector3 TurretSpot(World world, in TurretPost turret)
    {
        var walk = world.Walkability;
        var atNode = turret.UseNode is { } node ? NodeStand(walk, turret, node) : null;

        return atNode ?? TurretStand(walk, turret) ?? TurretFloor(walk, turret) ?? turret.Position;
    }

    /// <summary>
    /// The walkable spot at the node's height farthest inside the turret's <c>use range</c> of its usage node: rings from 0.9 of that range in to
    /// the node, each tried from the node's back (<see cref="TurretPost.NodeBackYaw"/>) round to its front; null when none is walkable. The
    /// original's gunner stops as soon as it is within <c>use range</c> of the node, behind it (<b>Observed</b>, docs/game/combat.md "Manning");
    /// the node itself may hang over a drop (a terrace turret's does).
    /// </summary>
    static Vector3? NodeStand(IWalkability walk, in TurretPost turret, Vector3 node)
    {
        var at = Flat(node);
        float heading = turret.NodeBackYaw;

        for (float d = turret.UseRange * 0.9f; d > 0; d -= 1)
        {
            if (NodeRingStand(walk, at, node.Y, d, heading) is { } spot) return spot;
        }

        return Stand(walk, at, node.Y) is { } on && MathF.Abs(on.Y - node.Y) <= MovementSystem.FloorSlack ? on : null;
    }

    /// <summary>
    /// The first walkable spot <paramref name="d"/> off <paramref name="at"/> at the height <paramref name="nearY"/>, trying the directions from
    /// <paramref name="heading"/> alternately to either side; null when none is.
    /// </summary>
    static Vector3? NodeRingStand(IWalkability walk, Vector2 at, float nearY, float d, float heading)
    {
        for (int i = 0; i < NodeStandDirections; i++)
        {
            // 0, +1, -1, +2, -2 ... steps from the heading
            int step = (i + 1) / 2 * (i % 2 == 0 ? -1 : 1);
            float angle = heading + step * MathF.Tau / NodeStandDirections;
            var p = at + new Vector2(StrictMathF.Sin(angle), StrictMathF.Cos(angle)) * d;
            if (Stand(walk, p, nearY) is { } spot && MathF.Abs(spot.Y - nearY) <= MovementSystem.FloorSlack) return spot;
        }

        return null;
    }

    /// <summary>
    /// The first walkable spot at the turret's height: a few distances behind it within reach, then farther behind within its <c>use range</c> (up to
    /// 16), then beside, before, and on it; null when none is walkable.
    /// </summary>
    static Vector3? TurretStand(IWalkability walk, in TurretPost turret)
    {
        var at = Flat(turret.Position);
        var forward = new Vector2(StrictMathF.Sin(turret.Yaw), StrictMathF.Cos(turret.Yaw));
        var side = new Vector2(forward.Y, -forward.X);
        float nearY = turret.Position.Y;
        float reach = TurretReach(turret);

        for (float d = reach * 0.6f; d >= 2; d -= 2)
            if (Stand(walk, at - forward * d, nearY) is { } behind) return behind;
        for (float d = reach * 0.6f + 2; d <= MathF.Min(turret.UseRange, 16); d += 2)
            if (Stand(walk, at - forward * d, nearY) is { } farther) return farther;
        for (int k = 0; k < 2; k++)
            if (Stand(walk, at + side * (k == 0 ? 4 : -4), nearY) is { } beside) return beside;

        return Stand(walk, at + forward * 4, nearY) ?? Stand(walk, at, nearY);
    }

    /// <summary>
    /// The nearest roof or walkway floor (within <see cref="MovementSystem.FloorSlack"/> of the turret's height) behind the turret, else at it, when
    /// it lies inside the turret's <c>use range</c>; null otherwise.
    /// </summary>
    static Vector3? TurretFloor(IWalkability walk, in TurretPost turret)
    {
        var at = Flat(turret.Position);
        var forward = new Vector2(StrictMathF.Sin(turret.Yaw), StrictMathF.Cos(turret.Yaw));
        var back = at - forward * (TurretReach(turret) * 0.6f);
        float nearY = turret.Position.Y;
        float useRangeSq = turret.UseRange * turret.UseRange;

        var backFloor = walk.FloorNear(back.X, back.Y, nearY, MovementSystem.FloorSlack);
        if (backFloor is { } b && Vector2.DistanceSquared(Flat(b), at) <= useRangeSq) return b;

        var nearFloor = walk.FloorNear(at.X, at.Y, nearY, MovementSystem.FloorSlack);
        return nearFloor is { } n && Vector2.DistanceSquared(Flat(n), at) <= useRangeSq ? n : null;
    }

    /// <summary>
    /// The distance behind a turret its gunner spot is sought within: its <c>use range</c> clamped to 2..10.
    /// </summary>
    static float TurretReach(in TurretPost turret) => MathF.Max(MathF.Min(turret.UseRange, 10), 2);

    /// <summary>
    /// The walkable surface at <paramref name="p"/> near height <paramref name="nearY"/>, or null when it is not walkable there.
    /// </summary>
    static Vector3? Stand(IWalkability walk, Vector2 p, float nearY) =>
        walk.TryStand(p.X, p.Y, nearY, out float y) ? new Vector3(p.X, y, p.Y) : null;

    #endregion

    #region Squads and packages

    /// <summary>
    /// The packages and template of each squad template id (<see cref="TemplateOf"/>); derived from the data, not hashed.
    /// </summary>
    readonly Dictionary<string, (IReadOnlyList<SlottedPackage> Packages, SquadTemplate? Template)> _templates = [];

    /// <summary>
    /// Squads already looked at (ids are never reused); derived from the squads, so not part of the hash.
    /// </summary>
    readonly HashSet<int> _looked = [];

    /// <summary>
    /// The contract time the war manager's phase package is installed with (<c>FUN_140272240</c> called with 24 game hours, <b>Verified</b>); only
    /// the classes whose finished test reads it end there (<see cref="Blackboard.PhaseContract"/>).
    /// </summary>
    const double PhaseHours = 24;

    /// <summary>
    /// The "Attack enemies" goal (16) for a debug spawn that must aggro (<see cref="Squad.DebugAggro"/>), made on first use; null when the data has
    /// none.
    /// </summary>
    AiGoal? _attackEnemiesGoal;

    /// <summary>
    /// The package a debug spawn's group runs (<see cref="Squad.DebugPatrol"/>): "Patrol map (short range)", the base game's wild patrol (signal 6
    /// GoOutOnPatrol; leader Patrol, squad Follow leader, both Attack enemies and Protect allies).
    /// </summary>
    internal const string DebugPatrolPackage = "2672-gamedata.base";

    /// <summary>
    /// The town a squad made at <paramref name="at"/> starts in: the one whose radius holds it, else the nest it stands in.
    /// </summary>
    CampaignTown StartTown(World world, Vector3 at) =>
        CurrentTown(world, at) is { IsNone: false } town ? town : StatusTownAt(data, world, at, CampaignTown.None);

    /// <summary>
    /// Whether a squad given <paramref name="building"/> as its home notes its template there on attaching: when the building has no record (a
    /// save from before records), or when the record's template is no other squad's that has the building as its given home: a homeless squad's
    /// stamp, which saves from before #1567 hold (engine choice: such a record is repaired by the residents).
    /// </summary>
    static bool NeedsNote(World world, string building, SquadTemplate template)
    {
        if (world.Fixtures.RecordOf(building) is not { } record) return true;
        if (record.Template is not { } stamped || stamped == template.Id) return false;

        foreach (var other in world.Squads.All)
            if (other.TemplateId == stamped && other.HomeBuilding?.Key == building) return false;
        return true;
    }

    /// <summary>
    /// Gives a squad its AI: its home (assigned, or the one its town gave it), whose template and initial door state apply, and a new blackboard of
    /// its template's packages and its faction's <c>AI fallback</c> (<see cref="AiDatabase.Packages(SquadTemplate, string, bool)"/>), taken as
    /// already in the town it starts in; a saved squad's AI state is applied to it. A debug spawn's group takes its patrol package instead
    /// (<see cref="Squad.DebugPatrol"/>).
    /// </summary>
    void Attach(World world, Squad squad)
    {
        var (packages, template) = PackagesOf(squad);

        // A platoon's squad on the road has no building of its own to claim (only one its town gave it), nor has a squad without packages (slaves
        // obeying another squad, Runs).
        bool given = squad.HomeBuilding is not null;
        var home = PlatoonOf(world, squad) is null && packages.Count > 0 ? AssignHome(world, squad, template) : squad.HomeBuilding;

        // Only a home the squad was given is an assignment (FUN_140553210): one its town gave it was noted when it was made, a saved squad's now
        // when its record needs it. A bar squad or roamer has no home in the original, so the building AssignHome picks for it (engine choice)
        // keeps its residents' record (#1567: a Mercenary guild squad's template on Blister Hill's bar refused its beds).
        if (given && home is not null && template is not null)
        {
            if (world.Fixtures.RecordOf(home.Key) is { Template: { } stamped } && squad.Town >= 0
                && world.Fixtures.IsHousemateOf(data, squad.Town, home.Key, stamped, template))
            {
                // Repair saves written before 2963fbb90 where a housemate squad overwrote its host resident's designation and template (#3447).
                world.Fixtures.NoteMade(home.Key, template);
                world.Fixtures.NoteAssigned(home.Key, template);
            }
            else if (NeedsNote(world, home.Key, template)) world.Fixtures.NoteAssigned(home.Key, template);
            else world.Fixtures.NoteHoused(home.Key, template);
        }

        // The template's initial door state applies to the home it is given (docs/game/locks.md "Doors"); the first squad's wins, a saved building
        // keeps its own.
        if (home is not null) world.Fixtures.ApplyInitialDoorState(home.Key, template?.InitialDoorState ?? 0);
        string? faction = data.FactionId(squad.Faction);
        squad.Ai = new Blackboard(template is null ? packages : data.Ai.Packages(template, faction, squad.Restored))
        {
            Town = squad.Town,
            Size = IntactSize(world, squad, template),
            OwnHome = home,
            Home = home,
            HomePublic = given && home is not null ? world.Fixtures.IsPublic(home.Key) : true,

            // A patrol package a save restores as running counts its 12 hours from the load (engine choice: Meitou does not save the stamp).
            PatrolStart = world.GameHours,
        };

        NoteAnimalsOnly(world.Characters, squad, squad.Ai);

        // The town it starts in (a nest too), taken as already entered (engine choice: no ENTER_TOWN line for every squad a town or nest makes);
        // a saved squad then takes its saved town.
        if (TownPosition(world, squad) is { } at) (squad.Ai.InTown, squad.Ai.InTownSince) = (StartTown(world, at), world.GameHours);

        // A player's squad the AI starts to run keeps the town it was in and its hour (the original's platoon has one blackboard throughout).
        if (IsPlayers(world, squad))
        {
            StepStay(world, squad, false);
            (squad.Ai.InTown, squad.Ai.InTownSince) = (squad.StayTown, squad.StaySince);
        }
        else if (TownStay.Of(squad.StayTown, squad.StaySince) is { } back)
        {
            // A wild squad KeepWild brought back goes on with its stay in the town it stopped in, as the original's platoon keeps its blackboard
            // while it is out of the world.
            (squad.Ai.InTown, squad.Ai.InTownSince) = back;
            (squad.StayTown, squad.StaySince) = (CampaignTown.None, 0);
        }

        if (squad.StayMission is { } mission) squad.Ai.HeldMission = CampaignTown.OfSite(mission);
        squad.StayMission = null;

        // The town and arrival hour its platoon's save record held, for the first squad in it since the load, made from the save's characters or
        // from its template (FUN_140272c20 reads currenttown and towntime into the platoon's blackboard).
        if (squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId) is { SavedTown: { } stay } platoon)
        {
            if (world.Saved is { } placed)
            {
                stay.Apply(squad.Ai, h => Saving.CurrentTownSave.TownOf(world, placed, h), world);
                if (stay.Mission is { } hand && stay.Package is { } ran && data.Ai.Package(ran) is { } bar && PackageClasses.IsBar(PackageClasses.Of(bar.Signal)))
                    squad.Ai.HeldMission = Saving.CurrentTownSave.TownOf(world, placed, hand);
            }

            platoon.SavedTown = null;
        }

        // Likewise the stay a wild or travelling platoon left the world with.
        if (squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId) is { Stay: { } kept } away)
        {
            if (!kept.Town.IsNone) (squad.Ai.InTown, squad.Ai.InTownSince) = kept;
            if (kept.Mission is { } site) squad.Ai.HeldMission = CampaignTown.OfSite(site);
            away.Stay = null;
        }

        if (squad.SavedAi is { } saved)
        {
            _rules.Bind(this, world, squad);
            saved.Apply(squad.Ai, data.Ai, _rules, world.Saved is { } population ? population.CharacterOf : null,
                world.Saved is { } towns ? h => Saving.WarSave.Town(world, towns, h) : null, world);
            squad.SavedAi = null;

            // A saved replacementAI clears the template's packages; the constructor then adds the faction's fallback (FUN_1407ee2d0).
            if (squad.Ai.Replacement is not null && template is not null && faction is not null) squad.Ai.AddAtSlotZero(data.Ai.Fallback(faction));
        }

        // An occupation it left the world in goes on in the town it comes back in (the original keeps the occupier's platoon and package,
        // docs/game/ai.md); the town is the one it was made in, as a squad made this tick has no positions yet.
        var there = CurrentTown(world, squad.Position);
        if (squad.LeftPackage is { } left && data.Ai.Package(left) is { } package
            && PackageClasses.Of(package.Signal) == PackageClass.OccupyTown && squad.Ai.Contract is null
            && OccupiablePlace(world, there) is not null && squad.Ai.Resume(package))
        {
            squad.Ai.InTown = there;
            OccupyResumed(world, squad, squad.Ai);
        }

        ResumeAssault(world, squad);
        squad.LeftPackage = null;
        if (squad.Autonomous) _autonomy.Settle(world, squad, squad.Ai);
    }

    /// <summary>
    /// A non-player member's own goal lists (<see cref="AiMind.RaceGoals"/>): its faction's <c>AI Goals</c> while no contract runs on the
    /// squad's blackboard, then its race's (<c>setupAI</c> reads the faction's only then, <b>Verified</b>), and for a debug spawn that must aggro
    /// (<see cref="Squad.DebugAggro"/>, engine API) Attack enemies.
    /// </summary>
    IReadOnlyList<AiGoal> OwnGoals(Squad squad, Blackboard board, CharacterCold cold)
    {
        string? faction = data.FactionId(cold.Faction);
        var own = data.Ai.OwnGoals(cold.Race?.StringId, faction, board.Contract is null);
        return squad.DebugAggro && AttackEnemiesGoal() is { } attack ? [.. own, attack] : own;
    }

    /// <summary>
    /// The "Attack enemies" goal (16) of the AI_TASK records, for a debug spawn that must aggro; null when the data has none.
    /// </summary>
    AiGoal? AttackEnemiesGoal()
    {
        if (_attackEnemiesGoal is { } known) return known;
        var task = data.Db.OfType(FcsRecordType.AiTask).Select(AiTask.From).FirstOrDefault(t => t.Type == TaskType.AttackEnemies);
        return _attackEnemiesGoal = task is null ? null : new AiGoal(task, 0, 100, 1f);
    }

    /// <summary>
    /// The package the war manager's record gives a campaign platoon for its phase (<c>FUN_140272570</c>: pt1, pt2 or retreat, the leader platoon's
    /// or the others'); null after the retreat or when the campaign lists none.
    /// </summary>
    AiPackage? PhasePackage(World world, Platoon platoon, CampaignInstance inst) =>
        inst.Phase <= 2 && world.SystemOf<PopulationSystem>()?.CampaignOf(inst.CampaignId)?.PackageOf(inst.Phase, inst.Leader == platoon.Id)
            is { } id ? data.Ai.Package(id) : null;

    /// <summary>
    /// Installs the phase package as the blackboard's override when it holds none or another (the war manager's check on every visit,
    /// <c>FUN_140272570</c>, <b>Verified</b>), with the 24 h contract time the original sets (+0x218). It ends by its class's finished test
    /// (<see cref="Blackboard.PhaseContract"/>), never by the campaign: one that ends is installed afresh on the next visit while the campaign
    /// still gives it (Retreat and refresh on an intact platoon is installed and ended on every visit, its template's packages running between,
    /// as in the original), and one the campaign no longer gives (removed, or the platoon released) stays until its test passes. An override that
    /// is already the package (a saved one) is marked as the phase's.
    /// </summary>
    void InstallPhasePackage(World world, Blackboard board, AiPackage package) =>
        board.StartContract(package, world.GameHours, PhaseHours, _rules, phase: true);

    /// <summary>
    /// The AI runs every squad that is not the player's: every platoon has a blackboard in the original and every member of one runs the chooser
    /// (<c>FUN_1405112b0</c> needs only the platoon, <b>Verified</b>). One whose template lists no AI packages has empty role lists, so its members
    /// weigh only 14, 32 and their own lists (<see cref="OwnGoals"/>) and stand idle otherwise; a slave of it plans with its master's Slave list
    /// (<see cref="ObeyedRoles"/>), and a campaign's platoon runs its phase package as the blackboard's override (<c>FUN_140272570</c>). A player's
    /// squad only when it is autonomous and a save held its AI (<see cref="Squad.SavedAi"/>): else it is attached when it is given a package
    /// (<see cref="TakePackage"/>).
    /// </summary>
    bool Runs(World world, Squad squad) => !IsPlayers(world, squad) || squad is { Autonomous: true, SavedAi: not null };

    /// <summary>
    /// The platoon whose squad this is when it is a loaded roaming or campaign platoon's (not a town's own saved squad, nor a wild one); null for
    /// any other squad. Such a squad claims no building of its own. Every loaded
    /// platoon runs its blackboard in the original (<c>FUN_1402732b0</c> from the platoon's slot 27,
    /// docs/game/ai.md "Blackboard update"), whatever its kind.
    /// </summary>
    Platoon? PlatoonOf(World world, Squad squad) =>
        squad.PlatoonId >= 0 && !squad.Pinned && !squad.Wild ? world.Platoons.Find(squad.PlatoonId) : null;

    /// <summary>
    /// Whether the running package moves the squad itself (the trader, the refugee, the shipping and retreat classes): one of its goals travels and a
    /// mission town is set. It names the squads whose mission town is the stand-in's target at unload and is saved.
    /// </summary>
    internal static bool BoardMoves(Blackboard board)
    {
        if (board.Destination.IsNone && board.MissionTown < 0 && board.RefugeeTarget < 0) return false;
        foreach (var role in board.Roles)
        {
            foreach (var goal in role)
                if (Travels(goal.Task.Type)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a goal walks its squad to the mission town: a travel goal, or 192 Delivering slaves, the shipping package's leader goal (a captive
    /// job).
    /// </summary>
    static bool Travels(TaskType type) =>
        TaskBehaviours.Of(type) == AiBehaviour.Travel || type == TaskType.GoToSomewhereForDeliveringSlaves;

    /// <summary>
    /// Whether the squad is the player's: of the player's faction, or with a player character among its members. Cached on the squad until its
    /// members, faction, player roster or table squad version changes.
    /// </summary>
    bool IsPlayers(World world, Squad squad)
    {
        if (squad.Faction == data.PlayerFaction && data.PlayerFaction >= 0 || world.Players.Of(squad.Faction) is not null) return true;

        var table = world.Characters;
        var stamp = (table.SquadVersion, world.Players.Version, squad.Faction, squad.Members.Count);
        if (squad.IsPlayersStamp == stamp) return squad.IsPlayersCache;

        var players = table.ColumnOf(ColdColumn.Player);
        bool found = false;
        foreach (var m in squad.Members)
        {
            if (table.TryResolveNext(m, out int s) && players[s] != 0)
            {
                found = true;
                break;
            }
        }

        squad.IsPlayersStamp = stamp;
        squad.IsPlayersCache = found;
        return found;
    }

    /// <summary>
    /// Whether building <paramref name="b"/> of town <paramref name="town"/> is no home for a town's squad: a human faction's ownership keeps a
    /// resident of another faction out (<see cref="FixtureRegistry.HumansKeepResidentsOut"/>), but not when it has the building only with a town a
    /// code mod claimed for it (<see cref="FixtureRegistry.OnlyWithClaim"/>), or a code mod took it over or ruined it
    /// (<see cref="FixtureRegistry.IsLostToMod"/>).
    /// </summary>
    bool KeepsResidentsOut(World world, int town, TownBuilding b) => world.Fixtures.IsLostToMod(b.Key)
        || world.Fixtures.HumansKeepResidentsOut(world, data, town, b.Key) && !world.Fixtures.OnlyWithClaim(data, town, b);

    /// <summary>
    /// Whether building <paramref name="key"/> is for sale to a faction a human plays (<see cref="FixtureRegistry.SalePrice"/>).
    /// </summary>
    static bool ForSaleToPlayers(World world, string key)
    {
        foreach (var played in world.Players.Factions)
        {
            if (world.Fixtures.SalePrice(key, played.Index) is not null) return true;
        }

        return false;
    }

    /// <summary>
    /// The template's own packages (without its faction's <c>AI fallback</c>, which <see cref="Attach"/> adds) and the template of a squad template
    /// id (none for an id that is no squad template), cached.
    /// </summary>
    internal (IReadOnlyList<SlottedPackage> Packages, SquadTemplate? Template) TemplateOf(string templateId)
    {
        if (_templates.TryGetValue(templateId, out var known)) return known;
        var template = data.Db.Find(templateId) is { } r && SquadFactory.IsTemplate(r) ? SquadTemplate.From(r) : null;
        var entry = (template is null ? (IReadOnlyList<SlottedPackage>)[] : data.Ai.Packages(template), template);
        _templates[templateId] = entry;
        return entry;
    }

    /// <summary>
    /// A debug group or a Hub street resident uses its walking package at slot zero without a faction fallback, including after a load.
    /// Other squads use their own template.
    /// </summary>
    (IReadOnlyList<SlottedPackage> Packages, SquadTemplate? Template) PackagesOf(Squad squad)
    {
        if (squad.DebugPatrol && data.Ai.Package(DebugPatrolPackage) is { } patrol)
            return ([new SlottedPackage(0, patrol)], null);

        if (Progression.HubPedestrians.StreetOf(squad) is not null && data.Ai.Package(Progression.HubPedestrians.Walk) is { } walk)
            return ([new SlottedPackage(0, walk)], null);

        return TemplateOf(squad.TemplateId);
    }

    /// <summary>
    /// The squad's own building: the one its town gave it (<see cref="Squad.HomeBuilding"/>, docs/game/factions-squads-towns.md "Town residents");
    /// for a squad without one (made without building data, or a save's without a home) an <b>engine choice</b>: among its town's buildings no other
    /// squad has, the nearest of the template's <c>building</c>; else by <c>building designation</c> a shop (SHOP) or the bar (BAR, or one of the
    /// town's bar squads; shared); else the nearest with beds, else the nearest at all. None for a squad without a town or a town without building
    /// data. A squad not of the player's faction is never given a building the player owns (the original's housing leaves player-owned buildings out,
    /// docs/game/factions-squads-towns.md "Town residents"; in a player town a code mod lets guests into or claimed for the player, one the player
    /// was given, <see cref="KeepsResidentsOut"/>).
    /// </summary>
    TownBuilding? AssignHome(World world, Squad squad, SquadTemplate? template)
    {
        bool players = world.Players.IsPlayed(squad.Faction);
        if (squad.HomeBuilding is { } given)
        {
            bool lostToMod = world.Fixtures.IsLostToMod(given.Key);
            if (players || !KeepsResidentsOut(world, squad.Town, given)) return given;

            // Bought before the squad came into the world, or in a save from before a bought house's squads moved out; taken over or ruined by a code
            // mod, it is given another house as Evict gives one.
            Rehome(world, squad, lostToMod ? HouseForSale(world, squad, given.Key) : null);
            if (lostToMod) Trading.TradeSystem.LoseBuilding(world, given.Key);
            return squad.HomeBuilding;
        }

        // The original looks for a home only at the purchase and finds none (AI::findHome, FUN_14099f370, then names its home town, no building).
        if (squad.MovedOut) return null;

        if (squad.Town < 0 || data.Sites[squad.Town].Buildings is not { Count: > 0 } buildings) return null;
        var taken = new HashSet<TownBuilding>(ReferenceEqualityComparer.Instance);
        foreach (var other in world.Squads.All)
            if (other.Ai is { OwnHome: { } h } && other.Town == squad.Town) taken.Add(h);
        var at = new Vector2(squad.Position.X, squad.Position.Z);
        TownBuilding? Nearest(Func<TownBuilding, bool> accept, bool shared = false)
        {
            TownBuilding? best = null;
            float bestD = float.MaxValue;
            foreach (var b in buildings)
            {
                if (!accept(b) || (!shared && taken.Contains(b)) || !players && KeepsResidentsOut(world, squad.Town, b))
                    continue;

                float d = Vector2.DistanceSquared(at, Flat(b.Position));
                if (d < bestD) (best, bestD) = (b, d);
            }

            return best;
        }

        if (template?.Building is { } wanted && Nearest(b => b.BuildingId == wanted.Id) is { } own) return own;
        if (template?.BuildingDesignation == 1 && Nearest(b => b.IsShop) is { } shop) return shop;
        if ((template?.BuildingDesignation == 3 || IsBarSquad(squad)) && Nearest(b => b.IsBar, shared: true) is { } bar) return bar;
        return Nearest(b => b.Beds > 0) ?? Nearest(_ => true);
    }

    /// <summary>
    /// The squads living in a town house the player has bought move out (the original's purchase callback <c>FUN_1407ad6c0</c>, docs/simulation.md
    /// "Town house purchases"): each is left without a home, and its members leave on a patrol.
    /// </summary>
    internal void EvictFromBought(World world, string building) => Evict(world, building, rehouse: false);

    /// <summary>
    /// The squads living in a building a code mod took over or ruined move out (<see cref="Locks.FixtureRegistry.TakeOverBuilding"/>,
    /// <see cref="Locks.FixtureRegistry.SetRuined"/>): as from a bought one (<see cref="EvictFromBought"/>), but each is given another house of its
    /// town that is for sale when there is one (<see cref="HouseForSale"/>), and its members go home to it.
    /// </summary>
    public void Evict(World world, string building) => Evict(world, building, rehouse: true);

    /// <summary>
    /// Moves the squads living in <paramref name="building"/> out, to another house of their town for sale when <paramref name="rehouse"/> says so.
    /// A platoon away from the world (<see cref="StoredSquad"/>) loses its home; when not rehoused it is no longer
    /// kept (<see cref="Platoon.MovedOut"/>), else it gets a home when it comes back (<see cref="AssignHome"/>).
    /// </summary>
    void Evict(World world, string building, bool rehouse)
    {
        foreach (var squad in world.Squads.All)
            if (!squad.Autonomous && (squad.HomeBuilding?.Key == building || squad.Ai?.OwnHome?.Key == building))
                Rehome(world, squad, rehouse ? HouseForSale(world, squad, building) : null);
        foreach (var platoon in world.Platoons.All)
        {
            if (platoon.Stored is not { } stored || stored.HomeBuilding?.Key != building) continue;
            stored.HomeBuilding = null;
            if (!rehouse) platoon.MovedOut = true;
        }
    }

    /// <summary>
    /// Gives a squad moving out <paramref name="home"/> (null: none) as its own home and its home in use, and its members their orders
    /// (<see cref="OrderMovedOut"/>).
    /// </summary>
    void Rehome(World world, Squad squad, TownBuilding? home)
    {
        SetHome(world, squad, home);
        OrderMovedOut(world, squad, home);
    }

    /// <summary>
    /// Updates the NPC squad's home and the AI board that may already be using it. A squad whose given home is taken away moved out
    /// (<see cref="Squad.MovedOut"/>), its platoon too; one that only stayed in the building (<see cref="AssignHome"/>'s choice) did not.
    /// </summary>
    internal static void SetHome(World world, Squad squad, TownBuilding? home)
    {
        squad.MovedOut = home is null && (squad.MovedOut || squad.HomeBuilding is not null);
        squad.HomeBuilding = home;
        if (world.Platoons.Find(squad.PlatoonId) is { } platoon) platoon.MovedOut = squad.MovedOut;
        if (squad.Ai is { } board)
        {
            var old = board.OwnHome;
            board.OwnHome = home;
            if (board.Home == old) board.Home = home;
            board.Touch();
        }
    }

    /// <summary>
    /// The purchase's orders (<c>FUN_1407ad6c0</c>, <b>Verified</b>): each member of the squad moving out gets 19 Going home to its new home, or 22
    /// Patrolling without one, clearing its queue; its mind thinks again once the order is over.
    /// </summary>
    void OrderMovedOut(World world, Squad squad, TownBuilding? home)
    {
        var table = world.Characters;
        var row = home is not null ? TaskType.GoHomebuilding : TaskType.Patrol;
        foreach (var id in squad.Members.ToList())
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (cold.Ai is { } mind) mind.HomeUnreachable = false;

            PlayerOrders.Give(world, slot, new OrderEntry(row, NpcOrders) { Site = home?.Key }, queued: false);
        }
    }

    /// <summary>
    /// The home a squad moving out of a building a code mod took over or ruined is given (engine API, not in the original): one of its town's houses
    /// that is for sale (<see cref="Locks.FixtureRegistry.SalePrice"/>), at random, never <paramref name="leaving"/>, one a mod took over, a ruin or
    /// one still being rebuilt; null when there is none.
    /// The original's purchase looks for one too and never finds it: its finder (<c>FUN_14099e6e0</c> through <c>FUN_1409fc2e0</c>) takes the house
    /// function's number 19 as a bit mask and so asks for BF_ANY, MINE and REFINERY, and a house, function 19 also without a functionality, is
    /// in none of them (<b>Verified</b>, docs/game/ui-screens.md).
    /// </summary>
    TownBuilding? HouseForSale(World world, Squad squad, string leaving)
    {
        if ((uint)squad.Town >= (uint)data.Sites.Count) return null;
        var fixtures = world.Fixtures;
        var houses = data.Sites[squad.Town].Buildings
            .Where(b => b.Key != leaving && !fixtures.IsLostToMod(b.Key) && !fixtures.RuinOrUnfinished(b) && ForSaleToPlayers(world, b.Key)).ToList();

        if (houses.Count == 0) return null;
        ulong roll = Rng.Hash(world.Seed, (ulong)squad.Id, RngPurpose.Think, SeedSalts.AiRehome ^ (ulong)world.Tick << 8);
        return houses[Rng.Int(roll, houses.Count)];
    }

    /// <summary>
    /// A squad made from one of its town's <c>bar squads</c> entries (the original gives it no home; Meitou keeps it at the bar, not in a free
    /// building with beds).
    /// </summary>
    bool IsBarSquad(Squad squad)
    {
        int f = data.FactionOfSite(squad.Town);
        return PopulationSystem.BarEntries(data.Sites[squad.Town].Town, f >= 0 ? data.FactionRecord(f) : null).Any(e => e.Id == squad.TemplateId);
    }

    /// <summary>
    /// Clears <see cref="Blackboard.AnimalsOnly"/> once the squad has a member that is no animal.
    /// </summary>
    static void NoteAnimalsOnly(CharacterTable table, Squad squad, Blackboard board)
    {
        if (!board.AnimalsOnly) return;

        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int s) && !SquadRegistry.IsAnimal(table.Cold(s)!)) board.AnimalsOnly = false;
    }

    /// <summary>
    /// The size the intact rule measures a squad by: its template's expected size (<see cref="SquadFactory.PlatoonSize"/>), at most the member cap a
    /// mod spawned it with. The original runs no package for a player's squad and none exists without a template, so those take the members they
    /// have (engine choice).
    /// </summary>
    int IntactSize(World world, Squad squad, SquadTemplate? template)
    {
        if (template is null || IsPlayers(world, squad)) return squad.Members.Count;

        int size = SquadFactory.PlatoonSize(template, world.SystemOf<PopulationSystem>()?.Settings.SquadSizeMultiplier ?? 1);
        return squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId) is { MemberCap: > 0 and var cap } ? Math.Min(size, cap) : size;
    }

    /// <summary>
    /// Whether the squad is intact (<see cref="SquadIntact"/>, <c>FUN_14079acf0</c>, Verified): never while it lacks a member held in a cage or
    /// carried off by a non-ally. Persistent with a home stands for a town's resident squad with its own building (engine reading of the platoon's
    /// persistent flag and home holder).
    /// </summary>
    bool IsIntact(World world, Squad squad, Blackboard board)
    {
        var table = world.Characters;
        NoteAnimalsOnly(table, squad, board);
        if (SquadIntact.Held(table, squad, data.Relations)) return true;
        bool home = SquadIntact.PersistentHome(squad);
        int able = 0;
        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int s) && SquadIntact.Able(world, table.Cold(s)!, home)) able++;
        return SquadIntact.Decide(
            able, Math.Max(board.Size, 1), !squad.Leader.IsNone, SquadIntact.Down(table, squad.Leader), home, board.AnimalsOnly);
    }

    /// <summary>
    /// The package-class rules of <see cref="Blackboard.Update"/>, bound to the squad being updated (serial steps only).
    /// </summary>
    sealed class Rules : IPackageRules
    {
        /// <summary>
        /// The AI system it is bound to.
        /// </summary>
        AiSystem _system = null!;
        /// <summary>
        /// The world it is bound to.
        /// </summary>
        World _world = null!;
        /// <summary>
        /// The squad being updated.
        /// </summary>
        Squad _squad = null!;

        /// <summary>
        /// Binds the rules to the squad being updated.
        /// </summary>
        public void Bind(AiSystem s, World w, Squad q) => (_system, _world, _squad) = (s, w, q);

        /// <summary>
        /// Whether a package of class <paramref name="kind"/> may start for the bound squad (the class's start test; a plain package always may).
        /// </summary>
        public bool CanStart(Blackboard board, AiPackage package, PackageClass kind) => kind switch
        {
            PackageClass.Retreat => !board.Intact,
            PackageClass.Patrol or PackageClass.PatrolRunning => _system.PatrolCanStart(_world, _squad, board, package),
            PackageClass.Bar or PackageClass.BarOutdoors or PackageClass.CannibalsAtHome => BarHere(board),
            PackageClass.CannibalRetreat or PackageClass.PrisonerGathering or PackageClass.SlaverShipping =>
                _system.CaptiveCanStart(_world, _squad, board, package, kind),
            PackageClass.WanderingTrader => _system.TraderCanStart(_world, _squad, board),
            PackageClass.PassingAssault => _system.AssaultCanStart(_world, _squad, board),
            PackageClass.Refugee => RefugeeCanStart(_world, _squad),

            // The war classes and the campaign's defence start only as a campaign's override (engine choice, Meitou's rule before they were built;
            // the original's can-start is always true, FUN_140287690 and FUN_140286e00, which matters only to a template slot listing one: none in
            // the data).
            _ => false,
        };

        /// <summary>
        /// <c>Package_HangAroundBar</c>'s start test, both kinds and <c>Package_CannibalsAtHome</c> (<c>FUN_140291ef0</c>, <b>Verified</b>;
        /// the outdoors flag <c>+0x151</c> is not read):
        /// the squad's current town (<see cref="Blackboard.InTown"/>) is set and is its home town (<see cref="SquadTown.Home"/>, a nest included), or
        /// a placed town not hostile to it that has a bar. So off-town the package cannot start and is finished, and the slot walk falls to a lower
        /// slot (#1697: Bandit Raiders away from their nest patrol on slot 1). A player town that is not home: never (engine choice: their bars are
        /// not read).
        /// </summary>
        bool BarHere(Blackboard board)
        {
            var t = board.InTown;
            if (t.IsNone) return false;
            if (t == SquadTown.Home(_world, _squad, board)) return true;
            if (t.Site < 0) return false;

            int theirs = _system.Data.FactionOfSite(t.Site);
            bool hostile = _squad.Faction >= 0 && theirs >= 0 && _system.Data.Relations.IsHostile(_squad.Faction, theirs);
            return !hostile && _system.Places(t.Site).Bars.Count > 0;
        }

        /// <summary>
        /// The placed town whose tables a bar package uses (<see cref="SquadTown.BarTown"/>); -1 for an outpost, a nest or none, which have no bar.
        /// </summary>
        int BarTown(Blackboard board) => SquadTown.BarTown(_world, _squad, board).Site;

        /// <summary>
        /// Whether the running package of class <paramref name="kind"/> is finished for the bound squad (the class's finished test).
        /// </summary>
        public bool Finished(Blackboard board, AiPackage package, PackageClass kind) => kind switch
        {
            PackageClass.Retreat => board.Intact,
            PackageClass.Patrol or PackageClass.PatrolRunning => PatrolFinished(_world, board),
            PackageClass.CannibalRetreat or PackageClass.PrisonerGathering or PackageClass.SlaverShipping =>
                _system.CaptiveFinished(_world, _squad, board, package, kind),
            // FUN_140291810 (Verified): where it could not start (its test in a player town that is not public is BarHere's player-town case).
            PackageClass.Bar or PackageClass.BarOutdoors or PackageClass.CannibalsAtHome => !BarHere(board),
            PackageClass.WanderingTrader => board.TraderState == 2,
            PackageClass.PassingAssault => _system.AssaultFinished(_world, _squad, board, package),
            PackageClass.OccupyTown => _system.OccupyFinished(_world, _squad, board),
            PackageClass.Refugee => _system.RefugeeFinished(_world, _squad, board),
            PackageClass.WarBase or PackageClass.WarAssault or PackageClass.WarAssaultCannibal => _system.OutOfCampaign(_world, _squad),
            PackageClass.CampaignDefend => _system.CampaignDefendFinished(_world, board),
            PackageClass.Contract when board.Contract == package && package.Signal == UntilExSlaveSignal => SlavesAreFree(_world, _squad),
            PackageClass.Contract when board.Contract == package && package.Signal == UntilOutOfDangerSignal =>
                _system.OutOfDanger(_world, _squad, board),
            _ => false,
        };

        /// <summary>
        /// Whether a finished package may hand over to its <c>Leads to</c>: a passing-by assault only by its own rule, any other class always.
        /// </summary>
        public bool MayLead(Blackboard board, AiPackage package, PackageClass kind) =>
            kind != PackageClass.PassingAssault || _system.AssaultMayLead(_world, _squad, board);

        /// <summary>
        /// The running package of class <paramref name="kind"/> gives way to another: a passing-by assault or an occupation ends.
        /// </summary>
        public void Ended(Blackboard board, AiPackage package, PackageClass kind)
        {
            switch (kind)
            {
                case PackageClass.PassingAssault:
                    _system.AssaultEnded(_world, _squad);
                    break;
                case PackageClass.OccupyTown:
                    _system.OccupyEnded(_world, _squad, board);
                    break;
            }
        }

        /// <summary>
        /// A package of class <paramref name="kind"/> just started for the bound squad: a patrol stamps its hour, a bar package that relaxes
        /// takes a table (<see cref="AsksForTable"/>), and the other classes set up what they need.
        /// </summary>
        public void Started(Blackboard board, AiPackage package, PackageClass kind)
        {
            switch (kind)
            {
                case PackageClass.Patrol:
                case PackageClass.PatrolRunning:
                    board.PatrolStart = _world.GameHours;
                    break;
                case PackageClass.Bar:
                case PackageClass.BarOutdoors:
                case PackageClass.CannibalsAtHome:
                    if (TownPosition(_world, _squad) is { } at) board.MissionTown = SquadTown.StartBarTown(_world, _system.Data, _squad, board, at);
                    board.HeldMission = null;
                    if (kind == PackageClass.CannibalsAtHome || !AsksForTable(package)) break;

                    // A squad away from its town whose bar town is not loaded takes no table yet: the original's start needs the town's zone
                    // loaded and is run again by the target query until it is (docs/game/ai-tasks.md "Hang-around-bar package", Verified).
                    if (!_squad.TownOwn && BarTown(board) is >= 0 and var far && !_system.SiteLoaded(_world, far)) board.BarWaits = true;
                    else TakeTable(board, kind);
                    break;
                case PackageClass.CannibalRetreat:
                case PackageClass.SlaverShipping:
                    _system.CaptiveStarted(_world, _squad, board, package, kind);
                    break;
                case PackageClass.WanderingTrader:
                    _system.TraderStart(_world, _squad, board);
                    break;
                case PackageClass.PassingAssault:
                    _system.AssaultStarted(_world, _squad, board);
                    break;
                case PackageClass.OccupyTown:
                    _system.OccupyStarted(_world, _squad, board);
                    break;
                case PackageClass.Refugee:
                    RefugeeStarted(_world, _squad, board);
                    break;
                case PackageClass.Contract when package.Signal is HiredAllySignal or DefendBaseSignal:
                    _system.ContractStart(_world, _squad, board, package);
                    break;
                case PackageClass.CampaignDefend:
                    _system.CampaignDefendStart(_world, _squad, board);
                    break;
                case PackageClass.WarBase:
                case PackageClass.WarAssault:
                case PackageClass.WarAssaultCannibal:
                    _system.WarStart(_world, _squad, board);
                    break;
            }
        }

        /// <summary>
        /// The table of a bar package that starts: one of the bar town's (<see cref="BarTown"/>, <see cref="PickTable"/>); the outdoor kind
        /// without one has no bar.
        /// </summary>
        void TakeTable(Blackboard board, PackageClass kind)
        {
            if (BarTown(board) is >= 0 and var town
                && _system.PickTable(_world, town, _squad, outdoors: kind == PackageClass.BarOutdoors) is var (bar, table))
                (board.Home, board.BarTable) = (bar, table);
            else if (kind == PackageClass.BarOutdoors) board.Home = null;
        }

        /// <summary>
        /// A bar package that started while its town was not loaded (<see cref="Blackboard.BarWaits"/>) takes its table once the town is, on the
        /// package cadence.
        /// </summary>
        public void RetryTable(Blackboard board)
        {
            if (board.Current is not { } package || PackageClasses.Of(package.Signal) is not (PackageClass.Bar or PackageClass.BarOutdoors))
            {
                board.BarWaits = false;
                return;
            }

            if (BarTown(board) is >= 0 and var town && !_system.SiteLoaded(_world, town)) return;
            board.BarWaits = false;
            TakeTable(board, PackageClasses.Of(package.Signal));
        }

        /// <summary>
        /// Whether a goal of <paramref name="package"/> asks for the package's target (214 Relaxing). The original's bar package takes its table when
        /// the target is first asked for (docs/game/ai-tasks.md "Hang-around-bar package"), so one without such a goal, the Hub's Squatters, holds none.
        /// </summary>
        static bool AsksForTable(AiPackage package)
        {
            foreach (var goals in package.Roles)
            {
                foreach (var goal in goals)
                    if (goal.Task.Type == TaskType.RelaxInTownPackage) return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Whether the zone of placed town <paramref name="site"/> is loaded (true where the world tracks no zones, as in a synthetic world).
    /// </summary>
    bool SiteLoaded(World world, int site) => world.ActiveZones is not { } active || active.Contains(data.Sites[site].Zone);

    /// <summary>
    /// The table a squad starting a bar package reserves (the original's <c>Package_HangAroundBar</c> start, docs/game/ai-tasks.md "Town goals"): the
    /// town's public bars are tried in turn from a random one (seeded by the squad and the tick), the first table of one no other squad's bar package
    /// holds wins; the <paramref name="outdoors"/> kind takes the first free outdoor table instead. A town without bars gives the normal kind none,
    /// as the original's filter keeps only indoor furniture for it. Null when there is none: the squad stays home.
    /// </summary>
    (TownBuilding Bar, int Table)? PickTable(World world, int site, Squad squad, bool outdoors)
    {
        var places = Places(site);
        int townFaction = data.FactionOfSite(site);

        // A table of a building whose faction is hostile to the squad's is skipped (the table finder's filter, FUN_1408ca670 / FUN_1406b26d0:
        // relation at most -30).
        bool Hostile(TownBuilding b) => data.Relations.Knows(squad.Faction) && BuildingOwner(world, b, townFaction) is >= 0 and var owner
            && data.Relations.Knows(owner) && data.Relations.IsHostile(squad.Faction, owner);
        var held = new HashSet<(TownBuilding, int)>();
        foreach (var other in world.Squads.All)
        {
            if (other != squad && other.Ai is { BarTable: >= 0, Home: { } at } b
                && b.CurrentClass is PackageClass.Bar or PackageClass.BarOutdoors)
                held.Add((at, b.BarTable));
        }

        if (outdoors)
        {
            foreach (var table in places.OutdoorTables)
                if (!held.Contains((table, 0)) && !Hostile(table)) return (table, 0);
            return null;
        }

        if (places.Bars.Count == 0) return null;
        int start = Rng.Int(Rng.Hash(world.Seed, (ulong)squad.Id << 32 ^ (ulong)world.Tick, RngPurpose.Think, SeedSalts.BarPick), places.Bars.Count);
        for (int k = 0; k < places.Bars.Count; k++)
        {
            var bar = places.Bars[(start + k) % places.Bars.Count];
            for (int t = 0; t < bar.Tables.Count; t++)
                if (!held.Contains((bar, t)) && !Hostile(bar)) return (bar, t);
        }

        return null;
    }

    /// <summary>
    /// The faction owning a town building: its property owner, else its level owner, else the town's (<paramref name="townFaction"/>).
    /// </summary>
    internal int BuildingOwner(World world, TownBuilding b, int townFaction) =>
        world.Fixtures.PropertyOwner(b.Key) ?? data.LevelOwnerOf(b, townFaction);

    #endregion
}
