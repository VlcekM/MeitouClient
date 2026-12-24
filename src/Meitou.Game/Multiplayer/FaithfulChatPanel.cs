using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Faithful UI (docs/replication.md "Chat"): <see cref="MultiplayerLayouts.Chat"/> in the game's own panel and text skins, added to the
/// frame's controls each frame while <see cref="ChatBox.Shown"/>. It shows channel filter buttons along the top (<c>All</c>, built-in channels,
/// joined custom channels that fit, and a <c>+</c> button opening the public channels popup), the lines, and while typing the message being typed.
/// </summary>
sealed class FaithfulChatPanel(PlayerInterface player)
{
    /// <summary>
    /// The panel's, the lines', the typing line's, the channel tab buttons' and the channels popup's widget names.
    /// </summary>
    internal const string RootName = "ChatPanel", LinesBox = "ChatLines", InputBox = "ChatInput",
        TabAll = "ChatTabAll", TabGlobal = "ChatTabGlobal", TabLocal = "ChatTabLocal", TabFaction = "ChatTabFaction",
        TabCoalition = "ChatTabCoalition", CustomTabPrefix = "ChatTabCustom", ChannelsButton = "ChatChannelsButton",
        MuteVoiceToggle = "ChatMuteVoice", SuggestionsRoot = "ChatSuggestions", SuggestionsBox = "ChatSuggestionsText",
        PopupRoot = "ChatChannelsPopup", PopupTitle = "ChatPopupTitle", PopupClose = "ChatPopupClose",
        PopupRowPrefix = "ChatPopupRow", PopupActPrefix = "ChatPopupAct", PopupPrev = "ChatPopupPrev", PopupNext = "ChatPopupNext";

    internal const int MaxCustomTabs = 6, PopupPageSize = 8;

    /// <summary>
    /// The drop-down panel's place on screen as fractions of it, and the height of its frame and lines.
    /// </summary>
    const float DropX = 0.015f, DropY = 0.292f, DropWidth = 0.14f, DropFrame = 0.02f, DropLine = 0.016f, DropInset = 0.06f;

    /// <summary>
    /// The chat panel's root dimensions as fractions of the screen (<see cref="MultiplayerLayouts.Chat"/>), and the tab strip layout.
    /// </summary>
    const float PanelWidth = 0.30f, PanelHeight = 0.28f, TabLeft = 0.02f, TabTop = 0.03f, TabHeight = 0.11f, TabGap = 0.008f;

    /// <summary>
    /// The built-in channel tab buttons in display order.
    /// </summary>
    static readonly (string Name, ChatTopic? Topic)[] BuiltInTabs =
    [
        (TabAll, null),
        (TabGlobal, ChatTopic.Global),
        (TabLocal, ChatTopic.Local),
        (TabFaction, ChatTopic.Faction),
        (TabCoalition, ChatTopic.Coalition),
    ];

    MyGuiLayout? _layout, _popupLayout;
    readonly List<ChatTopic> _customTabTopics = [];
    readonly List<(bool IsGlobal, ChatChannelView? Channel)> _popupRows = [];
    readonly List<(string Name, ChatTopic? Topic)> _visibleBuiltIn = [];
    readonly List<ChatChannelView> _joinedCustom = [];
    readonly List<ChatChannelView> _orderedCustom = [];
    readonly List<(bool IsGlobal, ChatChannelView? Channel)> _popupItems = [];
    readonly string[] _builtInLabels = new string[5];
    readonly float[] _builtInWidths = new float[5];
    readonly float[] _customWidths = new float[MaxCustomTabs];
    readonly ChatTopic?[] _shownTopics = new ChatTopic?[5 + MaxCustomTabs];
    int _popupPage;
    bool _wasPopupOpen;
    UiRect _lastPlusRect, _lastPopupRect;

