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
