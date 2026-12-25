using System.Text;

namespace Meitou.Content;

/// <summary>
/// A save slot the launcher can take a mod list from: a folder holding <c>quick.save</c>, under the root labelled <paramref name="Source"/>.
/// </summary>
public sealed record SaveModSlot(string Name, string Folder, DateTime ModifiedUtc, string Source);

/// <summary>
/// The mods a save was made with: the <c>mods</c> reference list of its CAMERA record (docs/formats/save.md "CAMERA"), read from
/// <c>quick.save</c> without the save reader of Meitou.Data, which the launcher does not ship. Records are walked one by one up to the
/// first CAMERA record; their byte sizes can't be used to skip them (the game writes the child count there).
/// </summary>
public static class SaveModList
{
    /// <summary>
    /// The FCS record type of a CAMERA record, the one holding the <c>mods</c> list.
    /// </summary>
    const int CameraType = 56;
    /// <summary>
    /// The largest count or string length <see cref="ReadCount"/> accepts (64 Mi); a larger one means the file is not read right.
    /// </summary>
    const int MaxCount = 64 * 1024 * 1024;
    /// <summary>
    /// The root label for Meitou's writable save folder, the only root that supports nested playthrough subfolders.
    /// </summary>
    const string MeitouLabel = "Meitou";
    /// <summary>
    /// The marker file present inside every valid save slot folder.
    /// </summary>
    const string QuickSaveName = "quick.save";
    /// <summary>
    /// Maximum subfolder depth scanned for playthrough folders under Meitou's writable save root.
    /// </summary>
    public const int MaxGroupDepth = 4;

