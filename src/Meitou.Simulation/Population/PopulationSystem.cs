using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation.Population;

/// <summary>
/// Zone activation and town residents (docs/game/game-loop.md "Update, threads and budget", factions-squads-towns.md 6.4). The active zones are the
/// loaded ones (<see cref="RefreshLoaded"/>): the 3 x 3 block round the camera's focus (a <see cref="FocusCommand"/>) and the box of +-340 units
/// round each player character, with a ring of one more zone when <c>Fast zone hopping</c> is on (<see cref="ZoneActivation"/>). A placed town in an
/// active zone gets its resident squads (squad factory, then characters rolled by the generator); when its zone is no longer active for
/// <see cref="PopulationSettings.TownUnloadGraceSeconds"/> its characters are removed (the original turns the squads into abstract "unloaded" ones,
/// which the AI stage will do). The characters are built on a background thread when <see cref="PopulationSettings.Background"/> is set and taken in
/// at the first tick after they are ready.
/// <para>Residents (docs/game/factions-squads-towns.md "Town residents"): the resident table (<see cref="ResidentHomes.Entries"/>) is housed in the
/// town's buildings and each squad made at a node of its home (<c>PopulationHomes.cs</c>); a town without building data puts each entry's v0 squads
/// at random spots within <see cref="PopulationSettings.PlacementRadiusShare"/> of the town radius round its placed position, on dry ground (engine
/// choice). Bar squads, the roaming squads (<c>PopulationRoaming.cs</c>) and the wild, homeless squads and nests (<c>PopulationWild.cs</c>), are made
/// here too.</para>
/// </summary>
public sealed partial class PopulationSystem : ITickSystem, Bodies.ICharacterDeathObserver, IDisposable
{
    /// <summary>
    /// The population's data.
    /// </summary>
    readonly PopulationData _data;
    /// <summary>
    /// The population's settings.
    /// </summary>
    readonly PopulationSettings _settings;
    /// <summary>
    /// Assembles the characters made (race, stats, medical state, inventory, fighter).
    /// </summary>
    readonly CharacterAssembly _assembly;
    /// <summary>
    /// Each site's resident state, by site index.
    /// </summary>
    SiteState[] _states;

    /// <summary>
    /// Apply the last admin selection in the slow world, where withdrawing residents is safe.
    /// </summary>
    Progression.DebugHubTier? _hubTier;

    /// <summary>
    /// The zones the towns are centred in (a town is made when its zone is active).
    /// </summary>
    readonly HashSet<ZoneCoordinate> _centres;
    /// <summary>
    /// The towns built and ready to be taken in at the next tick.
    /// </summary>
    readonly ConcurrentQueue<BuiltTown> _built = new();
    /// <summary>
    /// Whether a town the build thread has finished waits for the next tick to take it in (what a test waits on, instead of an unknown time).
    /// </summary>
    internal bool TownBuilt => !_built.IsEmpty;

    /// <summary>
    /// Sorted staging list of built towns waiting to be committed (at most one per play tick to avoid multi-town spawn spikes).
    /// </summary>
    readonly List<BuiltTown> _readyTowns = [];
    /// <summary>
    /// Town sites currently mid-commit across ticks outside the loading screen, in start order (<see cref="CommitTownStep"/>).
    /// </summary>
    readonly List<int> _committingSites = [];
    /// <summary>
    /// Maximum town buildings registered per tick outside the loading screen (<see cref="CommitTownStep"/>).
    /// </summary>
    const int RegisterBuildingsPerTick = 5;
    /// <summary>
    /// Maximum town squads spawned per tick outside the loading screen (<see cref="CommitTownStep"/>).
    /// </summary>
    const int SpawnSquadsPerTick = 4;
    /// <summary>
    /// The build thread's work queue (null: built on the tick's thread, <see cref="PopulationSettings.Background"/> off).
    /// </summary>
    readonly BlockingCollection<PopulationBuild>? _work;
    /// <summary>
    /// The build thread (null without <see cref="_work"/>).
    /// </summary>
    readonly Thread? _worker;
    /// <summary>
    /// The camera's focus of the last <see cref="FocusCommand"/> (null: none yet).
    /// </summary>
    Vector3? _focus;

    /// <summary>
    /// The zones active as of the last look (the loaded ones), and the set the next look fills (swapped, so a look allocates nothing; the host reads
    /// ActiveZones within a frame only).
    /// </summary>
    HashSet<ZoneCoordinate> _active = [], _spareActive = [];

    /// <summary>
    /// The player's living characters, whose box is asked for at each look, and the zones of that box (a scratch set).
    /// </summary>
    readonly List<Vector3> _players = [];
    /// <summary>
    /// The zones of the player's box (see <see cref="_players"/>).
    /// </summary>
    readonly HashSet<ZoneCoordinate> _boxZones = [];

    /// <summary>
    /// Where the human factions' characters stand and the areas of their boxes (a server's world only, <see cref="WorldSettings.Server"/>).
    /// </summary>
    readonly ZoneAnchors _anchors = new();
    /// <summary>
    /// The seats' cameras and which of them count (a server's world only).
    /// </summary>
    readonly SeatCameras _cameras = new();
    /// <summary>
    /// The squads of the human factions no seat plays, put to sleep after a while (a server's world only).
    /// </summary>
    readonly OfflineSleepers _sleepers = new();
    /// <summary>
    /// The server's vendor respawn (<see cref="World.VendorRespawn"/>): town shops without their vendor for a game day get a new one.
    /// </summary>
    readonly ShopVendorRespawn _vendors;
    /// <summary>
    /// The daily restock of animals sold by resident and roaming traders.
    /// </summary>
    readonly AnimalRestock _animalRestock;
    /// <summary>
    /// The server's boss respawn (<see cref="World.BossRespawnHours"/>): unique characters dead or held for that long are made again.
    /// </summary>
    readonly BossRespawn _bosses;
    /// <summary>
    /// The server's boss guards (<see cref="World.BossGuardFactor"/>): a living boss's guards at home are multiplied and made again.
    /// </summary>
    readonly BossGuards _guards;
    /// <summary>
    /// The server's nest respawn (<see cref="World.NestRespawnHours"/>): nests wiped out for that long stand again.
    /// </summary>
    readonly NestRespawn _nestRespawn;
    /// <summary>
    /// The server's bar recruit respawn (<see cref="World.BarRecruitRespawnHours"/>): depleted generic bar squads are replenished.
    /// </summary>
    readonly BarRecruitRespawn _barRecruits;
    /// <summary>
    /// The server's NPC redress (<see cref="World.NpcRedressHours"/>): NPCs players stripped get gear of their record again.
    /// </summary>
    readonly NpcRedress _redress;

    /// <summary>
    /// Dedicated server prosthetics and stranded residents.
    /// </summary>
    readonly NpcRecovery _recovery;

    /// <summary>
    /// Dedicated server town population targets.
    /// </summary>
    readonly TownReplenishment _replenishment;
    /// <summary>
    /// The server's loot respawn for camps (<see cref="World.LootRespawnHours"/>): a camp's items that are gone are laid again.
    /// </summary>
    readonly CampLootRespawn _campLoot;
    /// <summary>
    /// Dedicated server rule tying guarded lab container refills to spider defender restoration (<see cref="World.GuardLabLoot"/>).
    /// </summary>
    readonly LabLootGuard _labLootGuard;
    /// <summary>
    /// The zones of the other seats' camera blocks (a scratch set, a server's world only).
    /// </summary>
    readonly HashSet<ZoneCoordinate> _seatBlockZones = [];

    /// <summary>
    /// The original's loaded zones (ZoneLoad): each zone with the tick until which its latest request keeps it loaded (RefreshLoaded).
    /// </summary>
    readonly Dictionary<ZoneCoordinate, long> _loadedUntil = [];
    /// <summary>
    /// When the zones were first visited, against since when they are asked for.
    /// </summary>
    internal ZoneVisits Visits { get; } = new();
    /// <summary>
    /// The zone the 3 x 3 block round the camera is centred on (null: none yet; recentred when the camera strays).
    /// </summary>
    ZoneCoordinate? _loadCentre;
    /// <summary>
    /// The loose items that go with their zone when it unloads.
    /// </summary>
    readonly Items.GroundItemUnload _itemUnload = new();

    /// <summary>
    /// The GAMESTATE_TOWN key of a town whose new residents are still to be made (the original makes them in the load that replaced the town, so it
    /// writes none; the game ignores the key).
    /// </summary>
    public const string OverridePendingKey = "meitou override pending";
    /// <summary>
    /// The override entries, their answers, the holds and the versions held (<see cref="TownOverrides"/>).
    /// </summary>
    readonly TownOverrides _overrides;
    /// <summary>
    /// The levels of the placed towns of the player's faction (<see cref="TownLevels"/>).
    /// </summary>
    readonly TownLevels _levels;
    /// <summary>
    /// The live counts for player outposts, separate from the levels kept for placed towns.
    /// </summary>
    readonly OutpostLevels _outpostLevels = new();
    /// <summary>
    /// Seats that closed build mode this tick (<see cref="Construction.BuildModeClosed"/>): their town levels are recalculated in
    /// <see cref="SlowWorld"/>, once this tick's placements are in, as the original's close follows its commit.
    /// </summary>
    readonly List<int> _buildModeClosedSeats = [];
    /// <summary>
    /// Whether a loaded save's pending overrides were read (<see cref="RestoreOverrides"/>).
    /// </summary>
    bool _overridesRestored;
    /// <summary>
    /// The world the population runs in (taken at each <see cref="Inputs"/>): the state hash covers its platoons of an older version
    /// (<see cref="HashOutdated"/>).
    /// </summary>
    World? _world;

    /// <summary>
    /// A town site's resident state: its status, the tick it unloads at, its load number and its squads.
    /// </summary>
    sealed class SiteState(WildSquadSites? wild = null, int site = -1)
    {
        /// <summary>
        /// Where its residents are in their life.
        /// </summary>
        public SiteStatus Status;
        /// <summary>
        /// The tick at which its residents are removed (-1: not unloading).
        /// </summary>
        public long UnloadAtTick = -1;
        /// <summary>
        /// The number of its latest load: a build of an older one is dropped when it arrives.
        /// </summary>
        public long LoadId;
        /// <summary>
        /// Its resident squads' ids.
        /// </summary>
        public readonly SiteSquads Squads = new(wild, site);
        /// <summary>
        /// A nest's top-up is being built.
        /// </summary>
        public bool Pending;
        /// <summary>
        /// The nest rolls used since it loaded (a top-up's keys follow them).
        /// </summary>
        public int Made;
        /// <summary>
        /// A sector's squads asked for at its load and not spawned yet (counted in the island's load, <see cref="IslandRoom"/>).
        /// </summary>
        public int Planned;

        /// <summary>
        /// Scratch for a map count. Cleared for each nest on every refresh, never saved or used by spawn decisions.
        /// </summary>
        public (bool Known, int Members, int Squads) MapCount;
        /// <summary>
        /// Replaced, its new residents not made yet (the original's <c>updatedTownOverrides</c>; saved as <see cref="OverridePendingKey"/> when
        /// <see cref="OverrideSaved"/>).
        /// </summary>
        public bool Repopulate;
        /// <summary>
        /// Its pending change (<see cref="Repopulate"/>) was made away from its zone's load (off screen, by a code mod, or read from a save): its
        /// residents are made at its next load whatever gates the load's own choice.
        /// </summary>
        public bool SwitchedAway;
        /// <summary>
        /// The tick from which a nest waits for the navmesh its layout looks at (<see cref="WaitedForLayout"/>; -1: not waiting).
        /// </summary>
        public long LayoutWaitFrom = -1;
        /// <summary>
        /// The tick of the last look at which it still waited.
        /// </summary>
        public long LayoutWaitSeen;
        /// <summary>
        /// In-progress multi-tick commit state when town registration and squad spawning are amortized outside the loading screen.
        /// </summary>
        public PendingCommit? PendingTown;
    }

    /// <summary>
    /// Tracks incremental progress of a town commit spread across ticks outside the loading screen.
    /// </summary>
    sealed class PendingCommit
    {
        /// <summary>
        /// Built town payload waiting to finish spawning.
        /// </summary>
        public required BuiltTown Town;
        /// <summary>
        /// Index of the next squad in <see cref="BuiltTown.Squads"/> to spawn.
        /// </summary>
        public int SquadCursor;
        /// <summary>
        /// Whether all town fixtures and sight entries have finished registering.
        /// </summary>
        public bool FixturesDone;
        /// <summary>
        /// Whether camp setup, artifacts, homes and visited zones have been applied.
        /// </summary>
        public bool PreambleDone;
    }

    /// <summary>
    /// Makes the system over the population data (and its settings: the defaults when null), with the build thread when
    /// <see cref="PopulationSettings.Background"/> is set.
    /// </summary>
    public PopulationSystem(PopulationData data, PopulationSettings? settings = null)
    {
        this._data = data;
        this._settings = settings ?? new PopulationSettings();
        _assembly = new CharacterAssembly(data);
        _states = new SiteState[data.Sites.Count];
        for (int i = 0; i < _states.Length; i++) _states[i] = new SiteState();
        _centres = [.. data.Sites.Select(s => s.Zone)];
        KeepRoamers = this._settings.KeepRoamers;
        OffscreenFights = this._settings.OffscreenFights;
        OffscreenHealing = this._settings.OffscreenHealing;
        CampaignAncestorsOnce = this._settings.CampaignAncestorsOnce;
        KeepCampaignClocks = this._settings.KeepCampaignClocks;
        KeepWild = this._settings.KeepWild;
        ResidentSchedule = this._settings.ResidentSchedule;
        KeepDowned = this._settings.KeepDowned;
        OffscreenOverrides = this._settings.OffscreenOverrides;
        _overrides = new TownOverrides(_data.Db);
        _levels = new TownLevels(_data);
        _live = new WorldStates(data.Db, data.Relations);
        _vendors = new ShopVendorRespawn(this, data);
        _animalRestock = new AnimalRestock(this, data, _vendors);
        _bosses = new BossRespawn(this, data);
        _guards = new BossGuards(this, data, _bosses, _vendors);
        _nestRespawn = new NestRespawn(this, data, this._settings);
        _barRecruits = new BarRecruitRespawn(this, data);
        _redress = new NpcRedress(this, data, _assembly);
        _recovery = new NpcRecovery(this, data);
        _replenishment = new TownReplenishment(this, data, _vendors, _bosses);
        _campLoot = new CampLootRespawn(this);
        _labLootGuard = new LabLootGuard(this, data, _bosses);
        if (!this._settings.Background) return;
        _work = [];
        _worker = new Thread(BuildPopulation) { IsBackground = true, Name = "Meitou.Sim population" };
        _worker.Start();
    }

    /// <summary>
    /// Runs each build independently so one broken spawn cannot stop subsequent loads.
    /// </summary>
    void BuildPopulation()
    {
        Platform.LinuxAffinity.PinCurrentToBackground();
        foreach (var job in _work!.GetConsumingEnumerable()) job.Run();
    }

    /// <summary>
    /// The off-screen switches (<see cref="PopulationSettings.KeepRoamers"/> and the next two), changed live by the host.
    /// </summary>
    public bool KeepRoamers { get; set; }
    /// <summary>
    /// The off-screen fights switch (<see cref="PopulationSettings.OffscreenFights"/>), changed live by the host.
    /// </summary>
    public bool OffscreenFights { get; set; }
    /// <summary>
    /// The off-screen healing switch (<see cref="PopulationSettings.OffscreenHealing"/>), changed live by the host.
    /// </summary>
    public bool OffscreenHealing { get; set; }
    /// <summary>
    /// The campaign inheritance switch (<see cref="PopulationSettings.CampaignAncestorsOnce"/>), changed live by the host.
    /// </summary>
    public bool CampaignAncestorsOnce { get; set; }

    /// <summary>
    /// The raid clocks switch (<see cref="PopulationSettings.KeepCampaignClocks"/>), changed live by the host; read when a save is written or read.
    /// </summary>
    public bool KeepCampaignClocks { get; set; }
    /// <summary>
    /// The wild-squad switch (<see cref="PopulationSettings.KeepWild"/>), changed live by the host.
    /// </summary>
    public bool KeepWild { get; set; }
    /// <summary>
    /// The residents' schedule switch (<see cref="PopulationSettings.ResidentSchedule"/>), changed live by the host.
    /// </summary>
    public bool ResidentSchedule { get; set; }
    /// <summary>
    /// The knocked-out members' switch (<see cref="PopulationSettings.KeepDowned"/>), changed live by the host.
    /// </summary>
    public bool KeepDowned { get; set; }
    /// <summary>
    /// The off-screen town override switch (<see cref="PopulationSettings.OffscreenOverrides"/>), changed live by the host.
    /// </summary>
    public bool OffscreenOverrides { get; set; }

    /// <summary>
    /// Game hours a town must have been unloaded for its residents to come back where their schedule puts them (engine choice: a quick reload changes
    /// nothing).
    /// </summary>
    public const double ScheduleAfterHours = 1;

    /// <summary>
    /// The world states of this world, answered live (see <see cref="States"/>).
    /// </summary>
    readonly WorldStates _live;
    /// <summary>
    /// The world states the population's spawns and campaigns read: the data's fixed ones when it has any, else the live ones of this world
    /// (<see cref="WorldStates"/>).
    /// </summary>
    public IWorldStates States => ReferenceEquals(_data.States, IWorldStates.None) ? _live : _data.States;

    /// <summary>
    /// The world states a platoon's squad is made by, the ones it was planned with: for one made for a campaign against a human faction as that
    /// faction sees them, the same answers that let the campaign start (<see cref="WorldStatesPass"/>); else the shared ones.
    /// </summary>
    IWorldStates StatesOf(Platoon p) => IWorldStates.SeenBy(States, p.PlannedAgainst);

    /// <summary>
    /// The live world states take the unique table, the player's faction, the code mods' values and the world's variables (serial; every tick, again
    /// after a look's unique refresh, and before the loading screen's builds).
    /// </summary>
    void RefreshStates(World world)
    {
        int player = _data.PlayerFactionOf(world);
        _live.Refresh(world.Uniques, player, world.ModStatesOrNull, world.Variables, world.Players.Mode == PlayerMode.FreeClans);
    }

    /// <summary>
    /// Whether the tick takes every build and drains the roaming and wild queues at once (set behind the loading screen).
    /// </summary>
    bool _drainAll;

    /// <summary>
    /// The population's data.
    /// </summary>
    public PopulationData Data => _data;
    /// <summary>
    /// The population's settings.
    /// </summary>
    public PopulationSettings Settings => _settings;
    /// <summary>
    /// Where the residents of site <paramref name="site"/> are in their life.
    /// </summary>
    public SiteStatus StatusOf(int site) => _states[site].Status;
    /// <summary>
    /// The zones active as of the last look: the loaded zones (<see cref="RefreshLoaded"/>), where the squads, the items and the navmesh are kept.
    /// </summary>
    public IReadOnlyCollection<ZoneCoordinate> ActiveZones => _active;
    /// <summary>
    /// The zones of the player's boxes as of the last look (<see cref="AskPlayerBoxes"/>): where the player's characters and platoons stand and are
    /// about to walk into. May hold zones off the grid, which are never asked for. Refilled at each look: read between ticks only.
    /// </summary>
    internal IReadOnlyCollection<ZoneCoordinate> PlayerZones => _boxZones;
    /// <summary>
    /// The camera's focus of the last <see cref="FocusCommand"/> (null: none yet).
    /// </summary>
    public Vector3? Focus => _focus;
    /// <summary>
    /// The focus of seat <paramref name="seat"/>'s camera (null: none yet): <see cref="Focus"/> for seat 0, the seat's own camera on a server for
    /// another seat (<see cref="SeatCameras"/>).
    /// </summary>
    public Vector3? FocusOf(int seat) => seat == 0 ? _focus : _cameras.FocusOf(seat);
    /// <summary>
    /// The camera's load is under way, as the original shows its <c>Loading...</c> panel: from a move of the loaded block
    /// (<see cref="Recentres"/>) until every requested zone is loaded (docs/game/game-loop.md "Loading pause").
    /// </summary>
    public bool CameraLoading { get; private set; }

    /// <summary>
    /// Enables simulation sub-span diagnostics when <c>MEITOU_SIM_DIAG=1</c>.
    /// </summary>
    static readonly bool SimDiag = Environment.GetEnvironmentVariable("MEITOU_SIM_DIAG") == "1";

