using System.Numerics;
using System.Text;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using EngineKey = Meitou.Game.Host.Input.Key;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The text chat of a game playing on a server (docs/replication.md "Chat"): its lines (<see cref="ChatLog"/>) and the message being typed. The open
/// chat key (<see cref="InputAction.OpenChat"/>, Enter) starts typing when no modal window or text box has the keys and no window's own key took it; while typing every key is the chat's
/// (the game's shortcuts wait): Enter sends, Tab and Shift+Tab complete an <c>@</c> name (<see cref="ChatCompletion"/>, Down and Up too, the names offered in a
/// drop-down) or else change the channel, Esc
/// cancels, the wheel and page keys scroll back. <c>/players</c>, <c>/unstuck</c>, <c>/help</c>, <c>/ignore</c>, <c>/unignore</c> and <c>/ignored</c> are
/// this player's own and never reach the server as chat; <c>@location</c> is filled in before sending (<see cref="ChatLocation"/>). Both UI styles draw it
/// (<see cref="FaithfulChatPanel"/>, <see cref="MeitouChatPanel"/>).
/// </summary>
sealed class ChatBox(PlayerInterface player)
{
    #region Typing

    /// <summary>
    /// The message being typed.
    /// </summary>
    readonly StringBuilder _draft = new();

    /// <summary>
    /// Where the caret is in the draft (a UTF-16 index, never inside a surrogate pair).
    /// </summary>
    int _caret;

    /// <summary>
    /// Whether the next typed character is the open key's own (a letter bound to open the chat) and is dropped; any key clears it.
    /// </summary>
    bool _swallowChar;

    /// <summary>
    /// How many lines back from the newest the scrollback shows: the line drawn at its bottom.
    /// </summary>
    int _scroll;

    /// <summary>
    /// The most lines the scrollback goes back, as the panel drawing it last reported (<see cref="LimitScroll"/>); null for the newest
    /// <see cref="ChatLog.ShownLines"/> at the top, the page the Faithful panel shows.
    /// </summary>
    int? _scrollLimit;

    /// <summary>
    /// The high half of a surrogate pair typed, waiting for its low half; null when none.
    /// </summary>
    char? _high;

    /// <summary>
    /// Tab completion of <c>@</c> names in the draft.
    /// </summary>
    readonly ChatCompletion _completion = new();

    /// <summary>
    /// The lines.
    /// </summary>
    public ChatLog Log { get; } = new(text => player.MessageRoller.QueueNotice(text, false, null, announcement: true));

    /// <summary>
    /// The pings: the sound, the panel's flash and the unread mark on a hidden channel's tab when a line names this player.
    /// </summary>
    public ChatPings Pings { get; } = new();

    /// <summary>
    /// Whether the player is typing a message (the chat has the keys).
    /// </summary>
    public bool Typing { get; private set; }

    /// <summary>
    /// The channel the next message goes to; kept between messages.
    /// </summary>
    public ChatChannel Channel { get; private set; } = ChatChannel.Global;

    /// <summary>
    /// Which channel the chat window is filtered to (null: All, the default).
    /// </summary>
    public ChatChannel? ViewChannel { get; private set; }

    /// <summary>
    /// Entries arrived in the current <see cref="ViewChannel"/> view (used to keep the scrollback steady when new lines arrive).
    /// </summary>
    internal int VisibleReceived { get; private set; }

    /// <summary>
    /// The message being typed.
    /// </summary>
    public string Draft => _draft.ToString();

    /// <summary>
    /// Where the caret is in <see cref="Draft"/>.
    /// </summary>
    public int Caret => _caret;

    /// <summary>
    /// Whether the chat is shown: the game plays on a server with the HUD up (<see cref="Ui.Hud.HudComposer.HardHidden"/>: not hidden, on the title,
    /// in the character editor, in a conversation or in settings over the HUD), and in the Meitou UI only while the HUD's docks are (not in build
    /// mode).
    /// </summary>
    public bool Shown => Connection is not null
        && (player.NativeMeitouHud ? !Ui.Hud.HudComposer.DocksHidden(player) : !Ui.Hud.HudComposer.HardHidden(player));

    /// <summary>
    /// Whether the game plays on a server (the chat exists, whether or not it is shown now).
    /// </summary>
    public bool OnServer => Connection is not null;

    /// <summary>
    /// The <c>@</c> name drop-down over the typing line: closed while not typing.
    /// </summary>
    public ChatSuggestions Suggestions => Typing ? _completion.Suggest(_draft, _caret, Connection) : ChatSuggestions.None;

    /// <summary>
    /// What the typing line says while the draft is empty.
    /// </summary>
    public static string Hint => Loc.Tr("Enter sends, Tab changes the channel, Esc cancels.");

