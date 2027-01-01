using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Ai;

/// <summary>
/// A town's public buildings with a general node by zone, its shops, its public bars, its outdoor tables and the guard posts off the doors of its
/// standing buildings, as <see cref="TownPlaceIndex.Refresh"/> last found them.
/// </summary>
sealed record TownPlaces(IReadOnlyDictionary<ZoneCoordinate, TownBuilding[]> Wander, IReadOnlyList<TownBuilding> Shops,
    IReadOnlyList<TownBuilding> Bars,
    IReadOnlyList<TownBuilding> OutdoorTables, IReadOnlyList<TownBuilding> Workplaces,
    IReadOnlyDictionary<TownBuilding, ulong> Stock, IReadOnlyList<SeatClaim> Seats, IReadOnlyDictionary<TownBuilding, int> SeatOwners,
    IReadOnlyList<TownBuilding> Public, IReadOnlyList<SeatClaim> Posts)
{
    /// <summary>
    /// No shop counter a player built.
    /// </summary>
    static readonly Dictionary<string, List<string>> NoCounters = [];

    /// <summary>
    /// The shop counters the players built, their site ids by the key of the building each stands in
    /// (<see cref="Trading.PlayerShopSites.CounterIds"/>), of every town the refresh found.
    /// </summary>
    public IReadOnlyDictionary<string, List<string>> PlayerCounters { get; init; } = NoCounters;
}

/// <summary>
/// The towns' places for the AI's squads, by town site (<see cref="TownPlaces"/>): rebuilt in the serial step on the package cadence, read by the
/// think on every worker. Derived, not hashed.
/// </summary>
sealed class TownPlaceIndex(PopulationData data)
{
    /// <summary>
    /// The places of a town not looked at (or of no town): none.
    /// </summary>
    public static readonly TownPlaces None = new(new Dictionary<ZoneCoordinate, TownBuilding[]>(), [], [], [], [],
        new Dictionary<TownBuilding, ulong>(), [], new Dictionary<TownBuilding, int>(), [], []);

    /// <summary>
    /// The BuildingFunction bits a worker looks for (mask <c>0x41a</c> of <c>FUN_1408cac60</c> / <c>FUN_1408cadb0</c>, read as bits,
    /// <b>Observed</b>): MINE, RESEARCH, REFINERY, CRAFTING.
    /// </summary>
    internal const int WorkFunctions = 0x41a;

    /// <summary>
    /// The places of each town looked at, by site: rebuilt in the serial step, read by the think on every worker (derived, not hashed).
    /// </summary>
    readonly Dictionary<int, TownPlaces> _places = [];

    /// <summary>
    /// First workplace in refresh order per key, shared by job reservations and parallel AI lookups.
    /// </summary>
    readonly Dictionary<string, TownBuilding> _workplaces = new(StringComparer.Ordinal);

    /// <summary>
    /// A layout changed or a town left the current pass.
    /// </summary>
    bool _workplacesChanged;

    /// <summary>
    /// Structural inputs to the last classification, in placement order. Replaced building records invalidate even when their ids match.
    /// </summary>
    readonly Dictionary<int, PlaceState[]> _layouts = [];

    /// <summary>
    /// Walkability and terrain snapshot references under which each town's <see cref="TownPlaces.Posts"/> were last grounded, so unchanged towns
    /// reuse their cached posts without re-running door rays.
    /// </summary>
    readonly Dictionary<int, PostCacheKey> _postKeys = [];

    /// <summary>
    /// Reference-compared inputs that determine a town's grounded <see cref="TownPlaces.Posts"/> once its building layout is unchanged.
    /// </summary>
    readonly struct PostCacheKey(IWalkability walkability, object? navWorld, object? doorGeometry, object? terrainPatches)
    {
        /// <summary>
        /// The world's walkability instance.
        /// </summary>
        public readonly IWalkability Walkability = walkability;

        /// <summary>
        /// The immutable navmesh world snapshot, when backed by <see cref="Navigation.NavmeshWalkability"/>.
        /// </summary>
        public readonly object? NavWorld = navWorld;

        /// <summary>
        /// The door geometry reference, when backed by <see cref="Navigation.NavmeshWalkability"/>.
        /// </summary>
        public readonly object? DoorGeometry = doorGeometry;

        /// <summary>
        /// The immutable terrain patches list reference.
        /// </summary>
        public readonly object? TerrainPatches = terrainPatches;

        /// <summary>
        /// Whether every cached reference still matches <paramref name="other"/>.
        /// </summary>
        public bool Matches(in PostCacheKey other) =>
            ReferenceEquals(Walkability, other.Walkability)
            && ReferenceEquals(NavWorld, other.NavWorld)
            && ReferenceEquals(DoorGeometry, other.DoorGeometry)
            && ReferenceEquals(TerrainPatches, other.TerrainPatches);
    }

