using System.Collections;

namespace Meitou.Simulation.Population;

/// <summary>
/// The wild sites filing each squad. A platoon leaving the world usually has no such site. Keep the site numbers in the same order as the
/// loaded-site walk so that even a squad filed at several sites still belongs to the first loaded nest.
/// </summary>
internal sealed class WildSquadSites
{
    /// <summary>
    /// Wild site indices by squad id, with one entry per site.
    /// </summary>
    readonly Dictionary<int, List<int>> _sites = [];

    /// <summary>
    /// The sites filing this squad, in site order. Removing a squad from a site updates this list in place.
    /// </summary>
    internal IReadOnlyList<int> Of(int squad) => _sites.TryGetValue(squad, out var sites) ? sites : [];

    /// <summary>
    /// Records a squad's arrival, retaining its earlier filing if the same site adds it twice.
    /// </summary>
    internal void File(int squad, int site)
    {
        if (!_sites.TryGetValue(squad, out var sites)) _sites.Add(squad, sites = []);

        int at = sites.BinarySearch(site);
        if (at < 0) sites.Insert(~at, site);
    }

    /// <summary>
    /// The squad no longer belongs to the site.
    /// </summary>
    internal void Unfile(int squad, int site)
    {
        if (!_sites.TryGetValue(squad, out var sites)) return;

        sites.Remove(site);
        if (sites.Count == 0) _sites.Remove(squad);
    }
}

/// <summary>
/// A site's squads in arrival order. Only wild sites file their members in the reverse index. Temporary lists used during unload and town
/// squads are independent even when they contain the same id.
/// </summary>
internal sealed class SiteSquads(WildSquadSites? sites, int site) : IReadOnlyList<int>
{
    /// <summary>
    /// The local membership in simulation order.
    /// </summary>
    readonly List<int> _ids = [];

    /// <summary>
    /// The current number of squads.
    /// </summary>
    public int Count => _ids.Count;

    /// <summary>
    /// The id at the given position.
    /// </summary>
    public int this[int index] => _ids[index];

    /// <summary>
    /// Walks the squads without allocating an enumerator.
    /// </summary>
    public List<int>.Enumerator GetEnumerator() => _ids.GetEnumerator();

    /// <summary>
    /// Walks the squads for callers holding the public read-only view.
    /// </summary>
    IEnumerator<int> IEnumerable<int>.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Walks the squads through the non-generic interface.
    /// </summary>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Takes a stable copy for a pass that may change the site.
    /// </summary>
    internal int[] ToArray() => _ids.ToArray();

    /// <summary>
    /// Whether a squad is filed here.
    /// </summary>
    public bool Contains(int id) => _ids.Contains(id);

    /// <summary>
    /// Whether any resident squad matches the predicate.
    /// </summary>
    internal bool Exists(Predicate<int> matches) => _ids.Exists(matches);

    /// <summary>
    /// Records one arrival, including on a transfer between sectors.
    /// </summary>
    internal void Add(int id)
    {
        _ids.Add(id);
        sites?.File(id, site);
    }

    /// <summary>
    /// Removes the earliest occurrence just as the old list walk did.
    /// </summary>
    internal void Remove(int id)
    {
        int at = _ids.IndexOf(id);
        if (at >= 0) RemoveAt(at);
    }

    /// <summary>
    /// Unfiles the squad on its last departure.
    /// </summary>
    internal void RemoveAt(int at)
    {
        int id = _ids[at];
        _ids.RemoveAt(at);

        if (sites is not null && !_ids.Contains(id)) sites.Unfile(id, site);
    }

    /// <summary>
    /// Drops the whole membership when the site resets.
    /// </summary>
    internal void Clear()
    {
        if (sites is not null)
        {
            foreach (int id in _ids) sites.Unfile(id, site);
        }

        _ids.Clear();
    }
}