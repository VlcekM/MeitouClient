using Meitou.Localisation;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation.Movement.GroupTravel;

namespace Meitou.Game.Settings;

/// <summary>
/// The Fixes page's rows on how the player's characters travel together (<see cref="GroupTravelRules"/>, docs/game/group-travel.md). A server's world
/// has none of it, so the rows are not offered while the game plays on one.
/// </summary>
sealed class GroupTravelRows(SettingsMenu menu)
{
    /// <summary>
    /// The defaults, which the sliders mark.
    /// </summary>
    static readonly GroupTravelRules Defaults = new();

    /// <summary>
    /// The rules as set.
    /// </summary>
    GroupTravelRules Rules => menu.WorldConfig.GroupTravel;

    /// <summary>
    /// Adds the rows, each one's details below it while it is on.
    /// </summary>
    internal void Add(List<SettingsMenu.Entry> result)
    {
        if (menu.Player.PlaysOnServer) return;

        result.Add(Switch("Groups keep to one route",
            "Characters moving together on the same order share one path and replan together instead of splitting up around obstacles.",
            r => r.SharedRoutes, (r, on) => r with { SharedRoutes = on }));
        if (Rules.SharedRoutes) RouteDetails(result);

        result.Add(Switch("Groups wait for slow members",
            "In Group speed, faster characters slow down if someone falls behind, such as a slow-starting Garru. Requires Groups keep to one route.",
            r => r.WaitsForSlow, (r, on) => r with { WaitsForSlow = on }));
        if (Rules.SharedRoutes && Rules.WaitsForSlow) PaceDetails(result);

        result.Add(Switch("Everyone starts and turns alike",
            "Everyone, including large animals and other factions, accelerates and turns as briskly as humans instead of starting slowly and "
                + "swinging wide around corners.",
            r => r.SameAcceleration, (r, on) => r with { SameAcceleration = on }));
    }

    /// <summary>
    /// The shared route's details.
    /// </summary>
    void RouteDetails(List<SettingsMenu.Entry> result)
    {
        result.Add(Detail("Check the way ahead",
            "Checks the path ahead using the group's largest member so tight gaps are caught before the group gets stuck.",
            r => r.ChecksAhead, (r, on) => r with { ChecksAhead = on }));
        if (Rules.ChecksAhead)
        {
            result.Add(Metres("Distance checked ahead", "How far ahead of the group the path is checked for obstacles.",
                GroupTravelRules.MinCheckMetres, GroupTravelRules.MaxCheckMetres, r => r.CheckMetres, (r, v) => r with { CheckMetres = v }, 10));
            result.Add(Number("Places checked at once", "How many points along that distance are tested at once. Higher values spot blockages "
                + "sooner.",
                GroupTravelRules.MinGhosts, GroupTravelRules.MaxGhosts, r => r.Ghosts, (r, v) => r with { Ghosts = v }, v => $"{v:0}", 1));
        }
        result.Add(Detail("Remember dead ends", "Groups remember dead ends they've hit and avoid them on future trips, even across saves.",
            r => r.RemembersDeadEnds, (r, on) => r with { RemembersDeadEnds = on }));
    }

    /// <summary>
    /// The waiting's details.
    /// </summary>
    void PaceDetails(List<SettingsMenu.Entry> result)
    {
        result.Add(Metres("Slow down from a gap of", "Distance to the character behind where a leader starts slowing down.",
            GroupTravelRules.MinGapMetres, GroupTravelRules.MaxGapMetres, r => r.SlowFromMetres, (r, v) => r with { SlowFromMetres = v }, 1));
        result.Add(Metres("Full speed again at a gap of", "Distance to the character behind where a slowed character returns to full speed.",
            GroupTravelRules.MinGapMetres, GroupTravelRules.MaxGapMetres, r => r.SlowUntilMetres, (r, v) => r with { SlowUntilMetres = v }, 1));
        result.Add(Number("Largest slowdown", "How much slower than the slowest member a character ahead can go. At 100% they stop and wait.",
            0, 100, r => r.MostSlowdownPercent, (r, v) => r with { MostSlowdownPercent = v }, v => $"{v:0}%", 5));
        result.Add(Metres("Largest slowdown at a gap of", "Distance to the character behind where the maximum slowdown kicks in.",
            GroupTravelRules.MinMostSlowdownMetres, GroupTravelRules.MaxMostSlowdownMetres, r => r.MostSlowdownMetres,
            (r, v) => r with { MostSlowdownMetres = v }, 5));
    }

    /// <summary>
    /// Stores the rules changed by <paramref name="change"/> and hands them to the world.
    /// </summary>
    void Set(Func<GroupTravelRules, GroupTravelRules> change) =>
        menu.SetWorldSetting(nameof(UserConfig.GroupTravel), c => c.GroupTravel = change(c.GroupTravel).Bounded());

    /// <summary>
    /// A fix's switch, which the Faithful side turns off.
    /// </summary>
    SettingsMenu.Entry Switch(string label, string hint, Func<GroupTravelRules, bool> get,
        Func<GroupTravelRules, bool, GroupTravelRules> set) =>
        new(label, hint, Toggle: new(label, () => get(Rules), on => Set(r => set(r, on)), Remaster: true, OnOff: true));

    /// <summary>
    /// A detail's switch.
    /// </summary>
    SettingsMenu.Entry Detail(string label, string hint, Func<GroupTravelRules, bool> get,
        Func<GroupTravelRules, bool, GroupTravelRules> set) =>
        new(label, hint, Toggle: new(label, () => get(Rules), on => Set(r => set(r, on)), OnOff: true), Depth: 1);

    /// <summary>
    /// A distance's slider.
    /// </summary>
    SettingsMenu.Entry Metres(string label, string hint, int min, int max, Func<GroupTravelRules, int> get,
        Func<GroupTravelRules, int, GroupTravelRules> set, int step) =>
        Number(label, hint, min, max, get, set, v => Loc.Tr("{1} m", $"{v:0}"), step);

    /// <summary>
    /// A whole number's slider, in steps of <paramref name="step"/> and marked at the default.
    /// </summary>
    SettingsMenu.Entry Number(string label, string hint, int min, int max, Func<GroupTravelRules, int> get,
        Func<GroupTravelRules, int, GroupTravelRules> set, Func<float, string> text, int step) =>
        new(label, hint, Slider: new(label, min, max, () => get(Rules), v => Set(r => set(r, (int)MathF.Round(v / step) * step)), "0", Text: text,
            Meitou: get(Defaults), Step: step), Depth: 1);
}
