using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Simulation.Items;

namespace Meitou.Tests.Ui;

/// <summary>
/// Serialises the tests that register equipment slots, which <see cref="ModSlots"/> keeps in statics.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ModSlotsCollection
{
    /// <summary>
    /// The collection's name.
    /// </summary>
    public const string Name = "ModSlots";
}

/// <summary>
/// A mod slot's <see cref="ModSlot.Label"/> is drawn as the belt's caption is (docs/modding.md "Equipment slots").
/// </summary>
[Collection(ModSlotsCollection.Name)]
public class ModSlotLabelTests
{
    /// <summary>
    /// The belt slot, its caption 30 above it, and the window round them, as the character window's layout has them.
    /// </summary>
    static List<UiControl> CharacterWindow() =>
    [
        Control("Root", "Window", new UiRect(0, 0, 800, 900)),
        Control("belt", "Widget", new UiRect(600, 400, 80, 80)),
        Control("lbBelt", "TextBox", new UiRect(560, 370, 160, 26), "BELT"),
    ];

    /// <summary>
    /// A widget of the layout.
    /// </summary>
    static UiControl Control(string name, string type, UiRect bounds, string caption = "") =>
        new(name, type, bounds, caption, "", "", true, new Dictionary<string, string>(), default);

    [Fact]
    public void A_labelled_mod_slot_gets_the_belts_caption_above_it_and_an_unlabelled_one_none()
    {
        using var session = new WorldSession(Vector3.Zero, (-10, -10, 10, 10), (_, _) => 0);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position);
        try
        {
            ModSlots.Add(new ModSlot("test_neck", 11, 1, 1, 100, 200) { Label = "NECK" });
            ModSlots.Add(new ModSlot("test_gloves", 10, 1, 1, 300, 200));
            var controls = CharacterWindow();

            ui.InventoryLayout.AddModSlots(controls);

            var slot = Assert.Single(controls, c => c.Name == "test_neck");
            var label = Assert.Single(controls, c => c.Name == "test_neckLabel");
            Assert.Equal("NECK", label.Caption);
            Assert.Equal(slot.Bounds.Y - 30, label.Bounds.Y, 3);
            Assert.Equal(slot.Bounds.X + slot.Bounds.Width / 2, label.Bounds.X + label.Bounds.Width / 2, 3);
            Assert.Equal((160f, 26f), (label.Bounds.Width, label.Bounds.Height));
            Assert.Single(controls, c => c.Name == "test_gloves");
            Assert.DoesNotContain(controls, c => c.Name == "test_glovesLabel");
        }
        finally
        {
            ModSlots.Clear();
        }
    }
}