    /// <summary>
    /// Per-building inputs that can change without replacing the placement.
    /// </summary>
    readonly record struct PlaceState(TownBuilding Building, bool Open, bool Shop, bool Bar, bool Standing, bool Furnished, bool Outdoor);

    /// <summary>
    /// The workplaces of each town 189 can really work at (<see cref="AiSystem.RealWork"/>), by site: rebuilt with the places (derived, not hashed).
    /// </summary>
    readonly Dictionary<int, IReadOnlyList<TownBuilding>> _realWork = [];

    /// <summary>
    /// The workplaces of each outpost a squad has as its town (<see cref="Blackboard.Outpost"/>), by the player town's number, and those 189 can
    /// really work at: rebuilt with the places (derived, not hashed).
    /// </summary>
    readonly Dictionary<int, (IReadOnlyList<TownBuilding> All, IReadOnlyList<TownBuilding> Real)> _outposts = [];

    /// <summary>
    /// The shops of each outpost that has one, by the player town's number (<see cref="OutpostShops"/>): rebuilt with the places (derived, not
    /// hashed).
    /// </summary>
    readonly Dictionary<int, TownPlaces> _outpostShops = [];

    /// <summary>
    /// The places of each outpost a squad has as its town (<see cref="Blackboard.Outpost"/>), by the player town's number: where its squads
    /// wander and sit (<see cref="AddOutpostPlaces"/>). Rebuilt with the places (derived, not hashed); none without such a squad.
    /// </summary>
    readonly Dictionary<int, TownPlaces> _outpostPlaces = [];

    /// <summary>
    /// The wall gates of each outpost a squad has as its town, by the player town's number (<see cref="OutpostGates"/>): rebuilt with the places
    /// (derived, not hashed); none without such a squad.
    /// </summary>
    readonly Dictionary<int, IReadOnlyList<TownBuilding>> _outpostGates = [];

    /// <summary>
    /// The stand-in of each player-built workplace, by site id: kept across refreshes, as a worker holds its workplace by reference
    /// (<see cref="AiMind.WorkPost"/>); a site whose record changed gets a new one (derived, not hashed).
    /// </summary>
    readonly Dictionary<string, TownBuilding> _standIns = new(StringComparer.Ordinal);

    /// <summary>
    /// The seat pieces of the outposts squads have as their town, and their stand-ins (<see cref="OutpostSeats"/>).
    /// </summary>
    readonly OutpostSeats _outpostSeats = new(data);

    /// <summary>
    /// The state of the period being refreshed (<see cref="RefreshSlice"/>): null before the first.
    /// </summary>
    Refresher? _pass;

    /// <summary>
    /// First machine at each (X, Z) coordinate in <see cref="Production.MachineRegistry.All"/>, rebuilt on demand once one came, went or moved, for
    /// <see cref="AiSystem.RealWork(World, TownBuilding, Dictionary{ValueTuple{float, float}, Production.Machine}?)"/>.
    /// </summary>
    readonly Dictionary<(float X, float Z), Production.Machine> _machinesByPos = [];

    /// <summary>
    /// The machine registry with its revision and moves that <see cref="_machinesByPos"/> was built for.
    /// </summary>
    (Production.MachineRegistry? Registry, long Revision, long Moves) _machinesByPosKey;

    /// <summary>
    /// Returns <see cref="_machinesByPos"/> up to date for <paramref name="world"/>'s machines and their places.
    /// </summary>
    Dictionary<(float X, float Z), Production.Machine> MachinesByPosition(World world)
    {
        var machines = world.Machines;
        var key = (machines, machines.Revision, machines.Moves);
        if (_machinesByPosKey == key) return _machinesByPos;

        _machinesByPos.Clear();
        var all = machines.All;
        for (int i = 0; i < all.Count; i++)
        {
            var m = all[i];
            _machinesByPos.TryAdd((m.Position.X, m.Position.Z), m);
        }

        _machinesByPosKey = key;
        return _machinesByPos;
    }

    /// <summary>
    /// The places of town <paramref name="site"/> (<see cref="None"/> when it was not looked at).
    /// </summary>
    public TownPlaces Of(int site) => site >= 0 && _places.TryGetValue(site, out var p) ? p : None;

    /// <summary>
    /// The places of <paramref name="town"/>, a placed town's (<see cref="Of(int)"/>) or a player town's (an outpost some squad has as its town:
    /// where to wander and sit, <see cref="AddOutpostPlaces"/>); <see cref="None"/> for no town and for any other outpost.
    /// </summary>
    public TownPlaces Of(CampaignTown town)
    {
        if (town.Site >= 0) return Of(town.Site);

        return town.PlayerTown > 0 && _outpostPlaces.TryGetValue(town.PlayerTown, out var p) ? p : None;
    }

    /// <summary>
    /// Whether the places of town <paramref name="site"/> were looked at since the last refresh.
    /// </summary>
    public bool Has(int site) => _places.ContainsKey(site);

