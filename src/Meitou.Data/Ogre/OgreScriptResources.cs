using System.Text;
using Meitou.Content;

namespace Meitou.Data.Ogre;

/// <summary>
/// One resource location: <c>FileSystem=./data/materials</c> under a <c>[Group]</c> of <c>resources.cfg</c>, or a mod folder.
/// </summary>
public sealed record OgreResourceLocation(string Group, string Type, string Path);

/// <summary>
/// Ogre's resource locations as Kenshi registers them (docs/formats/ogre-material.md, "Resource locations"), with a by-name index per resource group.
/// Ogre looks resources up by bare file name (case-insensitive on Windows' FileSystem archive); locations are not recursive; within a group the
/// last-added location wins a name.
/// </summary>
public sealed class OgreScriptResources
{
    /// <summary>
    /// Script patterns in the order Ogre's ScriptCompilerManager registers them (all files of one, then the next).
    /// </summary>
    public static readonly string[] ScriptPatterns = ["*.program", "*.material", "*.particle", "*.compositor", "*.os"];

    /// <summary>
    /// Ogre's own groups, which exist besides the configured ones (normally empty).
    /// </summary>
    static readonly string[] BuiltInGroups = ["Autodetect", "Internal"];

    /// <summary>
    /// Mod sub-folders Kenshi does not register (relative to the mod folder).
    /// </summary>
    static readonly string[] SkippedModFolders = ["leveldata", "newland/leveldata", "locale", "LC_MESSAGES"];

    /// <summary>
    /// Group -> bare name -> path. Groups in ordinal order, as Ogre's std::map keeps them.
    /// </summary>
    readonly SortedDictionary<string, Dictionary<string, string>> _groups = new(StringComparer.Ordinal);

    /// <summary>
    /// The same files by exact-case name (Ogre's case-sensitive index, which a lookup tries before the lower-case one: OgreMain
    /// ResourceGroupManager::openResource); a name registered later overwrites an earlier one, as in the other index.
    /// </summary>
    readonly Dictionary<string, Dictionary<string, string>> _exact = new(StringComparer.Ordinal);

