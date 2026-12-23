using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Meitou.Launcher;

/// <summary>
/// Moves the selected mod rows together: dragging a row's handle moves them live under the pointer, the move buttons and Alt+Up / Alt+Down
/// by shown rows. The list holds the pointer capture, so rows can be re-created underneath without ending the drag.
/// </summary>
sealed class ModListDrag(ListBox list, ObservableCollection<ModRow> mods)
{
    #region Dragging

    /// <summary>
    /// The row whose handle is held, null between drags; the other selected rows move with it.
    /// </summary>
    ModRow? _dragged;

    /// <summary>
    /// A press on a row's handle starts dragging the selection, with the list holding the pointer. A handle outside the selection
    /// selects its row alone first.
    /// </summary>
    public void Press(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: ModRow row } || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed)
            return;

        if (list.SelectedItems?.Contains(row) != true) list.SelectedItem = row;
        _dragged = row;
        e.Pointer.Capture(list);
        MarkDragged(true);
        e.Handled = true;
    }

    /// <summary>
    /// Moves the selection so the held row sits on the row under the pointer.
    /// </summary>
    public void Moved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null) return;

        int from = mods.IndexOf(_dragged);
        double y = e.GetPosition(list).Y;
        if (RowAt(y) is not { } target || target.Index == from) return;

        int to = Destination(from, target, y);
        if (to == from) return;

        MarkDragged(false);
        MoveSelection(to - from);
        list.UpdateLayout(); // the next hit test needs the rows where they are now
        MarkDragged(true);
    }

    /// <summary>
    /// Releasing the button ends the drag and frees the pointer.
    /// </summary>
    public void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is null) return;

        e.Pointer.Capture(null);
        End();
    }

    /// <summary>
    /// Ends the drag, if one runs: the rows lose their dragging look.
    /// </summary>
    public void End()
    {
        if (_dragged is null) return;

        MarkDragged(false);
        _dragged = null;
    }

    /// <summary>
    /// The index and vertical span in the list of the row whose container spans <paramref name="y"/>, null over none.
    /// </summary>
    (int Index, double Top, double Bottom)? RowAt(double y)
    {
        for (int i = 0; i < mods.Count; i++)
        {
            if (!mods[i].IsShown) continue;
            if (list.ContainerFromIndex(i) is not Control item || item.TranslatePoint(new Point(0, 0), list) is not { } top)
                continue;

            double bottom = top.Y + item.Bounds.Height;
            if (y >= top.Y && y < bottom) return (i, top.Y, bottom);
        }
        return null;
    }

    /// <summary>
    /// The index to move the held row to when the pointer at <paramref name="y"/> is over <paramref name="target"/>: stops one row short
    /// if swapping with a taller row would leave the held row no longer under the pointer (which would flip it right back on the next move).
    /// </summary>
    int Destination(int from, (int Index, double Top, double Bottom) target, double y)
    {
        if (list.ContainerFromIndex(from) is not Control held) return target.Index;

        double height = held.Bounds.Height;
        if (target.Index < from && y >= target.Top + height) return target.Index + 1;
        if (target.Index > from && y < target.Bottom - height) return target.Index - 1;

        return target.Index;
    }

    /// <summary>
    /// Sets or clears the selected rows' <c>dragging</c> class.
    /// </summary>
    void MarkDragged(bool on)
    {
        foreach (var row in SelectedInOrder())
        {
            if (list.ContainerFromItem(row) is { } item) item.Classes.Set("dragging", on);
        }
    }

    #endregion

    #region Moving the selection

    /// <summary>
    /// Moves every selected row <paramref name="delta"/> places (negative is up), keeping the gaps between them; the move stops at the
    /// list's ends. The rows stay selected; outside a drag, the list scrolls to keep the row leading the move in view. Returns whether
    /// anything moved.
    /// </summary>
    public bool MoveSelection(int delta)
    {
        var rows = SelectedInOrder();
        if (rows.Count == 0) return false;

        delta = Math.Clamp(delta, -mods.IndexOf(rows[0]), mods.Count - 1 - mods.IndexOf(rows[^1]));
        if (delta == 0) return false;

        var primary = list.SelectedItem;
        Shift(rows, delta);
        Reselect(rows, primary);

        if (_dragged is null)
        {
            // Layout before scrolling: ObservableCollection.Move leaves a hole in VirtualizingStackPanel until layout runs,
            // and ScrollIntoView on an unrealized index estimates its Y and jumps the scroll offset.
            list.UpdateLayout();
            list.ScrollIntoView(Leading(rows, delta));
        }

        return true;
    }

    /// <summary>
    /// Moves the selected rows <paramref name="steps"/> shown rows (negative is up), as the move buttons and Alt+Up / Alt+Down do: rows the
    /// filters hide are not counted, and the row leading the move lands just past the shown row it reaches, or the last one that way when
    /// fewer are left. Returns whether anything moved.
    /// </summary>
    public bool MoveSelectionByShown(int steps)
    {
        var rows = SelectedInOrder();
        if (rows.Count == 0 || steps == 0) return false;

        int from = mods.IndexOf(Leading(rows, steps));
        if (ShownRowAway(from, steps) is not { } to) return false;

        return MoveSelection(to - from);
    }

    /// <summary>
    /// The row of <paramref name="rows"/> (in list order) that leads a move in the direction of <paramref name="delta"/>: the first going up,
    /// the last going down.
    /// </summary>
    static ModRow Leading(List<ModRow> rows, int delta) => delta < 0 ? rows[0] : rows[^1];

    /// <summary>
    /// The index of the shown row <paramref name="steps"/> shown rows from index <paramref name="from"/> (negative is up), or of the farthest
    /// shown row that way when fewer are there; null when there is none.
    /// </summary>
    int? ShownRowAway(int from, int steps)
    {
        int direction = Math.Sign(steps);
        int left = Math.Abs(steps);
        int? reached = null;

        for (int i = from + direction; i >= 0 && i < mods.Count && left > 0; i += direction)
        {
            if (!mods[i].IsShown) continue;

            reached = i;
            left--;
        }
        return reached;
    }

    /// <summary>
    /// The selected rows in list order.
    /// </summary>
    List<ModRow> SelectedInOrder() =>
        [.. mods.Where(m => list.SelectedItems?.Contains(m) == true)];

    /// <summary>
    /// Moves each row <paramref name="delta"/> places; the leading row moves first, so no row passes another.
    /// </summary>
    void Shift(List<ModRow> rows, int delta)
    {
        IEnumerable<ModRow> order = delta < 0 ? rows : Enumerable.Reverse(rows);
        foreach (var row in order)
        {
            int i = mods.IndexOf(row);
            mods.Move(i, i + delta);
        }
    }

    /// <summary>
    /// Selects <paramref name="rows"/> again after a move dropped them, with <paramref name="primary"/> as the selected item.
    /// </summary>
    void Reselect(List<ModRow> rows, object? primary)
    {
        list.SelectedItem = primary;
        foreach (var row in rows)
        {
            if (row != primary) list.SelectedItems?.Add(row);
        }
    }

    #endregion
}
