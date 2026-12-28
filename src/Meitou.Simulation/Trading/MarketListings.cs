using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// One active buy order or stocked item for sale in a player outpost's shop counter, published in <see cref="MarketOutpostListing"/>.
/// </summary>
/// <param name="ItemRecord">FCS item record id (used for icon lookup).</param>
/// <param name="ItemName">Displayed item name.</param>
/// <param name="Price">Unit price in cats.</param>
/// <param name="Count">Remaining buy order quantity or stocked quantity for sale.</param>
/// <param name="IsBuyOrder">True for a buy order (outpost wants to buy); false for stocked goods for sale.</param>
public sealed record MarketOrderEntry(string ItemRecord, string ItemName, int Price, int Count, bool IsBuyOrder)
{
    /// <summary>
    /// Quality tier (<c>0..5</c>): required tier for buy orders, or the stocked item's tier for sale items; <see cref="ShopQuality.Any"/> when
    /// ungraded or any quality is accepted.
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// Whether the buy order requires an exact quality tier match rather than minimum quality.
    /// </summary>
    public bool ExactQuality { get; init; }

    /// <summary>
    /// Preformatted quality badge (e.g. <c>Specialist+</c>, <c>Edge Type 3</c>, <c>Meitou</c>), or empty when ungraded / any quality is accepted.
    /// </summary>
    public string QualityTag { get; init; } = "";

    /// <summary>
    /// Shown name of the shop building holding the counter that posted this order (<see cref="PlayerShops.NameOf"/>); empty when omitted.
    /// </summary>
    public string ShopName { get; init; } = "";

    /// <summary>
    /// Whether this buy order stays open continuously without decrementing its count until storage is full or funds run out.
    /// </summary>
    public bool Permanent { get; init; }
}

/// <summary>
/// Visible multiplayer shop listings grouped by player outpost or settlement (<see cref="WorldSnapshot.MarketListings"/>).
/// </summary>
/// <param name="OutpostNumber">Positive <see cref="PlayerTown.Number"/> for a player outpost, or negative/zero for a placed town house.</param>
/// <param name="OutpostName">Settlement or outpost display name.</param>
/// <param name="OwnerFaction">Owning player faction index.</param>
/// <param name="OwnerName">Owning player faction display name.</param>
/// <param name="Position">World position of the settlement or shop counter.</param>
/// <param name="Visibility">Outpost trade visibility setting (<see cref="OutpostTradeVisibility"/>).</param>
/// <param name="Orders">Active buy orders and stocked sale items available at this settlement.</param>
public sealed record MarketOutpostListing(int OutpostNumber, string OutpostName, int OwnerFaction, string OwnerName, Vector3 Position,
    OutpostTradeVisibility Visibility, IReadOnlyList<MarketOrderEntry> Orders);

/// <summary>
/// Builds per-faction filtered multiplayer market listings.
/// </summary>
internal static class MarketListings
{
    #region Visibility & Queries

    /// <summary>
    /// Whether <paramref name="viewerFaction"/> may see an outpost owned by <paramref name="ownerFaction"/> with <paramref name="visibility"/>.
    /// </summary>
    internal static bool CanSee(PopulationData data, int viewerFaction, int ownerFaction, OutpostTradeVisibility visibility)
    {
        if (viewerFaction == ownerFaction) return true;

        return visibility switch
        {
            OutpostTradeVisibility.Everyone => true,
            OutpostTradeVisibility.Coalition => data.Relations.IsTacticalAlly(viewerFaction, ownerFaction),
            OutpostTradeVisibility.AlliesOnly => data.Relations.Treaty(viewerFaction, ownerFaction) == FactionTreaty.Allied,
            _ => false,
        };
    }

    /// <summary>
    /// Combines an outpost's visibility with a shop counter's own <see cref="AccessTier"/>, returning the stricter of the two.
    /// </summary>
    static OutpostTradeVisibility CombineVisibility(OutpostTradeVisibility placeVis, AccessTier counterAccess)
    {
        int p = VisibilityRank(placeVis);
        int c = (int)counterAccess;
        int min = Math.Min(p, c);
        return min switch
        {
            0 => OutpostTradeVisibility.Private,
            1 => OutpostTradeVisibility.AlliesOnly,
            2 => OutpostTradeVisibility.Coalition,
            _ => OutpostTradeVisibility.Everyone,
        };
    }

