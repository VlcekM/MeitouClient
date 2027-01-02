using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Faithful UI (docs/replication.md "Chat"): <see cref="MultiplayerLayouts.Chat"/> in the game's own panel and text skins, added to the
/// frame's controls each frame while <see cref="ChatBox.Shown"/>. It shows channel filter buttons along the top (<c>All</c>, built-in channels,
/// joined custom channels that fit, a <c>+</c> button opening the public channels popup, optional voice mute, and a collapse toggle button), the lines,
/// while typing the message being typed, and a bottom-right drag grip to resize the panel.
/// </summary>
sealed class FaithfulChatPanel(PlayerInterface player)
{
    #region Constants and state

    /// <summary>
    /// The panel's, the lines', the typing line's, the channel tab buttons', the toggle/resize controls', and the channels popup's widget names.
    /// </summary>
    internal const string RootName = "ChatPanel", LinesBox = "ChatLines", InputBox = "ChatInput",
        TabAll = "ChatTabAll", TabGlobal = "ChatTabGlobal", TabLocal = "ChatTabLocal", TabFaction = "ChatTabFaction",
        TabCoalition = "ChatTabCoalition", TabWhisper = "ChatTabWhisper", CustomTabPrefix = "ChatTabCustom", ChannelsButton = "ChatChannelsButton",
        TitlesButton = "ChatTitlesButton", MuteVoiceToggle = "ChatMuteVoice", ToggleButton = "ChatToggleButton", ResizeGrip = "ChatResizeGrip",
        SuggestionsRoot = "ChatSuggestions", SuggestionsBox = "ChatSuggestionsText",
        PopupRoot = "ChatChannelsPopup", PopupTitle = "ChatPopupTitle", PopupClose = "ChatPopupClose",
        PopupRowPrefix = "ChatPopupRow", PopupActPrefix = "ChatPopupAct", PopupPrev = "ChatPopupPrev", PopupCreate = "ChatPopupCreate",
        PopupNext = "ChatPopupNext";

    /// <summary>
    /// Maximum visible custom channel tabs and popup rows per page.
    /// </summary>
    internal const int MaxCustomTabs = 6, PopupPageSize = 8;

    /// <summary>
    /// Top-left anchor and default dimensions of the panel as fractions of the screen.
    /// </summary>
    const float RootX = 0.006f, RootY = 0.010f, DefaultWidth = 0.22f, DefaultHeight = 0.18f;

    /// <summary>
    /// Resize limits: minimum dimensions in pixels and maximum dimensions as fractions of the screen.
    /// </summary>
    const float MinWidthPx = 220f, MinHeightPx = 96f, MaxWidthFrac = 0.65f, MaxHeightFrac = 0.60f;

    /// <summary>
    /// Compact collapsed toggle button dimensions in pixels (scaled lightly with viewport height).
    /// </summary>
    const float CollapsedWidth = 76f, CollapsedHeight = 26f;

