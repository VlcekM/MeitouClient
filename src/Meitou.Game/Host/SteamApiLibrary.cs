using Meitou.Content;
using Meitou.Steam;

namespace Meitou.Game.Host;

/// <summary>
/// Where the Steam API library <see cref="SteamSession"/> loads is. Windows uses Kenshi's own <c>steam_api64.dll</c>. Kenshi ships no Linux
/// library, so on Linux it is the Steamworks SDK's <c>libsteam_api.so</c> (<c>redistributable_bin/linux64</c>): a copy shipped beside the
/// executable first, then <c>MEITOU_STEAM_API_PATH</c> (the file or its folder), then <c>steam-runtime/</c> in the working directory.
/// </summary>
static class SteamApiLibrary
{
    /// <summary>
    /// The library for this platform, or null with <paramref name="skipped"/> saying why there is none.
    /// </summary>
    public static string? Find(GameInstall install, out string? skipped)
    {
        if (OperatingSystem.IsWindows()) return FindWindows(install, out skipped);
        if (OperatingSystem.IsLinux()) return SteamLibrary.LocateLinux(out skipped);

        skipped = "currently supported on Windows and Linux only";
        return null;
    }

    /// <summary>
    /// The install's <c>steam_api64.dll</c>, or null with <paramref name="skipped"/> saying it is missing.
    /// </summary>
    static string? FindWindows(GameInstall install, out string? skipped)
    {
        string dll = Path.Combine(install.Root, "steam_api64.dll");
        skipped = File.Exists(dll) ? null : "steam_api64.dll is missing from the Kenshi install";
        return skipped is null ? dll : null;
    }
}
