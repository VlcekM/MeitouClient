using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// The scrolling of the HUD's stats panel (<c>StatsText</c>, docs/game/ui-screens.md "Text panels"): a DatapanelGUI, whose ScrollView
/// (<c>Kenshi_ScrollViewEmpty</c>) shows its vertical bar, 20 pixels wide at 1080 lines at the right, once a line passes the bottom, and then
/// scrolls as MyGUI's ScrollView does (docs/formats/mygui.md "ScrollView"): the arrows 16 pixels, a click on the track a page, the wheel 50 pixels,
/// at the interface scale. The stats lines and the code mods' lines after them are one list.
/// </summary>
sealed class StatsTextScroll(PlayerInterface player)
{
    /// <summary>
    /// The panel's widget, and the key of its view and offset in <see cref="ScrollBars"/>.
    /// </summary>
    internal const string Panel = "StatsText";

    /// <summary>
    /// The prefix of the bar's parts' names and actions (<see cref="ScrollBars.HudScrollKey"/>).
    /// </summary>
    internal const string Prefix = "hud-stats";

    /// <summary>
    /// The view the panel's lines, <paramref name="content"/> pixels high together, lie in and the offset they are scrolled by: the panel itself
    /// and none while they fit, else the panel less its bar, which this adds. Null without the panel (a UI mod's layout).
    /// </summary>
    internal (UiRect View, float Scroll)? Arrange(List<UiControl> controls, float content)
    {
        if (controls.FirstOrDefault(c => c.Name == Panel) is not { } host)
        {
            Clear();
            return null;
        }

        var view = host.Bounds;
        float scroll = player.ScrollBars.DatapanelView(Panel, Prefix, controls, ref view, content, 16 * player.UiScale, host.Clip);
        return (view, scroll);
    }

    /// <summary>
    /// Forgets the panel's view and offset (its lines fit, or the HUD shows none).
    /// </summary>
    internal void Clear() => player.ScrollBars.ForgetView(Panel);

    /// <summary>
    /// The wheel over the panel while its bar shows: 50 pixels a step (up shows earlier lines); false elsewhere, and always while the lines fit.
    /// </summary>
    internal bool Wheel(Vector2 p, float steps) => player.ScrollBars.ViewWheel(Panel, p, steps, 50 * player.HudUiScale);
}
