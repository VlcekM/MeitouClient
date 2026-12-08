using System.Numerics;
using Meitou.Game;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Meitou.Tests.Ui;

/// <summary>
/// A mod's building panel bar that is clicked or stepped (<see cref="UiBuildingRow.Press"/>, <see cref="UiBuildingRow.Step"/>, docs/modding.md
/// "Building panel bars"), run as the panel's controls run it.
/// </summary>
public class BuildingPanelBarPressTests
{
    sealed class Extension(Action<UiRegistration> register) : IUiExtension
    {
        public string Id => "bars";
        public void Register(UiRegistration r) => register(r);
    }

    static BuildingSelection.SelectedBuilding Shop(string instance) =>
        new("Slave Shop", "Storm House", "Rebirth", "Rebirth", null, instance, new(5, 0, 0), null);

    [Fact]
    public void A_bar_click_presses_it_and_its_buttons_step_it_by_one_or_ten_with_shift()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, systems: [new PlayerSystem()]);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        int presses = 0;
        var steps = new List<int>();
        var bar = new UiBuildingRow("Make until", 0.5f, "5/10") { Press = () => presses++, Step = steps.Add };
        using var extension = ui.RegisterUiExtension(new Extension(r => r.AddBuildingRows(_ => [bar])));
        var shop = Shop("shop");
        ui.BuildingSelection.SetBuilding(shop);

        var row = Assert.Single(ui.BuildingSelection.ModButtons.Rows(shop));
        Assert.Equal(0, row.ModBar);
        ui.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(0, 0));
        ui.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(0, 1));
        ui.SlowModifier = true;
        ui.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(0, -1));

        Assert.Equal(1, presses);
        Assert.Equal([1, -10], steps);
    }

    [Fact]
    public void A_bar_shown_for_another_building_or_without_controls_does_nothing()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, systems: [new PlayerSystem()]);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        int presses = 0;
        var clickable = new UiBuildingRow("Make until", 0.5f) { Press = () => presses++ };
        using var extension = ui.RegisterUiExtension(new Extension(r => r.AddBuildingRows(_ => [clickable, new UiBuildingRow("Plain", 1)])));
        var shop = Shop("shop");
        ui.BuildingSelection.SetBuilding(shop);
        _ = ui.BuildingSelection.ModButtons.Rows(shop).ToList();

        ui.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(1, 0));
        ui.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(0, 1));
        ui.BuildingSelection.SetBuilding(Shop("bar"));
        ui.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(0, 0));

        Assert.Equal(0, presses);
    }
}
