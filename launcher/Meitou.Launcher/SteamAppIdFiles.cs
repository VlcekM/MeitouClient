using System.Diagnostics;
using Meitou.Content;
using Meitou.Steam;

namespace Meitou.Launcher;

/// <summary>
/// Steamworks reads steam_appid.txt from the working directory when the game is started outside Steam. Keep it only for the lifetime of
/// this launch; never ship it or overwrite a user's file. A file that already holds Kenshi's ID is one an earlier launch left (the
/// launcher closed before the game did), so this launch takes it over and removes it.
/// </summary>
static class SteamAppIdFiles
{
    /// <summary>
    /// Kenshi's Steam app ID.
    /// </summary>
    const string KenshiAppId = "233860";

    /// <summary>
    /// Whether the game starts Steamworks on this platform (SteamSession): Windows with Kenshi's own library, Linux with the Steamworks SDK's,
    /// and on all three the connection to the Steam client that lobbies use (macOS has only that).
    /// </summary>
    public static bool SteamPlatform => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    /// <summary>
    /// Writes Kenshi's ID for the game about to start (or, with <paramref name="launchAsSteamKenshi"/> off, removes every trace of it);
    /// answers the files written.
    /// </summary>
    public static List<string> SetUp(ProcessStartInfo start, string exe, GameInstall gameInstall, bool launchAsSteamKenshi)
    {
        var written = new List<string>();
        string[] appIdFiles = AppIdFiles(start, exe);
        if (!launchAsSteamKenshi)
        {
            // Off: no Kenshi ID anywhere (not one inherited from Steam, nor a file an earlier launch left), so the game's Steamworks init skips.
            start.Environment.Remove("SteamAppId");
            start.Environment.Remove("SteamGameId");
            foreach (string file in appIdFiles)
            {
                try
                {
                    if (File.Exists(file) && File.ReadAllText(file).Trim() == KenshiAppId) TryDelete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        else if (SteamPlatform && File.Exists(Path.Combine(gameInstall.Root, "steam_api64.dll")) && !Conflict(appIdFiles))
        {
            foreach (string file in appIdFiles)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, KenshiAppId);
                    written.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            start.Environment["SteamAppId"] = KenshiAppId;
            start.Environment["SteamGameId"] = KenshiAppId;
            if (OperatingSystem.IsLinux()) PreloadOverlay(start);
        }
        return written;
    }

    /// <summary>
    /// Linux: adds the Steam overlay's renderer to the game's preloaded libraries, as Steam does for a game it starts itself. Only while Steam runs:
    /// with nobody to read it, the renderer's input queue fills up and every mouse movement then waits for room in it (#4441).
    /// </summary>
    static void PreloadOverlay(ProcessStartInfo start)
    {
        start.Environment.TryGetValue(SteamOverlay.PreloadVariable, out string? inherited);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!SteamOverlay.ClientRuns(home)) return;

        if (SteamOverlay.AddRenderer(inherited, home) is { } preload) start.Environment[SteamOverlay.PreloadVariable] = preload;
    }

    /// <summary>
    /// Where <c>steam_appid.txt</c> goes: the game's working directory and beside the executable, except on macOS, where the executable is inside
    /// the app bundle, which is not to be written to (the game reads the variables first, so the working directory's file is enough).
    /// </summary>
    static string[] AppIdFiles(ProcessStartInfo start, string exe)
    {
        string inWorkingDirectory = Path.Combine(start.WorkingDirectory, "steam_appid.txt");
        if (OperatingSystem.IsMacOS()) return [inWorkingDirectory];

        string besideExe = Path.Combine(Path.GetDirectoryName(exe)!, "steam_appid.txt");
        return [.. new[] { inWorkingDirectory, besideExe }.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Removes the files <see cref="SetUp"/> wrote.
    /// </summary>
    public static void RemoveAll(List<string> files) { foreach (string file in files) TryDelete(file); }

    /// <summary>
    /// Any other ID in either place is the user's: write nothing then, so both places keep agreeing.
    /// </summary>
    static bool Conflict(string[] appIdFiles)
    {
        bool conflict = false;
        foreach (string file in appIdFiles)
        {
            try
            {
                if (File.Exists(file) && File.ReadAllText(file).Trim() != KenshiAppId) conflict = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                conflict = true;
            }
        }
        return conflict;
    }

    /// <summary>
    /// Deletes the file, ignoring a failure.
    /// </summary>
    static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
