namespace Meitou.Steam;

/// <summary>
/// The Steam overlay's renderer on Linux (docs/launcher.md "Steam overlay and play time"). Steam preloads it only into a game that Steam starts, so the
/// launcher preloads it into the game.
/// </summary>
public static class SteamOverlay
{
    /// <summary>
    /// The variable that names the libraries the Linux loader puts into a process first.
    /// </summary>
    public const string PreloadVariable = "LD_PRELOAD";

    /// <summary>
    /// The overlay renderer's file name.
    /// </summary>
    const string Renderer = "gameoverlayrenderer.so";

    /// <summary>
    /// The <c>LD_PRELOAD</c> value that adds the native Steam client's renderer to <paramref name="inherited"/> (null or empty when unset).
    /// <paramref name="home"/> is the user's home folder. Null when there is nothing to add: Steam already preloaded a renderer, or there is none.
    /// </summary>
    public static string? AddRenderer(string? inherited, string home)
    {
        if (inherited?.Contains(Renderer, StringComparison.Ordinal) == true) return null;

        // Steam points this link to the folder of the client that runs. A renderer from another client folder can be older, and then it does not draw.
        string renderer = Path.Combine(home, ".steam", "bin64", Renderer);
        if (!File.Exists(renderer)) return null;

        return string.IsNullOrEmpty(inherited) ? renderer : $"{renderer}:{inherited}";
    }

    /// <summary>
    /// Whether the native Steam client of <paramref name="home"/> runs: it writes its process ID to <c>~/.steam/steam.pid</c> and leaves the file
    /// behind when it closes. <paramref name="processes"/> is the <c>/proc</c> folder.
    /// </summary>
    public static bool ClientRuns(string home, string processes = "/proc")
    {
        try
        {
            string id = File.ReadAllText(Path.Combine(home, ".steam", "steam.pid")).Trim();
            // The ID can belong to another program by now, so its name has to be Steam's.
            return int.TryParse(id, out int process)
                && File.ReadAllText(Path.Combine(processes, $"{process}", "comm")).StartsWith("steam", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
