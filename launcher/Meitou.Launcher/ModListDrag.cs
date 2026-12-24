using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Meitou.Launcher;

/// <summary>
/// Moves selected mod rows reliably in the vertical mod list: dragging shows a crisp drop insertion line and auto-scrolls smoothly near the
/// top and bottom edges, committing the reorder once on drop so rows never jitter or flicker. Also handles Move to top/bottom, Move by N, and
/// Alt+arrows.
/// </summary>
sealed class ModListDrag
{
    #region Constants and state

    /// <summary>
    /// Pixels from the top or bottom edge of the list where drag auto-scrolling begins.
    /// </summary>
    const double AutoScrollZone = 52;

    /// <summary>
    /// Minimum auto-scroll speed (pixels per second) at the edge of the scroll zone.
    /// </summary>
    const double MinScrollSpeed = 140;

    /// <summary>
    /// Maximum auto-scroll speed (pixels per second) at or beyond the list border.
    /// </summary>
    const double MaxScrollSpeed = 1050;

    /// <summary>
    /// Pointer movement in pixels before a row body press promotes into a drag.
    /// </summary>
    const double DragThreshold = 6;

    /// <summary>
    /// The list box being reordered.
    /// </summary>
    readonly ListBox _list;

    /// <summary>
    /// Live load-order collection backing <see cref="_list"/>.
    /// </summary>
    readonly ObservableCollection<ModRow> _mods;

    /// <summary>
    /// Overlay canvas over <see cref="_list"/> that holds the brass drop insertion line.
    /// </summary>
    readonly Canvas _overlay;

    /// <summary>
    /// Runs a batch reorder action with change-tracking suspended, then commits once.
    /// </summary>
    readonly Action<Action> _runBatch;

    /// <summary>
    /// Visual drop line drawn across the list during an active drag.
    /// </summary>
    readonly Border _dropLine;

    /// <summary>
    /// Cached scroll viewer inside <see cref="_list"/>.
    /// </summary>
    ScrollViewer? _viewer;

    /// <summary>
    /// Candidate row awaiting <see cref="DragThreshold"/> movement before beginning a drag.
    /// </summary>
    ModRow? _pendingRow;

    /// <summary>
    /// Pointer position in <see cref="_list"/> when <see cref="_pendingRow"/> was pressed.
    /// </summary>
    Point _pendingOrigin;

    /// <summary>
    /// Selected rows actively being dragged (in list order); empty when no drag is active.
    /// </summary>
    List<ModRow> _draggedRows = [];

    /// <summary>
    /// Primary selected row at drag start.
    /// </summary>
    ModRow? _primaryDragged;

    /// <summary>
    /// Last pointer Y coordinate relative to <see cref="_list"/> during an active drag.
    /// </summary>
    double _pointerY;

    /// <summary>
    /// Index in <see cref="_mods"/> before which the dragged rows will be inserted on drop (<c>0.._mods.Count</c>), or -1 when none.
    /// </summary>
    int _dropIndex = -1;

    /// <summary>
    /// Whether the auto-scroll animation frame loop is running.
    /// </summary>
    bool _scrolling;

    /// <summary>
    /// Timestamp of the previous animation frame.
    /// </summary>
    TimeSpan? _lastFrame;

    #endregion

    #region Lifecycle

