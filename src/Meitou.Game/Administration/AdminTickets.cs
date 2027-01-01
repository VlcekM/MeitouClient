using System.Threading.Channels;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// Dedicated server ticket inbox for the web dashboard. The frame thread reads the store and commits replies.
/// </summary>
sealed class AdminTickets(ReplicationHub hub) : IDisposable
{
    #region Snapshot

    /// <summary>
    /// Wait between retries while the ticket store cannot be read.
    /// </summary>
    const int RetryMs = 2000;

    /// <summary>
    /// One ticket entry serialized for the dashboard.
    /// </summary>
    sealed record TicketItem(int Id, string Name, string Identity, string Request, DateTime At, string Reply, string By, string ByName,
        DateTime? Resolved, bool Read, TicketDetails Details);

    /// <summary>
    /// Dashboard inbox state returned by <c>GET /api/tickets</c> and after resolving a ticket.
    /// </summary>
    sealed record Snapshot(bool Enabled, int Version, bool Available, int Open, TicketItem[] Items);

    /// <summary>
    /// Request body for <c>POST /api/tickets/{id}/reply</c>.
    /// </summary>
    sealed record ReplyBody(string? Reply, string? Action);

    /// <summary>
    /// Result produced on the frame thread for a queued reply request.
    /// </summary>
    sealed record ReplyOutcome(int Status, string? Error, Snapshot? Snapshot);

    /// <summary>
    /// Published when the hub has no ticket store.
    /// </summary>
    static readonly Snapshot Disabled = new(false, -1, true, 0, []);

    /// <summary>
    /// Published when loading the ticket store failed.
    /// </summary>
    static readonly Snapshot Unavailable = new(true, -2, false, 0, []);

    /// <summary>
    /// Latest immutable snapshot served to HTTP requests.
    /// </summary>
    volatile Snapshot _snapshot = Disabled;

    /// <summary>
    /// Store version captured in <see cref="_snapshot"/>, or -1 before the first read.
    /// </summary>
    int _seenVersion = -1;

    /// <summary>
    /// Earliest tick to retry a failed store read.
    /// </summary>
    long _retryAt;

    /// <summary>
    /// Returns the latest ticket snapshot, or 204 when the browser already has this version.
    /// </summary>
    internal IResult List(int? version)
    {
        var snapshot = _snapshot;
        if (version == snapshot.Version) return Results.NoContent();

        return Results.Json(snapshot);
    }

    /// <summary>
    /// Rebuilds the snapshot on the frame thread whenever tickets changed or a failed read is due for retry.
    /// </summary>
    void Refresh()
    {
        if (!hub.TicketsEnabled)
        {
            _snapshot = Disabled;
            return;
        }

        int current = hub.TicketsVersion;
        if (_seenVersion == current && _snapshot.Available) return;
        if (!_snapshot.Available && Environment.TickCount64 < _retryAt) return;

        var all = hub.Tickets;
        if (all is null)
        {
            _snapshot = Unavailable;
            _retryAt = Environment.TickCount64 + RetryMs;
            return;
        }

        _seenVersion = current;
        _snapshot = BuildSnapshot(current, all, hub.Players);
    }

    /// <summary>
    /// Orders open tickets oldest first (matching the in-game queue), followed by resolved tickets newest first.
    /// </summary>
    static Snapshot BuildSnapshot(int version, IReadOnlyList<SupportTicket> all, IReadOnlyList<HostPlayer> players)
    {
        Dictionary<string, string>? names = null;
        if (all.Any(t => t.By is { Length: > 0 } by && by != ModerationActor.ServerId))
        {
            names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var player in players) names[player.PlayerId] = player.Name;
        }

        var open = all.Where(t => t.Reply.Length == 0)
            .OrderBy(t => t.Id)
            .Select(t => ToItem(t, names));
        var resolved = all.Where(t => t.Reply.Length > 0)
            .OrderByDescending(t => t.Resolved ?? DateTime.MinValue)
            .ThenByDescending(t => t.Id)
            .Select(t => ToItem(t, names));

