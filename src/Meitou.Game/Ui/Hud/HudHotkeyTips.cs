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
    /// Returns <paramref name="label"/> with the current keybindings for <paramref name="action"/> formatted as a distinct right-aligned
    /// accent-coloured shortcut column, or <c>null</c> when the pointer is not hovering <paramref name="rect"/> (so unhovered controls allocate
    /// nothing). When <paramref name="action"/> has no bindings, returns <paramref name="label"/> styled as a title (or <c>null</c> when
    /// <paramref name="onlyWhenBound"/> is true). With <paramref name="hudWidget"/>, the original HUD widget's tooltip text (what the control
    /// does, <see cref="TooltipRuntime.HudTip"/>) follows under the title, translated by the game's catalog, and Meitou's line for it
    /// (<see cref="TooltipRuntime.HudTipLine"/>) after that.
    /// </summary>
    public static string? For(KitCanvas canvas, UiRect rect, PlayerInterface player, string label, InputAction action, bool onlyWhenBound = false,
        string? hudWidget = null)
    {
        if (!canvas.Input.Hovers(rect)) return null;

        string? tip = Format(player.Session.Bindings, label, action, onlyWhenBound);
        if (tip is null || hudWidget is null || TooltipRuntime.HudTip(hudWidget) is not { } text) return tip;

        // Every row carries the body tone: the native tooltip splits rows at line breaks (the Sneak text has one).
        string body = Loc.Tr(text).Replace("\n", "\n" + TooltipRuntime.MainTag, StringComparison.Ordinal);
        return TooltipRuntime.HudTipLine(hudWidget) is { } line
            ? string.Concat(tip, "\n", TooltipRuntime.MainTag, body, "\n", TooltipRuntime.MainTag, Loc.Tr(line))
            : string.Concat(tip, "\n", TooltipRuntime.MainTag, body);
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
