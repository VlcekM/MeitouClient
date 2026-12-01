namespace Meitou.Game.Ui;

/// <summary>
/// A skill column's rows: their height, and how many show when the column scrolls.
/// </summary>
static class ColumnScroll
{
    /// <summary>
    /// The rows a skill column fits at full row height (the column is 296 layout pixels high, rows 20), and the most it shows with code mods'
    /// skills, whose rows then share its height; a column of more lines scrolls.
    /// </summary>
    public const int ColumnLines = 14, MaxColumnLines = 18;

    /// <summary>
    /// The row height of a column of <paramref name="lines"/> in a panel <paramref name="height"/> high: 20 at <paramref name="scale"/>, less
    /// past <see cref="ColumnLines"/> lines, down to the height that shows <see cref="MaxColumnLines"/>.
    /// </summary>
    public static float RowHeight(int lines, float height, float scale)
    {
        float full = 20 * scale;
        return lines <= ColumnLines ? full : Math.Min(full, height / Math.Min(lines, MaxColumnLines));
    }

    /// <summary>
    /// The whole lines of <paramref name="rowHeight"/> a panel <paramref name="height"/> high shows (a hair's rounding kept), at least one.
    /// </summary>
    public static int Shown(float height, float rowHeight) => Math.Max(1, (int)MathF.Floor(height / rowHeight + 0.01f));
}