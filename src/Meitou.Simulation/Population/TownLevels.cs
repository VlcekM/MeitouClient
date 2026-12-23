using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Save;
using Meitou.Data.World;

namespace Meitou.Simulation.Population;

/// <summary>
/// Player town levels (Town +0x388, the save's <c>plevel</c>; docs/game/factions-squads-towns.md "Campaigns"): the original's formula
/// (<c>FUN_14048c200</c>), and the levels of the placed towns of the player's faction, which change only when the original recalculates them (at
/// the close of build mode) and are saved with the town's state. A player outpost's level is worked out live
/// (<see cref="PopulationSystem.TownLevel"/>).
/// </summary>
sealed class TownLevels(PopulationData data)
{
    #region Formula

    /// <summary>
    /// The building function key (<c>BuildingFunction</c>) of a research bench.
    /// </summary>
    const int ResearchFunction = 3;

    /// <summary>
    /// The key of a turret.
    /// </summary>
    const int TurretFunction = 12;

    /// <summary>
    /// The key of a wall (WallBuilding).
    /// </summary>
    const int WallFunction = 20;

    /// <summary>
    /// The key of a gate (GatewayBuilding).
    /// </summary>
    const int GateFunction = 21;

    /// <summary>
    /// What one building adds to the figures of <see cref="Count"/>: its function key, whether it counts as a house and its research
    /// <c>tech level</c> (0 for another function), as the data stood at <paramref name="Version"/> (<see cref="GameDatabase.Version"/>).
    /// </summary>
    readonly record struct Part(int Version, int Function, bool House, int Research);

    /// <summary>
    /// Each building record's part by record id: the outposts' figures are counted again at every change of any building.
    /// </summary>
    readonly ConcurrentDictionary<string, Part> _parts = new(StringComparer.Ordinal);

    /// <summary>
    /// The level figures of a town holding the buildings of record ids <paramref name="records"/> (<c>FUN_14048c200</c>, Verified by code): H = those
    /// with an interior that are neither a wall nor a gate, T = turrets, G = gates, R = the highest research <c>tech level</c>, a building's kind as
    /// <see cref="KindOf"/> gives it. The level they give (<see cref="TownLevelCounts.Level"/>): 1 when R &gt; 1, H &gt; 1, G &gt; 0 or T &gt; 3;
    /// with a gate, 2 when R &gt; 3, H &gt; 4 or T &gt; 4, and 3 when R &gt; 3, H &gt; 4 and T &gt; 6. Engine reading: "an interior" is the
    /// BUILDING's <c>interior</c> list (Building +0x1f0).
    /// </summary>
    public TownLevelCounts Count(IEnumerable<string> records)
    {
        int houses = 0, turrets = 0, gates = 0, research = 0;
        foreach (string record in records)
        {
            var part = PartOf(record);
            if (part.Function == TurretFunction) turrets++;
            else if (part.Function == GateFunction) gates++;

            research = Math.Max(research, part.Research);
            if (part.House) houses++;
        }

        return new(houses, turrets, gates, research);
    }

    /// <summary>
    /// The part of a building of <paramref name="record"/> (<see cref="_parts"/>), made again when the data changed; nothing for a record that is
    /// gone.
    /// </summary>
    Part PartOf(string record)
    {
        var db = data.Db;
        if (_parts.TryGetValue(record, out var known) && known.Version == db.Version) return known;

        var part = new Part(db.Version, 0, false, 0);
        if (db.Find(record) is { } r)
        {
            var (function, functionality) = KindOf(db, r);
            bool house = function is not (GateFunction or WallFunction) && r.GetReferences("interior").Count > 0;
            part = new Part(db.Version, function, house, function == ResearchFunction ? functionality!.GetInt("tech level") : 0);
        }

        _parts[record] = part;
        return part;
    }

    /// <summary>
    /// Building <paramref name="r"/>'s function key and functionality record in the order the original's factory picks its class
    /// (<c>FUN_14057cc70</c>, docs/game/buildings-production.md "Classes and functions"): <c>is wall gate</c> a gate, else <c>links together</c> a
    /// wall, else its functionality's <c>function</c> (0 without one). So a gate counts without a functionality (Defensive Gate II has none).
    /// </summary>
    static (int Function, GameRecord? Functionality) KindOf(GameDatabase db, GameRecord r)
    {
        if (r.GetBool("is wall gate")) return (GateFunction, null);
        if (r.GetBool("links together")) return (WallFunction, null);

        var f = r.FirstTarget("functionality") is { } target ? db.Find(target) : null;
        return (f?.GetInt("function") ?? 0, f);
    }

