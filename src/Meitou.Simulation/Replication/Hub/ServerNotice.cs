namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A committed ticket (with player display name and request in <see cref="Reason"/>), warning (no duration) or ban (zero minutes means permanent).
/// </summary>
public sealed record ServerNotice(DateTime At, int TicketId, string Player = "", string Actor = "", string Reason = "", int? BanMinutes = null);
