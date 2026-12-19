namespace Meitou.Simulation.Factions;

/// <summary>
/// A command of a human faction's owner about who runs it (<see cref="Leadership"/>, docs/simulation.md "Ownership and leadership"; <b>Engine</b>).
/// It names another player by seat; the server finds their member key. Refused, with a message, from anyone but the owner.
/// </summary>
public abstract record LeadershipCommand : SimCommand;

/// <summary>
/// The owner makes the player of seat <paramref name="Member"/>, of the same faction, a leader (<paramref name="Leader"/>) or a member again.
/// </summary>
public sealed record FactionRoleCommand(int Member, bool Leader) : LeadershipCommand;

/// <summary>
/// The owner lets the player of seat <paramref name="Member"/>, of the same faction, control the faction's squad <paramref name="Squad"/>
/// (<paramref name="Allowed"/>) or not.
/// </summary>
public sealed record SquadControlCommand(int Squad, int Member, bool Allowed) : LeadershipCommand;

/// <summary>
/// The owner transfers faction ownership to the player of seat <paramref name="Member"/>, of the same faction, becoming a leader themselves.
/// </summary>
public sealed record TransferOwnershipCommand(int Member) : LeadershipCommand;
