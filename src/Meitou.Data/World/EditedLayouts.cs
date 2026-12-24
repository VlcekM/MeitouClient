using System.Collections.ObjectModel;

namespace Meitou.Data.World;

/// <summary>
/// Records of <c>interiors.level</c> as the level editor left them (docs/game/interior-editor.md): layouts and their objects' states by string id, a
/// deleted one null. Never changed once made: an edit makes another.
/// </summary>
public sealed class EditedLayouts(IReadOnlyDictionary<string, GameRecord?> records)
{
    /// <summary>
    /// No edits.
    /// </summary>
    public static readonly EditedLayouts None = new(ReadOnlyDictionary<string, GameRecord?>.Empty);

    /// <summary>
    /// The edited records by string id; null for a deleted one.
    /// </summary>
    public IReadOnlyDictionary<string, GameRecord?> Records { get; } = records;

    #region Working layouts

    /// <summary>
    /// What a working layout's name starts with, and what stands between its building's key and the name of the layout it was made from. No layout
    /// of the game's files starts with it.
    /// </summary>
    const char Mark = '~';

    /// <summary>
    /// The name of the working layout of one building: its own copy of layout <paramref name="name"/> ("" for none), edited and not saved yet.
    /// </summary>
    public static string WorkingName(string building, string name) => $"{Mark}{building}{Mark}{BaseName(name)}";

    /// <summary>
    /// Whether a layout name is a working layout's.
    /// </summary>
    public static bool IsWorking(string name) => name.StartsWith(Mark);

    /// <summary>
    /// The name of the layout a working one was made from, what the game's own files are given; any other name as it is.
    /// </summary>
    public static string BaseName(string name) => IsWorking(name) ? name[(name.IndexOf(Mark, 1) + 1)..] : name;

    /// <summary>
    /// The layout a building has once a save says it has <paramref name="saved"/>: its working copy of that one (<paramref name="now"/>), which the
    /// save's own state names by what it was made from, else the saved one.
    /// </summary>
    public static string Kept(string now, string saved) => IsWorking(now) && BaseName(now) == saved ? now : saved;

    #endregion
}
