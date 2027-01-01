using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The dedicated server's support form. Both HUDs share the same screen, edit box and private server responses.
/// </summary>
sealed class TicketWindow(PlayerInterface player)
{
    #region Connection

    /// <summary>
    /// The connection whose private data is on display.
    /// </summary>
    ReplicaConnection? _connection;

    /// <summary>
    /// Latest authorized page from the server.
    /// </summary>
    TicketPage? _page;

    /// <summary>
    /// Whether a save is awaiting confirmation.
    /// </summary>
    bool _saving;

    /// <summary>
    /// Whether the last action failed.
    /// </summary>
    bool _failed;

    /// <summary>
    /// Consume inbox updates even with the form closed, for the menu badge.
    /// </summary>
    public void Poll()
    {
        if (_connection != player.HostMenu.Connection)
        {
            Reset();
            _connection = player.HostMenu.Connection;
        }

        if (_connection is null) return;
        if (_page is not null && _page.Admin != _connection.IsAdmin) Reset();

        while (_connection.TryTakeTicket(out var page))
        {
            if (page is null || page.Admin != _connection.IsAdmin) continue;

            Receive(page);
        }
    }

    /// <summary>
    /// A role change or disconnect must not leave the previous inbox or draft on screen.
    /// </summary>
    void Reset()
    {
        if (IsOpen) Close();
        if (player.FaithfulScreens.IsRegistered(Screen)) Draft = "";

        _request.Reset();
        _page = null;
        _saving = _failed = _compose = false;
        _filter = TicketFilter.All;
    }

    /// <summary>
    /// Replace the page without attaching a moderator's draft to a different player.
    /// </summary>
    void Receive(TicketPage page)
    {
        bool moved = _page?.Id != page.Id;
        if (moved || page.Result == TicketResult.Saved || _page?.Messages.Length != page.Messages.Length || _page?.Reply != page.Reply)
            _part = 0;

        _page = page;
        if (page.Result != TicketResult.Update)
        {
            _saving = false;
            _failed = page.Result == TicketResult.Failed;
        }

        if (moved || page.Result == TicketResult.Saved)
        {
            _compose = false;
            _request.Reset();
            if (player.FaithfulScreens.Focus?.Screen == Screen) player.FaithfulScreens.Blur();
            Draft = "";
        }

        if (IsOpen && page.Unread && !_failed) Send(TicketAction.Read, page.Id);
    }

    /// <summary>
    /// Retains the form on failure, including when the connection's send queue was full.
    /// </summary>
    void Send(TicketAction action, int id, string text = "")
    {
        _failed = _connection?.SendTicket(action, id, text, action == TicketAction.Submit ? _request.Context() : "") != true;
        _saving = !_failed && action is not (TicketAction.Read or TicketAction.Show);
    }

    #endregion

    #region Support form

    /// <summary>
    /// Which tickets the admin browser list displays.
    /// </summary>
    enum TicketFilter
    {
        /// <summary>
        /// Open tickets oldest first, then resolved tickets newest first.
        /// </summary>
        All,

        /// <summary>
        /// Only unresolved tickets.
        /// </summary>
        Open,

        /// <summary>
        /// Only resolved tickets.
        /// </summary>
        Resolved,
    }

    /// <summary>
    /// The modal shared by the Faithful and Meitou painters.
    /// </summary>
    public const string Screen = "tickets";

    /// <summary>
    /// Entry in the multiplayer Esc menu.
    /// </summary>
    public const string Button = "TicketsButton";

    /// <summary>
    /// Multiline request or reply field.
    /// </summary>
    public const string Editor = "TicketBody";

    /// <summary>
    /// Admin ticket browser list widget name.
    /// </summary>
    public const string ListName = "TicketList";

    /// <summary>
    /// Admin browser filter button names.
    /// </summary>
    public const string FilterAllButton = "TicketFilterAll", FilterOpenButton = "TicketFilterOpen", FilterResolvedButton = "TicketFilterResolved";

    /// <summary>
    /// Muted colour for resolved rows in the admin browser list.
    /// </summary>
    const string ResolvedColour = "0.58 0.58 0.58";

