using System.Globalization;
using Meitou.Data;
using Meitou.Data.Ogre;

namespace Meitou.Game.Host;

/// <summary>
/// A loading screen picture beyond the game's numbered ones: its file name and the mod whose file the game draws (<c>.mod</c> name without the
/// extension; null for one outside every mod folder).
/// </summary>
sealed record LoadingPicture(string Name, string? Mod);

/// <summary>
/// The Meitou loading screen's pictures (docs/game/ui-screens.md "Loading screen"): the numbered ones the original ships, and the other
/// <c>loading_screen*.dds</c> names of the resource folders, each with the mod it comes from, so the Mods page can turn a mod's pictures off.
/// </summary>
sealed class LoadingPictures(string[] numbered, LoadingPicture[] extra)
{
    #region Pictures

    /// <summary>
    /// How many numbered pictures the screen looks for (<c>loading_screen0</c> up).
    /// </summary>
    const int NumberedCount = 16;

    /// <summary>
    /// The pictures' name start and extension.
    /// </summary>
    const string Prefix = "loading_screen", Extension = ".dds";

    /// <summary>
    /// None: a screen without the original's files.
    /// </summary>
    public static readonly LoadingPictures Empty = new([], []);

    /// <summary>
    /// The numbered pictures the original ships (<c>loading_screen0..10</c>, some numbers missing; a mod's file of the same name replaces one).
    /// </summary>
    public IReadOnlyList<string> Numbered { get; } = numbered;

    /// <summary>
    /// The other pictures, once each by name, in name order.
    /// </summary>
    public IReadOnlyList<LoadingPicture> Extra { get; } = extra;

    /// <summary>
    /// The names of mod <paramref name="mod"/>'s own pictures (<see cref="Extra"/>).
    /// </summary>
    public IReadOnlyList<string> OfMod(string mod) =>
    [
        .. Extra
            .Where(p => string.Equals(p.Mod, mod, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Name)
    ];

    #endregion

    #region Finding

    /// <summary>
    /// The pictures of an install: the numbered ones as <paramref name="resolve"/> finds them, the other <c>loading_screen*.dds</c> names of
    /// <paramref name="found"/> (<see cref="Files"/>), each owned by the mod of <paramref name="mods"/> whose folder holds the file
    /// <paramref name="resolve"/> gives for its name (the one drawn; the core files are no mod's).
    /// </summary>
    public static LoadingPictures Find(Func<string, string?> resolve, IEnumerable<string> found, IReadOnlyList<LoadOrderEntry> mods)
    {
        var numbered = Enumerable.Range(0, NumberedCount)
            .Select(i => $"{Prefix}{i}{Extension}")
            .Where(n => resolve(n) is not null)
            .ToArray();
        var folders = mods
            .Where(m => !LoadOrder.BaseFiles.Contains(m.Name))
            .Select(m => (Mod: Path.GetFileNameWithoutExtension(m.Name), Folder: Folder(m.Path)))
            .ToArray();
        var extra = found
            .Select(file => (Name: Path.GetFileName(file), File: file))
            .Where(f => IsPicture(f.Name) && !IsNumbered(f.Name))
            .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new LoadingPicture(f.Name, ModOf(resolve(f.Name) ?? f.File, folders)))
            .ToArray();
        return new(numbered, extra);
    }

    /// <summary>
    /// Every <c>loading_screen*.dds</c> file (any case) of <paramref name="resources"/>' folders: the base game's, the language's and the enabled
    /// mods' (<see cref="OgreScriptResources.ForInstall"/>).
    /// </summary>
    public static IEnumerable<string> Files(OgreScriptResources resources)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive };
        return resources.Locations
            .Where(l => Directory.Exists(l.Path))
            .SelectMany(l => Directory.EnumerateFiles(l.Path, $"{Prefix}*{Extension}", options));
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a <c>loading_screen*.dds</c> name (any case).
    /// </summary>
    static bool IsPicture(string name) =>
        name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="name"/> is one of the numbered names looked for anyway.
    /// </summary>
    static bool IsNumbered(string name) =>
        int.TryParse(name[Prefix.Length..^Extension.Length], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < NumberedCount;

    /// <summary>
    /// A mod folder's full path with a separator at its end, so a folder is not taken for another one its name starts.
    /// </summary>
    static string Folder(string modFile) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(modFile)!))
        + Path.DirectorySeparatorChar;

    /// <summary>
    /// The mod whose folder holds <paramref name="file"/> (the deepest folder when one holds another); null for none.
    /// </summary>
    static string? ModOf(string file, (string Mod, string Folder)[] folders)
    {
        string full = Path.GetFullPath(file);
        return folders
            .Where(f => full.StartsWith(f.Folder, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Folder.Length)
            .Select(f => f.Mod)
            .FirstOrDefault();
    }

    #endregion
}
