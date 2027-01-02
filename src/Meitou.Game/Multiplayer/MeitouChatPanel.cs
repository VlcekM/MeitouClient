using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Meitou UI (docs/replication.md "Chat"): the state of <see cref="ChatBox"/> drawn on <see cref="KitCanvas"/> in the HUD's dock pass,
/// in the <see cref="HudLayoutConfig.ChatId"/> dock's box (placed, scaled, resized and hidden in HUD Edit Mode). A dark plate at the box's anchored
/// edge (its top when the dock is anchored to the screen's top, else its bottom), as tall as its lines and capped by the box, with little channel
/// filter buttons along the top (<c>All</c> by default, plus each channel) and the newest lines that fit (they never fade); while typing it shows the
/// whole scrollback over a well with the channel and the draft, the caret blinking, gliding to where the wheel and page keys move it, with a scrollbar
/// when it overflows. Only the channel buttons and the shared places' links (<see cref="ChatLocation"/>) take the mouse (the rest of the message
/// area and the scrollbar pass clicks through); the text is drawn as it is. A ping
/// (<see cref="ChatPings"/>) flashes the plate.
/// </summary>
internal sealed class MeitouChatPanel
{
    #region Drawing

    /// <summary>
    /// Scoped widget ID for the chat panel's channel filter buttons.
    /// </summary>
    const uint ChannelTabIdBase = 0xC4C0u;

    /// <summary>
    /// Widget ID for the proximity voice mute checkbox on the chat panel's top bar.
    /// </summary>
    const uint VoiceMuteId = 0xC4C8u;

    /// <summary>
    /// Scoped widget IDs for the public channels popup list, its top-bar toggle button, the chat collapse toggle button, and the titles button.
    /// </summary>
    const uint PopupScope = 0xC4C9u, ChannelsBtnId = 0xC4CAu, CollapseBtnId = 0xC4CBu, TitlesBtnId = 0xC4CCu;

    /// <summary>
    /// Stable widget IDs for the inline channel-creation controls inside the channels popup.
    /// </summary>
    static readonly ulong CreateNameId = KitMotion.Id(PopupScope, 200), CreatePasswordId = KitMotion.Id(PopupScope, 201),
        CreateInviteId = KitMotion.Id(PopupScope, 202), CreateSubmitId = KitMotion.Id(PopupScope, 203);

    /// <summary>
    /// Channel popup layout in logical pixels.
    /// </summary>
    const float PopupWidth = 290f, PopupRowH = 26f, PopupHeaderH = 26f, PopupPad = 6f, PopupMaxVisible = 8f,
        CreateInputH = 24f, CreateRowGap = 5f;

    /// <summary>
    /// Bounds of the last drawn channels toggle button and open popup so clicks outside both dismiss it cleanly.
    /// </summary>
    UiRect _lastPlusRect, _lastPopupRect;
    bool _lastPopupFromTop;
    float _lastPopupScale = 1f;

    /// <summary>
    /// Draft fields for creating a channel inside the channels popup.
    /// </summary>
    string _createName = "", _createPassword = "";
    bool _createInviteOnly;

    /// <summary>
    /// Reusable scratch lists for <see cref="DrawChannelTabs"/> to avoid per-frame allocations.
    /// </summary>
    static readonly List<ChatTopic?> TabsScratch = [];
    static readonly List<string> LabelsScratch = [];
    static readonly List<float> WidthsScratch = [];
    static readonly List<int> VisibleIdxScratch = [];
    static readonly List<ChatTopic?> ShownScratch = [];

    /// <summary>
    /// Layout in logical pixels: the text size, the padding, the typing well's height and the gap between lines.
    /// </summary>
    const float FontSize = 13f, Pad = 8f, InputHeight = 26f, LineGap = 2f;

    /// <summary>
    /// Channel tab strip layout in logical pixels: font size, button height, horizontal gap, horizontal padding and gap below the strip.
    /// </summary>
    const float TabFontSize = 11f, TabHeight = 20f, TabGap = 4f, TabPadX = 8f, TabBarGap = 5f;

    /// <summary>
    /// The box's logical size while the player has not resized it.
    /// </summary>
    const float DefaultWidth = 460f, DefaultHeight = 300f;

    /// <summary>
    /// The logical sizes the box can be resized between in HUD Edit Mode.
    /// </summary>
    public const float MinLogicalWidth = 220f, MaxLogicalWidth = 1200f, MinLogicalHeight = 90f, MaxLogicalHeight = 600f;

    /// <summary>
    /// The dock's box drawn last frame (empty when the chat was not drawn), for HUD Edit Mode's handle.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// The actual drawn chat plate or collapsed pill last frame (empty when hidden), used as the item drag-and-drop target.
    /// </summary>
    public UiRect LastDropBounds { get; private set; }

    /// <summary>
    /// The scrollback's scroll and scrollbar while typing.
    /// </summary>
    readonly ChatScrollback _scrollback = new();

    /// <summary>
    /// Scroll pause state while the pointer hovers an item link: freezes <see cref="ChatBox.VisibleReceived"/> at the hovered moment so new lines
    /// cannot scroll the link away.
    /// </summary>
    bool _itemHoverPaused;
    int _pausedReceived;
    ChatTopic? _pausedTopic;

