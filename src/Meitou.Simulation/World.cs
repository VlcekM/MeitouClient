using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation;

/// <summary>
/// A contiguous range of slots handed to one task of a parallel phase.
/// </summary>
public readonly record struct Partition(int Index, int Start, int End);

/// <summary>
/// One part of the simulation (movement, AI, combat, needs...), taking part in the tick phases of docs/simulation.md "Threading".
/// Every method has an empty default, so a system implements only the phases it uses. The rules that make a tick independent of the
/// thread count: <see cref="Think"/>, <see cref="Move"/> and <see cref="Act"/> run in parallel over <see cref="Partition"/>s; they read
/// <see cref="CharacterTable.Previous"/> and <see cref="World.Grid"/> (the last tick), write only <see cref="CharacterTable.Next"/> of
/// the slots in their partition, take randomness from <see cref="Rng"/>, and send everything else to <see cref="EffectBuffer"/>.
/// The other methods run serially, in the order the systems were added.
/// </summary>
public interface ITickSystem
{
    /// <summary>
    /// Step 1, serial: the commands due this tick, then anything else arriving from outside.
    /// </summary>
    void Inputs(World world, IReadOnlyList<SimCommand> commands) { }
    /// <summary>
    /// Step 2, serial: who gets the full update, whose AI thinks. The spatial grid of the last tick is ready.
    /// </summary>
    void Schedule(World world) { }
    /// <summary>
    /// Step 3, parallel: AI; output is intents in <c>Next</c>.
    /// </summary>
    void Think(World world, Partition partition) { }
    /// <summary>
    /// Step 4, parallel: path following, steering, separation, integration on the ground.
    /// </summary>
    void Move(World world, Partition partition) { }
    /// <summary>
    /// Step 5, parallel, right before this system's <see cref="Act"/> with a barrier between: the slots' own state that the system's
    /// <see cref="Act"/> reads of other slots (combat's body step), so each slot's Act sees every slot's update of this tick whatever the partitions
    /// and thread count. Writes only its own slots; no effects.
    /// </summary>
    void BeforeAct(World world, Partition partition) { }
    /// <summary>
    /// Step 5, parallel: combat timers, needs, production; effects on others go to <paramref name="effects"/>.
    /// </summary>
    void Act(World world, Partition partition, EffectBuffer effects) { }
    /// <summary>
    /// Step 6, serial: applies one effect this system emitted; effects arrive sorted by (target, source, system, sequence).
    /// </summary>
    void Apply(World world, in Effect effect) { }
    /// <summary>
    /// Step 7, serial: factions, squads, towns, zones; each on its own cadence (read <see cref="World.Tick"/>).
    /// </summary>
    void SlowWorld(World world) { }
}

/// <summary>
/// A system with state of its own that the world's state hash must see (so the determinism tests cover it).
/// </summary>
public interface IStateHashed
{
    /// <summary>
    /// Adds the system's state to the world's state hash.
    /// </summary>
    void Hash(ref StateHasher hasher);
}

/// <summary>
/// Settings of a <see cref="World"/>.
/// </summary>
public sealed record WorldSettings
{
    /// <summary>
    /// Initial decoration mask for a new session.
    /// </summary>
    public int ChristmasParts { get; init; }

    /// <summary>
    /// Horizontal Local chat reach published to listeners even when voice chat is disabled.
    /// </summary>
    public float ChatLocalRadius { get; init; } = Data.World.KenshiCamera.LeashRadius;

    /// <summary>
    /// Optional host calendar, read on the input thread so a running session crosses both midnight boundaries.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<int>? ChristmasSchedule { get; init; }

    /// <summary>
    /// The world seed; with the entity and the purpose it keys every random roll.
    /// </summary>
    public ulong Seed { get; init; }
    /// <summary>
    /// Worker threads for the parallel phases (1 runs everything on the caller). The result never depends on it.
    /// </summary>
    public int Threads { get; init; } = 1;
    /// <summary>
    /// Game seconds per tick (docs/simulation.md: 1/30).
    /// </summary>
    public float TickSeconds { get; init; } = 1f / 30;
    /// <summary>
    /// Cell size of the neighbour grid, in world units: a query scans whole cells, so near a crowd separation and fight steering pay for every body
    /// in them.
    /// </summary>
    public float GridCellSize { get; init; } = 25;
    /// <summary>
    /// Build a <see cref="WorldSnapshot"/> at the end of each tick. A headless test can turn it off.
    /// </summary>
    public bool PublishSnapshots { get; init; } = true;
    /// <summary>
    /// Partitions per worker thread: more evens out uneven work, fewer cuts overhead.
    /// </summary>
    public int PartitionsPerThread { get; init; } = 8;
    /// <summary>
    /// Fewest slots that take a turn in a partition (small worlds are not cut into crumbs).
    /// </summary>
    public int MinPartitionSize { get; init; } = 4;
    /// <summary>
    /// The game hours at tick 0 (day x 24 + hour; the default is day 1 at 13:00, the host's new game): <see cref="World.GameHours"/> starts there.
    /// </summary>
    public double StartHours { get; init; } = 37;
    /// <summary>
    /// The CONSTANTS <c>sunrise</c> and <c>sunset</c> (game hours) the daylight factor ramps at (<see cref="SightMap.Daylight"/>).
    /// </summary>
    public float Sunrise { get; init; } = 5;
    /// <summary>
    /// The CONSTANTS <c>sunset</c> (see <see cref="Sunrise"/>).
    /// </summary>
    public float Sunset { get; init; } = 23;
    /// <summary>
    /// The far cadence (docs/simulation.md "Far cadence", engine choice): a character far from the camera and from every player character steps once
    /// in this many ticks, its step covering the ticks since its last. 1 (the default, and headless worlds without a
    /// <see cref="World.ViewPosition"/>): everyone steps every tick.
    /// Not read in a dedicated server's world, whose tiers are <see cref="ServerScaling"/>'s.
    /// </summary>
    public int FarTickPeriod { get; init; } = 1;
    /// <summary>
    /// A dedicated server's scaling (docs/simulation.md "Server scaling"); null, the default, for a single player's world, which it leaves unchanged.
    /// </summary>
    public ServerScaling? Server { get; init; }
}

/// <summary>
/// A line of the DIALOGUE log (<see cref="World.Said"/>): who said it, the text, and whether the player's side said it.
/// </summary>
public readonly record struct SaidLine(string Owner, string Text, bool Player)
{
    /// <summary>
    /// The character that said it, when the line was posted with one (the server places the line by it); none otherwise.
    /// </summary>
    public CharacterId Speaker { get; init; } = CharacterId.None;

    /// <summary>
    /// The player's character whose conversation it is: only that character's faction gets the line on a server; none for an ambient line, which
    /// goes to everyone near <see cref="Speaker"/>.
    /// </summary>
    public CharacterId Viewer { get; init; } = CharacterId.None;
}

/// <summary>
/// The simulated world: the character table, the systems and the tick (docs/simulation.md, "Threading"). It is headless and
/// deterministic: the same settings, systems, setup, commands and tick count give the same <see cref="StateHash"/> at any
/// <see cref="WorldSettings.Threads"/>. A tick is, in order: inputs, schedule, think, move, act (parallel), commit, slow world, publish.
/// </summary>
public sealed partial class World : IDisposable
{
    /// <summary>
    /// The current session's seasonal decorations and mounted rider.
    /// </summary>
    internal ChristmasState Christmas { get; set; } = new();

    /// <summary>
    /// The admin sleigh's server-side flight plan.
    /// </summary>
    internal Movement.SleighFlight Sleigh { get; } = new();

    /// <summary>
    /// The systems in tick order.
    /// </summary>
    readonly List<ITickSystem> _systems;
    /// <summary>
    /// The code mod hooks' holders: every system is registered with each, and their faults hashed, in this order.
    /// </summary>
    readonly IHookHolder[] _hookHolders;
    /// <summary>
    /// The worker threads of the parallel phases.
    /// </summary>
    readonly WorkerPool _pool;
    /// <summary>
    /// The effect buffers, one per partition at most.
    /// </summary>
    readonly EffectBuffer[] _buffers;
    /// <summary>
    /// The tick's effects, gathered from the buffers and sorted for the commit.
    /// </summary>
    readonly List<Effect> _effects = [];
    /// <summary>
    /// The partitions of the slots the parallel phases run over, and the slots of each that take a turn.
    /// </summary>
    readonly PhaseSlots _phaseSlots = new();

    /// <summary>
    /// Slot turns shared by serial slow-world sweeps of the same period. Includes empty slots so stale picks can be cleared.
    /// </summary>
    readonly SlowTurnIndex _slowTurns = new();

    /// <summary>
    /// The far cadence's step columns (<see cref="RefreshCadence"/>): per slot, the ticks this tick's step covers and the tick of its last step.
    /// </summary>
    readonly Cadence.CadenceSteps _steps = new();
    /// <summary>
    /// Who is near whom, for the cadence (<see cref="RefreshCadence"/>).
    /// </summary>
    readonly Cadence.CadenceZones _zones = new();
    /// <summary>
    /// The characters stepping each tick (near), every few ticks (middle) and every many (far) at the last <see cref="RefreshCadence"/>.
    /// </summary>
    readonly int[] _tierCounts = new int[Enum.GetValues<Cadence.CadenceTier>().Length];

    /// <summary>
    /// Per system, built once when it is added: which parallel phases it implements and the delegates that run them (no closure per tick).
    /// </summary>
    readonly List<SystemPhases> _phases = [];
    /// <summary>
    /// The commands systems deferred for later ticks (<see cref="Defer"/>).
    /// </summary>
    readonly List<SimCommand> _deferred = [];
    /// <summary>
    /// The dialogue lines said since the host last took them (<see cref="TakeSaid"/>).
    /// </summary>
    readonly List<SaidLine> _said = [];
    /// <summary>
    /// The lines over characters' heads and the tick each ends at (<see cref="Bark"/>).
    /// </summary>
    readonly Dictionary<CharacterId, (string Text, long Until)> _barks = [];
    /// <summary>
    /// Pending server-wide announcements queued for multiplayer global chat delivery (<see cref="Announce"/>).
    /// </summary>
    readonly List<string> _announcements = [];

    /// <summary>
    /// Last real second sampled for server property and loose item maintenance.
    /// </summary>
    /// <summary>
    /// Last real-time maintenance pass, in Unix seconds.
    /// </summary>
    long _lastMaintenance;

    /// <summary>
    /// Dedicated-server infrastructure maintenance state (<see cref="Construction.InfrastructureMaintenance"/>).
    /// </summary>
    readonly Construction.InfrastructureMaintenance _infrastructure = new();

    /// <summary>
    /// The animation system (null: none).
    /// </summary>
    IAnimationSource? _animations;
    /// <summary>
    /// The projectile system (null: none).
    /// </summary>
    IProjectileSource? _projectiles;
    /// <summary>
    /// The trade system (null: none).
    /// </summary>
    Trading.ITradeSource? _trades;
    /// <summary>
    /// The production system (null: none).
    /// </summary>
    readonly Production.ProductionSystem? _production;
    /// <summary>
    /// The dialogue system (null: none).
    /// </summary>
    Dialogue.IDialogueSource? _dialogues;
    /// <summary>
    /// The ragdoll system (null: none).
    /// </summary>
    Ragdolls.IRagdollSource? _ragdolls;
    /// <summary>
    /// Resolved PvP zone configured for Clans servers; null outside a server or when disabled.
    /// </summary>
    readonly Factions.PvpZone? _pvpZone;

    /// <summary>
    /// A world of <paramref name="settings"/> over <paramref name="walkability"/> running <paramref name="systems"/> in order, on
    /// <paramref name="characters"/> or a new table.
    /// </summary>
    public World(WorldSettings settings, IWalkability walkability, IEnumerable<ITickSystem>? systems = null, CharacterTable? characters = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(walkability);
        Settings = settings;
        Christmas = new ChristmasState { Parts = settings.ChristmasParts };
        SetTickSeconds(settings.TickSeconds);
        GameHours = settings.StartHours;
        Walkability = walkability;
        _groupTravel.ApplyTo(this);
        Players = new PlayerRoster(Player);
        LastingIds = new LastingIds(this);
        CharacterTags = new CharacterTags(this);
        SaveFields = new Saving.CharacterSaveFields(this);
        this._systems = [.. systems ?? []];
        foreach (var system in this._systems) ModFaults.Add(system);
        for (int k = 0; k < this._systems.Count; k++) _phases.Add(new SystemPhases(this, this._systems[k], k));

        _animations = this._systems.OfType<IAnimationSource>().FirstOrDefault();
        _projectiles = this._systems.OfType<IProjectileSource>().FirstOrDefault();
        _trades = this._systems.OfType<Trading.ITradeSource>().FirstOrDefault();
        _production = this._systems.OfType<Production.ProductionSystem>().FirstOrDefault();
        if (_production is not null) Furniture.Configure(_production.Database, _production.Furniture);
        Maps.Biomes = this._systems.OfType<Population.PopulationSystem>().FirstOrDefault()?.Data.Biomes;
        _pvpZone = settings.Server is { } server ? Factions.PvpZone.Resolve(server.PvpZone, Maps.Biomes) : null;
        _dialogues = this._systems.OfType<Dialogue.IDialogueSource>().FirstOrDefault();
        _ragdolls = this._systems.OfType<Ragdolls.IRagdollSource>().FirstOrDefault();
        _hookHolders =
        [
            CombatHitObservers, CombatHitFilters, TradePriceFilters, StockFillFilters, TradeObservers, CombatSpeedFilters, ArmourFilters,
            CombatDefenceObservers, StorageHooks, ItemUseObservers, GoodsTakenObservers, TownSwitchObservers,
            RaidObservers, RelationObservers, DeathObservers, PlatoonObservers, OffscreenFightRules, ExperienceFilters,
            CrimeObservers, BountyPaymentObservers, NeedRateFilters, HealthObservers, StateObservers, DialogueChoiceObservers,
            RemovalVetoes, ItemCreatedObservers, CombatEngageFilters, BlowReactionFilters, CombatDefenceFilters, ArrangeFilters,
            TargetScoreFilters, DitchItemFilters, BedFilters, BedRestFilters, InventoryAccessFilters, JobScoreFilters, PartMaxFilters,
            GroundItemMoveObservers, ContainerSectionRules, ProductionHolds, TownBuildingObservers, SpawnCustomizers, SpawnObservers, IdleSeats,
            CoalitionObservers, WarObservers, Furniture, Shelters, GoalSources,
        ];
        for (int k = 0; k < this._systems.Count; k++) RegisterHooks(this._systems[k], k);
        for (int k = 0; k < this._systems.Count; k++) RegisterTasks(this._systems[k], k);
        foreach (var owner in this._systems.OfType<IDecisionOwner>()) Decisions.RegisterFrom(owner);
        BindChooser();
        for (int k = 0; k < this._systems.Count; k++) if (this._systems[k] is Ai.AiSystem ai) Decisions.Bind(ai.Settings.ThinkEveryTicks);
        for (int k = 0; k < this._systems.Count; k++) if (DecidesAfter(this._systems[k])) _decideAfter = k;

        Characters = characters ?? new CharacterTable();
        GroundItems.Bind(this);
        WatchCharacters();
        Platoons.SetNoting(PlatoonObservers.Active);
        Grid = new SpatialGrid(settings.GridCellSize);
        _nextGrid = new SpatialGrid(settings.GridCellSize);
        _pool = new WorkerPool(settings.Threads);
        _buffers = new EffectBuffer[Math.Max(1, settings.Threads * settings.PartitionsPerThread)];
        for (int i = 0; i < _buffers.Length; i++) _buffers[i] = new EffectBuffer();
    }

    /// <summary>
    /// System <paramref name="system"/>'s task handlers (<see cref="ITaskOwner"/>): a mod's checked and guarded (<see cref="TaskHandlers.RegisterMod"/>).
    /// </summary>
    void RegisterTasks(ITickSystem system, int index)
    {
        if (system is not ITaskOwner owner) return;

        if (SimulationExtensions.FactoryOf(system) is not { } made)
        {
            Tasks.RegisterEngine(owner);
            return;
        }

        Tasks.RegisterMod(owner, made.Owner, Extensions()?.TaskOwners, ModFaults, index);
    }

    /// <summary>
    /// The code mods' chooser goals and jobs (<see cref="Ai.IChooserOwner"/>), then the AI's goals: the engine systems' and the mods'
    /// (<see cref="Ai.AiSystem.BindGoals"/>), fixed from here on.
    /// </summary>
    void BindChooser()
    {
        var goals = new List<Ai.ModGoalClaim>();
        var extensions = Extensions();
        for (int k = 0; k < this._systems.Count; k++) Ai.ChooserRegistry.Collect(this, this._systems[k], k, extensions, goals, goalsOpen: true);

        for (int k = 0; k < this._systems.Count; k++) if (this._systems[k] is Ai.AiSystem ai) ai.BindGoals(this._systems, goals);
    }

    /// <summary>
    /// What the code mods add (their claimed task numbers among it), from the extensions the AI or player system was given; null without them.
    /// </summary>
    SimulationExtensions? Extensions()
    {
        foreach (var system in _systems)
        {
            if (system is Ai.AiSystem { Extensions: { } fromAi }) return fromAi;
            if (system is Player.PlayerSystem { Extensions: { } fromPlayer }) return fromPlayer;
        }

        return null;
    }

    /// <summary>
    /// The world's settings.
    /// </summary>
    public WorldSettings Settings { get; private set; }
    /// <summary>
    /// The number of worlds made in this process: what <see cref="Epoch"/> counts.
    /// </summary>
    static long s_epochs;

    /// <summary>
    /// Identifies this world among the ones the process made (never 0, never repeated): a new game or a load makes another world, so another value
    /// (<see cref="WorldSnapshot.Epoch"/>).
    /// </summary>
    public long Epoch { get; } = Interlocked.Increment(ref s_epochs);

    /// <summary>
    /// The world seed.
    /// </summary>
    public ulong Seed => Settings.Seed;

    /// <summary>
    /// The seed of the rolls whose outcome a player can try for again (<see cref="FreshRolls"/>): <see cref="Seed"/> until the host freshens them.
    /// </summary>
    public ulong RollSeed => Settings.Seed ^ _freshRolls;

    /// <summary>
    /// What <see cref="FreshRolls"/> mixes into <see cref="RollSeed"/>; 0 for none.
    /// </summary>
    ulong _freshRolls;

    /// <summary>
    /// Gives a loaded world rolls of its own, before its first tick (#4307): the tick and the roll counters start at 0 on every load and the seed is
    /// the save's, so the same save answered a chance the same way each time it was loaded. The original draws these rolls from one generator that
    /// everything draws from, seeded from the clock when the game starts (<c>FUN_14086cf90</c>, <b>Verified</b>) and again while the world
    /// streams (docs/characters.md). Only <see cref="RollSeed"/>'s rolls
    /// change, not the layouts rolled from <see cref="Seed"/>. Not saved.
    /// </summary>
    public void FreshRolls(ulong salt)
    {
        if (Tick != 0) throw new InvalidOperationException("The rolls are freshened before the world's first tick.");

        _freshRolls = salt;
    }

