using Meitou.Data.World;

namespace Meitou.Simulation.Population;

/// <summary>
/// When each zone was first visited in this world (<see cref="World.VisitedZones"/>) and since when each is asked for: what tells a zone loaded before
/// a town from one the block round the player loads along with the town's own (docs/game/factions-squads-towns.md "Town overrides"). Not saved: a
/// save's visited zones have files (<see cref="World.SavedZones"/>).
/// </summary>
sealed class ZoneVisits
{
    /// <summary>
    /// The tick of each zone's first visit.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, long> _first = [];

    /// <summary>
    /// The tick since which each zone asked for now is asked for without a break.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, long> _asked = [];

    /// <summary>
    /// A look at the zones: those <paramref name="asked"/> for now, and those of them <paramref name="loaded"/>, which are visited.
    /// </summary>
    public void Look(HashSet<ZoneCoordinate> asked, IReadOnlyCollection<ZoneCoordinate> loaded, long tick)
    {
        foreach (var zone in _asked.Keys)
            if (!asked.Contains(zone)) _asked.Remove(zone);

        foreach (var zone in asked) _asked.TryAdd(zone, tick);
        foreach (var zone in loaded) _first.TryAdd(zone, tick);
    }

    /// <summary>
    /// Zone <paramref name="zone"/> counts as visited.
    /// </summary>
    public void Visit(ZoneCoordinate zone, long tick) => _first.TryAdd(zone, tick);

    /// <summary>
    /// Whether <paramref name="zone"/> was visited before <paramref name="town"/>, a town's zone, was asked for (at all, when it is not).
    /// </summary>
    public bool Before(ZoneCoordinate zone, ZoneCoordinate town) =>
        _first.TryGetValue(zone, out long first) && (!_asked.TryGetValue(town, out long asked) || first < asked);
}
