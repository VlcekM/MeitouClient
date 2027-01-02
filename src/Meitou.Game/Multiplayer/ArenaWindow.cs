using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Shared tournament desk and live spectator board for both HUDs.
/// </summary>
sealed class ArenaWindow(PlayerInterface player)
{
    #region Window

    /// <summary>
    /// Registered modal.
    /// </summary>
    internal const string Screen = "arena";

    /// <summary>
    /// Rows per page.
    /// </summary>
    internal const int Rows = 7;

    /// <summary>
    /// Current moderator form, if any.
    /// </summary>
    internal ArenaForm? Form { get; private set; }

    /// <summary>
    /// Selected board and paging offset.
    /// </summary>
    int _tab, _offset;

    /// <summary>
    /// Current spectator choice and previous personal assignment, so a new call can direct the viewer to their pit.
    /// </summary>
    int _pit, _assigned;

    /// <summary>
    /// Follow the selected matchup across page boundaries without overriding manual page turns on every frame.
    /// </summary>
    int _matchPage = -1;

    /// <summary>
    /// Native HUD and Faithful share the same modal lifetime.
    /// </summary>
    internal bool IsOpen => player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// A snapshot can disappear when the Hub is downgraded.
    /// </summary>
    internal ArenaBoard? Read()
    {
        if (player.Viewer.Projects is not { Arena: { Pits.Length: > 0 } view } projects)
        {
            Form = null;
            return null;
        }

        Refresh(projects);
        if (Form != null && (!player.Session.MayCheat || !Form.Current(view))) Form = null;

        if (Form == null && projects.ArenaPit != _assigned)
        {
            _assigned = projects.ArenaPit;
            if (_assigned > 0) SelectPit(_assigned);
        }

        var pit = view.Pits.FirstOrDefault(p => p.Number == _pit) ?? view.Pits[0];
        _pit = pit.Number;
        int page = _tab == 0 && pit.First > 0 ? Array.IndexOf(view.Pairs, pit.First) / (2 * Rows) : -1;
        if (page >= 0 && page != _matchPage) _offset = page * Rows;

        _matchPage = page;
        var board = new ArenaBoard(view, pit, _tab, _offset);
        _offset = board.Start;
        return board;
    }

    /// <summary>
    /// Selecting a pit also finds its pair on the bracket, including the eighth call beyond the first seven rows.
    /// </summary>
    void SelectPit(int number)
    {
        _pit = number;
        if (_tab == 5) _offset = 0;
        _matchPage = -1;
    }