    /// <summary>
    /// The act-out handlers <see cref="TaskStart"/> starts and ends tasks through (filled by the systems that own them, <see cref="ITaskOwner"/>;
    /// open to later additions).
    /// </summary>
    public TaskHandlers Tasks { get; } = new();

    /// <summary>
    /// The chooser's sources (docs/simulation.md "Decision step"): their look runs at the end of the schedule step, the starts of the think's picks in
    /// the slow world right after the last of retaliation, aggro and flight (after every system when the world has none of them), and orders alone
    /// between ticks. Its sources are the engine systems' own (<see cref="IDecisionOwner"/>), and the code mods add job sources
    /// (<see cref="Ai.ChooserRegistry.Jobs"/>).
    /// </summary>
    public DecisionSystem Decisions { get; } = new();
    /// <summary>
    /// The index of the last system the decisions run after (-1: none; see <see cref="Decisions"/>).
    /// </summary>
    int _decideAfter = -1;

    /// <summary>
    /// The action log the host follows characters with (null: none): told of each tick boundary (<see cref="ActionLog.Observe"/>).
    /// </summary>
    public ActionLog? ActionLog { get; set; }

    /// <summary>
    /// Read-only economy observer attached by a dedicated server (null: none). Not saved, not hashed.
    /// </summary>
    internal Trading.IEconomyObserver? Economy { get; set; }

    /// <summary>
    /// The event lines for the game's log (fights, relations, crimes, deaths; <see cref="EventLog"/>): the host takes them between ticks.
    /// </summary>
    public EventLog Events { get; } = new();

    /// <summary>
    /// The dialogue log's lines (lines said, conversations, walk-ups; <see cref="Dialogue.DialogueLog"/>): the host takes them between ticks.
    /// </summary>
    public Dialogue.DialogueLog DialogueLines { get; } = new();

    /// <summary>
    /// Whether the decisions run after <paramref name="system"/>: retaliation, aggro or flight.
    /// </summary>
    static bool DecidesAfter(ITickSystem system) => system is RetaliationSystem or AggroSystem or FleeSystem;

    /// <summary>
    /// Sets the world seed before the first tick: a loaded save's (docs/formats/save.md CAMERA <c>meitou seed</c>), so its seeded layout rolls as
    /// before the save, or a new game's fresh one, so its names and other rolls differ from the last game's.
    /// </summary>
    public void RestoreSeed(ulong seed)
    {
        if (Tick != 0) throw new InvalidOperationException("The seed is restored before the world's first tick.");

        Settings = Settings with { Seed = seed };
    }

    /// <summary>
    /// How the world came to be and the save folder it came from (<see cref="WorldStart"/>), as the host told it with
    /// <see cref="TellReady(WorldStart)"/>; <see cref="WorldStartKind.Unknown"/> before. Display and file information, and the hub's choice of the
    /// host's faction on a loaded save: never read by a system of the engine, not saved, not hashed.
    /// </summary>
    public WorldStart Start { get; private set; }

    /// <summary>
    /// Whether the first world-ready pass has finished. Character and placed-town residency notices start at that boundary.
    /// </summary>
    internal bool ReadyForLifecycleNotices { get; private set; }

    /// <summary>
    /// Tracks character insertions for a serial operation until its own setup returns.
    /// </summary>
    internal Bodies.CharacterLoadedObservers.Setup BeginCharacterSetup() =>
        StateObservers.Loaded is { } loads && Characters.Phase != TablePhase.Parallel ? new(loads, ReadyForLifecycleNotices) : default;

    /// <summary>
    /// Whether this serial call needs mod fault isolation or character setup tracking.
    /// </summary>
    bool GuardSerial(int index) => ModFaults.IsMod(index) || StateObservers.Loaded is not null;

    /// <summary>
    /// Notes how the world came to be (<see cref="Start"/>), then tells the <see cref="IWorldReady"/> systems (<see cref="TellReady(bool)"/>).
    /// </summary>
    public void TellReady(WorldStart start)
    {
        Start = start;
        TellReady(start.FromSave);
    }

    /// <summary>
    /// Tells every <see cref="IWorldReady"/> system, in system order, that the world is ready to run (<paramref name="fromSave"/>: loaded from a
    /// save, else a new game); one that throws is logged and the rest are still told, and a mod's is stopped with the player's notice
    /// (<see cref="ModSystemFaults.Fault"/>). Between ticks, before the first. The saved status effects' modifier terms are put back first
    /// (<see cref="Bodies.StatusEffects.SetTerms(World)"/>), so the systems see them.
    /// </summary>
    public void TellReady(bool fromSave)
    {
        Bodies.StatusEffects.SetTerms(this);
        for (int k = 0; k < _systems.Count; k++)
        {
            if (_systems[k] is not IWorldReady ready) continue;

            try
            {
                using var setup = BeginCharacterSetup();
                ready.Ready(this, fromSave);
                setup.Complete();
            }
            catch (Exception e)
            {
                ReadyFailed(k, ready, e);
            }
        }

        if (ReadyForLifecycleNotices) return;
        ReadyForLifecycleNotices = true;
        StateObservers.Loaded?.TellResidentCharacters(this);
        TownSwitchObservers.Lifecycle?.TellResidentSites(this);
    }

    /// <summary>
    /// System <paramref name="index"/>'s <see cref="IWorldReady.Ready"/> threw <paramref name="e"/>: a log line; a mod's system is stopped as for a
    /// throw of one of its phases.
    /// </summary>
    void ReadyFailed(int index, IWorldReady ready, Exception e)
    {
        string fault = $"{e.GetType().Name}: {e.Message}";
        if (SimulationExtensions.FactoryOf(ready) is not { } factory)
        {
            Console.Error.WriteLine($"world ready of '{ready.GetType().FullName}' failed: {fault}");
            return;
        }

        Console.Error.WriteLine($"mod       {factory.Owner}: world ready of '{factory.Name}' failed: {fault}");
        ModFaults.Fault(index, "world ready", e);
    }

    /// <summary>
    /// The walkable ground.
    /// </summary>
    public IWalkability Walkability { get; }
    /// <summary>
    /// The characters.
    /// </summary>
    public CharacterTable Characters { get; }
    /// <summary>
    /// The neighbour grid of the last tick's positions (valid from the Schedule step of a tick on).
    /// </summary>
    public SpatialGrid Grid { get; }

    /// <summary>
    /// Lazy post-movement neighbour grid over <see cref="CharacterTable.Next"/> for slow-world scans.
    /// </summary>
    readonly SpatialGrid _nextGrid;

    /// <summary>
    /// The table tick, lifecycle version and place version for which <see cref="_nextGrid"/> was built.
    /// </summary>
    (long Tick, long Lifecycle, long Place) _nextGridStamp = (-1, -1, -1);

    /// <summary>
    /// Returns a neighbour grid indexed over <see cref="CharacterTable.Next"/> positions, rebuilding it lazily at most once per tick (or after a
    /// spawn, removal, suspension, resume or <see cref="CharacterTable.Place"/>).
    /// </summary>
    internal SpatialGrid NextGrid()
    {
        var stamp = (Characters.Ticks, Characters.LifecycleVersion, Characters.PlaceVersion);
        if (_nextGridStamp != stamp)
        {
            _nextGrid.BuildNext(Characters);
            _nextGridStamp = stamp;
        }

        return _nextGrid;
    }
    /// <summary>
    /// Player and test commands, applied at the tick they are stamped with.
    /// </summary>
    public CommandQueue Commands { get; } = new();
    /// <summary>
    /// The squads (factory output, kept for the leader and follower logic).
    /// </summary>
    public SquadRegistry Squads { get; } = new();
    /// <summary>
    /// Roaming squads that persist across the loading of zones (<see cref="PopulationSystem"/>).
    /// </summary>
    public PlatoonRegistry Platoons { get; } = new();
    /// <summary>
    /// The NPC platoons of the save this world was loaded from, made when their zones load (null: a world that started new). Not hashed: the platoons
    /// carry what matters.
    /// </summary>
    public Saving.SavedPopulation? Saved { get; set; }
    /// <summary>
    /// Each faction's <c>squad formation</c> (<see cref="SquadFormation"/>), by faction position; set by the population. Null (no faction data):
    /// RANDOM, the field's default.
    /// </summary>
    public IReadOnlyList<int>? FactionFormations { get; set; }
    /// <summary>
    /// The squad templates whose <c>force speed</c> is 0, 1 or 2 (<see cref="Squad.ForceSpeed"/>), by record id; set by the population. Derived from
    /// the data: not saved or hashed.
    /// </summary>
    public IReadOnlyDictionary<string, byte>? ForcedSpeeds { get; set; }
    /// <summary>
    /// A bench with its table behind is sat facing away from the table (Fixes settings, Meitou); off, towards the world origin, as the game does
    /// (docs/game/ai-tasks.md "Town goals").
    /// </summary>
    public bool BenchFacingFix { get; set; } = true;
    /// <summary>
    /// A seat playing a bed's clip (UWE's "Bed (job)") lies its sitter at its nearest use node as a bed does (Fixes settings, Meitou); off, on the
    /// seat's origin as the game does, across the foot of the bed (docs/game/ai-tasks.md "Town goals").
    /// </summary>
    public bool SeatBedFix { get; set; } = true;
    /// <summary>
    /// A bed with no use nodes that shares its mattress part and clip with one that has some (a mod's copy of <c>Bed</c> that lost its two
    /// <c>Node Use</c> instances) lies its sleeper at that bed's nodes, along the mattress (Fixes settings, Meitou; off: at its position marker,
    /// across the foot of the bed, as the game does; docs/optional-fixes.md).
    /// </summary>
    public bool BedNodeFix
    {
        get => Fixtures.BorrowBedNodes;
        set => Fixtures.BorrowBedNodes = value;
    }
    /// <summary>
    /// An NPC carrier puts down a member of its own squad that has come round on its shoulder and can walk, whatever its package lists (Fixes
    /// settings, Meitou; <see cref="Carrying.PutDownGoals.OwnGoalOf"/>); off, only a package that lists goal 169 does, as the game does, so a raid
    /// whose leader woke on a shoulder waits for good (docs/game/carry-loot.md "Goal 169", #1702).
    /// </summary>
    public bool WokenCarryFix { get; set; } = true;
    /// <summary>
    /// The player's awake characters fight a kidnapper (an NPC whose lists weigh goal 254) carrying one of them off, once they sense it (Fixes settings,
    /// Meitou; <see cref="Kidnap.KidnapRescue"/>); off, nobody reacts, as in the game (docs/game/carry-loot.md "The kidnap victim flag", #2057).
    /// </summary>
    public bool KidnapRescueFix { get; set; } = true;
    /// <summary>
    /// A player character's follow order ends when the follower itself is under melee attack, so it fights back (Fixes settings, Meitou;
    /// <see cref="Ai.FollowerSelfDefence"/>); off, only an attack on the followed character ends it, as in the game (docs/game/ai-tasks.md
    /// "Precedence", #2062).
    /// </summary>
    public bool FollowerDefenceFix { get; set; } = true;
    /// <summary>
    /// A prisoner in a cage or on a pole plays only the fixture's pose, no hurt-part hold over it (Fixes settings, Meitou); off, it holds its wounds
    /// there as the game does (docs/animation.md "Injury holds").
    /// </summary>
    public bool PrisonPoseFix { get; set; } = true;
    /// <summary>
    /// An animal in a cage or on a pole plays its standing idles, or its lying clip while down (Fixes settings, Meitou); off, it is left as a still
    /// frame as the game does (docs/game/locks.md "Cages and beds").
    /// </summary>
    public bool CagedAnimalFix { get; set; } = true;
    /// <summary>
    /// Formation drag (Advanced settings, Meitou): a squad a right drag spaced keeps that spacing while it follows its leader (docs/game/formations.md
    /// "Following"); off, every squad follows in its faction's formation, as the game does.
    /// </summary>
    public bool FormationDrag { get; set; }
    /// <summary>
    /// Advanced squad formations (Advanced settings, Meitou; with <see cref="FormationDrag"/>): each player squad follows in its own shape and
    /// leader-ahead choice (<see cref="Factions.Squad.Shape"/>, <see cref="Factions.Squad.LeaderAhead"/>); off, every squad is a line.
    /// </summary>
    public bool SquadFormations { get; set; }
    /// <summary>
    /// Guards' smuggling search and starving looters' food take reach into bags carried in the inventory grid (Fixes settings, Meitou); off, only
    /// the grid and the worn backpack, as the game does (docs/game/dialogue.md "Conditions", docs/game/carry-loot.md "NPC looting").
    /// </summary>
    public bool BagSearchFix { get; set; } = true;
    /// <summary>
    /// A ground item of another faction picked up inside a building is a Theft from the item's owner, its faction and owner character (Fixes
    /// settings, Meitou); off, from the faction of the building the picker stands in with that building's resident leader as the victim, as the game
    /// does (docs/game/economy.md "Fencing, stealing and smuggling").
    /// </summary>
    public bool PickUpTheftFix { get; set; } = true;
    /// <summary>
    /// A builder told to build a stalled site it has no material for names the materials the site still owes (Fixes settings, Meitou); off, it says
    /// "I don't have any building materials." whatever the site lacks, as the game does (docs/game/buildings-production.md "Missing-material speech").
    /// </summary>
    public bool MissingMaterialsFix { get; set; } = true;
    /// <summary>
    /// A builder fetching a material from a storage or a machine takes all the site still owes of it that fits, and one delivery hands over all it
    /// carries that is owed; builders share demand after carried loads and pending fetches (Fixes settings, Meitou, #1999). Off, it takes
    /// 2 units a trip and delivers one unit of each material per 5 s, as the game
    /// does (docs/game/buildings-production.md "Material delivery").
    /// </summary>
    public bool FetchAllFix { get; set; } = true;
    /// <summary>
    /// A "Hauling to" job leaves a material the character's running build work carries while its site still needs work (owed or not), and a
    /// builder job with no room for a material ditches resources first (Ditch items on, a storage near; Fixes settings, Meitou, #1675); off, the
    /// haul puts the material back as soon as it is carried, over and over, and a full builder skips its builder job until it has room, as the
    /// game's plan fails on state 82 (docs/game/buildings-production.md "Hauling").
    /// </summary>
    public bool KeepMaterialsFix { get; set; } = true;
    /// <summary>
    /// An unfinished site with every material delivered is not stalled, so a builder's work finishes it, as after an upgrade to a record that needs
    /// no more than was delivered (Hybrid Stone Mine II; Fixes settings, Meitou, #1786); off, it stalls at its target and is never finished, as in
    /// the game (docs/optional-fixes.md "Upgrades that owe nothing").
    /// </summary>
    public bool CoveredUpgradeFix { get; set; } = true;
    /// <summary>
    /// An NPC slave a player-faction character sets free stops obeying its owner (job 187 ended, as DA 28's split does), so it stays out of its cage
    /// until its thanks line runs (Fixes settings, Meitou); off, it stays obedient and its master's 172 walks it back in, as the game does
    /// (docs/optional-fixes.md "Freed slaves walk back into a cage").
    /// </summary>
    public bool FreedSlaveFix { get; set; } = true;
    /// <summary>
    /// At most <see cref="FirstAid.FirstAidSystem.MedicsPerPatient"/> NPC medics treat one patient at a time (Fixes settings, Meitou); off, the medic
    /// finder's own rules alone decide, under which a whole squad treats one caged prisoner, as the game does (docs/optional-fixes.md "A whole squad
    /// treats one prisoner").
    /// </summary>
    public bool MedicsPerPatientFix { get; set; } = true;
    /// <summary>
    /// An NPC lying in its bed keeps its bed goal (153, 239) while the goal's hours run and it still wants to sleep, and one loaded lying in its bed
    /// takes that goal up again (Fixes settings, Meitou, #1670; <see cref="Ai.TierRungs"/>); off, a goal that outscores the bed, as a leader's
    /// throne does, gets it up once the bed goal's commitment runs out, and at once after a load, as the game does (docs/optional-fixes.md "Leaders
    /// get up from bed to reign").
    /// </summary>
    public bool SleepersStayFix { get; set; } = true;

