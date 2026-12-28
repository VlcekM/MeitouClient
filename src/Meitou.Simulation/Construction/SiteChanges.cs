using System.Runtime.InteropServices;

namespace Meitou.Simulation.Construction;

/// <summary>
/// A bounded history of site ids for readers with independent update schedules. Writes are serial, never concurrent with readers.
/// Unlike the snapshot's progress touches, publishing never consumes structural edits.
/// </summary>
internal sealed class SiteJournal
{
    /// <summary>
    /// Readers further behind rebuild. Capacity limits retention of removed ids even if a reader stops running.
    /// </summary>
    internal const int Capacity = 1024;

    /// <summary>
    /// Ids in change order, wrapping at <see cref="Capacity"/>. Allocated only after the first reader.
    /// </summary>
    string[]? _entries;

    /// <summary>
    /// Sequence number of the next edit.
    /// </summary>
    internal long Next { get; private set; }

    /// <summary>
    /// Oldest cursor that can still see all its changes, including across a bulk edit.
    /// </summary>
    long _floor;

    /// <summary>
    /// Captures a site's identity, even when it has just been removed.
    /// </summary>
    internal void Note(string id)
    {
        if (_entries is null) return;

        _entries[Next % Capacity] = id;
        Next++;
    }

    /// <summary>
    /// A bulk change or a public call without a specific site makes every earlier cursor stale.
    /// </summary>
    internal void Invalidate() => _floor = ++Next;

    /// <summary>
    /// Collects the distinct ids affected since the last read and advances the cursor, even when a full scan is needed.
    /// </summary>
    internal bool Read(ref long cursor, HashSet<string> ids)
    {
        _entries ??= new string[Capacity];
        long start = cursor;
        cursor = Next;
        if (start < _floor || Next - start > Capacity) return false;

        for (long i = start; i < Next; i++) ids.Add(_entries[i % Capacity]);
        return true;
    }
}

/// <summary>
/// A serial consumer's view of one journal. A later edit to an existing site must not put it after newly placed buildings.
/// </summary>
internal sealed class SiteChanges
{
    /// <summary>
    /// The journal the cursor belongs to. A new world requires a new baseline.
    /// </summary>
    SiteJournal? _journal;

    /// <summary>
    /// First unread sequence number.
    /// </summary>
    long _cursor;

    /// <summary>
    /// All ids touched since the previous read, including removals and replacements.
    /// </summary>
    readonly HashSet<string> _ids = new(StringComparer.Ordinal);

    /// <summary>
    /// Live sites in creation order, with only the last incarnation of any reused id.
    /// </summary>
    readonly List<BuildSite> _sites = [];

    /// <summary>
    /// Creation orders collected alongside the sites, keeping dictionary lookups out of the sort.
    /// </summary>
    readonly List<long> _orders = [];

    /// <summary>
    /// All affected ids, including those absent from <see cref="Sites"/>.
    /// </summary>
    internal IReadOnlySet<string> Ids => _ids;

    /// <summary>
    /// The current affected sites in registry order.
    /// </summary>
    internal IReadOnlyList<BuildSite> Sites => _sites;

    /// <summary>
    /// Takes all pending edits plus any extra ids the reader must reconsider. False requires a full refresh at this call.
    /// </summary>
    internal bool Read(BuildingRegistry registry, IEnumerable<string>? extra = null)
    {
        _ids.Clear();
        _sites.Clear();
        if (_journal != registry.Journal)
        {
            _journal = registry.Journal;
            _cursor = -1;
        }

        if (!_journal.Read(ref _cursor, _ids)) return false;

        if (extra is not null) _ids.UnionWith(extra);
        CollectSites(registry);
        return true;
    }

    /// <summary>
    /// Scan in order when at least half the registry is affected. Otherwise resolve each id once, sorting only if necessary.
    /// </summary>
    void CollectSites(BuildingRegistry registry)
    {
        if (_ids.Count == 0) return;

        if (_ids.Count >= registry.Count - _ids.Count)
        {
            foreach (var site in registry.All)
            {
                if (_ids.Contains(site.Id)) _sites.Add(site);
            }

            return;
        }

        bool sorted = true;
        _orders.Clear();
        foreach (string id in _ids)
        {
            if (registry.Find(id, out long order) is not { } site) continue;

            if (_orders.Count > 0 && order < _orders[^1]) sorted = false;
            _orders.Add(order);
            _sites.Add(site);
        }

        if (!sorted) CollectionsMarshal.AsSpan(_orders).Sort(CollectionsMarshal.AsSpan(_sites));
    }
}
