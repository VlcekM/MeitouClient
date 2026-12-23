using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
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
    /// Base widget ID for the chat panel's channel filter buttons (5 consecutive IDs: All, Global, Local, Faction, Coalition).
    /// </summary>
    const uint ChannelTabIdBase = 0xC4C0u;

    /// <summary>
    /// Widget ID for the proximity voice mute checkbox on the chat panel's top bar.
    /// </summary>
    const uint VoiceMuteId = 0xC4C8u;

    /// <summary>
    /// The ordered channel filter tabs: All (null), then Global, Local, Faction, Coalition.
    /// </summary>
    static readonly ChatChannel?[] ChannelTabs = [null, ChatChannel.Global, ChatChannel.Local, ChatChannel.Faction, ChatChannel.Coalition];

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
    /// The scrollback's scroll and scrollbar while typing.
    /// </summary>
    readonly ChatScrollback _scrollback = new();

    /// <summary>
    /// Draws the panel in <paramref name="placement"/>'s box when there is something to show; in HUD Edit Mode
    /// (<paramref name="editPreview"/>) the whole box is drawn while the game plays on a server. A hidden dock still shows while typing. Drawn at the
    /// dock's <see cref="HudDockPlacement.Opacity"/>, but whole while typing.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH, float baseScale,
        bool editPreview)
    {
        LastBounds = default;
        var chat = player.Chat;
        _scrollback.Track(chat);
        if (!chat.OnServer || !(chat.Shown || editPreview)) return;
        if (!placement.Visible && !chat.Typing && !editPreview) return;

        var box = Box(placement, viewportW, viewportH, baseScale);
        LastBounds = box;
        if (chat.Log.Lines.Count == 0 && chat.ViewChannel is null && !chat.Typing && !editPreview && !player.Voice.ServerEnabled) return;

        bool fromTop = placement.Anchor is HudAnchor.TopLeft or HudAnchor.TopCenter or HudAnchor.TopRight;

        // The dock's opacity, but whole while typing so the draft and the scrollback read.
        canvas.Renderer.PushOpacity(chat.Typing ? 1f : placement.Opacity);
        DrawPanel(canvas, player.Voice, chat, chat.VisibleLines, box, baseScale * placement.Scale, editPreview, fromTop);
        canvas.Renderer.PopOpacity();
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
    void DrawPanel(KitCanvas canvas, VoiceChat voice, ChatBox chat, IReadOnlyList<ChatEntry> entries, UiRect box, float s, bool fill, bool fromTop)
    {
        var renderer = canvas.Renderer;
        float px = FontSize * s, pad = Pad * s, lineGap = LineGap * s;
        float normalRowH = ChatRows.RowHeight(renderer, px, lineGap, shout: false);
        float shoutRowH = ChatRows.RowHeight(renderer, px, lineGap, shout: true);
        float tabsH = TabHeight * s + TabBarGap * s;
        float inputH = chat.Typing ? InputHeight * s + pad : 0f;
        float viewBudget = MathF.Max(0f, box.Height - tabsH - inputH - pad * 2f);
        int fit = (int)(viewBudget / normalRowH);

        // Not typing, only the newest entries can fit: each is a normal row at least.
        if (!chat.Typing) entries = Tail(entries, fit);

        var rows = ChatRows.Wrap(renderer, entries, box.Width - pad * 2f, px);
        if (!chat.Typing) rows = TailToFit(rows, normalRowH, shoutRowH, viewBudget);

        float contentH = ChatRows.TotalHeight(rows, normalRowH, shoutRowH);
        float height = fill ? box.Height : MathF.Min(box.Height, tabsH + contentH + inputH + pad * 2f);
        float top = fromTop ? box.Y : box.Y + box.Height - height;
        var panel = new UiRect(box.X, top, box.Width, height);
        DrawPlate(canvas, panel, s, chat.Pings.Flash());

        var tabBar = new UiRect(panel.X + pad, panel.Y + pad, box.Width - pad * 2f, TabHeight * s);
        var tabsArea = voice.ServerEnabled ? DrawVoiceMuteToggle(canvas, voice, tabBar, s, interactive: !fill) : tabBar;
        bool clicked = DrawChannelTabs(canvas, chat, chat.ViewChannel, tabsArea, s, interactive: !fill, registerHitArea: !fill, ChannelTabIdBase,
            chat.Pings, out var picked);
        if (clicked) chat.SetViewChannel(picked);

        var view = new UiRect(panel.X, tabBar.Y + tabsH, panel.Width, MathF.Max(0f, height - tabsH - inputH - pad * 2f));
        float back = chat.Typing ? _scrollback.Back(canvas, chat, rows, entries.Count, normalRowH, shoutRowH, view.Height) : 0f;
        if (rows.Count > 0)
        {
            renderer.PushClip(view);
            var shownRows = CollectionsMarshal.AsSpan(rows);
            ChatRows.Draw(canvas, shownRows, panel.X + pad, view.Y + view.Height - contentH + back, normalRowH, shoutRowH, px, view,
                fill ? null : chat.ShowPlace);
            renderer.PopClip();
        }

        if (!chat.Typing) return;

        var well = new UiRect(panel.X + pad, panel.Y + height - pad - InputHeight * s, box.Width - pad * 2f, InputHeight * s);
        _scrollback.DrawBar(canvas, view, contentH, pad);
        DrawTyping(canvas, chat, well, px);
        DrawSuggestions(canvas, chat.Suggestions, well, px, s, below: fromTop);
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
    /// Draws the compact row of visible channel filter buttons (<c>All</c>, <c>Global</c>, <c>Local</c>, plus <c>Faction</c> and <c>Coalition</c>
    /// when available in <paramref name="chat"/>) inside <paramref name="bar"/> and returns true with the clicked view in <paramref name="clicked"/>
    /// when one is pressed; a tab with an unread ping in <paramref name="pings"/> (none when null) is marked.
    /// </summary>
    internal static bool DrawChannelTabs(KitCanvas canvas, ChatBox chat, ChatChannel? active, UiRect bar, float s, bool interactive,
        bool registerHitArea, uint idBase, ChatPings? pings, out ChatChannel? clicked)
    {
        clicked = active;
        if (bar.Width <= 0f || bar.Height <= 0f) return false;

        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float tabPx = TabFontSize * s, gap = TabGap * s, padX = TabPadX * s;

        Span<ChatChannel?> visible = stackalloc ChatChannel?[ChannelTabs.Length];
        int count = 0;
        for (int i = 0; i < ChannelTabs.Length; i++)
        {
            if (chat.IsTabVisible(ChannelTabs[i])) visible[count++] = ChannelTabs[i];
        }

        if (count == 0) return false;

        Span<float> widths = stackalloc float[count];
        float totalW = gap * (count - 1);
        for (int i = 0; i < count; i++)
        {
            string label = ChatLog.ViewName(visible[i]);
            widths[i] = MathF.Max(32f * s, renderer.MeasureText(label, tabPx) + padX * 2f);
            totalW += widths[i];
        }

        float avail = MathF.Max(1f, bar.Width - gap * (count - 1));
        float content = MathF.Max(1f, totalW - gap * (count - 1));
        float shrink = totalW > bar.Width ? MathF.Max(0.2f, avail / content) : 1f;
        bool changed = false;
        float x = bar.X;
        for (int i = 0; i < count; i++)
        {
            var tab = visible[i];
            float w = widths[i] * shrink;
            var r = new UiRect(x, bar.Y, w, bar.Height);
            x += w + gap;

            bool isSelected = active == tab;
            bool hovered = false;
            if (interactive)
            {
                if (registerHitArea) canvas.Input.RegisterHitArea(r);

                uint slot = tab is { } ch ? (uint)ch + 1u : 0u;
                var (isHovered, _, isClicked, _, _) = canvas.Input.Interact(KitMotion.Id(idBase + slot), r);
                hovered = isHovered;
                if (isClicked)
                {
                    clicked = tab;
                    changed = true;
                }
            }

            DrawChannelTab(canvas, r, ChatLog.ViewName(tab), tab, isSelected, hovered, tabPx, s, tokens);
            if (pings?.Unread(tab) == true) DrawUnread(canvas, r, s);
        }

        return changed;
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
    /// Draws one compact channel button with channel-tinted active styling (fill, border rim and text brightness).
    /// </summary>
    static void DrawChannelTab(KitCanvas canvas, UiRect r, string label, ChatChannel? channel, bool active, bool hovered, float px, float s,
        UiTokens tokens)
    {
        var accent = channel is { } ch ? ChatRows.Ink(ChatInk.Tag(ch)) : tokens.PaperLight;
        var activeRim = channel is { } ? accent : tokens.BrassLight;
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
                : channel is { } ? Vector4.Lerp(tokens.GreyedBright, accent, 0.45f) : tokens.GreyedBright;

        canvas.Renderer.Rect(r, fill, 3f * s, rim);
        string text = canvas.Renderer.FitText(label, MathF.Max(8f, r.Width - 6f * s), px);
        canvas.DrawCenteredText(text, r, px, ink);
    }

    /// <summary>
    /// The panel's plate, its fill and rim warmed toward paper by a ping's <paramref name="flash"/> (0: none).
    /// </summary>
    static void DrawPlate(KitCanvas canvas, UiRect r, float s, float flash)
    {
        var tokens = canvas.Tokens;
        var fill = Vector4.Lerp(tokens.Plate with { W = 0.78f }, tokens.Paper with { W = 0.9f }, flash);
        var rim = Vector4.Lerp(tokens.PlateRim, tokens.PaperLight, flash);
        canvas.Renderer.Rect(r, fill, 6f * s, rim);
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
        string tag = ChatInk.Prefix(chat.Channel);
        renderer.DrawText(tag, r.X + pad, y, px, ChatRows.Ink(ChatInk.Tag(chat.Channel)));
        float x = r.X + pad + renderer.MeasureText(tag, px);
        var field = new UiRect(x, r.Y, r.X + r.Width - pad - x, r.Height);
        if (chat.Draft.Length == 0)
        {
            renderer.DrawText(renderer.FitText(ChatBox.Hint, field.Width, px), x, y, px, ChatRows.Ink(ChatInk.Hint));
            return;
        }

        float caretX = renderer.MeasureText(chat.Draft[..chat.Caret], px);
        float shift = MathF.Max(0f, caretX - field.Width + 2f);
        renderer.PushClip(field);
        var ink = ChatRows.Ink(ChatInk.Name);
        renderer.DrawText(chat.Draft, x - shift, y, px, ink);
        if (CaretOn()) renderer.Rect(new UiRect(x - shift + caretX, y, 1.5f * canvas.Scale, renderer.LineHeight(px)), ink);

        renderer.PopClip();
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
        float widest = suggestions.Names.Max(n => renderer.MeasureText("@" + n, px)) + tagW;
        float width = MathF.Min(well.Width, MathF.Max(DropMinWidth * s, widest + pad * 4f));
        float height = suggestions.Names.Count * rowH + pad * 2f;
        float top = below ? well.Y + well.Height + Pad * s + 2f * s : well.Y - height - 2f * s;
        var plate = new UiRect(well.X, top, width, height);
        renderer.Rect(plate, canvas.Tokens.Plate with { W = 0.96f }, 4f * s, canvas.Tokens.PlateRim);

        for (int i = 0; i < suggestions.Names.Count; i++)
        {
            var row = new UiRect(plate.X + pad, plate.Y + pad + i * rowH, plate.Width - pad * 2f, rowH);
            DrawSuggestion(canvas, suggestions.Names[i], i == suggestions.Selected, row, px);
        }
    }

    /// <summary>
    /// One name of the drop-down in <paramref name="r"/>: <c>@</c> and the name, then <see cref="OnlineTag"/> in the monospace font (every name offered
    /// is a held seat, <see cref="ChatPings.HeldSeats"/>), on a filled and rimmed row when <paramref name="selected"/>.
    /// </summary>
    static void DrawSuggestion(KitCanvas canvas, string name, bool selected, UiRect r, float px)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float inset = 4f * canvas.Scale;
        if (selected) renderer.Rect(r, Vector4.Lerp(tokens.Plate, tokens.Paper, 0.3f) with { W = 0.92f }, 3f * canvas.Scale, tokens.BrassLight);

        string tag = OnlineTag();
        float tagW = renderer.MeasureMonoText(tag, px);
        float y = r.Y + (r.Height - renderer.LineHeight(px)) * 0.5f;
        string text = renderer.FitText("@" + name, r.Width - inset * 2f - tagW, px);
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
