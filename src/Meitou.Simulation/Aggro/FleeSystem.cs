using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Aggro;

/// <summary>
/// NPC squads running away from a lost fight (docs/simulation.md "Fleeing"; the original's facts in docs/game/perception.md "Fleeing"). All work is
/// serial (<c>SlowWorld</c>), in slot and squad-id order, so it is the same at any thread count.
/// <list type="bullet">
/// <item><b>When</b> (only with <see cref="SquadBreak"/>, off by default: the original runs no squad for being broken; the squad-intact test is
/// <see cref="Ai.SquadIntact"/>, docs/game/perception.md "Squad not intact"): every <see cref="CheckEveryTicks"/> ticks an NPC squad in a fight
/// breaks when it is not intact. The FACTION run-away ratios are loaded by the original but never read, and no enemy is counted.</item>
/// <item><b>How</b> (the original's <c>Task_Runaway</c>, Observed): each member still standing stops fighting and runs at full speed to a
/// point <see cref="FirstRun"/> + up to <see cref="RunSpread"/> units from the centre of the enemies it can see, on the far side of it; when
/// it gets there (or within <see cref="Arrived"/> of it, or its path fails) it runs <see cref="Hop"/> + up to <see cref="RunSpread"/> units in
/// a random direction.</item>
/// <item><b>Until</b> (the task's end conditions, <c>isNoEnemiesInVicinity</c> and not <c>isAggressionTowardsMe</c>): no enemy standing within its
/// sight range and nobody attacking it. It then goes back to wandering. A fleeing character neither looks for fights (<see cref="AggroSystem"/>) nor
/// answers attacks (<see cref="RetaliationSystem"/>). No squad with a player's character breaks.</item>
/// <item><b>On the AI's request</b> (<see cref="Ai.AiMind.FleeRequest"/>, the same run): an NPC whose Self preservation goes to Running away (a
/// crippled one, or one with no working arm, under attack: <see cref="Ai.SelfPreservation"/>) runs from the centre of its threats; a goal 35 of its
/// lists from the enemies it senses (a player's character too: an obeying slave's of its master's Slave list). The run is the task of that goal (<see cref="CharacterCold.FleesAlone"/>, row 35, a goal's provenance): the
/// runner's chooser runs on, and the flight ends when the goal does (another winner's task replaces the run, or no goal of the run is
/// current).</item>
/// </list>
/// </summary>
public sealed class FleeSystem(FactionRelations relations, CombatSystem combat, float sightRange = AggroSystem.OutdoorSight)
    : ITickSystem, IStateHashed, IOrderOwner, IOrderSteps
{
    /// <summary>
    /// How often squads in a fight are checked, and fleeing characters tested for safety (engine choice, as retaliation's).
    /// </summary>
    public const int CheckEveryTicks = 15;

    /// <summary>
    /// <c>Task_Runaway</c>'s first run: 2000 + 400 x a random number in [0, 1) from the threats' centre.
    /// </summary>
    public const float FirstRun = 2000, RunSpread = 400;

    /// <summary>
    /// Its later hops: 1000 + 400 x random, in a random direction, when the last one ended or is within 200 units of its end.
    /// </summary>
    public const float Hop = 1000, Arrived = 200;

    /// <summary>
    /// The faction relations that say who is an enemy.
    /// </summary>
    public FactionRelations Relations { get; } = relations;

    /// <summary>
    /// The sight range R before the race multiplier, for the enemies counted and the safety test (the <see cref="AggroSettings.SightRange"/> of
    /// the game).
    /// </summary>
    public float SightRange { get; } = sightRange;

    /// <summary>
    /// Whether a squad in a fight that is not intact runs (Meitou's addition, off: the original's squads do not, docs/game/perception.md "Squad not
    /// intact": only a package with the retreat signal acts on it, and no squad template lists one). The AI's own requests (a lone flight, a goal 35)
    /// run either way.
    /// </summary>
    public bool SquadBreak { get; init; }

    /// <summary>
    /// The squads that broke so far.
    /// </summary>
    public long Broken { get; private set; }

    /// <summary>
    /// Characters that started running so far.
    /// </summary>
    public long Fled { get; private set; }

    #region State

    /// <summary>
    /// The squads of this check, sorted by id.
    /// </summary>
    readonly List<Squad> _squads = [];
    /// <summary>
    /// The slots some living character is fighting, as of this check (<see cref="Attacked"/>).
    /// </summary>
    readonly HashSet<int> _attacked = [];
    /// <summary>
    /// The standing members of the squad being considered.
    /// </summary>
    readonly List<int> _standing = [];

    /// <summary>
    /// The standing characters by faction. The characters standing this check by faction (in slot order) and, per faction asked, the standing enemies
    /// of it: a battle of one faction, or of factions at peace, needs no scans, and a few enemies in a big crowd are checked directly rather than by
    /// a grid scan over the whole crowd.
    /// </summary>
    readonly Dictionary<int, List<int>> _standingBy = [];
    /// <summary>
    /// The factions that have standing characters this check (see <see cref="_standingBy"/>).
    /// </summary>
    readonly List<int> _standingFactions = [];
    /// <summary>
    /// The standing enemies of each faction asked (see <see cref="_standingBy"/>).
    /// </summary>
    readonly Dictionary<int, List<int>> _enemiesOf = [];
    /// <summary>
    /// Spare lists for <see cref="_standingBy"/> and <see cref="_enemiesOf"/>, reused across checks.
    /// </summary>
    readonly Stack<List<int>> _spare = [];

    /// <summary>
    /// The tick StandingFactions was last built on (a request may come on any tick, the periodic check on every CheckEveryTicks).
    /// </summary>
    long _standingAt = -1;

    /// <summary>
    /// Slots whose <see cref="Ai.AiMind.FleeRequest"/> was set during this tick's parallel think, drained in ascending slot order.
    /// </summary>
    readonly SlotMailbox _flightMailbox = new();

    /// <summary>
    /// Reused scratch list for draining <see cref="_flightMailbox"/>.
    /// </summary>
    readonly List<int> _flightRequests = [];

    /// <summary>
    /// Slots currently running an ordered 35 RunAway (<see cref="ContinueOrderedRuns"/>).
    /// </summary>
    readonly List<int> _orderedRunners = [];

    /// <summary>
    /// Ensures <see cref="_flightMailbox"/> has buckets for <paramref name="partitions"/> partitions before parallel think starts.
    /// </summary>
    internal void PrepareFlightMailbox(int partitions) => _flightMailbox.Prepare(partitions);

    /// <summary>
    /// Records that <paramref name="slot"/> in partition <paramref name="partitionIndex"/> requested a flight during parallel think.
    /// </summary>
    internal void PostFlightRequest(int partitionIndex, int slot) => _flightMailbox.Post(partitionIndex, slot);

    /// <summary>
    /// Records a flight request from a serial phase.
    /// </summary>
    internal void PostFlightRequestSerial(int slot) => _flightMailbox.PostSerial(slot);

    #endregion

    #region Tick

    /// <summary>
    /// The flight step: on every <see cref="CheckEveryTicks"/> it lists who is fought and who stands by faction; every tick it starts the flights the
    /// AI asked for and moves on the running ones; on a check with <see cref="SquadBreak"/> on, squads in a fight that are not intact break.
    /// </summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        bool check = world.Beat(CheckEveryTicks, TickPhases.FleeCheck);
        if (check)
        {
            Attacked(table);
            StandingFactions(table);
            _standingAt = world.Tick;
        }

        StartRequestedFlights(world, table);
        ContinueFlights(world, table, check);
        ContinueOrderedRuns(world, table);
        if (!check || !SquadBreak) return;

        BreakSquads(world, table);
    }

    /// <summary>
    /// Flights the AI asked for in this tick's think: Self preservation's provider 35 (from the threats), or a goal 35 (from the enemies it senses).
    /// </summary>
    void StartRequestedFlights(World world, CharacterTable table)
    {
        if (!_flightMailbox.Drain(_flightRequests)) return;

        for (int k = 0; k < _flightRequests.Count; k++)
        {
            int i = _flightRequests[k];
            if ((uint)i >= (uint)table.HighWater || !table.Next[i].Alive || table.Cold(i) is not { Ai.FleeRequest: not FleeAsk.None } asker) continue;
            var ask = asker.Ai!.FleeRequest;
            asker.Ai.FleeRequest = FleeAsk.None;
            // The player's characters included: Task_Runaway's start and update test no faction (FUN_14034b440, FUN_140336820), so an obeying
            // slave's goal 35 runs; what keeps them from running is the desire (32's run, AiSystem's player-side 35) and that no squad of theirs breaks.
            if (!asker.Fleeing && asker.Medical is not { Incapacitated: true } && !DecisionSystem.Ordered(asker))
                Begin(world, table, i, ask);
        }
    }

    /// <summary>
    /// Characters already running: the next hop, or the end when it is safe.
    /// </summary>
    void ContinueFlights(World world, CharacterTable table, bool check)
    {
        foreach (int i in table.Slots(ColdColumn.Fleeing))
        {
            ref var n = ref table.Next[i];
            if (!n.Alive || table.Cold(i) is not { Fleeing: true } cold) continue;

            // An order beats the flight (Self preservation's run included): it stops (a player-faction character's order ends its goal at the order
            // step, and with it the goal's run, FlightGoes). So does an order on the body: the stumble's front insert sets its body task at once,
            // replacing Task_Runaway (FUN_140507cd0 -> FUN_1405c6ec0); a get-up 65 / 52 is an ordinary push with the clear flag (FUN_140508380: queue
            // and goal wiped, a replan), whose order step plans it over the run. The replan after either chooses again, a new run starting from its
            // first leg (FUN_14034b440).
            if (cold.Medical is { Incapacitated: true } || DecisionSystem.Ordered(cold) || PlayerOrders.BodyHolds(cold))
            {
                cold.Fleeing = cold.FleesAlone = false;
                continue;
            }

            if (cold.FleesAlone && GoalFlight(cold))
            {
                ContinueGoalFlight(world, table, i, cold);
                continue;
            }

            if (check && (cold.FleesAlone ? Unthreatened(world, i, cold) : Safe(world, table, i)))
            {
                EndSafe(world, i, cold);
                continue;
            }

            bool running = n.Task == (byte)CharacterTask.GoTo;
            if (running && Vector2.DistanceSquared(new Vector2(n.Position.X, n.Position.Z), n.Goal) > Arrived * Arrived) continue;
            if (n.Task == (byte)CharacterTask.Attack) world.Defer(new StopCommand([new CharacterId(i, n.Generation)]) { Tick = world.Tick + 1 });
            Run(world, table, i, RandomDirection(world, i, 1), Hop, TaskSource.Npc);
        }
    }

    /// <summary>
    /// A run that is no goal's ends once safe: an NPC goes back to wandering; a character the sources decide (<see cref="DecisionSystem.Decides"/>, a
    /// player-faction one whose mind was dropped during its goal's run) stands, its chooser deciding what it does next.
    /// </summary>
    static void EndSafe(World world, int i, CharacterCold cold)
    {
        cold.Fleeing = cold.FleesAlone = false;
        if (DecisionSystem.Decides(cold))
        {
            TaskStart.Become(world, i, CharacterTask.Idle, Data.Gameplay.Ai.TaskType.Idle, TaskSource.Goal);
            return;
        }

        TaskStart.Become(world, i, CharacterTask.Wander, Data.Gameplay.Ai.TaskType.Wanderer, TaskSource.Npc);
        world.Characters.Next[i].TaskTime = 0;
    }

    /// <summary>
    /// A goal's run (<see cref="GoalFlight"/>): the next hop while its goal goes on (<see cref="FlightGoes"/>), else the end of the flight; a run the
    /// goal left behind (its starter gone, the walk still on) stops, and the character chooses again.
    /// </summary>
    void ContinueGoalFlight(World world, CharacterTable table, int i, CharacterCold cold)
    {
        ref var n = ref table.Next[i];
        if (!FlightGoes(n, cold))
        {
            cold.Fleeing = cold.FleesAlone = false;
            if (cold.Running is not { Row: Data.Gameplay.Ai.TaskType.RunAway } run || !run.Runs((CharacterTask)n.Task)) return;

            TaskStart.Become(world, i, CharacterTask.Idle, Data.Gameplay.Ai.TaskType.Idle, TaskSource.Goal);
            cold.Ai!.Replan = true;
            return;
        }

        bool running = n.Task == (byte)CharacterTask.GoTo;
        if (running && Vector2.DistanceSquared(new Vector2(n.Position.X, n.Position.Z), n.Goal) > Arrived * Arrived) return;

        Run(world, table, i, RandomDirection(world, i, 1), Hop, TaskSource.Goal);
    }

    /// <summary>
    /// Whether an AI-asked flight is still its goal's task (<see cref="CharacterCold.FleesAlone"/>): the runner keeps its mind, whose chooser runs on
    /// (a squad or faction change drops the mind, and such a run ends once no threat attacks it, <see cref="Unthreatened"/>).
    /// </summary>
    static bool GoalFlight(CharacterCold cold) => cold.Ai is not null;

    /// <summary>
    /// Whether a goal's run goes on: its goal is current (32 on its step 35, or a goal of the Flee behaviour, 35) and no other start replaced the
    /// run (<c>Task_Runaway</c> holds until the chooser installs another goal, or the goal's list A holds and the planner ends it).
    /// </summary>
    static bool FlightGoes(in CharacterHot n, CharacterCold cold)
    {
        // The plan step clears a goal whose plan is over (35's list A !39 6 held) and leaves the behaviour: the goal tells.
        if (cold.Ai is not { Goal: not null } mind) return false;
        if (mind is not ({ Behaviour: AiBehaviour.Flee } or { Behaviour: AiBehaviour.SelfPreserve, Step: Data.Gameplay.Ai.TaskType.RunAway }))
            return false;

        return cold.Running is not { } run || !run.Runs((CharacterTask)n.Task) || run.Row == Data.Gameplay.Ai.TaskType.RunAway;
    }

    /// <summary>
    /// Squads in a fight that break (only with <see cref="SquadBreak"/>).
    /// </summary>
    void BreakSquads(World world, CharacterTable table)
    {
        _squads.Clear();
        _squads.AddRange(world.Squads.All);
        _squads.Sort((a, b) => a.Id.CompareTo(b.Id));
        foreach (var squad in _squads) Consider(world, table, squad);
    }

    #endregion

    #region Squads

    /// <summary>
    /// Breaks a squad in a fight that is no longer intact: its standing members run from the enemies' centre (a squad with a player character or a
    /// member already running with its squad is left alone).
    /// </summary>
    void Consider(World world, CharacterTable table, Squad squad)
    {
        if (!Relations.Knows(squad.Faction)) return;
        int size = 0, able = 0;
        bool fighting = false, home = SquadIntact.PersistentHome(squad);
        _standing.Clear();
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || table.Cold(s) is not { } c) continue;

            // A member running alone (Self preservation) does not stop its squad from breaking; it counts as the others do and is not started again.
            if (c.IsPlayer || c.Fleeing && !c.FleesAlone) return;
            size++;
            if (SquadIntact.Able(world, c, home)) able++;
            bool down = c.Medical is { Incapacitated: true };
            if (down || c.Fighter is null) continue;
            _standing.Add(s);
            if (c.InCombat || table.Next[s].Task == (byte)CharacterTask.Attack) fighting = true;
        }

        // The squad-intact test (Ai.SquadIntact, FUN_14079acf0, docs/game/perception.md "Fleeing"): a member caged or carried off by a non-ally keeps
        // it intact; else it needs a leader and someone able; under 4 members it holds while the leader is up, from 4 while those able to fight are a
        // share of the squad. No enemy is counted.
        if (!fighting || _standing.Count == 0 || SquadIntact.Held(table, squad, Relations)) return;
        if (SquadIntact.Decide(able, squad.Ai?.Size ?? size, !squad.Leader.IsNone, SquadIntact.Down(table, squad.Leader), home,
            squad.Ai is { AnimalsOnly: true }))
        {
            return;
        }

        Broken++;
        foreach (int s in _standing)
        {
            // one its order holds stays (an order beats the flight)
            if (table.Cold(s)!.Fleeing || DecisionSystem.Ordered(table.Cold(s)!)) continue;
            var (centre, k) = Centre(world, table, s);
            table.Cold(s)!.FleesAlone = false;
            Begin(world, table, s, centre, k, TaskSource.Npc);
        }
    }

    #endregion

    #region Flights

    /// <summary>
    /// A flight the AI asked for (<see cref="Ai.AiMind.FleeRequest"/>). From the threats (<see cref="Ai.FleeAsk.Threat"/>, Self preservation's
    /// provider 35, <see cref="Ai.AiSystem.SelfPreservationPlans"/>, whose plan already made the choice, a player-faction mind's included): if a
    /// threat still attacks it; it runs from their centre. From the enemies it senses (<see cref="Ai.FleeAsk.Enemies"/>, a goal 35), as a broken squad's member does. The run is its goal's
    /// task (<see cref="GoalFlight"/>).
    /// </summary>
    void Begin(World world, CharacterTable table, int s, FleeAsk ask)
    {
        var cold = table.Cold(s)!;
        if (ask == FleeAsk.Threat)
        {
            float level = combat.ThreatLevel(world, s, out var threats);
            if (level <= 0) return;

            cold.FleesAlone = true;
            Begin(world, table, s, threats, 1, TaskSource.Goal);
            return;
        }

        var (centre, k) = EnemyCentre(world, table, s);
        cold.FleesAlone = true;
        Begin(world, table, s, centre, k, TaskSource.Goal);
    }

    /// <summary>
    /// Where <c>Task_Runaway</c> sends a character from the enemies it senses (<see cref="Centre"/>, <see cref="FirstLeg"/>), for the start of an
    /// order 35 (<see cref="GiveRun"/>). Serial phases only.
    /// </summary>
    internal Vector2 EnemyRunPoint(World world, int s)
    {
        var table = world.Characters;
        var (centre, k) = EnemyCentre(world, table, s);
        var (away, from) = FirstLeg(world, table, s, centre, k);
        return RunPoint(world, table, s, away, FirstRun, from);
    }

    /// <summary>
    /// <see cref="Centre"/> with this tick's standing factions.
    /// </summary>
    (Vector3 Centre, int Count) EnemyCentre(World world, CharacterTable table, int s)
    {
        if (_standingAt != world.Tick)
        {
            StandingFactions(table);
            _standingAt = world.Tick;
        }

        return Centre(world, table, s);
    }

    /// <summary>
    /// <c>Task_Runaway</c>'s start (<c>FUN_14034b440</c>): the character stops fighting and runs at full speed along <see cref="FirstLeg"/>.
    /// </summary>
    void Begin(World world, CharacterTable table, int s, Vector3 centre, int count, TaskSource source)
    {
        var (away, from) = FirstLeg(world, table, s, centre, count);
        StopFighting(world, table, s);
        table.Cold(s)!.Fleeing = true;
        Run(world, table, s, away, FirstRun, source, from);
        Fled++;
    }

    /// <summary>
    /// A runner that fights stops: an NPC by a Stop command at the next tick; a player's character at once, out of its fight alone, for the Stop
    /// command is the player's (<see cref="PlayerSystem"/>: it would also clear its orders and end the run).
    /// </summary>
    void StopFighting(World world, CharacterTable table, int s)
    {
        ref var n = ref table.Next[s];
        var cold = table.Cold(s)!;
        if (n.Task != (byte)CharacterTask.Attack && !cold.InCombat) return;

        if (cold.IsPlayer) combat.Disengage(world, new CharacterId(s, n.Generation));
        else world.Defer(new StopCommand([new CharacterId(s, n.Generation)]) { Tick = world.Tick + 1 });
    }

    /// <summary>
    /// <c>Task_Runaway</c>'s first leg (<c>FUN_14034b440</c>): from <paramref name="centre"/> (the mean of <paramref name="count"/> positions) on the
    /// far side of it from the character; from where it stands a random way when there is none.
    /// </summary>
    (Vector2 Away, Vector2 From) FirstLeg(World world, CharacterTable table, int s, Vector3 centre, int count)
    {
        var here = table.Next[s].Position;
        if (count == 0) return (RandomDirection(world, s, 0), new Vector2(here.X, here.Z));

        if (count > 1) centre /= count;
        var away = new Vector2(here.X - centre.X, here.Z - centre.Z);
        away = away.LengthSquared() > 1e-6f ? Vector2.Normalize(away) : RandomDirection(world, s, 0);
        return (away, new Vector2(centre.X, centre.Z));
    }

    /// <summary>
    /// A lone runner is safe when no threat attacks it within reach any more, or its body no longer takes the choice to running (the AI's goal 32 is
    /// not wanted then, <see cref="Ai.SelfPreservation.Runs"/>): the other goals take it over.
    /// </summary>
    bool Unthreatened(World world, int s, CharacterCold cold)
    {
        float level = combat.ThreatLevel(world, s, out _);
        return level <= 0 || !SelfPreservation.Runs(cold, level, SelfPreservation.Walled(world, s));
    }

    #endregion

    #region Centre

    /// <summary>
    /// The centre <c>Task_Runaway</c> runs from (<c>FUN_14034b440</c>, <b>Verified</b>): the sum of the positions and the count of the runner's sense
    /// entries tagged NEUTRAL or ENEMY (include mask 6) and neither KO, bit 4 nor imprisoned (exclude 0x218; <c>FUN_140853960</c>), neutrals
    /// included, that intend aggression: the status float +0xac, the intended aggression of the entry's current goal
    /// (<see cref="Ai.TaskAggression.OfGoal"/>), must be above 0. The original adds the running task's +0xa0 when the entry's target matches a handle
    /// of the sense record (which one: <b>Unknown</b>, not modelled). A runner without senses falls back to the enemies standing in its sight range.
    /// </summary>
    (Vector3 Centre, int Count) Centre(World world, CharacterTable table, int s)
    {
        var centre = Vector3.Zero;
        int k = 0;
        if (world.SystemOf<AggroSystem>()?.SensesOf(s) is not { } senses)
        {
            Enemies(world, table, s, null, (_, p) => { centre += p; k++; });
            return (centre, k);
        }

        foreach (var e in senses.Entries)
        {
            var tags = e.Tags;
            if ((tags & (SenseTag.Neutral | SenseTag.Enemy)) == 0 || (tags & (SenseTag.Ko | SenseTag.Imprisoned)) != 0
                || e.Target == s || (uint)e.Target >= (uint)table.HighWater)
                continue;

            if (!table.Next[e.Target].Alive || table.Next[e.Target].Generation != e.Generation
                || table.Cold(e.Target) is not { } c || TaskAggression.OfGoal(c) <= 0)
                continue;

            centre += table.Next[e.Target].Position;
            k++;
        }

        return (centre, k);
    }

    #endregion

    #region Enemies

    /// <summary>
    /// Up to this many enemies standing, a scan tests each of them instead of querying the grid.
    /// </summary>
    const int DirectEnemies = 256;

    /// <summary>
    /// The state of one enemy scan: who looks from where and how far, the cap of enemies to collect, what to collect them into or call for each, and
    /// whether one was found.
    /// </summary>
    struct Scan
    {
        /// <summary>
        /// The character table scanned.
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The faction relations it judges by.
        /// </summary>
        public FactionRelations Relations;
        /// <summary>
        /// The looker's slot and faction.
        /// </summary>
        public int Self, Faction;
        /// <summary>
        /// Where the looker sees from.
        /// </summary>
        public Vector3 Eye;
        /// <summary>
        /// The sight range, and the count of enemies collected after which the scan stops collecting.
        /// </summary>
        public float Range, Limit;
        /// <summary>
        /// Where the enemies found are collected; null: not collected.
        /// </summary>
        public HashSet<int>? Into;
        /// <summary>
        /// Called for each enemy found with its slot and position; null: none.
        /// </summary>
        public Action<int, Vector3>? Each;
        /// <summary>
        /// Whether an enemy was found.
        /// </summary>
        public bool Any;
    }

    /// <summary>
    /// The enemies standing within slot <paramref name="s"/>'s sight range (no view cone: the original's "in the vicinity" is what the senses hold).
    /// </summary>
    bool Enemies(World world, CharacterTable table, int s, HashSet<int>? into, Action<int, Vector3>? each, float limit = float.MaxValue)
    {
        var cold = table.Cold(s)!;
        var scan = new Scan
        {
            Table = table,
            Relations = Relations,
            Self = s,
            Faction = cold.Faction,
            Eye = table.Next[s].Position,
            Range = AggroSystem.RangeOf(cold, SightRange),
            Limit = limit,
            Into = into,
            Each = each,
        };
        var enemies = EnemiesOf(cold.Faction);
        if (enemies.Count <= DirectEnemies) foreach (int e in enemies) Visit(e, ref scan);
        else world.Grid.Query(scan.Eye.X, scan.Eye.Z, scan.Range, ref scan, Visit);
        return scan.Any;
    }

    /// <summary>
    /// Visits one character of a scan: a living, standing enemy within the range is counted, collected and passed to <see cref="Scan.Each"/>.
    /// </summary>
    static void Visit(int slot, ref Scan s)
    {
        if (slot == s.Self || s.Into?.Count > s.Limit || !s.Table.Next[slot].Alive) return;
        var p = s.Table.Next[slot].Position;
        if (Vector3.DistanceSquared(p, s.Eye) > s.Range * s.Range) return;
        if (s.Table.Cold(slot) is not { Medical.Incapacitated: false } c || !AggroSystem.IsEnemy(s.Relations, s.Faction, c.Faction)) return;
        s.Any = true;
        s.Into?.Add(slot);
        s.Each?.Invoke(slot, p);
    }

    /// <summary>
    /// Whether the character at <paramref name="s"/> is safe: no one fights it, and no enemy stands within its sight.
    /// </summary>
    bool Safe(World world, CharacterTable table, int s)
    {
        return !_attacked.Contains(s) && (!AnyEnemy(table.Cold(s)!.Faction) || !Enemies(world, table, s, null, null));
    }

    /// <summary>
    /// Whether a character standing anywhere this check (<see cref="StandingFactions"/>) is an enemy of <paramref name="faction"/>: when none is, no
    /// scan can find one.
    /// </summary>
    bool AnyEnemy(int faction) => EnemiesOf(faction).Count > 0;

    /// <summary>
    /// The characters standing this check whose faction is an enemy of <paramref name="faction"/>, by faction in order of first appearance, then slot.
    /// </summary>
    List<int> EnemiesOf(int faction)
    {
        if (_enemiesOf.TryGetValue(faction, out var list)) return list;
        list = _spare.Count > 0 ? _spare.Pop() : [];
        foreach (int other in _standingFactions)
            if (AggroSystem.IsEnemy(Relations, faction, other)) list.AddRange(_standingBy[other]);
        _enemiesOf[faction] = list;
        return list;
    }

    /// <summary>
    /// The characters standing (alive, not down) by faction, for <see cref="EnemiesOf"/>; once per check.
    /// </summary>
    void StandingFactions(CharacterTable table)
    {
        foreach (var l in _standingBy.Values)
        {
            l.Clear();
            _spare.Push(l);
        }

        foreach (var l in _enemiesOf.Values)
        {
            l.Clear();
            _spare.Push(l);
        }

        _standingBy.Clear();
        _enemiesOf.Clear();
        _standingFactions.Clear();
        var nextTask = table.NextTaskColumn;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var factions = table.FactionColumn;
        const byte mask = (byte)(PostureBits.HasMedical | PostureBits.Incapacitated);
        const byte standing = (byte)PostureBits.HasMedical;
        for (int i = 0; i < nextTask.Length; i++)
        {
            if (nextTask[i] == HotColumns.DeadTask || (posture[i] & mask) != standing) continue;
            int faction = factions[i];
            if (!_standingBy.TryGetValue(faction, out var l))
            {
                _standingBy[faction] = l = _spare.Count > 0 ? _spare.Pop() : [];
                _standingFactions.Add(faction);
            }

            l.Add(i);
        }
    }

    /// <summary>
    /// The slots some living character is fighting (the combat state as of this tick).
    /// </summary>
    void Attacked(CharacterTable table)
    {
        _attacked.Clear();
        var next = table.Next;
        foreach (int i in table.TaskSlots(CharacterTask.Attack))
        {
            ref readonly var n = ref next[i];
            if (!n.Alive) continue;
            var st = combat.StateOf(new CharacterId(i, n.Generation));
            if (st.TargetSlot >= 0) _attacked.Add(st.TargetSlot);
        }
    }

    #endregion

    #region Running

    /// <summary>
    /// A random unit direction for a hop of the character at <paramref name="s"/>, drawn from the tick and <paramref name="salt"/>.
    /// </summary>
    Vector2 RandomDirection(World world, int s, ulong salt)
    {
        var id = new CharacterId(s, world.Characters.Next[s].Generation);
        ulong roll = Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Flee, ((ulong)world.Tick << 2) | salt);

        // Task_Runaway draws x and z uniformly in [-1, 1] and normalises; a draw at the origin is replaced by +X.
        float x = Rng.Float(roll) * 2 - 1, z = Rng.Float(Rng.Mix(roll)) * 2 - 1;
        var v = new Vector2(x, z);
        return v.LengthSquared() > 1e-8f ? Vector2.Normalize(v) : Vector2.UnitX;
    }

    /// <summary>
    /// Sends the character at <paramref name="s"/> running from <paramref name="from"/> (else where it stands) <paramref name="distance"/> plus up to
    /// <see cref="RunSpread"/> at random along <paramref name="direction"/>, as row 35 of <paramref name="source"/> (a goal's run, or the engine's).
    /// </summary>
    void Run(World world, CharacterTable table, int s, Vector2 direction, float distance, TaskSource source, Vector2? from = null) =>
        TaskStart.Walk(world, s, RunPoint(world, table, s, direction, distance, from), SpeedMode.Free, Data.Gameplay.Ai.TaskType.RunAway, source);

    /// <summary>
    /// The end of a hop of <see cref="Run"/>: <paramref name="distance"/> plus up to <see cref="RunSpread"/> at random along
    /// <paramref name="direction"/> from <paramref name="from"/> (else where the character stands).
    /// </summary>
    Vector2 RunPoint(World world, CharacterTable table, int s, Vector2 direction, float distance, Vector2? from = null)
    {
        ref var n = ref table.Next[s];
        var id = new CharacterId(s, n.Generation);
        float r = Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Flee, ((ulong)world.Tick << 2) | 2));
        var start = from ?? new Vector2(n.Position.X, n.Position.Z);
        return start + direction * (distance + RunSpread * r);
    }

    #endregion

    #region Run-away orders

    /// <summary>
    /// Gives the character in <paramref name="slot"/> order 35 Running away on <paramref name="target"/>, clearing its queue (serial phases; the
    /// eater of a prisoner getting up, docs/game/ai-tasks.md "Order givers").
    /// </summary>
    internal void GiveRun(World world, int slot, CharacterId target)
    {
        var order = new OrderEntry(Data.Gameplay.Ai.TaskType.RunAway, this) { Target = target };
        PlayerOrders.Give(world, slot, order, queued: false);
    }

    /// <summary>
    /// 35's list A (<c>!39 6</c>): while no melee threat is on the runner and no enemy in its senses the order leaves the queue, as the original pops
    /// a front whose row is done (a runner without senses senses none).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order) => RunDone(world, slot) ? OrderCheck.Gone : OrderCheck.Run;

    /// <summary>
    /// A started run whose list A came to hold ends, the order then leaving by <see cref="IOrderOwner.CanRun"/>.
    /// </summary>
    bool IOrderOwner.StillHolds(World world, int slot, OrderEntry order) => !RunDone(world, slot);

    /// <summary>
    /// <c>Task_Runaway</c>'s start: the first run from the enemies it senses (<see cref="EnemyRunPoint"/>; the order's target is not used), at full
    /// speed.
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        if (!_orderedRunners.Contains(slot)) _orderedRunners.Add(slot);
        TaskStart.Walk(world, slot, EnemyRunPoint(world, slot), SpeedMode.Free, Data.Gameplay.Ai.TaskType.RunAway, TaskSource.Order);
    }

    /// <summary>
    /// The run has no end of its own: between two hops (the last one arrived, the next not yet started on this system's step) the started order still
    /// runs while it is the front (asked only of a started one, <see cref="PlayerOrders.Runs"/>).
    /// </summary>
    bool IOrderSteps.Between(World world, int slot, OrderEntry order) => ReferenceEquals(world.Characters.Cold(slot)!.OrderQueue.Front, order);

    /// <summary>
    /// The hops of the ordered runs (<c>Task_Runaway</c>'s update, as <see cref="ContinueFlights"/>), told from the queues (a front that is a started
    /// 35 of this system), in slot order: a run that stopped or is within <see cref="Arrived"/> of its end goes on <see cref="Hop"/> in a random
    /// direction.
    /// </summary>
    void ContinueOrderedRuns(World world, CharacterTable table)
    {
        if (_orderedRunners.Count == 0) return;

        if (_orderedRunners.Count > 1) _orderedRunners.Sort();
        int write = 0;
        for (int k = 0; k < _orderedRunners.Count; k++)
        {
            int s = _orderedRunners[k];
            if (s >= table.HighWater || !table.Next[s].Alive || table.Cold(s) is not { } cold || !RunsOrder(cold)) continue;

            _orderedRunners[write++] = s;
            ref var n = ref table.Next[s];
            bool running = n.Task == (byte)CharacterTask.GoTo && cold.Running is { Row: Data.Gameplay.Ai.TaskType.RunAway };
            if (running && Vector2.DistanceSquared(new Vector2(n.Position.X, n.Position.Z), n.Goal) > Arrived * Arrived) continue;

            var hop = RunPoint(world, table, s, RandomDirection(world, s, 1), Hop);
            TaskStart.Walk(world, s, hop, SpeedMode.Free, Data.Gameplay.Ai.TaskType.RunAway, TaskSource.Order);
        }

        if (write < _orderedRunners.Count) _orderedRunners.RemoveRange(write, _orderedRunners.Count - write);
    }

    /// <summary>
    /// Whether the character's queue front is a started 35 of this system.
    /// </summary>
    bool RunsOrder(CharacterCold cold) =>
        cold.OrderQueue.Front is { Row: Data.Gameplay.Ai.TaskType.RunAway, Started: true } front && ReferenceEquals(front.Owner, this);

    /// <summary>
    /// 35's list A for the character in <paramref name="slot"/> (a pure read).
    /// </summary>
    bool RunDone(World world, int slot) =>
        !Bodies.CharacterFacts.ImmediateThreat(combat, world, slot) && Bodies.CharacterFacts.Senses(world, slot) is not { Enemies: > 0 };

    #endregion

    #region State hash

    /// <summary>
    /// Adds the counts of broken squads and fled characters to the world's state hash, once anything fled.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        // Only once something fled, so worlds without fleeing hash as before.
        if (Fled == 0) return;
        hasher.Add(Broken);
        hasher.Add(Fled);
    }

    #endregion
}