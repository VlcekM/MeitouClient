using Meitou.Content;

namespace Meitou.Data.Ogre;

/// <summary>
/// Finds art files the way the viewer needs them: an existing absolute path; else the bare file name through the <c>resources.cfg</c> and enabled mod
/// folders (Ogre's lookup, not recursive; the game cuts FCS's <c>.\data\...</c> paths to it), then the path relative to the install, then the bare
/// name anywhere under data/ (for files outside those folders). The file found is then an enabled mod's rebind of it when one names it
/// (<see cref="ReKenshiRebinds"/>, docs/formats/rekenshi.md "Data entries"); a hidden one is not found.
/// </summary>
public sealed class AssetLocator
{
    /// <summary>
    /// The install the files are found in.
    /// </summary>
    readonly GameInstall _install;
    /// <summary>
    /// Every file under data/ by bare name, indexed on first use (the last rule).
    /// </summary>
    readonly Lazy<OgreScriptResources> _everything;
    /// <summary>
    /// The material library of <see cref="Configured"/>, parsed on first use.
    /// </summary>
    readonly Lazy<OgreMaterialLibrary> _materials;
    /// <summary>
    /// The enabled mods' file rebinds, read on first use.
    /// </summary>
    readonly Lazy<ReKenshiRebinds> _rebinds;

    /// <summary>
    /// The names found so far: a bare name's lookup tries two paths on disk before the resource folders, and a town's characters asked for the same
    /// animation and skeleton files thousands of times while loading. A name not found is looked for again next time.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Path, string How)> _found = new();
    /// <summary>
    /// The files found and what an enabled mod rebinds each to (null: hidden), so a rebind's key is worked out once per file; filled only when some
    /// mod rebinds a file.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _rebound = new(StringComparer.Ordinal);

    /// <summary>
    /// Sidecar texture lookups cached by <c>(diffuseName, suffix)</c>; null means no valid sidecar exists.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Diffuse, string Suffix), string?> _sidecars = new();

    /// <summary>
    /// Common diffuse suffixes stripped as a fallback stem when looking up PBR sidecars (<c>_orm</c>, <c>_emissive</c>).
    /// </summary>
    static readonly string[] DiffuseSuffixes = ["_diffuse", "_basecolor", "_albedo", "_diff", "_dif", "_d"];

    /// <summary>
    /// Texture extensions tried for PBR sidecar files, in preference order.
    /// </summary>
    static readonly string[] SidecarExtensions = [".dds", ".png", ".tga"];

    /// <summary>
    /// A locator for <paramref name="install"/>; the indexes are made on first use.
    /// </summary>
    public AssetLocator(GameInstall install)
    {
        this._install = install;
        Configured = GameResources.For(install);
        _everything = new(() => OgreScriptResources.FromDirectory(install.DataDirectory));
        _materials = new(() => OgreMaterialLibrary.Load(Configured));
        _rebinds = new(() => ReKenshiRebinds.For(install));
    }

    /// <summary>
    /// The resource locations the game registers for the install (resources.cfg, the language and the enabled mods).
    /// </summary>
    public OgreScriptResources Configured { get; }

    /// <summary>
    /// The material scripts the game compiles (<see cref="OgreMaterialLibrary.Load(OgreScriptResources)"/>), parsed once on first use and shared;
    /// read only.
    /// </summary>
    public OgreMaterialLibrary Materials => _materials.Value;

    /// <summary>
    /// Full path of <paramref name="name"/>, or null. <paramref name="how"/> says which rule found it.
    /// </summary>
    public string? Find(string name, out string how)
    {
        if (_found.TryGetValue(name, out var known))
        {
            how = known.How;
            return known.Path;
        }

        var found = Search(name, out how);
        var path = Rebound(found);
        if (path is not null && !ReferenceEquals(path, found)) how = "RE_Kenshi rebind";
        if (path is not null) _found.TryAdd(name, (path, how));
        return path;
    }

    /// <summary>
    /// <paramref name="path"/> (a file found), or the file an enabled mod rebinds it to; null for none found or a rebind to no file (<c>HIDE</c>).
    /// Without any rebind, the path itself and no work.
    /// </summary>
    string? Rebound(string? path)
    {
        if (path is null || _rebinds.Value.IsEmpty) return path;
        if (_rebound.TryGetValue(path, out var known)) return known;

        string target = _rebinds.Value.Redirect(path);
        string? result = ReferenceEquals(target, path) || File.Exists(target) ? target : null;
        _rebound.TryAdd(path, result);
        return result;
    }