    /// <summary>
    /// How many lines back from the newest the scrollback shows while typing: the line drawn at its bottom.
    /// </summary>
    public int Scroll => _scroll;

    /// <summary>
    /// The lines visible in the current <see cref="ViewChannel"/> view, oldest first.
    /// </summary>
    public IReadOnlyList<ChatEntry> VisibleLines => Log.LinesFor(ViewChannel);

    /// <summary>
    /// The lines to draw now, the oldest first: the scrollback while typing, else the newest.
    /// </summary>
    public IReadOnlyList<ChatEntry> ShownEntries => Typing ? Log.Page(_scroll, ViewChannel) : Log.Recent(ViewChannel);

    /// <summary>
    /// The server's connection (the host menu's); null when the game plays no server.
    /// </summary>
    ReplicaConnection? Connection => player.HostMenu.Connection;

    /// <summary>
    /// Whether a message can be typed now: the chat is shown, the game seated on its server and no modal window open.
    /// </summary>
    bool CanType => Shown && Connection is { State: LinkState.Seated } && !player.ModalOpen;

    /// <summary>
    /// Once a frame: drops an unavailable active channel or view back to Global / All, takes the lines the server delivered, ringing a ping among
    /// them; typing ends when it no longer can (a window opened, the link went). Off a server no tab stays unread.
    /// </summary>
    public void Poll()
    {
        if (!IsChannelAvailable(Channel)) Channel = ChatChannel.Global;
        if (ViewChannel is { } view && !IsChannelAvailable(view)) SetViewChannel(null);

        int before = Log.Received;
        Log.Poll(Connection);
        int arrived = Log.Received - before;
        Pings.Check(Log.Lines, arrived, ViewChannel, player.InterfaceSounds);
        if (!OnServer) Pings.Read(null);

        int arrivedVisible = CountNewMatching(arrived, ViewChannel);
        VisibleReceived += arrivedVisible;
        if (_scrollLimit is { } limit) _scrollLimit = limit + arrivedVisible;
        if (_scroll > 0) ScrollBy(arrivedVisible);
        if (Typing && !CanType) Close();
    }

    /// <summary>
    /// Whether <paramref name="channel"/> is offered to this player now: Global and Local always, Faction only when another human belongs to the
    /// viewer's faction, and Coalition only while the viewer's faction is in an active coalition.
    /// </summary>
    public bool IsChannelAvailable(ChatChannel channel)
    {
        var snapshot = player.Session.CurrentSnapshot;
        int faction = snapshot.Viewer.Faction;
        return channel switch
        {
            ChatChannel.Faction => faction >= 0 && Ui.SquadPanel.HumanMembersOf(snapshot, faction) > 1,
            ChatChannel.Coalition => faction >= 0 && Ui.DiplomacySection.CoalitionOf(snapshot, faction) is not null,
            _ => true,
        };
    }

    /// <summary>
    /// Whether the channel filter tab <paramref name="tab"/> (null: All) is shown now.
    /// </summary>
    public bool IsTabVisible(ChatChannel? tab) => tab is null || IsChannelAvailable(tab.Value);

    /// <summary>
    /// Switches the chat window's visible channel (null: All), its pings read. Picking a specific channel also sets it as the active sending channel;
    /// an unavailable channel falls back to All.
    /// </summary>
    public void SetViewChannel(ChatChannel? channel)
    {
        if (channel is { } requested && !IsChannelAvailable(requested)) channel = null;

        ViewChannel = channel;
        if (channel is { } ch) Channel = ch;

        Pings.Read(channel);

        _scroll = 0;
        _scrollLimit = null;
    }

    /// <summary>
    /// Opens the Overview's map centred on the shared place (x, z) <paramref name="place"/> (a chat line's link, <see cref="ChatLocation"/>).
    /// </summary>
    public void ShowPlace(Vector2 place) => player.WorldMap.FocusPlace(new Vector3(place.X, 0f, place.Y));

    /// <summary>
    /// Counts how many of the newest <paramref name="arrived"/> entries in <see cref="Log"/> match <paramref name="channel"/>.
    /// </summary>
    int CountNewMatching(int arrived, ChatChannel? channel)
    {
        if (arrived <= 0) return 0;
        if (channel is null) return arrived;

        var lines = Log.Lines;
        int start = Math.Max(0, lines.Count - arrived);
        int count = 0;
        for (int i = start; i < lines.Count; i++)
            if (ChatLog.MatchesChannel(lines[i], channel)) count++;

        return count;
    }

