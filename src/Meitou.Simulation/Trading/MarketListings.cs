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
    /// Required quality tier (<c>0..5</c>) for buy orders, or <see cref="ShopQuality.Any"/> when any quality is accepted.
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// Whether the buy order requires an exact quality tier match rather than minimum quality.
    /// </summary>
    public bool ExactQuality { get; init; }

    /// <summary>
    /// Preformatted localized quality requirement badge (e.g. <c>Specialist+</c>, <c>Meitou</c>), or empty when any quality is accepted.
    /// </summary>
    public string QualityTag { get; init; } = "";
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
/// Builds per-faction filtered multiplayer market listings and detects when a player faction approaches a settlement with active trades.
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
        if (visibility == OutpostTradeVisibility.Everyone) return true;

        return data.Relations.Treaty(viewerFaction, ownerFaction) == FactionTreaty.Allied;
    }

    /// <summary>
    /// Builds all open player shop listings visible to <paramref name="viewer"/>, grouped by settlement.
    /// </summary>
    internal static IReadOnlyList<MarketOutpostListing> ForFaction(World world, PopulationData? data, PlayerFaction viewer)
    {
        if (data is null || world.Players.Exchange.Disabled || world.Players.Factions.Count < 2) return [];

        var exchange = world.Players.Exchange;
        if (exchange.Shops.Count == 0) return [];

        var groups = new Dictionary<(int Owner, int Number, string Name), GroupBuilder>();
        foreach (var (site, counter) in exchange.Shops)
        {
            if (!counter.Enabled || site.Owner != counter.Owner.Index || !counter.Owner.Exists) continue;
            if (world.Buildings.Find(site.Id) != site) continue;
            if (PlayerShops.CounterOf(world, site, site.Owner) is not { } stock) continue;

            var place = ResolvePlace(world, data, site);
            if (!CanSee(data, viewer.Index, counter.Owner.Index, place.Visibility)) continue;

            var orders = CollectOrders(data, counter, stock);
            if (orders.Count == 0) continue;

            var key = (counter.Owner.Index, place.Number, place.Name);
            if (!groups.TryGetValue(key, out var group))
            {
                string ownerName = ClanMembership.FactionLabel(data, counter.Owner);
                group = new GroupBuilder(place.Number, place.Name, counter.Owner.Index, ownerName, place.Position, place.Visibility);
                groups[key] = group;
            }

            group.AddRange(orders);
        }

        if (groups.Count == 0) return [];

        return [.. groups.Values
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.OwnerName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Build())];
    }

    /// <summary>
    /// Resolves the settlement name, outpost number, world position, and trade visibility of a shop counter <paramref name="site"/>.
    /// </summary>
    internal static (int Number, string Name, Vector3 Position, float Radius, OutpostTradeVisibility Visibility) ResolvePlace(World world,
        PopulationData data, BuildSite site)
    {
        // A counter in a building held in another faction's outpost is that outpost's (docs/simulation.md "Eminent domain").
        PlayerTown? bestTown = null;
        float bestDistSq = float.MaxValue;
        var standsIn = TownLookup.MemberTown(world, site);
        foreach (var town in world.Buildings.Towns)
        {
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
            return (bestTown.Number, bestTown.Name, bestTown.Position, bestTown.Radius, bestTown.TradeVisibility);

        int placedIdx = data.TownAt(site.Position);
        if (placedIdx >= 0 && placedIdx < data.Sites.Count)
        {
            var placed = data.Sites[placedIdx];
            return (-(placedIdx + 1), placed.Town.Name, placed.Position, MathF.Max(placed.Town.Radius, 400f), OutpostTradeVisibility.Everyone);
        }

        return (0, Loc.Tr("Shop counter"), site.Position, 350f, OutpostTradeVisibility.Everyone);
    }

    /// <summary>
    /// Collects active buy orders and stocked priced sale items from one shop counter.
    /// </summary>
    static List<MarketOrderEntry> CollectOrders(PopulationData data, Counter counter, Items.Inventory stock)
    {
        var list = new List<MarketOrderEntry>();

        foreach (var (key, bid) in counter.Orders)
        {
            if (bid.Price <= 0 || bid.Count <= 0) continue;

            string tag = ShopQuality.FilterLabel(bid.Type, key.QualityGrade, key.ExactQuality);
            list.Add(new(key.Record, bid.Name, bid.Price, bid.Count, IsBuyOrder: true)
            {
                QualityGrade = key.QualityGrade,
                ExactQuality = key.ExactQuality,
                QualityTag = tag,
            });
        }

        var stockCounts = Counter.CountByRecord(stock);
        foreach (var (record, price) in counter.Prices)
        {
            if (price <= 0) continue;

            int qty = stockCounts.GetValueOrDefault(record);
            if (qty <= 0) continue;

            string name = data.Db.Find(record)?.Name ?? record;
            list.Add(new(record, name, price, qty, IsBuyOrder: false));
        }

        return list;
    }

    /// <summary>
    /// Accumulates orders from one or more shop counters belonging to the same settlement.
    /// </summary>
    sealed class GroupBuilder(int number, string name, int ownerFaction, string ownerName, Vector3 position, OutpostTradeVisibility visibility)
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
        /// Merged orders keyed by (record, price, isBuyOrder, qualityGrade, exactQuality) so multiple counters stack cleanly.
        /// </summary>
        readonly Dictionary<(string Record, int Price, bool IsBuy, sbyte Grade, bool Exact), MarketOrderEntry> _orders = [];

        /// <summary>
        /// Adds <paramref name="entries"/>, summing quantities for identical item/price/kind/quality orders.
        /// </summary>
        public void AddRange(List<MarketOrderEntry> entries)
        {
            foreach (var e in entries)
            {
                var k = (e.ItemRecord, e.Price, e.IsBuyOrder, e.QualityGrade, e.ExactQuality);
                _orders[k] = _orders.TryGetValue(k, out var existing)
                    ? existing with { Count = existing.Count + e.Count }
                    : e;
            }
        }

        /// <summary>
        /// Builds the immutable <see cref="MarketOutpostListing"/>.
        /// </summary>
        public MarketOutpostListing Build() => new(number, name, ownerFaction, ownerName, position, visibility,
            [.. _orders.Values
                .OrderByDescending(o => o.IsBuyOrder)
                .ThenBy(o => o.ItemName, StringComparer.OrdinalIgnoreCase)]);
    }

    #endregion
}