    /// <summary>
    /// The workplaces of <paramref name="town"/> 189 can really work at (none for a town not looked at).
    /// </summary>
    public IReadOnlyList<TownBuilding> RealWorkOf(int town) => town >= 0 && _realWork.TryGetValue(town, out var real) ? real : [];

    /// <summary>
    /// The workplaces of outpost <paramref name="number"/> (a player town's number): its complete, standing buildings with a function in
    /// <see cref="WorkFunctions"/> that the finder's <c>couldIOperate</c> takes (<see cref="NeedsWork"/>), each a stand-in known by its site id (<see cref="TownBuilding.RuntimeKey"/>, the id of its machine); 189
    /// takes only those it can really work at (<paramref name="real"/>, <see cref="AiSystem.RealWork"/>). None for an outpost not looked at.
    /// </summary>
    public IReadOnlyList<TownBuilding> OutpostWorkplaces(int number, bool real)
    {
        if (!_outposts.TryGetValue(number, out var work)) return [];

        return real ? work.Real : work.All;
    }

    /// <summary>
    /// The places of outpost <paramref name="number"/> (a player town's number) for its shoppers: its shops and what they stock, nothing else (a town
    /// of the player's faction gets no random shopping, so its other public buildings are never picked). <see cref="None"/> for an outpost without
    /// a shop.
    /// </summary>
    public TownPlaces OutpostShops(int number) => _outpostShops.TryGetValue(number, out var p) ? p : None;

    /// <summary>
    /// The wall gates of outpost <paramref name="number"/> (a player town's number) a squad has as its town (<see cref="AddOutpostGates"/>); none
    /// for an outpost not looked at.
    /// </summary>
    public IReadOnlyList<TownBuilding> OutpostGates(int number) => _outpostGates.TryGetValue(number, out var gates) ? gates : [];

    /// <summary>
    /// The workplace known by <paramref name="key"/> (<see cref="TownBuilding.Key"/>: a town building's <c>x.y:instance</c>, an outpost stand-in's
    /// site id) among the towns and outposts the last refresh looked at; null when none is.
    /// </summary>
    public TownBuilding? FindWorkplace(string key) => key is null ? null : _workplaces.GetValueOrDefault(key);

    /// <summary>
    /// Publish once after a serial refresh. Preserve the first match, including town priority over outposts.
    /// </summary>
    void IndexWorkplaces()
    {
        if (!_workplacesChanged) return;

        _workplaces.Clear();
        foreach (var places in _places.Values)
            foreach (var building in places.Workplaces) _workplaces.TryAdd(building.Key, building);

        foreach (var work in _outposts.Values)
            foreach (var building in work.All) _workplaces.TryAdd(building.Key, building);

        _workplacesChanged = false;
    }

    /// <summary>
    /// The outposts' workplaces as the last refresh found them, by outpost number in order.
    /// </summary>
    public IEnumerable<TownBuilding> OutpostStandIns() => _outposts
        .OrderBy(o => o.Key)
        .SelectMany(o => o.Value.All);

    /// <summary>
    /// The buildings wandering in <paramref name="town"/> can go to from <paramref name="at"/>: its public ones in the zone of that point.
    /// </summary>
    public IReadOnlyList<TownBuilding> WanderIn(CampaignTown town, Vector3 at) =>
        Of(town).Wander.TryGetValue(WorldLayout.ZoneOf(at.X, at.Z), out var list) ? list : [];

    /// <summary>
    /// The towns' places for the AI's squads (serial, on the package cadence). A bar is a building whose residents' template has <c>building
    /// designation</c> BAR (the original's hang-around-bar package picks one of those in the home town, docs/game/ai-tasks.md "Town goals",
    /// Observed); a shop one whose residents trade (<see cref="SquadTemplate.HasShop"/>, standing for the original's shop designation), and public,
    /// as the original's shop finders require. Residents are the squads living there, else
    /// the level data's <c>residents template</c>; the layout flags <c>is bar</c> / <c>is shop</c> count too. A building is public as its residents'
    /// template's <c>public day</c> (the original writes it over the home's flag), else as its level state's <c>is public day</c>, else public
    /// (engine choice: the original's default is Unknown); a town building the player owns as its Open to public toggle once set (the stats panel,
    /// <see cref="Locks.FixtureRegistry.PublicOf"/>). A public town building the player owns with an interior and a shop counter the player built in
    /// it is a shop too (<see cref="Trading.PlayerShops"/>), and so is a public building the player built in an outpost with one
    /// (<see cref="OutpostShops"/>).
    /// </summary>
    public void Refresh(World world, AiSystem ai)
    {
        _places.Clear();
        _layouts.Clear();
        _postKeys.Clear();
        _realWork.Clear();
        var refresh = Begin(world, ai);

        refresh.AddTowns();
        AddOutpostsAndStandIns(world, ai, refresh.Shops);
        IndexWorkplaces();
    }