    /// <summary>
    /// Creates a drag controller for <paramref name="list"/> and <paramref name="mods"/> using <paramref name="overlay"/> for the drop bar.
    /// </summary>
    public ModListDrag(ListBox list, ObservableCollection<ModRow> mods, Canvas overlay, Action<Action> runBatch)
    {
        _list = list;
        _mods = mods;
        _overlay = overlay;
        _runBatch = runBatch;
        _dropLine = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(Color.Parse("#d6b26e")),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, Color = Color.Parse("#b3c4a062") }),
            IsVisible = false,
            IsHitTestVisible = false,
        };
        _overlay.Children.Add(_dropLine);
    }

    /// <summary>
    /// True while a drag is actively moving rows.
    /// </summary>
    public bool IsDragging => _draggedRows.Count > 0;

    #endregion

    #region Dragging

    /// <summary>
    /// Immediate drag start from a row's <c>≡</c> drag handle.
    /// </summary>
    public void PressHandle(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: ModRow row } || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed)
            return;

        BeginDrag(row, e);
        e.Handled = true;
    }

    /// <summary>
    /// Potential drag start from pressing anywhere on a row (outside checkboxes and buttons); activates after moving <see cref="DragThreshold"/>.
    /// </summary>
    public void PressRow(object? sender, PointerPressedEventArgs e)
    {
        if (IsDragging || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Shift) return;
        if (IsInteractiveSource(e.Source as Visual)) return;
        if (FindRow(e.Source as Visual) is not { } row) return;

        _pendingRow = row;
        _pendingOrigin = e.GetPosition(_list);
    }

    /// <summary>
    /// Updates the pending drag threshold or moves the active drop indicator and drives edge auto-scrolling.
    /// </summary>
    public void Moved(object? sender, PointerEventArgs e)
    {
        if (!IsDragging)
        {
            if (_pendingRow is null) return;
            if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed)
            {
                _pendingRow = null;
                return;
            }

            var pos = e.GetPosition(_list);
            if (Math.Abs(pos.Y - _pendingOrigin.Y) < DragThreshold) return;

            var row = _pendingRow;
            _pendingRow = null;
            BeginDrag(row, e);
        }

        _pointerY = e.GetPosition(_list).Y;
        UpdateDropIndicator();
        EnsureAutoScroll();
    }

    /// <summary>
    /// Commits the pending drop at the current indicator position and ends the drag.
    /// </summary>
    public void Released(object? sender, PointerReleasedEventArgs e)
    {
        _pendingRow = null;
        if (!IsDragging) return;

        int target = _dropIndex;
        var rows = _draggedRows;
        var primary = _primaryDragged;
        e.Pointer.Capture(null);
        End();

        if (target >= 0) InsertRowsAt(rows, primary, target);
    }

    /// <summary>
    /// Cancels an active or pending drag without altering the list.
    /// </summary>
    public void End()
    {
        _pendingRow = null;
        if (!IsDragging) return;

        MarkDragged(false);
        _draggedRows = [];
        _primaryDragged = null;
        _dropIndex = -1;
        _dropLine.IsVisible = false;
        _scrolling = false;
    }

    /// <summary>
    /// Starts dragging the selection containing <paramref name="row"/>.
    /// </summary>
    void BeginDrag(ModRow row, PointerEventArgs e)
    {
        if (_list.SelectedItems?.Contains(row) != true)
        {
            _list.SelectedItems?.Clear();
            _list.SelectedItem = row;
        }

        _draggedRows = SelectedInOrder();
        if (_draggedRows.Count == 0) _draggedRows = [row];
        _primaryDragged = row;
        _pointerY = e.GetPosition(_list).Y;
        e.Pointer.Capture(_list);
        MarkDragged(true);
        UpdateDropIndicator();
        EnsureAutoScroll();
    }

    /// <summary>
    /// Computes the drop slot from realized visible rows' midpoints and positions the brass drop line.
    /// </summary>
    void UpdateDropIndicator()
    {
        var visible = RealizedShownRows();
        if (visible.Count == 0)
        {
            _dropIndex = -1;
            _dropLine.IsVisible = false;
            return;
        }

        int insertIndex = visible[^1].Index + 1;
        double lineY = visible[^1].Bottom;

        foreach (var item in visible)
        {
            double mid = (item.Top + item.Bottom) * 0.5;
            if (_pointerY < mid)
            {
                insertIndex = item.Index;
                lineY = item.Top;
                break;
            }
        }

        _dropIndex = insertIndex;
        double width = Math.Max(40, _list.Bounds.Width - 28);
        _dropLine.Width = width;
        Canvas.SetLeft(_dropLine, 10);
        Canvas.SetTop(_dropLine, Math.Clamp(lineY - 1.5, 1, Math.Max(1, _list.Bounds.Height - 4)));
        _dropLine.IsVisible = true;
    }

    /// <summary>
    /// Starts the frame-based edge auto-scroll loop when the pointer is inside the top or bottom scroll zone.
    /// </summary>
    void EnsureAutoScroll()
    {
        if (_scrolling || !IsDragging) return;
        if (AutoScrollVelocity() == 0) return;

        _scrolling = true;
        _lastFrame = null;
        RequestFrame();
    }

    /// <summary>
    /// Requests the next animation frame from the host window.
    /// </summary>
    void RequestFrame()
    {
        if (TopLevel.GetTopLevel(_list) is { } top) top.RequestAnimationFrame(AutoScrollFrame);
        else _scrolling = false;
    }

    /// <summary>
    /// Scrolls smoothly toward the dragged edge and updates the drop indicator live.
    /// </summary>
    void AutoScrollFrame(TimeSpan now)
    {
        if (!IsDragging)
        {
            _scrolling = false;
            return;
        }

        double velocity = AutoScrollVelocity();
        if (velocity == 0)
        {
            _scrolling = false;
            return;
        }

        _viewer ??= _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_viewer is null)
        {
            _scrolling = false;
            return;
        }

        double seconds = _lastFrame is { } last ? Math.Min(0.05, (now - last).TotalSeconds) : 1 / 60.0;
        _lastFrame = now;
        double max = Math.Max(0, _viewer.Extent.Height - _viewer.Viewport.Height);
        double next = Math.Clamp(_viewer.Offset.Y + velocity * seconds, 0, max);
        if (Math.Abs(next - _viewer.Offset.Y) > 0.05)
        {
            _viewer.Offset = _viewer.Offset.WithY(next);
            _list.UpdateLayout();
        }

        UpdateDropIndicator();
        RequestFrame();
    }

    /// <summary>
    /// Signed scroll speed in pixels per second based on how close or past the top/bottom edge <see cref="_pointerY"/> sits.
    /// </summary>
    double AutoScrollVelocity()
    {
        double height = _list.Bounds.Height;
        if (height <= 0) return 0;

        if (_pointerY < AutoScrollZone)
        {
            double t = Math.Clamp((AutoScrollZone - _pointerY) / AutoScrollZone, 0, 1.5);
            return -(MinScrollSpeed + (MaxScrollSpeed - MinScrollSpeed) * Math.Min(1, t));
        }

        double fromBottom = height - _pointerY;
        if (fromBottom < AutoScrollZone)
        {
            double t = Math.Clamp((AutoScrollZone - fromBottom) / AutoScrollZone, 0, 1.5);
            return MinScrollSpeed + (MaxScrollSpeed - MinScrollSpeed) * Math.Min(1, t);
        }

        return 0;
    }

    /// <summary>
    /// Currently realized visible rows with their vertical spans in <see cref="_list"/> coordinates, ordered top to bottom.
    /// </summary>
    List<(int Index, double Top, double Bottom)> RealizedShownRows()
    {
        var result = new List<(int, double, double)>();
        for (int i = 0; i < _mods.Count; i++)
        {
            if (!_mods[i].IsShown) continue;
            if (_list.ContainerFromIndex(i) is not Control item) continue;
            if (item.TranslatePoint(new Point(0, 0), _list) is not { } top) continue;
            if (item.Bounds.Height <= 0) continue;

            result.Add((i, top.Y, top.Y + item.Bounds.Height));
        }

        result.Sort((a, b) => a.Item2.CompareTo(b.Item2));
        return result;
    }

    /// <summary>
    /// Reorders <see cref="_mods"/> in one batch so <paramref name="rows"/> sit contiguously at <paramref name="insertBefore"/>.
    /// </summary>
    void InsertRowsAt(List<ModRow> rows, ModRow? primary, int insertBefore)
    {
        if (rows.Count == 0) return;

        var movedSet = rows.ToHashSet();
        var reordered = new List<ModRow>(_mods.Count);
        int clamped = Math.Clamp(insertBefore, 0, _mods.Count);

        for (int i = 0; i < clamped; i++)
        {
            if (!movedSet.Contains(_mods[i])) reordered.Add(_mods[i]);
        }

        reordered.AddRange(rows);

        for (int i = clamped; i < _mods.Count; i++)
        {
            if (!movedSet.Contains(_mods[i])) reordered.Add(_mods[i]);
        }

        if (reordered.SequenceEqual(_mods)) return;

        ApplyReordered(reordered, rows, primary, scrollTarget: null);
    }

    /// <summary>
    /// Sets or clears the <c>dragging</c> style class on all dragged row containers.
    /// </summary>
    void MarkDragged(bool on)
    {
        foreach (var row in _draggedRows)
        {
            if (_list.ContainerFromItem(row) is { } item) item.Classes.Set("dragging", on);
        }
    }

    /// <summary>
    /// Whether <paramref name="source"/> is inside an interactive child control (checkbox, button, scrollbar) that should not start a row drag.
    /// </summary>
    static bool IsInteractiveSource(Visual? source)
    {
        for (var v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is CheckBox or Button or ScrollBar) return true;
            if (v is ListBoxItem) return false;
        }

        return false;
    }

    /// <summary>
    /// Finds the <see cref="ModRow"/> belonging to the <see cref="ListBoxItem"/> under <paramref name="source"/>.
    /// </summary>
    static ModRow? FindRow(Visual? source)
    {
        for (var v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is ListBoxItem { DataContext: ModRow row }) return row;
        }

        return null;
    }

    #endregion

    #region Button and keyboard moves

    /// <summary>
    /// Moves the selected rows <paramref name="steps"/> shown rows (negative is up), skipping hidden rows.
    /// </summary>
    public bool MoveSelectionByShown(int steps)
    {
        var rows = SelectedInOrder();
        if (rows.Count == 0 || steps == 0) return false;

        int from = _mods.IndexOf(Leading(rows, steps));
        if (ShownRowAway(from, steps) is not { } to) return false;

        return MoveSelection(to - from);
    }

    /// <summary>
    /// Moves the selected rows to the very top of the shown list (or to the bottom of enabled mods when moving enabled rows down, else bottom of
    /// the shown list).
    /// </summary>
    public bool MoveSelectionToEdge(bool toTop)
    {
        var rows = SelectedInOrder();
        if (rows.Count == 0) return false;

        int target;
        if (toTop)
        {
            int firstShown = FirstShownIndex();
            if (firstShown < 0) return false;
            target = firstShown;
        }
        else
        {
            bool allEnabled = rows.All(r => r.Enabled);
            int lastEnabled = allEnabled ? LastShownEnabledIndex() : -1;
            int lastShown = LastShownIndex();
            int edge = lastEnabled >= 0 ? lastEnabled : lastShown;
            if (edge < 0) return false;
            target = edge + 1;
        }

        var primary = _list.SelectedItem as ModRow ?? rows[0];
        var movedSet = rows.ToHashSet();
        var reordered = new List<ModRow>(_mods.Count);
        int clamped = Math.Clamp(target, 0, _mods.Count);

        for (int i = 0; i < clamped; i++)
        {
            if (!movedSet.Contains(_mods[i])) reordered.Add(_mods[i]);
        }

        reordered.AddRange(rows);

        for (int i = clamped; i < _mods.Count; i++)
        {
            if (!movedSet.Contains(_mods[i])) reordered.Add(_mods[i]);
        }

        if (reordered.SequenceEqual(_mods)) return false;

        ApplyReordered(reordered, rows, primary, scrollTarget: toTop ? rows[0] : rows[^1]);
        return true;
    }

    /// <summary>
    /// Moves every selected row <paramref name="delta"/> places (negative is up), keeping the gaps between them and stopping at the ends.
    /// </summary>
    public bool MoveSelection(int delta)
    {
        var rows = SelectedInOrder();
        if (rows.Count == 0) return false;

        delta = Math.Clamp(delta, -_mods.IndexOf(rows[0]), _mods.Count - 1 - _mods.IndexOf(rows[^1]));
        if (delta == 0) return false;

        var primary = _list.SelectedItem as ModRow;
        _runBatch(() =>
        {
            Shift(rows, delta);
            Reselect(rows, primary);
        });

        _list.UpdateLayout();
        _list.ScrollIntoView(Leading(rows, delta));
        return true;
    }

    /// <summary>
    /// Replaces <see cref="_mods"/> in one suspended batch, reselects <paramref name="selected"/> and optionally scrolls to
    /// <paramref name="scrollTarget"/>.
    /// </summary>
    void ApplyReordered(List<ModRow> reordered, List<ModRow> selected, ModRow? primary, ModRow? scrollTarget)
    {
        _runBatch(() =>
        {
            _mods.Clear();
            foreach (var row in reordered) _mods.Add(row);
            Reselect(selected, primary);
        });

        if (scrollTarget is not null)
        {
            _list.UpdateLayout();
            _list.ScrollIntoView(scrollTarget);
        }
    }

    /// <summary>
    /// The row of <paramref name="rows"/> (in list order) leading a move in direction <paramref name="delta"/>.
    /// </summary>
    static ModRow Leading(List<ModRow> rows, int delta) => delta < 0 ? rows[0] : rows[^1];

    /// <summary>
    /// Index of the first shown row in <see cref="_mods"/>, or -1.
    /// </summary>
    int FirstShownIndex()
    {
        for (int i = 0; i < _mods.Count; i++)
            if (_mods[i].IsShown) return i;
        return -1;
    }

    /// <summary>
    /// Index of the last shown row in <see cref="_mods"/>, or -1.
    /// </summary>
    int LastShownIndex()
    {
        for (int i = _mods.Count - 1; i >= 0; i--)
            if (_mods[i].IsShown) return i;
        return -1;
    }

    /// <summary>
    /// Index of the last shown enabled row in <see cref="_mods"/>, or -1.
    /// </summary>
    int LastShownEnabledIndex()
    {
        for (int i = _mods.Count - 1; i >= 0; i--)
            if (_mods[i].IsShown && _mods[i].Enabled) return i;
        return -1;
    }

    /// <summary>
    /// Index of the shown row <paramref name="steps"/> shown rows from <paramref name="from"/>; null when none.
    /// </summary>
    int? ShownRowAway(int from, int steps)
    {
        int direction = Math.Sign(steps);
        int left = Math.Abs(steps);
        int? reached = null;

        for (int i = from + direction; i >= 0 && i < _mods.Count && left > 0; i += direction)
        {
            if (!_mods[i].IsShown) continue;

            reached = i;
            left--;
        }

        return reached;
    }

    /// <summary>
    /// Selected rows in load order.
    /// </summary>
    List<ModRow> SelectedInOrder() =>
        [.. _mods.Where(m => _list.SelectedItems?.Contains(m) == true)];

    /// <summary>
    /// Moves each row <paramref name="delta"/> places without crossing another selected row.
    /// </summary>
    void Shift(List<ModRow> rows, int delta)
    {
        IEnumerable<ModRow> order = delta < 0 ? rows : Enumerable.Reverse(rows);
        foreach (var row in order)
        {
            int i = _mods.IndexOf(row);
            _mods.Move(i, i + delta);
        }
    }

    /// <summary>
    /// Restores multi-selection after a reorder.
    /// </summary>
    void Reselect(List<ModRow> rows, ModRow? primary)
    {
        _list.SelectedItems?.Clear();
        _list.SelectedItem = primary ?? rows.FirstOrDefault();
        foreach (var row in rows)
        {
            if (row != _list.SelectedItem) _list.SelectedItems?.Add(row);
        }
    }

    #endregion
}
