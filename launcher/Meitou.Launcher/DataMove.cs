namespace Meitou.Launcher;

/// <summary>
/// What the player chose for Meitou's data when the install folder changes (docs/launcher.md "Data folder").
/// </summary>
public enum DataMoveChoice
{
    /// <summary>
    /// The data and versions stay where they are.
    /// </summary>
    Keep,

    /// <summary>
    /// Everything moves to the new folder.
    /// </summary>
    Move,

    /// <summary>
    /// Settings, saves and versions move; the caches are deleted (the game builds them again).
    /// </summary>
    MoveWithoutCaches,
}

/// <summary>
/// Moves Meitou's data folder (<see cref="LauncherConfig.DataDirectory"/>) to a new install folder: settings and saves, the derived-data caches (or
/// deletes them) and, through <see cref="Releases.MoveInstalled"/>, the installed versions. In the home folder everything but the launcher's own files
/// is Meitou's; in an install folder the player chose (perhaps a shared one) only the entries Meitou writes are touched.
/// </summary>
public static class DataMove
{
    /// <summary>
    /// The derived-data caches and the launcher's download and news caches, as file-name patterns: deleted rather than moved when the player asks.
    /// </summary>
    static readonly string[] CachePatterns =
    [
        "audio", "cardtrim", "charlods", "foliage", "glass", "icons", "impostors", "lods", "navmesh", "objlods", "shader-cache", "terrain",
        Meitou.Content.MultiplayerCache.Folder, "pipeline-cache.bin*", "downloads", "news-cache", "releases-cache.json",
    ];

    /// <summary>
    /// The settings, saves and other files the game and the launcher write to the data folder, as file-name patterns.
    /// </summary>
    static readonly string[] DataPatterns =
    [
        "meitou.user.json*", "__tutorials.data", "presets", "save", "photo-mode.json", "*-shots.json*", "benchmark", "ngx",
    ];

    /// <summary>
    /// What stays in the home folder: the launcher's settings and libraries, and the version folders (<see cref="Releases.MoveInstalled"/>).
    /// </summary>
    static readonly string[] HomePatterns = ["launcher.json*", "native", "vulkan", "versions", "versions-legacy"];


    /// <summary>
    /// Whether <paramref name="folder"/> holds any of Meitou's data; true when it cannot be read, so the data is not given up for lost.
    /// </summary>
    public static bool HasData(string folder)
    {
        try
        {
            return Entries(folder).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// The bytes the caches in <paramref name="folder"/> take; 0 when they cannot be read.
    /// </summary>
    public static long CacheBytes(string folder) => Bytes(Caches(folder));

    /// <summary>
    /// The bytes <paramref name="entries"/> take; 0 when they cannot be read.
    /// </summary>
    public static long Bytes(IEnumerable<string> entries)
    {
        try
        {
            return entries.Sum(FolderMove.Bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// <paramref name="bytes"/> for a question: <c>9.6 GB</c>, <c>350 MB</c>.
    /// </summary>
    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    /// <summary>
    /// Moves the data in <paramref name="data"/> and the versions in <paramref name="install"/> to <paramref name="to"/>: settings and saves first
    /// (a failure there throws, and nothing should switch), then the versions, then the caches, deleted for
    /// <see cref="DataMoveChoice.MoveWithoutCaches"/>. An entry already in the target is left where it was, and an entry holding the target is
    /// skipped. Returns why something of the later steps stayed behind, or null.
    /// </summary>
    public static string? Move(string data, string install, string to, DataMoveChoice choice)
    {
        if (choice == DataMoveChoice.Keep) return null;

        Directory.CreateDirectory(to);
        List<string> entries = SamePath(data, to) ? [] : [.. Entries(data).Where(entry => !Holds(entry, to))];
        var caches = Caches(data).ToHashSet(StringComparer.Ordinal);
        foreach (string entry in entries.Where(entry => !caches.Contains(entry))) FolderMove.Move(entry, FolderMove.Target(entry, to));

        try
        {
            Releases.MoveInstalled(install, to);
            foreach (string entry in entries.Where(caches.Contains)) MoveCache(entry, to, choice);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Deletes the cache <paramref name="entry"/> for <see cref="DataMoveChoice.MoveWithoutCaches"/>, else moves it into <paramref name="to"/>.
    /// </summary>
    static void MoveCache(string entry, string to, DataMoveChoice choice)
    {
        if (choice == DataMoveChoice.MoveWithoutCaches) FolderMove.Delete(entry);
        else FolderMove.Move(entry, FolderMove.Target(entry, to));
    }

    /// <summary>
    /// Meitou's entries in <paramref name="folder"/>: in the home folder all but <see cref="HomePatterns"/>, elsewhere those of
    /// <see cref="CachePatterns"/> and <see cref="DataPatterns"/>.
    /// </summary>
    static IEnumerable<string> Entries(string folder)
    {
        if (!Directory.Exists(folder)) return [];

        if (SamePath(folder, LauncherConfig.HomeDirectory))
        {
            var kept = Matching(folder, HomePatterns).ToHashSet(StringComparer.Ordinal);
            return Directory.EnumerateFileSystemEntries(folder).Where(entry => !kept.Contains(entry));
        }

        return Matching(folder, [.. CachePatterns, .. DataPatterns]);
    }

    /// <summary>
    /// The caches in <paramref name="folder"/> (<see cref="CachePatterns"/>).
    /// </summary>
    static IEnumerable<string> Caches(string folder) => Directory.Exists(folder) ? Matching(folder, CachePatterns) : [];

    /// <summary>
    /// The entries of <paramref name="folder"/> matching any of <paramref name="patterns"/>, each once.
    /// </summary>
    static IEnumerable<string> Matching(string folder, IEnumerable<string> patterns) =>
        patterns.SelectMany(pattern => Directory.EnumerateFileSystemEntries(folder, pattern)).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Whether the entry <paramref name="entry"/> is or holds <paramref name="path"/> (an install folder chosen inside the home folder).
    /// </summary>
    static bool Holds(string entry, string path) => (Trimmed(path) + Path.DirectorySeparatorChar).StartsWith(Trimmed(entry) + Path.DirectorySeparatorChar,
        PathComparison);

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> name the same folder.
    /// </summary>
    static bool SamePath(string a, string b) => string.Equals(Trimmed(a), Trimmed(b), PathComparison);

    /// <summary>
    /// <paramref name="path"/> made full, without a trailing separator.
    /// </summary>
    static string Trimmed(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>
    /// How paths compare: by case on Linux only.
    /// </summary>
    static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
}