    /// <summary>
    /// The drop-down panel's width and line metrics as fractions of the screen.
    /// </summary>
    const float DropWidth = 0.16f, DropFrame = 0.02f, DropLine = 0.016f, DropInset = 0.06f, PopupGapPx = 4f;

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
        (TabWhisper, ChatTopic.Whisper),
    ];

    /// <summary>
    /// Reads the saved width and height fractions from <c>meitou.user.json</c>.
    /// </summary>
    public Func<(float? Width, float? Height)>? SavedSize { get; set; }

    /// <summary>
    /// Writes the resized width and height fractions to <c>meitou.user.json</c>.
    /// </summary>
    public Action<float, float>? SaveSize { get; set; }

    /// <summary>
    /// The panel's screen-space bounds from the last frame (empty when hidden), used to anchor the voice HUD and popups.
    /// </summary>
    internal UiRect LastBounds { get; private set; }

    /// <summary>
    /// Cached expanded chat and popup layouts.
    /// </summary>
    MyGuiLayout? _layout, _popupLayout;

    /// <summary>
    /// Scratch collections reused each frame when arranging tabs and popup rows.
    /// </summary>
    readonly List<ChatTopic> _customTabTopics = [];
    readonly List<(bool IsGlobal, ChatChannelView? Channel)> _popupRows = [];
    readonly List<(string Name, ChatTopic? Topic)> _visibleBuiltIn = [];
    readonly List<ChatChannelView> _joinedCustom = [];
    readonly List<ChatChannelView> _orderedCustom = [];
    readonly List<(bool IsGlobal, ChatChannelView? Channel)> _popupItems = [];
    readonly string[] _builtInLabels = new string[BuiltInTabs.Length];
    readonly float[] _builtInWidths = new float[BuiltInTabs.Length];
    readonly float[] _customWidths = new float[MaxCustomTabs];
    readonly ChatTopic?[] _shownTopics = new ChatTopic?[BuiltInTabs.Length + MaxCustomTabs];

    /// <summary>
    /// Current popup page index and whether the popup was open last frame.
    /// </summary>
    int _popupPage;
    bool _wasPopupOpen;

    /// <summary>
    /// Last arranged rects for the popup anchor button, popup window, and resize grip.
    /// </summary>
    UiRect _lastPlusRect, _lastPopupRect;

    /// <summary>
    /// Active resize drag state and live pixel dimensions while dragging.
    /// </summary>
    bool _resizing;
    Vector2 _dragStart;
    float _startWidthPx, _startHeightPx, _liveWidthPx, _liveHeightPx;

    #endregion

    #region Entry points

    /// <summary>
    /// Adds the panel's controls when there is something to show (or only the compact toggle pill while collapsed).
    /// </summary>
    public void Add(List<UiControl> controls)
    {
        var chat = player.Chat;
        if (!chat.Shown)
        {
            LastBounds = default;
            _resizing = false;
            return;
        }

        bool collapsed = chat.Collapsed && !chat.Typing && !chat.ChannelsPopupOpen;
        bool hasContent = chat.Log.Lines.Count > 0 || chat.ViewTopic is not null || chat.Typing || chat.ChannelsPopupOpen
            || player.Voice.ServerEnabled || chat.Roster.Channels.Count > 0 || chat.AllowGlobalOptOut
            || chat.CanCreateChannels || player.TitlesWindow.View is not null;
        if (!collapsed && !hasContent)
        {
            LastBounds = default;
            return;
        }

        var entries = chat.ShownEntries;
        _layout ??= MyGuiTemplates.Expand(MultiplayerLayouts.Chat(), player.UiResources);
        var b = collapsed ? BindCollapsed(chat) : Bind(chat, entries);
        var arranged = MyGuiPresentation.Arrange(_layout, player.Width, player.Height, b, player.UiResources.Layers);
        foreach (var c in arranged)
        {
            if (c.Name == RootName) LastBounds = c.Bounds;
            if (c.Name == ChannelsButton) _lastPlusRect = c.Bounds;
            controls.Add(c with { Pickable = IsInteractive(c.Name) || c.Name == RootName && chat.Typing });
        }
    }

    /// <summary>
    /// Match the painted text run to the name and badge only. Wrapped lines, escaped color tags and prior notices contribute to the offset.
    /// </summary>
    internal string? NameTip(UiControl control)
    {
        if (player.UiPainter?.ChatRunAt(control.Caption, player.Mouse) is not { } offset) return null;

        foreach (var entry in player.Chat.ShownEntries)
        {
            int length = MyGuiTextTags.Strip(Caption(entry).Replace("\\n", "\n", StringComparison.Ordinal)).Length;
            if (offset >= length)
            {
                offset -= length + 1;
                continue;
            }

            if (entry.Topic is not { } topic) return null;
            int start = ChatInk.Letter(topic, entry.CustomChannelName).Length + ChatInk.TimePrefix(entry).Length;
            return offset >= start && offset < start + ChatInk.NameLabel(entry).Length ? ChatInk.NameTooltip(entry) : null;
        }

        return null;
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
    public bool ContainsPopup(Vector2 p) =>
        _lastPopupRect.Contains(p.X, p.Y) || _lastPlusRect.Contains(p.X, p.Y);

    /// <summary>
    /// Starts dragging the resize grip when pressed; returns true when consumed.
    /// </summary>
    public bool TryPointerDown(UiControl c, Vector2 p)
    {
        if (c.Name != ResizeGrip) return false;

        var panel = CurrentPanelRect();
        _resizing = true;
        _dragStart = p;
        _startWidthPx = _liveWidthPx = panel.Width;
        _startHeightPx = _liveHeightPx = panel.Height;
        return true;
    }

    /// <summary>
    /// Updates the panel size while dragging the resize grip; returns true when consumed.
    /// </summary>
    public bool PointerMove(Vector2 p)
    {
        if (!_resizing) return false;

        var delta = p - _dragStart;
        var (maxW, maxH) = MaxPanelSize();
        _liveWidthPx = Math.Clamp(_startWidthPx + delta.X, MinWidthPx, maxW);
        _liveHeightPx = Math.Clamp(_startHeightPx + delta.Y, MinHeightPx, maxH);
        return true;
    }

    /// <summary>
    /// Finishes dragging the resize grip and persists the new size fractions; returns true when consumed.
    /// </summary>
    public bool PointerUp(Vector2 p)
    {
        if (!_resizing) return false;

        PointerMove(p);
        _resizing = false;
        if (player.Width > 0 && player.Height > 0)
            SaveSize?.Invoke(_liveWidthPx / player.Width, _liveHeightPx / player.Height);

        return true;
    }

    /// <summary>
    /// Handles a click on the Faithful chat panel's tabs, toggle button, channels popup button, or popup rows; returns true when consumed.
    /// </summary>
    public bool TryClick(UiControl c)
    {
        var chat = player.Chat;
        if (c.Name == ResizeGrip) return true;

        if (c.Name == ToggleButton)
        {
            chat.ToggleCollapsed();
            return true;
        }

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

        if (c.Name == TitlesButton)
        {
            chat.ChannelsPopupOpen = false;
            player.TitlesWindow.Open();
            return true;
        }

        if (c.Name == PopupClose)
        {
            chat.ChannelsPopupOpen = false;
            return true;
        }

        if (c.Name == PopupCreate)
        {
            chat.ChannelsPopupOpen = false;
            PromptCreateChannel(chat);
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

        if (TryClickCustomTab(chat, c.Name)) return true;
        if (TryClickPopup(chat, c.Name)) return true;

        return false;
    }

    /// <summary>
    /// Whether a popup widget name receives pointer clicks.
    /// </summary>
    internal static bool IsPopupInteractive(string name) =>
        name is PopupRoot or PopupClose or PopupPrev or PopupCreate or PopupNext
        || name.StartsWith(PopupRowPrefix, StringComparison.Ordinal)
        || name.StartsWith(PopupActPrefix, StringComparison.Ordinal);

    #endregion

    #region Layout and binding

    static bool IsInteractive(string name) =>
        name is TabAll or TabGlobal or TabLocal or TabFaction or TabCoalition or TabWhisper
            or ChannelsButton or TitlesButton or MuteVoiceToggle or ToggleButton or ResizeGrip
        || name.StartsWith(CustomTabPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Opens a modal text prompt to create a custom channel (public or invite-only) from the Faithful channels popup.
    /// </summary>
    void PromptCreateChannel(ChatBox chat)
    {
        if (!chat.CanCreateChannels) return;

        player.PromptText(
            Loc.Tr("Create channel"),
            Loc.Tr("Channel name"),
            Loc.Tr("Channel name"),
            "",
            HubProtocol.MaxChannelNameChars,
            name => chat.CreateChannel(name, "", inviteOnly: false),
            Loc.Tr("Create"),
            Loc.Tr("Cancel"),
            (Loc.Tr("Invite-only"), name => chat.CreateChannel(name, "", inviteOnly: true)));
    }

    bool TryClickCustomTab(ChatBox chat, string name)
    {
        if (!name.StartsWith(CustomTabPrefix, StringComparison.Ordinal)
            || !int.TryParse(name.AsSpan(CustomTabPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int customIdx)
            || customIdx < 0 || customIdx >= _customTabTopics.Count)
            return false;

        chat.SetViewTopic(_customTabTopics[customIdx]);
        return true;
    }

    bool TryClickPopup(ChatBox chat, string name)
    {
        if (name.StartsWith(PopupRowPrefix, StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(PopupRowPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int rowIdx)
            && rowIdx >= 0 && rowIdx < _popupRows.Count)
        {
            var (isGlobal, ch) = _popupRows[rowIdx];
            bool joined = chat.PopupJoined(isGlobal, ch);
            if (joined)
            {
                chat.SetViewTopic(ChatBox.PopupTopic(isGlobal, ch));
                chat.ChannelsPopupOpen = false;
            }

            return true;
        }

        if (name.StartsWith(PopupActPrefix, StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(PopupActPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int actIdx)
            && actIdx >= 0 && actIdx < _popupRows.Count)
        {
            var (isGlobal, ch) = _popupRows[actIdx];
            bool joined = chat.PopupJoined(isGlobal, ch);
            bool locked = joined && ChatBox.PopupLocked(isGlobal, ch);
            if (!locked) chat.JoinOrLeave(isGlobal, ch);
            return true;
        }

        return false;
    }

    (float MaxW, float MaxH) MaxPanelSize()
    {
        float x = RootX * player.Width;
        float y = RootY * player.Height;
        float maxW = Math.Clamp(player.Width * MaxWidthFrac, MinWidthPx, MathF.Max(MinWidthPx, player.Width - x - 4f));
        float maxH = Math.Clamp(player.Height * MaxHeightFrac, MinHeightPx, MathF.Max(MinHeightPx, player.Height - y - 4f));
        return (maxW, maxH);
    }

    UiRect CurrentPanelRect()
    {
        var (maxW, maxH) = MaxPanelSize();
        var (savedW, savedH) = SavedSize?.Invoke() ?? (null, null);
        float w = Math.Clamp(_resizing ? _liveWidthPx : (savedW ?? DefaultWidth) * player.Width, MinWidthPx, maxW);
        float h = Math.Clamp(_resizing ? _liveHeightPx : (savedH ?? DefaultHeight) * player.Height, MinHeightPx, maxH);
        return new UiRect(RootX * player.Width, RootY * player.Height, w, h);
    }

    /// <summary>
    /// Binds only the compact toggle pill while the chat panel is collapsed, pulsing gold on unread messages and showing <c>*</c> on pings.
    /// </summary>
    UiBindings BindCollapsed(ChatBox chat)
    {
        var b = new UiBindings();
        float scale = Math.Clamp(player.Height / 1080f, 0.85f, 1.35f);
        float w = CollapsedWidth * scale, h = CollapsedHeight * scale;
        var pill = new UiRect(RootX * player.Width, RootY * player.Height, w, h);
        b.Positions[RootName] = pill;
        b.LocalPositions[ToggleButton] = new UiRect(0f, 0f, w, h);

        bool unreadPing = chat.Pings.HasUnreadOutside([]);
        bool unreadMsg = chat.Pings.HasUnreadMessageOutside([]);
        string label = Loc.Tr("Chat");
        b.Text[ToggleButton] = unreadPing
            ? PlayerInterface.Tag(ChatInk.Mention) + MyGuiColours.Literal(label + " *")
            : MyGuiColours.Literal(label);
        b.Properties[ToggleButton] = TabProperties(false, unreadMsg ? chat.Pings.UnreadPulse() : 0f, unreadPing);
        b.Hidden.Add(LinesBox);
        b.Hidden.Add(InputBox);
        b.Hidden.Add(ResizeGrip);
        b.Hidden.Add(ChannelsButton);
        b.Hidden.Add(MuteVoiceToggle);
        b.Hidden.Add(SuggestionsRoot);
        foreach (var (name, _) in BuiltInTabs) b.Hidden.Add(name);
        for (int i = 0; i < MaxCustomTabs; i++) b.Hidden.Add(CustomTabPrefix + i.ToString(CultureInfo.InvariantCulture));

        _lastPlusRect = default;
        return b;
    }

    UiBindings Bind(ChatBox chat, IReadOnlyList<ChatEntry> entries)
    {
        var b = new UiBindings();
        var panel = CurrentPanelRect();
        b.Positions[RootName] = panel;

        float pad = Math.Clamp(player.Height * 0.006f, 5f, 9f);
        float gap = Math.Clamp(player.Height * 0.004f, 3f, 6f);
        float tabH = Math.Clamp(player.Height * 0.023f, 20f, 26f);
        float inputH = Math.Clamp(player.Height * 0.025f, 22f, 28f);
        float gripSz = Math.Clamp(player.Height * 0.016f, 14f, 19f);

        float linesY = pad + tabH + gap;
        float linesH = chat.Typing
            ? MathF.Max(16f, panel.Height - linesY - gap - inputH - pad)
            : MathF.Max(16f, panel.Height - linesY - pad);
        b.LocalPositions[LinesBox] = new UiRect(pad, linesY, MathF.Max(40f, panel.Width - pad * 2f), linesH);
        b.Text[LinesBox] = string.Join('\n', entries.Select(Caption));

        if (chat.Typing)
        {
            float inputY = panel.Height - pad - inputH;
            b.LocalPositions[InputBox] = new UiRect(pad, inputY, MathF.Max(40f, panel.Width - pad * 2f - gripSz - gap), inputH);
            b.Text[InputBox] = TypingCaption(chat);
        }
        else b.Hidden.Add(InputBox);

        b.LocalPositions[ResizeGrip] = new UiRect(panel.Width - gripSz - 2f, panel.Height - gripSz - 2f, gripSz, gripSz);
        b.Text[ResizeGrip] = "//";
        b.Properties[ResizeGrip] = new Dictionary<string, string>
        {
            ["TextColour"] = _resizing ? "1 0.84 0.45" : "0.62 0.59 0.54",
            ["StateSelected"] = _resizing ? "true" : "false",
        };

        BindSuggestions(b, chat.Suggestions, panel, player.Width, player.Height);
        BindTabs(b, chat, panel, pad, gap, tabH);

        foreach (string name in new[] { LinesBox, InputBox, SuggestionsBox })
            b.Properties[name] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        if (chat.Pings.Flash() is > 0f and float flash) b.Properties[RootName] = new Dictionary<string, string> { ["Colour"] = FlashTint(flash) };
        return b;
    }

    void BindTabs(UiBindings b, ChatBox chat, UiRect panel, float pad, float gap, float tabH)
    {
        float toggleW = Math.Clamp(tabH + 2f, 22f, 28f);
        float rightEdge = panel.Width - pad;
        b.LocalPositions[ToggleButton] = new UiRect(rightEdge - toggleW, pad, toggleW, tabH);
        b.Text[ToggleButton] = "-";
        b.Properties[ToggleButton] = new Dictionary<string, string> { ["StateSelected"] = "false" };
        rightEdge -= toggleW + gap;

        if (player.Voice.ServerEnabled)
        {
            bool muted = !player.Voice.Enabled;
            string muteLabel = panel.Width >= 390f ? Loc.Tr("Mute voice") : panel.Width >= 290f ? Loc.Tr("Voice") : "V";
            float muteW = Math.Clamp(muteLabel.Length * 7f + 34f, 44f, 118f);
            rightEdge -= muteW;
            b.LocalPositions[MuteVoiceToggle] = new UiRect(rightEdge, pad, muteW, tabH);
            b.Text[MuteVoiceToggle] = (muted ? "[x] " : "[ ] ") + muteLabel;
            b.Properties[MuteVoiceToggle] = new Dictionary<string, string> { ["StateSelected"] = muted ? "true" : "false" };
            rightEdge -= gap;
        }
        else b.Hidden.Add(MuteVoiceToggle);

        if (player.TitlesWindow.View is { } titlesView)
        {
            float titlesW = Math.Clamp(tabH + 4f, 24f, 28f);
            rightEdge -= titlesW;
            b.LocalPositions[TitlesButton] = new UiRect(rightEdge, pad, titlesW, tabH);
            bool hasBadge = titlesView.Badge != 0;
            string glyph = ChatInk.Insignia(hasBadge && titlesView.Badge != ChatBadge.Custom ? titlesView.Badge : ChatBadge.Veteran).Trim();
            b.Text[TitlesButton] = hasBadge
                ? PlayerInterface.Tag(ChatInk.BadgeInk(ChatBadge.Style(titlesView.Badge, titlesView.Ink), titlesView.CustomColor))
                    + MyGuiColours.Literal(glyph)
                : MyGuiColours.Literal(glyph);
            b.Properties[TitlesButton] = TabProperties(player.TitlesWindow.IsOpen, 0f, false);
            rightEdge -= gap;
        }
        else b.Hidden.Add(TitlesButton);

        float plusW = Math.Clamp(tabH + 4f, 24f, 30f);
        float plusX = rightEdge - plusW;
        b.LocalPositions[ChannelsButton] = new UiRect(plusX, pad, plusW, tabH);
        float availPx = MathF.Max(40f, plusX - gap - pad);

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
        float padPx = MathF.Max(12f, player.Height * 0.014f);
        float builtInPx = 0f;
        for (int i = 0; i < _visibleBuiltIn.Count; i++)
        {
            string label = chat.TopicLabel(_visibleBuiltIn[i].Topic);
            _builtInLabels[i] = label;
            _builtInWidths[i] = MathF.Max(34f, label.Length * charPx + padPx);
            builtInPx += _builtInWidths[i] + (i > 0 ? gap : 0f);
        }

        int customShown = 0;
        int maxCustom = Math.Min(MaxCustomTabs, _orderedCustom.Count);
        float usedPx = builtInPx;
        for (int i = 0; i < maxCustom; i++)
        {
            string label = _orderedCustom[i].Name;
            float w = MathF.Max(42f, Math.Min(label.Length, 14) * charPx + padPx);
            float need = w + (_visibleBuiltIn.Count + customShown > 0 ? gap : 0f);
            if (customShown > 0 && usedPx + need > availPx) break;
            if (customShown == 0 && usedPx + need > availPx && activeTopic is not { IsCustom: true }) break;

            _customWidths[customShown++] = w;
            usedPx += need;
        }

        int totalTabs = _visibleBuiltIn.Count + customShown;
        float totalGapPx = gap * MathF.Max(0, totalTabs - 1);
        float sumWidths = 0f;
        for (int i = 0; i < _visibleBuiltIn.Count; i++) sumWidths += _builtInWidths[i];
        for (int i = 0; i < customShown; i++) sumWidths += _customWidths[i];

        float usablePx = MathF.Max(32f, availPx - totalGapPx);
        float scaleW = sumWidths > usablePx ? usablePx / sumWidths : MathF.Min(1.18f, usablePx / MathF.Max(1f, sumWidths));
        float xPx = pad;
        float pulse = chat.Pings.UnreadPulse();
        int slot = 0;
        for (int i = 0; i < _visibleBuiltIn.Count; i++)
        {
            var (name, topic) = _visibleBuiltIn[i];
            float wPx = _builtInWidths[i] * scaleW;
            b.LocalPositions[name] = new UiRect(xPx, pad, wPx, tabH);
            xPx += wPx + gap;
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
            b.LocalPositions[widget] = new UiRect(xPx, pad, wPx, tabH);
            xPx += wPx + gap;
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
        1 + (chat.AllowGlobalOptOut || !chat.GlobalJoined ? 1 : 0) + chat.Roster.Channels.Count;

    void BindPopup(UiBindings b, ChatBox chat)
    {
        _popupRows.Clear();
        if (!chat.ChannelsPopupOpen)
        {
            b.Hidden.Add(PopupRoot);
            return;
        }

        var panel = LastBounds.Width > 0f ? LastBounds : CurrentPanelRect();
        float popW = Math.Clamp(player.Width * 0.22f, 240f, 380f);
        float popH = Math.Clamp(player.Height * 0.30f, 220f, 360f);
        float popX = Math.Clamp(panel.X, 4f, MathF.Max(4f, player.Width - popW - 4f));
        float popY = panel.Y + panel.Height + PopupGapPx;
        if (popY + popH > player.Height - 4f) popY = MathF.Max(4f, panel.Y - popH - PopupGapPx);
        b.Positions[PopupRoot] = new UiRect(popX, popY, popW, popH);

        b.Text[PopupTitle] = Loc.Tr("Channels");
        b.Text[PopupClose] = "X";
        b.Text[PopupPrev] = Loc.Tr("Prev");
        b.Text[PopupNext] = Loc.Tr("Next");
        if (chat.CanCreateChannels) b.Text[PopupCreate] = Loc.Tr("Create");
        else b.Hidden.Add(PopupCreate);

        _popupItems.Clear();
        _popupItems.Add((false, null));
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
            bool joined = chat.PopupJoined(isGlobal, ch);
            bool locked = ChatBox.PopupLocked(isGlobal, ch);
            string label = ChatBox.PopupName(isGlobal, ch);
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
            else b.Text[actName] = chat.PopupAction(isGlobal, ch);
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

    static void BindSuggestions(UiBindings b, ChatSuggestions suggestions, UiRect panel, float width, float height)
    {
        if (suggestions.Names.Count == 0)
        {
            b.Hidden.Add(SuggestionsRoot);
            return;
        }

        var lines = suggestions.Names.Select((name, i) => SuggestionLine(suggestions.Prefix + name, i == suggestions.Selected));
        b.Text[SuggestionsBox] = string.Join('\n', lines);

        float dropW = MathF.Min(panel.Width, MathF.Max(DropWidth * width, 160f));
        float dropH = (DropFrame + DropLine * suggestions.Names.Count) * height;
        float dropY = panel.Y + panel.Height + PopupGapPx;
        if (dropY + dropH > height - 4f) dropY = MathF.Max(4f, panel.Y - dropH - PopupGapPx);
        var drop = new UiRect(panel.X, dropY, dropW, dropH);
        float inset = DropInset * drop.Width, frame = DropFrame * height / 2;
        b.Positions[SuggestionsRoot] = drop;
        b.Positions[SuggestionsBox] = new UiRect(drop.X + inset, drop.Y + frame, drop.Width - inset * 2, drop.Height - frame * 2);
    }

    static string SuggestionLine(string text, bool selected) =>
        PlayerInterface.Tag(selected ? ChatInk.Mention : ChatInk.Name) + MyGuiColours.Literal(text);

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
        string ink = PlayerInterface.Tag(entry.IsNotice ? ChatInk.Notice(entry) : ChatInk.TextOf(entry));
        string text = ink + ChatInk.Marked(entry.Text, entry.Mentions, ink);
        if (entry.Topic is not { } topic) return time + text;

        string tag = PlayerInterface.Tag(ChatInk.Tag(topic)) + MyGuiColours.Literal(ChatInk.Letter(topic, entry.CustomChannelName));
        return tag + time + PlayerInterface.Tag(ChatInk.NameOf(entry)) + MyGuiColours.Literal(ChatInk.NameLabel(entry)) + text;
    }

    static string TypingCaption(ChatBox chat)
    {
        var shownTopic = chat.ViewTopic == ChatTopic.Whisper ? ChatTopic.Whisper : chat.Topic;
        string label = chat.TopicLabel(shownTopic);
        string tag = PlayerInterface.Tag(ChatInk.Tag(shownTopic)) + MyGuiColours.Literal(ChatInk.Prefix(shownTopic, label));
        string draft = chat.Draft;
        if (draft.Length == 0) return tag + PlayerInterface.Tag(ChatInk.Hint) + "|" + MyGuiColours.Literal(ChatBox.Hint);

        string beforeCaret = MyGuiColours.Literal(draft[..chat.Caret]);
        if (chat.DraftLinks.Count == 0) return tag + PlayerInterface.Tag(ChatInk.Name) + beforeCaret + "|" + MyGuiColours.Literal(draft[chat.Caret..]);

        string ink = PlayerInterface.Tag(ChatInk.Name);
        var spans = chat.DraftLinks.Select(l => new ChatMention(l.Start, l.Length, false, Item: l)).ToList();
        return tag + ink + ChatInk.Marked(draft, spans, ink);
    }

    #endregion
}
