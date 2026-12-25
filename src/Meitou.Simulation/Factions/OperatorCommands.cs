using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// What a server's operator does to player factions and coalitions whoever owns or leads them (docs/dedicated-server.md "RCON"): session commands
/// of seat 0.
/// </summary>
public abstract record OperatorFactionCommand : SimCommand;

/// <summary>
/// Removes the member <paramref name="Member"/> from their player faction (<see cref="ClanMembership.Expel"/>).
/// </summary>
public sealed record OperatorKickCommand(string Member) : OperatorFactionCommand;

/// <summary>
/// Renames the player faction with the record id <paramref name="FactionId"/>.
/// </summary>
public sealed record OperatorRenameCommand(string FactionId, string Name) : OperatorFactionCommand;

/// <summary>
/// What <see cref="OperatorCoalitionCommand"/> does.
/// </summary>
public enum OperatorCoalitionAction : byte
{
    /// <summary>
    /// Takes the faction out of its coalition.
    /// </summary>
    Kick,

    /// <summary>
    /// Makes the faction its coalition's leader.
    /// </summary>
    Lead,

    /// <summary>
    /// Ends the faction's coalition.
    /// </summary>
    Disband
}

/// <summary>
/// Acts on the coalition of the player faction <paramref name="Faction"/> (its place in the world's faction list).
/// </summary>
public sealed record OperatorCoalitionCommand(OperatorCoalitionAction Action, int Faction) : OperatorFactionCommand;
