using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The squads a save capture may write into a clan's files besides the clan's own: every squad that is no platoon's active half, filed once by whose
/// characters it holds, where each clan asking alone walks every squad and member of the world. Made on the tick thread while the capture runs, so
/// nothing it reads changes under it.
/// </summary>
internal sealed class SideSquads
{
    /// <summary>
    /// The squads that are no platoon's active half (<see cref="Squad.PlatoonId"/>), in the world's order.
    /// </summary>
    readonly List<Squad> _all = [];

    /// <summary>
    /// The places in <see cref="_all"/> of the squads holding a living human character of each faction, ascending.
    /// </summary>
    readonly Dictionary<int, List<int>> _byFaction = [];

    /// <summary>
    /// The places in <see cref="_all"/> of the squads holding a living character of no human faction made from each saved platoon, ascending.
    /// </summary>
    readonly Dictionary<string, List<int>> _byPlatoon = new(StringComparer.Ordinal);

    /// <summary>
    /// Files the squads of <paramref name="world"/>.
    /// </summary>
    internal SideSquads(World world)
    {
        var table = world.Characters;
        foreach (var squad in world.Squads.Values)
        {
            if (squad.PlatoonId >= 0) continue;

            int place = _all.Count;
            _all.Add(squad);
            foreach (var member in squad.Members)
            {
                if (table.IsAlive(member)) File(table.Cold(member.Slot)!, place);
            }
        }
    }

    /// <summary>
    /// Every squad filed, in the world's order.
    /// </summary>
    internal IReadOnlyList<Squad> All => _all;

    /// <summary>
    /// The squads that may hold a character of the files of clan <paramref name="faction"/>, whose loaded platoons are named
    /// <paramref name="platoons"/>, in the world's order: a superset, which the capture tests member by member.
    /// </summary>
    internal IEnumerable<Squad> Of(int faction, IEnumerable<string> platoons)
    {
        var places = new SortedSet<int>();
        if (_byFaction.TryGetValue(faction, out var own)) places.UnionWith(own);

        foreach (string platoon in platoons)
        {
            if (_byPlatoon.TryGetValue(platoon, out var made)) places.UnionWith(made);
        }

        return places.Select(place => _all[place]);
    }

    /// <summary>
    /// Files the squad at <paramref name="place"/> under its member <paramref name="cold"/>.
    /// </summary>
    void File(CharacterCold cold, int place)
    {
        if (cold.IsPlayer)
            Note(_byFaction, cold.Faction, place);
        else if (cold.Save is { } link)
            Note(_byPlatoon, link.PlatoonName, place);
    }

    /// <summary>
    /// Adds <paramref name="place"/> to the list of <paramref name="key"/> once: a squad's members come one after the other.
    /// </summary>
    static void Note<T>(Dictionary<T, List<int>> lists, T key, int place) where T : notnull
    {
        if (!lists.TryGetValue(key, out var places)) lists[key] = places = [];
        if (places.Count == 0 || places[^1] != place) places.Add(place);
    }
}
