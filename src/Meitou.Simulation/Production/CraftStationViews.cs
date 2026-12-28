using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// The crafting stations each human faction's Craft tab lists (<see cref="ProductionSystem.CraftStationsView(World, PlayerFaction)"/>). The
/// standing stations are shared across a batch of faction views (<see cref="Publishing.FactionViewBatch"/>). Each faction's list is picked out
/// of them in the machines' order and handed out again while neither the stations nor the faction's allies changed.
/// </summary>
/// <param name="standing">The site of a crafting machine's station while it stands, else null.</param>
/// <param name="production">The source of the faction's allies and their standings.</param>
/// <param name="nameOf">The name a station of a site shows.</param>
sealed class CraftStationViews(Func<World, Machine, BuildSite?> standing, ProductionSystem production, Func<BuildSite, string> nameOf)
{
    #region The stations

    /// <summary>
    /// A standing station: its machine's site id and its site, with all that says who lists it, its town, and under which name.
    /// </summary>
    readonly record struct Station(string Machine, BuildSite Site, string Name, string Record, int Owner, AccessTier Tier, int Tenant, int Town);

    /// <summary>
    /// The batch <see cref="_stations"/> was found in (0: outside any, so found again at the next call).
    /// </summary>
    long _batch;

    /// <summary>
    /// Inputs shared by the registered stations. Site edits include changes of name, use access, owner and town, including a parent's town.
    /// </summary>
    (long World, long Machines, long Buildings, long Edits, long Tenants) _stamp;

    /// <summary>
    /// Unregistered or unresolved sites and town machines whose building can be ruined outside the registry.
    /// </summary>
    readonly List<(Machine Machine, Station? Last)> _other = [];

    /// <summary>
    /// The standing crafting stations, in the machines' order.
    /// </summary>
    readonly List<Station> _stations = [];

    /// <summary>
    /// How many times <see cref="_stations"/> was found other than before.
    /// </summary>
    long _found;

    /// <summary>
    /// The places in <see cref="_stations"/>, ascending, of the stations the same factions list: those of one owner, use access and tenant.
    /// </summary>
    readonly Dictionary<(int Owner, AccessTier Tier, int Tenant), List<int>> _groups = [];

    /// <summary>
    /// The view of each station of <see cref="_stations"/>, by place (null: no faction listed it yet, so its name was not asked).
    /// </summary>
    readonly List<CraftStationView?> _views = [];

    /// <summary>
    /// Whether all views have been made for parallel reads since the last regrouping.
    /// </summary>
    bool _prepared;

    /// <summary>
    /// Prepares what the factions share and room for their lists, for ordinals up to <paramref name="maxOrdinal"/>, on the tick thread before
    /// parallel <see cref="Of"/> calls run across distinct factions.
    /// </summary>
    public void PrepareBatch(World world, int maxOrdinal)
    {
        Find(world);
        if (!_prepared)
        {
            for (int i = 0; i < _stations.Count; i++) _ = ViewOf(i);
            _prepared = true;
        }

        while (_lists.Count <= maxOrdinal) _lists.Add(null);
    }

    /// <summary>
    /// Checks the registered stations together and rechecks the other machines individually before reusing a previous grouping.
    /// </summary>
    void Find(World world)
    {
        if (world.ViewBatch.Holds(_batch)) return;

        _batch = world.ViewBatch.Current;

        // The mods' text sources may answer another name at any time.
        bool dynamicNames = ShownText.Any;
        var buildings = world.Buildings;
        var stamp = (world.Epoch, world.Machines.Revision, buildings.Revision, buildings.SiteEdits, world.Players.InnRentals.TenantRevision);
        if (!dynamicNames && _stamp == stamp && OthersMatch(world)) return;

        _other.Clear();
        int same = dynamicNames ? 0 : _stations.Count;
        int count = 0;
        foreach (var m in world.Machines.CraftStations)
        {
            var current = StationOf(world, m);
            if (ProductionSystem.IsTownWork(m.Site) || production.RegisteredSite(world, m) is null)
                _other.Add((m, current));
            if (current is not { } station) continue;

            if (count >= same || _stations[count] != station)
            {
                CutAt(count);
                same = 0;
                _stations.Add(station);
            }

            count++;
        }

        _stamp = stamp;
        if (count == same && count == _stations.Count) return;

        CutAt(count);
        Regroup();
    }