    /// <summary>
    /// Relative positions for the admin two-pane layout.
    /// </summary>
    static readonly (string Name, UiRect Rect)[] AdminLayout =
    [
        ("Root", new(0.11f, 0.13f, 0.78f, 0.74f)),
        ("TicketStatus", new(0.48f, 0.095f, 0.49f, 0.06f)),
        ("TicketText", new(0.48f, 0.165f, 0.49f, 0.22f)),
        ("EarlierButton", new(0.48f, 0.39f, 0.14f, 0.065f)),
        ("MessageNumber", new(0.62f, 0.39f, 0.21f, 0.065f)),
        ("LaterButton", new(0.83f, 0.39f, 0.14f, 0.065f)),
        ("TicketLabel", new(0.48f, 0.46f, 0.49f, 0.05f)),
        ("TicketReply", new(0.48f, 0.52f, 0.49f, 0.265f)),
        (Editor, new(0.48f, 0.52f, 0.49f, 0.265f)),
        ("TicketError", new(0.48f, 0.795f, 0.49f, 0.055f)),
        ("PreviousTicket", new(0.03f, 0.86f, 0.14f, 0.095f)),
        ("NextTicket", new(0.18f, 0.86f, 0.14f, 0.095f)),
        ("SubmitTicket", new(0.48f, 0.86f, 0.30f, 0.095f)),
        ("CloseButton", new(0.80f, 0.86f, 0.17f, 0.095f)),
    ];

    /// <summary>
    /// Whether the player chose to write another request after a resolution.
    /// </summary>
    bool _compose;

    /// <summary>
    /// Private incident details, reset on connection and identity changes.
    /// </summary>
    readonly TicketRequest _request = new(player);

    /// <summary>
    /// Distance from the newest message page.
    /// </summary>
    int _part;

    /// <summary>
    /// Active status filter for the admin ticket browser.
    /// </summary>
    TicketFilter _filter = TicketFilter.All;

    /// <summary>
    /// The server advertises support by sending the first page when it seats the player.
    /// </summary>
    public bool Offered => _page is not null && _connection?.IsAdmin == _page.Admin;

    /// <summary>
    /// Private queue name and unread badge for the support menu.
    /// </summary>
    internal string Server => MyGuiColours.Literal(_page?.Server ?? "");

    /// <summary>
    /// The inbox button includes the queue count or unread marker when relevant.
    /// </summary>
    internal bool Attention => _page is { Unread: true } or { Admin: true, Open: > 0 };

    /// <summary>
    /// Open moderation queue count or one unread player conversation.
    /// </summary>
    internal int Count => _page is { Admin: true } page ? page.Open : 1;

    /// <summary>
    /// Moderators open their inbox instead of submitting a new request.
    /// </summary>
    internal bool Moderator => _page is { Admin: true };

    /// <summary>
    /// The moderator sees the queue size. Players see a dot until they read the reply.
    /// </summary>
    public string Caption => _page switch
    {
        { Admin: true } page => Loc.Tr("Tickets ({1})", page.Open),
        { Unread: true } => Loc.Tr("Tickets ({1})", 1),
        _ => Loc.Tr("Admin help"),
    };

    /// <summary>
    /// Whether this window is visible.
    /// </summary>
    bool IsOpen => player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// Current unsent text.
    /// </summary>
    string Draft
    {
        get => player.FaithfulScreens.GetText(Screen, Editor);
        set => player.FaithfulScreens.SetText(Screen, Editor, value);
    }

    /// <summary>
    /// Open on the selected page and acknowledge a visible reply.
    /// </summary>
    public void Open()
    {
        if (!Offered || _page is not { } page) return;

        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
        if (Draft.Length == 0) _compose = false;
        Send(page.Unread ? TicketAction.Read : TicketAction.Show, page.Id);
    }

    /// <summary>
    /// Switch from a bug report without overwriting an existing ticket or draft.
    /// </summary>
    internal void Import(string description)
    {
        Open();
        if (_page is not { Admin: false, Open: 0 } || Draft.Length != 0) return;

        _compose = true;
        if (description.Length <= TicketPage.Limit) Draft = description;
    }

