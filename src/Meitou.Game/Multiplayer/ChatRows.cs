using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// One wrapped line of a chat entry in the Meitou UI: its text and the coloured spans it starts with (the channel's letter, the time and the
/// sender's name, on an entry's first line).
/// </summary>
/// <param name="Text">The line's text after the spans.</param>
/// <param name="Ink">The text's colour.</param>
/// <param name="Tag">The channel's letter (<see cref="ChatInk.Letter"/>; empty: none), in the monospace font.</param>
/// <param name="TagInk">The tag's colour.</param>
/// <param name="Name">The sender's name and its colon (empty: none).</param>
/// <param name="NameInk">The name's colour (<see cref="ChatInk.NameOf"/>: orange for the server, blue for an admin, yellow for a Meitou carrier).</param>
/// <param name="Entry">The index of the entry it is of.</param>
/// <param name="Mentions">The (parts of) the entry's mentions (<see cref="ChatEntry.Mentions"/>) <paramref name="Text"/> holds, where it holds them, in
/// order: each drawn in its colour, one of this player also bold and underlined; null: none.</param>
/// <param name="Time">The entry's time (<see cref="ChatInk.TimePrefix"/>; empty: none), after the tag, in the monospace font.</param>
/// <param name="Channel">The channel the tag names, in a tooltip while the pointer is on it; null for a notice.</param>
/// <param name="NameTooltip">The tooltip shown while the pointer is on the sender's name (<see cref="ChatInk.NameTooltip"/>); null for none.</param>
/// <param name="Shout">Whether the line is shouted (1.1x font size and bold).</param>
/// <param name="ChannelTooltip">Custom tooltip for the channel tag; null for the channel's default name.</param>
/// <param name="WhisperReply">The sender to whisper back when clicking an incoming whisper's name; null otherwise.</param>
internal readonly record struct ChatRow(string Text, Vector4 Ink, string Tag, Vector4 TagInk, string Name, Vector4 NameInk, int Entry,
    IReadOnlyList<ChatMention>? Mentions = null, string Time = "", ChatTopic? Channel = null, string? NameTooltip = null, bool Shout = false,
    string? ChannelTooltip = null, string? WhisperReply = null);

/// <summary>
/// The chat's lines as the Meitou UI lays them out (docs/replication.md "Chat"): wrapped into <see cref="ChatRow"/>s and drawn with each span in its
/// colour, each mention in its own and one of this player bold and underlined, each shared place underlined as a link to the map, the same in the
/// chat panel (<see cref="MeitouChatPanel"/>) and the Overview's chat history (<see cref="MeitouChatHistory"/>).
/// </summary>
internal static class ChatRows
{
    #region Drawing

    /// <summary>
    /// The widget id scopes of the shared places' links and incoming whisper reply links.
    /// </summary>
    const uint PlaceLinkId = 0xC4D0u, WhisperLinkId = 0xC4D1u;

    /// <summary>
    /// Font size multiplier for shouted chat messages (<c>#</c> prefix).
    /// </summary>
    public const float ShoutScale = 1.1f;

    /// <summary>
    /// The height of a single row (line height plus <paramref name="lineGap"/>) at <paramref name="px"/>, scaled by <see cref="ShoutScale"/> when
    /// <paramref name="shout"/>.
    /// </summary>
    public static float RowHeight(MeitouUiRenderer renderer, float px, float lineGap, bool shout) =>
        renderer.LineHeight(shout ? px * ShoutScale : px) + lineGap;

    /// <summary>
    /// The height of <paramref name="row"/>: <paramref name="shoutRowH"/> when shouted, else <paramref name="normalRowH"/>.
    /// </summary>
    public static float HeightOf(ChatRow row, float normalRowH, float shoutRowH) => row.Shout ? shoutRowH : normalRowH;

    /// <summary>
    /// The total vertical height of <paramref name="rows"/>.
    /// </summary>
    public static float TotalHeight(IReadOnlyList<ChatRow> rows, float normalRowH, float shoutRowH)
    {
        float total = 0f;
        for (int i = 0; i < rows.Count; i++) total += HeightOf(rows[i], normalRowH, shoutRowH);

        return total;
    }