    /// <summary>
    /// Adds the panel's controls when there is something to show.
    /// </summary>
    public void Add(List<UiControl> controls)
    {
        var chat = player.Chat;
        if (!chat.Shown) return;
        if (chat.Log.Lines.Count == 0 && chat.ViewTopic is null && !chat.Typing && !chat.ChannelsPopupOpen
            && !player.Voice.ServerEnabled && chat.Roster.Channels.Count == 0 && !chat.AllowGlobalOptOut)
            return;

        var entries = chat.ShownEntries;
        _layout ??= MyGuiTemplates.Expand(MultiplayerLayouts.Chat(), player.UiResources);
        var arranged = MyGuiPresentation.Arrange(_layout, player.Width, player.Height, Bind(chat, entries), player.UiResources.Layers);
        foreach (var c in arranged)
        {
            if (c.Name == ChannelsButton) _lastPlusRect = c.Bounds;
            controls.Add(c with { Pickable = IsInteractive(c.Name) });
        }
    }

    /// <summary>
    /// Adds the public channels popup above the HUD and banners (whether typing or not).
    /// </summary>
    public void AddPopup(List<UiControl> controls)
    {
        var chat = player.Chat;
        if (!chat.Shown || !chat.ChannelsPopupOpen)
        {
            _wasPopupOpen = false;
            _lastPopupRect = default;
            return;
        }

        if (!_wasPopupOpen)
        {
            _wasPopupOpen = true;
            _popupPage = 0;
        }

        if (chat.Suggestions.Names.Count > 0)
        {
            _lastPopupRect = default;
            return;
        }

        _popupLayout ??= MyGuiTemplates.Expand(MultiplayerLayouts.ChatPopup(), player.UiResources);
        var b = new UiBindings();
        BindPopup(b, chat);
        var arranged = MyGuiPresentation.Arrange(_popupLayout, player.Width, player.Height, b, player.UiResources.Layers);
        foreach (var c in arranged)
        {
            if (c.Name == PopupRoot) _lastPopupRect = c.Bounds;
            controls.Add(c with { Pickable = IsPopupInteractive(c.Name) });
        }
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies over the open popup or its toggle button.
    /// </summary>
    public bool ContainsPopup(System.Numerics.Vector2 p) =>
        _lastPopupRect.Contains(p.X, p.Y) || _lastPlusRect.Contains(p.X, p.Y);

    /// <summary>
    /// Handles a click on the Faithful chat panel's tabs, channels popup button, or popup rows; returns true when consumed.
    /// </summary>
    public bool TryClick(UiControl c)
    {
        var chat = player.Chat;
        if (c.Name == MuteVoiceToggle)
        {
            player.Voice.ToggleEnabled();
            return true;
        }

        if (c.Name == ChannelsButton)
        {
            chat.ChannelsPopupOpen = !chat.ChannelsPopupOpen;
            if (chat.ChannelsPopupOpen) _popupPage = 0;
            return true;
        }

        if (c.Name == PopupClose)
        {
            chat.ChannelsPopupOpen = false;
            return true;
        }

        if (c.Name == PopupPrev)
        {
            if (_popupPage > 0) _popupPage--;
            return true;
        }

        if (c.Name == PopupNext)
        {
            int pages = Math.Max(1, (TotalPopupItems(chat) + PopupPageSize - 1) / PopupPageSize);
            if (_popupPage + 1 < pages) _popupPage++;
            return true;
        }

        foreach (var (name, topic) in BuiltInTabs)
        {
            if (c.Name == name)
            {
                chat.SetViewTopic(topic);
                return true;
            }
        }

        if (c.Name.StartsWith(CustomTabPrefix, StringComparison.Ordinal)
            && int.TryParse(c.Name.AsSpan(CustomTabPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int customIdx)
            && customIdx >= 0 && customIdx < _customTabTopics.Count)
        {
            chat.SetViewTopic(_customTabTopics[customIdx]);
            return true;
        }

        if (c.Name.StartsWith(PopupRowPrefix, StringComparison.Ordinal)
            && int.TryParse(c.Name.AsSpan(PopupRowPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int rowIdx)
            && rowIdx >= 0 && rowIdx < _popupRows.Count)
        {
            var (isGlobal, ch) = _popupRows[rowIdx];
            bool joined = isGlobal ? chat.GlobalJoined : ch!.Flags.HasFlag(ChatChannelFlags.Joined);
            if (joined)
            {
                chat.SetViewTopic(isGlobal ? ChatTopic.Global : ChatTopic.Custom(ch!.Id));
                chat.ChannelsPopupOpen = false;
            }

            return true;
        }

        if (c.Name.StartsWith(PopupActPrefix, StringComparison.Ordinal)
            && int.TryParse(c.Name.AsSpan(PopupActPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int actIdx)
            && actIdx >= 0 && actIdx < _popupRows.Count)
        {
            var (isGlobal, ch) = _popupRows[actIdx];
            bool joined = isGlobal ? chat.GlobalJoined : ch!.Flags.HasFlag(ChatChannelFlags.Joined);
            bool locked = !isGlobal && joined && ChatBox.IsChannelLocked(ch!);
            if (!locked) chat.JoinOrLeave(isGlobal, ch);
            return true;
        }

        return false;
    }

    static bool IsInteractive(string name) =>
        name is TabAll or TabGlobal or TabLocal or TabFaction or TabCoalition or ChannelsButton or MuteVoiceToggle
        || name.StartsWith(CustomTabPrefix, StringComparison.Ordinal);

    internal static bool IsPopupInteractive(string name) =>
        name is PopupRoot or PopupClose or PopupPrev or PopupNext
        || name.StartsWith(PopupRowPrefix, StringComparison.Ordinal)
        || name.StartsWith(PopupActPrefix, StringComparison.Ordinal);

    UiBindings Bind(ChatBox chat, IReadOnlyList<ChatEntry> entries)
    {
        var b = new UiBindings();
        b.Text[LinesBox] = string.Join('\n', entries.Select(Caption));
        if (chat.Typing) b.Text[InputBox] = TypingCaption(chat);
        else b.Hidden.Add(InputBox);

        BindSuggestions(b, chat.Suggestions, player.Width, player.Height);
        BindTabs(b, chat);

        foreach (string name in new[] { LinesBox, InputBox, SuggestionsBox })
            b.Properties[name] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        if (chat.Pings.Flash() is > 0f and float flash) b.Properties[RootName] = new Dictionary<string, string> { ["Colour"] = FlashTint(flash) };
        return b;
    }

    void BindTabs(UiBindings b, ChatBox chat)
    {
        float panelW = PanelWidth * player.Width, panelH = PanelHeight * player.Height;
        float rightEdge = 0.98f;
        if (player.Voice.ServerEnabled)
        {
            bool muted = !player.Voice.Enabled;
            b.LocalPositions[MuteVoiceToggle] = new UiRect(0.77f * panelW, TabTop * panelH, 0.21f * panelW, TabHeight * panelH);
            b.Text[MuteVoiceToggle] = (muted ? "[x] " : "[ ] ") + Loc.Tr("Mute voice");
            b.Properties[MuteVoiceToggle] = new Dictionary<string, string> { ["StateSelected"] = muted ? "true" : "false" };
            rightEdge = 0.76f;
        }
        else b.Hidden.Add(MuteVoiceToggle);

        float plusW = 0.08f;
        float plusX = rightEdge - plusW;
        b.LocalPositions[ChannelsButton] = new UiRect(plusX * panelW, TabTop * panelH, plusW * panelW, TabHeight * panelH);
        float tabsRight = plusX - TabGap;

        _visibleBuiltIn.Clear();
        foreach (var item in BuiltInTabs)
        {
            if (item.Topic is null || chat.IsTopicAvailable(item.Topic.Value)) _visibleBuiltIn.Add(item);
            else b.Hidden.Add(item.Name);
        }

        _customTabTopics.Clear();
        _joinedCustom.Clear();
        var rosterChannels = chat.Roster.Channels;
        for (int i = 0; i < rosterChannels.Count; i++)
        {
            if (rosterChannels[i].Flags.HasFlag(ChatChannelFlags.Joined)) _joinedCustom.Add(rosterChannels[i]);
        }

        int customShown = 0;
        var activeTopic = chat.ViewTopic;
        _orderedCustom.Clear();
        ChatChannelView? activeView = null;
        if (activeTopic is { IsCustom: true } activeCustom)
        {
            for (int i = 0; i < _joinedCustom.Count; i++)
            {
                if (_joinedCustom[i].Id == activeCustom.CustomId)
                {
                    activeView = _joinedCustom[i];
                    break;
                }
            }
        }

        if (activeView is not null)
        {
            _orderedCustom.Add(activeView);
            for (int i = 0; i < _joinedCustom.Count; i++)
            {
                if (_joinedCustom[i].Id != activeView.Id) _orderedCustom.Add(_joinedCustom[i]);
            }
        }
        else _orderedCustom.AddRange(_joinedCustom);

        float charPx = MathF.Max(6.5f, player.Height * 0.0080f);
        float padPx = MathF.Max(14f, player.Height * 0.016f);
        float gapPx = TabGap * panelW;
        float availPx = MathF.Max(60f, (tabsRight - TabLeft) * panelW);
        float builtInPx = 0f;
        for (int i = 0; i < _visibleBuiltIn.Count; i++)
        {
            string label = chat.TopicLabel(_visibleBuiltIn[i].Topic);
            _builtInLabels[i] = label;
            _builtInWidths[i] = MathF.Max(40f, label.Length * charPx + padPx);
            builtInPx += _builtInWidths[i] + (i > 0 ? gapPx : 0f);
        }

        int maxCustom = Math.Min(MaxCustomTabs, _orderedCustom.Count);
        float usedPx = builtInPx;
        for (int i = 0; i < maxCustom; i++)
        {
            string label = _orderedCustom[i].Name;
            float w = MathF.Max(48f, Math.Min(label.Length, 14) * charPx + padPx);
            float need = w + (_visibleBuiltIn.Count + customShown > 0 ? gapPx : 0f);
            if (customShown > 0 && usedPx + need > availPx) break;
            if (customShown == 0 && usedPx + need > availPx && activeTopic is not { IsCustom: true }) break;

            _customWidths[customShown++] = w;
            usedPx += need;
        }

        int totalTabs = _visibleBuiltIn.Count + customShown;
        float totalGapPx = gapPx * Math.Max(0, totalTabs - 1);
        float sumWidths = 0f;
        for (int i = 0; i < _visibleBuiltIn.Count; i++) sumWidths += _builtInWidths[i];
        for (int i = 0; i < customShown; i++) sumWidths += _customWidths[i];

        float usablePx = MathF.Max(40f, availPx - totalGapPx);
        float scaleW = sumWidths > usablePx ? usablePx / sumWidths : MathF.Min(1.22f, usablePx / MathF.Max(1f, sumWidths));
        float xPx = TabLeft * panelW;
        float pulse = chat.Pings.UnreadPulse();
        int slot = 0;
        for (int i = 0; i < _visibleBuiltIn.Count; i++)
        {
            var (name, topic) = _visibleBuiltIn[i];
            float wPx = _builtInWidths[i] * scaleW;
            b.LocalPositions[name] = new UiRect(xPx, TabTop * panelH, wPx, TabHeight * panelH);
            xPx += wPx + gapPx;
            bool unreadPing = chat.Pings.Unread(topic);
            bool unreadMsg = chat.Pings.UnreadMessage(topic);
            b.Text[name] = TabCaption(_builtInLabels[i], unreadPing, wPx, charPx, padPx);
            b.Properties[name] = TabProperties(activeTopic == topic, unreadMsg ? pulse : 0f, unreadPing);
            _shownTopics[slot++] = topic;
        }

        for (int i = 0; i < MaxCustomTabs; i++)
        {
            string widget = CustomTabPrefix + i.ToString(CultureInfo.InvariantCulture);
            if (i >= customShown)
            {
                b.Hidden.Add(widget);
                continue;
            }

            var ch = _orderedCustom[i];
            var topic = ChatTopic.Custom(ch.Id);
            _customTabTopics.Add(topic);
            float wPx = _customWidths[i] * scaleW;
            b.LocalPositions[widget] = new UiRect(xPx, TabTop * panelH, wPx, TabHeight * panelH);
            xPx += wPx + gapPx;
            bool unreadPing = chat.Pings.Unread(topic);
            bool unreadMsg = chat.Pings.UnreadMessage(topic);
            b.Text[widget] = TabCaption(ch.Name, unreadPing, wPx, charPx, padPx);
            b.Properties[widget] = TabProperties(activeTopic == topic, unreadMsg ? pulse : 0f, unreadPing);
            _shownTopics[slot++] = topic;
        }

        int overflow = _joinedCustom.Count - customShown;
        var shownSpan = _shownTopics.AsSpan(0, slot);
        bool hiddenUnread = chat.Pings.HasUnreadOutside(shownSpan);
        bool hiddenUnreadMsg = chat.Pings.HasUnreadMessageOutside(shownSpan);
        string plusText = overflow > 0 ? $"+{overflow}" : "+";
        b.Text[ChannelsButton] = hiddenUnread
            ? PlayerInterface.Tag(ChatInk.Mention) + MyGuiColours.Literal(plusText + "*")
            : plusText;
        b.Properties[ChannelsButton] = TabProperties(chat.ChannelsPopupOpen, hiddenUnreadMsg && !chat.ChannelsPopupOpen ? pulse : 0f, hiddenUnread);
    }

    static int TotalPopupItems(ChatBox chat) =>
        (chat.AllowGlobalOptOut || !chat.GlobalJoined ? 1 : 0) + chat.Roster.Channels.Count;

    void BindPopup(UiBindings b, ChatBox chat)
    {
        _popupRows.Clear();
        if (!chat.ChannelsPopupOpen)
        {
            b.Hidden.Add(PopupRoot);
            return;
        }

        b.Text[PopupTitle] = Loc.Tr("Channels");
        b.Text[PopupClose] = "X";
        b.Text[PopupPrev] = Loc.Tr("Prev");
        b.Text[PopupNext] = Loc.Tr("Next");

        _popupItems.Clear();
        if (chat.AllowGlobalOptOut || !chat.GlobalJoined) _popupItems.Add((true, null));
        foreach (var ch in chat.Roster.Channels) _popupItems.Add((false, ch));

        int pages = Math.Max(1, (_popupItems.Count + PopupPageSize - 1) / PopupPageSize);
        if (_popupPage >= pages) _popupPage = pages - 1;
        int start = _popupPage * PopupPageSize;
        if (_popupPage == 0) b.Hidden.Add(PopupPrev);
        if (_popupPage + 1 >= pages) b.Hidden.Add(PopupNext);

        if (_popupItems.Count == 0)
        {
            string row0 = PopupRowPrefix + "0";
            b.Text[row0] = MyGuiColours.Literal(Loc.Tr("No custom channels are available."));
            b.Properties[row0] = new Dictionary<string, string> { ["StateSelected"] = "false", ["TextColour"] = "0.62 0.59 0.54" };
            b.Disabled.Add(row0);
            b.Hidden.Add(PopupActPrefix + "0");
            for (int i = 1; i < PopupPageSize; i++)
            {
                b.Hidden.Add(PopupRowPrefix + i.ToString(CultureInfo.InvariantCulture));
                b.Hidden.Add(PopupActPrefix + i.ToString(CultureInfo.InvariantCulture));
            }

            return;
        }

        for (int i = 0; i < PopupPageSize; i++)
        {
            string rowName = PopupRowPrefix + i.ToString(CultureInfo.InvariantCulture);
            string actName = PopupActPrefix + i.ToString(CultureInfo.InvariantCulture);
            int idx = start + i;
            if (idx >= _popupItems.Count)
            {
                b.Hidden.Add(rowName);
                b.Hidden.Add(actName);
                continue;
            }

            var (isGlobal, ch) = _popupItems[idx];
            _popupRows.Add((isGlobal, ch));
            bool joined = isGlobal ? chat.GlobalJoined : ch!.Flags.HasFlag(ChatChannelFlags.Joined);
            bool locked = !isGlobal && ChatBox.IsChannelLocked(ch!);
            string label = isGlobal ? ChatLog.ChannelName(ChatChannel.Global) : ChatBox.PopupLabel(ch!);
            b.Text[rowName] = MyGuiColours.Literal(label);
            var rowProps = new Dictionary<string, string> { ["StateSelected"] = joined ? "true" : "false" };
            if (!joined)
            {
                rowProps["TextColour"] = "0.62 0.59 0.54";
                b.Disabled.Add(rowName);
            }
            b.Properties[rowName] = rowProps;
            if (joined && locked)
            {
                b.Text[actName] = Loc.Tr("Required");
                b.Properties[actName] = new Dictionary<string, string> { ["TextColour"] = "0.62 0.59 0.54" };
                b.Disabled.Add(actName);
            }
            else b.Text[actName] = joined ? (isGlobal ? Loc.Tr("Hide") : Loc.Tr("Leave")) : Loc.Tr("Join");
        }
    }

    static string TabCaption(string label, bool unread, float widthPx, float charPx, float padPx)
    {
        int suffixLen = unread ? 2 : 0;
        int maxChars = Math.Max(3, (int)((widthPx - padPx * 0.7f) / charPx) - suffixLen);
        string shown = label;
        if (label.Length > maxChars)
        {
            int cut = Math.Max(1, maxChars - 1);
            if (char.IsHighSurrogate(label[cut - 1])) cut = Math.Max(0, cut - 1);
            shown = label[..cut] + "~";
        }

        return unread ? PlayerInterface.Tag(ChatInk.Mention) + MyGuiColours.Literal(shown + " *") : MyGuiColours.Literal(shown);
    }

    static void BindSuggestions(UiBindings b, ChatSuggestions suggestions, float width, float height)
    {
        if (suggestions.Names.Count == 0)
        {
            b.Hidden.Add(SuggestionsRoot);
            return;
        }

        var lines = suggestions.Names.Select((name, i) => SuggestionLine(name, i == suggestions.Selected));
        b.Text[SuggestionsBox] = string.Join('\n', lines);

        var panel = new UiRect(DropX * width, DropY * height, DropWidth * width, (DropFrame + DropLine * suggestions.Names.Count) * height);
        float inset = DropInset * panel.Width, frame = DropFrame * height / 2;
        b.Positions[SuggestionsRoot] = panel;
        b.Positions[SuggestionsBox] = new UiRect(panel.X + inset, panel.Y + frame, panel.Width - inset * 2, panel.Height - frame * 2);
    }

    static string SuggestionLine(string name, bool selected) =>
        PlayerInterface.Tag(selected ? ChatInk.Mention : ChatInk.Name) + MyGuiColours.Literal("@" + name);

    /// <summary>
    /// Builds the widget properties for a channel tab or overflow button, applying a warm pulsing tint while unread messages are waiting.
    /// </summary>
    static Dictionary<string, string> TabProperties(bool selected, float flash, bool unreadPing)
    {
        var props = new Dictionary<string, string> { ["StateSelected"] = selected ? "true" : "false" };
        if (!selected && flash > 0f)
        {
            props["Colour"] = FlashTint(flash);
            if (!unreadPing) props["TextColour"] = UnreadTextTint(flash);
        }

        return props;
    }

    /// <summary>
    /// Pulsing caption colour for an unopened tab with unread messages, blending between warm cream and mention gold.
    /// </summary>
    static string UnreadTextTint(float flash) =>
        FormattableString.Invariant($"{0.85f + 0.15f * flash:0.###} {0.78f + 0.06f * flash:0.###} {0.68f - 0.23f * flash:0.###}");

    static string FlashTint(float flash) =>
        FormattableString.Invariant($"1 {1f - 0.2f * flash:0.###} {1f - 0.55f * flash:0.###}");

    static string Caption(ChatEntry entry)
    {
        string time = PlayerInterface.Tag(ChatInk.Time) + ChatInk.TimePrefix(entry);
        string ink = PlayerInterface.Tag(entry.IsNotice ? ChatInk.Notice(entry) : ChatInk.Text);
        string text = ink + ChatInk.Marked(entry.Text, entry.Mentions, ink);
        if (entry.Topic is not { } topic) return time + text;

        string tag = PlayerInterface.Tag(ChatInk.Tag(topic)) + MyGuiColours.Literal(ChatInk.Letter(topic, entry.CustomChannelName));
        return tag + time + PlayerInterface.Tag(ChatInk.NameOf(entry)) + MyGuiColours.Literal(entry.Sender) + ": " + text;
    }

    static string TypingCaption(ChatBox chat)
    {
        string label = chat.TopicLabel(chat.Topic);
        string tag = PlayerInterface.Tag(ChatInk.Tag(chat.Topic)) + MyGuiColours.Literal(ChatInk.Prefix(chat.Topic, label));
        string draft = chat.Draft;
        if (draft.Length == 0) return tag + PlayerInterface.Tag(ChatInk.Hint) + "|" + MyGuiColours.Literal(ChatBox.Hint);

        string beforeCaret = MyGuiColours.Literal(draft[..chat.Caret]);
        return tag + PlayerInterface.Tag(ChatInk.Name) + beforeCaret + "|" + MyGuiColours.Literal(draft[chat.Caret..]);
    }
}