    /// <summary>
    /// Close without dropping the draft.
    /// </summary>
    void Close()
    {
        player.FaithfulScreens.Close(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Dispatches only actions on the current page.
    /// </summary>
    public void Action(MyGuiEvent e)
    {
        if (e.Widget == "CloseButton")
        {
            Close();
            return;
        }

        if (_saving || _page is not { } page || !Offered) return;

        if (Composing(page) && _request.Action(e, Draft)) return;

        switch (e.Widget)
        {
            case "EarlierButton":
                _part++;
                break;
            case "LaterButton":
                _part = Math.Max(0, _part - 1);
                break;
            case "ClaimButton" when page.Admin:
                Send(TicketAction.Assign, page.Id);
                break;
            case "ReplyButton" when page.Admin:
            case "SubmitTicket" when !page.Admin && !Composing(page) && page.Id > 0 && page.Reply.Length == 0:
                if (!string.IsNullOrWhiteSpace(Draft)) Send(TicketAction.Reply, page.Id, Draft);
                break;
            case "SubmitTicket" when page.Admin && page.Reply.Length > 0:
                Send(TicketAction.Reopen, page.Id);
                break;
            case ListName when page.Admin && e.Action == "select":
                if (Draft.Length == 0 && int.TryParse(e.Text, CultureInfo.InvariantCulture, out int id) && id > 0 && id != page.Id)
                    Send(TicketAction.Show, id);
                break;
            case FilterAllButton when page.Admin:
                SetFilter(TicketFilter.All, page);
                break;
            case FilterOpenButton when page.Admin:
                SetFilter(TicketFilter.Open, page);
                break;
            case FilterResolvedButton when page.Admin:
                SetFilter(TicketFilter.Resolved, page);
                break;
            case "PreviousTicket":
                int previous = page.Admin ? AdjacentId(FilteredItems(page), page.Id, -1) : page.Previous;
                if (previous > 0) Send(TicketAction.Show, previous);
                break;
            case "NextTicket":
                int next = page.Admin ? AdjacentId(FilteredItems(page), page.Id, 1) : page.Next;
                if (next > 0) Send(TicketAction.Show, next);
                break;
            case "SubmitTicket" when page.Admin && page.Id > 0 && page.Reply.Length == 0:
                Send(TicketAction.Resolve, page.Id, Draft);
                break;
            case "SubmitTicket" when !page.Admin && page.Open == 0:
                if (!Composing(page)) _compose = true;
                else if (_request.Ready(Draft)) Send(TicketAction.Submit, 0, Draft);
                break;
        }
    }

    /// <summary>
    /// Displays the current ticket and, for admins, the filterable ticket browser list. Navigation is locked while a draft is being edited.
    /// </summary>
    public void Bind(UiBindings b)
    {
        b.Text["CloseButton"] = Loc.Tr("Close");
        FrontendScreens.Enable(b, "CloseButton");
        if (!Offered || _page is not { } page) return;

        b.Text["lbTitle"] = Caption;
        if (_failed) b.Text["TicketError"] = Loc.Tr("Ticket update failed. Please try again.");

        IReadOnlyList<TicketListEntry> filtered = page.Admin ? FilteredItems(page) : [];
        if (page.Admin) BindAdminBrowser(b, page, filtered);
        else b.Hidden.UnionWith([FilterAllButton, FilterOpenButton, FilterResolvedButton, ListName]);

        bool compose = Composing(page);
        _request.Bind(b, compose, Draft);
        if (!compose && page.Id != 0) BindTicket(b, page);
        else b.Hidden.UnionWith(["EarlierButton", "LaterButton", "MessageNumber", "TicketText"]);
        if (page.Admin && page.Id == 0) b.Text["TicketStatus"] = Loc.TrIn("admin", "No tickets found");

        bool open = !compose && page.Id > 0 && page.Reply.Length == 0;
        if (!open && !compose) b.Hidden.Add(Editor);
        b.Hidden.UnionWith(["TicketLabel", "TicketReply"]);
        BindActions(b, page, filtered, compose, open);
    }

    /// <summary>
    /// A new request can only be composed outside the admin inbox.
    /// </summary>
    bool Composing(TicketPage page) => !page.Admin && (page.Id == 0 || _compose);

    /// <summary>
    /// Navigation is disabled while editing, including replies to an open ticket.
    /// </summary>
    void BindActions(UiBindings b, TicketPage page, IReadOnlyList<TicketListEntry> filtered, bool compose, bool open)
    {
        int previous = page.Admin ? AdjacentId(filtered, page.Id, -1) : page.Previous;
        int next = page.Admin ? AdjacentId(filtered, page.Id, 1) : page.Next;
        bool canMove = !_saving && !compose && Draft.Length == 0;
        BindButton(b, "PreviousTicket", Loc.Tr("Previous"), previous != 0 && !compose, canMove);
        BindButton(b, "NextTicket", Loc.Tr("Next"), next != 0 && !compose, canMove);

        string submit = compose ? Loc.Tr("Send private ticket")
            : open && page.Admin ? Loc.Tr("Reply and resolve")
            : open ? Loc.TrIn("admin", "Reply")
            : page.Admin ? Loc.Tr("Reopen")
            : Loc.Tr("New ticket");
        bool enabled = compose ? _request.Ready(Draft) : !open || !string.IsNullOrWhiteSpace(Draft);
        bool show = compose || open || (page.Admin ? page.Id > 0 : page.Open == 0);
        BindButton(b, "SubmitTicket", submit, show, !_saving && enabled);
        BindButton(b, "ReplyButton", Loc.TrIn("admin", "Reply"), page.Admin && open, !_saving && enabled);
        BindButton(b, "ClaimButton", Loc.Tr("Assign to me"), page.Admin && open, !_saving && Draft.Length == 0);
    }

    /// <summary>
    /// Switches the admin browser filter and opens the first matching ticket when the current selection is hidden.
    /// </summary>
    void SetFilter(TicketFilter filter, TicketPage page)
    {
        if (_filter == filter) return;

        _filter = filter;
        if (Draft.Length > 0) return;

        var items = FilteredItems(page);
        if (items.Count > 0 && !items.Any(item => item.Id == page.Id))
            Send(TicketAction.Show, items[0].Id);
    }

    /// <summary>
    /// Returns the admin's tickets matching the active status filter.
    /// </summary>
    List<TicketListEntry> FilteredItems(TicketPage page) => _filter switch
    {
        TicketFilter.Open => [.. page.Items.Where(item => !item.Resolved)],
        TicketFilter.Resolved => [.. page.Items.Where(item => item.Resolved)],
        _ => [.. page.Items],
    };

    /// <summary>
    /// Finds the neighbour ticket id in <paramref name="items"/> relative to <paramref name="currentId"/>, or zero when at the edge.
    /// </summary>
    static int AdjacentId(IReadOnlyList<TicketListEntry> items, int currentId, int step)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Id != currentId) continue;

            int target = i + step;
            return target >= 0 && target < items.Count ? items[target].Id : 0;
        }

