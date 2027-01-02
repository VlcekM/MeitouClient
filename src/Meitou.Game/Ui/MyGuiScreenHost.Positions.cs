using System.Numerics;
using Meitou.Game.Host;

namespace Meitou.Game.Ui;

public sealed partial class MyGuiScreenHost
{
    /// <summary>Local preferences shared by the two HUDs.</summary>
    internal UserConfig? Preferences { get; set; }

    /// <summary>Manual positions by screen. Temporary pin slots keep their own offsets.</summary>
    readonly Dictionary<string, float[]> _positions = [];

    /// <summary>A click without movement must not replace automatic placement.</summary>
    bool _moved;

    /// <summary>Switch persistence without losing positions for the current session.</summary>
    internal void Remember(UserConfig config, bool enabled, bool persist)
    {
        if (config.WindowPositions is { } saved && saved != _positions)
            foreach (var entry in saved) _positions.TryAdd(entry.Key, entry.Value);
        config.RememberWindows = enabled;
        config.PersistWindows = persist;
        config.WindowPositions = persist ? _positions : null;
        foreach (var screen in _screens.Values) screen.RestorePosition = true;
    }

    /// <summary>Forget placements, including those for closed screens, without unpinning anything.</summary>
    internal void ResetPositions()
    {
        _positions.Clear();
        Preferences?.WindowPositions?.Clear();
        foreach (string id in _screens.Keys)
            if (InventoryWindows.ItemScreens.Contains(InventoryWindows.ScreenKind(id)))
                SetOffset(id, Vector2.Zero);
    }

    /// <summary>Remember only manual moves, after the drag ends. Use available travel so right and bottom edges stay anchored.</summary>
    void SavePosition(string id)
    {
        if (Preferences is not { RememberWindows: true } config || !InventoryWindows.ItemScreens.Contains(id)) return;
        var s = _screens[id];
        var travel = Vector2.Max(Vector2.One, s.Viewport - s.PlacedSize);
        var at = Vector2.Clamp((Origin(s, s.Viewport, s.PlacedSize) + s.Offset) / travel, Vector2.Zero, Vector2.One);
        _positions[id] = [at.X, at.Y];
        if (!config.PersistWindows) return;
        (config.WindowPositions ??= [])[id] = _positions[id];
    }

    /// <summary>Restore relative to the current geometry after a window or viewport changes size.</summary>
    void RestorePosition(string id, Screen screen, Vector2 origin, Vector2 travel)
    {
        if (Preferences is not { RememberWindows: true } config || !InventoryWindows.ItemScreens.Contains(id)) return;
        // Pin slots are recycled. While grouped, the inventory layout owns the whole row to avoid stacking copies.
        if (InventoryWindows.IsCharacterWindow(id) && _open.Any(InventoryWindows.IsPinnedInventory)) return;
        var position = _positions.GetValueOrDefault(id) ?? config.WindowPositions?.GetValueOrDefault(id);
        if (position is not [var x, var y] || !float.IsFinite(x) || !float.IsFinite(y)) return;
        screen.Offset = Vector2.Clamp(new(x, y), Vector2.Zero, Vector2.One) * travel - origin;
        screen.Dragged = true;
    }
}
