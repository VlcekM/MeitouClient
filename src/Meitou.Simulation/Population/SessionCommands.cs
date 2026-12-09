using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// The host's commands that shape a session of several players (docs/simulation.md "Players", <b>Engine</b>): seats joining, the mode, treaties.
/// Each is the host's (seat 0) alone. Inputs phase.
/// </summary>
static class SessionCommands
{
    /// <summary>
    /// Applies <paramref name="command"/> when it is a session command of the host's.
    /// </summary>
    internal static void Apply(World world, PopulationSystem population, PopulationData data, SimCommand command)
    {
        if (command.Seat != 0) return;

        switch (command)
        {
            case SeatJoinCommand join:
                Join(world, population, data, join);
                break;
            case PlayerModeCommand mode:
                world.Players.Mode = mode.Mode;
                break;
            case TreatyCommand treaty:
                SetTreaty(data, treaty);
                break;
        }
    }

    /// <summary>
    /// Adds the seat <paramref name="join"/> asks for, as the roster's mode has it: on the player faction, or on a clan founded and started for it.
    /// </summary>
    static void Join(World world, PopulationSystem population, PopulationData data, SeatJoinCommand join)
    {
        var players = world.Players;
        if (players.Mode == PlayerMode.SharedCoop)
        {
            players.AddSeat(players.Factions[0]);
            return;
        }

        if (StartOf(data, join.StartId) is not { } start) return;
        if (Clans.Add(world, data, join.ClanId, join.ClanName) is not { } clan) return;

        var seat = players.AddSeat(clan);
        population.StartClan(world, start, clan, seat);
    }

    /// <summary>
    /// The game start named by record id or name <paramref name="id"/> (null: the Wanderer start), or null when the game data has none.
    /// </summary>
    static NewGameStart? StartOf(PopulationData data, string? id) =>
        NewGameStart.Find(NewGameStart.LoadAll(data.Db), id ?? NewGameStart.DefaultName);

    /// <summary>
    /// Sets the treaty between the two human factions <paramref name="treaty"/> names by record id (nothing for one that is not human).
    /// </summary>
    static void SetTreaty(PopulationData data, TreatyCommand treaty)
    {
        var relations = data.Relations;
        relations.SetTreaty(relations.IndexOf(treaty.A), relations.IndexOf(treaty.B), treaty.Treaty);
    }
}