    #endregion

    #region Placed towns

    /// <summary>
    /// The levels recalculated since the load, by site.
    /// </summary>
    readonly Dictionary<int, int> _levels = [];

    /// <summary>
    /// Bumped whenever <see cref="Recalculate"/> updates a placed town's level, so view caches skip recomputing levels while unchanged.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// The level of placed town <paramref name="site"/>: the one last recalculated, else its saved <c>plevel</c> (<c>FUN_1403715c0</c> reads it for
    /// every town, 0 when the key is missing, <b>Verified</b>), else 0.
    /// </summary>
    public int Of(World world, int site)
    {
        if (_levels.TryGetValue(site, out int level)) return level;

        string instance = data.Sites[site].InstanceId;
        if (instance.Length == 0 || world.Saved?.TownStates.GetValueOrDefault(instance) is not { } state) return 0;

        return state.Ints.GetValueOrDefault("plevel");
    }

    /// <summary>
    /// Recalculates placed town <paramref name="site"/>'s level (<c>FUN_14048c200</c>): over the buildings of <paramref name="faction"/> in the town's
    /// area (Meitou: within its radius of its centre, X/Z), its own level buildings that faction owns and the buildings it built there, finished,
    /// damaged or not (the original's query, a <c>BuildingFinderNearestAllies</c> over the town's buildings, tests only the faction).
    /// </summary>
    public void Recalculate(World world, int site, int faction)
    {
        _levels[site] = CountOf(world, site, faction).Level;
        Version++;
    }

    /// <summary>
    /// The level figures <see cref="Recalculate"/> would take for placed town <paramref name="site"/> and <paramref name="faction"/> now: its level
    /// buildings the faction owns and the buildings it built in the town's area.
    /// </summary>
    public TownLevelCounts CountOf(World world, int site, int faction)
    {
        var town = data.Sites[site];
        var centre = new Vector2(town.Position.X, town.Position.Z);
        float r2 = town.Town.Radius * town.Town.Radius;
        return Count(OwnBuildings(world, town, faction).Concat(BuiltBuildings(world, centre, r2, faction)));
    }

    /// <summary>
    /// The level buildings of <paramref name="town"/> that <paramref name="faction"/> owns.
    /// </summary>
    IEnumerable<string> OwnBuildings(World world, TownSite town, int faction)
    {
        int townFaction = data.FactionOfSite(town.Index);
        foreach (var b in town.Buildings)
        {
            if ((world.Fixtures.PropertyOwner(b.Key) ?? data.LevelOwnerOf(b, townFaction)) == faction) yield return b.BuildingId;
        }
    }

    /// <summary>
    /// The buildings <paramref name="faction"/> built within <paramref name="r2"/> (squared) of <paramref name="centre"/>.
    /// </summary>
    static IEnumerable<string> BuiltBuildings(World world, Vector2 centre, float r2, int faction)
    {
        foreach (var b in world.Buildings.OwnedBy(faction))
        {
            if (Vector2.DistanceSquared(centre, new Vector2(b.Position.X, b.Position.Z)) > r2) continue;

            yield return b.Record;
        }
    }

    #endregion

    #region Saving

    /// <summary>
    /// Writes each recalculated level into its town's state as <c>plevel</c> (<c>Town::saveState</c> writes it for every town; the others keep the
    /// value their state holds).
    /// </summary>
    public void Write(SaveGame game)
    {
        if (_levels.Count == 0) return;

        var sites = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (site, _) in _levels) sites.TryAdd(data.Sites[site].InstanceId, site);
        foreach (var town in game.Towns)
        {
            if (!town.IsNest && sites.TryGetValue(town.Instance, out int site)) town.Record.Ints["plevel"] = _levels[site];
        }
    }

    /// <summary>
    /// Adds the recalculated levels to the world's state hash (none: nothing, so worlds without them hash as before).
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        foreach (var (site, level) in _levels.OrderBy(static p => p.Key))
        {
            h.Add(site);
            h.Add(level);
        }
    }

    #endregion
}