/// <summary>
/// Tracks player faction proximity to other players' settlements with open shop counters and posts arrival notifications without spamming.
/// </summary>
internal sealed class MarketProximity
{
    #region Constants & State

    /// <summary>
    /// Extra distance past a settlement's radius at which approach notifications fire.
    /// </summary>
    const float ApproachMargin = 180f;

    /// <summary>
    /// Minimum approach trigger radius for small settlements or single buildings.
    /// </summary>
    const float MinApproachRange = 500f;

    /// <summary>
    /// Hysteresis distance beyond approach range before a faction is considered to have left.
    /// </summary>
    const float LeaveMargin = 220f;

    /// <summary>
    /// Minimum real-time cooldown in game seconds before re-notifying the same faction about the same settlement.
    /// </summary>
    const float CooldownSeconds = 300f;

    /// <summary>
    /// Tracks whether a faction is currently near a settlement and the last tick a notice was posted.
    /// </summary>
    readonly Dictionary<(int ViewerFaction, int OwnerFaction, int OutpostNumber, string Name), (bool Inside, long LastTick)> _state = [];

    #endregion

    #region Stepping

    /// <summary>
    /// Checks all human factions against visible open shop settlements and posts an arrival notice when entering range.
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        if (world.Players.Exchange.Disabled || world.Players.Factions.Count < 2 || world.Players.Exchange.Shops.Count == 0) return;

        var activeSettlements = GatherActiveSettlements(world, data);
        if (activeSettlements.Count == 0) return;