    /// <summary>
    /// The refresh of a server's world, spread over the package cadence's period (<see cref="ServerScaling.PackageSpread"/>; <b>Engine</b>): on the
    /// first slice of each period what is not of one town (the outposts, the shop counters, the homes and the stand-ins), on every slice the
    /// places of the towns whose site number leaves <paramref name="slice"/> modulo <paramref name="slices"/> that a squad is in or has as its
    /// town, and the places of a town no squad looks at any more dropped. A town's places are as old as its slice, at most a period.
    /// </summary>
    public void RefreshSlice(World world, AiSystem ai, int slice, int slices)
    {
        if (slice == 0 || _pass is null) StartPass(world, ai);

        _pass!.AddTowns(slice, slices);
        IndexWorkplaces();
    }

    /// <summary>
    /// The places of town <paramref name="site"/> when a squad meets it before its slice (a server's world, <see cref="RefreshSlice"/>): found
    /// with the period's shared state, without the outposts.
    /// </summary>
    public void AddTown(World world, AiSystem ai, int site)
    {
        if (_pass is null) StartPass(world, ai);

        _pass!.AddPlaces(site);
        IndexWorkplaces();
    }

    /// <summary>
    /// Starts a period of <see cref="RefreshSlice"/>: the shared state of the towns' places and the outposts, all as of now.
    /// </summary>
    void StartPass(World world, AiSystem ai)
    {
        _pass = Begin(world, ai);
        AddOutpostsAndStandIns(world, ai, _pass.Shops);
    }

    /// <summary>
    /// Starts a refresh with empty outpost maps, the current shop counters and the squads' homes.
    /// </summary>
    Refresher Begin(World world, AiSystem ai)
    {
        _workplacesChanged = true;
        _outposts.Clear();
        _outpostShops.Clear();
        _outpostPlaces.Clear();
        _outpostGates.Clear();
        var shops = new Trading.PlayerShopSites(world, data.PlayerFactionsOf(world));
        var refresh = new Refresher(this, world, ai, data, shops);

        refresh.NoteHomes();
        return refresh;
    }

    /// <summary>
    /// The outposts' places, workplaces, shops (from the shop counters the refresh found, <paramref name="shops"/>) and gates, then the stand-ins
    /// and seat pieces of what no outpost has any more dropped.
    /// </summary>
    void AddOutpostsAndStandIns(World world, AiSystem ai, Trading.PlayerShopSites shops)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        AddOutposts(world, ai, seen);
        AddOutpostShops(world, ai, seen, shops);

