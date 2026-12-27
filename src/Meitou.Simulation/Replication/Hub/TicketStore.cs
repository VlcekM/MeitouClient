using System.Text.Json;
using Meitou.Content;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A request owned by a proven login. A nonempty reply closes it permanently.
/// </summary>
sealed record SupportTicket(int Id, string Owner, string Name, string Request, DateTime At, string Reply = "", string? By = null,
    DateTime? Resolved = null, bool Read = false);

/// <summary>
/// The dedicated server's local history, oldest first. Only the tick thread accesses it.
/// </summary>
sealed class TicketStore(string path, IServerStore? store = null)
{
    /// <summary>
    /// Keep a bounded history for each player, including the current request.
    /// </summary>
    const int History = 10;

    /// <summary>
    /// Last successfully loaded or saved state. An unreadable file is never replaced with an empty inbox.
    /// </summary>
    List<SupportTicket>? _tickets;

    /// <summary>
    /// Loads on first use and retries on failure.
    /// </summary>
    public IReadOnlyList<SupportTicket>? Load()
    {
        if (_tickets is not null) return _tickets;

        try
        {
            var tickets = store?.Tickets() ?? JsonSerializer.Deserialize<List<SupportTicket>>(File.ReadAllBytes(path));
            if (tickets is null || !Valid(tickets)) throw new JsonException();

            return _tickets = tickets;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return _tickets = [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("tickets   cannot read ticket history");
            return null;
        }
    }

    /// <summary>
    /// Rejects invalid or unordered records before using them to authorize updates or build packets.
    /// </summary>
    internal static bool Valid(List<SupportTicket> tickets)
    {
        int last = 0;
        foreach (var ticket in tickets)
        {
            if (ticket is null || ticket.Id <= last || string.IsNullOrEmpty(ticket.Owner) || ticket.Name is null) return false;
            if (ticket.Request is not { Length: > 0 and <= TicketPage.Limit } || ticket.Reply is not { Length: <= TicketPage.Limit }) return false;

            last = ticket.Id;
        }

        return true;
    }

    /// <summary>
    /// Adds one request per player or replaces a particular record. Returns the new state only after the write succeeds.
    /// </summary>
    public SupportTicket? Change(TicketAction action, string owner, string name, bool admin, int id, string text)
    {
        if (text.Length > TicketPage.Limit || Load() is not { } current) return null;
        if (action == TicketAction.Submit && (admin || id != 0)) return null;

        var next = new List<SupportTicket>(current);
        string line = HubModeration.OneLine(text, TicketPage.Limit);
        int? removed = null;
        var changed = action == TicketAction.Submit
            ? Create(next, owner, name, line, out removed)
            : Update(next, owner, admin, id, action, line);
        if (changed is null) return null;

        try
        {
            if (store is not null) store.SaveTicket(changed, removed);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                AtomicFile.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(next));
            }

            _tickets = next;
            return changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("tickets   cannot save ticket history");
            return null;
        }
    }

    /// <summary>
    /// Assigns the next number before trimming old answers.
    /// </summary>
    static SupportTicket? Create(List<SupportTicket> next, string owner, string name, string text, out int? removed)
    {
        removed = null;
        if (text.Length == 0 || next.Any(t => t.Owner == owner && t.Reply.Length == 0)) return null;

        int last = next.Count == 0 ? 0 : next[^1].Id;
        if (last == int.MaxValue) return null;

        var ticket = new SupportTicket(last + 1, owner, name, text, DateTime.UtcNow);
        if (next.Count(t => t.Owner == owner) >= History)
        {
            int oldest = next.FindIndex(t => t.Owner == owner);
            removed = next[oldest].Id;
            next.RemoveAt(oldest);
        }

        next.Add(ticket);
        return ticket;
    }

    /// <summary>
    /// Only an admin may resolve an open request. Only its owner may acknowledge the reply.
    /// </summary>
    static SupportTicket? Update(List<SupportTicket> next, string owner, bool admin, int id, TicketAction action, string line)
    {
        int index = next.FindIndex(t => t.Id == id);
        if (index < 0) return null;

        var ticket = next[index];
        if (action == TicketAction.Resolve && admin && ticket.Reply.Length == 0 && line.Length > 0)
            return next[index] = ticket with { Reply = line, By = owner, Resolved = DateTime.UtcNow };

        if (action == TicketAction.Read && ticket.Owner == owner && ticket.Reply.Length > 0 && !ticket.Read)
            return next[index] = ticket with { Read = true };

        return null;
    }
}
