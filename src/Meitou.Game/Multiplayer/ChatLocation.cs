using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's <c>@location</c> (docs/replication.md "Chat"): before a message is sent, each <c>@location</c> in it (any case, the next character no letter
/// or digit) is replaced by the sender's camera position as the world map's cursor readout gives a position (<see cref="WorldMap.FormatCoords"/>).
/// A received line's positions in that form are shared places (<see cref="FindAll"/>): the world map marks them and the Meitou chat links to them.
/// </summary>
static partial class ChatLocation
{
    /// <summary>
    /// The word after the <c>@</c>.
    /// </summary>
    const string Word = "location";

    /// <summary>
    /// <paramref name="text"/> with each <c>@location</c> replaced by <paramref name="target"/>'s position, cut to <see cref="HubProtocol.MaxChatChars"/>.
    /// </summary>
    public static string Fill(string text, Vector3 target) => Fill(text, target, null);

    /// <summary>
    /// <paramref name="text"/> with each <c>@location</c> outside <paramref name="items"/> replaced by <paramref name="target"/>'s position,
    /// shifting any following item links and dropping links cut off past <see cref="HubProtocol.MaxChatChars"/>.
    /// </summary>
    public static string Fill(string text, Vector3 target, List<ChatItemLink>? items)
    {
        string position = WorldMap.FormatCoords(target.X, target.Z);
        int searchFrom = 0;
        while (searchFrom < text.Length)
        {
            var (relStart, length) = ChatPings.Find(text[searchFrom..], Word);
            if (length <= 0) break;

            int start = searchFrom + relStart;
            if (InsideAny(items, start, length))
            {
                searchFrom = start + length;
                continue;
            }

            text = string.Concat(text.AsSpan(0, start), position, text.AsSpan(start + length));
            int delta = position.Length - length;
            if (items is not null && delta != 0)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Start >= start + length) items[i] = items[i] with { Start = items[i].Start + delta };
                }
            }

            searchFrom = start + position.Length;
        }

        int fit = ChatBox.Fit(text, HubProtocol.MaxChatChars);
        items?.RemoveAll(i => i.Start < 0 || i.Length <= 0 || i.Start + i.Length > fit);
        return text[..fit];
    }

    /// <summary>
    /// Whether [<paramref name="start"/>, <paramref name="start"/> + <paramref name="length"/>) overlaps any item link in <paramref name="items"/>.
    /// </summary>
    static bool InsideAny(List<ChatItemLink>? items, int start, int length)
    {
        if (items is null) return false;

        int end = start + length;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Start < end && items[i].Start + items[i].Length > start) return true;
        }

        return false;
    }

    /// <summary>
    /// The shared places in <paramref name="text"/>: each position written as <see cref="WorldMap.FormatCoords"/> writes one and on the map, in order.
    /// </summary>
    public static List<ChatMention> FindAll(string text)
    {
        var found = new List<ChatMention>();
        foreach (Match match in Coords().Matches(text))
        {
            var place = new Vector2(Number(match.Groups[1]), Number(match.Groups[2]));
            if (WorldMap.OnMap(place)) found.Add(new ChatMention(match.Index, match.Length, false, place));
        }

        return found;
    }

    /// <summary>
    /// <paramref name="group"/>'s digits as a number.
    /// </summary>
    static float Number(Group group) => int.Parse(group.ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    /// <summary>
    /// A position as <see cref="WorldMap.FormatCoords"/> writes it: <c>X: x, Z: z</c> in whole units.
    /// </summary>
    [GeneratedRegex(@"X: (-?\d{1,6}), Z: (-?\d{1,6})")]
    private static partial Regex Coords();
}