    /// <summary>
    /// Draws the panel in <paramref name="placement"/>'s box when there is something to show; in HUD Edit Mode
    /// (<paramref name="editPreview"/>) the whole box is drawn while the game plays on a server. A hidden dock still shows while typing. Drawn at the
    /// dock's <see cref="HudDockPlacement.Opacity"/>, but whole while typing.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH, float baseScale,
        bool editPreview)
    {
        LastBounds = default;
        LastDropBounds = default;
        var chat = player.Chat;
        if (_itemHoverPaused && chat.ViewTopic != _pausedTopic) ClearItemHoverPause(chat);

        _scrollback.Track(chat, _itemHoverPaused);
        if (!chat.OnServer || !(chat.Shown || editPreview))
        {
            ClearItemHoverPause(chat);
            return;
        }

        if (!placement.Visible && !chat.Typing && !chat.ChannelsPopupOpen && !editPreview)
        {
            ClearItemHoverPause(chat);
            return;
        }

        var box = Box(placement, viewportW, viewportH, baseScale);
        LastBounds = box;
        if (chat.Log.Lines.Count == 0 && chat.ViewTopic is null && !chat.Typing && !chat.ChannelsPopupOpen && !editPreview
            && !player.Voice.ServerEnabled && chat.Roster.Channels.Count == 0 && !chat.AllowGlobalOptOut
            && !chat.CanCreateChannels && player.TitlesWindow.View is null)
        {
            ClearItemHoverPause(chat);
            return;
        }

        bool fromTop = placement.Anchor is HudAnchor.TopLeft or HudAnchor.TopCenter or HudAnchor.TopRight;
        bool fromRight = placement.Anchor is HudAnchor.TopRight or HudAnchor.RightBottom or HudAnchor.BottomRight;
        _lastPopupFromTop = fromTop;
        _lastPopupScale = baseScale * placement.Scale;
        if (!chat.ChannelsPopupOpen) _lastPopupRect = default;

        // The dock's opacity, but whole while typing so the draft and the scrollback read.
        bool collapsed = chat.Collapsed && !chat.Typing && !chat.ChannelsPopupOpen && !editPreview;
        bool holdingItem = !editPreview && player.InventoryWindows.Held is not null;
        canvas.Renderer.PushOpacity(chat.Typing || chat.ChannelsPopupOpen ? 1f : placement.Opacity);
        if (collapsed)
        {
            ClearItemHoverPause(chat);
            LastBounds = LastDropBounds = DrawCollapsedPill(canvas, chat, box, _lastPopupScale, fromTop, fromRight, holdingItem);
        }
        else DrawPanel(canvas, player.Voice, player.TitlesWindow, chat, chat.VisibleLines, box, _lastPopupScale, editPreview, fromTop, holdingItem);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Ends an active item-link hover scroll pause, preserving scrollback position if the player is scrolled back while typing.
    /// </summary>
    void ClearItemHoverPause(ChatBox chat)
    {
        if (!_itemHoverPaused) return;

        int skipped = Math.Max(0, chat.VisibleReceived - _pausedReceived);
        _itemHoverPaused = false;
        chat.ScrollPaused = false;
        chat.AdjustScrollOnResume(skipped);
    }

    /// <summary>
    /// The dock's box on screen: the player's size, else the default.
    /// </summary>
    static UiRect Box(HudDockPlacement placement, float viewportW, float viewportH, float baseScale)
    {
        float w = Math.Clamp(placement.Width ?? DefaultWidth, MinLogicalWidth, MaxLogicalWidth);
        float h = Math.Clamp(placement.Height ?? DefaultHeight, MinLogicalHeight, MaxLogicalHeight);
        return placement.ResolveRect(viewportW, viewportH, w, h, baseScale);
    }

    /// <summary>
    /// The plate at the top of <paramref name="box"/> (<paramref name="fromTop"/>) or at its bottom, as tall as its rows (all of the box in the edit
    /// preview), the rows (while typing the whole scrollback, scrolled back and with a scrollbar when it overflows; else the newest that fit) and the
    /// typing well.
    /// </summary>
    void DrawPanel(KitCanvas canvas, VoiceChat voice, TitlesWindow titles, ChatBox chat, IReadOnlyList<ChatEntry> entries, UiRect box, float s,
        bool fill, bool fromTop, bool holdingItem)
    {
        var renderer = canvas.Renderer;
        float px = FontSize * s, pad = Pad * s, lineGap = LineGap * s;
        float normalRowH = ChatRows.RowHeight(renderer, px, lineGap, shout: false);
        float shoutRowH = ChatRows.RowHeight(renderer, px, lineGap, shout: true);
        float tabsH = TabHeight * s + TabBarGap * s;
        float inputH = chat.Typing ? InputHeight * s + pad : 0f;
        float viewBudget = MathF.Max(0f, box.Height - tabsH - inputH - pad * 2f);
        int fit = (int)(viewBudget / normalRowH);

        if (_itemHoverPaused)
        {
            int skipped = Math.Max(0, chat.VisibleReceived - _pausedReceived);
            if (skipped >= entries.Count) ClearItemHoverPause(chat);
            else if (skipped > 0) entries = Slice(entries, 0, entries.Count - skipped);
        }

        // Not typing, only the newest entries can fit: each is a normal row at least.
        if (!chat.Typing) entries = Tail(entries, fit);

        var rows = ChatRows.Wrap(renderer, entries, box.Width - pad * 2f, px);
        if (!chat.Typing) rows = TailToFit(rows, normalRowH, shoutRowH, viewBudget);

        float contentH = ChatRows.TotalHeight(rows, normalRowH, shoutRowH);
        float height = fill ? box.Height : MathF.Min(box.Height, tabsH + contentH + inputH + pad * 2f);
        float top = fromTop ? box.Y : box.Y + box.Height - height;
        var panel = new UiRect(box.X, top, box.Width, height);
        LastDropBounds = panel;
        bool dropHighlight = holdingItem && canvas.Input.Hovers(panel);
        DrawPlate(canvas, panel, s, chat.Pings.Flash(), dropHighlight);

        bool popupBlocksPointer = chat.ChannelsPopupOpen && _lastPopupRect.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        bool barInteractive = !fill && !popupBlocksPointer;
        var tabBar = new UiRect(panel.X + pad, panel.Y + pad, box.Width - pad * 2f, TabHeight * s);
        var tabsArea = !fill ? DrawCollapseButton(canvas, chat, tabBar, s, interactive: barInteractive) : tabBar;
        if (voice.ServerEnabled) tabsArea = DrawVoiceMuteToggle(canvas, voice, tabsArea, s, interactive: barInteractive);
        if (titles.View is { } titlesView) tabsArea = DrawTitlesButton(canvas, chat, titles, titlesView, tabsArea, s, interactive: barInteractive);
        var (tabsOnly, plusR) = SplitChannelsButton(tabsArea, s);
        _lastPlusRect = plusR;
        bool clicked = DrawChannelTabs(canvas, chat, chat.ViewTopic, tabsOnly, s, interactive: barInteractive, registerHitArea: !fill,
            ChannelTabIdBase, chat.Pings, out var picked, out int overflow, out bool hiddenUnread, out bool hiddenUnreadMsg);
        if (clicked) chat.SetViewTopic(picked);

        float plusFlash = hiddenUnreadMsg && !chat.ChannelsPopupOpen ? chat.Pings.UnreadPulse() : 0f;
        DrawChannelsButton(canvas, chat, plusR, overflow, hiddenUnread, plusFlash, s, interactive: barInteractive);

        var view = new UiRect(panel.X, tabBar.Y + tabsH, panel.Width, MathF.Max(0f, height - tabsH - inputH - pad * 2f));
        float back = chat.Typing ? _scrollback.Back(canvas, chat, rows, entries.Count, normalRowH, shoutRowH, view.Height) : 0f;
        bool hoveringItem = false;
        if (rows.Count > 0)
        {
            renderer.PushClip(view);
            var shownRows = CollectionsMarshal.AsSpan(rows);
            hoveringItem = ChatRows.Draw(canvas, shownRows, panel.X + pad, view.Y + view.Height - contentH + back, normalRowH, shoutRowH, px, view,
                fill || popupBlocksPointer ? null : chat.ShowPlace,
                fill || popupBlocksPointer ? null : chat.WhisperReply);
            renderer.PopClip();
        }

        if (hoveringItem)
        {
            if (!_itemHoverPaused)
            {
                _itemHoverPaused = true;
                _pausedReceived = chat.VisibleReceived;
                _pausedTopic = chat.ViewTopic;
                chat.ScrollPaused = true;
            }
        }
        else ClearItemHoverPause(chat);

        if (chat.Typing)
        {
            var well = new UiRect(panel.X + pad, panel.Y + height - pad - InputHeight * s, box.Width - pad * 2f, InputHeight * s);
            _scrollback.DrawBar(canvas, view, contentH, pad);
            DrawTyping(canvas, chat, well, px);
            DrawSuggestions(canvas, chat.Suggestions, well, px, s, below: fromTop);
        }
    }

    /// <summary>
    /// Draws the open channels popup in the overlay layer above HUD docks and windows; returns true when drawn.
    /// </summary>
    public bool DrawPopupOverlay(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        var chat = player.Chat;
        if (!chat.OnServer || !chat.Shown || !chat.ChannelsPopupOpen || _lastPlusRect.Width <= 0f)
        {
            if (canvas.Input.EditingId == CreateNameId || canvas.Input.EditingId == CreatePasswordId) canvas.Input.CancelEdit();
            _lastPopupRect = default;
            return false;
        }

        DrawChannelsPopup(canvas, chat, _lastPlusRect, viewportW, viewportH, _lastPopupScale, _lastPopupFromTop);
        return true;
    }

    /// <summary>
    /// Closes the channels popup when a press lands outside both the popup and its toggle button (world clicks included).
    /// </summary>
    public void ClosePopupIfOutside(Vector2 p)
    {
        if (_lastPlusRect.Contains(p.X, p.Y) || _lastPopupRect.Contains(p.X, p.Y)) return;

        _lastPopupRect = default;
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies over the currently open channels popup or its toggle button.
    /// </summary>
    public bool ContainsPopup(Vector2 p) => _lastPopupRect.Contains(p.X, p.Y) || _lastPlusRect.Contains(p.X, p.Y);

    /// <summary>
    /// Draws a compact <c>Chat</c> expand pill in the dock's anchored corner while collapsed, flashing gold on unread messages and showing a dot for
    /// unread pings.
    /// </summary>
    static UiRect DrawCollapsedPill(KitCanvas canvas, ChatBox chat, UiRect box, float s, bool fromTop, bool fromRight, bool holdingItem)
    {
        float tabPx = TabFontSize * s, padX = 12f * s;
        string label = Loc.Tr("Chat");
        float w = MathF.Max(60f * s, canvas.Renderer.MeasureText(label, tabPx) + padX * 2f);
        float h = (TabHeight + 6f) * s;
        float x = fromRight ? box.X + box.Width - w : box.X;
        float y = fromTop ? box.Y : box.Y + box.Height - h;
        var pill = new UiRect(x, y, w, h);

        canvas.Input.RegisterHitArea(pill);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(CollapseBtnId), pill, Loc.Tr("Show chat"));
        if (clicked) chat.ToggleCollapsed();

        var tokens = canvas.Tokens;
        bool unreadPing = chat.Pings.HasUnreadOutside([]);
        bool unreadMsg = chat.Pings.HasUnreadMessageOutside([]);
        float flash = unreadMsg ? chat.Pings.UnreadPulse() : 0f;
        bool dropHighlight = holdingItem && canvas.Input.Hovers(pill);
        var fill = hovered ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.25f) with { W = 0.90f } : tokens.Plate with { W = 0.78f };
        var rim = dropHighlight ? ChatRows.Ink(ChatInk.OtherMention) : hovered ? tokens.BrassLight with { W = 0.85f } : tokens.PlateRim;
        var ink = hovered ? tokens.PaperLight : tokens.GreyedBright;
        if (flash > 0f) (fill, rim, ink) = ApplyUnreadFlash(fill, rim, ink, tokens, flash);

        canvas.Renderer.Rect(pill, fill, 5f * s, rim);
        canvas.DrawCenteredText(label, pill, tabPx, ink);
        if (unreadPing) DrawUnread(canvas, pill, s);
        return pill;
    }

    /// <summary>
    /// Draws a compact collapse button (<c>-</c>) on the right end of <paramref name="bar"/> and returns the remaining width for other controls.
    /// </summary>
    static UiRect DrawCollapseButton(KitCanvas canvas, ChatBox chat, UiRect bar, float s, bool interactive)
    {
        float btnW = 22f * s, gap = TabGap * s;
        if (bar.Width < btnW + 60f * s) return bar;

        var btnR = new UiRect(bar.X + bar.Width - btnW, bar.Y, btnW, bar.Height);
        bool hovered = false;
        if (interactive)
        {
            canvas.Input.RegisterHitArea(btnR);
            var (isHovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(CollapseBtnId), btnR, Loc.Tr("Hide chat"));
            hovered = isHovered;
            if (clicked) chat.ToggleCollapsed();
        }

        var tokens = canvas.Tokens;
        var fill = hovered ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.20f) with { W = 0.85f } : tokens.WellFill with { W = 0.65f };
        var rim = hovered ? tokens.BrassLight with { W = 0.80f } : tokens.PlateRim with { W = 0.50f };
        var ink = hovered ? tokens.PaperLight : tokens.GreyedBright;
        canvas.Renderer.Rect(btnR, fill, 3f * s, rim);
        canvas.DrawCenteredText("-", btnR, TabFontSize * s, ink);
        return new UiRect(bar.X, bar.Y, MathF.Max(0f, bar.Width - btnW - gap), bar.Height);
    }

    /// <summary>
    /// Draws a compact chat-titles icon button on the right end of <paramref name="bar"/> when titles are enabled on the server, returning the
    /// remaining area for channel tabs.
    /// </summary>
    static UiRect DrawTitlesButton(KitCanvas canvas, ChatBox chat, TitlesWindow titles, ProgressionView view, UiRect bar, float s,
        bool interactive)
    {
        float btnW = 24f * s, gap = TabGap * s;
        if (bar.Width < btnW + 60f * s) return bar;

        var btnR = new UiRect(bar.X + bar.Width - btnW, bar.Y, btnW, bar.Height);
        bool hovered = false;
        if (interactive)
        {
            canvas.Input.RegisterHitArea(btnR);
            var (isHovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(TitlesBtnId), btnR, Loc.Tr("Titles"));
            hovered = isHovered;
            if (clicked)
            {
                chat.ChannelsPopupOpen = false;
                titles.Open();
            }
        }

        var tokens = canvas.Tokens;
        bool active = titles.IsOpen;
        bool hasBadge = view.Badge != 0;
        byte style = ChatBadge.Style(view.Badge, view.Ink);
        var badgeInk = hasBadge ? ChatRows.Ink(ChatInk.BadgeInk(style, view.CustomColor)) : tokens.GreyedBright;
        var fill = active
            ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.25f) with { W = 0.92f }
            : hovered
                ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.20f) with { W = 0.85f }
                : tokens.WellFill with { W = 0.65f };
        var rim = active || hovered ? tokens.BrassLight with { W = 0.80f } : tokens.PlateRim with { W = 0.50f };
        var ink = hasBadge ? badgeInk : hovered || active ? tokens.PaperLight : tokens.GreyedBright;
        string glyph = ChatInk.Insignia(hasBadge && view.Badge != ChatBadge.Custom ? view.Badge : ChatBadge.Veteran).Trim();

        canvas.Renderer.Rect(btnR, fill, 3f * s, rim);
        canvas.DrawCenteredText(glyph, btnR, (TabFontSize + 1f) * s, ink);
        return new UiRect(bar.X, bar.Y, MathF.Max(0f, bar.Width - btnW - gap), bar.Height);
    }

    static (UiRect TabsArea, UiRect ButtonRect) SplitChannelsButton(UiRect bar, float s)
    {
        float btnW = 28f * s, gap = TabGap * s;
        if (bar.Width < btnW + 60f * s) return (bar, default);

        var btnR = new UiRect(bar.X + bar.Width - btnW, bar.Y, btnW, bar.Height);
        var tabsR = new UiRect(bar.X, bar.Y, MathF.Max(0f, bar.Width - btnW - gap), bar.Height);
        return (tabsR, btnR);
    }

    /// <summary>
    /// Draws the overflow/channels toggle button (<c>+</c> or <c>+N</c>), flashing when an overflowed tab has unread messages and showing a dot for
    /// overflowed pings.
    /// </summary>
    static void DrawChannelsButton(KitCanvas canvas, ChatBox chat, UiRect r, int overflow, bool hiddenUnread, float flash, float s,
        bool interactive)
    {
        if (r.Width <= 0f) return;

        bool hovered = false;
        if (interactive)
        {
            canvas.Input.RegisterHitArea(r);
            var (isHovered, _, isClicked, _, _) = canvas.Input.Interact(KitMotion.Id(ChannelsBtnId), r, Loc.Tr("Channels"));
            hovered = isHovered;
            if (isClicked) chat.ChannelsPopupOpen = !chat.ChannelsPopupOpen;
        }

        var tokens = canvas.Tokens;
        bool active = chat.ChannelsPopupOpen;
        var fill = active
            ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.25f) with { W = 0.92f }
            : hovered
                ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.20f) with { W = 0.85f }
                : tokens.WellFill with { W = 0.65f };
        var rim = active || hovered ? tokens.BrassLight with { W = 0.80f } : tokens.PlateRim with { W = 0.50f };
        var ink = active || hovered ? tokens.PaperLight : tokens.GreyedBright;
        if (!active && flash > 0f) (fill, rim, ink) = ApplyUnreadFlash(fill, rim, ink, tokens, flash);

        canvas.Renderer.Rect(r, fill, 3f * s, rim);
        string label = overflow > 0 ? $"+{overflow}" : "+";
        canvas.DrawCenteredText(label, r, TabFontSize * s, ink);
        if (hiddenUnread) DrawUnread(canvas, r, s);
    }

    /// <summary>
    /// Draws a compact proximity-voice mute checkbox on the right end of <paramref name="bar"/> and returns the remaining area for channel tabs.
    /// </summary>
    static UiRect DrawVoiceMuteToggle(KitCanvas canvas, VoiceChat voice, UiRect bar, float s, bool interactive)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        bool muted = !voice.Enabled;
        float tabPx = TabFontSize * s, gap = TabGap * s, padX = 6f * s;
        float boxSz = 13f * s, iconSz = 12f * s, innerGap = 4f * s;
        string label = Loc.Tr("Mute voice");
        bool showLabel = bar.Width >= 340f * s;
        float labelW = showLabel ? renderer.MeasureText(label, tabPx) : 0f;
        float toggleW = padX * 2f + boxSz + innerGap + iconSz + (showLabel ? innerGap + labelW : 0f);
        var toggleR = new UiRect(bar.X + bar.Width - toggleW, bar.Y, toggleW, bar.Height);

        bool hovered = false;
        if (interactive)
        {
            canvas.Input.RegisterHitArea(toggleR);
            var (isHovered, _, isClicked, _, _) = canvas.Input.Interact(KitMotion.Id(VoiceMuteId), toggleR, Loc.Tr("Proximity voice chat"));
            hovered = isHovered;
            if (isClicked) voice.ToggleEnabled();
        }

        var accent = muted ? tokens.BadBright : tokens.PaperLight;
        var fill = muted
            ? Vector4.Lerp(tokens.Plate, tokens.BadBright, 0.20f) with { W = 0.88f }
            : hovered
                ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.25f) with { W = 0.85f }
                : tokens.WellFill with { W = 0.65f };
        var rim = muted
            ? tokens.BadBright with { W = 0.78f }
            : hovered
                ? tokens.BrassLight with { W = 0.65f }
                : tokens.PlateRim with { W = 0.50f };
        renderer.Rect(toggleR, fill, 3f * s, rim);

        float cx = toggleR.X + padX;
        var boxR = new UiRect(cx, toggleR.Y + (toggleR.Height - boxSz) * 0.5f, boxSz, boxSz);
        DrawMuteCheckbox(renderer, tokens, boxR, muted, hovered, s);
        cx += boxSz + innerGap;

        var iconR = new UiRect(cx, toggleR.Y + (toggleR.Height - iconSz) * 0.5f, iconSz, iconSz);
        MeitouVoiceHud.DrawSpeakerIcon(renderer, iconR, muted ? tokens.BadBright : tokens.GreyedBright, muted ? 0f : 0.6f, muted);

        if (showLabel)
        {
            float textY = toggleR.Y + (toggleR.Height - renderer.LineHeight(tabPx)) * 0.5f;
            renderer.DrawText(label, cx + iconSz + innerGap, textY, tabPx, muted ? accent : hovered ? tokens.PaperLight : tokens.GreyedBright);
        }

        return new UiRect(bar.X, bar.Y, MathF.Max(0f, bar.Width - toggleW - gap), bar.Height);
    }

    /// <summary>
    /// Draws the small checkbox square inside the chat bar's voice-mute toggle.
    /// </summary>
    static void DrawMuteCheckbox(Rendering.Ui.MeitouUiRenderer renderer, UiTokens tokens, UiRect r, bool isChecked, bool hovered, float s)
    {
        var atlas = renderer.Atlas;
        var region = isChecked ? atlas.TickOn : atlas.TickOff;
        float bright = hovered ? 1.12f : 1f;
        if (atlas.HasAtlas && region.Valid)
        {
            renderer.Sprite(region, r, new Vector4(bright, bright, bright, 1f));
            return;
        }

        renderer.Rect(r, tokens.WellFill, 2.5f * s, tokens.Main with { W = 0.45f }, 1f);
        if (isChecked)
        {
            float inset = 3f * s;
            renderer.Rect(new UiRect(r.X + inset, r.Y + inset, r.Width - inset * 2f, r.Height - inset * 2f), tokens.BadBright, 1.5f * s);
        }
    }

    /// <summary>
    /// Draws the compact row of visible channel filter buttons (<c>All</c>, built-in channels, and joined custom channels) inside
    /// <paramref name="bar"/>, keeping <c>All</c> and <paramref name="active"/> visible and reporting overflow and hidden unread pings/messages.
    /// </summary>
    internal static bool DrawChannelTabs(KitCanvas canvas, ChatBox chat, ChatTopic? active, UiRect bar, float s, bool interactive,
        bool registerHitArea, uint idBase, ChatPings? pings, out ChatTopic? clicked, out int overflowCount, out bool hiddenUnread,
        out bool hiddenUnreadMessage)
    {
        clicked = active;
        overflowCount = 0;
        hiddenUnread = false;
        hiddenUnreadMessage = false;
        if (bar.Width <= 0f || bar.Height <= 0f) return false;

        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float tabPx = TabFontSize * s, gap = TabGap * s, padX = TabPadX * s;
        TabsScratch.Clear();
        chat.FillAvailableTabs(TabsScratch);
        if (TabsScratch.Count == 0) return false;

        LabelsScratch.Clear();
        WidthsScratch.Clear();
        for (int i = 0; i < TabsScratch.Count; i++)
        {
            string label = chat.TopicLabel(TabsScratch[i]);
            LabelsScratch.Add(label);
            WidthsScratch.Add(MathF.Max(32f * s, renderer.MeasureText(label, tabPx) + padX * 2f));
        }

        VisibleIdxScratch.Clear();
        SelectVisibleTabs(TabsScratch, WidthsScratch, active, bar.Width, gap, VisibleIdxScratch);
        overflowCount = TabsScratch.Count - VisibleIdxScratch.Count;
        ShownScratch.Clear();
        for (int i = 0; i < VisibleIdxScratch.Count; i++) ShownScratch.Add(TabsScratch[VisibleIdxScratch[i]]);

        var shownSpan = CollectionsMarshal.AsSpan(ShownScratch);
        hiddenUnread = pings?.HasUnreadOutside(shownSpan) == true;
        hiddenUnreadMessage = pings?.HasUnreadMessageOutside(shownSpan) == true;
        float pulse = pings?.UnreadPulse() ?? 0f;

        float totalW = gap * (VisibleIdxScratch.Count - 1);
        for (int i = 0; i < VisibleIdxScratch.Count; i++) totalW += WidthsScratch[VisibleIdxScratch[i]];

        float avail = MathF.Max(1f, bar.Width - gap * (VisibleIdxScratch.Count - 1));
        float content = MathF.Max(1f, totalW - gap * (VisibleIdxScratch.Count - 1));
        float shrink = totalW > bar.Width ? MathF.Max(0.2f, avail / content) : 1f;

        bool changed = false;
        float x = bar.X;
        for (int i = 0; i < VisibleIdxScratch.Count; i++)
        {
            int idx = VisibleIdxScratch[i];
            var tab = TabsScratch[idx];
            float w = WidthsScratch[idx] * shrink;
            var r = new UiRect(x, bar.Y, w, bar.Height);
            x += w + gap;

            bool isSelected = active == tab;
            bool hovered = false;
            if (interactive)
            {
                if (registerHitArea) canvas.Input.RegisterHitArea(r);

                int slot = tab is not { } t ? 0 : t.IsCustom ? 100 + t.CustomId : (int)t.Channel + 1;
                var (isHovered, _, isClicked, _, _) = canvas.Input.Interact(KitMotion.Id(idBase, slot), r);
                hovered = isHovered;
                if (isClicked)
                {
                    clicked = tab;
                    changed = true;
                }
            }

            float flash = !isSelected && pings?.UnreadMessage(tab) == true ? pulse : 0f;
            DrawChannelTab(canvas, r, LabelsScratch[idx], tab, isSelected, hovered, flash, tabPx, s, tokens);
            if (pings?.Unread(tab) == true) DrawUnread(canvas, r, s);
        }

        return changed;
    }

    static void SelectVisibleTabs(List<ChatTopic?> tabs, List<float> widths, ChatTopic? active, float barWidth, float gap, List<int> chosen)
    {
        int activeIdx = active is null ? -1 : tabs.IndexOf(active);
        float used = 0f;
        for (int i = 0; i < tabs.Count; i++)
        {
            float needed = widths[i] + (chosen.Count > 0 ? gap : 0f);
            if (chosen.Count > 0 && used + needed > barWidth) continue;

            chosen.Add(i);
            used += needed;
        }

        if (activeIdx >= 0 && !chosen.Contains(activeIdx))
        {
            while (chosen.Count > 1 && used + gap + widths[activeIdx] > barWidth)
            {
                int drop = chosen[^1];
                used -= widths[drop] + gap;
                chosen.RemoveAt(chosen.Count - 1);
            }

            chosen.Add(activeIdx);
        }
    }

    /// <summary>
    /// Draws the floating popup list of public, joined, and opt-outable channels, clamped within the viewport.
    /// </summary>
    void DrawChannelsPopup(KitCanvas canvas, ChatBox chat, UiRect anchor, float viewportW, float viewportH, float s, bool fromTop)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float pad = PopupPad * s, headerH = PopupHeaderH * s, rowH = PopupRowH * s;
        float width = MathF.Min(PopupWidth * s, MathF.Max(180f * s, viewportW - 12f * s));

        if (canvas.Input.CommittedEditId == CreateNameId)
            _createName = ClampText(canvas.Input.CommittedEditText, HubProtocol.MaxChannelNameChars);
        else if (canvas.Input.CommittedEditId == CreatePasswordId)
            _createPassword = ClampText(canvas.Input.CommittedEditText, HubProtocol.MaxChannelPasswordChars);

        bool showGlobal = chat.AllowGlobalOptOut || !chat.GlobalJoined;
        bool canCreate = chat.CanCreateChannels;
        int rowCount = 1 + (showGlobal ? 1 : 0) + chat.Roster.Channels.Count;
        int visibleRows = Math.Clamp(rowCount == 0 ? 1 : rowCount, 1, (int)PopupMaxVisible);
        float listH = visibleRows * rowH;
        float createH = canCreate ? CreateSectionHeight(s) : 0f;
        float height = headerH + listH + createH + pad * (canCreate ? 4f : 3f);

        float x = Math.Clamp(anchor.X + anchor.Width - width, 6f * s, MathF.Max(6f * s, viewportW - width - 6f * s));
        float y = fromTop ? anchor.Y + anchor.Height + 4f * s : anchor.Y - height - 4f * s;
        y = Math.Clamp(y, 6f * s, MathF.Max(6f * s, viewportH - height - 6f * s));
        var popup = new UiRect(x, y, width, height);
        _lastPopupRect = popup;

        canvas.Input.RegisterOverlayHitArea(popup);
        renderer.Rect(popup, tokens.Plate with { W = 0.96f }, 5f * s, tokens.BrassLight with { W = 0.72f });

        float px = TabFontSize * s;
        var titleR = new UiRect(popup.X + pad * 1.5f, popup.Y + pad, popup.Width - pad * 3f - 22f * s, headerH);
        renderer.DrawText(Loc.Tr("Channels"), titleR.X, titleR.Y + (titleR.Height - renderer.LineHeight(px)) * 0.5f, px, tokens.PaperLight);

        var closeR = new UiRect(popup.X + popup.Width - pad - 20f * s, popup.Y + pad + 2f * s, 20f * s, headerH - 4f * s);
        var (closeHov, _, closeClicked, _, _) = canvas.Input.Interact(KitMotion.Id(PopupScope, 0, 1), closeR);
        renderer.Rect(closeR, closeHov ? tokens.BadBright with { W = 0.35f } : tokens.WellFill with { W = 0.65f }, 3f * s, tokens.PlateRim);
        canvas.DrawCenteredText("X", closeR, px, closeHov ? tokens.PaperLight : tokens.GreyedBright);
        if (closeClicked)
        {
            chat.ChannelsPopupOpen = false;
            _lastPopupRect = default;
            return;
        }

        var listR = new UiRect(popup.X + pad, popup.Y + pad + headerH + pad, popup.Width - pad * 2f, listH);
        if (rowCount == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No custom channels are available."), listR, px, tokens.GreyedBright);
        }
        else
        {
            float contentH = rowCount * rowH;
            float scroll = canvas.Input.Scroll(KitMotion.Id(PopupScope, 999), listR, contentH, listR.Height, barPadY: 2f * s, barHitW: 12f * s);
            float innerW = contentH > listH ? listR.Width - 10f * s : listR.Width;
            renderer.PushClip(listR);
            float curY = listR.Y - scroll;
            int idx = 0;
            DrawPopupRow(canvas, chat, new UiRect(listR.X, curY, innerW, rowH), idx++, false, null, px, s);
            curY += rowH;
            if (showGlobal)
            {
                DrawPopupRow(canvas, chat, new UiRect(listR.X, curY, innerW, rowH), idx++, true, null, px, s);
                curY += rowH;
            }

            foreach (var ch in chat.Roster.Channels)
            {
                DrawPopupRow(canvas, chat, new UiRect(listR.X, curY, innerW, rowH), idx++, false, ch, px, s);
                curY += rowH;
            }

            renderer.PopClip();
            if (contentH > listH) canvas.Scrollbar(KitMotion.Id(PopupScope, 999), listR, contentH, listR.Height, insetRight: 1f, padY: 2f);
        }

        if (canCreate)
        {
            var createR = new UiRect(popup.X + pad, listR.Y + listR.Height + pad, popup.Width - pad * 2f, createH);
            DrawCreateChannelSection(canvas, chat, createR, px, s);
        }

        if (canvas.Input.LeftJustPressed && !canvas.Input.Hovers(popup) && !canvas.Input.Hovers(_lastPlusRect))
            chat.ChannelsPopupOpen = false;
    }

    /// <summary>
    /// Total height of the inline channel-creation section inside the channels popup.
    /// </summary>
    static float CreateSectionHeight(float s) => (CreateInputH * 3f + CreateRowGap * 3f + 4f) * s;

    /// <summary>
    /// Draws the inline channel-creation form (name, optional password, invite-only toggle, and Create button) at the bottom of the channels popup.
    /// </summary>
    void DrawCreateChannelSection(KitCanvas canvas, ChatBox chat, UiRect area, float px, float s)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float inputH = CreateInputH * s, gap = CreateRowGap * s;

        renderer.Rect(new UiRect(area.X, area.Y, area.Width, MathF.Max(1f, s)), tokens.PlateRim with { W = 0.6f });
        float y = area.Y + gap + 2f * s;

        var nameR = new UiRect(area.X, y, area.Width, inputH);
        _createName = ClampText(
            MeitouDialogWidgets.DrawTextInput(canvas, CreateNameId, nameR, _createName, Loc.Tr("Channel name"), s, fontSize: TabFontSize),
            HubProtocol.MaxChannelNameChars);
        y += inputH + gap;

        var passR = new UiRect(area.X, y, area.Width, inputH);
        _createPassword = ClampText(
            MeitouDialogWidgets.DrawTextInput(canvas, CreatePasswordId, passR, _createPassword, Loc.Tr("Password (optional)"), s,
                fontSize: TabFontSize, masked: true),
            HubProtocol.MaxChannelPasswordChars);
        y += inputH + gap;

        float btnW = 72f * s;
        var inviteR = new UiRect(area.X, y, MathF.Max(40f, area.Width - btnW - gap), inputH);
        var (invHov, _, invClick, _, _) = canvas.Input.Interact(CreateInviteId, inviteR);
        if (invClick) _createInviteOnly = !_createInviteOnly;

        float boxSz = 14f * s;
        var boxR = new UiRect(inviteR.X + 2f * s, inviteR.Y + (inviteR.Height - boxSz) * 0.5f, boxSz, boxSz);
        MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, _createInviteOnly, invHov, s);
        float textX = boxR.X + boxSz + 6f * s;
        float textY = inviteR.Y + (inviteR.Height - renderer.LineHeight(px)) * 0.5f;
        renderer.DrawText(renderer.FitText(Loc.Tr("Invite-only"), MathF.Max(10f, inviteR.Width - (textX - inviteR.X)), px), textX, textY, px,
            invHov || _createInviteOnly ? tokens.PaperLight : tokens.GreyedBright);

        bool ready = _createName.Trim().Length > 0;
        var submitR = new UiRect(area.X + area.Width - btnW, y, btnW, inputH);
        bool subHov = false, subClick = false;
        if (ready)
        {
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(CreateSubmitId, submitR);
            subHov = hovered;
            subClick = clicked;
        }
        var subFill = !ready
            ? tokens.WellFill with { W = 0.45f }
            : subHov
                ? Vector4.Lerp(tokens.Plate, tokens.BrassLight, 0.28f) with { W = 0.92f }
                : tokens.WellFill with { W = 0.78f };
        var subRim = ready && subHov ? tokens.BrassLight : tokens.PlateRim with { W = ready ? 0.75f : 0.40f };
        var subInk = !ready ? tokens.Greyed : subHov ? tokens.PaperLight : tokens.GreyedBright;
        renderer.Rect(submitR, subFill, 3f * s, subRim);
        canvas.DrawCenteredText(Loc.Tr("Create"), submitR, px * 0.95f, subInk);

        if (ready && subClick && chat.CreateChannel(_createName, _createPassword, _createInviteOnly))
        {
            _createName = "";
            _createPassword = "";
            _createInviteOnly = false;
            canvas.Input.CancelEdit();
            chat.ChannelsPopupOpen = false;
            _lastPopupRect = default;
        }
    }

    /// <summary>
    /// Truncates <paramref name="text"/> to at most <paramref name="maxLength"/> UTF-16 characters.
    /// </summary>
    static string ClampText(string text, int maxLength) => text.Length > maxLength ? text[..maxLength] : text;

    static void DrawPopupRow(KitCanvas canvas, ChatBox chat, UiRect r, int index, bool isGlobal, ChatChannelView? ch, float px, float s)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        bool joined = chat.PopupJoined(isGlobal, ch);
        bool locked = ChatBox.PopupLocked(isGlobal, ch);
        float btnW = 58f * s;
        var nameR = new UiRect(r.X + 4f * s, r.Y + 2f * s, MathF.Max(20f, r.Width - btnW - 10f * s), r.Height - 4f * s);
        var btnR = new UiRect(r.X + r.Width - btnW - 2f * s, r.Y + 2f * s, btnW, r.Height - 4f * s);

        if (joined)
        {
            var (rowHov, _, rowClick, _, _) = canvas.Input.Interact(KitMotion.Id(PopupScope, index + 1, 0), nameR);
            if (rowHov) renderer.Rect(r, tokens.Paper with { W = 0.14f }, 3f * s);
            if (rowClick)
            {
                chat.SetViewTopic(ChatBox.PopupTopic(isGlobal, ch));
                chat.ChannelsPopupOpen = false;
                return;
            }
        }

        string label = ChatBox.PopupName(isGlobal, ch);
        var accent = ChatRows.Ink(ChatInk.Tag(ChatBox.PopupTopic(isGlobal, ch)));
        float textY = nameR.Y + (nameR.Height - renderer.LineHeight(px)) * 0.5f;
        renderer.DrawText(renderer.FitText(label, nameR.Width, px), nameR.X, textY, px, joined ? accent : tokens.GreyedBright);

        if (joined && locked)
        {
            canvas.DrawCenteredText(Loc.Tr("Required"), btnR, px * 0.9f, tokens.GreyedBright);
            return;
        }

        string actionLabel = chat.PopupAction(isGlobal, ch);
        var (btnHov, _, btnClick, _, _) = canvas.Input.Interact(KitMotion.Id(PopupScope, index + 1, 1), btnR);
        var btnFill = joined
            ? (btnHov ? tokens.BadBright with { W = 0.35f } : tokens.WellFill with { W = 0.72f })
            : (btnHov ? Vector4.Lerp(tokens.Plate, accent, 0.35f) : tokens.WellFill with { W = 0.72f });
        canvas.Renderer.Rect(btnR, btnFill, 3f * s, btnHov ? tokens.BrassLight : tokens.PlateRim);
        canvas.DrawCenteredText(actionLabel, btnR, px * 0.92f, btnHov ? tokens.PaperLight : tokens.GreyedBright);
        if (btnClick) chat.JoinOrLeave(isGlobal, ch);
    }

    /// <summary>
    /// The unread ping mark on the tab <paramref name="r"/>: a dot in the colour of a mention of this player in its top right corner.
    /// </summary>
    static void DrawUnread(KitCanvas canvas, UiRect r, float s)
    {
        float size = 6f * s, inset = 3f * s;
        var dot = new UiRect(r.X + r.Width - inset - size, r.Y + inset, size, size);
        canvas.Renderer.Rect(dot, ChatRows.Ink(ChatInk.Mention), size * 0.5f);
    }

    /// <summary>
    /// Draws one compact channel button with channel-tinted active styling (fill, border rim and text brightness) and a smooth pulsing highlight
    /// when <paramref name="flash"/> is greater than zero.
    /// </summary>
    static void DrawChannelTab(KitCanvas canvas, UiRect r, string label, ChatTopic? topic, bool active, bool hovered, float flash, float px,
        float s, UiTokens tokens)
    {
        var accent = topic is { } t ? ChatRows.Ink(ChatInk.Tag(t)) : tokens.PaperLight;
        var activeRim = topic is { } ? accent : tokens.BrassLight;
        var fill = active
            ? Vector4.Lerp(tokens.Plate, accent, 0.22f) with { W = 0.92f }
            : hovered
                ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.25f) with { W = 0.85f }
                : tokens.WellFill with { W = 0.65f };
        var rim = active
            ? activeRim with { W = 0.85f }
            : hovered
                ? tokens.BrassLight with { W = 0.65f }
                : tokens.PlateRim with { W = 0.50f };
        var ink = active
            ? accent
            : hovered
                ? tokens.PaperLight
                : topic is { } ? Vector4.Lerp(tokens.GreyedBright, accent, 0.45f) : tokens.GreyedBright;
        if (!active && flash > 0f) (fill, rim, ink) = ApplyUnreadFlash(fill, rim, ink, tokens, flash);

        canvas.Renderer.Rect(r, fill, 3f * s, rim);
        string text = canvas.Renderer.FitText(label, MathF.Max(8f, r.Width - 6f * s), px);
        canvas.DrawCenteredText(text, r, px, ink);
    }

    /// <summary>
    /// Blends a tab or button's fill, border rim and text colour toward the chat's warm mention highlight according to <paramref name="flash"/>.
    /// </summary>
    static (Vector4 Fill, Vector4 Rim, Vector4 Ink) ApplyUnreadFlash(Vector4 fill, Vector4 rim, Vector4 ink, UiTokens tokens, float flash)
    {
        var pulse = ChatRows.Ink(ChatInk.Mention);
        var targetFill = Vector4.Lerp(tokens.Plate, pulse, 0.50f) with { W = 0.94f };
        return (Vector4.Lerp(fill, targetFill, flash), Vector4.Lerp(rim, pulse with { W = 0.95f }, flash),
            Vector4.Lerp(ink, tokens.PaperLight, flash));
    }

    /// <summary>
    /// The panel's plate, its fill and rim warmed toward paper by a ping's <paramref name="flash"/> (0: none), or rimmed in link blue when
    /// <paramref name="dropHighlight"/> indicates an item is held over it.
    /// </summary>
    static void DrawPlate(KitCanvas canvas, UiRect r, float s, float flash, bool dropHighlight)
    {
        var tokens = canvas.Tokens;
        var fill = Vector4.Lerp(tokens.Plate with { W = 0.78f }, tokens.Paper with { W = 0.9f }, flash);
        var rim = dropHighlight ? ChatRows.Ink(ChatInk.OtherMention) : Vector4.Lerp(tokens.PlateRim, tokens.PaperLight, flash);
        canvas.Renderer.Rect(r, fill, 6f * s, rim);
    }

    /// <summary>
    /// Elements [<paramref name="start"/>, <paramref name="end"/>) of <paramref name="items"/>.
    /// </summary>
    static List<T> Slice<T>(IReadOnlyList<T> items, int start, int end)
    {
        int from = Math.Clamp(start, 0, items.Count);
        int to = Math.Clamp(end, from, items.Count);
        var result = new List<T>(to - from);
        for (int i = from; i < to; i++) result.Add(items[i]);

        return result;
    }

    /// <summary>
    /// The last <paramref name="max"/> of <paramref name="items"/>.
    /// </summary>
    static List<T> Tail<T>(IReadOnlyList<T> items, int max) => [.. items.Skip(Math.Max(0, items.Count - max))];

    /// <summary>
    /// The newest rows from <paramref name="rows"/> whose cumulative height fits within <paramref name="budget"/>.
    /// </summary>
    static List<ChatRow> TailToFit(List<ChatRow> rows, float normalRowH, float shoutRowH, float budget)
    {
        float used = 0f;
        int start = rows.Count;
        while (start > 0)
        {
            float h = ChatRows.HeightOf(rows[start - 1], normalRowH, shoutRowH);
            if (used + h > budget) break;

            used += h;
            start--;
        }

        return start == 0 ? rows : rows.GetRange(start, rows.Count - start);
    }

    #endregion

    #region Typing

    /// <summary>
    /// The <c>@</c> name drop-down's layout in logical pixels: its inner padding, a row's height and its least width.
    /// </summary>
    const float DropPad = 4f, DropRowHeight = 20f, DropMinWidth = 120f;

    /// <summary>
    /// The typing well: the channel's tag, then the draft (scrolled to keep the caret in view) and the blinking caret, or the hint while it is empty.
    /// </summary>
    static void DrawTyping(KitCanvas canvas, ChatBox chat, UiRect r, float px)
    {
        var renderer = canvas.Renderer;
        canvas.Well(r, 4f);
        float pad = 6f * canvas.Scale, y = r.Y + (r.Height - renderer.LineHeight(px)) * 0.5f;
        var shownTopic = chat.ViewTopic == ChatTopic.Whisper ? ChatTopic.Whisper : chat.Topic;
        string tag = ChatInk.Prefix(shownTopic, chat.TopicLabel(shownTopic));
        renderer.DrawText(tag, r.X + pad, y, px, ChatRows.Ink(ChatInk.Tag(shownTopic)));
        float x = r.X + pad + renderer.MeasureText(tag, px);
        var field = new UiRect(x, r.Y, r.X + r.Width - pad - x, r.Height);
        if (chat.Draft.Length == 0)
        {
            renderer.DrawText(renderer.FitText(ChatBox.Hint, field.Width, px), x, y, px, ChatRows.Ink(ChatInk.Hint));
            return;
        }

        string draft = chat.Draft;
        float caretX = renderer.MeasureText(draft[..chat.Caret], px);
        float shift = MathF.Max(0f, caretX - field.Width + 2f);
        renderer.PushClip(field);
        var ink = ChatRows.Ink(ChatInk.Name);
        DrawDraftText(renderer, draft, chat.DraftLinks, x - shift, y, px, ink);
        if (CaretOn()) renderer.Rect(new UiRect(x - shift + caretX, y, 1.5f * canvas.Scale, renderer.LineHeight(px)), ink);

        renderer.PopClip();
    }

    /// <summary>
    /// Draws <paramref name="draft"/> at (<paramref name="x"/>, <paramref name="y"/>), colouring embedded <paramref name="links"/> in link blue.
    /// </summary>
    static void DrawDraftText(Rendering.Ui.MeitouUiRenderer renderer, string draft, IReadOnlyList<ChatItemLink> links, float x, float y, float px,
        Vector4 ink)
    {
        if (links.Count == 0)
        {
            renderer.DrawText(draft, x, y, px, ink);
            return;
        }

        var linkInk = ChatRows.Ink(ChatInk.OtherMention);
        int from = 0;
        for (int i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (link.Start < from || link.Start + link.Length > draft.Length) continue;

            if (link.Start > from) renderer.DrawText(draft[from..link.Start], x + renderer.MeasureText(draft[..from], px), y, px, ink);

            int end = link.Start + link.Length;
            renderer.DrawText(draft[link.Start..end], x + renderer.MeasureText(draft[..link.Start], px), y, px, linkInk);
            from = end;
        }

        if (from < draft.Length) renderer.DrawText(draft[from..], x + renderer.MeasureText(draft[..from], px), y, px, ink);
    }

    /// <summary>
    /// The <c>@</c> name drop-down (<see cref="ChatBox.Suggestions"/>) under the panel's bottom edge (<paramref name="below"/>: a dock anchored to the
    /// screen's top) or rising from the typing well's top over the scrollback: a plate with a row a name, the selected one (the name Tab puts next, or
    /// put last) filled and bright.
    /// </summary>
    static void DrawSuggestions(KitCanvas canvas, ChatSuggestions suggestions, UiRect well, float px, float s, bool below)
    {
        if (suggestions.Names.Count == 0) return;

        var renderer = canvas.Renderer;
        float pad = DropPad * s, rowH = DropRowHeight * s;
        float tagW = renderer.MeasureMonoText(OnlineTag(), px);
        float widest = suggestions.Names.Max(n => renderer.MeasureText(suggestions.Prefix + n, px)) + tagW;
        float width = MathF.Min(well.Width, MathF.Max(DropMinWidth * s, widest + pad * 4f));
        float height = suggestions.Names.Count * rowH + pad * 2f;
        float top = below ? well.Y + well.Height + Pad * s + 2f * s : well.Y - height - 2f * s;
        var plate = new UiRect(well.X, top, width, height);
        renderer.Rect(plate, canvas.Tokens.Plate with { W = 0.96f }, 4f * s, canvas.Tokens.PlateRim);

        for (int i = 0; i < suggestions.Names.Count; i++)
        {
            var row = new UiRect(plate.X + pad, plate.Y + pad + i * rowH, plate.Width - pad * 2f, rowH);
            DrawSuggestion(canvas, suggestions.Prefix + suggestions.Names[i], i == suggestions.Selected, row, px);
        }
    }

    /// <summary>
    /// One name of the drop-down in <paramref name="r"/>: <paramref name="label"/>, then <see cref="OnlineTag"/> in the monospace font (every name
    /// offered is a held seat, <see cref="ChatPings.HeldSeats"/>), on a filled and rimmed row when <paramref name="selected"/>.
    /// </summary>
    static void DrawSuggestion(KitCanvas canvas, string label, bool selected, UiRect r, float px)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float inset = 4f * canvas.Scale;
        if (selected) renderer.Rect(r, Vector4.Lerp(tokens.Plate, tokens.Paper, 0.3f) with { W = 0.92f }, 3f * canvas.Scale, tokens.BrassLight);

        string tag = OnlineTag();
        float tagW = renderer.MeasureMonoText(tag, px);
        float y = r.Y + (r.Height - renderer.LineHeight(px)) * 0.5f;
        string text = renderer.FitText(label, r.Width - inset * 2f - tagW, px);
        float nameW = renderer.DrawText(text, r.X + inset, y, px, selected ? tokens.PaperLight : tokens.GreyedBright);

        renderer.DrawMonoText(tag, r.X + inset + nameW, y, px, ChatRows.Ink(ChatInk.Time));
    }

    /// <summary>
    /// The mark after a drop-down name whose player is online, a space before it.
    /// </summary>
    static string OnlineTag() => " " + Loc.Tr("[online]");

    /// <summary>
    /// Whether the caret shows in this half of its blink (about a second a blink).
    /// </summary>
    static bool CaretOn() => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 2) % 2 == 0;

    #endregion
}
