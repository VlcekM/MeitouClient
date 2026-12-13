using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's colours in both UI styles, as MyGUI "r g b" strings: a channel's tag, an admin's tag, the sender's name, the text, a notice (a join or
/// leave its own) and the typing hint.
/// </summary>
static class ChatInk
{
    /// <summary>
    /// The sender's name.
    /// </summary>
    public const string Name = "0.851 0.808 0.722";

    /// <summary>
    /// The typing hint shown while the draft is empty.
    /// </summary>
    public const string Hint = "0.62 0.584 0.522";

    /// <summary>
    /// The tag before an admin's name (blue).
    /// </summary>
    public const string AdminTag = "0.38 0.62 1";

    /// <summary>
    /// A mention of this player in the Faithful panel (warm gold), which cannot draw it bold.
    /// </summary>
    public const string Mention = "1 0.84 0.45";

    /// <summary>
    /// The Faction channel's tag (the dialogue log's system colour).
    /// </summary>
    const string FactionTag = "0.776 0.675 0.416";

    /// <summary>
    /// A player joining or leaving (yellow).
    /// </summary>
    const string Presence = "0.95 0.82 0.3";

    /// <summary>
    /// The colour of a notice: yellow for a player joining or leaving, else the palette's BadBright (<see cref="Tag"/>).
    /// </summary>
    public static string Notice(ChatEntry entry) => entry.IsPresence ? Presence : Tag(null);

    /// <summary>
    /// The colour of a line of <paramref name="channel"/>'s tag: the palette's Main for Global, Good for Local, gold for Faction; a notice's
    /// (<paramref name="channel"/> null) is the palette's BadBright.
    /// </summary>
    public static string Tag(ChatChannel? channel) => channel switch
    {
        null => PlayerInterface.BadBrightColour,
        ChatChannel.Local => PlayerInterface.GoodColour,
        ChatChannel.Faction => FactionTag,
        _ => PlayerInterface.MainColour,
    };

    /// <summary>
    /// The text of a message.
    /// </summary>
    public static string Text => PlayerInterface.MainColour;

    /// <summary>
    /// The tag that opens a line of <paramref name="channel"/>: its name in brackets.
    /// </summary>
    public static string Prefix(ChatChannel channel) => "[" + ChatLog.ChannelName(channel) + "] ";

    /// <summary>
    /// The tag before the name of <paramref name="entry"/>'s sender: "[Admin] " for an admin, else empty.
    /// </summary>
    public static string AdminPrefix(ChatEntry entry) => entry.IsAdmin ? "[" + Loc.Tr("Admin") + "] " : "";
}
