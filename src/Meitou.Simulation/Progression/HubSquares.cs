using Meitou.Data.World;
using static Meitou.Simulation.Progression.HubStreets;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Public spaces outside the shops, barracks and workshops. Each group develops in place as the district grows.
/// </summary>
sealed class HubSquares(HubStreets streets, int selected)
{
    /// <summary>
    /// Each outdoor counter belongs to one of the staffed market halls. The same squad trades at both.
    /// </summary>
    internal const string Cobbler = "1824-gamedata.base", Clothier = "1192-gamedata.base", Hatter = "2254-gamedata.base",
        Baker = "56137-rebirth.mod", Bookseller = "56146-rebirth.mod", Robotics = "95867-Dialogue.mod", Supplier = "1174-gamedata.base";

    /// <summary>
    /// A vendor stands on the open side of the stall facing the aisle.
    /// </summary>
    readonly record struct Vendor(string Tenant, int X, int Z, float Yaw);

    /// <summary>
    /// Active trading posts, indexed by the tenant of the shop that holds its stock.
    /// </summary>
    readonly Dictionary<string, HomeSpot> _posts = new(StringComparer.Ordinal);

    /// <summary>
    /// One quarter turn along a street.
    /// </summary>
    const float Quarter = MathF.PI / 2;

    /// <summary>
    /// Canvas roofs and the three stalls used under them.
    /// </summary>
    const string Tent = "12856-nodes_otto.mod", LongTent = "12855-nodes_otto.mod",
        Awning = "12854-nodes_otto.mod", Shelter = "18026-small_changes_otto.mod",
        StallA = "5248-TwoStorey.mod", StallB = "5251-TwoStorey.mod", StallC = "5253-TwoStorey.mod";

    /// <summary>
    /// Water and cargo at the trading stops.
    /// </summary>
    const string Tank = "12840-nodes_otto.mod", Casks = "5352-furniture_otto.mod", Boxes = "5193-TwoStorey.mod", Wind = "40636-Newwworld.mod";

    /// <summary>
    /// Low torch posts and goods displayed around the well and meal tables.
    /// </summary>
    const string Post = "5437-new_furniture_otto.mod", Basket = "5465-new_furniture_otto.mod", Bread = "868-gamedata.base", Chair = "3468-otto.mod",
        Crate = "5463-new_furniture_otto.mod", Carpet = "50606-Newwworld.mod";

    /// <summary>
    /// Furnishings shared by the trading stops and the residential courtyards.
    /// </summary>
    const string CookingPit = "2673-gamedata.base", RoundTable = "52213-Newwworld.mod", Medicine = "2266-gamedata.base",
        Rail = "18916-Newwworld.mod", EndRail = "18917-Newwworld.mod", Fire = "16848-nodes_otto1.mod", Cloth = "858-gamedata.base";

    /// <summary>
    /// Keep the route between the gates clear at Z = -82. Markets open one side at a time around the crossroads.
    /// </summary>
    internal IReadOnlyDictionary<string, HomeSpot> Furnish()
    {
        Parade();
        Square();
        if (selected >= 3) Smithy();
        if (selected >= 4)
        {
            Kitchen();
            Caravan();
            Lookout();
        }

        if (selected >= 5)
        {
            Granary();
            Waterworks();
            Ward();
            Brewery();
            Weavers();
        }

        return _posts;
    }

    /// <summary>
    /// The watch camps on the ridge in the first tier. The second adds a weapons yard behind the barracks.
    /// </summary>
    void Parade()
    {
        streets.Place("west-light", Torch, 710, -30);
        streets.Place("watch-light", Torch, 934, -375);
        streets.Place("watch-seat", Bench, 791, -131);
        streets.Place("watch-tent", Shelter, 558, 415, -1.2f);
        streets.Place("watch-water", Tank, 522, 458);
        streets.Place("watch-rest", Bench, 558, 415, Quarter);
        if (selected < 2) return;

        streets.Place("yard-rack", "660-gamedata.base", 835, 490, Quarter);
        streets.Place("yard-stand", LongTent, 836, 476);
        streets.Place("yard-bench", Bench, 838, 455, Quarter);
        streets.Place("yard-boxes", Boxes, 962, 452);
        streets.Place("yard-dummy", "898-gamedata.base", 886, 510, -0.3f);
        streets.Place("yard-dummy-b", "1893-gamedata.base", 930, 510, -0.1f);
        streets.Place("yard-dummy-c", "1896-gamedata.base", 975, 505, 0.2f);
    }