        return 0;
    }

    /// <summary>
    /// Arranges the two-pane admin layout and binds the filter tabs and ticket browser table.
    /// </summary>
    void BindAdminBrowser(UiBindings b, TicketPage page, IReadOnlyList<TicketListEntry> items)
    {
        var layout = player.FaithfulScreens.Layout(Screen);
        foreach (var (name, rect) in AdminLayout)
            if (layout.Widgets.FirstOrDefault(w => w.Name == name) is { } widget) b.RelativePositions[widget] = rect;

        BindFilterButton(b, FilterAllButton, Loc.TrIn("admin", "All"), _filter == TicketFilter.All);
        BindFilterButton(b, FilterOpenButton, Loc.TrIn("admin", "Open"), _filter == TicketFilter.Open);
        BindFilterButton(b, FilterResolvedButton, Loc.TrIn("admin", "Resolved"), _filter == TicketFilter.Resolved);

        float scale = player.UiScale;
        b.Columns[ListName] =
        [
            new("#", 76 * scale),
            new(Loc.Tr("Player"), 108 * scale),
            new(Loc.Tr("Status"), 74 * scale),
            new(Loc.TrIn("admin", "Request"), 120 * scale, MyGuiResizingPolicy.Fill),
        ];

        var rows = new List<UiListItem>(items.Count);
        int selected = -1;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Id == page.Id) selected = i;

            string key = item.Id.ToString(CultureInfo.InvariantCulture);
            string idText = "#" + key;
            string name = MyGuiColours.Literal(item.Name);
            string status = item.Resolved ? Loc.TrIn("admin", "Resolved") : Loc.TrIn("admin", "Open");
            string preview = MyGuiColours.Literal(item.Preview);
            string[] cells = [idText, name, status, preview];
            string[] sortKeys =
            [
                item.Id.ToString("D10", CultureInfo.InvariantCulture),
                item.Name.ToLowerInvariant(),
                item.Resolved ? "1" : "0",
                item.Preview.ToLowerInvariant(),
            ];
            rows.Add(new(key, idText, cells, sortKeys, item.Resolved ? ResolvedColour : null));
        }

        b.Lists[ListName] = rows;
        b.SelectedItems[ListName] = selected;
    }

    /// <summary>
    /// Binds one toggle button in the admin filter bar.
    /// </summary>
    static void BindFilterButton(UiBindings b, string name, string label, bool selected)
    {
        b.Text[name] = label;
        FrontendScreens.Enable(b, name);
        b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = selected ? "true" : "false" };
    }

    /// <summary>
    /// Displays the saved request and answer without interpreting player-supplied colour tags.
    /// </summary>
    void BindTicket(UiBindings b, TicketPage page)
    {
        string status = page.Reply.Length > 0 ? Loc.TrIn("admin", "Resolved")
            : page.Waiting ? Loc.Tr("Awaiting player")
            : page.Assignee.Length > 0 ? MyGuiColours.Literal(page.Assignee)
            : Loc.TrIn("admin", "Open");
        b.Text["TicketStatus"] = Loc.Tr("#{1} · {2} · {3}", page.Id, MyGuiColours.Literal(page.Name), status);

        var parts = Conversation(page);
        _part = Math.Clamp(_part, 0, parts.Count - 1);
        int current = parts.Count - _part;
        b.Text["TicketText"] = MyGuiColours.Literal(parts[current - 1]);
        b.Text["MessageNumber"] = FormattableString.Invariant($"{current} / {parts.Count}");
        BindButton(b, "EarlierButton", Loc.Tr("Previous"), parts.Count > 1, current > 1);
        BindButton(b, "LaterButton", Loc.Tr("Next"), parts.Count > 1, current < parts.Count);
    }

    /// <summary>
    /// Page long messages and private diagnostics separately. Preserve chronological order.
    /// </summary>
    static List<string> Conversation(TicketPage page)
    {
        var parts = new List<string>();
        if (page.Context.Length > 0) Add(Loc.Tr("Details"), page.Context);
        Add(Loc.TrIn("admin", "Request"), page.Request);
        foreach (var m in page.Messages) Add(m.Admin ? Loc.Tr("Admin reply") : Loc.Tr("Player"), m.Text);
        if (page.Reply.Length > 0) Add(Loc.Tr("Admin reply"), page.Reply);
        return parts;

        void Add(string speaker, string text)
        {
            const int size = 140;
            for (int i = 0; i < text.Length; i += size)
                parts.Add($"{speaker}\n{text.Substring(i, Math.Min(size, text.Length - i))}");
        }
    }

    /// <summary>
    /// Shows the relevant actions and activates only those available now.
    /// </summary>
    static void BindButton(UiBindings b, string name, string label, bool visible, bool enabled)
    {
        if (!visible) b.Hidden.Add(name);
        else if (enabled) FrontendScreens.Enable(b, name);
        else b.Disabled.Add(name);
        b.Text[name] = label;
    }

    #endregion
}
