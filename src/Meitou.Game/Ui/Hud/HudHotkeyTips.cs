using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Formats native Meitou HUD hover tooltips with the live keybindings of an <see cref="InputAction"/>.
/// The one way the native HUD appends hotkeys to hover tooltips; skips lookup and allocation unless the pointer hovers the control.
/// </summary>
internal static class HudHotkeyTips
{
    /// <summary>
    /// Returns <paramref name="label"/> with the current keybindings for <paramref name="action"/> formatted as a distinct right-aligned
    /// accent-coloured shortcut column, or <c>null</c> when the pointer is not hovering <paramref name="rect"/> (so unhovered controls allocate
    /// nothing). When <paramref name="action"/> has no bindings, returns <paramref name="label"/> styled as a title (or <c>null</c> when
    /// <paramref name="onlyWhenBound"/> is true).
    /// </summary>
    public static string? For(KitCanvas canvas, UiRect rect, PlayerInterface player, string label, InputAction action, bool onlyWhenBound = false)
    {
        if (!canvas.Input.Hovers(rect)) return null;
        return Format(player.Session.Bindings, label, action, onlyWhenBound);
    }

    /// <summary>
    /// Formats <paramref name="label"/> with the current keybindings for <paramref name="action"/> from <paramref name="bindings"/>:
    /// control name in the title tone on the left, separated by a tab from the bracketed shortcut in the brass accent tone.
    /// </summary>
    internal static string? Format(InputBindings bindings, string label, InputAction action, bool onlyWhenBound = false)
    {
        string keys = bindings.Format(action);
        if (keys.Length == 0) return onlyWhenBound ? null : TooltipRuntime.TitleTag + label;
        return string.Concat(TooltipRuntime.TitleTag, label, "\t", TooltipRuntime.CyanTag, "[", keys, "]");
    }
}