    /// <summary>
    /// Orders <see cref="OutpostTradeVisibility"/> from most restrictive (0 Private) to least restrictive (3 Everyone), matching <see cref="AccessTier"/>.
    /// </summary>
    static int VisibilityRank(OutpostTradeVisibility vis) => vis switch
    {
        OutpostTradeVisibility.Private => 0,
        OutpostTradeVisibility.AlliesOnly => 1,
        OutpostTradeVisibility.Coalition => 2,
        _ => 3,
    };

    /// <summary>
    /// Whether <paramref name="viewerFaction"/> may see the settlement <paramref name="listing"/>.
    /// </summary>
    internal static bool CanSee(PopulationData data, int viewerFaction, MarketOutpostListing listing) =>
        CanSee(data, viewerFaction, listing.OwnerFaction, listing.Visibility);

    /// <summary>
    /// The open player shop listings visible to <paramref name="viewer"/>, grouped by settlement: those of <see cref="All"/> it may see, in its
    /// order. The settlements are grouped once for the factions of a send, and the list last handed to a faction is handed out again while it is
    /// the same (<see cref="MarketListingCache"/>).
    /// </summary>
    internal static IReadOnlyList<MarketOutpostListing> ForFaction(World world, PopulationData? data, PlayerFaction viewer)
    {
        if (data is null || world.Players.Exchange.Disabled || world.Players.Factions.Count < 2) return [];
        if (world.Players.Exchange.Shops.Count == 0) return [];

        return world.MarketViews.For(world, data, viewer);
    }

