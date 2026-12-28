using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Top-level item browser categories shown below the special Houses entry in <see cref="OverviewMarketTab"/>.
/// </summary>
internal enum MarketCategory
{
    /// <summary>
    /// Melee weapons (<see cref="FcsRecordType.Weapon"/>).
    /// </summary>
    Weapons,

    /// <summary>
    /// Crossbows (<see cref="FcsRecordType.Crossbow"/>).
    /// </summary>
    Crossbows,

    /// <summary>
    /// Wearable armour and clothing (<see cref="FcsRecordType.Armour"/>).
    /// </summary>
    Armour,

    /// <summary>
    /// Backpacks and bags (<see cref="FcsRecordType.Container"/>).
    /// </summary>
    Bags,

    /// <summary>
    /// Prosthetic limbs (<see cref="FcsRecordType.LimbReplacement"/>).
    /// </summary>
    Limbs,

    /// <summary>
    /// Cooked and raw food items.
    /// </summary>
    Food,

    /// <summary>
    /// First aid kits, splint kits, and robot repair kits.
    /// </summary>
    Medical,

    /// <summary>
    /// World maps (<see cref="FcsRecordType.MapItem"/>).
    /// </summary>
    Maps,

    /// <summary>
    /// General trade goods, materials, books, ammo, and other items.
    /// </summary>
    Items,
}

/// <summary>
/// Filters items in <see cref="OverviewMarketTab"/>'s left-hand browser by active order side.
/// </summary>
internal enum MarketListingFilter
{
    /// <summary>
    /// Show items regardless of whether they have sell or buy orders.
    /// </summary>
    All,

    /// <summary>
    /// Show only items with at least one active sell order.
    /// </summary>
    Selling,

    /// <summary>
    /// Show only items with at least one active buy order.
    /// </summary>
    Buying,
}

/// <summary>
/// One item entry in the Market tab's left-hand browser with live sell and buy order counts.
/// </summary>
internal readonly record struct MarketBrowserItem(string Record, string Name, MarketCategory Category, int SellOrders, int BuyOrders,
    int SellUnits, int BuyUnits)
{
    /// <summary>
    /// Whether this item has at least one active sell or buy order.
    /// </summary>
    public bool HasOrders => SellOrders > 0 || BuyOrders > 0;
}

/// <summary>
/// One flattened sell or buy order displayed in the right-hand pane for the selected item, enriched with shop metadata and camera distance.
/// </summary>
internal readonly record struct MarketOrderRow(MarketOutpostListing Outpost, MarketOrderEntry Order, string ShopTitle, string ShopSubtitle,
    bool IsTown, float Distance);

/// <summary>
/// One listed house enriched with horizontal distance from the camera.
/// </summary>
internal readonly record struct MarketHouseRow(HouseMarketListing House, float Distance);

/// <summary>
/// One category group in the Market tab's left-hand item browser.
/// </summary>
internal readonly record struct MarketCategoryGroup(MarketCategory Category, List<MarketBrowserItem> Items, int ListedItemCount);

/// <summary>
/// Caches the tradeable item catalog from <see cref="GameDatabase"/> and indexes live <see cref="WorldSnapshot.MarketListings"/> into categorized
/// browser items and per-item order lists for <see cref="OverviewMarketTab"/>.
/// </summary>
internal sealed class MarketBrowserCatalog
{
    #region Constants & State

    /// <summary>
    /// FCS <c>item function</c> values mapped to the Food category (Food = 3, Raw food = 15).
    /// </summary>
    const int FunctionFirstAid = 1, FunctionSplint = 2, FunctionFood = 3, FunctionBlueprint = 11, FunctionRobotRepair = 12, FunctionRawFood = 15;

    /// <summary>
    /// Ordered categories displayed in the left-hand item browser and shop counter panel.
    /// </summary>
    internal static readonly MarketCategory[] CategoryOrder =
    [
        MarketCategory.Weapons,
        MarketCategory.Crossbows,
        MarketCategory.Armour,
        MarketCategory.Bags,
        MarketCategory.Limbs,
        MarketCategory.Food,
        MarketCategory.Medical,
        MarketCategory.Maps,
        MarketCategory.Items,
    ];

