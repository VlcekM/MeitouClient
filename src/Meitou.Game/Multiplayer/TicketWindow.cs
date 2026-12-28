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

        _page = null;
        _saving = _failed = _compose = false;
    }

    /// <summary>
    /// Replace the page without attaching a moderator's draft to a different player.
    /// </summary>
    void Receive(TicketPage page)
    {
        bool moved = _page?.Id != page.Id;
        _page = page;
        if (page.Result != TicketResult.Update)
        {
            _saving = false;
            _failed = page.Result == TicketResult.Failed;
        }

        if (moved || page.Result == TicketResult.Saved)
        {
            _compose = false;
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
        _failed = _connection?.SendTicket(action, id, text) != true;
        _saving = !_failed && action is TicketAction.Submit or TicketAction.Resolve;
    }

    #endregion

    #region Support form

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
    /// Whether the player chose to write another request after a resolution.
    /// </summary>
    bool _compose;

    /// <summary>
    /// The server advertises support by sending the first page when it seats the player.
    /// </summary>
    public bool Offered => _page is not null && _connection?.IsAdmin == _page.Admin;

    /// <summary>
    /// The moderator sees the queue size. Players see a dot until they read the reply.
    /// </summary>
    public string Caption => _page switch
    {
        { Admin: true } page => Loc.Tr("Tickets ({1})", page.Open),
        { Unread: true } => Loc.Tr("Admin help •"),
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

        switch (e.Widget)
        {
            case "PreviousTicket" when page.Previous > 0:
                Send(TicketAction.Show, page.Previous);
                break;
            case "NextTicket" when page.Next > 0:
                Send(TicketAction.Show, page.Next);
                break;
            case "SubmitTicket" when page.Admin && page.Id > 0:
                Send(TicketAction.Resolve, page.Id, Draft);
                break;
            case "SubmitTicket" when !page.Admin && page.Open == 0:
                if (_compose || page.Id == 0) Send(TicketAction.Submit, 0, Draft);
                else _compose = true;
                break;
        }
    }

    /// <summary>
    /// Displays one ticket at a time. Navigation is locked while a draft is being edited.
    /// </summary>
    public void Bind(UiBindings b)
    {
        b.Text["CloseButton"] = Loc.Tr("Close");
        FrontendScreens.Enable(b, "CloseButton");
        if (!Offered || _page is not { } page) return;

        b.Text["lbTitle"] = Caption;
        if (_failed) b.Text["TicketError"] = Loc.Tr("Ticket update failed. Please try again.");

        bool compose = !page.Admin && (page.Id == 0 || _compose);
        if (!compose) BindTicket(b, page);

        bool edit = compose || page.Admin && page.Id != 0;
        if (edit) BindEditor(b, compose);
        else b.Hidden.Add(Editor);

        bool canMove = !_saving && !compose && Draft.Length == 0;
        BindButton(b, "PreviousTicket", Loc.Tr("Previous"), page.Previous != 0 && !compose, canMove);
        BindButton(b, "NextTicket", Loc.Tr("Next"), page.Next != 0 && !compose, canMove);

        string submit = page.Admin ? Loc.Tr("Reply and resolve")
            : compose ? Loc.Tr("Send ticket")
            : Loc.Tr("New ticket");
        BindButton(b, "SubmitTicket", submit, edit || !page.Admin && page.Open == 0, !_saving && (!edit || !string.IsNullOrWhiteSpace(Draft)));
    }

    /// <summary>
    /// Displays the saved request and answer without interpreting player-supplied colour tags.
    /// </summary>
    static void BindTicket(UiBindings b, TicketPage page)
    {
        if (page.Id == 0)
        {
            b.Text["TicketStatus"] = Loc.Tr("No open tickets");
            return;
        }

        string status = page.Reply.Length == 0 ? Loc.Tr("Open") : Loc.Tr("Resolved");
        b.Text["TicketStatus"] = Loc.Tr("#{1} · {2} · {3}", page.Id, page.Name.Replace("#", "##"), status);
        b.Text["TicketText"] = page.Request.Replace("#", "##");
        if (page.Reply.Length == 0) return;

        b.Text["TicketLabel"] = Loc.Tr("Admin reply");
        b.Text["TicketReply"] = page.Reply.Replace("#", "##");
    }

    /// <summary>
    /// Gives new requests the whole panel. Admins keep the request above the reply box.
    /// </summary>
    void BindEditor(UiBindings b, bool compose)
    {
        b.Hidden.Add("TicketReply");
        if (!compose)
        {
            b.Text["TicketLabel"] = Loc.Tr("Admin reply");
            return;
        }

        b.Hidden.UnionWith(["TicketText", "TicketLabel"]);
        b.Text["TicketStatus"] = Loc.Tr("What do you need help with?");
        var editor = player.FaithfulScreens.Layout(Screen).Widgets.First(w => w.Name == Editor);
        b.RelativePositions[editor] = new(0.04f, 0.18f, 0.92f, 0.60f);
    }

    /// <summary>
    /// Shows the relevant actions and activates only those available now.
    /// </summary>
    static void BindButton(UiBindings b, string name, string label, bool visible, bool enabled)
    {
        if (!visible) b.Hidden.Add(name);
        else if (enabled) FrontendScreens.Enable(b, name);
        b.Text[name] = label;
    }

    #endregion
}
