using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// A save's NPC who was alive in the loaded record, then died and whose body left the world, leaves its platoon's list in the next save (#1783).
/// </summary>
public class RemovedCorpseSaveTests
{
    /// <summary>
    /// A synthetic town's world with population, player, movement and bodies.
    /// </summary>
    static SimWorld NewWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk,
                StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body,
            new PopulationSettings { CheckEveryTicks = 1 });
        return new SimWorld(new WorldSettings { Seed = 11, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
    }

    /// <summary>
    /// Disposes the world and then each disposable system.
    /// </summary>
    static void Dispose(SimWorld world)
    {
        world.Dispose();
        foreach (var s in world.Systems) (s as IDisposable)?.Dispose();
    }

    /// <summary>
    /// Writes the save into a fresh folder under the root and reads it back.
    /// </summary>
    static SaveGame RoundTrip(SaveGame save, string root)
    {
        string folder = Path.Combine(root, Guid.NewGuid().ToString("N")[..8], QuickSave.Name);
        save.Write(folder);
        return SaveGame.Load(folder);
    }

    /// <summary>
    /// Loads the save into the world and brings the town's platoons in round its centre.
    /// </summary>
    static LoadedSave LoadAtTown(SimWorld world, SaveGame save, PopulationData data)
    {
        var loaded = SaveLoader.Load(world, save, data);
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        for (int i = 0; i < 20 && !world.PreparePopulation(SyntheticTown.Centre); i++) { }
        world.RunTicks(5);
        return loaded;
    }

    /// <summary>
    /// A reloaded NPC alive in the save, killed and its corpse removed, is not in its platoon's record in the next save nor made at the load after it.
    /// </summary>
    [Fact]
    public void A_member_alive_in_the_save_that_died_and_decayed_is_left_out_of_the_next_save()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(anatomy: true));
        string root = Temp("removed-corpse");
        var a = NewWorld(data);
        var b = NewWorld(data);
        var c = NewWorld(data);
        try
        {
            a.Systems.OfType<PopulationSystem>().Single().StartPlayer(a, NewGameStart.From(data.Db.Find("40-t")!));
            a.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
            a.RunTicks(40);
            var save0 = RoundTrip(SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null), root);

            // A reloaded NPC, alive in the save, dies and its corpse is removed (BodySystem.SlowWorld's decay does the same).
            var loadedB = LoadAtTown(b, save0, data);
            var squad = b.Squads.All.First(s => s.Restored && s.Faction != data.PlayerFaction && s.Members.Count > 1);
            var victim = squad.Members.First(m => m != squad.Leader);
            var cold = b.Characters.Cold(victim.Slot)!;
            var link = cold.Save!;
            int before = save0.Platoons.Single(p => p.Name == link.PlatoonName).Characters.Count;

            Assert.False(link.Source.Medical?.Bools.GetValueOrDefault("dead") ?? false);

            cold.Medical!.Butcher();
            cold.DiedTick = b.Tick;
            b.RunTick();
            Assert.True(b.Characters.Remove(victim));
            b.RunTick();

            var save1 = RoundTrip(SaveCapture.Capture(b, data, loadedB.Clock, loadedB), root);
            var platoon = save1.Platoons.Single(p => p.Name == link.PlatoonName);

            Assert.Equal(before - 1, platoon.Characters.Count);
            Assert.DoesNotContain(platoon.Characters, x => x.Handle.I == link.Slot);

            // The next load does not make it again.
            LoadAtTown(c, save1, data);

            Assert.Equal(before - 1, c.Squads.All.Where(s => s.Restored && s.PlatoonId >= 0
                    && c.Platoons.Find(s.PlatoonId)?.Saved?.Name == link.PlatoonName)
                .Sum(s => s.Members.Count));
        }
        finally
        {
            foreach (var w in new[] { a, b, c }) Dispose(w);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
