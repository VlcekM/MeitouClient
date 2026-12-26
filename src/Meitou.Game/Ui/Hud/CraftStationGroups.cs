using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// One outpost's benches in the Crafting tab's station list.
/// </summary>
/// <param name="Town">The outpost's <see cref="OutpostSnapshot.Number"/>; 0 for the group of benches in no known outpost.</param>
/// <param name="Name">The outpost's name; null for the group of benches in no known outpost.</param>
/// <param name="Stations">Its benches, in the list's order.</param>
internal readonly record struct CraftStationGroup(int Town, string? Name, IReadOnlyList<MachineSnapshot> Stations);

/// <summary>
/// Sorts the Crafting tab's benches into one group per outpost and filters them by the station search.
/// </summary>
internal static class CraftStationGroups
{
    /// <summary>
    /// The groups of <paramref name="stations"/>: the outpost <paramref name="first"/> first, then the other named outposts by name, then the
    /// benches in no known outpost. With a <paramref name="query"/>, a bench is listed when its name or its outpost's name contains it (any case),
    /// and a group with none is left out.
    /// </summary>
    /// <param name="stations">The benches, in the list's order.</param>
    /// <param name="stationName">A bench's shown name.</param>
    /// <param name="townOf">The outpost number of a bench's site; 0 for none.</param>
    /// <param name="townName">An outpost's name by number; null when the viewer does not know it.</param>
    /// <param name="first">The outpost to list first (the one the player is at); 0 for none.</param>
    /// <param name="query">The search text.</param>
    internal static List<CraftStationGroup> Of(IReadOnlyList<MachineSnapshot> stations, Func<MachineSnapshot, string> stationName,
        Func<string, int> townOf, Func<int, string?> townName, int first, string query)
    {
        string q = query.Trim();
        var groups = new Dictionary<int, (string? Name, List<MachineSnapshot> Stations)>();
        foreach (var station in stations)
        {
            int town = townOf(station.Site);
            string? name = town == 0 ? null : townName(town);
            if (name is null) town = 0;
            if (!Matches(stationName(station), q) && !Matches(name, q)) continue;

            if (!groups.TryGetValue(town, out var group)) groups[town] = group = (name, []);
            group.Stations.Add(station);
        }

        return [.. groups
            .OrderBy(g => g.Key == 0 ? 2 : g.Key == first ? 0 : 1)
            .ThenBy(g => g.Value.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Key)
            .Select(g => new CraftStationGroup(g.Key, g.Value.Name, g.Value.Stations))];
    }

    /// <summary>
    /// Whether <paramref name="text"/> contains the trimmed query <paramref name="q"/>, ignoring case; every text matches an empty query.
    /// </summary>
    static bool Matches(string? text, string q) =>
        q.Length == 0 || text is not null && text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
}