    /// <summary>
    /// Draws <paramref name="rows"/> from (<paramref name="x"/>, <paramref name="y"/>) down, each span in its colour; a channel letter under the
    /// pointer within <paramref name="view"/> (the rows' clip) names its channel in a tooltip, a click on a shared place there hands it to
    /// <paramref name="showPlace"/> (null: non-interactive), a click on an incoming whisper's underlined name hands its sender to
    /// <paramref name="replyWhisper"/> (null: non-interactive), and hovering a linked item shows its full tooltip. Returns true while the pointer is
    /// hovering an item link.
    /// </summary>
    public static bool Draw(KitCanvas canvas, ReadOnlySpan<ChatRow> rows, float x, float y, float normalRowH, float shoutRowH, float px, UiRect view,
        Action<Vector2>? showPlace, Action<string>? replyWhisper = null)
    {
        var renderer = canvas.Renderer;
        bool hoveringItem = false;
        foreach (var row in rows)
        {
            float rowH = HeightOf(row, normalRowH, shoutRowH);
            float textPx = row.Shout ? px * ShoutScale : px;
            float headY = row.Shout ? y + HeadYOffset(renderer, px, textPx) : y;
            float at = x + DrawHead(canvas, row, x, headY, rowH, px, view);
            at += DrawName(canvas, row, at, headY, rowH, px, view, replyWhisper);
            DrawText(renderer, row, at, y, textPx);
            if (showPlace is not null && LinkSpans(canvas, row, at, y, rowH, textPx, view, showPlace)) hoveringItem = true;

            y += rowH;
        }

        return hoveringItem;
    }

    /// <summary>
    /// Handles interactive spans of <paramref name="row"/> within <paramref name="view"/>: shared places open the map on click, and linked items
    /// show their full tooltip on hover. Returns true while an item link in <paramref name="row"/> is hovered.
    /// </summary>
    static bool LinkSpans(KitCanvas canvas, ChatRow row, float x, float y, float rowH, float px, UiRect view, Action<Vector2> showPlace)
    {
        if (row.Mentions is not { Count: > 0 } spans) return false;

        var renderer = canvas.Renderer;
        bool hoveringItem = false;
        foreach (var span in spans)
        {
            if (span.Place is null && span.Item is null) continue;

            float from = x + renderer.MeasureText(row.Text[..span.Start], px);
            var link = new UiRect(from, y, renderer.MeasureText(row.Text.Substring(span.Start, span.Length), px), rowH).Intersect(view);
            if (link.Width <= 0f || link.Height <= 0f) continue;

            canvas.Input.RegisterHitArea(link);
            if (span.Place is { } place)
            {
                var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(PlaceLinkId, (int)link.Y, (int)link.X), link);
                if (hovered) canvas.Input.SetTooltip(link, Loc.Tr("Show on the map"));
                if (clicked) showPlace(place);
                continue;
            }

            if (span.Item is { } item && canvas.Input.Hovers(view) && canvas.Input.Hovers(link))
            {
                canvas.Input.SetItemTooltip(link, item.Name, item.ToInventoryItemView(), showIcon: true);
                hoveringItem = true;
            }
        }

