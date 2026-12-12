namespace Meitou.Steam;

/// <summary>
/// The Steam App ID a game process runs under. Steamworks takes it from the <c>SteamAppId</c> / <c>SteamGameId</c> variables or <c>steam_appid.txt</c> in
/// the working directory (the launcher writes them for "Launch as Kenshi on Steam"); the Steam client only treats the process as Kenshi's when it is
/// Kenshi's.
/// </summary>
public static class SteamAppId
{
    /// <summary>
    /// Kenshi's App ID.
    /// </summary>
    public const string Kenshi = "233860";

    /// <summary>
    /// The variables Steamworks reads the App ID from.
    /// </summary>
    static readonly string[] Variables = ["SteamAppId", "SteamGameId"];

    /// <summary>
    /// Checks that the process is set up to run as Kenshi (the variable or <c>steam_appid.txt</c> in <paramref name="workingDirectory"/> says 233860) and
    /// puts the ID in the process's real environment, where the Steam library reads it. False, with <paramref name="problem"/>, when none is set or another
    /// is.
    /// </summary>
    public static bool TryUseKenshi(string workingDirectory, out string? problem)
    {
        problem = null;
        string? configured = Environment.GetEnvironmentVariable(Variables[0]) ?? ReadFile(workingDirectory);
        if (configured is null) problem = "no Steam App ID is set (launch as Kenshi on Steam)";
        else if (configured != Kenshi) problem = "a different Steam App ID is configured";
        if (problem is not null) return false;

        foreach (string name in Variables) Set(name);
        return true;
    }

    /// <summary>
    /// The ID <c>steam_appid.txt</c> in <paramref name="directory"/> holds; null without the file or when it cannot be read.
    /// </summary>
    static string? ReadFile(string directory)
    {
        try
        {
            string file = Path.Combine(directory, "steam_appid.txt");
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sets <paramref name="name"/> to Kenshi's ID in the process's real environment: on Unix .NET's own call only changes its copy.
    /// </summary>
    static void Set(string name)
    {
        if (OperatingSystem.IsWindows()) Environment.SetEnvironmentVariable(name, Kenshi);
        else Libc.SetEnvironment(name, Kenshi, 1);
    }
}
