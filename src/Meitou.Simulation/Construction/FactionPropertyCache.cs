using System.Collections.Concurrent;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Caches each human faction's <see cref="WorldSnapshot.FactionProperties"/> across sends so unchanged factions reuse their previous list reference
/// without rebuilding or re-encoding (<see cref="FactionProperties.ForFaction"/>). Shared inputs are stamped once per
/// <see cref="Publishing.FactionViewBatch"/> on the tick thread, then parallel faction workers read their own cache slot.
/// </summary>
internal sealed class FactionPropertyCache
{
    /// <summary>
    /// Global revisions and rules that can change any faction's property list; per-owner building mutations and outpost power are tracked per faction
    /// so unrelated construction or wind ticks never invalidate other factions.
    /// </summary>
    readonly record struct PropertyStamp(
        long TownsRevision,
        long FixtureOwners,
        long FixtureNames,
        long FixtureAccess,
        long HouseMarket,
        long Leases,
        long Reclaims,
        long InnRentals,
        long Accounts,
        int AccountDay,
        int FactionCount,
        long DissolvedRevision,
        float NoticeHours,
        float BuybackPercent,
        bool RealDayBilling,
        bool IsServer);

    /// <summary>
    /// One faction's cached property list and the inputs it was built against.
    /// </summary>
    sealed record Cached(
        PropertyStamp Stamp,
        long OwnerBuildingsRevision,
        string[] OwnedKeys,
        OutpostSnapshot[]? OwnOutposts,
        double GameHours,
        long ServerTick,
        bool HasOutpost,
        bool HasTimers,
        IReadOnlyList<FactionPropertyEntry> Entries);

    /// <summary>
    /// Dedicated-server minimum tick interval between refreshes of live lease/reclaim countdown hours when no structural change occurred (~1 s).
    /// </summary>
    const int ServerTimerRefreshTicks = 15;

    /// <summary>
    /// Batch id (<see cref="Publishing.FactionViewBatch.Current"/>) for which <see cref="_batchStamp"/> and <see cref="_batchOutposts"/> are valid.
    /// </summary>
    long _batch;

    /// <summary>
    /// Global stamp captured for the open batch.
    /// </summary>
    PropertyStamp _batchStamp;

    /// <summary>
    /// Shared <see cref="ProductionSystem.OutpostView"/> reference captured for the open batch (null when no production system exists).
    /// </summary>
    IReadOnlyList<OutpostSnapshot>? _batchOutposts;

    /// <summary>
    /// Outpost snapshots grouped by owner faction for the open batch so each faction checks only its own outposts.
    /// </summary>
    readonly Dictionary<int, List<OutpostSnapshot>> _batchOutpostsByOwner = [];

    /// <summary>
    /// Cached property lists by faction index (thread-safe across distinct factions during parallel capture).
    /// </summary>
    readonly ConcurrentDictionary<int, Cached> _entries = [];

    /// <summary>
    /// Captures the shared property stamp and outpost index once on the tick thread before parallel per-faction capture runs.
    /// </summary>
    public void PrepareBatch(World world)
    {
        if (world.ViewBatch.Holds(_batch)) return;

        if (world.Buildings.PublishedVersion != world.Buildings.Version) _ = world.Buildings.Published(world);
        _batchStamp = StampOf(world);
        _batchOutposts = world.SystemOf<ProductionSystem>()?.OutpostView(world);
        IndexOutposts(_batchOutposts);
        _batch = world.ViewBatch.Current;
    }

    /// <summary>
    /// Returns <paramref name="faction"/>'s property list, reusing the previous list reference while its inputs or resulting entries are unchanged.
    /// </summary>
    public IReadOnlyList<FactionPropertyEntry> For(World world, PopulationData? data, int faction)
    {
        if (faction < 0) return [];

        bool inBatch = world.ViewBatch.Current != 0 && world.ViewBatch.Holds(_batch);
        if (!inBatch && world.Buildings.PublishedVersion != world.Buildings.Version) _ = world.Buildings.Published(world);

        var stamp = inBatch ? _batchStamp : StampOf(world);
        var outposts = inBatch ? _batchOutposts : world.SystemOf<ProductionSystem>()?.OutpostView(world);
        IReadOnlyList<OutpostSnapshot>? ownOutposts = inBatch
            ? (_batchOutpostsByOwner.TryGetValue(faction, out var grouped) ? grouped : null)
            : null;
        long ownerRev = world.Buildings.OwnerPropertyRevision(faction);

        // Registering a saved town house can change the faction's keys without transferring ownership.
        var ownedKeys = world.Fixtures.OwnedPropertyKeys(faction);
        if (_entries.TryGetValue(faction, out var cached) && ReferenceEquals(cached.OwnedKeys, ownedKeys)
            && IsValid(world, cached, stamp, ownerRev, inBatch, ownOutposts, outposts, faction))
            return cached.Entries;

        var fresh = FactionProperties.BuildForFaction(world, data, faction, outposts);
        var kept = cached is not null && SameEntries(cached.Entries, fresh) ? cached.Entries : fresh;
        bool hasOutpost = false;
        bool hasTimers = false;
        for (int i = 0; i < kept.Count; i++)
        {
            var entry = kept[i];
            if (entry.Kind == FactionPropertyKind.Outpost) hasOutpost = true;
            if (entry.Role is FactionPropertyRole.Rented or FactionPropertyRole.RentedOut || entry.ReclaimHoursLeft >= 0) hasTimers = true;
        }

        OutpostSnapshot[]? ownCopy = hasOutpost ? CopyOwnOutposts(inBatch, ownOutposts, outposts, faction) : null;
        _entries[faction] = new Cached(stamp, ownerRev, ownedKeys, ownCopy, world.GameHours, world.Tick, hasOutpost, hasTimers, kept);

        return kept;
    }