    /// <summary>
    /// Finds <paramref name="name"/> by the rules in order (an absolute path, the configured locations, the path in the install, anywhere under
    /// data/); <paramref name="how"/> names the rule.
    /// </summary>
    string? Search(string name, out string how)
    {
        how = "";
        if (string.IsNullOrWhiteSpace(name)) return null;

        name = name.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(name) && GameFiles.Exists(name))
        {
            how = "path";
            return Path.GetFullPath(GameFiles.Resolve(name));
        }

        var bare = Path.GetFileName(name);

        // A record's .\data\... path is cut to its bare name before Ogre's index is asked (docs/formats/overview.md), so a mod's file of the same
        // name wins.
        if (!Path.IsPathRooted(name) && Configured.Find(bare) is { } configured)
        {
            how = "resources.cfg";
            return configured;
        }

        if (!Path.IsPathRooted(name))
        {
            var underInstall = GameFiles.Resolve(Path.GetFullPath(Path.Combine(_install.Root, name)));
            if (File.Exists(underInstall))
            {
                how = "install path";
                return underInstall;
            }

            if (File.Exists(name))
            {
                how = "path";
                return Path.GetFullPath(name);
            }
        }

        if (Configured.Find(bare) is { } named)
        {
            how = "resources.cfg";
            return named;
        }

        if (_everything.Value.Find(bare) is { } anywhere)
        {
            how = "data/ (outside resources.cfg)";
            return anywhere;
        }

