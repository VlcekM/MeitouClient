using System.Collections.Concurrent;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// A world's market listings as its factions are shown them (<see cref="MarketListings.ForFaction"/>). The settlements are grouped once for a batch
/// of faction views (<see cref="Publishing.FactionViewBatch"/>; on every call outside one), whoever may see them, and each faction's list is
/// picked out of them. A settlement that reads as it did is the listing made before, and a faction whose settlements are all the ones it was
/// handed last gets that list again, so a send finds the same objects while the market stands still. A counter's stock, prices and orders have no
/// change count, so the settlements are grouped again for each batch.
/// </summary>
internal sealed class MarketListingCache
{
    /// <summary>
    /// The batch <see cref="_all"/> was grouped in (0: outside any, so grouped again at the next call).
    /// </summary>
    long _batch;

    /// <summary>
    /// Tick at which <see cref="_all"/> was last grouped on a dedicated server (long.MinValue: never).
    /// </summary>
    long _serverTick = long.MinValue;

    /// <summary>
    /// Exchange version at which <see cref="_all"/> was last grouped.
    /// </summary>
    int _shopVersion = -1;

    /// <summary>
    /// Order-independent stamp of shop owners' funds at which <see cref="_all"/> was last grouped (used when unfunded buy-order filtering is on).
    /// </summary>
    ulong _fundsStamp;

    /// <summary>
    /// Dedicated-server minimum tick interval between full market listing rescans (1 s at 15-30 TPS).
    /// </summary>
    const int ServerRefreshTicks = 30;

    /// <summary>
    /// Every settlement's listing, whoever may see it, in the published order (<see cref="MarketListings.All"/>).
    /// </summary>
    MarketOutpostListing[] _all = [];

    /// <summary>
    /// The list last handed to each viewer faction, by its index (thread-safe across distinct factions during parallel capture).
    /// </summary>
    readonly ConcurrentDictionary<int, IReadOnlyList<MarketOutpostListing>> _lists = [];

    /// <summary>
    /// Per-thread scratch list of visible settlements for the faction being asked for.
    /// </summary>
    [ThreadStatic]
    static List<MarketOutpostListing>? s_visible;

    /// <summary>
    /// Groups all market listings once on the tick thread before parallel per-faction <see cref="For"/> calls run.
    /// </summary>
    public void PrepareBatch(World world, PopulationData? data)
    {
        if (data is null || world.Players.Exchange.Disabled || world.Players.Factions.Count < 2) return;
        Group(world, data);
    }

    /// <summary>
    /// The settlements <paramref name="viewer"/> may see, in the published order; the list it was handed last while they are the same.
    /// </summary>
    public IReadOnlyList<MarketOutpostListing> For(World world, PopulationData data, PlayerFaction viewer)
    {
        Group(world, data);
        var visible = s_visible ??= [];
        visible.Clear();

        foreach (var listing in _all)
        {
            if (MarketListings.CanSee(data, viewer.Index, listing)) visible.Add(listing);
        }

        if (visible.Count == 0) return [];
        if (_lists.TryGetValue(viewer.Index, out var last) && SameObjects(last, visible)) return last;

        return _lists[viewer.Index] = visible.ToArray();
    }

    /// <summary>
    /// Groups the settlements again unless the open batch grouped them already, keeping the listing made before for each that reads the same.
    /// </summary>
    void Group(World world, PopulationData data)
    {
        if (world.ViewBatch.Holds(_batch)) return;

        int shopVersion = world.Players.Exchange.ShopVersion;
        ulong fundsStamp = FundsStamp(world);

        if (world.Players.Exchange.Shops.Count == 0)
        {
            _batch = world.ViewBatch.Current;
            _shopVersion = shopVersion;
            _fundsStamp = fundsStamp;
            _all = [];
            return;
        }

        bool stale = shopVersion != _shopVersion || fundsStamp != _fundsStamp;
        if (!stale && world.Settings.Server is not null && world.Tick > _serverTick && world.Tick < _serverTick + ServerRefreshTicks)
        {
            _batch = world.ViewBatch.Current;
            return;
        }

        var fresh = MarketListings.All(world, data);

        for (int i = 0; i < fresh.Length; i++) fresh[i] = MadeBefore(fresh[i]) ?? fresh[i];

        _batch = world.ViewBatch.Current;
        _serverTick = world.Tick;
        _shopVersion = shopVersion;
        _fundsStamp = fundsStamp;
        _all = fresh;
    }

    /// <summary>
    /// Computes an order-independent stamp of shop counter owners' funds so market listings refresh immediately when treasury balances change.
    /// </summary>
    static ulong FundsStamp(World world)
    {
        if (world.Settings.Server is not { HideUnfundedBuyOrders: true }) return 0;

        ulong stamp = 0;
        foreach (var (_, counter) in world.Players.Exchange.Shops)
        {
            var owner = counter.Owner;
            if (!owner.Exists) continue;

            stamp = unchecked(stamp + Rng.Mix(((ulong)(uint)owner.Index << 32) ^ (ulong)owner.Money));
        }

        return stamp;
    }

    /// <summary>
    /// The listing of <see cref="_all"/> that reads as <paramref name="fresh"/> does (null: none).
    /// </summary>
    MarketOutpostListing? MadeBefore(MarketOutpostListing fresh)
    {
        foreach (var made in _all)
        {
            if (Same(made, fresh)) return made;
        }

        return null;
    }

    /// <summary>
    /// Whether two listings read the same: every member equal, the orders one by one (a record compares a list member by reference).
    /// </summary>
    static bool Same(MarketOutpostListing a, MarketOutpostListing b)
    {
        if (a.OwnerFaction != b.OwnerFaction || a.OutpostNumber != b.OutpostNumber || a.Orders.Count != b.Orders.Count) return false;
        if (!a.Orders.SequenceEqual(b.Orders)) return false;

        return (a with { Orders = b.Orders }) == b;
    }

    /// <summary>
    /// Whether <paramref name="last"/> holds the objects of <paramref name="now"/>, in its order.
    /// </summary>
    static bool SameObjects(IReadOnlyList<MarketOutpostListing> last, List<MarketOutpostListing> now)
    {
        if (last.Count != now.Count) return false;

        for (int i = 0; i < now.Count; i++)
        {
            if (!ReferenceEquals(last[i], now[i])) return false;
        }

        return true;
    }
}
