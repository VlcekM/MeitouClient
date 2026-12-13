using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// One wrapped line of a chat entry in the Meitou UI: its text, how strongly it shows, and the coloured spans it starts with (the channel's tag, an
/// admin's tag and the sender's name, on an entry's first line).
/// </summary>
/// <param name="Text">The line's text after the spans.</param>
/// <param name="Ink">The text's colour.</param>
/// <param name="Alpha">How strongly it shows.</param>
/// <param name="Tag">The channel's tag (empty: none).</param>
/// <param name="TagInk">The tag's colour.</param>
/// <param name="Admin">The admin's tag (empty: none).</param>
/// <param name="Name">The sender's name and its colon (empty: none).</param>
/// <param name="Entry">The index of the entry it is of.</param>
internal readonly record struct ChatRow(string Text, Vector4 Ink, float Alpha, string Tag, Vector4 TagInk, string Admin, string Name, int Entry);

/// <summary>
/// The chat's lines as the Meitou UI lays them out (docs/replication.md "Chat"): wrapped into <see cref="ChatRow"/>s and drawn with each span in its
/// colour, the same in the chat panel (<see cref="MeitouChatPanel"/>) and the Overview's chat history (<see cref="MeitouChatHistory"/>).
/// </summary>
internal static class ChatRows
{
    /// <summary>
    /// <paramref name="entries"/> wrapped to <paramref name="width"/>, each as strongly as <paramref name="alpha"/> says.
    /// </summary>
    public static List<ChatRow> Wrap(MeitouUiRenderer renderer, IReadOnlyList<ChatEntry> entries, Func<ChatEntry, float> alpha, float width,
        float px)
    {
        var rows = new List<ChatRow>();
        for (int i = 0; i < entries.Count; i++) Add(renderer, rows, entries[i], i, alpha(entries[i]), width, px);

        return rows;
    }

    /// <summary>
    /// Draws <paramref name="rows"/> from (<paramref name="x"/>, <paramref name="y"/>) down, each span in its colour.
    /// </summary>
    public static void Draw(MeitouUiRenderer renderer, ReadOnlySpan<ChatRow> rows, float x, float y, float rowH, float px)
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
    public static Vector4 Ink(string rgb) => MyGuiColours.Parse(rgb, Vector4.One);

    /// <summary>
    /// Adds <paramref name="entry"/>'s wrapped lines: the first starts with the channel's tag, an admin's tag and the sender's name when they fit on it.
    /// </summary>
    static void Add(MeitouUiRenderer renderer, List<ChatRow> rows, ChatEntry entry, int index, float alpha, float width, float px)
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
}
