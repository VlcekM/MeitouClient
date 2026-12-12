using Meitou.Content;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The server's allowlist file (docs/replication.md "Identity"): while it exists in the data folder, only the identities it lists join the servers
/// this game runs. One identity a line; <c>#</c> starts a comment.
/// </summary>
static class ServerAllowlist
{
    /// <summary>
    /// The file.
    /// </summary>
    internal static string Path => DataFolder.Folder("multiplayer", "allowlist.txt");
}
