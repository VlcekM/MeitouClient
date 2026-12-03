using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;

namespace Meitou.Tests.Ui;

/// <summary>
/// The pointer over another faction's hostile character follows the quick right click's table (docs/game/ui-input.md "Quick right click on a
/// character"): with only animals selected an imprisoned hostile gives no order, so it shows the arrow, not the attack pointer.
/// </summary>
public class HostilePointerTests
{
    /// <summary>
    /// Hovering a hostile bandit with an animal or person selected: imprisoned shows arrow for an animal and search for a person; free shows attk.
    /// </summary>
    [Theory, Slow]
    [InlineData(true, true, "arrow")]
    [InlineData(true, false, "attk")]
    [InlineData(false, true, "search")]
    public void An_imprisoned_hostile_gets_no_attack_pointer_from_an_animal(bool animalSelected, bool imprisoned, string pointer)
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured");

        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, systems: [new PlayerSystem()]);
        var world = session.World;
        var own = new CharacterCold { Name = "Own", IsPlayer = true, Fighter = animalSelected ? new Fighter(null) { IsAnimal = true } : null };
        var ownId = world.Characters.Spawn(new() { Position = new(-3, 0, 0) }, own, 0);
        var held = new CharacterCold { Name = "Bandit", Faction = 3, InSomething = imprisoned ? HeldState.Imprisoned : HeldState.None };
        world.Characters.Spawn(new() { Position = new(3, 0, 0) }, held, 0);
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
