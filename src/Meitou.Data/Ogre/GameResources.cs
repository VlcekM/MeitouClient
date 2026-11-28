using System.Collections.Concurrent;
using Meitou.Content;

namespace Meitou.Data.Ogre;

/// <summary>
/// The resource index the game registers for an install (<see cref="OgreScriptResources.ForInstall"/>: <c>resources.cfg</c>, the language folder, the
/// enabled mods' folders), made once per install and <c>mods.cfg</c> version and shared, so the art lookup and the data files that the game opens
/// through Ogre (<c>areasmap.tga</c>, <c>names*.txt</c>, docs/formats/overview.md) see the same mods.
/// </summary>
public static class GameResources
{
    /// <summary>
    /// The index per install root and <c>mods.cfg</c> write time, made on first use.
    /// </summary>
    static readonly ConcurrentDictionary<(string Root, DateTime ModList), Lazy<OgreScriptResources>> Cache = new();

    /// <summary>
    /// Indexes that replace an install's <c>mods.cfg</c> one, per install root (<see cref="UseLoadOrder"/>).
    /// </summary>
    static readonly ConcurrentDictionary<string, OgreScriptResources> Overrides = new();

    /// <summary>
    /// Makes <see cref="For"/> return the index of <paramref name="loadOrder"/> for <paramref name="install"/> from now on, in place of the one of its
    /// <c>mods.cfg</c>: for a tool that runs a load order other than the install's (<c>meitou-tools probe --load-order</c>), so the files the game opens
    /// through Ogre (collision, meshes) come from that load order's mods.
    /// </summary>
    public static void UseLoadOrder(GameInstall install, LoadOrder loadOrder) =>
        Overrides[install.Root] = OgreScriptResources.ForInstall(install, loadOrder);

    /// <summary>
    /// The resource index of <paramref name="install"/> with its current <c>mods.cfg</c> (or the load order given to <see cref="UseLoadOrder"/>),
    /// shared by every caller.
    /// </summary>
    public static OgreScriptResources For(GameInstall install)
    {
        if (Overrides.TryGetValue(install.Root, out var given)) return given;

        string modList = ModList.ModsCfgPath(install);
        var key = (install.Root, File.Exists(modList) ? File.GetLastWriteTimeUtc(modList) : default);
        return Cache.GetOrAdd(key, _ => new(() => OgreScriptResources.ForInstall(install, LoadOrder.FromInstall(install)))).Value;
    }

    /// <summary>
    /// The file the game opens for <paramref name="name"/> in <paramref name="group"/> (<c>resourceExists</c> then <c>openResource</c>: the location
    /// registered last wins, so a mod's file replaces the base game's), or the file an enabled mod rebinds that one to
    /// (<see cref="ReKenshiRebinds"/>); null when the group has no such file.
    /// </summary>
    public static string? Find(GameInstall install, string name, string group)
    {
        var resources = For(install);
        if (!resources.Contains(name, group)) return null;

        return resources.Find(name, group) is { } found ? ReKenshiRebinds.For(install).Redirect(found) : null;
    }

    /// <summary>
    /// The file the game opens for <paramref name="name"/> in <paramref name="group"/> (<see cref="Find"/>), else the install's own
    /// <paramref name="installed"/> (a path under the data folder; <see cref="ReKenshiRebinds.DataFile"/>). An install without <c>resources.cfg</c>
    /// (a test install) reads its own file.
    /// </summary>
    public static string Resolve(GameInstall install, string name, string group, string installed)
    {
        bool indexed = File.Exists(Path.Combine(install.Root, "resources.cfg"));
        return (indexed ? Find(install, name, group) : null) ?? ReKenshiRebinds.DataFile(install, installed);
    }
}