using System.Numerics;
using Meitou.Data.World;
using Meitou.Game;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Ui;

/// <summary>
/// The selected-building panel's Rename button (docs/game/ui-screens.md "Selected building"): shown on a building the player built, it opens the
/// rename box holding the building's name, whose RENAME sends <see cref="RenameSite"/>.
/// </summary>
public class BuildingRenameTests
{
    /// <summary>
    /// The player's faction index.
    /// </summary>
    const int PlayerFaction = 2;

    /// <summary>
    /// A hut the player placed gets a Rename button after Dismantle. Catches the button missing from the panel or out of its place.
    /// </summary>
    [Fact]
    public void A_building_the_player_built_has_a_Rename_button_after_Dismantle()
    {
        using var session = Session();
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        string hut = PlaceHut(session.World);
        var focus = new BuildingSelection.SelectedBuilding("Test Hut", null, null, null, hut, hut, ConstructionTests.HutAt, null);
        ui.BuildingSelection.SetBuilding(focus);

        var buttons = ui.BuildingSelection.BuildingLines(focus).State.Where(l => l.Action is { Length: > 0 }).Select(l => l.Action).ToList();

        Assert.Equal(buttons.IndexOf("meitou:building-dismantle") + 1, buttons.IndexOf("meitou:building-rename"));
    }

    /// <summary>
    /// The rename box holds the building's name; what is typed in it is the name RENAME sends for that building, and another widget's event is
    /// not the box's. Catches a box that sends the old name, renames another building, or takes a button's event as typing.
    /// </summary>
    [Fact]
    public void The_rename_box_sends_the_typed_name_for_its_building()
    {
        using var session = Session();
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        string hut = PlaceHut(session.World);

        var box = ui.RenameBuildingDialog.Confirmation(hut, "Test Hut");
        bool typed = ui.RenameBuildingDialog.NameAction(new("message", RenameBuildingDialog.Box, "text", "Water store"));
        bool button = ui.RenameBuildingDialog.NameAction(new("message", "ButtonA", "click"));
        box.Confirm();

        Assert.True(box.NameEntry);
        Assert.Equal((true, false), (typed, button));
        var rename = Assert.Single(session.World.Commands.TakeDue(long.MaxValue).OfType<RenameSite>());
        Assert.Equal((hut, "Water store"), (rename.Site, rename.Name));
    }

    /// <summary>
    /// Another faction's building has no Rename button. Catches the button offered on a building the engine refuses to rename.
    /// </summary>
    [Fact]
    public void Another_factions_building_has_no_Rename_button()
    {
        using var session = Session();
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        string hut = PlaceHut(session.World);
        session.World.Buildings.Find(hut)!.Owner = PlayerFaction + 1;
        session.World.Buildings.Touch();
        session.World.RunTick();
        var focus = new BuildingSelection.SelectedBuilding("Test Hut", null, null, null, hut, hut, ConstructionTests.HutAt, null);
        ui.BuildingSelection.SetBuilding(focus);

        Assert.DoesNotContain(ui.BuildingSelection.BuildingLines(focus).State, l => l.Action == "meitou:building-rename");
    }

    /// <summary>
    /// A session with the construction system over open ground, the player's faction set and the hut's research done.
    /// </summary>
    static WorldSession Session()
    {
        var db = ConstructionTests.Database();
        var items = new ItemFactory(db, ConstructionTests.Constants);
        var construction = new ConstructionSystem(db, ConstructionTests.Constants, BodyOptions.Default, items, [], "", new ConstructionSettings());
        var session = new WorldSession(Vector3.Zero, (0, 0, 4000, 4000), (_, _) => 300, systems: [new PlayerSystem(), construction],
            walkability: new OpenGroundWalkability(SyntheticTown.Ground));
        session.World.Player.Faction = PlayerFaction;
        session.World.Research.Set(db, [ConstructionTests.Research]);
        return session;
    }

    /// <summary>
    /// Places the test hut and returns its site id once the snapshot lists it.
    /// </summary>
    static string PlaceHut(Meitou.Simulation.World world)
    {
        world.Commands.Enqueue(new PlaceBuildings([new PlannedBuilding(ConstructionTests.Hut, ConstructionTests.HutAt, Quaternion.Identity)])
        {
            Tick = world.Tick,
        });
        world.RunTicks(2);
        string hut = ConstructionTests.SiteId(1, ConstructionTests.HutAt);
        Assert.Contains(world.Snapshot.Buildings, b => b.Id == hut);
        return hut;
    }
}