    /// <summary>
    /// Carriers try a repair bed first for a robot. See docs/optional-fixes.md.
    /// </summary>
    public bool RepairBedsFix { get; set; } = true;
    /// <summary>
    /// A research queue drop is refused only when it puts a research ahead of a queued prerequisite that stood ahead of it, so an unqueued
    /// prerequisite or a queue already out of order no longer blocks every drop (Fixes settings, Meitou, #1703, #1861;
    /// <see cref="Production.ProductionSystem"/>); off, such a queue refuses every drop, as the game does
    /// (docs/optional-fixes.md "Research queue stuck by a missing prerequisite").
    /// </summary>
    public bool ResearchOrderFix { get; set; } = true;
    /// <summary>
    /// An animal's Staying close (289, the companion a Bodyguard job adds for an animal) runs with the jobs switch off, as a person's Staying close
    /// (31) does (Fixes settings, Meitou; <see cref="Production.PermaJobs.IgnoresSwitch(World, Meitou.Data.Gameplay.Ai.TaskType)"/>); off, the switch gates
    /// it, so an animal bodyguard stops following when its jobs are off, as the game does (docs/optional-fixes.md "Animal bodyguards stop with jobs
    /// off").
    /// </summary>
    public bool AnimalStayCloseFix { get; set; } = true;
    /// <summary>
    /// An animal lying in a bed gets out of it when it is in trouble (<see cref="Ai.AiSystem.SleepDanger"/> above 0: attacked, an enemy near), as a
    /// person does (Fixes settings, Meitou; <see cref="Ai.Repertoire.CanLeaveBed"/>); off, no row of the animal repertoire gets it out, so it lies on
    /// and is hit freely, as the game does (docs/optional-fixes.md "Animals never leave a bed").
    /// </summary>
    public bool AnimalBedFix { get; set; } = true;
    /// <summary>
    /// Under a package that gives only its leader Relaxing (214) and its members Follow leader (141), the members take seats of the squad's bar
    /// while the leader relaxes (Fixes settings, Meitou, #2203; <see cref="Ai.RelaxWithLeader"/>); off, they stand at their formation slots beside
    /// the seated leader, as the game does (docs/optional-fixes.md "Squads stand by their relaxing leader").
    /// </summary>
    public bool RelaxWithLeaderFix { get; set; } = true;
    /// <summary>
    /// Event 1 ignores a starter that is only speaking an ambient bubble (<see cref="Dialogue.DialogueSystem"/>; Fixes settings, Meitou, #1899); off,
    /// talking to someone greeted by a bystander's ambient line fails silently until that bystander finishes talking, as the game does
    /// (docs/optional-fixes.md "Ambient lines block talking to their target").
    /// </summary>
    public bool TalkOverStarterFix { get; set; } = true;
    /// <summary>
    /// Player replies to robot-only lines are hidden when the talker is neither a robot nor fitted with a robot limb
    /// (<see cref="Dialogue.DialogueSystem"/>; Fixes settings, Meitou, #1468); off, an organic talker whose squad includes a skeleton is offered
    /// those replies, as the game does (docs/optional-fixes.md "Robot replies for organic talkers").
    /// </summary>
    public bool RobotReplyFix { get; set; } = true;
    /// <summary>
    /// Visiting Fogmen can put captives on their faction's poles in the current nest even when their mission points elsewhere (#4253).
    /// </summary>
    public bool FogmenPolesFix { get; set; } = true;
    /// <summary>
    /// A freed character's thanks (event 13) cuts in over a line of its own still on show (<see cref="Dialogue.DialogueSystem"/>; Fixes settings,
    /// Meitou, #2060); off, the thanks is dropped while that line shows, as the game does, so a prisoner whose join is in its thanks (Cat in the
    /// Tower of the Dust King) stays where it was freed (docs/optional-fixes.md "Freed prisoners talked to just before stay silent").
    /// </summary>
    public bool FreedThanksFix { get; set; } = true;
    /// <summary>
    /// A campaign that gathers its squads passes over a <c>special leader</c> who is a prisoner, and the next one who is free leads
    /// (<see cref="Population.PopulationSystem"/>; Fixes settings, Meitou, #4000); off, the first one in the world leads, a prisoner too, as in the
    /// game, so the raid is made round his cage (docs/optional-fixes.md "A raid led by a prisoner").
    /// </summary>
    public bool CaptiveLeaderFix { get; set; } = true;
    /// <summary>
    /// Raids and visits approach and announce outside a player outpost's nearest outer gate, arrive within 250 of it even past 0.8 × radius, and
    /// relocate non-player squads out of sealed player walls on activation (<see cref="Ai.TownExit"/>, <see cref="Ai.AiSystem"/>,
    /// <see cref="Population.PopulationSystem"/>; Fixes settings, Meitou); off, player outposts pick the last-built qualifying gate regardless of
    /// approach side or inner partition gates, allow announcements from just inside a gate, and skip activation eviction, as in the game
    /// (docs/optional-fixes.md "Raids activate and announce inside bases").
    /// </summary>
    public bool RaidGateFix { get; set; } = true;
    /// <summary>
    /// A regenerating town or nest squad that still has someone alive keeps its survivors and spawns only its missing members
    /// (<see cref="Population.PopulationSystem"/>; Fixes settings, Meitou); off, it drops its old characters and builds the squad afresh, as the
    /// game does (docs/optional-fixes.md "Regenerating squads replace survivors").
    /// </summary>
    public bool RegenerateMembersOnlyFix { get; set; } = true;
    /// <summary>
    /// Hunger drain stops at a character's free-food floor (<see cref="Bodies.MedicalContext.HoldHungerFloor"/>; Fixes settings, Meitou, #756,
    /// #1931) instead of dipping below it on one tick and bouncing back on the next, so a slave at 100 hunger does not flicker between Starving and
    /// Hungry or Wounded (docs/optional-fixes.md "Slave hunger flickers at the floor").
    /// </summary>
    public bool HungerFloorFix { get; set; } = true;
    /// <summary>
    /// A building shop's restock clears non-unique items from every stock container in the shop, not only the ones that can hold its vendor lists
    /// (<see cref="Trading.TradeSystem"/>; Fixes settings, Meitou, #2262); off, containers the lists never fill keep whatever the player sold into
    /// them, as the game does (docs/optional-fixes.md "Sold items survive a shop restock").
    /// </summary>
    public bool ShopRestockClearFix { get; set; } = true;
    /// <summary>
    /// The Selling Slaves window (DA 41) counts the slaver as able to pay for every character it offers (<see cref="Dialogue.CharacterTrading"/>; Fixes
    /// settings, Meitou, #2615); off, the slaver's squad purse gates the sale, as in the game, where base slavers carry none (docs/optional-fixes.md
    /// "Slavers cannot pay for slaves").
    /// </summary>
    public bool SlaveSaleFix { get; set; } = true;
    /// <summary>
    /// A failed stealth knock-out provokes an awake, non-friendly NPC victim into treating the attacker as an active threat for 32 Self preservation
    /// (<see cref="Carrying.CarrySystem"/>, <see cref="Aggro.AggroSystem.Provoke"/>; Fixes settings, Meitou, #2683); off, neutral NPCs that book no
    /// crimes ignore missed attempts unless their speech triggers hostility, as in the game (docs/optional-fixes.md "Failed stealth KO ignored by neutral NPCs").
    /// </summary>
    public bool StealthKoRetaliationFix { get; set; } = true;
    /// <summary>
    /// Robot races with a positive <see cref="Data.Gameplay.Bodies.RaceData.HungerRate"/> (such as the Hive Queen, <c>57335-Newwworld.mod</c>) eat food and fetch it from
    /// storage (<see cref="Items.FeedSystem.CanEat"/>; Fixes settings, Meitou); off, robot races never eat, so a captured or recruited Hive Queen
    /// starves (docs/optional-fixes.md "Hungry robots never eat").
    /// </summary>
    public bool HungryRobotsEatFix { get; set; } = true;
    /// <summary>
    /// A hungry character whose bag has no room for the food a store would hand over eats a bite from the store
    /// (<see cref="Items.FeedSystem.EatFromStore"/>; Fixes settings, Meitou); off, the take needs room, as in the game, so a bag filled with
    /// anything leaves the character idle and hungry (docs/optional-fixes.md "Full bags cannot eat from a food store").
    /// </summary>
    public bool FullBagStoreEatFix { get; set; } = true;
    /// <summary>
    /// Fitted prosthetics add their <c>unarmed damage bonus</c> (<see cref="Bodies.MedicalState.UnarmedDamageBonus"/>) to martial arts blows
    /// (Fixes settings, Meitou); off, the bonus is shown on the tooltip but ignored, as in the game
    /// (docs/optional-fixes.md "Prosthetic unarmed damage bonus does nothing").
    /// </summary>
    public bool LimbUnarmedDamageFix { get; set; } = true;
    /// <summary>
    /// Taking off or swapping a prosthetic leg while standing drops the character straight into crawling without the 3 s knock-out timer
    /// (<see cref="Bodies.MedicalContext.NoProstheticLegKo"/>; Fixes settings, Meitou); off, posture 0 to 2 writes the 3 s knock-out as in the game,
    /// which allows triggering playing dead and repeated toughness XP by removing and refitting a leg
    /// (docs/optional-fixes.md "Removing a prosthetic leg knocks the character out").
    /// </summary>
    public bool ProstheticLegKoFix { get; set; } = true;
    /// <summary>
    /// A player's dog plays with a severed limb in short legs round its squad, and on Hold leaves limbs alone (Fixes settings, Meitou); off, it runs
    /// off with it in legs of 1000-1400 whatever its orders, as in the game (docs/optional-fixes.md "Dogs run off with limbs").
    /// </summary>
    public bool DogPlayLeashFix { get; set; } = true;
    /// <summary>
    /// A worker emptying a bench passes over a leftover its pack has no room for and takes the finished item (Fixes settings, Meitou); off, it keeps
    /// going for the leftover and the bench stands still, as in the game (docs/optional-fixes.md "A leftover that does not fit stops a bench").
    /// </summary>
    public bool LeftoverSkipFix { get; set; } = true;
    /// <summary>
    /// Town guards defend non-hostile resident shops of another faction in their own town, witness crimes against them, answer their alarms, and
    /// neighbouring shops treat goods stolen from them as local (Fixes settings, Meitou); off, guards ignore them and neighbouring shops fence their
    /// goods at 100% chance when the shop's faction is <c>Adventurer</c>, as in the game
    /// (docs/optional-fixes.md "Town guards ignore resident shops of another faction").
    /// </summary>
    public bool TownProtectsShopsFix { get; set; } = true;
    /// <summary>
    /// Multiplayer's Learn in place (the server's <c>--learn-in-place</c>, Meitou, off by default; docs/game/loot-recovery.md "Learn in place"): a blueprint or map item is read
    /// where it lies, for the reader's faction, and never moves (<see cref="Trading.BlueprintReading"/>); off, they are taken and read as in the game.
    /// </summary>
    public bool LearnInPlace => Settings.Server?.LearnInPlace == true;
    /// <summary>
    /// The server's vendor respawn (<c>--vendor-respawn</c>, Meitou, off by default; docs/simulation.md "Vendor respawn"): a town shop without its
    /// vendor for <see cref="VendorRespawnHours"/> gets a new one (<see cref="Population.ShopVendorRespawn"/>); off, a lost vendor stays lost, as in
    /// the game.
    /// </summary>
    public bool VendorRespawn => VendorRespawnHours > 0;

    /// <summary>
    /// How many game hours a town shop goes without its vendor before a new one comes (<see cref="ServerScaling.VendorRespawnHours"/>; 0: off).
    /// </summary>
    public double VendorRespawnHours => Settings.Server?.VendorRespawnHours ?? 0;
    /// <summary>
    /// The server's daily restock (<c>--daily-restock</c>, Meitou, off by default; docs/simulation.md "Daily restock"): NPC shops restock
    /// at midnight (<see cref="Trading.TradeSystem"/>); off, from each fill, as in the game.
    /// </summary>
    public bool DailyRestock => Settings.Server?.DailyRestock == true;

    /// <summary>
    /// The server's per-player vendor cats (<c>--per-player-vendor-cats</c>, Meitou, off by default; docs/simulation.md "Per-player vendor cats"): each player
    /// faction trades with its own share of an NPC trader's purse (<see cref="Trading.Shop.PurseFor"/>); off, all share one purse, as in the game.
    /// </summary>
    public bool PerPlayerVendorCats => Settings.Server?.PerPlayerVendorCats == true;

    /// <summary>
    /// Multiplier on the item count rolled when stocking or restocking NPC vendor shops (<c>--vendor-stock-mult</c>, Meitou, 1 by default).
    /// </summary>
    public float VendorStockMult => Settings.Server?.VendorStockMult ?? 1;
    /// <summary>
    /// The server's boss respawn (<c>--boss-respawn</c>, Meitou, off by default; docs/simulation.md "Boss respawn"): a unique character dead, imprisoned or
    /// unconscious for this many game hours is made again (<see cref="Population.BossRespawn"/>); 0: never, as in the game.
    /// </summary>
    public float BossRespawnHours => Settings.Server?.BossRespawnHours ?? 0;
    /// <summary>
    /// The server's nest respawn (<c>--nest-respawn</c>, Meitou, off by default; docs/simulation.md "Nest respawn"): a nest wiped out for this
    /// many game hours stands again (<see cref="Population.NestRespawn"/>); 0: never, as in the game.
    /// </summary>
    public float NestRespawnHours => Settings.Server?.NestRespawnHours ?? 0;
    /// <summary>
    /// The server's loot respawn (<c>--loot-respawn</c>, Meitou, off by default; docs/simulation.md "Loot respawn"): a camp's laid items that are
    /// gone are laid again this many game hours after one was first missed (<see cref="Population.CampLootRespawn"/>), and a home's containers are
    /// filled again this many game hours after a player first opened one (<see cref="Trading.HomeRefill"/>); 0: never, as in the game.
    /// </summary>
    public float LootRespawnHours => Settings.Server?.LootRespawnHours ?? 0;
    /// <summary>
    /// Whether guarded labs wait for players to leave and restore missing spider defenders before refilling containers
    /// (<c>--guard-lab-loot</c>, Meitou, off by default; docs/simulation.md "Loot respawn").
    /// </summary>
    public bool GuardLabLoot => Settings.Server?.GuardLabLoot == true;
    /// <summary>
    /// The server's unique respawn (<c>--unique-respawn</c>, Meitou, off by default; docs/simulation.md "Unique respawn"): a town's artifacts
    /// and its homes' special items that are gone from its containers are put back this many game hours after one was first missed
    /// (<see cref="Trading.UniqueRespawn"/>); 0: never, as in the game.
    /// </summary>
    public float UniqueRespawnHours => Settings.Server?.UniqueRespawnHours ?? 0;
    /// <summary>
    /// The server's bar recruit respawn (<c>--bar-recruit-respawn</c>, Meitou; docs/simulation.md "Bar recruit respawn"): a living
    /// non-player town's depleted generic bar squads are replenished this many game hours after first found short
    /// (<see cref="Population.BarRecruitRespawn"/>); 0: never, as in the game.
    /// </summary>
    public float BarRecruitRespawnHours => Settings.Server?.BarRecruitRespawnFor(Players.Mode) ?? 0;

    /// <summary>
    /// The server's bar recruit despawn (<c>--bar-recruit-despawn</c>, Meitou; docs/simulation.md "Bar recruit respawn"): unhired generic bar
    /// recruits in living non-player towns despawn after this many game hours to free their slot (<see cref="Population.BarRecruitRespawn"/>);
    /// 0: never, as in the game.
    /// </summary>
    public float BarRecruitDespawnHours => Settings.Server?.BarRecruitDespawnFor(Players.Mode) ?? 0;
    /// <summary>
    /// The server's NPC redress (<c>--npc-redress</c>, Meitou; docs/simulation.md "NPC redress"): an NPC whose worn gear a player took gets new
    /// gear of its record in the emptied slots this many game hours after a player last took from it or gave to it
    /// (<see cref="Population.NpcRedress"/>); 0: never, as in the game.
    /// </summary>
    public float NpcRedressHours => Settings.Server?.NpcRedressFor(Players.Mode) ?? 0;
    /// <summary>
    /// The server's boss re-gear (<c>--boss-regear</c>, Meitou; docs/simulation.md "NPC redress"): a unique boss whose worn gear a player took
    /// (all or part of it) gets new gear of its record in the emptied slots this many game hours later unless kidnapped
    /// (<see cref="Population.NpcRedress"/>); 0: never, as in the game.
    /// </summary>
    public float BossRegearHours => Settings.Server?.BossRegearFor(Players.Mode) ?? 0;
    /// <summary>
    /// The notice a reclaim by eminent domain gives a house's holder, in game hours (<c>--reclaim-notice</c>, Meitou; docs/simulation.md "Eminent
    /// domain"): the server's, else <see cref="Construction.HouseReclaims.DefaultNoticeHours"/>.
    /// </summary>
    public float ReclaimNoticeHours => Settings.Server?.ReclaimNoticeHours ?? Construction.HouseReclaims.DefaultNoticeHours;
    /// <summary>
    /// The server's lost blueprint recovery delay in game days (<c>--blueprint-recovery</c>, Meitou, off by default; docs/game/loot-recovery.md):
    /// <see cref="LootRecovery"/> replaces a lost one-time-loot blueprint this long after its last copy went; 0: never, as in the game.
    /// </summary>
    public float BlueprintRecoveryDays => Settings.Server?.BlueprintRecoveryDays ?? 0;
    /// <summary>
    /// The server's no takeovers (<c>--no-takeovers</c>, Meitou, off by default; docs/simulation.md "No takeovers"): no town changes to one of its
    /// <c>override town</c> versions, whatever the world states say (<see cref="Population.PopulationSystem"/>); a town a save already replaced
    /// stays replaced.
    /// </summary>
    public bool NoTakeovers => Settings.Server?.NoTakeovers == true;

    /// <summary>
    /// The server's fixed NPC relations (Meitou, on by default on a Clans server, <c>--npc-relations-change</c> turns it off; docs/simulation.md
    /// "Fixed NPC relations"): no deed, witnessed crime or dialogue line changes the relation or the war of two factions no human plays
    /// (<see cref="Factions.PlayerRelations"/>). Never in a single player's world or Co-op.
    /// </summary>
    public bool FixedNpcRelations => Settings.Server is { NpcRelationsChange: false } && Players.Mode == PlayerMode.FreeClans;

    /// <summary>
    /// The server's town-peace guard for resident NPCs (Meitou, on by default on a Clans server, <c>--npc-ally-town-fights</c> turns it off;
    /// docs/simulation.md "Resident NPCs stay out of town guard fights"): resident NPCs do not use <c>Protect allies</c> to attack their host
    /// town's non-hostile guards on behalf of an allied player faction. Never in a single player's world or Co-op.
    /// </summary>
    public bool NoNpcAllyTownFights => Settings.Server is { NpcAllyTownFights: false } && Players.Mode == PlayerMode.FreeClans;

    /// <summary>
    /// Whether this character is a registered boss outside player control.
    /// </summary>
    internal bool IsNpcBoss(int target) => Characters.Cold(target) is { IsPlayer: false } && Uniques.IsBoss(Characters.IdOf(target));

    /// <summary>
    /// The server's no boss assassination (<c>--no-boss-assassination</c>, Meitou, off by default; docs/simulation.md "No boss assassination"):
    /// the stealth knock-out and kidnap chances against a boss are 0 (<see cref="Carrying.CarrySystem.BossImmune"/>); off, as in the game.
    /// </summary>
    public bool NoBossAssassination => Settings.Server?.NoBossAssassination == true;
    /// <summary>
    /// Pursuit limits for shops, resident bosses and their guards, refreshed with the population.
    /// </summary>
    internal ResidentLeash ResidentLeash { get; } = new();

    /// <summary>
    /// The server's boss guards factor (<c>--boss-guards</c>, Meitou; docs/simulation.md "Boss guards"): what a living boss's guards at home are
    /// multiplied by (<see cref="Population.BossGuards"/>); 1: as in the game.
    /// </summary>
    public float BossGuardFactor => Settings.Server?.BossGuardFactor ?? 1;
    /// <summary>
    /// The server's boss guard respawn (<c>--boss-guard-respawn</c>, Meitou): the game hours boosted guards stay under their size before they
    /// are made again; 0: never.
    /// </summary>
    public float BossGuardRespawnHours => Settings.Server?.BossGuardRespawnHours ?? 0;
    /// <summary>
    /// Whether the landlord system is on (Meitou, Clans only, on unless the server's <c>--no-landlords</c>; docs/simulation.md "Eminent domain"):
    /// houses of outposts held apart from their outpost (<see cref="Construction.PropertyScope.PlotRefOf"/>), eminent domain
    /// (<see cref="Construction.HouseReclaims"/>) and renting (<see cref="Construction.HouseLeases"/>).
    /// </summary>
    public bool Landlords => Players.Mode == PlayerMode.FreeClans && Settings.Server?.NoLandlords != true;

    /// <summary>
    /// Whether hidden equipment slots only hide gear for the owning faction's own view (<see cref="ServerScaling.LocalHiddenSlots"/>).
    /// </summary>
    public bool LocalHiddenSlots => Settings.Server is { LocalHiddenSlots: true, SharedHiddenSlots: false };

    /// <summary>
    /// Other factions see the full outfit in PvP zones and when hostile.
    /// </summary>
    public bool PvpHiddenSlots => Settings.Server is { LocalHiddenSlots: false, SharedHiddenSlots: false };

    /// <summary>
    /// The server's equipment dye mode (<see cref="ServerScaling.DyeAllGearFor"/>); null outside a server.
    /// </summary>
    public Data.Gameplay.GearDyeMode? ServerDyeAllGear => Settings.Server?.DyeAllGearFor(Players.Mode);