    /// <summary>
    /// The booths face the road from the shops. Two aisles cross beside the communal well.
    /// </summary>
    void Square()
    {
        Booth("boots", StallA, 1010, -12, -Quarter + 0.1f, LongTent, new(Cobbler, -4, -30, MathF.PI));
        streets.Place("boots-stock", Boxes, 1090, -15);
        streets.Place("boots-basket", Basket, 1066, -12);
        streets.Place("boots-post", Torch, 965, 15);
        streets.Place("boots-box", Crate, 1026, -45);
        streets.Place("boots-rug", Carpet, 1007, -44, -0.1f);
        if (selected < 2) return;

        Booth("cloth", StallB, 1240, -9, -0.07f, Tent, new(Clothier, -4, -25, MathF.PI));
        streets.Place("cloth-stock", Cloth, 1290, -2, 0.18f);
        streets.Place("cloth-rolls", Basket, 1312, 1);
        streets.Place("cloth-carpet", Carpet, 1202, -13, Quarter - 0.1f);
        streets.Place("cloth-post", Lantern, 1330, -20);
        streets.Place("cloth-bale", Basket, 1255, -37);
        if (selected < 3) return;

        Well();
        if (selected >= 4) Bakery();
        if (selected >= 5) Workshop();
    }

    /// <summary>
    /// Three pitches on the west side share a well and an open-air table.
    /// </summary>
    void Well()
    {
        streets.Place("market-light", Torch, 1380, -144);
        Booth("market-a", StallA, 1460, 40, -0.07f, Awning, new(Hatter, 26, 2, Quarter));
        Booth("market-b", StallB, 1445, 131, Quarter + 0.05f, Tent, new(Supplier, 28, -1, Quarter));
        Booth("market-c", StallC, 1455, 222, Quarter, LongTent);
        streets.Place("market-casks", Casks, 1400, 100, -Quarter);
        streets.Place("market-chest", Boxes, 1410, 164, 0.11f);
        streets.Place("market-carpet", Carpet, 1484, 130, -Quarter);
        streets.Place("market-stock", Basket, 1496, 86);
        streets.Place("market-stock-b", Crate, 1487, 86, 0.25f);
        streets.Place("market-wares", Basket, 1491, 24);
        streets.Place("market-crate", Crate, 1480, 114, 0.17f);
        streets.Place("market-seats", Bench, 1486, 224, Quarter);
        streets.Place("market-lunch", Bread, 1487, 200);
        streets.Place("market-well", "1921-gamedata.base", 1574, 134, 0.28f);
        streets.Place("market-light-a", Torch, 1422, 264);
        streets.Place("market-light-b", Torch, 1510, 12);
        streets.Place("market-seat", Bench, 1575, 245, MathF.PI);
        streets.Place("market-vases", Basket, 1613, 157);
        streets.Place("market-lamp", CityLamp, 1542, 155);
        streets.Place("market-stand", RoundTable, 1574, 220, 0.35f);
        streets.Place("market-stool", Chair, 1593, 224);
    }

