using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Population;

/// <summary>
/// Live outpost figures shared by campaign queries and the town panel. The panel still decides when to publish each town.
/// </summary>
sealed class OutpostLevels
{
    /// <summary>
    /// Readers share one journal cursor, including during parallel campaign queries.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Edits since the previous lookup, independent of building snapshot publication.
    /// </summary>
    readonly SiteChanges _changes = new();

    /// <summary>
    /// The world, building layout and record definitions last consulted.
    /// </summary>
    (long Epoch, long Layout, int Data) _stamp;

    /// <summary>
    /// Counts use the querying faction as well as the town, since a town can change hands.
    /// </summary>
    readonly Dictionary<(int Owner, int Town), TownLevelCounts> _counts = [];

    /// <summary>
    /// A removed or reassigned building still invalidates its former town.
    /// </summary>
    readonly Dictionary<string, (int Owner, int Town)> _members = new(StringComparer.Ordinal);

    /// <summary>
    /// The ancestors consulted even for excluded buildings. A new or moved parent may bring furniture into a cached town.
    /// </summary>
    readonly HashSet<string> _hosts = new(StringComparer.Ordinal);

    /// <summary>
    /// Counts only the first time this town is queried after a relevant edit.
    /// </summary>
    internal TownLevelCounts Count(World world, int number, int owner, TownLevels levels, int version)
    {
        lock (_gate)
        {
            Refresh(world, version);
            var key = (owner, number);
            if (_counts.TryGetValue(key, out var counts)) return counts;

            counts = levels.Count(RecordsIn(world.Buildings, number, owner));
            _counts.Add(key, counts);
            return counts;
        }
    }

    /// <summary>
    /// Discard both ends of a transfer. Changes to a container can affect several factions, so rebuild on demand after those or a journal gap.
    /// </summary>
    void Refresh(World world, int version)
    {
        var buildings = world.Buildings;
        var stamp = (world.Epoch, buildings.LayoutRevision, version);
        if (_stamp == stamp) return;

        bool incremental = _changes.ReadIds(buildings) && _stamp.Epoch == world.Epoch && _stamp.Data == version;
        _stamp = stamp;

        // Bound retired town keys and missing parent ids even when buildings are repeatedly moved or removed.
        if (!incremental || _counts.Count > buildings.Towns.Count || _hosts.Count > buildings.Count || _hosts.Overlaps(_changes.Ids))
        {
            _counts.Clear();
            _members.Clear();
            _hosts.Clear();
            return;
        }

        foreach (var id in _changes.Ids)
        {
            if (_members.Remove(id, out var former)) _counts.Remove(former);
            if (buildings.Find(id) is not { } site) continue;

            _counts.Remove((site.Owner, TownLookup.MemberKey(buildings, site, _hosts)));
        }
    }

    /// <summary>
    /// Walk the owner's sites in registry order and remember the ones contributing to this count.
    /// </summary>
    IEnumerable<string> RecordsIn(BuildingRegistry buildings, int number, int owner)
    {
        foreach (var site in buildings.OwnedBy(owner))
        {
            if (TownLookup.MemberKey(buildings, site, _hosts) != number) continue;

            _members[site.Id] = (owner, number);
            yield return site.Record;
        }
    }
}