        return hoveringItem;
    }

    /// <summary>
    /// Draws <paramref name="row"/>'s channel letter and time in the monospace font from <paramref name="x"/>, and sets the letter's tooltip while
    /// the pointer is on it inside <paramref name="view"/>; returns their width.
    /// </summary>
    static float DrawHead(KitCanvas canvas, ChatRow row, float x, float y, float rowH, float px, UiRect view)
    {
        var renderer = canvas.Renderer;
        float tagW = renderer.DrawMonoText(row.Tag, x, y, px, row.TagInk);
        float timeW = renderer.DrawMonoText(row.Time, x + tagW, y, px, Ink(ChatInk.Time));

        var tag = new UiRect(x, y, tagW, rowH);
        if (row.Channel is { } topic && canvas.Input.Hovers(view) && canvas.Input.Hovers(tag))
            canvas.Input.SetTooltip(tag, row.ChannelTooltip is { Length: > 0 } tip ? tip : ChatLog.ChannelName(topic.Channel));

        return tagW + timeW;
    }

    /// <summary>
    /// Draws <paramref name="row"/>'s sender name from <paramref name="x"/>, underlining and handling click-to-reply for incoming whispers
    /// (<see cref="ChatRow.WhisperReply"/>), and sets its tooltip while the pointer is on it inside <paramref name="view"/>; returns its width.
    /// </summary>
    static float DrawName(KitCanvas canvas, ChatRow row, float x, float y, float rowH, float px, UiRect view, Action<string>? replyWhisper)
    {
        if (row.Name.Length == 0) return 0f;

        var renderer = canvas.Renderer;
        float nameW = renderer.MeasureText(row.Name, px);
        var ink = row.NameInk;

        if (row.WhisperReply is { } sender)
        {
            string underlined = row.Name.TrimEnd(' ', ':', '：');
            float linkW = underlined.Length > 0 ? renderer.MeasureText(underlined, px) : nameW;
            var link = new UiRect(x, y, linkW, rowH).Intersect(view);
            bool hovered = false;
            if (replyWhisper is not null && link.Width > 0f && link.Height > 0f)
            {
                canvas.Input.RegisterHitArea(link);
                var (isHovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(WhisperLinkId, row.Entry, (int)x), link);
                hovered = isHovered;
                if (clicked) replyWhisper(sender);
            }

            if (hovered) ink = Vector4.Lerp(ink, Vector4.One, 0.25f);
            renderer.DrawText(row.Name, x, y, px, ink);
            DrawUnderline(renderer, x, y, linkW, px, ink);
        }
        else renderer.DrawText(row.Name, x, y, px, ink);

        if (row.NameTooltip is { } tip)
        {
            var box = new UiRect(x, y, nameW, rowH);
            if (canvas.Input.Hovers(view) && canvas.Input.Hovers(box)) canvas.Input.SetTooltip(box, tip);
        }

        return nameW;
    }

    /// <summary>
    /// Draws <paramref name="row"/>'s text from <paramref name="x"/>: the plain parts in its colour, each mention in its own; bold when shouted.
    /// </summary>
    static void DrawText(MeitouUiRenderer renderer, ChatRow row, float x, float y, float px)
    {
        if (row.Mentions is not { Count: > 0 } mentions)
        {
            DrawStyled(renderer, row.Text, x, y, px, row.Ink, row.Shout);
            return;
        }

        int from = 0;
        foreach (var mention in mentions)
        {
            DrawPart(renderer, row.Text, from, mention.Start, x, y, px, row.Ink, row.Shout);
            DrawMention(renderer, row.Text, mention, x, y, px, row.Shout);
            from = mention.Start + mention.Length;
        }

        DrawPart(renderer, row.Text, from, row.Text.Length, x, y, px, row.Ink, row.Shout);
    }

    /// <summary>
    /// Draws <paramref name="text"/> from <paramref name="start"/> to <paramref name="end"/> where it stands in the whole drawn from
    /// <paramref name="x"/>, optionally faux-bold.
    /// </summary>
    static void DrawPart(MeitouUiRenderer renderer, string text, int start, int end, float x, float y, float px, Vector4 ink, bool bold)
    {
        if (end <= start) return;

        DrawStyled(renderer, text[start..end], x + renderer.MeasureText(text[..start], px), y, px, ink, bold);
    }

    /// <summary>
    /// Draws <paramref name="text"/> at (<paramref name="x"/>, <paramref name="y"/>); when <paramref name="bold"/>, draws a second pass shifted
    /// right by <see cref="BoldOffset"/>.
    /// </summary>
    static void DrawStyled(MeitouUiRenderer renderer, string text, float x, float y, float px, Vector4 ink, bool bold)
    {
        renderer.DrawText(text, x, y, px, ink);
        if (bold) renderer.DrawText(text, x + BoldOffset(px), y, px, ink);
    }

    /// <summary>
    /// Draws <paramref name="mention"/> of <paramref name="text"/> drawn from <paramref name="x"/> in its colour; one of this player (or any mention
    /// inside a shouted row) bold, and one of this player or a shared place underlined.
    /// </summary>
    static void DrawMention(MeitouUiRenderer renderer, string text, ChatMention mention, float x, float y, float px, bool shout)
    {
        var ink = Ink(ChatInk.Of(mention));
        int end = mention.Start + mention.Length;
        bool bold = shout || mention.Own;
        DrawPart(renderer, text, mention.Start, end, x, y, px, ink, bold);
        if (!mention.Own && mention.Place is null && mention.Item is null) return;

        string part = text[mention.Start..end];
        float from = x + renderer.MeasureText(text[..mention.Start], px);
        float extraW = bold ? BoldOffset(px) : 0f;
        DrawUnderline(renderer, from, y, renderer.MeasureText(part, px) + extraW, px, ink);
    }

    /// <summary>
    /// Draws an underline of <paramref name="width"/> under a text span at (<paramref name="x"/>, <paramref name="y"/>) sized <paramref name="px"/>.
    /// </summary>
    static void DrawUnderline(MeitouUiRenderer renderer, float x, float y, float width, float px, Vector4 ink)
    {
        float thickness = MathF.Max(1f, px / 13f);
        float underlineY = y + renderer.LineHeight(px) - thickness;
        renderer.Rect(new UiRect(x, underlineY, width, thickness), ink);
    }

    /// <summary>
    /// Horizontal offset for the faux-bold second pass at <paramref name="px"/>.
    /// </summary>
    static float BoldOffset(float px) => MathF.Max(1f, px / 13f) * 0.6f;

    /// <summary>
    /// Vertical offset aligning normal-sized head text at <paramref name="px"/> to the baseline of larger shouted text at <paramref name="textPx"/>.
    /// </summary>
    static float HeadYOffset(MeitouUiRenderer renderer, float px, float textPx) =>
        (renderer.LineHeight(textPx) - renderer.LineHeight(px)) * 0.75f;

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
    /// Adds <paramref name="entry"/>'s wrapped lines: the first starts with the channel's letter, the time and the sender's name when they fit on it.
    /// </summary>
    static void Add(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, int index, float width, float px)
    {
        string time = ChatInk.TimePrefix(entry);
        if (entry.Topic is not { } topic)
        {
            AddNotice(renderer, rows, entry, time, index, width, px);
            return;
        }

        if (entry.IsShout)
        {
            AddShout(renderer, rows, entry, topic, time, index, width, px);
            return;
        }

        string tag = ChatInk.Letter(topic, entry.CustomChannelName), name = ChatInk.NameLabel(entry);
        string head = tag + time + name;
        string full = head + entry.Text;
        var mentions = entry.Mentions.Select(m => m with { Start = head.Length + m.Start }).ToList();
        var lines = renderer.WrapText(full, width - MonoExcess(renderer, tag + time, px), px);
        var (tagInk, nameInk, textInk) = (Ink(ChatInk.Tag(topic)), Ink(ChatInk.NameOf(entry)), Ink(ChatInk.TextOf(entry)));
        string? nameTooltip = ChatInk.NameTooltip(entry);
        string? chTooltip = topic.IsCustom && entry.CustomChannelName.Length > 0 ? entry.CustomChannelName : null;
        string? whisperReply = entry.Channel == ChatChannel.Whisper && !entry.IsOwn && entry.Sender.Length > 0 ? entry.Sender : null;
        int cursor = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            bool spans = i == 0 && lines[0].StartsWith(head, StringComparison.Ordinal);
            int cut = spans ? head.Length : 0;
            var rowMentions = Locate(full, ref cursor, lines[i], mentions, cut);
            var row = new ChatRow(lines[i][cut..], textInk, "", tagInk, "", nameInk, index, rowMentions);
            rows.Add(spans
                ? row with
                {
                    Tag = tag,
                    Name = name,
                    Time = time,
                    Channel = topic,
                    NameTooltip = nameTooltip,
                    ChannelTooltip = chTooltip,
                    WhisperReply = whisperReply,
                }
                : row);
        }
    }

    /// <summary>
    /// Adds a shouted <paramref name="entry"/>'s wrapped lines: the channel letter, time and sender name stay at <paramref name="px"/> while the text
    /// wraps and draws at <see cref="ShoutScale"/> times <paramref name="px"/>.
    /// </summary>
    static void AddShout(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, ChatTopic topic, string time, int index, float width,
        float px)
    {
        string tag = ChatInk.Letter(topic, entry.CustomChannelName), name = ChatInk.NameLabel(entry);
        float textPx = px * ShoutScale;
        float bold = BoldOffset(textPx);
        float headW = renderer.MeasureMonoText(tag + time, px) + renderer.MeasureText(name, px);
        float restW = MathF.Max(1f, width - bold);
        float firstW = width - headW - bold;

        var (lines, headOnFirst) = WrapShout(renderer, entry.Text, firstW, restW, textPx);
        var (tagInk, nameInk) = (Ink(ChatInk.Tag(topic)), Ink(ChatInk.NameOf(entry)));
        string? nameTooltip = ChatInk.NameTooltip(entry);
        string? chTooltip = topic.IsCustom && entry.CustomChannelName.Length > 0 ? entry.CustomChannelName : null;
        var mentions = entry.Mentions.ToList();

        if (!headOnFirst)
            rows.Add(new ChatRow("", Ink(ChatInk.Text), tag, tagInk, name, nameInk, index, null, time, topic, nameTooltip,
                ChannelTooltip: chTooltip));

        int cursor = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            var rowMentions = Locate(entry.Text, ref cursor, lines[i], mentions, 0);
            var row = new ChatRow(lines[i], Ink(ChatInk.Text), "", tagInk, "", nameInk, index, rowMentions, Shout: true);
            rows.Add(headOnFirst && i == 0
                ? row with { Tag = tag, Name = name, Time = time, Channel = topic, NameTooltip = nameTooltip, ChannelTooltip = chTooltip }
                : row);
        }
    }

    /// <summary>
    /// Wraps shouted <paramref name="text"/> at <paramref name="px"/>: tries to place the first line beside the sender's head in
    /// <paramref name="firstW"/> and wraps the rest to <paramref name="restW"/>; falls back to placing the head on its own line when the first word
    /// cannot fit beside it.
    /// </summary>
    static (IReadOnlyList<string> Lines, bool HeadOnFirst) WrapShout(MeitouUiRenderer renderer, string text, float firstW, float restW, float px)
    {
        if (firstW < restW * 0.25f) return (renderer.WrapText(text, restW, px), false);
        if (renderer.MeasureText(text, px) <= firstW) return ([text], true);

        var firstPass = renderer.WrapText(text, firstW, px);
        if (firstPass.Count == 0) return ([""], true);

        int pos = AdvancePast(text, firstPass[0]);
        if (pos < 0) return (renderer.WrapText(text, restW, px), false);

        while (pos < text.Length && text[pos] == ' ') pos++;

        var result = new List<string> { firstPass[0] };
        if (pos < text.Length) result.AddRange(renderer.WrapText(text[pos..], restW, px));

        return (result, true);
    }

    /// <summary>
    /// Advances past <paramref name="line"/> in <paramref name="full"/>, skipping collapsed spaces; returns -1 when <paramref name="line"/> does not
    /// match (e.g. truncated with an ellipsis).
    /// </summary>
    static int AdvancePast(string full, string line)
    {
        int cursor = 0;
        for (int i = 0; i < line.Length; i++)
        {
            while (cursor < full.Length && full[cursor] != line[i] && full[cursor] == ' ') cursor++;
            if (cursor >= full.Length || full[cursor] != line[i]) return -1;

            cursor++;
        }

        return cursor;
    }

    /// <summary>
    /// How much wider <paramref name="head"/> draws in the monospace font than the wrapping measures it in the primary one (0 when narrower): the
    /// lines are wrapped that much narrower, so the first still fits.
    /// </summary>
    static float MonoExcess(MeitouUiRenderer renderer, string head, float px) =>
        MathF.Max(0f, renderer.MeasureMonoText(head, px) - renderer.MeasureText(head, px));

    /// <summary>
    /// Adds the wrapped lines of <paramref name="entry"/>, a notice, in its colour: the first starts with <paramref name="time"/> when it fits on it.
    /// </summary>
    static void AddNotice(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, string time, int index, float width, float px)
    {
        var ink = Ink(ChatInk.Notice(entry));
        var lines = renderer.WrapText(time + entry.Text, width - MonoExcess(renderer, time, px), px);
        for (int i = 0; i < lines.Count; i++)
        {
            bool timed = i == 0 && lines[0].StartsWith(time, StringComparison.Ordinal);
            int cut = timed ? time.Length : 0;
            rows.Add(new(lines[i][cut..], ink, "", ink, "", ink, index, Time: timed ? time : ""));
        }
    }

    /// <summary>
    /// Where wrapped <paramref name="line"/> holds parts of <paramref name="full"/>'s <paramref name="spans"/>, from its character <paramref name="cut"/>
    /// on and counted from there: its characters are matched to <paramref name="full"/>'s from <paramref name="cursor"/> on (the spaces wrapping dropped
    /// skipped, a cut-off end left), and the cursor moves past them. Null when it holds none.
    /// </summary>
    internal static List<ChatMention>? Locate(string full, ref int cursor, string line, List<ChatMention> spans, int cut)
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