    /// <summary>
    /// Bare name (case-insensitive) -> registration order rank of the location that last registered it; used by sidecar discovery so an earlier
    /// mod's PBR sidecar never attaches to a later mod's vanilla texture override.
    /// </summary>
    readonly Dictionary<string, int> _ranks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// resources.cfg folder relative to data/ -> group (later sections overwrite earlier ones); used to place mod folders.
    /// </summary>
    readonly Dictionary<string, string> _folderGroups = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Whether locations are listed with their subfolders (an indexed folder, not the game's configuration, which is not recursive).
    /// </summary>
    bool _recursive;

    /// <summary>
    /// Folder that script names in diagnostics are relative to (the install, or the indexed folder).
    /// </summary>
    public string Root { get; private init; } = "";

    /// <summary>
    /// Indexed locations in registration order.
    /// </summary>
    public List<OgreResourceLocation> Locations { get; } = [];

    /// <summary>
    /// Locations Kenshi registers that are not indexed here: folders missing on disk (empty for Ogre too), mod folders named outside ASCII (empty
    /// for Ogre, <see cref="AddModFolder"/>) and non-FileSystem locations (<c>Zip=./data/meshes/OgreCore.zip</c>, Ogre's own overlay media).
    /// </summary>
    public List<OgreResourceLocation> Skipped { get; } = [];

    /// <summary>
    /// Resource groups in ordinal order (Ogre's search order for a name not in the requested group).
    /// </summary>
    public IEnumerable<string> Groups => _groups.Keys;

    /// <summary>
    /// Reads <c>resources.cfg</c> the way Kenshi registers it: sections in ordinal name order, lines within a section by type then file order, and
    /// the first <c>/land</c> of a path rewritten to <c>/newland/land</c>. Relative paths are resolved against <paramref name="root"/> (the install
    /// folder).
    /// </summary>
    public static OgreScriptResources ReadConfig(string configFile, string root)
    {
        var result = new OgreScriptResources { Root = Path.GetFullPath(root) };
        foreach (var group in BuiltInGroups) result._groups[group] = new(StringComparer.OrdinalIgnoreCase);

        var sections = new SortedDictionary<string, List<(string Type, string Path)>>(StringComparer.Ordinal);
        string section = "";
        foreach (var raw in File.ReadAllLines(configFile))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1];
                continue;
            }
            int sep = line.IndexOfAny(['\t', ':', '=']);
            if (sep <= 0) continue;
            if (!sections.TryGetValue(section, out var lines)) sections[section] = lines = [];
            lines.Add((line[..sep].Trim(), line[(sep + 1)..].Trim()));
        }

        var dataDirectory = Path.GetFullPath(Path.Combine(root, "data"));
        foreach (var (group, lines) in sections)
            foreach (var (type, rawPath) in lines.OrderBy(l => l.Type, StringComparer.Ordinal)) // stable: file order within a type
            {
                var path = Path.GetFullPath(Path.Combine(root, RewriteLand(rawPath)));
                var location = new OgreResourceLocation(group, type, path);
                if (type == "FileSystem")
                    result._folderGroups[Normalize(Path.GetRelativePath(dataDirectory, path))] = group;
                result.Add(location);
            }
        return result;
    }

    /// <summary>
    /// <c>resources.cfg</c>, then the active language's folder <c>locale/&lt;code&gt;</c> (<b>Verified</b> <c>Ogre_RegisterResourceLocations</c>: it
    /// heads the list of mod folders, so its fonts, <c>tips.txt</c> and <c>names*.txt</c> replace the base game's and a mod's replace its own), then
    /// the folders of the mods in <paramref name="loadOrder"/> (core files excluded), as <see cref="AddModFolder"/> registers them.
    /// </summary>
    public static OgreScriptResources ForInstall(GameInstall install, LoadOrder loadOrder)
    {
        var result = ReadConfig(Path.Combine(install.Root, "resources.cfg"), install.Root);
        if (loadOrder.Language.OverlayFolder is { } overlay)
            result.AddModFolder(overlay);
        foreach (var entry in loadOrder.Entries.Where(e => !LoadOrder.BaseFiles.Contains(e.Name)))
            result.AddModFolder(Path.GetDirectoryName(entry.Path)!);
        return result;
    }

    /// <summary>
    /// Registers a mod folder like Kenshi: every sub-folder (any depth, sorted) that directly holds a file becomes a location in the group of the
    /// matching <c>resources.cfg</c> folder (or its nearest listed parent; else <c>General</c>), skipping <c>leveldata</c>, <c>newland/leveldata</c>,
    /// <c>locale</c> and <c>LC_MESSAGES</c>, and leaving one whose path below the mod folder is not ASCII in <see cref="Skipped"/>; the mod folder
    /// itself joins <c>General</c> if it directly holds a file other than <c>_*</c>, <c>*.mod</c> and <c>*.translation</c>.
    /// </summary>
    public void AddModFolder(string modRoot)
    {
        modRoot = Path.GetFullPath(modRoot);
        if (!Directory.Exists(modRoot)) return;
        bool rootHasResources = Directory.EnumerateFiles(modRoot).Select(Path.GetFileName).Any(f =>
            !f!.StartsWith('_') && !f.EndsWith(".mod", StringComparison.OrdinalIgnoreCase)
                && !f.EndsWith(".translation", StringComparison.OrdinalIgnoreCase));
        if (rootHasResources)
            Add(new OgreResourceLocation("General", "FileSystem", modRoot));

        foreach (var folder in Directory.EnumerateDirectories(modRoot, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var relative = Normalize(Path.GetRelativePath(modRoot, folder));
            if (SkippedModFolders.Any(s => relative.Equals(s, StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith(s + "/", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!Directory.EnumerateFiles(folder).Any()) continue;

            // Kenshi registers a folder named outside ASCII by its UTF-8 bytes, under which Ogre finds no file (docs/formats/overview.md).
            var location = new OgreResourceLocation(GroupOf(relative), "FileSystem", folder);
            if (Ascii.IsValid(relative)) Add(location);
            else Skipped.Add(location);
        }
    }

    /// <summary>
    /// An index over every file below <paramref name="directory"/> in one group (first path wins for a repeated name).
    /// </summary>
    public static OgreScriptResources FromDirectory(string directory)
    {
        var result = new OgreScriptResources { _recursive = true, Root = Path.GetFullPath(directory) };
        var index = result._groups["General"] = new(StringComparer.OrdinalIgnoreCase);
        var exactIndex = result._exact["General"] = new(StringComparer.Ordinal);
        result.Locations.Add(new OgreResourceLocation("General", "FileSystem", Path.GetFullPath(directory)));
        foreach (var file in Files(directory, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (index.TryAdd(name, file)) result._ranks.TryAdd(name, 0);
            exactIndex.TryAdd(name, file);
        }
        return result;
    }

    /// <summary>
    /// The path of a resource by bare file name, or null: from <paramref name="group"/> if it has it, else from the first group (ordinal order) that
    /// does, as Ogre's <c>openResource</c> searches.
    /// </summary>
    public string? Find(string name, string? group = null)
    {
        if (group is not null && _groups.TryGetValue(group, out var own) && Lookup(group, own, name) is { } path)
            return path;
        foreach (var (g, index) in _groups)
            if (Lookup(g, index, name) is { } found)
                return found;
        return null;
    }

    /// <summary>
    /// One group's index: the exact-case name first, then the case-insensitive one (<b>Verified</b> OgreMain <c>openResource</c>, <c>addToIndex</c>).
    /// </summary>
    string? Lookup(string group, Dictionary<string, string> insensitive, string name) =>
        _exact.TryGetValue(group, out var sensitive) && sensitive.TryGetValue(name, out var hit) ? hit
        : insensitive.TryGetValue(name, out hit) ? hit : null;

    /// <summary>
    /// Whether any group has a resource named <paramref name="name"/>.
    /// </summary>
    public bool Contains(string name) => Find(name) is not null;

    /// <summary>
    /// Whether <paramref name="group"/> itself has <paramref name="name"/> (Ogre's <c>resourceExists(group, name)</c>, no other group searched).
    /// </summary>
    public bool Contains(string name, string group) => _groups.TryGetValue(group, out var index) && Lookup(group, index, name) is not null;

    /// <summary>
    /// Registration-order rank of the location that last registered <paramref name="name"/> (case-insensitive), or -1 when absent.
    /// </summary>
    public int RankOf(string name) => _ranks.TryGetValue(name, out int rank) ? rank : -1;

    /// <summary>
    /// Whether any indexed file name matches <paramref name="predicate"/> (in-memory scan, no disk I/O).
    /// </summary>
    public bool AnyFile(Func<string, bool> predicate)
    {
        foreach (var name in _ranks.Keys)
            if (predicate(name)) return true;
        return false;
    }

    /// <summary>
    /// The resource group a file of the index belongs to (the first, in ordinal order, whose index maps its bare name to this path), or
    /// <c>General</c> for a file outside every location.
    /// </summary>
    public string GroupOfFile(string path)
    {
        string name = Path.GetFileName(path);
        string full = Path.GetFullPath(path);
        foreach (var (group, index) in _groups)
            if (index.TryGetValue(name, out var found) && string.Equals(Path.GetFullPath(found), full, StringComparison.OrdinalIgnoreCase))
                return group;
        return "General";
    }

    /// <summary>
    /// Script files in Kenshi's parse order: group <c>GUI</c> first, then the other groups in ordinal order; within a group pattern by pattern, then
    /// location by location, then by file name. A file in two locations is returned for each. For <see cref="FromDirectory"/> indexes the folder is
    /// searched recursively.
    /// </summary>
    public IEnumerable<string> ScriptFiles(params string[] patterns)
    {
        var order = _groups.Keys.Where(g => g == "GUI").Concat(_groups.Keys.Where(g => g != "GUI"));
        foreach (var group in order)
            foreach (var pattern in patterns)
                foreach (var location in Locations.Where(l => l.Group == group))
                    foreach (var file in Files(location.Path, pattern, _recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                        yield return file;
    }

    /// <summary>
    /// Text of a script by bare name, for <c>import</c> (searched across groups; Ogre would try the importing script's group first).
    /// </summary>
    public string? ReadScript(string name) => Find(name) is { } path ? OgreScriptLexer.ReadText(path) : null;

    /// <summary>
    /// Registers a location: a <c>FileSystem</c> folder that exists has its files indexed by name in both indexes of its group, later files replacing
    /// earlier ones; any other is kept in <see cref="Skipped"/>.
    /// </summary>
    void Add(OgreResourceLocation location)
    {
        if (!_groups.TryGetValue(location.Group, out var index))
            _groups[location.Group] = index = new(StringComparer.OrdinalIgnoreCase);
        if (location.Type != "FileSystem" || GameFiles.ExistingDirectory(location.Path) is not { } existing)
        {
            Skipped.Add(location);
            return;
        }
        location = location with { Path = existing };
        int rank = Locations.Count;
        Locations.Add(location);
        if (!_exact.TryGetValue(location.Group, out var exactIndex))
            _exact[location.Group] = exactIndex = new(StringComparer.Ordinal);
        foreach (var file in Files(location.Path, "*", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            index[name] = file;
            exactIndex[name] = file;
            _ranks[name] = rank;
        }
    }

    /// <summary>
    /// The group of a mod folder: that of the nearest enclosing <c>resources.cfg</c> folder, else <c>General</c>.
    /// </summary>
    string GroupOf(string relativeFolder)
    {
        for (var folder = relativeFolder; folder.Length > 0; folder = folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "")
            if (_folderGroups.TryGetValue(folder, out var group))
                return group;
        return "General";
    }

    /// <summary>
    /// Kenshi's rewrite of <c>resources.cfg</c> paths: <c>newland/</c> inserted after the first <c>/land</c>'s slash.
    /// </summary>
    static string RewriteLand(string path)
    {
        int at = path.Length > 4 ? path.IndexOf("/land", StringComparison.Ordinal) : -1;
        return at < 0 ? path : path.Insert(at + 1, "newland/");
    }

    /// <summary>
    /// A relative folder with forward slashes and no trailing slash; <c>.</c> becomes empty.
    /// </summary>
    static string Normalize(string relative)
    {
        var r = relative.Replace('\\', '/').TrimEnd('/');
        return r == "." ? "" : r;
    }

    /// <summary>
    /// The files of <paramref name="directory"/> matching <paramref name="pattern"/>'s extension exactly, sorted by name ignoring case.
    /// </summary>
    static IEnumerable<string> Files(string directory, string pattern, SearchOption option) =>
        Directory.EnumerateFiles(directory, pattern, option)
            // EnumerateFiles' "*.material" also matches longer extensions on Windows (8.3 rule); keep exact ones.
            .Where(f => pattern == "*" || f.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
}