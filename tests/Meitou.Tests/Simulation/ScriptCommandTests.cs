using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Scripting;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The script mods' changes to characters (docs/simulation.md "Script commands"): <see cref="ScriptCommandRules"/>.
/// </summary>
public class ScriptCommandTests
{
    /// <summary>
    /// The synthetic town's ration record (<see cref="SyntheticTown"/>, <c>items</c>).
    /// </summary>
    const string Ration = "70-t";

    /// <summary>
    /// A synthetic town with bodies, items and the player's system (which applies the commands) after its first tick, its data, and a living
    /// human of it with an inventory and a body.
    /// </summary>
    static (SimWorld World, PopulationData Data, CharacterId Human) Town()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        var data = SyntheticTown.Data(db);
        var world = SyntheticTown.World(3, 1, db: db, bodies: true, extra: new Meitou.Simulation.Player.PlayerSystem(data));
        world.RunTicks(1);

        var table = world.Characters;
        int slot = Enumerable.Range(0, table.HighWater)
            .First(s => table.Previous[s].Alive && table.Cold(s) is { Inventory: not null, Medical: not null, Animal: null });
        return (world, data, table.IdOf(slot));
    }

    /// <summary>
    /// The rations in the character's inventory, by unit.
    /// </summary>
    static int Rations(SimWorld world, CharacterId id) => Cold(world, id).Inventory!.Items.Where(i => i.Record == Ration).Sum(i => i.Quantity);

    /// <summary>
    /// The character's cold state.
    /// </summary>
    static CharacterCold Cold(SimWorld world, CharacterId id)
    {
        Assert.Equal(id, world.Characters.IdOf(id.Slot));
        return world.Characters.Cold(id.Slot)!;
    }

    /// <summary>
    /// Queues <paramref name="command"/> for the world's tick and runs that tick, whose inputs phase applies it.
    /// </summary>
    static void Run(SimWorld world, ScriptCommand command)
    {
        world.Commands.Enqueue(command with { Tick = world.Tick });
        world.RunTicks(1);
    }

    [Fact]
    public void Items_are_given_into_the_main_grid_and_taken_by_their_untranslated_name()
    {
        var (town, data, human) = Town();
        using var world = town;
        int before = Rations(world, human);

        Run(world, new ScriptGiveItems(human, Ration, 3) { Tick = 0 });

        Assert.Equal(before + 3, Rations(world, human));
        Assert.All(Cold(world, human).Inventory!.Items.Where(i => i.Record == Ration), i => Assert.Equal("main", i.Section));

        // A translated game shows another name; the record's untranslated one still finds the items.
        data.Db.Find(Ration)!.Translate("Ration (translated)");
        Run(world, new ScriptRemoveItems(human, "Ration", 2) { Tick = 0 });

        Assert.Equal(before + 1, Rations(world, human));
    }

    [Fact]
    public void Steps_are_clamped_and_a_gone_character_or_a_value_that_is_not_finite_changes_nothing()
    {
        var (town, _, human) = Town();
        using var world = town;
        var medical = Cold(world, human).Medical!;

        Run(world, new ScriptSetBlood(human, 40) { Tick = 0 });
        Run(world, new ScriptSetBlood(human, float.NaN) { Tick = 0 });
        Assert.InRange(medical.Blood, 39, 41);

        var gone = new CharacterId(human.Slot, human.Generation + 1);
        Run(world, new ScriptSetBlood(gone, 5) { Tick = 0 });
        Assert.InRange(medical.Blood, 39, 41);

        medical.Fed = 50;
        Run(world, new ScriptAddFed(human, 40) { Tick = 0 });
        Assert.InRange(medical.Fed, 59, 60);

        int before = Rations(world, human);
        Run(world, new ScriptGiveItems(human, Ration, 500) { Tick = 0 });
        Assert.InRange(Rations(world, human) - before, 1, ScriptCommandRules.MaxGiveCount);
    }

    [Fact]
    public void A_queued_script_command_applies_at_the_next_tick()
    {
        var (town, _, human) = Town();
        using var world = town;

        world.Commands.Enqueue(new ScriptSetBlood(human, 7) { Tick = world.Tick + 1 });
        world.RunTicks(1);
        Assert.NotInRange(Cold(world, human).Medical!.Blood, 6, 8);

        world.RunTicks(1);
        Assert.InRange(Cold(world, human).Medical!.Blood, 6, 8);
    }
}
