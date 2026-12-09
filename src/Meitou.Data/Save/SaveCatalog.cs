namespace Meitou.Data.Save;

/// <summary>
/// A save slot found on disk: its folder name, full path, the quick save's last write time (UTC) and whether Meitou may write to it.
/// </summary>
public sealed record SaveSlot(string Name, string Folder, DateTime ModifiedUtc, bool Writable);

/// <summary>
/// What the menu shows of a slot, read from its quick save's camera record: game version, player faction, money, member count, game time and area.
/// </summary>
public sealed record SaveSlotInfo(string Version, string Faction, int Funds, int Members, int Day, int Hour, int Minute, string Area);

/// <summary>
/// Menu save discovery and safe named slots. Reading an original slot never makes it a write destination.
/// </summary>
public static class SaveCatalog
{
    /// <summary>
    /// <paramref name="name"/> when it is a safe folder name (1 to 80 characters, no path or control characters, no trailing dot or space, not a
    /// reserved device name); else throws <see cref="ArgumentException"/>.
    /// </summary>
    public static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name != name.Trim() || name.EndsWith('.') ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) || name is "." or "..")
            throw new ArgumentException("Use a name of 1-80 characters without path separators or trailing dots/spaces.", nameof(name));
        string stem = name.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && stem[3] is >= '0' and <= '9')
            throw new ArgumentException("That name is reserved by the operating system.", nameof(name));
        return name;
    }

    /// <summary>
    /// The full path of slot <paramref name="name"/> under <paramref name="root"/> (the name validated).
    /// </summary>
    public static string Folder(string root, string name) => Path.Combine(Path.GetFullPath(root), ValidateName(name));

    /// <summary>
    /// Maximum subfolder depth scanned for playthrough folders inside the writable save root.
    /// </summary>
    const int MaxGroupDepth = 4;

    /// <summary>
    /// Whether <paramref name="name"/> is a temporary directory created by <see cref="SaveWriter"/> (<c>_currentN</c> or <c>*.old</c>).
    /// </summary>
    public static bool IsTempDirectory(string name) =>
        name.StartsWith("_current", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The full path of playthrough folder <paramref name="relativeGroup"/> (slash-separated segments, each validated) under <paramref name="root"/>.
    /// Returns the full path of <paramref name="root"/> when <paramref name="relativeGroup"/> is empty.
    /// </summary>
    public static string GroupFolder(string root, string relativeGroup)
    {
        string path = Path.GetFullPath(root);
        if (string.IsNullOrWhiteSpace(relativeGroup)) return path;

        foreach (string part in relativeGroup.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            path = Path.Combine(path, ValidateName(part));

        return path;
    }

    /// <summary>
    /// The full path of save slot <paramref name="relativeSlotPath"/> (a slot name optionally prefixed by slash-separated playthrough folder names,
    /// each segment validated with <see cref="ValidateName"/>) under <paramref name="root"/>.
    /// </summary>
    public static string SlotFolder(string root, string relativeSlotPath)
    {
        if (string.IsNullOrWhiteSpace(relativeSlotPath))
            throw new ArgumentException("Save name cannot be empty.", nameof(relativeSlotPath));

        string[] parts = relativeSlotPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            throw new ArgumentException("Save name cannot be empty.", nameof(relativeSlotPath));

        string path = Path.GetFullPath(root);
        foreach (string part in parts) path = Path.Combine(path, ValidateName(part));
        return path;
    }

    /// <summary>
    /// The relative playthrough folder path (using <c>/</c>) containing <paramref name="slotFolder"/> under <paramref name="writableRoot"/>, or empty
    /// string when directly in <paramref name="writableRoot"/> or outside it.
    /// </summary>
    public static string RelativeGroup(string writableRoot, string slotFolder)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(writableRoot));
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(slotFolder)));
        if (string.IsNullOrEmpty(parent)) return "";

        if (string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)) return "";
        if (!parent.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "";

        return Path.GetRelativePath(root, parent).Replace('\\', '/');
    }

    /// <summary>
    /// The path to <paramref name="slot"/>'s preview screenshot (<see cref="SaveFolder.ScreenshotName"/>) when present on disk, else null.
    /// </summary>
    public static string? ScreenshotPath(SaveSlot slot)
    {
        string file = Path.Combine(slot.Folder, SaveFolder.ScreenshotName);
        return File.Exists(file) ? file : null;
    }

    /// <summary>
    /// Every playthrough subfolder under <paramref name="writableRoot"/> (slash-separated relative paths, sorted case-insensitively), including empty
    /// folders; skips save slots and <see cref="SaveWriter"/> temporary folders.
    /// </summary>
    public static IReadOnlyList<string> ScanGroups(string writableRoot)
    {
        var groups = new List<string>();
        string root = Path.GetFullPath(writableRoot);
        if (!Directory.Exists(root)) return groups;

        ScanGroupsRecursive(root, root, 0, groups);
        groups.Sort(StringComparer.OrdinalIgnoreCase);
        return groups;
    }

    /// <summary>
    /// Recursively collects playthrough folder paths under <paramref name="directory"/> up to <see cref="MaxGroupDepth"/>.
    /// </summary>
    static void ScanGroupsRecursive(string root, string directory, int depth, List<string> groups)
    {
        if (depth >= MaxGroupDepth) return;

        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateDirectories(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string child in children)
        {
            string name = Path.GetFileName(child);
            if (string.IsNullOrEmpty(name) || name.StartsWith('.') || IsTempDirectory(name)) continue;
            if (File.Exists(Path.Combine(child, SaveFolder.QuickSaveName))) continue;

            groups.Add(Path.GetRelativePath(root, child).Replace('\\', '/'));
            ScanGroupsRecursive(root, child, depth + 1, groups);
        }
    }

    /// <summary>
    /// The slots (folders holding a quick save) under the roots, newest first then by name; a folder found twice keeps its first, so the writable
    /// root wins. Playthrough subfolders inside <paramref name="writableRoot"/> are scanned recursively.
    /// </summary>
    public static IReadOnlyList<SaveSlot> Scan(string writableRoot, params string[] readOnlyRoots)
    {
        var found = new Dictionary<string, SaveSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, writable) in new[] { (writableRoot, true) }.Concat(readOnlyRoots.Select(r => (r, false))))
        {
            if (!Directory.Exists(root)) continue;

            ScanRoot(root, writable, depth: 0, found);
        }

        return found.Values.OrderByDescending(s => s.ModifiedUtc).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Scans <paramref name="directory"/> for save slots; recurses into non-save playthrough folders when <paramref name="writable"/> is true.
    /// </summary>
    static void ScanRoot(string directory, bool writable, int depth, Dictionary<string, SaveSlot> found)
    {
        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateDirectories(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string child in children)
        {
            string name = Path.GetFileName(child);
            if (string.IsNullOrEmpty(name) || IsTempDirectory(name)) continue;

            string folder = Path.GetFullPath(child);
            string quick = Path.Combine(folder, SaveFolder.QuickSaveName);
            if (File.Exists(quick))
                found.TryAdd(folder, new(name, folder, File.GetLastWriteTimeUtc(quick), writable));
            else if (writable && !name.StartsWith('.') && depth < MaxGroupDepth)
                ScanRoot(folder, writable: true, depth + 1, found);
        }
    }

    /// <summary>
    /// Reads the menu details of <paramref name="slot"/> from its quick save.
    /// </summary>
    public static SaveSlotInfo ReadInfo(SaveSlot slot)
    {
        var game = new SaveGame(SaveFile.Read(File.ReadAllBytes(Path.Combine(slot.Folder, SaveFolder.QuickSaveName))));
        var c = game.Camera;
        return new(c.Version, c.PlayerFactionName, c.PlayerMoney, c.Members, c.Day, c.Hour, c.Minute, c.Area);
    }
}