    /// <summary>
    /// The registers of tracked item copies items leaving the world are told to (<see cref="Trading.ItemsGone"/>), made at the first.
    /// </summary>
    internal Trading.ICopyRegister[]? CopyRegisters { get; set; }

    /// <summary>
    /// The server's house cap (Meitou, <c>--max-houses-per-town</c>, Clans only; docs/simulation.md "House cap"): the most houses one human faction
    /// may own or rent in one town (<see cref="Construction.HouseCap"/>); 0 in single player, Co-op, or without a cap.
    /// </summary>
    public int MaxHousesPerTown => Settings.Server is { } server && Players.Mode == PlayerMode.FreeClans ? server.MaxHousesPerTown : 0;

    /// <summary>
    /// The server's <see cref="ServerScaling.InteractionTime"/> (Meitou, <c>--interaction-time</c>): picking and cutting take this multiple of the
    /// game's time (<see cref="Locks.Lockpicking"/>); 1 without a server.
    /// </summary>
    public float InteractionTime => Settings.Server?.InteractionTime ?? 1;

    /// <summary>
    /// The server's knock-out timer cap in seconds of medical time (<see cref="ServerScaling.MaxKoMinutesFor"/>, <c>--max-ko-minutes</c>): 0 in
    /// single player and by default in Co-op (uncapped), 900 s (15 minutes at 1x speed) by default in Clans.
    /// </summary>
    public float MaxKoSeconds => (Settings.Server?.MaxKoMinutesFor(Players.Mode) ?? 0) * 60f;

    /// <summary>
    /// What a BF_BED's healing bonus is multiplied by for a <paramref name="bedroll"/> or a raised bed:
    /// <see cref="Bodies.BodyOptions.BedrollHealRate"/> / <see cref="Bodies.BodyOptions.BedHealRate"/> (Advanced settings "Bedroll healing" /
    /// "Bed healing"; 1 by default).
    /// </summary>
    public float BedHealRate(bool bedroll) =>
        SystemOf<Bodies.BodySystem>()?.Options is { } bodies ? (bedroll ? bodies.BedrollHealRate : bodies.BedHealRate) : 1;

    /// <summary>
    /// The server's PvP zone (<see cref="ServerScaling.PvpZone"/>, Meitou, <c>--pvp-zone</c>, Clans only; docs/simulation.md "PvP zone"); null
    /// without one or outside Clans mode.
    /// </summary>
    public Factions.PvpZone? PvpZone => Players.Mode == PlayerMode.FreeClans ? _pvpZone : null;
    /// <summary>
    /// Meitou's lost blueprint recovery: the copies and sites it tracks, restored under the server's <see cref="BlueprintRecoveryDays"/>
    /// (docs/game/loot-recovery.md).
    /// </summary>
    public Trading.LootRecovery LootRecovery { get; } = new();
    /// <summary>
    /// The clocks of the server's loot respawn for homes (<see cref="LootRespawnHours"/>; docs/simulation.md "Loot respawn").
    /// </summary>
    public Trading.HomeRefill HomeRefill { get; } = new();
    /// <summary>
    /// A shopkeeper at its counter is talked to and traded with from the counter's front (Gameplay settings, Meitou): its talk reach is
    /// <see cref="Dialogue.DialogueSystem.CounterTalkReach"/>; off, the game's reach, so the customer walks round behind the counter
    /// (docs/game/dialogue.md "Player conversation").
    /// </summary>
    public bool CounterTalk { get; set; } = true;
    /// <summary>
    /// A hungry animal of the player's side with Feed Animals on eats a severed limb lying near it when no food is (Gameplay settings, Meitou;
    /// <see cref="Items.FeedSystem.GroundFood"/>): one with a <c>mouth</c> point takes it in its mouth, any other eats it where it lies. Off, only the
    /// limb goal 277 of the Bonedog and Boneyard Wolf races takes limbs, as the game does (docs/game/character-stats.md "Eating").
    /// </summary>
    public bool AnimalsEatLimbs { get; set; } = true;
    /// <summary>
    /// Factions allied with the player (relation 50 or more) do not start fights with characters hired by the player
    /// (Advanced settings, a Faithful / Meitou switch; Faithful: hired characters are judged as members of their own
    /// faction, so allied factions can attack them).
    /// </summary>
    public bool FriendlyFactionsSpareHires { get; set; } = true;
    /// <summary>
    /// Wind and other no-fuel generators cover the load first, and fuel generators only burn fuel for what is left (Advanced settings; off: fuel
    /// burns in proportion to each generator's output, even when wind already covers the demand; <see cref="UserConfig.FuelGeneratorsCoverLoad"/>).
    /// </summary>
    public bool FuelGeneratorsCoverLoad { get; set; } = true;
    /// <summary>
    /// Keep player characters at their group's pace during combat, including retaliation and Attack Move (Advanced settings).
    /// </summary>
    public bool KeepGroupSpeedInCombat { get; set; } = true;

    /// <summary>
    /// Backing field for <see cref="GroupTravel"/>.
    /// </summary>
    Movement.GroupTravel.GroupTravelRules _groupTravel = new();

    /// <summary>
    /// How the player's characters travel together (Fixes settings; docs/game/group-travel.md).
    /// </summary>
    public Movement.GroupTravel.GroupTravelRules GroupTravel
    {
        get => _groupTravel;
        set
        {
            _groupTravel = value;
            value.ApplyTo(this);
        }
    }

    /// <summary>
    /// The dead ends the player's groups have found (<see cref="Movement.GroupTravel.GroupTravelRules.RemembersDeadEnds"/>), kept in the save.
    /// </summary>
    internal Movement.GroupTravel.DeadEnds DeadEnds { get; } = new();

    /// <summary>
    /// The player's pick-ups and right-click takes out of loot, containers and storage go into the character's backpack first, then its slots and
    /// grid (Controls settings, off by default as in the game, where only an open bag window does that).
    /// </summary>
    public bool TakeIntoBackpack { get; set; }
    /// <summary>
    /// An item dragged out of a non-player character's open loot window onto the ground drops there, as a take from that character (Advanced
    /// settings, Meitou, on by default); off, it goes back, as in the game (docs/game/ui-screens.md "Over no window").
    /// </summary>
    public bool DropFromLoot { get; set; } = true;

    /// <summary>
    /// Players may turn a held item or a grid item in place (Advanced → Item rotation, off by default). Existing items keep their orientation.
    /// </summary>
    public bool RotateItems { get; set; }

    /// <summary>
    /// A player's worker taking a machine's output, a bench's finished items or a loose stack to a storage carries as many as the storage has room
    /// for beside the loads others are bringing it (<see cref="Production.HaulClaims"/>), so it is not left with units that do not fit (Advanced
    /// settings, Meitou, on by default; <see cref="Production.ProductionSystem"/>'s storage load); off, 5 per trip, as the game does
    /// (docs/game/buildings-production.md "NPC town machines").
    /// </summary>
    public bool FullHaulLoads { get; set; } = true;
    /// <summary>
    /// A player's operator at a full mine, farm or machine whose output no storage takes carries it in its own inventory and works on until that is
    /// full (Advanced settings, Meitou, on by default there; <see cref="Production.ProductionSystem"/>'s unstored take); off, it stands idle at the
    /// full machine, as the game does (#2428, docs/game/buildings-production.md "Hauling"), and always at another faction's machine whose goods are
    /// stolen when taken by hand. On, an operator with a "Hauling to" job for a storage or machine that takes the output, but is full, leaves the
    /// output where it is, at a crafting bench too. A world starts with the game's rule until the host sets the switch from the settings.
    /// </summary>
    public bool CarryUnstoredOutput { get; set; }
    /// <summary>
    /// The build menu offers the copper drills Meitou adds once the Ore Drill research is done, and they can be placed (Advanced settings, Meitou,
    /// on by default; <see cref="Construction.ResearchState.Offered"/>); off, they are not offered, as in the game. Drills already built keep
    /// working, and drills a data mod defines are offered either way (docs/game/buildings-production.md "Copper drills").
    /// </summary>
    public bool CopperDrills { get; set; } = true;
    /// <summary>
    /// The build menu offers the stock town buildings Meitou adds (the swamp towns' buildings, the Lagoon houses, the Metal Wallhouse and Warehouse,
    /// storage, lights, cages and tier V walls) once their research is done, and they can be placed (Advanced settings, off by default;
    /// <see cref="Construction.ResearchState.Offered(bool, bool)"/>); off, they are not offered, as in the game. Those already built stay
    /// (docs/game/buildings-production.md "Stock town buildings").
    /// </summary>
    public bool StockBuildings { get; set; }
    /// <summary>
    /// Adds the Traders Backpack Large (<see cref="Items.VendorTables.TradersBackpackLargeId"/>) to vendor lists that already stock the Large
    /// Backpack (<see cref="Items.VendorTables.LargeBackpackId"/>), at the same weight (Advanced settings, off by default; docs/optional-fixes.md).
    /// Off keeps vanilla vendor lists unchanged.
    /// </summary>
    public bool TraderBackpacksInShops
    {
        get => VendorTables.TraderBackpacks;
        set => VendorTables.TraderBackpacks = value;
    }
    /// <summary>
    /// The player: seat 0 of <see cref="Players"/> and its faction (money, selection).
    /// </summary>
    public PlayerState Player { get; } = new();

    /// <summary>
    /// Every human player's seat and faction (docs/simulation.md "Players"); seat 0 is <see cref="Player"/>.
    /// </summary>
    public PlayerRoster Players { get; }

    /// <summary>
    /// Whether the world is a multiplayer session: a dedicated server's, or one with more than one seat.
    /// </summary>
    internal bool IsMultiplayer => Settings.Server is not null || Players.Seats.Count > 1;

    /// <summary>
    /// The characters <paramref name="command"/> orders: the ones it names (<paramref name="named"/>), else the selection of the seat that gave it
    /// (<see cref="PlayerRoster.Ordered"/>). In the inputs phase.
    /// </summary>
    public IReadOnlyList<CharacterId> Ordered(SimCommand command, IReadOnlyList<CharacterId> named) => Players.Ordered(Characters, command, named);
    /// <summary>
    /// Doors, lockable containers, cages and beds of the registered towns, with their occupants (docs/simulation.md "Cages, beds and locks").
    /// </summary>
    public Locks.FixtureRegistry Fixtures { get; } = new();

    /// <summary>
    /// The code mods' modifiers on races and characters (docs/modding.md "Modifiers"), made on first use; empty in a new or loaded world.
    /// </summary>
    public Bodies.ModifierTable Modifiers => _modifiers ??= new(this);

    /// <summary>
    /// The modifier table once made (<see cref="Modifiers"/>).
    /// </summary>
    Bodies.ModifierTable? _modifiers;
    /// <summary>
    /// The squads' goal list across ticks (<see cref="GoalClaims"/>).
    /// </summary>
    public GoalClaims Claims { get; } = new();
    /// <summary>
    /// The systems observing items used up (<see cref="Items.IItemUseObserver"/>).
    /// </summary>
    internal Items.ItemUseObservers ItemUseObservers { get; } = new();
    /// <summary>
    /// The systems hearing of goods taken (<see cref="Crime.IGoodsTakenObserver"/>).
    /// </summary>
    internal Crime.GoodsTakenObservers GoodsTakenObservers { get; } = new();
    /// <summary>
    /// The systems that hear of towns changing version (<see cref="Population.ITownSwitchObserver"/>).
    /// </summary>
    internal Population.TownSwitchObservers TownSwitchObservers { get; } = new();
    /// <summary>
    /// The systems that hear of town buildings damaged and ruined (<see cref="Locks.ITownBuildingObserver"/>).
    /// </summary>
    internal Locks.TownBuildingObservers TownBuildingObservers { get; } = new();
    /// <summary>
    /// The systems hearing how raids on player towns ended (<see cref="Population.IRaidObserver"/>).
    /// </summary>
    internal RaidObservers RaidObservers { get; } = new();
    /// <summary>
    /// The systems filtering hits before they land (<see cref="Combat.ICombatHitFilter"/>).
    /// </summary>
    internal Combat.CombatHitFilters CombatHitFilters { get; } = new();
    /// <summary>
    /// The systems replacing inventory arranges (<see cref="Items.IInventoryArrangeFilter"/>).
    /// </summary>
    internal Items.InventoryArrangeFilters ArrangeFilters { get; } = new();
    /// <summary>
    /// The systems adjusting trade prices (<see cref="Trading.ITradePriceFilter"/>).
    /// </summary>
    internal Trading.TradePriceFilters TradePriceFilters { get; } = new();
    /// <summary>
    /// The systems changing stock fills (<see cref="Trading.IStockFillFilter"/>).
    /// </summary>
    internal Trading.StockFillFilters StockFillFilters { get; } = new();
    /// <summary>
    /// The systems hearing of completed deals (<see cref="Trading.ITradeObserver"/>).
    /// </summary>
    internal Trading.TradeObservers TradeObservers { get; } = new();
    /// <summary>
    /// The systems asked about attack and block play rates (<see cref="Combat.ICombatSpeedFilter"/>).
    /// </summary>
    internal Combat.CombatSpeedFilters CombatSpeedFilters { get; } = new();
    /// <summary>
    /// The systems asked about worn armour pieces as a hit is about to go through them (<see cref="Combat.IArmourFilter"/>).
    /// </summary>
    internal Combat.ArmourFilters ArmourFilters { get; } = new();
    /// <summary>
    /// The systems hearing of blocked and dodged melee blows (<see cref="Combat.ICombatDefenceObserver"/>).
    /// </summary>
    internal Combat.CombatDefenceObservers CombatDefenceObservers { get; } = new();
    /// <summary>
    /// The systems asked about a storage the game picks for a character: filters and priority systems (<see cref="Items.IStorageFilter"/>,
    /// <see cref="Items.IStoragePriority"/>).
    /// </summary>
    internal Items.StorageHooks StorageHooks { get; } = new();
    /// <summary>
    /// The systems hearing of in-place ground item moves (<see cref="Items.IGroundItemMoveObserver"/>).
    /// </summary>
    internal Items.GroundItemMoveObservers GroundItemMoveObservers { get; } = new();

    /// <summary>
    /// The systems observing changed faction relations (<see cref="IRelationChangeObserver"/>).
    /// </summary>
    internal RelationObservers RelationObservers { get; } = new();
    /// <summary>
    /// The systems told of deaths (<see cref="Bodies.ICharacterDeathObserver"/>).
    /// </summary>
    internal Bodies.DeathObservers DeathObservers { get; } = new();
    /// <summary>
    /// The systems told of the platoons' changes (<see cref="IPlatoonObserver"/>).
    /// </summary>
    internal PlatoonObservers PlatoonObservers { get; } = new();
    /// <summary>
    /// The systems asked whether two platoons fight off screen (<see cref="Population.IOffscreenFightRule"/>).
    /// </summary>
    internal Population.OffscreenFightRules OffscreenFightRules { get; } = new();
    /// <summary>
    /// The systems customizing fresh character spawns (<see cref="Population.ISpawnCustomizer"/>).
    /// </summary>
    internal Population.SpawnCustomizers SpawnCustomizers { get; } = new();
    /// <summary>
    /// The systems notified serially when fresh characters finish spawn assembly (<see cref="Population.ICharacterSpawnObserver"/>).
    /// </summary>
    internal Population.CharacterSpawnObservers SpawnObservers { get; } = new();
    /// <summary>
    /// The systems filtering experience gains (<see cref="Bodies.IExperienceFilter"/>).
    /// </summary>
    internal Bodies.ExperienceFilters ExperienceFilters { get; } = new();
    /// <summary>
    /// The systems told of crimes (<see cref="Crime.ICrimeObserver"/>).
    /// </summary>
    internal Crime.CrimeObservers CrimeObservers { get; } = new();

    /// <summary>
    /// The systems told of native bounty payments (<see cref="Crime.IBountyPaymentObserver"/>).
    /// </summary>
    internal Crime.BountyPaymentObservers BountyPaymentObservers { get; } = new();
    /// <summary>
    /// The systems asked about the rates of characters' needs (<see cref="Bodies.INeedRateFilter"/>).
    /// </summary>
    internal Bodies.NeedRateFilters NeedRateFilters { get; } = new();
    /// <summary>
    /// The systems told of health changes (<see cref="Bodies.IHealthChangeObserver"/>).
    /// </summary>
    internal Bodies.HealthObservers HealthObservers { get; } = new();
    /// <summary>
    /// The systems told of character lifecycle, state and status effect changes.
    /// </summary>
    internal CharacterStateObservers StateObservers { get; } = new();
    /// <summary>
    /// The systems observing or intercepting player dialogue choices (<see cref="Dialogue.IDialogueChoiceObserver"/>,
    /// <see cref="Dialogue.IDialogueChoiceFilter"/>).
    /// </summary>
    internal Dialogue.DialogueChoiceObservers DialogueChoiceObservers { get; } = new();
    /// <summary>
    /// The systems asked before a character or body is taken out of the world (<see cref="Bodies.IRemovalVeto"/>).
    /// </summary>
    internal Bodies.RemovalVetoes RemovalVetoes { get; } = new();
    /// <summary>
    /// The systems told of items the world makes (<see cref="Items.IItemCreatedObserver"/>).
    /// </summary>
    internal Items.ItemCreatedObservers ItemCreatedObservers { get; } = new();
    /// <summary>
    /// The systems asked which carried items the automatic carry-off leaves with their carrier (<see cref="Items.IDitchItemFilter"/>).
    /// </summary>
    internal Items.DitchItemFilters DitchItemFilters { get; } = new();
    /// <summary>
    /// The systems asked whether a fighter may take on a target (<see cref="Combat.ICombatEngageFilter"/>).
    /// </summary>
    internal Combat.CombatEngageFilters CombatEngageFilters { get; } = new();
    /// <summary>
    /// The systems told when coalitions change (<see cref="Factions.ICoalitionObserver"/>).
    /// </summary>
    internal Factions.CoalitionObservers CoalitionObservers { get; } = new();
    /// <summary>
    /// The systems told when active wars change (<see cref="Factions.IWarObserver"/>).
    /// </summary>
    internal Factions.WarObservers WarObservers { get; } = new();

    /// <summary>
    /// Notifies registered <see cref="Factions.ICoalitionObserver"/> hooks.
    /// </summary>
    internal void NotifyCoalitionChanged()
    {
        if (CoalitionObservers.Active) CoalitionObservers.Notify(this);
    }

