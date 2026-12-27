namespace Meitou.Data.Ui;

/// <summary>
/// The comparison of two bindings, so a host can reuse its last arrangement.
/// </summary>
public sealed partial class UiBindings
{
    /// <summary>
    /// Whether <paramref name="other"/> binds the same data, so that <see cref="MyGuiPresentation.Arrange"/> makes the same controls from it (a host
    /// reuses the last arrangement then). Every member counts; a member added to the bindings must be compared here too. <see cref="TextHeight"/> and
    /// <see cref="TextWidths"/> are compared by identity.
    /// </summary>
    public bool ContentEquals(UiBindings other) =>
        TemplateScale == other.TemplateScale && FitWindowToViewport == other.FitWindowToViewport && WindowPosition == other.WindowPosition
        && WindowTop == other.WindowTop && ShownTabNumbers == other.ShownTabNumbers
        && TextHeight == other.TextHeight && TextWidths == other.TextWidths && Same(OpenCombos, other.OpenCombos)
        && Same(Text, other.Text) && Same(Actions, other.Actions) && Hidden.SetEquals(other.Hidden) && Disabled.SetEquals(other.Disabled)
        && HiddenWidgets.SetEquals(other.HiddenWidgets) && Same(Positions, other.Positions) && Same(MadeSizes, other.MadeSizes)
        && Same(RelativePositions, other.RelativePositions) && Same(LocalPositions, other.LocalPositions)
        && Same(SelectedTabs, other.SelectedTabs) && Same(Progress, other.Progress) && Same(States, other.States)
        && Same(SelectedItems, other.SelectedItems) && Same(ScrollOffsets, other.ScrollOffsets) && Same(Sorts, other.Sorts)
        && Same(Canvas, other.Canvas)
        && NativeScroll.SetEquals(other.NativeScroll)
        && Same(TabCaptions, other.TabCaptions, (a, b) => a.SequenceEqual(b))
        && Same(Columns, other.Columns, (a, b) => a.SequenceEqual(b))
        && Same(Properties, other.Properties, (a, b) => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v == p.Value))
        && Same(Lists, other.Lists, (a, b) => a.Count == b.Count && a.Zip(b).All(p => SameItem(p.First, p.Second)));

    /// <summary>
    /// Whether two list rows have the same id, caption, cells and sort keys.
    /// </summary>
    static bool SameItem(UiListItem a, UiListItem b) => a.Id == b.Id && a.Caption == b.Caption
        && (a.Cells == b.Cells || a.Cells is not null && b.Cells is not null && a.Cells.SequenceEqual(b.Cells))
        && (a.SortKeys == b.SortKeys || a.SortKeys is not null && b.SortKeys is not null && a.SortKeys.SequenceEqual(b.SortKeys));

    /// <summary>
    /// Whether two maps hold the same keys with equal values.
    /// </summary>
    static bool Same<TKey, TValue>(Dictionary<TKey, TValue> a, Dictionary<TKey, TValue> b) where TKey : notnull =>
        Same(a, b, EqualityComparer<TValue>.Default.Equals);

    /// <summary>
    /// Whether two maps hold the same keys with values <paramref name="equal"/> says are the same.
    /// </summary>
    static bool Same<TKey, TValue>(Dictionary<TKey, TValue> a, Dictionary<TKey, TValue> b, Func<TValue, TValue, bool> equal) where TKey : notnull
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
            if (!b.TryGetValue(key, out var theirs) || !equal(value, theirs)) return false;

        return true;
    }
}
