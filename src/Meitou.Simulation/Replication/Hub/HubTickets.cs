using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Private dedicated server inbox. Admins browse open requests oldest first. Players browse only their own history, newest first.
/// </summary>
sealed class HubTickets(HubSettings settings, HubReplies replies)
{
    /// <summary>
    /// Absent on hosts without a dedicated inbox.
    /// </summary>
    readonly TicketStore? _store = settings.TicketFile is { } path ? new(path, settings.Store) : null;

    /// <summary>
    /// Whether this hub stores player tickets.
    /// </summary>
    public bool Enabled => _store is not null;

    /// <summary>
    /// Incremented whenever a ticket is created, resolved or acknowledged.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Returns every stored ticket oldest first, or null when the inbox is disabled or unreadable.
    /// </summary>
    public IReadOnlyList<SupportTicket>? All() => _store?.Load();

    /// <summary>
    /// Resolves an open ticket from the server's operator dashboard and refreshes online viewers.
    /// </summary>
    public SupportTicket? ChangeAsServer(IReadOnlyList<HubClient> clients, int id, string text, TicketAction action)
    {
        if (_store is null || id <= 0) return null;

        var saved = _store.Change(action, ModerationActor.ServerId, ModerationActor.Server.Name, admin: true, id, text);
        if (saved is null) return null;

        Version++;
        if (action == TicketAction.Resolve) NotifyResolved(ModerationActor.Server.Name, saved);
        Publish(sender: null, clients, saved, action);
        return saved;
    }

    /// <summary>
    /// Rebuilds the visible page at join or after a role change.
    /// </summary>
    public void Refresh(HubClient client)
    {
        client.TicketId = 0;
        Show(client, TicketResult.Update);
    }

    /// <summary>
    /// Processes a seated login's request. The client never supplies the target player or the admin flag.
    /// </summary>
    public void Receive(HubClient client, IReadOnlyList<HubClient> clients, WireReader reader)
    {
        if (_store is null || client.Phase != ClientPhase.Active || client.PlayerId is not { } owner) return;

        var action = (TicketAction)reader.ReadByte();
        long number = reader.ReadVarInt();
        if (number is < 0 or > int.MaxValue) return;

        int id = (int)number;
        string text = reader.ReadString() ?? "";
        if (action == TicketAction.Show)
        {
            client.TicketId = id;
            Show(client, TicketResult.Update);
            return;
        }

        string context = action == TicketAction.Submit ? Context(client, reader) : "";
        if (action == TicketAction.Assign && client.IsAdmin) text = client.PlayerName ?? "";

        var saved = _store.Change(action, owner, client.PlayerName ?? "", client.IsAdmin, id, text, context);
        if (saved is null)
        {
            Show(client, TicketResult.Failed);
            return;
        }

        Version++;
        if (action == TicketAction.Submit) settings.Notify?.Invoke(new(saved.At, saved.Id, saved.Name, Reason: saved.Request));
        else if (action == TicketAction.Resolve) NotifyResolved(client.PlayerName ?? "", saved);
        Publish(client, clients, saved, action);
    }

    /// <summary>
    /// Use the seated identity for clan information and keep client diagnostics separate from the request.
    /// </summary>
    static string Context(HubClient client, WireReader reader)
    {
        string selection = HubModeration.OneLine(reader.ReadString() ?? "", 2000);
        return $"Clan: {client.Seat?.Faction.Index} {client.Seat?.Faction.FactionName} · Seat: {client.Seat?.Id} · {selection}";
    }

    /// <summary>
    /// Emits the resolution notice carrying the original ticket details, answering admin name and reply text.
    /// </summary>
    void NotifyResolved(string actor, SupportTicket saved) =>
        settings.Notify?.Invoke(new(saved.At, saved.Id, saved.Name, actor, saved.Request) { Reply = saved.Reply });

    /// <summary>
    /// Refreshes the sender and viewers affected by the change without disturbing another moderator's selection.
    /// </summary>
    void Publish(HubClient? sender, IReadOnlyList<HubClient> clients, SupportTicket saved, TicketAction action)
    {
        if (sender is not null)
        {
            if (action == TicketAction.Submit) sender.TicketId = saved.Id;
            Show(sender, action == TicketAction.Read ? TicketResult.Update : TicketResult.Saved);
            if (action == TicketAction.Read) return;
        }

        foreach (var other in clients)
        {
            if (other == sender || !other.IsAdmin && other.PlayerId != saved.Owner) continue;

            if (!other.IsAdmin) other.TicketId = saved.Id;
            Show(other, TicketResult.Update);
        }
    }

    /// <summary>
    /// Filters before choosing a ticket, its neighbours and counts. An inaccessible number behaves like a missing one.
    /// </summary>
    void Show(HubClient client, TicketResult result)
    {
        if (_store is null || client.Phase != ClientPhase.Active || client.PlayerId is null) return;

        var all = _store.Load();
        if (all is null) result = TicketResult.Failed;

        bool admin = client.IsAdmin;
        var list = all ?? [];
        var visible = Visible(list, client.PlayerId, admin);
        int i = Math.Max(0, visible.FindIndex(t => t.Id == client.TicketId));
        var ticket = visible.Count == 0 ? null : visible[i];
        client.TicketId = ticket?.Id ?? 0;
        int previous = i > 0 ? visible[i - 1].Id : 0;
        int next = i + 1 < visible.Count ? visible[i + 1].Id : 0;
        int open = admin ? list.Count(t => t.Reply.Length == 0) : visible.Count(t => t.Reply.Length == 0);
        bool unread = !admin && ticket is { Unread: true };
        IReadOnlyList<TicketListEntry> items = admin ? BuildItems(visible) : [];

        replies.Ticket(client, new(admin, open, previous, next, client.TicketId, ticket?.Name ?? "", ticket?.Request ?? "",
            ticket?.Reply ?? "", unread, result)
        {
            Items = items,
            Server = settings.TicketServer,
            Context = admin ? ticket?.Details.Context ?? "" : "",
            Assignee = admin ? ticket?.Details.Assignee ?? "" : "",
            Waiting = ticket?.Details.Waiting ?? false,
            Messages = ticket?.Details.Messages ?? [],
        });
    }

    /// <summary>
    /// The queue or the player's own requests, in browsing order. Admins see open tickets oldest first, then resolved newest first.
    /// </summary>
    static List<SupportTicket> Visible(IReadOnlyList<SupportTicket> all, string owner, bool admin)
    {
        if (!admin)
            return [.. all.Reverse()
                .Where(t => t.Owner == owner)];

        var open = all.Where(t => t.Reply.Length == 0)
            .OrderBy(t => t.Id);
        var resolved = all.Where(t => t.Reply.Length > 0)
            .OrderByDescending(t => t.Resolved ?? DateTime.MinValue)
            .ThenByDescending(t => t.Id);
        return [.. open.Concat(resolved)
            .Take(TicketPage.MaxItems)];
    }

    /// <summary>
    /// Builds compact browser rows for the admin ticket list.
    /// </summary>
    static TicketListEntry[] BuildItems(List<SupportTicket> visible)
    {
        var items = new TicketListEntry[visible.Count];
        for (int i = 0; i < visible.Count; i++)
        {
            var t = visible[i];
            string preview = t.Request.Length <= TicketPage.PreviewLimit
                ? t.Request
                : t.Request[..(TicketPage.PreviewLimit - 1)] + "…";
            items[i] = new(t.Id, t.Name, preview, t.Reply.Length > 0);
        }

        return items;
    }
}