    /// <summary>
    /// Every open player shop listing grouped by settlement, whoever may see it, in the order a viewer's list has: by settlement name, then by
    /// owner name. A settlement is one owner's counters in one place (<see cref="ResolvePlace"/>), and every counter of it has the place's
    /// visibility (an outpost's number names one outpost; any other place is open to everyone), so a viewer sees a settlement's counters all or
    /// none: its list is the settlements here that <see cref="CanSee(PopulationData, int, MarketOutpostListing)"/> passes.
    /// </summary>
    internal static MarketOutpostListing[] All(World world, PopulationData data)
    {
        var groups = new Dictionary<(int Owner, int Number, string Name), GroupBuilder>();
        PlayerShops.ShopStockIndex? stockIndex = null;
        var rules = world.Settings.Server;
        bool hideUnfunded = rules?.HideUnfundedBuyOrders == true;
        float expiryDays = rules?.MarketOrderExpiryDays ?? 0;
        long now = expiryDays > 0 || rules?.SuspendAbandonedShops == true ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;

        foreach (var (site, counter) in world.Players.Exchange.Shops)
        {
            if (!counter.Enabled || counter.Suspended || site.Owner != counter.Owner.Index || !counter.Owner.Exists) continue;
            if (Exchange.IsAbandoned(world, counter.Owner, now)) continue;
            if (world.Buildings.Find(site.Id) != site) continue;
            if (PlayerShops.CounterOf(world, site, site.Owner) is not { } stock) continue;

            stockIndex ??= new PlayerShops.ShopStockIndex();
            var place = ResolvePlace(world, data, site);
            var effectiveVis = CombineVisibility(place.Visibility, site.TradeAccess);
            var key = (counter.Owner.Index, place.Number, place.Name);
            if (!groups.TryGetValue(key, out var group))
            {
                string ownerName = ClanMembership.FactionLabel(data, counter.Owner);
                group = new GroupBuilder(place.Number, place.Name, counter.Owner.Index, ownerName, place.Position, effectiveVis,
                    hideUnfunded ? counter.Owner : null);
                groups[key] = group;
            }
            else if (VisibilityRank(effectiveVis) > VisibilityRank(group.Visibility))
            {
                group.Visibility = effectiveVis;
            }

            string shopName = PlayerShops.NameOf(world, PlayerShops.BuildingOf(world, site));
            var orders = CollectOrders(data, counter, stockIndex.StockOf(world, site, stock), group, hideUnfunded, now, expiryDays, shopName);
            if (orders.Count == 0 && !group.HasOrders) groups.Remove(key);
            else group.AddRange(orders);
        }

        if (groups.Count == 0) return [];

        return [.. groups.Values
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.OwnerName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Build())];
    }

    /// <summary>
    /// Resolves the settlement name, outpost number, world position, trade visibility and owning faction (-1 for none) of a shop counter
    /// <paramref name="site"/>: an outpost's owner, a placed town's faction as the town report has it (<see cref="PopulationData.FactionOfSite"/>).
    /// </summary>
    internal static (int Number, string Name, Vector3 Position, float Radius, OutpostTradeVisibility Visibility, int Owner) ResolvePlace(World world,
        PopulationData data, BuildSite site)
    {
        // A counter in a building held in another faction's outpost is that outpost's (docs/simulation.md "Eminent domain").
        PlayerTown? bestTown = null;
        float bestDistSq = float.MaxValue;
        var standsIn = TownLookup.MemberTown(world, site);
        foreach (var town in world.Buildings.Towns)
        {
            if (world.Buildings.IsTownHibernated(town.Number)) continue;
            if (town.Owner != site.Owner && town != standsIn) continue;

            float dx = town.Position.X - site.Position.X;
            float dz = town.Position.Z - site.Position.Z;
            float distSq = dx * dx + dz * dz;
            if (distSq <= town.Radius * town.Radius && distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestTown = town;
            }
        }

        if (bestTown is not null)
            return (bestTown.Number, bestTown.Name, bestTown.Position, bestTown.Radius, bestTown.TradeVisibility, bestTown.Owner);

        int placedIdx = data.TownAt(site.Position);
        if (placedIdx >= 0 && placedIdx < data.Sites.Count)
        {
            var placed = data.Sites[placedIdx];
            return (-(placedIdx + 1), placed.Town.Name, placed.Position, MathF.Max(placed.Town.Radius, 400f), OutpostTradeVisibility.Everyone,
                data.FactionOfSite(placedIdx));
        }

        return (0, Loc.Tr("Shop counter"), site.Position, 350f, OutpostTradeVisibility.Everyone, -1);
    }

    /// <summary>
    /// Collects active buy orders and stocked priced sale items from one shop counter and its linked shop-stock storages, resolving each item's
    /// quality-specific price and claiming each (inventory, item record) once per counter within the settlement group.
    /// </summary>
    static List<MarketOrderEntry> CollectOrders(PopulationData data, Counter counter,
        List<(Items.Inventory Grid, Production.Machine? Storage)> stocks, GroupBuilder group, bool hideUnfunded, long now, float expiryDays,
        string shopName)
    {
        var list = new List<MarketOrderEntry>();

        foreach (var (key, bid) in counter.Orders)
        {
            if (Counter.IsExpired(bid, now, expiryDays)) continue;
            if (bid.Permanent && !Counter.HasSpaceFor(data.Db, stocks, key.Record, bid.Type)) continue;

            int count = Counter.EffectiveOrderCount(bid, counter.Owner, hideUnfunded);
            if (count <= 0) continue;

            string tag = ShopQuality.FilterLabel(bid.Type, key.QualityGrade, key.ExactQuality);
            list.Add(new(key.Record, bid.Name, bid.Price, count, IsBuyOrder: true)
            {
                QualityGrade = key.QualityGrade,
                ExactQuality = key.ExactQuality,
                QualityTag = tag,
                ShopName = shopName,
                Permanent = bid.Permanent,
            });
        }

        foreach (var (grid, _) in stocks)
        {
            foreach (var item in Counter.Goods(grid))
            {
                if (!counter.TryGetSalePrice(item, out int price)) continue;
                if (!group.CanCount(counter, grid, item.Record)) continue;

                var quality = SaleQuality(data, item);
                string name = data.Db.Find(item.Record)?.Name ?? item.Record;
                list.Add(new(item.Record, name, price, item.Quantity, IsBuyOrder: false)
                {
                    QualityGrade = quality.Grade,
                    QualityTag = quality.Tag,
                    ShopName = shopName,
                });
            }
        }

        return list;
    }

    /// <summary>
    /// Quality tier and badge label for a stocked sale item: weapons use their weapon model name (e.g. <c>Edge Type 3</c>, <c>Meitou</c>) when
    /// known, falling back to <see cref="ShopQuality.ItemGradeLabel"/>; ungraded items return <see cref="ShopQuality.Any"/> and an empty tag.
    /// </summary>
    static (sbyte Grade, string Tag) SaleQuality(PopulationData data, Items.ItemInstance item)
    {
        if (!ShopQuality.HasQuality(item.Type)) return (ShopQuality.Any, "");

        sbyte grade = (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel);
        if (grade < 0) return (ShopQuality.Any, "");

        string tag = item.Type == Data.Fcs.FcsRecordType.Weapon && item.MaterialId.Length > 0
            && data.Db.Find(item.MaterialId)?.ShownName() is { Length: > 0 } model
            ? model
            : ShopQuality.ItemGradeLabel(item);
        return (grade, tag);
    }

    /// <summary>
    /// Accumulates orders from one or more shop counters belonging to the same settlement.
    /// </summary>
    sealed class GroupBuilder(int number, string name, int ownerFaction, string ownerName, Vector3 position, OutpostTradeVisibility visibility,
        PlayerFaction? fundsOwner)
    {
        /// <summary>
        /// Settlement display name.
        /// </summary>
        public string Name => name;

        /// <summary>
        /// Owning faction display name.
        /// </summary>
        public string OwnerName => ownerName;

        /// <summary>
        /// Whether any orders have been added to this group yet.
        /// </summary>
        public bool HasOrders => _orders.Count > 0;

        /// <summary>
        /// Merged orders keyed by (record, price, isBuyOrder, qualityGrade, exactQuality, qualityTag, shopName) so multiple counters in the same
        /// building stack cleanly without collapsing distinct shop buildings, weapon models, or grades.
        /// </summary>
        readonly Dictionary<(string Record, int Price, bool IsBuy, sbyte Grade, bool Exact, string Tag, string ShopName), MarketOrderEntry> _orders = [];

        /// <summary>
        /// Counter that first claimed each (inventory, item record) so a shared shop-stock storage is not double-counted across counters while one
        /// counter still counts every quality tier in that inventory.
        /// </summary>
        readonly Dictionary<(Items.Inventory Grid, string Record), Counter> _counted = [];

        /// <summary>
        /// Returns whether <paramref name="counter"/> may count <paramref name="record"/> items in <paramref name="grid"/> (true on first claim or
        /// when already claimed by the same counter).
        /// </summary>
        public bool CanCount(Counter counter, Items.Inventory grid, string record)
        {
            var key = (grid, record);
            if (_counted.TryGetValue(key, out var claimer)) return ReferenceEquals(claimer, counter);

            _counted[key] = counter;
            return true;
        }

        /// <summary>
        /// Adds <paramref name="entries"/>, summing quantities for identical item/price/kind/quality/shop orders.
        /// </summary>
        public void AddRange(List<MarketOrderEntry> entries)
        {
            foreach (var e in entries)
            {
                var k = (e.ItemRecord, e.Price, e.IsBuyOrder, e.QualityGrade, e.ExactQuality, e.QualityTag, e.ShopName);
                bool permanent = e.Permanent;
                int count;
                if (_orders.TryGetValue(k, out var existing))
                {
                    permanent |= existing.Permanent;
                    count = permanent
                        ? int.MaxValue
                        : (int)Math.Min(int.MaxValue, (long)existing.Count + e.Count);
                }
                else
                {
                    count = e.Count;
                }

                if (e.IsBuyOrder && fundsOwner is not null)
                    count = Counter.CapToFunds(count, e.Price, fundsOwner);

                if (count <= 0)
                {
                    _orders.Remove(k);
                    continue;
                }

                _orders[k] = e with { Count = count, Permanent = permanent };
            }
        }

        /// <summary>
        /// Effective trade visibility of this settlement group.
        /// </summary>
        public OutpostTradeVisibility Visibility { get; set; } = visibility;

        /// <summary>
        /// Builds the immutable <see cref="MarketOutpostListing"/>.
        /// </summary>
        public MarketOutpostListing Build() => new(number, name, ownerFaction, ownerName, position, Visibility,
            [.. _orders.Values
                .OrderByDescending(o => o.IsBuyOrder)
                .ThenBy(o => o.ItemName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(o => o.QualityGrade)
                .ThenBy(o => o.QualityTag, StringComparer.OrdinalIgnoreCase)]);
    }

    #endregion
}
