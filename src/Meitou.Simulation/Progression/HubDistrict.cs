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
    /// The position of a building and any earlier location recorded on a deed. A steep lot can have a ramp to the lane from the old steps.
    /// The eastern descent has narrow banks where the old plots are cut deep into either side.
    /// </summary>
    readonly record struct Plot(int X, int Z, float Yaw, string Model = Storm, (int X, int Z)? Previous = null,
        (int X, int Z)? Legacy = null, (int X, int Z)? Terrace = null, Vector2? Lane = null, bool NarrowBank = false);

    /// <summary>
    /// Cardinal rotations in radians. Bughouse and L-House entrances face local +X, the other houses face +Z.
    /// </summary>
    const float Quarter = MathF.PI / 2, Half = MathF.PI;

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
        new(1, HubWorks.Watch, new(680, -340, Half, Tower), "Barracks", "Banners"),
        new(2, HubWorks.Watch, new(740, 220, Half, Long), "Barracks", "Barracks"),

        // The materials list belongs to a roaming caravan. Use a resident trader with the Shop AI behind the counter.
        new(3, HubSquares.Supplier, new(1220, 160, 0), "General Shop", "Trader Sign"),
        new(4, HubWorks.Hospital, new(1240, 500, Half), "Hospital", "Hospital Sign"),
        new(5, HubWorks.Mechanical, new(1200, -1060, Half), "Mechanical Shop", "Mechanical Sign"),

        // Travel, weapon, armour and ranger shops.
        new(1, "64655-rebirth.mod", new(460, -1080, -Quarter), "General Shop", "Travel Sign"),
        new(2, "2239-gamedata.base", new(500, -660, Quarter, Corner), "Weapon Shop", "Weapon Sign"),
        new(4, "2245-gamedata.base", new(840, 1500, Half, Corner), "Armor Shop", "Armor Sign"),
        new(5, "95787-rebirth.mod", new(-3200, 1220, Half), "General Shop", "Crossbow Sign"),

        // North square, north pass, valley entrance, basin market and east terrace.
        Bar(1, "40560-rebirth.mod", new(0, -700, 0, Corner)),
        Bar(2, "44856-rebirth.mod", new(-420, -1920, Quarter, Step)),
        Bar(3, "14487-rebirth.mod", new(-1460, -1760, 0, Corner)),
        Bar(4, "13241-Escapes.mod", new(-2320, -460, Quarter, Shell)),
        Bar(5, "56130-rebirth.mod", new(2220, 640, Quarter, Shell)),

        // Market square. The north row looks down the street from the old gate. The bookshop and workshop face across the stalls.
        new(1, HubSquares.Cobbler, new(1090, -315, 0), "General Shop", "Shoe Sign"),
        new(2, HubSquares.Clothier, new(1370, -315, 0), "General Shop", "Cloth Sign"),
        new(3, HubSquares.Hatter, new(1645, -320, 0), "General Shop", "Hat Sign"),
        new(4, HubSquares.Baker, new(1930, -325, 0), "General Shop", "Bakery Sign"),
        new(4, HubSquares.Bookseller, new(2000, 230, -Quarter), "General Shop", "Mechanical Sign"),
        new(5, HubSquares.Robotics, new(1730, 512, Half, Long), "Robotics Shop", "Robotics Sign"),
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
    /// A deed in the eastern hollow needs the old tower alignment to keep its steps clear.
    /// </summary>
    internal static readonly (int X, int Z) Hollow = (2520, 200);

    /// <summary>
    /// The eastern watchtower before the upper road opened.
    /// </summary>
    static readonly (int X, int Z) FormerTower = (2720, -40);

    /// <summary>
    /// Keep the slot order in each tier. Terrace marks lots vacated for public space, Previous the first 200-home layout, Legacy the shacks.
    /// </summary>
    static readonly Plot[][] Plots =
    [
        [
            new(840, -540, 0, Previous: (835, -480), Legacy: (882, -455)),
            new(1780, 1140, -Quarter, Previous: (815, 65), Legacy: (840, -72)),
            new(1220, 780, Quarter, Previous: (815, 280), Legacy: (823, 160)),
            new(1560, 1460, -Quarter, Previous: (772, 498), Legacy: (870, 365)),
            new(1420, 1100, -Quarter, Previous: (591, 245), Legacy: (924, 575)),

            new(-1120, -1740, Half, Previous: (-370, -1260)),
            new(-1200, -865, Quarter, Bug, Previous: (-96, -1325), Terrace: (-1240, -900)),
            new(-480, -1620, 0, Previous: (165, -1300)),
            new(-800, -1100, 0, Previous: (-200, -993)),
            new(-880, -740, Half, Previous: (25, -993)),
            new(140, -1040, Quarter, Previous: (250, -993)),
            new(-1300, 500, 0, Previous: (-60, -744)),
            new(-920, 500, 0, Previous: (157, -744)),
            new(-240, 1460, Half, Previous: (374, -744)),
            new(-580, 2160, Half, Corner, Previous: (706, -836)),
            new(2020, 900, Quarter, Previous: (969, -847)),
            new(1960, -840, Half, Tower, Previous: (1175, -1000)),

            new(20, 1400, 0, Previous: (545, 951)),
            new(1125, 1095, -Quarter, Previous: (831, 952), Terrace: (1080, 1040)),
            new(240, 1660, -Quarter, Previous: (490, 1161)),
            new(820, 1180, Quarter, Previous: (831, 1172)),

            new(900, -1100, Half, Corner, Previous: (775, -1325)),
            new(740, -1900, 0, Bug, Previous: (1080, -1330)),
            new(1520, -1780, Half, Previous: (1315, -1200)),
            new(800, -800, -Quarter, Previous: (1340, -810), Terrace: Hollow),
            new(1500, -900, -Quarter, Corner, Previous: (1595, -894)),
            new(1160, -740, Half, Corner, Previous: (1595, -1170)),
            new(1820, -1800, Half, Previous: (1540, -1450)),
            new(2080, -1760, 0, Previous: (1870, -1400)),
            new(2260, -1100, 0, Previous: (1940, -1170)),
            new(2320, -780, Quarter, Previous: (1910, -874)),

            new(-1260, 1240, 0, Previous: (-1190, 1070)),
            new(-1440, 1480, Half, Previous: (-1270, 1360)),
            new(-2180, 1620, Quarter, Previous: (-1380, 1640)),
            new(-1360, 1820, 0, Previous: (-1320, 1930)),
            new(-1180, 2160, Quarter, Previous: (-1210, 2180)),
            new(-500, 1860, Quarter, Previous: (-465, 1840)),
            new(-474, 1605, Half, Previous: (-210, 1530)),
            new(-180, 1700, -Quarter, Previous: (118, 1470)),
            new(40, 1900, Half, Previous: (230, 1720)),
        ],
        [
            new(2960, 100, -Quarter, Previous: (1115, -480), Legacy: (1140, -448)),
            new(2880, 760, Quarter, Previous: (1115, -255), Legacy: (1160, -257), NarrowBank: true),
            new(2480, 1260, -Quarter, Previous: (1090, 77), Legacy: (1110, -83), NarrowBank: true),
            new(2120, 1180, -Quarter, Previous: (1105, 283), Legacy: (1110, 165)),
            new(-1720, -2020, -Quarter, Previous: (-1270, -1750), Legacy: (1260, 320)),

            new(280, 1960, 0, Previous: (485, 1371)),
            new(680, 1900, Half, Previous: (831, 1392)),
            new(397, 1400, Half, Bug, Previous: (1112, 1455), Terrace: (460, 1400)),
            new(1840, 2100, 0, Previous: (1515, 1510)),
            new(500, 1680, Quarter, Previous: (465, 1575)),
            new(800, 2200, 0, Corner, Previous: (749, 1660)),
            new(980, 1820, -Quarter, Corner, Previous: (1070, 1830)),
            new(420, 2340, Quarter, Previous: (660, 1945)),
            new(480, 2640, Half, Previous: (847, 2100)),
            new(1180, 2240, Half, Previous: (995, 2320)),
            new(1320, 2580, Half, Previous: (1050, 2545)),

            new(0, 2220, Half, Previous: (-748, 2230)),
            new(-760, 2580, Quarter, Corner, Previous: (-410, 2240)),
            new(-460, 2500, Half, Previous: (-748, 2462)),
            new(-220, 2660, 0, Previous: (-435, 2510)),
            new(-280, 2980, Quarter, Previous: (-610, 2790)),

            new(20, 2500, 0, Previous: (-190, 2430)),
            new(-20, 2900, Half, Previous: (-300, 2705)),
            new(520, 2880, -Quarter, Previous: (810, 2530)),
            new(960, 2740, -Quarter, Previous: (1095, 2770)),
            new(1600, 2340, Quarter, Previous: (1230, 2200)),
            new(-520, 2820, -Quarter, Previous: (-820, 2680)),
            new(-220, 2400, Half, Previous: (-1110, 2400)),
            new(1320, 1880, -Quarter, Bug, Previous: (1330, 1730)),

            new(-1760, 1440, Quarter, Previous: (-1480, 1390)),
            new(-2220, 1880, -Quarter, Previous: (-1490, 2110)),
            new(-1160, 2560, -Quarter, Previous: (-1370, 2420)),
            new(-1380, -2080, 0, Bug, Previous: (-215, -1860)),
            new(-780, -1540, Half, Corner, Previous: (-560, -1900)),
            new(-200, -1200, 0, Fork, Previous: (245, -1930)),
            new(180, -1940, Quarter, Corner, Previous: (675, -1780)),
            new(1000, -1700, 0, Previous: (975, -1770)),
            new(1240, -1800, 0, Previous: (1220, -1840)),
            new(2580, -1340, Quarter, Previous: (1470, -1750)),
            new(2690, 130, 0, Tower, Previous: (1760, -1720), Terrace: FormerTower),
        ],
        [
            new(2960, 360, Quarter, Previous: (1410, -480), Legacy: (1430, -450)),
            new(2960, 1040, Quarter, Previous: (1410, 80), Legacy: (1280, -42), NarrowBank: true),
            new(1780, 820, Half, Previous: (1497, 305), Legacy: (1445, 219)),
            new(480, 3140, Quarter, Previous: (1510, 580), Legacy: (1480, 413)),
            new(-820, -2020, -Quarter, Step, Previous: (-975, -1790), Legacy: (1455, 588)),

            new(-1555, -945, -Quarter, Corner, Previous: (-2030, -1280), Terrace: (-1640, -960)),
            new(-1460, -1300, -Quarter, Corner, Previous: (-1580, -1285)),
            new(-1140, -1280, Half, Previous: (-1305, -1310)),
            new(-2720, -1520, -Quarter, Previous: (-2060, -1000)),
            new(-2400, -2160, Half, Previous: (-1580, -1000)),
            new(-1360, -320, 0, Previous: (-1350, -1040)),
            new(-2300, -1680, -Quarter, Previous: (-2060, -779), Terrace: (-1860, -240)),
            new(-1060, -20, Quarter, Bug, Previous: (-1800, -805), Terrace: (-1840, -500)),
            new(-1800, 1720, 0, Tower, Previous: (-1510, -761)),
            new(-2000, -800, Half, Long, Previous: (-2265, -494)),
            new(-1500, 2520, Quarter, Previous: (-1680, -482), Terrace: (-1600, -240)),
            new(740, -1600, 0, Previous: (-1920, -477), Terrace: (-1680, 0)),
            new(-2140, 360, 0, Previous: (-2270, -170)),
            new(3415, -525, Half, Previous: (-1980, -174), Terrace: (-1920, 140)),
            new(-1420, 80, 0, Previous: (-1630, -196)),
            new(-2700, 740, Half, Corner, Previous: (-1970, 103)),

            new(-760, 3000, Quarter, Previous: (-620, 3070)),
            new(-300, 2100, Half, Tower, Previous: (-900, 2980)),
            new(860, 2980, 0, Previous: (1030, 3020)),
            new(-1020, 3060, Half, Previous: (-1410, 2770)),
            new(1560, 2060, Half, Tower, Previous: (-140, 2210)),
            new(1600, 2600, Quarter, Previous: (1710, 1630)),
            new(2880, 1380, -Quarter, Bug, Previous: (1950, 1760), NarrowBank: true),
            new(2320, 1780, 0, Corner, Previous: (2220, 1770)),
            new(2100, 2460, 0, Previous: (1940, 2120)),
            new(2200, 2160, Half, Corner, Previous: (2240, 2150)),
            new(2760, -660, 0, Previous: (2040, -1610)),

            new(1500, -1260, Half, Step, Previous: (2340, -1550)),

            new(-2320, 1120, Half, Previous: (-2160, 630)),
            new(-2380, 560, Half, Previous: (-2360, 520)),
            new(-2380, 820, 0, Previous: (-2330, 780)),
            new(-1740, 800, 0, Previous: (-1810, 800)),
            new(-1540, 580, Half, Previous: (-1620, 600)),
            new(-2160, 1360, Half, Previous: (-1950, 1010)),
            new(-1860, 540, 0, Previous: (-1870, 540), Lane: new(-2110, 917)),
        ],
        [
            new(1180, 1420, -Quarter, Corner, Previous: (1710, -478), Legacy: (1690, -450)),
            new(-2060, -1860, -Quarter, Long, Previous: (-1960, -1760), Legacy: (1730, -255)),
            new(2860, 1840, 0, Previous: (1740, 90), Legacy: (1810, 160)),
            new(2480, 2120, 0, Previous: (1707, 300), Legacy: (1700, 345)),
            new(1660, 2840, -Quarter, Previous: (1750, 540), Legacy: (1685, 560)),

            new(-2420, -120, Half, Tower, Previous: (-2360, -1210)),
            new(-2640, -1130, -Quarter, Previous: (-2400, -958)),
            new(-2680, -880, 0, Previous: (-2580, -708)),
            new(-2780, -560, 0, Previous: (-2620, -493)),
            new(-3140, -240, Half, Corner, Previous: (-2608, -189)),
            new(-2780, -100, Half, Previous: (-2410, 21)),
            new(1520, 3080, 0, Previous: (-2223, 226)),
            new(1100, 3120, 0, Previous: (-2435, 267)),

            new(-2680, 420, Quarter, Previous: (-2660, 276)),
            new(-2960, 540, Quarter, Long, Previous: (-3000, 239)),
            new(-2840, 1720, -Quarter, Bug, Previous: (-3130, -540)),
            new(620, 3400, Half, Previous: (-2695, 553)),
            new(-2560, 1220, Half, Previous: (-2925, 553)),
            new(-1330, 3050, Half, Previous: (-3155, 553), Terrace: (-3260, 640)),
            new(-2900, 1180, -Quarter, Corner, Previous: (-2730, 818)),
            new(-2640, 1460, 0, Previous: (-3010, 756)),

            new(-1940, 1900, Half, Tower, Previous: (-3280, 810)),
            new(-2540, 1740, 0, Previous: (-2470, 1220)),
            new(360, 3380, 0, Previous: (-1250, 3130)),
            new(-100, 3360, 0, Previous: (-1040, 3310)),
            new(1000, 2480, Half, Bug, Previous: (-775, 3345)),
            new(2360, 2460, Quarter, Previous: (2220, 2410)),
            new(2360, -1600, 0, Corner, Previous: (2670, -1380)),
            new(2940, -1340, -Quarter, Shell, Previous: (3010, -1510)),

            new(2940, -1720, -Quarter, Step, Previous: (2970, -1020)),
            new(2660, -1020, 0, Bug, Previous: (2660, -950)),
            new(460, 1080, Half, Step, Previous: (2320, -990)),
            new(3140, 1360, Half, Previous: (2420, -670), NarrowBank: true),
            new(3440, 160, Half, Previous: (2730, -660)),
            new(2960, -300, -Quarter, Corner, Previous: (3090, -690)),

            new(3440, 480, Half, Previous: (2810, -420)),
            new(3260, -120, 0, Previous: (3040, -370)),
            new(3100, -580, Quarter, Tower, Previous: (3030, -130)),
            new(3340, 720, -Quarter, Previous: (2800, -165)),
            new(3080, 1640, 0, Previous: (2430, -420), NarrowBank: true),
        ],
        [
            new(3640, -180, 0, Corner, Previous: (2040, -455), Legacy: (1940, -450), Terrace: (3660, -180)),
            new(3600, 740, Quarter, Previous: (2020, -208), Legacy: (1970, -255)),
            new(1920, 1620, -Quarter, Step, Previous: (2058, 415), Legacy: (1990, 100)),
            new(3380, -1260, 0, Previous: (-2110, -2060), Legacy: (1950, 284)),
            new(-700, 3500, Half, Bug, Previous: (-1530, -2025), Legacy: (1900, 480)),

            new(-3240, 120, 0, Corner, Previous: (-3450, 502)),
            new(-3220, -560, Half, Previous: (-3600, -135)),
            new(-2820, 2440, -Quarter, Corner, Previous: (-2755, 1140)),
            new(-3240, -1160, Quarter, Station, Previous: (-3520, -550)),
            new(-3080, 1960, Quarter, Shell, Previous: (-3340, 1150)),
            new(3160, 1980, 0, Previous: (-2740, 1390), Lane: new(2695, 2150)),
            new(-2320, -1020, 0, Step, Previous: (-3300, -1115)),
            new(-3300, 1560, Quarter, Fork, Previous: (-3260, 1550)),
            new(2160, 2760, Half, Previous: (-2830, 1625)),
            new(-3164, -1718, Half, Fork, Previous: (-3190, -1535), Terrace: (-3080, -1660)),
            new(-2480, 2680, -Quarter, Previous: (-3140, 1830)),
            new(-2680, 2040, Half, Previous: (-2860, 1840)),
            new(-2020, -1240, -Quarter, Shell, Previous: (-2900, -1960)),
            new(-3680, -560, Quarter, Tower, Previous: (-2980, 2035)),
            new(-2140, -80, 0, Step, Previous: (-3520, 185)),
            new(-3480, 1140, Quarter, Bug, Previous: (-3260, -72)),

            new(2140, 3040, 0, Previous: (-2420, 1790)),
            new(2460, 2760, Half, Previous: (-2170, 1580)),
            new(3360, 1620, 0, Previous: (-2150, 1320), Terrace: (3340, 1560)),
            new(1180, 3420, Half, Previous: (-2620, 1730)),
            new(-2460, 2380, -Quarter, Previous: (-2650, 1970)),
            new(1780, 3140, Half, Previous: (-2190, 1880)),
            new(-2900, -1300, 0, Previous: (-2930, -1120)),
            new(-2900, -2060, Quarter, Previous: (-2860, -1420)),
            new(3440, 960, Half, Previous: (-3060, -875)),

            new(3662, -560, 0, Corner, Previous: (3350, -1330), Terrace: (3680, -560)),
            new(3040, -860, -Quarter, Step, Previous: (3360, -1020)),
            new(3680, 500, Quarter, Previous: (3290, -530)),

            new(1600, 3360, 0, Previous: (1140, 3320)),
            new(3689, 192, 0, Corner, Previous: (-190, 2990), Terrace: (3720, 180)),
            new(700, 3660, Quarter, Previous: (-90, 3290)),
            new(1200, 2840, 0, Tower, Previous: (-375, 3330)),
            new(-320, 3520, 0, Previous: (-1450, 3030)),
            new(440, 3660, 0, Previous: (-1810, 2680)),
            new(-20, 3680, Half, Previous: (-1710, 3050)),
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

        towns[index] = towns[index] with { ReservedRadius = HubStreets.Perimeter + HubStreets.WallClearance };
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

        var pads = new HubFoundations(world, site, swaps, data.Footprints, state.Tier);
        if (state.Tier < _applied) WithdrawPlots(world, site, construction, state);
        if (_applied == 0 && construction is not null && state.Plots.Count > 0)
            RetireOldLots(world, site, construction, state, pads);

        var buildings = LayHalls(pads, site, swaps, data.Db, state.Tier);
        if (construction is not null) LayHomes(world, site, pads, construction, state);

        var streets = new HubStreets(world, site, swaps, buildings, state.Tier, pads);
        if (state.Tier > 0 && construction is not null) streets.Enclose(construction);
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
        var house = HomeAt(world, site, plot.X, plot.Z) ?? EarlierHome(world, site, plot);

        if (house is not null && !construction.WithdrawHome(world, site, house)) return;

        state.Plots.Remove(slot);
    }

    /// <summary>
    /// Clear vacant old plots before placing anything on the new streets. Retain the slot for an occupied or demolished house.
    /// </summary>
    static void RetireOldLots(World world, TownSite site, ConstructionSystem construction, ProjectLedger state, HubFoundations pads)
    {
        for (int block = 0; block < Plots.Length; block++)
        {
            for (int i = 0; i < Plots[block].Length; i++)
            {
                int slot = Slot(block, i);
                if (!state.Plots.Contains(slot)) continue;

                var plot = AvailablePlot(world, site, Plots[block][i]);
                var old = EarlierHome(world, site, plot);
                if (old is null)
                {
                    old = HomeAt(world, site, plot.X, plot.Z);
                    if (block >= state.Tier || old is null) continue;

                    if (Aligned(pads, old, plot)) continue;
                }

                if (construction.WithdrawHome(world, site, old)) state.Plots.Remove(slot);
            }
        }
    }

    /// <summary>
    /// A house on the current plot can still face the previous road or stand at its earlier height.
    /// </summary>
    static bool Aligned(HubFoundations pads, BuildSite home, Plot plot)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
        return MathF.Abs(Quaternion.Dot(home.Rotation, turn)) > 0.999f && !pads.Regrade(home);
    }

    /// <summary>
    /// A retained Storm House in the eastern hollow crosses the new tower's footprint. Keep both lots on the earlier street in that case.
    /// </summary>
    static Plot AvailablePlot(World world, TownSite site, Plot plot)
    {
        if (plot.Terrace != FormerTower || HomeAt(world, site, Hollow) is null) return plot;

        return plot with { X = FormerTower.X, Z = FormerTower.Z, Terrace = null };
    }

    /// <summary>
    /// A slot can still contain a home from any earlier street plan.
    /// </summary>
    static BuildSite? EarlierHome(World world, TownSite site, Plot plot)
    {
        if (plot.Terrace is { } t && HomeAt(world, site, t) is { } prior && prior.Record == plot.Model) return prior;
        if (plot.Previous is { } p && HomeAt(world, site, p) is { } home)
            return home.Record == plot.Model || (plot.Model == Storm && home.Record == Tower) ? home : null;
        if (plot.Legacy is { } l && HomeAt(world, site, l) is { Record: Shack } shack) return shack;

        return null;
    }

    /// <summary>
    /// Two possible lamp sites beside the front steps of each open plot. These belong to the street and stay when a house is sold or demolished.
    /// </summary>
    internal static IEnumerable<(Vector2 First, Vector2 Second)> Frontages(int tier)
    {
        for (int i = 0; i < tier; i++)
        {
            foreach (var plot in Plots[i])
            {
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
                var (front, side) = plot.Model switch
                {
                    Corner or Bug => (Vector3.UnitX * 207, Vector3.UnitZ * 94),
                    Step or Fork or Shell => (Vector3.UnitZ * 216, Vector3.UnitX * 95),
                    _ => (Vector3.UnitZ * 141, Vector3.UnitX * 79),
                };

                yield return (Site(front + side), Site(front - side));

                Vector2 Site(Vector3 offset)
                {
                    var p = Vector3.Transform(offset, turn);
                    return new(plot.X + p.X, plot.Z + p.Z);
                }
            }
        }
    }

    /// <summary>
    /// The Storm House shops share the same door and lamp mounting on the local +Z wall.
    /// </summary>
    internal static bool ShopFront(TownBuilding building) =>
        building.BuildingId == Storm && building.IsShop && IsPublic(building);

    /// <summary>
    /// Housing types on the current and original plots.
    /// </summary>
    static bool HouseModel(string id) => id is Storm or Shack or Corner or Bug or Tower or Long or Step or Fork or Shell or Station;

    /// <summary>
    /// Look up a project house by its saved plot, including older occupied addresses.
    /// </summary>
    internal static BuildSite? HomeAt(World world, TownSite site, (int X, int Z) plot) => HomeAt(world, site, plot.X, plot.Z);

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
    List<TownBuilding> LayHalls(HubFoundations pads, TownSite site, TownSwaps swaps, GameDatabase db, int tier)
    {
        var buildings = new List<TownBuilding>();
        for (int i = 0; i < Plans.Length; i++)
        {
            if (Plans[i].Tier > tier) continue;
            if (_halls[i] is not { } hall)
            {
                if (MakeHall(pads, swaps, site, db, i) is not { } made) continue;

                _halls[i] = hall = made;
                buildings.Add(hall);
            }

            if (hall.Resolved is { } part) pads.Include(hall.BuildingId, hall.Position, part.Placement.Rotation);
        }

        return buildings;
    }

    /// <summary>
    /// Rebuild the ground under retained homes even when an admin has closed their district.
    /// </summary>
    static void LayHomes(World world, TownSite site, HubFoundations pads, ConstructionSystem construction, ProjectLedger state)
    {
        for (int block = 0; block < Plots.Length; block++)
        {
            for (int i = 0; i < Plots[block].Length; i++)
            {
                var plot = AvailablePlot(world, site, Plots[block][i]);
                int slot = Slot(block, i);

                // A missing house with a saved slot was demolished. Leave its plot vacant.
                if (state.Plots.Contains(slot))
                {
                    KeepHome(world, site, pads, plot, block < state.Tier);
                    continue;
                }

                if (block >= state.Tier || Plan(pads, site, plot) is not { } plan) continue;
                if (!construction.AddTownHome(world, site, plan)) continue;

                state.Plots.Add(slot);
                pads.Include(plan.Record, plan.Position, plan.Rotation);
            }
        }
    }

    /// <summary>
    /// Support the saved footprint. A retained deed on an earlier grade needs a landing at its own front steps.
    /// </summary>
    static void KeepHome(World world, TownSite site, HubFoundations pads, Plot plot, bool open)
    {
        var current = HomeAt(world, site, plot.X, plot.Z);
        var home = current ?? EarlierHome(world, site, plot);
        if (home is null) return;

        bool retained = open && (current is null || !Aligned(pads, home, plot));
        bool sameLot = retained && current is not null;
        var lane = sameLot ? plot.Lane : null;
        bool steep = sameLot && (plot.NarrowBank || lane.HasValue) && pads.Recessed(home);

        pads.Include(home.Record, home.Position, home.Rotation, steep);
        if (retained) pads.KeepSteps(home, home.Record is Corner or Bug, lane);
    }

    /// <summary>
    /// Homes and public buildings use the same terrain and clearance rules.
    /// </summary>
    static PlannedBuilding? Plan(HubFoundations pads, TownSite site, Plot plot)
    {
        var at = site.Position + new Vector3(plot.X, 0, plot.Z);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
        return pads.Plan(plot.Model, at, rotation);
    }

    /// <summary>
    /// Stable zone keys let a saved squad find its home again. Exclude these plots from the default resident assignment.
    /// </summary>
    static TownBuilding? MakeHall(HubFoundations pads, TownSwaps swaps, TownSite site, GameDatabase db, int index)
    {
        var plan = Plans[index];
        var plot = plan.Lot;
        if (Plan(pads, site, plot) is not { } lot) return null;

        var at = lot.Position;
        var rotation = lot.Rotation;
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
