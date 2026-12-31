namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A committed ticket (request in <see cref="Reason"/>, resolution in <see cref="Reply"/>), warning (no duration) or ban (zero minutes means permanent).
/// </summary>
public sealed record ServerNotice(DateTime At, int TicketId, string Player = "", string Actor = "", string Reason = "", int? BanMinutes = null)
{
    /// <summary>
    /// Admin reply text when a ticket is resolved. Empty when the ticket is first submitted.
    /// </summary>
    public string Reply { get; init; } = "";
}
