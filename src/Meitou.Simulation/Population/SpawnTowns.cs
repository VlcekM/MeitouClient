using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// One server-side list of placements, fixed while the starting squad is in the editor. Only the labels go to the client.
/// </summary>
internal sealed class SpawnTowns(List<TownSite> towns)
{
    /// <summary>
    /// The original start first, then each additional placement once in configuration order.
    /// </summary>
    internal IReadOnlyList<string> Names { get; } = [.. towns.Select(site => site.Record.Name)];

    /// <summary>
    /// Keeps forced positions and starts without a town intact. A name or record id must identify a single placed town.
    /// </summary>
    internal static SpawnTowns? Offer(PopulationData data, ulong seed, NewGameStart start, string list)
    {
        if (PopulationSystem.StartPlace(data, seed, start).Town is not { } origin) return null;

        List<TownSite> towns = [origin];
        foreach (string key in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var matches = data.Sites
                .Where(site => key.Equals(site.Record.Id, StringComparison.OrdinalIgnoreCase)
                    || key.Equals(site.Record.Name, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();

            if (matches is [var town] && !towns.Contains(town)) towns.Add(town);
        }

        return towns.Count > 1 ? new SpawnTowns(towns) : null;
    }

    /// <summary>
    /// An absent or invalid selection leaves the squad in place. Only the server knows which members and coordinates to use.
    /// </summary>
    internal void Place(World world, PlayerSeat seat, CharacterId[] members, int choice)
    {
        if (choice <= 0 || choice >= towns.Count) return;

        var at = towns[choice].Position;
        if (CharacterPlacement.Place(world, members, at) == 0) return;

        world.SystemOf<PopulationSystem>()?.DiscoverBiomeTowns(world, new Vector2(at.X, at.Z), seat.Faction);
    }
}
