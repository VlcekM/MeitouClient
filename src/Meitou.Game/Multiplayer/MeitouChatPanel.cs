using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Meitou UI (docs/replication.md "Chat"): the state of <see cref="ChatBox"/> drawn on <see cref="KitCanvas"/> in the HUD's dock pass,
/// in the <see cref="HudLayoutConfig.ChatId"/> dock's box (placed, scaled, resized and hidden in HUD Edit Mode). A dark plate at the box's anchored
/// edge (its top when the dock is anchored to the screen's top, else its bottom), as tall as its lines and capped by the box, with the newest lines
/// that fit (they never fade); while typing it shows the whole scrollback over a well with the channel and the draft, the caret blinking, gliding to
/// where the wheel and page keys move it, with a scrollbar when it overflows. It never takes the mouse (the scrollbar only shows where the scrollback
/// is); the text is drawn as it is. A ping (<see cref="ChatPings"/>) flashes the plate.
/// </summary>
internal sealed class MeitouChatPanel
{
    #region Drawing

    /// <summary>
    /// Layout in logical pixels: the text size, the padding, the typing well's height and the gap between lines.
    /// </summary>
    const float FontSize = 13f, Pad = 8f, InputHeight = 26f, LineGap = 2f;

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
    /// (<paramref name="editPreview"/>) the whole box is drawn while the game plays on a server. A hidden dock still shows while typing.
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
        var entries = chat.Log.Lines;
        if (entries.Count == 0 && !chat.Typing && !editPreview) return;

        bool fromTop = placement.Anchor is HudAnchor.TopLeft or HudAnchor.TopCenter or HudAnchor.TopRight;
        DrawPanel(canvas, chat, entries, box, baseScale * placement.Scale, editPreview, fromTop);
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
    void DrawPanel(KitCanvas canvas, ChatBox chat, IReadOnlyList<ChatEntry> entries, UiRect box, float s, bool fill, bool fromTop)
    {
        var renderer = canvas.Renderer;
        float px = FontSize * s, pad = Pad * s;
        float rowH = renderer.LineHeight(px) + LineGap * s;
        float inputH = chat.Typing ? InputHeight * s + pad : 0f;
        int fit = (int)(MathF.Max(0f, box.Height - inputH - pad * 2f) / rowH);

        // Not typing, only the newest entries can fit: each is a row at least.
        if (!chat.Typing) entries = Tail(entries, fit);

        var rows = ChatRows.Wrap(renderer, entries, box.Width - pad * 2f, px);
        if (!chat.Typing) rows = Tail(rows, fit);

        float contentH = rows.Count * rowH;
        float height = fill ? box.Height : MathF.Min(box.Height, contentH + inputH + pad * 2f);
        float top = fromTop ? box.Y : box.Y + box.Height - height;
        var panel = new UiRect(box.X, top, box.Width, height);
        DrawPlate(canvas, panel, s, chat.Pings.Flash());

        var view = new UiRect(panel.X, panel.Y + pad, panel.Width, MathF.Max(0f, height - inputH - pad * 2f));
        float back = chat.Typing ? _scrollback.Back(canvas, chat, rows, entries.Count, rowH, view.Height) : 0f;
        renderer.PushClip(view);
        ChatRows.Draw(renderer, CollectionsMarshal.AsSpan(rows), panel.X + pad, view.Y + view.Height - contentH + back, rowH, px);
        renderer.PopClip();

        if (!chat.Typing) return;

        var well = new UiRect(panel.X + pad, panel.Y + height - pad - InputHeight * s, box.Width - pad * 2f, InputHeight * s);
        _scrollback.DrawBar(canvas, view, contentH, pad);
        DrawTyping(canvas, chat, well, px);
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

    #endregion

    #region Typing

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
    /// Whether the caret shows in this half of its blink (about a second a blink).
    /// </summary>
    static bool CaretOn() => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 2) % 2 == 0;

    #endregion
}
