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
    /// Dedicated-server minimum tick interval between full market listing rescans (0.5 s at 2x).
    /// </summary>
    const int ServerRefreshTicks = 15;

    /// <summary>
    /// Every settlement's listing, whoever may see it, in the published order (<see cref="MarketListings.All"/>).
    /// </summary>
    MarketOutpostListing[] _all = [];

    /// <summary>
    /// The list last handed to each viewer faction, by its index.
    /// </summary>
    readonly Dictionary<int, IReadOnlyList<MarketOutpostListing>> _lists = [];

    /// <summary>
    /// The settlements of the faction being asked for. A scratch list.
    /// </summary>
    readonly List<MarketOutpostListing> _visible = [];

    /// <summary>
    /// The settlements <paramref name="viewer"/> may see, in the published order; the list it was handed last while they are the same.
    /// </summary>
    public IReadOnlyList<MarketOutpostListing> For(World world, PopulationData data, PlayerFaction viewer)
    {
        Group(world, data);
        _visible.Clear();

        foreach (var listing in _all)
        {
            if (MarketListings.CanSee(data, viewer.Index, listing)) _visible.Add(listing);
        }

        if (_visible.Count == 0) return [];
        if (_lists.TryGetValue(viewer.Index, out var last) && SameObjects(last, _visible)) return last;

        return _lists[viewer.Index] = _visible.ToArray();
    }

    /// <summary>
    /// Groups the settlements again unless the open batch grouped them already, keeping the listing made before for each that reads the same.
    /// </summary>
    void Group(World world, PopulationData data)
    {
        if (world.ViewBatch.Holds(_batch)) return;

        if (world.Players.Exchange.Shops.Count == 0)
        {
            _batch = world.ViewBatch.Current;
            _all = [];
            return;
        }

        if (world.Settings.Server is not null && world.Tick > _serverTick && world.Tick < _serverTick + ServerRefreshTicks)
        {
            _batch = world.ViewBatch.Current;
            return;
        }

        var fresh = MarketListings.All(world, data);

        for (int i = 0; i < fresh.Length; i++) fresh[i] = MadeBefore(fresh[i]) ?? fresh[i];

        _batch = world.ViewBatch.Current;
        _serverTick = world.Tick;
        _all = fresh;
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
