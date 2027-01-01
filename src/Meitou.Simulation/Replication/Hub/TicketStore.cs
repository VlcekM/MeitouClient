using System.Text.Json;
using Meitou.Content;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A request owned by a proven login. A nonempty final answer marks a closed request.
/// </summary>
sealed record SupportTicket(int Id, string Owner, string Name, string Request, DateTime At, string Reply = "", string? By = null,
    DateTime? Resolved = null, bool Read = false)
{
    /// <summary>
    /// Extra state defaults to an empty thread for legacy requests.
    /// </summary>
    public TicketDetails Details { get; init; } = new();

    /// <summary>
    /// Only an admin message or resolution can require acknowledgement.
    /// </summary>
    public bool Unread => !Read && (Reply.Length > 0 || Details.Messages.LastOrDefault()?.Admin == true);
}

/// <summary>
/// Persisted alongside the original request. Incident and issue references are admin-only.
/// </summary>
sealed record TicketDetails
{
    /// <summary>
    /// Character selection and location at submission.
    /// </summary>
    public string Context { get; init; } = "";

    /// <summary>
    /// Assigned admin display name.
    /// </summary>
    public string Assignee { get; init; } = "";

    /// <summary>
    /// Primary incident number for a duplicate.
    /// </summary>
    public int Incident { get; init; }

    /// <summary>
    /// Escalated GitHub issue number.
    /// </summary>
    public int Issue { get; init; }

    /// <summary>
    /// Whether more information was requested.
    /// </summary>
    public bool Waiting { get; init; }

    /// <summary>
    /// Private discussion, oldest first.
    /// </summary>
    public TicketMessage[] Messages { get; init; } = [];
}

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

            if (ticket.Details?.Messages is not { Length: <= TicketPage.MaxMessages } messages) return false;
            if (messages.Any(m => m?.Text is not { Length: > 0 and <= TicketPage.Limit })) return false;

            last = ticket.Id;
        }

        return true;
    }

    /// <summary>
    /// Adds one request per player or replaces a particular record. Returns the new state only after the write succeeds.
    /// </summary>
    public SupportTicket? Change(TicketAction action, string owner, string name, bool admin, int id, string text, string context = "")
    {
        if (text.Length > TicketPage.Limit || Load() is not { } current) return null;
        if (action == TicketAction.Submit && (admin || id != 0)) return null;

        var next = new List<SupportTicket>(current);
        string line = HubModeration.OneLine(text, TicketPage.Limit);
        int? removed = null;
        var changed = action == TicketAction.Submit
            ? Create(next, owner, name, line, context, out removed)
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
    static SupportTicket? Create(List<SupportTicket> next, string owner, string name, string text, string context, out int? removed)
    {
        removed = null;
        if (!Online.ReportText.Meaningful(text) || next.Any(t => t.Owner == owner && t.Reply.Length == 0)) return null;

        int last = next.Count == 0 ? 0 : next[^1].Id;
        if (last == int.MaxValue) return null;

        var ticket = new SupportTicket(last + 1, owner, name, text, DateTime.UtcNow)
        {
            Details = new() { Context = context },
        };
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
    /// Check ownership and role before looking up or changing private conversation state.
    /// </summary>
    static SupportTicket? Update(List<SupportTicket> next, string owner, bool admin, int id, TicketAction action, string line)
    {
        int index = next.FindIndex(t => t.Id == id);
        if (index < 0) return null;

        var ticket = next[index];
        if (!admin && ticket.Owner != owner) return null;
        if (action == TicketAction.Read && ticket.Owner == owner && ticket.Unread)
            return next[index] = ticket with { Read = true };

        if (action == TicketAction.Reply || admin && action == TicketAction.Ask)
        {
            if (line.Length == 0 || ticket.Reply.Length > 0) return null;

            var details = Append(ticket.Details, new(admin, line, DateTime.UtcNow));
            return next[index] = ticket with { Read = !admin, Details = details with { Waiting = action == TicketAction.Ask } };
        }

        if (!admin) return null;

        var changed = Moderate(next, ticket, owner, action, line);
        if (changed is not null) next[index] = changed;

        return changed;
    }

    /// <summary>
    /// Keep the most recent messages on the bounded wire page.
    /// </summary>
    static TicketDetails Append(TicketDetails details, TicketMessage message) =>
        details with { Messages = [.. details.Messages.TakeLast(TicketPage.MaxMessages - 1), message] };

    /// <summary>
    /// Keep one open request per login and retain the prior final answer when reopening.
    /// </summary>
    static SupportTicket? Moderate(List<SupportTicket> all, SupportTicket ticket, string owner, TicketAction action, string line)
    {
        var details = ticket.Details;
        if (action == TicketAction.Link && int.TryParse(line, out int issue) && issue > 0)
            return ticket with { Details = details with { Issue = issue } };

        if (ticket.Reply.Length > 0)
        {
            if (action != TicketAction.Reopen || all.Any(t => t.Owner == ticket.Owner && t.Reply.Length == 0)) return null;

            details = Append(details, new(true, ticket.Reply, ticket.Resolved ?? ticket.At));
            return ticket with { Reply = "", Resolved = null, By = null, Read = false, Details = details with { Incident = 0 } };
        }

        if (action == TicketAction.Assign && line.Length <= 64)
            return ticket with { Details = details with { Assignee = line } };

        if (action == TicketAction.Merge) return Merge(all, ticket, owner, line);
        if (action != TicketAction.Resolve || line.Length == 0) return null;

        return ticket with { Reply = line, By = owner, Resolved = DateTime.UtcNow, Read = false, Details = details with { Waiting = false } };
    }

    /// <summary>
    /// Group duplicates under one active incident without copying any private messages between owners.
    /// </summary>
    static SupportTicket? Merge(List<SupportTicket> all, SupportTicket ticket, string owner, string line)
    {
        if (!int.TryParse(line, out int target) || target == ticket.Id) return null;
        if (!all.Any(t => t.Id == target && t.Reply.Length == 0) || all.Any(t => t.Details.Incident == ticket.Id)) return null;

        return ticket with
        {
            Reply = Loc.Tr("Merged with a related incident."),
            Resolved = DateTime.UtcNow,
            By = owner,
            Read = false,
            Details = ticket.Details with { Incident = target, Waiting = false },
        };
    }
}