    /// <summary>
    /// Notifies registered <see cref="Factions.IWarObserver"/> hooks.
    /// </summary>
    internal void NotifyWarChanged()
    {
        if (WarObservers.Active) WarObservers.Notify(this);
    }
    /// <summary>
    /// The systems asked about a hit's reaction (<see cref="Combat.IBlowReactionFilter"/>).
    /// </summary>
    internal Combat.BlowReactionFilters BlowReactionFilters { get; } = new();
    /// <summary>
    /// The systems asked about a defender's choice of defence (<see cref="Combat.ICombatDefenceFilter"/>).
    /// </summary>
    internal Combat.CombatDefenceFilters CombatDefenceFilters { get; } = new();
    /// <summary>
    /// The systems asked about the scores of target choice candidates (<see cref="Combat.ITargetScoreFilter"/>).
    /// </summary>
    internal Combat.TargetScoreFilters TargetScoreFilters { get; } = new();
    /// <summary>
    /// The systems asked about the beds the bed search weighs (<see cref="Locks.IBedFilter"/>).
    /// </summary>
    internal Locks.BedFilters BedFilters { get; } = new();
    /// <summary>
    /// The systems asked whether a player's animal stays in its bed (<see cref="Locks.IBedRestFilter"/>).
    /// </summary>
    internal Locks.BedRestFilters BedRestFilters { get; } = new();
    /// <summary>
    /// The systems asked how the player's characters may handle another character's inventory (<see cref="Carrying.IInventoryAccessFilter"/>).
    /// </summary>
    internal Carrying.InventoryAccessFilters InventoryAccessFilters { get; } = new();

    /// <summary>
    /// The container sources asked about moves in and out of the sections of mods' containers (<see cref="Items.IContainerSource.Refuses"/>).
    /// </summary>
    internal Items.ContainerSectionRules ContainerSectionRules { get; } = new();
    /// <summary>
    /// The systems asked to score the AI's job candidates (<see cref="Ai.IJobScoreFilter"/>).
    /// </summary>
    internal Ai.JobScoreFilters JobScoreFilters { get; } = new();
    /// <summary>
    /// The systems asked about the body parts' maximum health (<see cref="Bodies.IPartMaxFilter"/>).
    /// </summary>
    internal Bodies.PartMaxFilters PartMaxFilters { get; } = new();
    /// <summary>
    /// The systems asked whether production of an item at a machine is paused (<see cref="Production.IProductionHold"/>).
    /// </summary>
    internal Production.ProductionHoldHooks ProductionHolds { get; } = new();
    /// <summary>
    /// Autonomous furniture permissions and explicit seating reservations.
    /// </summary>
    internal Ai.IdleSeatPolicy IdleSeats { get; } = new();
    /// <summary>
    /// Code mods' shared furniture rules, composable policies (<see cref="Production.IFurniturePolicy"/>), and unified node reservations across
    /// machines, training dummies, seats, and beds.
    /// </summary>
    public Production.FurnitureRegistry Furniture { get; } = new();
    /// <summary>
    /// The camera the host last passed (<see cref="CameraViewCommand"/>); null: none, nothing is tested against a screen.
    /// </summary>
    public CameraViewCommand? View { get; internal set; }
    /// <summary>
    /// The remote seats' views on a server, read at each tick's schedule (<see cref="Player.SeatEyes"/>): they count for the far cadence and the
    /// in-view flag as the host's camera does.
    /// </summary>
    internal Player.SeatEyes SeatEyes { get; } = new();

    /// <summary>
    /// The systems that publish their work into the squads' goal list (<see cref="IGoalSource"/>).
    /// </summary>
    internal GoalSources GoalSources { get; } = new();
    /// <summary>
    /// The characters' places and light levels for the sight tests (docs/game/perception.md "Sight"), worked out each tick.
    /// </summary>
    public SightMap Sight { get; } = new();
    /// <summary>
    /// The unique (story) characters made, dead or captured (docs/game/factions-squads-towns.md "Unique characters").
    /// </summary>
    public UniqueCharacters Uniques { get; } = new();
    /// <summary>
    /// BFrizz's Extra Extensions variables, as lines and the save set them (docs/game/dialogue.md "Variables").
    /// </summary>
    public WorldVariables Variables { get; } = new();
    /// <summary>
    /// The characters' lasting ids, which code mods key their data per character by (docs/modding.md "Character ids").
    /// </summary>
    public LastingIds LastingIds { get; }
    /// <summary>
    /// The code mods' tags on characters, one per mod, kept by lasting id (docs/modding.md "Character tags").
    /// </summary>
    public CharacterTags CharacterTags { get; }
    /// <summary>
    /// The code mods' per-character fields in the vanilla save (docs/modding.md "Character save fields").
    /// </summary>
    public Saving.CharacterSaveFields SaveFields { get; }
    /// <summary>
    /// The terrain patches in force (docs/game/terrain-patches.md), set by <see cref="Ground.SetTerrainPatch"/> and kept with the save.
    /// </summary>
    public Ground.WorldTerrain Terrain { get; } = new();
    /// <summary>
    /// The map patches in force (docs/game/map-patches.md): ground paint, biomes and areas, set by <see cref="Ground.SetMapPatch"/> and kept with the
    /// save.
    /// </summary>
    public Ground.WorldMaps Maps { get; } = new();
    /// <summary>
    /// The map feature zone overrides in force (level editor Terrain Features, docs/game/level-editor.md), set by
    /// <see cref="Ground.DebugSetMapFeatureZones"/> and kept with the save.
    /// </summary>
    public Ground.WorldMapFeatures MapFeatures { get; } = new();
    /// <summary>
    /// The placed fog volume overrides in force (level editor Terrain Fog, docs/game/level-editor.md), set by
    /// <see cref="Ground.DebugSetFogVolumes"/> and kept with the save.
    /// </summary>
    public Ground.WorldFogVolumes FogVolumes { get; } = new();
    /// <summary>
    /// The values code mods set on their world states (docs/modding.md "World states"), to read; null until the first, so a world without one is the
    /// game's. Values are set only through the claimed <see cref="ModWorldState"/> handles.
    /// </summary>
    public ModWorldStates? ModStatesOrNull { get; private set; }
    /// <summary>
    /// The code mods' world state values, made on first use (<see cref="ModWorldState.Set"/>).
    /// </summary>
    internal ModWorldStates ModStates => ModStatesOrNull ??= new();
    /// <summary>
    /// The player-built buildings and construction sites, in creation order (docs/simulation.md "Buildings").
    /// </summary>
    public Construction.BuildingRegistry Buildings { get; } = new();
    /// <summary>
    /// Global multiplayer market for player-owned town houses (<see cref="Construction.HouseMarket"/>).
    /// </summary>
    public Construction.HouseMarket HouseMarket { get; } = new();

    /// <summary>
    /// Clans public works and badge rentals.
    /// </summary>
    internal Progression.ClanProjects Projects { get; } = new();

    /// <summary>
    /// The counters in building order for the shop listings and signs.
    /// </summary>
    internal Trading.ShopCounterSites ShopCounters { get; } = new();

    /// <summary>
    /// The player shops published to every viewer (<see cref="Trading.PlayerShopListings"/>).
    /// </summary>
    internal Trading.PlayerShopListings ShopListings { get; } = new();

    /// <summary>
    /// The shop buildings' sign spots and signs published to every viewer (<see cref="Trading.ShopSigns"/>).
    /// </summary>
    internal Trading.ShopSigns ShopSignList { get; } = new();

    /// <summary>
    /// The spaces the mods' carriers make (Meitou's, docs/modding.md "Carriers"): their floors and the lanes they sweep.
    /// </summary>
    public Carriers.CarrierSpaces CarrierSpaces { get; } = new();
    /// <summary>
    /// The buildings the loaded nests stood up round themselves (docs/game/factions-squads-towns.md "Nest furniture"); not saved.
    /// </summary>
    public NestBuildings NestBuildings { get; } = new();
    /// <summary>
    /// Loose items lying in the world, so far the severed limbs combat drops (docs/simulation.md "Ground items").
    /// </summary>
    public Items.GroundItems GroundItems { get; } = new();
    /// <summary>
    /// The session's vendor list tables, which shop fills, item slots, camp loot and pack loads draw from (<see cref="Items.VendorTables"/>).
    /// </summary>
    public Items.VendorTables VendorTables { get; } = new();
    /// <summary>
    /// The loose-item slots of the towns' interiors (docs/simulation.md "Ground items"); hashed once a town with any registered.
    /// </summary>
    public Items.ItemSlots ItemSlots { get; } = new();
    /// <summary>
    /// The writer of the houses' interiors into a save, with the entry ids it gave this session (<see cref="Saving.InteriorSave"/>). Only read by
    /// saves, so not hashed.
    /// </summary>
    public Saving.InteriorSave Interiors { get; } = new();
    /// <summary>
    /// Every zone the population has had active in this world (docs/formats/save.md "Zone files": the original writes a file for each zone it
    /// loaded): a save writes a zone file for each that its loaded save has none of. Only read by saves, so not hashed.
    /// </summary>
    public HashSet<Meitou.Data.World.ZoneCoordinate> VisitedZones { get; } = [];
    /// <summary>
    /// The zones the loaded save has a non-imported file of: the original's zones not loaded fresh (<c>ZoneMapContent::newGameFirstTimeLoaded</c> clear), where a
    /// nest lays no items.
    /// </summary>
    public HashSet<Meitou.Data.World.ZoneCoordinate> SavedZones { get; } = [];
    /// <summary>
    /// The zones active as of the population's last look, which are the loaded zones (null before one, so no zone is judged inactive): squads, loose
    /// items and the navmesh are kept there. The collection is the population's own and swapped by it: read within a tick only. Not hashed.
    /// </summary>
    public IReadOnlyCollection<Meitou.Data.World.ZoneCoordinate>? ActiveZones { get; set; }
    /// <summary>
    /// The zones the original has loaded as of the population's last look (<see cref="PopulationSystem"/>: the camera's block and the player's box;
    /// docs/game/character-stats.md "Corpses"; null before one): a character in a zone not in it is inactive (<see cref="CharacterHot.Dormant"/>).
    /// Not hashed.
    /// </summary>
    public IReadOnlyCollection<Meitou.Data.World.ZoneCoordinate>? LoadedZones { get; set; }
    /// <summary>
    /// The zones asked for as of the population's last look, loaded or still loading (<see cref="PopulationSystem.ActiveZones"/>; null before one):
    /// a corpse in a zone not in it has left the world and is removed (<see cref="BodySystem"/>, "corpse unloaded"). The collection is the
    /// population's own and swapped by it: read within a tick only. Not hashed.
    /// </summary>
    public IReadOnlyCollection<Meitou.Data.World.ZoneCoordinate>? RequestedZones { get; set; }
    /// <summary>
    /// The first human faction's research: finished, queued, paid (docs/simulation.md "Production"); hashed once it changed in play. Each human
    /// faction has its own (<see cref="PlayerFaction.Research"/>); this is the one a single player's game has.
    /// </summary>
    public Construction.ResearchState Research => Players.Factions[0].Research;
    /// <summary>
    /// The machines of the player's complete buildings: recipe slots, storage, farms (docs/simulation.md "Production").
    /// </summary>
    public Production.MachineRegistry Machines { get; } = new();
    /// <summary>
    /// The systems in tick order.
    /// </summary>
    public IReadOnlyList<ITickSystem> Systems => _systems;

    /// <summary>
    /// The mod-made systems and the ones stopped after a fault (<see cref="ModSystemFaults"/>).
    /// </summary>
    internal ModSystemFaults ModFaults { get; } = new();

    /// <summary>
    /// The next notice for the player about a mod's system that stopped after a fault, if any (docs/modding.md "Tick systems"); each is given
    /// once.
    /// </summary>
    public bool TryTakeModFaultNotice(out string notice) => ModFaults.TryTakeNotice(out notice);

    /// <summary>
    /// A server's collector of the events the host would drain from the queues (<see cref="Sounds"/>, <see cref="BloodMarks"/>, the messages...),
    /// which it stamps with their tick for the replicas (docs/replication.md "World events"); null (the default) in a single player's world, which
    /// it leaves unchanged. Not saved or hashed.
    /// </summary>
    public Replication.WorldEventCollector? EventCollector { get; set; }

    /// <summary>
    /// The number of ticks run; during a tick, the number of the tick being run.
    /// </summary>
    public long Tick { get; private set; }

    /// <summary>
    /// The game time run so far in steps of the configured length (<see cref="WorldSettings.TickSeconds"/>): a Slowshift tick counts as two or three.
    /// Ages and deadlines of game hours are kept in it, so that a change of <see cref="TickSeconds"/> leaves them alone; <see cref="Tick"/> while
    /// the length never changed.
    /// </summary>
    public long ClockTick { get; private set; }

    /// <summary>
    /// How far one tick moves <see cref="ClockTick"/>.
    /// </summary>
    internal int ClockStep { get; private set; } = 1;

    /// <summary>
    /// Begins a short burst on the worker pool so helpers stay warm across closely spaced parallel stages (such as send capture).
    /// </summary>
    internal void BeginWorkerBurst() => _pool.BeginBurst();

    /// <summary>
    /// Ends a worker pool burst started by <see cref="BeginWorkerBurst"/>.
    /// </summary>
    internal void EndWorkerBurst() => _pool.EndBurst();

    /// <summary>
    /// Runs <paramref name="body"/> for 0..<paramref name="count"/>-1 on the worker pool and waits, in a serial phase (a slow-world pass over
    /// independent items: each call may change only its own item). The result must not depend on the order the items run in.
    /// </summary>
    internal void ParallelFor(int count, Action<int> body) => _pool.ForEach(count, body);

    /// <summary>
    /// <see cref="ParallelFor(int, Action{int})"/> for a pass that pays for the hand-off to the workers only from <paramref name="parallelFrom"/>
    /// jobs: fewer run on the calling thread, in order (a small world's pass costs less than waking the workers).
    /// </summary>
    internal void ParallelFor(int count, int parallelFrom, Action<int> body)
    {
        if (count >= parallelFrom)
        {
            ParallelFor(count, body);
            return;
        }

        for (int i = 0; i < count; i++) body(i);
    }

    /// <summary>
    /// The jobs from which a pass over the slots is worth handing to the workers (<see cref="ParallelFor(int, int, Action{int})"/>): about 4,000
    /// characters, whatever the job's size.
    /// </summary>
    internal const int ParallelFromJobs = 8;

    /// <summary>
    /// Whether <paramref name="who"/> may use <paramref name="storage"/> for <paramref name="record"/> (null: not one item, such as any food): the
    /// storage filters allow it and no priority system forbids it; true without either. Thread-safe, for the game's own storage searches.
    /// </summary>
    internal bool StorageAllows(CharacterCold who, string storage, Items.StorageUse use, string? record) =>
        StorageRank(who.Id, storage, use, record) != Items.StoragePriority.Forbidden;

    /// <summary>
    /// How much <paramref name="who"/> prefers <paramref name="storage"/> for <paramref name="record"/> (null: not one item) when the game picks a
    /// storage for it: <see cref="Items.StoragePriority.Forbidden"/> when a storage filter refuses it (<see cref="Items.IStorageFilter"/>) or the
    /// storage's own setting or a priority system forbids it; else the storage's own setting on its panel (<see cref="Production.Machine.PutPriority"/>,
    /// <see cref="Production.Machine.TakePriority"/>) unless Normal, then the priority systems' answer (<see cref="Items.IStoragePriority"/>), Normal
    /// without one. Thread-safe;
    /// a mod ranks its own storage picks with it as the game's searches do (docs/modding.md "Storage priority").
    /// </summary>
    public Items.StoragePriority StorageRank(CharacterId who, string storage, Items.StorageUse use, string? record)
    {
        if (Offline.FrozenSite(this, storage)) return Items.StoragePriority.Forbidden;
        if (!StorageHooks.Allows(this, who, storage, use, record)) return Items.StoragePriority.Forbidden;

        var own = OwnStorageLevels && Machines.Find(storage) is { } m ? m.PriorityFor(use) : Items.StoragePriority.Normal;
        if (own == Items.StoragePriority.Forbidden) return own;

        var modded = StorageHooks.Of(this, who, storage, use, record);
        return modded == Items.StoragePriority.Forbidden || own == Items.StoragePriority.Normal ? modded : own;
    }

    /// <summary>
    /// <see cref="StorageRank(CharacterId, string, Items.StorageUse, string?)"/> for a character's cold record, the game's own searches' form.
    /// </summary>
    internal Items.StoragePriority StorageRank(CharacterCold who, string storage, Items.StorageUse use, string? record) =>
        StorageRank(who.Id, storage, use, record);

    /// <summary>
    /// Whether a storage farther than the best a search has found could still outrank it: a priority system is registered or a storage has a
    /// priority of its own, and the best is below <see cref="Items.StoragePriority.Critical"/>. Without either a search keeps the original's
    /// nearest-first shortcuts.
    /// </summary>
    internal bool StorageMayOutrank(Items.StoragePriority best) =>
        (StorageHooks.Ranks || OwnStorageLevels) && best < Items.StoragePriority.Critical;

    /// <summary>
    /// Whether the storages' own put and take levels rank the searches: the host allows them and some storage has one.
    /// </summary>
    bool OwnStorageLevels => StorageLevelsApply && Machines.AnyStoragePriority;

    /// <summary>
    /// Meitou: whether the storages' own put and take levels (<see cref="Production.Machine.PutPriority"/>, <see cref="Production.Machine.TakePriority"/>)
    /// count; the game sets it from the UI mode (Meitou: yes, Faithful: no, the levels kept but ignored), true headless. Mods' priority systems
    /// count either way. An input like <see cref="Daytime"/>: not hashed, not saved.
    /// </summary>
    public bool StorageLevelsApply { get; set; } = true;

