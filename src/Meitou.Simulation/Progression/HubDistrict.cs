using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Residential districts and civic halls. Plot positions are offsets from the original Hub marker.
/// </summary>
sealed class HubDistrict
{
    /// <summary>
    /// Stable prefix for project buildings, including when a shopkeeper has died.
    /// </summary>
    internal const string Prefix = "hub-works-";

    /// <summary>
    /// Original project homes used this model. Existing deeds survive the upgrade.
    /// </summary>
    const string Shack = "4092-TwoStorey.mod";

    /// <summary>
    /// Housing models on the terraces and valley floor.
    /// </summary>
    const string Storm = "3384-TwoStorey.mod", Tower = "4104-D-TwoStorey.mod", Corner = "4014-TwoStorey.mod", Bug = "3795-TwoStorey.mod";

    /// <summary>
    /// Broad-fronted homes on the perimeter and at the ends of the lanes.
    /// </summary>
    const string Long = "4028-TwoStorey.mod", Step = "4063-TwoStorey.mod", Fork = "3809-TwoStorey.mod",
        Shell = "4030-TwoStorey.mod", Station = "4078-D-TwoStorey.mod";

    /// <summary>
    /// The position of a building and any earlier location recorded on a deed.
    /// </summary>
    readonly record struct Plot(int X, int Z, float Yaw, string Model = Storm, (int X, int Z)? Legacy = null);

    /// <summary>
    /// Cardinal rotations in radians. Bughouse and L-House entrances face local +X, the other houses face +Z.
    /// </summary>
    const float Quarter = MathF.PI / 2, Half = MathF.PI;

    /// <summary>
    /// Turn the basin doorway fifteen degrees to follow the level part of the street.
    /// </summary>
    const float Bend = MathF.PI / 12;

    /// <summary>
    /// A furnished public building and its resident squad. Each has its own counters, stock and saved home key.
    /// </summary>
    readonly record struct HallPlan(int Tier, string Tenant, Plot Lot, string Interior, string Exterior)
    {
        /// <summary>
        /// Only the two guard posts lack a merchant.
        /// </summary>
        internal bool IsShop => Tenant != HubWorks.Watch;
    }

    /// <summary>
    /// The one-based index is the saved building number. Append new shops even when their doors open early in the project.
    /// </summary>
    static readonly HallPlan[] Plans =
    [
        new(1, HubWorks.Watch, new(825, -245, Quarter, Tower), "Barracks", "Banners"),
        new(2, HubWorks.Watch, new(1160, 564, Half, Long), "Barracks", "Barracks"),

        // The materials list belongs to a roaming caravan. Use a resident trader with the Shop AI behind the counter.
        new(3, "1174-gamedata.base", new(1440, -260, 0), "General Shop", "Trader Sign"),
        new(4, HubWorks.Hospital, new(1730, -218, 0), "Hospital", "Hospital Sign"),
        new(5, HubWorks.Mechanical, new(2020, 95, Half), "Mechanical Shop", "Mechanical Sign"),

        // Northern pass, old gate approach, ridge lane and lower basin.
        new(1, "64655-rebirth.mod", new(480, -1110, 0), "General Shop", "Travel Sign"),
        new(2, "2239-gamedata.base", new(530, -470, -Quarter, Corner), "Weapon Shop", "Weapon Sign"),
        new(4, "2245-gamedata.base", new(1170, 1080, Half, Corner), "Armor Shop", "Armor Sign"),
        new(5, "95787-rebirth.mod", new(-3075, 1020, Quarter), "General Shop", "Crossbow Sign"),

        // West gate, north pass, valley entrance, basin market and east terrace.
        Bar(1, "40560-rebirth.mod", new(-890, -60, 0, Corner)),
        Bar(2, "44856-rebirth.mod", new(-1120, -2120, Quarter, Step)),
        Bar(3, "14487-rebirth.mod", new(-1590, -1760, 0, Corner)),
        Bar(4, "13241-Escapes.mod", new(-2940, -120, Quarter - Bend, Shell)),
        Bar(5, "56130-rebirth.mod", new(2330, 750, -Quarter / 2, Shell)),
    ];

    /// <summary>
    /// Ledger generations. Each holds all five tiers, starting with the original hall and five homes per tier.
    /// </summary>
    const int OriginalBlock = 6, AdditionalBlock = 16, HillsideBlock = 19;

    /// <summary>
    /// Sale properties per tier, excluding public buildings and any restored ruins.
    /// </summary>
    internal const int HomesPerTier = OriginalBlock - 1 + AdditionalBlock + HillsideBlock;

