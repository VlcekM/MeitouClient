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
            "Characters who start near each other on the same order share one route all the way, and change it together. "
            + "In the game each soon finds a route of its own, so a group can split up around an obstacle.",
            r => r.SharedRoutes, (r, on) => r with { SharedRoutes = on }));
        if (Rules.SharedRoutes) RouteDetails(result);

        result.Add(Switch("Groups wait for slow members",
            "In Group speed, characters ahead slow down while someone falls behind. "
            + "In the game a slow starter, such as a Garru, is left behind. Only works while Groups keep to one route is on.",
            r => r.WaitsForSlow, (r, on) => r with { WaitsForSlow = on }));
        if (Rules.SharedRoutes && Rules.WaitsForSlow) PaceDetails(result);

        result.Add(Switch("Start and turn alike",
            "All your characters, animals included, speed up and turn as quickly as a human does. "
            + "In the game large animals take far longer to get going and swing wide around corners.",
            r => r.SameAcceleration, (r, on) => r with { SameAcceleration = on }));

        result.Add(Switch("Walk as near as possible",
            "When you order someone to a place that can't be reached, they walk to the nearest spot they can get to. "
            + "In the game the order is dropped.",
            r => r.StopsNear, (r, on) => r with { StopsNear = on }));

        result.Add(Switch("Better long routes",
            "Long routes are planned more finely, for everyone, so they find narrow gaps and lead into fewer dead ends, "
            + "and a search that runs out of steps is tried again. "
            + "In the game a long trip can turn back from a dead end more than once.",
            r => r.PlansFinely, (r, on) => r with { PlansFinely = on }));
    }

    /// <summary>
    /// The shared route's details.
    /// </summary>
    void RouteDetails(List<SettingsMenu.Entry> result)
    {
        result.Add(Detail("Smarter group routes",
            "A group takes shorter ways it comes past, looks for a way round from the spot that blocks it, and gets off ledges no path leads down from. "
            + "Without it a group can walk farther, or turn back sooner than it has to.",
            r => r.SmarterRoutes, (r, on) => r with { SmarterRoutes = on }));
        result.Add(Detail("Check the way ahead",
            "The way ahead is tested for the group's largest member, so a gap too narrow for it is found before the group gets there.",
            r => r.ChecksAhead, (r, on) => r with { ChecksAhead = on }));
        if (Rules.ChecksAhead)
        {
            result.Add(Metres("Distance checked ahead", "How far ahead of the group's front its way is tested.",
                GroupTravelRules.MinCheckMetres, GroupTravelRules.MaxCheckMetres, r => r.CheckMetres, (r, v) => r with { CheckMetres = v }, 10));
            result.Add(Number("Places checked at once", "How many places along that distance are tested at the same time. More find a block sooner.",
                GroupTravelRules.MinGhosts, GroupTravelRules.MaxGhosts, r => r.Ghosts, (r, v) => r with { Ghosts = v }, v => $"{v:0}", 1));
        }
        result.Add(Detail("Remember dead ends", "Dead ends a group has found are avoided on later trips too, and kept in your saves.",
            r => r.RemembersDeadEnds, (r, on) => r with { RemembersDeadEnds = on }));
    }

    /// <summary>
    /// The waiting's details.
    /// </summary>
    void PaceDetails(List<SettingsMenu.Entry> result)
    {
        result.Add(Metres("Slow down from a gap of", "The gap to the next character behind at which one starts to slow down.",
            GroupTravelRules.MinGapMetres, GroupTravelRules.MaxGapMetres, r => r.SlowFromMetres, (r, v) => r with { SlowFromMetres = v }, 1));
        result.Add(Metres("Full speed again at a gap of", "The gap to the next character behind at which one stops slowing down.",
            GroupTravelRules.MinGapMetres, GroupTravelRules.MaxGapMetres, r => r.SlowUntilMetres, (r, v) => r with { SlowUntilMetres = v }, 1));
        result.Add(Number("Largest slowdown", "How far below the slowest member's top speed a character ahead may go. At 100% it stops and waits.",
            0, 100, r => r.MostSlowdownPercent, (r, v) => r with { MostSlowdownPercent = v }, v => $"{v:0}%", 5));
        result.Add(Metres("Largest slowdown at a gap of", "The gap to the next character behind at which the slowdown is largest.",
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