    /// <summary>
    /// Game seconds per game hour (docs/game/game-loop.md "The clock", Verified; the engine's <c>GameClock</c> has the same).
    /// </summary>
    public const double SecondsPerGameHour = 1200.0 / 11;
    /// <summary>
    /// The game hours (day x 24 + time of day): the AI's hour windows read it. It advances by one tick of game time each tick; a host with a clock
    /// sets it from the clock before each tick (the clock can be set). An input like the commands, so not part of the state hash.
    /// </summary>
    public double GameHours { get; set; }
    /// <summary>
    /// Daytime (sunrise &lt; hour &lt; sunset, <c>FUN_14066cb20</c>): a host with a clock sets it with <see cref="GameHours"/>; false (night) without
    /// one. An input, not hashed. Light buildings outdoors work only at night (docs/game/ui-screens.md "Selected building", slot 164).
    /// </summary>
    public bool Daytime { get; set; }
    /// <summary>
    /// What the host's clocks do besides the hours above: the speed, the pause, the loading hold and the speed buttons (<see cref="WorldSnapshot.Clock"/>
    /// shows them). A host with a clock sets it before each tick and while paused; null without one (running at 1x). An input like
    /// <see cref="GameHours"/>: not hashed, not saved.
    /// </summary>
    public Session.ClockMode? ClockMode { get; set; }
    /// <summary>
    /// The mods' navmesh shapes the host keeps (<see cref="WorldSnapshot.NavShapes"/> shows them); null: none. Set by the host with the mod registry.
    /// </summary>
    public Publishing.INavShapeSource? NavShapes { get; set; }
    /// <summary>
    /// How many times faster than real time the host runs ticks (the game speed 1, 2 or 5; 1 without a clock). The ragdoll physics steps in real
    /// time, not game time (<see cref="Ragdolls.RagdollPhysics.StepOf"/>), so a ragdoll's outcome depends on it, as in the original; headless runs
    /// and the goldens stay at 1. An input like <see cref="GameHours"/>: not hashed, not saved.
    /// </summary>
    public float PhysicsSpeed { get; set; } = 1;
    /// <summary>
    /// Whether the host's loading screen covers this tick (a new world's first tick, before the screen lifts): towns loaded now keep their TOWN, as
    /// the original checks no override while its ZoneManager +8 byte is set (docs/game/factions-squads-towns.md "Town overrides"). False for a
    /// world without a host. An input like <see cref="GameHours"/>: not hashed, not saved.
    /// </summary>
    public bool LoadingScreen { get; set; }
    /// <summary>
    /// Meitou (<b>engine choice</b>, docs/simulation.md "Speed steps"): how many ticks make one tick of real time at the host's speed: 1 at 1x (and
    /// headless), 2 at 2x, 5 at 5x. The periodic looks (<see cref="Every"/>) and the body step stretch by it, so they cost per real second what they
    /// do at 1x.
    /// </summary>
    public int SpeedSteps => PhysicsSpeed >= 1.5f ? (int)MathF.Round(PhysicsSpeed) : 1;
    /// <summary>
    /// A look's period of <paramref name="ticks"/> stretched by <see cref="SpeedSteps"/> (at least 1).
    /// </summary>
    public int Every(int ticks) => Math.Max(1, ticks) * SpeedSteps;
    /// <summary>
    /// Meitou (<b>engine choice</b>, docs/simulation.md "Speed steps"): whether this tick ends one of the original's frames at the host's speed, the
    /// last of each <see cref="SpeedSteps"/> ticks (every tick at 1x). The update budgets run on it (<see cref="Bodies.MedicalTimeBudget"/>), and a
    /// gain the original pays once a frame pays on it (<see cref="FrameSeconds"/>).
    /// </summary>
    public bool FrameTick => Beat(SpeedSteps, SpeedSteps - 1);
    /// <summary>
    /// The time a gain the original pays once a frame, over the frame's time x speed, covers this tick: <paramref name="dt"/> x
    /// <see cref="SpeedSteps"/> on a <see cref="FrameTick"/>, 0 on the other ticks (a gain of 0 changes nothing and asks no mod's filter); a step
    /// that already covers several ticks (the far cadence, an NPC's body step at speed) pays its own time. So one gain is the original's at 30 fps
    /// at every speed, and a high stat stops where it stops there (docs/game/character-stats.md "XP below a float step"). The one way to time a
    /// continuous XP gain; never hand a tick's <c>dt</c> to the XP entries directly.
    /// </summary>
    public float FrameSeconds(float dt) => SpeedSteps == 1 || dt > TickSeconds ? dt : FrameTick ? dt * SpeedSteps : 0;
    /// <summary>
    /// Where the player's camera is (null without one: headless runs, tests). For looks only: the ragdoll system dangles a collapsed limb near it
    /// (<see cref="Ragdolls.RagdollSystem.LimbReach"/>). An input like <see cref="GameHours"/>: not hashed, not saved.
    /// </summary>
    public System.Numerics.Vector3? ViewPosition { get; set; }
    /// <summary>
    /// Game seconds a standing building's interior stays open after the last player character leaves it (<c>BuildingInterior +0x28</c> reset to
    /// 10.0 in <c>FUN_1407f7230</c>, counted down by game time in <c>FUN_14054a790</c> and closed below 0 in <c>FUN_14054b690</c>).
    /// </summary>
    public const double InteriorKeepOpenSeconds = 10;
    /// <summary>
    /// The town buildings whose interior the player sees (by <see cref="Data.World.TownBuilding.Key"/>: one holding a player character, or left by
    /// one within the keep-open time); a character inside another says no line for most events (<see cref="Dialogue.DialogueSystem"/>). Null without
    /// a view (headless runs, tests): no such gate. An input like <see cref="ViewPosition"/>: not hashed, not saved.
    /// </summary>
    public IReadOnlySet<string>? ShownInteriors { get; set; }

    /// <summary>
    /// Whether some player's interior view is known: the host's own (<see cref="ShownInteriors"/>) or, on a server, a present seat's.
    /// </summary>
    internal bool HasInteriorView => ShownInteriors is not null || Settings.Server is not null && RemoteInteriorViews().Any();

    /// <summary>
    /// Whether the interior of the building <paramref name="building"/> (a town building's key) is shown to no player (see <see cref="HasInteriorView"/>).
    /// </summary>
    internal bool InteriorUnseen(string building)
    {
        if (ShownInteriors is { } own && own.Contains(building)) return false;

        return Settings.Server is null || !RemoteInteriorViews().Any(shown => shown.Contains(building));
    }

    /// <summary>
    /// The interior views of the seats a remote client plays and that are present (a server's players send theirs).
    /// </summary>
    IEnumerable<IReadOnlySet<string>> RemoteInteriorViews() =>
        Players.Seats.Where(s => s.Id > 0 && !s.Away).Select(s => s.ShownInteriors).OfType<IReadOnlySet<string>>();

    /// <summary>
    /// Formation drag for a squad of <paramref name="faction"/> (<see cref="FormationDrag"/>): the host's setting, and on a server also each present
    /// remote seat's of that faction.
    /// </summary>
    internal bool FormationDragFor(int faction) => SeatChoice(faction, FormationDrag, static s => s.FormationDrag);

    /// <summary>
    /// Advanced squad formations for a squad of <paramref name="faction"/> (<see cref="SquadFormations"/>), chosen as <see cref="FormationDragFor"/> is.
    /// </summary>
    internal bool SquadFormationsFor(int faction) => SeatChoice(faction, SquadFormations, static s => s.SquadFormations);

    /// <summary>
    /// A switch the seats of <paramref name="faction"/> set: the host's value alone in a single player's world; on a server the host's seat's value (seat
    /// 0 plays whatever <paramref name="host"/> says) or a present remote seat's <paramref name="choice"/>.
    /// </summary>
    bool SeatChoice(int faction, bool host, Func<PlayerSeat, bool> choice)
    {
        if (Settings.Server is null) return host;

        foreach (var seat in Players.Seats)
        {
            if (seat.Faction.Index != faction) continue;
            if (seat.Id == 0 ? host : !seat.Away && choice(seat)) return true;
        }

        return false;
    }
    /// <summary>
    /// Within this distance of <see cref="ViewPosition"/> a character is near for the far cadence (<see cref="WorldSettings.FarTickPeriod"/>): the
    /// renderer's character draw distance plus its reach margin, so every drawn character steps every tick. The host sets it; an input like
    /// <see cref="ViewPosition"/>.
    /// </summary>
    public float NearRadius { get; set; } = 8000;
    /// <summary>
    /// <see cref="NearRadius"/> for a character of a gigantic race (<see cref="Meitou.Data.Gameplay.Bodies.RaceData.Gigantic"/>), which is drawn
    /// <see cref="Meitou.Data.Gameplay.Bodies.RaceData.GiganticDrawScale"/> times further. The host sets it with <see cref="NearRadius"/>.
    /// </summary>
    public float GiganticNearRadius { get; set; } = 8000;
    /// <summary>
    /// Within this distance of a player character everyone is near for the far cadence (engine choice: what the player's people fight, trade and talk
    /// with).
    /// </summary>
    public const float PlayerNearRadius = 1500;
    /// <summary>
    /// Active characters by cadence tier, starting with near, middle and far. All zero when cadence is off.
    /// </summary>
    public ReadOnlySpan<int> TierCounts => _tierCounts;
    /// <summary>
    /// Period used to classify this tier at the last tick, including any Slowshift adjustment.
    /// </summary>
    internal int TierPeriod(Cadence.CadenceTier tier) => _zones.PeriodOf(tier);

    /// <summary>
    /// The characters skipped this tick by the far cadence (the play bench's <c>far</c> column).
    /// </summary>
    public int FarSkipped { get; private set; }
    /// <summary>
    /// Whether <paramref name="slot"/> steps this tick (far cadence): the parallel systems, the ragdolls, the sight map and the decisions leave a
    /// skipped slot as it is.
    /// </summary>
    public bool Steps(int slot) => StepTicks(slot) != 0;
    /// <summary>
    /// The ticks a stepping slot's step covers this tick (1 for a near character; up to <see cref="WorldSettings.FarTickPeriod"/> for a far one, a
    /// server's <see cref="ServerScaling.MidTicks"/> or <see cref="ServerScaling.FarTicks"/> for a middle or far one), 0
    /// when skipped. A slot the tick has not seen yet (outside a tick) steps.
    /// </summary>
    public int StepTicks(int slot) => _steps.Ticks(slot);

    /// <summary>
    /// Whether no time passes for <paramref name="slot"/>: its zone is not loaded (<see cref="CharacterHot.Dormant"/>), or it is a sleeping squad's
    /// member that gets no turn. A far character between two turns is not: its next step covers the time.
    /// </summary>
    internal bool StandsStill(int slot) => Characters.PreviousDormant[slot] != 0 || _steps.StandsStill(slot);

    /// <summary>
    /// Dedicated host input, set between frames under sustained pressure. Player actions, direct interactions and combat keep the base clock.
    /// </summary>
    internal bool ReduceBackgroundWork { get; set; }

    /// <summary>
    /// A non-urgent search runs on the background NPC clock. <see cref="Turn"/> covers every tick since the last distant step.
    /// </summary>
    internal bool RoutineTurn(int slot, int every) => RoutineDue(slot, every, Tick - slot);

    /// <summary>
    /// The chooser and the serial look that feeds it use the same turn, offset in the opposite direction to the searches.
    /// </summary>
    internal bool ThinkTurn(int slot, int every) => RoutineDue(slot, every, Tick + slot);

    /// <summary>
    /// A look every N ticks on the 15 Hz background clock takes 2N world ticks. Only read the character's state on an otherwise skipped turn.
    /// </summary>
    bool RoutineDue(int slot, int every, long phase)
    {
        int step = StepTicks(slot);
        if (!Due(phase, every, step)) return false;
        if (!ReduceBackgroundWork || Due(phase, 2L * every, step)) return true;

        if (_zones.Busy && _steps.FullRate(slot)) return true;

        return _zones.Fighting(slot) || Characters.Cold(slot) is not { IsPlayer: false, InCombat: false, Carrying.IsNone: true };
    }

    /// <summary>
    /// The game seconds a stepping slot's step covers this tick: the systems' <c>dt</c> for it.
    /// </summary>
    public float StepSeconds(int slot) => StepTicks(slot) * TickSeconds;

    /// <summary>
    /// The slot's turn in a sweep that looks at each character once in <paramref name="every"/> ticks (its turn: the ticks where Tick - slot is a
    /// multiple of every; the AI's think anchors at Tick + slot, so a slot's look and think interleave) fell within the ticks its current step covers
    /// (<see cref="StepTicks"/>): a near character exactly on its turn, a far one at its first step after it, a skipped one never. So a far character
    /// keeps the sweep's rate whatever the period divides (docs/simulation.md "Far cadence").
    /// </summary>
    public bool Turn(int slot, int every) => Due(Tick - slot, every, StepTicks(slot));

    /// <summary>
    /// Materialize a period once on the tick thread after cadence classification. Later systems may have spawned additional slots.
    /// </summary>
    internal List<int> SlowTurns(int every) => _slowTurns.For(this, every);

    /// <summary>
    /// A period may be twice the configured number of ticks on the background NPC clock.
    /// </summary>
    static bool Due(long phase, long every, int step)
    {
        long since = phase % every;
        if (since < 0) since += every;

        return since < step;
    }

    /// <summary>
    /// Whether a whole-system job that runs once in <paramref name="every"/> ticks runs this tick: on the ticks where Tick is
    /// <paramref name="phase"/> mod every (<see cref="TickPhases"/>, so jobs of different systems do not all land on the same tick).
    /// </summary>
    public bool Beat(int every, int phase)
    {
        if (every <= 1) return true;

        return Tick % every == phase % every;
    }

    /// <summary>
    /// The integer hour of day, 0 to 23 (the game's sky controller hour that the AI compares windows with).
    /// </summary>
    public int Hour => Math.Clamp((int)(((GameHours % 24) + 24) % 24), 0, 23);
    /// <summary>
    /// The game seconds of one tick.
    /// </summary>
    public float TickSeconds { get; private set; }
    /// <summary>
    /// The combat smoothing window and decay for this world's current tick length, shared by both axes and all fighters.
    /// </summary>
    internal (int Count, float Ratio) SteeringFilter { get; private set; }

    /// <summary>
    /// Change the duration of subsequent steps between ticks. Already published clock views retain their original duration.
    /// </summary>
    internal void SetTickSeconds(float seconds)
    {
        if (TickSeconds == seconds) return;

        TickSeconds = seconds;
        ClockStep = Math.Max(1, (int)MathF.Round(seconds / Settings.TickSeconds));
        SteeringFilter = CombatSteering.FilterWeights(seconds);
        Claims.Configure(seconds);
    }
    /// <summary>
    /// The snapshot the last tick published, and the one before it (for interpolating); <see cref="WorldSnapshot.Empty"/> before.
    /// </summary>
    public WorldSnapshot Snapshot { get; private set; } = WorldSnapshot.Empty;
    /// <summary>
    /// The snapshot before <see cref="Snapshot"/>.
    /// </summary>
    public WorldSnapshot PreviousSnapshot { get; private set; } = WorldSnapshot.Empty;

    /// <summary>
    /// Adds a system after the existing ones, its hooks and task handlers registered as the made world's are (chooser goals excepted); before the
    /// first tick.
    /// </summary>
    public void AddSystem(ITickSystem system)
    {
        if (Tick != 0) throw new InvalidOperationException("systems are added before the first tick");

        _systems.Add(system);
        _systemsByType.Clear();
        ModFaults.Add(system);
        _phases.Add(new SystemPhases(this, system, _systems.Count - 1));
        _animations ??= system as IAnimationSource;
        _projectiles ??= system as IProjectileSource;
        _trades ??= system as Trading.ITradeSource;
        _dialogues ??= system as Dialogue.IDialogueSource;
        _ragdolls ??= system as Ragdolls.IRagdollSource;
        RegisterHooks(system, _systems.Count - 1);
        RegisterTasks(system, _systems.Count - 1);
        if (system is IDecisionOwner owner) Decisions.RegisterFrom(owner);
        Ai.ChooserRegistry.Collect(this, system, _systems.Count - 1, Extensions(), [], goalsOpen: false);
        if (DecidesAfter(system)) _decideAfter = _systems.Count - 1;
        WatchCharacters();
        Platoons.SetNoting(PlatoonObservers.Active);
    }

    /// <summary>
    /// Registers <paramref name="system"/>, at <paramref name="systemIndex"/>, with every code mod hook's holder.
    /// </summary>
    void RegisterHooks(ITickSystem system, int systemIndex)
    {
        foreach (var holder in _hookHolders) holder.Register(system, systemIndex);
    }

    /// <summary>
    /// Sets the table's watch when a hook needs it, binding the stats of the characters already in it for experience filters.
    /// </summary>
    void WatchCharacters()
    {
        // A table handed over from another world drops that world's watch and its stats' bindings to it, so nothing reports to it or keeps it.
        if (Characters.Watch is { } foreign && !foreign.Of(this))
        {
            foreign.WatchEffects(false);
            Characters.Watch = null;
            Bodies.ExperienceFilters.UnbindAll(this);
        }

        if (!DeathObservers.Active && !ExperienceFilters.Active && !HealthObservers.Active && !StateObservers.Active) return;

        Characters.Watch ??= new CharacterWatch(this);
        Characters.Watch.WatchEffects(StateObservers.Effects?.Hooks.Active == true);
        if (ExperienceFilters.Active) Bodies.ExperienceFilters.BindAll(this);
    }

    /// <summary>
    /// The character holds a line it wants to say to the player (<see cref="Dialogue.IDialogueSource.HasInterrupt"/>).
    /// </summary>
    public bool WantsToTalk(CharacterId id) => _dialogues is not null && Characters.Phase == TablePhase.Outside && _dialogues.HasInterrupt(id);

    /// <summary>
    /// Whether the character answers the player's Talk (the dialogue system finds event-1 dialogue for it, and with <paramref name="talker"/> given,
    /// a line of it passes now); the host asks between ticks.
    /// </summary>
    public bool CanTalk(CharacterId id, CharacterId? talker = null) => _dialogues is not null && Characters.Phase == TablePhase.Outside
        && Characters.TryResolveNext(id, out int slot) && _dialogues.CanTalk(this, slot, talker);

    /// <summary>
    /// Whether the world holds a dialogue source (<see cref="CanTalk"/> can answer true for any NPC).
    /// </summary>
    internal bool HasDialogue => _dialogues is not null;

    /// <summary>
    /// Whether the NPC in <paramref name="slot"/> has a pending interrupt or at least one event-1 dialogue root (fast pre-filter before
    /// <see cref="CanTalk"/>).
    /// </summary>
    internal bool MayTalk(int slot) => _dialogues is Dialogue.DialogueSystem dialogue ? dialogue.MayTalk(this, slot) : _dialogues is not null;

    /// <summary>
    /// Monotonic dialogue-state version for <see cref="Publishing.TalkViews"/> cache invalidation.
    /// </summary>
    internal int TalkVersion => _dialogues is Dialogue.DialogueSystem dialogue ? dialogue.TalkVersion : 0;

    /// <summary>
    /// The profiled parallel phase (RunParallel): the body run, a timed wrapper made once, and each partition's Stopwatch ticks (a partition is one
    /// job, written by one thread).
    /// </summary>
    Action<int>? _timedBody;
    /// <summary>
    /// The timed wrapper of <see cref="_timedBody"/>, made once.
    /// </summary>
    Action<int>? _timedRun;
    /// <summary>
    /// Each partition's Stopwatch ticks (see <see cref="_timedBody"/>).
    /// </summary>
    long[] _jobTicks = [];
    /// <summary>
    /// The body of <see cref="ThinkWithoutMind"/> over one partition, made once.
    /// </summary>
    Action<int>? _thinkWithoutMind;

    /// <summary>
    /// One system's parallel phase over the partitions; profiled, it also sums its jobs' time and notes the slowest (<see cref="TickProfile.Jobs"/>).
    /// </summary>
    void RunParallel(Action<int> body, TickProfile? prof, int phase, int system)
    {
        if (prof is null)
        {
            _pool.ForEach(_phaseSlots.Count, body);
            return;
        }

        int n = _phaseSlots.Count;
        if (_jobTicks.Length < n) _jobTicks = new long[n];

        Array.Clear(_jobTicks, 0, n);
        _timedBody = body;
        _timedRun ??= i =>
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _timedBody!(i);
            _jobTicks[i] = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        };
        _pool.ForEach(n, _timedRun);
        long sum = 0, max = 0;

        for (int i = 0; i < n; i++)
        {
            sum += _jobTicks[i];
            max = Math.Max(max, _jobTicks[i]);
        }