    /// <summary>
    /// Indexes <paramref name="outposts"/> by owner faction once per batch.
    /// </summary>
    void IndexOutposts(IReadOnlyList<OutpostSnapshot>? outposts)
    {
        foreach (var list in _batchOutpostsByOwner.Values) list.Clear();
        if (outposts is null) return;

        for (int i = 0; i < outposts.Count; i++)
        {
            var snap = outposts[i];
            if (snap.Owner < 0) continue;

            if (!_batchOutpostsByOwner.TryGetValue(snap.Owner, out var list)) _batchOutpostsByOwner[snap.Owner] = list = [];
            list.Add(snap);
        }
    }

    /// <summary>
    /// Whether <paramref name="cached"/> still holds for the current <paramref name="stamp"/>, <paramref name="ownerRev"/>, own outposts and clock.
    /// </summary>
    static bool IsValid(World world, Cached cached, PropertyStamp stamp, long ownerRev, bool inBatch,
        IReadOnlyList<OutpostSnapshot>? ownOutposts, IReadOnlyList<OutpostSnapshot>? allOutposts, int faction)
    {
        if (cached.OwnerBuildingsRevision != ownerRev || cached.Stamp != stamp) return false;
        if (cached.HasOutpost && !SameOwnOutposts(cached.OwnOutposts, inBatch, ownOutposts, allOutposts, faction)) return false;
        if (!cached.HasTimers) return true;

        if (world.Settings.Server is not null)
            return world.Tick >= cached.ServerTick && world.Tick < cached.ServerTick + ServerTimerRefreshTicks;

        return cached.GameHours == world.GameHours;
    }

    /// <summary>
    /// Whether <paramref name="faction"/>'s outpost snapshots match <paramref name="cached"/> in order.
    /// </summary>
    static bool SameOwnOutposts(OutpostSnapshot[]? cached, bool inBatch, IReadOnlyList<OutpostSnapshot>? ownOutposts,
        IReadOnlyList<OutpostSnapshot>? allOutposts, int faction)
    {
        if (inBatch)
        {
            int count = ownOutposts?.Count ?? 0;
            if ((cached?.Length ?? 0) != count) return false;

            for (int i = 0; i < count; i++)
                if (cached![i] != ownOutposts![i]) return false;

            return true;
        }

        int matched = 0;
        if (allOutposts is not null)
        {
            for (int i = 0; i < allOutposts.Count; i++)
            {
                if (allOutposts[i].Owner != faction) continue;
                if (cached is null || matched >= cached.Length || cached[matched] != allOutposts[i]) return false;
                matched++;
            }
        }

        return matched == (cached?.Length ?? 0);
    }

    /// <summary>
    /// Snapshots <paramref name="faction"/>'s outpost entries for subsequent equality checks.
    /// </summary>
    static OutpostSnapshot[]? CopyOwnOutposts(bool inBatch, IReadOnlyList<OutpostSnapshot>? ownOutposts,
        IReadOnlyList<OutpostSnapshot>? allOutposts, int faction)
    {
        if (inBatch) return ownOutposts is { Count: > 0 } ? [.. ownOutposts] : null;
        if (allOutposts is null) return null;

        List<OutpostSnapshot>? found = null;
        for (int i = 0; i < allOutposts.Count; i++)
            if (allOutposts[i].Owner == faction) (found ??= []).Add(allOutposts[i]);

        return found is null ? null : [.. found];
    }

    /// <summary>
    /// Captures the global property stamp for <paramref name="world"/>.
    /// </summary>
    static PropertyStamp StampOf(World world) => new(
        world.Buildings.TownsRevision,
        world.Fixtures.OwnersRevision,
        world.Fixtures.CustomNamesRevision,
        world.Fixtures.AccessRevision,
        world.HouseMarket.Revision,
        world.Players.Leases.Revision,
        world.Players.Reclaims.Revision,
        world.Players.InnRentals.Revision,
        world.Players.Upkeep.Accounts.Revision,
        PropertyUpkeep.CurrentDay(world),
        world.Players.Factions.Count,
        world.Players.DissolvedRevision,
        world.ReclaimNoticeHours,
        world.Settings.Server?.TownHouseBuybackPercent ?? 0f,
        world.Settings.Server?.RealDayBilling == true,
        world.Settings.Server is not null);

    /// <summary>
    /// Whether two property lists hold equal entries in the same order.
    /// </summary>
    static bool SameEntries(IReadOnlyList<FactionPropertyEntry> a, IReadOnlyList<FactionPropertyEntry> b)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }

        return true;
    }
}