    /// <summary>
    /// The baker and bookseller take the first two places opposite the well.
    /// </summary>
    void Bakery()
    {
        Booth("book", StallC, 1690, 35, -Quarter - 0.13f, LongTent, new(Bookseller, -28, 1, -Quarter));
        streets.Place("book-goods", Crate, 1658, 77);
        streets.Place("book-lamp", Torch, 1742, 5);
        streets.Place("book-box", Crate, 1656, 55, 0.12f);
        streets.Place("book-rug", Carpet, 1658, 34, Quarter);
        Booth("bread", StallB, 1686, 135, -Quarter, Tent, new(Baker, -31, -1, -Quarter));
        streets.Place("bread-oven", "5368-furniture_otto.mod", 1751, 120, -Quarter);
        streets.Place("bread-basket", Bread, 1720, 164, -0.15f);
        streets.Place("bread-pot", CookingPit, 1747, 177);
        streets.Place("bread-post", Bench, 1720, 84);
        streets.Place("bread-buns", Bread, 1646, 116);
        streets.Place("bread-cask", "5355-furniture_otto.mod", 1650, 156);
        streets.Place("market-tank", Tank, 1578, 24);
        streets.Place("market-light-c", Torch, 1708, 266);
        streets.Place("clinic-bench", Bench, 1376, 412, -Quarter);
        streets.Place("clinic-shade", Shelter, 1388, 417, Quarter);
        streets.Place("clinic-box", Medicine, 1397, 434);
        streets.Place("clinic-post", CityLamp, 1430, 370);
        streets.Place("bakery-post", Lantern, 2025, -135);
    }

    /// <summary>
    /// The robotics shop fills the final pitch. A covered seat overlooks the east gate.
    /// </summary>
    void Workshop()
    {
        Booth("parts", StallA, 1690, 225, MathF.PI + 0.07f, Awning, new(Robotics, -27, -3, -Quarter));
        streets.Place("parts-generator", "1976-gamedata.base", 1744, 227);
        streets.Place("parts-stock", Crate, 1729, 231);
        streets.Place("parts-crates", Boxes, 1767, 231);
        streets.Place("parts-case", Crate, 1656, 241, -0.12f);
        streets.Place("parts-rug", Carpet, 1661, 222, Quarter);
        streets.Place("east-tent", LongTent, 1900, 21, Quarter);
        streets.Place("east-casks", Casks, 1879, 20);
        streets.Place("east-bench", Bench, 1926, 19, MathF.PI);
        streets.Place("east-light", Torch, 1960, 47);
        streets.Place("wind", Wind, 2125, 183, 0.5f);
        streets.Place("bookshop-light", Lantern, 1900, 326);
        streets.Place("bar-light", Torch, 2100, 363);
    }

    /// <summary>
    /// Hammer yard below the market descent. Keep the centre of both landings clear for traffic from the hill.
    /// </summary>
    void Smithy()
    {
        streets.Place("forge", "2033-gamedata.base", -1920, -487, 0.25f);
        streets.Place("forge-stock", "42187-rebirth.mod", -1930, -551);
        streets.Place("forge-racks", "660-gamedata.base", -1838, -553);
        streets.Place("forge-fire", Fire, -1870, -431);
        streets.Place("forge-shade", Shelter, -1912, -364, Quarter);
        streets.Place("forge-seat", Bench, -1912, -364, Quarter);
        streets.Place("forge-water", Tank, -1853, -341);
        streets.Place("forge-counter", Post, -1712, -285);
        streets.Place("forge-torch", Torch, -1828, -578);
        streets.Place("forge-lamp", Lantern, -1653, -332);
        Booth("tinker", StallA, -1690, -301, -Quarter);
        if (selected < 4) return;

        streets.Place("forge-armour", "2257-gamedata.base", -1635, -131, -Quarter);
        streets.Place("forge-crates", Boxes, -1626, -67, 0.12f);
        streets.Place("forge-wind", Wind, -1828, -155, 0.25f);
        streets.Place("forge-barrels", Casks, -1830, -99, Quarter);
        streets.Place("forge-light", CityLamp, -1821, -186);
        streets.Place("forge-fuel", "5353-furniture_otto.mod", -1654, -26);
        streets.Place("forge-end", Torch, -1646, 32);
        if (selected < 5) return;

        streets.Place("foundry", "42167-gamedata.base", -1699, -421, 0);
        streets.Place("foundry-tank", "5369-furniture_otto.mod", -1661, -471);
        streets.Place("foundry-power", "1978-gamedata.base", -1640, 0, Quarter);
        streets.Place("foundry-light", "56114-Newwworld.mod", -1744, -431);
        streets.Place("foundry-crates", Boxes, -1743, -493);
        streets.Place("foundry-bins", "42187-rebirth.mod", -1640, -180);
        streets.Place("foundry-stool", Chair, -1680, -124);
    }