        foreach (string gone in _standIns.Keys.Where(id => !seen.Contains(id)).ToList()) _standIns.Remove(gone);
        _outpostSeats.Prune(seen);
    }

    /// <summary>
    /// Per-outpost lists gathered in a single pass over <see cref="Construction.BuildingRegistry.All"/> (<see cref="AddOutposts"/>).
    /// </summary>
    sealed class OutpostBuckets
    {
        /// <summary>
        /// Workplaces in the outpost.
        /// </summary>
        public readonly List<TownBuilding> Work = [];

        /// <summary>
        /// Public interior buildings to wander in the outpost.
        /// </summary>
        public readonly List<TownBuilding> Wander = [];

        /// <summary>
        /// Wall gates in the outpost.
        /// </summary>
        public readonly List<TownBuilding> Gates = [];
    }

    /// <summary>
    /// The workplaces (<see cref="OutpostWorkplaces"/>), wander/seat places (<see cref="Of(CampaignTown)"/>) and wall gates (<see cref="OutpostGates"/>)
    /// of each outpost a squad has as its town, gathered in a single pass over <see cref="Construction.BuildingRegistry.All"/>, with their sites noted
    /// in <paramref name="seen"/>.
    /// </summary>
    void AddOutposts(World world, AiSystem ai, HashSet<string> seen)
    {
        Dictionary<int, OutpostBuckets>? buckets = null;
        foreach (var squad in world.Squads.All)
        {
            if (squad.Ai is not { Outpost: > 0 and var number } || _outposts.ContainsKey(number)) continue;

            buckets ??= [];
            buckets.TryAdd(number, new OutpostBuckets());
        }

        if (buckets is null) return;

        foreach (var site in world.Buildings.All)
        {
            if (!site.Complete || site.Destroyed || site.Hibernated) continue;
            if (Construction.TownLookup.PlayerTownOf(world, site) is not { } town || !buckets.TryGetValue(town.Number, out var bucket)) continue;

            int fn = ai.FunctionOf(site.Record);
            if (fn >= 0 && (WorkFunctions >> fn & 1) != 0 && NeedsWork(world, site, fn))
            {
                bucket.Work.Add(StandIn(site, fn));
                seen.Add(site.Id);
            }

            if (site.Owner != town.Owner) continue;

            var record = data.Db.Find(site.Record);
            if (site.Public && site.Parent is null && !world.Fixtures.AllDoorsLocked(site.Id)
                && record is not null && record.GetReferences("interior").Count > 0 && !IsWallOrGate(record))
            {
                bucket.Wander.Add(StandIn(site, fn));
                seen.Add(site.Id);
            }

            if (record?.GetBool("is wall gate") == true)
            {
                bucket.Gates.Add(StandIn(site, fn));
                seen.Add(site.Id);
            }
        }

        var machinesByPos = MachinesByPosition(world);
        foreach (var (number, bucket) in buckets)
        {
            var all = bucket.Work;
            _outposts[number] = (all, [.. all.Where(b => AiSystem.RealWork(world, b, machinesByPos))]);

            var byZone = bucket.Wander.GroupBy(b => b.Zone).ToDictionary(g => g.Key, g => g.ToArray());
            var (seats, owners) = _outpostSeats.Of(world, number, seen);
            _outpostPlaces[number] = None with { Wander = byZone, Seats = seats, SeatOwners = owners };
            _outpostGates[number] = bucket.Gates;
        }
    }

    /// <summary>
    /// Whether a building the player built stands in outpost <paramref name="number"/> (<see cref="Construction.TownLookup.PlayerTownOf"/>) and is
    /// owned by the outpost's owner (not another faction's building inside it).
    /// </summary>
    internal static bool InOutpost(World world, Construction.BuildSite site, int number) =>
        Construction.TownLookup.PlayerTownOf(world, site) is { } town && town.Number == number && site.Owner == town.Owner;

    /// <summary>
    /// A wall (<c>links together</c>) or a wall gate (<c>is wall gate</c>): not a building to wander into.
    /// </summary>
    static bool IsWallOrGate(Data.GameRecord record) => record.GetBool("links together") || record.GetBool("is wall gate");

    /// <summary>
    /// The shops of each outpost (<see cref="OutpostShops"/>), their sites noted in <paramref name="seen"/>: the original's shop test passes a
    /// building of the player's faction with an interior, a function 9 piece in it and public, no residents needed (<c>FUN_1409986e0</c>,
    /// <b>Observed</b>, disassembly), and its list finder takes the shops of the shopper's status town, an outpost when it stands in one
    /// (<c>FUN_1409997f0</c>, <b>Verified</b>, disassembly). So a complete, standing building the player built in an outpost, set public, with a shop counter the player built
    /// inside (which gives it the interior), is a shop of that outpost; it sells what its counters hold. The counters are those the refresh found
    /// (<paramref name="sites"/>), for every human faction in its order.
    /// </summary>
    void AddOutpostShops(World world, AiSystem ai, HashSet<string> seen, Trading.PlayerShopSites sites)
    {
        var shops = new Dictionary<int, (List<TownBuilding> Shops, Dictionary<TownBuilding, ulong> Stock)>();

        foreach (int player in sites.Sellers()) AddOutpostShopsOf(world, ai, seen, sites, player, shops);

        foreach (var (number, of) in shops)
            _outpostShops[number] = None with { Shops = of.Shops, Stock = of.Stock, PlayerCounters = sites.CounterIds };
    }

    /// <summary>
    /// The shops of faction <paramref name="player"/>'s outposts' buildings, added to <paramref name="shops"/> by outpost number.
    /// </summary>
    void AddOutpostShopsOf(World world, AiSystem ai, HashSet<string> seen, Trading.PlayerShopSites sites, int player,
        Dictionary<int, (List<TownBuilding> Shops, Dictionary<TownBuilding, ulong> Stock)> shops)
    {
        foreach (var (id, counters) in Trading.PlayerShops.InBuiltBuildings(world, sites, player))
        {
            if (world.Buildings.Find(id) is not { Complete: true, Destroyed: false, Public: true } site || site.Owner != player)
                continue;
            if (Construction.TownLookup.PlayerTownOf(world, site) is not { } town) continue;

            var shop = StandIn(site, ai.FunctionOf(site.Record));
            seen.Add(site.Id);
            if (!shops.TryGetValue(town.Number, out var of))
                shops[town.Number] = of = ([], new Dictionary<TownBuilding, ulong>(ReferenceEqualityComparer.Instance));
            of.Shops.Add(shop);
            of.Stock[shop] = StockOf(world, shop, counters);
        }
    }

    /// <summary>
    /// <c>dontNeedWorkRightNow</c> (slot <c>0x4e8</c>) is false, which the finder's <c>couldIOperate</c> (slot <c>0x500</c>, <c>FUN_1400f7c90</c>)
    /// asks: a constant 0 but for a research bench (<c>FUN_1402995e0</c>: true for the player's bench while no research is current).
    /// </summary>
    static bool NeedsWork(World world, Construction.BuildSite site, int function) =>
        function != TownBuildings.ResearchFunction || !world.Players.IsPlayed(site.Owner) || world.Players.ResearchOf(site.Owner).Queue.Count > 0;

    /// <summary>
    /// The stand-in of a player-built workplace (<see cref="_standIns"/>): its place, facing and function, known by its site id.
    /// </summary>
    TownBuilding StandIn(Construction.BuildSite site, int function)
    {
        if (_standIns.TryGetValue(site.Id, out var known) && known.BuildingId == site.Record) return known;

        return _standIns[site.Id] = new TownBuilding(site.Id, site.Record, site.Name, site.Position, TownBuildings.YawOf(site.Rotation), false,
            false, [])
        {
            RuntimeKey = site.Id,
            Zone = site.Zone,
            Function = function,
            IsGate = data.Db.Find(site.Record)?.GetBool("is wall gate") == true,
            IsGateway = data.Db.Find(site.Record)?.GetBool("is gateway") == true,
        };
    }

    /// <summary>
    /// One <see cref="Refresh"/>: the shops, bars and public flags noted from the buildings' records and residents, then the places of the squads'
    /// towns. <paramref name="shops"/> holds the shop counters and shop-stock storages of every faction a human plays as the refresh starts.
    /// </summary>
    sealed class Refresher(TownPlaceIndex index, World world, AiSystem ai, PopulationData data, Trading.PlayerShopSites shops)
    {
        /// <summary>
        /// A home can house several squads. Keep their combined designations and the first public flag, subject to the building's own record.
        /// </summary>
        readonly record struct HomeUse(bool Shop, bool Bar, bool? Open);

        /// <summary>
        /// The three resident flags needed together when classifying a building.
        /// </summary>
        readonly Dictionary<TownBuilding, HomeUse> _homes = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Sites in this slice, reused across slices of a refresh.
        /// </summary>
        readonly HashSet<int> _looked = [];

        /// <summary>
        /// Sites to drop after enumerating the index.
        /// </summary>
        readonly List<int> _gone = [];

        /// <summary>
        /// The shop counters the players built, by the key of the building each stands in (<see cref="Trading.PlayerShops.ByBuilding"/>, every
        /// faction a human plays, the first player's first).
        /// </summary>
        readonly Dictionary<string, List<Items.Inventory>> _counters = CountersOf(world, shops);

        /// <summary>
        /// The factions a human plays (<see cref="PopulationData.PlayerFactionsOf"/>), found at the first need of this refresh.
        /// </summary>
        int[]? _humans;

        /// <summary>
        /// The shop counters and shop-stock storages the refresh found, which the outposts' shops are read from too (<see cref="AddOutpostShops"/>).
        /// </summary>
        public Trading.PlayerShopSites Shops => shops;

        /// <summary>
        /// The shop counters every human faction built (<see cref="Trading.PlayerShops.ByBuilding"/>), merged by building key.
        /// </summary>
        static Dictionary<string, List<Items.Inventory>> CountersOf(World world, Trading.PlayerShopSites shops)
        {
            var merged = new Dictionary<string, List<Items.Inventory>>(StringComparer.Ordinal);
            foreach (int player in shops.Sellers())
            {
                foreach (var (key, list) in Trading.PlayerShops.ByBuilding(world, shops, player))
                {
                    if (merged.TryGetValue(key, out var held)) held.AddRange(list);
                    else merged[key] = list;
                }
            }

            return merged;
        }

        /// <summary>
        /// Notes the homes of every squad.
        /// </summary>
        public void NoteHomes()
        {
            foreach (var squad in world.Squads.All)
                if (Crime.CrimeSystem.HomeOf(squad) is { } home) Note(home, ai.TemplateOf(squad.TemplateId).Template);
        }

        /// <summary>
        /// Adds the places of each squad's town and of the town it is in.
        /// </summary>
        public void AddTowns()
        {
            foreach (var squad in world.Squads.All)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    // The squad's town, and the one it is in (a bar package away from home takes that town's bar).
                    int site = pass == 0 ? squad.Ai?.Town ?? -1 : squad.Ai?.InTown.Site ?? -1;
                    if (site >= 0 && !index._places.ContainsKey(site)) AddPlaces(site);
                }
            }
        }

        /// <summary>
        /// The slice of <see cref="TownPlaceIndex.RefreshSlice"/>: the places of the towns of this slice that a squad looks at are found again, and
        /// those no squad looks at any more are dropped.
        /// </summary>
        public void AddTowns(int slice, int slices)
        {
            var looked = _looked;
            looked.Clear();
            foreach (var squad in world.Squads.All)
            {
                NoteLooked(squad.Ai?.Town ?? -1, slice, slices, looked);
                NoteLooked(squad.Ai?.InTown.Site ?? -1, slice, slices, looked);
            }

            foreach (int site in looked) AddPlaces(site);

            _gone.Clear();
            foreach (int site in index._places.Keys)
                if (site % slices == slice && !looked.Contains(site)) _gone.Add(site);

            foreach (int site in _gone)
            {
                index._workplacesChanged = true;
                index._places.Remove(site);
                index._layouts.Remove(site);
                index._postKeys.Remove(site);
                index._realWork.Remove(site);
            }
        }

        /// <summary>
        /// Notes <paramref name="site"/> in <paramref name="looked"/> when it is a town of the slice.
        /// </summary>
        static void NoteLooked(int site, int slice, int slices, HashSet<int> looked)
        {
            if (site >= 0 && site % slices == slice) looked.Add(site);
        }

        /// <summary>
        /// The building's own record (designation, last template, public day), else (engine choice, a town not made yet) the template of its level
        /// data's residents.
        /// </summary>
        void Note(TownBuilding b, SquadTemplate? t)
        {
            var home = _homes.GetValueOrDefault(b);
            if (world.Fixtures.RecordOf(b.Key) is { } record)
            {
                bool shop = record.Template is { } id && ai.TemplateOf(id).Template is { HasShop: true };
                _homes[b] = new(home.Shop || shop, home.Bar || record.Designation == AiSystem.DesignationBar, record.PublicDay ?? home.Open);

                return;
            }

            if (t is null) return;

            _homes[b] = new(home.Shop || t.HasShop, home.Bar || t.BuildingDesignation == AiSystem.DesignationBar, home.Open ?? t.PublicDay);
        }

        /// <summary>
        /// The places of one town: where to wander, shop, drink, sit, work, go inside and stand guard.
        /// </summary>
        public void AddPlaces(int site)
        {
            var buildings = data.Sites[site].Buildings;
            foreach (var b in buildings)
                if (b.ResidentsTemplate.Length > 0) Note(b, ai.TemplateOf(b.ResidentsTemplate).Template);

            var (layout, layoutChanged) = Layout(site, buildings);

            // Property transfers, stock, walkability and machine availability can change without a layout change.
            index._places[site] = layout with
            {
                Stock = ShopStock(layout),
                SeatOwners = SeatOwners(site, layout),
                Posts = Posts(site, layout, layoutChanged),
                PlayerCounters = shops.CounterIds,
            };

            if (layout.Workplaces.Count == 0)
            {
                index._realWork[site] = [];
                return;
            }

            var machinesByPos = index.MachinesByPosition(world);
            index._realWork[site] = [.. layout.Workplaces.Where(b => AiSystem.RealWork(world, b, machinesByPos))];
        }

        /// <summary>
        /// Read live stock including any counters built since the last pass.
        /// </summary>
        IReadOnlyDictionary<TownBuilding, ulong> ShopStock(TownPlaces layout)
        {
            Dictionary<TownBuilding, ulong>? changes = null;
            foreach (var b in layout.Shops)
            {
                ulong stock = index.StockOf(world, b, _counters.GetValueOrDefault(b.Key));
                Update(layout.Stock, ref changes, b, stock);
            }

            return changes ?? layout.Stock;
        }

        /// <summary>
        /// Seats are grouped by building. Resolve its owner once even if it has many seats.
        /// </summary>
        IReadOnlyDictionary<TownBuilding, int> SeatOwners(int site, TownPlaces layout)
        {
            int townFaction = data.FactionOfSite(site);
            Dictionary<TownBuilding, int>? changes = null;
            TownBuilding? previous = null;
            foreach (var seat in layout.Seats)
            {
                var b = seat.Building;
                if (ReferenceEquals(previous, b)) continue;

                previous = b;
                Update(layout.SeatOwners, ref changes, b, ai.BuildingOwner(world, b, townFaction));
            }

            return changes ?? layout.SeatOwners;
        }

        /// <summary>
        /// A changed layout starts with empty maps. An unchanged one has exactly the same building keys, so copy only at the first changed value.
        /// </summary>
        static void Update<T>(IReadOnlyDictionary<TownBuilding, T> previous, ref Dictionary<TownBuilding, T>? changes, TownBuilding b, T value)
            where T : struct, IEquatable<T>
        {
            if (changes is null && previous.TryGetValue(b, out var old) && old.Equals(value)) return;

            changes ??= new(previous, ReferenceEqualityComparer.Instance);
            changes[b] = value;
        }

        /// <summary>
        /// Keep the grounded posts only while both their buildings and their ground match.
        /// </summary>
        IReadOnlyList<SeatClaim> Posts(int site, TownPlaces layout, bool layoutChanged)
        {
            var nav = Navigation.NavmeshWalkability.Of(world.Walkability);
            var postKey = new PostCacheKey(world.Walkability, nav?.World, nav?.DoorGeometry, world.Terrain.Patches);
            if (!layoutChanged && index._postKeys.TryGetValue(site, out var previous) && previous.Matches(in postKey))
                return layout.Posts;

            var posts = TownPosts(index._layouts[site]);
            index._postKeys[site] = postKey;
            return posts;
        }

        /// <summary>
        /// Keep the public zone groups, seat indices and building lists while their ordered inputs match exactly.
        /// </summary>
        (TownPlaces Places, bool Changed) Layout(int site, IReadOnlyList<TownBuilding> buildings)
        {
            bool changed = !index._layouts.TryGetValue(site, out var states) || states.Length != buildings.Count;
            if (changed) index._layouts[site] = states = new PlaceState[buildings.Count];

            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                var state = StateOf(site, b);
                if (!changed && (!ReferenceEquals(states![i].Building, b) || states[i] != state)) changed = true;

                states![i] = state;
            }

            if (!changed && index._places.TryGetValue(site, out var previous)) return (previous, false);

            index._workplacesChanged = true;
            return (Classify(states!), true);
        }

        /// <summary>
        /// Derive the structural lists in building and furniture order. Occupied or emptied homes follow the current fixture state.
        /// </summary>
        static TownPlaces Classify(PlaceState[] states)
        {
            var seats = new List<SeatClaim>();
            foreach (var state in states)
            {
                if (!state.Furnished) continue;

                var b = state.Building;
                for (int i = 0; i < b.SeatCount; i++)
                    if (TownPlaceClaims.Sittable(b.SeatAt(i).Kind, dummies: true)) seats.Add(new SeatClaim(b, i));
            }

            var wander = states.Where(s => s.Open)
                .Select(s => s.Building)
                .GroupBy(b => b.Zone)
                .ToDictionary(g => g.Key, g => g.ToArray());

            return None with
            {
                Wander = wander,
                Seats = seats,
                Shops = [.. states.Where(s => s.Shop).Select(s => s.Building)],
                Bars = [.. states.Where(s => s.Bar).Select(s => s.Building)],
                OutdoorTables = [.. states.Where(s => s.Outdoor).Select(s => s.Building)],
                Workplaces = [.. states.Where(s => s.Standing && s.Building.Function is >= 0 and var fn && (WorkFunctions >> fn & 1) != 0)
                    .Select(s => s.Building)],
                Public = [.. states.Where(s => s.Open && s.Standing && s.Building.HasInterior && !s.Building.IsWall).Select(s => s.Building)],
            };
        }

        /// <summary>
        /// The town's list of guard posts 157 Static town guard draws from (docs/game/ai-tasks.md "Town goals"): the two made off each door of its
        /// standing buildings other than gates (<see cref="TownGuardNodes.Posts"/>), outdoors; a layout's guard nodes are filed under their own
        /// building, never here. Each is numbered among its building's.
        /// </summary>
        List<SeatClaim> TownPosts(PlaceState[] states)
        {
            var standing = states.Where(s => s.Standing)
                .Select(s => s.Building);
            var posts = new List<SeatClaim>();
            var counts = new Dictionary<TownBuilding, int>(ReferenceEqualityComparer.Instance);
            foreach (var (building, spot) in TownGuardNodes.Posts(data.Db, standing, world.Walkability))
            {
                int index = counts.GetValueOrDefault(building);
                counts[building] = index + 1;
                posts.Add(new SeatClaim(building, index) { Post = spot });
            }

            return posts;
        }

        /// <summary>
        /// A building's public flag is the player's toggle, else the one noted for its residents, else the level state's. Reuse its current
        /// standing state both for shops and for the layout's workplaces and posts.
        /// </summary>
        PlaceState StateOf(int site, TownBuilding b)
        {
            string key = b.Key;
            var home = _homes.GetValueOrDefault(b);
            bool open = world.Fixtures.PublicOf(key) ?? home.Open ?? b.LevelState?.GetBool("is public day", true) ?? true;
            bool standing = !world.Fixtures.IsDestroyed(b);
            bool shop = open && (b.IsShop || home.Shop || (standing && OwnedShop(site, b, key)));

            return new(b, open, shop, open && (b.IsBar || home.Bar), standing, !world.Fixtures.IsEmptied(key), b.IsOutdoorTable);
        }

        /// <summary>
        /// Of the standing buildings, only those with an interior and a player-built counter need the human ownership check.
        /// </summary>
        bool OwnedShop(int site, TownBuilding b, string key) =>
            _counters.Count != 0 && b.HasInterior && _counters.ContainsKey(key)
            && world.Fixtures.PlayerOwns(data, site, b, _humans ??= data.PlayerFactionsOf(world));
    }

    /// <summary>
    /// The item functions a shop has on sale, as a bit mask (goal 118 looks for a shop selling what it wants, <c>FUN_14054add0</c>): what its shop
    /// counters hold (<see cref="TownFixture.SellsToShoppers"/>; a trader's carried stock and a building shop's trade window are not looked at) and
    /// what the shop counters the player built in it hold.
    /// </summary>
    ulong StockOf(World world, TownBuilding building, List<Items.Inventory>? counters)
    {
        ulong mask = 0;

        void Add(IEnumerable<Items.ItemInstance> items)
        {
            foreach (var item in items)
                if (data.Items.Info(item.Record) is { } info) mask |= ShoppingList.Bit(info.Function);
        }

        foreach (var f in building.Fixtures)
            if (f.SellsToShoppers && world.Fixtures.Find(f.Id)?.Contents is { } box) Add(box.Items);

        if (counters is not null)
            foreach (var counter in counters) Add(counter.Items);

        return mask;
    }
}
