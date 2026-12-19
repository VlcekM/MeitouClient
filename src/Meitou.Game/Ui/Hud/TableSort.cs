using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The sort of one table whose columns are <typeparamref name="TColumn"/>: no column until a header is clicked (the rows keep their own order), then
/// that column ascending; a second click on it flips the direction, a click on another column sorts by that one ascending.
/// </summary>
internal sealed class TableSort<TColumn> where TColumn : struct, Enum
{
    /// <summary>
    /// The column the rows are sorted by; null: not sorted.
    /// </summary>
    TColumn? _column;

    /// <summary>
    /// Whether the rows run from the smallest value of <see cref="_column"/> up.
    /// </summary>
    bool _ascending = true;

    /// <summary>
    /// Draws the clickable header of <paramref name="column"/> in <paramref name="r"/> (<see cref="KitCanvas.SortHeader"/>) and takes its click.
    /// </summary>
    public void Header(KitCanvas canvas, ulong id, UiRect r, string label, TColumn column, float s, Vector4? restInk = null)
    {
        bool active = _column is { } current && EqualityComparer<TColumn>.Default.Equals(current, column);
        if (!canvas.SortHeader(id, r, label, active, _ascending, s, restInk: restInk)) return;

        if (active) _ascending = !_ascending;
        else (_column, _ascending) = (column, true);
    }

    /// <summary>
    /// <paramref name="rows"/> in the chosen order, rows comparing equal keeping theirs; unchanged when no column is chosen.
    /// <paramref name="by"/> gives the comparison of a column, smallest first.
    /// </summary>
    public List<T> Sorted<T>(List<T> rows, Func<TColumn, Comparison<T>> by)
    {
        if (_column is not { } column || rows.Count < 2) return rows;

        var comparer = Comparer<T>.Create(by(column));
        return _ascending
            ? [.. rows.OrderBy(row => row, comparer)]
            : [.. rows.OrderByDescending(row => row, comparer)];
    }
}