    /// <summary>
    /// The eastern ward, north approach, ridge roads, western valley and lower basin. Keep the saved slot order within each tier.
    /// </summary>
    static readonly Plot[][] Plots =
    [
        [
            new(835, -480, Quarter, Legacy: (882, -455)),
            new(815, 65, Quarter, Legacy: (840, -72)),
            new(815, 280, Quarter, Legacy: (823, 160)),
            new(772, 498, -Quarter, Legacy: (870, 365)),
            new(591, 245, -Quarter, Legacy: (924, 575)),

            // North gate square.
            new(-370, -1260, 0, Tower),
            new(-96, -1325, -Quarter, Bug),
            new(165, -1300, 0),
            new(-200, -993, Half),
            new(25, -993, Half),
            new(250, -993, Half),
            new(-60, -744, 0),
            new(157, -744, 0),
            new(374, -744, 0),
            new(706, -836, -Quarter, Corner),
            new(969, -847, 0),
            new(1175, -1000, -Quarter, Tower),

            // Houses face one another across the ridge lane.
            new(545, 951, Quarter),
            new(831, 952, -Quarter),
            new(490, 1161, Quarter),
            new(831, 1172, -Quarter),

            // Upper gate and the hillside above the eastern ward.
            new(775, -1325, -Quarter, Corner),
            new(1080, -1330, -Quarter, Bug),
            new(1315, -1200, Quarter),
            new(1340, -810, -Quarter),
            new(1595, -894, -Quarter, Corner),
            new(1595, -1170, 0, Corner),
            new(1540, -1450, Quarter),
            new(1870, -1400, -Quarter),
            new(1940, -1170, -Quarter),
            new(1910, -874, -Quarter),

            // Crest lane wraps around the old wall.
            new(-1190, 1070, 0, Tower),
            new(-1270, 1360, Half),
            new(-1380, 1640, Half),
            new(-1320, 1930, Half, Tower),
            new(-1210, 2180, Quarter),
            new(-465, 1840, Quarter),
            new(-210, 1530, -Quarter),
            new(118, 1470, -Quarter),
            new(230, 1720, Half),
        ],
        [
            new(1115, -480, -Quarter, Legacy: (1140, -448)),
            new(1115, -255, -Quarter, Legacy: (1160, -257)),
            new(1090, 77, -Quarter, Legacy: (1110, -83)),
            new(1105, 283, -Quarter, Legacy: (1110, 165)),
            new(-1270, -1750, Quarter, Legacy: (1260, 320)),

            // The ridge lane continues to the bend above the canyon.
            new(485, 1371, Quarter),
            new(831, 1392, -Quarter),
            new(1112, 1455, 0, Bug),
            new(1515, 1510, 0),
            new(465, 1575, -Quarter),
            new(749, 1660, Quarter, Corner),
            new(1070, 1830, Half, Corner),
            new(660, 1945, -Quarter),
            new(847, 2100, Quarter),
            new(995, 2320, -Quarter),
            new(1050, 2545, -Quarter, Tower),

            // Heights courtyard.
            new(-748, 2230, Quarter),
            new(-410, 2240, Half, Corner),
            new(-748, 2462, Quarter),
            new(-435, 2510, -Quarter),
            new(-610, 2790, Half, Tower),

            // Two rows facing the lanes along the ridge.
            new(-190, 2430, -Quarter),
            new(-300, 2705, -Quarter),
            new(810, 2530, Half),
            new(1095, 2770, -Quarter),
            new(1230, 2200, -Quarter),
            new(-820, 2680, Quarter),
            new(-1110, 2400, Half, Tower),
            new(1330, 1730, Quarter, Bug),

            // Western crest and the saddle beyond the pass.
            new(-1480, 1390, Half),
            new(-1490, 2110, Half, Tower),
            new(-1370, 2420, Half),
            new(-215, -1860, 0, Bug),
            new(-560, -1900, Quarter, Corner),
            new(245, -1930, Quarter, Fork),
            new(675, -1780, -Quarter, Corner),
            new(975, -1770, 0),
            new(1220, -1840, -Quarter, Tower),
            new(1470, -1750, 0, Tower),
            new(1760, -1720, 0, Tower),
        ],
        [
            new(1410, -480, -Quarter, Legacy: (1430, -450)),
            new(1410, 80, Half, Legacy: (1280, -42)),
            new(1497, 305, -Quarter, Legacy: (1445, 219)),
            new(1510, 580, Half, Tower, Legacy: (1480, 413)),
            new(-975, -1790, 0, Step, Legacy: (1455, 588)),

            // Rows either side of the valley market.
            new(-2030, -1280, 0, Corner),
            new(-1580, -1285, Half, Corner),
            new(-1305, -1310, 0, Tower),
            new(-2060, -1000, Quarter),
            new(-1580, -1000, -Quarter),
            new(-1350, -1040, 0),
            new(-2060, -779, Quarter),
            new(-1800, -805, Quarter, Bug),
            new(-1510, -761, -Quarter, Tower),
            new(-2265, -494, 0, Long),
            new(-1680, -482, 0),
            new(-1920, -477, 0),
            new(-2270, -170, Quarter),
            new(-1980, -174, -Quarter),
            new(-1630, -196, 0),
            new(-1970, 103, 0, Corner),

            // Hilltop court and the pass below.
            new(-620, 3070, Half, Tower),
            new(-900, 2980, Half, Tower),
            new(1030, 3020, 0, Tower),
            new(-1410, 2770, Half),
            new(-140, 2210, -Quarter, Tower),
            new(1710, 1630, 0),
            new(1950, 1760, -Quarter, Bug),
            new(2220, 1770, -Quarter, Corner),
            new(1940, 2120, Half),
            new(2240, 2150, Half, Corner),
            new(2040, -1610, 0, Tower),

            new(2340, -1550, Quarter, Step),

            // Lookout and lower street.
            new(-2160, 630, Quarter),
            new(-2360, 520, 0),
            new(-2330, 780, Half, Tower),
            new(-1810, 800, Half),
            new(-1620, 600, Half),
            new(-1950, 1010, 0),
            new(-1870, 540, Half, Tower),
        ],
        [
            new(1710, -478, 0, Corner, Legacy: (1690, -450)),
            new(-1960, -1760, 0, Long, Legacy: (1730, -255)),
            new(1740, 90, Quarter, Legacy: (1810, 160)),
            new(1707, 300, Quarter, Legacy: (1700, 345)),
            new(1750, 540, Quarter, Legacy: (1685, 560)),

            // Western edge of the valley.
            new(-2360, -1210, Quarter, Tower),
            new(-2400, -958, 0),
            new(-2580, -708, Quarter),
            new(-2620, -493, Quarter),
            new(-2608, -189, 0, Corner),
            new(-2410, 21, Quarter),
            new(-2223, 226, 0),
            new(-2435, 267, 0, Tower),

            // Basin market and the approach to the west gate.
            new(-2660, 276, 0),
            new(-3000, 239, 0, Long),
            new(-3130, -540, -Quarter, Bug),
            new(-2695, 553, Half),
            new(-2925, 553, Half),
            new(-3155, 553, Half),
            new(-2730, 818, Quarter, Corner),
            new(-3010, 756, 0),

            // Towers at the basin turn, then the end of each ridge.
            new(-3280, 810, 0, Tower),
            new(-2470, 1220, 0),
            new(-1250, 3130, Half),
            new(-1040, 3310, Half),
            new(-775, 3345, -Quarter, Bug),
            new(2220, 2410, -Quarter),
            new(2670, -1380, 0, Corner),
            new(3010, -1510, Quarter, Shell),

            // The high road and ridge ends.
            new(2970, -1020, Half, Step),
            new(2660, -950, Quarter, Bug),
            new(2320, -990, Half, Step),
            new(2420, -670, Quarter),
            new(2730, -660, Half),
            new(3090, -690, 0, Corner),

            // Lower end of the high road.
            new(2810, -420, Half),
            new(3040, -370, Half),
            new(3030, -130, Half, Tower),
            new(2800, -165, Half),
            new(2430, -420, Half, Tower),
        ],
        [
            new(2040, -455, Half, Corner, Legacy: (1940, -450)),
            new(2020, -208, 0, Legacy: (1970, -255)),
            new(2058, 415, -Quarter, Step, Legacy: (1990, 100)),
            new(-2110, -2060, 0, Legacy: (1950, 284)),
            new(-1530, -2025, Half, Bug, Legacy: (1900, 480)),

            // Large houses line the western approach.
            new(-3450, 502, 0, Corner),
            new(-3600, -135, Quarter),
            new(-2755, 1140, Half, Corner),
            new(-3520, -550, Quarter, Station),
            new(-3340, 1150, Quarter, Shell),
            new(-2740, 1390, -Quarter),
            new(-3300, -1115, Quarter, Step),
            new(-3260, 1550, Quarter, Fork),
            new(-2830, 1625, -Quarter),
            new(-3190, -1535, Quarter, Fork),
            new(-3140, 1830, Quarter),
            new(-2860, 1840, -Quarter),
            new(-2900, -1960, Quarter, Shell),
            new(-2980, 2035, Half, Tower),
            new(-3520, 185, Quarter, Step),
            new(-3260, -72, -Quarter, Bug),

            // Basin rim and the west pass.
            new(-2420, 1790, Half),
            new(-2170, 1580, -Quarter),
            new(-2150, 1320, Quarter, Tower),
            new(-2620, 1730, Half),
            new(-2650, 1970, Half, Tower),
            new(-2190, 1880, Half),
            new(-2930, -1120, 0),
            new(-2860, -1420, 0),
            new(-3060, -875, -Quarter, Tower),

            // The high road turns beneath the eastern wall.
            new(3350, -1330, Half, Corner),
            new(3360, -1020, -Quarter, Step),
            new(3290, -530, Half, Tower),

            // Outer ridge court and the bend up from the new gate.
            new(1140, 3320, Half),
            new(-190, 2990, -Quarter, Corner),
            new(-90, 3290, Half, Tower),
            new(-375, 3330, Half, Tower),
            new(-1450, 3030, Half),
            new(-1810, 2680, Quarter),
            new(-1710, 3050, Half),
        ],
    ];

