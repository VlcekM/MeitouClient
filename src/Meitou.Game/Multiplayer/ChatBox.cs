using System.Numerics;
using System.Text;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.Replica;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Trading;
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
    /// Last server award flags, for notifying a player about a new title.
    /// </summary>
    int _awards;

    /// <summary>
    /// Custom title names already seen for this connection so newly granted titles trigger one notice.
    /// </summary>
    readonly HashSet<string> _customTitles = new(StringComparer.OrdinalIgnoreCase);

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
    /// Item links currently embedded in <see cref="_draft"/>, kept in sync as the draft is edited.
    /// </summary>
    readonly List<ChatItemLink> _draftLinks = [];

    /// <summary>
    /// Item links currently embedded in <see cref="Draft"/>.
    /// </summary>
    public IReadOnlyList<ChatItemLink> DraftLinks => _draftLinks;

    /// <summary>
    /// Whether the chat panel is currently pausing scroll because the pointer is hovering over an item link.
    /// </summary>
    internal bool ScrollPaused { get; set; }

    /// <summary>
    /// The lines.
    /// </summary>
    public ChatLog Log { get; } = new(text => player.MessageRoller.QueueNotice(text, false, null, announcement: true));

    /// <summary>
    /// The pings: the sound, the panel's flash and the unread mark on a hidden channel's tab when a line names this player, plus tab flashing when
    /// an unopened tab receives a message.
    /// </summary>
    public ChatPings Pings { get; } = new();

    /// <summary>
    /// Whether the player is typing a message (the chat has the keys).
    /// </summary>
    public bool Typing { get; private set; }

    /// <summary>
    /// The custom channel roster last sent by the server (empty before the first update).
    /// </summary>
    ChatChannelRoster _roster = new(ChatServerFlags.GlobalJoined, []);

    /// <summary>
    /// The connection whose remembered opt-outs have already been pushed to the server this session.
    /// </summary>
    ReplicaConnection? _optOutsSyncedConnection;

    /// <summary>
    /// Tracks topics currently joined so leaving or losing one prunes its overhead speech bubbles and unread marks.
    /// </summary>
    readonly HashSet<ChatTopic> _joinedCustom = [];

    /// <summary>
    /// Tracks whether Global was joined on the previous frame so opting out prunes Global speech bubbles.
    /// </summary>
    bool _globalWasJoined = true;

    /// <summary>
    /// True once any custom channel has been left, lost, or received while unjoined this session, so <see cref="AllFilter"/> stays null
    /// (zero-allocation fast path) until filtering is actually needed.
    /// </summary>
    bool _sawHiddenCustom;

    /// <summary>
    /// Channel name requested via <c>/join</c> or <c>/create</c>, switched to once the server confirms membership in the next roster.
    /// </summary>
    string? _pendingSelectName;

    /// <summary>
    /// Reads remembered per-server opted-out channel names from <c>meitou.user.json</c>.
    /// </summary>
    public Func<string, IReadOnlyList<string>>? RememberedOptOuts { get; set; }

    /// <summary>
    /// Saves or clears a remembered per-server channel opt-out in <c>meitou.user.json</c>.
    /// </summary>
    public Action<string, string, bool>? SetRememberedOptOut { get; set; }

    /// <summary>
    /// The active sending topic (built-in or custom channel); kept between messages.
    /// </summary>
    public ChatTopic Topic { get; private set; } = ChatTopic.Global;

    /// <summary>
    /// Which topic the chat window is filtered to (null: All, the default).
    /// </summary>
    public ChatTopic? ViewTopic { get; private set; }

    /// <summary>
    /// Compatibility accessor for the active sending <see cref="ChatChannel"/>.
    /// </summary>
    public ChatChannel Channel => Topic.Channel;

    /// <summary>
    /// Compatibility accessor for the filtered <see cref="ChatChannel"/> (null: All).
    /// </summary>
    public ChatChannel? ViewChannel => ViewTopic?.Channel;

    /// <summary>
    /// Whether the public channels popup list is currently open.
    /// </summary>
    public bool ChannelsPopupOpen { get; set; }

    /// <summary>
    /// Whether the chat panel is collapsed to its compact toggle button (persisted in <c>meitou.user.json</c>; typing temporarily shows it).
    /// </summary>
    public bool Collapsed { get; set; }

    /// <summary>
    /// Saves the player's collapsed state to <c>meitou.user.json</c>.
    /// </summary>
    public Action<bool>? SetCollapsed { get; set; }

    /// <summary>
    /// Toggles <see cref="Collapsed"/>, closes the channels popup when collapsing, and persists the change.
    /// </summary>
    public bool ToggleCollapsed()
    {
        Collapsed = !Collapsed;
        if (Collapsed) ChannelsPopupOpen = false;
        SetCollapsed?.Invoke(Collapsed);
        return Collapsed;
    }

    /// <summary>
    /// Server-side custom channel settings and visible channel list.
    /// </summary>
    public ChatChannelRoster Roster => _roster;

    /// <summary>
    /// Whether the player is currently joined to built-in Global chat.
    /// </summary>
    public bool GlobalJoined => _roster.ServerFlags.HasFlag(ChatServerFlags.GlobalJoined);

    /// <summary>
    /// Whether the server allows players to opt out of Global chat.
    /// </summary>
    public bool AllowGlobalOptOut => _roster.ServerFlags.HasFlag(ChatServerFlags.AllowGlobalOptOut);

    /// <summary>
    /// Whether the server allows non-admin players to create custom chat channels.
    /// </summary>
    public bool AllowPlayerChannels => _roster.ServerFlags.HasFlag(ChatServerFlags.AllowPlayerChannels);

    /// <summary>
    /// Whether the private-message view appears among the channel tabs. Hiding it does not stop private delivery or filter All.
    /// </summary>
    public bool WhisperTabEnabled { get; set; } = true;

    /// <summary>
    /// Persists the private-message tab's visibility.
    /// </summary>
    public Action<bool>? SetWhisperTabEnabled { get; set; }

    /// <summary>
    /// Whether this player may create custom chat channels on the current server.
    /// </summary>
    public bool CanCreateChannels => Connection is { } conn && (conn.IsAdmin || AllowPlayerChannels);

    /// <summary>
    /// Entries arrived in the current <see cref="ViewTopic"/> view (used to keep the scrollback steady when new lines arrive).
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
    /// The lines visible in the current <see cref="ViewTopic"/> view, oldest first.
    /// </summary>
    public IReadOnlyList<ChatEntry> VisibleLines => Log.LinesFor(ViewTopic, AllFilter());

    /// <summary>
    /// The lines to draw now, the oldest first: the scrollback while typing, else the newest.
    /// </summary>
    public IReadOnlyList<ChatEntry> ShownEntries => Typing ? Log.Page(_scroll, ViewTopic, AllFilter()) : Log.Recent(ViewTopic, AllFilter());

    /// <summary>
    /// Cached filter delegate so <see cref="AllFilter"/> allocates nothing per frame and filters opted-out, kicked, left private, and deleted
    /// channels without altering Local, Faction, or Coalition history visibility.
    /// </summary>
    Func<ChatTopic, bool>? _allViewFilter;

    /// <summary>
    /// Returns the cached topic visibility predicate for the All view, or null when every topic in the log is visible (zero-allocation fast path).
    /// </summary>
    internal Func<ChatTopic, bool>? AllFilter() => GlobalJoined && !_sawHiddenCustom ? null : (_allViewFilter ??= IsTopicVisibleInAll);

    bool IsTopicVisibleInAll(ChatTopic topic) =>
        topic.IsCustom ? _joinedCustom.Contains(topic) : topic.Channel != ChatChannel.Global || GlobalJoined;

    /// <summary>
    /// The server's connection (the host menu's); null when the game plays no server.
    /// </summary>
    ReplicaConnection? Connection => player.HostMenu.Connection;

    /// <summary>
    /// Whether a message can be typed now: the chat is shown, the game seated on its server and no modal window open.
    /// </summary>
    bool CanType => Shown && Connection is { State: LinkState.Seated } && !player.ModalOpen;

    /// <summary>
    /// Once a frame: updates channel rosters and notices, drops an unavailable active topic back to Global/Local or All, takes delivered lines,
    /// ringing pings among them; typing ends when it no longer can (a window opened, the link went). Off a server no tab stays unread.
    /// </summary>
    public void Poll()
    {
        var connection = Connection;
        if (connection is null)
        {
            ResetChannels();
            Log.Poll(null);
            Pings.Read((ChatTopic?)null);
            if (Typing) Close();
            return;
        }

        if (_optOutsSyncedConnection is not null && !ReferenceEquals(_optOutsSyncedConnection, connection)) ResetChannels();

        while (connection.TryTakeChannelRoster(out var roster))
        {
            if (roster is not null) ApplyRoster(connection, roster);
        }

        int before = Log.Received;
        while (connection.TryTakeChannelNotice(out var notice))
        {
            if (notice is not null) ApplyChannelNotice(connection, notice);
        }

        if (!IsTopicAvailable(ChatTopic.Faction)) Pings.Forget(ChatTopic.Faction);
        if (!IsTopicAvailable(ChatTopic.Coalition)) Pings.Forget(ChatTopic.Coalition);
        if (!IsTopicAvailable(Topic)) Topic = DefaultSendTopic();
        if (ViewTopic is { } view && !IsTopicAvailable(view)) SetViewTopic(null);

        Log.Poll(connection);
        ShowAwards(player.Viewer.Projects);
        int arrived = Log.Received - before;
        if (arrived > 0)
        {
            var lines = Log.Lines;
            bool needPrune = false;
            for (int i = Math.Max(0, lines.Count - arrived); i < lines.Count; i++)
            {
                var entry = lines[i];
                if (entry.IsServer || entry.Topic is not { } topic || IsTopicVisibleInAll(topic)) continue;

                if (topic.IsCustom) _sawHiddenCustom = true;
                needPrune = true;
            }

            if (needPrune) Log.PruneUnjoined(_allViewFilter ??= IsTopicVisibleInAll);
        }

        Pings.Check(Log.Lines, arrived, ViewTopic, player.InterfaceSounds, GlobalJoined, AllFilter());

        int arrivedVisible = CountNewMatching(arrived, ViewTopic);
        VisibleReceived += arrivedVisible;
        if (_scrollLimit is { } limit) _scrollLimit = limit + arrivedVisible;
        if (!ScrollPaused && _scroll > 0) ScrollBy(arrivedVisible);
        if (Typing && !CanType) Close();
    }

    /// <summary>
    /// Tell the recipient how to equip an award. The selected badge stays their choice.
    /// </summary>
    void ShowAwards(Simulation.Progression.ProgressionView? projects)
    {
        int awards = projects?.Awards ?? 0;
        bool added = (awards & ~_awards) != 0;
        _awards = awards;

        var custom = projects?.CustomTitles;
        if (custom is { Count: > 0 })
        {
            foreach (var title in custom)
            {
                if (!_customTitles.Contains(title.Name)) added = true;
            }

            _customTitles.Clear();
            foreach (var title in custom) _customTitles.Add(title.Name);
        }
        else
        {
            _customTitles.Clear();
        }

        if (added) Log.Notice(Loc.Tr("A new title is available in /titles."));
    }

    /// <summary>
    /// Resets cached custom channel state when disconnecting or switching servers.
    /// </summary>
    void ResetChannels()
    {
        _roster = new(ChatServerFlags.GlobalJoined, []);
        _optOutsSyncedConnection = null;
        _awards = 0;
        _customTitles.Clear();
        _joinedCustom.Clear();
        _globalWasJoined = true;
        _sawHiddenCustom = false;
        _pendingSelectName = null;
        Topic = ChatTopic.Global;
        ViewTopic = null;
        ChannelsPopupOpen = false;
    }

    /// <summary>
    /// Applies a server channel roster update, pruning bubbles for channels no longer joined and syncing remembered opt-outs once per session.
    /// </summary>
    void ApplyRoster(ReplicaConnection connection, ChatChannelRoster roster)
    {
        _roster = roster;
        Log.ServerTranslates(roster.ServerFlags);
        bool globalNow = GlobalJoined;
        if (_globalWasJoined && !globalNow)
        {
            Log.PruneTopic(ChatTopic.Global);
            Pings.Forget(ChatTopic.Global);
        }

        _globalWasJoined = globalNow;

        var nowJoined = new HashSet<ChatTopic>();
        foreach (var ch in roster.Channels)
        {
            if (ch.Flags.HasFlag(ChatChannelFlags.Joined)) nowJoined.Add(ChatTopic.Custom(ch.Id));
        }

        foreach (var old in _joinedCustom)
        {
            if (nowJoined.Contains(old)) continue;

            _sawHiddenCustom = true;
            Log.PruneTopic(old);
            Pings.Forget(old);
        }

        _joinedCustom.Clear();
        _joinedCustom.UnionWith(nowJoined);

        TrySelectPending();

        if (ReferenceEquals(_optOutsSyncedConnection, connection)) return;

        _optOutsSyncedConnection = connection;
        var optOuts = RememberedOptOuts?.Invoke(connection.Remote);
        if (optOuts is not { Count: > 0 }) return;

        foreach (string name in optOuts)
        {
            if (name.Equals("global", StringComparison.OrdinalIgnoreCase))
            {
                if (AllowGlobalOptOut && globalNow) connection.SendChatChannelAction(ChatChannelActionKind.Leave, "Global");
                continue;
            }

            var match = roster.Channels.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (match is null || !match.Flags.HasFlag(ChatChannelFlags.Joined) || IsChannelLocked(match)) continue;

            connection.SendChatChannelAction(ChatChannelActionKind.Leave, match.Name);
        }
    }

    /// <summary>
    /// Converts a server channel notice into a localized chat notice and updates remembered opt-outs on confirmed join or leave.
    /// </summary>
    void ApplyChannelNotice(ReplicaConnection connection, ChatChannelNotice notice)
    {
        if (notice.Kind is ChatChannelNoticeKind.Joined or ChatChannelNoticeKind.Created)
        {
            SetRememberedOptOut?.Invoke(connection.Remote, notice.Channel, false);
            _pendingSelectName = notice.Channel;
            TrySelectPending();
        }
        else if (notice.Kind == ChatChannelNoticeKind.Left)
        {
            SetRememberedOptOut?.Invoke(connection.Remote, notice.Channel, true);
            if (_pendingSelectName?.Equals(notice.Channel, StringComparison.OrdinalIgnoreCase) == true) _pendingSelectName = null;
        }
        else if (notice.Kind is ChatChannelNoticeKind.Kicked or ChatChannelNoticeKind.Deleted)
        {
            if (_pendingSelectName?.Equals(notice.Channel, StringComparison.OrdinalIgnoreCase) == true) _pendingSelectName = null;
        }

        Log.Notice(FormatChannelNotice(notice));
    }

    internal static string FormatChannelNotice(ChatChannelNotice notice) => notice.Kind switch
    {
        ChatChannelNoticeKind.Joined => Loc.Tr("Joined channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.Created => Loc.Tr("Created channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.Left => Loc.Tr("Left channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.Deleted => Loc.Tr("Channel [{1}] was deleted.", notice.Channel),
        ChatChannelNoticeKind.Invited => Loc.Tr("{1} invited you to channel [{2}]. Type /join \"{2}\" to join.", notice.Detail, notice.Channel),
        ChatChannelNoticeKind.InviteSent => Loc.Tr("Invited {1} to [{2}].", notice.Detail, notice.Channel),
        ChatChannelNoticeKind.Kicked => Loc.Tr("You were kicked from channel [{1}] by {2}.", notice.Channel, notice.Detail),
        ChatChannelNoticeKind.KickSent => Loc.Tr("Kicked {1} from [{2}].", notice.Detail, notice.Channel),
        ChatChannelNoticeKind.Updated => Loc.Tr("Updated settings for channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.NotFound => Loc.Tr("Channel [{1}] does not exist.", notice.Channel),
        ChatChannelNoticeKind.Exists => Loc.Tr("Channel [{1}] already exists.", notice.Channel),
        ChatChannelNoticeKind.BadName => Loc.Tr("Invalid channel name: {1}.", notice.Channel),
        ChatChannelNoticeKind.WrongPassword => Loc.Tr("Wrong password for channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.InviteRequired => Loc.Tr("Channel [{1}] is invite-only.", notice.Channel),
        ChatChannelNoticeKind.BannedFromChannel => Loc.Tr("You were kicked from [{1}] and need a new invite to rejoin.", notice.Channel),
        ChatChannelNoticeKind.OptOutForbidden => Loc.Tr("You cannot leave channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.NotAllowed => Loc.Tr("You do not have permission to manage [{1}].", notice.Channel),
        ChatChannelNoticeKind.PlayerChannelsOff => Loc.Tr("Player-created channels are disabled on this server."),
        ChatChannelNoticeKind.TooManyChannels => Loc.Tr("Channel limit reached."),
        ChatChannelNoticeKind.PlayerNotFound => Loc.Tr("Player '{1}' is not online.", notice.Detail),
        ChatChannelNoticeKind.Protected => Loc.Tr("You cannot kick {1} from [{2}].", notice.Detail, notice.Channel),
        ChatChannelNoticeKind.NotMember => Loc.Tr("You are not in channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.GlobalOptOutOff => Loc.Tr("Leaving Global chat is disabled on this server."),
        ChatChannelNoticeKind.Muted => Loc.Tr("You are muted on this server."),
        ChatChannelNoticeKind.TooFast => Loc.Tr("You are sending messages too fast."),
        ChatChannelNoticeKind.StorageError => Loc.Tr("The server could not save channel changes."),
        ChatChannelNoticeKind.AlreadyMember => notice.Detail.Length > 0
            ? Loc.Tr("{1} is already in channel [{2}].", notice.Detail, notice.Channel)
            : Loc.Tr("You are already in channel [{1}].", notice.Channel),
        ChatChannelNoticeKind.PasswordTooLong => Loc.Tr("That channel password is too long."),
        _ => Loc.Tr("Channel action failed."),
    };

    /// <summary>
    /// The fallback sending topic when the current topic is no longer available (Local when opted out of Global).
    /// </summary>
    ChatTopic DefaultSendTopic() => GlobalJoined ? ChatTopic.Global : ChatTopic.Local;

    /// <summary>
    /// Whether <paramref name="channel"/> is offered to this player now.
    /// </summary>
    public bool IsChannelAvailable(ChatChannel channel) => IsTopicAvailable(new ChatTopic(channel));

    /// <summary>
    /// Whether <paramref name="topic"/> is currently joined and available to read or send in.
    /// </summary>
    public bool IsTopicAvailable(ChatTopic topic)
    {
        if (topic.IsCustom) return _joinedCustom.Contains(topic);

        var snapshot = player.Session.CurrentSnapshot;
        int faction = snapshot.Viewer.Faction;
        return topic.Channel switch
        {
            ChatChannel.Global => GlobalJoined,
            ChatChannel.Faction => faction >= 0 && Ui.SquadPanel.HumanMembersOf(snapshot, faction) > 1,
            ChatChannel.Coalition => faction >= 0 && Ui.DiplomacySection.CoalitionOf(snapshot, faction) is not null,
            ChatChannel.Whisper => WhisperTabEnabled,
            _ => true,
        };
    }

    /// <summary>
    /// The display label for <paramref name="topic"/> (null: "All").
    /// </summary>
    public string TopicLabel(ChatTopic? topic)
    {
        if (topic is not { } t) return Loc.Tr("All");
        if (!t.IsCustom) return ChatLog.ChannelName(t.Channel);

        var channels = _roster.Channels;
        for (int i = 0; i < channels.Count; i++)
        {
            if (channels[i].Id == t.CustomId) return channels[i].Name;
        }

        return ChatLog.ChannelName(ChatChannel.Custom);
    }

    /// <summary>
    /// Selects <see cref="_pendingSelectName"/> if the current roster already shows that channel as joined.
    /// </summary>
    void TrySelectPending()
    {
        if (_pendingSelectName is not { } wanted) return;

        if (wanted.Equals("global", StringComparison.OrdinalIgnoreCase) && GlobalJoined)
        {
            Topic = ChatTopic.Global;
            _pendingSelectName = null;
        }
        else if (_roster.Channels.FirstOrDefault(c => c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
            && c.Flags.HasFlag(ChatChannelFlags.Joined)) is { } joined)
        {
            Topic = ChatTopic.Custom(joined.Id);
            _pendingSelectName = null;
        }
    }

    /// <summary>
    /// Whether a non-manager is forbidden from leaving <paramref name="ch"/>.
    /// </summary>
    internal static bool IsChannelLocked(ChatChannelView ch) =>
        !ch.Flags.HasFlag(ChatChannelFlags.AllowOptOut) && !ch.Flags.HasFlag(ChatChannelFlags.CanManage);

    /// <summary>
    /// Formats a custom channel's popup label with its flags and online member count.
    /// </summary>
    internal static string PopupLabel(ChatChannelView ch)
    {
        var tags = new List<string>(3);
        if (ch.Flags.HasFlag(ChatChannelFlags.DefaultJoined)) tags.Add(Loc.Tr("default"));
        if (ch.Flags.HasFlag(ChatChannelFlags.InviteOnly)) tags.Add(Loc.Tr("invite"));
        if (ch.Flags.HasFlag(ChatChannelFlags.HasPassword)) tags.Add(Loc.Tr("password"));
        string meta = tags.Count > 0 ? $" ({string.Join(", ", tags)}, {ch.MemberCount})" : $" ({ch.MemberCount})";
        return ch.Name + meta;
    }

    /// <summary>
    /// The ordered list of all currently joined tabs (null for All, built-in channels, then joined custom channels).
    /// </summary>
    public List<ChatTopic?> AvailableTabs()
    {
        var tabs = new List<ChatTopic?>();
        FillAvailableTabs(tabs);
        return tabs;
    }

    /// <summary>
    /// Fills <paramref name="tabs"/> with all currently joined tabs (zero allocations when reusing a scratch list).
    /// </summary>
    internal void FillAvailableTabs(List<ChatTopic?> tabs)
    {
        tabs.Add(null);
        if (IsTopicAvailable(ChatTopic.Global)) tabs.Add(ChatTopic.Global);
        tabs.Add(ChatTopic.Local);
        if (IsTopicAvailable(ChatTopic.Faction)) tabs.Add(ChatTopic.Faction);
        if (IsTopicAvailable(ChatTopic.Coalition)) tabs.Add(ChatTopic.Coalition);
        if (WhisperTabEnabled) tabs.Add(ChatTopic.Whisper);
        var channels = _roster.Channels;
        for (int i = 0; i < channels.Count; i++)
        {
            if (channels[i].Flags.HasFlag(ChatChannelFlags.Joined)) tabs.Add(ChatTopic.Custom(channels[i].Id));
        }
    }

    /// <summary>
    /// Whether the channel filter tab <paramref name="tab"/> (null: All) is shown now.
    /// </summary>
    public bool IsTabVisible(ChatChannel? tab) => tab is null || IsChannelAvailable(tab.Value);

    /// <summary>
    /// Closes the channels popup if open; returns true when it was open.
    /// </summary>
    public bool ClosePopup()
    {
        if (!ChannelsPopupOpen) return false;

        ChannelsPopupOpen = false;
        return true;
    }

    /// <summary>
    /// Switches the chat window's visible channel (null: All), its pings read. Picking a specific channel also sets it as the active sending channel;
    /// Whisper only changes the view; an unavailable channel falls back to All.
    /// </summary>
    public void SetViewChannel(ChatChannel? channel) => SetViewTopic(channel is { } ch ? new ChatTopic(ch) : null);

    /// <summary>
    /// Switches the chat window's visible topic (null: All), marking its pings read and selecting public topics for sending. Whisper is a read-only view.
    /// </summary>
    public void SetViewTopic(ChatTopic? topic)
    {
        if (topic is { } requested && !IsTopicAvailable(requested)) topic = null;

        ViewTopic = topic;
        if (topic is { } t && t != ChatTopic.Whisper) Topic = t;

        Pings.Read(topic);

        _scroll = 0;
        _scrollLimit = null;
    }

    /// <summary>
    /// Opens the Overview's map centred on the shared place (x, z) <paramref name="place"/> (a chat line's link, <see cref="ChatLocation"/>).
    /// </summary>
    public void ShowPlace(Vector2 place) => player.WorldMap.FocusPlace(new Vector3(place.X, 0f, place.Y));

    /// <summary>
    /// Counts how many of the newest <paramref name="arrived"/> entries in <see cref="Log"/> match <paramref name="view"/>.
    /// </summary>
    int CountNewMatching(int arrived, ChatTopic? view)
    {
        if (arrived <= 0) return 0;

        var lines = Log.Lines;
        int start = Math.Max(0, lines.Count - arrived);
        int count = 0;
        var inAll = AllFilter();
        for (int i = start; i < lines.Count; i++)
            if (ChatLog.MatchesTopic(lines[i], view, inAll)) count++;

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

        if (!char.IsLowSurrogate(value))
        {
            Insert(value.ToString());
            if (value == ' ') TrySwitchChannelFromDraft();
        }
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
        _draftLinks.Clear();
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
                if (!CompleteDraft(shift)) Cycle(shift);
                break;
            case EngineKey.Down or EngineKey.Up:
                CompleteDraft(key == EngineKey.Up);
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
    /// Runs <see cref="ChatCompletion.Complete"/> on <see cref="_draft"/> and shifts any following <see cref="_draftLinks"/> by the length delta.
    /// </summary>
    bool CompleteDraft(bool backwards)
    {
        int beforeLen = _draft.Length, beforeCaret = _caret;
        if (!_completion.Complete(_draft, ref _caret, backwards, Connection)) return false;

        int delta = _draft.Length - beforeLen;
        if (delta != 0) ShiftDraftLinksOnInsert(beforeCaret, delta);
        return true;
    }

    /// <summary>
    /// Opens the typing line prefilled to whisper <paramref name="sender"/> (<c>/w &lt;sender&gt; </c>).
    /// </summary>
    public void WhisperReply(string sender)
    {
        if (string.IsNullOrWhiteSpace(sender)) return;

        OpenPrefilled(FormatWhisperPrefill(sender));
    }

    /// <summary>
    /// Formats a <c>/w &lt;recipient&gt; </c> draft prefix, quoting names that contain spaces.
    /// </summary>
    static string FormatWhisperPrefill(string recipient) =>
        recipient.Contains(' ') ? $"/w \"{recipient}\" " : $"/w {recipient} ";

    /// <summary>
    /// Opens the typing line prefilled with <paramref name="prefill"/> (used when joining a password-protected channel from the popup).
    /// </summary>
    public void OpenPrefilled(string prefill)
    {
        if (!CanType || player.UiEditing) return;

        ChannelsPopupOpen = false;
        (Typing, _scroll, _scrollLimit, _swallowChar, _high) = (true, 0, null, false, null);
        _draft.Clear();
        _draftLinks.Clear();
        _caret = 0;
        Insert(prefill);
    }

    /// <summary>
    /// The visible chat panel's screen-space bounds from the last frame, or empty when chat is hidden.
    /// </summary>
    internal UiRect VisiblePanelBounds()
    {
        if (!Shown) return default;

        return player.NativeMeitouHud && player.HudComposer is { } hud
            ? hud.ChatDropBounds
            : player.ChatPanel.LastBounds;
    }

    /// <summary>
    /// Takes any drop on the visible chat panel so the item goes back even when chat cannot accept a link. Opens the draft if needed and inserts
    /// the link at the caret.
    /// </summary>
    internal bool TryDropHeldAt(Vector2 p, HeldItemView held)
    {
        if (!VisiblePanelBounds().Contains(p.X, p.Y)) return false;
        if (!CanType || _draftLinks.Count >= HubProtocol.MaxChatItemLinks) return true;

        if (!Typing)
        {
            // UiEditing includes chat itself, so only check for another editor when opening the draft.
            if (player.UiEditing) return true;

            ChannelsPopupOpen = false;
            (Typing, _scroll, _scrollLimit, _swallowChar, _high) = (true, 0, null, false, null);
        }

        var item = held.Tooltip ?? FallbackItemView(held);
        string label = FormatItemLink(item);
        InsertItemLink(item, label);
        return true;
    }

    /// <summary>
    /// Builds a minimal <see cref="InventoryItemView"/> from <paramref name="held"/> when <see cref="HeldItemView.Tooltip"/> is unavailable.
    /// </summary>
    static InventoryItemView FallbackItemView(HeldItemView held) =>
        new(-1, held.Record, held.Name, "", 0, 0, held.Width, held.Height, held.Quantity, 0f, 1f)
        {
            Material = held.Material,
            Rotated = held.Rotated,
            BagItems = held.BagItems,
            Tags = held.Tags,
        };

    /// <summary>
    /// Formats <paramref name="item"/> as a bracketed chat link with its quality in front of its name (e.g. <c>[Masterwork Samurai Armour]</c> or
    /// <c>[Edge Type 2 Falling Sun]</c>, or <c>[Foodcube]</c> for ungraded items).
    /// </summary>
    string FormatItemLink(InventoryItemView item)
    {
        var record = player.TooltipRuntime.ItemRecordOf?.Invoke(item.Record);
        var type = record?.Type;
        var research = item.Company.Length > 0
            && player.TooltipRuntime.ItemRecordOf?.Invoke(item.Company) is { Type: FcsRecordType.Research } r
            ? r
            : null;
        string name = research?.ShownName() ?? player.ShownItemName(item.Record, item.Name, item.Tags);
        if (string.IsNullOrWhiteSpace(name)) name = item.Name;

        string? quality = null;
        if (research is null)
        {
            if (type == FcsRecordType.Weapon)
            {
                quality = item.Material.Length > 0 && player.RecordName?.Invoke(item.Material) is { Length: > 0 } model
                    ? model
                    : ShopQuality.WeaponGradeName(ShopQuality.WeaponGrade(item.Level));
            }
            else if (type is FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement)
            {
                quality = Loc.Tr(ArmourTooltip.GradeNames[ArmourTooltip.GradeOf(item.Level)]);
            }
        }

        string clean = HubProtocol.Flatten(quality is { Length: > 0 } ? quality + " " + name : name);
        return "[" + clean + "]";
    }

    /// <summary>
    /// Inserts <paramref name="label"/> into <see cref="_draft"/> at <see cref="_caret"/> (with separating spaces when needed) and records the
    /// matching <see cref="ChatItemLink"/> in <see cref="_draftLinks"/>.
    /// </summary>
    void InsertItemLink(InventoryItemView item, string label)
    {
        bool needBefore = _caret > 0 && !char.IsWhiteSpace(_draft[_caret - 1]);
        bool needAfter = _caret >= _draft.Length || !char.IsWhiteSpace(_draft[_caret]);
        int needed = label.Length + (needBefore ? 1 : 0);
        if (_draft.Length + needed > HubProtocol.MaxChatChars) return;

        if (needBefore) Insert(" ");
        int start = _caret;
        Insert(label);
        if (needAfter && _draft.Length < HubProtocol.MaxChatChars) Insert(" ");

        _draftLinks.Add(ChatItemLink.FromItem(item, start, label.Length));
        _draftLinks.Sort(static (a, b) => a.Start.CompareTo(b.Start));
    }

    /// <summary>
    /// Resolves a channel popup row: Global when requested, a custom channel when supplied, otherwise the local Whisper view.
    /// </summary>
    internal static ChatTopic PopupTopic(bool isGlobal, ChatChannelView? custom) =>
        isGlobal ? ChatTopic.Global
        : custom is { } channel ? ChatTopic.Custom(channel.Id)
        : ChatTopic.Whisper;

    /// <summary>
    /// Whether a popup row's channel is joined or its private-message tab enabled.
    /// </summary>
    internal bool PopupJoined(bool isGlobal, ChatChannelView? custom) =>
        isGlobal ? GlobalJoined
        : custom is { } channel ? channel.Flags.HasFlag(ChatChannelFlags.Joined)
        : WhisperTabEnabled;

    /// <summary>
    /// Whether a popup row is a custom channel the player cannot leave.
    /// </summary>
    internal static bool PopupLocked(bool isGlobal, ChatChannelView? custom) => !isGlobal && custom is { } channel && IsChannelLocked(channel);

    /// <summary>
    /// The popup row's channel label, including custom-channel metadata.
    /// </summary>
    internal static string PopupName(bool isGlobal, ChatChannelView? custom) =>
        isGlobal ? ChatLog.ChannelName(ChatChannel.Global)
        : custom is { } channel ? PopupLabel(channel)
        : ChatLog.ChannelName(ChatChannel.Whisper);

    /// <summary>
    /// The popup row's join, leave or local visibility action.
    /// </summary>
    internal string PopupAction(bool isGlobal, ChatChannelView? custom) => PopupJoined(isGlobal, custom)
        ? isGlobal || custom is null ? Loc.Tr("Hide") : Loc.Tr("Leave")
        : !isGlobal && custom is null ? Loc.Tr("Show") : Loc.Tr("Join");

    /// <summary>
    /// Requests joining or leaving a channel from the popup list.
    /// </summary>
    public void JoinOrLeave(bool isGlobal, ChatChannelView? custom)
    {
        if (Connection is not { } conn) return;

        if (isGlobal)
        {
            conn.SendChatChannelAction(GlobalJoined ? ChatChannelActionKind.Leave : ChatChannelActionKind.Join, "Global");
            return;
        }

        if (custom is null)
        {
            WhisperTabEnabled = !WhisperTabEnabled;
            if (!WhisperTabEnabled && ViewTopic == ChatTopic.Whisper) SetViewTopic(null);
            SetWhisperTabEnabled?.Invoke(WhisperTabEnabled);
            return;
        }

        if (custom.Flags.HasFlag(ChatChannelFlags.Joined))
        {
            conn.SendChatChannelAction(ChatChannelActionKind.Leave, custom.Name);
            return;
        }

        if (!conn.IsAdmin && custom.Flags.HasFlag(ChatChannelFlags.HasPassword) && !custom.Flags.HasFlag(ChatChannelFlags.Invited))
        {
            OpenPrefilled($"/join \"{custom.Name}\" ");
            return;
        }

        conn.SendChatChannelAction(ChatChannelActionKind.Join, custom.Name);
    }

    /// <summary>
    /// Requests creating a custom channel from the channels popup without setting <see cref="ChatChannelFlags.DefaultJoined"/> so public channels
    /// never auto-join other players.
    /// </summary>
    public bool CreateChannel(string name, string password = "", bool inviteOnly = false)
    {
        if (!CanCreateChannels || Connection is not { } conn) return false;

        string trimmed = name.Trim();
        if (trimmed.Length == 0) return false;

        var flags = ChatChannelFlags.AllowOptOut;
        if (inviteOnly) flags |= ChatChannelFlags.InviteOnly;
        conn.SendChatChannelAction(ChatChannelActionKind.Create, trimmed, password.Trim(), (byte)flags);
        return true;
    }

    /// <summary>
    /// The next available topic (the one before with <paramref name="backwards"/>), cycling built-in and joined custom channels.
    /// </summary>
    void Cycle(bool backwards)
    {
        var tabs = AvailableTabs();
        tabs.RemoveAt(0);
        tabs.Remove(ChatTopic.Whisper);
        if (tabs.Count == 0) return;

        int index = tabs.FindIndex(t => t == Topic);
        if (index < 0)
        {
            SelectSendTopic(tabs[0]!.Value);
            return;
        }

        int next = backwards ? (index - 1 + tabs.Count) % tabs.Count : (index + 1) % tabs.Count;
        SelectSendTopic(tabs[next]!.Value);
    }

    /// <summary>
    /// Explicitly choosing a sending channel leaves the read-only Whisper view, so channel shortcuts and Tab can resume public chat.
    /// </summary>
    void SelectSendTopic(ChatTopic topic)
    {
        Topic = topic;
        if (ViewTopic == ChatTopic.Whisper) SetViewTopic(topic);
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
    /// Keeps a scrolled-back position steady when unpausing after <paramref name="skipped"/> new entries arrived during item-link hover.
    /// </summary>
    internal void AdjustScrollOnResume(int skipped)
    {
        if (skipped > 0 && Typing && _scroll > 0) ScrollBy(skipped);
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
        string raw = Draft;
        var links = _draftLinks.Count > 0 ? new List<ChatItemLink>(_draftLinks) : null;
        Close();

        int lead = 0;
        while (lead < raw.Length && char.IsWhiteSpace(raw[lead])) lead++;
        string text = raw.Trim();
        if (text.Length == 0) return;

        if (TryHandleShortcutOrWhisper(text, lead, links, Connection)) return;
        if (Command(text)) return;
        if (ViewTopic == ChatTopic.Whisper)
        {
            Log.Notice(Loc.Tr("Usage: /w player message"));
            return;
        }
        if (!IsTopicAvailable(Topic)) Topic = DefaultSendTopic();

        ShiftLinks(links, lead, text.Length);
        string filled = ChatLocation.Fill(text, player.Session.Camera.Current.Target, links);
        if (Connection is not { } conn) return;

        if (HubChat.IsQuickCommand(text, out var asked)) Log.AskedQuick(asked);
        if (Topic.IsCustom) conn.SendCustomChat(Topic.CustomId, filled, links);
        else conn.SendChat(Topic.Channel, filled, links);
    }

    /// <summary>
    /// Switches the active sending channel immediately when the player finishes typing a channel shortcut (e.g. <c>/l </c>) or expands
    /// <c>/r </c> into <c>/w &lt;lastSender&gt; </c>.
    /// </summary>
    void TrySwitchChannelFromDraft()
    {
        if (_caret != _draft.Length || _draftLinks.Count > 0 || _draft.Length < 3 || _draft[0] != '/') return;

        string word = _draft.ToString(0, _draft.Length - 1);
        if (TryParseChannelShortcut(word, out var channel))
        {
            _draft.Clear();
            _caret = 0;
            if (IsChannelAvailable(channel)) SelectSendTopic(new ChatTopic(channel));
            else Log.Notice(ChannelUnavailableText(channel));
            return;
        }

        if ((word.Equals("/r", StringComparison.OrdinalIgnoreCase) || word.Equals("/reply", StringComparison.OrdinalIgnoreCase))
            && Log.LastWhisperFrom is { Length: > 0 } last)
        {
            _draft.Clear();
            _draft.Append(FormatWhisperPrefill(last));
            _caret = _draft.Length;
        }
    }

    /// <summary>
    /// Handles channel switch shortcuts (<c>/a</c>, <c>/g</c>, <c>/l</c>, <c>/f</c>, <c>/c</c>) and private whisper commands
    /// (<c>/w</c>, <c>/whisper</c>, <c>/tell</c>, <c>/r</c>, <c>/reply</c>) on submit; returns true when consumed.
    /// </summary>
    bool TryHandleShortcutOrWhisper(string text, int lead, List<ChatItemLink>? links, ReplicaConnection? conn)
    {
        if (!text.StartsWith('/')) return false;

        int cmdEnd = 0;
        while (cmdEnd < text.Length && !char.IsWhiteSpace(text[cmdEnd])) cmdEnd++;
        string cmd = text[..cmdEnd];
        int restStart = cmdEnd;
        while (restStart < text.Length && char.IsWhiteSpace(text[restStart])) restStart++;

        if (TryParseChannelShortcut(cmd, out var channel))
        {
            if (!IsChannelAvailable(channel))
            {
                Log.Notice(ChannelUnavailableText(channel));
                return true;
            }

            SelectSendTopic(new ChatTopic(channel));
            if (restStart >= text.Length) return true;

            string body = text[restStart..];
            ShiftLinks(links, lead + restStart, body.Length);
            string filled = ChatLocation.Fill(body, player.Session.Camera.Current.Target, links);
            conn?.SendChat(channel, filled, links);
            return true;
        }

        if (cmd.Equals("/w", StringComparison.OrdinalIgnoreCase)
            || cmd.Equals("/whisper", StringComparison.OrdinalIgnoreCase)
            || cmd.Equals("/tell", StringComparison.OrdinalIgnoreCase))
        {
            if (restStart >= text.Length || !TryParseWhisperTarget(text, restStart, out string recipient, out int bodyStart)
                || bodyStart >= text.Length)
            {
                Log.Notice(Loc.Tr("Usage: /w player message"));
                return true;
            }

            SendWhisper(recipient, text[bodyStart..], lead + bodyStart, links, conn);
            return true;
        }

        if (cmd.Equals("/r", StringComparison.OrdinalIgnoreCase) || cmd.Equals("/reply", StringComparison.OrdinalIgnoreCase))
        {
            if (Log.LastWhisperFrom is not { Length: > 0 } last)
            {
                Log.Notice(Loc.Tr("No one has whispered you yet."));
                return true;
            }

            if (restStart >= text.Length)
            {
                Log.Notice(Loc.Tr("Usage: /r message"));
                return true;
            }

            SendWhisper(last, text[restStart..], lead + restStart, links, conn);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses the target player name starting at <paramref name="argStart"/> in <paramref name="text"/>, supporting quoted names, multi-word
    /// online player names, and single-word tokens; sets <paramref name="bodyStart"/> to the message start.
    /// </summary>
    bool TryParseWhisperTarget(string text, int argStart, out string recipient, out int bodyStart)
    {
        recipient = "";
        bodyStart = text.Length;
        if (text[argStart] == '"')
        {
            int close = text.IndexOf('"', argStart + 1);
            if (close <= argStart + 1) return false;

            recipient = text[(argStart + 1)..close].Trim();
            int after = close + 1;
            while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
            bodyStart = after;
            return recipient.Length > 0;
        }

        string? matched = LongestOnlineMatch(text, argStart);
        if (matched is not null)
        {
            recipient = matched;
            int after = argStart + matched.Length;
            while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
            bodyStart = after;
            return true;
        }

        int space = argStart;
        while (space < text.Length && !char.IsWhiteSpace(text[space])) space++;
        recipient = text[argStart..space];
        int next = space;
        while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
        bodyStart = next;
        return recipient.Length > 0;
    }

    /// <summary>
    /// Returns the longest online player seat name matching <paramref name="text"/> at <paramref name="argStart"/> followed by whitespace, or null.
    /// </summary>
    string? LongestOnlineMatch(string text, int argStart)
    {
        string? best = null;
        foreach (var seat in ChatPings.HeldSeats(Connection))
        {
            string name = seat.Name;
            if (name.Length <= (best?.Length ?? 0) || argStart + name.Length >= text.Length) continue;
            if (!text.AsSpan(argStart, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (char.IsWhiteSpace(text[argStart + name.Length])) best = name;
        }

        return best;
    }

    /// <summary>
    /// Shifts <paramref name="links"/>, fills <c>@location</c>, and sends a private whisper to <paramref name="recipient"/>.
    /// </summary>
    void SendWhisper(string recipient, string body, int bodyOffset, List<ChatItemLink>? links, ReplicaConnection? conn)
    {
        ShiftLinks(links, bodyOffset, body.Length);
        string filled = ChatLocation.Fill(body, player.Session.Camera.Current.Target, links);
        conn?.SendWhisper(recipient, filled, links);
    }

    /// <summary>
    /// Shifts draft item link offsets by <paramref name="offset"/> and drops any link outside [0, <paramref name="length"/>].
    /// </summary>
    static void ShiftLinks(List<ChatItemLink>? links, int offset, int length)
    {
        if (links is null) return;

        for (int i = 0; i < links.Count; i++) links[i] = links[i] with { Start = links[i].Start - offset };
        links.RemoveAll(l => l.Start < 0 || l.Length <= 0 || l.Start + l.Length > length);
    }

    /// <summary>
    /// Maps a channel switch slash command (<c>/a</c>, <c>/g</c>, <c>/l</c>, <c>/f</c>, <c>/c</c> and full names) to its channel.
    /// </summary>
    static bool TryParseChannelShortcut(string cmd, out ChatChannel channel)
    {
        switch (cmd.ToLowerInvariant())
        {
            case "/a" or "/all" or "/g" or "/global":
                channel = ChatChannel.Global;
                return true;
            case "/l" or "/local":
                channel = ChatChannel.Local;
                return true;
            case "/f" or "/faction":
                channel = ChatChannel.Faction;
                return true;
            case "/c" or "/coalition":
                channel = ChatChannel.Coalition;
                return true;
            default:
                channel = default;
                return false;
        }
    }

    /// <summary>
    /// Localized notice shown when a player tries to switch to a built-in channel that is currently unavailable.
    /// </summary>
    static string ChannelUnavailableText(ChatChannel channel) => channel switch
    {
        ChatChannel.Coalition => Loc.Tr("Join a coalition to speak in Coalition chat."),
        ChatChannel.Faction => Loc.Tr("Faction chat requires another player in your faction."),
        _ => Loc.Tr("You are not in that channel."),
    };

    /// <summary>
    /// Handles client-side chat commands and custom channel slash commands; false when the text should be sent as a chat line.
    /// </summary>
    bool Command(string text)
    {
        if (!text.StartsWith('/')) return false;

        var parts = text.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts[0].ToLowerInvariant();
        string rest = parts.Length > 1 ? parts[1] : "";
        switch (cmd)
        {
            case "/granttitle" or "/revoketitle":
                if (Connection is not { IsAdmin: true } admin) Log.Notice(Loc.Tr("Only the server's host and its admins can do this."));
                else if (player.Viewer.Projects is not { Titles: true }) Log.Notice(Loc.Tr("Disabled"));
                else
                {
                    var kind = cmd == "/granttitle" ? HostRequestKind.GrantTitle : HostRequestKind.RevokeTitle;
                    if (!admin.SendHostRequest(kind, rest)) Log.Notice(Loc.Tr("Disabled"));
                }
                return true;
            case "/arena":
                if (player.Viewer.Projects?.Arena != null) player.ArenaWindow.Send(rest);
                else Log.Notice(Loc.Tr("Disabled"));
                return true;
            case "/hub":
                if (player.Viewer.Projects is { Hub: true }) player.HubWindow.Open();
                else Log.Notice(Loc.Tr("Disabled"));
                return true;
            case "/titles":
            case "/title":
                player.TitlesWindow.Open();
                return true;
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
                if (player.Viewer.Projects is { Hub: true }) Log.Guide(Loc.Tr("/hub opens the restoration board."));
                if (player.Viewer.Projects is { Titles: true }) Log.Guide(Loc.Tr("/titles opens chat badges."));
                if (player.Viewer.Projects is { Titles: true } && Connection?.IsAdmin == true) Log.Guide(ChatLog.TitleUsage);
                foreach (string line in ChatHelp.Lines(Connection?.IsAdmin == true)) Log.Guide(line);
                return true;
            case "/ignore" when rest.Length > 0:
                Log.Ignore(rest);
                return true;
            case "/unignore" when rest.Length > 0:
                Log.Unignore(rest);
                return true;
            case "/ignore" or "/ignored":
                Log.ListIgnored();
                return true;
            case "/channels":
                HandleChannelsCommand(rest);
                return true;
            case "/join" or "/j":
                SendChannelPair(ChatChannelActionKind.Join, rest, Loc.Tr("Usage: /join name [password]"));
                return true;
            case "/leave" or "/part" or "/hide" or "/optout":
                SendChannelSingle(ChatChannelActionKind.Leave, rest, Loc.Tr("Usage: /leave name"));
                return true;
            case "/create" or "/ccreate":
                HandleCreateCommand(rest);
                return true;
            case "/delete" or "/cdelete":
                SendChannelSingle(ChatChannelActionKind.Delete, rest, Loc.Tr("Usage: /delete name"));
                return true;
            case "/invite" or "/cinvite":
                SendChannelPairRequired(ChatChannelActionKind.Invite, rest, Loc.Tr("Usage: /invite name player"));
                return true;
            case "/kick" or "/ckick":
                SendChannelPairRequired(ChatChannelActionKind.Kick, rest, Loc.Tr("Usage: /kick name player"));
                return true;
            case "/password" or "/cpass":
                SendChannelPair(ChatChannelActionKind.SetPassword, rest, Loc.Tr("Usage: /password name [password]"));
                return true;
            case "/channel":
                HandleChannelSetting(rest);
                return true;
            default:
                return false;
        }
    }

    void HandleChannelsCommand(string rest)
    {
        if (rest.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            if (AllowGlobalOptOut || !GlobalJoined)
                Log.Guide(GlobalJoined ? Loc.Tr("Global (joined)") : Loc.Tr("Global (hidden)"));

            if (_roster.Channels.Count == 0)
            {
                Log.Guide(Loc.Tr("No custom channels are available."));
                return;
            }

            foreach (var ch in _roster.Channels)
            {
                string state = ch.Flags.HasFlag(ChatChannelFlags.Joined) ? Loc.Tr("joined") : Loc.Tr("not joined");
                Log.Guide(Loc.Tr("[{1}] ({2}, {3} online)", ch.Name, state, ch.MemberCount));
            }

            return;
        }

        ChannelsPopupOpen = !ChannelsPopupOpen;
    }

    void HandleCreateCommand(string rest)
    {
        if (Connection is not { } conn) return;

        var args = HubProtocol.SplitArgs(rest);
        if (args.Count == 0)
        {
            Log.Notice(Loc.Tr("Usage: /create name [password]"));
            return;
        }

        string name = args[0];
        string password = "";
        var flags = ChatChannelFlags.AllowOptOut;
        for (int i = 1; i < args.Count; i++)
        {
            string tok = args[i];
            if (tok.Equals("--default", StringComparison.OrdinalIgnoreCase)) flags |= ChatChannelFlags.DefaultJoined;
            else if (tok.Equals("--no-opt-out", StringComparison.OrdinalIgnoreCase)) flags &= ~ChatChannelFlags.AllowOptOut;
            else if (tok.Equals("--invite-only", StringComparison.OrdinalIgnoreCase)) flags |= ChatChannelFlags.InviteOnly;
            else if (tok.Equals("--password", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count)
                {
                    Log.Notice(Loc.Tr("Usage: /create name [password]"));
                    return;
                }

                password = args[++i];
            }
            else if (tok.StartsWith("--", StringComparison.Ordinal) || password.Length > 0)
            {
                Log.Notice(Loc.Tr("Usage: /create name [password]"));
                return;
            }
            else password = tok;
        }

        conn.SendChatChannelAction(ChatChannelActionKind.Create, name, password, (byte)flags);
    }

    void SendChannelSingle(ChatChannelActionKind kind, string rest, string usage)
    {
        if (Connection is not { } conn) return;

        var args = HubProtocol.SplitArgs(rest);
        if (args.Count == 0)
        {
            Log.Notice(usage);
            return;
        }

        conn.SendChatChannelAction(kind, args[0]);
    }

    void SendChannelPair(ChatChannelActionKind kind, string rest, string usage)
    {
        if (Connection is not { } conn) return;

        var args = HubProtocol.SplitArgs(rest);
        if (args.Count == 0)
        {
            Log.Notice(usage);
            return;
        }

        conn.SendChatChannelAction(kind, args[0], args.Count > 1 ? args[1] : "");
    }

    void SendChannelPairRequired(ChatChannelActionKind kind, string rest, string usage)
    {
        if (Connection is not { } conn) return;

        var args = HubProtocol.SplitArgs(rest);
        if (args.Count < 2)
        {
            Log.Notice(usage);
            return;
        }

        conn.SendChatChannelAction(kind, args[0], args[1]);
    }

    void HandleChannelSetting(string rest)
    {
        if (Connection is not { } conn) return;

        var args = HubProtocol.SplitArgs(rest);
        if (args.Count < 3)
        {
            Log.Notice(Loc.Tr("Usage: /channel <invite|default|optout> name <on|off>"));
            return;
        }

        ChatChannelActionKind? kind = args[0].ToLowerInvariant() switch
        {
            "invite" or "invite-only" => ChatChannelActionKind.SetInviteOnly,
            "default" => ChatChannelActionKind.SetDefaultJoined,
            "optout" or "opt-out" => ChatChannelActionKind.SetAllowOptOut,
            _ => null,
        };
        bool? value = args[2].ToLowerInvariant() switch
        {
            "on" or "true" => true,
            "off" or "false" => false,
            _ => null,
        };
        if (kind is null || value is null)
        {
            Log.Notice(Loc.Tr("Usage: /channel <invite|default|optout> name <on|off>"));
            return;
        }

        conn.SendChatChannelAction(kind.Value, args[1], "", value.Value ? (byte)1 : (byte)0);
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
        if (end <= start) return;

        _draft.Remove(start, end - start);
        _caret = start;
        ShiftDraftLinksOnErase(start, end);
    }

    /// <summary>
    /// Inserts <paramref name="text"/> at the caret, as much as fits in <see cref="HubProtocol.MaxChatChars"/> without splitting a surrogate pair.
    /// </summary>
    void Insert(string text)
    {
        int take = Fit(text, HubProtocol.MaxChatChars - _draft.Length);
        if (take <= 0) return;

        int pos = _caret;
        _draft.Insert(pos, text.AsSpan(0, take));
        _caret += take;
        ShiftDraftLinksOnInsert(pos, take);
    }

    /// <summary>
    /// Shifts <see cref="_draftLinks"/> after inserting <paramref name="delta"/> characters at <paramref name="pos"/>, dropping any link split in
    /// the middle.
    /// </summary>
    void ShiftDraftLinksOnInsert(int pos, int delta)
    {
        for (int i = _draftLinks.Count - 1; i >= 0; i--)
        {
            var link = _draftLinks[i];
            if (pos > link.Start && pos < link.Start + link.Length) _draftLinks.RemoveAt(i);
            else if (link.Start >= pos) _draftLinks[i] = link with { Start = link.Start + delta };
        }
    }

    /// <summary>
    /// Shifts <see cref="_draftLinks"/> after erasing [<paramref name="start"/>, <paramref name="end"/>), dropping any link overlapped by the erase.
    /// </summary>
    void ShiftDraftLinksOnErase(int start, int end)
    {
        int removed = end - start;
        for (int i = _draftLinks.Count - 1; i >= 0; i--)
        {
            var link = _draftLinks[i];
            if (link.Start < end && link.Start + link.Length > start) _draftLinks.RemoveAt(i);
            else if (link.Start >= end) _draftLinks[i] = link with { Start = link.Start - removed };
        }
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
