using Meitou.Data.Ui;
using Meitou.Modding;

namespace Meitou.Game.Tutorials;

/// <summary>
/// The Tutorials window's rows (F1, docs/game/ui-screens.md "Tutorials"): the game's tutorials in their order, then the mods'
/// (<see cref="ModContext.AddTutorial"/>, docs/modding.md "Tutorials"), each with its title and pages in the active language.
/// </summary>
sealed class TutorialRows(TutorialCatalog texts, IReadOnlyList<ModTutorial> mods)
{
    /// <summary>
    /// How many rows the window lists.
    /// </summary>
    public int Count => TutorialCatalog.Items.Length + mods.Count;

    /// <summary>
    /// Whether <paramref name="row"/> is a mod's tutorial (read-only: no ACTIVATE).
    /// </summary>
    public static bool IsMod(int row) => row >= TutorialCatalog.Items.Length;

    /// <summary>
    /// Row <paramref name="row"/>'s title.
    /// </summary>
    public string Title(int row) => IsMod(row) ? ModAt(row).Translate(ModAt(row).Title) : texts.TextAt(TutorialCatalog.Items[row].Title);

    /// <summary>
    /// How many pages row <paramref name="row"/> has.
    /// </summary>
    public int PageCount(int row) => IsMod(row) ? ModAt(row).Pages.Count : TutorialCatalog.Items[row].Pages.Length;

    /// <summary>
    /// The text of row <paramref name="row"/>'s page <paramref name="page"/>.
    /// </summary>
    public string Page(int row, int page)
    {
        if (!IsMod(row)) return texts.TextAt(TutorialCatalog.Items[row].Pages[page].Line);

        var tutorial = ModAt(row);
        return tutorial.Translate(tutorial.Pages[page]);
    }

    /// <summary>
    /// The mod's tutorial at <paramref name="row"/>.
    /// </summary>
    ModTutorial ModAt(int row) => mods[row - TutorialCatalog.Items.Length];
}
