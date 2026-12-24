using Meitou.Content;
using Meitou.Data.World;

namespace Meitou.Data.Parity;

/// <summary>
/// Makes the <see cref="ModParityManifest"/> of an install's loaded data (docs/replication.md "Mod parity"): the files of the load order in order, then
/// the enabled mods whose data did not load, each as its <see cref="ModParityEntry"/>, from the folders they are in.
/// </summary>
public static class ModParityBuilder
{
    /// <summary>
    /// The config key of the ground heightmap repair (<see cref="HeightmapRepair.IsOn"/>): it moves the ground every placement stands on.
    /// </summary>
    public const string FixGroundKey = "fix-ground";

    /// <summary>
    /// The manifest of <paramref name="files"/> (a loaded database's <see cref="GameDatabase.Files"/>: file names in load order) of
    /// <paramref name="install"/>, with the given build, settings and code edits (<see cref="GameDatabase.CodeEdits"/>). The files are read in parallel.
    /// </summary>
    public static ModParityManifest Build(
        GameInstall install, IReadOnlyList<string> files, IReadOnlyList<string> codeEdits, string engine, IReadOnlyDictionary<string, string> config)
    {
        var mods = ModList.Discover(install).ToDictionary(m => m.Name, StringComparer.Ordinal);
        string[] names =
        [
            .. files.Where(file => !IsServerOnlyFile(file, mods)),
            .. EnabledBeyond(install, files, mods),
        ];
        var entries = new ModParityEntry[names.Length];
        Parallel.For(0, names.Length, i => entries[i] = EntryOf(install, names[i], mods));
        return new ModParityManifest(engine, config, entries, codeEdits);
    }

    /// <summary>
    /// Whether <paramref name="file"/> names a server-only code mod, which is excluded from client-facing mod parity.
    /// </summary>
    static bool IsServerOnlyFile(string file, Dictionary<string, ModInfo> mods) =>
        !LoadOrder.BaseFiles.Contains(file)
        && mods.TryGetValue(Path.GetFileNameWithoutExtension(file), out var mod)
        && mod.IsServerOnly;

    /// <summary>
    /// The enabled mods on disk that <paramref name="files"/> does not name, in <c>mods.cfg</c> order, as <c>.mod</c> file names: a mod whose data file
    /// did not load still runs its Lua scripts and code (they are found from <c>mods.cfg</c>, not from the data), so its files are part of the manifest.
    /// Server-only code mods are excluded so clients never need them installed or updated.
    /// </summary>
    static IEnumerable<string> EnabledBeyond(GameInstall install, IReadOnlyList<string> files, Dictionary<string, ModInfo> mods) =>
        ModList.ReadEnabled(install)
            .Where(name => mods.TryGetValue(name, out var mod) && !mod.IsServerOnly && !files.Contains(name + ".mod", StringComparer.Ordinal))
            .Select(name => name + ".mod");

    /// <summary>
    /// The entry of one file of the load order: a core file by its path in <c>data</c>, a mod by name among <paramref name="mods"/>.
    /// </summary>
    static ModParityEntry EntryOf(GameInstall install, string file, Dictionary<string, ModInfo> mods)
    {
        if (LoadOrder.BaseFiles.Contains(file)) return ModFolderDigests.ForCore(file, Path.Combine(install.DataDirectory, file));

        string name = Path.GetFileNameWithoutExtension(file);
        return mods.TryGetValue(name, out var mod) ? ModFolderDigests.ForMod(mod) : Missing(name);
    }

    /// <summary>
    /// An entry for a file that is loaded but whose folder cannot be found now (a mod removed while the game runs): it matches no server's.
    /// </summary>
    static ModParityEntry Missing(string name) => new(name, ModParityKind.Mod, 0, false, "", ModFileGroup.None, ModFileGroup.None, [], []);

    /// <summary>
    /// The entry of <paramref name="mod"/> as its folder holds it now (<see cref="ModSyncVerifier"/> compares it with the server's).
    /// </summary>
    public static ModParityEntry EntryOf(ModInfo mod) => ModFolderDigests.ForMod(mod);

    /// <summary>
    /// The settings the replica's own data depends on, as this process runs: <see cref="FixGroundKey"/>, <c>on</c> or <c>off</c>. Other options of the
    /// server's simulation (attack slots, the fixes of combat, difficulty) are the server's alone: the replica never computes with them, so they are
    /// not compared. The name encoding (<c>--utf8-names</c>, UTF-8 on Linux and macOS whatever it says) is not one either: a name it reads differently
    /// shows as a mod that is missing, extra or changed.
    /// </summary>
    public static SortedDictionary<string, string> CurrentConfig() => new(StringComparer.Ordinal)
    {
        [FixGroundKey] = OnOff(HeightmapRepair.IsOn),
    };

    /// <summary>
    /// <c>on</c> or <c>off</c>.
    /// </summary>
    static string OnOff(bool value) => value ? "on" : "off";
}
