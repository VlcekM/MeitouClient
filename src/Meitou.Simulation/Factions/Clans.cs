using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Clans: human factions beyond the game data's (docs/simulation.md "Players"; <b>Engine</b>). One founded here is in the relation table
/// (<see cref="Meitou.Data.Gameplay.FactionRelations.AddClan"/>) and in the roster (<see cref="PlayerRoster.AddFaction"/>) at once, so the two always
/// agree. The relation table drops its clans on a new game or a load, so a clan is founded once a game has started.
/// </summary>
static class Clans
{
    /// <summary>
    /// Founds the clan of <paramref name="found"/> (nothing while the game has no player faction, or for an id a faction already has) and moves the
    /// named characters of <paramref name="seat"/>'s faction into a new squad of it. Inputs phase.
    /// </summary>
    internal static void Found(World world, PopulationData data, PlayerSeat seat, FoundClanCommand found)
    {
        var relations = data.Relations;
        if (!relations.Contains(relations.PlayerFaction) || relations.IndexOf(found.Id) >= 0) return;

        int index = relations.AddClan(found.Id, found.Name);
        var clan = world.Players.AddFaction(index);
        Join(world, data, seat, clan, found);
    }

    /// <summary>
    /// Moves the living player characters <paramref name="found"/> names, of <paramref name="seat"/>'s faction, into a new squad of
    /// <paramref name="clan"/> at the first one's place; they leave every seat's selection.
    /// </summary>
    static void Join(World world, PopulationData data, PlayerSeat seat, PlayerFaction clan, FoundClanCommand found)
    {
        var table = world.Characters;
        var movers = world.Ordered(found, found.Characters).Where(id => Movable(table, seat, id)).ToList();
        if (movers.Count == 0) return;

        var at = table.Next[movers[0].Slot].Position;
        var squad = SquadManagement.NewSquad(world, clan, data.Db, at, found.Name);
        foreach (var id in movers)
        {
            Leave(world, id);
            squad.Members.Add(id);
            SquadManagement.Join(table, id, squad);
            var cold = table.Cold(id.Slot)!;
            cold.Faction = clan.Index;
            cold.RoadPreference = data.RoadPreferenceOf(clan.Index);
        }
        SquadManagement.ResetRoles(table, squad, 0, squad.Members.Count - 1);
        SquadManagement.Relead(table, squad);
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a living player character of <paramref name="seat"/>'s faction.
    /// </summary>
    static bool Movable(CharacterTable table, PlayerSeat seat, CharacterId id) =>
        table.TryResolveNext(id, out int slot) && table.Cold(slot) is { IsPlayer: true, DiedTick: < 0 } cold && seat.Faction.Includes(cold);

    /// <summary>
    /// Takes <paramref name="id"/> out of its squad (a new leader leads it) and out of every seat's selection.
    /// </summary>
    static void Leave(World world, CharacterId id)
    {
        var table = world.Characters;
        if (world.Squads.Find(table.Cold(id.Slot)!.SquadId) is { } old)
        {
            old.Members.Remove(id);
            SquadManagement.Relead(table, old);
        }
        foreach (var seat in world.Players.Seats)
        {
            seat.Selection.Remove(id);
        }
    }
}