        return null;
    }

    /// <summary>
    /// Full path of <paramref name="name"/>, or null.
    /// </summary>
    public string? Find(string name) => Find(name, out _);

    /// <summary>
    /// The file a record's path names, by its bare name in resource group <paramref name="group"/> alone (Ogre's <c>resourceExists(group, name)</c>),
    /// or null. A bare name may be in several groups: an item's <c>Water.png</c> is in Icons, and <c>data/materials/water.png</c> in General.
    /// </summary>
    public string? FindInGroup(string name, string group)
    {
        string bare = Path.GetFileName(name.Trim().Replace('\\', '/'));
        return Configured.Contains(bare, group) ? Rebound(Configured.Find(bare, group)) : null;
    }

    /// <summary>
    /// <paramref name="path"/> relative to the install's folder.
    /// </summary>
    public string Relative(string path) => Path.GetRelativePath(_install.Root, path);

    /// <summary>
    /// A character mesh the way Kenshi finds it: the bare file name through resources.cfg first, else <see cref="Find(string)"/> on the FCS path;
    /// either the file an enabled mod rebinds it to, if any.
    /// </summary>
    public string? FindMesh(string fcsPath) => Configured.Find(Path.GetFileName(fcsPath.Replace('\\', '/'))) is { } configured
        ? Rebound(configured)
        : Find(fcsPath);

    /// <summary>
    /// Unambiguous packed PBR sidecar suffixes paired with their canonical layout preset name (checked in order; never collide with vanilla Kenshi).
    /// </summary>
    static readonly (string Suffix, string Preset)[] PackedSidecars =
    [
        ("_orm", "orm"),
        ("_arm", "orm"),
        ("_rma", "rma"),
        ("_rmao", "rma"),
        ("_mra", "mra"),
        ("_mrao", "mra"),
        ("_mewa", "mewa"),
    ];

    /// <summary>
    /// Finds a PBR sidecar texture (<paramref name="suffix"/>, e.g. <c>"_orm"</c> or <c>"_emissive"</c>) paired with <paramref name="diffuseName"/>:
    /// checks <see cref="Configured"/> (requiring <c>sidecarRank &gt;= diffuseRank</c> so an earlier mod's sidecar never attaches to a later mod's
    /// vanilla override, and honouring <see cref="ReKenshiRebinds"/> via <see cref="Find(string)"/>), or a sibling file on disk for rooted paths
    /// outside <see cref="Configured"/>.
    /// </summary>
    public string? FindSidecar(string? diffuseName, string suffix)
    {
        if (string.IsNullOrWhiteSpace(diffuseName)) return null;
        return _sidecars.GetOrAdd((diffuseName, suffix), key => ResolveSidecar(key.Diffuse, key.Suffix));
    }

    /// <summary>
    /// Auto-detects any zero-config PBR sidecar set for <paramref name="diffuseName"/>: first packed sidecars (<c>_orm</c>, <c>_arm</c>,
    /// <c>_rma</c>, <c>_rmao</c>, <c>_mra</c>, <c>_mrao</c>, <c>_mewa</c>), else separate unpacked PBR maps (<c>_ao</c>/<c>_occlusion</c>,
    /// <c>_roughness</c>/<c>_gloss</c>, <c>_metallic</c>, plus <c>_metalness</c> only when paired with another PBR map so vanilla Kenshi's
    /// standalone <c>*_metalness</c> files never trigger PBR), plus optional <c>_emissive</c>.
    /// </summary>
    public PbrSidecarSet? FindPbrSidecars(string? diffuseName) => FindPbrSidecars(diffuseName, null);

    /// <summary>
    /// Finds a sidecar compatible with a specified preset, or any preset if no layout was requested. Separate maps always pack to ORM.
    /// </summary>
    public PbrSidecarSet? FindPbrSidecars(string? diffuseName, string? requestedPreset)
    {
        if (string.IsNullOrWhiteSpace(diffuseName)) return null;

        foreach (var (suffix, preset) in PackedSidecars)
        {
            if (requestedPreset is not null && requestedPreset != preset) continue;
            if (FindSidecar(diffuseName, suffix) is { } packed)
                return new PbrSidecarSet(packed, preset, null, null, false, null, FindSidecar(diffuseName, "_emissive"));
        }

        if (requestedPreset is not (null or "orm")) return null;

        string? ao = FindSidecar(diffuseName, "_ao") ?? FindSidecar(diffuseName, "_occlusion");
        string? rough = FindSidecar(diffuseName, "_roughness");
        bool roughIsGloss = false;
        if (rough is null && FindSidecar(diffuseName, "_gloss") is { } gloss)
        {
            rough = gloss;
            roughIsGloss = true;
        }
        string? metal = FindSidecar(diffuseName, "_metallic");
        if (ao is null && rough is null && metal is null) return null;

        metal ??= FindSidecar(diffuseName, "_metalness");
        return new PbrSidecarSet(null, "orm", ao, rough, roughIsGloss, metal, FindSidecar(diffuseName, "_emissive"));
    }

    /// <summary>
    /// Resolves <see cref="FindSidecar"/> for one <paramref name="diffuseName"/> and <paramref name="suffix"/>.
    /// </summary>
    string? ResolveSidecar(string diffuseName, string suffix)
    {
        string normalized = diffuseName.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string bare = Path.GetFileName(normalized);
        string stem = Path.GetFileNameWithoutExtension(bare);
        if (stem.Length == 0) return null;

        int diffuseRank = Configured.RankOf(bare);
        string? siblingDir = diffuseRank < 0 && Path.IsPathRooted(normalized) ? Path.GetDirectoryName(normalized) : null;

        if (TrySidecarStem(stem, suffix, diffuseRank, siblingDir) is { } exact) return exact;

        foreach (var strip in DiffuseSuffixes)
        {
            if (stem.Length > strip.Length && stem.EndsWith(strip, StringComparison.OrdinalIgnoreCase))
            {
                if (TrySidecarStem(stem[..^strip.Length], suffix, diffuseRank, siblingDir) is { } stripped) return stripped;
                break;
            }
        }

        return null;
    }

    /// <summary>
    /// Tries <paramref name="stem"/> + <paramref name="suffix"/> across <see cref="SidecarExtensions"/>.
    /// </summary>
    string? TrySidecarStem(string stem, string suffix, int diffuseRank, string? siblingDir)
    {
        foreach (var ext in SidecarExtensions)
        {
            string file = stem + suffix + ext;
            if (diffuseRank >= 0)
            {
                int sidecarRank = Configured.RankOf(file);
                if (sidecarRank >= diffuseRank && Find(file) is { } resolved) return resolved;
            }
            else if (siblingDir is not null)
            {
                string candidate = Path.Combine(siblingDir, file);
                if (GameFiles.Exists(candidate)) return Path.GetFullPath(GameFiles.Resolve(candidate));
            }
        }

        return null;
    }
}

/// <summary>
/// Auto-detected PBR sidecar textures for one diffuse map (<see cref="AssetLocator.FindPbrSidecars"/>): either a single <see cref="PackedPath"/>
/// with its <see cref="Preset"/> (<c>orm</c>, <c>rma</c>, <c>mra</c>, <c>mewa</c>), or separate <see cref="AoPath"/> / <see cref="RoughPath"/> /
/// <see cref="MetalPath"/> textures to be packed into ORM on load, plus an optional RGB <see cref="EmissivePath"/>.
/// </summary>
public sealed record PbrSidecarSet(
    string? PackedPath,
    string Preset,
    string? AoPath,
    string? RoughPath,
    bool RoughIsGloss,
    string? MetalPath,
    string? EmissivePath);