    /// <summary>
    /// Converts two <see cref="Stopwatch"/> timestamps into elapsed milliseconds.
    /// </summary>
    static double ElapsedMs(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// The commands and the population's start of a tick: the artifacts, formations and forced speeds set up once, the camera's focus, the builds
    /// taken in.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        _world = world;
        EnsureArtifacts(world);
        RestoreOverrides(world);
        world.Players.Relations ??= _data.Relations;
        world.FactionFormations ??= [.. _data.Factions.Select(f => f.SquadFormation)];
        world.ForcedSpeeds ??= _data.Db.OfType(FcsRecordType.SquadTemplate).Concat(_data.Db.OfType(FcsRecordType.UniqueSquadTemplate))
            .Where(r => SquadTemplate.ForceSpeedOf(r) is >= 0 and < Squad.NoForceSpeed).ToDictionary(r => r.StringId,
                r => (byte)SquadTemplate.ForceSpeedOf(r));
        ClanMembership.Step(world);
        Construction.PropertyTransfers.Step(world);
        world.HouseMarket.Step(world, _data);
        world.Players.Reclaims.Step(world, _data);
        world.Players.Leases.Step(world, _data);
        world.Players.InnRentals.Step(world, _data);
        world.Players.Upkeep.Step(world, _data, this);
        Diplomacy.Step(world, _data);
        ClanDissolution.Step(world, _data);
        world.Players.Coalitions.Step(world, _data);
        world.Players.Wars.Step(world, _data);
        world.Players.BossClaims.Step(world);
        Leadership.Step(world);
        world.Projects.StepArena(world, this);
        foreach (var c in commands)
        {
            if (c is FocusCommand f) NoteFocus(world, f);
            else if (c is DebugSpawn spawn) SpawnDebug(world, spawn);
            else if (c is DebugSpawnSquad squad) SpawnDebugSquad(world, squad);
            else if (c is DebugResetPopulation) _resetAsked = true;
            else if (SessionCommands.Is(c)) SessionCommands.Apply(world, this, _data, c);
            else if (c is ClanCommand clan) ClanMembership.Apply(world, _data, clan);
            else if (c is Progression.ArenaOrder or Progression.ArenaAdmin) world.Projects.ArenaCommand(world, this, c);
            else if (c is Progression.DebugHubTier tier) _hubTier = tier;
            else if (c is Progression.ProjectOrder project) world.Projects.Apply(world, this, project);
            else if (c is Trading.ExchangeCommand trade) world.Players.Exchange.Apply(world, _data, trade);
            else if (c is Trading.ShopOrderCommand shopOrder) world.Players.Exchange.ApplyOrder(world, _data, shopOrder);
            else if (c is Trading.SetShopSign sign) Trading.ShopSigns.Set(world, _data, sign);
            else if (c is Construction.PropertyCommand property) Construction.PropertyTransfers.Apply(world, _data, property);
            else if (Construction.HouseMarket.Is(c)) world.HouseMarket.Apply(world, _data, c);
            else if (c is Construction.EndLeaseCommand endLease) world.Players.Leases.Apply(world, _data, endLease);
            else if (c is Construction.SetInnRentCommand or Construction.LinkInnChestCommand or Construction.RentInnUnitCommand
                    or Construction.EndInnLeaseCommand)
                world.Players.InnRentals.Apply(world, _data, c);
            else if (c is Construction.HouseReclaimCommand or Construction.HouseReclaimCancelCommand) world.Players.Reclaims.Apply(world, _data, c);
            else if (c is DiplomacyCommand diplomacy) Diplomacy.Apply(world, _data, diplomacy);
            else if (c is CoalitionCommand coalition) world.Players.Coalitions.Apply(world, _data, coalition);
            else if (c is TacticalPingCommand ping) world.Players.Coalitions.ApplyPing(world, _data, ping);
            else if (c is WarBlocCommand warBloc) world.Players.Wars.Apply(world, _data, warBloc);
            else if (c is LeadershipCommand leadership) Leadership.Apply(world, leadership);
            else if (c is ReleaseCarriedCommand release) ClanShield.Release(world, release);
            else if (c is Construction.BuildModeClosed)
            {
                if (!_buildModeClosedSeats.Contains(c.Seat)) _buildModeClosedSeats.Add(c.Seat);
            }
        }

        // A clan the commands founded or seated has its owner from this tick on.
        Leadership.Step(world);
        long tCmd = SimDiag ? Stopwatch.GetTimestamp() : 0;

        while (_built.TryDequeue(out var b)) _readyTowns.Add(b);
        if (_readyTowns.Count > 1) _readyTowns.Sort(static (a, b) => a.Site.CompareTo(b.Site));
        bool drain = _drainAll || world.LoadingScreen;
        int committed = drain ? FlushPendingSpawns(world) : StepPendingCommits(world);

        long tCommit = SimDiag ? Stopwatch.GetTimestamp() : 0;
        int roamCount = 0, wildCount = 0;
        if (_drainAll)
        {
            while (DrainRoamers(world)) roamCount++;
            while (DrainWild(world)) wildCount++;
        }
        else if (DrainRoamers(world)) roamCount = 1;
        else if (DrainWild(world)) wildCount = 1;

        long tDrain = SimDiag ? Stopwatch.GetTimestamp() : 0;
        while (world.Characters.LimbsChanged.TryDequeue(out var cut))
        {
            if (world.Characters.Cold(cut.Character) is not { } cold) continue;

            // a severed leg may close the boots (FUN_14064edc0 -> validateInventorySections)
            if (cut.Limb is 2 or 3) InventoryCommands.ValidateSections(world, cut.Character, cold);
            _assembly.RefreshEquipment(cold);
            if (cut.Drops) DropSeveredLimb(world, cut.Character, cold, cut.Limb);
        }

        if (SimDiag)
        {
            long tEnd = Stopwatch.GetTimestamp();
            double totalMs = ElapsedMs(t0, tEnd);
            if (totalMs >= 0.5)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"simdiag   pop.inputs tick={world.Tick} total={totalMs:F2}ms cmd={ElapsedMs(t0, tCmd):F2} commit={ElapsedMs(tCmd, tCommit):F2}(n={committed}) drain={ElapsedMs(tCommit, tDrain):F2}(r={roamCount},w={wildCount}) limbs={ElapsedMs(tDrain, tEnd):F2}"));
            }
        }
    }

    /// <summary>
    /// Advances at most one in-progress or queued town commit step for the current play tick, skipping ticks that run periodic
    /// <see cref="TickPhases.PopulationCheck"/> work so town commits do not stack onto roaming/zone checks. With none, a step of a far town with a
    /// house of a human faction (<see cref="StepHouseTown"/>).
    /// </summary>
    int StepPendingCommits(World world)
    {
        if (_settings.CheckEveryTicks > 1 && world.Beat(_settings.CheckEveryTicks, TickPhases.PopulationCheck)) return 0;

        if (_committingSites.Count > 0)
        {
            int site = _committingSites[0];
            if (CommitTownStep(world, site, RegisterBuildingsPerTick, SpawnSquadsPerTick)) _committingSites.RemoveAt(0);
            return 1;
        }

        for (int i = 0; i < _readyTowns.Count;)
        {
            var b = _readyTowns[i];
            var state = _states[b.Site];
            if (state.Status != SiteStatus.Loading || state.LoadId != b.LoadId)
            {
                _readyTowns.RemoveAt(i);
                continue;
            }

            _readyTowns.RemoveAt(i);
            CommitTown(world, b, state, drain: false);
            return 1;
        }

        StepHouseTown(world);
        return 0;
    }

    /// <summary>
    /// Synchronously finishes all in-progress and queued town commits (used behind the loading screen).
    /// </summary>
    int FlushPendingSpawns(World world)
    {
        int flushed = FlushPartialSpawns(world);
        for (int i = 0; i < _readyTowns.Count;)
        {
            var b = _readyTowns[i];
            var state = _states[b.Site];
            _readyTowns.RemoveAt(i);
            if (state.Status != SiteStatus.Loading || state.LoadId != b.LoadId) continue;

            CommitTown(world, b, state, drain: true);
            flushed++;
        }

        return flushed;
    }

    /// <summary>
    /// Synchronously finishes any towns currently mid-spawn so save capture never observes a half-spawned town.
    /// </summary>
    internal int FlushPartialSpawns(World world)
    {
        if (_committingSites.Count == 0) return 0;

        int flushed = 0;
        for (int i = 0; i < _committingSites.Count; i++)
        {
            CommitTownStep(world, _committingSites[i], int.MaxValue, int.MaxValue);
            flushed++;
        }

        _committingSites.Clear();
        return flushed;
    }

    /// <summary>
    /// The RACE <c>severed limbs</c> item of <paramref name="limb"/> on the ground, if the race has one for it
    /// (docs/game/character-stats.md "Limb replacements and robots"). The original drops it at the limb's <c>bone name 2</c> and lets
    /// physics take it; here it lies flat beside the character on that side (an engine choice), turned by a roll of the tick, and the host
    /// drops it from that bone's place (<see cref="FallSource"/>).
    /// </summary>
    void DropSeveredLimb(World world, int slot, CharacterCold cold, int limb)
    {
        // The first entry of the slot whose record exists (FUN_14064edc0: one whose target did not resolve is skipped, and with none nothing drops;
        // the stump and wound stay).
        ItemInstance? item = null;
        foreach (var severed in cold.Race?.SeveredLimbs ?? [])
            if (severed.Slot == limb && (item = _data.Items.Create(severed.TargetStringId)) is not null) break;
        if (item is null) return;
        ref readonly var hot = ref world.Characters.Next[slot];
        float side = limb is 0 or 2 ? -1 : 1, forward = limb < 2 ? 0.5f : -1.5f;
        var right = new Vector3(StrictMathF.Cos(hot.Yaw), 0, -StrictMathF.Sin(hot.Yaw));
        var ahead = new Vector3(StrictMathF.Sin(hot.Yaw), 0, StrictMathF.Cos(hot.Yaw));
        float yaw = Rng.Float(Rng.Hash(world.Seed, (ulong)slot, RngPurpose.Loot, (ulong)world.Tick)) * MathF.Tau;

        var at = LimbSpot(world, hot.Position, right * (5 * side) + ahead * forward);

        // The stump: the part of the limb's slot and its bone name 2 (BodyPartTemplate.BoneName2; FUN_14064edc0 reads it for the item's pose).
        string? stump = cold.Medical?.Parts.FirstOrDefault(p => p.Template.LimbSlot == limb)?.Template.BoneName2;
        world.GroundItems.Drop(item, at, yaw,
            stump is { Length: > 0 } bone
                ? new FallSource(world.Characters.IdOf(slot), bone, world.Tick, cold.Appearance?.SkinToneParameter ?? default)
                : null);
    }

    /// <summary>
    /// Where a severed limb lies: on the floor at or next to <paramref name="from"/> + <paramref name="offset"/> within
    /// <see cref="MovementSystem.FloorSlack"/> of the character's height (a drop beside a character on a slope or a step would otherwise hang at its
    /// feet's height), else next to the character, else at its own place. The ground under the spot alone was the storey below wherever the spot was
    /// off the character's floor: past a storey's edge, or in the hole a rack or bed cuts in the floor's navmesh.
    /// </summary>
    static Vector3 LimbSpot(World world, Vector3 from, Vector3 offset)
    {
        var walk = world.Walkability;
        var at = from + offset;
        // Inside an intact building, land on the building's floor rather than an exterior map feature or terrain layer poking through the room.
        if (world.Sight.PlaceAt(from) >= 0)
        {
            if (world.Sight.RoomFloorAt(at, from.Y + 2) is { } roomAt) return new Vector3(at.X, roomAt, at.Z);
            if (world.Sight.RoomFloorAt(from, from.Y + 2) is { } roomFrom) return new Vector3(from.X, roomFrom, from.Z);
        }
        if (walk.FloorNear(at.X, at.Z, from.Y, MovementSystem.FloorSlack) is { } nearAt) return nearAt;
        if (walk.FloorNear(from.X, from.Z, from.Y, MovementSystem.FloorSlack) is { } nearFrom) return nearFrom;
        if (walk.SeatHeight(from.X, from.Z, from.Y) is { } seated && seated <= from.Y + 2) return new Vector3(from.X, seated, from.Z);
        return new Vector3(from.X, walk.GroundHeight(from.X, from.Z, from.Y), from.Z);
    }

    /// <summary>
    /// The population's slow-world step: a closed build mode's level recalculated, factions met, nests topped up, the world states refreshed and
    /// towns discovered every tick; on every <see cref="PopulationSettings.CheckEveryTicks"/> the zones, towns (with their overrides off screen),
    /// squads and campaigns, in one tick or, on a server, each on its own (<see cref="TickPhases.ServerSquads"/>).
    /// </summary>
    public void SlowWorld(World world)
    {
        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        if (_buildModeClosedSeats.Count > 0)
        {
            foreach (int seat in _buildModeClosedSeats) RecalculateLevelAtFocus(world, seat);

            _buildModeClosedSeats.Clear();
        }

        if (_resetAsked) ResetPopulation(world);
        _resetAsked = false;
        if (_hubTier is { } tier)
        {
            _hubTier = null;
            world.Projects.SetTier(world, this, tier);
        }

        MeetFactions(world);
        TopUpNest(world);

        // The original answers a world state from the live unique table (FUN_1409a7e00), so the copy is taken every tick (cheap while nothing
        // changed), not at the look.
        RefreshStates(world);
        TickDiscover(world);
        long tEarly = SimDiag ? Stopwatch.GetTimestamp() : 0;
        bool spread = world.Settings.Server is not null;
        int every = _settings.CheckEveryTicks;
        bool check = world.Beat(every, TickPhases.PopulationCheck);

        if (check) CheckTowns(world);
        else StartWildBuilds(world);

        long tTowns = SimDiag ? Stopwatch.GetTimestamp() : 0;
        if (spread) StepSquadSlice(world);
        else if (check) StepSquads(world);

        long tSquads = SimDiag ? Stopwatch.GetTimestamp() : 0;
        CheckRoaming(world, check, spread);

        long tRoaming = SimDiag ? Stopwatch.GetTimestamp() : 0;
        if (spread ? world.Beat(every, TickPhases.ServerPopulationRest) : check) FinishCheck(world);
        else if (_wars is not null) StepWarManager(world);

        if (SimDiag) LogPopulationSlow(world, t0, tEarly, tTowns, tSquads, tRoaming, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Logs the actual population phases of a tick, including the independently scheduled server work.
    /// </summary>
    static void LogPopulationSlow(World world, long start, long early, long towns, long squads, long roaming, long end)
    {
        double totalMs = ElapsedMs(start, end);
        if (totalMs < 0.5) return;

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"simdiag   pop.slow tick={world.Tick} total={totalMs:F2}ms early={ElapsedMs(start, early):F2} towns={ElapsedMs(early, towns):F2} "
            + $"squads={ElapsedMs(towns, squads):F2} roam={ElapsedMs(squads, roaming):F2} rest={ElapsedMs(roaming, end):F2}"));
    }

    /// <summary>
    /// The check's first part: the uniques and bosses, who sleeps offline, then the zones and the towns in them with their overrides.
    /// </summary>
    void CheckTowns(World world)
    {
        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        TownTwins.Make(world, _data);
        world.Uniques.SeedPrisoners(_data.Db);
        RefreshUniques(world);
        _bosses.Step(world);
        world.ResidentLeash.Refresh(world);
        _guards.Step(world);
        RefreshStates(world);
        if (world.Settings.Server is { } server)
        {
            _sleepers.Step(world, server);
            world.Departures.Step(world, _data, server);
        }

        long tPreZones = SimDiag ? Stopwatch.GetTimestamp() : 0;
        RefreshZones(world);
        long tZones = SimDiag ? Stopwatch.GetTimestamp() : 0;
        StepOverrides(world);
        _vendors.RegisterShops(world);

        if (SimDiag)
        {
            long tEnd = Stopwatch.GetTimestamp();
            if (ElapsedMs(t0, tEnd) >= 0.5)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"simdiag   pop.towns tick={world.Tick} total={ElapsedMs(t0, tEnd):F2}ms prep={ElapsedMs(t0, tPreZones):F2} "
                    + $"zones={ElapsedMs(tPreZones, tZones):F2} ovr={ElapsedMs(tZones, tEnd):F2}"));
        }
    }

    /// <summary>
    /// The check's last part: the separated squads, the campaigns and wars, the item slots and the ground items' unload.
    /// </summary>
    void FinishCheck(World world)
    {
        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        RejoinSeparated(world);
        long tRoaming = SimDiag ? Stopwatch.GetTimestamp() : 0;
        StepCampaigns(world);
        StepWarManager(world);
        long tCampaigns = SimDiag ? Stopwatch.GetTimestamp() : 0;
        world.ItemSlots.Step(world, _data);
        _itemUnload.Step(world, _data, _active);

        if (SimDiag)
        {
            long tEnd = Stopwatch.GetTimestamp();
            if (ElapsedMs(t0, tEnd) >= 0.5)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"simdiag   pop.finish tick={world.Tick} total={ElapsedMs(t0, tEnd):F2}ms rejoin={ElapsedMs(t0, tRoaming):F2} "
                    + $"camp={ElapsedMs(tRoaming, tCampaigns):F2} slots={ElapsedMs(tCampaigns, tEnd):F2}"));
        }
    }

    /// <summary>
    /// Wakes the squads the server put to sleep for <paramref name="faction"/>, which a seat plays again (<see cref="OfflineSleepers"/>).
    /// </summary>
    internal void WakeSleepers(World world, PlayerFaction faction)
    {
        if (world.Settings.Server is not null) _sleepers.Wake(world, faction);
    }

    /// <summary>
    /// Applies the host's session commands, the debug spawns, the shop counters' and barters' menu commands and the chosen shop signs among
    /// <paramref name="commands"/>, in their order, and nothing else of the population's inputs: the paused interface step's part
    /// (<see cref="World.ApplyPausedInterfaceCommands"/>, which takes no spawns) and an operator's (<see cref="World.ApplyOperatorCommands"/>).
    /// A held seat (<see cref="OfflineProtection.Held(World, PlayerSeat)"/>) trades nothing: a tick suspends its characters, this step does not.
    /// </summary>
    internal void ApplySessionCommands(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (SessionCommands.Is(command)) SessionCommands.Apply(world, this, _data, command);
            else if (command is DebugSpawn spawn) SpawnDebug(world, spawn);
            else if (command is DebugSpawnSquad squad) SpawnDebugSquad(world, squad);
            else if (command is Trading.SetShopSign sign) Trading.ShopSigns.Set(world, _data, sign);
            else if (command is Trading.ExchangeCommand or Trading.ShopOrderCommand)
            {
                if (world.Players.SeatOf(command) is not { } seat || OfflineProtection.Held(world, seat)) continue;

                if (command is Trading.ExchangeCommand trade) world.Players.Exchange.Apply(world, _data, trade);
                else if (command is Trading.ShopOrderCommand shopOrder) world.Players.Exchange.ApplyOrder(world, _data, shopOrder);
            }
        }
    }

    /// <summary>
    /// Takes a camera's focus in. A single player's world has one camera. A server's keeps each seat's own (<see cref="SeatCameras"/>), and
    /// <see cref="Focus"/> is seat 0's alone; each seat's talks, discoveries, build levels and campaign announcements read its own camera
    /// (<see cref="FocusOf"/>).
    /// </summary>
    void NoteFocus(World world, FocusCommand focus)
    {
        if (world.Settings.Server is null || focus.Seat == 0) _focus = focus.Position;
        if (world.Settings.Server is not null) _cameras.Note(focus.Seat, focus.Position);
    }

    /// <summary>
    /// The XZ distance at which a player character explores a town (and discovers it).
    /// </summary>
    public const float ExploreRange = 400;
    /// <summary>
    /// The XZ distance at which a player character discovers a town: doubled for a TOWN of type Town, halved for Nest and Ruins
    /// (docs/game/ui-screens.md "Map").
    /// </summary>
    public const float DiscoverRange = 8500;
    /// <summary>
    /// The discover range of a town type: twice <see cref="DiscoverRange"/> for a town, half for a nest or ruins.
    /// </summary>
    static float DiscoverRangeOf(TownType type) => DiscoverRange * (type == TownType.Town ? 2 : type is TownType.Nest or TownType.Ruins ? 0.5f : 1);

    /// <summary>
    /// Where each wild nest stood when it last loaded (null before), for the map.
    /// </summary>
    Vector2?[] _wildCentres = [];

    /// <summary>
    /// Monotonically incremented whenever <see cref="_wildCentres"/> is resized or a nest centre changes.
    /// </summary>
    long _wildCentresRevision;

    /// <summary>
    /// The nests with a decided centre (<see cref="PlacedNests"/>); null until asked for and after a centre changes.
    /// </summary>
    PlacedNest[]? _placedNests;

    /// <summary>
    /// The centres of <see cref="PlacedNests"/> for the status town search, in wild site order.
    /// </summary>
    TownSiteIndex? _nestIndex;

    /// <summary>
    /// The player characters of a <see cref="Discover"/> check, with their zones.
    /// </summary>
    readonly List<(Vector2 At, ZoneCoordinate Zone)> _viewers = [];

    /// <summary>
    /// Real seconds between two town discovery checks (<c>DAT_14167c308</c>).
    /// </summary>
    public const float DiscoverEverySeconds = 1;

    /// <summary>
    /// The real time added up since the last discover check, in seconds.
    /// </summary>
    float _discoverClock;

    /// <summary>
    /// The player characters of a <see cref="Discover"/> check, grouped by human faction ordinal in one pass over the character table.
    /// </summary>
    List<(Vector2 At, ZoneCoordinate Zone)>[] _viewersByFaction = [];

    /// <summary>
    /// Camera focus positions of present remote seats, grouped by human faction ordinal in one pass over the seat list.
    /// </summary>
    List<Vector3>[] _focusesByFaction = [];

    /// <summary>
    /// Ordinals of human factions that have at least one alive character during the current <see cref="Discover(World)"/> pass.
    /// </summary>
    readonly List<int> _activeDiscoverFactions = [];

    /// <summary>
    /// Non-marker town site indices indexed by viewer zone key (covering each site's zone and coverage zones plus a 1-zone border), sorted ascending.
    /// </summary>
    Dictionary<long, int[]>? _discoverSitesByZone;

    /// <summary>
    /// Loaded wild nest site indices indexed by viewer zone key (covering each nest's 3 x 3 zone block), sorted ascending.
    /// </summary>
    Dictionary<long, int[]>? _discoverNestsByZone;

    /// <summary>
    /// <see cref="_wildCentresRevision"/> at which <see cref="_discoverNestsByZone"/> was built (-1: never).
    /// </summary>
    long _discoverNestsRevision = -1;

    /// <summary>
    /// <see cref="_wildCentresRevision"/> at which saved camp positions were last backfilled (-1: never).
    /// </summary>
    long _campsBackfilledRevision = -1;

    /// <summary>
    /// Human faction count at which saved camp positions were last backfilled (-1: never).
    /// </summary>
    int _campsBackfilledFactions = -1;

    /// <summary>
    /// Count of human factions still in creation at the last camp backfill (-1: never), so finishing character creation triggers a pass.
    /// </summary>
    int _campsBackfilledInCreation = -1;

    /// <summary>
    /// Scratch distinct viewer zone keys for one faction in <see cref="DiscoverTowns"/> / <see cref="DiscoverNests"/>.
    /// </summary>
    readonly HashSet<long> _viewerZones = [];

    /// <summary>
    /// Scratch candidate site or nest indices when a faction's viewers span multiple zones.
    /// </summary>
    readonly List<int> _candidateIndices = [];

    /// <summary>
    /// Runs <see cref="Discover"/> once a real-time second has added up.
    /// </summary>
    void TickDiscover(World world)
    {
        // Real time, not simulated (FUN_14092f6b0, Verified): the unscaled frame time adds up while the game runs (a pause adds nothing: no tick) and
        // a check runs once it reaches a second.
        _discoverClock += world.TickSeconds / MathF.Max(world.PhysicsSpeed, 0.01f);
        if (_discoverClock < DiscoverEverySeconds) return;
        _discoverClock = 0;
        Discover(world);
    }

    /// <summary>
    /// Towns and camps a player character comes within <see cref="ExploreRange"/> of become discovered and explored, and their faction known; ones
    /// not yet discovered within <see cref="DiscoverRangeOf"/> become discovered, with a "Discovered" message for a town (none for nests and camps).
    /// A character counts only for places within one zone of it: a place's own zone or, for a town, one of its <see cref="TownSite.Coverage"/> zones
    /// (docs/game/ui-screens.md "Map").
    /// </summary>
    void Discover(World world)
    {
        var factions = world.Players.Factions;
        if (factions.Count == 1)
        {
            Discover(world, factions[0], null, null);
            return;
        }

        GatherAllViewers(world, factions.Count);
        for (int k = 0; k < _activeDiscoverFactions.Count; k++)
        {
            int ord = _activeDiscoverFactions[k];
            Discover(world, factions[ord], _viewersByFaction[ord], _focusesByFaction[ord]);
        }

        BackfillCampPositions(factions);
    }

    /// <summary>
    /// Fills <see cref="_viewersByFaction"/> and <see cref="_focusesByFaction"/> for active human factions in one pass over player characters and
    /// seats, skipping offline clans with no living character in the world.
    /// </summary>
    void GatherAllViewers(World world, int count)
    {
        if (_viewersByFaction.Length < count)
        {
            int old = _viewersByFaction.Length;
            Array.Resize(ref _viewersByFaction, count);
            Array.Resize(ref _focusesByFaction, count);
            for (int k = old; k < count; k++)
            {
                _viewersByFaction[k] = [];
                _focusesByFaction[k] = [];
            }
        }

        for (int k = 0; k < _activeDiscoverFactions.Count; k++)
        {
            int ord = _activeDiscoverFactions[k];
            _viewersByFaction[ord].Clear();
            _focusesByFaction[ord].Clear();
        }

        _activeDiscoverFactions.Clear();

        var table = world.Characters;
        var prev = table.Previous;
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (!prev[i].Alive || table.Cold(i) is not { IsPlayer: true } cold) continue;
            if (world.Players.OfCharacter(cold) is not { Exists: true, InCreation: false } player) continue;

            int ord = player.Ordinal;
            var list = _viewersByFaction[ord];
            if (list.Count == 0) _activeDiscoverFactions.Add(ord);
            list.Add(Viewer(prev[i].Position));
        }

        if (_activeDiscoverFactions.Count == 0) return;

        _activeDiscoverFactions.Sort();
        if (world.Settings.Server is null) return;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || !seat.Faction.Exists || seat.Faction.InCreation) continue;

            int ord = seat.Faction.Ordinal;
            if (ord >= count || _viewersByFaction[ord].Count == 0) continue;
            if ((FocusOf(seat.Id) ?? seat.ViewPosition) is { } focus) _focusesByFaction[ord].Add(focus);
        }
    }

    /// <summary>
    /// <see cref="Discover(World)"/> for what faction <paramref name="player"/>'s characters and active camera focuses find.
    /// </summary>
    void Discover(World world, PlayerFaction player, List<(Vector2 At, ZoneCoordinate Zone)>? preGathered, List<Vector3>? preFocuses)
    {
        // Not during the new game's character creation: the original's "Discovered" messages come after CONFIRM (its world waits for the editor).
        if (!player.Exists || player.InCreation) return;

        if (preGathered is not null)
        {
            _viewers.Clear();
            _viewers.AddRange(preGathered);
            if (world.Settings.Server is null)
            {
                if (player == world.Players.Factions[0]) AddFocusViewer(_focus, _viewers.Count);
            }
            else if (preFocuses is { Count: > 0 })
            {
                int characters = _viewers.Count;
                for (int i = 0; i < preFocuses.Count; i++) AddFocusViewer(preFocuses[i], characters);
            }
        }
        else
            GatherViewers(world, player);

        if (_viewers.Count > 0)
        {
            DiscoverTowns(world, player);
            DiscoverNests(world, player);
        }

        if (preGathered is null) BackfillCampPositionsFor(player);
    }

    /// <summary>
    /// Fills saved camps' positions once their nests have loaded, running only when wild nest centres, the faction count, or creation state moved.
    /// </summary>
    void BackfillCampPositions(IReadOnlyList<PlayerFaction> factions)
    {
        int inCreation = 0;
        for (int i = 0; i < factions.Count; i++)
            if (factions[i].InCreation) inCreation++;

        if (_campsBackfilledRevision == _wildCentresRevision && _campsBackfilledFactions == factions.Count
            && _campsBackfilledInCreation == inCreation)
        {
            return;
        }

        _campsBackfilledRevision = _wildCentresRevision;
        _campsBackfilledFactions = factions.Count;
        _campsBackfilledInCreation = inCreation;
        for (int i = 0; i < factions.Count; i++)
        {
            var player = factions[i];
            if (!player.Exists || player.InCreation || player.Camps.Count == 0) continue;

            BackfillCampPositionsFor(player);
        }
    }

    /// <summary>
    /// Fills any camp known from a save whose nest now has a loaded centre (never when the wild layout gives that site another nest).
    /// </summary>
    void BackfillCampPositionsFor(PlayerFaction player)
    {
        foreach (var camp in player.Camps)
        {
            if (camp.Position is null && camp.Site >= 0 && camp.Site < _wildCentres.Length && WildSites[camp.Site].Nest?.Id == camp.TownId
                && _wildCentres[camp.Site] is { } c)
                player.KnowCamp(camp with { Position = new Vector3(c.X, 0, c.Y) }, TownKnowledge.None);
        }
    }

    /// <summary>
    /// Fills <see cref="_viewers"/> with where faction <paramref name="player"/>'s characters stand and its active camera focuses.
    /// </summary>
    void GatherViewers(World world, PlayerFaction player)
    {
        var prev = world.Characters.Previous;
        _viewers.Clear();
        foreach (int i in world.Characters.Slots(ColdColumn.Player))
        {
            if (prev[i].Alive && world.Characters.Cold(i) is { IsPlayer: true } cold && world.Players.OfCharacter(cold) == player)
                _viewers.Add(Viewer(prev[i].Position));
        }

        AddFocusViewers(world, player);
    }

    /// <summary>
    /// The towns <paramref name="player"/>'s viewers discover and explore, their faction met (<see cref="Discover(World)"/>).
    /// </summary>
    void DiscoverTowns(World world, PlayerFaction player)
    {
        var byZone = _discoverSitesByZone ??= BuildDiscoverSitesByZone();
        if (byZone.Count == 0) return;

        if (SingleViewerZone(out long singleZone))
        {
            if (!byZone.TryGetValue(singleZone, out var bucket)) return;

            for (int i = 0; i < bucket.Length; i++) DiscoverSite(world, player, _data.Sites[bucket[i]]);
            return;
        }

        CollectZoneCandidates(byZone);
        int last = -1;
        for (int i = 0; i < _candidateIndices.Count; i++)
        {
            int index = _candidateIndices[i];
            if (index == last) continue;

            last = index;
            DiscoverSite(world, player, _data.Sites[index]);
        }
    }

    /// <summary>
    /// Evaluates discovery and exploration of one town <paramref name="site"/> for <paramref name="player"/>.
    /// </summary>
    void DiscoverSite(World world, PlayerFaction player, TownSite site)
    {
        // an explored town is skipped (vfunc 0x340, FUN_14092f6b0:317-319)
        if (site.Index < player.Towns.Length && (player.Towns[site.Index] & TownKnowledge.Explored) != 0) return;

        float d2 = NearestViewer(new(site.Position.X, site.Position.Z), site.Zone, site.Coverage), far = DiscoverRangeOf(site.Town.Type);
        if (d2 < ExploreRange * ExploreRange)
        {
            if (player.Know(site.Index, TownKnowledge.Discovered | TownKnowledge.Explored) && site.Index < _data.SiteFactions.Count)
                player.Meet(_data.FactionOfSite(site.Index));
        }
        else if (d2 < far * far && player.Know(site.Index, TownKnowledge.Discovered) && site.Town.Type != TownType.Nest)
            world.Post(player, Loc.Tr("Discovered {1}", site.Town.ShownName(unexplored: site.Town.UnexploredName.Length > 0)));
    }

    /// <summary>
    /// The nests <paramref name="player"/>'s viewers discover and explore (<see cref="Discover(World)"/>).
    /// </summary>
    void DiscoverNests(World world, PlayerFaction player)
    {
        var byZone = DiscoverNestsByZone();
        if (byZone.Count == 0) return;

        var wild = WildSites;
        if (SingleViewerZone(out long singleZone))
        {
            if (!byZone.TryGetValue(singleZone, out var bucket)) return;

            for (int i = 0; i < bucket.Length; i++) DiscoverNest(player, wild, bucket[i]);
            return;
        }

        CollectZoneCandidates(byZone);
        int last = -1;
        for (int i = 0; i < _candidateIndices.Count; i++)
        {
            int index = _candidateIndices[i];
            if (index == last) continue;

            last = index;
            DiscoverNest(player, wild, index);
        }
    }

    /// <summary>
    /// Evaluates discovery and exploration of one loaded wild nest <paramref name="w"/> for <paramref name="player"/>.
    /// </summary>
    void DiscoverNest(PlayerFaction player, IReadOnlyList<WildSite> wild, int w)
    {
        if (wild[w] is not { Kind: WildKind.Nest, Nest: { } nest } site || _wildCentres[w] is not { } centre) return;

        float d2 = NearestViewer(centre, WorldLayout.ZoneOf(centre.X, centre.Y), []), far = DiscoverRangeOf(TownType.Nest);
        var flags = d2 < ExploreRange * ExploreRange
            ? TownKnowledge.Discovered | TownKnowledge.Explored
            : d2 < far * far ? TownKnowledge.Discovered : TownKnowledge.None;
        if (flags == TownKnowledge.None) return;

        var faction = site.Faction >= 0 && site.Faction < _data.Factions.Count ? _data.FactionRecord(site.Faction) : null;
        if ((flags & TownKnowledge.Explored) != 0 && !player.Camps.Any(c => c.Site == w && (c.Known & TownKnowledge.Explored) != 0))
            player.Meet(faction is null ? -1 : site.Faction);

        player.KnowCamp(new CampView(w, nest.Id, nest.Name, faction?.Id ?? nest.Faction ?? "", faction?.NotReal ?? false,
            new Vector3(centre.X, 0, centre.Y), flags), flags);
    }

    /// <summary>
    /// Packs a zone coordinate into a collision-free 64-bit lookup key.
    /// </summary>
    static long DiscoverZoneKey(int x, int y) => ((long)x << 32) | (uint)y;

    /// <summary>
    /// True when every viewer in <see cref="_viewers"/> sits in the same zone, returning its key in <paramref name="zoneKey"/>.
    /// </summary>
    bool SingleViewerZone(out long zoneKey)
    {
        var first = _viewers[0].Zone;
        zoneKey = DiscoverZoneKey(first.X, first.Y);
        for (int i = 1; i < _viewers.Count; i++)
        {
            var z = _viewers[i].Zone;
            if (z != first) return false;
        }

        return true;
    }

    /// <summary>
    /// Collects and sorts the site or nest indices from <paramref name="byZone"/> for every distinct zone held by <see cref="_viewers"/>.
    /// </summary>
    void CollectZoneCandidates(Dictionary<long, int[]> byZone)
    {
        _viewerZones.Clear();
        _candidateIndices.Clear();
        for (int i = 0; i < _viewers.Count; i++)
        {
            var z = _viewers[i].Zone;
            long key = DiscoverZoneKey(z.X, z.Y);
            if (!_viewerZones.Add(key) || !byZone.TryGetValue(key, out var bucket)) continue;

            for (int j = 0; j < bucket.Length; j++) _candidateIndices.Add(bucket[j]);
        }

        _candidateIndices.Sort();
    }

    /// <summary>
    /// Builds <see cref="_discoverSitesByZone"/> once: every non-marker site entered in the 3 x 3 zones around its own zone and each coverage zone.
    /// </summary>
    Dictionary<long, int[]> BuildDiscoverSitesByZone()
    {
        var temp = new Dictionary<long, List<int>>();
        foreach (var site in _data.Sites)
        {
            if (site.Town.Type is TownType.NestMarker) continue;   // the original skips only type 8

            AddZoneNeighborhood(temp, site.Zone, site.Index);
            for (int c = 0; c < site.Coverage.Count; c++) AddZoneNeighborhood(temp, site.Coverage[c], site.Index);
        }

        return FreezeZoneIndex(temp);
    }

    /// <summary>
    /// Returns <see cref="_discoverNestsByZone"/>, rebuilding only when <see cref="_wildCentresRevision"/> moved.
    /// </summary>
    Dictionary<long, int[]> DiscoverNestsByZone()
    {
        if (_discoverNestsByZone is not null && _discoverNestsRevision == _wildCentresRevision) return _discoverNestsByZone;

        _discoverNestsRevision = _wildCentresRevision;
        var temp = new Dictionary<long, List<int>>();
        var wild = WildSites;
        for (int w = 0; w < wild.Count && w < _wildCentres.Length; w++)
        {
            if (wild[w] is not { Kind: WildKind.Nest, Nest: not null } || _wildCentres[w] is not { } centre) continue;

            AddZoneNeighborhood(temp, WorldLayout.ZoneOf(centre.X, centre.Y), w);
        }

        return _discoverNestsByZone = FreezeZoneIndex(temp);
    }

    /// <summary>
    /// Registers <paramref name="index"/> in the 3 x 3 viewer zones surrounding <paramref name="centre"/>.
    /// </summary>
    static void AddZoneNeighborhood(Dictionary<long, List<int>> map, ZoneCoordinate centre, int index)
    {
        for (int dx = -1; dx <= 1; dx++)
        for (int dy = -1; dy <= 1; dy++)
        {
            long key = DiscoverZoneKey(centre.X + dx, centre.Y + dy);
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            if (list.Count == 0 || list[^1] != index) list.Add(index);
        }
    }

    /// <summary>
    /// Converts mutable per-zone lists into deduplicated sorted arrays.
    /// </summary>
    static Dictionary<long, int[]> FreezeZoneIndex(Dictionary<long, List<int>> temp)
    {
        var result = new Dictionary<long, int[]>(temp.Count);
        foreach (var (key, list) in temp)
        {
            list.Sort();
            int unique = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (unique == 0 || list[i] != list[unique - 1]) list[unique++] = list[i];
            }

            var arr = new int[unique];
            list.CopyTo(0, arr, 0, unique);
            result[key] = arr;
        }

        return result;
    }

    /// <summary>
    /// The farthest the camera focus can be from the nearest player character: <c>FUN_1406ae990</c> pulls the camera back to this (2250).
    /// </summary>
    const float CameraReach = 2250;

    /// <summary>
    /// Adds the relevant camera focus viewers for <paramref name="player"/>: in singleplayer, <see cref="_focus"/> for the first player's faction;
    /// on a server, every present remote seat of <paramref name="player"/>, clamped against <paramref name="player"/>'s characters alone.
    /// </summary>
    void AddFocusViewers(World world, PlayerFaction player)
    {
        if (_viewers.Count == 0) return;

        int characters = _viewers.Count;
        if (world.Settings.Server is null)
        {
            if (player == world.Players.Factions[0]) AddFocusViewer(_focus, characters);
            return;
        }

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || seat.Faction != player) continue;

            AddFocusViewer(FocusOf(seat.Id) ?? seat.ViewPosition, characters);
        }
    }

    /// <summary>
    /// The camera focus counts as one more viewer when it lies inside the zone grid (<c>FUN_14092f6b0</c>:166-173). Meitou's camera is unclamped, so
    /// the original's pull-in is applied first: beyond <see cref="CameraReach"/> (XZ) of the nearest player character (among the first
    /// <paramref name="characterCount"/> viewers) the focus is taken that far from it, toward the focus.
    /// </summary>
    void AddFocusViewer(Vector3? focus, int characterCount)
    {
        if (focus is not { } f || characterCount == 0) return;

        var at = new Vector2(f.X, f.Z);
        var nearest = _viewers[0].At;
        float bestD2 = Vector2.DistanceSquared(nearest, at);
        for (int i = 1; i < characterCount; i++)
        {
            float d2 = Vector2.DistanceSquared(_viewers[i].At, at);
            if (d2 < bestD2)
            {
                bestD2 = d2;
                nearest = _viewers[i].At;
            }
        }

        float away = Vector2.Distance(nearest, at);
        if (away > CameraReach) at = nearest + (at - nearest) * (CameraReach / away);

        var zone = WorldLayout.ZoneOf(at.X, at.Y);
        if (zone.X is >= 0 and < WorldLayout.ZoneCount && zone.Y is >= 0 and < WorldLayout.ZoneCount) _viewers.Add((at, zone));
    }

    /// <summary>
    /// The combat system, looked up on first need (a fight target is met too).
    /// </summary>
    Combat.CombatSystem? _fights;
    /// <summary>
    /// The lock system, looked up on first need (its gate regions shorten the sight inside town walls).
    /// </summary>
    Locks.LockSystem? _locks;

    /// <summary>
    /// The player's characters' look at the factions round them (<see cref="FactionsMet"/>).
    /// </summary>
    readonly FactionsMet _met = new();

    /// <summary>
    /// One of the player's characters whose sense update runs, so it meets factions: not unconscious, dead or carried (<c>FUN_140598c20</c>).
    /// </summary>
    internal static bool MeetsFactions(CharacterCold c) =>
        c is { IsPlayer: true, DiedTick: < 0, CarriedBy.IsNone: true } && c.Medical?.Incapacitated != true;

    /// <summary>
    /// The player's characters meet the factions round them on their turns (<see cref="FactionsMet"/>); not during the character creation.
    /// </summary>
    void MeetFactions(World world)
    {
        _fights ??= world.Systems.OfType<Combat.CombatSystem>().FirstOrDefault();
        _locks ??= world.Systems.OfType<Locks.LockSystem>().FirstOrDefault();
        _met.Run(world, _fights, _locks, _settings.CheckEveryTicks);
    }

    /// <summary>
    /// A viewer at <paramref name="at"/>: its ground-plane point and its zone.
    /// </summary>
    static (Vector2 At, ZoneCoordinate Zone) Viewer(Vector3 at) => (new(at.X, at.Z), WorldLayout.ZoneOf(at.X, at.Z));

    /// <summary>
    /// The squared XZ distance from a place to the nearest viewer in or next to its <paramref name="zone"/> or one of its <paramref name="coverage"/>
    /// zones (infinity when none).
    /// </summary>
    float NearestViewer(Vector2 place, ZoneCoordinate zone, IReadOnlyList<ZoneCoordinate> coverage)
    {
        float best = float.PositiveInfinity;
        foreach (var (at, z) in _viewers)
        {
            bool near = Near(z, zone);
            for (int i = 0; i < coverage.Count && !near; i++) near = Near(z, coverage[i]);
            if (near) best = Math.Min(best, Vector2.DistanceSquared(place, at));
        }

        return best;

        static bool Near(ZoneCoordinate a, ZoneCoordinate b) => Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1;
    }

    /// <summary>
    /// The zones the original has loaded (docs/game/character-stats.md "Corpses", <c>FUN_140a0f820</c>, <c>FUN_140a0f080</c>, <c>FUN_140a0b830</c>,
    /// <c>FUN_140a0f640</c>, <b>Verified</b>), which decide what the squads, the corpses and the navmesh keep: the block of one zone each side round
    /// a centre zone, asked for again at every look (the centre moves to the camera's zone only once the camera is more than
    /// <see cref="ZoneActivation.RecentreDistance"/> from the centre zone's middle on either axis; kept
    /// <see cref="ZoneActivation.LoadedLingerSeconds"/> after), and the box round each player character (<see cref="ZoneActivation.Box"/>, a ring of
    /// one more zone when Fast zone hopping is on; kept <see cref="ZoneActivation.BoxLingerSeconds"/> after). A zone stays loaded until the latest of
    /// its requests has run out.
    /// </summary>
    void RefreshLoaded(World world, Vector3? camera)
    {
        long now = world.Tick;
        if (camera is { } eye) AskCameraBlock(world, eye, now);

        AskSeatBlocks(world, now);
        AskPlayerBoxes(world, now);
        AskTownZones();
        List<ZoneCoordinate>? gone = null;
        foreach (var (zone, t) in _loadedUntil) if (t < now) (gone ??= []).Add(zone);
        if (gone is not null) foreach (var zone in gone) _loadedUntil.Remove(zone);
        world.LoadedZones = ReadyZones(world);

        // The requested zones, not only the loaded ones: the original keeps a building's collision while its zone is requested or loaded, and a
        // requested zone's gather dropped to make room could be gathered again at each look and never load, its characters frozen (#1860).
        Buildings?.HoldZones(_loadedUntil.Keys);

        // The original hides its Loading... panel once the load list is all loaded (FUN_140a0f820 state 5 to 0) or had nothing to load
        // (FUN_140a0f590).
        if (world.LoadedZones.Count == _loadedUntil.Count) CameraLoading = false;
    }

    /// <summary>
    /// The ticks a zone request of <paramref name="seconds"/> real seconds lasts (<see cref="LingerSpeed"/>).
    /// </summary>
    static long LingerTicks(World world, float seconds) => (long)Math.Ceiling(seconds * LingerSpeed(world) / world.TickSeconds);

    /// <summary>
    /// Asks for the 3 x 3 block round the camera's centre zone, which moves to the camera's zone once it strays (<see cref="Recentres"/>).
    /// </summary>
    void AskCameraBlock(World world, Vector3 camera, long now)
    {
        bool move = Recentres(camera);
        if (move) _loadCentre = WorldLayout.ZoneOf(camera.X, camera.Z);
        CameraLoading |= move;
        long until = now + LingerTicks(world, ZoneActivation.LoadedLingerSeconds);
        var centre = _loadCentre!.Value;
        for (int x = centre.X - 1; x <= centre.X + 1; x++)
        {
            for (int y = centre.Y - 1; y <= centre.Y + 1; y++)
                Ask(new ZoneCoordinate(x, y), until);
        }
    }

    /// <summary>
    /// A server's world: asks for the block round each other seat's camera that counts (<see cref="SeatCameras"/>), as the host's own is asked for.
    /// </summary>
    void AskSeatBlocks(World world, long now)
    {
        if (world.Settings.Server is null) return;

        _seatBlockZones.Clear();
        _cameras.AddBlocks(0, _seatBlockZones);
        long until = now + LingerTicks(world, ZoneActivation.LoadedLingerSeconds);
        foreach (var zone in _seatBlockZones) Ask(zone, until);
    }

    /// <summary>
    /// Asks for the box round each player character (a ring of one more zone with Fast zone hopping) and each platoon of the player's faction. A
    /// server's world asks once for each area, however many characters stand in it (<see cref="ZoneAnchors"/>), and not for a sleeping faction's
    /// platoons (<see cref="OfflineSleepers"/>).
    /// </summary>
    void AskPlayerBoxes(World world, long now)
    {
        long boxUntil = now + LingerTicks(world, ZoneActivation.BoxLingerSeconds);
        int ring = _settings.FastZoneHopping ? 1 : 0;
        bool server = world.Settings.Server is not null;
        _boxZones.Clear();
        if (server) _anchors.BeginAsk();
        foreach (var p in _players) AddBox(p, ring, server);

        // A platoon of the player's faction asks for the box round its place as a player character does, unloaded (FUN_1407ebf30) or loaded
        // (FUN_1404ffad0, both call FUN_140a0f640), so it is made and stays active.
        if (world.Platoons.Count > 0 && _data.PlayerFactionOf(world) >= 0)
        {
            foreach (var p in world.Platoons.All)
            {
                if (!_data.IsPlayerFaction(world, p.Faction) || server && Sleeps(world, p)) continue;

                AddBox(new Vector3(p.Position.X, 0, p.Position.Y), ring, server);
            }
        }

        foreach (var zone in _boxZones) Ask(zone, boxUntil);
    }

    /// <summary>
    /// Adds the zones of the box round <paramref name="at"/> to <see cref="_boxZones"/>, once per area when <paramref name="merged"/>.
    /// </summary>
    void AddBox(Vector3 at, int ring, bool merged)
    {
        if (merged) _anchors.AskAround(at, ring, _boxZones);
        else ZoneActivation.AddZonesAround(at, ring, _boxZones);
    }

    /// <summary>
    /// Whether a platoon of a human faction is one that sleeps: its faction put to sleep, or its squad a mod's sleeper.
    /// </summary>
    bool Sleeps(World world, Platoon platoon) => _sleepers.IsAsleep(platoon.Faction) || world.Squads.IsDormant(platoon.SquadId);

    /// <summary>
    /// Whether the camera focus at <paramref name="camera"/> moves the loaded block: none yet, or more than
    /// <see cref="ZoneActivation.RecentreDistance"/> from the centre zone's middle on either axis (<c>FUN_140a0f820</c>, <b>Verified</b>).
    /// </summary>
    bool Recentres(Vector3 camera) => ZoneActivation.Recentres(_loadCentre, camera);

    /// <summary>
    /// The requested zones that are also ready (<see cref="Accepted"/>): the zones the original flags loaded (<c>FUN_140a0f820</c>:66-96 sets the
    /// loaded flags only once every zone of the load list is accepted, state 4 to 5, <b>Verified</b>). Characters, corpses and zone content follow
    /// this set; the squads' own relevance and the host's navmesh loading follow the requested one.
    /// </summary>
    HashSet<ZoneCoordinate> ReadyZones(World world)
    {
        var ready = new HashSet<ZoneCoordinate>(_loadedUntil.Count);
        foreach (var zone in _loadedUntil.Keys)
        {
            if (Accepted(world, zone)) ready.Add(zone);
        }

        return ready;
    }

    /// <summary>
    /// Whether a requested zone is ready: the host's navmesh for it exists (<see cref="ZoneGate"/>; none set: yes) and its buildings', map
    /// features' and foliage's collision is read (<see cref="Buildings"/>), as the original builds a zone's collision before it flags the zone
    /// loaded (docs/game/game-loop.md "Zone loading and collision"); a zone loaded already stays so whatever its collision does.
    /// </summary>
    bool Accepted(World world, ZoneCoordinate zone)
    {
        // The collision first, so its reading starts while the navmesh is still building.
        bool collision = Buildings is not { } env || world.LoadedZones?.Contains(zone) == true || env.ZoneRead(zone);
        return collision && (ZoneGate is not { } gate || gate(zone));
    }

    /// <summary>
    /// A loaded town asks for every zone of its list, its own and its coverage, with no ring and the largest timer among those already loaded
    /// (<c>FUN_140929b20</c>, <b>Verified</b>), so the zones of a town lapse together.
    /// </summary>
    void AskTownZones()
    {
        foreach (var site in _data.Sites)
        {
            if (site.Coverage.Count == 0 || _states[site.Index].Status is not (SiteStatus.Loaded or SiteStatus.Loading)) continue;
            long latest = _loadedUntil.GetValueOrDefault(site.Zone, -1);
            foreach (var zone in site.Coverage) latest = Math.Max(latest, _loadedUntil.GetValueOrDefault(zone, -1));
            if (latest < 0) continue;
            Ask(site.Zone, latest);
            foreach (var zone in site.Coverage) Ask(zone, latest);
        }
    }

    /// <summary>
    /// Whether one of the site's coverage zones is active.
    /// </summary>
    bool CoverageActive(TownSite site)
    {
        foreach (var zone in site.Coverage) if (_active.Contains(zone)) return true;
        return false;
    }

    /// <summary>
    /// The zone lingers count real seconds, not game time (<c>FUN_140a0b830</c>, <b>Verified</b>: the timers drop by the unscaled frame time): at
    /// game speed s game time runs s times faster than the clock, so L real seconds are L x s seconds of ticks. A paused world runs no ticks, so its
    /// zones simply stay.
    /// </summary>
    static float LingerSpeed(World world) => world.PhysicsSpeed > 0 ? world.PhysicsSpeed : 1;

    /// <summary>
    /// Keeps a zone of the grid loaded until <paramref name="until"/>, unless a later request already does.
    /// </summary>
    void Ask(ZoneCoordinate zone, long until)
    {
        if (!zone.IsInsideGrid) return;

        ref long deadline = ref CollectionsMarshal.GetValueRefOrAddDefault(_loadedUntil, zone, out bool found);
        if (!found || deadline < until) deadline = until;
    }

    /// <summary>
    /// Works out the active zones from the player's characters and the camera focus (<see cref="RefreshLoaded"/>), then loads the towns in them and
    /// unloads the others after their grace, and steps the wild sites.
    /// </summary>
    void RefreshZones(World world)
    {
        // The player's characters ask for the box round them (the player's faction, docs/game/character-stats.md "Corpses"); the camera focus centres
        // the block, and alone it does without a player.
        _players.Clear();
        _anchors.Clear();
        bool any = world.Player.Exists && GatherPlayers(world);

        _layoutZones.Clear();
        _waitingTowns.Clear();
        var camera = CameraToLoad(world);
        if (!any && camera is null) return;

        PublishZones(world, camera);
        long grace = (long)Math.Ceiling(_settings.UnloadGraceSeconds / world.TickSeconds);
        long townGrace = (long)Math.Ceiling(_settings.TownUnloadGraceSeconds / world.TickSeconds);
        foreach (var site in _data.Sites)
        {
            var state = _states[site.Index];
            bool cleared = !world.Maps.Patches.Clear.IsEmpty && world.Maps.Patches.ClearsBuildings(site.Zone);
            if (cleared)
            {
                if (state.Status is SiteStatus.Loaded or SiteStatus.Loading) Unload(world, site.Index, state);
                continue;
            }
            bool wanted = _active.Contains(site.Zone);
            switch (state.Status)
            {
                case SiteStatus.Unloaded when wanted:
                    Load(world, site, state);
                    break;
                case SiteStatus.Loaded or SiteStatus.Loading when wanted:
                    state.UnloadAtTick = -1;
                    break;
                case SiteStatus.Loaded or SiteStatus.Loading when CoverageActive(site):
                    state.UnloadAtTick = -1;
                    break;
                case SiteStatus.Loaded or SiteStatus.Loading:
                    if (state.UnloadAtTick < 0) state.UnloadAtTick = world.Tick + townGrace;
                    if (world.Tick >= state.UnloadAtTick) Unload(world, site.Index, state);
                    break;
            }
        }

        RegisterHumanHouses(world);
        SplitCarriedAway(world);
        StepWild(world, grace);
    }

    /// <summary>
    /// The towns a loaded save gives a human faction a house in, by site, with the zones those houses stand in, until their buildings are
    /// registered (null: not looked for yet).
    /// </summary>
    Dictionary<int, HashSet<ZoneCoordinate>>? _houseTowns;

    /// <summary>
    /// Registers the buildings of a town in which a human faction's house stands in an active zone, without waiting for the town itself
    /// (<b>Engine</b>, #3409): the town loads with its own zone, once the navmesh of all its zones is ready, and until then the house was drawn as
    /// the level's ruin round the furniture its owner had placed. The town's residents still come with the town. A server registers one such town a
    /// look: all at once, those of many players held it up as they joined. The houses farther off follow in steps (<see cref="StepHouseTown"/>), all
    /// of them behind the loading screen of a single player's game.
    /// </summary>
    void RegisterHumanHouses(World world)
    {
        _houseTowns ??= HouseTowns(world);
        if (_houseTowns.Count == 0) return;

        bool server = world.Settings.Server is not null, all = _preparingLoad && !server;
        foreach (int site in _houseTowns.Where(t => all || t.Value.Overlaps(_active)).Select(t => t.Key).Order().ToList())
        {
            _houseTowns.Remove(site);
            if (world.Fixtures.IsRegistered(site)) continue;

            world.Fixtures.RegisterSite(world, _data, site);
            if (server) return;
        }
    }

    /// <summary>
    /// Registers the next few buildings of a town of <see cref="_houseTowns"/> away from the active zones, as a town coming in does
    /// (<see cref="RegisterBuildingsPerTick"/>): a house is its owner's only once it is registered
    /// (<see cref="Locks.FixtureRegistry.OwnedProperties"/>, the Plots tab), wherever the owner's characters stand at the load.
    /// </summary>
    void StepHouseTown(World world)
    {
        if (_houseTowns is not { Count: > 0 } towns) return;

        int site = towns.Keys.Min();
        if (world.Fixtures.RegisterSiteStep(world, _data, site, RegisterBuildingsPerTick)) towns.Remove(site);
    }

    /// <summary>
    /// The towns of <see cref="_houseTowns"/> as the loaded save has them: none in a world that was not loaded.
    /// </summary>
    Dictionary<int, HashSet<ZoneCoordinate>> HouseTowns(World world)
    {
        var towns = new Dictionary<int, HashSet<ZoneCoordinate>>();
        if (world.Fixtures.Saved is null) return towns;

        foreach (var site in _data.Sites)
        {
            if (world.Fixtures.IsRegistered(site.Index)) continue;

            var houses = _data.PlayerOwnedIn(world, site.Index);
            if (houses.Count > 0) towns[site.Index] = [.. site.Buildings.Where(b => houses.Contains(b.Key)).Select(b => b.Zone)];
        }

        return towns;
    }

    /// <summary>
    /// Lists the player's characters (<see cref="_players"/>, and by faction in <see cref="_anchors"/>): those of every human faction, but not a squad
    /// a code mod or the server put to sleep (<see cref="Squad.Dormant"/>), which asks for no zones. The dead ask for none either
    /// (<c>FUN_1405cfd90</c> and <c>FUN_1405c7b20</c> test <c>+0x5bc</c>, <b>Verified</b>), so a body left behind goes with its zone; a camera may
    /// still look at one (<see cref="ServerScaling.CameraLeash"/>). On a server they ask until a player of their faction has looked somewhere
    /// (<b>Engine</b>, <see cref="SeatCameras.Looked"/>): after a restart no camera is there yet to keep the body it was on. Returns whether there is
    /// any, dead or alive.
    /// </summary>
    bool GatherPlayers(World world)
    {
        bool any = false;
        var prev = world.Characters.Previous;
        bool server = world.Settings.Server is not null;
        foreach (int i in world.Characters.Slots(ColdColumn.Player))
        {
            if (!prev[i].Alive || world.Characters.Cold(i) is not { IsPlayer: true, Departed: false } cold || world.Squads.IsDormant(cold.SquadId))
                continue;

            any = true;
            var faction = server ? world.Players.OfCharacter(cold) : null;
            if (cold.DiedTick < 0 || faction is not null && !_cameras.Looked(world, faction.Index)) _players.Add(prev[i].Position);
            if (faction is not null) _anchors.Add(faction.Index, prev[i].Position);
        }

        return any;
    }

    /// <summary>
    /// The camera whose 3 x 3 block is asked for at this look (null: none). A single player's world: the camera focus, else the first player
    /// character. A server's: the host's own (seat 0's) when it counts, which is within the leash of its faction's characters
    /// (<see cref="ServerScaling.CameraLeash"/>); the other seats' blocks are asked for apart (<see cref="AskSeatBlocks"/>).
    /// </summary>
    Vector3? CameraToLoad(World world)
    {
        if (world.Settings.Server is not { } server) return _focus ?? (_players.Count > 0 ? _players[0] : null);

        _cameras.Look(world, _anchors, server.CameraLeash);
        _patrolClearance = null;
        return _focus is { } focus && _cameras.Counts(0) ? focus : null;
    }

    /// <summary>
    /// The zones asked for round <paramref name="camera"/> (none: no block) and the player's characters (<see cref="RefreshLoaded"/>), published as
    /// <see cref="ActiveZones"/> (the requested ones) and <see cref="World.ActiveZones"/> (the ready ones).
    /// </summary>
    void PublishZones(World world, Vector3? camera)
    {
        RefreshLoaded(world, camera);
        (_active, _spareActive) = (_spareActive, _active);
        _active.Clear();
        foreach (var zone in _loadedUntil.Keys) _active.Add(zone);
        world.RequestedZones = _active;
        world.ActiveZones = world.LoadedZones;   // the ready ones (RefreshLoaded)
        world.VisitedZones.UnionWith(world.ActiveZones!);
        Visits.Look(_active, world.ActiveZones!, world.Tick);
    }

    /// <summary>
    /// The zone step of a world that runs no tick under the loading pause switch (<see cref="LoadingPause"/>: held, or paused with a load under way):
    /// the camera focus taken and the zones asked for and published again, as the original's zone manager runs every frame under any pause. No town
    /// or squad loads or moves, and no time passes.
    /// </summary>
    internal void StepZones(World world, Vector3 focus)
    {
        _focus = focus;
        PublishZones(world, focus);
    }

    /// <summary>
    /// Whether a load is under way, the original's zone manager out of its idle state: a requested zone is not loaded yet, or the focus at
    /// <paramref name="focus"/> moves the loaded block so that new zones will be asked for.
    /// </summary>
    internal bool LoadPending(World world, Vector3 focus) =>
        Recentres(focus) || world.LoadedZones is { } loaded && loaded.Count < _active.Count;

    /// <summary>
    /// Whether a living member of one of a wild site's squads stands in an active zone or carries a player-faction character (a nest then stays
    /// loaded). A town does not use it: its squads are platoons that unload by their own place (<see cref="KeepLoaded"/>).
    /// </summary>
    bool AnyMemberActive(World world, SiteState state)
    {
        var table = world.Characters;
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is not { } squad) continue;
            if (PlayerCarryKeepsLoaded(world, squad)) return true;
            foreach (var m in squad.Members)
            {
                if (table.TryResolveNext(m, out int slot) && table.IsAlive(m)
                    && _active.Contains(WorldLayout.ZoneOf(table.Previous[slot].Position.X, table.Previous[slot].Position.Z))) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a zone may be loaded now: the host holds a town back until its navmesh is ready, so residents are not placed inside buildings of an
    /// open-ground stand-in (null: always).
    /// </summary>
    public Func<ZoneCoordinate, bool>? ZoneGate { get; set; }

    /// <summary>
    /// The buildings' collision a requested zone must have read before it loads (<see cref="Accepted"/>), told which zones are loaded so it keeps
    /// theirs; null: none to wait for.
    /// </summary>
    public Ragdolls.IRagdollEnvironment? Buildings { get; set; }

    /// <summary>
    /// Starts loading a town: its replacement or held squads settled, its residents built (on the build thread when there is one, else made at once);
    /// a zone gate that says no for one of its zones (<see cref="TownZonesReady"/>) leaves it for the next look, those zones asked for meanwhile.
    /// </summary>
    void Load(World world, TownSite site, SiteState state)
    {
        if (!TownZonesReady(site))
        {
            _waitingTowns.Add(site);
            AskCoverage(site);
            return;   // retried at the next look
        }

        if (site.Town.SpawnInTownCentre && !LayoutZonesReady(site.Town, new Vector2(site.Position.X, site.Position.Z))
                && !WaitedForLayout(world, state))
            return;

        state.Status = SiteStatus.Loading;
        state.LoadId++;
        long loadId = state.LoadId;
        ulong seed = world.Seed;
        var walk = world.Walkability;
        EnsurePools(world);

        // A town made once (its pools say so) never makes residents again; its own squads that lost too many are made afresh (docs/simulation.md
        // "Off-screen tier"). A town that has just been replaced makes the replacement's residents, as the original treats its zone as fresh; the
        // squads of its old version are gone (DropHomeless).
        bool replaced = Replace(world, site);
        bool held = !replaced && (HoldsSquads(world, site.Index) || PoolsOf(site.Index) is { Started: true });
        if (held) CheckRegeneration(world, site.Index);
        else if (!replaced) DropUnmade(world, site.Index);

        // Taken here, not on the build thread: the buildings the player owns house no residents, nor does a town of the player's faction but a
        // code mod's guests (docs/game/factions-squads-towns.md "Town residents").
        var owned = _data.PlayerOwnedIn(world, site.Index);
        var admit = _data.ResidentAdmit(site.Index, _data.PlayerFactionAt(world, site.Index));
        var customizers = CustomizersOf(world);
        long tick = world.Tick;
        if (_work is null)
        {
            CommitTown(world, BuildTown(site, loadId, seed, walk, held, owned, admit, customizers, tick), state, drain: true);
        }
        else
        {
            var readShapes = CampShapes(world, site);
            var readSight = SightAhead(world, site.Index);
            _work.Add(new PopulationBuild(Build, () => _built.Enqueue(new BuiltTown(site.Index, loadId, [], []))));

            void Build()
            {
                readShapes?.Invoke();
                readSight?.Invoke();
                _built.Enqueue(BuildTown(site, loadId, seed, walk, held, owned, admit, customizers, tick));
            }
        }
    }

    /// <summary>
    /// On a server, works out the rooms and lights of a town's buildings on the build thread before <see cref="CommitTownStep"/> registers them.
    /// Null elsewhere or when they are added already.
    /// </summary>
    Action? SightAhead(World world, int site) =>
        world.Settings.Server is not null && _data.Sight is { } sight ? world.Fixtures.SightReader(sight, _data, site) : null;

    /// <summary>
    /// Finishes a placed site's population on the simulation thread after its build has been accepted, either synchronously when
    /// <paramref name="drain"/> is true or incrementally across ticks via <see cref="CommitTownStep"/>.
    /// </summary>
    void CommitTown(World world, BuiltTown town, SiteState state, bool drain = false)
    {
        if (drain)
        {
            long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
            var site = _data.Sites[town.Site];
            world.Fixtures.RegisterSite(world, _data, town.Site);
            SpawnPreamble(world, town, site, state);
            SpawnSquadsRange(world, town, site, state, 0, town.Squads.Count);
            SpawnFinale(world, town, site, state);
            state.PendingTown = null;
            if (SimDiag)
            {
                double totalMs = ElapsedMs(t0, Stopwatch.GetTimestamp());
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"simdiag   pop.commit tick={world.Tick} site={town.Site}({site.Town.Name}) drain squads={town.Squads.Count} total={totalMs:F2}ms"));
            }

            return;
        }

        state.PendingTown = new PendingCommit { Town = town };
        if (!_committingSites.Contains(town.Site)) _committingSites.Add(town.Site);
        if (CommitTownStep(world, town.Site, RegisterBuildingsPerTick, SpawnSquadsPerTick)) _committingSites.Remove(town.Site);
    }

    /// <summary>
    /// Executes one deterministic step of an in-progress town commit (at most <paramref name="maxBuildings"/> fixture registrations or
    /// <paramref name="maxSquads"/> spawned squads), returning <see langword="true"/> once the town reaches <see cref="SiteStatus.Loaded"/>.
    /// </summary>
    bool CommitTownStep(World world, int siteIndex, int maxBuildings, int maxSquads)
    {
        var state = _states[siteIndex];
        if (state.PendingTown is not { } pending || state.Status != SiteStatus.Loading || state.LoadId != pending.Town.LoadId)
        {
            state.PendingTown = null;
            return true;
        }

        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        var town = pending.Town;
        var site = _data.Sites[town.Site];
        if (!pending.FixturesDone)
        {
            bool registerAhead = world.Settings.Server is not null && maxBuildings != int.MaxValue && !world.Fixtures.IsRegistered(town.Site);
            if (!world.Fixtures.RegisterSiteStep(world, _data, town.Site, maxBuildings))
            {
                if (SimDiag)
                {
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"simdiag   pop.step tick={world.Tick} site={town.Site}({site.Town.Name}) fixtures ms={ElapsedMs(t0, Stopwatch.GetTimestamp()):F2}"));
                }

                return false;
            }

            pending.FixturesDone = true;
            if (registerAhead) return false;
        }

        if (!pending.PreambleDone)
        {
            SpawnPreamble(world, town, site, state);
            pending.PreambleDone = true;
            if (maxSquads != int.MaxValue && town.Squads.Count > 0)
            {
                if (SimDiag)
                {
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"simdiag   pop.step tick={world.Tick} site={town.Site}({site.Town.Name}) preamble ms={ElapsedMs(t0, Stopwatch.GetTimestamp()):F2}"));
                }

                return false;
            }
        }

        int end = maxSquads == int.MaxValue ? town.Squads.Count : Math.Min(town.Squads.Count, pending.SquadCursor + maxSquads);
        if (pending.SquadCursor < end)
        {
            int from = pending.SquadCursor;
            SpawnSquadsRange(world, town, site, state, from, end);
            pending.SquadCursor = end;
            if (pending.SquadCursor < town.Squads.Count)
            {
                if (SimDiag)
                {
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"simdiag   pop.step tick={world.Tick} site={town.Site}({site.Town.Name}) squads={from}..{end}/{town.Squads.Count} ms={ElapsedMs(t0, Stopwatch.GetTimestamp()):F2}"));
                }

                return false;
            }
        }

        SpawnFinale(world, town, site, state);
        state.PendingTown = null;
        if (SimDiag)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"simdiag   pop.step tick={world.Tick} site={town.Site}({site.Town.Name}) done ms={ElapsedMs(t0, Stopwatch.GetTimestamp()):F2}"));
        }

        return true;
    }

    /// <summary>
    /// Whether the host's <see cref="ZoneGate"/> lets the town be made: the navmesh is ready in its own zone and in each of its
    /// <see cref="TownSite.Coverage"/> zones (engine choice: its residents stand in buildings of those zones too, and one made where the mesh is not
    /// loaded yet would stand on the terrain under its floor; #1125: World's End's library in the zone beside its own).
    /// </summary>
    bool TownZonesReady(TownSite site)
    {
        if (ZoneGate is not { } gate) return true;
        if (!gate(site.Zone)) return false;

        foreach (var zone in site.Coverage)
            if (!gate(zone)) return false;

        return true;
    }

    /// <summary>
    /// The towns not made yet because the navmesh of one of their zones is not ready (<see cref="TownZonesReady"/>), as of the last look. Their
    /// people and containers are missing until then, though a player standing there sees the buildings and furniture.
    /// </summary>
    internal IReadOnlyList<TownSite> WaitingTowns => _waitingTowns;

    /// <summary>
    /// The list behind <see cref="WaitingTowns"/>, filled anew at each look.
    /// </summary>
    readonly List<TownSite> _waitingTowns = [];

    /// <summary>
    /// Zones a nest waits for whose navmesh is not ready (<see cref="LayoutZonesReady"/>), as of the last look. The host loads their navmesh; they
    /// are not active, so nothing else is made in them.
    /// </summary>
    public IReadOnlyCollection<ZoneCoordinate> LayoutZones => _layoutZones;

    /// <summary>
    /// The set behind <see cref="LayoutZones"/>, filled anew at each look.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _layoutZones = [];

    /// <summary>
    /// Whether the navmesh is ready in every zone the layout of <paramref name="nest"/> at <paramref name="at"/> looks at
    /// (<see cref="NestFurniture.NavZones"/>). Engine choice: the original waits for the nest's own zone only. Here a nest beside a border would be
    /// laid out differently by which of its neighbours happen to be loaded, and its pieces are numbered in order, so a save's cage could name
    /// another piece after a load. The wait has an end (<see cref="WaitedForLayout"/>).
    /// </summary>
    bool LayoutZonesReady(TownData nest, Vector2 at)
    {
        bool ready = true;
        foreach (var zone in NestFurniture.NavZones(nest, at)) ready &= NavmeshReady(zone);

        return ready;
    }

    /// <summary>
    /// How long (game seconds) a nest whose own zone is ready waits for its neighbours' navmesh (engine choice). Zones are built one at a time, those
    /// with the player's characters in them first, so with squads all over the map and no cached meshes a neighbour can take many minutes; the
    /// nest is then laid out on what is there, as the original does.
    /// </summary>
    const double LayoutWaitSeconds = 60;

    /// <summary>
    /// A nest not looked at for this long (game seconds) starts its wait again: its zone was left meanwhile.
    /// </summary>
    const double LayoutWaitGap = 10;

    /// <summary>
    /// Whether a nest whose layout zones are not ready has waited for them long enough (<see cref="LayoutWaitSeconds"/>); called at each look at
    /// which they are not.
    /// </summary>
    static bool WaitedForLayout(World world, SiteState state)
    {
        long now = world.Tick;
        if (state.LayoutWaitFrom < 0 || (now - state.LayoutWaitSeen) * world.TickSeconds > LayoutWaitGap) state.LayoutWaitFrom = now;
        state.LayoutWaitSeen = now;
        if ((now - state.LayoutWaitFrom) * world.TickSeconds < LayoutWaitSeconds) return false;

        state.LayoutWaitFrom = -1;
        return true;
    }

    /// <summary>
    /// Whether a zone's navmesh is ready (<see cref="ZoneGate"/>); a missing one is added to <see cref="LayoutZones"/>.
    /// </summary>
    bool NavmeshReady(ZoneCoordinate zone)
    {
        if (ZoneGate is not { } gate || !zone.IsInsideGrid || gate(zone)) return true;

        _layoutZones.Add(zone);
        return false;
    }

    /// <summary>
    /// A town waiting for its zones (<see cref="TownZonesReady"/>) asks for its coverage zones for as long as its own zone is asked for, so their
    /// navmesh is loaded (<see cref="AskTownZones"/> asks only for a town loaded or loading).
    /// </summary>
    void AskCoverage(TownSite site)
    {
        if (!_loadedUntil.TryGetValue(site.Zone, out long until)) return;

        foreach (var zone in site.Coverage) Ask(zone, until);
    }

    /// <summary>
    /// Whether towns are being loaded behind the loading screen (they keep their TOWN: no override is checked then): the population's own loading
    /// step (<see cref="PrepareLoading"/>) or a tick the host's loading screen covers (<see cref="World.LoadingScreen"/>, a new world's first tick,
    /// where a town whose navigation is ready already loads).
    /// </summary>
    bool BehindLoadingScreen(World world) => _preparingLoad || world.LoadingScreen;

    /// <summary>
    /// The original's <c>ZoneManager::checkForRepopulateTown</c> at a town's load (docs/game/factions-squads-towns.md "Town overrides"): not behind
    /// the loading screen, nor for a town of the player's faction, a town replaced whose new residents have not been made yet (the original's
    /// <c>updatedTownOverrides</c>) answers yes again without looking; else, not for a town held (<see cref="Held"/>), the winning
    /// <c>override town</c> (<see cref="TownOverrides.Choose"/>) takes the town's place (<see cref="ApplyVersion"/>). Either way its zone is reset
    /// (<see cref="ResetZone"/>). A change made away from a load (<see cref="SiteState.SwitchedAway"/>), and in Meitou mode
    /// (<see cref="OffscreenOverrides"/>) any pending change, is made behind the loading screen and for the player's town too. Whether the town is
    /// to be made afresh.
    /// </summary>
    bool Replace(World world, TownSite site)
    {
        var state = _states[site.Index];
        bool gated = BehindLoadingScreen(world) || PlayersTown(world, site);
        if (state.Repopulate && (!gated || state.SwitchedAway || OffscreenOverrides))
        {
            ResetZone(world, site);
            return true;
        }

        if (gated || Held(site.Index)) return false;
        if (Winner(world, site) is not { } best) return false;

        ApplyVersion(world, site, best, offscreen: false);
        return true;
    }

    /// <summary>
    /// The town's winning <c>override town</c> now (<see cref="TownOverrides.Choose"/>); never one under the server's
    /// <see cref="World.NoTakeovers"/> (Meitou): towns stay the version they are, whatever the world states say. Every check of a town's list asks
    /// here.
    /// </summary>
    TownData? Winner(World world, TownSite site) => world.NoTakeovers ? null : _overrides.Choose(site, States);

    /// <summary>
    /// Whether <paramref name="site"/> belongs to the player's faction (the original never replaces such a town).
    /// </summary>
    bool PlayersTown(World world, TownSite site) =>
        _data.FactionOfSite(site.Index) is >= 0 and var f && _data.IsPlayerFaction(world, f);

    /// <summary>
    /// Puts <paramref name="version"/> in the town's place (null: back to its own record; the record itself, as an override naming its own TOWN
    /// puts it, stays the replacement, as in the original), its new residents to be made at its next load, its zone reset (<see cref="ResetZone"/>);
    /// the change is logged and the observers told (<see cref="ITownSwitchObserver"/>), then in Meitou mode the platoons of the old version that no
    /// observer moved go (<see cref="DropHomeless"/>).
    /// </summary>
    void ApplyVersion(World world, TownSite site, TownData? version, bool offscreen)
    {
        string? from = site.Replacement?.Id;
        int owner = _data.FactionOfSite(site.Index);
        _data.SetReplacement(site.Index, version);
        _states[site.Index].Repopulate = true;
        _states[site.Index].SwitchedAway |= offscreen;
        _overrides.Changed(site.Index);
        ChangeHands(world, site, owner, claim: false, () => ResetZone(world, site));

        var homeless = Homeless(world, site);
        LogSwitch(site, version, offscreen);
        world.TownSwitchObservers.Observe(world, new TownSwitch(world.Tick, site.Index, from, version?.Id, homeless, offscreen));
        if (OffscreenOverrides) DropHomeless(world, site, homeless);
    }

    /// <summary>
    /// One town log line for a town that changed version.
    /// </summary>
    void LogSwitch(TownSite site, TownData? version, bool offscreen)
    {
        if (_townLog.Count >= 256) _townLog.RemoveAt(0);
        string where = offscreen ? " (off screen)" : "";
        _townLog.Add($"{site.Record.Name}: now {version?.Name ?? site.Record.Name}{where}");
    }

    /// <summary>
    /// The unloaded platoons of a town that changed version that no longer belong to it (<see cref="Outdated"/>), in id order.
    /// </summary>
    List<int> Homeless(World world, TownSite site)
    {
        var homeless = new List<int>();
        foreach (var p in world.Platoons.All)
            if (p.State == PlatoonState.Unloaded && Outdated(p, site)) homeless.Add(p.Id);
        return homeless;
    }

    /// <summary>
    /// The platoons of the old version still homeless once the observers heard of the change (none moved them, <see cref="RehomePlatoon"/>) go
    /// (<see cref="Despawn"/>, their uniques released), in Meitou mode. The original, and Faithful, leaves them to its activation, which refuses
    /// them (spawn mode 3, <see cref="RefuseReplacedHome"/>); dropping them at the change keeps a town changed back from bringing an old garrison
    /// back (engine choice).
    /// </summary>
    void DropHomeless(World world, TownSite site, List<int> homeless)
    {
        foreach (int id in homeless)
        {
            if (world.Platoons.Find(id) is { State: PlatoonState.Unloaded } p && Outdated(p, site)) Despawn(world, p);
        }
    }

    /// <summary>
    /// Whether a platoon is one of a town's own (not a guest's, a campaign's or a roaming one) that does not belong to its version now: a save's by
    /// its <c>basetown</c> (<see cref="HomeFits(Platoon)"/>), one stored this session by the TOWN it was stored from (<see cref="Platoon.BaseTown"/>;
    /// unknown: it belongs), or one a code mod's claim made others in place of (<see cref="Platoon.Superseded"/>).
    /// </summary>
    bool Outdated(Platoon p, TownSite site)
    {
        if (p.Origin != site.Index || !p.Pinned || p.Guest || p.Campaign is not null) return false;
        if (p.Superseded) return true;
        if (p.Saved is not null) return !HomeFits(p);

        return p.BaseTown is { } home && home != TownIdOf(site);
    }

    /// <summary>
    /// The TOWN a site is now: its replacement's id, or "" for its own record (the key of <see cref="TownOverrides.Revisits"/>).
    /// </summary>
    internal static string VersionOf(TownSite site) => site.Replacement?.Id ?? "";

    /// <summary>
    /// The TOWN record a site is now: its replacement's id, else its own record's (what a save writes as its platoons' <c>basetown</c>).
    /// </summary>
    internal static string TownIdOf(TownSite site) => site.Replacement?.Id ?? site.Record.Id;

    /// <summary>
    /// How many towns changed version off screen in this world (each one also logged: <see cref="TakeTownLog"/>).
    /// </summary>
    public int OffscreenSwitches => _overrides.OffscreenSwitches;

    /// <summary>
    /// Whether <paramref name="site"/>'s new residents are still to be made at its next load.
    /// </summary>
    public bool OverridePending(int site) => _states[site].Repopulate;

    /// <summary>
    /// Whether a save writes <see cref="OverridePendingKey"/> for <paramref name="site"/>: its residents still to be made, in Meitou mode or after a
    /// change made away from a load (Faithful keeps a load's own change unsaved, as the original's <c>updatedTownOverrides</c>).
    /// </summary>
    public bool OverrideSaved(int site) => _states[site].Repopulate && (OffscreenOverrides || _states[site].SwitchedAway);

    /// <summary>
    /// A code mod asks for a town's <c>override town</c> list now, as its zone's load would (engine API, docs/modding.md "Town overrides"): the
    /// winner, if any, takes the town's place at once. False, changing nothing, for an unknown town, one loaded or loading or whose zone is active,
    /// one of the player's faction, one held, or when no entry qualifies. Serial phases only.
    /// </summary>
    public bool CheckOverrides(World world, int site)
    {
        if (!Switchable(world, site) || Winner(world, _data.Sites[site]) is not { } best) return false;

        SwitchOffscreen(world, _data.Sites[site], best);
        return true;
    }

    /// <summary>
    /// A code mod puts a TOWN of its choice in a town's place (engine API, docs/modding.md "Town overrides"): <paramref name="town"/> (a TOWN
    /// record's string id; null or the town's own id: back to its own record, residents made afresh). Held towns and towns of the player's faction
    /// may be switched this way. False, changing nothing, for an unknown town, one loaded or loading or whose zone is active, a record that is no
    /// TOWN, or the version already in place. Serial phases only.
    /// </summary>
    public bool ApplyTownVersion(World world, int site, string? town) => ApplyTownVersion(world, site, town, keepResidents: false);

    /// <summary>
    /// <see cref="ApplyTownVersion(World, int, string)"/>, or with <paramref name="keepResidents"/> a change that keeps the town's people (engine
    /// API, docs/modding.md "Town overrides"): its own platoons stay its residents under the new version, in their homes, with their characters,
    /// uniques, purses, shops and factions; its zone is not reset, non-human buildings, fixtures and item slots take the new version's owner while
    /// human-owned buildings stay untouched, the observers hear the change with no one homeless, and the new version makes residents only as any
    /// town does, so a town made once makes none (<see cref="KeepOffscreen"/>). Same refusals. Serial phases only.
    /// </summary>
    public bool ApplyTownVersion(World world, int site, string? town, bool keepResidents)
    {
        if (!Switchable(world, site, byMod: true) || !TryVersion(_data.Sites[site], town, out var version)) return false;

        if (keepResidents) KeepOffscreen(world, _data.Sites[site], version);
        else SwitchOffscreen(world, _data.Sites[site], version);
        return true;
    }

    /// <summary>
    /// Applies the current town version's building swaps, layouts, resident ruins and non-human ownership to unloaded town <paramref name="site"/>
    /// across previously loaded zones too (engine API, docs/modding.md "Town overrides"): every human-owned building and its contents are never
    /// touched; non-human buildings named in <paramref name="keepBuildings"/> keep their structure, interior and contents while taking the town's
    /// new faction owner. False, changing nothing, during the parallel phase or for an unknown, loaded, loading or active-zone town. Serial phases
    /// only.
    /// </summary>
    public bool ApplyTownBuildings(World world, int site, IReadOnlySet<string>? keepBuildings = null)
    {
        if (world.Characters.Phase == TablePhase.Parallel || !Switchable(world, site, byMod: true)) return false;

        if (world.Fixtures.IsPartial(site)) world.Fixtures.RegisterSite(world, _data, site);
        world.Fixtures.ApplyKeptBuildings(world, _data, site, keepBuildings);
        NoteFurnished(_data.Sites[site]);
        return true;
    }

    /// <summary>
    /// A claimed town's homes were laid out for the squads it has now, so a load does it again (<see cref="HeldTownClaim.Furnished"/>).
    /// </summary>
    void NoteFurnished(TownSite site)
    {
        if (site.Held is { Furnished: false } held) _data.SetClaim(site.Index, held with { Furnished = true });
    }

    /// <summary>
    /// The version <paramref name="town"/> names for <paramref name="target"/> (null or the town's own id: its own record, <paramref name="version"/>
    /// null); false for a record that is no TOWN or the version already in place.
    /// </summary>
    bool TryVersion(TownSite target, string? town, out TownData? version)
    {
        version = null;
        if (town is not null && town != target.Record.Id)
        {
            if (_data.Db.Find(town) is not { Type: FcsRecordType.Town } record) return false;
            version = TownData.From(record);
        }

        return (version?.Id ?? "") != VersionOf(target);
    }

    /// <summary>
    /// A code mod's change that keeps the residents (<see cref="ApplyTownVersion(World, int, string, bool)"/>): the version put in place, the town's
    /// own platoons of the old version retagged to the new one (<see cref="Retag"/>), so their activation and a save take them as its; logged,
    /// heard with no one homeless and counted as a change off screen. Residents still to be made from an earlier change are the new version's, its
    /// homes laid out for them again (<see cref="ResetZone"/>).
    /// </summary>
    void KeepOffscreen(World world, TownSite site, TownData? version)
    {
        string from = VersionOf(site);
        string? fromId = site.Replacement?.Id;
        int owner = _data.FactionOfSite(site.Index);
        var kept = Own(world, site).Where(p => !Outdated(p, site)).ToList();
        _data.SetReplacement(site.Index, version);
        _overrides.Changed(site.Index);
        Retag(kept, TownIdOf(site));
        KeepResidents(world, site, owner, claim: false, lived: kept.Count > 0);

        LogSwitch(site, version, offscreen: true);
        world.TownSwitchObservers.Observe(world, new TownSwitch(world.Tick, site.Index, fromId, version?.Id, [], Offscreen: true));
        _overrides.Visited(site.Index, from, VersionOf(site));
        _overrides.CountOffscreen();
    }

    /// <summary>
    /// The town's own platoons: not a guest's, a campaign's or a roaming one.
    /// </summary>
    static IEnumerable<Platoon> Own(World world, TownSite site) =>
        world.Platoons.All.Where(p => p.Origin == site.Index && p.Pinned && !p.Guest && p.Campaign is null);

    /// <summary>
    /// The rest of a change that keeps the residents, once the town's data is changed: its buildings go to its new owner as they stand; residents
    /// still to be made from an earlier change are the new ones, their homes laid out again. <paramref name="owner"/>: the faction the town was
    /// before; <paramref name="claim"/>: whether a code mod's claim changed; <paramref name="lived"/>: whether it has anyone to keep.
    /// </summary>
    void KeepResidents(World world, TownSite site, int owner, bool claim, bool lived)
    {
        // A place made with nobody living there (a ruin) has no one to keep: the new version makes its own residents, as in one never made.
        if (!lived && PoolsOf(site.Index) is { Started: true, Residents.Desired: 0 } pools)
            (pools.Started, pools.Ded) = (false, false);

        var state = _states[site.Index];
        if (state.Repopulate)
        {
            state.SwitchedAway = true;
            ChangeHands(world, site, owner, claim, () => ResetZone(world, site));
            return;
        }

        if (world.Fixtures.IsPartial(site.Index)) world.Fixtures.RegisterSite(world, _data, site.Index);
        ChangeHands(world, site, owner, claim,
            () => world.Fixtures.TownKept(world, _data, site.Index, swap: state.Status == SiteStatus.Unloaded));
    }

    /// <summary>
    /// Runs a town change's own step on the buildings, <paramref name="step"/>, between the two that settle what a human faction gets or loses with
    /// the town (<see cref="Locks.FixtureRegistry.TownOwnerChanging"/>), then gives a claimed town's camp, seats and machines their owner and fits
    /// its twin (<see cref="TownTwins"/>). <paramref name="was"/>: the owner before; <paramref name="claim"/>: whether a code mod's claim changed.
    /// </summary>
    void ChangeHands(World world, TownSite site, int was, bool claim, Action step)
    {
        var kept = world.Fixtures.TownOwnerChanging(world, _data, site.Index, was, claim);
        step();
        world.Fixtures.TownOwnerSettled(world, _data, site.Index, kept, claim);
        if (_data.FactionOfSite(site.Index) == was)
        {
            if (claim && site.Held is null) world.NestBuildings.LayAgain(NestBuildings.TownCamp(site.Index));
            return;
        }

        GiveCamp(world, site.Index);
        if (claim)
        {
            world.Fixtures.GiveSeats(_data, site.Index);
            world.SystemOf<Production.ProductionSystem>()?.TownChangedHands(world, site);
        }

        TownTwins.Follow(world, _data, site);
    }

    /// <summary>
    /// Mod <paramref name="mod"/> (its manifest id) changes who owns a placed town and which squads it is filled with, the town keeping its TOWN, or
    /// takes its claim back (<paramref name="claim"/> null; engine API, not in the original; docs/modding.md "Town claims"). The claim lies over
    /// whatever version the town is and is saved with the world; a load without the mod releases it (<see cref="DropUnownedTownClaims"/>). With
    /// <paramref name="keepResidents"/> the town's people and buildings stay as they are under the new owner, in a town that is in the world too, and
    /// the claimed squads come as places fall empty; without, the residents are made afresh at the town's next load and its buildings reset, as a
    /// change of version does. True for the claim the mod already has too. False, changing nothing, during the parallel phase, for an unknown town,
    /// an empty mod id, another mod's town, a claim that claims nothing or names a faction or squad the world lacks, a release of a claim the mod
    /// does not have, and a town on its way in or out (<paramref name="keepResidents"/>) or not away from the world (without). Serial phases only.
    /// </summary>
    public bool ClaimTown(World world, int site, string mod, TownClaim? claim, bool keepResidents = true)
    {
        if (world.Characters.Phase == TablePhase.Parallel || (uint)site >= (uint)_data.Sites.Count || string.IsNullOrEmpty(mod)) return false;

        var town = _data.Sites[site];
        if (town.Held is { } held ? held.Owner != mod : claim is null) return false;
        if (claim is not null && !TownClaims.Valid(_data, claim)) return false;
        if (claim is not null && claim.Equals(town.Claim)) return true;
        if (!(keepResidents && _states[site].Status == SiteStatus.Loaded) && !Switchable(world, site, byMod: true)) return false;

        ChangeClaim(world, town, mod, claim?.Own(), afresh: !keepResidents);
        return true;
    }

    /// <summary>
    /// What code mods claim of town <paramref name="site"/>; null for an unknown town or one not claimed.
    /// </summary>
    public TownClaim? TownClaimOf(int site) => (uint)site < (uint)_data.Sites.Count ? _data.Sites[site].Claim : null;

    /// <summary>
    /// The manifest id of the mod that claims town <paramref name="site"/>; null for an unknown town or one not claimed.
    /// </summary>
    public string? TownClaimOwner(int site) => (uint)site < (uint)_data.Sites.Count ? _data.Sites[site].Held?.Owner : null;

    /// <summary>
    /// The town claims (<see cref="ClaimTown"/>) of mods that are not running (<paramref name="running"/> says no) are released, so their towns go
    /// back to their version's owner and squads: those whose homes were furnished for the claimed squads make their residents afresh, the others keep
    /// them. How many were. Called at a load before the loading screen's towns are made.
    /// </summary>
    public static int DropUnownedTownClaims(World world, Func<string, bool> running)
    {
        if (world.SystemOf<PopulationSystem>() is not { } population) return 0;

        var unowned = population._data.Sites.Where(s => s.Held is { } held && !running(held.Owner)).ToList();
        foreach (var site in unowned) population.ChangeClaim(world, site, site.Held!.Owner, null, afresh: site.Held.Furnished);
        return unowned.Count;
    }

    /// <summary>
    /// Changes a town's claim (null: none), its people kept or made <paramref name="afresh"/>; logged and heard by the observers, then the platoons
    /// of a town made afresh that no observer moved go.
    /// </summary>
    void ChangeClaim(World world, TownSite site, string mod, TownClaim? claim, bool afresh)
    {
        var from = site.Claim;
        int owner = _data.FactionOfSite(site.Index);
        var own = Own(world, site).ToList();
        _data.SetClaim(site.Index, claim is null ? null : new HeldTownClaim(mod, claim, Furnished: afresh || site.Held is { Furnished: true }));
        if (afresh)
        {
            _states[site.Index].Repopulate = true;
            _states[site.Index].SwitchedAway = true;
            ChangeHands(world, site, owner, claim: true, () => ResetZone(world, site));
            foreach (var p in own) p.Superseded = p.State != PlatoonState.Unloaded;   // those that are away from home, in the world: none comes back
        }
        else KeepResidents(world, site, owner, claim: true, lived: own.Count > 0);

        List<int> homeless = afresh ? [.. own.Where(p => p.State == PlatoonState.Unloaded).Select(p => p.Id)] : [];
        LogClaim(site, mod, claim);
        world.TownSwitchObservers.Observe(world,
            new TownClaimChange(world.Tick, site.Index, mod, from, claim, owner, _data.FactionOfSite(site.Index), homeless));
        foreach (int id in homeless)
        {
            if (world.Platoons.Find(id) is { State: PlatoonState.Unloaded, Guest: false } p && p.Origin == site.Index) Despawn(world, p);
        }
    }

    /// <summary>
    /// One town log line for a town a code mod claimed or released.
    /// </summary>
    void LogClaim(TownSite site, string mod, TownClaim? claim)
    {
        int owner = _data.FactionOfSite(site.Index);
        string of = owner >= 0 ? _data.FactionRecord(owner).Name : "no one";
        Log($"{site.Record.Name}: {(claim is null ? "released" : "claimed")} by mod {mod}, now of {of}");
    }

    /// <summary>
    /// Kept platoons belong to TOWN <paramref name="town"/> now: the TOWN they were stored from (<see cref="Platoon.BaseTown"/>) and a save's
    /// <c>basetown</c>, which its activation tests (<see cref="HomeFits(Platoon)"/>) and the next save writes.
    /// </summary>
    static void Retag(List<Platoon> kept, string town)
    {
        foreach (var p in kept)
        {
            if (p.BaseTown is not null) p.BaseTown = town;
            if (p.Saved is not { } saved) continue;

            saved.RetaggedBaseTown = town;
            saved.ClearLegacyBaseTown();
        }
    }

    /// <summary>
    /// Mod <paramref name="mod"/> (its manifest id) lets residents of other factions into a town of the player's faction, or stops (engine API, not
    /// in the original; docs/modding.md "Town overrides"): while it does, the town's resident pick, which the player's towns otherwise skip, houses
    /// the entries whose template names a faction other than the player's and not in <paramref name="excluded"/> (string ids), in the buildings the
    /// player was not given. Checked each time the town makes residents; one whose new residents are still to be made has its homes laid out for
    /// them again. Saved with the town in the mod's name (<see cref="GuestResidents.OwnerKey"/>); a load without the mod releases it
    /// (<see cref="DropUnownedGuestResidents"/>). True for the town's current value too; false for an unknown town, an empty mod id or a town
    /// another mod flagged. Serial phases only.
    /// </summary>
    public bool AllowGuestResidents(World world, int site, string mod, bool allowed, IReadOnlyCollection<string>? excluded = null)
    {
        if ((uint)site >= (uint)_data.Sites.Count || !_data.Guests.Set(site, mod, allowed, excluded, out bool changed)) return false;

        var town = _data.Sites[site];
        var state = _states[site];
        if (changed && state.Repopulate && state.Status == SiteStatus.Unloaded && PlayersTown(world, town)) ResetZone(world, town);
        return true;
    }

    /// <summary>
    /// The guest flags (<see cref="AllowGuestResidents"/>) of mods that are not running (<paramref name="running"/> says no) are released, so their
    /// towns go back to the game's rule; how many were. Called at a load before the loading screen's towns are made.
    /// </summary>
    public static int DropUnownedGuestResidents(World world, Func<string, bool> running) =>
        world.SystemOf<PopulationSystem>()?._data.Guests.DropUnowned(running) ?? 0;

    /// <summary>
    /// A code mod takes a town out of the override checks, or gives it back (engine API, docs/modding.md "Town overrides"): held, neither its
    /// zone's load nor the off-screen look chooses a new version for it, and only <see cref="ApplyTownVersion(World, int, string)"/> changes it
    /// (residents already due are still made). Not saved: the mod holds it again in <c>IWorldReady</c>.
    /// <see cref="HoldTown(int, string, bool)"/> takes one in the mod's name. False for an unknown town or one a mod holds in its name. Serial
    /// phases only.
    /// </summary>
    public bool HoldTown(int site, bool held) => (uint)site < (uint)_data.Sites.Count && _overrides.Hold(site, held);

    /// <summary>
    /// A code mod takes a town hold in its own name, or releases it (engine API, docs/modding.md "Town overrides"): as
    /// <see cref="HoldTown(int, bool)"/>, but only mod <paramref name="mod"/> (its manifest id) may release it. Not saved: the mod holds it again
    /// in <c>IWorldReady</c>. False for an unknown town, an empty mod id, a hold another mod has (named or not), and a release of a hold that is
    /// not the mod's. Serial phases only.
    /// </summary>
    public bool HoldTown(int site, string mod, bool held) => (uint)site < (uint)_data.Sites.Count && _overrides.Hold(site, mod, held);

    /// <summary>
    /// Whether a code mod holds town <paramref name="site"/> (named or unnamed); false for an unknown town.
    /// </summary>
    public bool IsTownHeld(int site) => (uint)site < (uint)_data.Sites.Count && _overrides.IsHeld(site);

    /// <summary>
    /// The manifest id of the mod holding town <paramref name="site"/> in its name; null for an unknown town, one not held, or an unnamed hold.
    /// </summary>
    public string? TownHoldOwner(int site) => (uint)site < (uint)_data.Sites.Count ? _overrides.HoldOwner(site) : null;

    /// <summary>
    /// A code mod moves an unloaded town platoon (one a town's change leaves homeless, say: <see cref="TownSwitch.Homeless"/>) to another town at
    /// once, as a guest (engine API, docs/modding.md "Town overrides"): it travels no road, keeps its characters, uniques and purse, leaves its shop,
    /// home and any bed or cage in its old town, and stays at the host town (<see cref="Platoon.Guest"/>), which still makes its own residents; its
    /// members come back round the host town's centre when the town loads. False, changing nothing, for a platoon that is not an unloaded town
    /// platoon or is in a campaign, or a host town that is unknown, its own, loaded or loading. Serial phases only.
    /// </summary>
    public bool RehomePlatoon(World world, int platoon, int site)
    {
        if (world.Characters.Phase == TablePhase.Parallel) return false;
        if (world.Platoons.Find(platoon) is not { State: PlatoonState.Unloaded, Campaign: null, Pinned: true } p || p.Origin < 0) return false;
        if ((uint)site >= (uint)_data.Sites.Count || site == p.Origin || _states[site].Status != SiteStatus.Unloaded) return false;

        SettleShop(world, p);
        if (p.Stored is { } stored)
        {
            stored.HomeBuilding = null;
            ReleaseHeldMembers(stored);
        }

        if (p.Saved is { } saved)
        {
            saved.Rehomed = true;
            ReleaseHeldMembers(saved);
        }

        p.Imprisoned = false;
        p.CagedAtLoad = false;

        var at = _data.Sites[site].Position;
        p.Origin = site;
        p.Position = new Vector2(at.X, at.Z);
        p.Guest = true;
        p.BaseTown = null;
        p.Superseded = false;
        return true;
    }

    /// <summary>
    /// Drops old-town bed and cage occupancy from a stored platoon's members so rehoming does not bind them back to fixtures in their former town.
    /// </summary>
    static void ReleaseHeldMembers(StoredSquad stored)
    {
        foreach (var m in stored.Members) ClearHeld(m.Cold);
        foreach (var m in stored.Dead) ClearHeld(m.Cold);
    }

    /// <summary>
    /// Drops old-town bed and cage occupancy from a saved platoon's kept cold states without mutating its immutable loaded save records (unvisited
    /// members ignore saved held state while <see cref="Saving.SavedPlatoon.Rehomed"/> is set, and save capture clears the cloned records).
    /// </summary>
    static void ReleaseHeldMembers(Saving.SavedPlatoon saved)
    {
        foreach (var m in saved.Members)
        {
            if (m.Cold is { } cold) ClearHeld(cold);
        }
    }

    /// <summary>
    /// Clears a detached character's held fixture state (bed or cage) and sentence.
    /// </summary>
    static void ClearHeld(CharacterCold cold)
    {
        cold.InSomething = Locks.HeldState.None;
        cold.InWhat = null;
        cold.SentenceStart = 0;
        cold.SentenceLength = 0;
        cold.CageClips = default;
        cold.OperateClip = null;
        cold.OperateClipStart = null;
    }

    /// <summary>
    /// A platoon leaving its town leaves its shop: what its trader window changed is written into the shop's containers, which stay in the town
    /// for its next trader (<see cref="SettleOldShop"/>, which also reads a save's shop not read yet). The save's record forgets the stock, so the
    /// platoon does not bring it to its new town.
    /// </summary>
    void SettleShop(World world, Platoon p)
    {
        SettleOldShop(world, p, HomeOf(world, p, _data.Sites[p.Origin]));
        if (p.Stored is { } stored) stored.Shop = null;
        if (p.Saved is not { } saved) return;

        saved.Shop = null;
        Saving.ShopSave.Forget(saved.Source.Record);
    }

    /// <summary>
    /// Whether a town may change version away from its zone's load: known, its residents not in the world (not loading, not loaded, not waiting
    /// to unload), its zone not active (a load a zone gate put off is retried there); for the override checks also not held and not of the
    /// player's faction (a mod's own choice, <paramref name="byMod"/>, may switch those). The loading screen does not refuse a code mod's call: it
    /// gates a town's check at its own load, and the off-screen look skips its whole pass then (<see cref="StepOverrides"/>).
    /// </summary>
    bool Switchable(World world, int site, bool byMod = false)
    {
        if ((uint)site >= (uint)_data.Sites.Count || _states[site].Status != SiteStatus.Unloaded) return false;
        if (_active.Contains(_data.Sites[site].Zone)) return false;

        return byMod || (!Held(site) && !PlayersTown(world, _data.Sites[site]));
    }

    /// <summary>
    /// Whether no override check may switch the town: a code mod holds it (<see cref="HoldTown(int, bool)"/>), or it stands in for a saved version
    /// the data lacks (<see cref="TownSite.UnknownReplacement"/>, a removed mod's), kept unchanged for that mod's return.
    /// </summary>
    bool Held(int site) => _overrides.IsHeld(site) || _data.Sites[site].UnknownReplacement is not null;

    /// <summary>
    /// The off-screen look, after the zones' loads (<see cref="PopulationSettings.OffscreenOverrides"/>): in Meitou mode, each switchable town
    /// (<see cref="Switchable"/>) takes its winning override at once, unless that would bring it back to a version it already held since its own
    /// tested world states' answers last changed (<see cref="TownOverrides.Revisits"/>), so a two-way pair moves once per change, not at every
    /// look; a chain moves one step per look. A town with nothing to take is looked at again only once one of its answers or its TOWN changes.
    /// </summary>
    void StepOverrides(World world)
    {
        if (!OffscreenOverrides || BehindLoadingScreen(world)) return;

        _overrides.Answers(States, _data.Sites);
        foreach (var site in _data.Sites)
        {
            if (site.Town.OverrideTown.Count == 0 || _overrides.IsSettled(site.Index) || !Switchable(world, site.Index)) continue;

            var best = Winner(world, site);
            if (best is null || _overrides.Revisits(site.Index, best.Id)) _overrides.Settle(site.Index);
            else SwitchOffscreen(world, site, best);
        }
    }

    /// <summary>
    /// A town changed away from its zone's load: its version applied (<see cref="ApplyVersion"/>), recorded against switching it back and counted.
    /// </summary>
    void SwitchOffscreen(World world, TownSite site, TownData? version)
    {
        string from = VersionOf(site);
        ApplyVersion(world, site, version, offscreen: true);
        _overrides.Visited(site.Index, from, VersionOf(site));
        _overrides.CountOffscreen();
    }

    /// <summary>
    /// A loaded save's towns whose new residents were still to be made (<see cref="OverridePendingKey"/>), once, at the first tick.
    /// </summary>
    void RestoreOverrides(World world)
    {
        if (_overridesRestored) return;

        _overridesRestored = true;
        if (world.Saved is not { } saved) return;

        foreach (var site in _data.Sites)
        {
            if (site.InstanceId.Length == 0 || !saved.TownStates.TryGetValue(site.InstanceId, out var state)) continue;
            if (!state.Bools.GetValueOrDefault(OverridePendingKey)) continue;

            _states[site.Index].Repopulate = true;
            _states[site.Index].SwitchedAway = true;
        }
    }

    /// <summary>
    /// Adds the replaced towns, the pending ones and the holds to the world's state hash, only once a town is replaced, pending or held (so worlds
    /// without them hash as before), the guest flags (<see cref="GuestResidents"/>), claims (<see cref="TownClaims"/>) and cleared camps
    /// (<see cref="TownCamps"/>), then the platoons of an older version (<see cref="HashOutdated"/>).
    /// </summary>
    void HashOverrides(ref StateHasher h)
    {
        HashVersions(ref h);
        _data.Guests.Hash(ref h);
        TownClaims.Hash(ref h, _data.Sites);
        TownCamps.Hash(ref h, _data.Sites);
        if (_world is { } world) HashOutdated(world, ref h);
    }

    /// <summary>
    /// The replaced and pending towns and the holds (<see cref="HashOverrides"/>).
    /// </summary>
    void HashVersions(ref StateHasher h)
    {
        bool any = _overrides.AnyHeld;
        for (int i = 0; i < _states.Length && !any; i++) any = _states[i].Repopulate || _data.Sites[i].Replacement is not null;
        if (!any) return;

        _overrides.Hash(ref h);
        foreach (var site in _data.Sites)
        {
            if (site.Replacement is null && !_states[site.Index].Repopulate) continue;

            h.Add(site.Index);
            h.Add(Rng.StableHash(VersionOf(site)));
            h.Add(_states[site.Index].Repopulate);
            h.Add(_states[site.Index].SwitchedAway);
        }
    }

    /// <summary>
    /// Each platoon whose <see cref="Platoon.BaseTown"/> is not its town's TOWN now, which decides whether it is dropped or refused: its id and
    /// that TOWN (only for such platoons, so worlds without them hash as before).
    /// </summary>
    void HashOutdated(World world, ref StateHasher h)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.BaseTown is not { } home || (uint)p.Origin >= (uint)_data.Sites.Count || home == TownIdOf(_data.Sites[p.Origin])) continue;

            h.Add(0x4F4C4454);
            h.Add(p.Id);
            h.Add(Rng.StableHash(home));
        }
    }

    /// <summary>
    /// What the original drops from a replaced town's zone file (<c>FUN_1409fe340</c>, docs/game/factions-squads-towns.md "Town overrides"): the
    /// state of the town's buildings in that zone that are not the player's (they come back as the level has them, under the town's faction now), the
    /// item slots' timers there (due at once), and every loose item in the zone. The town's buildings in other zones change owner, and its homes
    /// in every zone are furnished anew (<see cref="Locks.FixtureRegistry.IsRebuilt"/>).
    /// </summary>
    void ResetZone(World world, TownSite site)
    {
        if (world.Fixtures.IsPartial(site.Index)) world.Fixtures.RegisterSite(world, _data, site.Index);
        _states[site.Index].PendingTown = null;
        _committingSites.Remove(site.Index);
        world.Fixtures.DropSavedTownCages(world, site);
        world.Fixtures.TownReplaced(world, _data, site.Index);
        NoteFurnished(site);
        foreach (int id in world.GroundItems.All.Where(g => WorldLayout.ZoneOf(g.Position.X, g.Position.Z) == site.Zone).Select(g => g.Id).ToList())
            world.GroundItems.Take(id);

        world.ItemSlots.ResetZone(site.Zone);
    }

    /// <summary>
    /// The town leaves the world: each squad it made becomes a pinned platoon that keeps its characters (<see cref="StoredSquad"/>), so the town is
    /// made of them next time and a save writes them (docs/simulation.md "Population"). A member carried off or imprisoned is split off first
    /// (<see cref="SplitCaptives(World, Squad, SplitFrom)"/>). A squad with no one alive left is dropped.
    /// </summary>
    void Unload(World world, int site, SiteState state)
    {
        _committingSites.Remove(site);
        if (state.PendingTown is not null)
        {
            CommitTownStep(world, site, int.MaxValue, int.MaxValue);
            SettleMade(world, state);
        }
        else if (world.Fixtures.IsPartial(site)) world.Fixtures.RegisterSite(world, _data, site);

        if (state.Status == SiteStatus.Loaded) world.TownSwitchObservers.Lifecycle?.Unloading(world, site);

        var parents = new Dictionary<int, int>();
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is not { } squad) continue;

            int platoon = UnloadSquad(world, site, squad);
            if (platoon >= 0) parents.Add(id, platoon);
        }

        BindSeparatedParents(world, parents);
        FoldBoughtCamp(world, site);
        Reset(state);
    }

    /// <summary>
    /// The members made in this tick get their state as the last tick's too: a half-made town is finished and leaves in one tick, and what stores
    /// its squads reads the last tick's state, where they were not in the world yet and were left out for good.
    /// </summary>
    static void SettleMade(World world, SiteState state)
    {
        var table = world.Characters;
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is not { } squad) continue;

            foreach (var m in squad.Members)
                if (!table.IsAlive(m) && table.TryResolveNext(m, out int slot)) table.SyncPrevious(slot);
        }
    }

    /// <summary>
    /// Gives a town squad a platoon, kept in the world or stored for its next visit. Returns its id, or -1 for a discarded squad.
    /// </summary>
    int UnloadSquad(World world, int site, Squad squad)
    {
        // Asked before a split takes the lost vendor or unique out of the squad.
        bool remade = AllDead(world, squad) && KeptWiped(world, squad, site);

        // A member carried off or jailed stays in the world as a squad of its own (FUN_14079c1c0), before the squad is placed by the rest.
        if (squad.Members.Count >= 2) SplitCaptives(world, squad, FromOf(world, squad));

        var at = PlatoonPosition(world, squad, new Vector2(squad.Position.X, squad.Position.Z));
        if (remade && !Regenerates(squad.TemplateId, site) && !KeepsPlace(world, squad, at)) SplitBodies(world, squad);

        // One that moved out of a bought house is not kept with the town: it goes on by its own place, as a roaming squad does.
        bool keep = squad.MovedOut || KeepLoaded(world, squad, site, at);
        if (!keep && squad.Shop is { } openShop) Trading.TradeSystem.Settle(world, squad, openShop);

        var stored = TownSquadState(squad);
        if (!keep)
        {
            stored.Memory = Memory?.Take(squad.Id);
            at = Store(world, squad, stored);
            world.Squads.Remove(squad.Id);

            // A wiped squad is made afresh only if its template regenerates and its town lives (CM_REFRESH).
            if (stored.Members.Count == 0 && !remade && !KeptWiped(world, squad, site)) return -1;
        }

        var platoon = SquadPlatoon(world, squad, site, at, stored.Package, stored, loaded: keep);
        if (keep)
        {
            squad.PlatoonId = platoon.Id;
            squad.Pinned = true;
        }

        world.Platoons.Add(platoon);

        return platoon.Id;
    }

    /// <summary>
    /// The home and AI state a town squad keeps when its town unloads, even if the squad itself stays active.
    /// </summary>
    static StoredSquad TownSquadState(Squad squad) => new StoredSquad
    {
        Name = squad.Name,
        HomeBuilding = squad.HomeBuilding,
        Shop = squad.Shop,
        HomeFilled = squad.HomeFilled,
        Package = squad.Ai?.Current?.Id,
        Ai = Saving.AiSave.OfSquad(squad),
    };

    /// <summary>
    /// A town squad with a living member in the loaded box of an active zone is not stored with its town: it stays in the world as a pinned platoon
    /// that unloads on its own, as the original checks each platoon by its place (<c>FUN_1404febd0</c>, after 4 s outside every loaded zone; a zone's
    /// unload touches no platoon, <c>FUN_1409fe980</c>), so a squad chasing the player away from home does not vanish with its town. One carrying a
    /// player character is kept wherever it is (<see cref="PlayerCarryKeepsLoaded"/>), and one with a member on screen while one is
    /// (<see cref="MemberInView"/>: a guard carried off and put down in view stays). One with no one alive that would not be made afresh stays while
    /// a body of it is in the loaded zones (<see cref="BodyInZone"/>); one the server's respawns remake had such bodies split off
    /// (<see cref="SplitBodies"/>). True when it was kept.
    /// </summary>
    bool KeepLoaded(World world, Squad squad, int site, Vector2 at) =>
        KeepsPlace(world, squad, at) || MemberInView(world, squad)
        || AllDead(world, squad) && !Regenerates(squad.TemplateId, site) && BodyInZone(world, squad);

    /// <summary>
    /// The clauses of <see cref="KeepLoaded"/> that hold the squad whatever its members do: its place in the loaded box, or a player character
    /// carried.
    /// </summary>
    bool KeepsPlace(World world, Squad squad, Vector2 at) =>
        ZoneActivation.InLoadedBox(at.X, at.Y, _active) || PlayerCarryKeepsLoaded(world, squad);

    /// <summary>
    /// Whether a member of the squad is in the loaded zones (<see cref="OutOfZone"/>): a squad the original no longer keeps stays active for it
    /// (<see cref="ThinOutOfZone"/>), as that of a lone resident whose corpse the player carries out of town.
    /// </summary>
    bool BodyInZone(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (table.TryResolveNext(m, out int slot) && !OutOfZone(table.Next[slot].Position)) return true;
        }

        return false;
    }

    /// <summary>
    /// Gives a squad its first platoon (a town squad when its town leaves, or a homeless squad a campaign or a code mod drafts): homed at
    /// <paramref name="site"/> (-1: no home), at <paramref name="at"/>, running <paramref name="package"/>, with the squad's money, size
    /// and intact flag; key 0, as it is never rolled anew. The caller links the squad and adds the platoon.
    /// </summary>
    Platoon SquadPlatoon(World world, Squad squad, int site, Vector2 at, string? package, StoredSquad? stored, bool loaded) => new()
    {
        Id = world.Platoons.NextId(),
        Origin = site,
        TemplateId = squad.TemplateId,
        Faction = squad.Faction,
        Key = 0,
        Size = Math.Max(squad.SpawnSize, loaded ? squad.Members.Count : stored!.Members.Count),
        Regenerate = !loaded && stored!.Members.Count == 0,
        Position = at,
        Purse = squad.Purse,
        Package = package,
        Stored = stored,
        IntactFlag = squad.Ai?.Intact ?? true,
        CanRegenerate = !squad.SlaveCreated,
        SlaveCreated = squad.SlaveCreated,
        State = loaded ? PlatoonState.Loaded : PlatoonState.Unloaded,
        SquadId = loaded ? squad.Id : -1,
        BaseTown = site >= 0 ? TownIdOf(_data.Sites[site]) : null,
        MovedOut = squad.MovedOut,
    };

    /// <summary>
    /// A wild site leaves the world: its squads are removed (the population makes them again).
    /// </summary>
    void Drop(World world, SiteState state)
    {
        var table = world.Characters;
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is not { } squad) continue;
            ReleaseUniques(world, squad);
            foreach (var m in squad.Members) RemoveMember(world, m);
            world.Squads.Remove(id);
        }

        Reset(state);
    }

    /// <summary>
    /// Resets a site's state to unloaded with no squads (a build still in flight is dropped when it arrives).
    /// </summary>
    static void Reset(SiteState state)
    {
        state.Squads.Clear();
        state.Pending = false;
        state.PendingTown = null;
        state.Made = 0;
        state.Status = SiteStatus.Unloaded;
        state.UnloadAtTick = -1;
        state.LoadId++;   // a build still in flight is dropped when it arrives
    }

    /// <summary>
    /// Whether a loaded save holds squads of the town: a pinned saved platoon of the site, made now or not, other than a never-made stand-in
    /// (<see cref="Platoon.Unmade"/>) or a mod's guest (<see cref="Platoon.Guest"/>). They are then the town's whole population and it makes no
    /// residents or bar squads of its own (<see cref="BuildTown"/>, docs/simulation.md "Saves").
    /// </summary>
    bool HoldsSquads(World world, int site)
    {
        foreach (var p in world.Platoons.All)
            if (HeldSquad(p) && p.Origin == site) return true;
        return false;
    }

    /// <summary>
    /// Fills <paramref name="sites"/> with every site that holds squads (<see cref="HoldsSquads"/>), from one pass over the platoons.
    /// </summary>
    internal static void SitesHoldingSquads(World world, HashSet<int> sites)
    {
        sites.Clear();
        foreach (var p in world.Platoons.All)
            if (HeldSquad(p)) sites.Add(p.Origin);
    }

    /// <summary>
    /// Whether a platoon is one of the save's squads of its <see cref="Platoon.Origin"/> town (<see cref="HoldsSquads"/>): pinned, neither a
    /// never-made stand-in nor a mod's guest.
    /// </summary>
    static bool HeldSquad(Platoon p) => (p.Pinned || p.MovedOut) && !p.Unmade && !p.Guest;

    /// <summary>
    /// A town that makes its own residents at its load (not held: its pool not <c>started</c> and no other squad of the save's) drops its never-made
    /// stand-ins, which would double them, but not a mod's guests (<see cref="Platoon.Guest"/>), no residents of its; their records stay in the
    /// save as they are (engine choice: an original save of a made town has <c>started</c>, so this is only a save without pool state).
    /// </summary>
    static void DropUnmade(World world, int site)
    {
        foreach (var p in world.Platoons.All.ToList())
        {
            if (p is { Unmade: true, Guest: false, State: PlatoonState.Unloaded } && p.Origin == site)
            {
                if (p.Saved is { } sp) sp.PlatoonId = -1;
                world.Platoons.Remove(p.Id, PlatoonGone.Dropped);
            }
        }
    }

    /// <summary>
    /// Applies town camp setup, artifacts, home setup/stocking and visited-zone marks after fixtures are registered and before squads spawn.
    /// </summary>
    void SpawnPreamble(World world, BuiltTown town, TownSite site, SiteState state)
    {
        state.Repopulate = false;
        state.SwitchedAway = false;
        StandTownCamp(world, site);

        // The artifacts go out before any home is stocked, as the original's distribution ends the resident chooser (FUN_1409370d0) and the home
        // fill comes when a squad is built (FUN_140583a10): the distribution empties the containers, the fill spares unique items.
        GiveArtifacts(world, town);

        // Each home is set up for its template before its residents are made (FUN_14057f1f0). The platoon is made for every home, members or not
        // (FUN_14057f4c0 stamps its template's designation on the building, FUN_140583a10 then stocks a home whose template made nothing).
        var trade = world.SystemOf<Trading.TradeSystem>();
        int townFaction = site.Town.Faction is { } townFactionId ? _data.FactionIndex(townFactionId) : -1;
        var stocked = town.Squads.Where(s => s.Home is not null).Select(s => s.Home!.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (home, template) in town.Homes)
        {
            world.Fixtures.NoteSetup(home.Key, template);
            world.Fixtures.NoteMade(home.Key, template);
            if (!stocked.Contains(home.Key)) trade?.StockEmptyHome(world, home, template, town.Site, townFaction);
        }

        // A town made counts as visited in every zone of its buildings (engine choice: its residents and its buildings' locks are saved whole,
        // docs/formats/save.md "Zone files"), but for the centre zone of another town: a file there would tell the original that town was made, with
        // no residents saved for it.
        foreach (var b in site.Buildings)
        {
            if (b.Zone != site.Zone && _centres.Contains(b.Zone)) continue;

            world.VisitedZones.Add(b.Zone);
            Visits.Visit(b.Zone, world.Tick);
        }
    }

    /// <summary>
    /// Spawns the slice <c>[from, end)</c> of <paramref name="town"/>'s squads, including each squad's prisoners and slaves.
    /// </summary>
    void SpawnSquadsRange(World world, BuiltTown town, TownSite site, SiteState state, int from, int end)
    {
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        var centre = new Vector2(site.Position.X, site.Position.Z);
        for (int i = from; i < end; i++)
        {
            var built = PlaceAtGate(world, town.Squads[i], centre);
            using var setup = world.BeginCharacterSetup();
            var squad = SpawnSquad(world, built, site, radius);
            state.Squads.Add(squad.Id);
            MakePrisoners(world, built, squad, site, radius, state);
            MakeSlaves(world, built, squad, site, radius, state);
            setup.Complete();
        }
    }

    /// <summary>
    /// Registers loose-item slots (after resident squads exist), records town pool sizes, logs the town load, marks the site loaded and notifies
    /// vendors and lifecycle observers.
    /// </summary>
    void SpawnFinale(World world, BuiltTown town, TownSite site, SiteState state)
    {
        // After residents are spawned, so loose-item slots claiming saved items see the building's resident squad.
        world.ItemSlots.RegisterSite(world, _data, town.Site);

        // A town whose homes' templates all made nothing (a ruin, a lost library) is made too, as the original's whose residents' platoons are
        // empty: its homes are stocked this once, not at every load of the place.
        if (town.Squads.Count > 0 || town.Homes.Count > 0)
            MadeTown(world, town.Site, town.Squads.Where(s => s.Home is not null).Select(s => s.Members.Count));
        int housed = town.Squads.Count(s => s.Home is not null);
        if (_townLog.Count >= 256) _townLog.RemoveAt(0);   // nobody reads it in a headless world
        _townLog.Add($"{site.Town.Name}: {town.Squads.Count} squad(s), {town.Squads.Sum(s => s.Members.Count)} characters; {housed} at home in " +
            $"{town.Squads.Where(s => s.Home is not null).Select(s => s.Home).Distinct().Count()} of " +
            $"{site.Buildings.Count(b => b.CanHouse)} houses, " +
            $"{town.Squads.Count - housed} elsewhere" +
            (housed < town.Squads.Count ? $" ({string.Join(", ", town.Squads.Where(s => s.Home is null).Select(s => s.Plan.Template.Name))})" : ""));

        state.Status = SiteStatus.Loaded;
        state.UnloadAtTick = -1;
        _vendors.RestoreQueued(world, site);
        world.TownSwitchObservers.Lifecycle?.Loaded(world, town.Site);
    }

    /// <summary>
    /// A housed squad's <c>prisoners</c> (the squad factory <c>FUN_140583a10</c>, <b>Observed</b>; docs/simulation.md "Cages, beds and locks"): only
    /// with a home building, each entry a squad of its template's <c>faction</c> (else the owner squad's), each member imprisoned in a random free
    /// cage of the home, its lock set, with a sentence of <see cref="SpawnSentence"/> hours (<b>Verified</b>: the factory writes the sentence length,
    /// Character <c>+0x190</c>, which the served test <c>FUN_1405c9f00</c> reads), so it is never served and getting out is an escape. Every entry's
    /// squad is made whole at the owner squad's spot; the first member left without a cage is destroyed and the rest of that squad stay free
    /// (<b>Verified</b>, <c>FUN_140583a10</c>).
    /// </summary>
    void MakePrisoners(World world, BuiltSquad owner, Squad squad, TownSite site, float radius, SiteState state)
    {
        var links = owner.Plan.Template.Prisoners;
        if (links.Count == 0 || owner.Home is not { } home) return;

        var cages = world.Fixtures.OfBuilding(home.Key)
            .Where(f => f.Kind == Locks.FixtureKind.Cage && Locks.FixtureRegistry.IsFree(world.Characters, f))
            .ToList();
        ulong homeKey = Rng.StableHash(home.Key);
        int picks = 0;
        for (int e = 0; e < links.Count; e++)
        {
            if (BuildPrisoners(world, owner, squad, links[e].Id, homeKey, e) is not { } built) continue;

            // The member reached when the cages run out is destroyed at once; it is never made here, since the inputs phase that spawns a town may
            // not remove a character.
            var prisoners = SpawnSquad(world, built, site, radius, unmade: cages.Count, spawnKind: CharacterSpawnKind.Captive);
            CagePrisoners(world, prisoners, cages, homeKey, ref picks);

            if (prisoners.Members.Count > 0) state.Squads.Add(prisoners.Id);
            else world.Squads.Remove(prisoners.Id);
        }
    }

    /// <summary>
    /// One <c>prisoners</c> entry built as a squad of its template's <c>faction</c> (else the owner squad's) at the owner squad's spot, where the
    /// factory makes it; null for a missing or non-template record or an empty squad.
    /// </summary>
    BuiltSquad? BuildPrisoners(World world, BuiltSquad owner, Squad squad, string templateId, ulong homeKey, int entry)
    {
        if (_data.Db.Find(templateId) is not { } record || !SquadFactory.IsTemplate(record)) return null;

        var faction = (uint)squad.Faction < (uint)_data.Factions.Count ? _data.FactionRecord(squad.Faction) : null;
        ulong key = Rng.Mix(SeedSalts.PrisonerSquad ^ homeKey ^ (ulong)entry << 48);
        var customizers = CustomizersOf(world);
        var built = BuildOne(SquadTemplate.From(record), squad.Faction, faction, key, world.Seed, owner.Position,
            siteIndex: squad.Town, customizers: customizers, tick: world.Tick);
        return built is null ? null : built with { NearY = owner.NearY };
    }

    /// <summary>
    /// Cages a made prisoner squad's members in order, each in a random one of <paramref name="cages"/> (taken from the list); the first member
    /// reached with none left is destroyed and the rest stay free (<c>FUN_140583a10</c>). The destroyed one was never made (<see cref="SpawnSquad"/>'s
    /// <c>unmade</c>), so the members after the caged ones are the free ones.
    /// </summary>
    void CagePrisoners(World world, Squad prisoners, List<Locks.Fixture> cages, ulong homeKey, ref int picks)
    {
        var table = world.Characters;
        foreach (var id in prisoners.Members.ToList())
        {
            if (cages.Count == 0) return;

            int pick = Rng.Int(Rng.Hash(world.Seed, homeKey, RngPurpose.Spawn, SeedSalts.PrisonerCage + (ulong)picks++), cages.Count);
            var cage = cages[pick];
            cages.RemoveAt(pick);
            if (world.Fixtures.ImprisonAtSpawn(world, id, cage)) table.Cold(id.Slot)!.SentenceLength = SpawnSentence;
        }
    }

    /// <summary>
    /// The sentence length in game hours of a prisoner the squad factory cages (<c>FUN_140583a10</c> writes 9999999.0 to Character <c>+0x190</c>,
    /// <b>Verified</b>); the start is left as it was. Shown as FOREVER.
    /// </summary>
    public const float SpawnSentence = 9999999f;

    /// <summary>
    /// A squad's <c>slaves</c> (the squad factory's recursive slave squads, role 4; docs/game/factions-squads-towns.md "Squad factory"): each planned
    /// slave squad is made as a squad of its template's <c>faction</c> (else the owner's), every member a slave (state 1) of the owner squad's
    /// faction, shaven and chained (<b>Verified</b>). <b>Engine choices</b>: they are made at the owner squad's spot; with a home building, each goes
    /// into a random free cage of it (their package's goal is Slave get in Cage, which Meitou does not act out), those left over stand by the owner
    /// squad. Each obeys the owner squad (job 187: its Slave AI Goals, <see cref="CharacterCold.SlaveMaster"/>), even when its template lists no AI
    /// package (the AI runs such a squad of slaves, #938).
    /// </summary>
    void MakeSlaves(World world, BuiltSquad owner, Squad squad, TownSite site, float radius, SiteState state) =>
        SpawnSlaveSquads(world, owner, squad, site, radius, withPlatoon: false, pinned: false, wild: false,
            onCreated: (slaves, _) => state.Squads.Add(slaves.Id));

    /// <summary>
    /// Spawns each <c>slaves</c> squad of a platoon-backed squad (<c>FinishRoamer</c>, <c>RenewRoamer</c>, <c>Regenerate</c>,
    /// <c>MakeUnmade</c>, and their wild counterparts; <c>FUN_140583a10</c>): into its loaded wild site when the owner is a site's
    /// wild platoon, else each in a platoon of its own with <c>canref</c> false and its owner's persistence and pinning.
    /// </summary>
    void MakeSlavesForPlatoon(World world, BuiltSquad owner, Squad squad, Platoon master, TownSite? site, float radius,
        Vector2? wildCentre = null, float wildRadius = 0, TownData? nest = null, int wildSite = -1)
    {
        if (owner.Plan.Slaves.Count == 0) return;
        if (owner.Home is not null && master.Origin >= 0) world.Fixtures.RegisterSite(world, _data, master.Origin);
        if (master.Wild && wildSite >= 0 && _wildSites is not null && wildSite < _wildSites.Count && _wildStates is not null
            && _wildStates[wildSite].Status != SiteStatus.Unloaded)
        {
            var centre = wildCentre ?? new Vector2(squad.Position.X, squad.Position.Z);
            MakeSlavesWild(world, owner, squad, _wildSites[wildSite], centre, wildRadius, _wildStates[wildSite]);
            return;
        }

        SpawnSlaveSquads(world, owner, squad, site, radius, withPlatoon: true, pinned: master.Pinned, wild: master.Wild,
            onCreated: (slaves, plan) => RegisterSlavePlatoon(world, slaves, plan, master, site, wildCentre, wildRadius, nest, wildSite));
    }

    /// <summary>
    /// Spawns each <c>slaves</c> squad of a wild site's squad (<c>SpawnWildSquad</c>), homed with its site and tracked for
    /// unloading and saves.
    /// </summary>
    void MakeSlavesWild(World world, BuiltSquad owner, Squad squad, WildSite site, Vector2 centre, float homeRadius, SiteState state) =>
        SpawnSlaveSquads(world, owner, squad, null, 0, withPlatoon: false, pinned: false, wild: false, onCreated: (slaves, _) =>
        {
            slaves.HomeRadius = homeRadius;
            if (site.Kind == WildKind.Nest)
            {
                slaves.HomeCentre = centre;
                BindNest(slaves, site.Nest, site.Index);
            }

            state.Squads.Add(slaves.Id);
        });

    /// <summary>
    /// Registers a <see cref="Platoon"/> for a newly spawned <c>slaves</c> squad (<see cref="MakeSlavesForPlatoon"/>), keeping the
    /// owner's persistence, pinning and base town and disabling pool regeneration (<c>canref</c> false).
    /// </summary>
    void RegisterSlavePlatoon(World world, Squad slaves, SquadPlan plan, Platoon master, TownSite? site, Vector2? wildCentre,
        float wildRadius, TownData? nest, int wildSite)
    {
        if (wildCentre is { } centre)
        {
            slaves.HomeCentre = centre;
            slaves.HomeRadius = wildRadius;
            BindNest(slaves, nest, wildSite);
        }

        if (site is not null) MoveOutOfPlayerWalls(world, slaves);
        var (package, job) = Ai.PlatoonJobs.For(_data.Ai, plan.Template, _data.FactionId(slaves.Faction));
        world.Platoons.Add(new Platoon
        {
            Id = slaves.PlatoonId,
            Origin = master.Origin,
            TemplateId = slaves.TemplateId,
            Faction = slaves.Faction,
            Key = Rng.Mix(master.Key ^ (ulong)slaves.Id ^ SeedSalts.SlaveSquad),
            Size = slaves.Members.Count,
            Position = new Vector2(slaves.Position.X, slaves.Position.Z),
            Package = package?.Id,
            Job = job,
            State = PlatoonState.Loaded,
            SquadId = slaves.Id,
            Persistent = PersistentPlatoon(master),
            CanRegenerate = false,
            SlaveCreated = true,
            MasterPlatoon = master.Pinned || master.Origin < 0 ? -1 : master.Id,
            ModSpawned = master.ModSpawned,
            BaseTown = master.BaseTown ?? (site is not null ? TownIdOf(site) : null),
            Superseded = master.Superseded,
            Stored = master.Pinned ? new StoredSquad { Name = slaves.Name, Pinned = true } : null,
        });
    }

    /// <summary>
    /// Shared <c>slaves</c> squad builder: spawns each non-empty planned slave squad at <paramref name="owner"/>'s spot, enslaves,
    /// shaves and chains its members, cages them into any free cages of <paramref name="owner"/>'s home, and invokes
    /// <paramref name="onCreated"/>.
    /// </summary>
    void SpawnSlaveSquads(World world, BuiltSquad owner, Squad squad, TownSite? site, float radius, bool withPlatoon, bool pinned,
        bool wild, Action<Squad, SquadPlan> onCreated)
    {
        if (owner.Plan.Slaves.Count == 0) return;
        var table = world.Characters;
        var cages = owner.Home is { } home
            ? world.Fixtures.OfBuilding(home.Key).Where(f => f.Kind == Locks.FixtureKind.Cage && Locks.FixtureRegistry.IsFree(table, f)).ToList() : [];
        ulong ownerKey = Rng.StableHash(owner.Home?.Key ?? squad.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        int n = 0, picks = 0;
        foreach (var plan in owner.Plan.Slaves)
        {
            if (plan.Members.Count == 0) continue;
            int faction = plan.Template.Faction is { } tf && _data.FactionIndex(tf) is var fi and >= 0 ? fi : squad.Faction;
            string? lookFaction = (uint)faction < (uint)_data.Factions.Count ? _data.FactionRecord(faction).Id : null;
            var members = new List<BuiltMember>();
            var customizers = CustomizersOf(world);
            int siteIndex = site?.Index ?? -1;
            foreach (var m in plan.Members)
            {
                var initial = customizers is { Active: true } && m.IsAnimal && m.Age != 1 ? SpawnOptions.Default with { Age = m.Age } : null;
                int lookSeed = (int)(Rng.Hash(world.Seed, ownerKey, RngPurpose.Spawn, SeedSalts.SlaveLook + (ulong)n++) & 0x7FFFFFFF);
                members.Add(BuildMember(m, lookFaction, faction, lookSeed, plan.Template.Id, siteIndex, initial, customizers, world.Tick));
            }

            int platoonId = withPlatoon ? world.Platoons.NextId() : -1;
            var slaveBuilt = new BuiltSquad(plan with { Slaves = [] }, owner.Position, faction, members, owner.NearY)
            {
                Grounded = owner.Grounded,
            };
            var slaves = SpawnSquad(world, slaveBuilt, site, radius, platoonId: platoonId, pinned: pinned, wild: wild,
                spawnKind: CharacterSpawnKind.Captive);
            slaves.SlaveCreated = true;
            onCreated(slaves, plan);
            foreach (var id in slaves.Members)
            {
                if (table.Cold(id.Slot) is not { } c) continue;

                // Every member, the leader too, gets member type 4 after the recursive squad is made (FUN_140583a10); the squad's leader pointer stays.
                (c.SlaveState, c.SlaveOwner, c.SlaveMaster, c.Role) = (1, squad.Faction, squad.Id, (int)SquadRole.Slave);
                ObedientSlave.StateChanged(world, c, 1);

                // Then shaven and chained (FUN_140583a10: shaveHead, setChainedMode), so the owner's watchers see a processed slave and leave it
                // be (#356).
                if (c.Fighter is not { IsAnimal: true }) c.Shaved = true;
                _assembly.Chain(c);
                _assembly.MatchShave(c);
                if (cages.Count == 0) continue;
                int pick = Rng.Int(Rng.Hash(world.Seed, ownerKey, RngPurpose.Spawn, SeedSalts.SlaveCage + (ulong)picks++), cages.Count);
                world.Fixtures.ImprisonAtSpawn(world, id, cages[pick]);
                cages.RemoveAt(pick);
            }
        }
    }

    /// <summary>
    /// The last 256 lines of the town and campaign log.
    /// </summary>
    readonly List<string> _townLog = [];
    /// <summary>
    /// A line for each town whose squads were made since the last call (for the host's log; not part of the state).
    /// </summary>
    public List<string> TakeTownLog()
    {
        var list = new List<string>(_townLog);
        _townLog.Clear();
        return list;
    }

    /// <summary>
    /// Makes a built squad in the world: its members as characters at their spots, its home noted for its template. <paramref name="unmade"/>: the
    /// index among the members (after the unique gate) of a prisoner the factory destroys at once for want of a cage (<see cref="CagePrisoners"/>),
    /// which is left out: the squad counts it neither made nor lost, and a unique it was stays claimed, as no destroy erases its entry
    /// (<c>FUN_1405067e0</c>'s only callers are the unload and spawn-mode-3 releases). <paramref name="copies"/>: a later player's start
    /// (<see cref="GateUniques"/>).
    /// </summary>
    Squad SpawnSquad(World world, BuiltSquad built, TownSite? site, float radius, bool player = false, int platoonId = -1, bool idle = false,
        float yaw = 0, bool pinned = false, HashSet<int>? gated = null, bool wild = false, int unmade = -1,
        CharacterSpawnKind spawnKind = CharacterSpawnKind.Town, bool isRespawn = false, bool copies = false)
    {
        var table = world.Characters;
        var squad = NewSquad(world, built, site, radius, platoonId, pinned, wild);

        // A squad made or remade is only assigned to its home (FUN_140553210): the designation was the housing's (Spawn), so a bar's patrons made
        // again leave it a bar. A housemate squad leaves its owning resident's template on the record too (bed costs and shops read it).
        if (built.Home is { } residence0) NoteHomeAssigned(world, residence0.Key, site, built.Plan.Template);

        var builtMembers = idle || player && gated is null ? built.Members : GateUniques(world, built, squad.Id, site?.Index ?? -1, gated, copies);
        var leaderPlan = builtMembers.FirstOrDefault(m => m.Plan.Role == SquadRole.Leader)?.Plan;
        bool hasLeader = leaderPlan is not null;
        for (int i = 0; i < builtMembers.Count; i++)
        {
            if (i == unmade) continue;

            var member = builtMembers[i];
            var id = SpawnMember(world, built, squad, member, hasLeader, player, idle, yaw, site);
            squad.Members.Add(id);
            if (member.Plan.Role == SquadRole.Leader && squad.Leader.IsNone) squad.Leader = id;
        }

        squad.SpawnSize = squad.Members.Count;
        if (squad.Leader.IsNone)
        {
            squad.Leader = SquadRegistry.Successor(squad.Members, table);
            if (!hasLeader && !squad.Leader.IsNone && table.Cold(squad.Leader.Slot) is { } leader)
                leader.Role = (int)SquadRole.Leader;
        }
        world.Squads.Add(squad);
        if (world.SpawnObservers.Active)
        {
            foreach (var id in squad.Members) NotifyCharacterSpawned(world, id, squad, spawnKind, isRespawn);
        }

        if (SpawnTrace is { } trace && !player && !idle) TraceSpawn(world, trace, squad, built, site, builtMembers, leaderPlan);

        return squad;
    }

    /// <summary>
    /// Notes <paramref name="template"/> on <paramref name="buildingKey"/>, keeping an owning resident's template and designation when a housemate
    /// squad is spawned or remade into its host's home.
    /// </summary>
    void NoteHomeAssigned(World world, string buildingKey, TownSite? site, SquadTemplate template)
    {
        if (site is not null
            && world.Fixtures.RecordOf(buildingKey) is { Template: { } current }
            && _data.Db.Find(current) is { } currentRec
            && ResidentHomes.IsTemplate(currentRec)
            && world.Fixtures.IsHousemateOf(_data, site.Index, buildingKey, template.Id, SquadTemplate.From(currentRec)))
        {
            world.Fixtures.NoteHoused(buildingKey, template);
            return;
        }

        world.Fixtures.NoteAssigned(buildingKey, template);
    }

    /// <summary>
    /// Notifies registered <see cref="ICharacterSpawnObserver"/> hooks that <paramref name="id"/> finished fresh spawn assembly in
    /// <paramref name="squad"/>. A unique character whose record has already been returned by <see cref="BossRespawn"/> is always reported as
    /// <see cref="CharacterSpawnKind.BossRespawn"/> with <see cref="CharacterSpawned.IsRespawn"/> true and its persisted respawn count.
    /// </summary>
    void NotifyCharacterSpawned(World world, CharacterId id, Squad squad, CharacterSpawnKind kind, bool isRespawn)
    {
        if (!world.SpawnObservers.Active) return;
        if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) return;

        bool isUnique = UniqueCharacters.IsUnique(_data.Db.Find(cold.RecordId));
        int respawnCount = isUnique ? world.Uniques.RespawnCount(cold.RecordId) : 0;
        if (isUnique && respawnCount > 0)
        {
            kind = CharacterSpawnKind.BossRespawn;
            isRespawn = true;
        }

        world.SpawnObservers.Notify(world, new CharacterSpawned(
            id, cold.RecordId, squad.TemplateId, squad.Id, cold.Faction, squad.Town, kind, isUnique, isRespawn, respawnCount));
    }

    /// <summary>
    /// Appends a made squad to <paramref name="trace"/> (<see cref="SpawnTrace"/>), with its distance to the nearest player character (-1: none).
    /// </summary>
    void TraceSpawn(World world, List<SpawnTraceEntry> trace, Squad squad, BuiltSquad built, TownSite? site, List<BuiltMember> builtMembers,
        MemberPlan? leaderPlan)
    {
        float playerDistance = PlayerSpots(world)
            .Select(a => Vector2.Distance(a, built.Position))
            .DefaultIfEmpty(-1)
            .Min();
        string leader = leaderPlan?.RecordId ?? builtMembers.FirstOrDefault()?.Plan.RecordId ?? "";
        trace.Add(new SpawnTraceEntry(world.Tick, site is not null ? "town" : "wild", squad.Id, squad.TemplateId, squad.Name, squad.Faction,
            squad.Members.Count, built.Position.X, built.Position.Y, playerDistance, leader));
    }

    /// <summary>
    /// A squad made by the population (debug aid, the control channel's <c>spawn-trace</c>): when, from where, which template and where.
    /// </summary>
    public readonly record struct SpawnTraceEntry(long Tick, string Source, int SquadId, string TemplateId, string Name, int Faction, int Members,
        float X, float Z, float PlayerDistance, string LeaderRecord);

    /// <summary>
    /// When set, every squad the population makes (not the player's, not the sandbox's) is appended here (debug aid, not part of the state).
    /// </summary>
    public List<SpawnTraceEntry>? SpawnTrace { get; set; }

    /// <summary>
    /// Makes one fresh member at its planned spot, with its body, initial hunger and slave state, bounties and expanded name.
    /// </summary>
    CharacterId SpawnMember(World world, BuiltSquad built, Squad squad, BuiltMember member, bool hasLeader, bool player, bool idle, float yaw,
        TownSite? site)
    {
        var table = world.Characters;
        var plan = member.Plan;
        var race = _assembly.RaceOf(plan.RecordId, member.Appearance);
        var record = _data.Db.Find(plan.RecordId);
        var hot = SpawnMotion(world, built, squad, plan, race, hasLeader, player, idle, yaw);
        var cold = new CharacterCold
        {
            Name = SpawnName(world, record, member.Appearance, squad.Id, plan.Index) ?? record?.Name ?? plan.RecordId,
            Faction = squad.Faction,
            Appearance = member.Appearance,
            RecordId = plan.RecordId,
            SquadId = squad.Id,
            Role = (int)plan.Role,
            IsPlayer = player,
            Orders = player ? Orders.PlayerDefaults : CharacterOrders.None,
            FootprintRadius = race?.GetFloat("pathfind footprint radius") ?? 0,
            FormerUnique = member.Copy,
        };
        // Only an ANIMAL_CHARACTER's body reads the age: a template's animal slot, a wild animal or a custom start's animal member (planned as a
        // start CHARACTER entry, so not IsAnimal); every person's plan carries 1.
        _assembly.Attach(table.PeekNextId(), cold, ref hot, record, race, world.Seed, plan.Age);

        // A new animal's bag takes its squad's goods (FUN_14062a130, Verified): every ANIMAL_CHARACTER, a template's animal slot, a start squad's
        // or a town's animal member alike.
        if (record is { Type: FcsRecordType.AnimalCharacter } && cold.Inventory is { } carried)
        {
            ulong key = Rng.Key(table.PeekNextId());
            Items.PackLoad.Fill(_data, world.VendorTables, carried, record, built.Plan.Template, built.Home is null, squad.Faction, world.Seed, key);
        }

        // The fresh-character factory (FUN_140581770) gives organic members of a malnourished template 170 hunger, not its free-food floor.
        if (plan.Malnourished && cold is { Race.IsRobot: false, Medical: { } medical }) medical.Hunger = 1.7f;

        ApplyRecordSlave(world, cold, record, site);

        // A new character's bounties, the player's start characters too (economy.md 11.2; engine: not the sandbox's idle spawns).
        if (!idle) cold.Bounties = Crime.SpawnBounties.Roll(_data, record, world.Seed, table.PeekNextId(), world.ClockTick);
        var id = table.Spawn(hot, cold, world.Tick);
        if (cold.Inventory is { } kit) Items.ItemCreatedObservers.ReportAll(world, Items.ItemCreatedKind.SpawnEquipment, kit.Items, id);

        // The name's text tokens, once the character exists (FUN_14062b210 end): a mod's "Trader /GENNAME/".
        if (cold.Name.Contains('/') && world.SystemOf<Dialogue.DialogueSystem>() is { } talk) cold.Name = talk.ExpandName(world, id, cold.Name);
        if (!member.Copy && UniqueCharacters.IsUnique(record)) world.Uniques.Bind(plan.RecordId, id);

        return id;
    }

    /// <summary>
    /// A fresh member's position and initial movement, before its body supplies its speed.
    /// </summary>
    CharacterHot SpawnMotion(World world, BuiltSquad built, Squad squad, MemberPlan plan, GameRecord? race, bool hasLeader, bool player,
        bool idle, float yaw)
    {
        var walk = world.Walkability;
        var (x, z, standY) = StandSpot(world, walk, built, plan, squad.Id);

        return new CharacterHot
        {
            Position = new Vector3(x, Ground(walk, x, z, standY), z),
            Yaw = yaw,
            Health = 100,
            Task = (byte)(player || idle
                ? CharacterTask.Idle
                : plan.Role == SquadRole.Leader || !hasLeader
                    ? CharacterTask.Wander
                    : CharacterTask.Follow),
            Mode = player ? SpeedMode.Free : SpeedMode.Walk,
            MaxSpeed = CharacterAssembly.StandInMaxSpeed,
            WalkSpeed = CharacterAssembly.WalkSpeed(race),
            TaskTime = 0.5f + Rng.Float(Rng.Hash(world.Seed, (ulong)squad.Id << 8 | (uint)plan.Index, RngPurpose.Think)) * 3,
        };
    }

    /// <summary>
    /// A new squad for the built one, at its position, homed round the town (else its own spot) and in its home building.
    /// </summary>
    Squad NewSquad(World world, BuiltSquad built, TownSite? site, float radius, int platoonId, bool pinned, bool wild)
    {
        var walk = world.Walkability;
        float? nearY = built.Grounded ? WalkableSpots.GroundLevel(walk, built.Position) : built.NearY;
        return new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = built.Plan.Template.Id,
            Name = built.Plan.Template.Name,
            Faction = built.Faction,
            Town = site?.Index ?? -1,
            PlatoonId = platoonId,
            Pinned = pinned,
            Wild = wild,
            Position = new Vector3(built.Position.X, Ground(walk, built.Position.X, built.Position.Y, nearY), built.Position.Y),
            HomeCentre = site is null ? built.Position : new Vector2(site.Position.X, site.Position.Z),
            HomeRadius = Math.Max(radius * 0.8f, 40),
            HomeBuilding = built.Home,
        };
    }

    /// <summary>
    /// Where a member is made: its offset from the squad, a resident at a node of its own, the squad's spot when that is not walkable;
    /// inside, on the floor (the height to stand at is returned).
    /// </summary>
    (float X, float Z, float? StandY) StandSpot(World world, IWalkability walk, BuiltSquad built, MemberPlan plan, int squadId)
    {
        float x = built.Position.X + plan.Offset.X, z = built.Position.Y + plan.Offset.Y;
        if (built.Grounded) return GroundedSpot(walk, built, x, z);

        float? memberY = built.NearY;

        // A resident is made at a node of its own (FUN_14057f820), not round the platoon point.
        if (built.Home is { } residence && built.NearY is not null
            && MemberSpot(residence, world.Seed, (ulong)squadId << 8 | (uint)plan.Index) is { } spot)
            (x, z, memberY) = (spot.X, spot.Z, spot.Y);

        if (!(memberY is { } nearY ? walk.IsWalkable(x, z, nearY) : walk.IsWalkable(x, z)))
            (x, z, memberY) = (built.Position.X, built.Position.Y, built.NearY);

        // Inside, on the floor and not on the ground showing through a hole furniture cuts in it (the spot's height is its own plus SpotLift).
        float? standY = memberY;
        if (memberY is { } floorY)
        {
            // A building without nodes makes them at its origin, often under a raised floor: that floor first (the ground under it is near the
            // origin).
            bool atOrigin = built.Home is { } h && !HasNode(h);
            if (!atOrigin && walk.FloorNear(x, z, floorY - SpotLift, SpotLift) is { } onFloor) (x, z) = (onFloor.X, onFloor.Z);
            else if (built.Home is { } home && HomeFloor(walk, home, x, z, floorY - SpotLift) is { } inside)
                (x, z, standY) = (inside.X, inside.Z, inside.Y + SpotLift);
            else if (atOrigin && walk.FloorNear(x, z, floorY - SpotLift, SpotLift) is { } onGround) (x, z) = (onGround.X, onGround.Z);
        }

        return (x, z, standY);
    }

    /// <summary>
    /// Where a member of a <see cref="BuiltSquad.Grounded"/> squad is made: on the ground-level surface at its offset, else at the squad's spot.
    /// </summary>
    static (float X, float Z, float? StandY) GroundedSpot(IWalkability walk, BuiltSquad built, float x, float z)
    {
        if (WalkableSpots.GroundLevel(walk, new Vector2(x, z)) is { } y) return (x, z, y);

        var at = built.Position;
        return (at.X, at.Y, WalkableSpots.GroundLevel(walk, at));
    }

    /// <summary>
    /// CHARACTER <c>slave</c> (SlaveStateEnum 1 slave, 2 escaped, 3 ex-slave) on a freshly made character, whatever squad it is in and with or
    /// without an owner (<c>FUN_14062b210</c>, <b>Verified</b>; a saved character is not touched): 1, 2 and 3 are kept. The owner is the faction of
    /// the town the squad belongs to, else none (-1). The state setter adds the obedient-slave job for a player slave.
    /// </summary>
    void ApplyRecordSlave(World world, CharacterCold cold, GameRecord? record, TownSite? site)
    {
        int state = record?.GetInt("slave") ?? 0;
        if (state is not (>= 1 and <= 3)) return;
        cold.SlaveState = (byte)state;
        cold.SlaveOwner = site is not null ? _data.FactionOfSite(site.Index) : -1;
        if (state == 1) ObedientSlave.StateChanged(world, cold, 1);
        if (state == 2) cold.RecentlyWanted = Crime.CrimeSystem.RecentlyWantedSeconds;
    }

    /// <summary>
    /// A <c>named</c> CHARACTER's random name from its look's sex's list (docs/characters.md "Names"); null: the record's name.
    /// </summary>
    string? SpawnName(World world, GameRecord? record, CharacterAppearance? look, int squadId, int index) =>
        record is not null && record.GetBool("named") && _data.Appearances is { } source
            ? source.RandomName(look?.Female ?? false, Rng.Hash(world.Seed, (ulong)squadId << 8 | (uint)index, RngPurpose.Name))
            : null;

    /// <summary>
    /// The unique-character gate (<c>FUN_1405836e0</c>, docs/game/factions-squads-towns.md "Unique characters") on the members of a squad about to be
    /// made, in the serial phase so two squads planned at once cannot both make one: a free unique is claimed and made; a claimed one (made
    /// elsewhere, dead) is replaced by its first <c>unique replacement spawn</c> (not gated, with a look rolled now) or by
    /// nobody. The <c>animals</c> lists go through the same gate (<c>FUN_140583a10</c>). When the leader is gone the first member left leads.
    /// <paramref name="only"/>: the member indexes to gate, the rest pass (a new game's squad: only what its templates made).
    /// <paramref name="copies"/> (a later player's start in a shared world, engine choice: the original has one player and one start): nobody is left
    /// out or replaced; a claimed unique is made as a copy the unique table does not follow (<see cref="CharacterCold.FormerUnique"/>), or a start of
    /// one unique character would give every player after the first nobody.
    /// </summary>
    List<BuiltMember> GateUniques(World world, BuiltSquad built, int squadId, int siteIndex = -1, HashSet<int>? only = null, bool copies = false)
    {
        List<BuiltMember>? gated = null;
        for (int i = 0; i < built.Members.Count; i++)
        {
            var member = built.Members[i];
            if (!copies && only is not null && !only.Contains(member.Plan.Index) || _data.Db.Find(member.Plan.RecordId) is not { } record
                || !UniqueCharacters.IsUnique(record)
                || world.Uniques.TryClaim(member.Plan.RecordId))
            {
                gated?.Add(member);
                continue;
            }

            gated ??= [.. built.Members.Take(i)];
            if (copies)
            {
                gated.Add(member with { Copy = true });
                continue;
            }

            var replacements = record.GetReferences("unique replacement spawn");
            if (replacements.Count == 0 || _data.Db.Find(replacements[0].TargetStringId) is not { } replacementRecord) continue;
            string replacement = replacements[0].TargetStringId;
            bool repIsAnimal = replacementRecord.Type == FcsRecordType.AnimalCharacter;
            string? faction = built.Faction >= 0 && built.Faction < _data.Factions.Count ? _data.FactionRecord(built.Faction).Id : null;
            var customizers = CustomizersOf(world);
            int repSeed = (int)(Rng.Hash(world.Seed, Rng.StableHash(replacement) ^ (ulong)squadId << 32, RngPurpose.Spawn,
                SeedSalts.MemberLook + (ulong)i) & 0x7FFFFFFF);
            var look = CreateLook(replacement, faction, built.Faction, repSeed, built.Plan.Template.Id, siteIndex, isPlayer: false,
                isAnimal: repIsAnimal, options: null, customizers, world.Tick, out _);
            gated.Add(new BuiltMember(member.Plan with { RecordId = replacement, IsAnimal = repIsAnimal }, look));
        }

        if (gated is null) return built.Members;
        if (gated.Count > 0 && !gated.Any(m => m.Plan.Role == SquadRole.Leader))
            gated[0] = gated[0] with { Plan = gated[0].Plan with { Role = SquadRole.Leader } };

        return gated;
    }

    /// <summary>
    /// The unique members of a platoon that leaves the world for good without being kept (despawned, or remade from its template): the living are
    /// freed to be made again, as the original's unload does for a free and well unique (<c>FUN_1409a8120</c>); with <paramref name="killed"/> (an
    /// off-screen defeat) they die instead.
    /// </summary>
    void ReleaseUniques(World world, Platoon p, bool killed = false)
    {
        if (world.Squads.Find(p.SquadId) is { } squad) ReleaseUniques(world, squad, killed);
        else if (p.Stored is { } stored) ReleaseUniques(world, stored, killed);
        else if (p.Saved is { } saved)
        {
            foreach (var m in saved.Members)
                if (!m.Gone && !Saving.FormerUniqueSave.Marked(m)) ReleaseUnique(world, m.Source.RecordId, CharacterId.None, m.Dead || killed);
        }
    }

    /// <summary>
    /// The same for the characters of a squad kept out of the world.
    /// </summary>
    void ReleaseUniques(World world, StoredSquad stored, bool killed = false)
    {
        foreach (var m in stored.Members)
        {
            if (m.Cold.FormerUnique) continue;   // a returned unique's old body is nobody's entry (BossRespawn)

            ReleaseUnique(world, m.Cold.RecordId, CharacterId.None, m.Cold.Medical is { Dead: true } || killed);
        }
    }

    /// <summary>
    /// The same for the characters of a squad in the world.
    /// </summary>
    void ReleaseUniques(World world, Squad squad, bool killed = false)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            // A returned unique's old body is nobody's entry (BossRespawn).
            if (table.TryResolveNext(m, out int slot) && table.Cold(slot) is { FormerUnique: false } cold)
                ReleaseUnique(world, cold.RecordId, m, killed || cold.DiedTick >= 0 || cold.Medical is { Dead: true }, cold.Faction);
        }
    }

    /// <summary>
    /// One member: dead, it dies in the registry; alive, its entry is erased when this character holds it (<paramref name="holder"/>, or none for one
    /// not in the world), so a copy made as another's replacement (a unique naming itself) never frees the first.
    /// </summary>
    void ReleaseUnique(World world, string recordId, CharacterId holder, bool dead, int faction = -1)
    {
        if (world.Uniques.Find(recordId) is not { } entry || !UniqueCharacters.IsUnique(_data.Db.Find(recordId))) return;
        if (!holder.IsNone && !entry.Handle.IsNone && entry.Handle != holder) return;
        world.Uniques.Left(holder);
        if (dead) world.Uniques.Died(recordId, false, faction);
        else world.Uniques.Release(recordId);
    }

    /// <summary>
    /// The unique characters in the world, at every population look (the original's per-character refresh <c>FUN_1405cf470</c> and its death and
    /// imprisonment hooks, docs/game/factions-squads-towns.md "Unique characters"): dead → 0 (killed by the player's: set by the combat commit); in a
    /// cage or restraint → 2 (player: the cage's owner is the player's); alive and carried by one of a faction neither its own nor allied → 2
    /// (player: the carrier is the player's); captured but neither held nor carried → 1, player cleared (engine summary of the original's ally and
    /// town tests); in the player's faction and alive though marked dead → 1.
    /// </summary>
    void RefreshUniques(World world)
    {
        var uniques = world.Uniques;
        if (uniques.Count == 0) return;
        var table = world.Characters;
        var relations = _data.Relations;
        int playerFaction = world.Player.Faction;
        List<CharacterId>? gone = null;
        foreach (var (recordId, e) in uniques.All)
        {
            if (e.Handle.IsNone) continue;
            if (!table.TryResolveNext(e.Handle, out int slot) || table.Cold(slot) is not { } cold)
            {
                (gone ??= []).Add(e.Handle);
                continue;
            }

            bool dead = cold.DiedTick >= 0 || cold.Medical is { Dead: true };
            if (dead)
            {
                if (e.State != UniqueState.Dead) uniques.Died(recordId, false, cold.Faction);
            }
            else if (cold.IsImprisoned)
            {
                if (e.State != UniqueState.Imprisoned)
                {
                    int owner = cold.InWhat is { } cage && world.Fixtures.Find(cage) is { } f ? f.Owner : -1;
                    uniques.Captured(recordId, owner >= 0 && world.Players.IsPlayed(owner), owner);
                }
            }
            else if (!cold.CarriedBy.IsNone && table.TryResolveNext(cold.CarriedBy, out int carrierSlot) && table.Cold(carrierSlot) is { } carrier)
            {
                bool friend = carrier.Faction == cold.Faction || relations.Knows(carrier.Faction) && relations.Knows(cold.Faction)
                    && relations.IsAlly(cold.Faction, carrier.Faction);
                if (e.State == UniqueState.Alive && !friend)
                    uniques.Captured(recordId, carrier.IsPlayer, carrier.Faction);
            }
            else if (e.State == UniqueState.Imprisoned && FreeAgain(world, cold, table.Next[slot].Position, playerFaction)
                || e.State == UniqueState.Dead && cold.IsPlayer)
                uniques.Freed(recordId);
        }

        if (gone is not null) foreach (var id in gone) uniques.Left(id);
    }

    /// <summary>
    /// State 2 returns to 1 for a character of the player's faction, or standing in a town (its <c>+0x1a0 -> +0x88</c>) that is friendly to it
    /// (<c>FUN_1405cf470</c>, <b>Verified</b>): the town's faction regards the character's faction as an ally (<c>FUN_1406b2630</c>), or it is the
    /// squad's home town, or its faction is the character's own. Not while carried or caged (the caller's branches). A free unique elsewhere stays in
    /// state 2.
    /// </summary>
    internal bool FreeAgain(World world, CharacterCold cold, Vector3 at, int playerFaction)
    {
        if (playerFaction >= 0 && (cold.Faction == playerFaction || world.Players.Of(cold.Faction) is not null)) return true;
        var town = Ai.AiSystem.TownAt(_data, world, at);
        if (town.IsNone) return false;
        int owner = town.Owner(world, _data);
        var relations = _data.Relations;
        if (owner == cold.Faction || owner >= 0 && relations.Knows(owner) && relations.Knows(cold.Faction)
            && relations.IsAlly(owner, cold.Faction))
            return true;

        return town.Site >= 0 && world.Squads.Find(cold.SquadId)?.Town == town.Site;
    }

    /// <summary>
    /// The floor at X/Z: the one under <paramref name="nearY"/> inside a building, else the ground.
    /// </summary>
    static float Ground(IWalkability walk, float x, float z, float? nearY) => nearY is { } y ? walk.GroundHeight(x, z, y) : walk.GroundHeight(x, z);

    /// <summary>
    /// Whether <see cref="Dispose"/> ran.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Stops the build thread; safe to call twice.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _work?.CompleteAdding();
        _worker?.Join();
        _work?.Dispose();
    }
}