    /// <summary>
    /// Static item definition cached from <see cref="GameDatabase"/>.
    /// </summary>
    readonly record struct BaseItem(string Record, string Name, MarketCategory Category);

    /// <summary>
    /// Accumulated live order counts for one item record.
    /// </summary>
    struct ItemTally
    {
        /// <summary>
        /// Number of active sell order rows.
        /// </summary>
        public int SellOrders;

        /// <summary>
        /// Number of active buy order rows.
        /// </summary>
        public int BuyOrders;

        /// <summary>
        /// Total stocked units for sale.
        /// </summary>
        public int SellUnits;

        /// <summary>
        /// Total requested units across buy orders.
        /// </summary>
        public int BuyUnits;

        /// <summary>
        /// Fallback display name observed on a live order when the item record is not in the base catalog.
        /// </summary>
        public string FallbackName;
    }

    /// <summary>
    /// Database instance <see cref="_baseItems"/> was built from.
    /// </summary>
    GameDatabase? _db;

    /// <summary>
    /// All tradeable items from <see cref="_db"/> sorted by name.
    /// </summary>
    List<BaseItem> _baseItems = [];

    /// <summary>
    /// Fast lookup of base catalog items by record string id.
    /// </summary>
    Dictionary<string, BaseItem> _baseById = new(StringComparer.Ordinal);

    #endregion

    #region Queries

    /// <summary>
    /// Localized display label for <paramref name="category"/>.
    /// </summary>
    public static string CategoryLabel(MarketCategory category) => category switch
    {
        MarketCategory.Weapons => Loc.Tr("Weapons"),
        MarketCategory.Crossbows => Loc.Tr("Crossbows"),
        MarketCategory.Armour => Loc.Tr("Armour"),
        MarketCategory.Bags => Loc.Tr("Bags"),
        MarketCategory.Limbs => Loc.Tr("Limbs"),
        MarketCategory.Food => Loc.Tr("Food"),
        MarketCategory.Medical => Loc.Tr("Medical"),
        MarketCategory.Maps => Loc.Tr("Maps"),
        _ => Loc.Tr("Items"),
    };

