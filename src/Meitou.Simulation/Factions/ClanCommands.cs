namespace Meitou.Simulation.Factions;

/// <summary>
/// A seat's command to move between human factions in <see cref="Player.PlayerMode.FreeClans"/> (<see cref="ClanMembership"/>, docs/simulation.md
/// "Players"; <b>Engine</b>). Any seat but the host's may send them; in <see cref="Player.PlayerMode.SharedCoop"/> they are refused with a message.
/// </summary>
public abstract record ClanCommand : SimCommand;

/// <summary>
/// The seat founds a clan named <paramref name="Name"/> (empty: its player's id) from its own living <paramref name="Characters"/> (none: its
/// selection) and plays it: they leave their squads for a squad of the clan. Nothing is founded when none can leave; a faction shared with other
/// seats keeps at least one character unless all its survivors came with the founding member.
/// </summary>
public sealed record ClanFoundCommand(string Name, IReadOnlyList<CharacterId> Characters) : ClanCommand;

/// <summary>
/// The seat asks another seat, by number (<paramref name="Invitee"/>, -1: none) or by its player's id (<paramref name="InviteePlayer"/>), to play
/// its faction. The invitation lapses after <see cref="Player.ClanInvites.LifeSeconds"/>.
/// </summary>
public sealed record ClanInviteCommand(int Invitee = -1, string? InviteePlayer = null) : ClanCommand;

/// <summary>
/// The seat takes the invitation of seat <paramref name="From"/> (-1: the oldest it holds): it plays the inviting faction from then on, bringing
/// its own living <paramref name="Characters"/> (none: none) into a new squad of it.
/// </summary>
public sealed record ClanAcceptCommand(int From, IReadOnlyList<CharacterId> Characters) : ClanCommand;

/// <summary>
/// The seat turns down the invitation of seat <paramref name="From"/> (-1: the oldest it holds).
/// </summary>
public sealed record ClanDeclineCommand(int From = -1) : ClanCommand;

/// <summary>
/// The seat leaves the faction it shares with other seats to play a clan of its own, named <see cref="Name"/> (empty: after its player), taking
/// its own living <paramref name="Characters"/> (none: those brought on joining, else delegated squads, then its selection). A seat alone has
/// nothing to leave.
/// </summary>
public sealed record ClanLeaveCommand(IReadOnlyList<CharacterId> Characters) : ClanCommand
{
    /// <summary>
    /// Optional name for the new clan; empty names it after the leaving player.
    /// </summary>
    public string Name { get; init; } = "";
}

/// <summary>
/// The faction owner kicks the player of seat <paramref name="Member"/> out of the faction into a clan of their own.
/// </summary>
public sealed record ClanKickCommand(int Member) : ClanCommand;

/// <summary>
/// The seat withdraws its pending invitation to seat <paramref name="Invitee"/>.
/// </summary>
public sealed record ClanWithdrawInviteCommand(int Invitee) : ClanCommand;
