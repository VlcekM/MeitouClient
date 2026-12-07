using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// The HUD squad tabs' danger pulse (docs/game/ui-screens.md "Squad bar", <c>FUN_140415410</c>): the tab of a squad not shown on the squad bar
/// shows its button's <c>Kenshi_SquadButtonCombatImage</c> while a member is in danger away from the camera (<see cref="PortraitBar.InDangerAway"/>).
/// </summary>
sealed class SquadTabAlerts(PlayerInterface player)
{
    /// <summary>
    /// The pulse's fade in (seconds, at 10 a second), hold and fade out (at 1 a second), on real time.
    /// </summary>
    const double FadeIn = 0.1, Hold = 0.5, FadeOut = 1;

    /// <summary>
    /// The tab button template's <c>Image</c> inset from each side of the 95 x 41 button, template pixels.
    /// </summary>
    const float ImageInset = 2;

    /// <summary>
    /// When each alerting squad's pulse started (<see cref="Stopwatch"/> ticks), by squad id; a squad leaves when its alert ends.
    /// </summary>
    readonly Dictionary<int, long> _starts = [];

    /// <summary>
    /// A tab pulses: the HUD is arranged every frame.
    /// </summary>
    internal bool Animating => _starts.Count > 0;

    /// <summary>
    /// Adds each alerting tab's image over its button (<c>SquadPanel@tabN</c>), its name over the image (MyGUI draws the layer's text after its
    /// images), and drops the alerts that ended.
    /// </summary>
    internal void AddTabImages(List<UiControl> controls)
    {
        var alerting = AlertingTabs();
        foreach (int squad in _starts.Keys.Where(id => !alerting.Any(a => a.Squad == id)).ToList()) _starts.Remove(squad);

        long now = Stopwatch.GetTimestamp();
        foreach (var (tab, squad) in alerting)
        {
            if (!_starts.TryGetValue(squad, out long start)) _starts[squad] = start = now;

            float alpha = PulseAlpha(Stopwatch.GetElapsedTime(start, now).TotalSeconds);
            int button = controls.FindIndex(c => c.Name == "SquadPanel@tab" + tab.ToString(CultureInfo.InvariantCulture));
            if (button < 0 || alpha <= 0) continue;

            controls.InsertRange(button + 1, [TabImage(controls[button], alpha), TabCaption(controls[button])]);
        }
    }

    /// <summary>
    /// The tabs that alert, with their squads: every tab but the shown one (the squad bar's page, <see cref="SquadPanel.BindSquadTabs"/>) whose squad
    /// has a member in danger.
    /// </summary>
    internal List<(int Tab, int Squad)> AlertingTabs()
    {
        var snapshot = player.Session.CurrentSnapshot;
        var tabs = player.SquadWindows.SquadTabSquads();
        if (tabs.Count < 2) return [];

        int shown = Math.Max(0, tabs.FindIndex(s => s.Id == snapshot.ActiveSquad));
        var camera = player.Session.Camera.Current;
        var byId = snapshot.Characters.Where(c => c.IsPlayer).ToDictionary(c => c.Id);
        var alerting = new List<(int Tab, int Squad)>();
        for (int i = 0; i < tabs.Count; i++)
        {
            if (i == shown) continue;
            if (tabs[i].Members.Any(id => byId.TryGetValue(id, out var m) && PortraitBar.InDangerAway(m, camera.Eye, camera.Target)))
                alerting.Add((i, tabs[i].Id));
        }

        return alerting;
    }

    /// <summary>
    /// The image's alpha <paramref name="t"/> seconds into the pulse: from 0 up to 1 at 10 a second, 1 for half a second, down to 0 at 1 a second,
    /// and again.
    /// </summary>
    static float PulseAlpha(double t)
    {
        double phase = t % (FadeIn + Hold + FadeOut);
        if (phase < FadeIn) return (float)(phase / FadeIn);
        if (phase < FadeIn + Hold) return 1;

        return (float)Math.Max(0, 1 - (phase - FadeIn - Hold) / FadeOut);
    }

    /// <summary>
    /// The template's <c>Image</c> (<c>Kenshi_SquadTabButton</c>: <c>Kenshi_SquadButtonCombatImage</c>, stretched inside the button) at
    /// <paramref name="alpha"/>.
    /// </summary>
    UiControl TabImage(UiControl button, float alpha)
    {
        float inset = ImageInset * player.UiScale;
        var b = button.Bounds;
        var bounds = new UiRect(b.X + inset, b.Y + inset, Math.Max(0, b.Width - 2 * inset), Math.Max(0, b.Height - 2 * inset));
        var properties = new Dictionary<string, string>
        {
            ["ImageResource"] = "Kenshi_SquadButtonCombatImage",
            ["ImageGroup"] = "Group1",
            ["ImageName"] = "Index1",
            ["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture),
        };
        return new(button.Name + "-alert", "ImageBox", bounds, "", "", "", true, properties, Vector4.Zero, Pickable: false, Clip: button.Clip);
    }

    /// <summary>
    /// The button's caption alone (<see cref="UiPainter.CaptionOnlyProperty"/>), in the same state and colours as the button under it.
    /// </summary>
    static UiControl TabCaption(UiControl button)
    {
        var properties = new Dictionary<string, string>(button.Properties) { [UiPainter.CaptionOnlyProperty] = "true" };
        return button with { Name = button.Name + "-caption", Properties = properties, Pickable = false };
    }
}
