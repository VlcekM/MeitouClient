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
    public static string Fill(string text, Vector3 target)
    {
        string position = WorldMap.FormatCoords(target.X, target.Z);
        for (var (start, length) = ChatPings.Find(text, Word); length > 0; (start, length) = ChatPings.Find(text, Word))
            text = string.Concat(text.AsSpan(0, start), position, text.AsSpan(start + length));

        return text[..ChatBox.Fit(text, HubProtocol.MaxChatChars)];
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
