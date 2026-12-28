namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A committed ticket (number only), warning (no duration) or ban (zero minutes means permanent). No identity, address or ticket body.
/// </summary>
public sealed record ServerNotice(DateTime At, int TicketId, string Player = "", string Actor = "", string Reason = "", int? BanMinutes = null);
