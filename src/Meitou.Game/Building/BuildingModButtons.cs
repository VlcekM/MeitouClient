using System.Globalization;
using Meitou.Game.Ui;

namespace Meitou.Game.Building;

/// <summary>
/// The code mods' buttons and bars on the selected building's panel (docs/modding.md "Building panel buttons" and "Building panel bars",
/// <see cref="UiRegistration.AddBuildingActions"/>, <see cref="UiRegistration.AddBuildingRows"/>): one button line each, after the game's own stats
/// lines, laid out with the panel; a press runs the button shown for the building it was shown for. The bars go under Condition.
/// </summary>
sealed class BuildingModButtons(PlayerInterface player)
{
    /// <summary>
    /// The interface action a mod's button runs (registered by Meitou's own extension); its argument is the button's index in <see cref="_shown"/>.
    /// </summary>
    internal const string Action = "building-mod";

    /// <summary>
    /// The interface action a click on a mod's bar or its - and + buttons runs (registered by Meitou's own extension); its argument is the bar's
    /// index in <see cref="_bars"/>, then <c>-</c> or <c>+</c> for a step (<see cref="BarArgument"/>).
    /// </summary>
    internal const string BarAction = "building-mod-bar";

    /// <summary>
    /// The bars the panel last showed.
    /// </summary>
    IReadOnlyList<UiBuildingRow> _bars = [];

    /// <summary>
    /// The building <see cref="_bars"/> was laid out for (its instance key).
    /// </summary>
    string? _barsFor;

    /// <summary>
    /// The registered key of <see cref="Action"/>, which the button line names.
    /// </summary>
    const string LineAction = "meitou:" + Action;

    /// <summary>
    /// The buttons the panel last showed.
    /// </summary>
    IReadOnlyList<UiBuildingAction> _shown = [];

    /// <summary>
    /// The building <see cref="_shown"/> was laid out for (its instance key), so a press after the selection changed does nothing.
    /// </summary>
    string? _shownFor;

    /// <summary>
    /// The button lines of the mods' buttons for <paramref name="focus"/> (none without a mod that adds any): the caption across the line in the
    /// panel's main colour, its tooltip on the button. Lines past the stats panel's lower edge are clipped by the panel (not drawn, not clickable).
    /// </summary>
    internal PlayerInterface.HudLine[] Lines(BuildingSelection.SelectedBuilding focus)
    {
        if (!player.HasModBuildingActions)
        {
            _shown = [];
            return [];
        }

        _shown = player.ModBuildingActions(Selected(focus), player.Session.CurrentSnapshot);
        _shownFor = focus.Instance;

        var lines = new PlayerInterface.HudLine[_shown.Count];
        for (int k = 0; k < lines.Length; k++)
        {
            var button = _shown[k];
            string argument = k.ToString(CultureInfo.InvariantCulture);
            // The caption in the panel's main colour, as the game's own neutral action lines (PAUSE CONSTRUCTION, the downgrade): a line without
            // a colour falls back to the dark ink of parchment buttons, unreadable on this panel.
            lines[k] = new PlayerInterface.HudLine("", button.Caption, ValueColour: PlayerInterface.MainColour, Tooltip: button.Tooltip,
                Action: LineAction) { Argument = argument };
        }

        return lines;
    }

    /// <summary>
    /// A press of the mod button <paramref name="argument"/> (its index): runs it with the click sound while its building is still the one selected
    /// and still exists, by the check the game's own panel buttons make (<see cref="BuildingSelection.BuildingFocus"/>).
    /// </summary>
    internal void Press(string argument)
    {
        if (!int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) || (uint)k >= (uint)_shown.Count) return;
        if (player.BuildingSelection.BuildingFocus()?.Instance != _shownFor) return;

        player.InterfaceSounds.Sound("General_Click");
        _shown[k].Press();
    }

    /// <summary>
    /// The mods' bars for <paramref name="focus"/> (none without a mod that adds any), as medical panel rows: the bar in the green layer, as the
    /// game's own Condition bar.
    /// </summary>
    internal IEnumerable<PlayerInterface.MedicalRow> Rows(BuildingSelection.SelectedBuilding focus)
    {
        if (!player.HasModBuildingRows)
        {
            _bars = [];
            return [];
        }

        _bars = player.ModBuildingRows(Selected(focus), player.Session.CurrentSnapshot);
        _barsFor = focus.Instance;
        return _bars.Select((r, k) => new PlayerInterface.MedicalRow(r.Name, r.Fraction, 0, 0, r.Value, "", false, r.Tooltip) { ModBar = k });
    }

    /// <summary>
    /// The mod's bar <paramref name="k"/> the panel last showed; null past them.
    /// </summary>
    internal UiBuildingRow? Bar(int k) => (uint)k < (uint)_bars.Count ? _bars[k] : null;

    /// <summary>
    /// The <see cref="BarAction"/> argument of bar <paramref name="k"/>: a click on it (<paramref name="step"/> 0) or its - (-1) or + (+1) button.
    /// </summary>
    internal static string BarArgument(int k, int step)
    {
        string suffix = step < 0 ? "-"
            : step > 0 ? "+"
            : "";
        return k.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    /// <summary>
    /// A click on a mod's bar or its - or + button (<see cref="BarArgument"/>): runs its <see cref="UiBuildingRow.Press"/> or
    /// <see cref="UiBuildingRow.Step"/> (Shift: ten steps) with the click sound while its building is still the one selected.
    /// </summary>
    internal void PressBar(string argument)
    {
        int step = argument.EndsWith('-') ? -1
            : argument.EndsWith('+') ? 1
            : 0;
        string index = step == 0 ? argument : argument[..^1];
        if (!int.TryParse(index, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) || Bar(k) is not { } bar) return;
        if (player.BuildingSelection.BuildingFocus()?.Instance != _barsFor) return;

        Action? run = step == 0 ? bar.Press : Stepper(bar, step);
        if (run is null) return;

        player.InterfaceSounds.Sound("General_Click");
        run();
    }

    /// <summary>
    /// <paramref name="bar"/>'s <see cref="UiBuildingRow.Step"/> by <paramref name="step"/> (ten times that with Shift) as an action; null for
    /// a bar without - and + buttons.
    /// </summary>
    Action? Stepper(UiBuildingRow bar, int step)
    {
        if (bar.Step is not { } stepBy) return null;

        int by = player.SlowModifier ? 10 * step : step;
        return () => stepBy(by);
    }

    /// <summary>
    /// <paramref name="focus"/> as the mods' sources see it.
    /// </summary>
    UiSelectedBuilding Selected(BuildingSelection.SelectedBuilding focus) =>
        new(focus.Instance, focus.Record, focus.SiteId, focus.Name, Owned(focus));

    /// <summary>
    /// Whether the player's faction owns <paramref name="focus"/>: a building of its own (not a rock's or a town machine's site), or a town building
    /// the published detail calls owned, as the panel decides when it shows the game's own buttons.
    /// </summary>
    bool Owned(BuildingSelection.SelectedBuilding focus)
    {
        if (focus.SiteId is { } id)
        {
            bool natural = Simulation.Production.ProductionSystem.IsNatural(id);
            if (!natural && !Simulation.Production.ProductionSystem.IsTownWork(id)) return true;
        }

        return player.Session.CurrentSnapshot.InspectedBuilding is { Owned: true } detail && detail.Instance == focus.Instance;
    }
}
