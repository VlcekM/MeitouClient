using System.Numerics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The host's and the admins' map of the other players (<see cref="QueryKind.HostMap"/>, docs/replication.md "Host and join"): every human faction but the asking
/// seat's, with its seats' names and where its living characters stand. Runs on the tick thread, between ticks.
/// </summary>
static class HostMapAnswer
{
    /// <summary>
    /// The most characters the answer places, over all clans.
    /// </summary>
    const int MaxCharacters = 2048;

    /// <summary>
    /// The human factions other than <paramref name="asking"/>'s that have a seat, each with its living characters' positions (the last tick's).
    /// </summary>
    public static List<HostMapClan> Clans(World world, PlayerSeat asking)
    {
        var factions = OtherSeatedFactions(world, asking);
        var positions = factions.Select(_ => new List<Vector2>()).ToArray();
        PlaceCharacters(world, factions, positions);

        var clans = new List<HostMapClan>(factions.Count);
        for (int i = 0; i < factions.Count; i++)
        {
            var faction = factions[i];
            clans.Add(new HostMapClan(faction.Index, SeatNames(world, faction), HubModeration.FactionName(world, faction), positions[i]));
        }

        return clans;
    }

    /// <summary>
    /// The human factions some seat (1 or more) plays, the asking seat's left out, once each.
    /// </summary>
    static List<PlayerFaction> OtherSeatedFactions(World world, PlayerSeat asking) =>
    [
        .. world.Players.Seats
            .Where(s => s.Id >= 1 && s.Faction.Exists && s.Faction.Index != asking.Faction.Index)
            .Select(s => s.Faction)
            .Distinct(),
    ];

    /// <summary>
    /// Adds each living character of one of <paramref name="factions"/> (<see cref="PlayerFaction.Includes"/>) to its faction's list, up to
    /// <see cref="MaxCharacters"/>.
    /// </summary>
    static void PlaceCharacters(World world, List<PlayerFaction> factions, List<Vector2>[] positions)
    {
        if (factions.Count == 0) return;

        var table = world.Characters;
        var hot = table.Previous;
        int placed = 0;
        for (int t = 0; t < hot.Length && placed < MaxCharacters; t++)
        {
            if (!hot[t].Alive || table.Cold(t) is not { } cold || cold.DiedTick >= 0 || cold.Medical is { Dead: true }) continue;

            int owner = factions.FindIndex(f => f.Includes(cold));
            if (owner < 0) continue;

            positions[owner].Add(new(hot[t].Position.X, hot[t].Position.Z));
            placed++;
        }
    }

    /// <summary>
    /// The names of the seats that play <paramref name="faction"/>, in seat order, comma separated.
    /// </summary>
    static string SeatNames(World world, PlayerFaction faction) =>
        string.Join(", ", world.Players.Seats.Where(s => s.Id >= 1 && s.Faction == faction).Select(s => s.Name));
}
