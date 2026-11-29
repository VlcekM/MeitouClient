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
    /// The level of a town holding <paramref name="buildings"/> (each building's record id and whether it is a part) (<c>FUN_14048c200</c>, Verified by
    /// code): H = those with an interior that are neither a part nor a gate, T = turrets (function 12), G = gates (21), R = the highest research
    /// <c>tech level</c> (function 3). 1 when R &gt; 1, H &gt; 1, G &gt; 0 or T &gt; 3; with a gate, 2 when R &gt; 3, H &gt; 4 or T &gt; 4, and 3 when
    /// R &gt; 3, H &gt; 4 and T &gt; 6. Engine reading: "an interior" is the BUILDING's <c>interior</c> list (the original's Building +0x1f0).
    /// </summary>
    public static int Level(GameDatabase db, IEnumerable<(string Record, bool Part)> buildings)
    {
        int houses = 0, turrets = 0, gates = 0, research = 0;
        foreach (var (record, part) in buildings)
        {
            if (db.Find(record) is not { } r) continue;

            var f = r.GetReferences("functionality") is [var link, ..] ? db.Find(link.TargetStringId) : null;
            int function = f?.GetInt("function") ?? 0;
            if (function == 12) turrets++;
            else if (function == 21) gates++;
            else if (function == 3) research = Math.Max(research, f!.GetInt("tech level"));
            if (function != 21 && !part && r.GetReferences("interior").Count > 0) houses++;
        }

        int level = research > 1 || houses > 1 || gates > 0 || turrets > 3 ? 1 : 0;
        if (gates > 0 && (research > 3 || houses > 4 || turrets > 4)) level = 2;
        if (gates > 0 && research > 3 && houses > 4 && turrets > 6) level = 3;
        return level;
    }

    #endregion

    #region Placed towns

    /// <summary>
    /// The levels recalculated since the load, by site.
    /// </summary>
    readonly Dictionary<int, int> _levels = [];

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
    /// area (Meitou: within its radius of its centre, X/Z), its own level buildings that faction owns and the finished buildings it built there that
    /// stand.
    /// </summary>
    public void Recalculate(World world, int site, int faction)
    {
        var town = data.Sites[site];
        var centre = new Vector2(town.Position.X, town.Position.Z);
        float r2 = town.Town.Radius * town.Town.Radius;
        _levels[site] = Level(data.Db, OwnBuildings(world, town, faction).Concat(BuiltBuildings(world, centre, r2, faction)));
    }

    /// <summary>
    /// The level buildings of <paramref name="town"/> that <paramref name="faction"/> owns and that stand (a building inside another counts as a part,
    /// engine reading).
    /// </summary>
    IEnumerable<(string, bool)> OwnBuildings(World world, TownSite town, int faction)
    {
        int townFaction = data.SiteFactions[town.Index];
        foreach (var b in town.Buildings)
        {
            if ((world.Fixtures.PropertyOwner(b.Key) ?? data.LevelOwnerOf(b, townFaction)) != faction) continue;
            if (world.Fixtures.IsDestroyed(b)) continue;

            yield return (b.BuildingId, b.InsideOf is not null);
        }
    }

    /// <summary>
    /// The finished buildings <paramref name="faction"/> built within <paramref name="r2"/> (squared) of <paramref name="centre"/> that stand.
    /// </summary>
    static IEnumerable<(string, bool)> BuiltBuildings(World world, Vector2 centre, float r2, int faction)
    {
        foreach (var b in world.Buildings.All)
        {
            if (b.Owner != faction || !b.Complete || b.Destroyed || b.Ruined) continue;
            if (Vector2.DistanceSquared(centre, new Vector2(b.Position.X, b.Position.Z)) > r2) continue;

            yield return (b.Record, b.Parent is not null);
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