    /// <summary>
    /// A sheltered camp and unloading yard between the west gate and the ranger shop.
    /// </summary>
    void Caravan()
    {
        streets.Place("camp", "18028-small_changes_otto.mod", -3240, 667, -0.06f);
        streets.Place("camp-pot", CookingPit, -3244, 668);
        streets.Place("camp-seat", Bench, -3276, 668, Quarter);
        streets.Place("camp-seat-b", Bench, -3214, 668, -Quarter);
        streets.Place("camp-seat-c", Bench, -3240, 709, MathF.PI);
        streets.Place("camp-casks", Casks, -3206, 750, 0.3f);
        streets.Place("camp-light", Torch, -3315, 566);
        streets.Place("camp-light-b", Torch, -3172, 564);
        streets.Place("camp-stock", Boxes, -3210, 556);
        streets.Place("camp-water", Tank, -3236, 517);
        streets.Place("camp-flame", Post, -3280, 500);
        if (selected < 5) return;

        streets.Place("camp-rail", Rail, -3260, 824);
        streets.Place("camp-rail-b", EndRail, -3186, 824);
        streets.Place("camp-goods", "2940-gamedata.base", -3304, 740);
        streets.Place("camp-lamp", Torch, -3147, 784);
        streets.Place("camp-baskets", Basket, -3298, 774);
        streets.Place("camp-food", Bread, -3224, 688);
        Booth("camp-shop", StallB, -3305, 525, 0);
    }

    /// <summary>
    /// A refuge above the arena, around a broken statue. The final tier adds shelter for travellers on the pass.
    /// </summary>
    void Lookout()
    {
        streets.Place("summit-statue", "44940-Newwworld.mod", 174, -2475, 0.23f);
        streets.Place("summit-flame-a", Torch, 136, -2446);
        streets.Place("summit-flame-b", Torch, 205, -2430);
        streets.Place("summit-water", Tank, 282, -2575);
        streets.Place("summit-fire", Fire, 281, -2476);
        streets.Place("summit-seat", Bench, 282, -2508);
        streets.Place("summit-seat-b", Bench, 282, -2444, MathF.PI);
        streets.Place("summit-food", Casks, 308, -2548);
        streets.Place("summit-lamp", CityLamp, 307, -2410);
        if (selected < 5) return;

        streets.Place("summit-roof", "18028-small_changes_otto.mod", 78, -2484, Quarter);
        streets.Place("summit-bed-a", "16845-nodes_otto1.mod", 74, -2508, Quarter);
        streets.Place("summit-bed-b", "16845-nodes_otto1.mod", 74, -2464, Quarter);
        streets.Place("summit-medicine", Medicine, 64, -2485);
        streets.Place("summit-guide", Post, 121, -2488);
        streets.Place("summit-lantern", Torch, 108, -2541);
        streets.Place("summit-stores", Boxes, 55, -2570);
        streets.Place("summit-fence", Rail, 151, -2583);
        streets.Place("summit-fence-b", EndRail, 225, -2583);
    }

    /// <summary>
    /// The original gate gives way to a grain yard on the shoulder above the last row of houses.
    /// </summary>
    void Granary()
    {
        const string silo = "1930-gamedata.base", grain = "2945-gamedata.base";
        streets.Place("grain-silo-a", silo, -1657, 2047, 0.1f);
        streets.Place("grain-silo-b", silo, -1596, 2047, 0.1f);
        streets.Place("grain-store", grain, -1687, 2092);
        streets.Place("grain-store-b", grain, -1667, 2091);
        streets.Place("grain-cargo", Boxes, -1700, 2156, -Quarter);
        streets.Place("grain-baskets", Basket, -1686, 2189);
        streets.Place("grain-lantern", CityLamp, -1657, 2151);
        streets.Place("grain-shade", LongTent, -1549, 2059);
        streets.Place("grain-table", "3471-otto.mod", -1555, 2059, Quarter);
        streets.Place("grain-seat", Chair, -1544, 2059);
        streets.Place("grain-post", Post, -1561, 2094);
        streets.Place("grain-tank", Tank, -1553, 2128);
        streets.Place("grain-still", "43914-rebirth.mod", -1563, 2190, -Quarter);
        streets.Place("grain-casks", Casks, -1680, 2216);
        streets.Place("grain-light", Torch, -1560, 2225);
    }

