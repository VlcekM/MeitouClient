using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Tests.Bodies;

namespace Meitou.Tests.Ui;

/// <summary>
/// The sneaking quick click on a slave (docs/game/ui-input.md "Quick right click on a character"): the loot pointer only when its inventory opens,
/// else the stealth KO, so a standing slave can be knocked out with a right click.
/// </summary>
public class SneakSlavePointerTests
{
    /// <summary>
    /// Hovering a slave with a sneaking character selected: a standing one shows knockout, one asleep in a bed (a pickpocket target) scavenge.
    /// </summary>
    [Theory, Slow]
    [InlineData(false, "knockout")]
    [InlineData(true, "scavenge")]
    public void A_standing_slave_gets_the_stealth_ko_pointer(bool inBed, string pointer)
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured");

        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, systems: [new PlayerSystem()]);
        var world = session.World;
        var own = new CharacterCold
        {
            Name = "Own", IsPlayer = true, Race = BodyFixtures.Human, Stats = new CharacterStats(), Medical = BodyFixtures.Healthy(),
            Orders = CharacterOrders.Sneak,
        };
        var ownId = world.Characters.Spawn(new() { Position = new(-3, 0, 0) }, own, 0);
        var slave = new CharacterCold
        {
            Name = "Slave", Faction = 3, SlaveState = 1, Race = BodyFixtures.Human, Stats = new CharacterStats(), Medical = BodyFixtures.Healthy(),
            Inventory = new Inventory(), InSomething = inBed ? HeldState.Bed : HeldState.None,
        };
        world.Characters.Spawn(new() { Position = new(3, 0, 0) }, slave, 0);
        world.Player.Faction = 0;
        world.Player.Selection.Add(ownId);
        world.RunTick();

        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        var resources = OgreScriptResources.ForInstall(install, LoadOrder.BaseGame(install));
        ui.LoadUi(UiMode.Meitou, name => resources.Find(name));
        try
        {
            var eye = new Vector3(0, 6, -14);
            ui.Eye = eye;
            ui.ViewProjection = Matrix4x4.CreateLookAt(eye, new(0, 1, 0), Vector3.UnitY)
                * Meitou.Game.Rendering.Frame.DepthConvention.Perspective(1, 1600 / 900f, 0.1f, 1000);
            ui.MouseMove(ui.Project(new Vector3(3, 1, 0))!.Value);

            Assert.Equal(pointer, ui.PointerPanel.PointerName);
        }
        finally
        {
            ui.DisposeUi();
        }
    }
}
