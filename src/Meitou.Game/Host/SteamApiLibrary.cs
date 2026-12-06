using Meitou.Content;

namespace Meitou.Game.Host;

/// <summary>
/// Where the Steam API library <see cref="SteamSession"/> loads is. Windows uses Kenshi's own <c>steam_api64.dll</c>. Kenshi ships no Linux
/// library, so on Linux it is the Steamworks SDK's <c>libsteam_api.so</c> (<c>redistributable_bin/linux64</c>): a copy shipped beside the
/// executable first, then <c>MEITOU_STEAM_API_PATH</c> (the file or its folder), then <c>steam-runtime/</c> in the working directory.
/// </summary>
static class SteamApiLibrary
{
    /// <summary>
    /// The Steamworks SDK's Linux x64 library name.
    /// </summary>
    const string LinuxLibrary = "libsteam_api.so";

    /// <summary>
    /// The environment variable naming the Linux library or its folder.
    /// </summary>
    const string PathVariable = "MEITOU_STEAM_API_PATH";

    /// <summary>
    /// The library for this platform, or null with <paramref name="skipped"/> saying why there is none.
    /// </summary>
    public static string? Find(GameInstall install, out string? skipped)
    {
        if (OperatingSystem.IsWindows()) return FindWindows(install, out skipped);
        if (OperatingSystem.IsLinux())
            return FindLinux(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(PathVariable), Environment.CurrentDirectory, out skipped);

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

    /// <summary>
    /// The first <c>libsteam_api.so</c> of: <paramref name="executableFolder"/>, <paramref name="configured"/> (a file or a folder; null or
    /// empty when unset) and <c>steam-runtime/</c> in <paramref name="workingDirectory"/>. Null, with <paramref name="skipped"/> naming the
    /// places, when none has it.
    /// </summary>
    public static string? FindLinux(string executableFolder, string? configured, string workingDirectory, out string? skipped)
    {
        skipped = null;
        foreach (string candidate in LinuxCandidates(executableFolder, configured, workingDirectory))
        {
            if (File.Exists(candidate)) return candidate;
        }

        skipped = $"{LinuxLibrary} not found beside the executable, in {PathVariable} or in steam-runtime/";
        return null;
    }

    /// <summary>
    /// The Linux library's places, in the order they are tried.
    /// </summary>
    static IEnumerable<string> LinuxCandidates(string executableFolder, string? configured, string workingDirectory)
    {
        yield return Path.Combine(executableFolder, LinuxLibrary);
        if (!string.IsNullOrEmpty(configured)) yield return Directory.Exists(configured) ? Path.Combine(configured, LinuxLibrary) : configured;
        yield return Path.Combine(workingDirectory, "steam-runtime", LinuxLibrary);
    }
}
