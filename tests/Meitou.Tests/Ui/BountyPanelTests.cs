using System.Numerics;
using Meitou.Game;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Meitou.Tests.Ui;

public class BountyPanelTests
{
    [Fact]
    public void A_focused_building_hides_the_selected_characters_bounty_panel()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, systems: [new PlayerSystem()]);
        var world = session.World;
        var own = new CharacterCold { Name = "Savano", IsPlayer = true, KidnapVictim = true };
        var ownId = world.Characters.Spawn(new() { Position = Vector3.Zero }, own, 0);
        world.Player.Faction = 0;
        world.Player.Selection.Add(ownId);
        world.RunTick();
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        var lead = ui.Lead();
        Assert.NotNull(lead);
        Assert.True(lead.KidnapVictim);

        Assert.True(ui.ShowsBountyPanel(lead));

        var shop = new BuildingSelection.SelectedBuilding("Slave Shop", "Storm House", "Rebirth", "Rebirth", null, "shop", new(5, 0, 0), null);
        ui.BuildingSelection.SetBuilding(shop);
        Assert.False(ui.ShowsBountyPanel(lead));

        ui.BuildingSelection.SetBuilding(null);
        Assert.True(ui.ShowsBountyPanel(lead));
    }
}
