using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Formats native Meitou HUD hover tooltips with the live keybindings of an <see cref="InputAction"/>.
/// The one way the native HUD appends hotkeys to hover tooltips; skips lookup and allocation unless the pointer hovers the control.
/// </summary>
internal static class HudHotkeyTips
{
    /// <summary>
    /// Returns <paramref name="label"/> with the current keybindings for <paramref name="action"/> appended via <c>Loc.Tr("{1} ({2})", ...)</c>,
    /// or <c>null</c> when the pointer is not hovering <paramref name="rect"/> (so unhovered controls allocate nothing).
    /// When <paramref name="action"/> has no bindings, returns <paramref name="label"/> unchanged (or <c>null</c> when
    /// <paramref name="onlyWhenBound"/> is true).
    /// </summary>
    public static string? For(KitCanvas canvas, UiRect rect, PlayerInterface player, string label, InputAction action, bool onlyWhenBound = false)
    {
        if (!canvas.Input.Hovers(rect)) return null;
        return Format(player.Session.Bindings, label, action, onlyWhenBound);
    }

    /// <summary>
    /// Formats <paramref name="label"/> with the current keybindings for <paramref name="action"/> from <paramref name="bindings"/>.
    /// </summary>
    internal static string? Format(InputBindings bindings, string label, InputAction action, bool onlyWhenBound = false)
    {
        string keys = bindings.Format(action);
        if (keys.Length == 0) return onlyWhenBound ? null : label;
        return Loc.Tr("{1} ({2})", label, keys);
    }
}
