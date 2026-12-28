using System.Collections.Concurrent;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Reuses published settlements and lists between captures. The tick thread refreshes the listings before workers filter them by faction.
/// </summary>
internal sealed class MarketListingViews
{
    /// <summary>
    /// Every settlement's listing, whoever may see it, in the published order (<see cref="MarketListings.All"/>).
    /// </summary>
    MarketOutpostListing[] _all = [];

    /// <summary>
    /// All factions can share the ordered array itself when every settlement is public.
    /// </summary>
    bool _allPublic = true;

    /// <summary>
    /// Changes whenever the ordered listings differ from the last refresh.
    /// </summary>
    long _revision;

    /// <summary>
    /// Visibility reads the listing itself and the viewer's treaty or coalition with its owner.
    /// </summary>
    sealed record Filtered(long Revision, FactionRelations Relations, int Sides, IReadOnlyList<MarketOutpostListing> Listings);

    /// <summary>
    /// The list last handed to each viewer faction, by its index (thread-safe across distinct factions during parallel capture).
    /// </summary>
    readonly ConcurrentDictionary<int, Filtered> _lists = [];

    /// <summary>
    /// Per-thread scratch list of visible settlements for the faction being asked for.
    /// </summary>
    [ThreadStatic]
    static List<MarketOutpostListing>? s_visible;

    /// <summary>
    /// The published settlements visible to a faction under its current treaties and coalitions.
    /// </summary>
    internal IReadOnlyList<MarketOutpostListing> For(PopulationData data, PlayerFaction viewer)
    {
        if (_allPublic) return _all;

        var relations = data.Relations;
        if (_lists.TryGetValue(viewer.Index, out var last) && last.Revision == _revision
            && ReferenceEquals(last.Relations, relations) && last.Sides == relations.SidesRevision) return last.Listings;

        var visible = s_visible ??= [];
        visible.Clear();

        foreach (var listing in _all)
        {
            if (MarketListings.CanSee(data, viewer.Index, listing)) visible.Add(listing);
        }

        var listings = last is not null && SameObjects(last.Listings, visible) ? last.Listings : visible.ToArray();
        _lists[viewer.Index] = new Filtered(_revision, relations, relations.SidesRevision, listings);

        return listings;
    }

    /// <summary>
    /// Reuses existing listings by position while they match, then by the grouping key of <see cref="MarketListings.All"/> if the order changes.
    /// </summary>
    internal void Refresh(MarketOutpostListing[] fresh)
    {
        Dictionary<(int, int, string), MarketOutpostListing>? previous = null;
        bool changed = fresh.Length != _all.Length;
        for (int i = 0; i < fresh.Length; i++)
        {
            if (i < _all.Length && Same(_all[i], fresh[i]))
            {
                fresh[i] = _all[i];
                continue;
            }

            changed = true;
            if (_all.Length == 0) continue;

            previous ??= _all.ToDictionary(Key);
            if (previous.TryGetValue(Key(fresh[i]), out var made) && Same(made, fresh[i])) fresh[i] = made;
        }

        if (!changed) return;

        _all = fresh;
        _allPublic = Array.TrueForAll(fresh, static listing => listing.Visibility == OutpostTradeVisibility.Everyone);
        if (_allPublic && !_lists.IsEmpty) _lists.Clear();

        _revision++;

        static (int, int, string) Key(MarketOutpostListing listing) => (listing.OwnerFaction, listing.OutpostNumber, listing.OutpostName);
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
