using System.Text;

namespace Meitou.Content;

/// <summary>
/// The mods on disk and the game's mod list files, <c>data/mods.cfg</c> and <c>data/__mods.list</c>, with the rules of the original
/// game and its launcher (docs/formats/overview.md, "Load order"). Shared by the game's load order and the launcher.
/// </summary>
public static class ModList
{
    /// <summary>
    /// mods.cfg entries the game ignores because they name core files.
    /// </summary>
    public static readonly IReadOnlyList<string> CoreModNames = ["Newwworld", "Dialogue", "rebirth"];

    /// <summary>
    /// The RE_Kenshi file in a mod's folder (docs/formats/rekenshi.md, <see cref="ReKenshiFile"/>): Meitou applies its file rebinds and ignores
    /// its DLLs.
    /// </summary>
    public const string NativePluginFile = "RE_Kenshi.json";

    /// <summary>
    /// The file in a mod's folder that makes it a Meitou code mod (docs/modding.md "Discovery").
    /// </summary>
    public const string CodeManifestFile = "meitou.json";

    /// <summary>
    /// The default directory for standalone dedicated-server plugins (<c>&lt;data folder&gt;/plugins</c>, docs/dedicated-server.md "Server plugins").
    /// </summary>
    public static string DefaultPluginsDirectory => DataFolder.Folder("plugins");

    /// <summary>
    /// Discovers standalone server plugins in <paramref name="directory"/>: each direct subdirectory containing <see cref="CodeManifestFile"/>, sorted
    /// by folder name and arranged by <see cref="CodeModDependencies.Arrange"/> when acyclic so plugin dependencies load first. Empty when
    /// <paramref name="directory"/> does not exist.
    /// </summary>
    public static List<ModInfo> DiscoverPlugins(string directory)
    {
        if (!Directory.Exists(directory)) return [];

        var plugins = new List<ModInfo>();
        foreach (var folder in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            if (!File.Exists(System.IO.Path.Combine(folder, CodeManifestFile))) continue;

            var name = System.IO.Path.GetFileName(folder);
            plugins.Add(new ModInfo(name, System.IO.Path.Combine(folder, name + ".mod"), ModSource.Plugin));
        }

        if (plugins.Count < 2) return plugins;

        var entries = plugins.Select(p => CodeModDependencies.ReadEntry(p, enabled: true)).ToList();
        var arranged = CodeModDependencies.Arrange(entries);
        if (arranged.HasCycle) return plugins;

        var byName = plugins.ToDictionary(p => p.Name, StringComparer.Ordinal);
        return [.. arranged.Order.Select(n => byName[n])];
    }

