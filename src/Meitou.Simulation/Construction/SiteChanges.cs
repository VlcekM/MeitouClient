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
    /// Distinct changes since the previous read.
    /// </summary>
    readonly OrderedSites _changes = new();

    /// <summary>
    /// All affected ids, including those absent from <see cref="Sites"/>.
    /// </summary>
    internal IReadOnlySet<string> Ids => _changes.Ids;

    /// <summary>
    /// The current affected sites in registry order after <see cref="Read"/>, empty after <see cref="ReadIds"/>.
    /// </summary>
    internal IReadOnlyList<BuildSite> Sites => _changes.Sites;

    /// <summary>
    /// Takes all pending edits plus any extra ids the reader must reconsider. False requires a full refresh at this call.
    /// </summary>
    internal bool Read(BuildingRegistry registry, IEnumerable<string>? extra = null)
    {
        if (!ReadIds(registry)) return false;

        if (extra is not null) _changes.Ids.UnionWith(extra);
        _changes.Collect(registry);
        return true;
    }

    /// <summary>
    /// Advances the journal without resolving or sorting sites. False requires a full refresh at this call.
    /// </summary>
    internal bool ReadIds(BuildingRegistry registry)
    {
        _changes.Clear();
        if (_journal != registry.Journal)
        {
            _journal = registry.Journal;
            _cursor = -1;
        }

        return _journal.Read(ref _cursor, _changes.Ids);
    }
}

/// <summary>
/// Resolves a set of site ids in building creation order, keeping only the current incarnation of a reused id.
/// </summary>
internal sealed class OrderedSites
{
    /// <summary>
    /// Creation orders collected alongside the sites, keeping dictionary lookups out of the sort.
    /// </summary>
    readonly List<long> _orders = [];

    /// <summary>
    /// Ids to resolve, including any removed since they were recorded.
    /// </summary>
    internal HashSet<string> Ids { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The live sites after <see cref="Collect"/>.
    /// </summary>
    internal List<BuildSite> Sites { get; } = [];

    /// <summary>
    /// Starts another selection.
    /// </summary>
    internal void Clear()
    {
        Ids.Clear();
        Sites.Clear();
    }

    /// <summary>
    /// Scan in order when at least half the registry is affected. Otherwise resolve each id once, sorting only if necessary.
    /// </summary>
    internal void Collect(BuildingRegistry registry)
    {
        if (Ids.Count == 0) return;

        if (Ids.Count >= registry.Count - Ids.Count)
        {
            foreach (var site in registry.All)
            {
                if (Ids.Contains(site.Id)) Sites.Add(site);
            }

            return;
        }

        bool sorted = true;
        _orders.Clear();
        foreach (string id in Ids)
        {
            if (registry.Find(id, out long order) is not { } site) continue;

            if (_orders.Count > 0 && order < _orders[^1]) sorted = false;
            _orders.Add(order);
            Sites.Add(site);
        }

        if (!sorted) CollectionsMarshal.AsSpan(_orders).Sort(CollectionsMarshal.AsSpan(Sites));
    }
}
