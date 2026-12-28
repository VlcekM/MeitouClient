using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// A world's market listings as its factions are shown them (<see cref="MarketListings.ForFaction"/>). The settlements are grouped once for a batch
/// of faction views (<see cref="Publishing.FactionViewBatch"/>; on every call outside one), whoever may see them, and each faction's list is
/// picked out of them. A settlement that reads as it did is the listing made before, and a faction whose settlements are all the ones it was
/// handed last gets that list again. A viewer needs filtering only when listings or diplomatic sides change.
/// </summary>
internal sealed class MarketListingCache
{
    /// <summary>
    /// The batch the settlements were grouped in (0: outside any, so grouped again at the next call).
    /// </summary>
    long _batch;

    /// <summary>
    /// Tick at which the settlements were last grouped on a dedicated server (long.MinValue: never).
    /// </summary>
    long _serverTick = long.MinValue;

    /// <summary>
    /// Exchange version at which the settlements were last grouped.
    /// </summary>
    int _shopVersion = -1;

    /// <summary>
    /// Order-independent stamp of shop owners' funds at which the settlements were last grouped (used when unfunded buy-order filtering is on).
    /// </summary>
    ulong _fundsStamp;

    /// <summary>
    /// Dedicated-server minimum tick interval between full market listing rescans (2 s at 15 TPS).
    /// </summary>
    const int ServerRefreshTicks = 30;

    /// <summary>
    /// The last grouped settlements and each viewer's visible list.
    /// </summary>
    readonly MarketListingViews _views = new();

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
        return _views.For(data, viewer);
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
            _views.Refresh([]);
            return;
        }

        bool stale = shopVersion != _shopVersion || fundsStamp != _fundsStamp;
        if (!stale && world.Settings.Server is not null && world.Tick > _serverTick && world.Tick < _serverTick + ServerRefreshTicks)
        {
            _batch = world.ViewBatch.Current;
            return;
        }

        _views.Refresh(MarketListings.All(world, data));
        _batch = world.ViewBatch.Current;
        _serverTick = world.Tick;
        _shopVersion = shopVersion;
        _fundsStamp = fundsStamp;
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
}
