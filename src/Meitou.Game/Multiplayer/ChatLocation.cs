using System.Numerics;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's <c>@location</c> (docs/replication.md "Chat"): before a message is sent, each <c>@location</c> in it (any case, the next character no letter
/// or digit) is replaced by the sender's camera position as the world map's cursor readout gives a position (<see cref="WorldMap.FormatCoords"/>).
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
        string position = WorldMap.FormatCoords(target.X, target.Z);
        for (var (start, length) = ChatPings.Find(text, Word); length > 0; (start, length) = ChatPings.Find(text, Word))
            text = string.Concat(text.AsSpan(0, start), position, text.AsSpan(start + length));

        return text[..ChatBox.Fit(text, HubProtocol.MaxChatChars)];
    }
}
