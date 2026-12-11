using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The held-item latency trial: an item of the lead character's main grid is lifted with the pointer and dropped on a free cell of the same grid, through
/// the interface's own pointer path, then back by turns. The effect is the item drawn at its new cell.
/// </summary>
sealed class PlaceLatency(GameHost host, int wanted) : LatencyTrial(host, wanted)
{
    #region Plan

    /// <summary>
    /// The seconds the window gets to open before the trial is given up.
    /// </summary>
    const double OpenSeconds = 8;

    /// <summary>
    /// The item moved, where it lies, and the free cell it goes to.
    /// </summary>
    InventoryItemView? _item;

    /// <summary>
    /// The cell the item goes to, and the screen points of its middle and of the target's.
    /// </summary>
    (int X, int Y) _target;

    /// <summary>
    /// The screen points the pointer presses the item at and lets it go at.
    /// </summary>
    (Vector2 Press, Vector2 Release) _points;

    /// <summary>
    /// The character whose grid is used, and the stopwatch time the trial began.
    /// </summary>
    CharacterId _owner;

    /// <summary>
    /// When the trial began.
    /// </summary>
    long _beganAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// Whether the clock has been set to the moment the place command was given.
    /// </summary>
    bool _clockSet;

    /// <inheritdoc/>
    protected override bool Prepare()
    {
        var server = Host.Session.ServerSnapshot;
        if (_owner.IsNone && server.Characters.FirstOrDefault(c => c.Selected && c.ItemGrid is not null) is { } lead) _owner = lead.Id;
        if (_owner.IsNone || Host.Player.InventoryWindows.Held is not null || Host.Player.InventoryWindows.HeldSerial != 0) return Waited();

        Host.Player.FaithfulScreens.Open("inventory");
        Host.Player.ArrangeUi();
        var frame = Host.Player.FaithfulScreens.LastFrame.FirstOrDefault(f => f.Id == "inventory");
        if (frame is null || LatencyChecks.Find(server, _owner)?.ItemGrid is not { } grid) return Waited();

        return Plan(grid, frame.Controls) || Waited();
    }

    /// <summary>
    /// Not ready: false, and the trial fails when the window does not come in <see cref="OpenSeconds"/>.
    /// </summary>
    bool Waited()
    {
        if (Stopwatch.GetElapsedTime(_beganAt).TotalSeconds > OpenSeconds) Failure = "no inventory item and free cell to move (open the lead's inventory)";
        return false;
    }

    /// <summary>
    /// Picks the item and a free cell of the same size in <paramref name="grid"/> and the screen points of both from the window's
    /// <paramref name="controls"/>; false when there are none.
    /// </summary>
    bool Plan(InventoryView grid, IReadOnlyList<UiControl> controls)
    {
        var main = controls.LastOrDefault(c => c.Name == "main");
        if (main is null || grid.Width == 0 || grid.Height == 0) return false;

        var items = grid.Items.Where(i => i.Section == "main").ToList();
        foreach (var item in items.OrderBy(i => i.Width * i.Height))
        {
            if (FreeCell(items, item, grid) is not { } cell) continue;
            if (controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("InventoryItem") == item.Index.ToString()) is not { } shown) continue;

            (_item, _target) = (item, cell);
            float cw = main.Bounds.Width / grid.Width, ch = main.Bounds.Height / grid.Height;
            var grab = new Vector2(shown.Bounds.X + Math.Min(cw, shown.Bounds.Width) / 2, shown.Bounds.Y + Math.Min(ch, shown.Bounds.Height) / 2);
            var drop = new Vector2(main.Bounds.X + (cell.X + 0.5f) * cw, main.Bounds.Y + (cell.Y + 0.5f) * ch);
            _points = (grab, drop);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The first cell where <paramref name="item"/> would lie clear of every item of the grid, or null.
    /// </summary>
    static (int X, int Y)? FreeCell(List<InventoryItemView> items, InventoryItemView item, InventoryView grid)
    {
        for (int y = 0; y + item.Height <= grid.Height; y++)
        {
            for (int x = 0; x + item.Width <= grid.Width; x++)
            {
                bool clear = !items.Any(o => x < o.X + o.Width && o.X < x + item.Width && y < o.Y + o.Height && o.Y < y + item.Height);
                if (clear) return (x, y);
            }
        }

        return null;
    }

    #endregion

    #region Trial

    /// <inheritdoc/>
    protected override void Give(int index)
    {
        var steps = Host.DevConsoleHost.PointerSteps;
        var (press, release) = _points;
        foreach (var (kind, at) in new[] { ('m', press), ('i', press), ('d', press), ('m', release), ('i', release), ('u', release) })
            steps.Enqueue((kind, false, at));

        _clockSet = false;
        StartClock(Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Sets the clock to the moment the interface gave the place command (its held serial's time), once it has.
    /// </summary>
    void FollowClock()
    {
        var windows = Host.Player.InventoryWindows;
        if (_clockSet || windows.Held is not null || windows.HeldSerial == 0) return;

        _clockSet = true;
        StartClock(windows.HeldSentAt);
    }

    /// <inheritdoc/>
    protected override bool Shown()
    {
        FollowClock();
        if (!_clockSet) return false;

        return DrawnAt(_points.Release, Host.Player.ArrangeUi());
    }

    /// <summary>
    /// Whether an item (a grid's, or the interface's pending one) is drawn at <paramref name="point"/> in the windows or among the
    /// <paramref name="overlay"/> controls.
    /// </summary>
    bool DrawnAt(Vector2 point, IEnumerable<UiControl> overlay) => Host.Player.FaithfulScreens.LastFrame.SelectMany(f => f.Controls).Concat(overlay)
        .Any(c => (c.Properties.ContainsKey("InventoryItem") || c.Name == "placed-item") && c.Bounds.Contains(point.X, point.Y));

    /// <inheritdoc/>
    protected override bool Confirmed() =>
        _clockSet && LatencyChecks.Find(Host.Session.ServerSnapshot, _owner)?.ItemGrid is { } grid
        && grid.Items.Any(i => i.Section == "main" && i.Record == _item!.Record && i.X == _target.X && i.Y == _target.Y);

    #endregion
}
