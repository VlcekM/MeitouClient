using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// The crafting stations each human faction's Craft tab lists (<see cref="ProductionSystem.CraftStationsView(World, PlayerFaction)"/>). The
/// standing stations are found once for a batch of faction views (<see cref="Publishing.FactionViewBatch"/>; on every call outside one), whoever
/// may list them, and each faction's list is picked out of them in the machines' order; the list last handed to a faction is handed out again
/// while it is the same. A site's owner, name and public-use mark have no change count, so the stations are found again for each batch.
/// </summary>
/// <param name="standing">The site of a crafting machine's station while it stands, else null.</param>
/// <param name="friendly">Whether a building of an owner is the faction's or an ally's.</param>
/// <param name="nameOf">The name a station of a site shows.</param>
sealed class CraftStationViews(Func<World, Machine, BuildSite?> standing, Func<World, PlayerFaction, int, bool> friendly,
    Func<BuildSite, string> nameOf)
{
    /// <summary>
    /// The batch <see cref="_stations"/> was found in (0: outside any, so found again at the next call).
    /// </summary>
    long _batch;

    /// <summary>
    /// The standing crafting stations, in the machines' order: each machine and its site.
    /// </summary>
    readonly List<(Machine Machine, BuildSite Site)> _stations = [];

    /// <summary>
    /// The view of each station of <see cref="_stations"/>, by place (null: no faction listed it yet, so its name was not asked).
    /// </summary>
    readonly List<CraftStationView?> _views = [];

    /// <summary>
    /// Per-thread scratch list of stations picked for the faction being asked for, safe across parallel faction captures.
    /// </summary>
    [ThreadStatic]
    static List<CraftStationView>? s_picked;

    /// <summary>
    /// The list last handed to each human faction, by <see cref="PlayerFaction.Ordinal"/>.
    /// </summary>
    readonly List<IReadOnlyList<CraftStationView>> _lists = [];

    /// <summary>
    /// Prepares shared batch data (<see cref="_stations"/>, <see cref="_views"/>, and <see cref="_lists"/> capacity) on the tick thread before
    /// parallel <see cref="Of"/> calls run across distinct factions.
    /// </summary>
    public void PrepareBatch(World world, int maxOrdinal)
    {
        Find(world);
        for (int i = 0; i < _stations.Count; i++) _ = ViewOf(i);
        while (_lists.Count <= maxOrdinal) _lists.Add([]);
    }

    /// <summary>
    /// The stations <paramref name="faction"/> lists: its own, its allies' and those marked for public use (<see cref="BuildSite.PublicUse"/>).
    /// </summary>
    public IReadOnlyList<CraftStationView> Of(World world, PlayerFaction faction)
    {
        Find(world);
        var picked = s_picked ??= [];
        picked.Clear();

        for (int i = 0; i < _stations.Count; i++)
        {
            var site = _stations[i].Site;
            if (world.Players.MayUseSite(faction.Index, site) || friendly(world, faction, site.Owner)) picked.Add(ViewOf(i));
        }

        while (_lists.Count <= faction.Ordinal) _lists.Add([]);
        if (picked.SequenceEqual(_lists[faction.Ordinal])) return _lists[faction.Ordinal];

        return _lists[faction.Ordinal] = picked.ToArray();
    }

    /// <summary>
    /// Finds the standing stations again unless the open batch found them already.
    /// </summary>
    void Find(World world)
    {
        if (world.ViewBatch.Holds(_batch)) return;

        _batch = world.ViewBatch.Current;
        _stations.Clear();
        _views.Clear();

        foreach (var m in world.Machines.CraftStations)
        {
            if (standing(world, m) is not { } site) continue;

            _stations.Add((m, site));
            _views.Add(null);
        }
    }

    /// <summary>
    /// The view of the station in place <paramref name="i"/> of <see cref="_stations"/>, made at the first faction that lists it.
    /// </summary>
    CraftStationView ViewOf(int i)
    {
        if (_views[i] is { } made) return made;

        var (machine, site) = _stations[i];
        var view = new CraftStationView(machine.Site, nameOf(site)) { Town = site.Town };
        _views[i] = view;
        return view;
    }
}