        long cooldownTicks = (long)(CooldownSeconds / MathF.Max(world.Settings.TickSeconds, 0.001f));
        foreach (var viewer in world.Players.Factions)
        {
            if (!viewer.Exists || viewer.Dissolved) continue;

            var positions = CollectPositions(world, viewer);
            if (positions.Count == 0) continue;

            CheckFaction(world, data, viewer, positions, activeSettlements, cooldownTicks);
        }
    }

    /// <summary>
    /// Collects all open shop settlements with at least one item for sale or active buy order.
    /// </summary>
    static List<ActiveSettlement> GatherActiveSettlements(World world, PopulationData data)
    {
        var map = new Dictionary<(int Owner, int Number, string Name), ActiveSettlement>();
        foreach (var (site, counter) in world.Players.Exchange.Shops)
        {
            if (!counter.Enabled || site.Owner != counter.Owner.Index || !counter.Owner.Exists) continue;
            if (world.Buildings.Find(site.Id) != site) continue;
            if (PlayerShops.CounterOf(world, site, site.Owner) is not { } stock) continue;

            bool hasSale = HasStockedSale(counter, stock);
            bool hasBuy = counter.Orders.Values.Any(o => o.Price > 0 && o.Count > 0);
            if (!hasSale && !hasBuy) continue;

            var place = MarketListings.ResolvePlace(world, data, site);
            var key = (counter.Owner.Index, place.Number, place.Name);
            if (map.TryGetValue(key, out var existing))
            {
                map[key] = existing with { HasSale = existing.HasSale || hasSale, HasBuy = existing.HasBuy || hasBuy };
            }
            else
            {
                string ownerName = ClanMembership.FactionLabel(data, counter.Owner);
                map[key] = new(counter.Owner.Index, ownerName, place.Number, place.Name, place.Position, place.Radius, place.Visibility,
                    hasSale, hasBuy);
            }
        }

        return [.. map.Values];
    }

    /// <summary>
    /// Returns true if <paramref name="counter"/> has at least one priced item physically in <paramref name="stock"/>.
    /// </summary>
    static bool HasStockedSale(Counter counter, Items.Inventory stock)
    {
        foreach (var item in Counter.Goods(stock))
        {
            if (counter.Prices.GetValueOrDefault(item.Record) > 0) return true;
        }

        return false;
    }

    /// <summary>
    /// Gathers XZ positions of all alive characters belonging to <paramref name="viewer"/>.
    /// </summary>
    static List<Vector2> CollectPositions(World world, PlayerFaction viewer)
    {
        var list = new List<Vector2>();
        var prev = world.Characters.Previous;
        for (int s = 0; s < prev.Length; s++)
        {
            if (!prev[s].Alive) continue;

            var cold = world.Characters.Cold(s);
            if (cold is null || !cold.IsPlayer || cold.Faction != viewer.Index) continue;

            var pos = prev[s].Position;
            list.Add(new(pos.X, pos.Z));
        }

        return list;
    }

    /// <summary>
    /// Evaluates proximity of <paramref name="viewer"/> to every foreign visible settlement and posts arrival notices.
    /// </summary>
    void CheckFaction(World world, PopulationData data, PlayerFaction viewer, List<Vector2> positions, List<ActiveSettlement> settlements,
        long cooldownTicks)
    {
        foreach (var s in settlements)
        {
            if (s.OwnerFaction == viewer.Index) continue;
            if (!MarketListings.CanSee(data, viewer.Index, s.OwnerFaction, s.Visibility)) continue;

            float enterR = MathF.Max(s.Radius + ApproachMargin, MinApproachRange);
            float leaveR = enterR + LeaveMargin;
            float distSq = NearestDistSq(positions, s.Position);
            var key = (viewer.Index, s.OwnerFaction, s.OutpostNumber, s.OutpostName);
            var prev = _state.GetValueOrDefault(key, (Inside: false, LastTick: long.MinValue));

            if (distSq <= enterR * enterR)
            {
                if (!prev.Inside && (prev.LastTick == long.MinValue || world.Tick - prev.LastTick >= cooldownTicks))
                {
                    PostNotice(world, viewer, s);
                    _state[key] = (true, world.Tick);
                }
                else
                {
                    _state[key] = (true, prev.LastTick);
                }
            }
            else if (distSq >= leaveR * leaveR && prev.Inside)
            {
                _state[key] = (false, prev.LastTick);
            }
        }
    }

    /// <summary>
    /// Posts the settlement trade arrival notice to <paramref name="viewer"/>.
    /// </summary>
    static void PostNotice(World world, PlayerFaction viewer, ActiveSettlement s)
    {
        string text = s.HasSale && s.HasBuy
            ? Loc.Tr("{1} ({2}) has items for sale and active buy orders.", s.OutpostName, s.OwnerName)
            : s.HasSale
                ? Loc.Tr("{1} ({2}) has items for sale.", s.OutpostName, s.OwnerName)
                : Loc.Tr("{1} ({2}) has active buy orders.", s.OutpostName, s.OwnerName);
        world.Post(viewer, text);
    }

    /// <summary>
    /// Minimum squared XZ distance from any point in <paramref name="points"/> to <paramref name="target"/>.
    /// </summary>
    static float NearestDistSq(List<Vector2> points, Vector3 target)
    {
        float best = float.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            float dx = points[i].X - target.X;
            float dz = points[i].Y - target.Z;
            float d2 = dx * dx + dz * dz;
            if (d2 < best) best = d2;
        }

        return best;
    }

    /// <summary>
    /// Summary of an active trading settlement for proximity checks.
    /// </summary>
    readonly record struct ActiveSettlement(int OwnerFaction, string OwnerName, int OutpostNumber, string OutpostName, Vector3 Position,
        float Radius, OutpostTradeVisibility Visibility, bool HasSale, bool HasBuy);

    #endregion
}
