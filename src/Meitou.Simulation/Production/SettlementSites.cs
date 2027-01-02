using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// Layout dependencies of one reader of machines by town. A new outpost elsewhere need not invalidate every storage and job assignment.
/// </summary>
sealed class SettlementSites
{
    /// <summary>
    /// Machines and their host buildings, including unresolved ids whose next registration could change the group.
    /// </summary>
    readonly HashSet<string> _sites = new(StringComparer.Ordinal);

    /// <summary>
    /// Each reader consumes the building journal independently.
    /// </summary>
    readonly SiteChanges _changes = new();

    /// <summary>
    /// The indexed world, relevant machine set, non-building sources and site layout.
    /// </summary>
    (long Epoch, long Machines, long Sources, long Layout) _stamp;

    /// <summary>
    /// Workers may read a prepared layout but cannot consume edits.
    /// </summary>
    internal bool Current(World world, long machines, long sources = 0) =>
        _stamp == (world.Epoch, machines, sources, world.Buildings.LayoutRevision);

    /// <summary>
    /// Check at the start of a serial read. A bulk edit, lost journal range or changed source set requires a full index.
    /// </summary>
    internal bool NeedsIndex(World world, long machines, long sources = 0)
    {
        if (Current(world, machines, sources)) return false;

        var buildings = world.Buildings;
        bool incremental = _changes.ReadIds(buildings);
        bool reset = !incremental || _stamp.Epoch != world.Epoch || _stamp.Machines != machines || _stamp.Sources != sources;
        _stamp = (world.Epoch, machines, sources, buildings.LayoutRevision);
        return reset || _sites.Overlaps(_changes.Ids);
    }

    /// <summary>
    /// Start recording a replacement index, including one requested by a changed set of craft bills.
    /// </summary>
    internal void Clear() => _sites.Clear();

    /// <summary>
    /// Include every machine that could join the group, even when it currently contributes nothing.
    /// </summary>
    internal void Watch(BuildingRegistry buildings, Machine machine, BuildSite? site)
    {
        _sites.Add(machine.Site);
        if (site is null) return;

        if (site.Id != machine.Site) _sites.Add(site.Id);
        if (site.Container is not null) buildings.TownRoot(site, _sites);
    }
}
