namespace Meitou.Simulation.Factions;

/// <summary>
/// Kinds of in-world / map tactical pings broadcast to a player's coalition, allies, and faction.
/// </summary>
public enum PingKind : byte
{
    /// <summary>
    /// Rally / regroup here.
    /// </summary>
    Rally = 0,

    /// <summary>
    /// Attack / focus target here.
    /// </summary>
    Target = 1,

    /// <summary>
    /// Defend / hold / watch here.
    /// </summary>
    Defend = 2,

    /// <summary>
    /// Need medic / rescue / help here.
    /// </summary>
    Medic = 3,
}

/// <summary>
/// Base type for temporary coalition commands in <see cref="Player.PlayerMode.FreeClans"/>.
/// </summary>
public abstract record CoalitionCommand : SimCommand;

/// <summary>
/// Forms a new coalition named <paramref name="Name"/> led by the sender's faction (leaders only).
/// </summary>
public sealed record CoalitionCreateCommand(string Name) : CoalitionCommand;

/// <summary>
/// Invites human faction <paramref name="Faction"/> to the sender's coalition (coalition lead faction leaders only).
/// </summary>
public sealed record CoalitionInviteCommand(int Faction) : CoalitionCommand;

/// <summary>
/// Withdraws the sender's coalition's pending invitation to human faction <paramref name="Faction"/> (coalition lead faction leaders only).
/// </summary>
public sealed record CoalitionWithdrawInviteCommand(int Faction) : CoalitionCommand;

/// <summary>
/// Accepts or declines an invitation to coalition <paramref name="CoalitionId"/> (leaders only).
/// </summary>
public sealed record CoalitionRespondCommand(int CoalitionId, bool Accept) : CoalitionCommand;

/// <summary>
/// Leaves the sender's current coalition (leaders only; no disengage cooldown).
/// </summary>
public sealed record CoalitionLeaveCommand() : CoalitionCommand;

/// <summary>
/// Removes member faction <paramref name="Faction"/> from the coalition (coalition lead faction leaders only).
/// </summary>
public sealed record CoalitionKickCommand(int Faction) : CoalitionCommand;

/// <summary>
/// Transfers coalition leadership to member faction <paramref name="Faction"/> (coalition lead faction leaders only).
/// </summary>
public sealed record CoalitionTransferLeadCommand(int Faction) : CoalitionCommand;

/// <summary>
/// Disbands the coalition (coalition lead faction leaders only).
/// </summary>
public sealed record CoalitionDisbandCommand() : CoalitionCommand;

/// <summary>
/// Places a short-lived tactical ping (<paramref name="Kind"/>) at world position (<paramref name="X"/>, <paramref name="Y"/>, <paramref name="Z"/>),
/// visible to the sender's faction, coalition mates, and permanent allies.
/// </summary>
public sealed record TacticalPingCommand(PingKind Kind, float X, float Y, float Z) : SimCommand;
