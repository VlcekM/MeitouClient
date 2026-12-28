using Meitou.Data;
using Meitou.Localisation;

namespace Meitou.Game.Editor;

/// <summary>
/// The game-data files a thing of the world comes from, for the level editor's Transform window (docs/game/level-editor.md "Moving").
/// </summary>
/// <param name="File">The first file that has it, with its extension.</param>
/// <param name="ChangedBy">The later files that have it too, in load order.</param>
public sealed record LevelFileOrigin(string File, IReadOnlyList<string> ChangedBy)
{
    /// <summary>
    /// The files that define and change <paramref name="record"/>; translation files are left out.
    /// </summary>
    public static LevelFileOrigin OfRecord(GameDatabase db, GameRecord record) =>
        new(record.DefinedBy, [.. record.ModifiedBy.Where(file => !db.Translations.Contains(file)).Distinct()]);

    /// <summary>
    /// The line of a placement's files. A later file that lists the placement may hold it unchanged (saved again with its zone), so it is named as
    /// having it too, not as changing it.
    /// </summary>
    public string PlacedText() => ChangedBy.Count == 0
        ? Loc.Tr("Placed by: {1}", File)
        : Loc.Tr("Placed by: {1}, also in: {2}", File, string.Join(", ", ChangedBy));

    /// <summary>
    /// The line of a record's files.
    /// </summary>
    public string DefinedText() => ChangedBy.Count == 0
        ? Loc.Tr("Defined in: {1}", File)
        : Loc.Tr("Defined in: {1}, changed by: {2}", File, string.Join(", ", ChangedBy));
}
