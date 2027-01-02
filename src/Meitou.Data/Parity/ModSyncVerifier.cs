using Meitou.Content;

namespace Meitou.Data.Parity;

/// <summary>
/// Checks, after Steam delivered a plan's Workshop items, that the files on disk are the server's: each item's mod is found again and its digests
/// compared with the server's entry. A code mod's DLLs only run after this passes and the load order is switched to the server's.
/// </summary>
public static class ModSyncVerifier
{
    /// <summary>
    /// The mods of <paramref name="plan"/> whose folders do not now match <paramref name="server"/>'s entries, with why; empty when every one does.
    /// </summary>
    public static IReadOnlyList<(string Name, string Problem)> Verify(GameInstall install, ModParityManifest server, ModSyncPlan plan)
    {
        var mods = ModList.Discover(install).ToDictionary(m => m.Name, StringComparer.Ordinal);
        var problems = new List<(string Name, string Problem)>();
        foreach (var download in plan.Downloads)
        {
            if (Problem(server, download, mods) is { } problem) problems.Add((download.Name, problem));
        }

        return problems;
    }

    /// <summary>
    /// For <see cref="ModSyncPlan.For(IReadOnlyList{ModParityDifference}, Func{string, bool})"/>: whether the mod named is on the disk of
    /// <paramref name="install"/> with the files of <paramref name="server"/>'s entry of it. Reads a mod's folder only when asked about it.
    /// </summary>
    public static Func<string, bool> InstalledAsServer(GameInstall install, ModParityManifest server)
    {
        var mods = ModList.Discover(install).ToDictionary(m => m.Name, StringComparer.Ordinal);
        return name => mods.TryGetValue(name, out var mod) && server.Mods.FirstOrDefault(m => m.Name == name) is { } wanted
            && wanted.SameContent(ModParityBuilder.EntryOf(mod)) && MatchesPackage(server, mod);
    }

    /// <summary>
    /// If this server advertises assets, an installed copy must match them too.
    /// </summary>
    static bool MatchesPackage(ModParityManifest server, ModInfo mod)
    {
        if (!server.Packages.TryGetValue(mod.Name, out var package)) return true;

        try
        {
            return ModPackage.Pack(mod) == package;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Why the mod of <paramref name="download"/> is not the server's, or null when it is.
    /// </summary>
    static string? Problem(ModParityManifest server, ModSyncDownload download, Dictionary<string, ModInfo> mods)
    {
        if (!mods.TryGetValue(download.Name, out var mod)) return "not installed";

        var wanted = server.Mods.First(m => m.Name == download.Name);
        var own = ModParityBuilder.EntryOf(mod);
        return wanted.SameContent(own) ? null : string.Join(", ", wanted.PartsDifferingFrom(own).DefaultIfEmpty("differs"));
    }
}
