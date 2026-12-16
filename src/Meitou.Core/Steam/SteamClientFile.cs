using Meitou.Content;

namespace Meitou.Steam;

/// <summary>
/// Where the running Steam client's own library is (docs/replication.md "## Steam"): <c>steamclient64.dll</c>, <c>steamclient.so</c> or
/// <c>steamclient.dylib</c> in the user's Steam folder (Windows, Linux, macOS). It implements every Steamworks interface the client knows, in their
/// current versions, which the 2016 <c>steam_api64.dll</c> beside Kenshi does not reach; nothing of Steam is shipped. <c>MEITOU_STEAM_CLIENT_PATH</c>
/// (the file or the Steam folder) names it by hand.
/// </summary>
public static class SteamClientFile
{
    /// <summary>
    /// The environment variable naming the library or the Steam folder.
    /// </summary>
    public const string PathVariable = "MEITOU_STEAM_CLIENT_PATH";

    /// <summary>
    /// The library of the Steam folders on this machine (<see cref="GameInstall.SteamFolders"/>) or <c>MEITOU_STEAM_CLIENT_PATH</c>; null, with
    /// <paramref name="skipped"/> saying why, when there is none.
    /// </summary>
    public static string? Find(out string? skipped) =>
        FindIn(Environment.GetEnvironmentVariable(PathVariable), GameInstall.SteamFolders(), out skipped);

    /// <summary>
    /// The first library of <paramref name="configured"/> (a file or a Steam folder; null or empty when unset) and then each of
    /// <paramref name="steamFolders"/>.
    /// </summary>
    public static string? FindIn(string? configured, IEnumerable<string> steamFolders, out string? skipped)
    {
        skipped = null;
        string? relative = RelativePath();
        if (relative is null)
        {
            skipped = "this platform has no Steam client library to find";
            return null;
        }

        foreach (string candidate in Candidates(configured, steamFolders, relative))
        {
            if (File.Exists(candidate)) return candidate;
        }

        skipped = $"no Steam client library ({relative}) in a Steam folder or in {PathVariable}";
        return null;
    }

    /// <summary>
    /// The library's path inside a Steam folder on this platform; null where Steam has no client.
    /// </summary>
    static string? RelativePath()
    {
        if (OperatingSystem.IsWindows()) return "steamclient64.dll";
        if (OperatingSystem.IsLinux()) return Path.Combine("linux64", "steamclient.so");

        // Beside the client's steam_osx in its app bundle (the path the macOS client's crash logs show for it).
        return OperatingSystem.IsMacOS() ? Path.Combine("Steam.AppBundle", "Steam", "Contents", "MacOS", "steamclient.dylib") : null;
    }

    /// <summary>
    /// The places to try, in order.
    /// </summary>
    static IEnumerable<string> Candidates(string? configured, IEnumerable<string> steamFolders, string relative)
    {
        if (!string.IsNullOrEmpty(configured)) yield return Directory.Exists(configured) ? Path.Combine(configured, relative) : configured;

        foreach (string folder in steamFolders) yield return Path.Combine(folder, relative);
    }
}
