using System.Globalization;
using System.Numerics;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's <c>@location</c> (docs/replication.md "Chat"): before a message is sent, each <c>@location</c> in it (any case, the next character no letter
/// or digit) is replaced by the sender's camera position on the map, its world X and Z as whole units, "(x, y)".
/// </summary>
static class ChatLocation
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
        string position = Position(target);
        for (var (start, length) = ChatPings.Find(text, Word); length > 0; (start, length) = ChatPings.Find(text, Word))
            text = string.Concat(text.AsSpan(0, start), position, text.AsSpan(start + length));

        return text[..ChatBox.Fit(text, HubProtocol.MaxChatChars)];
    }

    /// <summary>
    /// <paramref name="target"/>'s map position as "(x, y)": its world X and Z rounded to whole units.
    /// </summary>
    static string Position(Vector3 target)
    {
        string x = MathF.Round(target.X).ToString("0", CultureInfo.InvariantCulture);
        string y = MathF.Round(target.Z).ToString("0", CultureInfo.InvariantCulture);
        return "(" + x + ", " + y + ")";
    }
}
