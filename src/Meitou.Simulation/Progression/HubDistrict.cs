using System.Numerics;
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
    /// Plots without an interior use the town house market. Furnished buildings belong to the town permanently.
    /// </summary>
    readonly record struct Plot(int X, int Z, float Yaw, string Model = Storm, (int X, int Z)? Legacy = null,
        string Interior = "", string Exterior = "");

    /// <summary>
    /// Cardinal rotations in radians. Bughouse and L-House entrances face local +X, the other houses face +Z.
    /// </summary>
    const float Quarter = MathF.PI / 2, Half = MathF.PI;

    /// <summary>
    /// Ledger generations. Each holds all five tiers, starting with the original hall and five homes per tier.
    /// </summary>
    const int OriginalBlock = 6, AdditionalBlock = 16, HillsideBlock = 19;

    /// <summary>
    /// Sale properties per tier, excluding the public building and any restored ruins.
    /// </summary>
    internal const int HomesPerTier = OriginalBlock - 1 + AdditionalBlock + HillsideBlock;

    /// <summary>
    /// The eastern ward, north approach, ridge roads, western valley and lower basin. Keep the saved slot order within each tier.
    /// </summary>
    static readonly Plot[][] Plots =
    [
        [
            new(825, -245, Quarter, Tower, null, "Barracks", "Banners"),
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
            new(1160, 564, Half, Long, null, "Barracks", "Barracks"),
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
            new(1440, -260, 0, Storm, null, "General Shop", "Trader Sign"),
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
            new(1730, -218, 0, Storm, null, "Hospital", "Hospital Sign"),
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
            new(2020, 95, Half, Storm, null, "Mechanical Shop", "Mechanical Sign"),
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
    /// Public buildings by tier, used as squad homes.
    /// </summary>
    readonly TownBuilding?[] _halls = new TownBuilding?[6];

    /// <summary>
    /// A vendor or watch squad's assigned building.
    /// </summary>
    internal TownBuilding? Hall(int tier) => _halls[tier];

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

        var buildings = LayPlots(world, site, swaps, construction, state);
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
        Array.Clear(_halls, state.Tier + 1, _halls.Length - state.Tier - 1);
        if (construction is null) return;

        for (int block = state.Tier; block < _applied; block++)
        {
            for (int i = 1; i < Plots[block].Length; i++)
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
    /// Public buildings are recreated on load. The original housing slots may still contain smaller houses from an earlier save.
    /// </summary>
    List<TownBuilding> LayPlots(World world, TownSite site, TownSwaps swaps, ConstructionSystem? construction, ProjectLedger state)
    {
        var buildings = new List<TownBuilding>();
        for (int block = 0; block < state.Tier; block++)
        {
            int tier = block + 1;
            var plots = Plots[block];
            if (_halls[tier] is null && MakeHall(world, swaps, site, tier, plots[0]) is { } hall)
            {
                _halls[tier] = hall;
                buildings.Add(hall);
            }

            if (construction is null) continue;
            for (int i = 1; i < plots.Length; i++)
                LayHome(world, site, swaps, construction, state, block, i);
        }

        return buildings;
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
    static TownBuilding? MakeHall(World world, TownSwaps swaps, TownSite site, int tier, Plot plot)
    {
        var at = SiteOf(swaps, site.Position, plot);
        if (!Clear(world, site, at)) return null;

        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, Prefix + tier, plot.Model, new(at.X, 0, at.Z), rotation, null, at.Y)
        {
            InteriorLayout = plot.Interior,
            ExteriorLayout = plot.Exterior,
            DestroyedOverride = false,
        };
        if (swaps.Addition(site.InstanceId, placement, site.Town.Radius) is not { } building) return null;

        string template = HubWorks.Tenant(tier);
        return building with
        {
            CanHouse = false,
            IsShop = tier >= 3,
            InteriorLayout = plot.Interior,
            ResidentsTemplate = template,
            Naming = new("", template),
        };
    }
}
