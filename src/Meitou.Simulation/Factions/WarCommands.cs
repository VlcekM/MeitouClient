namespace Meitou.Simulation.Factions;

/// <summary>
/// Base type for N-to-N war bloc commands in <see cref="Player.PlayerMode.FreeClans"/>.
/// </summary>
public abstract record WarBlocCommand : SimCommand;

/// <summary>
/// Declares or proposes an N-to-N war against <paramref name="TargetFaction"/>, bringing in all permanent allies and coalition mates of both
/// attacker and defender by default when <paramref name="IncludeAllies"/> is true.
/// </summary>
public sealed record WarDeclareBlocCommand(int TargetFaction, bool IncludeAllies = true) : WarBlocCommand;

/// <summary>
/// Accepts or declines pending war proposal <paramref name="ProposalId"/>. Acceptance by the defending war leader starts the war atomically;
/// decline by a non-leader ally opts that faction out of the proposal.
/// </summary>
public sealed record WarRespondProposalCommand(int ProposalId, bool Accept) : WarBlocCommand;

/// <summary>
/// Withdraws pending war proposal <paramref name="ProposalId"/> (proposer leader only).
/// </summary>
public sealed record WarWithdrawProposalCommand(int ProposalId) : WarBlocCommand;

/// <summary>
/// Requests to join an ongoing <see cref="ActiveWar"/> (<paramref name="WarId"/>) on Side A (<paramref name="JoinSideB"/> false) or Side B
/// (<paramref name="JoinSideB"/> true).
/// </summary>
public sealed record WarRequestJoinCommand(int WarId, bool JoinSideB) : WarBlocCommand;

/// <summary>
/// Approves or declines faction <paramref name="Faction"/>'s pending reinforcement request for war <paramref name="WarId"/> (war leaders only).
/// </summary>
public sealed record WarRespondJoinCommand(int WarId, int Faction, bool Approve) : WarBlocCommand;

/// <summary>
/// Offers bloc peace (<paramref name="Separate"/> false, war leaders) or separate peace (<paramref name="Separate"/> true, any belligerent faction)
/// in war <paramref name="WarId"/>.
/// </summary>
public sealed record WarOfferPeaceCommand(int WarId, bool Separate) : WarBlocCommand;

/// <summary>
/// Accepts or declines a pending peace offer from <paramref name="FromFaction"/> in war <paramref name="WarId"/>.
/// </summary>
public sealed record WarRespondPeaceCommand(int WarId, int FromFaction, bool Accept) : WarBlocCommand;