    /// <summary>
    /// A key while typing: every key is the chat's. False when not typing.
    /// </summary>
    public bool KeyDown(EngineKey key, bool ctrl, bool shift)
    {
        if (!Typing) return false;

        _swallowChar = false;
        if (key is not (EngineKey.Tab or EngineKey.Down or EngineKey.Up)) _completion.Reset();

        Edit(key, ctrl, shift);
        return true;
    }

    /// <summary>
    /// A typed character: into the draft while typing (control characters and lone surrogates dropped; a pair's halves inserted together). True when
    /// taken.
    /// </summary>
    public bool Text(char value)
    {
        if (!Typing) return false;

        _completion.Reset();
        if (_swallowChar) _swallowChar = false;
        else Type(value);

        return true;
    }

    /// <summary>
    /// A character typed into the draft: a high surrogate waits for its low half.
    /// </summary>
    void Type(char value)
    {
        var high = _high;
        _high = char.IsHighSurrogate(value) ? value : null;
        if (char.IsHighSurrogate(value) || char.IsControl(value)) return;

        if (!char.IsLowSurrogate(value)) Insert(value.ToString());
        else if (high is { } first) Insert(string.Concat(first, value));
    }

    /// <summary>
    /// Starts typing when <paramref name="binding"/> (a key or a mouse button) is the open chat key and nothing before the chat in the interface took
    /// it (asked after the windows' own keys: Enter still presses a window's button). True when taken.
    /// </summary>
    public bool Open(Binding binding)
    {
        if (!CanType || player.UiEditing || !player.GameHotkeys.Bound(InputAction.OpenChat, binding)) return false;

        // A printable key's character follows its key-down and is dropped; Enter and a mouse button send none.
        bool swallow = !binding.IsMouse && binding.Key != EngineKey.Enter;
        (Typing, _scroll, _scrollLimit, _swallowChar, _high) = (true, 0, null, swallow, null);
        return true;
    }

    /// <summary>
    /// Ends typing and drops the draft.
    /// </summary>
    void Close()
    {
        (Typing, _scroll, _scrollLimit, _caret) = (false, 0, null, 0);
        _draft.Clear();
        _completion.Reset();
    }

    /// <summary>
    /// A key while typing.
    /// </summary>
    void Edit(EngineKey key, bool ctrl, bool shift)
    {
        switch (key)
        {
            case EngineKey.Escape:
                Close();
                break;
            case EngineKey.Enter:
                Submit();
                break;
            case EngineKey.Tab:
                if (!_completion.Complete(_draft, ref _caret, shift, Connection)) Cycle(shift);
                break;
            case EngineKey.Down or EngineKey.Up:
                _completion.Complete(_draft, ref _caret, key == EngineKey.Up, Connection);
                break;
            case EngineKey.PageUp:
                ScrollBy(ChatLog.ShownLines - 1);
                break;
            case EngineKey.PageDown:
                ScrollBy(1 - ChatLog.ShownLines);
                break;
            case EngineKey.V when ctrl:
                Paste();
                break;
            default:
                MoveOrErase(key);
                break;
        }
    }

    /// <summary>
    /// The next available channel (the one before with <paramref name="backwards"/>), skipping Faction while alone and Coalition outside a coalition.
    /// </summary>
    void Cycle(bool backwards)
    {
        const int channels = 4;
        int step = backwards ? channels - 1 : 1;
        int start = (int)Channel;
        for (int i = 1; i <= channels; i++)
        {
            var next = (ChatChannel)((start + step * i) % channels);
            if (!IsChannelAvailable(next)) continue;

            Channel = next;
            return;
        }
    }

    /// <summary>
    /// The wheel reads history while chat owns the keyboard, without zooming the camera.
    /// </summary>
    internal bool Wheel(float steps)
    {
        if (!Typing) return false;

        ScrollBy(Math.Sign(steps) * 3);
        return true;
    }

    /// <summary>
    /// The panel drawing the scrollback reports that it goes back at most <paramref name="lines"/> lines (its oldest line then shows at its top);
    /// the scrollback stays within them.
    /// </summary>
    internal void LimitScroll(int lines)
    {
        _scrollLimit = lines;
        ScrollBy(0);
    }

    /// <summary>
    /// Scrolls the scrollback by <paramref name="lines"/> (back for more than 0), within the lines kept and the drawing panel's limit.
    /// </summary>
    void ScrollBy(int lines)
    {
        int count = VisibleLines.Count;
        int limit = _scrollLimit ?? count - ChatLog.ShownLines;
        _scroll = Math.Clamp(_scroll + lines, 0, Math.Clamp(limit, 0, count));
    }