    /// <summary>
    /// Close through the registered host so gameplay input resumes.
    /// </summary>
    internal void Close()
    {
        Form = null;
        _pending = null;
        player.FaithfulScreens.Close(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Open from the Hub, chat or the debug menu.
    /// </summary>
    internal void Open()
    {
        if (player.Viewer.Projects?.Arena is not { } view) return;

        if (player.HubWindow.IsOpen) player.HubWindow.Close();
        _offset = 0;
        _tab = view.Phase == "open" ? 1 : 0;
        _assigned = 0;
        SelectPit(Selected() is { } actor ? Nearby(view, actor, out _) : 1);
        _pending = null;
        _notice = "";
        Form = null;
        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Supply the original widget tree with the current page.
    /// </summary>
    internal void Bind(UiBindings b) => FaithfulArena.Bind(b, this, Read(), player.Viewer.Projects, player.Session.MayCheat);

    #endregion

    #region Feedback

    /// <summary>
    /// Acknowledgement value at the time of dispatch. Keep navigation responsive while awaiting the server.
    /// </summary>
    int? _pending;

    /// <summary>
    /// Jump to the updated list on success unless the viewer moved to a different page in the meantime.
    /// </summary>
    int? _destination;

    /// <summary>
    /// Last message and its expiry in monotonic milliseconds.
    /// </summary>
    string _notice = "";

    /// <summary>
    /// Wall time keeps the UI responsive even when the simulation is paused.
    /// </summary>
    long _until;

    /// <summary>
    /// Emphasize errors in the native footer.
    /// </summary>
    bool _error;

    /// <summary>
    /// Show who will act, and distinguish a tournament registration from a ranked queue position.
    /// </summary>
    internal string Caption(ProgressionView view)
    {
        string membership = ArenaBoard.Membership(view);
        if (view.ArenaPit > 0) membership = ArenaBoard.Label(view.ArenaPit) + (membership.Length > 0 ? "   /   " + membership : "");
        string actor = Selected()?.Name ?? Loc.Tr("Select one fighter");
        return membership.Length > 0 ? membership + "   /   " + actor : Loc.Tr("Actions") + "   /   " + actor;
    }

    /// <summary>
    /// Show feedback inside the modal, where chat is obscured.
    /// </summary>
    internal (string Text, bool Error) Status => _notice.Length > 0 && Environment.TickCount64 < _until
        ? (_notice, _error) : (ArenaBoard.Location(player.Viewer.Projects), false);

    /// <summary>
    /// Keep a short response in the footer.
    /// </summary>
    void Notice(string text, bool error = true)
    {
        _notice = text.TrimEnd('.', '。');
        _error = error;
        _until = Environment.TickCount64 + 5000;
        if (!IsOpen && error) player.Chat.Log.Notice(text);
    }

    /// <summary>
    /// A successful application closes the editor. Rejected edits stay available for correction.
    /// </summary>
    void Refresh(ProgressionView view)
    {
        if (_pending is not { } previous) return;
        if (previous == view.ArenaReply && Environment.TickCount64 < _until) return;

        _pending = null;
        if (previous == view.ArenaReply) Notice(Loc.Tr("No response from server"));
        else if (view.ArenaReply < 0) Notice(Loc.Tr("Arena request declined"));
        else
        {
            Form = null;
            if (_destination is { } tab)
            {
                _matchPage = -1;
                _tab = tab;
                _offset = tab == 1 && view.ArenaNumber > 0 ? (view.ArenaNumber - 1) / Rows * Rows : 0;
            }

            Notice(Loc.Tr("Completed"), false);
        }
    }

    #endregion

    #region Actions

    /// <summary>
    /// Route chat, the local control channel and both desks through the same permission checks.
    /// </summary>
    internal void Send(string action, ArenaPitView? target = null)
    {
        if (action.Length == 0)
        {
            Open();
            return;
        }

        if (action == "spar")
        {
            Spar();
            return;
        }

        if (IsOpen && _pending != null) return;
        if (action is "join" or "ready" or "leave" or "queue" or "unqueue" or "unregister" or "1" or "2" or "3")
        {
            if (!Order(action)) return;
        }
        else
        {
            if (!player.Session.MayCheat) return;

            string command = target == null ? action : "pit " + target.Number + " " + target.First + " " + target.Second + " " + action;
            player.Session.Enqueue(new ArenaAdmin(command) { Tick = player.Session.CommandTick });
        }

        if (!IsOpen) return;

        _destination = action.Split(' ', 2)[0] switch
        {
            "create" or "join" or "npc" or "swap" or "remove" or "unregister" => 1,
            "queue" or "unqueue" => 5,
            "start" or "ready" or "resume" or "replay" => 0,
            "win" or "dq" => 2,
            _ => null,
        };
        _pending = player.Viewer.Projects?.ArenaReply;
        Notice(Loc.Tr("Waiting"), false);
    }

    /// <summary>
    /// Leave and concede remain available if the player loses control of the fighter.
    /// </summary>
    bool Order(string action)
    {
        var id = CharacterId.None;
        if (action is not ("leave" or "unqueue" or "unregister"))
        {
            if (Selected() is not { } actor)
            {
                Notice(Loc.Tr("Select a character first."));
                return false;
            }

            if (action != "join" && !InRing(actor, out _, out _))
            {
                Notice(IsOpen ? Loc.Tr("Move your fighter into pit {1}", _pit) : Loc.Tr("Move your fighter inside the arena."));
                return false;
            }

            id = actor.Id;
        }

        player.Say(new ArenaOrder(action, id) { Tick = player.Session.CommandTick });
        return true;
    }

    /// <summary>
    /// Match the standing fighter requirement before issuing an order.
    /// </summary>
    CharacterSnapshot? Selected() => player.Selected().FirstOrDefault(c =>
        c is { IsPlayer: true, Animal: false, Down: false, Prison: null, CarriedBy.IsNone: true } && c.Body is not { Dead: true });

    /// <summary>
    /// Pick the court under the selected fighter when opening the board.
    /// </summary>
    int Nearby(ArenaView view, CharacterSnapshot actor, out Vector3 centre)
    {
        centre = default;
        var hub = player.Session.CurrentSnapshot.Sites.FirstOrDefault(s => s.Id == HubWorks.Hub);
        if (hub.Id == null) return 0;

        foreach (var pit in view.Pits)
        {
            var position = HubArena.Centre(hub.Position, pit.Number);
            if (!HubWorks.InRange(actor.Position, position, HubArena.Radius(pit.Number))) continue;

            centre = position;
            return pit.Number;
        }

        return 0;
    }

    /// <summary>
    /// Watching a different pit cannot sign a fighter up there. Chat commands use the actual location.
    /// </summary>
    bool InRing(CharacterSnapshot actor, out Vector3 centre, out float radius)
    {
        centre = default;
        radius = 0;
        if (player.Viewer.Projects?.Arena is not { } view) return false;

        int number = Nearby(view, actor, out centre);
        if (number == 0 || IsOpen && number != _pit) return false;

        radius = HubArena.Radius(number);
        return true;
    }

    /// <summary>
    /// Move only the spectator camera, leaving the squad and its orders alone.
    /// </summary>
    void ViewPit(int number)
    {
        var hub = player.Session.CurrentSnapshot.Sites.FirstOrDefault(s => s.Id == HubWorks.Hub);
        if (hub.Id == null) return;

        var position = HubArena.Centre(hub.Position, number);
        position.Y = player.Ground(position.X, position.Z);
        Close();
        player.FocusPosition(position);
    }

    /// <summary>
    /// Offer the nearest eligible character in the circle a normal spar. The recipient still sees the invitation and combat comparison.
    /// </summary>
    void Spar()
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (player.SelectedIds().Count != 1 || Selected() is not { } actor)
        {
            Notice(Loc.Tr("Select one fighter"));
            return;
        }

        if (!InRing(actor, out var centre, out float radius))
        {
            Notice(IsOpen ? Loc.Tr("Move your fighter into pit {1}", _pit) : Loc.Tr("Move your fighter inside the arena."));
            return;
        }

        var candidates = snapshot.Characters
            .Where(c => c.IsPlayer && HubWorks.InRange(c.Position, centre, radius))
            .OrderBy(c => Vector3.DistanceSquared(actor.Position, c.Position));
        foreach (var target in candidates)
        {
            if (player.ContextMenuWindow.SparVerb(target) is not { } offer) continue;

            player.Confirm(Loc.Tr("Arena"), Loc.Tr(offer.Caption) + " / " + MyGuiColours.Literal(target.Name), () =>
            {
                offer.Give();
                Notice(Loc.Tr(offer.Caption) + " / " + target.Name, false);
            });
            return;
        }

        Notice(Loc.Tr("No sparring partner in the ring."));
    }

    /// <summary>
    /// Faithful actions include the widget id of the edit box that changed.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Action != "text") Activate(e.Action);
        else if (Form != null)
        {
            for (int i = 0; i < Form.Fields.Length; i++)
                if (e.Widget == "Field" + i && Form.Fields[i].Choice == null) Form.Fields[i].Value = e.Text;
        }
    }

    /// <summary>
    /// Navigation stays local. Only currently displayed player or referee actions can send orders.
    /// </summary>
    internal void Activate(string key)
    {
        if (key == "CloseButton") Close();
        else if (key == "Hub")
        {
            Close();
            player.HubWindow.Open();
        }
        else if (Read() is { } board && player.Viewer.Projects is { } projects)
        {
            if (Form != null) Edit(key, Form, board.View);
            else if (key == "ViewPit") ViewPit(board.Pit.Number);
            else if (key.StartsWith("Pit", StringComparison.Ordinal) && int.TryParse(key.AsSpan(3), out int number))
            {
                if (board.View.Pits.Any(p => p.Number == number)) SelectPit(number);
            }
            else if (key.StartsWith("Page", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int tab))
            {
                _destination = null;
                _matchPage = -1;
                _tab = tab;
                _offset = 0;
            }
            else if (key == "PreviousPage") _offset = Math.Max(0, _offset - Rows);
            else if (key == "NextPage") _offset += Rows;
            else if (_pending == null) Choose(key, board, projects);
        }
    }

    /// <summary>
    /// Open a form for actions that need settings or targets. Direct actions retain their server-side validation.
    /// </summary>
    void Choose(string key, ArenaBoard board, ProgressionView projects)
    {
        var choice = board.Choices(projects).FirstOrDefault(c => c.Key == key);
        if (choice.Key != null)
        {
            if (key is "leave" or "unregister") Confirm(key, choice.Text, board.View, key == "leave" ? board.Pit : null);
            else if (key is "1" or "2" or "3" && projects.HouseWait > 0)
                Notice(Loc.Tr("Waiting") + "   " + projects.HouseWait + " s");
            else Send(key);
            return;
        }

        if (!player.Session.MayCheat) return;

        var option = board.Referee().FirstOrDefault(c => c.Key == key);
        if (option.Key == null) return;

        if (key == "start" && board.View.Roster.Length < 2) Notice(Loc.Tr("Add at least two fighters to start"));
        else if (key == "start" && board.View.Pits.Any(p => p.Left.Length > 0)) Notice(Loc.Tr("In progress"));
        else if (key == "cancel") Confirm(key, Loc.Tr("Cancel tournament"), board.View);
        else if (key == "replay") Send("replay", board.Pit);
        else if (ArenaForm.Open(key, option.Text, board.View, board.Pit) is { } form)
        {
            Form = form;
            _notice = "";
            for (int i = 0; i < form.Fields.Length; i++)
                player.FaithfulScreens.SetText(Screen, "Field" + i, form.Fields[i].Value);
        }
        else Send(key);
    }

    /// <summary>
    /// Handle a field selector, cancel or validated submission.
    /// </summary>
    void Edit(string key, ArenaForm form, ArenaView view)
    {
        if (key == "Back") Form = null;
        else if (_pending != null) return;
        else if (key == "Submit" && form.Command() is { } command)
        {
            if (form.Confirm) Confirm(command, form.Title + "   " + form.Fields[0].Choice, view, form.Pair);
            else Send(command);
        }
        else
        {
            for (int i = 0; i < form.Fields.Length; i++)
            {
                if (key == "Less" + i) form.Fields[i].Step(-1);
                if (key == "More" + i) form.Fields[i].Step(1);
            }
        }
    }

    /// <summary>
    /// Never apply a confirmation to another draw, roster or called pair.
    /// </summary>
    void Confirm(string action, string label, ArenaView original, ArenaPitView? pit = null)
    {
        player.Confirm(Loc.Tr("Arena"), MyGuiColours.Literal(label) + "?", () =>
        {
            if (!IsOpen || player.Viewer.Projects?.Arena is not { } current) return;
            if (current.Name != original.Name || current.Phase != original.Phase || !current.Roster.SequenceEqual(original.Roster)
                || pit != null && !ArenaForm.SamePair(original, current, pit))
            {
                Notice(Loc.Tr("Arena request declined"));
                return;
            }

            Send(action, pit);
        });
    }

    #endregion
}