    /// <summary>
    /// The west wall shelters a pumping station with a public trough, windmills and a covered rest stop.
    /// </summary>
    void Waterworks()
    {
        streets.Place("basin-seat", Bench, -2980, 1410, -Quarter);
        streets.Place("basin-water", Tank, -2930, 1484);
        streets.Place("pump-tower", "1950-gamedata.base", -3610, 6);
        streets.Place("pump", "1924-gamedata.base", -3605, 95, Quarter);
        streets.Place("pump-light", Torch, -3554, 167);
        streets.Place("pump-wind", "1999-gamedata.base", -3580, -50, 0.18f);
        streets.Place("pump-wind-b", Wind, -3605, 221, -0.16f);
        streets.Place("pump-tank", Tank, -3595, 157);
        streets.Place("pump-tank-b", Tank, -3595, 188);
        streets.Place("pump-roof", LongTent, -3460, 165);
        streets.Place("pump-rest", Bench, -3460, 182, -Quarter);
        streets.Place("pump-rest-b", Bench, -3460, 143, -Quarter);
        streets.Place("pump-supply", Casks, -3460, 81, Quarter);
        streets.Place("pump-worklight", "56114-Newwworld.mod", -3528, 3);
        streets.Place("pump-post", Lantern, -3490, 232);
    }

    /// <summary>
    /// A common kitchen on the way up to the southern watchtower. Leave the space by its stairs clear.
    /// </summary>
    void Kitchen()
    {
        streets.Place("kitchen-cover", Shelter, 1553, 1826, 0.1f);
        streets.Place("kitchen-pot", CookingPit, 1570, 1794, Quarter);
        streets.Place("kitchen-bread", Bread, 1576, 1818);
        streets.Place("kitchen-cook", "1944-gamedata.base", 1545, 1791, 0.1f);
        streets.Place("kitchen-stores", Basket, 1524, 1791);
        streets.Place("kitchen-table", RoundTable, 1550, 1839);
        streets.Place("kitchen-seat", Chair, 1535, 1832);
        streets.Place("kitchen-seat-b", Chair, 1566, 1844);
        streets.Place("kitchen-post", Post, 1530, 1880);
        if (selected < 5) return;

        streets.Place("kitchen-bar", LongTent, 1624, 1844);
        streets.Place("kitchen-casks", Casks, 1625, 1841, Quarter);
        streets.Place("kitchen-grog", "52159-rebirth.mod", 1615, 1790, 0.24f);
        streets.Place("kitchen-light", Torch, 1659, 1872);
        streets.Place("kitchen-fire", Fire, 1585, 1841);
        streets.Place("kitchen-bench", Bench, 1585, 1864);
        streets.Place("kitchen-rug", Carpet, 1581, 1810);
    }

    /// <summary>
    /// Cloth and hides arrive by the upper road. A covered loom and two workbenches flank the drying space.
    /// </summary>
    void Weavers()
    {
        streets.Place("loom-cloth", LongTent, 3442, -927, Quarter);
        streets.Place("loom-wheel", "42183-rebirth.mod", 3433, -927, Quarter);
        streets.Place("loom-chest", Cloth, 3462, -927);
        streets.Place("loom-stock", Basket, 3405, -921);
        streets.Place("loom-light", CityLamp, 3476, -909);
        streets.Place("loom-cover", "5205-TwoStorey.mod", 3510, -850);
        streets.Place("loom-tailor", "2929-gamedata.base", 3518, -852);
        streets.Place("loom-seat", Chair, 3523, -853);
        streets.Place("loom-display", "3458-otto.mod", 3529, -883, -Quarter);
        streets.Place("loom-rug", Carpet, 3448, -865, 0.4f);
        streets.Place("loom-tanner", "2927-gamedata.base", 3392, -810, -Quarter);
        streets.Place("loom-hide", "2943-gamedata.base", 3369, -788);
        streets.Place("loom-water", Tank, 3506, -805);
        streets.Place("loom-lantern", Torch, 3363, -929);
    }