    /// <summary>
    /// Horizontal world distance in meters between <paramref name="from"/> and <paramref name="to"/>.
    /// </summary>
    public static float HorizontalDistance(Vector3 from, Vector3 to) =>
        Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) * WeaponUnits.MetresPerUnit;

    /// <summary>
    /// Formats a horizontal distance in meters as <c>420 m</c> or <c>1.4 km</c>.
    /// </summary>
    public static string FormatDistance(float meters) => meters >= 1000f
        ? (meters * 0.001f).ToString("0.0", CultureInfo.InvariantCulture) + " km"
        : ((int)MathF.Round(meters)).ToString(CultureInfo.InvariantCulture) + " m";

    /// <summary>
    /// Builds categorized browser items and per-item order rows from <paramref name="snapshot"/> and <paramref name="db"/>.
    /// </summary>
    public (List<MarketCategoryGroup> Groups, Dictionary<string, List<MarketOrderRow>> OrdersByItem, Dictionary<string, MarketBrowserItem> ItemsById)
        Build(GameDatabase? db, WorldSnapshot snapshot, Vector3 cameraTarget, string search, bool onlyListed,
            MarketListingFilter listingFilter = MarketListingFilter.All)
    {
        EnsureBaseCatalog(db);

        var ordersByItem = new Dictionary<string, List<MarketOrderRow>>(StringComparer.Ordinal);
        var tallies = new Dictionary<string, ItemTally>(StringComparer.Ordinal);
        IndexListings(snapshot.MarketListings, snapshot.PlayerShops, cameraTarget, ordersByItem, tallies);

        var itemsById = BuildItemIndex(db, tallies);
        var groups = GroupItems(itemsById.Values, search.Trim(), onlyListed, listingFilter);
        return (groups, ordersByItem, itemsById);
    }

    /// <summary>
    /// Builds house listing rows enriched with horizontal distance from <paramref name="cameraTarget"/>, filtered by <paramref name="filter"/>.
    /// </summary>
    public static List<MarketHouseRow> BuildHouses(IReadOnlyList<HouseMarketListing> listings, Vector3 cameraTarget, string filter)
    {
        if (listings.Count == 0) return [];

        string needle = filter.Trim();
        var rows = new List<MarketHouseRow>(listings.Count);
        for (int i = 0; i < listings.Count; i++)
        {
            var house = listings[i];
            if (needle.Length > 0 && !MatchesHouse(house, needle)) continue;

            rows.Add(new(house, HorizontalDistance(cameraTarget, house.Position)));
        }

        return rows;
    }

    /// <summary>
    /// Returns whether <paramref name="house"/> matches <paramref name="needle"/> on name, town, or seller.
    /// </summary>
    public static bool MatchesHouse(HouseMarketListing house, string needle) =>
        house.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || house.TownName.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || house.SellerName.Contains(needle, StringComparison.OrdinalIgnoreCase);

    #endregion

    #region Indexing Helpers

    /// <summary>
    /// Rebuilds the cached tradeable base item list when <paramref name="db"/> changes.
    /// </summary>
    void EnsureBaseCatalog(GameDatabase? db)
    {
        if (ReferenceEquals(_db, db)) return;

        _db = db;
        _baseItems = [];
        _baseById = new(StringComparer.Ordinal);
        if (db is null) return;

        foreach (var record in db.Records.Values)
        {
            if (!VendorList.IsItemType(record.Type) || string.IsNullOrWhiteSpace(record.Name)) continue;
            if (record.Type == FcsRecordType.Item && record.GetInt("item function") == FunctionBlueprint) continue;

            var entry = new BaseItem(record.StringId, record.Name, CategoryOf(record));
            _baseItems.Add(entry);
            _baseById[entry.Record] = entry;
        }

        _baseItems.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
    }

    /// <summary>
    /// Flattens every visible outpost's orders into <paramref name="ordersByItem"/> and accumulates per-item tallies.
    /// </summary>
    static void IndexListings(IReadOnlyList<MarketOutpostListing> listings, IReadOnlyList<PlayerShopListing> playerShops, Vector3 cameraTarget,
        Dictionary<string, List<MarketOrderRow>> ordersByItem, Dictionary<string, ItemTally> tallies)
    {
        for (int i = 0; i < listings.Count; i++)
        {
            var outpost = listings[i];
            if (outpost.Orders.Count == 0) continue;

            var (title, subtitle, isTown) = OverviewMarketTab.DescribeListing(outpost, playerShops);
            float dist = HorizontalDistance(cameraTarget, outpost.Position);

            for (int j = 0; j < outpost.Orders.Count; j++)
            {
                var order = outpost.Orders[j];
                if (!ordersByItem.TryGetValue(order.ItemRecord, out var list))
                {
                    list = [];
                    ordersByItem[order.ItemRecord] = list;
                }

                string rowTitle = title;
                string rowSubtitle = subtitle;
                if (order.ShopName.Length > 0 && !string.Equals(order.ShopName, title, StringComparison.OrdinalIgnoreCase))
                {
                    rowTitle = title + " · " + order.ShopName;
                }

                list.Add(new(outpost, order, rowTitle, rowSubtitle, isTown, dist));

                tallies.TryGetValue(order.ItemRecord, out var tally);
                if (order.IsBuyOrder)
                {
                    tally.BuyOrders++;
                    if (!order.Permanent) tally.BuyUnits = (int)Math.Min(int.MaxValue, (long)tally.BuyUnits + order.Count);
                }
                else
                {
                    tally.SellOrders++;
                    tally.SellUnits = (int)Math.Min(int.MaxValue, (long)tally.SellUnits + order.Count);
                }

                if (string.IsNullOrEmpty(tally.FallbackName)) tally.FallbackName = order.ItemName;
                tallies[order.ItemRecord] = tally;
            }
        }
    }

    /// <summary>
    /// Combines the base database catalog with any extra records appearing in live <paramref name="tallies"/>.
    /// </summary>
    Dictionary<string, MarketBrowserItem> BuildItemIndex(GameDatabase? db, Dictionary<string, ItemTally> tallies)
    {
        var items = new Dictionary<string, MarketBrowserItem>(_baseItems.Count + tallies.Count, StringComparer.Ordinal);
        for (int i = 0; i < _baseItems.Count; i++)
        {
            var b = _baseItems[i];
            tallies.TryGetValue(b.Record, out var t);
            items[b.Record] = new(b.Record, b.Name, b.Category, t.SellOrders, t.BuyOrders, t.SellUnits, t.BuyUnits);
        }

        foreach (var (recordId, t) in tallies)
        {
            if (items.ContainsKey(recordId)) continue;

            var record = db?.Find(recordId);
            string name = record is { Name.Length: > 0 } ? record.Name : t.FallbackName.Length > 0 ? t.FallbackName : recordId;
            var cat = record is not null ? CategoryOf(record) : MarketCategory.Items;
            items[recordId] = new(recordId, name, cat, t.SellOrders, t.BuyOrders, t.SellUnits, t.BuyUnits);
        }

        return items;
    }

    /// <summary>
    /// Filters <paramref name="allItems"/> by <paramref name="onlyListed"/>, <paramref name="listingFilter"/>, and <paramref name="needle"/>,
    /// then groups them into ordered categories.
    /// </summary>
    static List<MarketCategoryGroup> GroupItems(IEnumerable<MarketBrowserItem> allItems, string needle, bool onlyListed,
        MarketListingFilter listingFilter)
    {
        var buckets = new Dictionary<MarketCategory, List<MarketBrowserItem>>();
        foreach (var item in allItems)
        {
            if (!MatchesListingFilter(item, onlyListed, listingFilter)) continue;
            if (needle.Length > 0 && !MatchesItem(item, needle)) continue;

            if (!buckets.TryGetValue(item.Category, out var list))
            {
                list = [];
                buckets[item.Category] = list;
            }

            list.Add(item);
        }

        var groups = new List<MarketCategoryGroup>(CategoryOrder.Length);
        for (int i = 0; i < CategoryOrder.Length; i++)
        {
            var cat = CategoryOrder[i];
            if (!buckets.TryGetValue(cat, out var list) || list.Count == 0) continue;

            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            int listed = 0;
            for (int j = 0; j < list.Count; j++)
            {
                if (list[j].HasOrders) listed++;
            }

            groups.Add(new(cat, list, listed));
        }

        return groups;
    }

    /// <summary>
    /// Returns whether <paramref name="item"/> passes the browser's listed-only and order-side filters.
    /// </summary>
    static bool MatchesListingFilter(MarketBrowserItem item, bool onlyListed, MarketListingFilter listingFilter) => listingFilter switch
    {
        MarketListingFilter.Selling => item.SellOrders > 0,
        MarketListingFilter.Buying => item.BuyOrders > 0,
        _ => !onlyListed || item.HasOrders,
    };

    /// <summary>
    /// Returns whether <paramref name="item"/> matches <paramref name="needle"/> on its name or category label.
    /// </summary>
    static bool MatchesItem(MarketBrowserItem item, string needle) =>
        item.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || CategoryLabel(item.Category).Contains(needle, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Classifies an FCS item record into a <see cref="MarketCategory"/>.
    /// </summary>
    internal static MarketCategory CategoryOf(GameRecord record) => record.Type switch
    {
        FcsRecordType.Weapon => MarketCategory.Weapons,
        FcsRecordType.Crossbow => MarketCategory.Crossbows,
        FcsRecordType.Armour => MarketCategory.Armour,
        FcsRecordType.Container => MarketCategory.Bags,
        FcsRecordType.LimbReplacement => MarketCategory.Limbs,
        FcsRecordType.MapItem => MarketCategory.Maps,
        FcsRecordType.Item => ItemFunctionCategory(record.GetInt("item function")),
        _ => MarketCategory.Items,
    };

    /// <summary>
    /// Maps an <see cref="FcsRecordType.Item"/>'s <c>item function</c> value to Food, Medical, or Items.
    /// </summary>
    static MarketCategory ItemFunctionCategory(int function) => function switch
    {
        FunctionFood or FunctionRawFood => MarketCategory.Food,
        FunctionFirstAid or FunctionSplint or FunctionRobotRepair => MarketCategory.Medical,
        _ => MarketCategory.Items,
    };

    #endregion
}
