using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// The town panel's level-data towns where the player owns a building (<see cref="ProductionSystem.OwnedTownsView"/>; the original's panel takes a
/// town flagged at a purchase, docs/game/ui-screens.md "Town panel"): the matching sites kept while the owned set and the population data are the
/// same, their unframed power once a tick, and the last published list handed out again while every entry is the same.
/// </summary>
sealed class OwnedTownViews
{
    /// <summary>
    /// The sites holding an owned building, with the population data, its towns' version and the owned set they were found for (a new set when
    /// ownership changes).
    /// </summary>
    (PopulationData Data, int Version, IReadOnlySet<string> Owned, List<TownSite> Sites)? _sites;

    /// <summary>
    /// Per site index, the power totals of a town with no frame of its own and the tick they were made, so a paused publish does not walk its
    /// buildings again.
    /// </summary>
    readonly Dictionary<int, (long Tick, TownPower Power)> _unframed = [];

    /// <summary>
    /// The ticks a server keeps an unframed total: a town's buildings are walked for each, and only wear and daylight move it.
    /// </summary>
    const int ServerUnframedTicks = 16;

    /// <summary>
    /// The list last handed out; never changed once published (the interface reads it on its own thread).
    /// </summary>
    OutpostSnapshot[] _published = [];

    /// <summary>
    /// The towns of <paramref name="data"/> holding a building of <paramref name="owned"/>, numbered <c>-(site.Index + 1)</c> (the grid key), with
    /// their frame's totals from <paramref name="framed"/>, else <see cref="ProductionSystem.UnframedPower"/>. Copy only on the first change.
    /// </summary>
    public IReadOnlyList<OutpostSnapshot> Of(World world, PopulationData data, IReadOnlySet<string> owned, Dictionary<int, TownPower> framed,
        ProductionSystem production)
    {
        var sites = SitesOf(data, owned);
        if (sites.Count == 0) return [];

        var next = _published.Length == sites.Count ? _published : new OutpostSnapshot[sites.Count];
        for (int i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            int grid = -(site.Index + 1);
            var power = framed.TryGetValue(grid, out var frame) ? frame : UnframedPower(world, site.Index, production);
            int owner = data.FactionIndex(site.Town.Faction ?? "");
            string name = site.Town.ShownName();
            if (next[i] is { } held && held.Number == grid && held.Name == name && held.Position.Equals(site.Position)
                && held.Radius.Equals(site.Radius) && held.Owner == owner && held.Public == site.Town.IsPublic && held.Power == power)
                continue;

            if (ReferenceEquals(next, _published)) next = (OutpostSnapshot[])_published.Clone();

            next[i] = new OutpostSnapshot(grid, name, site.Position, site.Radius, owner, site.Town.IsPublic, power);
        }

        return _published = next;
    }

    /// <summary>
    /// Makes the totals <see cref="Of"/> asks for this tick, so that a call of it on a worker only reads them.
    /// <see cref="ProductionSystem.UnframedPower"/> writes shared caches of the save's layout objects, the rotors and the town-less buildings' grids.
    /// </summary>
    public void Prepare(World world, PopulationData data, IReadOnlySet<string> owned, Dictionary<int, TownPower> framed,
        ProductionSystem production)
    {
        foreach (var site in SitesOf(data, owned))
        {
            if (!framed.ContainsKey(-(site.Index + 1))) _ = UnframedPower(world, site.Index, production);
        }
    }

    /// <summary>
    /// The sites with a radius holding a building of <paramref name="owned"/>, found again when the data or the set changed.
    /// </summary>
    List<TownSite> SitesOf(PopulationData data, IReadOnlySet<string> owned)
    {
        if (_sites is { } cached && ReferenceEquals(cached.Data, data) && cached.Version == data.SitesVersion && ReferenceEquals(cached.Owned, owned))
            return cached.Sites;

        var matched = new List<TownSite>();
        foreach (var site in data.Sites)
        {
            if (site.Radius > 0 && HasOwnedBuilding(site, owned)) matched.Add(site);
        }

        _sites = (data, data.SitesVersion, owned, matched);
        _unframed.Clear();
        return matched;
    }

    /// <summary>
    /// Whether a building of <paramref name="site"/> is in <paramref name="owned"/>.
    /// </summary>
    static bool HasOwnedBuilding(TownSite site, IReadOnlySet<string> owned)
    {
        foreach (var b in site.Buildings)
        {
            if (owned.Contains(b.Key)) return true;
        }

        return false;
    }

    /// <summary>
    /// The unframed totals of site <paramref name="index"/>, made by <paramref name="production"/> once a tick, on a server once in
    /// <see cref="ServerUnframedTicks"/>, each site on a tick of its own.
    /// </summary>
    TownPower UnframedPower(World world, int index, ProductionSystem production)
    {
        if (_unframed.TryGetValue(index, out var kept) && (kept.Tick == world.Tick || KeepsUnframed(world, index, kept.Tick))) return kept.Power;

        var power = production.UnframedPower(world, index);
        _unframed[index] = (world.Tick, power);
        return power;
    }

    /// <summary>
    /// Whether a server still shows the unframed totals site <paramref name="index"/> had at <paramref name="tick"/>.
    /// </summary>
    static bool KeepsUnframed(World world, int index, long tick) =>
        world.Settings.Server is not null && !world.RepeatedPublish && tick <= world.Tick
        && (tick + index) / ServerUnframedTicks == (world.Tick + index) / ServerUnframedTicks;
}
