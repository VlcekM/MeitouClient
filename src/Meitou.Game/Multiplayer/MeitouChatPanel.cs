using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Meitou UI (docs/replication.md "Chat"): the state of <see cref="ChatBox"/> drawn on <see cref="KitCanvas"/> in the HUD's dock pass,
/// in the <see cref="HudLayoutConfig.ChatId"/> dock's box (placed, scaled, resized and hidden in HUD Edit Mode). A dark plate at the box's bottom, as
/// tall as its lines and capped by the box, whose lines fade with their age; while typing it is solid and shows the whole scrollback over a well with
/// the channel and the draft, the caret blinking, gliding to where the wheel and page keys move it, with a scrollbar when it overflows. It never takes
/// the mouse (the scrollbar only shows where the scrollback is); the text is drawn as it is.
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
        var entries = chat.Typing ? chat.Log.Lines : chat.ShownEntries;
        if (entries.Count == 0 && !chat.Typing && !editPreview) return;

        float alpha = chat.Typing || editPreview ? 1f : entries.Max(chat.AlphaOf);
        DrawPanel(canvas, chat, entries, box, alpha, baseScale * placement.Scale, editPreview);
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
    /// The plate at the bottom of <paramref name="box"/>, as tall as its rows (all of the box in the edit preview), the rows (while typing the whole
    /// scrollback, scrolled back and with a scrollbar when it overflows; else the newest that fit) and the typing well.
    /// </summary>
    void DrawPanel(KitCanvas canvas, ChatBox chat, IReadOnlyList<ChatEntry> entries, UiRect box, float alpha, float s, bool fill)
    {
        var renderer = canvas.Renderer;
        float px = FontSize * s, pad = Pad * s;
        float rowH = renderer.LineHeight(px) + LineGap * s;
        float inputH = chat.Typing ? InputHeight * s + pad : 0f;
        var rows = Rows(renderer, chat, entries, box.Width - pad * 2f, px);
        if (!chat.Typing) rows = Newest(rows, (int)(MathF.Max(0f, box.Height - inputH - pad * 2f) / rowH));

        float contentH = rows.Count * rowH;
        float height = fill ? box.Height : MathF.Min(box.Height, contentH + inputH + pad * 2f);
        var panel = new UiRect(box.X, box.Y + box.Height - height, box.Width, height);
        DrawPlate(canvas, panel, alpha, s);

        var view = new UiRect(panel.X, panel.Y + pad, panel.Width, MathF.Max(0f, height - inputH - pad * 2f));
        float back = chat.Typing ? _scrollback.Back(canvas, chat, rows.ConvertAll(r => r.Entry), entries.Count, rowH, view.Height) : 0f;
        renderer.PushClip(view);
        DrawRows(renderer, rows, panel.X + pad, view.Y + view.Height - contentH + back, rowH, px);
        renderer.PopClip();

        if (!chat.Typing) return;

        var well = new UiRect(panel.X + pad, panel.Y + height - pad - InputHeight * s, box.Width - pad * 2f, InputHeight * s);
        _scrollback.DrawBar(canvas, view, contentH, pad);
        DrawTyping(canvas, chat, well, px);
    }

    /// <summary>
    /// The panel's plate at <paramref name="alpha"/>.
    /// </summary>
    static void DrawPlate(KitCanvas canvas, UiRect r, float alpha, float s)
    {
        var tokens = canvas.Tokens;
        canvas.Renderer.Rect(r, tokens.Plate with { W = 0.78f * alpha }, 6f * s, tokens.PlateRim with { W = tokens.PlateRim.W * alpha });
    }

    #endregion

    #region Lines

    /// <summary>
    /// One wrapped line of an entry: its text, how strongly it shows, and the coloured spans it starts with (the channel's tag, an admin's tag and the
    /// sender's name, on an entry's first line).
    /// </summary>
    /// <param name="Text">The line's text after the spans.</param>
    /// <param name="Ink">The text's colour.</param>
    /// <param name="Alpha">How strongly it shows.</param>
    /// <param name="Tag">The channel's tag (empty: none).</param>
    /// <param name="TagInk">The tag's colour.</param>
    /// <param name="Admin">The admin's tag (empty: none).</param>
    /// <param name="Name">The sender's name and its colon (empty: none).</param>
    /// <param name="Entry">The index of the entry it is of.</param>
    readonly record struct Row(string Text, Vector4 Ink, float Alpha, string Tag, Vector4 TagInk, string Admin, string Name, int Entry);

    /// <summary>
    /// The entries wrapped to <paramref name="width"/>.
    /// </summary>
    static List<Row> Rows(MeitouUiRenderer renderer, ChatBox chat, IReadOnlyList<ChatEntry> entries, float width, float px)
    {
        var rows = new List<Row>();
        for (int i = 0; i < entries.Count; i++) AddRows(renderer, rows, entries[i], i, chat.AlphaOf(entries[i]), width, px);

        return rows;
    }

    /// <summary>
    /// The newest <paramref name="max"/> of <paramref name="rows"/>.
    /// </summary>
    static List<Row> Newest(List<Row> rows, int max) => rows.Count > max ? rows.GetRange(rows.Count - max, max) : rows;

    /// <summary>
    /// Adds <paramref name="entry"/>'s wrapped lines: the first starts with the channel's tag, an admin's tag and the sender's name when they fit on it.
    /// </summary>
    static void AddRows(MeitouUiRenderer renderer, List<Row> rows, ChatEntry entry, int index, float alpha, float width, float px)
    {
        if (entry.Channel is not { } channel)
        {
            var noticeInk = Ink(ChatInk.Tag(null));
            foreach (string line in renderer.WrapText(entry.Text, width, px))
                rows.Add(new(line, noticeInk, alpha, "", noticeInk, "", "", index));

            return;
        }

        string tag = ChatInk.Prefix(channel), admin = ChatInk.AdminPrefix(entry), name = entry.Sender + ": ";
        string head = tag + admin + name;
        var lines = renderer.WrapText(head + entry.Text, width, px);
        for (int i = 0; i < lines.Count; i++)
        {
            bool spans = i == 0 && lines[0].StartsWith(head, StringComparison.Ordinal);
            string text = spans ? lines[0][head.Length..] : lines[i];
            var tagInk = Ink(ChatInk.Tag(channel));
            rows.Add(new(text, Ink(ChatInk.Text), alpha, spans ? tag : "", tagInk, spans ? admin : "", spans ? name : "", index));
        }
    }

    /// <summary>
    /// Draws <paramref name="rows"/> from (<paramref name="x"/>, <paramref name="y"/>) down, each span in its colour.
    /// </summary>
    static void DrawRows(MeitouUiRenderer renderer, List<Row> rows, float x, float y, float rowH, float px)
    {
        foreach (var row in rows)
        {
            float at = x;
            renderer.DrawText(row.Tag, at, y, px, row.TagInk with { W = row.Alpha });
            at += renderer.MeasureText(row.Tag, px);
            renderer.DrawText(row.Admin, at, y, px, Ink(ChatInk.AdminTag) with { W = row.Alpha });
            at += renderer.MeasureText(row.Admin, px);
            renderer.DrawText(row.Name, at, y, px, Ink(ChatInk.Name) with { W = row.Alpha });
            at += renderer.MeasureText(row.Name, px);
            renderer.DrawText(row.Text, at, y, px, row.Ink with { W = row.Alpha });
            y += rowH;
        }
    }

    /// <summary>
    /// A MyGUI "r g b" colour as the renderer's.
    /// </summary>
    static Vector4 Ink(string rgb) => MyGuiColours.Parse(rgb, Vector4.One);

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
        renderer.DrawText(tag, r.X + pad, y, px, Ink(ChatInk.Tag(chat.Channel)));
        float x = r.X + pad + renderer.MeasureText(tag, px);
        var field = new UiRect(x, r.Y, r.X + r.Width - pad - x, r.Height);
        if (chat.Draft.Length == 0)
        {
            renderer.DrawText(renderer.FitText(ChatBox.Hint, field.Width, px), x, y, px, Ink(ChatInk.Hint));
            return;
        }

        float caretX = renderer.MeasureText(chat.Draft[..chat.Caret], px);
        float shift = MathF.Max(0f, caretX - field.Width + 2f);
        renderer.PushClip(field);
        renderer.DrawText(chat.Draft, x - shift, y, px, Ink(ChatInk.Name));
        if (CaretOn()) renderer.Rect(new UiRect(x - shift + caretX, y, 1.5f * canvas.Scale, renderer.LineHeight(px)), Ink(ChatInk.Name));

        renderer.PopClip();
    }

    /// <summary>
    /// Whether the caret shows in this half of its blink (about a second a blink).
    /// </summary>
    static bool CaretOn() => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 2) % 2 == 0;

    #endregion
}
