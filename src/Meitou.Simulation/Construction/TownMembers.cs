namespace Meitou.Simulation.Construction;

/// <summary>
/// Every outpost's member buildings, grouped in one pass over the registry for a reassessment that refits all of them. Good while no building is
/// added, removed or given another town; the towns' centres may move (a stray's town is looked up at each <see cref="Of"/>).
/// </summary>
sealed class TownMembers
{
    /// <summary>
    /// The world the buildings are of.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// The buildings of each live outpost they name (<see cref="BuildSite.Town"/>), by town number, with their place in the registry's order.
    /// </summary>
    readonly Dictionary<int, List<(int Order, BuildSite Site)>> _named = [];

    /// <summary>
    /// The buildings that name no live outpost, by owner, with their place in the registry's order.
    /// </summary>
    readonly Dictionary<int, List<(int Order, BuildSite Site)>> _strays = [];

    /// <summary>
    /// The houses an admin added to placed towns (<see cref="BuildSite.TownBuilt"/>).
    /// </summary>
    readonly List<BuildSite> _added = [];

    /// <summary>
    /// Groups the buildings of <paramref name="world"/>.
    /// </summary>
    public TownMembers(World world)
    {
        _world = world;
        var sites = world.Buildings.All;
        for (int i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            if (site.TownBuilt) _added.Add(site);
            bool named = site.Town != 0 && world.Buildings.FindTown(site.Town) is not null;
            var (groups, key) = named ? (_named, site.Town) : (_strays, site.Owner);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];

            group.Add((i, site));
        }
    }

    /// <summary>
    /// The buildings that count toward <paramref name="town"/>'s centre and radius, in the registry's order: its explicit members (sold plots
    /// included), plus dangling-handle sites of the same owner that resolve to it (<see cref="TownLookup.KeyOf"/>); never another faction's townless
    /// site.
    /// </summary>
    public List<BuildSite> Of(PlayerTown town)
    {
        var named = _named.GetValueOrDefault(town.Number) ?? [];
        var strays = (_strays.GetValueOrDefault(town.Owner) ?? [])
            .Where(s => TownLookup.KeyOf(_world, s.Site) == town.Number)
            .ToList();
        if (strays.Count == 0) return named.ConvertAll(s => s.Site);

        return [.. named.Concat(strays).OrderBy(s => s.Order).Select(s => s.Site)];
    }

    /// <summary>
    /// The houses an admin added to placed town <paramref name="site"/> (<see cref="BuildSite.TownSiteIndex"/>): buildings of that
    /// town, in no outpost.
    /// </summary>
    public IEnumerable<BuildSite> AddedTo(int site) => _added.Where(s => s.TownSiteIndex == site);
}