    /// <summary>
    /// Mod names (without <c>.mod</c>) from <c>mods.cfg</c>, with the game's rules: lines are taken as they are
    /// (not trimmed); empty lines and lines starting with <c>#</c>, <c>/</c> or <c>;</c> are skipped; the text
    /// after the last dot must be exactly <c>mod</c>; core files are skipped. Duplicates are kept here.
    /// </summary>
    public static IEnumerable<string> ParseModsCfg(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] is '#' or '/' or ';') continue;
            int dot = line.LastIndexOf('.');
            if (dot < 0 || line[(dot + 1)..] != "mod") continue;
            var name = line[..dot];
            if (!CoreModNames.Contains(name)) yield return name;
        }
    }

    /// <summary>
    /// Mods on disk by name (case-sensitive, as in the game): workshop items first, each the first <c>*.mod</c>
    /// file of its folder in sorted order; then <c>mods/&lt;name&gt;/&lt;name&gt;.mod</c>, which replaces a workshop
    /// mod of the same name. The game asks Steam for the subscribed items; we take every downloaded item.
    /// </summary>
    public static Dictionary<string, string> FindMods(GameInstall install) =>
        Discover(install).ToDictionary(m => m.Name, m => m.Path, StringComparer.Ordinal);

    /// <summary>
    /// <see cref="FindMods"/> with each mod's source and whether it is an RE_Kenshi plugin mod, in name order (the released signature, kept for
    /// built mods: docs/modding.md "API compatibility").
    /// </summary>
    public static List<ModInfo> Discover(GameInstall install) => Discover(install, null);

    /// <summary>
    /// <see cref="FindMods"/> with each mod's source and whether it is an RE_Kenshi plugin mod, in name order; without the workshop items in
    /// <paramref name="unsubscribed"/> (the launcher's, docs/launcher.md "Workshop sync": still on disk, no longer subscribed).
    /// </summary>
    public static List<ModInfo> Discover(GameInstall install, IReadOnlySet<ulong>? unsubscribed)
    {
        var mods = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
        if (install.WorkshopDirectory is { } workshop)
            foreach (var item in Directory.EnumerateDirectories(workshop).Order(StringComparer.Ordinal))
            {
                if (IsUnsubscribed(item, unsubscribed)) continue;

                var file = FolderFiles(item)
                    .Where(f => Path.GetExtension(f) == ".mod")
                    .Order(StringComparer.Ordinal)
                    .FirstOrDefault();
                if (file is not null) AddWorkshopMod(mods, file);
            }
        if (Directory.Exists(install.ModsDirectory))
            foreach (var folder in Directory.EnumerateDirectories(install.ModsDirectory).Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(folder);
                var file = LocalModFile(folder);

                // A name the code page cannot hold becomes ?s in the original, and that path names no file.
                // A server-only code mod in mods/ may omit an empty .mod stub file.
                if (GameNameEncoding.CanEncode(name) && (File.Exists(file)
                    || CodeModManifest.TryReadServerOnly(Path.Combine(folder, CodeManifestFile))))
                {
                    mods[name] = new ModInfo(name, file, ModSource.Local);
                }
            }

        foreach (var mod in SessionMods) mods[mod.Name] = mod;

        return [.. mods.Values.OrderBy(m => m.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Read one folder at a time so a broken link, lost access or a Workshop update cannot hide the remaining mods.
    /// </summary>
    static string[] FolderFiles(string folder)
    {
        try
        {
            return Directory.GetFiles(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The file the game loads from the local mod folder <paramref name="folder"/>: <c>mods/&lt;name&gt;/&lt;name&gt;.mod</c>.
    /// </summary>
    static string LocalModFile(string folder) => Path.Combine(folder, Path.GetFileName(folder) + ".mod");

    /// <summary>
    /// The folders of the install's <c>mods</c> directory that hold <c>.mod</c> files but none named like the folder, so no mod is taken from
    /// them (<see cref="Discover(GameInstall, IReadOnlySet{ulong}?)"/>), in name order: the launcher warns about them.
    /// </summary>
    public static List<MisnamedModFolder> FindMisnamedFolders(GameInstall install)
    {
        var misnamed = new List<MisnamedModFolder>();
        if (!Directory.Exists(install.ModsDirectory)) return misnamed;

        foreach (var folder in Directory.EnumerateDirectories(install.ModsDirectory).Order(StringComparer.Ordinal))
        {
            if (File.Exists(LocalModFile(folder))) continue;

            var files = FolderFiles(folder)
                .Where(f => Path.GetExtension(f).Equals(".mod", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetFileName(f))
                .Order(StringComparer.Ordinal)
                .ToList();
            if (files.Count > 0) misnamed.Add(new MisnamedModFolder(Path.GetFileName(folder), files));
        }
        return misnamed;
    }

    /// <summary>
    /// Whether the workshop item folder <paramref name="item"/> is named by an id in <paramref name="unsubscribed"/>.
    /// </summary>
    static bool IsUnsubscribed(string item, IReadOnlySet<ulong>? unsubscribed) =>
        unsubscribed is not null && ulong.TryParse(Path.GetFileName(item), out ulong id) && unsubscribed.Contains(id);

    /// <summary>
    /// Adds the Workshop mod of <paramref name="file"/> under its file stem as the original has it: a stem the code page cannot hold keeps its
    /// <c>?</c>s, and so does its path, which then names no file and fails to load.
    /// </summary>
    static void AddWorkshopMod(Dictionary<string, ModInfo> mods, string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (!GameNameEncoding.CanEncode(name))
        {
            name = GameNameEncoding.AsGameName(name);
            file = Path.Combine(Path.GetDirectoryName(file)!, name + ".mod");
        }

        mods[name] = new ModInfo(name, file, ModSource.Workshop);
    }

    /// <summary>
    /// The lines of the name list <paramref name="path"/> (<c>mods.cfg</c>, <c>__mods.list</c>) in the code page names are kept in
    /// (<see cref="GameNameEncoding"/>), taken as bytes: a byte-order mark is part of the first line, as in the original.
    /// </summary>
    public static List<string> ReadLines(string path)
    {
        using var reader = new StreamReader(path, GameNameEncoding.Encoding, detectEncodingFromByteOrderMarks: false);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    /// <summary>
    /// The file the enabled mods are read from instead of <c>data/mods.cfg</c> (<c>--mods-cfg</c>, <see cref="UseModsCfg"/>); null: the install's
    /// own. Saving always writes the install's file.
    /// </summary>
    public static string? ModsCfgOverride { get; private set; }

    /// <summary>
    /// Verified data folders mounted only by a multiplayer session, before discovery and database loading.
    /// </summary>
    public static IReadOnlyList<ModInfo> SessionMods { get; private set; } = [];

    /// <summary>
    /// Use the verified copies in place of same-named local or Workshop mods for this session.
    /// </summary>
    public static void MountSessionMods(IReadOnlyList<ModInfo> mods) => SessionMods = mods;

    /// <summary>
    /// Reads the enabled mods from <paramref name="file"/> from now on (<c>--mods-cfg</c>, <c>MEITOU_MODS_CFG</c>); a missing file is an error, not
    /// an empty list.
    /// </summary>
    public static void UseModsCfg(string file)
    {
        file = Path.GetFullPath(file);
        if (!File.Exists(file)) throw new FileNotFoundException($"mods.cfg file not found: {file}", file);

        SessionMods = [];
        ModsCfgOverride = file;
    }

    /// <summary>
    /// No mod is enabled, whatever <c>mods.cfg</c> or <see cref="ModsCfgOverride"/> lists (the launcher benchmark, <see cref="UseNoMods"/>): the
    /// base files and the core mods alone.
    /// </summary>
    public static bool NoMods { get; private set; }

    /// <summary>
    /// From now on no mod is enabled (<see cref="NoMods"/>).
    /// </summary>
    public static void UseNoMods() => NoMods = true;

    /// <summary>
    /// Back to the install's own <c>data/mods.cfg</c> (tests).
    /// </summary>
    public static void ClearModsCfg() => (ModsCfgOverride, NoMods, SessionMods) = (null, false, Array.Empty<ModInfo>());

    /// <summary>
    /// The file the enabled mods are read from: <see cref="ModsCfgOverride"/>, else <c>data/mods.cfg</c>.
    /// </summary>
    public static string ModsCfgPath(GameInstall install) => ModsCfgOverride ?? Path.Combine(install.DataDirectory, "mods.cfg");

    /// <summary>
    /// The enabled mods named in <c>data/mods.cfg</c> (or the <c>--mods-cfg</c> file), in order, without duplicates; empty when the file is missing
    /// or under <see cref="NoMods"/>.
    /// </summary>
    public static List<string> ReadEnabled(GameInstall install)
    {
        if (NoMods) return [];

        var path = ModsCfgPath(install);
        return File.Exists(path) ? [.. ParseModsCfg(ReadLines(path)).Distinct(StringComparer.Ordinal)] : [];
    }

    /// <summary>
    /// Names the launcher has seen, from <c>data/__mods.list</c> (one name per line, no extension); empty when missing.
    /// </summary>
    public static HashSet<string> ReadKnown(GameInstall install)
    {
        var path = Path.Combine(install.DataDirectory, "__mods.list");
        return File.Exists(path) ? new HashSet<string>(ReadLines(path).Where(l => l.Length > 0),
                StringComparer.Ordinal) : new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The mod list as the original launcher shows it: the enabled mods in <c>mods.cfg</c> order, then the others sorted so a mod
    /// comes after its dependencies (unknown names dropped; Meitou keeps mods in a dependency cycle at the end instead of dropping
    /// them). A mod not in <c>__mods.list</c> is new and starts enabled. Names in <c>mods.cfg</c> that are not on disk are left out.
    /// </summary>
    public static List<ModEntry> LauncherOrder(GameInstall install, IReadOnlyList<ModInfo> mods) => LauncherOrder(install, mods, true);

    /// <summary>
    /// <see cref="LauncherOrder(GameInstall, IReadOnlyList{ModInfo})"/>, with a new mod (not in <c>__mods.list</c>) starting enabled only when
    /// <paramref name="newModsEnabled"/> is true, as in the original; false is the launcher's <b>Leave new mods disabled</b> (engine choice,
    /// off by default).
    /// </summary>
    public static List<ModEntry> LauncherOrder(GameInstall install, IReadOnlyList<ModInfo> mods, bool newModsEnabled)
    {
        var byName = mods.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var known = ReadKnown(install);
        var result = new List<ModEntry>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in ReadEnabled(install))
            if (byName.TryGetValue(name, out var mod) && placed.Add(name))
                result.Add(new ModEntry(mod, true));
        foreach (var mod in DependencyOrder([.. mods.Where(m => !placed.Contains(m.Name))]))
        {
            bool isNew = !known.Contains(mod.Name);
            result.Add(new ModEntry(mod, newModsEnabled && isNew) { New = isNew });
        }
        return result;
    }

    /// <summary>
    /// Writes <c>mods.cfg</c> (the enabled mods' <c>&lt;name&gt;.mod</c> in list order) and <c>__mods.list</c> (every listed name, plus
    /// names it already had that are not on disk now, as the original does without Steam). CRLF, as the Windows game writes them.
    /// </summary>
    public static void Save(GameInstall install, IEnumerable<ModEntry> entries)
    {
        var list = entries.ToList();
        var known = ReadKnown(install);
        var names = list.Select(e => e.Mod.Name).ToList();
        names.AddRange(known.Where(n => !names.Contains(n, StringComparer.Ordinal)).Order(StringComparer.Ordinal));
        WriteModsCfg(Path.Combine(install.DataDirectory, "mods.cfg"), list.Where(e => e.Enabled).Select(e => e.Mod.Name));
        WriteLines(Path.Combine(install.DataDirectory, "__mods.list"), names);
    }

    /// <summary>
    /// Writes a mods.cfg file at <paramref name="path"/> that enables <paramref name="names"/> (each as <c>&lt;name&gt;.mod</c>) in that order, CRLF in
    /// the code page names are kept in: the install's own (<see cref="Save"/>) or a session's (<c>--mods-cfg</c>).
    /// </summary>
    public static void WriteModsCfg(string path, IEnumerable<string> names) => WriteLines(path, names.Select(name => name + ".mod"));

    /// <summary>
    /// Writes <paramref name="lines"/> to <paramref name="path"/>, each ended by CRLF, in the code page names are kept in
    /// (<see cref="GameNameEncoding"/>).
    /// </summary>
    static void WriteLines(string path, IEnumerable<string> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(line).Append("\r\n");
        AtomicFile.WriteAllText(path, text.ToString(), GameNameEncoding.Encoding);
    }

    /// <summary>
    /// Kahn's algorithm over the mods' header dependencies, stable in name order; a dependency names a mod by its text before the last dot (the
    /// launcher strips the extension), names not in the list are ignored. Mods still waiting in a dependency cycle come last, in name order.
    /// </summary>
    static IEnumerable<ModInfo> DependencyOrder(List<ModInfo> mods)
    {
        var byName = mods.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var waiting = mods.ToDictionary(m => m, m => DependedOn(m, byName));
        while (waiting.Count > 0)
        {
            var ready = waiting.Where(p => p.Value.Count == 0).Select(p => p.Key).OrderBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault();
            if (ready is null) break;
            waiting.Remove(ready);
            foreach (var deps in waiting.Values) deps.Remove(ready);
            yield return ready;
        }
        foreach (var mod in waiting.Keys.OrderBy(m => m.Name, StringComparer.Ordinal))
            yield return mod;
    }

    /// <summary>
    /// The mods of <paramref name="byName"/> that <paramref name="mod"/>'s header depends on, itself left out.
    /// </summary>
    static HashSet<ModInfo> DependedOn(ModInfo mod, Dictionary<string, ModInfo> byName)
    {
        var deps = new HashSet<ModInfo>();
        foreach (var dependency in mod.Header?.Dependencies ?? [])
            if (byName.TryGetValue(DependencyName(dependency), out var other) && other != mod) deps.Add(other);
        return deps;
    }

    /// <summary>
    /// The mod a <c>.mod</c> header's dependency entry names: <paramref name="name"/> without the text from its last dot, unless that dot is the
    /// first character (the original launcher's rule, docs/formats/overview.md "Load order"). Every check of header dependencies matches by it.
    /// </summary>
    public static string DependencyName(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot >= 1 ? name[..dot] : name;
    }
}

/// <summary>
/// A folder of the install's <c>mods</c> directory named unlike every <c>.mod</c> file in it (<see cref="ModList.FindMisnamedFolders"/>).
/// </summary>
/// <param name="Name">The folder's name.</param>
/// <param name="ModFiles">The <c>.mod</c> files in it, by file name.</param>
public sealed record MisnamedModFolder(string Name, IReadOnlyList<string> ModFiles);

/// <summary>
/// Where a mod was found.
/// </summary>
public enum ModSource
{
    /// <summary>
    /// A folder of the install's <c>mods</c> directory.
    /// </summary>
    Local,

    /// <summary>
    /// A downloaded Steam workshop item of Kenshi.
    /// </summary>
    Workshop,

    /// <summary>
    /// A standalone server-only plugin from the dedicated server's plugins directory.
    /// </summary>
    Plugin
}

/// <summary>
/// A mod on disk: its name (the <c>.mod</c> file's stem), file and source.
/// </summary>
public sealed class ModInfo(string name, string path, ModSource source)
{
    /// <summary>
    /// The <c>.mod</c> header once <see cref="Header"/> has read it; null before that or when unreadable.
    /// </summary>
    ModHeader? _header;
    /// <summary>
    /// Whether <see cref="Header"/> has tried to read the file yet (the header may be null after it did).
    /// </summary>
    bool _headerRead;
    /// <summary>
    /// <see cref="ReKenshi"/> once read; null before that or when the mod has none.
    /// </summary>
    ReKenshiFile? _rekenshi;
    /// <summary>
    /// Whether <see cref="ReKenshi"/> has tried to read the file yet.
    /// </summary>
    bool _rekenshiRead;
    /// <summary>
    /// <see cref="HasCode"/> once checked; null before the first use.
    /// </summary>
    bool? _code;
    /// <summary>
    /// <see cref="IsServerOnly"/> once checked; null before the first use.
    /// </summary>
    bool? _serverOnly;

    /// <summary>
    /// The mod's name: the <c>.mod</c> file's name without its extension, as <c>mods.cfg</c> lists it.
    /// </summary>
    public string Name { get; } = name;
    /// <summary>
    /// Full path of the mod's <c>.mod</c> file.
    /// </summary>
    public string Path { get; } = path;
    /// <summary>
    /// Where the mod was found: the install's <c>mods</c> folder or a Steam workshop item.
    /// </summary>
    public ModSource Source { get; } = source;
    /// <summary>
    /// The folder the <c>.mod</c> file sits in, which also holds the mod's other files.
    /// </summary>
    public string Folder => System.IO.Path.GetDirectoryName(Path)!;

    /// <summary>
    /// An RE_Kenshi plugin mod: its <see cref="ReKenshi"/> file names DLLs, which Meitou does not load (its data does).
    /// </summary>
    public bool HasNativePlugin => ReKenshi is { HasPlugins: true };

    /// <summary>
    /// Whether its <see cref="ReKenshi"/> file declares the mod compatible with Meitou (<see cref="ReKenshiFile.MeitouCompatibleMod"/>).
    /// </summary>
    public bool DeclaresMeitouCompatible => ReKenshi is { MeitouCompatibleMod: true };

    /// <summary>
    /// The mod's <see cref="ModList.NativePluginFile"/>, read on first use; null when it has none or it cannot be read.
    /// </summary>
    public ReKenshiFile? ReKenshi
    {
        get
        {
            if (!_rekenshiRead)
            {
                _rekenshi = ReKenshiFile.TryRead(Folder);
                _rekenshiRead = true;
            }
            return _rekenshi;
        }
    }

    /// <summary>
    /// A Meitou code mod: its folder has <see cref="ModList.CodeManifestFile"/>, so it runs C# code of its own. Checked on first use.
    /// </summary>
    public bool HasCode => _code ??= File.Exists(CodeManifestPath);

    /// <summary>
    /// Whether this mod declares <c>"serverOnly": true</c> in its <see cref="ModList.CodeManifestFile"/> (docs/modding.md "Server-only plugins").
    /// Checked on first use.
    /// </summary>
    public bool IsServerOnly => _serverOnly ??= HasCode && CodeModManifest.TryReadServerOnly(CodeManifestPath);

    /// <summary>
    /// Where the mod's <see cref="ModList.CodeManifestFile"/> is (or would be): in <see cref="Folder"/>.
    /// </summary>
    public string CodeManifestPath => System.IO.Path.Combine(Folder, ModList.CodeManifestFile);

    /// <summary>
    /// The <c>.mod</c> file's header, read on first use; null when it is unreadable.
    /// </summary>
    public ModHeader? Header
    {
        get
        {
            if (!_headerRead)
            {
                _header = ModHeader.TryRead(Path);
                _headerRead = true;
            }
            return _header;
        }
    }
}

/// <summary>
/// A mod in the launcher's list with whether it is enabled (<see cref="ModList.Save"/> writes the enabled ones to <c>mods.cfg</c>).
/// </summary>
public sealed record ModEntry(ModInfo Mod, bool Enabled)
{
    /// <summary>
    /// The launcher has not seen the mod before: it is in neither <c>__mods.list</c> nor <c>mods.cfg</c>
    /// (<see cref="ModList.LauncherOrder(GameInstall, IReadOnlyList{ModInfo}, bool)"/>).
    /// </summary>
    public bool New { get; init; }
}

/// <summary>
/// The author, description, dependencies and references of a <c>.mod</c> header as the original launcher reads it (docs/formats/fcs-mod.md, "File";
/// docs/formats/overview.md, "Name encoding").
/// </summary>
public sealed record ModHeader(int FileType, string Author, string Description, IReadOnlyList<string> Dependencies, IReadOnlyList<string> References)
{
    /// <summary>
    /// The launcher's string buffer: a longer string keeps its first size - 1 bytes (the references string all of them).
    /// </summary>
    const int StringSize = 2048;

    /// <summary>
    /// Reads the header at the start of the <c>.mod</c> file at <paramref name="path"/>; null when the file is unreadable or ends early, or its type
    /// is 15 or lower (the launcher reads a header above 15, a type-17 one after its length).
    /// </summary>
    public static ModHeader? TryRead(string path)
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(path));
            int type = r.ReadInt32();
            if (type <= 15) return null;
            if (type > 16) r.ReadUInt32(); // header length
            r.ReadInt32(); // version
            string author = Encoding.UTF8.GetString(ReadString(r, true));
            string description = Encoding.UTF8.GetString(ReadString(r, true));
            var dependencies = Split(ReadString(r, true));
            return new ModHeader(type, author, description, dependencies, Split(ReadString(r, false)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a header string as the launcher does: an int byte length, up to <see cref="StringSize"/> bytes whole, a longer string (or a negative
    /// length) cut and the rest skipped; then taken up to its first NUL. A longer string keeps size - 1 bytes when <paramref name="cutLast"/>.
    /// </summary>
    static byte[] ReadString(BinaryReader r, bool cutLast)
    {
        uint length = r.ReadUInt32();
        byte[] bytes;
        if (length <= StringSize)
        {
            bytes = r.ReadBytes((int)length);
            if (bytes.Length < length) throw new EndOfStreamException();
        }
        else
        {
            bytes = r.ReadBytes(StringSize);
            if (bytes.Length < StringSize) throw new EndOfStreamException();

            r.BaseStream.Seek((long)(int)length - StringSize, SeekOrigin.Current);
            if (cutLast) bytes = bytes[..(StringSize - 1)];
        }

        int nul = Array.IndexOf(bytes, (byte)0);
        return nul < 0 ? bytes : bytes[..nul];
    }

    /// <summary>
    /// Splits a header's comma-separated mod list, bytes in the code page names are kept in (<see cref="GameNameEncoding"/>), into its non-empty
    /// parts, untrimmed as the launcher keeps them.
    /// </summary>
    static string[] Split(byte[] list) => GameNameEncoding.Encoding.GetString(list).Split(',', StringSplitOptions.RemoveEmptyEntries);
}