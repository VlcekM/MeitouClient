using Meitou.Content;

namespace Meitou.Steam;

/// <summary>
/// The Steam API library the launcher can talk to the running Steam client through, from what the user already has: nothing of Steam is
/// shipped (docs/launcher.md "Workshop subscribe").
/// </summary>
public static class SteamLibrary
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
    /// The Steam client's library on macOS or the Kenshi install's <c>steam_api64.dll</c> on Windows.
    /// This is the lookup used by the launcher's Workshop subscription action.
    /// </summary>
    public static string? Locate(GameInstall? install)
    {
        if (OperatingSystem.IsMacOS()) return MacSteam.CanSync ? MacSteam.LibraryPath : null;
        if (!OperatingSystem.IsWindows() || install is null) return null;

        string path = Path.Combine(install.Root, "steam_api64.dll");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Finds the native library used by the game and the launcher’s Workshop sync on Linux.
    /// </summary>
    public static string? LocateLinux(out string? skipped) =>
        LocateLinux(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(PathVariable), Environment.CurrentDirectory, out skipped);

    /// <summary>
    /// The first <c>libsteam_api.so</c> of: <paramref name="executableFolder"/>, <paramref name="configured"/> (a file or a folder) and
    /// <c>steam-runtime/</c> in <paramref name="workingDirectory"/>. Null, with <paramref name="skipped"/> naming the places, when none has it.
    /// </summary>
    public static string? LocateLinux(string executableFolder, string? configured, string workingDirectory, out string? skipped)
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
