using Meitou.Content;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The files of the servers this game runs, in its data folder: the moderation file (the bans, mutes, warnings and rule acceptances,
/// docs/replication.md "Moderation"), the join rules file (one rule per line, <c>#</c> comments, "Server join rules") and the custom chat channels file.
/// </summary>
static class ServerFiles
{
    /// <summary>
    /// Dedicated server state beside its legacy imports and independent of world saves.
    /// </summary>
    internal static string Database => DataFolder.Folder("multiplayer", "server.sqlite3");

    /// <summary>
    /// The moderation file.
    /// </summary>
    internal static string Moderation => DataFolder.Folder("multiplayer", "moderation.json");

    /// <summary>
    /// Legacy ticket history for the initial database import.
    /// </summary>
    internal static string Tickets => DataFolder.Folder("multiplayer", "tickets.json");

    /// <summary>
    /// Pending moderation messages for a locally managed bot.
    /// </summary>
    internal static string ModerationOutbox => DataFolder.Folder("multiplayer", "moderation-outbox");

    /// <summary>
    /// The join rules file.
    /// </summary>
    internal static string Rules => DataFolder.Folder("multiplayer", "rules.txt");

    /// <summary>
    /// The custom chat channels file.
    /// </summary>
    internal static string Channels => DataFolder.Folder("multiplayer", "channels.json");
}
