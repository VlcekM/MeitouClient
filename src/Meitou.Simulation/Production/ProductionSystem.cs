using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Production;

/// <summary>
/// The numbers of <see cref="ProductionSystem"/>; the engine choices say so (docs/simulation.md "Production").
/// </summary>
public sealed class ProductionSettings
{
    /// <summary>
    /// The <i>Production speed</i> option (multiplies production work); its default is Unknown, 1 is neutral.
    /// </summary>
    public float ProductionOption { get; init; } = 1;
    /// <summary>
    /// The <i>Research speed</i> option (divides research hours); its default is Unknown, 1 is neutral.
    /// </summary>
    public float ResearchOption { get; init; } = 1;
    /// <summary>
    /// The footprint radius of a BUILDING record (the host knows it); null: 0.
    /// </summary>
    public Func<string, float>? Footprint { get; init; }
    /// <summary>
    /// The X/Z gap from a point to a site's footprint hull, 0 inside; null, or a null answer: the gap to its position (<see cref="SiteReach"/>).
    /// </summary>
    public Func<BuildSite, Vector2, float?>? EdgeGap { get; init; }
    /// <summary>
    /// A character gives or takes items from within this far (X/Z) of a building's footprint when the move is flagged (<see cref="Near"/>), else
    /// "Out of trading range." (the original: the building's bounds radius + 40 from its position for an item out of it, 60 for one out of a
    /// character's inventory, docs/game/economy.md "Trading range"; engine choice: 40 from the footprint both ways, or 60 from the position,
    /// <see cref="ContainerAccess.TradingRange"/>).
    /// </summary>
    public float TransferReach { get; init; } = 40;
    /// <summary>
    /// Operators empty a full output into storages and fill empty inputs from them (docs/simulation.md "Production"; engine option: the original's
    /// wording "put any excess materials ... into storage" is the Ditch items squad AI option's, <see cref="SquadAi.Ditch"/>).
    /// </summary>
    public bool AutoHaul { get; init; } = true;
    /// <summary>
    /// Farms, automatic machines and generators work in unloaded zones too (Meitou default); false: they stop there and farms catch up when their
    /// zone loads again, as the game does (docs/game/buildings-production.md "Unloaded zones").
    /// </summary>
    public bool UnloadedProduction { get; init; } = true;
}

/// <summary>
/// Production, farming and research of the player's complete buildings (docs/simulation.md "Production"; the original's rules in
/// docs/game/buildings-production.md "Production", "Farming", "Research").
/// <list type="bullet">
/// <item><b>Machines</b> (<see cref="World.Machines"/>): one per complete player building that works or stores, made when the site completes, dropped
/// (its items on the ground) with it.</item>
/// <item><b>Operators</b>: <see cref="OperateOrder"/> sets <see cref="CharacterTask.Operate"/>; <c>Schedule</c> walks the character there,
/// <c>SlowWorld</c> applies its work each tick with the skill factor <c>lerp(stat/100, 0.5, 1.4)</c> and the operating XP.</item>
/// <item><b>Farms</b> grow every tick, whether anyone is there; operators harvest ripe crops and clear dead ones. <b>Research</b> benches feed the
/// first queued research with the 0.6 falloff.</item>
/// </list>
/// Placed after construction and before combat; everything here is serial and reads only the world's state and the command order.
/// </summary>
public sealed partial class ProductionSystem : ITickSystem, ITaskOwner, ITaskHandler, IOrderOwner, IDecisionOwner, IGoalSource
{
    #region State and wiring

    /// <summary>
    /// The game data: the machines' and research records.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// The game's constants.
    /// </summary>
    readonly GameConstants _constants;

    /// <summary>
    /// Makes the items a machine puts out.
    /// </summary>
    readonly ItemFactory _items;

    /// <summary>
    /// The XP operating and training gain.
    /// </summary>
    readonly XpService _xp;

    /// <summary>
    /// The ground's resources, for the mines and prospecting.
    /// </summary>
    readonly ResourceField _resources;

    /// <summary>
    /// The world's resource nodes (null: none).
    /// </summary>
    readonly IResourceNodes? _nodes;

    /// <summary>
    /// The machine facts of each record, by record id (null: not a machine); derived from the data. Concurrent: the think phase's power checks fill
    /// it from every worker (<see cref="MachinePowered"/>).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, MachineData?> _machineData = new(StringComparer.Ordinal);

    /// <summary>
    /// Cached Kenshi weapon grade tier (<c>0..5</c>) by <c>MATERIAL_SPECS_WEAPON</c> string ID, built lazily from <c>PLAYER_WEAPONS</c> and
    /// manufacturer model lists.
    /// </summary>
    Dictionary<string, int>? _weaponModelGrades;

    /// <summary>
    /// Cached representative <c>WEAPON</c> record ID used to render weapon grade model preview icons in the tech tree.
    /// </summary>
    string? _sampleWeaponId;

    /// <summary>
    /// Some character may still hold a machine that is gone.
    /// </summary>
    bool _sweep;

    /// <summary>
    /// Whether <see cref="WarmForPlay"/> has already pre-populated building, town-index and power caches behind the loading screen.
    /// </summary>
    bool _warmedForPlay;

    /// <summary>
    /// A production system on the game data (the resource nodes, when given, for the mines).
    /// </summary>
    public ProductionSystem(GameDatabase db, GameConstants constants, BodyOptions options, ItemFactory items, BiomeMap? biomes,
        ProductionSettings? settings = null, IResourceNodes? nodes = null)
    {
        this._db = db;
        this._constants = constants;
        this._items = items;
        Settings = settings ?? new ProductionSettings();
        _xp = new XpService(constants, options);
        _resources = new ResourceField(db, biomes, nodes);
        this._nodes = nodes;
        _smiths = new SmithViewCache(db);
        _seatBeds = new SeatBeds(db);
        UnloadedProduction = Settings.UnloadedProduction;
    }

    /// <summary>
    /// A production system on the population's data.
    /// </summary>
    public ProductionSystem(PopulationData data, ProductionSettings? settings = null)
        : this(data.Db, data.Bodies.Constants, data.BodyOptions, data.Items, data.Biomes, settings, data.ResourceNodes)
    {
        _towns = data;
    }

    /// <summary>
    /// The settings (the defaults when none were given).
    /// </summary>
    public ProductionSettings Settings { get; }

    /// <summary>
    /// See <see cref="ProductionSettings.UnloadedProduction"/>; the host sets it live.
    /// </summary>
    public bool UnloadedProduction { get; set; }

    /// <summary>
    /// Makes the items a machine puts out.
    /// </summary>
    public ItemFactory Items => _items;

    /// <summary>
    /// The construction system the engineer job (125) builds through; null: the job never runs.
    /// </summary>
    public ConstructionSystem? Construction { get; init; }

    /// <summary>
    /// Re-dresses a character that put on something taken out of a storage or container (null: not re-dressed).
    /// </summary>
    internal CharacterAssembly? Assembly { get; set; }

    /// <summary>
    /// The beds the "Sleep when injured" option lies in (null: the option does nothing).
    /// </summary>
    public Locks.BedSystem? Beds { get; set; }

    /// <summary>
    /// What a BUILDING does once built (null for one that neither works nor stores); read once.
    /// </summary>
    public MachineData? Data(string record) =>
        _machineData.GetOrAdd(record, static (id, db) => db.Find(id) is { Type: FcsRecordType.Building } r ? MachineData.From(db, r) : null, _db);

    /// <summary>
    /// Private power-tick methods pre-compiled during <see cref="WarmForPlay"/> so first town grid activation avoids Tier-0 JIT spikes.
    /// </summary>
    static readonly HashSet<string> WarmPowerMethods = new(StringComparer.Ordinal)
    {
        "PowerTick", "FormGrids", "CountOccupants", "JoinGrids", "FindGridRows", "GridRowOf", "KnownPowerTown", "KnownGrid",
        "PowerModeOf", "RegisterInGrid", "JoinGridStatePass", "JoinGridState", "ShareTowns", "NpcGeneration",
        "ShareGrids", "ShareGrid", "Share", "MeasureGrid", "SetGridLoads", "ConsumerOrder",
        "ShareOut", "TopUpFromBatteries", "RecordPseudoGrants", "ChargeFromSurplus", "ChargeBatteries", "BurnGenerators", "PowerStatePass",
        "PowerState", "GridFlows", "PanelPower", "Wanted", "Users", "Satisfaction", "Efficiency", "TownHasPower", "HasPower", "Output",
        "Capacity", "Rated", "NpcOutput", "NpcOutputNow", "FillNpcDraws", "LayoutOutput", "AddTownlessDraws",
    };

    /// <summary>
    /// Pre-warms read-only <see cref="MachineData"/>, town index, level power parts, wind rotors, townless-grid caches and power-sharing JIT paths
    /// behind the loading screen so live travel town registrations never incur first-use database scans or cold JIT spikes.
    /// </summary>
    internal void WarmForPlay(World world)
    {
        if (_warmedForPlay) return;
        _warmedForPlay = true;

        foreach (var r in _db.OfType(FcsRecordType.Building)) Data(r.StringId);
        if (_towns is { } data)
        {
            TownBuildingIndex();
            var parts = LevelParts;
            foreach (var site in data.Sites)
            {
                _ = parts.Draws(site);
                foreach (var (b, own, pieces) in parts.Generators(site))
                {
                    if (own && Data(b.BuildingId) is { IsWind: true }) Rotor(b.Key, b.BuildingId, b.Position);
                    foreach (var piece in pieces)
                        if (Data(piece.RecordId) is { IsWind: true }) Rotor(piece.Id, piece.RecordId, piece.Position);
                }
            }

            _townLayout = TownLayout(world);
            TownlessByGrid(world);
            if (data.Sites.Count > 0) _ = _resources.Yield(1, data.Sites[0].Position);
        }

        WarmPowerPaths();
    }

    /// <summary>
    /// Pre-compiles power-frame methods and exercises scratch-list sorting and grant dictionaries without leaving persistent state.
    /// </summary>
    void WarmPowerPaths()
    {
        foreach (var method in typeof(ProductionSystem).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic))
        {
            if (!method.IsGenericMethodDefinition && WarmPowerMethods.Contains(method.Name))
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }

        const int dummyGrid = int.MinValue;
        const string dummyKey = "";
        bool hadPower = _townPower.TryGetValue(dummyGrid, out var prevPower);
        bool hadSupply = _townSupply.TryGetValue(dummyGrid, out var prevSupply);
        bool hadMode = _batteryMode.TryGetValue(dummyGrid, out bool prevMode);
        bool hadGrant = _pseudoGrants.TryGetValue(dummyKey, out var prevGrant);
        bool hadDemand1 = _pseudoByDemand.TryGetValue((dummyGrid, 1f), out float prevDemand1);
        bool hadDemand2 = _pseudoByDemand.TryGetValue((dummyGrid, 2f), out float prevDemand2);

        var grid = new PowerGrid(dummyGrid);
        grid.Draws.Add(new PseudoDraw(dummyKey, 1f, true));
        grid.Draws.Add(new PseudoDraw(dummyKey, 2f, false));
        var order = ConsumerOrder(grid);
        float supply = 1;
        int @short = ShareOut(order, ref supply);
        float bat = 1;
        TopUpFromBatteries(order, ref bat, @short);
        RecordPseudoGrants(dummyGrid, grid.Draws);

        if (hadGrant) _pseudoGrants[dummyKey] = prevGrant;
        else _pseudoGrants.Remove(dummyKey);
        if (hadDemand1) _pseudoByDemand[(dummyGrid, 1f)] = prevDemand1;
        else _pseudoByDemand.Remove((dummyGrid, 1f));
        if (hadDemand2) _pseudoByDemand[(dummyGrid, 2f)] = prevDemand2;
        else _pseudoByDemand.Remove((dummyGrid, 2f));

        _townPower[dummyGrid] = default;
        if (hadPower) _townPower[dummyGrid] = prevPower;
        else _townPower.Remove(dummyGrid);

        _townSupply[dummyGrid] = default;
        if (hadSupply) _townSupply[dummyGrid] = prevSupply;
        else _townSupply.Remove(dummyGrid);