    /// <summary>
    /// Persistent slot in the house market ledger, independent of how many plots could be built.
    /// </summary>
    static int Slot(int block, int index)
    {
        // Each tier's first slot stays reserved for its original hall, now listed separately from housing.
        index++;
        int first = 0;
        foreach (int width in (ReadOnlySpan<int>)[OriginalBlock, AdditionalBlock, HillsideBlock])
        {
            if (index < width) return first + block * width + index;

            first += Plots.Length * width;
            index -= width;
        }

        throw new ArgumentOutOfRangeException(nameof(index));
    }

    /// <summary>
    /// Last completed layout applied to this world.
    /// </summary>
    int _applied;

    /// <summary>
    /// Public buildings by plan index, used as squad homes.
    /// </summary>
    readonly TownBuilding?[] _halls = new TownBuilding?[Plans.Length];

    /// <summary>
    /// Installed buildings available to the watch and merchants.
    /// </summary>
    internal IEnumerable<TownBuilding> Halls => _halls.OfType<TownBuilding>();

    /// <summary>
    /// The three large house models have their own furnished bar and exterior sign under the same layout names.
    /// </summary>
    static HallPlan Bar(int tier, string tenant, Plot lot) => new(tier, tenant, lot, "Bar", "Bar Sign");

    /// <summary>
    /// Planned cumulative merchant count for the contribution dialog.
    /// </summary>
    internal static int Merchants(int tier)
    {
        int count = 0;
        foreach (var plan in Plans)
            if (plan.Tier <= tier && plan.IsShop) count++;

        return count;
    }