    /// <summary>
    /// A field ward immediately inside the caravan gate, with shelter on the wall side and an open approach from the road.
    /// </summary>
    void Ward()
    {
        streets.Place("ward-shade", Shelter, -3605, 789);
        streets.Place("ward-bed", "16845-nodes_otto1.mod", -3618, 765, Quarter);
        streets.Place("ward-bed-b", "16845-nodes_otto1.mod", -3618, 812, Quarter);
        streets.Place("ward-crate", Medicine, -3621, 790);
        streets.Place("ward-lamp", Post, -3584, 791);
        streets.Place("ward-water", Tank, -3612, 855);
        streets.Place("ward-bench", Bench, -3548, 848, 0.12f);
        streets.Place("ward-tent", Tent, -3512, 779);
        streets.Place("ward-table", "2267-gamedata.base", -3512, 782, -Quarter);
        streets.Place("ward-supplies", Boxes, -3517, 734);
        streets.Place("ward-light", Lantern, -3551, 724);
    }

    /// <summary>
    /// The mill and brewhouse sit below the grain yard. Keep a loading lane between the vats and the racks of casks.
    /// </summary>
    void Brewery()
    {
        const string vat = "5354-furniture_otto.mod", still = "52280-rebirth.mod";
        streets.Place("brew-wind", "1999-gamedata.base", -1745, 3050, 0.18f);
        streets.Place("brew-tower", "1950-gamedata.base", -1718, 3120);
        streets.Place("brew-tank", Tank, -1712, 3072);
        streets.Place("brew-cask", vat, -1760, 3100, Quarter);
        streets.Place("brew-cask-b", vat, -1760, 3134, Quarter);
        streets.Place("brew-rail", Rail, -1724, 3164);
        streets.Place("brew-rail-b", Rail, -1588, 3164);
        streets.Place("brew-end", EndRail, -1531, 3098, -Quarter);
        streets.Place("brew-vat", still, -1586, 3038, Quarter);
        streets.Place("brew-vat-b", still, -1586, 3077, Quarter);
        streets.Place("brew-flue", "5369-furniture_otto.mod", -1563, 3056);
        streets.Place("brew-fuel", "2945-gamedata.base", -1566, 3019);
        streets.Place("brew-casks", Casks, -1580, 3134);
        streets.Place("brew-stocks", Crate, -1602, 3105);
        streets.Place("brew-cover", Shelter, -1580, 3056);
        streets.Place("brew-torch", Torch, -1689, 3013);
        streets.Place("brew-light", CityLamp, -1626, 3051);
    }

    /// <summary>
    /// Extend the canopy over the keeper and their wares. Keep the display's own canvas behind the seller.
    /// </summary>
    void Booth(string key, string stall, int x, int z, float yaw, string roof = Tent, Vendor? vendor = null)
    {
        if (!streets.Place(key, stall, x, z, yaw)) return;

        if (vendor is { } v)
        {
            x += v.X;
            z += v.Z;
            yaw = v.Yaw - Quarter;
            _posts.Add(v.Tenant, new(HomeSpotKind.Shopkeeper, streets.Pavement(x, z), v.Yaw));

            int front = (int)MathF.Round(22 * MathF.Sin(v.Yaw));
            int side = (int)MathF.Round(22 * MathF.Cos(v.Yaw));
            streets.Place(key + "-flame", Post, x + front - side / 2, z + side + front / 2);
        }

        streets.Place(key + "-roof", roof, x, z, yaw);
    }
}
