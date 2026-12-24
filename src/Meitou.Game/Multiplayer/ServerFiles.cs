using Meitou.Content;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The files of the servers this game runs, in its data folder: the allowlist (docs/replication.md "Identity"; while it exists, only the identities
/// it lists join; one identity a line, <c>#</c> starts a comment), the moderation file (the bans, mutes, warnings and rule acceptances, "Moderation")
/// and the join rules file (one rule per line, <c>#</c> comments, "Server join rules").
/// </summary>
static class ServerFiles
{
    /// <summary>
    /// The allowlist.
    /// </summary>
    internal static string Allowlist => DataFolder.Folder("multiplayer", "allowlist.txt");

    /// <summary>
    /// The moderation file.
    /// </summary>
    internal static string Moderation => DataFolder.Folder("multiplayer", "moderation.json");

    /// <summary>
    /// The join rules file.
    /// </summary>
    internal static string Rules => DataFolder.Folder("multiplayer", "rules.txt");

    /// <summary>
    /// The custom chat channels file.
    /// </summary>
    internal static string Channels => DataFolder.Folder("multiplayer", "channels.json");
}