    /// <summary>
    /// Retire each building and its occupants together when the project drops below its opening tier.
    /// </summary>
    internal static int? HallTier(TownBuilding building)
    {
        if (!IsPublic(building) || !int.TryParse(building.InstanceId.AsSpan(Prefix.Length), out int number)) return null;

        return number > 0 && number <= Plans.Length ? Plans[number - 1].Tier : null;
    }

    /// <summary>
    /// Public plots never enter the house market.
    /// </summary>
    internal static bool IsPublic(TownBuilding building) => building.InstanceId.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The renderer and dedicated host install the navigation overlay after the simulation publishes the buildings.
    /// Spawning earlier snaps the staff to bare terrain underneath their counters.
    /// </summary>
    internal bool FloorsReady(World world)
    {
        var walk = world.Walkability;
        if (walk is not Navigation.NavAdapter) return true;

        foreach (var hall in _halls)
        {
            if (hall is null || hall.Spots.Count == 0 || world.Fixtures.IsDestroyed(hall)) continue;
            if (!hall.Spots.Any(s => walk.InteriorNear(s.Position, 16) is not null)) return false;
        }

        return true;
    }

    /// <summary>
    /// Reserve the entire district from tier zero. The outer basin corner (-3420, 2070) reaches 4000 units, plus 105 for wall clearance.
    /// </summary>
    internal static void ReserveGround(List<PlacementTown> towns)
    {
        int index = towns.FindIndex(static town => town.Town.Id == HubWorks.Hub);
        if (index < 0) return;

        towns[index] = towns[index] with { ReservedRadius = 4000 + HubStreets.WallClearance };
    }