        _batteryMode[dummyGrid] = false;
        if (hadMode) _batteryMode[dummyGrid] = prevMode;
        else _batteryMode.Remove(dummyGrid);
    }

    #endregion

    #region Machines

    /// <summary>
    /// The world, site stamp (<see cref="SiteStamp"/>) and machine set (<see cref="MachineRegistry.Revision"/>) of the last pass of
    /// <see cref="SwappedAndGone"/> that found nothing (no world: none yet). The pass reads only the machines' ids and records, what their ids
    /// resolve to (a record swapped in place bumps <see cref="BuildingRegistry.Revision"/> too) and the restored rocks, so while all three stand it
    /// would find nothing again and <see cref="Sync"/> skips it.
    /// </summary>
    (World? World, long Sites, long Machines) _settledSites;

    /// <summary>
    /// The inputs that trigger a creation pass and the roster version at that pass. Reindexing factions can change eligibility even if the
    /// number of factions stays the same, so the next pass then needs every site.
    /// </summary>
    (World? World, long Buildings, long MachineRemovals, int Factions, int Roster) _syncedBuildings;

    /// <summary>
    /// Structural edits since the last building revision processed by the machine creation pass.
    /// </summary>
    readonly SiteChanges _machineSites = new();

    /// <summary>
    /// Machines to check for swaps and removals after a local change, sorted back into machine order.
    /// </summary>
    readonly List<Machine> _changedMachines = [];

    /// <summary>
    /// A pending rock can appear without advancing any revision. Include it in the next pass even when only unrelated buildings changed.
    /// </summary>
    readonly List<string> _pendingMachineSites = [];

    /// <summary>
    /// Per-slot cache of <see cref="AtSite"/> within a tick, so an operator that did not move between <see cref="Schedule"/> and
    /// <see cref="SlowWorld"/> reuses its arrival answer without running <see cref="UseNodeMarker"/> and <see cref="InWorkRoom"/> twice.
    /// </summary>
    (long Tick, Vector3 Position, ushort MoveFlag, string? Site, bool Result)[] _atSiteCache = [];

    /// <summary>
    /// Successful use-node arrivals that remain valid for a stationary operator across ticks.
    /// </summary>
    readonly OperatorArrivals _arrivals = new();

    /// <summary>
    /// Makes the machine of a complete site (empty, a farm freshly planted) unless it has one; <paramref name="world"/> seeds the planting.
    /// </summary>
    public Machine? Ensure(World world, BuildSite site)
    {
        if (world.Machines.Find(site.Id) is { } existing) return existing;
        if (Create(world, site) is not { } m) return null;
        world.Machines.Add(m);
        return m;
    }

    /// <summary>
    /// A new machine of the site's record (null: the record is no machine): empty, a farm freshly planted.
    /// </summary>
    Machine? Create(World world, BuildSite site)
    {
        if (Data(site.Record) is not { } data) return null;
        var m = new Machine
        {
            Site = site.Id,
            Data = data,
            Position = site.Position,
            WindRotor = data.IsWind && _db.Find(site.Record) is { } record
                ? Meitou.Data.World.WorldObjectLayout.WindRotor(_db, record, site.Position)
                : null,
            Inputs = [.. data.Inputs.Select(i => new InputSlot(i))],
            Output = data.Output is { } o ? new OutputSlot(o) : null,
            Storage = data.HasInventory
                ? new Inventory(data.StorageWidth, data.StorageHeight) { StackBonusMult = data.StackBonusMult, Limited = data.StorageLimit.Count > 0 }
                : data.IsFurnace ? FurnaceGrid() : null,
            Farm = data.Farm is { } fd ? new FarmState(FarmLayout.Count(fd)) : null,
            Craft = data.IsCrafting ? new CraftState() : null,
            // the constructor FUN_1402a3750 starts a production building at 2 (not saved, so a load does too); with no output nothing sets it to
            // another (operate FUN_140298700)
            Status = (byte)(data.IsProducer || data.IsProductless ? 2 : 0),
        };
        var p = site.Position;
        if (data.Farm is { } farm)
        {
            // Every farm alike (FUN_1400e8420 -> FUN_1400e82a0 -> ProductionBuilding::setupResources FUN_14029c670): a non-player farm gets
            // ProductionBuilding's 0 -> 0.5 fallback before FertilityFactor (FUN_1400e4320), the fertility effect 0 of a hydroponic one makes the
            // ground matter only at or below the minimum, the biome's water usage applies, and the crop match is the biome's unless the farm stands
            // in or on a building (a hydroponic farm on an open roof is rained on and still matches fully).
            float fertility = _resources.Value(MachineData.GroundResource, p.X, p.Y, p.Z);
            if (fertility == 0 && !world.Players.IsPlayed(site.Owner)) fertility = 0.5f;
            m.Yield = farm.FertilityFactor(fertility);
            SetCover(world, m, site);   // the power tick keeps it, and the crop match with it
            m.CropMatch = CropMatch(m, farm, site);
            m.WaterRate = farm.ConsumptionRate / MachineData.DaySeconds * _resources.WaterUsage(p.X, p.Z);
            Replant(world, m);
        }

        // The yield (FUN_14029c670, Verified): a rock its own value, at least 0.1; any other building what the ground or the nearest rock gives, and
        // 0 becomes 0.5 for one not the player's (FUN_140546dd0), so only the player's own mines can stand on nothing.
        else if (data.Resource != 0)
        {
            m.Yield = IsNatural(site.Id) ? _resources.NodeYield(data.Resource, p) : _resources.Yield(data.Resource, p);
            if (!IsNatural(site.Id) && m.Yield == 0 && !world.Players.IsPlayed(site.Owner)) m.Yield = 0.5f;
        }

        return m;
    }

    /// <summary>
    /// Machines follow the sites: a complete player site gets one, and so do an unfinished fuel generator or battery (<see cref="Unfinished"/>) and
    /// a town's own power building (<see cref="GetsMachine"/>); a gone site loses its own (items dropped where it stood).
    /// </summary>
    void Sync(World world)
    {
        var candidates = SyncBuildings(world);
        if (world.Machines.Count == 0 || SitesSettled(world)) return;

        // One pass finds both the swapped and the gone machines; only a rebuild in between makes the gone ones worth finding again.
        long stamp = SiteStamp(world);
        var (swapped, gone) = SwappedAndGone(world, candidates);
        if (swapped is null && gone is null)
        {
            Settle(world, stamp);
            return;
        }

        if (swapped is not null)
        {
            foreach (var (m, s) in swapped) Rebuild(world, m, s);
            gone = GoneMachines(world);
        }

        if (gone is null) return;
        foreach (var m in gone)
        {
            DropAll(world, m);
            world.Machines.Remove(m.Site);
            world.Furniture.Forget(m.Site);
            _sweep = true;
        }
    }

    /// <summary>
    /// Creates machines in building order and selects the machines to check. A removal or a new human faction can make an unchanged site eligible.
    /// The journal advances only on a building revision so edits made since the last revision survive an intervening faction scan.
    /// </summary>
    IReadOnlyList<Machine> SyncBuildings(World world)
    {
        var reg = world.Buildings;
        var machines = world.Machines;
        int factions = world.Players.Factions.Count;
        var previous = _syncedBuildings;
        bool revision = previous.World != world || previous.Buildings != reg.Revision;
        bool sameSet = previous.MachineRemovals == machines.Removals && previous.Factions == factions;
        if (!revision && sameSet) return machines.All;

        bool local = revision && _machineSites.Read(reg, _pendingMachineSites)
            && previous.World == world && sameSet && previous.Roster == world.Players.Version;

        // Only a previously clean machine set can be checked locally. Any fixture or own-site change needs a full pass too.
        long stamp = SiteStamp(world);
        long previousStamp = stamp - reg.Revision + previous.Buildings;
        bool settled = local && _settledSites == (world, previousStamp, machines.Revision);

        foreach (var site in local ? _machineSites.Sites : reg.All) EnsureBuilding(world, site);

        _syncedBuildings = (world, reg.Revision, machines.Removals, factions, world.Players.Version);
        if (!settled || SiteStamp(world) != stamp) return machines.All;

        _changedMachines.Clear();
        foreach (string id in _machineSites.Ids)
        {
            if (machines.Find(id) is { } machine) _changedMachines.Add(machine);
        }

        _changedMachines.Sort(static (a, b) => a.ListIndex.CompareTo(b.ListIndex));
        return _changedMachines;
    }

    /// <summary>
    /// Adds the machine of one eligible site, including the switched-off panels of unfinished power buildings.
    /// </summary>
    void EnsureBuilding(World world, BuildSite site)
    {
        if (site.WallParent is not null || world.Machines.Find(site.Id) is not null) return;
        if (Data(site.Record) is not { } data || !GetsMachine(world, site, data)) return;

        if (site.Complete) Ensure(world, site);
        else if (PanelsUnfinished(data)) Unfinished(world, site);
    }

    /// <summary>
    /// Whether a site gets a machine without anybody using it: a human faction's always; one the level editor placed as a town's
    /// (<see cref="BuildSite.TownBuilt"/>) when it is part of the power frame, which registers a building whatever its owner (the power switch
    /// <c>FUN_1402973f0</c> and the registration <c>FUN_14092da80</c>, <b>Verified</b>). A town's consumer that holds goods is left out (engine
    /// choice: the theft rules know the level data's town machines only, so its goods would be free to take).
    /// </summary>
    internal static bool GetsMachine(World world, BuildSite site, MachineData data) =>
        world.Players.IsPlayed(site.Owner)
        || site.TownBuilt && (data.IsGenerator || data.IsBattery || data.IsConsumer && !data.OpensInventory);

    /// <summary>
    /// The machines whose site now stands as another building (not a rock), with that site, and the machines whose site is gone
    /// (<see cref="Gone"/>), each site resolved once; null for none.
    /// </summary>
    (List<(Machine, BuildSite)>? Swapped, List<Machine>? Gone) SwappedAndGone(World world, IReadOnlyList<Machine> candidates)
    {
        List<(Machine, BuildSite)>? swapped = null;
        List<Machine>? gone = null;
        _pendingMachineSites.Clear();
        foreach (var m in candidates)
        {
            var site = Site(world, m);
            if (RockPending(m.Site)) _pendingMachineSites.Add(m.Site);
            if (site is { } s && s.Record != m.Data.Id && !IsNatural(s.Id)) (swapped ??= []).Add((m, s));
            if (Gone(m, site)) (gone ??= []).Add(m);
        }

        return (swapped, gone);
    }

    /// <summary>
    /// Whether the last pass of <see cref="SwappedAndGone"/> found nothing and nothing it reads has changed since (<see cref="_settledSites"/>), so
    /// it would find nothing again.
    /// </summary>
    bool SitesSettled(World world) =>
        _settledSites.World == world && _settledSites.Sites == SiteStamp(world) && _settledSites.Machines == world.Machines.Revision;

    /// <summary>
    /// Notes a pass of <see cref="SwappedAndGone"/> that found nothing, taken at site stamp <paramref name="stamp"/>; not when a lookup during the
    /// pass changed the sources (a rock resolved), which the next tick's pass then sees.
    /// </summary>
    void Settle(World world, long stamp)
    {
        if (SiteStamp(world) == stamp) _settledSites = (world, stamp, world.Machines.Revision);
    }

    /// <summary>
    /// The machines whose site is gone (<see cref="Gone"/>); null for none.
    /// </summary>
    List<Machine>? GoneMachines(World world)
    {
        List<Machine>? gone = null;
        foreach (var m in world.Machines.All)
        {
            if (Gone(m, Site(world, m))) (gone ??= []).Add(m);
        }

        return gone;
    }

    /// <summary>
    /// Whether a machine's site (<paramref name="site"/>, resolved from its id) is gone: none resolves, and it is no rock a save restored that
    /// waits for the rock source.
    /// </summary>
    bool Gone(Machine m, BuildSite? site) => site is null && !RockAwaited(m.Site);

    /// <summary>
    /// Whether a site of <paramref name="data"/> gets its machine before it is finished: a fuel generator or battery, whose panel draws its power rows,
    /// Workers, Efficiency and Power switch with no completion test (GeneratorBuilding slot 40 <c>FUN_1402ffeb0</c>, <b>Verified</b>).
    /// </summary>
    static bool PanelsUnfinished(MachineData data) => data.IsBattery || data.IsGenerator && !data.IsWind;

    /// <summary>
    /// Makes the machine of an unfinished site, switched off: the UseableStuff constructor leaves <c>power on</c> 0 and only completion (slot 72
    /// <c>FUN_140562340</c>), the switch and loading write it (slot 99 <c>FUN_1402973f0</c>, <b>Verified</b>); completion switches it on
    /// (<see cref="Construction.ConstructionSystem"/>).
    /// </summary>
    void Unfinished(World world, BuildSite site)
    {
        if (Ensure(world, site) is { } m) m.PowerOn = false;
    }

    /// <summary>
    /// The machine of a building upgraded or downgraded in place (docs/game/buildings-production.md "Upgrades"; engine reading: the original keeps
    /// the one object and its inventory) is made anew for its new record and keeps what the old one held: input and output stock of the same items,
    /// the storage's items (what no longer fits drops at the building), a farm's crop (<see cref="TransferCrop"/>), a bench's queue and finished
    /// items, and the power settings. The rest drops on the ground.
    /// </summary>
    void Rebuild(World world, Machine old, BuildSite site)
    {
        world.Furniture.Forget(old.Site);
        if (Create(world, site) is not { } m)
        {
            DropAll(world, old);
            world.Machines.Remove(old.Site);
            _sweep = true;
            return;
        }

        var at = old.Position;
        void Drop(ItemInstance? item) { if (item is not null) world.GroundItems.Drop(item, at, 0); }
        foreach (var i in old.Inputs)
        {
            foreach (var stray in i.Strays) Drop(_items.Create(stray.Item, stray.Count));
            if (i.Count <= 0) continue;
            if (Array.Find(m.Inputs, n => n.Item == i.Item) is { } into) { into.Count += i.Count; into.Level = Math.Max(into.Level, i.Level); }
            else Drop(_items.Create(i.Item, i.Count));
        }

        if (old.Output is { Count: > 0 } o)
        {
            if (m.Output is { } no && no.Recipe.Item == o.Recipe.Item) { no.Count = o.Count; no.Progress = o.Progress; }
            else Drop(_items.Create(o.Recipe.Item, o.Count));
        }

        if (old.Storage is { } store)
        {
            foreach (var item in store.Items.ToList())
                if (m.Storage is not { } into || !into.Add(item)) Drop(item);
        }

        if (old.Farm is { } crop && m.Farm is { } farm) TransferCrop(crop, farm);

        if (old.Craft is { } oc)
        {
            if (m.Craft is { } nc)
            {
                nc.Queue.AddRange(oc.Queue);
                nc.QueueRevision = oc.QueueRevision + 1;
                nc.Done.AddRange(oc.Done);
                (nc.Repeat, nc.Bound, nc.Rolls) = (oc.Repeat, oc.Bound, oc.Rolls);
            }
            else foreach (var item in oc.Done) Drop(item);
        }

        (m.PowerOn, m.GetsBattery, m.Charge, m.Broken) = (old.PowerOn, old.GetsBattery, old.Charge, old.Broken);
        if (m.Data.IsStorage) (m.PutPriority, m.TakePriority, m.ShopStock) = (old.PutPriority, old.TakePriority, old.ShopStock);
        world.Machines.Replace(m);
        _sweep = true;
    }

    /// <summary>
    /// Puts what a removed machine held on the ground at its last position (engine choice: the original's dismantle leaves items too, the details are
    /// Unknown).
    /// </summary>
    void DropAll(World world, Machine m)
    {
        var at = m.Position;
        void Drop(ItemInstance? item) { if (item is not null) world.GroundItems.Drop(item, at, 0); }
        foreach (var i in m.Inputs)
        {
            foreach (var stray in i.Strays) Drop(_items.Create(stray.Item, stray.Count));
            if (i.Count > 0) Drop(_items.Create(i.Item, i.Count));
        }

        if (m.Output is { Count: > 0 } o) Drop(_items.Create(o.Recipe.Item, o.Count));
        if (m.Storage is { } s) foreach (var item in s.Items.ToList()) Drop(item);
        if (m.Craft is { } c) foreach (var item in c.Done) Drop(item);
    }

    #endregion

    #region Work sites

    /// <summary>
    /// The work site lists last handed out (<see cref="WorkSitesView"/>).
    /// </summary>
    readonly WorkSiteViews _workSites = new();

    /// <summary>
    /// Every site a job of a living player character names (its perma-job list), once each in the order first named: player buildings, natural
    /// resource nodes, town machines, dummies and seats; a site that no longer resolves is left out. The same list while unchanged. Serial (the
    /// publish).
    /// </summary>
    public IReadOnlyList<WorkSiteSnapshot> WorkSitesView(World world)
    {
        ArgumentNullException.ThrowIfNull(world);

        return _workSites.Of(world, id => WorkSiteOf(world, id));
    }

    /// <summary>
    /// The snapshot of the work site <paramref name="id"/>; null when it does not resolve.
    /// </summary>
    WorkSiteSnapshot? WorkSiteOf(World world, string id)
    {
        if (Site(world, id) is not { } site) return null;

        string name = site.Name.Length > 0 ? site.Name : _db.Find(site.Record)?.Name ?? site.Record;
        return new WorkSiteSnapshot(id, site.Record, name, WorkSiteViews.KindOf(world, id), site.Owner, site.Position);
    }

    #endregion

    #region Orders and the operators' walk

    /// <summary>
    /// The gunner spots of the player's turrets, as their walks found them, with each turret's marker (its usage node), <c>use range</c> and
    /// whether the spot was found on the stand-in of a zone whose navmesh was not loaded (<see cref="IWalkability.AwaitsMesh"/>; derived from the
    /// site and the ground; not saved, not hashed).
    /// </summary>
    readonly Dictionary<string, (Vector3 Spot, Meitou.Data.World.TurretPost Post, bool Provisional)> _turretSpots = [];

    /// <summary>
    /// The seats that play a bed's clip, lain on at their use nodes with <see cref="World.SeatBedFix"/>.
    /// </summary>
    readonly SeatBeds _seatBeds;

    /// <summary>
    /// The clip a turret's gunner holds.
    /// </summary>
    public const string TurretClip = "combatstance";

    /// <summary>
    /// Applies the player's commands: operating, turret and prospecting orders, the job lists, putting into and taking out of machines, research,
    /// crafts, power and furnaces, the camera focus.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        bool inventoryChanged = false;
        foreach (var command in commands)
        {
            switch (command)
            {
                case InspectBuildingCommand inspect:
                    InspectTownWork(world, inspect.Instance, world.Players.FactionIndexOf(inspect));
                    break;
                case OperateOrder order:
                    {
                        string siteId = CanonicalSiteId(world, order.Site);
                        var site = Site(world, siteId) ?? TownMachineSite(world, siteId);
                        if (site is not { Complete: true } || (Ensure(world, site) is not { } machine)) break;
                        var table = world.Characters;

                        // On a function 2 storage or item furnace (FurnaceBuilding inherits StorageBuilding, vfunc 0x2f8) it is one haul trip there
                        // (order 124 without Shift, FUN_1407fa650's one-shot dispatch), no job; a function 13 one has no 124.
                        if (CanHaulTo(machine) && !machine.Data.Operable)
                        {
                            foreach (var id in world.Ordered(order, order.Characters))
                            {
                                if (!table.TryResolveNext(id, out int hauler)) continue;

                                var trip = Clicked(world, TaskType.OperateStorage, site, order);
                                if (PlayerOrders.Give(world, hauler, trip, order.Queued) is { Posted: true }) break;   // said once
                            }

                            break;
                        }

                        if (!(machine.Data.Operable || machine.Data.IsTraining || IsSeat(machine) || IsShopCounter(machine))) break;
                        var row = OperateRow(machine);
                        foreach (var id in world.Ordered(order, order.Characters))
                        {
                            if (table.TryResolveNext(id, out int slot)
                                && PlayerOrders.Give(world, slot, Clicked(world, row, site, order), order.Queued) is { Posted: true })
                                break;   // the machine is in use: said once
                        }

                        break;
                    }
                case UseTurretOrder turret: UseTurret(world, turret); break;
                case ProspectOrder prospect: ProspectBegin(world, prospect); break;
                case AddJob add: AddJobs(world, add); break;
                case AddOrderJob add: AddOrderJobs(world, add); break;
                case DisposeCorpseOrder dispose: GiveDisposal(world, dispose); break;
                case RemoveJob remove: RemoveJobAt(world, remove); break;
                case MoveJob move: MoveJobTo(world, move); break;
                case SetJobHaulReach reach: SetJobHaulReachAt(world, reach); break;
                case PutInMachine put:
                    Put(world, put);
                    inventoryChanged = true;
                    break;
                case TakeFromMachine take:
                    Take(world, take);
                    inventoryChanged = true;
                    break;
                case ArrangeMachine arrange when world.Machines.Find(arrange.Site) is { Storage: { } grid, Closed: false }:
                    if (InventoryCommands.Arrange(world, grid, ItemOwner.AtSite(arrange.Site), InventoryArrangeReason.Button)) world.Machines.Touch();
                    break;
                case ArrangeMachine arrange when world.Players.SeatOf(arrange)?.OpenContainer == arrange.Site
                    && Meitou.Simulation.Items.GroundBags.Find(world, arrange.Site) is { Contents: { } contents } fixture:
                    string arrangedSection = Meitou.Simulation.Items.GroundBags.IsKey(arrange.Site) ? "backpack_content" : "main";
                    if (InventoryCommands.ArrangeSection(world, contents, arrangedSection, ItemOwner.AtSite(arrange.Site),
                        InventoryArrangeReason.Button))
                    {
                        world.Fixtures.Touch(fixture);
                    }
                    break;
                case FocusCommand look:
                    if (world.Settings.Server is null || look.Seat == 0) _focus = look.Position;
                    if (world.Settings.Server is not null) _seatFocus[look.Seat] = look.Position;
                    break;
                case QueueResearch queue when world.Players.SeatOf(queue)?.Faction is { } faction: Queue(world, faction, queue.Research); break;
                case CancelResearch cancel when world.Players.SeatOf(cancel)?.Faction is { } faction:
                    CancelQueuedResearch(world, faction, cancel.Research);
                    break;
                case MoveResearch move when world.Players.SeatOf(move)?.Faction is { } faction: MoveResearchTo(world, faction, move); break;
                case QueueCraft craft: QueueCraft(world, craft); break;
                case EditCraftBill editBill: EditBill(world, editBill); break;
                case AdjustCraftBill adjust: AdjustBill(world, adjust); break;
                case CancelCraft cancel: CancelCraft(world, cancel); break;
                case MoveCraft moveCraft: MoveCraft(world, moveCraft); break;
                case RepeatCrafts repeat:
                    if (world.Machines.Find(repeat.Site)?.Craft is { } state)
                    {
                        state.Repeat = repeat.Repeat;
                        world.Machines.Touch();
                    }

                    break;
                // The panel's power and battery buttons are the owner's alone (in multiplayer not another clan's, #2438).
                case SetMachinePower set when world.Machines.Find(set.Site) is { } powered
                    && Site(world, set.Site)?.Owner == world.Players.FactionIndexOf(set):
                    if (set.PowerOn is { } on) powered.PowerOn = on;
                    if (set.GetsBattery is { } battery && powered.Data.IsConsumer) powered.GetsBattery = battery;
                    world.Machines.Touch();
                    break;
                case SetStoragePriority set:
                    SetStoragePriority(world, set);
                    break;
                case SetStorageShopStock set:
                    SetStorageShopStock(world, set);
                    break;
                case IncinerateFurnace burn when world.Machines.Find(burn.Site) is { Data.IsFurnace: true } furnace
                    && Site(world, burn.Site) is { Complete: true } lit && lit.Owner == world.Players.FactionIndexOf(burn):
                    Incinerate(furnace);
                    world.Machines.Touch();
                    inventoryChanged = true;
                    break;
            }
        }

        if (inventoryChanged) RefreshCraftBills(world);
    }

    /// <summary>
    /// The order a quick Use gives on machine <paramref name="m"/>: 97 on a training dummy, 152 Auto-Haul on an automatic machine (raw
    /// <c>max operators</c> 0, docs/game/ui-input.md "Building picking and selection"), else 87.
    /// </summary>
    static TaskType OperateRow(Machine m)
    {
        if (m.Data.IsTraining) return TaskType.UseTrainingDummy;

        return m.Data.IsAutomatic && m.Data.Operable ? TaskType.OperateAutomaticMachinery : TaskType.OperateMachinery;
    }

    /// <summary>
    /// The nearest able one of the order's characters mans the turret, the player's or a town's (<see cref="TownMachineSite"/>; the original's
    /// <c>Task_UseTurret</c>): it operates it, walking to its gunner spot (engine choice: one gunner, the original's pick among several is Unknown);
    /// someone else at it already: "is already in use".
    /// </summary>
    void UseTurret(World world, UseTurretOrder order)
    {
        var target = Site(world, order.Site) ?? TownMachineSite(world, order.Site);
        if (target is not { Complete: true } site || TurretPostOf(site) is not { } post || Ensure(world, site) is not { } m) return;
        var spot = AiSystem.TurretSpot(world, post);
        var table = world.Characters;
        int best = -1;
        float bestGap = float.MaxValue;
        foreach (var id in world.Ordered(order, order.Characters))
        {
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } cold && AbleToMan(cold)
                && TaskStart.Eligible(world, cold, TaskType.UseTurret) && Gap(table.Next[slot].Position, spot) is var gap && gap < bestGap)
                (best, bestGap) = (slot, gap);
        }

        if (best >= 0) PlayerOrders.Give(world, best, Clicked(world, TaskType.UseTurret, site, order), order.Queued);
    }

    /// <summary>
    /// The <paramref name="row"/> order on <paramref name="site"/> that <paramref name="order"/> gives, made at the site on the terrain when it came
    /// from a right click on it (<see cref="OrderEntry.AtBuilding"/>).
    /// </summary>
    OrderEntry Clicked(World world, TaskType row, BuildSite site, OrderCommand order) =>
        new(row, this) { Site = site.Id, TaskPoint = OrderEntry.AtBuilding(world, order, site.Position) };

    /// <summary>
    /// The orders of machines (operate 87, training 97, turret gunner 146, a haul trip to a storage 124) and prospecting (150), anyone's (the order
    /// giver and the tasks test no faction: a worked bench counts for the player's research only when the player owns it, the storages are the
    /// worker's faction's, <see cref="StoresFor"/>, and a prospect's result goes to the Prospecting window, <c>Task_Prospecting</c>): on a complete
    /// site that has its machine (or a turret's post), else the order is gone (<see cref="OrderVerdict.Gone"/>); a machine that needs no
    /// operator blocks it (<see cref="NoOperatorNeeded"/>, state 73, with no failure line); one already working that machine needs nothing more; the
    /// character must be able to work (<see cref="Able"/>; a gunner <see cref="AbleToMan"/>), the machine have a free operator place ("is already in
    /// use", posted) and, to operate or man it (rows 87 and 146), power (state 93, <see cref="Powered"/>; its text "It needs electricity." said); a
    /// prospector must not swim.
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var cold = world.Characters.Cold(slot)!;
        if (order.Row == TaskType.Prospecting) return Able(cold) && cold.WaterState != 3 ? OrderCheck.Run : OrderCheck.Blocked();
        if (order.Site is not { } rawId) return OrderCheck.Gone;
        string id = CanonicalSiteId(world, rawId);
        if (Site(world, id) is not { Complete: true } site || world.Machines.Find(id) is not { } m
            || order.Row == TaskType.UseTurret && TurretPostOf(site) is null) return OrderCheck.Gone;
        if (order.Row == TaskType.OperateStorage)
        {
            if (!(m.Data.IsStorage || m.Data.IsFurnace) || m.Storage is null || m.Closed) return OrderCheck.Gone;
            if (WorkFrozen(world, site)) return OrderCheck.Blocked(OwnerOffline(world, site), posted: true);
            return Able(cold) ? OrderCheck.Run : OrderCheck.Blocked();
        }
        if (WorkFrozen(world, site)) return OrderCheck.Blocked(OwnerOffline(world, site), posted: true);
        if (order.Row == TaskType.OperateMachinery && NoOperatorNeeded(world, m)) return OrderCheck.Blocked();
        if (order.Row == TaskType.OperateMachinery && OutputStuck(world, site, m, cold) is not null)
            return OrderCheck.Blocked(JobStuck.StateLine(StateType.IsMachineOutputFull));
        if (order.Row == TaskType.OperateMachinery && EmptyUnfilled(world, site, m, cold))
            return OrderCheck.Blocked(JobStuck.StateLine(StateType.MachineHasEmptyInputs));
        if (OperatesAt(cold, id, m)) return OrderCheck.Run;
        if (order.Row == TaskType.UseTurret ? !AbleToMan(cold) : !Able(cold)) return OrderCheck.Blocked();
        int maxOperators = IsShopCounter(m) ? 1 : m.Data.MaxOperators;
        if ((IsSeat(m) && !world.Furniture.IsSharedSeat(site.Record) && SeatOccupied(world, site)) || OperatorsOf(world, id) >= maxOperators
            || !HasFurnitureSpot(world, slot, site, m))
            return OrderCheck.Blocked($"{world.ShownName("place", site.Record, site.Name)} is already in use.", posted: true);
        return Unpowered(world, order, site, m) ? OrderCheck.Blocked(Loc.Tr("It needs electricity.")) : OrderCheck.Run;
    }

    /// <summary>
    /// Row 87's <c>!62</c> (<c>machineHasEmptyInputs</c>, building slot 149: <c>FUN_140298b70</c> for the production family, crafting benches
    /// included, <b>Verified</b> by the vtables; a farm's is its own) that the operator cannot meet: an input is empty (<see cref="Machine.HasEmptyInputs"/>)
    /// and it neither carries the item nor, with AutoHaul, can fetch it (<see cref="Supplied"/>, the engine reading of the plan's 93 Filling
    /// machine). The plan step ends a running 87 when its list B fails (row 87 has no <c>+0x16</c>; docs/game/buildings-production.md "Blocked output").
    /// </summary>
    bool EmptyUnfilled(World world, BuildSite site, Machine m, CharacterCold cold, Player.HaulReach? reach = null) =>
        m.Farm is null && m.HasEmptyInputs && !Supplied(world, site, m, cold, reach);

    /// <summary>
    /// Whether the order operates or mans a machine (rows 87 and 146, which need state 93) that has no power (<see cref="Powered"/>).
    /// </summary>
    bool Unpowered(World world, OrderEntry order, BuildSite site, Machine m) =>
        order.Row is TaskType.OperateMachinery or TaskType.UseTurret && !Powered(world, site, m);

    /// <summary>
    /// A loaded order's machine is made as the live order makes it (<see cref="Inputs"/>): a rock's, a town dummy's or a seat's is not saved, a
    /// town's bench has none until an order names it (<see cref="TownMachineSite"/>), and without it <see cref="IOrderOwner.CanRun"/> drops the
    /// order (#598).
    /// </summary>
    void IOrderOwner.Restored(World world, OrderEntry order)
    {
        if (order.Site is not { } rawId) return;

        string id = CanonicalSiteId(world, rawId);
        if ((Site(world, id) ?? TownMachineSite(world, id)) is { Complete: true } site) Ensure(world, site);
    }

    /// <summary>
    /// Starts the order's task (prospecting, a storage haul, operating a machine).
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        switch (order.Row)
        {
            case TaskType.Prospecting:
                // one at it keeps its progress
                if (table.Next[slot].Task != (byte)CharacterTask.Prospect)
                    TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Prospect, TaskType.Prospecting, TaskSource.Order));

                break;
            case TaskType.OperateStorage:
                string? haulSite = CanonicalSiteOf(world, order.Site);
                TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Haul, TaskType.OperateStorage, TaskSource.Order) { Site = haulSite });
                break;
            default:
                string? targetSite = CanonicalSiteOf(world, order.Site);
                if (!AlreadyOperates(world, table.Cold(slot)!, targetSite))
                    TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Operate, order.Row, TaskSource.Order) { Site = targetSite });

                break;
        }
    }

    /// <summary>
    /// Whether the character already operates <paramref name="site"/> (<see cref="OperatesAt"/>), so an operate order there keeps its task; one
    /// only filling the machine on its "Hauling to" job starts to operate it.
    /// </summary>
    static bool AlreadyOperates(World world, CharacterCold cold, string? site)
    {
        if (site is null || world.Machines.Find(site) is not { } m) return cold.OperateSite == site;

        return OperatesAt(cold, site, m);
    }

    /// <summary>
    /// <see cref="CanonicalSiteId"/> of an order's site; null when the order names none.
    /// </summary>
    string? CanonicalSiteOf(World world, string? id) => id is null ? null : CanonicalSiteId(world, id);

    /// <summary>
    /// A turret site's post (its functionality's <c>use range</c> and <c>gun turret</c>): a town turret's own (its level state's floor and mount,
    /// which its <c>townwork:</c> site lacks), else the placed building's; null for a building that is no turret.
    /// </summary>
    Meitou.Data.World.TurretPost? TurretPostOf(BuildSite site)
    {
        if (IsTownWork(site.Id) && TownBuildingOf(site.Id[TownWorkPrefix.Length..]) is { Building.Turret: { } town }) return town;

        return PlacedTurrets.PostOf(_db, site);
    }

    /// <summary>
    /// Where a character at <paramref name="from"/> walks to for a machine, and the height of the floor it walks on: a turret's gunner spot
    /// (<see cref="Ai.AiSystem.TurretSpot"/>); a rock's walk point on the walker's side (<see cref="RockGoal"/>); else the spot on the machine's
    /// floor within its use range nearest the walker (<see cref="SiteReach.SpotOrGround"/>), which <see cref="AtSite"/> then passes: furniture cuts a
    /// hole in the floor's navmesh, and a walk to the place itself could end on a stair beside it, short of the height test.
    /// </summary>
    Vector3 GoalOf(World world, BuildSite site, Machine m, Vector3 from)
    {
        if (m.Data.Function == Meitou.Data.World.ObjectRanges.TurretFunction && TurretPostOf(site) is { } post)
        {
            var spot = AiSystem.TurretSpot(world, post);
            _turretSpots[site.Id] = (spot, post, world.Walkability.AwaitsMesh(post.Position.X, post.Position.Z));
            return spot;
        }

        if (_naturalBounds.ContainsKey(site.Id)) return RockGoal(world.Walkability, site.Position, from);
        if (IsShopCounter(m)) return ShopCounterPose(world, site).Position;

        float limit = SiteReach.HeightLimit(world.Fixtures.DoorsByBuilding[site.Id].Any(), SiteReach.InBuilding(site));
        if (UseNodeMarker(world, site, from, limit) is { } node) return node;

        return SiteReach.SpotOrGround(world.Walkability, Settings.EdgeGap, site, site.Position.Y, limit, m.Data.UseRange, from,
            world.Sight.InRoomOfSite(site), SiteReach.OutdoorSite(world, site));
    }

    /// <summary>
    /// A machine's position marker (<c>Building::getPositionMarker</c>, docs/game/buildings-production.md "Work distance"): of two or more use nodes,
    /// the one nearest <paramref name="from"/> that a worker can stand on at the machine's floor (within <paramref name="heightLimit"/> of it), or
    /// for one outdoors (<see cref="SiteReach.OutdoorSite"/>) on the ground at the node, whatever its height (a Wind Pump's origin lies 120 over the
    /// ground, #4289);
    /// null with fewer than two (the original takes the construction position) or when none can be stood on (engine choice, for the original's
    /// bad-node map, which skips a node a walk to which proved impossible), and the footprint's rule then stands. Asked by <see cref="AtSite"/> for
    /// each operator every tick and by <see cref="GoalOf"/>: a few node transforms and usually one surface test, nothing allocated.
    /// </summary>
    Vector3? UseNodeMarker(World world, BuildSite site, Vector3 from, float heightLimit)
    {
        var nodes = world.Furniture.NodesOf(_db, site.Record);
        if (nodes.Length < 2) return null;

        bool? outdoors = null;
        Span<bool> refused = nodes.Length <= 256 ? stackalloc bool[nodes.Length] : new bool[nodes.Length];
        for (int tries = 0; tries < nodes.Length; tries++)
        {
            int best = -1;
            float bestD = float.MaxValue;
            for (int k = 0; k < nodes.Length; k++)
            {
                if (refused[k]) continue;
                float d = Vector3.DistanceSquared(site.Position + Vector3.Transform(nodes[k].At, site.Rotation), from);
                if (d < bestD) (best, bestD) = (k, d);
            }

            // None left (or every distance NaN, a broken position).
            if (best < 0) return null;

            var at = site.Position + Vector3.Transform(nodes[best].At, site.Rotation);
            if (SiteReach.OnFloor(world.Walkability, at.X, at.Z, site.Position.Y, heightLimit, out float y)) return new Vector3(at.X, y, at.Z);

            float ground = world.Walkability.GroundHeight(at.X, at.Z, at.Y);
            if ((outdoors ??= SiteReach.OutdoorSite(world, site)) && SiteReach.OnFloor(world.Walkability, at.X, at.Z, ground, heightLimit, out y))
                return new Vector3(at.X, y, at.Z);

            refused[best] = true;
        }

        return null;
    }

    /// <summary>
    /// Where a rock's operator at <paramref name="from"/> walks to (<c>getPosWithinChoppingRange</c> <c>FUN_14059bf30</c>, the foliage branch,
    /// <b>Verified</b>): <see cref="RockApproach"/> from the rock's position <paramref name="origin"/> toward the walker, put on the navmesh
    /// (<see cref="RockSnap"/>), at the height found there; the rock's position when no surface lies within reach. The rock's middle or position is
    /// no goal: a large rock's lies inside its pile, off the mesh, and no path led there (#1391). The interface's Loot walks there too (#1715).
    /// </summary>
    public static Vector3 RockGoal(IWalkability walk, Vector3 origin, Vector3 from)
    {
        var toward = from - origin;
        var aim = toward.LengthSquared() > 1e-6f ? origin + Vector3.Normalize(toward) * RockApproach : origin;
        return RockSnap(walk, aim) ?? origin;
    }

    /// <summary>
    /// The original's closest navmesh point to a rock's walk aim (<c>FUN_1403a3ac0</c> with the cube <see cref="RockSnapReach"/> and the extent
    /// <see cref="RockSnapExtent"/>, <see cref="RefitSnap.TrySnap"/>) where the walkability knows its faces, else the closest walkable point in
    /// X/Z (<see cref="WalkableSpots.Closest"/>); null when there is none.
    /// </summary>
    static Vector3? RockSnap(IWalkability walk, Vector3 aim)
    {
        if (RefitSnap.TrySnap(walk, aim, RockSnapReach, RockSnapExtent, out var snapped)) return snapped;
        if (!WalkableSpots.Closest(walk, new Vector2(aim.X, aim.Z), RockSnapReach, out var spot)) return null;

        return new Vector3(spot.X, walk.GroundHeight(spot.X, spot.Y, aim.Y), spot.Y);
    }

    /// <summary>
    /// Sends an operator towards <paramref name="goal"/> (<see cref="GoalOf"/>) on the goal's floor (a turret's gunner spot's own).
    /// </summary>
    void WalkToSite(ref CharacterHot n, CharacterCold cold, BuildSite site, Vector3 goal)
    {
        cold.PathFailed = false;   // a failure from before is not this walk's
        cold.OperateWalkSent = true;
        n.Goal = new Vector2(goal.X, goal.Z);
        n.Flags |= (ushort)MoveFlags.NeedPath;
        (cold.GoalHeight, cold.GoalHeightAt) = (goal.Y, n.Goal);
    }

    /// <summary>
    /// A character that can work: awake, not carried. Carrying someone is no gate: no production row but 146 Turret gunner has
    /// IS_CARRYING_SOMETHING 47 in list B, and <c>Task_OperateMachine</c> reads no carrying (docs/game/carry-loot.md "A carrier in a fight"; #915).
    /// A fight is no gate: an order's new task ends it (<see cref="TaskStart.Start"/>; docs/game/combat.md "Fight lifecycle and orders"), and a
    /// fight that starts ends the work the same way. Nor is a cage: no production row registers the imprisoned or chained repertoire
    /// (<see cref="TaskStart.Eligible"/>), and a caging ends the task (<see cref="Locks.FixtureRegistry.Imprison"/>).
    /// </summary>
    static bool Able(CharacterCold cold) =>
        cold.Medical is not { Incapacitated: true } && cold.CarriedBy.IsNone;

    /// <summary>
    /// <see cref="Able"/> for a turret: 146 Turret gunner's list B has !47, so a carrier mans none.
    /// </summary>
    static bool AbleToMan(CharacterCold cold) => Able(cold) && cold.Carrying.IsNone;

    /// <summary>
    /// <see cref="Able"/> for a list job of <paramref name="type"/>: a carrier takes up none while its lift or put-down plays on past the order
    /// (the lift order leaves the queue at the attach) or while it delivers on an errand, nor 234 Turret guard (planned through 146).
    /// </summary>
    static bool AbleFor(CharacterCold cold, TaskType type, CharacterTask task, bool onErrand) =>
        Able(cold) && (cold.Carrying.IsNone || !onErrand && task is not (CharacterTask.PickUp or CharacterTask.PutDown)
            && type != TaskType.ManATurretPlayerJob);

    /// <summary>
    /// The characters operating the site; at a town training dummy also the residents pretend-operating it (row 221, <see cref="PretendsAt"/>),
    /// users of the same machine as its trainees are (<c>Task_OperateMachine</c> treats a dummy as any machine, #996).
    /// </summary>
    int OperatorsOf(World world, string site)
    {
        if (_roundOperators is { } counts && DummyAt(world, site) is null) return counts.Count(site);

        return CountOperators(world, site);
    }

    /// <summary>
    /// Counts living characters currently operating <paramref name="site"/> directly from <see cref="ColdColumn.Operator"/>.
    /// </summary>
    static int CountOperators(World world, string site)
    {
        var table = world.Characters;
        var dummy = DummyAt(world, site);
        var m = world.Machines.Find(site);
        int n = 0;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (table.Next[i].Alive && table.Cold(i) is { } cold && Operates(in table.Next[i], cold, site, dummy, m)) n++;
        }

        return n;
    }

    /// <summary>
    /// The town training dummy that <paramref name="site"/> is, whose pretend-users count as its operators (<see cref="OperatorsOf"/>); null for
    /// any other site.
    /// </summary>
    static Locks.Fixture? DummyAt(World world, string site) =>
        world.Fixtures.Find(site) is { Kind: Locks.FixtureKind.Training } f ? f : null;

    /// <summary>
    /// The workplace key (<see cref="Meitou.Data.World.TownBuilding.Key"/>) that machine site <paramref name="site"/> names: a town building's key
    /// for a <see cref="TownWorkPrefix"/> site, else <paramref name="site"/> itself (an outpost stand-in's site id).
    /// </summary>
    internal static string WorkplaceKey(string site) => IsTownWork(site) ? site[TownWorkPrefix.Length..] : site;

    /// <summary>
    /// The machine site id of workplace <paramref name="building"/>: its outpost site id (<see cref="Meitou.Data.World.TownBuilding.RuntimeKey"/>),
    /// else its town machine id (<see cref="TownWorkId"/>).
    /// </summary>
    internal static string WorkSiteId(Meitou.Data.World.TownBuilding building) => building.RuntimeKey ?? TownWorkId(building);

    /// <summary>
    /// Whether a living character counts as an operator of <paramref name="site"/> (<see cref="OperatorsOf"/>): working it on the operate task
    /// (<see cref="OnOperateTask"/>), holding or working it as a town or outpost workplace (<see cref="WorksAtSite"/>), pretend-operating
    /// <paramref name="dummy"/> (<see cref="DummyAt"/>), or pretend-operating a layout workstation (<see cref="PretendsAtPiece"/>).
    /// </summary>
    static bool Operates(in CharacterHot n, CharacterCold cold, string site, Locks.Fixture? dummy, Machine? m) =>
        OnOperateTask(in n, cold, site, m)
        || WorksAtSite(cold, site)
        || (dummy is not null && PretendsAt(in n, cold, dummy))
        || PretendsAtPiece(in n, cold, site);

    /// <summary>
    /// Whether an AI worker holds an operator slot on or actively operates the town or outpost workplace <paramref name="site"/>.
    /// </summary>
    static bool WorksAtSite(CharacterCold cold, string site) =>
        cold.Ai is { } mind
        && ((mind.WorkPost is { } post && MatchesWorkSite(post, site))
            || (mind.WorkOperate is { } op && MatchesWorkSite(op, site)));

    /// <summary>
    /// Whether workplace <paramref name="building"/> is the machine site <paramref name="site"/> (its outpost site id, or
    /// <see cref="TownWorkPrefix"/> followed by its key).
    /// </summary>
    static bool MatchesWorkSite(Meitou.Data.World.TownBuilding building, string site) =>
        building.RuntimeKey is { } runtime
            ? string.Equals(runtime, site, StringComparison.Ordinal)
            : IsTownWork(site) && site.AsSpan(TownWorkPrefix.Length).SequenceEqual(building.Key);

    /// <summary>
    /// Whether a resident stands at layout piece workstation <paramref name="site"/> pretend-operating it (<see cref="HomePretenders"/>).
    /// </summary>
    static bool PretendsAtPiece(in CharacterHot n, CharacterCold cold, string site) =>
        IsTownWork(site) && PretendPiece(in n, cold) is { } piece && site.AsSpan(TownWorkPrefix.Length).SequenceEqual(piece);

    /// <summary>
    /// Unprefixed key of the layout workstation the resident pretends to operate, if any.
    /// </summary>
    static string? PretendPiece(in CharacterHot n, CharacterCold cold) =>
        (CharacterTask)n.Task == CharacterTask.Idle && cold.Ai is
        {
            PretendAt: { Kind: Meitou.Data.World.HomeSpotKind.Workstation, Piece: { } piece },
            Behaviour: Ai.AiBehaviour.Sit or Ai.AiBehaviour.Relax,
        } ? piece : null;

    /// <summary>
    /// Whether a character on the operate task works machine <paramref name="m"/> at <paramref name="site"/> (<see cref="OperatesAt"/>); null
    /// <paramref name="m"/>: a site with no machine record, such as a seat's.
    /// </summary>
    internal static bool OnOperateTask(in CharacterHot n, CharacterCold cold, string site, Machine? m) =>
        n.Task == (byte)CharacterTask.Operate && (m is null ? cold.OperateSite == site : OperatesAt(cold, site, m));

    /// <summary>
    /// The one test of a character operating machine <paramref name="m"/> at <paramref name="site"/>: its operate site, unless it is a "Hauling to"
    /// (124) hauler there that only fills it (<see cref="FillsInputs"/>: the original's Task_FillMachine is no Task_OperateMachine).
    /// </summary>
    internal static bool OperatesAt(CharacterCold cold, string site, Machine m) => cold.OperateSite == site && !FillsInputs(cold, m);

    /// <summary>
    /// Whether a resident stands at training dummy <paramref name="dummy"/> pretend-operating it (<see cref="Ai.AiMind.PretendAt"/>, there as
    /// <see cref="HomePretenders"/> has it).
    /// </summary>
    static bool PretendsAt(in CharacterHot n, CharacterCold cold, Locks.Fixture dummy) =>
        cold.Ai is { PretendAt: { Kind: Meitou.Data.World.HomeSpotKind.Training } spot, Behaviour: Ai.AiBehaviour.Sit }
        && (CharacterTask)n.Task == CharacterTask.Idle && spot.Position == dummy.Position;

    /// <summary>
    /// Calls <paramref name="visit"/> once for each living character currently operating a machine on a task (<see cref="OnOperateTask"/>), passing
    /// <paramref name="state"/> and its machine site id.
    /// </summary>
    internal static void ForEachJobOperator<TState>(World world, TState state, Action<TState, string> visit)
    {
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { OperateSite: { } site } cold) continue;
            if (OnOperateTask(in table.Next[i], cold, site, world.Machines.Find(site))) visit(state, site);
        }
    }

    /// <summary>
    /// The characters operating machine <paramref name="site"/> on a job (task Operate).
    /// </summary>
    internal static int JobOperatorsOf(World world, string site)
    {
        var table = world.Characters;
        var m = world.Machines.Find(site);
        int n = 0;
        foreach (int i in table.Slots(ColdColumn.Operator))
            if (table.Next[i].Alive && table.Cold(i) is { } cold && OnOperateTask(in table.Next[i], cold, site, m)) n++;
        return n;
    }

    /// <summary>
    /// Whether the player-built machine <paramref name="site"/> has power, as its operator needs (<see cref="Powered(World, BuildSite, Machine)"/>);
    /// false for one that is not there.
    /// </summary>
    internal bool Powered(World world, string site) =>
        world.Buildings.Find(site) is { } built && world.Machines.Find(site) is { } m && Powered(world, built, m);

    /// <summary>
    /// The ground distance between two points.
    /// </summary>
    static float Gap(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>
    /// Building slot 59 (<c>isIndoors</c>, <b>Verified</b>) names a building: the machine's record is interior furniture and it was placed in or on
    /// a building, an open roof included (the placement hands the parent's layout and building to the new one whatever its outside byte). Alone it
    /// decides a farm's crop match (<c>FUN_1400dfe10</c>).
    /// </summary>
    static bool InBuilding(MachineData data, BuildSite? site) => data.InteriorFurniture && site is { Parent: not null };

    /// <summary>
    /// <see cref="InBuilding"/> and not under the open sky (the outside byte <c>+0x240</c>, a site's <see cref="BuildSite.Outside"/>): the rule for
    /// the power tick, a light's work and a farm's rain (<c>FUN_1400e5580</c> rains on slot 59 null or that byte set).
    /// </summary>
    static bool IsIndoors(MachineData data, BuildSite? site) => InBuilding(data, site) && site is { Outside: false };

    /// <summary>
    /// Sets <see cref="Machine.Indoors"/> and <see cref="Machine.Roofed"/> of <paramref name="m"/> at <paramref name="site"/>: the game's own answer
    /// (<see cref="IsIndoors"/>), else what the code mods shelter it with (<see cref="Weather.IShelterSource"/>), asked only for the
    /// machines that use it here (<see cref="UsesCover"/>). Any thread.
    /// </summary>
    static void SetCover(World world, Machine m, BuildSite? site)
    {
        bool inside = IsIndoors(m.Data, site);
        var shelter = inside || !UsesCover(m.Data) ? Weather.Shelter.None : world.Shelters.At(world, site?.Position ?? m.Position);

        m.Indoors = inside || shelter == Weather.Shelter.Enclosed;
        m.Roofed = inside || shelter != Weather.Shelter.None;
    }

    /// <summary>
    /// The crop match of <paramref name="farm"/>, machine <paramref name="m"/>'s, at <paramref name="site"/>: full for interior furniture in or on a
    /// building (<see cref="InBuilding"/>), and closed in by a code mod (<see cref="Machine.Indoors"/>, which <see cref="SetCover"/> set); else the
    /// biome's. Any thread.
    /// </summary>
    float CropMatch(Machine m, FarmData farm, BuildSite? site)
    {
        bool inside = InBuilding(m.Data, site) || m.Data.InteriorFurniture && m.Indoors;
        return _resources.CropMatch(farm, m.Position.X, m.Position.Z, inside);
    }

    /// <summary>
    /// Whether a machine of <paramref name="data"/> goes by its cover: a light by day, a farm's and a rain collector's rain. A wind generator asks
    /// with its wind (<see cref="WindSpeedAt"/>).
    /// </summary>
    static bool UsesCover(MachineData data) => data.IsLight || data.Farm is not null || data.Function == MachineData.RainCollectorFunction;

    /// <summary>
    /// The ticks an operator that stands at its machine and does not move is taken to be there without another look on a server.
    /// </summary>
    const int ServerAtSiteTicks = 16;

    /// <summary>
    /// <see cref="AtSite"/> for character slot <paramref name="slot"/>, reusing this tick's answer when the slot's position, path state and target
    /// site have not changed since <see cref="Schedule"/> checked it; on a server a yes stands for <see cref="ServerAtSiteTicks"/>.
    /// </summary>
    bool AtSiteCached(World world, int slot, in CharacterHot n, BuildSite site, Machine m)
    {
        ushort moveFlag = (ushort)(n.Flags & (ushort)MoveFlags.OnItsWay);
        if (slot < _atSiteCache.Length)
        {
            ref readonly var cached = ref _atSiteCache[slot];
            bool stands = cached.Result && world.Settings.Server is not null && !site.Hibernated && world.Tick - cached.Tick < ServerAtSiteTicks;
            if ((stands || cached.Tick == world.Tick) && cached.Position == n.Position && cached.MoveFlag == moveFlag
                && ReferenceEquals(cached.Site, site.Id))
            {
                return cached.Result;
            }
        }

        bool at = AtSite(world, n, site, m, slot);
        if (slot >= _atSiteCache.Length) Array.Resize(ref _atSiteCache, Math.Max(slot + 1, _atSiteCache.Length * 2));
        _atSiteCache[slot] = (world.Tick, n.Position, moveFlag, site.Id, at);
        return at;
    }

    /// <summary>
    /// Whether the operator is at the machine: a turret's gunner at its spot or within the turret's reach (<see cref="TurretReach"/>), a rock's
    /// within <see cref="RockReach"/> of its footprint or stopped at its walk's end (<see cref="AtRockWalkEnd"/>), else within reach of the site; a
    /// gunner also on the turret's floor, a machine's operator at the site's height.
    /// </summary>
    bool AtSite(World world, in CharacterHot n, BuildSite site, Machine m, int slot = -1)
    {
        if (site.Hibernated) return false;
        // Stowed in a carrier's closed space (Meitou, docs/modding.md "Carriers"): only a turret and a seat are used, from within their use
        // range of where they stand now and on the deck's floor (a floor's height limit: with the open ground's, a gunner standing on the
        // ground under the deck manned it); the other machines wait for the deck to open.
        if (site.Stowed)
        {
            float? reach = IsSeat(m) ? m.Data.UseRange
                : m.Data.Function == Meitou.Data.World.ObjectRanges.TurretFunction ? TurretPostOf(site)?.UseRange
                : null;
            return reach is { } range && SiteReach.Within(n, Gap(n.Position, site.Position), range)
                && MathF.Abs(n.Position.Y - site.Position.Y) < SiteReach.HeightLimit(door: false, inBuilding: true);
        }

        // A turret's gunner walks to its spot (once its walk has found it) and mans the turret from its spot or from within the turret's reach
        // (TurretReach: its use range of the marker, doubled when stopped, on the turret's floor; AI::isWithinChoppingRange has no settle slack, and
        // a 150 slack let gunners man turrets from 15 m off, #580).
        if (_turretSpots.TryGetValue(site.Id, out var turret))
        {
            bool stopped = (n.Flags & (ushort)MoveFlags.OnItsWay) == 0;
            bool atSpot = Gap(n.Position, turret.Spot) <= AiSystem.TurretSlack && TurretReach.OnFloor(world, n.Position, turret.Post);
            return atSpot || TurretReach.Within(world, n.Position, turret.Post, stopped);
        }

        // A rock: at its footprint (engine choice, #587: the original's use range of the position marker, doubled when stopped, has a copper
        // rock mined from 100 to 200 off its middle), or stopped where its walk ends (RockGoal): a small rock's walk point stands off its footprint,
        // where the original's iron miner arrives by that use range (50, doubled once stopped).
        if (_naturalBounds.TryGetValue(site.Id, out var rock))
            return SiteReach.Within(n, rock.Gap(n.Position), RockReach) || AtRockWalkEnd(n, site);
        if (IsShopCounter(m)) return AtShopCounter(world, slot, in n, site);

        return AtMachine(world, n, site, m, slot);
    }

    /// <summary>
    /// Standing offset (world units) behind a player shop counter (<c>3469-otto.mod</c>, verified against <c>interiors.level</c>
    /// <c>Node Shopkeeper</c> placements on the local <c>-Z</c> side while customer stools stand on <c>+Z</c>).
    /// </summary>
    const float ShopCounterClerkOffset = 9.0f;

    /// <summary>
    /// Stopped arrival tolerance (world units) when a character finishes walking to a shop counter's clerk spot.
    /// </summary>
    const float ShopCounterStoppedReach = 4.5f;

    /// <summary>
    /// Whether <paramref name="m"/> is a shop counter (<see cref="TownBuildings.ShopFunction"/>).
    /// </summary>
    static bool IsShopCounter(Machine m) => m.Data.Function == Meitou.Data.World.TownBuildings.ShopFunction;

    /// <summary>
    /// Standing position and outward facing yaw for a character manning shop counter <paramref name="site"/>: prefers the rear (<c>-Z</c>) side
    /// facing <c>+Z</c>, falling back to the <c>+Z</c> side facing <c>-Z</c> when the rear side is off the walkable floor (e.g. flush against a wall).
    /// </summary>
    static (Vector3 Position, float Yaw) ShopCounterPose(World world, BuildSite site)
    {
        var q = site.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(site.Rotation) : Quaternion.Identity;
        float forwardYaw = Meitou.Data.World.TownBuildings.YawOf(site.Rotation);
        float limit = SiteReach.HeightLimit(door: false, SiteReach.InBuilding(site));

        var backRaw = site.Position + Vector3.Transform(new Vector3(0f, 0f, -ShopCounterClerkOffset), q);
        if (SiteReach.OnFloor(world.Walkability, backRaw.X, backRaw.Z, site.Position.Y, limit, out float backY))
            return (new Vector3(backRaw.X, backY, backRaw.Z), forwardYaw);

        var frontRaw = site.Position + Vector3.Transform(new Vector3(0f, 0f, ShopCounterClerkOffset), q);
        if (SiteReach.OnFloor(world.Walkability, frontRaw.X, frontRaw.Z, site.Position.Y, limit, out float frontY))
            return (new Vector3(frontRaw.X, frontY, frontRaw.Z), MathF.IEEERemainder(forwardYaw + MathF.PI, MathF.Tau));

        return (new Vector3(backRaw.X, SpotHeight(world, site, backRaw), backRaw.Z), forwardYaw);
    }

    /// <summary>
    /// Whether operator <paramref name="n"/> stands at shop counter <paramref name="site"/>'s clerk spot on the right floor and in the same room.
    /// </summary>
    static bool AtShopCounter(World world, int slot, in CharacterHot n, BuildSite site)
    {
        var (spot, _) = ShopCounterPose(world, site);
        if (!SiteReach.SameFloorOutdoors(world, slot, n, site) && !SiteReach.AtHeight(n, site, spot.Y, door: false)) return false;
        if (SiteReach.InBuilding(site) && !InWorkRoom(world, site, n.Position, spot, out _)) return false;

        float gap = Gap(n.Position, spot);
        if (gap <= DirectSpotReach) return true;

        return (n.Flags & (ushort)MoveFlags.OnItsWay) == 0 && gap <= ShopCounterStoppedReach;
    }

    /// <summary>
    /// Arrival at an ordinary machine. Only the serial operator passes supply a slot for reuse across ticks.
    /// </summary>
    bool AtMachine(World world, in CharacterHot n, BuildSite site, Machine m, int slot)
    {
        // The machine's use range (UseableStuff::getReachRange): from its position marker when it has use nodes (FUN_14059c6d0: the X/Z distance to
        // getPositionMarker), and for one inside a building from the same building's floor as that node (engine choice: the original's worker
        // pressed against the outside of a wall walked round through the door to a bench against the wall's inside, though within reach of its
        // node, #1180); else from its footprint, which stands in for the original's touching the building, also never through a wall: the original
        // has one arrival rule for a bench and a storage (each Building slot FUN_14059c6d0 asks is the same function for both).
        bool door = world.Fixtures.DoorsByBuilding[site.Id].Any();
        bool inside = SiteReach.InBuilding(site);
        var arrival = _arrivals.Check(world, slot, n, site, m, door, inside);
        if (arrival.Known) return true;

        if (UseNodeMarker(world, site, n.Position, SiteReach.HeightLimit(door, inside)) is { } marker)
        {
            if (!SiteReach.Within(n, Gap(n.Position, marker), m.Data.UseRange)) return false;
            if (!SiteReach.AtHeight(n, site, marker.Y, door) && !OnGroundOf(world, slot, n, site)) return false;
            bool usedRoomMap = false;
            if (inside && !InWorkRoom(world, site, n.Position, marker, out usedRoomMap)) return false;

            // The room map can change without a navmesh revision, including when the room first loads (#4605).
            if (!usedRoomMap) _arrivals.Remember(arrival, marker);
            return true;
        }

        // The footprint hull only from the site's room (Perception.SightMap.InRoomOfSite, #2038).
        bool inRoom = world.Sight.InRoomOfSite(site, world.Sight.PlaceAt(n.Position));
        float gap = inRoom ? GapTo(site, n.Position) : SiteReach.Gap(null, site, n.Position);
        if (!SiteReach.Within(n, gap, m.Data.UseRange) || !inRoom && SiteReach.ThroughWall(world, site, n.Position)) return false;
        return SiteReach.AtHeight(n, site, door) || OnGroundOf(world, slot, n, site) || OffFloor(world, n, site);
    }

    /// <summary>
    /// Whether the worker is outdoors at a machine that stands outdoors too, so on its floor whatever the height
    /// (<see cref="SiteReach.SameFloorOutdoors"/>, <see cref="SiteReach.OutdoorSite"/>). Asked only once the height test has failed.
    /// </summary>
    static bool OnGroundOf(World world, int slot, in CharacterHot n, BuildSite site) =>
        SiteReach.SameFloorOutdoors(world, slot, n, site) && SiteReach.OutdoorSite(world, site);

    /// <summary>
    /// Whether a rock's operator stands stopped within <see cref="RockApproach"/> of the rock's position in X/Z, plus <see cref="RockReach"/> for the
    /// snap's clearance step (engine choice): there its walk to the point <see cref="RockGoal"/> aims at has ended.
    /// </summary>
    static bool AtRockWalkEnd(in CharacterHot n, BuildSite site) =>
        (n.Flags & (ushort)MoveFlags.OnItsWay) == 0 && Gap(n.Position, site.Position) <= RockApproach + RockReach;

    /// <summary>
    /// Whether the character is at the player machine of site <paramref name="siteId"/> (<see cref="AtSite"/>); false when there is none.
    /// </summary>
    internal bool AtMachine(World world, in CharacterHot n, string siteId) =>
        world.Machines.Find(siteId) is { } m && Site(world, siteId) is { } site && AtSite(world, n, site, m);

    /// <summary>
    /// Whether the character reaches machine <paramref name="siteId"/> to open its inventory (the loot order 26): its operators' test
    /// (<see cref="AtSite"/>); for a site stowed in a carrier's closed space, whose machine waits but whose storage is still used (docs/modding.md
    /// "Carriers"), where its items move (<see cref="InTradingReach"/>).
    /// </summary>
    internal bool AtInventory(World world, in CharacterHot n, string siteId)
    {
        if (world.Machines.Find(siteId) is not { } m || Site(world, siteId) is not { Hibernated: false } site) return false;

        return site.Stowed ? InTradingReach(site, n.Position) : AtSite(world, n, site, m);
    }

    /// <summary>
    /// The complete site of machine <paramref name="siteId"/> (a player's, a rock's or a town's), whose inventory the loot order (26) opens; null
    /// when there is no such machine.
    /// </summary>
    internal BuildSite? MachineSite(World world, string siteId) =>
        world.Machines.Find(siteId) is not null && Site(world, siteId) is { Complete: true, Hibernated: false } site ? site : null;

    /// <summary>
    /// Where a character at <paramref name="from"/> walks to reach machine <paramref name="siteId"/>, as its operators do (<see cref="GoalOf"/>); null
    /// when there is no such machine.
    /// </summary>
    internal Vector3? MachineGoal(World world, string siteId, Vector3 from) =>
        world.Machines.Find(siteId) is { } m && Site(world, siteId) is { } site ? GoalOf(world, site, m, from) : null;

    /// <summary>
    /// A character stopped within reach of a site whose height has no floor (furniture placed on an upper storey the navmesh lacks, #388: a Hub
    /// house's storages): its walk gets no nearer, so it counts as there (engine choice; the original's floor test passes on the same floor only).
    /// </summary>
    static bool OffFloor(World world, in CharacterHot n, BuildSite site) =>
        (n.Flags & (ushort)MoveFlags.OnItsWay) == 0
        && world.Walkability.FloorNear(site.Position.X, site.Position.Z, site.Position.Y, MovementSystem.FloorSlack) is null;

    /// <summary>
    /// The X/Z gap from <paramref name="from"/> to a site (<see cref="SiteReach.Gap"/>). A rock's BUILDING footprint is not scaled like the rock, so
    /// a rock is measured to its mesh's footprint as placed (engine choice; a circle of its longest half-extent left miners standing off a long
    /// rock's side), else to its position.
    /// </summary>
    float GapTo(BuildSite site, Vector3 from)
    {
        if (!IsNatural(site.Id)) return SiteReach.Gap(Settings.EdgeGap, site, from);
        return _naturalBounds.TryGetValue(site.Id, out var rock) ? rock.Gap(from) : SiteReach.Gap(null, site, from);
    }

    /// <summary>
    /// The yaw from <paramref name="n"/> to a site: a rock's bounds centre (engine choice, as <see cref="GapTo"/>: a rock's origin can lie off its
    /// pile, so facing it turned miners away), else its position.
    /// </summary>
    float FacingTo(in CharacterHot n, BuildSite site)
    {
        var at = _naturalBounds.TryGetValue(site.Id, out var rock) ? rock.Flat : new Vector2(site.Position.X, site.Position.Z);
        return StrictMathF.Atan2(at.X - n.Position.X, at.Y - n.Position.Z);
    }

    /// <summary>
    /// Registers the operate, haul and prospect tasks with the task step, and the walk of order 136 (<see cref="CorpseOrders"/>).
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        tasks.Register(CharacterTask.Operate, this);
        tasks.Register(CharacterTask.Haul, this);
        tasks.Register(CharacterTask.Prospect, this);
        tasks.Register(TaskType.FeedCorpseIntoMachine, (ITaskHandler)CorpseOrders);
    }

    /// <summary>
    /// Operating <see cref="TaskRequest.Site"/> (rows 87, 97, 146, the jobs 152 and 234, the implicit sitting 275), a haul trip to the storage
    /// <see cref="TaskRequest.Site"/> (124, the implicit ditching 242), or prospecting where the character stands (150).
    /// </summary>
    void ITaskHandler.Start(World world, int slot, in TaskRequest request)
    {
        if (request.Task == CharacterTask.Prospect)
        {
            ProspectStart(world, slot);
            return;
        }

        // A new operate or haul start (an order, a list job, the same handler's task again, which ends nothing) drops the last implicit job's timers.
        var cold = world.Characters.Cold(slot)!;
        cold.ImplicitCommitUntil = 0;
        cold.ImplicitTaskUntil = 0;

        var site = Site(world, request.Site!)!;
        var m = Ensure(world, site)!;
        if (request.Task == CharacterTask.Haul) StartHaulTrip(world, slot, site, m, ditch: request.Row == TaskType.DitchAllResources);
        else Begin(world, slot, site, m);
    }

    /// <summary>
    /// An operator, hauler or prospector that another task replaces or the Stop order ends lets go of its machine, trip or progress (the task it goes
    /// back to is the new start's).
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason)
    {
        var cold = world.Characters.Cold(slot)!;
        if (task == CharacterTask.Prospect)
        {
            cold.Prospecting = null;
            return;
        }

        ClearOperateState(world, slot, cold);
    }

    /// <summary>
    /// Releases any reserved shared furniture node and clears all operate/haul runtime fields on <paramref name="cold"/>.
    /// </summary>
    static void ClearOperateState(World world, int slot, CharacterCold cold)
    {
        if (cold.OperateSite is { } oldSite) world.Furniture.Release(oldSite, world.Characters.IdOf(slot));
        cold.OperateSite = null;
        cold.ImplicitCommitUntil = 0;
        cold.ImplicitTaskUntil = 0;
        cold.HaulSite = null;
        cold.HaulFetch = null;
        cold.Operating = false;
        cold.OperateClipStart = null;
        cold.CoworkersSince = null;
        cold.WaitGoal = null;
        cold.OperateWalkSent = false;
        cold.HaulTo = null;
        cold.HaulItem = null;
    }

    /// <summary>
    /// Starts the operate task at the site: the character stands, takes the task and walks to the machine.
    /// </summary>
    void Begin(World world, int slot, BuildSite site, Machine m)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (cold.OperateSite is { } prevSite && prevSite != site.Id) world.Furniture.Release(prevSite, table.IdOf(slot));
        ref var n = ref table.Next[slot];
        TaskStart.Stand(table, slot);
        table.SetTask(slot, CharacterTask.Operate);
        n.Mode = MoveStart.Start(cold);
        n.TaskTime = 0;
        cold.OperateSite = site.Id;

        // A gunner holds "combatstance" (Verified, Task_UseTurret FUN_1403474f0), not its functionality's clip.
        cold.OperateClip = m.Data.Function == Meitou.Data.World.ObjectRanges.TurretFunction ? TurretClip : m.Data.Animation;
        cold.OperateClipStart = null;
        cold.CoworkersSince = null;
        cold.WaitGoal = null;
        cold.PathFailed = false;
        cold.OperateWalkSent = false;
        cold.OperateTool = m.Data.Tool;
        cold.OperateToolHeld = false;
        cold.OperateFunctionality = m.Data.Function == Meitou.Data.World.ObjectRanges.TurretFunction ? null : m.Data.Functionality;
        cold.OperateHungerRate = m.Data.HungerRate;
        cold.OperateStat = m.Data.Stat;
        cold.HaulSite = null;
        cold.HaulFetch = null;
        cold.Operating = false;
        cold.HaulTo = null;
        cold.HaulItem = null;

        // Row 152's plan is 93 (Task_FillMachine) into the target storage or machine: when the hauler already carries output that a target takes
        // (state 67 already met), go straight there instead of walking back to the automatic machine to take more (#1812).
        bool autoHaul = cold.Running is { Row: TaskType.OperateAutomaticMachinery } && !AutoHaulDropped(cold, site.Id);
        if (autoHaul && OutputStorage(world, site, m, cold, n.Position, RunningJobReach(cold)) is { } carryInto)
        {
            Go(cold, carryInto, null);
        }
        else if (TryOwnSpot(world, slot, site, m, out var spot, out bool registered, claim: true))
        {
            if (!SetsOutFirst(world, slot, cold, n.Position, site, m, autoHaul) && !AtWork(world, slot, in n, cold, site, m, in spot))
                WalkToSite(ref n, cold, site, spot.At);
        }
        else if (registered)
        {
            End(world, slot);
            return;
        }
        else if (!SetsOutFirst(world, slot, cold, n.Position, site, m, autoHaul) && !AtSite(world, n, site, m))
        {
            WalkToSite(ref n, cold, site, GoalOf(world, site, m, n.Position));
        }

        _sweep = true;
    }

    /// <summary>
    /// Ends the task of a job, an operator's or a haul trip by itself (serial phases; <see cref="TaskEnd.Done"/>): the character stands idle and the
    /// decision step decides it again. A follow job's follow ends with it (its <see cref="CharacterCold.FollowOrder"/> is dropped).
    /// </summary>
    static void End(World world, int slot)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var task = (CharacterTask)table.Next[slot].Task;
        bool followJob = PermaJobs.ListJob(cold, task) is { } job && PermaJobs.Follows(job.Row);
        if (followJob) cold.FollowOrder = CharacterId.None;
        if (followJob || task is CharacterTask.Operate or CharacterTask.Haul or CharacterTask.Sleep) TaskStart.End(world, slot, TaskEnd.Done);
        ClearOperateState(world, slot, cold);
    }

    /// <summary>
    /// A hauler's walk: to the loose item it fetches, else to its leg's machine; the trip ends when that is gone or the hauler cannot work.
    /// </summary>
    void HaulWalk(World world, int slot, ref CharacterHot n, CharacterCold cold, float dt)
    {
        if (cold.HaulItem is { } item)
        {
            ApproachLoose(world, slot, ref n, cold, item, dt);
            return;
        }

        if (Lingers(cold)) return;
        if (cold.HaulSite is { } to && Site(world, to) is { Complete: true } leg && world.Machines.Find(to) is { } legMachine && Able(cold))
            Approach(world, slot, ref n, cold, leg, legMachine, dt);
        else End(world, slot);
    }

    /// <summary>
    /// The per-tick walk of the operators to their machines (the job ends for one whose machine is gone).
    /// </summary>
    public void Schedule(World world)
    {
        // The jobs are the decision step's (RegisterSources); with no machine a sleeper of the "Sleep when injured" option still lets go of its bed
        // here once up.
        if (world.Machines.Count == 0 && !_sweep && !(Beds is not null && world.Fixtures.Count > 0 && SquadAiRules.AnyFollow(world, SquadAi.Sleep)))
            return;

        var table = world.Characters;
        var tasks = table.NextTaskColumn;
        var operators = table.ColumnOf(ColdColumn.Operator);
        int highWater = table.HighWater;
        float dt = world.TickSeconds;
        for (int i = 0; i < highWater; i++)
        {
            byte task = tasks[i];
            if (task == HotColumns.DeadTask || task == (byte)CharacterTask.Sleep) continue;
            if (task != (byte)CharacterTask.Haul && task != (byte)CharacterTask.Operate && operators[i] == 0)
                continue;

            ref var n = ref table.Next[i];
            if (!n.Alive) continue;

            var cold = table.Cold(i)!;
            if (n.Task == (byte)CharacterTask.Haul)
            {
                HaulWalk(world, i, ref n, cold, dt);
                continue;
            }

            if (cold.OperateSite is not { } id)
            {
                // A hauler an order took off its job.
                if (cold.HaulSite is not null) { cold.HaulSite = null; cold.HaulFetch = null; }
                continue;
            }

            id = CanonicalOperateSite(world, cold, id);
            if (n.Task != (byte)CharacterTask.Operate)
            {
                ClearOperateState(world, i, cold);
                if (cold.StaggeredUntil > world.Tick) continue;   // a stagger interrupts the work
                continue;
            }

            var site = Site(world, id);
            var m = world.Machines.Find(id);
            if (site is not { Complete: true } || m is null || !Able(cold))
            {
                End(world, i);
                continue;
            }

            // A hauling operator walks to its storage instead.
            if (Hauling(world, cold) is { } haul) (site, m) = haul;
            Approach(world, i, ref n, cold, site, m, dt);
        }

        if (world.Machines.Count == 0) _sweep = false;
    }

    /// <summary>
    /// Moves an operator's natural rock site onto the zone-saved building standing at that rock (<see cref="CanonicalSiteId"/>); the site id it
    /// works at.
    /// </summary>
    string CanonicalOperateSite(World world, CharacterCold cold, string id)
    {
        if (!IsNatural(id)) return id;

        string canonical = CanonicalSiteId(world, id);
        if (!ReferenceEquals(canonical, id)) cold.OperateSite = canonical;
        return canonical;
    }

    /// <summary>
    /// Walks a character to a building: at it, its path is dropped; else a path is asked for, again every <see cref="PursuitSystem.RepathSeconds"/>
    /// while it has none. A walk with no way there is the task's end (<see cref="Impossible"/>).
    /// </summary>
    void Approach(World world, int i, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, float dt)
    {
        const ushort path = (ushort)MoveFlags.AnyPath;
        if (m.Data.Function == Meitou.Data.World.ObjectRanges.TurretFunction) FindTurretSpot(world, ref n, cold, site, m);

        bool haulingToOther = cold.HaulSite is not null;
        WorkSpot spot = default;
        bool registered = false;
        bool hasSpot = !haulingToOther && TryOwnSpot(world, i, site, m, out spot, out registered, claim: true);
        if (!haulingToOther && registered && !hasSpot)
        {
            End(world, i);
            return;
        }

        // Check a failed path before AtWork's stopped-walk arrival so an unreachable wall or gate never snaps the worker across it.
        if (hasSpot && cold.OperateWalkSent && (n.Flags & path) == 0 && cold.PathFailed)
        {
            Impossible(world, i, cold, site);
            return;
        }

        if (hasSpot ? AtWork(world, i, in n, cold, site, m, in spot) : AtSiteCached(world, i, n, site, m))
        {
            StopWalk(ref n, cold);
            return;
        }

        if ((n.Flags & path) != 0) return;
        if (cold.PathFailed || WalkEndedShort(in n, cold, m))
        {
            Impossible(world, i, cold, site);
            return;
        }

        n.TaskTime -= dt;
        if (n.TaskTime > 0) return;
        WalkToSite(ref n, cold, site, hasSpot ? spot.At : GoalOf(world, site, m, n.Position));
        n.Mode = MoveStart.Start(cold);
        n.TaskTime = PursuitSystem.RepathSeconds;
    }

    /// <summary>
    /// Whether the walk of an implicit sitter (275) followed its path to the end and stands short of the seat, which nothing leads to: impossible as
    /// one with no path is (<c>FUN_14059c6d0</c>, <b>Verified</b>), so it takes another seat instead of standing there. Not one held at a
    /// locked door on its way (<see cref="MoveFlags.OnItsWay"/>).
    /// </summary>
    static bool WalkEndedShort(in CharacterHot n, CharacterCold cold, Machine m) =>
        IsSeat(m) && cold.OperateWalkSent && (n.Flags & (ushort)MoveFlags.OnItsWay) == 0
        && cold.Running is { Implicit: true, Row: TaskType.SitAround };

    /// <summary>
    /// Finds a turret's gunner spot for its operator's walk the first time, and again while the one found lay on the open-ground stand-in of a zone
    /// whose navmesh was not loaded yet (#1422: such a spot was on the terrain under a wall's turret, and the gunner walked there and manned it from
    /// the foot of the wall); a walk under way to the old spot is sent to the new one.
    /// </summary>
    void FindTurretSpot(World world, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m)
    {
        bool known = _turretSpots.TryGetValue(site.Id, out var old);
        if (known && !old.Provisional) return;

        var spot = GoalOf(world, site, m, n.Position);
        if (known && spot != old.Spot && (n.Flags & (ushort)MoveFlags.AnyPath) != 0) WalkToSite(ref n, cold, site, spot);
    }

    /// <summary>
    /// "Task impossible: X can't get to Y" (<c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c> -> <c>FUN_140796ed0</c>, <b>Verified</b>,
    /// docs/game/buildings-production.md "Arrival"): the walk ended with no way to the building, so the building is ignored for
    /// <see cref="ConstructionSystem.UnreachableSeconds"/> and the task ends (the AI's re-think flag, <c>FUN_14001953d</c>); the job is tried again
    /// later.
    /// </summary>
    void Impossible(World world, int i, CharacterCold cold, BuildSite site)
    {
        cold.PathFailed = false;
        cold.NoteUnreachable(site.Id, world.Tick + (long)MathF.Ceiling(ConstructionSystem.UnreachableSeconds / world.TickSeconds));
        End(world, i);
    }

    /// <summary>
    /// The beat a worker stands at the end of a leg (a pick-up, a fill, a drop-off) before it sets off on the next: a walk left to end by itself
    /// set the idle wait of a finished path (5 to 10 s), and none at all looked mechanical.
    /// </summary>
    internal const float StepPauseSeconds = 0.5f;

    /// <summary>
    /// Stops a worker's walk where it stands (its path and any pending request dropped) and sets its wait to <see cref="StepPauseSeconds"/>, so its
    /// next leg starts after that beat.
    /// </summary>
    static void StopWalk(ref CharacterHot n, CharacterCold cold)
    {
        const ushort path = (ushort)MoveFlags.AnyPath;
        if ((n.Flags & path) != 0)
        {
            n.Flags = (ushort)(n.Flags & ~path);
            n.PathCursor = 0;
            cold.PathRequest = 0;
        }

        n.TaskTime = StepPauseSeconds;
    }

    #endregion

    #region The tick

    /// <summary>
    /// The number of the nearest town of <paramref name="cold"/>'s faction whose radius holds <paramref name="at"/>, 0 for none. A method of its own:
    /// lambdas capturing the operator in the loop over every character made a closure per character each tick.
    /// </summary>
    static int NearestOwnTown(World world, CharacterCold cold, Vector2 at)
    {
        int best = 0;
        float bestD2 = float.MaxValue;
        foreach (var t in world.Buildings.Towns)
        {
            if (world.Buildings.IsTownHibernated(t.Number)) continue;
            var centre = new Vector2(t.Position.X, t.Position.Z);
            float d2 = Vector2.DistanceSquared(centre, at);
            if (t.Owner != cold.Faction || d2 > t.Radius * t.Radius || d2 >= bestD2) continue;
            (best, bestD2) = (t.Number, d2);
        }

        return best;
    }

    /// <summary>
    /// Enables simulation sub-span diagnostics when <c>MEITOU_SIM_DIAG=1</c>.
    /// </summary>
    static readonly bool SimDiag = Environment.GetEnvironmentVariable("MEITOU_SIM_DIAG") == "1";

    /// <summary>
    /// The serial step: prospecting, the sync and the errands, the operator counts and the research bench, the town workers and obedient slaves; then
    /// the farms, the machines' own work and every operator's step, the power, and the work count (<see cref="MachineRegistry.Worked"/>).
    /// </summary>
    public void SlowWorld(World world)
    {
        if (world.LoadingScreen && !_warmedForPlay) WarmForPlay(world);

        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        ProspectStep(world);
        Sync(world);
        Errands(world);
        foreach (var faction in world.Players.Factions)
        {
            faction.Research.Rate = 0;
        }

        ResetOperators(world);
        long tPreTm = SimDiag ? Stopwatch.GetTimestamp() : 0;
        TownMachines(world);
        long tTm = SimDiag ? Stopwatch.GetTimestamp() : 0;
        TownWorkers(world, world.TickSeconds);
        HomePretenders(world, world.TickSeconds);
        RaiseBenchLevels(world);
        long tPreMach = SimDiag ? Stopwatch.GetTimestamp() : 0;

        if (world.Machines.Count == 0)
        {
            if (SimDiag) LogSlowWorld(world, t0, tPreTm, tTm, tPreMach, tPreMach, tPreMach, tPreMach);
            return;
        }

        float dt = world.TickSeconds;
        RefreshCraftBills(world);
        long machinesBefore = world.Machines.Version;
        FrontUnheld(world);
        StepMachines(world, dt);
        OperatorsStep(world, dt);
        if (world.Machines.Version != machinesBefore) RefreshCraftBills(world);
        long tPrePower = SimDiag ? Stopwatch.GetTimestamp() : 0;
        PowerTick(world, dt);
        long tPower = SimDiag ? Stopwatch.GetTimestamp() : 0;
        TouchWorkedResearch(world);
        world.Machines.Work();
        if (SimDiag) LogSlowWorld(world, t0, tPreTm, tTm, tPreMach, tPrePower, tPower, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Logs a sub-span breakdown of <see cref="SlowWorld"/> when <see cref="SimDiag"/> is set and elapsed time &gt;= 0.5 ms.
    /// </summary>
    static void LogSlowWorld(World world, long t0, long tPreTm, long tTm, long tPreMach, long tPrePower, long tPower, long tEnd)
    {
        double toMs = 1000.0 / Stopwatch.Frequency;
        double totalMs = (tEnd - t0) * toMs;
        if (totalMs < 0.5) return;

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"simdiag   prod.slow tick={world.Tick} machines={world.Machines.Count} total={totalMs:F2}ms pre={(tPreTm - t0) * toMs:F2} tm={(tTm - tPreTm) * toMs:F2} tw={(tPreMach - tTm) * toMs:F2} mach={(tPrePower - tPreMach) * toMs:F2} pwr={(tPower - tPrePower) * toMs:F2} work={(tEnd - tPower) * toMs:F2}"));
    }

    /// <summary>
    /// The best tech level of a complete research bench of each human faction this tick (by <see cref="PlayerFaction.Ordinal"/>).
    /// </summary>
    int[] _benchLevels = [];

    /// <summary>
    /// The machines that had an operator last tick; no other has <see cref="Machine.LastOperators"/> above 0.
    /// </summary>
    List<Machine> _operatedLast = [];

    /// <summary>
    /// The machines with an operator so far this tick (<see cref="CountOperators"/>).
    /// </summary>
    List<Machine> _operated = [];

    /// <summary>
    /// Sets how many characters work <paramref name="m"/> this tick: the one way to raise <see cref="Machine.Operators"/>, so
    /// <see cref="ResetOperators"/> knows the machines to clear.
    /// </summary>
    void CountOperators(Machine m, int count)
    {
        if (m.Operators == 0 && count > 0) _operated.Add(m);

        m.Operators = count;
    }

    /// <summary>
    /// Moves each machine's operator count to last tick's and clears it, and notes the best tech level of each human faction's complete research
    /// benches in <see cref="_benchLevels"/>.
    /// </summary>
    void ResetOperators(World world)
    {
        int factions = world.Players.Factions.Count;
        if (_benchLevels.Length != factions) _benchLevels = new int[factions];
        else Array.Clear(_benchLevels);

        foreach (var m in _operatedLast) m.LastOperators = 0;

        foreach (var m in _operated)
        {
            m.LastOperators = m.Operators;
            m.Operators = 0;
            m.FarmerSkillTotal = 0;
        }

        (_operatedLast, _operated) = (_operated, _operatedLast);
        _operated.Clear();

        foreach (var m in world.Machines.ResearchBenches)
        {
            if (BenchOwner(world, m) is { } owner)
                _benchLevels[owner.Ordinal] = Math.Max(_benchLevels[owner.Ordinal], m.Data.TechLevel);
        }
    }

    /// <summary>
    /// Raises each human faction's bench level to its best bench's. Raise-only (FUN_140834390): losing the best bench does not lower the level; it
    /// starts at 0 with the research state and on a load.
    /// </summary>
    void RaiseBenchLevels(World world)
    {
        foreach (var faction in world.Players.Factions)
        {
            var research = faction.Research;
            if (_benchLevels[faction.Ordinal] <= research.BenchLevel) continue;

            research.BenchLevel = _benchLevels[faction.Ordinal];
            ResearchViewOf(faction).Published = null;
        }
    }

    /// <summary>
    /// Notes a change in each faction's research that has a queue and had a bench worked this tick (its progress shows).
    /// </summary>
    void TouchWorkedResearch(World world)
    {
        foreach (var faction in world.Players.Factions)
        {
            if (faction.Research.Queue.Count > 0 && _researchWork[faction.Ordinal] > 0) faction.Research.Touch();
        }
    }

    /// <summary>
    /// The ticks a server takes over every machine's own step and power state, which a big world's thousands of machines make a walk through cold
    /// memory: each is stepped once in this many ticks, by as many ticks' time.
    /// </summary>
    const int ServerMachineTicks = 4;

    /// <summary>
    /// Steps the machines that work by themselves (<see cref="MachineRegistry.Steppable"/>): all of them, on a server the
    /// <see cref="ServerMachineTicks"/>th part whose turn it is.
    /// </summary>
    void StepMachines(World world, float dt)
    {
        int parts = world.Settings.Server is null ? 1 : ServerMachineTicks;
        var machines = world.Machines.Steppable;
        for (int i = (int)(world.Tick % parts); i < machines.Count; i += parts) StepMachine(world, machines[i], dt * parts);
    }

    /// <summary>
    /// Steps a farm, clears an attended producer's blocked status, or advances an unattended producer or furnace, resolving the machine's site and
    /// live check at most once.
    /// </summary>
    void StepMachine(World world, Machine m, float dt)
    {
        bool hasFarm = m.Farm is not null;
        bool clearBlocked = m.Data.IsProducer && !m.Data.Unattended && m.Output is not null;
        bool unattended = m.Data.Unattended && m.Data.IsProducer;
        bool furnace = !unattended && m.Data.IsFurnace && m.Storage is not null;
        if (!hasFarm && !clearBlocked && !unattended && !furnace) return;

        BuildSite? site = null;
        bool live = false, checkedLive = false;
        if (hasFarm) StepFarm(world, m, dt, ref site, ref live, ref checkedLive);

        // A machine that takes operators clears its blocked status by itself (Verified, ProductionBuilding::vfunc_28 FUN_14029ad90, when +0x3a9
        // is set): output full (1) -> 2 once room opens, empty input (0) -> 2 once filled; an operator's step sets it again if still blocked.
        if (clearBlocked && IsLiveComplete(world, m, ref site, ref live, ref checkedLive))
        {
            var held = m.Output!;
            if (m.Status == 1 && !held.Full) m.Status = 2;
            if (m.Status == 0 && !m.HasEmptyInputs) m.Status = 2;
        }

        // An unattended machine works with nobody at it at skill factor 1 (Verified, ProductionBuilding::vfunc_28 calls slot 150 when +0x3a9 is
        // clear); a furnace burns and its metal is kept current.
        if (unattended)
        {
            if (IsLiveComplete(world, m, ref site, ref live, ref checkedLive)) ProduceStep(world, m, 1, dt);
        }
        else if (furnace)
        {
            if (m.Burning && IsLiveComplete(world, m, ref site, ref live, ref checkedLive)) FurnaceStep(world, m, dt);

            KeepMetal(world, m, m.Storage!);
        }
    }

    /// <summary>
    /// Resolves <paramref name="m"/>'s <see cref="BuildSite"/> and checks whether it is complete and live at most once per machine step.
    /// </summary>
    bool IsLiveComplete(World world, Machine m, ref BuildSite? site, ref bool live, ref bool checkedLive)
    {
        if (!checkedLive)
        {
            checkedLive = true;
            site = Site(world, m);
            live = site is { Complete: true } && Live(world, m);
        }

        return live;
    }

    /// <summary>
    /// One live farm's growth step; one back in a loaded zone after over an hour first catches up.
    /// </summary>
    void StepFarm(World world, Machine m, float dt, ref BuildSite? site, ref bool live, ref bool checkedLive)
    {
        var farm = m.Farm!;
        if (world.Offline.FrozenSite(world, m.Site))
        {
            // Keep the catch-up clock current so a reconnect cannot grow a crop for the offline hours.
            farm.LiveHours = world.GameHours;
            return;
        }

        if (!IsLiveComplete(world, m, ref site, ref live, ref checkedLive)) return;

        // A farm back in a loaded zone after over an hour catches up (Verified, FarmBuilding::loadFromSerialise FUN_1400e3de0).
        if (!UnloadedProduction && world.GameHours - farm.LiveHours > 1)
            TimeSkip(world, m, (float)(world.GameHours - farm.LiveHours), !world.Players.IsPlayed(site!.Owner));

        farm.LiveHours = world.GameHours;
        FarmTick(world, m, dt, WateredFarAway(world, m, site!));
    }

    /// <summary>
    /// Whether a farm grows as if watered: with <see cref="UnloadedProduction"/>, an NPC farm outside the active zones, as the original's catch-up
    /// treats one there (<c>timeSkip</c> with ignoreWater for a farm the player does not own), so a dry town farm grows while the player is away.
    /// </summary>
    bool WateredFarAway(World world, Machine m, BuildSite site) =>
        UnloadedProduction && !world.Players.IsPlayed(site.Owner) && !InActiveZone(world, m);

    /// <summary>
    /// Every hauler's and operator's step, in slot order; the research contributions made add to <see cref="_researchWork"/>.
    /// </summary>
    void OperatorsStep(World world, float dt)
    {
        var table = world.Characters;
        foreach (int i in table.TaskSlots(CharacterTask.Haul, CharacterTask.Operate))
        {
            ref var n = ref table.Next[i];
            if (!n.Alive) continue;
            if (n.Task == (byte)CharacterTask.Haul)
            {
                HaulStep(world, i);
                continue;
            }

            if (n.Task == (byte)CharacterTask.Operate) Operate(world, i, ref n, dt, _researchWork);
        }
    }

    /// <summary>
    /// Clears the research contributions of this tick (<see cref="_researchWork"/>), one count per human faction.
    /// </summary>
    void ClearResearchWork(World world)
    {
        int factions = world.Players.Factions.Count;
        if (_researchWork.Length != factions) _researchWork = new int[factions];
        else Array.Clear(_researchWork);
    }

    /// <summary>
    /// One operator's step: the job ends without its machine or when it can't work; a haul under way goes on; at the machine, a rock becomes the
    /// faction's, then the turret, dummy, seat or automatic machine is used, else the machine is worked.
    /// </summary>
    void Operate(World world, int i, ref CharacterHot n, float dt, int[] contributions)
    {
        var cold = world.Characters.Cold(i)!;
        if (cold.OperateSite is not { } id || Site(world, id) is not { Complete: true } site
            || WorkFrozen(world, site) || world.Machines.Find(id) is not { } m || !Able(cold))
        {
            End(world, i);
            return;
        }

        // A machine needing no operator ends his trip and walk (row 87's 73); a "Hauling to" filler fills while the input takes more.
        cold.Operating = false;
        bool idle = NoOperatorNeeded(world, m) && !FillsInputs(cold, m);
        if (Hauling(world, cold) is { } haul)
        {
            cold.OperateToolHeld = false;
            cold.OperateClipStart = null;
            cold.CoworkersSince = null;
            cold.WaitGoal = null;
            if (cold.HaulFetch is not null && idle)
            {
                End(world, i);
                return;
            }

            if (!AtSiteCached(world, i, n, haul.Site, haul.Machine)) return;

            // The walk stops at the storage, as a hauler's does (StopWalk), so the walk back starts after the beat.
            bool empty = HaulAt(world, cold, n.Position, site, m, haul.Machine);
            StopWalk(ref n, cold);
            if (empty) FetchElsewhere(world, i, cold, n.Position, site, m);
            return;
        }

        bool hasSpot = TryOwnSpot(world, i, site, m, out var ownSpot, out bool registered, claim: true);
        if (registered && !hasSpot)
        {
            End(world, i);
            return;
        }

        WorkSpot? spot = hasSpot ? ownSpot : null;
        bool arrived = hasSpot ? AtWork(world, i, in n, cold, site, m, in ownSpot) : AtSiteCached(world, i, n, site, m);
        if (!arrived)
        {
            cold.OperateClipStart = null;
            cold.CoworkersSince = null;
            cold.WaitGoal = null;
            if (idle) End(world, i);
            return;
        }

        // Task_OperateMachine's start (slot 1, FUN_14035b430) attaches the special tool, its end (slot 3, FUN_140347350) takes it off.
        cold.OperateToolHeld = true;

        ClaimRock(world, cold, site);

        if (UseSpecial(world, i, ref n, cold, site, m, dt, spot)) return;
        if (Settings.AutoHaul && StartHaul(world, cold, n.Position, site, m)) return;

        // A full output still there after the haul's take, an empty input nobody can fill, or nothing to work on ends the operating (the plan step
        // on 87's !63, !62 and 73): the order leaves, a job is blocked (#2084, #3292).
        if (NoOperatorNeeded(world, m) || IsOutputFull(m) || EmptyUnfilled(world, site, m, cold, RunningJobReach(cold)))
        {
            End(world, i);
            return;
        }

        if (hasSpot && AwaitsCoworkers(world, i, ref n, cold, site, m, in ownSpot)) return;

        WorkMachine(world, i, ref n, cold, site, m, dt, contributions, spot);
    }

    /// <summary>
    /// Whether no work is done at <paramref name="site"/> while its owner, or an inn unit's tenant, is away
    /// (<see cref="OfflineProtection.FrozenSite(World, string)"/>). A rock outside a player town records its last miner's faction, but is not part of
    /// that faction's frozen base.
    /// </summary>
    static bool WorkFrozen(World world, BuildSite site) =>
        world.Offline.FrozenSite(world, site.Id, site) && (site.Town != 0 || !IsNatural(site.Id));

    /// <summary>
    /// What a player is told whose order or item move a frozen site refuses (<see cref="WorkFrozen"/>): whose absence keeps it shut.
    /// </summary>
    string? OwnerOffline(World world, BuildSite site) => AbsentHolder(world, site) is { } holder
        ? new JobStuck(JobStuckKind.OwnerOffline, holder).Text
        : null;

    /// <summary>
    /// The name of the clan whose absence freezes <paramref name="site"/>: an inn unit's tenant, else the owner; null when it is no player's.
    /// </summary>
    string? AbsentHolder(World world, BuildSite site)
    {
        int holder = world.Players.InnRentals.TenantOfSite(site.Id) is >= 0 and var tenant ? tenant : site.Owner;
        return _towns is { } data && world.Players.Of(holder) is { } clan ? Factions.ClanMembership.FactionLabel(data, clan) : null;
    }

    /// <summary>
    /// Whether the site named by <paramref name="command"/> is suspended, so nothing goes in or out of it; tells the player when it is for its
    /// owner's absence.
    /// </summary>
    bool RefusedFrozen(World world, SimCommand command, string id)
    {
        if (!world.Offline.FrozenSite(world, id)) return false;
        if (Site(world, id) is { } site && WorkFrozen(world, site) && OwnerOffline(world, site) is { } why) world.Post(command, why);

        return true;
    }

    /// <summary>
    /// A rock (an "is foliage" building) becomes the operator's faction's once a player character works it, and joins a player town whose area
    /// holds it (Task_OperateMachine slot 1, FUN_14035b430, the town by its radius here).
    /// </summary>
    void ClaimRock(World world, CharacterCold cold, BuildSite site)
    {
        if (!world.Players.IsPlayed(cold.Faction) || site.Owner == cold.Faction || !IsNatural(site.Id)) return;

        site.Owner = cold.Faction;
        site.Town = NearestOwnTown(world, cold, new Vector2(site.Position.X, site.Position.Z));
        _workedRocks[site.Id] = site;
        world.Buildings.RockClaimed();
    }

    /// <summary>
    /// The use of a machine that is not worked for output (one its "Hauling to" hauler fills, a turret, a training dummy, a seat, an automatic
    /// machine); false for any other.
    /// </summary>
    bool UseSpecial(World world, int i, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, float dt, WorkSpot? spot)
    {
        // A machine worked by hand whose "Hauling to" (124) hauler stands at it, an operable one or not: it fills the inputs and works nothing.
        if (FillsInputs(cold, m))
        {
            Fill(world, ref n, cold, site, m);
            return true;
        }

        // A turret: manned, facing it; the combat system fires it (docs/simulation.md "Combat", turrets). Its gunner counts as an operator, so it
        // draws its power.
        if (m.Data.Function == Meitou.Data.World.ObjectRanges.TurretFunction)
        {
            // A broken turret or one already at capacity makes manning impossible (Task_UseTurret FUN_1403474f0): the job ends.
            if (m.Broken || m.Operators >= m.Data.MaxOperators)
            {
                End(world, i);
                return true;
            }

            if (n.Velocity.X == 0 && n.Velocity.Z == 0) n.Yaw = FacingTo(n, site);
            CountOperators(m, m.Operators + 1);
            cold.Operating = true;
            cold.UseSkill(StatsEnumerated.Turrets, world.Tick);
            return true;
        }

        // A training dummy: the user trains the building's stat (docs/game/ai-tasks.md "Finders of the jobs").
        if (m.Data.IsTraining)
        {
            Train(world, i, ref n, cold, site, m, dt, spot);
            return true;
        }

        // A chair, throne, or shop counter: no machine work.
        if (!m.Data.Operable)
        {
            if (IsShopCounter(m))
            {
                if (m.Operators >= 1)
                {
                    End(world, i);
                    return true;
                }

                var (clerkPos, clerkYaw) = ShopCounterPose(world, site);
                if (Gap(n.Position, clerkPos) <= DirectSpotReach) n.Position = clerkPos;
                n.Velocity = default;
                n.Yaw = clerkYaw;
                cold.OperateToolHeld = false;
                CountOperators(m, m.Operators + 1);
                return true;
            }

            if (IsSeat(m) && spot is null && SeatOccupied(world, site))
            {
                End(world, i);
                return true;
            }

            Settle(world, i, ref n, cold, site, m, spot);
            OperatingXp(world, cold, m.Data.Stat, dt);
            SitTimer(world, i, cold);
            return true;
        }

        // An automatic machine (152): its hauler fills its inputs and carries its output away; the machine works by itself.
        if (!m.Data.IsAutomatic) return false;

        Haul(world, i, ref n, cold, site, m);
        return true;
    }

    /// <summary>
    /// Whether the character runs a "Hauling to" (124) job or order at machine <paramref name="m"/> that its hauler fills
    /// (<see cref="FilledByHauler"/>): it holds no tool, puts in and fetches the inputs (<see cref="StartHaul"/>, taking none of the output: row
    /// 124 plans no 92) and is no operator of it (<see cref="OperatesAt"/>).
    /// </summary>
    static bool FillsInputs(CharacterCold cold, Machine m) => HaulsTo(cold) && FilledByHauler(m);

    /// <summary>
    /// Whether the character runs a "Hauling to" (124) job or order.
    /// </summary>
    static bool HaulsTo(CharacterCold cold) => cold.Running is { Row: TaskType.OperateStorage };

    /// <summary>
    /// A "Hauling to" hauler at a machine it fills (<see cref="FillsInputs"/>), between trips.
    /// </summary>
    void Fill(World world, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m)
    {
        cold.OperateToolHeld = false;
        if (!StartHaul(world, cold, n.Position, site, m, fillOnly: true) && n.Velocity.X == 0 && n.Velocity.Z == 0) n.Yaw = FacingTo(n, site);
    }

    /// <summary>
    /// The hauler of an automatic machine between trips: it puts in what it carries and sets off on the next trip, on 152 (order or job) with any
    /// output (<see cref="StartHaul"/>). A one-shot 152 order, once the
    /// order step has dropped it (<see cref="AutoHaulFinder"/>), ends the act-out here instead, after the trip it was on (the original's desire pop
    /// leaves the running plan step to its end).
    /// </summary>
    void Haul(World world, int i, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m)
    {
        if (AutoHaulDropped(cold, site.Id))
        {
            if (cold.Inventory is { } inv && PutCarried(inv, m)) world.Machines.Touch();
            End(world, i);
            return;
        }

        bool autoHaul = cold.Running is { Row: TaskType.OperateAutomaticMachinery };
        if (!StartHaul(world, cold, n.Position, site, m, autoHaul) && n.Velocity.X == 0 && n.Velocity.Z == 0) n.Yaw = FacingTo(n, site);
    }

    /// <summary>
    /// Whether the character runs a 152 order on <paramref name="site"/> that is no longer the started front of its queue.
    /// </summary>
    static bool AutoHaulDropped(CharacterCold cold, string site)
    {
        if (cold.Running is not { Source: TaskSource.Order, Row: TaskType.OperateAutomaticMachinery }) return false;

        return cold.OrderQueue.Front is not { Started: true, Row: TaskType.OperateAutomaticMachinery } front || front.Site != site;
    }

    /// <summary>
    /// Works the machine at the operator's skill (<see cref="WorkStep"/>), then awards operating XP while <see cref="WorkStep"/> operated.
    /// </summary>
    void WorkMachine(World world, int i, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, float dt, int[] contributions,
        WorkSpot? spot)
    {
        if (m.Operators >= m.Data.MaxOperators)
        {
            End(world, i);
            return;
        }

        if (spot is { } s) StandAtWork(world, i, ref n, cold, site, m, in s);
        else if (n.Velocity.X == 0 && n.Velocity.Z == 0) n.Yaw = FacingTo(n, site);

        CountOperators(m, m.Operators + 1);
        cold.Operating = WorkStep(world, i, cold, m, dt, contributions);
        cold.OperateClipStart = spot is not null && cold.Operating ? world.Furniture.ClipClock(world, site.Id, site.Record) : null;
        if (cold.Operating) OperatingXp(world, cold, m.Data.Stat, dt);
    }

    /// <summary>
    /// The building's work step (<c>Task_OperateMachine</c>'s update calls the building's slot <c>0x4b0</c> once <c>tryOperate</c> passes,
    /// <c>FUN_14035bc90</c>, <b>Verified</b>) at the operator's skill: research, crafting, a farm's harvest or clearing, else production; true when
    /// it worked. A machine with no product (<see cref="MachineData.IsProductless"/>) makes nothing and its operator is always at work: the task's
    /// clip and hunger rate do not read what the step made. The original's step does nothing there (<b>Verified</b>: a production building's clamp
    /// <c>FUN_14029a510</c> leaves amount 0 without an output, a <c>UseableStuff</c>'s step <c>FUN_140297530</c> works a training dummy alone),
    /// except at one with a <c>power output</c>, whose operator draws the inputs (<c>FUN_14029a370</c>); a generator's fuel burns in the power
    /// step here, operated or not (engine choice: one place burns every generator's fuel).
    /// </summary>
    bool WorkStep(World world, int i, CharacterCold cold, Machine m, float dt, int[] contributions)
    {
        if (m.Data.IsProductless) return true;

        var stat = (StatsEnumerated)m.Data.Stat;
        float skill = m.Data.Stat > 0 ? Effective(cold, stat) : -1;

        // No clamp on s: a stat above 100 lifts it past 1.4 (Verified, FUN_1408852a0 hands the lerp straight to the work slot in FUN_14035bc90).
        float s = skill < 0 ? 1 : Lerp(0.5f, 1.4f, skill / 100);
        if (m.Data.IsResearch) return ResearchStep(world, m, s, dt, contributions);
        if (m.Data.IsCrafting)
        {
            m.Smith = world.Characters.IdOf(i);
            bool fast = world.Players.OfCharacter(cold) is { FastCraft: true };
            return CraftStep(world, m, skill, s, dt, fast);
        }

        if (m.Farm is null) return ProduceStep(world, m, s, dt, cold.Faction);

        m.FarmerSkillTotal += Effective(cold, StatsEnumerated.Farming) / 100;
        return HarvestStep(world, i, m, skill, s, dt);
    }

    /// <summary>
    /// Operating trains <paramref name="stat"/> (<c>stat used</c>; none at 0) every frame at the machine: <c>Task_OperateMachine</c>'s update
    /// (<c>FUN_14035bc90</c>, <b>Verified</b>) calls <c>FUN_1408c7250</c> for every function but BF_TRAINING, seats included (<b>Observed</b>
    /// amounts, <see cref="OperateXp"/>, through the continuous entry).
    /// </summary>
    void OperatingXp(World world, CharacterCold cold, int stat, float dt)
    {
        if (stat <= 0) return;
        cold.UseSkill((StatsEnumerated)stat, world.Tick);
        if (cold.Stats is { } stats && cold.Race is { } race)
            _xp.Continuous(stats, race, (StatsEnumerated)stat, world.FrameSeconds(dt), OperateXp(stat), ExperienceSource.Work);
    }

    /// <summary>
    /// The operating XP amount of a stat (<b>Observed</b>, <c>FUN_1408c7250</c>): 0.5, stats 10 and 37 0.1, 11 1, 24 3, 35 1.2 (0.8 falling into the
    /// farming case), 12 (farming) 0.75.
    /// </summary>
    static float OperateXp(int stat) => stat switch { 10 or 37 => 0.1f, 11 => 1, 24 => 3, 35 => 1.2f, 12 => 0.75f, _ => 0.5f };

    /// <summary>
    /// The stat's level, with the medical multiplier.
    /// </summary>
    internal static float Effective(CharacterCold cold, StatsEnumerated stat) => (cold.Stats?[stat] ?? 0) * (cold.Medical?.StatMultiplier(stat) ?? 1);

    /// <summary>
    /// The linear blend of <paramref name="a"/> and <paramref name="b"/> at <paramref name="t"/>.
    /// </summary>
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    #endregion

    #region Production

    /// <summary>
    /// Whether a code mod's hold pauses production of <paramref name="item"/> at <paramref name="m"/> (<see cref="IProductionHold"/>); false
    /// without an item or a hold. Any thread.
    /// </summary>
    static bool Held(World world, Machine m, string? item) =>
        item is not null && world.ProductionHolds.Active && world.ProductionHolds.Holds(world, m.Site, item);

    /// <summary>
    /// One operator's work on a producer (<b>Observed</b>, <c>FUN_140298700</c>): <c>yield x rate x dt x P x s x option</c>, clamped to what the
    /// inputs hold and the output has room for (<c>vfunc_185</c>); the inputs are drawn and each 0.999 of progress makes one output item.
    /// </summary>
    bool ProduceStep(World world, Machine m, float s, float dt, int? operatorFaction = null)
    {
        if (m.Output is not { } output) return false;

        // A held item is not made: the machine waits as it is (a code mod's production hold).
        if (Held(world, m, output.Recipe.Item)) return false;

        float amount = m.Yield * m.Data.Rate * WorkFactor(world, m) * dt * _constants.ProductionSpeed * s * Settings.ProductionOption;
        foreach (var input in m.Inputs)
        {
            float rate = input.Rate;
            if (rate == 0) continue;
            float available = input.Level + input.Count;
            if (available < rate * amount) amount = available / rate;
        }

        amount = MathF.Min(amount, output.Recipe.Capacity - output.Count - output.Progress);
        if (amount <= 0)
        {
            m.Status = (byte)(output.Full ? 1 : 0);
            return false;
        }

        m.Status = 2;
        foreach (var input in m.Inputs)
        {
            float need = input.Rate * amount;
            while (input.Level < need && input.Count > 0) TakeInput(world, m, input);
            input.Level = MathF.Max(0, input.Level - need);
        }

        int before = output.Count;
        output.Progress += amount;
        while (output.Progress >= 0.999f && !output.Full)
        {
            output.Count++;
            output.Progress = MathF.Max(0, output.Progress - 1);
        }

        if (output.Full) output.Progress = 0;
        if (output.Count > before && world.Economy is { } economy)
        {
            int owner = IsNatural(m.Site) && operatorFaction is { } worker ? worker : Site(world, m)?.Owner ?? -1;
            economy.Produced(world, owner, m, output.Count - before);
        }

        return true;
    }

    #endregion

    #region Farms

    /// <summary>
    /// The factor of the rain's water (the exe's constant at <c>14168a254</c>, <b>Verified</b>).
    /// </summary>
    const float RainWaterFactor = 3;

    /// <summary>
    /// Carries a crop into the new layout. Harvesting uses the farm's growth for every remaining plant, so once ripe, count extra slots as
    /// already harvested until the next replant (#3367). A growing crop can still grow the new plants.
    /// </summary>
    static void TransferCrop(FarmState old, FarmState farm)
    {
        int extra = old.Growth >= 1 ? Math.Max(0, farm.Plants.Length - old.Plants.Length) : 0;
        for (int i = 0; i < extra; i++) NextPlant(farm);

        Array.Copy(old.Plants, 0, farm.Plants, extra, Math.Min(old.Plants.Length, farm.Plants.Length));
        farm.Harvested += Math.Min(old.Harvested, farm.Plants.Length);

        (farm.Growth, farm.Death, farm.Start, farm.Status) = (old.Growth, old.Death, old.Start, old.Status);
        (farm.HarvestProgress, farm.ClearProgress) = (old.HarvestProgress, old.ClearProgress);
        (farm.Plantings, farm.Rolls) = (old.Plantings, old.Rolls);
    }

    /// <summary>
    /// Replants (<b>Observed</b>, <c>FUN_1400e48e0</c>): each plant's growth -0.2 x U[0, 1), the farm's the lowest of them, nothing harvested, no
    /// death.
    /// </summary>
    static void Replant(World world, Machine m)
    {
        var f = m.Farm!;
        ulong key = Rng.StableHash(m.Site);
        float start = 0;
        for (int i = 0; i < f.Plants.Length; i++)
        {
            float g = -0.2f * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Farm, (ulong)f.Plantings * 4096 + (ulong)i));
            f.Plants[i] = g;
            start = MathF.Min(start, g);
        }

        f.Plantings++;
        f.Start = start;
        f.Growth = start;
        f.Harvested = 0;
        f.Death = 0;
        f.ClearProgress = 0;
        f.HarvestProgress = 0;
    }

    /// <summary>
    /// Whether a machine updates: always with <see cref="UnloadedProduction"/>, else only in an active zone (Verified, ZoneManager updates the
    /// buildings of its active zones only).
    /// </summary>
    bool Live(World world, Machine m) => !world.Offline.FrozenSite(world, m.Site, RegisteredSite(world, m)) && (UnloadedProduction || InActiveZone(world, m));

    /// <summary>
    /// Whether a machine stands in an active zone (every zone counts as active when the world tracks none).
    /// </summary>
    static bool InActiveZone(World world, Machine m) =>
        world.ActiveZones is not { } active || active.Contains(Meitou.Data.World.WorldLayout.ZoneOf(m.Position.X, m.Position.Z));

    /// <summary>
    /// A farm's catch-up for <paramref name="h"/> unloaded game hours (<b>Verified</b>, <c>FarmBuilding::timeSkip</c> <c>FUN_1400df6e0</c>,
    /// docs/game/buildings-production.md "Unloaded zones"): the crop advances along its cycle (growth G, harvest H, death D) for the watered hours;
    /// an NPC farm ignores water. A finished cycle only wraps (nothing is harvested, nothing replants); the hours short of water stretch only the
    /// growth phase (G / drought multiplier) and add to the death that was already there.
    /// </summary>
    internal void TimeSkip(World world, Machine m, float h, bool ignoreWater)
    {
        var f = m.Farm!;
        var fd = m.Data.Farm!;
        float g = fd.GrowthTime / MathF.Max(m.Yield, 1e-6f), cycle = g + fd.HarvestTime + fd.DeathTime;
        if (cycle <= 0) return;
        float p = f.Growth < 1
            ? MathF.Max(f.Growth, 0) * g
            : f.Growth < 2 ? g + (f.Growth - 1) * fd.HarvestTime : g + fd.HarvestTime + f.Death * fd.DeathTime;
        float rate = m.WaterRate, water = float.MaxValue;
        foreach (var input in m.Inputs) water = MathF.Min(water, input.Level + input.Count);

        // The watered share mixes the per-second water rate with the skipped game hours and divides by h as well, as the game writes
        // it (FUN_1400df6e0).
        float w = m.Inputs.Length == 0 ? float.MaxValue : rate > 0 ? water / (rate * h) : h;
        float death, growthLength = g;
        if (ignoreWater || h <= w)
        {
            p += h;
            death = 0;
            if (p > cycle)
            {
                f.Harvested = 0;
                p -= MathF.Floor(p / cycle) * cycle;
            }
        }
        else (p, death, growthLength) = DroughtSkip(f, fd, p, g, w, h, cycle);
        float harvest = MathF.Max(fd.HarvestTime, 1e-6f);
        float growth = p < growthLength ? p / growthLength : p < growthLength + fd.HarvestTime ? 1 + (p - growthLength) / harvest : 2;
        if (growth >= 2) death += (p - growthLength - fd.HarvestTime) / MathF.Max(fd.DeathTime, 1e-6f);

        // the plants' own growth is not touched: while below 1 the next tick sets the growth to the lowest plant again (FUN_1400e5580)
        f.Growth = growth;
        f.Death = death;
        if (ignoreWater) return;
        foreach (var input in m.Inputs)
        {
            float need = w * rate * input.Rate - input.Level;
            input.Level = 0;
            if (need <= 0) continue;
            int before = input.Count;
            if (input.Count <= need) input.Count = 0;
            else
            {
                float whole = MathF.Floor(need);
                input.Count -= (int)whole;
                input.Level = 1 - (need - whole);
            }

            if (before > input.Count)
                ItemUseObservers.Report(world, ItemUseKind.MachineInput, input.Item, CharacterId.None, m.Site, before - input.Count, true);
        }
    }

    /// <summary>
    /// The short-of-water branch of <see cref="TimeSkip"/> (<c>FUN_1400df6e0</c>, <b>Verified</b>): the position after the <paramref name="w"/>
    /// watered hours wraps on the normal cycle, the other hours move it unstretched; the death time adds (h - w) / drought death time to the death
    /// already there, and past 1 nothing is harvested, the death keeps its fraction and the position becomes that fraction of the drought death time;
    /// the position then wraps on the drought cycle (growth G / drought multiplier, 1e8 when that is 0). Returns the position, the death and the
    /// growth length.
    /// </summary>
    static (float P, float Death, float GrowthLength) DroughtSkip(FarmState f, FarmData fd, float p, float g, float w, float h, float cycle)
    {
        p += w;
        p -= MathF.Floor(p / cycle) * cycle;
        float growthLength = fd.DroughtMultiplier != 0 ? g / fd.DroughtMultiplier : 1e8f;
        float droughtCycle = growthLength + fd.HarvestTime + fd.DeathTime;
        p += h - w;
        float death = f.Death;
        if (fd.DroughtDeathTime > 0)
        {
            death += (h - w) / fd.DroughtDeathTime;
            if (death > 1)
            {
                f.Harvested = 0;
                death -= MathF.Floor(death);
                p = death * fd.DroughtDeathTime;
            }
        }

        p -= MathF.Floor(p / droughtCycle) * droughtCycle;
        return (p, death, growthLength);
    }

    /// <summary>
    /// The water draw (<b>Observed</b>, <c>FUN_1400df4c0</c>): each input needs <c>amount</c>; one below it takes an item from its section, or the
    /// draw fails (its level 0).
    /// </summary>
    static bool DrawWater(World world, Machine m, float amount)
    {
        foreach (var input in m.Inputs)
        {
            if ((input.Level < amount || input.Level <= 0) && input.Count == 0)
            {
                input.Level = 0;
                return false;
            }
        }

        foreach (var input in m.Inputs)
        {
            if (input.Level < amount && input.Count > 0) TakeInput(world, m, input);
            input.Level -= amount;
        }

        return true;
    }

    /// <summary>
    /// One unit of a machine's input stock goes into its level (production, crafting, fuel and water draw it this way); observers hear it
    /// (<see cref="ItemUseKind.MachineInput"/>: the machine's site, no user).
    /// </summary>
    static void TakeInput(World world, Machine m, InputSlot input)
    {
        input.Count--;
        input.Level += 1;
        if (m.Farm is not null) world.Economy?.Irrigated(world, world.Buildings.Find(m.Site)?.Owner ?? -1, input.Item);
        ItemUseObservers.Report(world, ItemUseKind.MachineInput, input.Item, CharacterId.None, m.Site, 1, true);
    }

    /// <summary>
    /// The farm tick (<b>Observed</b>, <c>FarmBuilding::vfunc_28</c>), every tick whether anyone is there. A farm not inside a building
    /// (<see cref="Machine.Roofed"/>, slot 59; its own indoor flag, fertility effect 0, is not read) has its first input rained on first: level +=
    /// wetness x water rate x rate x dt x 3, at most 1 (<b>Verified</b>, <c>FUN_1400e5580</c>). An <paramref name="ignoreWater"/> farm draws none and
    /// counts as watered (<see cref="WateredFarAway"/>).
    /// </summary>
    void FarmTick(World world, Machine m, float dt, bool ignoreWater)
    {
        var f = m.Farm!;
        var fd = m.Data.Farm!;
        float h = dt / (MachineData.DaySeconds / 24);
        if (m.Inputs.Length > 0 && !m.Roofed && world.Weather?.At(m.Position.X, m.Position.Z) is { Wetness: > 0 } rain)
            m.Inputs[0].Level = MathF.Min(1, m.Inputs[0].Level + rain.Wetness * m.WaterRate * m.Inputs[0].Rate * dt * RainWaterFactor);

        bool watered = ignoreWater || m.Inputs.Length == 0 || DrawWater(world, m, dt * m.WaterRate);
        float inc = h * m.Yield / fd.GrowthTime;
        if (Rated(world, m) != 0) inc *= m.Health * m.Power;   // slot 109 only for a farm that uses power (FUN_1402976a0)
        if (!watered) inc *= fd.DroughtMultiplier;
        bool changed = false;
        if (f.Growth >= 1)
        {
            if (f.Growth >= 2)
            {
                f.Death += h / fd.DeathTime;
                changed = true;
            }
            else f.Growth += h / fd.HarvestTime;
        }
        else if (inc > 0)
        {
            changed = true;
            float lowest = 1;
            for (int i = 0; i < f.Plants.Length; i++)
            {
                if (f.Plants[i] < 1 && f.Plants[i] >= -1)
                {
                    f.Plants[i] += inc;
                    lowest = MathF.Min(lowest, f.Plants[i]);
                }
            }

            f.Growth = lowest;
        }

        if (fd.DroughtDeathTime > 0 && f.Growth > 0 && f.Growth < 1)
        {
            if (!watered) f.Death += h / fd.DroughtDeathTime;
            else if (f.Death > 0 && f.Death < 0.6f) f.Death -= h / fd.DroughtDeathTime;   // no floor: one step can overshoot below 0 (FUN_1400e5580)
            if (f.Death > 0) changed = true;
        }

        // A farm whose crop a code mod holds is not replanted until the hold lets go; the harvest itself goes on.
        if ((f.Death >= 1 || f.Harvested >= f.Plants.Length) && !Held(world, m, m.Output?.Recipe.Item)) Replant(world, m);
        _ = changed;
        bool harvestable = f.Growth >= 1 && f.Death < fd.DeathThreshold && f.Harvested < f.Plants.Length;
        if (harvestable) f.Status = f.Status == FarmStatus.OutputFull && m.Output is { Full: true } ? FarmStatus.OutputFull : FarmStatus.Harvest;
        else if (f.Death > fd.DeathThreshold) f.Status = FarmStatus.Harvest;
        else f.Status = watered ? FarmStatus.Growing : FarmStatus.NoWater;
    }

    /// <summary>
    /// One operator's work on a farm (<b>Observed</b>, <c>FarmBuilding::vfunc_150</c>): a ripe crop is harvested plant by plant (<c>health x powerSat
    /// x P x dt x s x harvest rate</c>; when the progress completes the output's room is tested, else status 1 keeps the progress; then
    /// ceil(<c>output per plant</c>) rolls against the efficiency and the fraction once), a dead one cleared (<c>clear rate</c>, the same factors;
    /// slot 109, <b>Verified</b> <c>FUN_1400e59e0</c>). A plant that gives nothing floats "Failed" over the operator <paramref name="worker"/>.
    /// </summary>
    bool HarvestStep(World world, int worker, Machine m, float farming, float s, float dt)
    {
        var f = m.Farm!;
        var fd = m.Data.Farm!;
        float work = m.Health * m.Power * _constants.ProductionSpeed * dt * s;
        if (f.Growth >= 1 && f.Death < fd.DeathThreshold && f.Harvested < f.Plants.Length)
        {
            // status 1: the work function does nothing (FUN_1400e59e0)
            if (m.Output is not { } output || f.Status == FarmStatus.OutputFull) return false;
            f.HarvestProgress += work * fd.HarvestRate / MachineData.DaySeconds;
            if (f.HarvestProgress < 1) return true;
            if (output.Full)
            {
                f.Status = FarmStatus.OutputFull;   // the progress is kept; the tick lets go of it once there is room
                return false;
            }

            int made = PlantYield(world, m, farming);
            int before = output.Count;
            output.Count = Math.Min(output.Recipe.Capacity, before + made);
            if (output.Count > before) world.Economy?.Produced(world, Site(world, m)?.Owner ?? -1, m, output.Count - before);

            f.HarvestProgress = 0;
            NextPlant(f);
            if (made == 0) HarvestFailed(world, worker);
            return true;
        }

        if (f.Death >= fd.DeathThreshold && f.Harvested < f.Plants.Length)
        {
            f.ClearProgress += work * fd.ClearRate / MachineData.DaySeconds;
            if (f.ClearProgress >= 1)
            {
                f.ClearProgress = 0;
                NextPlant(f);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// The items one harvested plant gives (<c>FUN_1400e59e0</c>): ceil(<c>output per plant</c>) rolls against the efficiency e, then the fraction
    /// rolled once against itself (a do-while on a positive output).
    /// </summary>
    static int PlantYield(World world, Machine m, float farming)
    {
        var f = m.Farm!;
        var fd = m.Data.Farm!;
        float skill = farming < 0 ? 0.01f : farming * 0.01f;
        float e = Math.Clamp(Lerp(0.5f, 2, skill), 0, 1) * m.CropMatch * m.Yield;
        ulong key = Rng.StableHash(m.Site);
        int made = 0;

        for (float u = 0; u < fd.OutputPerPlant; u++)
            if (Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Farm, (1UL << 40) | (uint)f.Rolls++)) < e) made++;

        float frac = fd.OutputPerPlant - (int)fd.OutputPerPlant;
        if (frac > 0 && Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Farm, (1UL << 40) | (uint)f.Rolls++)) < frac) made++;
        return made;
    }

    /// <summary>
    /// A harvested plant that gave nothing floats "Failed" over its operator, any operator (<c>FUN_1400e59e0</c>, <b>Verified</b>).
    /// </summary>
    static void HarvestFailed(World world, int worker)
    {
        var at = world.Characters.Next[worker].Position;
        world.Floaters?.Enqueue(Floater.HarvestFailed(world.Characters.IdOf(worker), at));
    }

    /// <summary>
    /// <c>FarmBuilding::dontNeedWorkRightNow</c> (vfunc <c>0x4e8</c>, <c>FUN_1400f6e00</c>, <b>Verified</b>): a farm with no plants left to harvest
    /// or clear and no empty water input (a growing watered crop, or one whose last plant was just finished before the next tick replants it).
    /// </summary>
    internal static bool FarmNeedsNoWork(Machine m)
    {
        if (m.Farm is null || m.CropDue) return false;

        return !m.HasEmptyInputs;
    }

    /// <summary>
    /// <c>dontNeedWorkRightNow</c> (vfunc <c>0x4e8</c>, <b>Verified</b>): a growing watered farm (<see cref="FarmNeedsNoWork"/>) or the player's
    /// research bench with no current research (<c>FUN_1402995e0</c>); a constant 0 for every other machine, crafting benches included.
    /// </summary>
    bool NeedsNoWork(World world, Machine m) =>
        m.Data.IsResearch && BenchResearch(world, m) is { Queue.Count: 0 } || FarmNeedsNoWork(m);

    /// <summary>
    /// Whether row 87's state 73 <c>machineHasFreeOperatorSlot</c> fails for want of work (<c>FUN_140598de0</c>, <b>Verified</b>): the machine needs
    /// none (<see cref="NeedsNoWork"/>), or it is a crafting bench with an empty queue (status 3, <c>FUN_1402b5680</c>, which a full output
    /// outranks), so nobody stands at it training its stat (#3292). Completed and paused bills leave no work for the operator.
    /// </summary>
    bool NoOperatorNeeded(World world, Machine m) =>
        NeedsNoWork(world, m) || m.Craft is { NextCraft: null } && !IsOutputFull(m);

    /// <summary>
    /// <c>FarmBuilding::eat</c> (<c>FUN_1400e5e60</c>, docs/game/ai-tasks.md "Eating crops"): adds <paramref name="amount"/> (the eater's age, 1, x
    /// the game seconds) to the eat accumulator; past 1 a plant is destroyed as a harvest takes it (<see cref="NextPlant"/>) and the accumulator
    /// restarts. False once no plant is left.
    /// </summary>
    public static bool EatCrop(FarmState f, float amount)
    {
        f.EatProgress += amount;
        if (f.EatProgress <= 1) return f.Harvested < f.Plants.Length;
        f.EatProgress = 0;
        if (f.Harvested >= f.Plants.Length) return false;
        NextPlant(f);
        return true;
    }

    /// <summary>
    /// Whether animals may eat a farm (<c>AI::farmHasFood</c> <c>FUN_1408ca350</c>): grown past 0.4, dead under 0.9.
    /// </summary>
    public static bool HasFood(FarmState f) => f.Growth > 0.4f && f.Death < 0.9f && f.Harvested < f.Plants.Length;

    /// <summary>
    /// A plant is done (<b>Observed</b>, <c>FUN_1400e4800</c>): its growth -10, one more harvested.
    /// </summary>
    static void NextPlant(FarmState f)
    {
        if (f.Harvested >= f.Plants.Length) return;
        f.Plants[f.Harvested] = -10;
        f.Harvested++;
    }

    #endregion

    #region Research

    /// <summary>
    /// The research falloff per earlier contribution in the same tick (<b>Observed</b>, <c>FUN_140836b70</c>).
    /// </summary>
    public const float ResearchFalloff = 0.6f;

    /// <summary>
    /// The research facts of each record, by record id (null: not research); derived from the data.
    /// </summary>
    readonly ConcurrentDictionary<string, ResearchData?> _researchData = new(StringComparer.Ordinal);

    /// <summary>
    /// Every research record's facts (built on first use).
    /// </summary>
    List<ResearchData>? _allResearch;

    /// <summary>
    /// The <c>requirements</c> ids of every research record, by record id (built on first use, then only read): what <see cref="RequirementsOf"/>
    /// answers from.
    /// </summary>
    Dictionary<string, IReadOnlyList<string>>? _researchRequirements;

    /// <summary>
    /// What each human faction's research view was last built from (<see cref="ResearchView(World, PlayerFaction)"/>), by
    /// <see cref="PlayerFaction.Ordinal"/>.
    /// </summary>
    readonly List<ResearchViewState> _researchViews = [];

    /// <summary>
    /// Where the camera looks in singleplayer (the last <see cref="FocusCommand"/>; null: not told, as in headless runs): research costs are
    /// counted round it. Derived from the commands, not saved or hashed.
    /// </summary>
    Vector3? _focus;

    /// <summary>
    /// Where each connected seat's camera last looked on a multiplayer server (<see cref="FocusCommand"/>), by <see cref="PlayerSeat.Id"/>:
    /// each faction's research costs are counted round its own present seats' cameras (#2475). Derived from the commands, not saved or hashed.
    /// </summary>
    readonly Dictionary<int, Vector3> _seatFocus = [];

    /// <summary>
    /// How often the research view is built again while nothing changed, in ticks.
    /// </summary>
    const int ResearchRefreshTicks = 30;

    /// <summary>
    /// Batch number <see cref="_batchFocusZones"/> and <see cref="_batchBenches"/> were prepared for.
    /// </summary>
    long _researchBatch;

    /// <summary>
    /// Per-faction seat focus zones built once per <see cref="World.ViewBatch"/> on servers. Reuse each ordinal's list across captures.
    /// </summary>
    readonly Dictionary<int, List<Meitou.Data.World.ZoneCoordinate>> _batchFocusZones = [];

    /// <summary>
    /// Research benches grouped by their owner's ordinal, in machine order. Their stock and the seats' focus zones are read separately.
    /// </summary>
    readonly Dictionary<int, List<Machine>> _batchBenches = [];

    /// <summary>
    /// The inputs to bench ownership for registered sites. A layout edit includes a change of owner or completion.
    /// </summary>
    (long World, long Machines, long Layout, int Roster) _benchStamp;

    /// <summary>
    /// Benches without a registered building, including sites still to be resolved. Their owner is checked on every batch.
    /// </summary>
    readonly List<(Machine Bench, PlayerFaction? Owner)> _otherBenches = [];

    /// <summary>
    /// The research facts of the record <paramref name="id"/> (null: not research), cached.
    /// </summary>
    ResearchData? Research(string id) =>
        _researchData.GetOrAdd(id, static (id, db) => db.Find(id) is { Type: FcsRecordType.Research } r ? ResearchData.From(r) : null, _db);

    /// <summary>
    /// Applies a research queue drop between two entries still in the queue.
    /// </summary>
    void MoveResearchTo(World world, PlayerFaction faction, MoveResearch move)
    {
        var state = faction.Research;
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < state.Queue.Count; i++) positions.Add(state.Queue[i].Id, i);

        if (!positions.TryGetValue(move.Research, out int from) || !positions.TryGetValue(move.Target, out int to) || from == to) return;
        if (!CanMoveResearch(state, positions, from, to, world.ResearchOrderFix)) return;

        state.Move(from, to);
    }

    /// <summary>
    /// Whether a drop is allowed. The game's check (<see cref="OriginalDropCheck"/>) is used as it is; with the Fixes setting
    /// (<see cref="World.ResearchOrderFix"/>) the drop is judged by the order it makes (<see cref="KeepsQueuedOrder"/>).
    /// </summary>
    bool CanMoveResearch(ResearchState state, Dictionary<string, int> positions, int from, int to, bool fixOrder) =>
        fixOrder ? KeepsQueuedOrder(state, positions, from, to) : OriginalDropCheck(state, positions, from, to);

    /// <summary>
    /// The original drop check (<c>FUN_14049f320</c>): look up prerequisites with the endpoints swapped and compare against each dependent's
    /// original index. An unmet prerequisite not in the queue refuses every drop there, and so does a queue that already has a research ahead of
    /// a queued prerequisite of its own (the check allows a drop that puts a research ahead of one it needs, as the move is not the swap it tests).
    /// </summary>
    bool OriginalDropCheck(ResearchState state, Dictionary<string, int> positions, int from, int to)
    {
        var queue = state.Queue;
        for (int i = 0; i < queue.Count; i++)
        {
            if (Research(queue[i].Id) is not { } data) continue;

            foreach (string id in data.Requirements)
            {
                if (_db.Find(id) is not { } record || RequirementMet(state, record)) continue;
                if (!positions.TryGetValue(id, out int index)) return false;

                int swapped = index == from ? to
                    : index == to ? from
                    : index;
                if (swapped >= i) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The Fixes setting's drop check (<see cref="World.ResearchOrderFix"/>): the drop is refused only when the order it makes puts a research ahead
    /// of a queued prerequisite it had behind it. An unmet prerequisite that is not queued, or a queue already out of order (the game's check lets a
    /// research be dragged ahead of its prerequisite), no longer blocks a drop, which may also put such a queue right.
    /// </summary>
    bool KeepsQueuedOrder(ResearchState state, Dictionary<string, int> positions, int from, int to)
    {
        var queue = state.Queue;
        for (int i = 0; i < queue.Count; i++)
        {
            if (Research(queue[i].Id) is not { } data) continue;

            foreach (string id in data.Requirements)
            {
                if (_db.Find(id) is not { } record || RequirementMet(state, record)) continue;
                if (!positions.TryGetValue(id, out int index) || index >= i) continue;

                if (IndexAfterMove(index, from, to) >= IndexAfterMove(i, from, to)) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Where the queue entry at <paramref name="index"/> stands after the entry at <paramref name="from"/> is taken out and put back at
    /// <paramref name="to"/> (<see cref="ResearchState.Move"/>). The one place for it: a client's echo of the move asks here too.
    /// </summary>
    public static int IndexAfterMove(int index, int from, int to)
    {
        if (index == from) return to;
        if (from < to && index > from && index <= to) return index - 1;
        if (from > to && index >= to && index < from) return index + 1;

        return index;
    }

    /// <summary>
    /// The human faction a complete bench works for: its building's owner, whatever its town association; null for an incomplete building or one no
    /// human faction owns.
    /// </summary>
    PlayerFaction? BenchOwner(World world, Machine machine) =>
        Site(world, machine) is { Complete: true } site ? world.Players.Played(site.Owner) : null;

    /// <summary>
    /// The research the bench <paramref name="machine"/> works for (<see cref="BenchOwner"/>'s); null when it works for none.
    /// </summary>
    ResearchState? BenchResearch(World world, Machine machine) => BenchOwner(world, machine)?.Research;

    /// <summary>
    /// One operator's work at a research bench (<b>Observed</b>, <c>FUN_14029b8d0</c> and <c>FUN_140836b70</c>): <c>rate x s</c>, x 0.6 for each
    /// earlier contribution this tick, adds that x dt seconds to the first queued research, which completes past <c>hours x G/24</c>.
    /// </summary>
    bool ResearchStep(World world, Machine m, float s, float dt, int[] contributions)
    {
        if (BenchOwner(world, m) is not { } owner) return false;

        var research = owner.Research;
        float c = m.Data.Rate * WorkFactor(world, m) * s;
        for (int i = 0; i < contributions[owner.Ordinal]; i++) c *= ResearchFalloff;
        contributions[owner.Ordinal]++;
        research.Rate += c;
        if (research.Queue.Count == 0) return false;
        var item = research.Queue[0];
        float delta = c * dt;
        item.Seconds += delta;
        if (delta > 0) research.Touch();
        if (Research(item.Id) is not { } data)
        {
            CancelQueuedResearch(world, owner, item.Id);
            return false;
        }

        int times = research.Times(data.Id);
        if (item.Seconds > data.Hours(_constants, Settings.ResearchOption, times) * (MachineData.DaySeconds / 24))
        {
            research.Complete(_db, item.Id);
            ResearchViewOf(owner).Published = null;
            world.Post(owner, Loc.Tr("Research complete: {1}", ShownResearchName(data, times)));
        }

        return true;
    }

    /// <summary>
    /// A blueprint read (<b>Verified</b>, <c>BlueprintItem::learnResearch</c> <c>FUN_1402b65d0</c>): its research's requirements unmet
    /// (<c>checkRequirements</c> without the level or cost test) or the research already finished once posts a message and keeps the blueprint
    /// (false); otherwise the research completes as at a bench and the caller uses the blueprint up.
    /// </summary>
    public bool Learn(World world, string id) => Learn(world, world.Players.Factions[0], id);

    /// <summary>
    /// <see cref="Learn(World, string)"/> for <paramref name="faction"/>'s research, which the messages go to.
    /// </summary>
    public bool Learn(World world, PlayerFaction faction, string id)
    {
        if (Research(id) is not { } data) return false;
        if (!Met(faction.Research, data))
        {
            world.Post(faction, Loc.Tr("Failed to learn from blueprint: Technology requirements not met"));
            return false;
        }

        if (faction.Research.IsDone(id))
        {
            world.Post(faction, Loc.Tr("Research already known"));
            return false;
        }

        faction.Research.Complete(_db, id);
        ResearchViewOf(faction).Published = null;
        world.Post(faction, Loc.Tr("Research complete: {1}", ShownText.Record(data.Id, data.Name)));
        world.LootRecovery.NoteLearned(world, id);
        return true;
    }

    /// <summary>
    /// <see cref="Learn(World, string)"/> for a blueprint item (false for any other item).
    /// </summary>
    public bool Learn(World world, ItemInstance blueprint) => Learn(world, world.Players.Factions[0], blueprint);

    /// <summary>
    /// <see cref="Learn(World, PlayerFaction, string)"/> for a blueprint item (false for any other item).
    /// </summary>
    public bool Learn(World world, PlayerFaction faction, ItemInstance blueprint) =>
        _items.ResearchOf(blueprint) is { } research && Learn(world, faction, research.StringId);

    /// <summary>
    /// The research the player may queue now (<b>Observed</b>, <c>FUN_1408333b0</c>): not blueprint-only, not exhausted (every repetition done) or
    /// queued, <c>level</c> within the tech level, requirements met, no unmet requirement blueprint-only.
    /// </summary>
    public bool Available(World world, ResearchData r) => Available(world.Research, r);

    /// <summary>
    /// <see cref="Available(World, ResearchData)"/> for the research state <paramref name="state"/>.
    /// </summary>
    public bool Available(ResearchState state, ResearchData r) =>
        !r.BlueprintOnly && !state.Exhausted(_db, r.Id) && !state.IsQueued(r.Id)
            && r.LevelAt(state.Times(r.Id)) <= state.TechLevel && Met(state, r.Requirements, lenient: true)
            && !AwaitsBlueprint(state, r.Requirements);

    /// <summary>
    /// Whether an unmet requirement is <c>blueprint only</c> (<b>Verified</b>, <c>FUN_140830490</c> with its flag set): the research list leaves
    /// such research out until that blueprint is learned, though the lenient check passes it (Nodachi before Katanas).
    /// </summary>
    bool AwaitsBlueprint(ResearchState state, IEnumerable<string> requirements)
    {
        foreach (var req in requirements)
        {
            if (_db.Find(req) is not { } record || RequirementMet(state, record)) continue;
            if (record.GetBool("blueprint only")) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the research's requirements are all met.
    /// </summary>
    bool Met(ResearchState state, ResearchData r) => Met(state, r.Requirements, lenient: false);

    /// <summary>
    /// Whether every requirement of <paramref name="r"/> is finished/unlocked or currently in the research queue (<c>FUN_1408359e0</c>,
    /// <b>Verified</b>): the research list shows an entry one step ahead, but it cannot be queued (and stays red) until its prerequisites are
    /// finished or queued.
    /// </summary>
    bool MetForQueue(ResearchState state, ResearchData r)
    {
        foreach (var req in r.Requirements)
        {
            var record = _db.Find(req);
            if (record is null) continue;
            if (RequirementMet(state, record)) continue;
            if (record.Type == FcsRecordType.Research && state.IsQueued(record.StringId)) continue;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Cancels a queued research and drops any queued dependents whose requirements are no longer finished or queued (<c>FUN_14049a560</c>,
    /// <b>Verified</b>).
    /// </summary>
    void CancelQueuedResearch(World world, PlayerFaction faction, string id)
    {
        if (!faction.Research.Dequeue(id)) return;
        PruneUnmetQueue(faction.Research);
    }

    /// <summary>
    /// Drops any queued research whose requirements are neither finished/unlocked nor currently in the queue (<c>FUN_14049a560</c>,
    /// <b>Verified</b>), repeating until no queued entry has an unmet prerequisite.
    /// </summary>
    void PruneUnmetQueue(ResearchState state)
    {
        bool removed;
        do
        {
            removed = false;
            for (int i = 0; i < state.Queue.Count; i++)
            {
                var queuedId = state.Queue[i].Id;
                if (Research(queuedId) is { } r && !MetForQueue(state, r))
                {
                    state.Dequeue(queuedId);
                    removed = true;
                    break;
                }
            }
        }
        while (removed);
    }

    /// <summary>
    /// The requirement check (<b>Verified</b>, <c>FUN_140832fa0</c>): a RESEARCH must be finished, any other record unlocked.
    /// <paramref name="lenient"/> (the research list) also passes an unmet one whose own <c>requirements</c> are all met strictly (one level; none
    /// passes); blueprint learning is strict.
    /// </summary>
    bool Met(ResearchState state, IEnumerable<string> requirements, bool lenient)
    {
        foreach (var req in requirements)
        {
            var record = _db.Find(req);
            if (record is null) continue;
            if (RequirementMet(state, record)) continue;
            if (!lenient || !Met(state, RequirementsOf(record), lenient: false)) return false;
        }

        return true;
    }

    /// <summary>
    /// The ids of <paramref name="record"/>'s <c>requirements</c>, in the list's order: a research's from the facts read once
    /// (<see cref="ResearchData.Requirements"/>, the same ids), any other record's from the record. The research list's lenient check asks for every
    /// unmet requirement of every research, each time the view is built, and <see cref="GameRecord.GetReferences"/> lists the entries anew per call.
    /// </summary>
    IEnumerable<string> RequirementsOf(GameRecord record)
    {
        var known = _researchRequirements ??= ResearchRequirementIds();
        if (known.TryGetValue(record.StringId, out var ids)) return ids;

        return record.GetReferences("requirements").Select(static l => l.TargetStringId);
    }

    /// <summary>
    /// Every research record's <c>requirements</c> ids, by record id.
    /// </summary>
    Dictionary<string, IReadOnlyList<string>> ResearchRequirementIds()
    {
        var all = _allResearch ??= ResearchData.LoadAll(_db);
        var ids = new Dictionary<string, IReadOnlyList<string>>(all.Count, StringComparer.Ordinal);

        foreach (var research in all) ids[research.Id] = research.Requirements;

        return ids;
    }

    /// <summary>
    /// Whether a research prerequisite has been completed or unlocked.
    /// </summary>
    static bool RequirementMet(ResearchState state, GameRecord record) =>
        record.Type == FcsRecordType.Research ? state.IsDone(record.StringId) : state.IsUnlocked(record.StringId);

    /// <summary>
    /// The zone of the camera focus (including any pending <see cref="FocusCommand"/> queued while paused), null while none was told.
    /// </summary>
    internal Meitou.Data.World.ZoneCoordinate? FocusZone(World world) =>
        EffectiveFocus(world) is { } f ? Meitou.Data.World.WorldLayout.ZoneOf(f.X, f.Z) : null;

    /// <summary>
    /// The camera focus to count research benches round: any due <see cref="FocusCommand"/> queued while paused (for singleplayer or seat 0),
    /// else <see cref="_focus"/>.
    /// </summary>
    Vector3? EffectiveFocus(World world) =>
        world.Commands.LastDue<FocusCommand>(world.Tick) is { } pending && (world.Settings.Server is null || pending.Seat == 0)
            ? pending.Position
            : _focus;

    /// <summary>
    /// Pre-warms shared batch caches and pre-sizes per-faction view caches up to <paramref name="maxOrdinal"/> on the tick thread so parallel
    /// <see cref="World.CachedFactionViewsOf"/> workers touch only their own faction ordinal slot.
    /// </summary>
    internal void PrepareFactionViewBatch(World world, IReadOnlyList<PlayerFaction> factions, int maxOrdinal)
    {
        EnsureResearchBatch(world);
        CraftStations.PrepareBatch(world, maxOrdinal);
        while (_researchViews.Count <= maxOrdinal) _researchViews.Add(new ResearchViewState());
        while (_craftOptions.Count <= maxOrdinal) _craftOptions.Add(new CraftOptionsCache(BuildCraftOptions));
        while (_heldOutposts.Count <= maxOrdinal) _heldOutposts.Add(new HeldOutpostViews());
        while (_ownedTowns.Count <= maxOrdinal) _ownedTowns.Add(new OwnedTownViews());

        PrepareOutposts(world, factions);
        for (int i = 0; i < factions.Count; i++) PrepareUnframedPower(world, factions[i]);
    }

    /// <summary>
    /// Prepares the shared outpost list for factions in this batch that hold a plot or are due to look for one. Unused ordinal slots have
    /// never looked and would otherwise trigger a refresh on every send.
    /// </summary>
    void PrepareOutposts(World world, IReadOnlyList<PlayerFaction> factions)
    {
        bool look = false;
        bool held = false;
        for (int i = 0; i < factions.Count; i++)
        {
            var views = _heldOutposts[factions[i].Ordinal];
            look |= views.NeedsLook(world);
            held |= views.HoldsAny;
        }

        _plotOutposts.Step(world);
        if (look) _plotOutposts.Refresh(world);
        if (look || held) _ = OutpostView(world);
    }

    /// <summary>
    /// Populates <see cref="_batchFocusZones"/> and <see cref="_batchBenches"/> once per open <see cref="World.ViewBatch"/> so
    /// <see cref="ResearchView(World, PlayerFaction)"/> does not rescan all seats and research benches for every faction.
    /// </summary>
    void EnsureResearchBatch(World world)
    {
        if (world.ViewBatch.Holds(_researchBatch)) return;

        _researchBatch = world.ViewBatch.Current;
        GroupBenches(world);
        foreach (var zones in _batchFocusZones.Values) zones.Clear();

        if (world.Settings.Server is null) return;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || !_seatFocus.TryGetValue(seat.Id, out var pos)) continue;

            var z = Meitou.Data.World.WorldLayout.ZoneOf(pos.X, pos.Z);
            if (!_batchFocusZones.TryGetValue(seat.Faction.Ordinal, out var list))
                _batchFocusZones[seat.Faction.Ordinal] = list = [];

            if (!list.Contains(z)) list.Add(z);
        }
    }

    /// <summary>
    /// Reuses the grouping while the same complete benches belong to the same players.
    /// </summary>
    void GroupBenches(World world)
    {
        var stamp = (world.Epoch, world.Machines.Revision, world.Buildings.LayoutRevision, world.Players.Version);
        if (_benchStamp == stamp && OtherBenchesMatch(world)) return;

        _batchBenches.Clear();
        _otherBenches.Clear();
        foreach (var m in world.Machines.ResearchBenches)
        {
            if (m.Storage is null) continue;

            var owner = BenchOwner(world, m);
            if (RegisteredSite(world, m) is null) _otherBenches.Add((m, owner));
            if (owner is null) continue;

            if (!_batchBenches.TryGetValue(owner.Ordinal, out var list)) _batchBenches[owner.Ordinal] = list = [];
            list.Add(m);
        }

        _benchStamp = stamp;
    }

    /// <summary>
    /// Whether each bench outside the building registry still has its previous owner.
    /// </summary>
    bool OtherBenchesMatch(World world)
    {
        foreach (var (bench, owner) in _otherBenches)
        {
            if (BenchOwner(world, bench) != owner) return false;
        }

        return true;
    }

    /// <summary>
    /// The research benches of <paramref name="faction"/> whose items count toward and pay costs (<b>Verified</b>, <c>FUN_14082e750</c>,
    /// <c>FUN_14082e810</c>, <c>FUN_14082e900</c>, <c>FUN_1409fc450</c>): in singleplayer, benches in the 3 x 3 zones round the camera focus; on a
    /// multiplayer server, benches in the 3 x 3 zones round any present seat of <paramref name="faction"/> (#2475); without a focus, every bench.
    /// </summary>
    IEnumerable<Machine> Benches(World world, PlayerFaction faction) => Benches(world, faction, FactionFocusZones(world, faction));

    /// <summary>
    /// <see cref="Benches(World, PlayerFaction)"/> reusing a precomputed <paramref name="near"/> focus zone list.
    /// </summary>
    IEnumerable<Machine> Benches(World world, PlayerFaction faction, List<Meitou.Data.World.ZoneCoordinate>? near)
    {
        if (world.ViewBatch.Current != 0)
        {
            EnsureResearchBatch(world);
            if (!_batchBenches.TryGetValue(faction.Ordinal, out var owned)) yield break;

            for (int i = 0; i < owned.Count; i++)
            {
                var m = owned[i];
                if (near is null || NearAnyZone(m.Position, near)) yield return m;
            }

            yield break;
        }

        foreach (var m in world.Machines.ResearchBenches)
        {
            if (m.Storage is null || BenchOwner(world, m) != faction) continue;

            if (near is not null && !NearAnyZone(m.Position, near)) continue;

            yield return m;
        }
    }

    /// <summary>
    /// Whether <paramref name="position"/> lies in the 3 x 3 zone block round any zone in <paramref name="zones"/>.
    /// </summary>
    static bool NearAnyZone(Vector3 position, List<Meitou.Data.World.ZoneCoordinate> zones)
    {
        var at = Meitou.Data.World.WorldLayout.ZoneOf(position.X, position.Z);
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            if (Math.Abs(at.X - z.X) <= 1 && Math.Abs(at.Y - z.Y) <= 1) return true;
        }

        return false;
    }

    /// <summary>
    /// The camera focus zone(s) that govern <paramref name="faction"/>'s research benches: in singleplayer, <see cref="FocusZone"/>; on a
    /// multiplayer server, every present seat of <paramref name="faction"/> that has sent a <see cref="FocusCommand"/>. Null when no focus is
    /// known (headless runs or before the first focus), meaning every bench counts.
    /// </summary>
    List<Meitou.Data.World.ZoneCoordinate>? FactionFocusZones(World world, PlayerFaction faction)
    {
        if (world.Settings.Server is null)
            return FocusZone(world) is { } single ? [single] : null;

        if (world.ViewBatch.Current != 0)
        {
            EnsureResearchBatch(world);
            return _batchFocusZones.TryGetValue(faction.Ordinal, out var cached) && cached.Count > 0 ? cached : null;
        }

        List<Meitou.Data.World.ZoneCoordinate>? zones = null;
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || seat.Faction != faction) continue;
            if (!_seatFocus.TryGetValue(seat.Id, out var pos)) continue;

            var z = Meitou.Data.World.WorldLayout.ZoneOf(pos.X, pos.Z);
            zones ??= [];
            if (!zones.Contains(z)) zones.Add(z);
        }

        return zones;
    }

    /// <summary>
    /// Compact cache key for <paramref name="zones"/> (0 for none) so <see cref="CurrentResearchView"/> rebuilds whenever any seat of the
    /// faction crosses a zone boundary.
    /// </summary>
    static int FocusKeyOf(List<Meitou.Data.World.ZoneCoordinate>? zones)
    {
        if (zones is null || zones.Count == 0) return 0;

        zones.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hash = new HashCode();
        hash.Add(zones.Count);
        for (int i = 0; i < zones.Count; i++)
        {
            hash.Add(zones[i].X);
            hash.Add(zones[i].Y);
        }

        int code = hash.ToHashCode();
        return code == 0 ? 1 : code;
    }

    /// <summary>
    /// What the research benches hold, each item counted once: made on the first count asked of it, so a view that asks for many items (the research
    /// list's costs) goes through the machines once instead of once per item.
    /// </summary>
    sealed class BenchStock(IEnumerable<Machine> benches)
    {
        /// <summary>
        /// The quantity held of each item record (null: not counted yet).
        /// </summary>
        Dictionary<string, int>? _held;

        /// <summary>
        /// How many of <paramref name="item"/> the benches hold.
        /// </summary>
        public int Of(string item) => (_held ??= Count()).GetValueOrDefault(item);

        /// <summary>
        /// Adds up every bench's storage by item record.
        /// </summary>
        Dictionary<string, int> Count()
        {
            var held = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var m in benches)
            {
                foreach (var i in m.Storage!.Items) held[i.Record] = held.GetValueOrDefault(i.Record) + i.Quantity;
            }

            return held;
        }
    }

    /// <summary>
    /// What the research benches of <paramref name="faction"/> hold (<see cref="Benches"/>).
    /// </summary>
    BenchStock StockOf(World world, PlayerFaction faction) => new(Benches(world, faction));

    /// <summary>
    /// Whether the research is paid for, or the benches hold its cost.
    /// </summary>
    bool Affordable(World world, PlayerFaction faction, ResearchData r) => Affordable(StockOf(world, faction), faction, r);

    /// <summary>
    /// <see cref="Affordable(World, PlayerFaction, ResearchData)"/> against <paramref name="stock"/>, the faction's benches' contents.
    /// </summary>
    bool Affordable(BenchStock stock, PlayerFaction faction, ResearchData r)
    {
        if (faction.Research.Paid.Contains(r.Id, StringComparer.Ordinal)) return true;
        foreach (var (item, count) in r.CostAt(faction.Research.Times(r.Id)))
            if (stock.Of(item) < count) return false;
        return true;
    }

    /// <summary>
    /// Queues the research when it is available, the bench is good enough and its cost is held; else posts why not.
    /// </summary>
    void Queue(World world, PlayerFaction faction, string id)
    {
        var research = faction.Research;
        if (Research(id) is not { } r || !Available(research, r)) return;
        int times = research.Times(id);
        int level = r.LevelAt(times);
        if (level > research.BenchLevel)
        {
            world.Post(faction, research.BenchLevel == 0
                ? Loc.Tr("Research needs a research bench.")
                : Loc.Tr("{1} needs a level {2,num} research bench.", ShownResearchName(r, times), level));
            return;
        }

        if (!Affordable(world, faction, r))
        {
            world.Post(faction, Loc.Tr("Not enough materials in the research benches for {1}.", ShownResearchName(r, times)));
            return;
        }

        if (!MetForQueue(research, r))
        {
            world.Post(faction, Loc.Tr("Cannot research '{1}'. Requirements not met.", ShownResearchName(r, times)));
            return;
        }

        if (!research.Paid.Contains(id, StringComparer.Ordinal))
        {
            foreach (var (item, count) in r.CostAt(times))
            {
                int left = count;
                foreach (var m in Benches(world, faction))
                {
                    var s = m.Storage!;
                    foreach (var i in s.Items.Where(i => i.Record == item).ToList())
                    {
                        if (left == 0) break;
                        int take = Math.Min(left, i.Quantity);
                        i.Quantity -= take;
                        if (i.Quantity == 0) s.Items.Remove(i);
                        left -= take;
                        if (take > 0) ItemUseObservers.Report(world, ItemUseKind.Research, item, CharacterId.None, m.Site, take, true);
                    }

                    if (left == 0) break;
                }
            }
        }

        research.Enqueue(id);
        PruneUnmetQueue(research);
        world.Machines.Touch();
    }

    /// <summary>
    /// The name of item record <paramref name="record"/> as the mods' text sources show it (the record id when it is not an item), for the views
    /// the host shows.
    /// </summary>
    string ShownItemName(string record) => _items.Info(record) is { } info ? ShownText.Record(record, info.Name) : record;

    /// <summary>
    /// The name of research <paramref name="r"/>'s repetition <paramref name="times"/> as the mods' text sources show it (<see cref="ResearchData.NameAt"/>).
    /// </summary>
    static string ShownResearchName(ResearchData r, int times) => ResearchData.NameAt(ShownText.Record(r.Id, r.Name), times);

    /// <summary>
    /// A queued research as the host shows it: its id, name (as the mods' text sources show it), the share done and its hours at the current
    /// repeat (0 for one the data lost).
    /// </summary>
    (string Id, string Name, float Progress, float Hours) QueueEntry(ResearchState state, string id, float seconds)
    {
        if (Research(id) is not { } d) return (id, id, 0, 0);

        int times = state.Times(id);
        float hours = d.Hours(_constants, Settings.ResearchOption, times);
        return (id, ShownResearchName(d, times), Math.Clamp(seconds / (hours * (MachineData.DaySeconds / 24)), 0, 1), hours);
    }

    /// <summary>
    /// The first player's research state for the host (<see cref="ResearchView(World, PlayerFaction)"/> of seat 0's faction).
    /// </summary>
    public ResearchSnapshot ResearchView(World world) => ResearchView(world, world.Players.Factions[0]);

    /// <summary>
    /// <paramref name="faction"/>'s research state for the host (rebuilt when it or the machines changed): the view each human faction's players
    /// are shown.
    /// </summary>
    public ResearchSnapshot ResearchView(World world, PlayerFaction faction)
    {
        var state = ResearchViewOf(faction);
        var research = faction.Research;
        var focusZones = FactionFocusZones(world, faction);
        int focusKey = FocusKeyOf(focusZones);

        RecordResearchInputs(research, state);
        int stock = BenchStockKey(world, faction, state, focusZones);
        var machines = (world.Machines.Version, world.Machines.Worked);
        var lists = (research.Completed.Count, research.Queue.Count, research.Paid.Count, research.BenchLevel, research.Reorders);
        if (CurrentResearchView(world, state, research, (focusKey, stock), machines, lists) is { } current) return current;

        state.KeepInputs();
        state.Lists = lists;
        state.Built = state.Published is null ? FirstBuiltAt(world, faction) : world.Tick;
        state.FocusKey = focusKey;
        state.Stock = stock;
        state.Version = research.Version;
        state.Machines = machines;
        state.ShownRevision = ShownText.Revision;
        state.Switches = (world.CopperDrills, world.StockBuildings);
        return state.Published = BuildResearchView(world, faction);
    }

    /// <summary>
    /// A hash of what <paramref name="faction"/>'s research benches hold (<see cref="Benches"/>: each bench's site, then its items' records and
    /// quantities), so <see cref="CurrentResearchView"/> rebuilds at once when a bench or its stock changes and not on the other machines' changes:
    /// <see cref="MachineRegistry.Version"/> moves nearly every tick in a working base (wind, power, growing crops), which built the view every tick (#2528).
    /// The same pass adds the benches and their stock, value by value, to <paramref name="state"/>'s record of the view's inputs
    /// (<see cref="RecordResearchInputs"/>): the view reads nothing else of the machines (<see cref="StockOf"/>).
    /// </summary>
    int BenchStockKey(World world, PlayerFaction faction, ResearchViewState state, List<Meitou.Data.World.ZoneCoordinate>? focusZones)
    {
        var hash = new HashCode();
        if (world.ViewBatch.Current != 0)
        {
            EnsureResearchBatch(world);
            if (_batchBenches.TryGetValue(faction.Ordinal, out var owned))
            {
                for (int i = 0; i < owned.Count; i++)
                {
                    var m = owned[i];
                    if (focusZones is null || NearAnyZone(m.Position, focusZones)) AddBenchStock(m, ref hash, state);
                }
            }

            return hash.ToHashCode();
        }

        foreach (var m in world.Machines.ResearchBenches)
        {
            if (m.Storage is null || BenchOwner(world, m) != faction) continue;
            if (focusZones is not null && !NearAnyZone(m.Position, focusZones)) continue;

            AddBenchStock(m, ref hash, state);
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// Adds one research bench's site id and stored items to <paramref name="hash"/> and <paramref name="state"/>.
    /// </summary>
    static void AddBenchStock(Machine m, ref HashCode hash, ResearchViewState state)
    {
        var items = m.Storage!.Items;
        hash.Add(m.Site);
        state.Text(m.Site);
        state.Number(items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            hash.Add(item.Record);
            hash.Add(item.Quantity);
            state.Text(item.Record);
            state.Number(item.Quantity);
        }
    }

    /// <summary>
    /// Starts <paramref name="state"/>'s record of everything <see cref="BuildResearchView"/> reads that can change, with what it reads of
    /// <paramref name="research"/>: its version (which counts every change to the finished, queued, paid and partly done research, so to the tech
    /// level and the unlocks made from them), and the three values the tick writes without it, the bench level, the rate and the queue's seconds.
    /// <see cref="BenchStockKey"/> adds the benches' stock, the only other thing the view reads besides the game data and the shown text (whose
    /// revision <see cref="CurrentResearchView"/> compares). Keep the three in step with the build: a value it reads and no record holds would
    /// leave a stale view standing.
    /// </summary>
    static void RecordResearchInputs(ResearchState research, ResearchViewState state)
    {
        var queue = research.Queue;

        state.BeginInputs(research);
        state.Number(research.Version);
        state.Number(research.BenchLevel);
        state.Real(research.Rate);
        state.Number(queue.Count);

        for (int i = 0; i < queue.Count; i++) state.Real(queue[i].Seconds);
    }

    /// <summary>
    /// The tick a faction's first research view counts as built at. On a server's world (<see cref="WorldSettings.Server"/>) the factions' first views
    /// are made in the same send, so the once-a-second refreshes would all fall on one tick; each faction counts as built a different number of ticks
    /// ago instead (up to <see cref="ResearchRefreshTicks"/>), so they spread over the second. A single player's world has one faction.
    /// </summary>
    static long FirstBuiltAt(World world, PlayerFaction faction) =>
        world.Settings.Server is null ? world.Tick : world.Tick - faction.Ordinal * 7 % ResearchRefreshTicks;

    /// <summary>
    /// The state of <paramref name="faction"/>'s research view cache.
    /// </summary>
    ResearchViewState ResearchViewOf(PlayerFaction faction)
    {
        while (_researchViews.Count <= faction.Ordinal) _researchViews.Add(new ResearchViewState());

        return _researchViews[faction.Ordinal];
    }

    /// <summary>
    /// The research view last published when it is still good for <paramref name="world"/>, else null: nothing the view reads changed
    /// (<see cref="RecordResearchInputs"/>, whatever the other machines did, so an idle faction's view is not built again), or nothing changed in
    /// the research state, the machines, the benches (<paramref name="benches"/>: the focus zone key and <see cref="BenchStockKey"/>), the shown
    /// text or the switches that hold back buildings Meitou added (<see cref="ResearchViewState.Switches"/>), or only what moves often did within a
    /// second.
    /// </summary>
    ResearchSnapshot? CurrentResearchView(World world, ResearchViewState state, ResearchState research, (int Focus, int Stock) benches,
        (long Version, long Worked) machines, (int, int, int, int, long) lists)
    {
        if (state.Published is null || state.ShownRevision != ShownText.Revision) return null;
        if (state.Switches != (world.CopperDrills, world.StockBuildings)) return null;
        if (state.InputsUnchanged()) return state.Published;
        if (state.FocusKey != benches.Focus || state.Stock != benches.Stock) return null;
        if (state.Version == research.Version && state.Machines == machines) return state.Published;

        // Progress, machine work and the machines' other changes move every tick: those refresh at most once a second; finishing, queueing,
        // reordering, paying, bench stock changes and camera focus zone changes refresh at once (#1722, #2469, #2470).
        ulong since = (ulong)(world.Tick - state.Built);

        // A second of real time: at 5x a second of game time would build it five times as often for the same eyes.
        bool recent = since > 0 && since < (ulong)world.Every(ResearchRefreshTicks);
        return state.Lists == lists && recent ? state.Published : null;
    }

    /// <summary>
    /// Builds the research view from <paramref name="world"/>'s research state: the queue, the researches on offer and the sets a blueprint reads.
    /// </summary>
    ResearchSnapshot BuildResearchView(World world, PlayerFaction faction)
    {
        var all = _allResearch ??= ResearchData.LoadAll(_db);
        var state = faction.Research;
        var queue = state.Queue.Select(q => QueueEntry(state, q.Id, q.Seconds)).ToArray();
        var stock = StockOf(world, faction);
        var available = all.Where(r => Available(state, r)).Select(r => ResearchOptionOf(world, stock, faction, r)).ToArray();
        var tree = BuildResearchTree(world, stock, faction, all);
        return new ResearchSnapshot(state.TechLevel, state.BenchLevel, queue, state.Rate, available)
        {
            Finished = state.Completed.Count,
            Known = state.Completed.ToHashSet(StringComparer.Ordinal),
            // Strict, as the blueprint tooltip asks (FUN_1407ab430 calls FUN_140832fa0 with the lenient flag clear, like learning); the research list
            // is the lenient one.
            RequirementsMet = SetOf(all.Where(r => Met(state, r)).Select(r => r.Id), all.Count),
            Tree = tree,
        };
    }

    /// <summary>
    /// <paramref name="ids"/> as an ordinal set that starts with room for <paramref name="capacity"/> of them (a set made by <c>ToHashSet</c> from a
    /// query grows several times).
    /// </summary>
    static HashSet<string> SetOf(IEnumerable<string> ids, int capacity)
    {
        var set = new HashSet<string>(capacity, StringComparer.Ordinal);
        set.UnionWith(ids);
        return set;
    }

    /// <summary>
    /// Builds the full tech tree nodes for every non-blueprint-only research plus any blueprint-only research that is either learned or required by
    /// a non-blueprint-only research.
    /// </summary>
    ResearchTreeNode[] BuildResearchTree(World world, BenchStock stock, PlayerFaction faction, List<ResearchData> all)
    {
        var state = faction.Research;
        var requiredByVisible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in all)
        {
            if (r.BlueprintOnly) continue;

            foreach (string req in r.Requirements) requiredByVisible.Add(req);
        }

        var nodes = new List<ResearchTreeNode>(all.Count);
        foreach (var r in all)
        {
            if (r.BlueprintOnly && !state.IsDone(r.Id) && !requiredByVisible.Contains(r.Id)) continue;
            if (r.Name.StartsWith('_') && !requiredByVisible.Contains(r.Id)) continue;

            nodes.Add(ResearchTreeNodeOf(world, stock, faction, r));
        }

        return [.. nodes];
    }

    /// <summary>
    /// Builds a single <see cref="ResearchTreeNode"/> describing <paramref name="r"/>'s current repetition, state, prerequisites, costs, and unlocks.
    /// </summary>
    ResearchTreeNode ResearchTreeNodeOf(World world, BenchStock stock, PlayerFaction faction, ResearchData r)
    {
        var state = faction.Research;
        int maxRepeats = Math.Max(1, r.Repeats);
        int timesDone = state.Times(r.Id);
        bool exhausted = state.Exhausted(_db, r.Id);
        int shownTimes = exhausted ? Math.Max(0, maxRepeats - 1) : timesDone;
        int level = r.LevelAt(shownTimes);
        float hours = r.Hours(_constants, Settings.ResearchOption, shownTimes);
        bool queued = state.IsQueued(r.Id);

        float progress = 0f;
        if (exhausted)
            progress = 1f;
        else if (queued && state.Queue.FirstOrDefault(q => q.Id == r.Id) is { Id: not null } entry)
            progress = Math.Clamp(entry.Seconds / (hours * (MachineData.DaySeconds / 24)), 0f, 1f);
        else if (state.Partial.TryGetValue(r.Id, out float done))
            progress = Math.Clamp(done / (hours * (MachineData.DaySeconds / 24)), 0f, 1f);

        bool affordable = !exhausted && Affordable(stock, faction, r);
        bool benchTooLow = level > state.BenchLevel;
        bool reqsUnmet = !exhausted && !MetForQueue(state, r);
        bool isAvailable = !exhausted && !queued && Available(state, r);

        var nodeState = exhausted ? ResearchTreeNodeState.Completed
            : queued ? ResearchTreeNodeState.Queued
            : isAvailable && affordable && !benchTooLow && !reqsUnmet ? ResearchTreeNodeState.Available
            : isAvailable ? ResearchTreeNodeState.Blocked
            : ResearchTreeNodeState.Locked;

        bool paid = !exhausted && state.Paid.Contains(r.Id, StringComparer.Ordinal);
        string name = ShownResearchName(r, shownTimes);
        string category = ShownText.Record(r.Id, r.Category, "category");
        var prereqIds = r.Requirements
            .Where(req => _db.Find(req) is { Type: FcsRecordType.Research })
            .ToArray();

        var rawUnlocks = ShownUnlocks(world, r, shownTimes);

        return new ResearchTreeNode(r.Id, name, category, level, hours, timesDone, maxRepeats, progress, nodeState,
            r.IsLevelUpgrade, r.BlueprintOnly, affordable, benchTooLow, reqsUnmet)
        {
            PrerequisiteIds = prereqIds,
            Description = ShownText.Record(r.Id, r.Description, "description"),
            Paid = paid,
            Cost = exhausted || paid ? [] : ResearchCost(stock, r, shownTimes),
            Requirements = ResearchRequirements(state, r, shownTimes),
            Unlocks = [.. rawUnlocks.Select(u => (u.Field, u.Name))],
            UnlockPreviews = [.. rawUnlocks.Select(u => u.Field == "enable weapon model"
                ? new ResearchUnlockPreview(u.Field, u.Name, WeaponModelGrade(u.Id), SampleWeaponId(), u.Id)
                : new ResearchUnlockPreview(u.Field, u.Name, null, u.Id))],
        };
    }

    /// <summary>
    /// What research <paramref name="r"/>'s repetition <paramref name="times"/> unlocks as the research screen lists it: each record with a name,
    /// as the mods' text sources show it, without the buildings Meitou added that <paramref name="world"/>'s switches hold back
    /// (<see cref="BuiltInBuildings.Withheld"/>).
    /// </summary>
    (string Field, string Id, string Name)[] ShownUnlocks(World world, ResearchData r, int times)
    {
        var shown = new List<(string Field, string Id, string Name)>();
        foreach (var (field, id) in r.UnlocksAt(times))
        {
            if (BuiltInBuildings.HiddenUnlock(_db, field, id, world.CopperDrills, world.StockBuildings)) continue;
            if (_db.Find(id)?.ShownName() is { } name) shown.Add((field, id, name));
        }

        return [.. shown];
    }

    /// <summary>
    /// Returns a representative <c>WEAPON</c> record ID (preferring Katana) for rendering weapon-model quality icons in the tech tree.
    /// </summary>
    string SampleWeaponId()
    {
        if (_sampleWeaponId is not null) return _sampleWeaponId;

        string? first = null;
        foreach (var w in _db.OfType(FcsRecordType.Weapon))
        {
            first ??= w.StringId;
            if (string.Equals(w.Name, "Katana", StringComparison.OrdinalIgnoreCase))
                return _sampleWeaponId = w.StringId;
        }

        return _sampleWeaponId = first ?? "";
    }

    /// <summary>
    /// Returns the Kenshi item grade tier (<c>0..5</c>, matching <c>ItemGrade0..4</c>) for weapon model record <paramref name="modelId"/>, or
    /// <see langword="null"/> if no manufacturer lists it.
    /// </summary>
    int? WeaponModelGrade(string modelId)
    {
        if (_weaponModelGrades is null)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var maker in _db.OfType(FcsRecordType.WeaponManufacturer))
            {
                bool isPlayer = string.Equals(maker.Name, CraftBench.PlayerWeapons, StringComparison.OrdinalIgnoreCase);
                foreach (var m in maker.GetReferences("weapon models"))
                {
                    int lvl = m.Values.Value0;
                    int grade = lvl < 16 ? 0 : lvl < 36 ? 1 : lvl < 51 ? 2 : lvl < 66 ? 3 : lvl <= 80 ? 4 : 5;
                    if (isPlayer || !map.ContainsKey(m.TargetStringId))
                        map[m.TargetStringId] = grade;
                }
            }

            _weaponModelGrades = map;
        }

        return _weaponModelGrades.TryGetValue(modelId, out int g) ? g : null;
    }

    /// <summary>
    /// Research <paramref name="r"/> as the host offers it: its level and hours at the current repeat, whether the benches hold its cost, its progress
    /// and its texts as the mods' text sources show them.
    /// </summary>
    ResearchOption ResearchOptionOf(World world, BenchStock stock, PlayerFaction faction, ResearchData r)
    {
        var state = faction.Research;
        int times = state.Times(r.Id);
        int level = r.LevelAt(times);
        float hours = r.Hours(_constants, Settings.ResearchOption, times);
        float progress = state.Partial.TryGetValue(r.Id, out float done) ? Math.Clamp(done / (hours * (MachineData.DaySeconds / 24)), 0, 1) : 0;
        bool paid = state.Paid.Contains(r.Id, StringComparer.Ordinal);
        string name = ShownResearchName(r, times);
        string category = ShownText.Record(r.Id, r.Category, "category");

        return new ResearchOption(r.Id, name, category, level, hours, Affordable(stock, faction, r), level > state.BenchLevel, progress)
        {
            Description = ShownText.Record(r.Id, r.Description, "description"),
            Paid = paid,
            Cost = paid ? [] : ResearchCost(stock, r, times),
            Requirements = ResearchRequirements(state, r, times),
            RequirementsUnmet = !MetForQueue(state, r),
            Unlocks = [.. ShownUnlocks(world, r, times).Select(u => (u.Field, u.Name))],
        };
    }

    /// <summary>
    /// The requirements research <paramref name="r"/>'s description lists at repeat <paramref name="times"/>: its RESEARCH requirements only
    /// (<c>FUN_140495e00</c> looks them up as type 21), then for a repetition past the first the one before it, finished (the loader adds it to each
    /// copy's <c>requirements</c>, <b>Verified</b>, <c>FUN_140834b70</c>).
    /// </summary>
    (string Name, bool Finished, bool Queued)[] ResearchRequirements(ResearchState state, ResearchData r, int times)
    {
        var requirements = r.Requirements.Select(_db.Find)
            .Where(q => q is { Type: FcsRecordType.Research })
            .Select(q => (q!.ShownName(), state.IsDone(q.StringId), state.IsQueued(q.StringId)));
        if (times < 1) return [.. requirements];

        return [.. requirements, (ShownResearchName(r, times - 1), true, false)];
    }

    /// <summary>
    /// The items research <paramref name="r"/> costs at repeat <paramref name="times"/>, each with its shown name, count and whether the benches
    /// hold that count.
    /// </summary>
    (string Name, int Count, bool Held)[] ResearchCost(BenchStock stock, ResearchData r, int times) =>
        [.. r.CostAt(times).Select(c => (ShownItemName(c.Item), c.Count, stock.Of(c.Item) >= c.Count))];

    #endregion

    #region Items in and out

    /// <summary>
    /// Whether the player character may move items between its inventory and the site, the site's or the character's being the source
    /// (<paramref name="fromSite"/>), else posts "Out of trading range." (<c>FUN_14070d290</c>, <b>Verified</b>; docs/game/economy.md "Trading range").
    /// Between the player's own windows the move is unflagged: the two positions within <see cref="ItemMoveReach.Range"/> on the X/Z plane (#1361).
    /// It is flagged for a site not the player's (the stealing test <c>FUN_140711740</c>), an imprisoned character, or a source standing in a town
    /// that restricts (<see cref="ItemMoveReach.Restricts"/>); then <see cref="ProductionSettings.TransferReach"/> of the footprint or
    /// <see cref="ContainerAccess.TradingRange"/> of the position, so a small storage is never stricter than the original (#505; engine reading of
    /// the original's same place and floor, 60 or the bounds radius + 40). A site rented out to another faction as an inn unit takes and gives
    /// nothing, its landlord's own hands included (<see cref="InnRentals.IsBlockedFor"/>). <paramref name="quiet"/> leaves the message out.
    /// </summary>
    bool Near(World world, CharacterId who, BuildSite site, bool fromSite, out CharacterCold cold, bool quiet = false)
    {
        cold = null!;
        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { IsPlayer: true } c || c.Inventory is null) return false;
        cold = c;
        if (world.Players.InnRentals.IsBlockedFor(site.Id, c.Faction))
        {
            if (!quiet) world.PostAbout(c, Loc.Tr("That storage is rented to another faction."));
            return false;
        }

        var at = table.Next[slot].Position;
        float centre = Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(site.Position.X, site.Position.Z));
        bool flagged = !world.Players.MayUse(c, site) || c.InSomething == Locks.HeldState.Imprisoned
            || ItemMoveReach.Restricts(_towns, world, fromSite ? site.Position : at, world.Players.OfOrFirst(c).Index);
        bool near = flagged ? InTradingReach(site, at) : centre <= ItemMoveReach.Range;
        if (near) return true;

        if (!quiet) world.PostAbout(c, "Out of trading range.");
        return false;
    }

    /// <summary>
    /// The machine at <paramref name="site"/> when its window trades straight with the trader at <paramref name="trader"/>, for the faction of
    /// <paramref name="customer"/>: every window of the player's does while a trade is open, not only the customer's (<c>FUN_14070ff10</c>: one of
    /// the two windows is of a trade and not both are the player's), a building's too, whose owner's faction pays and is paid
    /// (<c>FUN_14054e560</c>). So a complete building of that faction, not rented out, in reach of the trader whatever the customer's place
    /// (<c>FUN_14070d290</c> between the two owners): within <see cref="ItemMoveReach.Range"/>, or <see cref="InTradingReach"/> when the building
    /// stands in a town that restricts (<see cref="ItemMoveReach.Restricts(PopulationData?, World, Vector3, int)"/>). Else null after "Out of
    /// trading range.", which <paramref name="quiet"/> leaves out.
    /// </summary>
    internal Machine? TradesAt(World world, CharacterCold customer, string site, Vector3 trader, bool quiet = false)
    {
        if (world.Offline.FrozenSite(world, site) || Site(world, site) is not { Complete: true } built || Ensure(world, built) is not { } m)
            return null;
        if (world.Players.OfCharacter(customer) is not { } side || side.Index != built.Owner) return null;
        if (world.Players.InnRentals.IsBlockedFor(built.Id, side.Index)) return null;

        bool near = ItemMoveReach.Restricts(_towns, world, built.Position, side.Index) ? InTradingReach(built, trader)
            : Vector2.Distance(new(trader.X, trader.Z), new(built.Position.X, built.Position.Z)) <= ItemMoveReach.Range;
        if (near) return m;

        if (!quiet) world.Post(side, "Out of trading range.");
        return null;
    }

    /// <summary>
    /// The one test of a flagged item move's reach of a site (<see cref="Near"/>, the loot order at a stowed storage, <see cref="AtInventory"/>, and
    /// a trade at a player's shop counter, <see cref="Trading.Counter"/>):
    /// <paramref name="at"/> within <see cref="ProductionSettings.TransferReach"/> of the footprint or <see cref="ContainerAccess.TradingRange"/> of
    /// the position on the X/Z plane.
    /// </summary>
    internal bool InTradingReach(BuildSite site, Vector3 at)
    {
        float centre = Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(site.Position.X, site.Position.Z));
        return GapTo(site, at) <= Settings.TransferReach || centre <= ContainerAccess.TradingRange;
    }

    /// <summary>
    /// Put an item into a container's grid (<see cref="ContainerAccess.ContainerFor"/>): at a free cell, or with X below 0 where it first fits
    /// (<see cref="PutInMachine.Count"/> units); a bag or limb item is refused like the machine's, and a bag holding items by a bag on the ground
    /// (the original refuses it only into a CONTAINER's inventory; a building's grid takes it). A worn item re-dresses the character, so a weapon
    /// put away leaves its hand (#761). Any container that takes the item (<see cref="ContainerAccess.Takes"/>) gets it, a building shop's stock one too,
    /// whose goods it then joins, as the original (docs/game/locks.md "Containers"); its stolen mark as <see cref="PutInGrid"/>.
    /// </summary>
    void PutInContainer(World world, Locks.Fixture container, CharacterCold cold, PutInMachine put)
    {
        if (world.Offline.Frozen(container.Owner)) return;

        var root = cold.Inventory!;
        var storage = container.Contents!;
        var token = put.Item;
        var item = Player.HeldItems.Find(root.All(), token, checkQuality: false);
        if (item is null || item.LockedOn ||
            !InventoryCommands.IsMovableSection(item.Section) || item.Contents is not null && item.Section == "backpack_attach") return;
        var owner = root.Items.Contains(item) ? root : root.Backpack?.Contents;
        if (owner is null || Trading.BlueprintReading.Refuses(world, item, put)) return;
        if (ModKeeps(world, put.Site, container, item, cold, put.Character, StorageUse.Put)) return;

        string section = GroundBags.IsKey(put.Site) ? "backpack_content" : "main";
        if (InventoryCommands.SlotRefusal(section, item) is { } refused)
        {
            if (refused.Length > 0) world.Post(put, refused);
            return;
        }
        if (!ContainerAccess.Takes(world, _db, put.Site, container, item))
        {
            world.Post(put, "Invalid container type.");
            return;
        }

        bool worn = InventoryCommands.IsEquipmentSection(item.Section);
        if (!PutInGrid(world, owner, item, storage, put, Player.HeldItemTheft.PutMark(item, container.Owner), section)) return;

        world.Machines.Touch();
        if (worn) Assembly?.RefreshEquipment(cold);
    }

    /// <summary>
    /// Whether the mods' rule of a mod container's main grid refuses <paramref name="item"/> going in or coming out by a click
    /// (<see cref="ContainerSections.GridRefusal"/>; never for the game's own containers), its reason posted to the character's faction.
    /// </summary>
    static bool ModKeeps(World world, string site, Locks.Fixture container, ItemInstance item, CharacterCold cold, CharacterId who, StorageUse use)
    {
        if (ContainerSections.GridRefusal(world, site, container, item, who, use) is not { } why) return false;

        if (why.Length > 0) world.PostAbout(cold, why);
        return true;
    }

    /// <summary>
    /// Moves an item from <paramref name="owner"/> into a storage grid: with X below 0 where it first fits (<see cref="PutInMachine.Count"/>
    /// units; <see cref="NoRoomThere"/> when none does), else at the free cell asked for. False when nothing moved. The units put in take the stolen
    /// mark <paramref name="arriving"/> (<see cref="Player.HeldItemTheft.PutMark"/>, <see cref="Player.HeldItemTheft.StoreMark"/>) before they stack;
    /// what stays keeps its mark.
    /// </summary>
    static bool PutInGrid(World world, Inventory owner, ItemInstance item, Inventory storage, PutInMachine put, StolenMark arriving,
        string section = "main")
    {
        var mark = item.Mark;
        item.Mark = arriving;
        bool moved = MoveIntoGrid(owner, item, storage, put, section);
        if (owner.Items.Contains(item)) item.Mark = mark;   // what stayed keeps its mark
        if (!moved && put.X < 0) world.Post(put, NoRoomThere);
        return moved;
    }

    /// <summary>
    /// What the player reads when a right click finds no room in a building or a container (the original's text for it).
    /// </summary>
    const string NoRoomThere = "No room for that item.";

    /// <summary>
    /// The move of <see cref="PutInGrid"/>.
    /// </summary>
    static bool MoveIntoGrid(Inventory owner, ItemInstance item, Inventory storage, PutInMachine put, string section)
    {
        if (put.X < 0) return InventoryCommands.MoveUnits(owner, item, InventoryCommands.ClickCount(item, put.Count), storage, section) > 0;
        if (put.Y < 0 || put.X > storage.Width - item.Width || put.Y > storage.Height - item.Height
            || !storage.IsFree(section, put.X, put.Y, item.Width, item.Height))
            return false;

        owner.Remove(item);
        item.Section = section;
        item.X = put.X;
        item.Y = put.Y;
        storage.Items.Add(item);
        return true;
    }

    /// <summary>
    /// Take an item (<see cref="TakeFromMachine.Count"/> units) out of a container into the character's inventory
    /// (<see cref="InventoryCommands.MoveInto"/>); what does not fit stays in the container (<see cref="PostNoRoom"/> when nothing fits), and money a
    /// player's character takes becomes cats (<see cref="PlayerSystem.CashTaken"/>). Taken from another faction's container it is stolen from
    /// its resident (<see cref="Crime.CrimeSystem.GoodsMark"/>; unmarked with nobody living there): a Theft and the steal roll
    /// (<see cref="Crime.CrimeSystem.Steal"/>), caught, nothing moves.
    /// </summary>
    void TakeFromContainer(World world, Locks.Fixture container, CharacterCold cold, TakeFromMachine take)
    {
        if (Factions.ClanShield.KeepsGoods(world, take.Character, ItemOwner.AtSite(take.Site))) return;

        var storage = container.Contents!;
        if (take.Index < 0 || take.Index >= storage.Items.Count) return;
        var item = storage.Items[take.Index];
        if (Trading.BlueprintReading.Refuses(world, item, take)) return;
        if (ModKeeps(world, take.Site, container, item, cold, take.Character, StorageUse.Take)) return;

        var mark = item.Mark;
        if (container.Owner >= 0 && container.Owner != cold.Faction && Crime.CrimeSystem.IsStealing(world, container)
            && mark == StolenMark.None)
            item.Mark = Crime.CrimeSystem.GoodsMark(world, Crime.StealSource.Of(container));

        bool bagFirst = BagFirst(world, cold, take);
        int wanted = InventoryCommands.ClickCount(item, take.Count);
        bool room = PlayerSystem.BecomesCats(world, cold, item) || InventoryCommands.HasRoomFor(cold.Inventory!, item, bagFirst, cold);
        if (Caught(world, container, take.Character, room))
        {
            item.Mark = mark;
            if (!room) PostNoRoom(world, cold, item);
            Crime.GoodsTakenObservers.Report(world, take.Character, container.Owner, CharacterId.None, take.Site, item.Record, wanted, caught: true);
            return;
        }

        string record = item.Record;
        int moved = TakeInto(world, storage, item, wanted, cold, bagFirst, out bool worn);
        Crime.GoodsTakenObservers.Report(world, take.Character, container.Owner, CharacterId.None, take.Site, record, moved, caught: false);
        if (storage.Items.Contains(item)) item.Mark = mark;   // what stayed keeps its mark
        if (worn) Assembly?.RefreshEquipment(cold);
        if (moved > 0) world.Machines.Touch();
        else PostNoRoom(world, cold, item);
    }

    /// <summary>
    /// Tells the player that the character <paramref name="cold"/> has no room for the item a right click would have moved to it (the original's
    /// "No room for that item.", result 2 of <c>FUN_140713d20</c>, whatever window the item comes out of).
    /// </summary>
    static void PostNoRoom(World world, CharacterCold cold, ItemInstance item) =>
        world.PostAbout(cold, Loc.Tr("{1} has no room for {2}.", world.ShownName(cold, ShownPlace.Notice), item.ShownName()));

    /// <summary>
    /// The crime side of a take out of <paramref name="container"/>: the Theft and the steal roll (<see cref="Crime.CrimeSystem.Steal"/>), or the
    /// Theft alone when the taker has no <paramref name="room"/> (<see cref="Crime.CrimeSystem.PendSteal"/>: no roll, no thievery XP, #796). True:
    /// caught or no room, nothing moves.
    /// </summary>
    internal static bool Caught(World world, Locks.Fixture container, CharacterId taker, bool room)
    {
        if (world.SystemOf<Crime.CrimeSystem>() is not { } crimes || !world.Characters.TryResolveNext(taker, out int thief)) return !room;

        if (!room) crimes.PendSteal(world, thief, container, Crime.CrimeSystem.TakeKind.RightClick);
        return !room || crimes.Steal(world, thief, container, Crime.CrimeSystem.TakeKind.RightClick);
    }

    /// <summary>
    /// The complete machine at <paramref name="site"/> when <paramref name="who"/> (one of the player's characters) may move items in and out of it
    /// from where it stands, the site's or the character's being the source (<paramref name="fromSite"/>); posts why not (too far, rented out to
    /// another faction) unless <paramref name="quiet"/>. For the held item (<see cref="PlayerState.Held"/>).
    /// </summary>
    internal Machine? Reach(World world, CharacterId who, string site, bool fromSite, out CharacterCold? cold, bool quiet = false)
    {
        cold = null;
        if (Site(world, site) is not { Complete: true } built || Ensure(world, built) is not { } m
            || !Near(world, who, built, fromSite, out var c, quiet))
        {
            return null;
        }

        cold = c;
        return m;
    }

    /// <summary>
    /// Puts the player's item into the machine (or the container) named.
    /// </summary>
    void Put(World world, PutInMachine put)
    {
        if (RefusedFrozen(world, put, put.Site)) return;

        if (ContainerAccess.ContainerFor(world, put.Site, put.Character, out var holder) is { } container)
        {
            if (holder is not null && put.Slot == -1) PutInContainer(world, container, holder, put);
            return;
        }

        if (Site(world, put.Site) is not { Complete: true } site || Ensure(world, site) is not { } m
            || !Near(world, put.Character, site, fromSite: false, out var cold))
            return;

        var root = cold.Inventory!;
        var token = put.Item;
        var item = Player.HeldItems.Find(root.All(), token, checkQuality: false);
        if (item is null || item.LockedOn || !InventoryCommands.IsMovableSection(item.Section)) return;
        var owner = root.Items.Contains(item) ? root : root.Backpack?.Contents;
        if (owner is null || Trading.BlueprintReading.Refuses(world, item, put)) return;

        // A worn item re-dresses the character, so a weapon put away leaves its hand (#761).
        bool worn = InventoryCommands.IsEquipmentSection(item.Section);
        bool moved = put.Slot >= 0 ? PutInInput(world, m, owner, item, put) : PutInStorage(world, m, owner, item, put);
        if (!moved) return;

        world.Machines.Touch();
        if (worn) Assembly?.RefreshEquipment(cold);
    }

    /// <summary>
    /// Puts units of an item into the machine's input slot of its record, as many as it has room for (<see cref="NoRoomThere"/> when it
    /// is full). False when nothing moved.
    /// </summary>
    static bool PutInInput(World world, Machine m, Inventory owner, ItemInstance item, PutInMachine put)
    {
        if (put.Slot >= m.Inputs.Length || m.Inputs[put.Slot] is not { } input || !input.Takes(item.Record)) return false;
        int room = input.Recipe.Capacity - input.Count;
        int n = Math.Min(room, put.Count > 0 ? Math.Min(put.Count, item.Quantity) : item.Quantity);
        if (n <= 0)
        {
            world.Post(put, NoRoomThere);
            return false;
        }

        input.Count += n;
        item.Quantity -= n;
        if (item.Quantity == 0) owner.Remove(item);
        return true;
    }

    /// <summary>
    /// Puts an item into the machine's storage grid (<see cref="PutInGrid"/>); a storage refuses what it does not take by hand. A bag holding items
    /// goes in: the original refuses one only into a CONTAINER's inventory. False when nothing moved.
    /// </summary>
    static bool PutInStorage(World world, Machine m, Inventory owner, ItemInstance item, PutInMachine put)
    {
        if (m.Storage is not { } storage || m.Closed || item.Contents is not null && item.Section == "backpack_attach") return false;

        if (m.Data.IsStorage && !m.Data.TakesByHand(item.Record, item.Type) || !InventoryCommands.KeptIn(m.Data.Id, item))
        {
            world.Post(put, Loc.Tr("{1} does not take {2}.", ShownText.Record(m.Data.Id, m.Data.Name), item.ShownName()));
            return false;
        }

        if (world.Players.SeatOf(put) is not { } seat) return false;

        return PutInGrid(world, owner, item, storage, put, Player.HeldItemTheft.StoreMark(world, seat, put.Site, item));
    }

    /// <summary>
    /// Takes an item out of the machine (or the container) named.
    /// </summary>
    void Take(World world, TakeFromMachine take)
    {
        if (RefusedFrozen(world, take, take.Site)) return;

        if (ContainerAccess.ContainerFor(world, take.Site, take.Character, out var holder) is { } container)
        {
            if (holder is not null && take.Slot == -1) TakeFromContainer(world, container, holder, take);
            return;
        }

        if (Site(world, take.Site) is not { Complete: true } site || world.Machines.Find(take.Site) is not { } m
            || !Near(world, take.Character, site, fromSite: true, out var cold))
            return;
        var goods = TownGoods(take.Site);
        int owner = goods?.Owner ?? site.Owner;
        if (Factions.ClanShield.KeepsGoods(world, take.Character, ItemOwner.AtSite(take.Site))) return;
        var (record, wanted) = world.GoodsTakenObservers.Active && owner >= 0 ? Wanted(m, take) : ("", 0);
        bool room = true;
        if (CaughtTaking(world, goods, take.Character, cold, with => room = RoomFor(world, m, cold, take, with), out var mark))
        {
            var refused = room ? null : take.Slot == -1 ? m.Storage!.Items[take.Index] : _items.Create(Wanted(m, take).Record, 1);
            if (refused is not null) PostNoRoom(world, cold, refused);
            if (wanted > 0)
                Crime.GoodsTakenObservers.Report(world, take.Character, owner, CharacterId.None, take.Site, record, wanted, true);
            return;
        }

        int before = wanted > 0 ? Units(cold.Inventory!, record) : 0;
        TakeOut(world, m, cold, take, mark);
        if (wanted > 0)
        {
            int moved = Units(cold.Inventory!, record) - before;
            Crime.GoodsTakenObservers.Report(world, take.Character, owner, CharacterId.None, take.Site, record, moved, caught: false);
        }
    }

    /// <summary>
    /// What a take out of machine <paramref name="m"/> asks for: the item record and the units (a stored item's click count, a crafted item, the
    /// output's or an input's units); none for a bad slot or index.
    /// </summary>
    static (string Record, int Units) Wanted(Machine m, TakeFromMachine take)
    {
        int Clamp(int count) => take.Count > 0 ? Math.Min(count, take.Count) : count;

        if (take.Slot == -1)
        {
            return m.Storage is { } storage && take.Index >= 0 && take.Index < storage.Items.Count
                ? (storage.Items[take.Index].Record, InventoryCommands.ClickCount(storage.Items[take.Index], take.Count))
                : ("", 0);
        }

        if (take.Slot == -2 && m.Craft is { } craft)
        {
            if (take.Index < 0 || take.Index >= craft.Done.Count) return ("", 0);

            var made = craft.Done[take.Index];
            return (made.Record, Clamp(made.Quantity));
        }
        if (take.Slot == -2) return m.Output is { } output ? (output.Recipe.Item, Clamp(output.Count)) : ("", 0);

        if (take.Slot < 0 || take.Slot >= m.Inputs.Length) return ("", 0);

        var (record, units) = InputHeld(m.Inputs[take.Slot]);
        return (record, Clamp(units));
    }

    /// <summary>
    /// What a take out of an input section gets: its first leftover stack (<see cref="InputSlot.Strays"/>), else its own items.
    /// </summary>
    static (string Item, int Count) InputHeld(InputSlot input) =>
        input.Strays is [var first, ..] ? (first.Item, first.Count) : (input.Item, input.Count);

    /// <summary>
    /// The units of <paramref name="record"/> an inventory holds, bags included.
    /// </summary>
    static int Units(Inventory inventory, string record) => inventory.All().Where(i => i.Record == record).Sum(i => i.Quantity);

    /// <summary>
    /// The take itself, once it is not caught: a stored item, a crafted one, or units of the output or an input.
    /// </summary>
    void TakeOut(World world, Machine m, CharacterCold cold, TakeFromMachine take, StolenMark mark)
    {
        var root = cold.Inventory!;
        if (take.Slot == -1)
        {
            TakeStored(world, m, cold, take, mark);
            return;
        }

        if (take.Slot == -2 && m.Craft is { } craft)
        {
            TakeCrafted(world, craft, cold, take, mark, BagFirst(world, cold, take));
            return;
        }

        (string Item, int Count) held = take.Slot == -2
            ? (m.Output?.Recipe.Item ?? "", m.Output?.Count ?? 0)
            : take.Slot >= 0 && take.Slot < m.Inputs.Length ? InputHeld(m.Inputs[take.Slot]) : ("", 0);
        if (take.Count > 0) held.Count = Math.Min(held.Count, take.Count);
        if (held.Count <= 0 || _items.Create(held.Item, held.Count) is not { } made) return;
        made.Mark = mark;
        int moved = Placed(root, made, BagFirst(world, cold, take), InventoryCommands.MainClosed(cold));
        if (moved <= 0)
        {
            PostNoRoom(world, cold, made);
            return;
        }
        if (take.Slot == -2) m.Output!.Count -= moved;
        else if (m.Inputs[take.Slot].Strays.Count > 0) m.Inputs[take.Slot].TakeStray(held.Item, moved);
        else m.Inputs[take.Slot].Count -= moved;
        world.Machines.Touch();
    }

    /// <summary>
    /// Whether a take puts into the taker's bag first: its bag window is open, or the player's "Loot into backpack" is on.
    /// </summary>
    static bool BagFirst(World world, CharacterCold cold, TakeFromMachine take) => take.BagFirst || cold.IsPlayer && world.TakeIntoBackpack;

    /// <summary>
    /// Whether the take out of town machine <paramref name="m"/> finds room for one unit with the stolen mark <paramref name="mark"/> (a dry run): a
    /// stored item as <see cref="TakeStored"/> moves it, an output or input unit as <see cref="Placed"/> adds it. A take that moves nothing for other
    /// reasons (a bad index, a crafted item) counts as room, so its own refusal stands.
    /// </summary>
    bool RoomFor(World world, Machine m, CharacterCold cold, TakeFromMachine take, StolenMark mark)
    {
        if (take.Slot == -1)
        {
            if (m.Storage is not { } storage || take.Index < 0 || take.Index >= storage.Items.Count) return true;

            var item = storage.Items[take.Index];
            if (PlayerSystem.BecomesCats(world, cold, item)) return true;

            var kept = item.Mark;
            if (mark != StolenMark.None && kept == StolenMark.None) item.Mark = mark;
            bool room = InventoryCommands.HasRoomFor(cold.Inventory!, item, BagFirst(world, cold, take), cold);
            item.Mark = kept;
            return room;
        }
        if (take.Slot == -2 && m.Craft is not null) return true;

        string record = take.Slot == -2 ? m.Output?.Recipe.Item ?? ""
            : take.Slot >= 0 && take.Slot < m.Inputs.Length ? InputHeld(m.Inputs[take.Slot]).Item
            : "";
        if (_items.Create(record, 1) is not { } unit) return true;

        unit.Mark = mark;
        return cold.Inventory!.HasRoomFor(unit, InventoryCommands.MainClosed(cold));
    }

    /// <summary>
    /// Takes an item out of a machine's storage grid into the character's inventory (what does not fit stays in the storage,
    /// <see cref="PostNoRoom"/> when nothing fits; money a player's character takes becomes cats); the units taken get <paramref name="mark"/> when
    /// it is a theft (<see cref="CaughtTaking"/>).
    /// </summary>
    void TakeStored(World world, Machine m, CharacterCold cold, TakeFromMachine take, StolenMark mark)
    {
        if (m.Storage is not { } storage || m.Closed || take.Index < 0 || take.Index >= storage.Items.Count) return;

        var item = storage.Items[take.Index];
        if (Trading.BlueprintReading.Refuses(world, item, take)) return;
        var kept = item.Mark;
        if (mark != StolenMark.None && kept == StolenMark.None) item.Mark = mark;

        int moved = TakeInto(world, storage, item, InventoryCommands.ClickCount(item, take.Count), cold, BagFirst(world, cold, take), out bool worn);
        if (storage.Items.Contains(item)) item.Mark = kept;   // what stayed keeps its mark
        if (moved > 0) world.Machines.Touch();
        else PostNoRoom(world, cold, item);
        if (worn) Assembly?.RefreshEquipment(cold);
    }

    /// <summary>
    /// A right click's take of <paramref name="units"/> of <paramref name="item"/> out of <paramref name="from"/> into the taker's inventory
    /// (<see cref="InventoryCommands.MoveInto"/>), or into its faction's purse as cats when it is money a player's character takes
    /// (<see cref="PlayerSystem.CashTaken"/>, the whole stack); the units taken.
    /// </summary>
    int TakeInto(World world, Inventory from, ItemInstance item, int units, CharacterCold cold, bool bagFirst, out bool worn)
    {
        worn = false;
        int stack = item.Quantity;
        if (PlayerSystem.CashTaken(world, _towns, cold, from, item)) return stack;

        return InventoryCommands.MoveInto(from, item, units, cold.Inventory!, bagFirst, out worn, cold);
    }

    #endregion
}
