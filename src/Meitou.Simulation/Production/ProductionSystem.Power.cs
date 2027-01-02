using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Production;

/// <summary>
/// The power grid (docs/game/buildings-production.md "Power", docs/simulation.md "Production"): each town's generators, batteries and consumers,
/// shared as the original's <c>Town::vfunc_87</c>. Runs after the operators, so a consumer's grant (from last tick's operators) scales its work the
/// tick after.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// Per town, whether batteries covered a shortfall last tick (the original's town <c>+0x470</c>, read the frame after it is set; not saved).
    /// </summary>
    readonly Dictionary<int, bool> _batteryMode = [];
    /// <summary>
    /// The machines of each town's grid this tick, by town (a scratch map).
    /// </summary>
    readonly Dictionary<int, PowerGrid> _grids = [];
    /// <summary>
    /// Per town, whether its generators give power and its batteries can (the town object's <c>+0x474</c> and <c>+0x480</c> above 0 after
    /// <c>Town::vfunc_87</c>); what <see cref="HasPower(World, Machine, int)"/> reads. Not saved.
    /// </summary>
    readonly Dictionary<int, (bool Generators, bool Batteries)> _townSupply = [];

    /// <summary>
    /// Immutable pair of per-site tick and value arrays for <see cref="NpcOutputNow"/>, published atomically via <see cref="Volatile"/> so weak
    /// memory models never observe mismatched array lengths.
    /// </summary>
    sealed class NpcOutputTable(long[] ticks, float[] values)
    {
        /// <summary>
        /// Tick each entry of <see cref="Values"/> was populated on (<c>long.MinValue</c> when unset).
        /// </summary>
        public readonly long[] Ticks = ticks;

        /// <summary>
        /// Cached NPC generator output for each site index.
        /// </summary>
        public readonly float[] Values = values;
    }

    /// <summary>
    /// Guards cache-miss population and growth of <see cref="_npcOutputTable"/> during parallel think passes.
    /// </summary>
    readonly Lock _npcOutputsGate = new();
    /// <summary>
    /// Per-site cached NPC generator output for lock-free reads during parallel think passes (<see cref="NpcOutputNow"/>).
    /// </summary>
    NpcOutputTable _npcOutputTable = new([], []);
    /// <summary>
    /// The ticks a server keeps a town's output (<see cref="NpcOutputNow"/>), which only its generators' wind and wear move.
    /// </summary>
    const uint ServerOutputTicks = 16;
    /// <summary>
    /// Per town, the grid's totals after the last tick (the town panel's power and battery bars, <see cref="TownPower"/>). Not saved.
    /// </summary>
    readonly Dictionary<int, TownPower> _townPower = [];
    /// <summary>
    /// The outposts the town panel was last given, handed out again while unchanged (<see cref="OutpostView"/>).
    /// </summary>
    readonly OutpostViews _outposts = new();
    /// <summary>
    /// The level towns with a player-owned building the town panel was last given (<see cref="OwnedTownsView"/>).
    /// </summary>
    readonly List<OwnedTownViews> _ownedTowns = [];
    /// <summary>
    /// Each faction's whole town panel list, its level towns with the outposts it holds a house in (<see cref="OwnedTownsView"/>).
    /// </summary>
    readonly List<HeldOutpostViews> _heldOutposts = [];
    /// <summary>
    /// The outposts every faction holds a plot in, for the <see cref="HeldOutpostViews"/> that are due to look.
    /// </summary>
    readonly PlotOutposts _plotOutposts = new();
    /// <summary>
    /// The machine the panel of the selected town building with no machine reads, by the building's key (<see cref="LevelMachine"/>); never in the
    /// world. Not saved.
    /// </summary>
    (string Key, Machine Machine)? _levelMachine;
    /// <summary>
    /// What each pseudo consumer of the last tick's grids was granted, by its key, with its grid and draw (<see cref="Share"/>). A scratch map.
    /// </summary>
    readonly Dictionary<string, (int Grid, float Demand, float Granted)> _pseudoGrants = new(StringComparer.Ordinal);
    /// <summary>
    /// The last grant of a pseudo consumer of each grid and draw this tick: a house's bed or seat spot, which has no key of its own among the
    /// layout objects, reads the share of a layout object of its draw on its frame. A scratch map.
    /// </summary>
    readonly Dictionary<(int Grid, float Demand), float> _pseudoByDemand = [];
    /// <summary>
    /// The wind range of each placed wind generator's rotor of the level data, by the building's key or the layout object's id (null: it has none);
    /// read once.
    /// </summary>
    readonly Dictionary<string, (float Min, float Max)?> _npcRotors = new(StringComparer.Ordinal);
    /// <summary>
    /// The construction targets of the level generators, by building record and database version.
    /// </summary>
    readonly Dictionary<string, (int Version, float Target)> _npcTargets = new(StringComparer.Ordinal);
    /// <summary>
    /// The level buildings by key with the index of the town they stand in, for <see cref="LevelPowerOf"/>; built for one population data.
    /// </summary>
    (PopulationData Data, Dictionary<string, (int Town, TownBuilding Building)> ByKey)? _levelBuildings;
    /// <summary>
    /// Cached delegate for parallel <see cref="JoinGridStateBlock"/> execution.
    /// </summary>
    Action<int>? _joinGridJob;

    /// <summary>
    /// What the workers found of each machine of the registry, by its place there, for <see cref="JoinGrids"/> to register. A scratch array.
    /// </summary>
    GridRow[] _gridRows = [];

    /// <summary>
    /// Cached delegate for parallel <see cref="FindGridRows"/> execution.
    /// </summary>
    Action<int>? _gridRowsJob;

    /// <summary>
    /// Cached delegate for parallel <see cref="PowerStateBlock"/> execution.
    /// </summary>
    Action<int>? _powerStateJob;

    /// <summary>
    /// World read by the workers during the current <see cref="PowerTick"/>.
    /// </summary>
    World? _powerStateWorld;

    /// <summary>
    /// Machines per parallel block in <see cref="JoinGridStatePass"/> and <see cref="PowerStatePass"/>.
    /// </summary>
    const int PowerStateBlockSize = 32;

    /// <summary>
    /// The level towns' buildings and layout objects that can draw or generate power, which their frames walk (<see cref="NpcDraws"/>,
    /// <see cref="NpcOutput"/>).
    /// </summary>
    LevelPowerParts? _levelParts;

    /// <summary>
    /// <see cref="_levelParts"/>, made on first use.
    /// </summary>
    LevelPowerParts LevelParts => _levelParts ??= new LevelPowerParts(Data);

    /// <summary>
    /// The research upgrade of the machine's building: the player's only (<c>FUN_14082ec70</c>).
    /// </summary>
    BuildingUpgrade UpgradeOf(World world, Machine m) => UpgradeOf(world, m, Site(world, m));

    /// <summary>
    /// <see cref="UpgradeOf(World, Machine)"/> with the machine's site already resolved (<paramref name="site"/>: <c>Site(world, m)</c>).
    /// </summary>
    static BuildingUpgrade UpgradeOf(World world, Machine m, BuildSite? site) => world.Players.UpgradeOf(m.Data.Id, site?.Owner ?? -1);

    /// <summary>
    /// A generator's rated output: the data's plus the research increase.
    /// </summary>
    float Rated(World world, Machine m) => Rated(world, m, Site(world, m));

    /// <summary>
    /// <see cref="Rated(World, Machine)"/> with the machine's site already resolved (<paramref name="site"/>: <c>Site(world, m)</c>).
    /// </summary>
    static float Rated(World world, Machine m, BuildSite? site) => Rated(m, UpgradeOf(world, m, site));

    /// <summary>
    /// <see cref="Rated(World, Machine)"/> with the machine's research upgrade already looked up (<paramref name="upgrade"/>).
    /// </summary>
    internal static float Rated(Machine m, BuildingUpgrade upgrade) => m.Data.PowerOutput + upgrade.PowerIncrease;

    /// <summary>
    /// A battery's capacity now (<c>FUN_140297650</c>, <b>Verified</b>): the construction fraction x (capacity + research increase).
    /// </summary>
    internal static float Capacity(Machine m, BuildingUpgrade upgrade) => m.Health * (m.Data.PowerCapacity + upgrade.CapacityIncrease);

    /// <summary>
    /// Whether a generator has fuel: no fuel sections (wind), or something left in one.
    /// </summary>
    static bool Fueled(Machine m) => m.Inputs.Length == 0 || Array.Exists(m.Inputs, i => i.Level > 0 || i.Count > 0);

    /// <summary>
    /// A generator's output now (slot 166, <c>FUN_140297760</c>, <b>Verified</b>): the construction fraction (<see cref="Machine.Health"/>) x (output
    /// + increase) while switched on, 0 out of fuel for a human faction's (an empty tank stops only the player's); wind (<c>FUN_140297810</c>) x
    /// <see cref="Machine.Wind"/>, nothing below 1. A battery gives the same health-scaled figure while it holds charge.
    /// </summary>
    static float Output(World world, Machine m, BuildSite? site, float rated)
    {
        if (!m.PowerOn || !Fueled(m) && (site is null || world.Players.IsPlayed(site.Owner))) return 0;
        float output = m.Health * rated;
        if (m.Data.IsWind && (output *= m.Wind) < 1) return 0;
        return output;
    }

    /// <summary>
    /// The player outposts with their grids' totals and levels, for the town panel (docs/game/ui-screens.md "Town panel") and the world map; the
    /// same list while unchanged.
    /// </summary>
    public IReadOnlyList<OutpostSnapshot> OutpostView(World world) =>
        _outposts.Of(world, world.Buildings.Towns, _townPower, world.SystemOf<PopulationSystem>());

    /// <summary>
    /// The level-data (NPC) towns where the player owns at least one house (<see cref="Locks.FixtureRegistry.OwnedProperties"/>), with their power
    /// totals, for the town panel (docs/game/ui-screens.md "Town panel"); negative <see cref="OutpostSnapshot.Number"/> (<c>-(site.Index + 1)</c>,
    /// the grid key); then the other factions' outposts it holds a house in. Empty when it holds none; the same list while unchanged.
    /// </summary>
    public IReadOnlyList<OutpostSnapshot> OwnedTownsView(World world) => OwnedTownsView(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="OwnedTownsView(World)"/> for the houses <paramref name="faction"/> owns, then the other factions' outposts it holds a house in,
    /// owned or rented (<see cref="HeldOutpostViews"/>).
    /// </summary>
    public IReadOnlyList<OutpostSnapshot> OwnedTownsView(World world, PlayerFaction faction)
    {
        while (_heldOutposts.Count <= faction.Ordinal) _heldOutposts.Add(new HeldOutpostViews());

        var held = _heldOutposts[faction.Ordinal];
        HashSet<int>? plotTowns = null;
        if (held.NeedsLook(world))
        {
            _plotOutposts.Refresh(world);
            plotTowns = _plotOutposts.Of(faction.Index);
        }

        IReadOnlyList<OutpostSnapshot> outposts = held.Any(world, faction.Index, plotTowns) ? OutpostView(world) : [];
        return held.Of(OwnedLevelTowns(world, faction), outposts);
    }

    /// <summary>
    /// The level towns where <paramref name="faction"/> owns a house (<see cref="OwnedTownViews"/>).
    /// </summary>
    IReadOnlyList<OutpostSnapshot> OwnedLevelTowns(World world, PlayerFaction faction)
    {
        var owned = world.Fixtures.OwnedProperties(faction.Index);
        if (owned.Count == 0 || world.SystemOf<PopulationSystem>()?.Data is not { } data) return [];

        while (_ownedTowns.Count <= faction.Ordinal) _ownedTowns.Add(new OwnedTownViews());

        return _ownedTowns[faction.Ordinal].Of(world, data, owned, _townPower, this);
    }

    /// <summary>
    /// Makes the unframed totals of <paramref name="faction"/>'s level towns on the tick thread, before <see cref="OwnedLevelTowns"/> runs on a
    /// worker (<see cref="OwnedTownViews.Prepare"/>).
    /// </summary>
    void PrepareUnframedPower(World world, PlayerFaction faction)
    {
        var owned = world.Fixtures.OwnedProperties(faction.Index);
        if (owned.Count == 0 || world.SystemOf<PopulationSystem>()?.Data is not { } data) return;

        _ownedTowns[faction.Ordinal].Prepare(world, data, owned, _townPower, this);
    }

    /// <summary>
    /// The totals of level town <paramref name="site"/> with no frame of its own: its generators' output and its draws' demand.
    /// </summary>
    internal TownPower UnframedPower(World world, int site) => new(NpcOutput(world, site), NpcDraws(world, site).Sum(d => d.Demand), 0, 0, 0, 0);

    /// <summary>
    /// The towns' round-robin cursor of the power frame (the static <c>DAT_14213543c</c>, advanced before each use); not saved.
    /// </summary>
    int _powerCursor;

    /// <summary>
    /// The grid key of a machine that has no town at all (a machine in a world without any town).
    /// </summary>
    const int NoPowerTown = 0;
    /// <summary>
    /// The grid each town-less site was resolved to, with its position and the player towns' layout (<see cref="_townLayout"/>).
    /// </summary>
    readonly Dictionary<string, (int Town, int Layout, Vector3 Position)> _powerTowns = new(StringComparer.Ordinal);
    /// <summary>
    /// A hash of the player towns' numbers and centres this tick; a cached <see cref="_powerTowns"/> entry is valid for one layout.
    /// </summary>
    int _townLayout;
    /// <summary>
    /// The town-less buildings by their grid (<see cref="TownlessGrid"/>), each list in the order of <see cref="PopulationData.Townless"/>, with the
    /// player towns' layout and the list it was built for; null until first built (<see cref="TownlessByGrid"/>). Replaced whole, never changed.
    /// </summary>
    (int Layout, IReadOnlyList<TownlessBuilding> Source, Dictionary<int, List<TownlessBuilding>> ByGrid)? _townlessByGrid;
    /// <summary>
    /// The machines the power step works this tick (none frozen, <see cref="OfflineProtection.FrozenSite"/>) in the registry's order, each with
    /// the site and power town its first pass resolved (<see cref="JoinGrids"/>); the later passes walk this list until membership changes.
    /// </summary>
    readonly List<PowerEntry> _powerPass = [];

    /// <summary>
    /// Racks and occupied skeleton beds to count after the operators reset each tick.
    /// </summary>
    readonly PowerOccupants _powerOccupants = new();

    /// <summary>
    /// After joining, only weather, shelter, lights, racks and machines outside a town can need a new environment without a layout edit.
    /// </summary>
    readonly List<PowerEntry> _variableEnvironment = [];

    /// <summary>
    /// The environment pass reads the whole list after a rebuild and the smaller variable list otherwise.
    /// </summary>
    List<PowerEntry> _environmentPass = [];

    /// <summary>
    /// Incomplete and town-work batteries that may populate the shared power town cache before the parallel pass.
    /// </summary>
    readonly List<BuildSite> _batterySites = [];

    /// <summary>
    /// Level towns whose output the workers may need, in first encounter order.
    /// </summary>
    readonly HashSet<int> _outputTowns = [];

    /// <summary>
    /// Inputs of the last machine refresh in membership order. A rebuild, including after a thaw, drops all prior samples.
    /// </summary>
    PowerSample[] _powerSamples = [];

    /// <summary>
    /// Inputs for an ordinary machine's health, efficiency, rotation and power flags. Research replaces the whole upgrades table.
    /// </summary>
    readonly record struct PowerSample(bool Valid, float Progress, float Target, bool Built, IReadOnlyDictionary<string, BuildingUpgrade>? Upgrades,
        float Yield, float Power, int Operators, bool Active, bool PowerOn, bool GetsBattery, bool Framed, bool Generating, bool Discharging);

    /// <summary>
    /// The machine order, site resolution, building layout, town centres and rental assignments the current grids reflect.
    /// </summary>
    (long Epoch, long Machines, long Sites, long Layout, int Towns, long Rentals) _gridStamp;

    /// <summary>
    /// Owners excluded by offline protection at the last grid rebuild.
    /// </summary>
    readonly HashSet<int> _frozenOwners = [];

    /// <summary>
    /// Sites that can appear without a revision change, such as a natural rock waiting for its host.
    /// </summary>
    readonly List<(Machine Machine, BuildSite? Site)> _unresolved = [];


    /// <summary>
    /// A machine of <see cref="_powerPass"/> with its site (<c>Site(world, m)</c>), its power town (<see cref="PowerTownOf"/>), and its grid
    /// placement mode (0: in a town grid, 1: fixed power 1, 2: no-town power from <see cref="Rated"/>).
    /// </summary>
    readonly record struct PowerEntry(Machine Machine, BuildSite? Site, int Town, byte PowerMode);

    /// <summary>
    /// What a worker found of one machine: whether it is all known (else <see cref="JoinGrids"/> looks it up itself, as it may note what it finds),
    /// whether its base is suspended, and the entry it joins <see cref="_powerPass"/> with.
    /// </summary>
    readonly record struct GridRow(bool Known, bool Frozen, PowerEntry Entry);

    /// <summary>
    /// The grids with machines in ascending key until the next membership change (<see cref="IndexGrids"/>).
    /// </summary>
    readonly List<int> _framedTowns = [];
    /// <summary>
    /// Grids whose batteries integrate every tick even when no new frame ran.
    /// </summary>
    readonly List<PowerGrid> _batteryGrids = [];

    /// <summary>
    /// The towns whose totals or supply <see cref="IndexGrids"/> drops this tick. A scratch list.
    /// </summary>
    readonly List<int> _goneTowns = [];
    /// <summary>
    /// The disjoint grids due this tick, in cursor order.
    /// </summary>
    readonly List<PowerGrid> _dueGrids = [];

    /// <summary>
    /// Cached worker action for independent grid frames.
    /// </summary>
    Action<int>? _shareGridJob;

    /// <summary>
    /// The town whose power frame a site's machine joins (<c>FUN_140296940</c> and <c>FUN_1409f9180</c>, <b>Observed</b>): the town of its building
    /// (for a building the level editor placed as the town's, <see cref="BuildSite.TownBuilt"/>, the level town it expands), else (no handle, or one
    /// whose town is gone) the nearest town by horizontal distance, whatever its owner and however far, a nest excluded;
    /// <see cref="NoPowerTown"/> for a building whose handle is NO_TOWN (<see cref="BuildSite.InNoTown"/>, no frame). A player town's key is its number; a town
    /// of the level data (an NPC town, whose machines Meitou gives a frame of their own) is <c>-(index + 1)</c>; <see cref="NoPowerTown"/> when the
    /// world has none. A tie goes to the player town, then to the lower index.
    /// </summary>
    int PowerTown(World world, BuildSite site) => KnownPowerTown(world, site) ?? NearestGrid(world, site.Id, site.Position);

    /// <summary>
    /// <see cref="PowerTown"/> where the site's handles name it or it was found before; null when the nearest town has to be looked for. Changes
    /// nothing, so workers may ask while none looks.
    /// </summary>
    int? KnownPowerTown(World world, BuildSite site)
    {
        if (site.Carried is not null) return NoPowerTown;   // Meitou: a carried building is on no town's frame (docs/modding.md "Carriers")
        if (site.Town != 0) return site.Town;

        var root = world.Buildings.TownRoot(site);
        if (root.Town != 0) return root.Town;

        // An editor-placed town building's handle is the town it expands (BuildingFactory::createBuilding takes the containing town), whose frame
        // it joins, though Meitou keeps it out of the player outposts as NO_TOWN.
        if (root is { TownBuilt: true, TownSiteIndex: >= 0 }) return -(root.TownSiteIndex + 1);
        if (site.InNoTown || root.InNoTown) return NoPowerTown;

        return KnownGrid(site.Id, site.Position);
    }

    /// <summary>
    /// Workers only read cached grid assignments. Moved sites require a new serial lookup.
    /// </summary>
    int? KnownGrid(string id, Vector3 position) =>
        _powerTowns.TryGetValue(id, out var known) && known.Layout == _townLayout && known.Position == position ? known.Town : null;

    /// <summary>
    /// Player sites and level buildings without a fixed town share the same nearest-town lookup.
    /// </summary>
    int NearestGrid(World world, string id, Vector3 position)
    {
        if (KnownGrid(id, position) is { } known) return known;

        int found = TownLookup.NearestKey(world, position);
        _powerTowns[id] = (found, _townLayout, position);

        return found;
    }

    /// <summary>
    /// A hash of the player towns' numbers and centres, to invalidate the resolved <see cref="PowerTown"/>s when one moves or is added or removed.
    /// </summary>
    static int TownLayout(World world)
    {
        var hash = new HashCode();
        foreach (var t in world.Buildings.Towns)
        {
            hash.Add(t.Number);
            hash.Add(t.Position);
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// The key of the grid a site's machine joins (what <see cref="PowerTick"/> shares, see <see cref="PowerTown"/>): its town's number, a level
    /// town's negative key, 0 for a machine with no town. Read by the agent control channel's <c>machines-power</c>.
    /// </summary>
    public int GridOf(World world, BuildSite site) => PowerTown(world, site);

    /// <summary>
    /// The power step: every machine's indoor, active, wind and rain state, each town's grid sharing its power (<see cref="ShareTowns"/>), the
    /// generators' fuel burnt, then each machine's health, research multiplier and efficiency. Servers check machine states every
    /// <see cref="ServerMachineTicks"/> ticks. Town frames rotate, while batteries and generators integrate each tick.
    /// </summary>
    void PowerTick(World world, float dt)
    {
        bool states = world.Settings.Server is null || world.Beat(ServerMachineTicks, TickPhases.ServerPowerStates);
        if (states) FormGrids(world);

        CountOccupants(world);
        ShareTowns(world, dt);
        BurnGenerators(world, dt);
        if (states) PowerStatePass(world);
    }

    /// <summary>
    /// Forms the grids anew from the machines there are (<see cref="JoinGrids"/>).
    /// </summary>
    void FormGrids(World world)
    {
        int layout = TownLayout(world);
        if (layout != _townLayout) _powerTowns.Clear();   // every entry is stale now, and the removed sites' are gone with them
        _townLayout = layout;
        bool rebuilt = JoinGrids(world);
        _environmentPass = rebuilt ? _powerPass : _variableEnvironment;
        JoinGridStatePass(world);
    }

    /// <summary>
    /// The operators of each machine that counts the characters in it (<see cref="MachineRegistry.Occupied"/>), but a suspended base's.
    /// </summary>
    void CountOccupants(World world)
    {
        foreach (var (m, rack) in _powerOccupants.Active(world))
        {
            if (world.Offline.FrozenSite(world, m.Site, RegisteredSite(world, m))) continue;

            if (rack is null)
            {
                CountOperators(m, Users(world, m));   // the set Workers counts (FUN_1403075b0)
                continue;
            }

            // TortureBuilding (FUN_14029af90) stores its busy flag in the "has operators" byte (+0x3a9) while its occupant is in users, so
            // ProductionBuilding::getOutputBasedRotationSpeedMult turns ROTATION_OUTPUT parts (peeler blades) only while stripping or stretching.
            m.Active = rack.RackBusy;
            CountOperators(m, rack.RackBusy ? Math.Max(1, m.Data.PowerOperators) : 0);
        }
    }

    /// <summary>
    /// Runs <see cref="PowerState"/> for every machine in <see cref="_powerPass"/>, in parallel when large and no item-use observers can mutate
    /// sites and no incomplete battery needs to populate <see cref="_powerTowns"/>.
    /// </summary>
    void PowerStatePass(World world)
    {
        bool hooks = world.ItemUseObservers.Active;
        if (hooks || _powerPass.Count < PowerStateBlockSize * 2)
        {
            for (int i = 0; i < _powerPass.Count; i++) PowerState(world, i, recheckSite: hooks);
            return;
        }

        // Populate shared caches in serial before parallel workers read them.
        foreach (var site in _batterySites) PowerTown(world, site);
        foreach (int index in _outputTowns) _ = NpcOutputNow(world, index);

        _powerStateWorld = world;
        try
        {
            world.ParallelFor((_powerPass.Count + PowerStateBlockSize - 1) / PowerStateBlockSize, parallelFrom: 2,
                _powerStateJob ??= PowerStateBlock);
        }
        finally
        {
            _powerStateWorld = null;
        }
    }

    /// <summary>
    /// Runs <see cref="PowerState"/> for one disjoint block of <see cref="_powerPass"/>.
    /// </summary>
    void PowerStateBlock(int job)
    {
        var world = _powerStateWorld!;
        int end = Math.Min((job + 1) * PowerStateBlockSize, _powerPass.Count);
        for (int i = job * PowerStateBlockSize; i < end; i++) PowerState(world, i, recheckSite: false);
    }

    /// <summary>
    /// The first pass of <see cref="PowerTick"/>: lists the machines it works (<see cref="_powerPass"/>, those not frozen: nothing later in the step
    /// freezes or thaws a site, and the item use observers <c>BurnFuel</c> calls may not change world state) with their site and power town, joins
    /// each grid in machine order. The state pass still runs on each grid update, even when membership is unchanged.
    /// </summary>
    bool JoinGrids(World world)
    {
        var stamp = (world.Epoch, world.Machines.Revision, SiteStamp(world), world.Buildings.LayoutRevision, _townLayout,
            world.Players.InnRentals.TenantRevision);
        var frozen = world.Offline.FrozenOwners;
        if (_gridStamp == stamp && _frozenOwners.SetEquals(frozen) && PendingSitesUnchanged(world, _unresolved)) return false;

        _gridStamp = stamp;
        _frozenOwners.Clear();
        _frozenOwners.UnionWith(frozen);
        _unresolved.Clear();
        _powerPass.Clear();
        _variableEnvironment.Clear();
        _batterySites.Clear();
        _outputTowns.Clear();
        foreach (var grid in _grids.Values) grid.Clear();

        var machines = world.Machines.All;
        bool found = FindGridRows(world, machines.Count);
        for (int i = 0; i < machines.Count; i++)
        {
            if (found && _gridRows[i] is { Known: true } row)
            {
                if (row.Frozen) continue;

                if (row.Entry.PowerMode == 0) GridAt(row.Entry.Town).Add(row.Entry.Machine);
                IndexPowerEntry(row.Entry);
                continue;
            }

            var m = machines[i];
            var site = TrackedSite(world, m, _unresolved);

            if (world.Offline.FrozenSite(world, m.Site, RegisteredSite(world, m))) continue;

            int town = PowerTownOf(world, m, site);
            byte powerMode = RegisterInGrid(m, site, town);
            IndexPowerEntry(new PowerEntry(m, site, town, powerMode));
        }

        IndexGrids();
        if (_powerSamples.Length < _powerPass.Count) _powerSamples = new PowerSample[_powerPass.Capacity];
        else Array.Clear(_powerSamples);

        return true;
    }

    /// <summary>
    /// Builds the smaller input lists at membership changes. Outside can change without moving interior furniture to another parent.
    /// Cage machines include racks whose active flag is set again by CountOccupants after this pass.
    /// </summary>
    void IndexPowerEntry(PowerEntry entry)
    {
        _powerPass.Add(entry);
        var m = entry.Machine;
        var data = m.Data;
        if (data.IsWind || UsesCover(data) || data.InteriorFurniture || data.Function == TownBuildings.CageFunction || entry.PowerMode == 2)
            _variableEnvironment.Add(entry);

        if (data.IsBattery && entry.Site is { } site && (!site.Complete || IsTownWork(m.Site))) _batterySites.Add(site);
        if (entry.PowerMode != 0 && IsTownWork(m.Site) && TownSiteOf(m) is { } index) _outputTowns.Add(index);
    }

    /// <summary>
    /// Fills <see cref="_gridRows"/> for the registry's <paramref name="count"/> machines on the workers; false when they are too few to hand out.
    /// </summary>
    bool FindGridRows(World world, int count)
    {
        if (count < PowerStateBlockSize * 2 || world.Settings.Threads <= 1) return false;

        if (_gridRows.Length < count) _gridRows = new GridRow[count + count / 4];
        _powerStateWorld = world;
        try
        {
            world.ParallelFor((count + PowerStateBlockSize - 1) / PowerStateBlockSize, _gridRowsJob ??= FindGridRows);
        }
        finally
        {
            _powerStateWorld = null;
        }

        return true;
    }

    /// <summary>
    /// Fills <see cref="_gridRows"/> for one block of the registry's machines.
    /// </summary>
    void FindGridRows(int job)
    {
        var world = _powerStateWorld!;
        var machines = world.Machines.All;
        long stamp = SiteStamp(world);
        int end = Math.Min((job + 1) * PowerStateBlockSize, machines.Count);
        for (int i = job * PowerStateBlockSize; i < end; i++) _gridRows[i] = GridRowOf(world, machines[i], stamp);
    }

    /// <summary>
    /// The grid row of <paramref name="m"/>, read only: not known when its site was not resolved at <paramref name="stamp"/> or its power town was
    /// not found yet, nor for a battery (a town layout's bank joins its house's town).
    /// </summary>
    GridRow GridRowOf(World world, Machine m, long stamp)
    {
        if (m.Data.IsBattery || m.Resolved is not { } resolved || !resolved.Current(world.Buildings.Revision, stamp))
            return default;

        var site = resolved.Site;
        if (world.Offline.FrozenSite(world, m.Site, resolved.Registered ? site : null)) return new GridRow(true, true, default);
        if (!site.Complete || IsTownWork(m.Site)) return new GridRow(true, false, new PowerEntry(m, site, NoPowerTown, 1));
        if (KnownPowerTown(world, site) is not { } town) return default;

        return new GridRow(true, false, new PowerEntry(m, site, town, PowerModeOf(m, town)));
    }

    /// <summary>
    /// The power mode of a machine at a complete site of power town <paramref name="town"/> (<see cref="PowerEntry"/>).
    /// </summary>
    static byte PowerModeOf(Machine m, int town)
    {
        if (!m.Data.IsConsumer && !m.Data.IsGenerator && !m.Data.IsBattery) return 1;

        return town == NoPowerTown ? (byte)2 : (byte)0;
    }

    /// <summary>
    /// The machines on the grid of <paramref name="town"/>, made when it has none.
    /// </summary>
    PowerGrid GridAt(int town)
    {
        if (!_grids.TryGetValue(town, out var grid)) _grids[town] = grid = new PowerGrid(town);

        return grid;
    }

    /// <summary>
    /// Registers <paramref name="m"/> in its town's grid in machine order and returns its non-grid power mode (0: registered in a grid, 1: fixed
    /// power 1, 2: no-town power from <see cref="Rated"/>).
    /// </summary>
    byte RegisterInGrid(Machine m, BuildSite? resolved, int town)
    {
        // A town layout's battery bank joins the frame of the town its house is in (FUN_1402973f0 registers it with FUN_140296940's town).
        if (TownBatteryGrid(m) is { } npcTown)
        {
            GridAt(npcTown).Add(m);
            return 0;
        }

        if (IsTownWork(m.Site) || resolved is not { Complete: true }) return 1;

        byte mode = PowerModeOf(m, town);
        if (mode == 0) GridAt(town).Add(m);

        return mode;
    }

    /// <summary>
    /// Runs <see cref="JoinGridState"/> for every machine in <see cref="_environmentPass"/>, in parallel blocks when large.
    /// </summary>
    void JoinGridStatePass(World world)
    {
        if (_environmentPass.Count < PowerStateBlockSize * 2 || world.Settings.Threads <= 1)
        {
            for (int i = 0; i < _environmentPass.Count; i++) JoinGridState(world, _environmentPass[i]);
            return;
        }

        _powerStateWorld = world;
        try
        {
            world.ParallelFor((_environmentPass.Count + PowerStateBlockSize - 1) / PowerStateBlockSize, parallelFrom: 2,
                _joinGridJob ??= JoinGridStateBlock);
        }
        finally
        {
            _powerStateWorld = null;
        }
    }

    /// <summary>
    /// Runs <see cref="JoinGridState"/> for one disjoint block of <see cref="_environmentPass"/>.
    /// </summary>
    void JoinGridStateBlock(int job)
    {
        var world = _powerStateWorld!;
        int end = Math.Min((job + 1) * PowerStateBlockSize, _environmentPass.Count);
        for (int i = job * PowerStateBlockSize; i < end; i++) JoinGridState(world, _environmentPass[i]);
    }

    /// <summary>
    /// The power town of a machine for its grid and its state (<see cref="PowerTown"/>) when its site <paramref name="site"/> is complete and not a
    /// town's work; else <see cref="NoPowerTown"/>.
    /// </summary>
    int PowerTownOf(World world, Machine m, BuildSite? site) =>
        site is { Complete: true } built && !IsTownWork(m.Site) ? PowerTown(world, built) : NoPowerTown;

    /// <summary>
    /// The second pass of <see cref="PowerTick"/>: each generator's status, and the fuel of each live one that runs is burnt, in machine order.
    /// </summary>
    void BurnGenerators(World world, float dt)
    {
        foreach (var m in world.Machines.Generators)
        {
            if (world.Offline.FrozenSite(world, m.Site)) continue;

            m.Status = (byte)(m.Demand > 0 ? 2 : 0);
            if (m.Inputs.Length > 0 && m.PowerOn && Live(world, m)) BurnFuel(world, m, dt);
        }
    }

    /// <summary>
    /// The per-machine indoor, active, wind, rain and non-grid power state for one entry of <see cref="_powerPass"/>; writes only the machine's own
    /// fields so <see cref="JoinGridStatePass"/> can run in parallel.
    /// </summary>
    void JoinGridState(World world, PowerEntry entry)
    {
        var m = entry.Machine;
        var resolved = entry.Site;

        // Slot 59 (isIndoors): interior furniture standing in a building; slot 164: a light building outdoors works only while it is not daytime.
        bool closedIn = m.Indoors;
        SetCover(world, m, resolved);
        if (m.Indoors != closedIn && m.Data.Farm is { } farm) m.CropMatch = CropMatch(m, farm, resolved);   // a cave dug or filled in by a mod
        m.Active = !m.Data.IsLight || m.Indoors || !world.Daytime;
        if (m.Data.IsWind) (m.Wind, m.WindRated) = (WindShare(world, m, resolved), Rated(world, m, resolved));
        if (m.Data.Function == MachineData.RainCollectorFunction)
            m.Rain = !m.Roofed && world.Weather?.At(m.Position.X, m.Position.Z) is { Affect: not WeatherAffecting.Acid } here ? here.Wetness : 0;

        if (entry.PowerMode == 1) m.Power = 1;
        else if (entry.PowerMode == 2)
        {
            // No town at all: the original never registers the machine, so a machine that draws power gets none.
            m.Power = Rated(world, m, resolved) == 0 ? 1 : 0;
        }
    }

    /// <summary>
    /// Checks mutable inputs at the existing refresh cadence. A town-work machine can draw from a level town without a grid,
    /// generators read fuel and wind, and batteries report live flows. These take the full path.
    /// </summary>
    bool StateUnchanged(World world, PowerEntry entry, int index, bool townWork)
    {
        var m = entry.Machine;
        if (m.Data.IsGenerator || m.Data.IsBattery || m.Data.IsWind) return false;

        var site = entry.Site;
        var upgrades = world.Players.Of(site?.Owner ?? -1)?.Research.Upgrades;
        if (townWork && (m.Data.PowerOutput != 0 || upgrades is not null))
        {
            _powerSamples[index] = default;
            return false;
        }

        bool framed = _townSupply.TryGetValue(entry.Town, out var supply);
        var now = new PowerSample(true, site?.Progress ?? 0, site?.Target ?? 0, site is { Complete: true }, upgrades,
            m.Yield, m.Power, m.Operators, m.Active, m.PowerOn, m.GetsBattery, framed, supply.Generators,
            supply.Batteries && _batteryMode.GetValueOrDefault(entry.Town));
        ref var last = ref _powerSamples[index];
        if (last == now) return true;

        last = now;
        return false;
    }

    /// <summary>
    /// The last pass of <see cref="PowerTick"/> for one machine of <see cref="_powerPass"/>: its health, research multiplier, panel figures,
    /// efficiency, power and rotation, and a battery's grid flows. Its site and research upgrade are looked up once for its own reads (nothing here
    /// changes either); the power town is the first pass's while the site resolves to the same one.
    /// </summary>
    void PowerState(World world, int index, bool recheckSite)
    {
        var entry = _powerPass[index];
        var m = entry.Machine;
        bool townWork = IsTownWork(m.Site);
        if (recheckSite) _powerSamples[index] = default;
        else if (StateUnchanged(world, entry, index, townWork)) return;

        var site = recheckSite ? Site(world, m) : entry.Site;
        bool built = site is { Complete: true };
        int powerTown = !recheckSite || ReferenceEquals(site, entry.Site) ? entry.Town : PowerTownOf(world, m, site);
        var upgrade = UpgradeOf(world, m, site);
        float rated = Rated(m, upgrade);
        m.Health = site is { Target: > 0 } s ? Math.Clamp(s.Progress / s.Target, 0, 1) : 1;
        m.ProductionMult = upgrade.ProductionMult;
        if (m.Data.IsGenerator || m.Data.IsBattery) PanelPower(world, m, site, upgrade);
        m.Efficiency = built ? Efficiency(world, m) : 0;
        m.HasPower = built && (townWork ? TownHasPower(world, m, rated) : HasPower(m, rated, powerTown));
        m.NoTown = built && !townWork && powerTown == NoPowerTown;
        m.Rotation = !built ? 0 : m.Data.IsGenerator ? (m.PowerOn ? Output(world, m, site, rated) * 0.01f : 0) : m.Efficiency;
        if (m.Data.IsBattery) GridFlows(world, m, site, built && !townWork, powerTown);
    }

    /// <summary>
    /// A battery's word of its grid's flows (<c>FUN_140300b40</c>: its town grid's, not its own): a town layout's bank its house's town, else the
    /// power town <paramref name="powerTown"/> of a built player battery (<paramref name="onTown"/>) or the one its site resolves to.
    /// </summary>
    void GridFlows(World world, Machine m, BuildSite? site, bool onTown, int powerTown)
    {
        TownPower grid = default;
        int gridKey = TownBatteryGrid(m) ?? (onTown ? powerTown : site is not null ? PowerTown(world, site) : NoPowerTown);
        m.OnGrid = site is not null && _townPower.TryGetValue(gridKey, out grid);
        m.GridCharging = grid.Charging > 0;
        m.GridDraining = grid.Draining > 0;
    }

    /// <summary>
    /// Works out again, after commands applied between ticks (a paused game), what the original's panels read live and each tick keeps here: a
    /// furnace's metal (<see cref="KeepMetal"/>) and a generator's or battery's power figures (<see cref="PanelPower(World, Machine)"/>).
    /// </summary>
    internal void RefreshPanels(World world)
    {
        foreach (var m in world.Machines.All)
        {
            if (m.Data.IsFurnace && m.Storage is { } grid) KeepMetal(world, m, grid);
            else if (m.Data.IsGenerator || m.Data.IsBattery) PanelPower(world, m);
        }
    }

    /// <summary>
    /// What a generator's or battery's panel reads live, finished or not and on a frame or not (<c>UseableStuff::getGUIPower</c>
    /// <c>FUN_140307bf0</c>): the rated output, a generator's output now and a battery's capacity now.
    /// </summary>
    void PanelPower(World world, Machine m)
    {
        var site = Site(world, m);
        PanelPower(world, m, site, UpgradeOf(world, m, site));
    }

    /// <summary>
    /// <see cref="PanelPower(World, Machine)"/> with the machine's site and research upgrade already looked up (<paramref name="site"/>,
    /// <paramref name="upgrade"/>).
    /// </summary>
    static void PanelPower(World world, Machine m, BuildSite? site, BuildingUpgrade upgrade)
    {
        float rated = Rated(m, upgrade);
        m.Rated = rated;
        m.OutputNow = m.Data.IsGenerator ? Output(world, m, site, rated) : 0;
        if (m.Data.IsBattery) m.Store = Capacity(m, upgrade);
    }

    /// <summary>
    /// The generation of the town whose frame runs now (<paramref name="grid"/>) when it is a town of the level data, which a
    /// player machine resolved to (<see cref="PowerTown"/>, a negative key) or a battery bank of its buildings' layouts joins
    /// (<see cref="TownBatteryGrid"/>) (<b>Verified</b>, <c>FUN_1402973f0</c> registers a building with its power town whatever its owner, a layout
    /// object with its house's, so an NPC town's frame has the output of the generators placed in it and in its houses). NPC generators ignore
    /// empty fuel inputs, but use their saved switch and construction fraction; wind also uses its rotor's wind share, nothing below 1. The NPC
    /// town's own machine-class buildings are consumers of the same frame (<see cref="NpcDraws"/>); with no running generator the player's machine
    /// gets 0. A player town's frame gets the town-less buildings nearest to it.
    /// </summary>
    void NpcGeneration(World world, PowerGrid grid)
    {
        float previous = grid.Generation;
        var draws = new PseudoDrawWriter(grid.Draws);
        if (grid.Town > 0)
        {
            grid.Generation = 0;
            AddTownlessDraws(world, grid.Town, ref draws);
        }
        else
        {
            int index = -grid.Town - 1;
            grid.Generation = NpcOutput(world, index);
            FillNpcDraws(world, index, ref draws);
        }

        if (draws.Finish() || grid.Generation != previous) grid.Grants.Invalidate();
    }

    /// <summary>
    /// Cached level-town site index of <paramref name="m"/> (null when not in any level town).
    /// </summary>
    int? TownSiteOf(Machine m)
    {
        int index = m.TownSiteIndex;
        if (index == int.MinValue) m.TownSiteIndex = index = TownSiteOf(m.Site) ?? -1;

        return index >= 0 ? index : null;
    }

    /// <summary>
    /// The grid of a town layout's battery bank (<see cref="PieceWork"/>): the frame of the level town its house stands in; null for any other
    /// machine.
    /// </summary>
    int? TownBatteryGrid(Machine m) => m.Data.IsBattery && IsTownWork(m.Site) && TownSiteOf(m) is { } index ? -(index + 1) : null;

    /// <summary>
    /// Appends the draws of the town-less level buildings whose nearest town is grid <paramref name="grid"/> (<see cref="TownlessGrid"/>) to
    /// <paramref name="draws"/>.
    /// </summary>
    void AddTownlessDraws(World world, int grid, ref PseudoDrawWriter draws)
    {
        if (!TownlessByGrid(world).TryGetValue(grid, out var near)) return;

        foreach (var b in near)
        {
            if (b.Destroyed) continue;

            if (Draw(world, b.RecordId, b.Position) is { } draw)
                draws.Add(b.Key, draw, TownlessGetsBattery(world, b));
        }
    }

    /// <summary>
    /// The town-less buildings by their grid (<see cref="_townlessByGrid"/>), built again when the player towns' layout or the list changes; a
    /// grid's buildings keep the list's order, so the frame's draws come in the order a scan of the whole list gives.
    /// </summary>
    Dictionary<int, List<TownlessBuilding>> TownlessByGrid(World world)
    {
        var all = world.SystemOf<PopulationSystem>()?.Data.Townless ?? [];
        if (_townlessByGrid is { } known && known.Layout == _townLayout && ReferenceEquals(known.Source, all)) return known.ByGrid;

        var byGrid = new Dictionary<int, List<TownlessBuilding>>();
        foreach (var b in all)
        {
            int grid = TownlessGrid(world, b);
            if (!byGrid.TryGetValue(grid, out var list)) byGrid[grid] = list = [];
            list.Add(b);
        }

        _townlessByGrid = (_townLayout, all, byGrid);
        return byGrid;
    }

    /// <summary>
    /// The grid of a level building no town takes: its handle is dropped on import, so its power town is the nearest non-nest town however far
    /// (<c>FUN_1409f9180</c>, <see cref="TownLookup.NearestKey"/>), a player town's included; resolved again when the player towns move.
    /// </summary>
    int TownlessGrid(World world, TownlessBuilding b) => NearestGrid(world, TownlessMark + b.Key, b.Position);

    /// <summary>
    /// The draws of the machine-class buildings placed in the level-data town of <paramref name="index"/> (<b>Observed</b>, <c>FUN_1402a1750</c>
    /// registers a level building with its power town as a consumer by the sign of its <c>power output</c>): every standing building with a
    /// functionality whose output is negative (turrets, searchlights, wells, mines, refineries); a light only outside daytime (LightBuilding slot
    /// 164). Houses and stalls have no functionality and are left out. Each is one consumer of the frame at its level-data draw, and so is each
    /// such object of a standing building's layouts (ceiling fans, lamps, stoves, benches; <see cref="TownBuilding.LayoutBuildings"/>), which
    /// joins its house's town (<c>FUN_140296940</c> climbs to the root object); an interior's light draws all day.
    /// </summary>
    List<PseudoDraw> NpcDraws(World world, int index)
    {
        var list = new List<PseudoDraw>();
        var draws = new PseudoDrawWriter(list);
        FillNpcDraws(world, index, ref draws);
        return list;
    }

    /// <summary>
    /// Appends the draws of level-data town <paramref name="index"/> to <paramref name="draws"/>.
    /// </summary>
    void FillNpcDraws(World world, int index, ref PseudoDrawWriter draws)
    {
        if (SiteAt(world, index) is not { } site) return;

        // Only the buildings whose record or layout objects can draw: the rest of the list adds nothing.
        foreach (var (b, own, pieces) in LevelParts.Draws(site))
        {
            if (b.Destroyed) continue;

            if (own && Draw(world, b.BuildingId, b.Position) is { } draw)
                draws.Add(b.Key, draw, LevelGetsBattery(world, site, b));
            if (pieces.Length == 0 || world.Fixtures.IsDestroyed(b)) continue;   // a ruin holds no layout objects (FUN_140557280)

            foreach (var item in pieces)
            {
                if (Draw(world, item.RecordId, item.Outdoors ? item.Position : null) is { } drawn)
                    draws.Add(item.Id, drawn, PieceGetsBattery(world, b, item));
            }
        }

        AddTownlessDraws(world, -(index + 1), ref draws);
    }

    /// <summary>
    /// The town site of index <paramref name="index"/> in <see cref="PopulationData.Sites"/>, using direct indexing when aligned; null if absent.
    /// </summary>
    static TownSite? SiteAt(World world, int index)
    {
        if (world.SystemOf<PopulationSystem>()?.Data.Sites is not { } sites) return null;
        if ((uint)index < (uint)sites.Count && sites[index].Index == index) return sites[index];

        return SiteOf(sites, index);
    }

    /// <summary>
    /// A level building's <c>gets battery</c> (+0x3b4): the UseableStuff constructor (<c>FUN_1402a0900</c>) sets it, and only a building of a saved
    /// zone or of the player's loads it from its state, where a missing key is false (<c>FUN_1402a1750</c>, the guard of "NPC generator state").
    /// </summary>
    static bool LevelGetsBattery(World world, TownSite site, TownBuilding b)
    {
        var saved = world.Fixtures.Saved?.GetValueOrDefault(b.Key);
        if (!world.SavedZones.Contains(b.Zone) && !PlayerGeneratorOwner(world, site, b, saved)) return true;

        return saved is not null ? saved.Bools.GetValueOrDefault("gets battery") : b.LevelState?.GetBool("gets battery") ?? true;
    }

    /// <summary>
    /// A layout object's <c>gets battery</c>, as <see cref="LevelGetsBattery"/> reads it: its own entry's in the save
    /// (<see cref="Saving.SavedPieces"/>), else the constructor's (an interior made again from its layout has no state).
    /// </summary>
    static bool PieceGetsBattery(World world, TownBuilding house, TownLayoutBuilding piece) =>
        SavedPieceState(world, house, piece) is not { } saved || saved.Bools.GetValueOrDefault("gets battery");

    /// <summary>
    /// The saved GAMESTATE_BUILDING of a layout object whose zone loads it (<see cref="Saving.SavedPiece.Fresh"/>); null for none, and for the
    /// objects of a house a town override furnished anew (<see cref="Locks.FixtureRegistry.IsRebuilt"/>: the save's are the old ones').
    /// </summary>
    static Meitou.Data.Fcs.FcsRecord? SavedPieceState(World world, TownBuilding house, TownLayoutBuilding piece)
    {
        // The layout belongs to this house. Reading piece.House would slice a fresh key from its id for every consumer.
        if (world.Fixtures.IsRebuilt(house.Key)) return null;

        return world.Fixtures.SavedPieces?.Of(piece) is { Fresh: false, State: { } state } ? state : null;
    }

    /// <summary>
    /// A town-less building's <c>gets battery</c>, as <see cref="LevelGetsBattery"/> reads it; with no town, the owner is its saved owner alone.
    /// </summary>
    static bool TownlessGetsBattery(World world, TownlessBuilding b)
    {
        var saved = world.Fixtures.Saved?.GetValueOrDefault(b.Key);
        bool player = saved?.Strings.GetValueOrDefault("owner faction ID") is { Length: > 0 } id
            && world.SystemOf<PopulationSystem>()?.Data.FactionIndex(id) is >= 0 and var faction && world.Players.IsHuman(faction);
        if (!world.SavedZones.Contains(b.Zone) && !player) return true;

        return saved is not null ? saved.Bools.GetValueOrDefault("gets battery") : b.LevelState?.GetBool("gets battery") ?? true;
    }

    /// <summary>
    /// The draw of a level building or layout object of BUILDING <paramref name="record"/> on its frame: its <c>power output</c>'s size when it
    /// has a functionality and draws, 0 for a light by day (LightBuilding slot 164) standing <paramref name="outdoors"/> at that point, unless a code
    /// mod closes it in (<see cref="Weather.Shelter.Enclosed"/>); null when it draws nothing.
    /// </summary>
    float? Draw(World world, string record, Vector3? outdoors)
    {
        if (Data(record) is not { IsConsumer: true, Function: >= 0 } data) return null;

        bool unlit = data.IsLight && world.Daytime && outdoors is { } at && !world.Shelters.Encloses(world, at);
        return unlit ? 0 : MathF.Abs(data.PowerOutput);
    }

    /// <summary>
    /// The mark before a town-less building's key among <see cref="_powerTowns"/>, apart from the sites' ids.
    /// </summary>
    const string TownlessMark = "townless:";

    /// <summary>
    /// The power of the level building <paramref name="key"/> when it draws power (<see cref="NpcDraws"/>, a light only outside daytime): its draw and
    /// what its frame grants it, the frame's supply shared out over its town draws and the player's machines of that frame this tick as
    /// <see cref="ShareOut"/> does, in ascending demand: an NPC town's generators (<see cref="NpcOutput"/>), or for a town-less building nearest to a
    /// player town that town's generators of the last tick (batteries left out). Null for any other instance; read only.
    /// </summary>
    public LevelPowerView? LevelPowerOf(World world, string? key)
    {
        if (key is null || LevelObject(world, key) is not { } found) return null;

        var (grid, record, outdoors) = found;
        if (Draw(world, record, outdoors) is not { } demand) return null;
        if (demand <= 0) return new LevelPowerView(key, 0, 0);
        if (grid == NoPowerTown) return new LevelPowerView(key, demand, 0);

        return new LevelPowerView(key, demand, Recorded(key, grid, demand) ?? UnsharedGrant(world, grid, demand));
    }

    /// <summary>
    /// The machine the panel shows for the level building or layout object <paramref name="key"/> when it is a town's turret, generator, battery bank,
    /// research bench or crafting bench: the original makes every town building and layout object as its class at load and draws their Workers, Efficiency and power
    /// lines with no owner test (docs/game/ui-screens.md "Who shows it"), but here such a building gets its machine only when a worker or the
    /// player's order comes (<see cref="IsTownMachine"/>). <see cref="LevelMachine"/>, a machine that never joins the world; once its own machine is
    /// made, that one's operators, inputs and state with the level machine's power and wind, since the power step leaves a town's own machine out
    /// of the frames and the town's output counts its generators (<see cref="NpcOutput"/>). Null for any other key. Read only; runs once per publish
    /// while such a building is selected.
    /// </summary>
    public MachineSnapshot? TownMachineOf(World world, string? key)
    {
        if (key is null || LevelPiece(world, key) is not { } found || PanelData(found.Record) is not { } data) return null;
        if (world.SystemOf<PopulationSystem>()?.Data.Sites is not { } sites || SiteOf(sites, found.Town) is not { } town) return null;

        // A layout's battery bank runs on its town's frame as its own machine (TownBatteryGrid), so that one shows as it is.
        var own = world.Machines.Find(TownWorkPrefix + key);
        if (own is { Data.IsBattery: true }) return MachineSnapshot.Of(own, Items);

        var level = MachineSnapshot.Of(LevelMachine(world, key, town, found, data), Items);
        if (own is null) return level;

        var mine = MachineSnapshot.Of(own, Items);
        return mine with
        {
            Power = level.Power is { } power && mine.Power is { } fuel ? power with { Fueled = fuel.Fueled } : level.Power,
            Wind = level.Wind,
            Efficiency = mine.Efficiency is { } e && level.Efficiency is { } l ? e with { Health = l.Health, Power = l.Power } : mine.Efficiency,
        };
    }

    /// <summary>
    /// The machine data of <paramref name="record"/> when its class draws the production panel's lines with no owner test and a town's may have no
    /// machine until a worker comes or its town registers: a turret, generator, battery bank, research bench or crafting bench; null for any other.
    /// </summary>
    MachineData? PanelData(string record) => Data(record) is { } data
        && (data.IsGenerator || data.IsBattery || data.IsResearch || data.IsCrafting || data.Function == ObjectRanges.TurretFunction) ? data : null;

    /// <summary>
    /// The standing level building of a town or object of its layout named by <paramref name="key"/> (as <see cref="LevelObject"/> reads it), with
    /// its town's index and record; null for any other.
    /// </summary>
    (int Town, TownBuilding Building, TownLayoutBuilding? Piece, string Record)? LevelPiece(World world, string key)
    {
        int end = key.IndexOf('/');
        if (LevelBuilding(world, end > 0 ? key[..end] : key) is not { Building.Destroyed: false } found) return null;
        if (end <= 0) return (found.Town, found.Building, null, found.Building.BuildingId);

        // A ruin holds no layout objects (FUN_140557280).
        if (world.Fixtures.IsDestroyed(found.Building)) return null;

        foreach (var piece in found.Building.LayoutBuildings)
            if (piece.Id == key) return (found.Town, found.Building, piece, piece.RecordId);
        return null;
    }

    /// <summary>
    /// The town site of index <paramref name="index"/>, or null.
    /// </summary>
    static TownSite? SiteOf(IReadOnlyList<TownSite> sites, int index)
    {
        foreach (var site in sites)
            if (site.Index == index) return site;
        return null;
    }

    /// <summary>
    /// The machine of <paramref name="key"/>'s building as its panel reads it, made once and kept while the same building stays selected: no
    /// operators, complete, its inputs and production state from the save as a town machine takes them (<see cref="RestoreTownMachine"/>); a
    /// generator switched and built as its save or level state has it with the output, wind and load the town's frame counts
    /// (<see cref="NpcOutput"/>, which ignores an empty tank), a consumer granted what the frame gives it (<see cref="LevelPowerOf"/>). It never
    /// joins the world, so nothing simulated, hashed or saved changes.
    /// </summary>
    Machine LevelMachine(World world, string key, TownSite town, (int Town, TownBuilding Building, TownLayoutBuilding? Piece, string Record) found,
        MachineData data)
    {
        var at = found.Piece?.Position ?? found.Building.Position;
        if (_levelMachine is not { } kept || kept.Key != key || kept.Machine.Data != data || kept.Machine.Position != at)
        {
            var site = new BuildSite { Id = TownWorkPrefix + key, Record = found.Record, Position = at, Materials = [], Complete = true };
            var made = Create(world, site)!;
            if (found.Piece is not { } piece) RestoreTownMachine?.Invoke(found.Building, made);
            else if (!_piecesDestroyed.Contains(piece.Id)) RestorePieceMachine?.Invoke(piece, made);
            _levelMachine = kept = (key, made);
        }

        var m = kept.Machine;
        if (data.IsGenerator)
        {
            LevelGenerator(world, m, town, found.Building, found.Piece);
        }
        else if (data.IsBattery)
        {
            // A battery bank whose town has not registered yet: its saved charge over its capacity now, on no frame.
            PanelPower(world, m);
        }
        else
        {
            var power = LevelPowerOf(world, key);
            (m.Demand, m.Granted, m.Power) = power is { Demand: > 0 } p ? (p.Demand, p.Granted, p.Granted / p.Demand) : (0, 0, 1);
        }

        return m;
    }

    /// <summary>
    /// A level generator's machine as <see cref="LevelMachine"/> shows it: its switch and construction fraction, its wind, its output
    /// (<see cref="Generated"/>, as <see cref="NpcOutput"/> adds it) and its load (<see cref="Machine.Usage"/>, the formula of the frame's
    /// <c>GeneratorBuilding::vfunc_167</c>) from the town's last frame when one ran, else from the town's generators and draws now.
    /// </summary>
    void LevelGenerator(World world, Machine m, TownSite town, TownBuilding b, TownLayoutBuilding? piece)
    {
        (m.PowerOn, m.Health) = piece is null ? NpcGeneratorState(world, town, b) : PieceGeneratorState(world, b, piece);
        if (m.Data.IsWind)
        {
            m.WindSpeed = WindSpeedAt(world, m.Position) ?? 0;
            (m.Wind, m.WindRated) = (piece is null ? NpcWind(world, b) : PieceWind(world, piece), m.Data.PowerOutput);
        }

        m.Demand = Generated(m.Data, m.PowerOn ? m.Health : 0, m.Wind);
        (m.Rated, m.OutputNow) = (m.Data.PowerOutput, m.Demand);
        int grid = -(town.Index + 1);
        var (generated, load) = _townPower.TryGetValue(grid, out var frame)
            ? (frame.Generated, frame.Charging + frame.Demand)
            : (NpcOutput(world, town.Index), NpcDraws(world, town.Index).Sum(d => d.Demand));
        float rated = m.Data.PowerOutput;
        m.Usage = generated > 0 && rated > 0 ? MathF.Min(1, m.Demand / rated * load / generated) : 0;
    }

    /// <summary>
    /// What the last tick's frame of <paramref name="grid"/> granted the pseudo consumer <paramref name="key"/>, batteries included (<see cref="Share"/>),
    /// else one of its draw on that frame; null when the grid holds no player machine (no frame ran).
    /// </summary>
    float? Recorded(string key, int grid, float demand)
    {
        if (_pseudoGrants.TryGetValue(key, out var own) && own.Grid == grid) return own.Granted;

        return _pseudoByDemand.TryGetValue((grid, demand), out float alike) ? alike : null;
    }

    /// <summary>
    /// The grant of a draw of <paramref name="demand"/> on a frame that has not run (no machine is on it: no player machine and no battery bank of
    /// its houses' layouts, which join it, <see cref="TownBatteryGrid"/>): an NPC town's generators over its town draws (<see cref="GrantOf"/>);
    /// 0 on a player town's, which then has no generator either.
    /// </summary>
    float UnsharedGrant(World world, int grid, float demand) =>
        grid < 0 ? GrantOf(demand, NpcOutput(world, -grid - 1), [.. NpcDraws(world, -grid - 1).Select(d => d.Demand)], []) : 0;

    /// <summary>
    /// The standing level object of <paramref name="key"/> with its grid (a level town's <c>-(index + 1)</c>, a town-less building's
    /// <see cref="TownlessGrid"/>), its record and, outdoors, where it stands; null for any other. It is a level building, a town-less one, an
    /// object of a house's layout (<see cref="TownLayoutBuilding.Id"/>: the house's key and "/") or a house's bed or seat spot (the house's key and
    /// "@", <see cref="LevelSpot"/>).
    /// </summary>
    (int Grid, string Record, Vector3? Outdoors)? LevelObject(World world, string key)
    {
        if (LevelBuilding(world, key) is { } found)
            return found.Building.Destroyed ? null : (-(found.Town + 1), found.Building.BuildingId, found.Building.Position);

        if (world.SystemOf<PopulationSystem>()?.Data.Townless.FirstOrDefault(b => b.Key == key) is { Destroyed: false } townless)
            return (TownlessGrid(world, townless), townless.RecordId, townless.Position);

        if (key.IndexOfAny(['/', '@']) is not (> 0 and var end)) return null;
        if (LevelBuilding(world, key[..end]) is not { Building.Destroyed: false } house) return null;

        int grid = -(house.Town + 1);
        if (key[end] == '@')
            return LevelSpot(world, key, house.Building) is { } spot ? (grid, spot.Record, spot.Outdoors ? house.Building.Position : null) : null;

        var item = house.Building.LayoutBuildings.FirstOrDefault(i => i.Id == key);
        return item is null ? null : (grid, item.RecordId, item.Outdoors ? item.Position : null);
    }

    /// <summary>
    /// The record of a house's bed or seat spot <paramref name="key"/> and whether it stands outdoors: a spot of the house's interior layout is
    /// indoors, the building's own when it stands alone (a bed or throne with no interior) outdoors; null for no such spot.
    /// </summary>
    static (string Record, bool Outdoors)? LevelSpot(World world, string key, TownBuilding house)
    {
        string? record = world.Fixtures.Find(key)?.RecordId is { Length: > 0 } bed ? bed : world.Fixtures.FindSeat(key)?.Record;
        return record is null ? null : (record, !house.HasInterior);
    }

    /// <summary>
    /// The level building of <paramref name="key"/> with its town's index; null when no town holds one.
    /// </summary>
    (int Town, TownBuilding Building)? LevelBuilding(World world, string key)
    {
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return null;

        if (_levelBuildings is not { } known || known.Data != data)
        {
            var byKey = new Dictionary<string, (int, TownBuilding)>(StringComparer.Ordinal);
            foreach (var site in data.Sites)
                foreach (var b in site.Buildings) byKey.TryAdd(b.Key, (site.Index, b));

            _levelBuildings = known = (data, byKey);
        }

        return known.ByKey.TryGetValue(key, out var found) ? found : null;
    }

    /// <summary>
    /// What a draw of <paramref name="demand"/> among the town's <paramref name="npc"/> draws gets of <paramref name="supply"/>, the player's
    /// <paramref name="machines"/> of the frame drawing too: in ascending demand each takes at most an equal share of what is left, a town draw
    /// before a machine of equal demand.
    /// </summary>
    static float GrantOf(float demand, float supply, List<float> npc, List<float> machines)
    {
        var all = npc.Select(d => (Demand: d, Machine: false)).Concat(machines.Select(d => (Demand: d, Machine: true)))
            .OrderBy(d => d.Demand)
            .ThenBy(d => d.Machine)
            .ToList();
        int left = all.Count;
        foreach (var (draw, machine) in all)
        {
            float give = MathF.Min(supply / Math.Max(1, left--), draw);
            if (!machine && draw == demand) return give;

            supply -= give;
        }

        return 0;
    }

    /// <summary>
    /// What the generators placed in the level-data town of <paramref name="index"/> give now (<see cref="NpcGeneration"/>): its standing buildings
    /// that are generators and the generators of their layouts (a Power Station shack's Small Generators, which join their house's town as its
    /// battery banks do, <c>FUN_1402973f0</c>).
    /// </summary>
    float NpcOutput(World world, int index)
    {
        if (SiteAt(world, index) is not { } site) return 0;

        // Only the buildings whose record or layout objects generate: the rest of the list adds nothing.
        float total = 0;
        foreach (var (b, own, pieces) in LevelParts.Generators(site))
        {
            if (b.Destroyed) continue;

            if (own && Data(b.BuildingId) is { } data)
                total += Generated(data, NpcGeneratorHealth(world, site, b), data.IsWind ? NpcWind(world, b) : 0);

            total += LayoutOutput(world, b, pieces);
        }

        return total;
    }

    /// <summary>
    /// What the generators among a standing building's layout objects (<paramref name="pieces"/>) give now; none for a ruin, which holds no layout
    /// objects (<c>FUN_140557280</c>).
    /// </summary>
    float LayoutOutput(World world, TownBuilding b, TownLayoutBuilding[] pieces)
    {
        if (pieces.Length == 0 || world.Fixtures.IsDestroyed(b)) return 0;

        float total = 0;
        foreach (var piece in pieces)
        {
            var data = Data(piece.RecordId)!;
            total += Generated(data, PieceGeneratorHealth(world, b, piece), data.IsWind ? PieceWind(world, piece) : 0);
        }

        return total;
    }

    /// <summary>
    /// An NPC generator's output at its switched construction fraction <paramref name="health"/>: <c>power output</c> times it, a wind generator's
    /// times its <paramref name="wind"/> share and nothing below 1 (<c>FUN_140297760</c>, <c>FUN_140297810</c>).
    /// </summary>
    static float Generated(MachineData data, float health, float wind)
    {
        float output = health * data.PowerOutput;
        if (data.IsWind) output *= wind;
        return !data.IsWind || output >= 1 ? output : 0;
    }

    /// <summary>
    /// A level generator's switched construction fraction. Fresh/reset zones complete and switch on NPC buildings; player ownership bypasses
    /// that reset guard. Otherwise the save's whole state replaces the level state (FUN_1402a1750, FUN_140552b70; "NPC generator state").
    /// </summary>
    float NpcGeneratorHealth(World world, TownSite town, TownBuilding b) => Switched(NpcGeneratorState(world, town, b));

    /// <summary>
    /// A level generator's switch and construction fraction, as <see cref="NpcGeneratorHealth"/> reads them.
    /// </summary>
    (bool On, float Fraction) NpcGeneratorState(World world, TownSite town, TownBuilding b)
    {
        var saved = world.Fixtures.Saved?.GetValueOrDefault(b.Key);
        if (!world.SavedZones.Contains(b.Zone) && !PlayerGeneratorOwner(world, town, b, saved)) return (true, 1);

        return SwitchedState(b.BuildingId, saved, b.LevelState);
    }

    /// <summary>
    /// A layout generator's switched construction fraction, as <see cref="NpcGeneratorHealth"/> reads a level one's: from its own entry in the save
    /// (<see cref="SavedPieceState"/>; an entry is only in a zone file that loads, so the guard holds); with no entry (a fresh zone, or an interior
    /// made again from its layout) complete and switched on (<c>FUN_140562340</c>).
    /// </summary>
    float PieceGeneratorHealth(World world, TownBuilding house, TownLayoutBuilding piece) => Switched(PieceGeneratorState(world, house, piece));

    /// <summary>
    /// A layout generator's switch and construction fraction, as <see cref="PieceGeneratorHealth"/> reads them.
    /// </summary>
    (bool On, float Fraction) PieceGeneratorState(World world, TownBuilding house, TownLayoutBuilding piece) =>
        SavedPieceState(world, house, piece) is { } saved ? SwitchedState(piece.RecordId, saved, null) : (true, 1);

    /// <summary>
    /// A switch and construction fraction as one fraction: 0 when switched off.
    /// </summary>
    static float Switched((bool On, float Fraction) state) => state.On ? state.Fraction : 0;

    /// <summary>
    /// Whether a building of <paramref name="record"/> is switched on and its construction fraction, by its state (the save's, else the level's): a
    /// missing <c>power on</c> is off and missing progress 0 once a state is read; no state at all is complete and on.
    /// </summary>
    (bool On, float Fraction) SwitchedState(string record, Meitou.Data.Fcs.FcsRecord? saved, Meitou.Data.GameRecord? level)
    {
        bool on = saved is not null ? saved.Bools.GetValueOrDefault("power on") : level?.GetBool("power on") ?? true;
        if (saved is null && level is null) return (on, 1);

        if (!_npcTargets.TryGetValue(record, out var known) || known.Version != _db.Version)
        {
            float value = _db.Find(record) is { } found ? BuildingBuildData.From(found).Target : 0;
            _npcTargets[record] = known = (_db.Version, value);
        }

        float target = known.Target;
        if (target <= 0) return (on, 1);

        float progress = saved is not null ? saved.Floats.GetValueOrDefault("construction progress") : level!.GetFloat("construction progress");
        return (on, Math.Clamp(progress / target, 0, 1));
    }

    /// <summary>
    /// Whether the player owns it: by the saved owner when it resolves, otherwise by the level owner (player override, the residents' faction or the
    /// town's).
    /// </summary>
    static bool PlayerGeneratorOwner(World world, TownSite town, TownBuilding b, Meitou.Data.Fcs.FcsRecord? saved)
    {
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return false;

        int townFaction = data.FactionIndex(town.Town.Faction ?? "");
        int owner = data.LevelOwnerOf(b, townFaction);
        if (saved?.Strings.GetValueOrDefault("owner faction ID") is { Length: > 0 } id && data.FactionIndex(id) is >= 0 and var faction)
            owner = faction;

        return world.Players.IsHuman(owner);
    }

    /// <summary>
    /// The wind share of the rotor this level placement spawns, at its own weather region; zero without a rotor or weather.
    /// </summary>
    float NpcWind(World world, TownBuilding b) => WindAt(world, Rotor(b.Key, b.BuildingId, b.Position), b.Position);

    /// <summary>
    /// The wind share of a layout wind generator's rotor, as <see cref="NpcWind"/>: the rotor its own placement spawns, at its weather region.
    /// </summary>
    float PieceWind(World world, TownLayoutBuilding piece) => WindAt(world, Rotor(piece.Id, piece.RecordId, piece.Position), piece.Position);

    /// <summary>
    /// A rotor's wind share at <paramref name="at"/>'s weather region; zero without a rotor or weather.
    /// </summary>
    static float WindAt(World world, (float Min, float Max)? rotor, Vector3 at) =>
        rotor is { } r && WindSpeedAt(world, at) is { } wind ? RotorSpec.WindShare(wind, r.Min, r.Max) : 0;

    /// <summary>
    /// The wind speed at <paramref name="at"/>'s weather region; null without weather and where a code mod closes the place in
    /// (<see cref="Weather.Shelter.Enclosed"/>).
    /// </summary>
    static float? WindSpeedAt(World world, Vector3 at) =>
        world.Weather?.At(at.X, at.Z) is { } here && !world.Shelters.Encloses(world, at) ? here.WindSpeed : null;

    /// <summary>
    /// The rotor of a placed wind generator of <paramref name="record"/> at <paramref name="at"/> (its placement's seed picks the parts), read once
    /// by <paramref name="key"/>.
    /// </summary>
    (float Min, float Max)? Rotor(string key, string record, Vector3 at)
    {
        if (_npcRotors.TryGetValue(key, out var known)) return known;

        var rotor = _db.Find(record) is { } found ? Meitou.Data.World.WorldObjectLayout.WindRotor(_db, found, at) : null;
        return _npcRotors[key] = rotor;
    }

    /// <summary>
    /// The longest a town waits for its next power frame, in ticks (<see cref="ShareTowns"/>; <b>engine choice</b>).
    /// </summary>
    const int PowerRoundTicks = 30;

    /// <summary>
    /// The power frames of this pass, the next towns in ascending number after the cursor (<b>Verified</b>: <c>FUN_14092d850</c> advances the cursor
    /// and calls the town's <c>vfunc 0x2b8</c> for that one town only; the original cycles over every eligible town of the world per rendered frame,
    /// so the cadence per town is an engine choice). One town a pass, and more only where there are so many that a round would take longer than
    /// <see cref="PowerRoundTicks"/>: on a server with hundreds of bases a machine just switched on waited that many ticks for its power. The other
    /// towns keep their last grants, power shares, totals and supply; the batteries of every town integrate their last grant each pass.
    /// </summary>
    void ShareTowns(World world, float dt)
    {
        _pseudoGrants.Clear();
        _pseudoByDemand.Clear();
        _dueGrids.Clear();

        int work = 0;
        for (int frames = (_framedTowns.Count + PowerRoundTicks - 1) / PowerRoundTicks; frames > 0; frames--)
        {
            _powerCursor++;
            if (_powerCursor >= _framedTowns.Count) _powerCursor = 0;

            var grid = _grids[_framedTowns[_powerCursor]];
            NpcGeneration(world, grid);
            grid.BatteryMode = _batteryMode.GetValueOrDefault(grid.Town);
            _dueGrids.Add(grid);
            work += grid.Machines.Count + grid.Draws.Count;
        }

        ShareGrids(world, work);
        foreach (var grid in _dueGrids)
        {
            _townSupply[grid.Town] = grid.Supply;
            _batteryMode[grid.Town] = grid.BatteryMode;
            _townPower[grid.Town] = grid.Power;
            RecordPseudoGrants(grid.Town, grid.Draws);
        }

        foreach (var grid in _batteryGrids) ChargeBatteries(world, grid, dt);
    }

    /// <summary>
    /// Each machine belongs to one grid. A site lookup can populate shared caches if the grid is stale or a rock is still resolving.
    /// Keep such passes serial, along with batches too small to pay for waking the workers.
    /// </summary>
    void ShareGrids(World world, int work)
    {
        if (world.Settings.Threads <= 1 || _dueGrids.Count < 2 || work < PowerStateBlockSize * 2 || !GridSitesReady(world))
        {
            foreach (var grid in _dueGrids) Share(world, grid);
            return;
        }

        _powerStateWorld = world;
        try
        {
            world.ParallelFor(_dueGrids.Count, _shareGridJob ??= ShareGrid);
        }
        finally
        {
            _powerStateWorld = null;
        }
    }

    /// <summary>
    /// Whether every machine that will read its site already has it cached. A pending rock elsewhere need not block these towns.
    /// </summary>
    bool GridSitesReady(World world)
    {
        if (_gridStamp.Sites == SiteStamp(world) && _unresolved.Count == 0) return true;

        foreach (var grid in _dueGrids)
        {
            foreach (var machine in grid.Machines)
                if (CurrentSite(world, machine) is null) return false;
        }

        return true;
    }

    /// <summary>
    /// Shares power among the machines and level draws of a single town.
    /// </summary>
    void ShareGrid(int job) => Share(_powerStateWorld!, _dueGrids[job]);

    /// <summary>
    /// The ascending cursor order and the list of towns that have lost their frame can change only when grid membership changes.
    /// </summary>
    void IndexGrids()
    {
        _framedTowns.Clear();
        foreach (var (town, grid) in _grids)
            if (grid.Machines.Count > 0) _framedTowns.Add(town);

        _framedTowns.Sort();
        _batteryGrids.Clear();
        foreach (int town in _framedTowns)
        {
            var grid = _grids[town];
            if (grid.Batteries.Count > 0)
            {
                _batteryGrids.Add(grid);
                continue;
            }

            // Losing the last battery clears its totals before the next power frame is due.
            if (_townPower.TryGetValue(town, out var power)) _townPower[town] = power with { Charge = 0, Capacity = 0 };
        }

        DropUnframed(_grids);
        DropUnframed(_townPower);

        // A town whose frame has gone reads its generators again (TownHasPower), not the supply of its last frame.
        DropUnframed(_townSupply);
    }

    /// <summary>
    /// Removes the towns that have no frame this tick (not in <see cref="_framedTowns"/>) from <paramref name="byTown"/>, in its key order.
    /// </summary>
    void DropUnframed<T>(Dictionary<int, T> byTown)
    {
        _goneTowns.Clear();
        foreach (int town in byTown.Keys)
            if (_framedTowns.BinarySearch(town) < 0) _goneTowns.Add(town);

        foreach (int town in _goneTowns) byTown.Remove(town);
    }

    /// <summary>
    /// The store of each battery moves by flow / rate x dt seconds, between 0 and the capacity (<c>FarmBuilding::vfunc_27</c> on batteries); the
    /// town's charge totals follow.
    /// </summary>
    void ChargeBatteries(World world, PowerGrid grid, float dt)
    {
        var bank = grid.Bank;
        bank.Update(world, this, grid.Batteries, dt);

        // A newly published frame starts with zero totals even when every battery kept its charge.
        if (_townPower.TryGetValue(grid.Town, out var power))
            _townPower[grid.Town] = power with { Charge = bank.Charge, Capacity = bank.Capacity };
    }

    /// <summary>
    /// A wind generator's share of its output (<c>PhysicsCollection::getWindRotationPower</c>, <b>Verified</b>): its first ROTATION_WIND_SPEED
    /// part's <see cref="RotorSpec.WindShare"/> of the wind speed of the weather region at the site; 0 without such a part or without weather. The
    /// original reads it from the part's render entity, so a generator without one loaded gives nothing; here every built generator has its wind
    /// (engine choice).
    /// </summary>
    static float WindShare(World world, Machine m, BuildSite? resolved)
    {
        m.WindSpeed = resolved is { } site ? WindSpeedAt(world, site.Position) ?? 0 : 0;
        return m.WindRotor is { } rotor ? RotorSpec.WindShare(m.WindSpeed, rotor.Min, rotor.Max) : 0;
    }

    /// <summary>
    /// The efficiency a machine's sound emitter hears (<c>FarmBuilding::vfunc_108</c>, <b>Observed</b>): the share of its operators (1 when the data
    /// has no operator count) x health x the granted share of its demand (1 with no demand; for a battery, below its capacity, the share of its rate
    /// it is charging, negative while it drains) x the yield x the BUILDING's raw output rate x the research production multiplier. A wind generator
    /// hears its blade's wind share (<c>WindGeneratorBuilding::getSoundIntensity</c>, <b>Verified</b>): <see cref="Machine.Wind"/>.
    /// </summary>
    float Efficiency(World world, Machine m)
    {
        if (m.Data.IsWind) return m.Wind;
        float share = m.Data.PowerOperators > 0 ? (float)m.Operators / m.Data.PowerOperators : 1;
        return m.Active ? share * m.Health * m.PowerShare * m.Yield * m.Data.OutputRate * m.ProductionMult : 0;
    }

    /// <summary>
    /// State 93 <c>BUILDING_HAS_POWER</c> (<c>FUN_140596ab0</c>, <b>Verified</b>), a start condition of operating (87, 221) and manning a turret (146):
    /// true for a building of class (<c>+0x198</c>, slot <c>0x358</c>) below 2, a plain building (0) or a door (1, <c>DoorStuff</c>), so never
    /// for a machine (UseableStuff 2, StorageBuilding 3, ProductionBuilding 4, ResearchBuilding 5, CraftingBuilding 6, TurretBuilding 8,
    /// FurnaceBuilding 10, FarmBuilding 13: the constructors' stores, <b>Verified</b> by disassembly); else the target building's
    /// <see cref="HasPower(World, Machine, int)"/>, read from the town's supply rather than the machine's granted share, a town's machine included
    /// (<see cref="TownHasPower(World, Machine)"/>).
    /// </summary>
    bool Powered(World world, BuildSite site, Machine m) =>
        IsTownWork(site.Id) ? TownHasPower(world, m) : HasPower(world, m, PowerTown(world, site));

    /// <summary>
    /// State 93 of any machine (<see cref="Powered(World, BuildSite, Machine)"/>): a player's by its site, a town's by its level-data town; true for
    /// a machine whose site is gone.
    /// </summary>
    public bool MachinePowered(World world, Machine m)
    {
        if (IsTownWork(m.Site)) return TownHasPower(world, m);

        return world.Buildings.Find(m.Site) is not { } site || Powered(world, site, m);
    }

    /// <summary>
    /// <see cref="HasPower(World, Machine, int)"/> of a town's machine (<c>FUN_140299370</c>, <b>Verified</b>): a generator or a machine drawing
    /// nothing always; else switched on and its town's frame has generator output, the level's generators there and in its houses' layouts
    /// (<see cref="NpcOutput"/>) and any of the player's machines resolved to that town (<see cref="PowerTown"/>), or its batteries in battery
    /// mode; no town: true. A layout object's machine is its house's town's (<see cref="TownSiteOf"/>).
    /// </summary>
    bool TownHasPower(World world, Machine m) => m.Data.IsGenerator || TownHasPower(world, m, RatedOfSite(world, m));

    /// <summary>
    /// <see cref="TownHasPower(World, Machine)"/> with the machine's rated output already worked out (<paramref name="rated"/>; anything for a
    /// generator, which never reads it).
    /// </summary>
    bool TownHasPower(World world, Machine m, float rated)
    {
        if (m.Data.IsGenerator || rated == 0) return true;
        if (!m.PowerOn) return false;
        if (TownSiteOf(m) is not (>= 0 and var index)) return true;

        int town = -index - 1;
        if (_townSupply.TryGetValue(town, out var supply))
            return supply.Generators || m.GetsBattery && _batteryMode.GetValueOrDefault(town) && supply.Batteries;

        return NpcOutputNow(world, index) > 0;
    }

    /// <summary>
    /// The rated output <see cref="TownHasPower(World, Machine)"/> and <see cref="HasPower(World, Machine, int)"/> test a machine that is not a
    /// generator by (<see cref="Rated(World, Machine)"/>); they never rate a generator, so its site is not looked up.
    /// </summary>
    float RatedOfSite(World world, Machine m) => Rated(world, m, Site(world, m));

    /// <summary>
    /// <see cref="NpcOutput"/> of a town with no player machine in its frame, once a tick, on a server once in <see cref="ServerOutputTicks"/>
    /// (<see cref="_npcOutputTable"/>). Reads lock-free once populated.
    /// </summary>
    float NpcOutputNow(World world, int index)
    {
        var table = Volatile.Read(ref _npcOutputTable);
        long tick = world.Tick;
        ulong lasts = world.Settings.Server is null ? 1u : ServerOutputTicks;
        if ((uint)index < (uint)table.Ticks.Length && (ulong)(tick - Volatile.Read(ref table.Ticks[index])) < lasts)
            return Volatile.Read(ref table.Values[index]);

        lock (_npcOutputsGate)
        {
            table = _npcOutputTable;
            if ((uint)index >= (uint)table.Ticks.Length)
            {
                int needed = Math.Max(index + 1, world.SystemOf<PopulationSystem>()?.Data.Sites.Count ?? 0);
                int prevLen = table.Ticks.Length;
                var nextTicks = new long[needed];
                var nextValues = new float[needed];
                Array.Fill(nextTicks, long.MinValue, prevLen, needed - prevLen);
                if (prevLen > 0)
                {
                    Array.Copy(table.Ticks, nextTicks, prevLen);
                    Array.Copy(table.Values, nextValues, prevLen);
                }

                table = new NpcOutputTable(nextTicks, nextValues);
                Volatile.Write(ref _npcOutputTable, table);
            }
            else if ((ulong)(tick - table.Ticks[index]) < lasts)
            {
                return table.Values[index];
            }

            float output = NpcOutput(world, index);
            Volatile.Write(ref table.Values[index], output);
            Volatile.Write(ref table.Ticks[index], tick);
            return output;
        }
    }

    /// <summary>
    /// Whether a machine counts as powered for its sound emitter (<c>FUN_140299370</c>, <b>Observed</b>): a generator always (fuel and switch are not
    /// asked); a machine drawing nothing always; else it must be switched on and its town's generators give power, or its batteries do while the grid
    /// is in battery mode and the machine takes battery power.
    /// </summary>
    bool HasPower(World world, Machine m, int town) => m.Data.IsGenerator || HasPower(m, RatedOfSite(world, m), town);

    /// <summary>
    /// <see cref="HasPower(World, Machine, int)"/> with the machine's rated output already worked out, as
    /// <see cref="TownHasPower(World, Machine, float)"/>.
    /// </summary>
    bool HasPower(Machine m, float rated, int town)
    {
        if (m.Data.IsGenerator || rated == 0) return true;
        if (!m.PowerOn) return false;
        if (!_townSupply.TryGetValue(town, out var supply)) return true;
        return supply.Generators || (m.GetsBattery && _batteryMode.GetValueOrDefault(town) && supply.Batteries);
    }

    /// <summary>
    /// One town's frame (<b>Observed</b>, <c>Town::vfunc_87</c>): generator output is shared among the consumers in ascending demand, each taking at
    /// most an equal share of what is left (<c>FUN_140927350</c> sorts); when batteries were in use last tick, consumers left short that get battery
    /// power share the batteries' output. With nothing left over the batteries drain by what was drawn; with a surplus they charge from it (each at
    /// most its rate) and the grid leaves battery mode.
    /// </summary>
    void Share(World world, PowerGrid grid)
    {
        var (generated, batteries, demand) = MeasureGrid(world, grid);
        if (!grid.Grants.Changed) return;

        grid.Supply = (generated > 0, batteries > 0);

        float supply = generated;
        var order = ConsumerOrder(grid);
        int @short = ShareOut(order, ref supply);
        foreach (var draw in grid.Draws) demand += draw.Demand;

        float batteryLeft = batteries;
        if (grid.BatteryMode && @short > 0) TopUpFromBatteries(order, ref batteryLeft, @short);

        float charged = 0, drained = 0;
        grid.BatteryMode = supply <= 0;
        if (grid.BatteryMode)
        {
            drained = batteries - batteryLeft;
            foreach (var b in grid.Batteries) b.Granted = drained > 0 && batteries > 0 ? -drained * b.Demand / batteries : 0;
        }
        else charged = ChargeFromSurplus(world, grid.Batteries, supply);

        grid.Power = new(generated, demand, charged, drained, 0, 0);
        SetGridLoads(world, grid);
    }

    /// <summary>
    /// Reads the machines in registry order so each floating-point sum follows the same order on every worker.
    /// </summary>
    (float Generated, float Batteries, float Demand) MeasureGrid(World world, PowerGrid grid)
    {
        float supply = 0, batteries = 0, demandTotal = 0;
        grid.Grants.Begin(grid.Machines.Capacity, grid.BatteryMode);
        for (int i = 0; i < grid.Machines.Count; i++)
        {
            var m = grid.Machines[i];
            var input = FrameInput(world, m);
            grid.Grants.Read(i, m, input);

            if (m.Data.IsGenerator) supply += input.Demand;
            else if (m.Data.IsBattery) batteries += input.Demand;
            else demandTotal += input.Demand;
        }

        return (supply + grid.Generation, batteries, demandTotal);
    }

    /// <summary>
    /// Samples only the quantities used for distribution. A battery changing charge between zero and capacity keeps its rates.
    /// </summary>
    GridGrants.Input FrameInput(World world, Machine m)
    {
        if (m.Data.IsGenerator)
        {
            var site = Site(world, m);
            float rated = Rated(world, m, site);
            return new(Output(world, m, site, rated), rated, 0, false);
        }

        if (m.Data.IsBattery)
        {
            var upgrade = UpgradeOf(world, m);
            float rated = Rated(m, upgrade);
            float discharge = m.PowerOn && m.Charge > 0 ? m.Health * rated : 0;
            return new(discharge, ChargingRate(m, upgrade), 0, false);
        }

        // A machine switched off leaves the town's consumers (slot 99, FUN_1402973f0), a farm too, though its own demand (slot 163,
        // FUN_1400df330) does not ask the switch.
        float wanted = Wanted(world, m);
        return new(m.PowerOn ? wanted : 0, 0, wanted, m.GetsBattery);
    }

    /// <summary>
    /// The maximum grant a battery can take from this frame's surplus.
    /// </summary>
    static float ChargingRate(Machine b, BuildingUpgrade upgrade) =>
        b.PowerOn && b.Charge < Capacity(b, upgrade) ? MathF.Abs(Rated(b, upgrade)) : 0;

    /// <summary>
    /// Applies this town's grants and final load before the tick thread burns fuel.
    /// </summary>
    static void SetGridLoads(World world, PowerGrid grid)
    {
        float generated = grid.Power.Generated;
        float load = grid.Power.Charging + grid.Power.Demand;

        // Meitou: wind and other no-fuel generators cover the load first; fuel generators only burn what is left.
        // Faithful: all generators share the load in proportion to their output.
        bool generousFuel = world.FuelGeneratorsCoverLoad;
        float noFuelGenerated = 0, fuelGenerated = 0;
        if (generousFuel)
        {
            for (int i = 0; i < grid.Machines.Count; i++)
            {
                var m = grid.Machines[i];
                if (!m.Data.IsGenerator) continue;
                var input = grid.Grants.At(i);
                float rated = input.Rate;
                if (rated <= 0) continue;
                // A generator with inputs burns fuel; one without (wind, solar) does not.
                if (m.Inputs.Length > 0) fuelGenerated += m.Demand;
                else noFuelGenerated += m.Demand;
            }
        }

        float fuelLoad = generousFuel ? MathF.Max(0, load - noFuelGenerated) : load;

        for (int i = 0; i < grid.Machines.Count; i++)
        {
            var m = grid.Machines[i];
            var input = grid.Grants.At(i);
            m.Power = m.Data.IsConsumer ? Satisfaction(m, input.Wanted) : 1;
            if (m.Data.IsGenerator)
            {
                // The load (GeneratorBuilding::vfunc_167): output / rated x (charging + consumer demand) / all generators' output, at most 1.
                m.Granted = 0;
                float rated = input.Rate;

                if (generousFuel && m.Inputs.Length > 0)
                {
                    // Fuel generator: only burn what no-fuel generators cannot cover.
                    m.Usage = fuelGenerated > 0 && rated > 0
                        ? MathF.Min(1, m.Demand / rated * fuelLoad / fuelGenerated) : 0;
                }
                else
                {
                    m.Usage = generated > 0 && rated > 0
                        ? MathF.Min(1, m.Demand / rated * load / generated) : 0;
                }
            }

            grid.Grants.Remember(i, m);
        }
    }

    /// <summary>
    /// A consumer's draw (slot 163, <c>FUN_140299630</c>, <b>Verified</b>): |rated| x its operator share while it is active (slot 164), the switch
    /// not asked; a farm's whoever works it.
    /// </summary>
    float Wanted(World world, Machine m)
    {
        if (!m.Active) return 0;

        float share = m.Data.Farm is null && m.Data.PowerOperators > 0 ? (float)Users(world, m) / m.Data.PowerOperators : 1;
        return MathF.Abs(Rated(world, m)) * share;
    }

    /// <summary>
    /// The count the draw shares by (<c>+0x3e0</c>, <b>Verified</b>): a bed's occupants (the set slot 158 <c>FUN_1400f7bf0</c> tests against
    /// <c>max operators</c>), so a powered bed draws only while someone lies in it; any other machine's operators of the last tick.
    /// </summary>
    static int Users(World world, Machine m)
    {
        if (m.Data.Function is not (TownBuildings.BedFunction or TownBuildings.SkeletonBedFunction)) return m.LastOperators;

        int held = 0;
        foreach (var f in world.Fixtures.OfBuilding(m.Place))
            if (f.Kind == Locks.FixtureKind.Bed) held += Locks.FixtureRegistry.HeldCount(world.Characters, f);

        return held;
    }

    /// <summary>
    /// A consumer's power share (slot 109, <c>FUN_140296e00</c>): granted / its draw, 1 with no draw. Switching a machine off (slot 99,
    /// <c>FUN_1402973f0</c>, <b>Verified</b>) zeroes its grant and takes it off its town's frame but leaves its draw, so a switched-off machine gets
    /// 0 and an unattended one (a Well II) stops producing (#962).
    /// </summary>
    static float Satisfaction(Machine m, float wanted) => wanted > 0 ? m.Granted / wanted : 1;

    /// <summary>
    /// The frame's consumers in the order the original sorts them (<c>FUN_140927350</c>): ascending demand, a pseudo consumer before a machine of
    /// equal demand, machines of equal demand by site.
    /// </summary>
    static List<IPowerDraw> ConsumerOrder(PowerGrid grid)
    {
        var npc = grid.Draws;
        var consumers = grid.Consumers;
        consumers.Clear();
        foreach (var m in grid.Machines)
            if (!m.Data.IsGenerator && !m.Data.IsBattery) consumers.Add(m);

        consumers.Sort(static (a, b) => a.Demand != b.Demand ? a.Demand.CompareTo(b.Demand) : string.CompareOrdinal(a.Site, b.Site));
        var order = grid.Order;
        order.Clear();
        if (npc.Count == 0)
        {
            foreach (var c in consumers) order.Add(c);
            return order;
        }

        var draws = grid.SortedDraws;
        draws.Clear();
        draws.AddRange(npc);
        draws.Sort(static (a, b) => a.Demand.CompareTo(b.Demand));
        int d = 0;
        foreach (var c in consumers)
        {
            while (d < draws.Count && draws[d].Demand <= c.Demand) order.Add(draws[d++]);

            order.Add(c);
        }

        while (d < draws.Count) order.Add(draws[d++]);
        return order;
    }

    /// <summary>
    /// The water-filling of <paramref name="supply"/> over the frame's consumers in <see cref="ConsumerOrder"/>, machines and pseudo consumers
    /// alike: each takes at most an equal share of what is left. Returns how many that get battery power were left short.
    /// </summary>
    static int ShareOut(List<IPowerDraw> order, ref float supply)
    {
        int left = order.Count, @short = 0;
        foreach (var c in order)
        {
            float give = MathF.Min(supply / Math.Max(1, left--), c.Demand);
            supply -= give;
            c.Granted = give;
            if (give < c.Demand && c.GetsBattery) @short++;
        }

        return @short;
    }

    /// <summary>
    /// In battery mode the consumers left short that get battery power (<c>gets battery</c>, a pseudo consumer's too) share the batteries' output
    /// in the same order, each at most what it still lacks.
    /// </summary>
    static void TopUpFromBatteries(List<IPowerDraw> order, ref float batteryLeft, int @short)
    {
        foreach (var c in order)
        {
            if (!c.GetsBattery || c.Granted >= c.Demand) continue;

            float give = MathF.Min(c.Demand - c.Granted, batteryLeft / Math.Max(1, @short--));
            batteryLeft -= give;
            c.Granted += give;
        }
    }

    /// <summary>
    /// Keeps what the frame of <paramref name="grid"/> granted each of its pseudo consumers this tick, for their panels (<see cref="Recorded"/>).
    /// </summary>
    void RecordPseudoGrants(int grid, List<PseudoDraw> npc)
    {
        foreach (var d in npc)
        {
            _pseudoGrants[d.Key] = (grid, d.Demand, d.Granted);
            _pseudoByDemand[(grid, d.Demand)] = d.Granted;
        }
    }

    /// <summary>
    /// The surplus among the batteries (<b>Verified</b>, <c>FUN_14092cd60</c>): in grid order every battery clears its grant; one that is on and
    /// below its capacity (the engine's reading of its switch byte and of a rate that is 0 when full, <b>Observed</b>) takes min(surplus left /
    /// batteries still to come, its rate); the count falls by one for every battery, chargeable or not. Returns the total charged.
    /// </summary>
    float ChargeFromSurplus(World world, List<Machine> banks, float surplus)
    {
        int batteries = banks.Count;
        float charged = 0;
        foreach (var b in banks)
        {
            float rate = ChargingRate(b, UpgradeOf(world, b));
            float give = MathF.Min(surplus / batteries, rate);
            surplus -= give;
            charged += give;
            b.Granted = give;

            batteries--;
        }

        return charged;
    }

    /// <summary>
    /// A generator burns fuel as a producer draws inputs (<c>vfunc_183</c>): <c>rate x dt x P x option</c>, times its load.
    /// </summary>
    void BurnFuel(World world, Machine m, float dt)
    {
        float amount = m.Data.Rate * dt * _constants.ProductionSpeed * Settings.ProductionOption * m.Usage;
        if (amount <= 0) return;
        foreach (var input in m.Inputs)
        {
            float need = input.Rate * amount;
            if (need <= 0) continue;
            while (input.Level < need && input.Count > 0) TakeInput(world, m, input);
            input.Level = MathF.Max(0, input.Level - need);
        }
    }

    /// <summary>
    /// The factor a machine's work is scaled by: its health, its power share (slot 109, which slot 150 <c>FUN_140298700</c> reads virtually) and its
    /// research production multiplier. A rain collector's slot 109 (<c>FUN_140298470</c>, <b>Verified</b>) is that times the rain strength, so it
    /// collects nothing while it does not rain.
    /// </summary>
    float WorkFactor(World world, Machine m) => m.Health * m.Power * UpgradeOf(world, m).ProductionMult
        * (m.Data.Function == MachineData.RainCollectorFunction ? m.Rain : 1);
}