        prof.Jobs(phase, sum, max);
        prof.Lap(phase, system);
    }

    /// <summary>
    /// Factions protected for the current tick.
    /// </summary>
    internal OfflineProtection Offline { get; } = new();

    /// <summary>
    /// The characters out of a server's world with their players, and who leaves and comes back (<see cref="Population.OfflineDepartures"/>).
    /// </summary>
    internal Population.OfflineDepartures Departures { get; } = new();

    /// <summary>
    /// Called after each serial step of a tick with its name (inputs, schedule, think move and act, commit, slow world), so
    /// <c>meitou-tools mod-check</c> can hash the world part way through the tick that two runs first differ in; null in play.
    /// </summary>
    internal Action<World, string>? AfterPhase { get; set; }

    /// <summary>
    /// Runs one simulation tick; <paramref name="publish"/> false skips its snapshot (a tick the host will not draw: not one of a frame's last two),
    /// <paramref name="views"/> false publishes only what the host interpolates from (a frame's second-to-last tick, docs/simulation.md
    /// "Snapshots").
    /// </summary>
    public void RunTick(bool publish = true, bool views = true)
    {
        var table = Characters;
        var prof = Profile.Enabled ? Profile : null;
        prof?.Begin(_systems.Count, TickSeconds);

        _pool.Warm = Settings.Server is not null && _pool.ThreadCount >= WarmFromThreads;
        ApplyHeldCommands();
        LetGoOfStoppedMods();
        try
        {
            Offline.Begin(this);
            AdvanceSystems(table, prof);
        }
        finally
        {
            Offline.Restore(table);
            _pool.Warm = false;
        }

        FinishTick(table, prof, publish, views);
    }

    /// <summary>
    /// The simulation threads from which a server's tick keeps one helper awake (<see cref="WorkerPool.Warm"/>): with fewer, its processor is worth
    /// more to the rest of the process.
    /// </summary>
    const int WarmFromThreads = 5;

    /// <summary>
    /// Runs the simulation phases while suspended slots are excluded from targeting and scheduling.
    /// </summary>
    void AdvanceSystems(CharacterTable table, TickProfile? prof)
    {
        table.BeginTick();
        Walkability.TickStarts(Tick, TickSeconds);

        // 1. Inputs (serial), then the code mods' modifiers caught up for characters made or changed since the last tick.
        RunInputs(table, prof);
        if (Settings.Server is not null) MaintainServer();
        _modifiers?.Step();
        AfterPhase?.Invoke(this, "inputs");

        // 2. Schedule (serial): the grid of the last tick's positions, then the systems.
        RunSchedule(table, prof);
        AfterPhase?.Invoke(this, "schedule");

        // 3-5. Think, move, act (parallel; each system's phase is a barrier).
        RunThinkMoveAct(table, prof);
        AfterPhase?.Invoke(this, "think, move and act");

        // 6. Commit (serial): the effects in an order the partitioning cannot change.
        Commit(table, prof);
        AfterPhase?.Invoke(this, "commit");

        // 7. Slow world (serial), then the deaths of the commit and the slow world that no site reported, then the code mods' status effects
        // lose a tick (nothing without registered effects).
        RunSlowWorld(prof);
    }

    /// <summary>
    /// Updates observers and publishes the complete roster, including suspended characters.
    /// </summary>
    void FinishTick(CharacterTable table, TickProfile? prof, bool publish, bool views)
    {
        DeathObservers.Sweep(this);
        HealthObservers.Tell(this);
        StateObservers.Tell(this);
        PlatoonObservers.Tell(this);
        Bodies.StatusEffects.Step(this);
        AfterPhase?.Invoke(this, "slow world");

        // 8. Publish.
        Squads.Refresh(table, Player.Faction);
        Players.Prune(table, Squads);
        Players.Exchange.SyncDeals(this);
        table.Phase = TablePhase.Outside;
        table.EndTick();
        StateObservers.Loaded?.TellPending(this);
        Events.EndTick(this);
        EventCollector?.EndTick(this);
        ActionLog?.Observe(this);
        prof?.Part("end tick");   // F12: the squads, the prune, the table's end and the logs, apart from the snapshot
        Tick++;
        ClockTick += ClockStep;
        GameHours += TickSeconds / SecondsPerGameHour;
        if (publish && Settings.PublishSnapshots) Publish(prof, farShared: true, views);

        prof?.Lap(TickProfile.Publish);
    }

    /// <summary>
    /// The signature before <c>views</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void RunTick(bool publish) => RunTick(publish, true);

    /// <summary>
    /// Applies the terrain commands among <paramref name="due"/> and moves the characters standing on the ground they changed with it
    /// (<see cref="Ground.WorldTerrain.MoveStanding"/>), then the map commands (<see cref="Ground.WorldMaps.Take"/>). Serial phases only.
    /// </summary>
    internal void TakeTerrain(IReadOnlyList<SimCommand> due)
    {
        var before = Terrain.Patches;
        Terrain.Take(due);
        Terrain.MoveStanding(Characters, before);
        Maps.Take(due);
        MapFeatures.Take(due);
        FogVolumes.Take(due);
    }

    /// <summary>
    /// Real deadlines count pauses and downtime. Apply them after commands so ownership changes take effect first.
    /// </summary>
    void MaintainServer()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now == _lastMaintenance) return;

        _lastMaintenance = now;
        Players.RecordPresence(now);
        GroundItems.Expire(now);
        SystemOf<Construction.ConstructionSystem>()?.CheckExpiry(this, now);
        _infrastructure.StepRealTime(this, now);
        Players.Exchange.Maintain(this, now);
        Projects.Maintain(this, now);
    }

    /// <summary>
    /// Phase 1: the due commands (the terrain and map patches first, so every system reads the ground they make), then each system's inputs.
    /// </summary>
    void RunInputs(CharacterTable table, TickProfile? prof)
    {
        table.Phase = TablePhase.Inputs;
        if (Settings.ChristmasSchedule?.Invoke() is { } parts && Christmas.Parts != parts)
        {
            if ((parts & ChristmasState.Sleigh) == 0) Sleigh.Land(this);
            Christmas = Christmas with { Parts = parts };
        }

        var due = TakeDue();
        TakeTerrain(due);
        prof?.Lap(TickProfile.Inputs);

        for (int k = 0; k < _systems.Count; k++)
        {
            if (GuardSerial(k))
                ModFaults.Run(k, "inputs", _systems[k], this, due, static (s, w, d) => s.Inputs(w, d));
            else
                _systems[k].Inputs(this, due);

            prof?.Lap(TickProfile.Inputs, k);
        }

        if (Christmas.Rider.HasValue || Christmas.Passengers.Count > 0) Sleigh.Advance(this);
    }

    /// <summary>
    /// Phase 2: the grid of the last tick's positions, the dormant marks, the cadence, the sight and the partitions, then the systems.
    /// </summary>
    void RunSchedule(CharacterTable table, TickProfile? prof)
    {
        table.Phase = TablePhase.Schedule;
        Grid.Build(table);
        SeatEyes.Gather(this);

        // The tier tally and the partitions must see the same loaded zones. Keep workers warm across these back-to-back parallel passes.
        _pool.BeginBurst();
        try
        {
            MarkDormant();
            RefreshCadence();
            prof?.Lap(TickProfile.Grid);
            Sight.Update(this);
            prof?.Lap(TickProfile.Sight);
            MakePartitions();
        }
        finally
        {
            _pool.EndBurst();
        }

        prof?.Lap(TickProfile.Schedule);

        for (int k = 0; k < _systems.Count; k++)
        {
            if (GuardSerial(k))
                ModFaults.Run(k, "schedule", _systems[k], this, 0, static (s, w, _) => s.Schedule(w));
            else
                _systems[k].Schedule(this);

            prof?.Lap(TickProfile.Schedule, k);
        }

        // Check current seat privacy and explicit reservations only after every system's serial schedule.
        SystemOf<Ai.AiSystem>()?.RevalidateSeats(this);

        // The chooser's serial look, after the systems' (the minds they give), before the think reads it. Keep workers warm across server rounds.
        bool decisionBurst = Settings.Server is not null && _pool.ThreadCount > 1;
        if (decisionBurst) _pool.BeginBurst();
        try
        {
            Decisions.Look(this, _phaseSlots.AllAwake);
        }
        finally
        {
            if (decisionBurst) _pool.EndBurst();
        }

        prof?.Part("decision look");
        prof?.Lap(TickProfile.Schedule);
    }

    /// <summary>
    /// Phases 3 to 5: think, move and act, each system's phase a barrier.
    /// </summary>
    void RunThinkMoveAct(CharacterTable table, TickProfile? prof)
    {
        table.Phase = TablePhase.Parallel;
        ModFaults.Settle();   // a mod system that threw in Inputs or Schedule runs no parallel phase this tick
        Players.StampActView();

        // The phases follow each other at once: the helpers stay ready between them.
        _pool.BeginBurst();
        try
        {
            RunPhases(prof);
        }
        finally
        {
            _pool.EndBurst();
            Players.ClearActView();
        }
    }

    /// <summary>
    /// The systems' think, move and act phases in order.
    /// </summary>
    void RunPhases(TickProfile? prof)
    {
        // A system that leaves a phase at its empty default is skipped there: a barrier costs more than the nothing it would wait for.
        foreach (var p in _phases) if (p.Think is { } think) RunParallel(think, prof, TickProfile.Think, p.Index);
        ThinkWithoutMind(prof);
        foreach (var p in _phases) if (p.Move is { } move) RunParallel(move, prof, TickProfile.Move, p.Index);
        foreach (var b in _buffers) b.Reset();

        prof?.Lap(TickProfile.Act);

        foreach (var p in _phases)
        {
            if (p.BeforeAct is { } before) RunParallel(before, prof, TickProfile.Act, p.Index);
            if (p.Act is not { } act) continue;

            // Effect.System is the system's real index, so the commit order does not depend on which systems act
            foreach (var b in _buffers) b.BeginSystem(p.Index);

            RunParallel(act, prof, TickProfile.Act, p.Index);
        }
    }

    /// <summary>
    /// The chooser's ladder for the characters the look made a row for that no think ran (no mind, or no AI; parallel, after the systems' thinks,
    /// <see cref="DecisionSystem.ThinkWithoutMind"/>); skipped when the look made no row.
    /// </summary>
    void ThinkWithoutMind(TickProfile? prof)
    {
        if (!Decisions.AnyRow) return;

        _thinkWithoutMind ??= i => Decisions.ThinkWithoutMind(this, _phaseSlots[i]);
        _pool.ForEach(_phaseSlots.Count, _thinkWithoutMind);
        prof?.Part("decision ladder without a mind");
    }

    /// <summary>
    /// Phase 6: the effects sorted and applied, then the squads refreshed.
    /// </summary>
    void Commit(CharacterTable table, TickProfile? prof)
    {
        table.Phase = TablePhase.Commit;
        ModFaults.Settle();   // a mod system that threw in a parallel phase stops here, before its effects of the tick are applied
        StateObservers.Effects?.TellWaiting(this);   // status effects changed in the parallel phases
        DeathObservers.Sweep(this);   // the deaths of the parallel phases (and of the inputs), before the blows of the commit

        _effects.Clear();
        for (int i = 0; i < _phaseSlots.Count; i++) _effects.AddRange(_buffers[i].Items);

        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_effects).Sort(default(EffectBuffer.OrderComparer));
        prof?.Lap(TickProfile.Commit);

        foreach (var e in _effects)
        {
            var system = _systems[e.System];
            if (GuardSerial(e.System))
                ModFaults.Run(e.System, "apply", system, this, e, static (s, w, effect) => s.Apply(w, effect));
            else
                system.Apply(this, e);

            prof?.Lap(TickProfile.Commit, e.System);
        }

        Projects.Arena?.Commit(this);
        Squads.Refresh(table, Player.Faction);
        prof?.Lap(TickProfile.Commit);
        table.Phase = TablePhase.SlowWorld;
    }

    /// <summary>
    /// Cached slow-world systems participating in the server's unified parallel collect pass (<see cref="CollectSlowWorld"/>).
    /// </summary>
    Weather.WeatherSystem? _slowWeather;
    /// <summary>
    /// Cached crime system for <see cref="CollectSlowWorld"/>.
    /// </summary>
    Crime.CrimeSystem? _slowCrime;
    /// <summary>
    /// Cached feed system for <see cref="CollectSlowWorld"/>.
    /// </summary>
    Items.FeedSystem? _slowFeed;
    /// <summary>
    /// Cached body system for <see cref="CollectSlowWorld"/>.
    /// </summary>
    Bodies.BodySystem? _slowBody;
    /// <summary>
    /// Cached ragdoll system for <see cref="CollectSlowWorld"/>.
    /// </summary>
    Ragdolls.RagdollSystem? _slowRagdoll;
    /// <summary>
    /// Whether the slow-world collect system references have been resolved.
    /// </summary>
    bool _slowCollectorsResolved;

    /// <summary>
    /// Slots per worker chunk in <see cref="CollectSlowWorld"/>.
    /// </summary>
    const int SlowWorldChunkSlots = 128;

    /// <summary>
    /// Runs one unified parallel pass over all character slots on servers to collect work for weather, crime, feeding, body decay/collapse and
    /// ragdoll preparation before each system's serial <see cref="ITickSystem.SlowWorld"/> grants the collected work in ascending slot order.
    /// </summary>
    void CollectSlowWorld(TickProfile? prof)
    {
        int highWater = Characters.HighWater;
        int chunks = (highWater + SlowWorldChunkSlots - 1) / SlowWorldChunkSlots;
        if (chunks < 2) return;

        if (!_slowCollectorsResolved)
        {
            _slowWeather = SystemOf<Weather.WeatherSystem>();
            _slowCrime = SystemOf<Crime.CrimeSystem>();
            _slowFeed = SystemOf<Items.FeedSystem>();
            _slowBody = SystemOf<Bodies.BodySystem>();
            _slowRagdoll = SystemOf<Ragdolls.RagdollSystem>();
            _slowCollectorsResolved = true;
        }

        bool runWeather = _slowWeather?.BeginSlowWorldCollect(this, chunks) == true;
        bool runCrime = _slowCrime?.BeginSlowWorldCollect(this, chunks) == true;
        bool runFeed = _slowFeed?.BeginSlowWorldCollect(this, chunks) == true;
        bool runBody = _slowBody?.BeginSlowWorldCollect(this, chunks) == true;
        bool runRagdoll = _slowRagdoll?.BeginSlowWorldCollect(this, highWater) == true;
        if (!runWeather && !runCrime && !runFeed && !runBody && !runRagdoll) return;

        var weather = runWeather ? _slowWeather : null;
        var crime = runCrime ? _slowCrime : null;
        var feed = runFeed ? _slowFeed : null;
        var body = runBody ? _slowBody : null;
        var ragdoll = runRagdoll ? _slowRagdoll : null;

        _pool.ForEach(chunks, chunk =>
        {
            int from = chunk * SlowWorldChunkSlots;
            int to = Math.Min(highWater, from + SlowWorldChunkSlots);
            weather?.CollectSlowWorldChunk(this, chunk, from, to);
            crime?.CollectSlowWorldChunk(this, chunk, from, to);
            feed?.CollectSlowWorldChunk(this, chunk, from, to);
            body?.CollectSlowWorldChunk(this, chunk, from, to);
            ragdoll?.CollectSlowWorldChunk(this, from, to);
        });

        prof?.Part("slow collect");
    }

    /// <summary>
    /// Phase 7: each system's slow world (the decisions after their system), the task starts and the squads' goals.
    /// </summary>
    void RunSlowWorld(TickProfile? prof)
    {
        bool burst = Settings.Server is not null && _pool.ThreadCount > 1;
        if (burst) _pool.BeginBurst();
        try
        {
            if (burst) CollectSlowWorld(prof);
            if (Settings.Server is not null && _slowTurns.Prepare(this)) prof?.Lap(TickProfile.SlowWorld);

            for (int k = 0; k < _systems.Count; k++)
            {
                if (GuardSerial(k))
                    ModFaults.Run(k, "slow world", _systems[k], this, 0, static (s, w, _) => s.SlowWorld(w));
                else
                    _systems[k].SlowWorld(this);

                prof?.Lap(TickProfile.SlowWorld, k);
                if (k == _decideAfter) RunDecisions(prof);
            }

            if (_decideAfter < 0) RunDecisions(prof);

            TaskStart.CheckStarts(this);
            prof?.Part("task starts");
            if (Settings.Server is not null && Beat(30, TickPhases.Infrastructure)) _infrastructure.StepGame(this);
            Claims.Now = Tick;
            if (GoalSources.Active)
                SquadGoals.Of(this);   // the duties running now refresh their entries; the ones past their 3 s go
        }
        finally
        {
            if (burst) _pool.EndBurst();
        }
    }

    /// <summary>
    /// The slots one job of <see cref="MarkDormant()"/> takes.
    /// </summary>
    const int MarkBlock = 512;
    /// <summary>
    /// <see cref="MarkDormant(int)"/>, made once.
    /// </summary>
    Action<int>? _markDormant;

    /// <summary>
    /// The activity gate (<c>FUN_1405c9410</c>, each logic tick per character, <b>Verified</b>): a character whose zone record is not loaded is
    /// deactivated, one whose zone is loaded active again, and one off the zone grid keeps its state. A deactivated character is not updated
    /// (<see cref="CharacterHot.Dormant"/>). Without a loaded set (a world with no population) every one is active. A block of slots a job on
    /// the workers: a slot's flag depends on its own position only.
    /// </summary>
    void MarkDormant()
    {
        int jobs = (Characters.HighWater + MarkBlock - 1) / MarkBlock;
        ParallelFor(jobs, ParallelFromJobs, _markDormant ??= MarkDormant);
    }

    /// <summary>
    /// <see cref="MarkDormant()"/> over the slots of block <paramref name="job"/>: each slot's own flag from its own position.
    /// </summary>
    void MarkDormant(int job)
    {
        var table = Characters;
        var loaded = LoadedZones;
        var loadedHash = loaded as HashSet<Data.World.ZoneCoordinate>;
        var loadedSet = loadedHash is null ? loaded as IReadOnlySet<Data.World.ZoneCoordinate> : null;
        ReadOnlySpan<byte> alive = table.PreviousAlive, dormant = table.PreviousDormant;
        ReadOnlySpan<float> x = table.PreviousX, z = table.PreviousZ;

        for (int i = job * MarkBlock, end = Math.Min(i + MarkBlock, alive.Length); i < end; i++)
        {
            if (alive[i] == 0) continue;

            if (loaded is null)
            {
                if (dormant[i] != 0) table.SetDormant(i, false);

                continue;
            }

            var zone = Data.World.WorldLayout.ZoneOf(x[i], z[i]);
            if (!zone.IsInsideGrid) continue;

            bool active = loadedHash is not null ? loadedHash.Contains(zone)
                : loadedSet is not null ? loadedSet.Contains(zone)
                : loaded.Contains(zone);
            if (dormant[i] != 0 == active) table.SetDormant(i, !active);
        }
    }

    /// <summary>
    /// The decisions pass: its own part of the slow world phase, not the next system's.
    /// </summary>
    void RunDecisions(TickProfile? prof)
    {
        Decisions.Run(this, paused: false);
        prof?.Part("decisions");
        prof?.Lap(TickProfile.SlowWorld);
    }

    /// <summary>
    /// The ticks' time per phase and system (off unless the host turns it on; F12's sim rows).
    /// </summary>
    public TickProfile Profile { get; } = new();

    /// <summary>
    /// Queues a command a system decided on inside the tick (retaliation, auto-aggro) for the tick it is stamped with (at least the next one).
    /// Serial phases only. These are world state, not the host's: they never go through <see cref="Commands"/>, so a host enqueuing from
    /// another thread cannot interleave with them. At a tick they come before the host's commands of that tick, in the order they were deferred.
    /// </summary>
    public void Defer(SimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Characters.Phase == TablePhase.Parallel)
            throw new InvalidOperationException("commands are deferred in serial phases only");

        if (command.Tick <= Tick)
            throw new ArgumentException("a deferred command is for a later tick", nameof(command));

        _deferred.Add(command);
    }

    /// <summary>
    /// The commands after each <see cref="Player.IOrderTaker"/> took those it carries out itself (none: as they are); the table is in its inputs
    /// phase.
    /// </summary>
    IReadOnlyList<SimCommand> TakenOrders(IReadOnlyList<SimCommand> due)
    {
        if (due.Count == 0) return due;

        foreach (var taker in SystemsOf<Player.IOrderTaker>())
        {
            int index = _systems.IndexOf((ITickSystem)taker);
            if (ModFaults.IsStopped(index)) continue;

            try
            {
                using var setup = BeginCharacterSetup();
                due = taker.Take(this, due);
                setup.Complete();
            }
            catch (Exception e) when (ModFaults.IsMod(index))
            {
                ModFaults.Fault(index, "order taking", e);
            }
        }

        return due;
    }

    /// <summary>
    /// The commands deferred for later ticks (for tests).
    /// </summary>
    public int DeferredCount => _deferred.Count;

    /// <summary>
    /// The commands due this tick: the deferred ones due, then the host's, the order giver's skip applied to those (<see cref="Simulation.Player.OrderGiver"/>).
    /// </summary>
    IReadOnlyList<SimCommand> TakeDue()
    {
        var external = TakenOrders(Simulation.Player.OrderGiver.SkipGettingUp(this, Commands.TakeDue(Tick)));
        if (_deferred.Count == 0) return external;

        var due = new List<SimCommand>(_deferred.Count + external.Count);
        int kept = 0;

        for (int k = 0; k < _deferred.Count; k++)
        {
            if (_deferred[k].Tick <= Tick) due.Add(_deferred[k]);
            else _deferred[kept++] = _deferred[k];
        }

        _deferred.RemoveRange(kept, _deferred.Count - kept);
        due.AddRange(external);
        return due;
    }

    /// <summary>
    /// Posts a message for the first human faction, the player's (a relation crossing a threshold...); serial phases only. The host shows them.
    /// </summary>
    public void Post(string message) => Players.Factions[0].Messages.Post(message);

    /// <summary>
    /// Posts a message for the human faction <paramref name="faction"/> only; serial phases only.
    /// </summary>
    public void Post(PlayerFaction faction, string message) => faction.Messages.Post(message);

    /// <summary>
    /// Posts a message to every human faction (a world event); serial phases only.
    /// </summary>
    public void PostAll(string message)
    {
        foreach (var faction in Players.Factions)
        {
            faction.Messages.Post(message);
        }
    }

    /// <summary>
    /// Announces <paramref name="message"/> to every human faction on screen (<see cref="PostAll"/>) and queues it for server-wide Global chat
    /// delivery in multiplayer; serial phases only.
    /// </summary>
    public void Announce(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        PostAll(message);
        _announcements.Add(message);
    }

    /// <summary>
    /// Drains and returns all pending server-wide announcements queued by <see cref="Announce"/>.
    /// </summary>
    internal IReadOnlyList<string> TakeAnnouncements()
    {
        if (_announcements.Count == 0) return [];

        string[] pending = [.. _announcements];
        _announcements.Clear();
        return pending;
    }

    /// <summary>
    /// Posts a message about the world's faction <paramref name="faction"/> (a position in the faction list): to that faction when a human one plays
    /// it, else to every human faction (an event of the world); serial phases only.
    /// </summary>
    public void PostAbout(int faction, string message)
    {
        if (Players.Of(faction) is { } played) played.Messages.Post(message);
        else PostAll(message);
    }

    /// <summary>
    /// Posts a message about the character <paramref name="c"/>: to its human faction (<see cref="PlayerRoster.OfCharacter"/>), else to every human
    /// faction (an event of the world); serial phases only.
    /// </summary>
    public void PostAbout(CharacterCold? c, string message)
    {
        if (Players.OfCharacter(c) is { } played) played.Messages.Post(message);
        else PostAll(message);
    }

    /// <summary>
    /// Posts a message to the faction of the seat that gave <paramref name="command"/> (an order refused...): none for a seat not at the world;
    /// serial phases only.
    /// </summary>
    public void Post(SimCommand command, string message)
    {
        if (Players.SeatOf(command) is { } seat) seat.Faction.Messages.Post(message);
    }

    /// <summary>
    /// A short line said over <paramref name="speaker"/>'s head outside dialogue (an order refused: "I don't have a medkit."); serial phases only.
    /// Shown as a medium speech bubble for 2 + 0.12 x its length seconds, the ambient bubbles' time. Display only: not saved or hashed.
    /// </summary>
    public void Bark(CharacterId speaker, string text)
    {
        _barks[speaker] = (text, Tick + (long)MathF.Ceiling((2 + 0.12f * text.Length) / TickSeconds));
    }

    /// <summary>
    /// Takes the messages posted to the first human faction since the last call (the host, between ticks).
    /// </summary>
    public IReadOnlyList<string> TakeMessages() => Players.Factions[0].Messages.Take();

    /// <summary>
    /// Takes the messages posted to <paramref name="faction"/> since the last call (the host that shows that faction's, between ticks).
    /// </summary>
    public IReadOnlyList<string> TakeMessages(PlayerFaction faction) => faction.Messages.Take();

    /// <summary>
    /// A dialogue line for the Overview's DIALOGUE log (<c>ManagementScreen::addMessage</c>, docs/game/ui-screens.md "Dialogue log"), said by
    /// <paramref name="owner"/> (<paramref name="player"/>: a player character, or the player's reply); serial phases only. Display only: not saved
    /// or hashed; the newest 200 are kept until the host takes them.
    /// </summary>
    public void Said(string owner, string text, bool player) => Said(owner, text, player, CharacterId.None, CharacterId.None);

    /// <summary>
    /// <see cref="Said(string, string, bool)"/> with the character that said it and, for a conversation's line, the player's character it is with
    /// (<see cref="SaidLine.Speaker"/>, <see cref="SaidLine.Viewer"/>), by which a server places the line and picks who gets it.
    /// </summary>
    public void Said(string owner, string text, bool player, CharacterId speaker, CharacterId viewer)
    {
        if (text.Length == 0) return;

        lock (_said)
        {
            _said.Add(new(owner, text.ReplaceLineEndings(" "), player) { Speaker = speaker, Viewer = viewer });
            if (_said.Count > 200) _said.RemoveAt(0);
        }
    }

    /// <summary>
    /// Takes the dialogue lines said since the last call (the host, between ticks).
    /// </summary>
    public IReadOnlyList<SaidLine> TakeSaid()
    {
        lock (_said)
        {
            if (_said.Count == 0) return [];

            SaidLine[] all = [.. _said];
            _said.Clear();
            return all;
        }
    }

    /// <summary>
    /// Runs <paramref name="ticks"/> ticks.
    /// </summary>
    public void RunTicks(int ticks)
    {
        for (int i = 0; i < ticks; i++) RunTick();
    }

    /// <summary>
    /// The far cadence (docs/simulation.md "Far cadence"): a character near the camera (<see cref="NearRadius"/> of <see cref="ViewPosition"/>), a
    /// player character or anyone within <see cref="PlayerNearRadius"/> of one steps every tick; the rest step once in
    /// <see cref="WorldSettings.FarTickPeriod"/> ticks, spread by slot, each step covering the ticks since the last (so a character crossing the
    /// boundary loses no time). A dedicated server's world has the three tiers of <see cref="ServerScaling"/> instead. Serial, from the last tick's
    /// positions.
    /// </summary>
    void RefreshCadence()
    {
        int n = Characters.HighWater;
        _steps.Grow(n);
        _tierCounts.AsSpan().Clear();

        if (!_zones.Active(this))
        {
            if (FarSkipped > 0) _steps.AllStep(n);

            FarSkipped = 0;
            return;
        }

        _zones.Gather(this);
        Count(_steps.Step(this, _zones, n));
    }

    /// <summary>
    /// Takes the cadence pass's counts: the tiers' and the skipped.
    /// </summary>
    void Count(Cadence.CadenceTally tally)
    {
        _tierCounts[(int)Cadence.CadenceTier.Near] = tally.Near;
        _tierCounts[(int)Cadence.CadenceTier.Middle] = tally.Middle;
        _tierCounts[(int)Cadence.CadenceTier.Far] = tally.Far;
        _tierCounts[(int)Cadence.CadenceTier.Walking] = tally.Walking;
        _tierCounts[(int)Cadence.CadenceTier.Visible] = tally.Visible;
        _tierCounts[(int)Cadence.CadenceTier.IdleTown] = tally.IdleTown;
        FarSkipped = tally.Skipped;
    }

    /// <summary>
    /// Whether a player character is one the player leads for the cadence: not in a squad the player does not lead or one put to sleep.
    /// </summary>
    internal bool Led(CharacterCold cold) => Squads.Find(cold.SquadId) is not ({ Independent: true } or { Dormant: true });

    /// <summary>
    /// Lists the slots that take a turn this tick and splits the slots into partitions of equally many awake slots: as many as the buffers allow,
    /// each of at least <see cref="WorldSettings.MinPartitionSize"/>.
    /// </summary>
    void MakePartitions()
    {
        var table = Characters;
        int slots = table.HighWater;
        _steps.Grow(slots);
        _phaseSlots.Gather(table.PreviousAlive, table.PreviousDormant, _steps.Column(slots));
        _phaseSlots.Cut(slots, _buffers.Length, Settings.MinPartitionSize);
    }

    /// <summary>
    /// The slots of <paramref name="partition"/> that take a turn this tick and are active: alive and not dormant as of the last tick, and
    /// stepping (the far cadence, <see cref="Steps"/>), ascending. A parallel phase's loop walks these instead of testing every slot of the
    /// partition. Holds from the tick's schedule to its commit.
    /// </summary>
    internal ReadOnlySpan<int> Awake(Partition partition) => _phaseSlots.Awake(partition);

    /// <summary>
    /// All slots alive at tick start that step this tick (dormant included), ascending.
    /// </summary>
    internal ReadOnlySpan<int> AllStepping => _phaseSlots.AllStepping;

    /// <summary>
    /// Current number of simulation partitions for sizing per-partition <see cref="SlotMailbox"/> instances.
    /// </summary>
    internal int PartitionCount => Math.Max(1, _phaseSlots.Count);

    /// <summary>
    /// A host's figures of the last tick's schedule: how many characters took a turn in it (<see cref="Awake"/> over every partition), how
    /// many the ticks simulate (alive and not dormant, each stepping as often as its tier) and how many are dormant.
    /// </summary>
    internal (int Stepped, int Simulated, int Dormant) LastTickCounts =>
        (_phaseSlots.AwakeCount, _phaseSlots.ActiveCount, _phaseSlots.DormantCount);

    /// <summary>
    /// <see cref="Awake"/> with the dormant slots included: alive as of the last tick and stepping.
    /// </summary>
    internal ReadOnlySpan<int> Stepping(Partition partition) => _phaseSlots.Stepping(partition);

    /// <summary>
    /// One part of <see cref="StateHash"/>: adds that part's state to the hasher.
    /// </summary>
    delegate void StatePart(World world, ref StateHasher hasher);

    /// <summary>
    /// The parts of <see cref="StateHash"/> in hashing order, each by name (<c>meitou-tools mod-check</c> names the parts two runs differ in). A part
    /// that adds nothing until it holds something keeps worlds without it hashing as before.
    /// </summary>
    static readonly (string Name, StatePart Hash)[] StateParts =
    [
        ("characters", static (World w, ref StateHasher h) => w.Characters.Hash(ref h)),
        ("squads", static (World w, ref StateHasher h) => w.Squads.Hash(ref h)),
        ("platoons", static (World w, ref StateHasher h) => w.Platoons.Hash(ref h)),
        ("player", static (World w, ref StateHasher h) => w.Players.Hash(ref h)),

        // only once a unique is tracked
        ("uniques", static (World w, ref StateHasher h) => { if (w.Uniques.Count > 0) w.Uniques.Hash(ref h); }),

        // only once a town with buildings registered
        ("fixtures", static (World w, ref StateHasher h) => { if (w.Fixtures.Count > 0) w.Fixtures.Hash(ref h); }),

        // only once a code mod made a modifier set
        ("modifiers", static (World w, ref StateHasher h) => w._modifiers?.Hash(ref h)),

        // only once the player has a site
        ("buildings", static (World w, ref StateHasher h) => w.HashBuildings(ref h)),

        // only once something lies on the ground
        ("ground items", static (World w, ref StateHasher h) => { if (w.GroundItems.Count > 0) w.GroundItems.Hash(ref h); }),

        // only once a town with item slots registered
        ("item slots", static (World w, ref StateHasher h) => { if (w.ItemSlots.Count > 0) w.ItemSlots.Hash(ref h); }),

        // only once the player has a working building
        ("machines", static (World w, ref StateHasher h) => { if (w.Machines.Count > 0) w.Machines.Hash(ref h); }),

        // only once research changed in play (the first faction's as always, then another faction's after it)
        ("research", static (World w, ref StateHasher h) => w.Players.HashResearch(ref h)),

        // only once a mod asked for a character id or a save held some
        ("lasting ids", static (World w, ref StateHasher h) => { if (w.LastingIds.Any) w.LastingIds.Hash(ref h); }),

        // only once a mod set a character tag or a save held some
        ("character tags", static (World w, ref StateHasher h) => { if (w.CharacterTags.Any) w.CharacterTags.Hash(ref h); }),

        // only once a code mod set a character save field
        ("save fields", static (World w, ref StateHasher h) => { if (w.SaveFields.Any) w.SaveFields.Hash(ref h); }),

        // only once a variable was set
        ("variables", static (World w, ref StateHasher h) => { if (w.Variables.Count > 0) w.Variables.Hash(ref h); }),

        // only once a terrain patch is in force
        ("terrain patches", static (World w, ref StateHasher h) => { if (w.Terrain.Any) w.Terrain.Hash(ref h); }),

        // only once a map patch is in force
        ("map patches", static (World w, ref StateHasher h) => { if (w.Maps.Any) w.Maps.Hash(ref h); }),

        // only once a map feature zone is edited
        ("map features", static (World w, ref StateHasher h) => { if (w.MapFeatures.Any) w.MapFeatures.Hash(ref h); }),

        // only once fog volumes are edited
        ("fog volumes", static (World w, ref StateHasher h) => { if (w.FogVolumes.Any) w.FogVolumes.Hash(ref h); }),

        // only while a code mod's world state has a value
        ("mod states", static (World w, ref StateHasher h) => w.HashModStates(ref h)),

        // only while house listings exist (active or pending)
        ("house market", static (World w, ref StateHasher h) => w.HouseMarket.Hash(ref h)),

        // only while a house was bought on the market or a reclaim is under notice
        ("house reclaims", static (World w, ref StateHasher h) => w.Players.Reclaims.Hash(ref h)),

        // only while a house is rented out
        ("house leases", static (World w, ref StateHasher h) => w.Players.Leases.Hash(ref h)),

        // only while an inn rental rate, link or lease exists
        ("inn rentals", static (World w, ref StateHasher h) => w.Players.InnRentals.Hash(ref h)),

        // only once dedicated-server property upkeep has initialized or stored carries
        ("property upkeep", static (World w, ref StateHasher h) => w.Players.Upkeep.Hash(ref h)),

        ("systems", static (World w, ref StateHasher h) => w.HashSystems(ref h)),
        ("hook faults", static (World w, ref StateHasher h) => w.HashHookFaults(ref h)),
    ];

    /// <summary>
    /// The names of the parts of <see cref="StateHash"/>, in hashing order (<see cref="StatePartHash"/>).
    /// </summary>
    internal static IReadOnlyList<string> StatePartNames { get; } = [.. StateParts.Select(p => p.Name)];

    /// <summary>
    /// A hash of the canonical state after the last tick: the tick number, every character's state in slot order and the free list. Equal worlds give
    /// equal hashes at any thread count.
    /// </summary>
    public ulong StateHash()
    {
        var h = new StateHasher();
        h.Add(Seed);
        if (_freshRolls != 0) h.Add(_freshRolls);
        h.Add(Tick);
        if (ClockTick != Tick) h.Add(ClockTick);
        foreach (var (_, part) in StateParts) part(this, ref h);

        return h.Value;
    }

    /// <summary>
    /// One part of <see cref="StateHash"/> hashed on its own (part <paramref name="part"/> of <see cref="StatePartNames"/>), so two runs that differ
    /// can name the parts that do. During a tick it hashes the state as it stands (<see cref="AfterPhase"/>).
    /// </summary>
    internal ulong StatePartHash(int part)
    {
        var h = new StateHasher();
        StateParts[part].Hash(this, ref h);
        return h.Value;
    }

    /// <summary>
    /// The player's sites and towns' part of <see cref="StateHash"/>.
    /// </summary>
    void HashBuildings(ref StateHasher h)
    {
        if (Buildings.Count > 0 || Buildings.Towns.Count > 0) Buildings.Hash(ref h);
    }

    /// <summary>
    /// The code mods' world states' part of <see cref="StateHash"/>.
    /// </summary>
    void HashModStates(ref StateHasher h)
    {
        if (ModStatesOrNull is { Count: > 0 } modStates) modStates.Hash(ref h);
    }

    /// <summary>
    /// The hashed systems' part of <see cref="StateHash"/> (<see cref="IStateHashed"/>), in system order.
    /// </summary>
    void HashSystems(ref StateHasher h)
    {
        foreach (var s in _systems) if (s is IStateHashed hashed) hashed.Hash(ref h);
    }

    /// <summary>
    /// The code mod hooks' faults' part of <see cref="StateHash"/>: each hook adds its disabled or faulted entries, nothing while none failed.
    /// </summary>
    void HashHookFaults(ref StateHasher h)
    {
        foreach (var holder in _hookHolders) holder.HashFaults(ref h);
        Decisions.HashFaults(ref h);
        ModFaults.HashFaults(ref h);
    }

    /// <summary>
    /// Stops the worker pool.
    /// </summary>
    public void Dispose()
    {
        _pool.Dispose();

        // Stats held by a mod must not keep a discarded world alive.
        if (Characters.Watch?.Of(this) != true) return;

        Characters.Watch.WatchEffects(false);
        Bodies.ExperienceFilters.UnbindAll(this);
        Characters.Watch = null;
    }
}
