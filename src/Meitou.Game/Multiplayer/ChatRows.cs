using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// One wrapped line of a chat entry in the Meitou UI: its text and the coloured spans it starts with (the time, the channel's tag, an
/// admin's tag and the sender's name, on an entry's first line).
/// </summary>
/// <param name="Text">The line's text after the spans.</param>
/// <param name="Ink">The text's colour.</param>
/// <param name="Tag">The channel's tag (empty: none).</param>
/// <param name="TagInk">The tag's colour.</param>
/// <param name="Admin">The admin's tag (empty: none).</param>
/// <param name="Name">The sender's name and its colon (empty: none).</param>
/// <param name="Entry">The index of the entry it is of.</param>
/// <param name="Mentions">The (parts of) the entry's mentions (<see cref="ChatEntry.Mentions"/>) <paramref name="Text"/> holds, where it holds them, in
/// order: each drawn in its colour, one of this player also bold and underlined; null: none.</param>
/// <param name="Time">The entry's time (<see cref="ChatInk.TimePrefix"/>; empty: none), before the tag.</param>
internal readonly record struct ChatRow(string Text, Vector4 Ink, string Tag, Vector4 TagInk, string Admin, string Name, int Entry,
    IReadOnlyList<ChatMention>? Mentions = null, string Time = "");

