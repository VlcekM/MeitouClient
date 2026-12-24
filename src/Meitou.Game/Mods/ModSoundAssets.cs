using Meitou.Simulation.Replication;

namespace Meitou.Modding;

/// <summary>
/// Names the loose sound files of the loaded code mods for the wire (<see cref="IModSoundAssets"/>): <c>mod id/path under the mod's folder</c>,
/// with forward slashes, so a replica with the same mod installed finds its own copy and no path of the server's crosses.
/// </summary>
public sealed class ModSoundAssets(Func<IReadOnlyList<LoadedMod>> mods) : IModSoundAssets
{
    /// <summary>
    /// The separator between a mod's id and the file's path.
    /// </summary>
    const char IdSeparator = '/';

    /// <inheritdoc />
    public string? IdOf(string path)
    {
        string full = Path.GetFullPath(path);
        foreach (var mod in mods())
        {
            if (mod.Manifest.ServerOnly) continue;

            string folder = FolderOf(mod);
            if (!full.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;

            string relative = Path.GetRelativePath(folder, full).Replace(Path.DirectorySeparatorChar, IdSeparator);
            return mod.Manifest.Id + IdSeparator + relative;
        }

        return null;
    }

    /// <inheritdoc />
    public string? PathOf(string id)
    {
        int cut = id.IndexOf(IdSeparator);
        if (cut <= 0) return null;

        string wanted = id[..cut];
        foreach (var mod in mods())
        {
            if (mod.Manifest.ServerOnly || mod.Manifest.Id != wanted) continue;

            string folder = FolderOf(mod);
            string full = Path.GetFullPath(id[(cut + 1)..].Replace(IdSeparator, Path.DirectorySeparatorChar), folder);
            return full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        return null;
    }

    /// <summary>
    /// The mod's folder as a full path ending in a separator, so a prefix test cannot match a sibling folder.
    /// </summary>
    static string FolderOf(LoadedMod mod) => Path.GetFullPath(mod.Info.Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
}
