using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// The town panel's outposts (<see cref="ProductionSystem.OutpostView"/>): the last published list is handed out again while every entry is the
/// same, so the host's foliage towns, keyed on the list's reference, are not laid out again every frame.
/// </summary>
sealed class OutpostViews
{
    /// <summary>
    /// The list last handed out; never changed once published (the interface reads it on its own thread). One reference, so a second caller (the
    /// agent channel's town report) only ever sees a whole list.
    /// </summary>
    OutpostSnapshot[] _published = [];

    /// <summary>
    /// Each town's level, twin site and level figures by town number, looked at again as <see cref="UpdateLevels"/> says.
    /// </summary>
    readonly Dictionary<int, (int Level, int Site, TownLevelCounts Counts)> _levels = [];

    /// <summary>
    /// A town's entry in <see cref="_levels"/> without a population system: level 0, no twin site, no level figures.
    /// </summary>
    static readonly (int Level, int Site, TownLevelCounts Counts) NoLevel = (0, -1, default);

    /// <summary>
    /// The building version, player faction, placed town level version and town count <see cref="_levels"/> was built for
    /// (<see cref="BuildingsStamp"/>).
    /// </summary>
    (long BuildingsVersion, int PlayerFaction, int TownLevelVersion, int TownCount) _levelsKey = (-1, int.MinValue, -1, -1);

    /// <summary>
    /// The publishes over which a server looks at every town's buildings again for its level (engine choice), as their version moves nearly every tick.
    /// </summary>
    const int ServerLookTurns = 15;

    /// <summary>
    /// Whose turn it is: the towns at this place in each <see cref="ServerLookTurns"/>.
    /// </summary>
    int _turn;

    /// <summary>
    /// The <see cref="Publishing.FactionViewBatch"/> number the list was last looked at in (0 outside a batch): the factions' workers of that batch
    /// ask for it all at once, so they only read it.
    /// </summary>
    long _batch;

    /// <summary>
    /// The outposts of <paramref name="towns"/> with their grids' totals from <paramref name="power"/> and their levels from
    /// <paramref name="population"/> (0 without one): the last list while nothing in it changed.
    /// </summary>
    public IReadOnlyList<OutpostSnapshot> Of(World world, IReadOnlyList<PlayerTown> towns, Dictionary<int, TownPower> power,
        PopulationSystem? population)
    {
        if (towns.Count == 0) return [];
        if (world.ViewBatch.Holds(_batch)) return _published;

        _batch = world.ViewBatch.Current;
        IReadOnlyList<PlayerTown> active = towns;
        for (int i = 0; i < towns.Count; i++)
        {
            if (!world.Buildings.IsTownHibernated(towns[i].Number)) continue;
            var filtered = new List<PlayerTown>(towns.Count - 1);
            for (int j = 0; j < i; j++) filtered.Add(towns[j]);
            for (int j = i + 1; j < towns.Count; j++)
                if (!world.Buildings.IsTownHibernated(towns[j].Number)) filtered.Add(towns[j]);
            active = filtered;
            break;
        }
        if (active.Count == 0)
        {
            _published = [];
            return [];
        }

        UpdateLevels(world, active, population);
        var published = _published;
        if (Same(world, published, active, power)) return published;

        var fresh = new OutpostSnapshot[active.Count];
        for (int k = 0; k < fresh.Length; k++)
            fresh[k] = SnapshotOf(world, active[k], power);

        _published = fresh;
        return fresh;
    }

    /// <summary>
    /// What <see cref="_levelsKey"/> compares of the buildings: their version, which every site's progress moves; nothing on a server, whose towns
    /// are looked at in turns.
    /// </summary>
    static long BuildingsStamp(World world) => world.Settings.Server is null ? world.Buildings.Version : 0;

    /// <summary>
    /// Works out <see cref="_levels"/> again only when buildings, player faction, placed town levels or the town count changed; on a server also one
    /// town in <see cref="ServerLookTurns"/> at each publish, and all of them when a tick is published again (<see cref="World.RepeatedPublish"/>).
    /// </summary>
    void UpdateLevels(World world, IReadOnlyList<PlayerTown> towns, PopulationSystem? population)
    {
        _turn = (_turn + 1) % ServerLookTurns;

        var key = (BuildingsStamp(world), world.Player.Faction, population?.TownLevelVersion ?? 0, towns.Count);
        if (_levelsKey != key || world.Settings.Server is not null && world.RepeatedPublish)
        {
            _levelsKey = key;
            _levels.Clear();
            CountLevels(world, towns, population, first: 0, step: 1);
        }
        else if (world.Settings.Server is not null)
        {
            CountLevels(world, towns, population, first: _turn, step: ServerLookTurns);
        }
    }

    /// <summary>
    /// Works out <see cref="_levels"/> for one town in <paramref name="step"/>, from place <paramref name="first"/> on.
    /// </summary>
    void CountLevels(World world, IReadOnlyList<PlayerTown> towns, PopulationSystem? population, int first, int step)
    {
        for (int k = first; k < towns.Count; k += step)
            _levels[towns[k].Number] = population is null ? NoLevel : LevelOf(world, towns[k], population);
    }

    /// <summary>
    /// Town <paramref name="t"/>'s level (<see cref="PopulationSystem.TownLevel"/>: an outpost's is its figures', which are counted once here), twin
    /// site and level figures.
    /// </summary>
    static (int Level, int Site, TownLevelCounts Counts) LevelOf(World world, PlayerTown t, PopulationSystem population)
    {
        int site = population.TwinSite(t);
        var counts = population.LevelCountsOf(world, t.Number);

        return (site >= 0 ? population.TownLevel(world, t.Number) : counts.Level, site, counts);
    }

    /// <summary>
    /// The snapshot of town <paramref name="t"/>.
    /// </summary>
    OutpostSnapshot SnapshotOf(World world, PlayerTown t, Dictionary<int, TownPower> power)
    {
        var (level, site, counts) = _levels.GetValueOrDefault(t.Number, NoLevel);
        return new(t.Number, t.Name, t.Position, t.Radius, t.Owner, t.Public, power.GetValueOrDefault(t.Number))
        {
            Twin = t.Twin,
            Level = level,
            Site = site,
            LevelCounts = counts,
            TradeVisibility = t.TradeVisibility,
            AllyBuildAccess = world.Players.BuildAccess(world, t),
        };
    }

    /// <summary>
    /// Whether <paramref name="published"/> holds exactly the snapshots <paramref name="towns"/> would give now.
    /// </summary>
    bool Same(World world, OutpostSnapshot[] published, IReadOnlyList<PlayerTown> towns, Dictionary<int, TownPower> power)
    {
        if (published.Length != towns.Count) return false;

        for (int k = 0; k < published.Length; k++)
            if (!Matches(world, published[k], towns[k], power)) return false;

        return true;
    }

    /// <summary>
    /// Whether snapshot <paramref name="o"/> is the one town <paramref name="t"/> would give now.
    /// </summary>
    bool Matches(World world, OutpostSnapshot o, PlayerTown t, Dictionary<int, TownPower> power) =>
        o.Number == t.Number && o.Name == t.Name && o.Position == t.Position && o.Radius == t.Radius && o.Owner == t.Owner && o.Public == t.Public
        && o.TradeVisibility == t.TradeVisibility && o.AllyBuildAccess == world.Players.BuildAccess(world, t) && o.Twin == t.Twin
        && o.Power == power.GetValueOrDefault(t.Number)
        && (o.Level, o.Site, o.LevelCounts) == _levels.GetValueOrDefault(t.Number, NoLevel);
}