/// <summary>
/// The chat's lines as the Meitou UI lays them out (docs/replication.md "Chat"): wrapped into <see cref="ChatRow"/>s and drawn with each span in its
/// colour, each mention in its own and one of this player bold and underlined, the same in the chat panel (<see cref="MeitouChatPanel"/>) and the Overview's chat history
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
            renderer.DrawText(row.Time, at, y, px, Ink(ChatInk.Time));
            at += renderer.MeasureText(row.Time, px);
            renderer.DrawText(row.Tag, at, y, px, row.TagInk);
            at += renderer.MeasureText(row.Tag, px);
            renderer.DrawText(row.Admin, at, y, px, Ink(ChatInk.AdminTag));
            at += renderer.MeasureText(row.Admin, px);
            renderer.DrawText(row.Name, at, y, px, Ink(ChatInk.Name));
            at += renderer.MeasureText(row.Name, px);
            DrawText(renderer, row, at, y, px);

            y += rowH;
        }
    }

    /// <summary>
    /// Draws <paramref name="row"/>'s text from <paramref name="x"/>: the plain parts in its colour, each mention in its own.
    /// </summary>
    static void DrawText(MeitouUiRenderer renderer, ChatRow row, float x, float y, float px)
    {
        if (row.Mentions is not { Count: > 0 } mentions)
        {
            renderer.DrawText(row.Text, x, y, px, row.Ink);
            return;
        }

        int from = 0;
        foreach (var mention in mentions)
        {
            DrawPart(renderer, row.Text, from, mention.Start, x, y, px, row.Ink);
            DrawMention(renderer, row.Text, mention, x, y, px);
            from = mention.Start + mention.Length;
        }

        DrawPart(renderer, row.Text, from, row.Text.Length, x, y, px, row.Ink);
    }

    /// <summary>
    /// Draws <paramref name="text"/> from <paramref name="start"/> to <paramref name="end"/> where it stands in the whole drawn from <paramref name="x"/>.
    /// </summary>
    static void DrawPart(MeitouUiRenderer renderer, string text, int start, int end, float x, float y, float px, Vector4 ink)
    {
        if (end <= start) return;

        renderer.DrawText(text[start..end], x + renderer.MeasureText(text[..start], px), y, px, ink);
    }

    /// <summary>
    /// Draws <paramref name="mention"/> of <paramref name="text"/> drawn from <paramref name="x"/> in its colour; one of this player once more a little
    /// to the right (bold) and underlined.
    /// </summary>
    static void DrawMention(MeitouUiRenderer renderer, string text, ChatMention mention, float x, float y, float px)
    {
        var ink = Ink(ChatInk.Of(mention));
        int end = mention.Start + mention.Length;
        DrawPart(renderer, text, mention.Start, end, x, y, px, ink);
        if (!mention.Own) return;

        string part = text[mention.Start..end];
        float from = x + renderer.MeasureText(text[..mention.Start], px);
        float thickness = MathF.Max(1f, px / 13f);
        renderer.DrawText(part, from + thickness * 0.6f, y, px, ink);

        float underlineY = y + renderer.LineHeight(px) - thickness;
        renderer.Rect(new UiRect(from, underlineY, renderer.MeasureText(part, px) + thickness * 0.6f, thickness), ink);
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
    /// Adds <paramref name="entry"/>'s wrapped lines: the first starts with the time, the channel's tag, an admin's tag and the sender's name when they
    /// fit on it.
    /// </summary>
    static void Add(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, int index, float width, float px)
    {
        string time = ChatInk.TimePrefix(entry);
        if (entry.Channel is not { } channel)
        {
            AddNotice(renderer, rows, entry, time, index, width, px);
            return;
        }

        string tag = ChatInk.Prefix(channel), admin = ChatInk.AdminPrefix(entry), name = entry.Sender + ": ";
        string head = time + tag + admin + name;
        string full = head + entry.Text;
        var mentions = entry.Mentions.Select(m => m with { Start = head.Length + m.Start }).ToList();
        var lines = renderer.WrapText(full, width, px);
        int cursor = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            bool spans = i == 0 && lines[0].StartsWith(head, StringComparison.Ordinal);
            int cut = spans ? head.Length : 0;
            var rowMentions = Locate(full, ref cursor, lines[i], mentions, cut);
            string text = lines[i][cut..];
            var tagInk = Ink(ChatInk.Tag(channel));
            string rowTime = spans ? time : "";
            rows.Add(new(text, Ink(ChatInk.Text), spans ? tag : "", tagInk, spans ? admin : "", spans ? name : "", index, rowMentions, rowTime));
        }
    }

    /// <summary>
    /// Adds the wrapped lines of <paramref name="entry"/>, a notice, in its colour: the first starts with <paramref name="time"/> when it fits on it.
    /// </summary>
    static void AddNotice(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, string time, int index, float width, float px)
    {
        var ink = Ink(ChatInk.Notice(entry));
        var lines = renderer.WrapText(time + entry.Text, width, px);
        for (int i = 0; i < lines.Count; i++)
        {
            bool timed = i == 0 && lines[0].StartsWith(time, StringComparison.Ordinal);
            int cut = timed ? time.Length : 0;
            rows.Add(new(lines[i][cut..], ink, "", ink, "", "", index, Time: timed ? time : ""));
        }
    }

    /// <summary>
    /// Where wrapped <paramref name="line"/> holds parts of <paramref name="full"/>'s <paramref name="spans"/>, from its character <paramref name="cut"/>
    /// on and counted from there: its characters are matched to <paramref name="full"/>'s from <paramref name="cursor"/> on (the spaces wrapping dropped
    /// skipped, a cut-off end left), and the cursor moves past them. Null when it holds none.
    /// </summary>
    static List<ChatMention>? Locate(string full, ref int cursor, string line, List<ChatMention> spans, int cut)
    {
        List<ChatMention>? found = null;
        int last = -1;
        for (int i = 0; i < line.Length; i++)
        {
            while (cursor < full.Length && full[cursor] != line[i] && full[cursor] == ' ') cursor++;
            if (cursor >= full.Length || full[cursor] != line[i]) break;

            int span = SpanAt(spans, cursor);
            if (span >= 0 && i >= cut) Extend(found ??= [], spans[span], i - cut, span == last);

            last = span;
            cursor++;
        }

        return found;
    }

    /// <summary>
    /// The index of the one of <paramref name="spans"/> holding the character at <paramref name="at"/>; -1 when none.
    /// </summary>
    static int SpanAt(List<ChatMention> spans, int at)
    {
        for (int i = 0; i < spans.Count; i++)
        {
            if (at >= spans[i].Start && at < spans[i].Start + spans[i].Length) return i;
        }

        return -1;
    }

    /// <summary>
    /// Adds the character at <paramref name="at"/> of <paramref name="span"/> to <paramref name="found"/>: it lengthens the last part when it
    /// <paramref name="continues"/> it, else starts a new one.
    /// </summary>
    static void Extend(List<ChatMention> found, ChatMention span, int at, bool continues)
    {
        if (continues && found.Count > 0) found[^1] = found[^1] with { Length = at - found[^1].Start + 1 };
        else found.Add(span with { Start = at, Length = 1 });
    }

    #endregion
}