    /// <summary>
    /// The folders the game lists saves from: Meitou's own, the install's <c>save</c> folder and the original's per-user ones.
    /// </summary>
    public static IReadOnlyList<(string Folder, string Label)> Roots(GameInstall install)
    {
        return [(DataFolder.Folder("save"), MeitouLabel), (install.SaveDirectory, "Kenshi"),
            .. install.UserSaveDirectories.Select(folder => (folder, "Kenshi user"))];
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a temporary directory created by the save writer (<c>_currentN</c> or <c>*.old</c>).
    /// </summary>
    public static bool IsTempDirectory(string name) =>
        name.StartsWith("_current", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The save slots under <paramref name="roots"/>, newest first; a folder found twice is listed once. Recurses into playthrough subfolders of
    /// Meitou's save root up to <see cref="MaxGroupDepth"/>.
    /// </summary>
    public static IReadOnlyList<SaveModSlot> Scan(IEnumerable<(string Folder, string Label)> roots) =>
        ScanSlots(
            roots.Select(r => (r.Folder, Recursive: string.Equals(r.Label, MeitouLabel, StringComparison.Ordinal), r.Label)),
            (name, folder, modifiedUtc, label) => new SaveModSlot(name, folder, modifiedUtc, label),
            s => s.ModifiedUtc,
            s => s.Name);

    /// <summary>
    /// Scans <paramref name="roots"/> for save slots (folders holding <c>quick.save</c>), newest first then by name; a folder found twice keeps its
    /// first entry. Roots marked recursive also scan non-save, non-dot, non-temporary subfolders up to <see cref="MaxGroupDepth"/>.
    /// </summary>
    public static IReadOnlyList<TSlot> ScanSlots<TSlot, TTag>(
        IEnumerable<(string Folder, bool Recursive, TTag Tag)> roots,
        Func<string, string, DateTime, TTag, TSlot> create,
        Func<TSlot, DateTime> modifiedUtc,
        Func<TSlot, string> name)
    {
        var found = new Dictionary<string, TSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, recursive, tag) in roots)
        {
            if (!Directory.Exists(root)) continue;

            ScanDirectory(root, recursive, depth: 0, tag, create, found);
        }

        return [.. found.Values
            .OrderByDescending(modifiedUtc)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Scans <paramref name="directory"/> for save slots; recurses into non-save playthrough folders up to <see cref="MaxGroupDepth"/> when
    /// <paramref name="recursive"/> is true.
    /// </summary>
    static void ScanDirectory<TSlot, TTag>(
        string directory,
        bool recursive,
        int depth,
        TTag tag,
        Func<string, string, DateTime, TTag, TSlot> create,
        Dictionary<string, TSlot> found)
    {
        string[] children;
        try
        {
            children = Directory.GetDirectories(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string child in children)
        {
            string entryName = Path.GetFileName(child);
            if (string.IsNullOrEmpty(entryName) || IsTempDirectory(entryName)) continue;

            try
            {
                string folder = Path.GetFullPath(child);
                string quick = Path.Combine(folder, QuickSaveName);
                if (File.Exists(quick))
                    found.TryAdd(folder, create(entryName, folder, File.GetLastWriteTimeUtc(quick), tag));
                else if (recursive && !entryName.StartsWith('.') && depth < MaxGroupDepth)
                    ScanDirectory(folder, recursive: true, depth + 1, tag, create, found);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Skip a single unreadable or inaccessible entry so sibling saves stay visible.
            }
        }
    }

    /// <summary>
    /// The mods the save in <paramref name="folder"/> loaded, in load order, as <c>.mod</c> names without extension; the base game's
    /// files (<c>base</c>, <see cref="ModList.CoreModNames"/>) are left out. Null when the save has no CAMERA record or it has no <c>mods</c> list.
    /// </summary>
    public static List<string>? Read(string folder)
    {
        using var stream = new FileStream(Path.Combine(folder, "quick.save"), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var r = new BinaryReader(stream);
        SkipHeader(r);
        r.ReadInt32(); // next id
        for (int n = ReadCount(r); n > 0; n--)
            if (ReadRecordMods(r, out var mods))
                return mods is null ? null : [.. mods.Where(m => !IsBaseGameEntry(m))];
        return null;
    }

    /// <summary>
    /// Whether the <c>mods</c> entry <paramref name="name"/> is one of the base game's files (<c>base</c>, <see cref="ModList.CoreModNames"/>),
    /// not a mod the player chose.
    /// </summary>
    public static bool IsBaseGameEntry(string name) => name == "base" || ModList.CoreModNames.Contains(name);

    /// <summary>
    /// Skips the file type and the header: none in type 15 (what the game writes), version and four strings in 16, a declared length in 17
    /// (an edited save can carry either, #1490); the game's save reader takes all three (docs/formats/save.md "File format").
    /// </summary>
    static void SkipHeader(BinaryReader r)
    {
        int type = r.ReadInt32();
        if (type == 15) return;
        if (type == 17)
        {
            SkipString(r); // header length, then the header
            return;
        }
        if (type != 16) throw new InvalidDataException($"quick.save has the unknown FCS file type {type}.");

        r.ReadInt32(); // version
        for (int n = 0; n < 4; n++) SkipString(r); // author, description, dependencies, references
    }

    /// <summary>
    /// Skips one record; true for a CAMERA record, with its mods list (null without one). The fields are read in the save's
    /// record layout (docs/formats/save.md).
    /// </summary>
    static bool ReadRecordMods(BinaryReader r, out List<string>? mods)
    {
        r.ReadUInt32(); // byte size
        bool camera = r.ReadInt32() == CameraType;
        r.ReadInt32(); // id
        SkipString(r); // name
        SkipString(r); // string id
        r.ReadUInt32(); // flags
        SkipMap(r, 1);  // bools
        SkipMap(r, 4);  // floats
        SkipMap(r, 4);  // ints
        SkipMap(r, 12); // vec3
        SkipMap(r, 16); // vec4
        SkipStringMap(r); // strings
        SkipStringMap(r); // filenames

        mods = ReadReferences(r);
        SkipInstances(r);
        return camera;
    }

    /// <summary>
    /// The targets of the "mods" category, in order; null without one. Each reference is a target string and three ints.
    /// </summary>
    static List<string>? ReadReferences(BinaryReader r)
    {
        List<string>? mods = null;
        for (int c = ReadCount(r); c > 0; c--)
        {
            var list = ReadString(r) == "mods" ? new List<string>() : null;
            for (int n = ReadCount(r); n > 0; n--)
            {
                string target = ReadString(r);
                r.BaseStream.Seek(12, SeekOrigin.Current); // three ints
                list?.Add(target);
            }
            mods ??= list;
        }
        return mods;
    }

    /// <summary>
    /// Skips a record's instance list: per instance two strings, position and rotation (28 bytes) and a list of strings.
    /// </summary>
    static void SkipInstances(BinaryReader r)
    {
        for (int n = ReadCount(r); n > 0; n--)
        {
            SkipString(r); // id
            SkipString(r); // target
            r.BaseStream.Seek(28, SeekOrigin.Current); // position, rotation
            for (int s = ReadCount(r); s > 0; s--) SkipString(r);
        }
    }

    /// <summary>
    /// Skips a name-keyed map whose values are <paramref name="valueSize"/> bytes each.
    /// </summary>
    static void SkipMap(BinaryReader r, int valueSize)
    {
        for (int n = ReadCount(r); n > 0; n--)
        {
            SkipString(r);
            r.BaseStream.Seek(valueSize, SeekOrigin.Current);
        }
    }

    /// <summary>
    /// Skips a map of string keys to string values.
    /// </summary>
    static void SkipStringMap(BinaryReader r)
    {
        for (int n = ReadCount(r); n > 0; n--)
        {
            SkipString(r);
            SkipString(r);
        }
    }

    /// <summary>
    /// Skips a length-prefixed string.
    /// </summary>
    static void SkipString(BinaryReader r) => r.BaseStream.Seek(ReadCount(r), SeekOrigin.Current);

    /// <summary>
    /// Reads a length-prefixed UTF-8 string.
    /// </summary>
    static string ReadString(BinaryReader r) => Encoding.UTF8.GetString(r.ReadBytes(ReadCount(r)));

    /// <summary>
    /// Reads an int32 count or length; <see cref="InvalidDataException"/> when it is negative or over <see cref="MaxCount"/>.
    /// </summary>
    static int ReadCount(BinaryReader r)
    {
        int n = r.ReadInt32();
        if (n is < 0 or > MaxCount) throw new InvalidDataException($"Implausible count {n} in quick.save.");
        return n;
    }
}