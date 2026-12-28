using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// Server capture must freeze character fields and preserve the synchronous writer's file order.
/// </summary>
public class DeferredCharacterFieldsTests
{
    /// <summary>
    /// A fallback body callback forces an in-place capture of the very same stats and medical state. The detached writer must match
    /// its platoon bytes even after the body, inventory and a loaded item's unmodelled fields change.
    /// </summary>
    [Fact]
    public async Task Server_writer_uses_the_captured_character_and_item_fields()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        const StandardParts parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body;
        var systems = SyntheticTown.Standard(data, walk, parts, new PopulationSettings { CheckEveryTicks = 1 });
        var settings = new WorldSettings { Seed = 11, Threads = 2, Server = new ServerScaling(), PublishSnapshots = false };
        using var world = new SimWorld(settings, walk, systems.Systems);
        var squad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);

        var cold = world.Characters.Cold(squad.Leader.Slot)!;
        var part = cold.Medical!.Parts[0];
        part.ScriptBaseHp = 141;
        cold.Stats![StatsEnumerated.Strength] = 62;
        var ration = data.Items.Create("70-t", 3)!;
        ration.Saved = new FcsRecord { StringId = "old-item" };
        ration.Saved.Strings["custom"] = "original";
        cold.Inventory = new Inventory();
        cold.Inventory.Items.Add(ration);
        cold.Inventory.Items.Add(data.Items.Create("70-t", 1)!);

        var clock = new SaveClock(1, 12, 0);
        var synchronous = new SaveCaptureOptions { Bodies = _ => default };
        var expected = SaveCapture.CaptureState(world, data, clock, null, synchronous, null);
        var pending = SaveCapture.BeginState(world, data, clock, null, null, null);

        part.ScriptBaseHp = null;
        part.Flesh = 7;
        cold.Stats[StatsEnumerated.Strength] = 12;
        ration.Saved.Strings["custom"] = "later";
        ration.Charges = 11;
        cold.Inventory.Items.Clear();

        var actual = await Task.Run(pending.Finish);
        Assert.NotEmpty(expected.Platoons);
        Assert.Equal(expected.Platoons.Count, actual.Platoons.Count);
        for (int i = 0; i < expected.Platoons.Count; i++)
            Assert.Equal(expected.Platoons[i].File!.ToBytes(), actual.Platoons[i].File!.ToBytes());
    }
}
