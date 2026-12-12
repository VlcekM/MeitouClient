using Meitou.Content;

namespace Meitou.Data.Parity;

/// <summary>
/// The mod list of a session that joins a server: the server's mods in its order, written to a <c>mods.cfg</c> of its own in the data folder that the
/// game is started with (<c>--mods-cfg</c>), so the player's own <c>data/mods.cfg</c> is never touched.
/// </summary>
public static class ModSession
{
    /// <summary>
    /// The folder of the session's files in the data folder.
    /// </summary>
    public const string Folder = "mp-session";

    /// <summary>
    /// The session's list file: <c>&lt;data folder&gt;/mp-session/mods.cfg</c>.
    /// </summary>
    public static string ModsCfgPath => DataFolder.Folder(Folder, "mods.cfg");

    /// <summary>
    /// Whether <paramref name="modsCfg"/> is the session's list (<see cref="ModsCfgPath"/>), not the player's own.
    /// </summary>
    public static bool IsSessionList(string modsCfg) => Path.GetFullPath(modsCfg) == Path.GetFullPath(ModsCfgPath);

    /// <summary>
    /// The file beside the session's list naming the list the player played before switching to it (empty: the default <c>data/mods.cfg</c>).
    /// </summary>
    static string PlayerListNote => DataFolder.Folder(Folder, "player-mods-cfg.txt");

    /// <summary>
    /// Notes the list played before a switch to the session's: <paramref name="modsCfg"/> (a <c>--mods-cfg</c>; null: the default list). A game already
    /// on the session's list keeps the note it has.
    /// </summary>
    public static void RememberPlayerList(string? modsCfg)
    {
        if (modsCfg is not null && IsSessionList(modsCfg)) return;

        Directory.CreateDirectory(DataFolder.Folder(Folder));
        File.WriteAllText(PlayerListNote, modsCfg is null ? "" : Path.GetFullPath(modsCfg));
    }

    /// <summary>
    /// The player's own <c>--mods-cfg</c> noted before a switch (<see cref="RememberPlayerList"/>); null for the default list.
    /// </summary>
    public static string? PlayerList() => File.Exists(PlayerListNote) && File.ReadAllText(PlayerListNote).Trim() is { Length: > 0 } path ? path : null;

    /// <summary>
    /// Writes the session's list for <paramref name="server"/>'s mods (the core files are the game's own and are not listed) and returns its path.
    /// </summary>
    public static string WriteModsCfg(ModParityManifest server) => WriteModsCfg(ModsCfgPath, server);

    /// <summary>
    /// Writes <paramref name="server"/>'s mods, in its order, to <paramref name="path"/>.
    /// </summary>
    public static string WriteModsCfg(string path, ModParityManifest server)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ModList.WriteModsCfg(path, server.ModFiles.Select(m => m.Name));
        return path;
    }
}