        TicketItem[] items = [.. open, .. resolved];
        int openCount = items.Count(item => item.Reply.Length == 0);
        return new(true, version, true, openCount, items);
    }

    /// <summary>
    /// Maps a stored ticket to its dashboard wire record, resolving non-server responder names when known.
    /// </summary>
    static TicketItem ToItem(SupportTicket t, Dictionary<string, string>? names)
    {
        string by = t.By ?? "";
        string byName = by.Length > 0 && by != ModerationActor.ServerId && names is not null && names.TryGetValue(by, out string? known)
            ? known
            : "";
        return new(t.Id, t.Name, t.Owner, t.Request, t.At, t.Reply, by, byName, t.Resolved, t.Read, t.Details);
    }

    #endregion

    #region Replies

    /// <summary>
    /// Bounded queue of reply submissions waiting for the frame thread.
    /// </summary>
    readonly Channel<(int Id, string Reply, TicketAction Action, TaskCompletionSource<ReplyOutcome> Done)> _pending =
        Channel.CreateBounded<(int, string, TicketAction, TaskCompletionSource<ReplyOutcome>)>(16);

    /// <summary>
    /// Validates and queues a reply to update a ticket as the server.
    /// </summary>
    internal async Task<IResult> Reply(int id, HttpRequest request)
    {
        if (!request.HasJsonContentType() || request.Headers["X-Meitou"] != "admin") return Results.BadRequest();
        if (id <= 0) return Error(StatusCodes.Status400BadRequest, "Invalid ticket number.");

        ReplyBody? body;
        try
        {
            body = await request.ReadFromJsonAsync<ReplyBody>(request.HttpContext.RequestAborted);
        }
        catch (System.Text.Json.JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, "Invalid reply payload.");
        }

        string text = body?.Reply?.Trim() ?? "";
        if (!Enum.TryParse<TicketAction>(body?.Action ?? "Resolve", out var action)
            || action is not (TicketAction.Resolve or TicketAction.Reply or TicketAction.Ask or TicketAction.Reopen
                or TicketAction.Assign or TicketAction.Merge or TicketAction.Link)) return Results.BadRequest();

        if (text.Length == 0 && action is not (TicketAction.Assign or TicketAction.Reopen))
            return Error(StatusCodes.Status400BadRequest, "Reply cannot be empty.");
        if (text.Length > TicketPage.Limit) return Error(StatusCodes.Status400BadRequest, "Reply is too long.");

        var done = new TaskCompletionSource<ReplyOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.Writer.TryWrite((id, text, action, done))) return Error(StatusCodes.Status503ServiceUnavailable, "Server busy. Try again.");

        var outcome = await done.Task.WaitAsync(request.HttpContext.RequestAborted);
        return outcome.Snapshot is { } snapshot
            ? Results.Json(snapshot)
            : Error(outcome.Status, outcome.Error ?? "Could not save reply.");
    }

    /// <summary>
    /// Runs queued replies and refreshes the published snapshot on the frame thread.
    /// </summary>
    internal void Poll()
    {
        for (int i = 0; i < 4 && _pending.Reader.TryRead(out var item); i++)
            item.Done.SetResult(ChangeOnFrame(item.Id, item.Reply, item.Action));

        Refresh();
    }

    /// <summary>
    /// Stop accepting replies and cancel pending callers during shutdown.
    /// </summary>
    public void Dispose()
    {
        _pending.Writer.TryComplete();
        while (_pending.Reader.TryRead(out var item)) item.Done.TrySetCanceled();
    }

    /// <summary>
    /// Checks ticket state and applies changes atomically on the tick thread so clients receive live updates.
    /// </summary>
    ReplyOutcome ChangeOnFrame(int id, string text, TicketAction action)
    {
        if (!hub.TicketsEnabled) return new(StatusCodes.Status404NotFound, "Tickets are not enabled on this server.", null);

        var all = hub.Tickets;
        if (all is null) return new(StatusCodes.Status503ServiceUnavailable, "Ticket history unavailable. Try again.", null);

        var existing = all.FirstOrDefault(t => t.Id == id);
        if (existing is null) return new(StatusCodes.Status404NotFound, "Ticket not found.", null);
        if (hub.ResolveTicket(id, text, action) is null)
        {
            Refresh();
            return new(StatusCodes.Status409Conflict, "Ticket update failed. Please try again.", null);
        }

        Refresh();
        return new(StatusCodes.Status200OK, null, _snapshot);
    }

    /// <summary>
    /// Returns a JSON error object with the given HTTP status code.
    /// </summary>
    static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    #endregion
}