    /// <summary>
    /// Expand the build exclusion area and lay out the district once per tier, also on a save's first load.
    /// </summary>
    internal void Expand(World world, PopulationData data, TownSite site, ProjectLedger state)
    {
        if (state.Tier is < 0 or > 5 || site.Replacement is not null || data.Swaps is not { } swaps) return;
        float multiplier = site.Record.TownRadiusMult * (1 + state.Tier * 0.1f);
        if (_applied == state.Tier && site.Town.TownRadiusMult == multiplier) return;

        data.ResizeTown(site, multiplier);
        var construction = world.SystemOf<ConstructionSystem>();
        construction?.RefreshTowns();

        if (state.Tier < _applied) WithdrawPlots(world, site, construction, state);

        var buildings = LayHalls(world, site, swaps, data.Db, state.Tier);
        if (construction is not null) LayHomes(world, site, swaps, construction, state);

        var streets = new HubStreets(world, site, swaps, buildings, state.Tier);
        if (state.Tier > 0)
        {
            streets.Furnish();
            if (construction is not null) streets.Enclose(construction);
        }

        streets.Apply(data);
        ReserveShacks(world, site, state);
        _applied = state.Tier;
    }

    /// <summary>
    /// Keep Small Shacks within four percent of project housing. Count existing deeds first, including retained legacy project shacks.
    /// </summary>
    static void ReserveShacks(World world, TownSite site, ProjectLedger state)
    {
        var reserve = world.Fixtures.MunicipalShacks;
        reserve.Clear();
        if (state.Tier == 0) return;

        int homes = 0, legacy = 0;
        foreach (var b in world.Buildings.All)
        {
            if (!b.TownBuilt || b.TownSiteIndex != site.Index || b.Parent is not null) continue;
            if (!HouseModel(b.Record)) continue;

            homes++;
            if (b.Record == Shack) legacy++;
        }

        int allowance = Math.Min(homes, state.Plots.Count) / 25 - legacy;
        var shacks = site.Buildings.Where(b => b.BuildingId == Shack).OrderBy(b => b.Key, StringComparer.Ordinal).ToList();
        allowance -= shacks.Count(b => world.Fixtures.OwnedByHuman(world, b.Key));

        foreach (var b in shacks)
        {
            if (world.Fixtures.OwnedByHuman(world, b.Key)) continue;
            if (allowance-- <= 0) reserve.Add(b.Key);
        }
    }

    /// <summary>
    /// Withdraw only vacant project homes still owned by the town. Keep occupied plots in the ledger to avoid rebuilding over them.
    /// </summary>
    void WithdrawPlots(World world, TownSite site, ConstructionSystem? construction, ProjectLedger state)
    {
        for (int i = 0; i < Plans.Length; i++)
            if (Plans[i].Tier > state.Tier) _halls[i] = null;

        if (construction is null) return;

        for (int block = state.Tier; block < _applied; block++)
        {
            for (int i = 0; i < Plots[block].Length; i++)
                WithdrawPlot(world, site, construction, state, block, i);
        }
    }

    /// <summary>
    /// Remove a vacant house on downgrade. Never replace a purchased or improved home.
    /// </summary>
    static void WithdrawPlot(World world, TownSite site, ConstructionSystem construction, ProjectLedger state, int block, int index)
    {
        int slot = Slot(block, index);
        if (!state.Plots.Contains(slot)) return;

        var plot = Plots[block][index];
        var house = HomeAt(world, site, plot.X, plot.Z);
        if (house is null && plot.Legacy is { } old) house = HomeAt(world, site, old.X, old.Z);

        if (house is not null && !construction.WithdrawHome(world, site, house)) return;

        state.Plots.Remove(slot);
    }

    /// <summary>
    /// Housing types on the current and original plots.
    /// </summary>
    static bool HouseModel(string id) => id is Storm or Shack or Corner or Bug or Tower or Long or Step or Fork or Shell or Station;

    /// <summary>
    /// Match only project housing on the recorded lot, never an adjacent clan's construction.
    /// </summary>
    static BuildSite? HomeAt(World world, TownSite site, int x, int z)
    {
        var at = site.Position + new Vector3(x, 0, z);
        return world.Buildings.All.FirstOrDefault(b => b.TownBuilt && b.TownSiteIndex == site.Index && b.Parent is null
            && HouseModel(b.Record) && ConstructionSystem.DistanceXz(b.Position, at) < 1);
    }

