using Meitou.Content;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The files of the servers this game runs, in its data folder: the allowlist (docs/replication.md "Identity"; while it exists, only the identities
/// it lists join; one identity a line, <c>#</c> starts a comment) and the moderation file (the bans and mutes, "Moderation").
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
}