    /// <summary>
    /// Whether all stations outside the registry's change tracking still match, including those absent on the last pass.
    /// </summary>
    bool OthersMatch(World world)
    {
        foreach (var (machine, last) in _other)
        {
            if (StationOf(world, machine) != last) return false;
        }

        return true;
    }

    /// <summary>
    /// The fields that affect the existence, visibility and presentation of a station.
    /// </summary>
    Station? StationOf(World world, Machine machine)
    {
        if (standing(world, machine) is not { } site) return null;

        return new Station(machine.Site, site, site.Name, site.Record, site.Owner, site.UseAccess,
            world.Players.InnRentals.TenantOfSite(site.Id), TownLookup.MemberKey(world.Buildings, site));
    }

    /// <summary>
    /// Drops the stations from place <paramref name="count"/> on.
    /// </summary>
    void CutAt(int count)
    {
        if (_stations.Count > count) _stations.RemoveRange(count, _stations.Count - count);
    }

    /// <summary>
    /// Groups the stations again after a change and forgets their views.
    /// </summary>
    void Regroup()
    {
        _found++;
        _prepared = false;
        _groups.Clear();
        _views.Clear();
        for (int i = 0; i < _stations.Count; i++)
        {
            var key = (_stations[i].Owner, _stations[i].Tier, _stations[i].Tenant);
            if (!_groups.TryGetValue(key, out var places)) _groups[key] = places = [];

            places.Add(i);
            _views.Add(null);
        }
    }

    /// <summary>
    /// The view of the station in place <paramref name="i"/> of <see cref="_stations"/>, made at the first faction that lists it.
    /// </summary>
    CraftStationView ViewOf(int i)
    {
        if (_views[i] is { } made) return made;

        var station = _stations[i];
        var view = new CraftStationView(station.Machine, nameOf(station.Site)) { Town = station.Town };
        _views[i] = view;
        return view;
    }

    #endregion

    #region The factions' lists

    /// <summary>
    /// The list last handed to a faction, with the <see cref="_found"/> and the <see cref="ProductionSystem.AlliesStamp"/> it was picked at.
    /// </summary>
    sealed record FactionList(long Found, (long, int) Allies, IReadOnlyList<CraftStationView> Stations);

    /// <summary>
    /// The list last handed to each human faction, by <see cref="PlayerFaction.Ordinal"/> (null: none yet).
    /// </summary>
    readonly List<FactionList?> _lists = [];

    /// <summary>
    /// Per-thread scratch lists of the places and views picked for the faction being asked for, safe across parallel faction captures.
    /// </summary>
    [ThreadStatic]
    static (List<int> Places, List<CraftStationView> Views)? s_picked;

    /// <summary>
    /// The stations <paramref name="faction"/> lists: those it may order crafts at (its own, an NPC ally's and another clan's whose access is open to
    /// it, <see cref="ProductionSystem.MayCraftAt(World, PlayerFaction, int, AccessTier, int)"/>).
    /// </summary>
    public IReadOnlyList<CraftStationView> Of(World world, PlayerFaction faction)
    {
        Find(world);
        while (_lists.Count <= faction.Ordinal) _lists.Add(null);

        var allies = production.AlliesStamp(world, faction);
        var last = _lists[faction.Ordinal];
        if (last is not null && last.Found == _found && last.Allies == allies) return last.Stations;

        var picked = Pick(world, faction);
        var stations = last is not null && picked.SequenceEqual(last.Stations) ? last.Stations : picked.ToArray();
        _lists[faction.Ordinal] = new FactionList(_found, allies, stations);
        return stations;
    }

    /// <summary>
    /// The views of the stations <paramref name="faction"/> lists, in the machines' order (a scratch list).
    /// </summary>
    List<CraftStationView> Pick(World world, PlayerFaction faction)
    {
        var (places, views) = s_picked ??= ([], []);
        places.Clear();
        views.Clear();

        foreach (var (group, members) in _groups)
        {
            if (production.MayCraftAt(world, faction, group.Owner, group.Tier, group.Tenant)) places.AddRange(members);
        }

        places.Sort();
        foreach (int place in places) views.Add(ViewOf(place));

        return views;
    }

    #endregion
}