    /// <summary>
    /// Recreate public buildings on load and add the newly opened ones as the project grows.
    /// </summary>
    List<TownBuilding> LayHalls(World world, TownSite site, TownSwaps swaps, GameDatabase db, int tier)
    {
        var buildings = new List<TownBuilding>();
        for (int i = 0; i < Plans.Length; i++)
        {
            if (Plans[i].Tier > tier || _halls[i] is not null) continue;
            if (MakeHall(world, swaps, site, db, i) is not { } hall) continue;

            _halls[i] = hall;
            buildings.Add(hall);
        }

        return buildings;
    }

    /// <summary>
    /// The original housing slots may still contain smaller houses from an earlier save.
    /// </summary>
    void LayHomes(World world, TownSite site, TownSwaps swaps, ConstructionSystem construction, ProjectLedger state)
    {
        for (int block = 0; block < state.Tier; block++)
        {
            for (int i = 0; i < Plots[block].Length; i++)
                LayHome(world, site, swaps, construction, state, block, i);
        }
    }

    /// <summary>
    /// A saved slot also prevents a demolished house from being reissued.
    /// </summary>
    void LayHome(World world, TownSite site, TownSwaps swaps, ConstructionSystem construction, ProjectLedger state, int block, int index)
    {
        int slot = Slot(block, index);
        var plot = Plots[block][index];
        if (state.Plots.Contains(slot))
        {
            if (_applied != 0 || plot.Legacy is not { } old) return;
            if (HomeAt(world, site, old.X, old.Z) is not { Record: Shack } shack) return;
            if (!construction.WithdrawHome(world, site, shack)) return;

            state.Plots.Remove(slot);
        }

        var at = SiteOf(swaps, site.Position, plot);
        if (!Clear(world, site, at)) return;

        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
        if (construction.AddTownHome(world, site, new(plot.Model, at, rotation))) state.Plots.Add(slot);
    }

    /// <summary>
    /// Keep floors above the high side of the terrace while leaving the foundations in the ground.
    /// </summary>
    static Vector3 SiteOf(TownSwaps swaps, Vector3 centre, Plot plot)
    {
        float x = centre.X + plot.X, z = centre.Z + plot.Z;
        float height = swaps.GroundAt(x, z);
        int radius = plot.Model is Storm or Tower ? 70 : 110;
        for (int dx = -radius; dx <= radius; dx += radius)
        {
            for (int dz = -radius; dz <= radius; dz += radius)
                height = MathF.Max(height, swaps.GroundAt(x + dx, z + dz));
        }

        return new(x, height + 4, z);
    }

    /// <summary>
    /// Preserve existing buildings on modified maps and older servers, including plots purchased by a clan.
    /// </summary>
    static bool Clear(World world, TownSite site, Vector3 at) =>
        !site.Buildings.Any(b => !IsPublic(b) && ConstructionSystem.DistanceXz(b.Position, at) < (b.IsWall ? 125 : 200))
        && !world.Buildings.All.Any(b => b.Parent is null && ConstructionSystem.DistanceXz(b.Position, at) < 160);

    /// <summary>
    /// Stable zone keys let a saved squad find its home again. Exclude these plots from the default resident assignment.
    /// </summary>
    static TownBuilding? MakeHall(World world, TownSwaps swaps, TownSite site, GameDatabase db, int index)
    {
        var plan = Plans[index];
        var plot = plan.Lot;
        var at = SiteOf(swaps, site.Position, plot);
        if (!Clear(world, site, at)) return null;

        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, Prefix + (index + 1), plot.Model, new(at.X, 0, at.Z), rotation, null, at.Y)
        {
            InteriorLayout = plan.Interior,
            ExteriorLayout = plan.Exterior,
            DestroyedOverride = false,
        };
        if (swaps.Addition(site.InstanceId, placement, site.Town.Radius) is not { } building) return null;

        var tenant = plan.IsShop && db.Find(plan.Tenant) is { } record ? SquadTemplate.From(record) : null;
        return building with
        {
            CanHouse = false,
            IsShop = plan.IsShop,
            IsBar = building.IsBar || tenant?.BuildingDesignation == Ai.AiSystem.DesignationBar,
            InteriorLayout = plan.Interior,
            ResidentsTemplate = plan.Tenant,
            Naming = tenant is null ? new("", plan.Tenant) : ResidentRuins.Naming(tenant, building.LevelNaming),
        };
    }
}
