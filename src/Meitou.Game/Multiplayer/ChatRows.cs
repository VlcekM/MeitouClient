using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// One wrapped line of a chat entry in the Meitou UI: its text and the coloured spans it starts with (the channel's tag, an
/// admin's tag and the sender's name, on an entry's first line).
/// </summary>
/// <param name="Text">The line's text after the spans.</param>
/// <param name="Ink">The text's colour.</param>
/// <param name="Tag">The channel's tag (empty: none).</param>
/// <param name="TagInk">The tag's colour.</param>
/// <param name="Admin">The admin's tag (empty: none).</param>
/// <param name="Name">The sender's name and its colon (empty: none).</param>
/// <param name="Entry">The index of the entry it is of.</param>
/// <param name="Mention">Where <paramref name="Text"/> holds (a part of) the entry's mention of this player (<see cref="ChatEntry.Mention"/>), drawn bold
/// and underlined; length 0: none.</param>
internal readonly record struct ChatRow(string Text, Vector4 Ink, string Tag, Vector4 TagInk, string Admin, string Name, int Entry,
    (int Start, int Length) Mention = default);

/// <summary>
/// The chat's lines as the Meitou UI lays them out (docs/replication.md "Chat"): wrapped into <see cref="ChatRow"/>s and drawn with each span in its
/// colour and a mention of this player bold and underlined, the same in the chat panel (<see cref="MeitouChatPanel"/>) and the Overview's chat history
/// (<see cref="MeitouChatHistory"/>).
/// </summary>
internal static class ChatRows
{
    #region Drawing

    /// <summary>
    /// Draws <paramref name="rows"/> from (<paramref name="x"/>, <paramref name="y"/>) down, each span in its colour.
    /// </summary>
    public static void Draw(MeitouUiRenderer renderer, ReadOnlySpan<ChatRow> rows, float x, float y, float rowH, float px)
    {
        foreach (var row in rows)
        {
            float at = x;
            renderer.DrawText(row.Tag, at, y, px, row.TagInk);
            at += renderer.MeasureText(row.Tag, px);
            renderer.DrawText(row.Admin, at, y, px, Ink(ChatInk.AdminTag));
            at += renderer.MeasureText(row.Admin, px);
            renderer.DrawText(row.Name, at, y, px, Ink(ChatInk.Name));
            at += renderer.MeasureText(row.Name, px);
            renderer.DrawText(row.Text, at, y, px, row.Ink);
            if (row.Mention.Length > 0) DrawMention(renderer, row, at, y, px);

            y += rowH;
        }
    }

    /// <summary>
    /// Draws <paramref name="row"/>'s mention over its text drawn from <paramref name="x"/>: once more a little to the right (bold) and underlined.
    /// </summary>
    static void DrawMention(MeitouUiRenderer renderer, ChatRow row, float x, float y, float px)
    {
        var (start, length) = row.Mention;
        string mention = row.Text.Substring(start, length);
        float from = x + renderer.MeasureText(row.Text[..start], px);
        float thickness = MathF.Max(1f, px / 13f);
        renderer.DrawText(mention, from + thickness * 0.6f, y, px, row.Ink);

        float underlineY = y + renderer.LineHeight(px) - thickness;
        renderer.Rect(new UiRect(from, underlineY, renderer.MeasureText(mention, px) + thickness * 0.6f, thickness), row.Ink);
    }

    /// <summary>
    /// A MyGUI "r g b" colour as the renderer's.
    /// </summary>
    public static Vector4 Ink(string rgb) => MyGuiColours.Parse(rgb, Vector4.One);

    #endregion

    #region Wrapping

    /// <summary>
    /// <paramref name="entries"/> wrapped to <paramref name="width"/>.
    /// </summary>
    public static List<ChatRow> Wrap(MeitouUiRenderer renderer, IReadOnlyList<ChatEntry> entries, float width, float px)
    {
        var rows = new List<ChatRow>();
        for (int i = 0; i < entries.Count; i++) Add(renderer, rows, entries[i], i, width, px);

        return rows;
    }

    /// <summary>
    /// Adds <paramref name="entry"/>'s wrapped lines: the first starts with the channel's tag, an admin's tag and the sender's name when they fit on it.
    /// </summary>
    static void Add(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, int index, float width, float px)
    {
        if (entry.Channel is not { } channel)
        {
            var noticeInk = Ink(ChatInk.Notice(entry));
            foreach (string line in renderer.WrapText(entry.Text, width, px))
                rows.Add(new(line, noticeInk, "", noticeInk, "", "", index));

            return;
        }

        string tag = ChatInk.Prefix(channel), admin = ChatInk.AdminPrefix(entry), name = entry.Sender + ": ";
        string head = tag + admin + name;
        string full = head + entry.Text;
        var mention = entry.Mention.Length > 0 ? (head.Length + entry.Mention.Start, entry.Mention.Length) : default;
        var lines = renderer.WrapText(full, width, px);
        int cursor = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            bool spans = i == 0 && lines[0].StartsWith(head, StringComparison.Ordinal);
            int cut = spans ? head.Length : 0;
            var (start, length) = Locate(full, ref cursor, lines[i], mention);
            var rowMention = length > 0 && start >= cut ? (start - cut, length) : default;
            string text = lines[i][cut..];
            var tagInk = Ink(ChatInk.Tag(channel));
            rows.Add(new(text, Ink(ChatInk.Text), spans ? tag : "", tagInk, spans ? admin : "", spans ? name : "", index, rowMention));
        }
    }

    /// <summary>
    /// Where wrapped <paramref name="line"/> holds the part of <paramref name="full"/>'s <paramref name="span"/> it shows: its characters are matched to
    /// <paramref name="full"/>'s from <paramref name="cursor"/> on (the spaces wrapping dropped skipped, a cut-off end left), and the cursor moves past
    /// them. Length 0 when it holds none of the span.
    /// </summary>
    static (int Start, int Length) Locate(string full, ref int cursor, string line, (int Start, int Length) span)
    {
        int first = -1, last = -1;
        for (int i = 0; i < line.Length; i++)
        {
            while (cursor < full.Length && full[cursor] != line[i] && full[cursor] == ' ') cursor++;
            if (cursor >= full.Length || full[cursor] != line[i]) break;

            if (cursor >= span.Start && cursor < span.Start + span.Length)
            {
                if (first < 0) first = i;
                last = i;
            }

            cursor++;
        }

        return first < 0 ? default : (first, last - first + 1);
    }

    #endregion
}