    /// <summary>
    /// Sends the draft on the channel, its <c>@location</c>s filled in (<see cref="ChatLocation"/>), and ends typing; an empty draft just ends it, and a
    /// local command is the player's own. A quicksave or quickload command (<see cref="HubChat.IsQuickCommand"/>) is noted on the log first: its
    /// answer comes back on the host-request channel, where the chat tells only the answers of the commands it sent.
    /// </summary>
    void Submit()
    {
        string text = Draft.Trim();
        Close();
        if (text.Length == 0 || Command(text)) return;
        if (!IsChannelAvailable(Channel)) Channel = ChatChannel.Global;

        if (Connection is not null && HubChat.IsQuickCommand(text, out var asked)) Log.AskedQuick(asked);
        Connection?.SendChat(Channel, ChatLocation.Fill(text, player.Session.Camera.Current.Target));
    }

    /// <summary>
    /// Opens the roster for <c>/players</c>, requests character unstuck for <c>/unstuck</c>, lists the commands for <c>/help</c>, or handles an ignore
    /// command (<c>/ignore name</c>, <c>/unignore name</c>, <c>/ignored</c>); false when it is none (it is sent as a message).
    /// </summary>
    bool Command(string text)
    {
        if (!text.StartsWith('/')) return false;

        var parts = text.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string name = parts.Length > 1 ? parts[1] : "";
        switch (parts[0].ToLowerInvariant())
        {
            case "/players":
                player.Players.Open();
                return true;
            case "/motd":
                if (!player.Motd.OpenFromChat()) Log.Notice(Loc.Tr("This server has no message of the day."));
                return true;
            case "/rules":
                if (!player.RulesPrompt.OpenFromChat()) Log.Notice(Loc.Tr("This server has no rules."));
                return true;
            case "/unstuck":
                player.Frontend.RequestUnstuck();
                return true;
            case "/help":
                foreach (string line in ChatHelp.Lines(Connection?.IsAdmin == true)) Log.Guide(line);
                return true;
            case "/ignore" when name.Length > 0:
                Log.Ignore(name);
                return true;
            case "/unignore" when name.Length > 0:
                Log.Unignore(name);
                return true;
            case "/ignore" or "/ignored":
                Log.ListIgnored();
                return true;
            default:
                return false;
        }
    }

    #endregion

    #region Draft editing

    /// <summary>
    /// A caret or erase key: Left, Right, Home, End, Backspace, Delete; any other key does nothing.
    /// </summary>
    void MoveOrErase(EngineKey key)
    {
        switch (key)
        {
            case EngineKey.Left:
                _caret = Step(_caret, -1);
                break;
            case EngineKey.Right:
                _caret = Step(_caret, 1);
                break;
            case EngineKey.Home:
                _caret = 0;
                break;
            case EngineKey.End:
                _caret = _draft.Length;
                break;
            case EngineKey.Backspace:
                Erase(Step(_caret, -1), _caret);
                break;
            case EngineKey.Delete:
                Erase(_caret, Step(_caret, 1));
                break;
        }
    }

    /// <summary>
    /// The place one character from <paramref name="from"/> in <paramref name="direction"/>, a surrogate pair counting as one.
    /// </summary>
    int Step(int from, int direction)
    {
        int to = Math.Clamp(from + direction, 0, _draft.Length);
        bool insidePair = to > 0 && to < _draft.Length && char.IsHighSurrogate(_draft[to - 1]) && char.IsLowSurrogate(_draft[to]);
        return insidePair ? to + direction : to;
    }

    /// <summary>
    /// Removes the draft from <paramref name="start"/> to <paramref name="end"/> and puts the caret there.
    /// </summary>
    void Erase(int start, int end)
    {
        _draft.Remove(start, end - start);
        _caret = start;
    }

    /// <summary>
    /// Inserts <paramref name="text"/> at the caret, as much as fits in <see cref="HubProtocol.MaxChatChars"/> without splitting a surrogate pair.
    /// </summary>
    void Insert(string text)
    {
        int take = Fit(text, HubProtocol.MaxChatChars - _draft.Length);
        if (take <= 0) return;

        _draft.Insert(_caret, text.AsSpan(0, take));
        _caret += take;
    }

    /// <summary>
    /// How many of <paramref name="text"/>'s first characters fit in <paramref name="room"/> without splitting a surrogate pair.
    /// </summary>
    internal static int Fit(string text, int room)
    {
        int take = Math.Clamp(room, 0, text.Length);
        if (take > 0 && take < text.Length && char.IsHighSurrogate(text[take - 1])) take--;

        return take;
    }

    /// <summary>
    /// Ctrl+V: the clipboard's text at the caret, on one line.
    /// </summary>
    void Paste()
    {
        if (player.ClipboardRead?.Invoke() is not { Length: > 0 } text) return;

        Insert(HubProtocol.Flatten(text));
    }

    #endregion
}
