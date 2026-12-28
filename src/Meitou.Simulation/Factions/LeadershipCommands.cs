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
/// (<paramref name="Allowed"/>) or not; their own seat steps the owner back from the squad. With <paramref name="Member"/> set to
/// <see cref="OfflineMembers"/> and <paramref name="Allowed"/> false, removes all unseated offline members from the squad's control list.
/// </summary>
public sealed record SquadControlCommand(int Squad, int Member, bool Allowed) : LeadershipCommand
{
    /// <summary>
    /// Sentinel <see cref="Member"/> seat id for clearing unseated offline members from a squad's control list.
    /// </summary>
    public const int OfflineMembers = -1;
}

/// <summary>
/// The owner transfers faction ownership to the player of seat <paramref name="Member"/>, of the same faction, becoming a leader themselves.
/// </summary>
public sealed record TransferOwnershipCommand(int Member) : LeadershipCommand;
