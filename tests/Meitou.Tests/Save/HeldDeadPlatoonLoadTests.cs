using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// A save's town platoon whose members are all dead and whose template regenerates is held with its dead (<c>HoldsDead</c>): with the population
/// built on its thread, the loading screen leaves it out and finishes, instead of bringing it in again every step and waiting on it for ever.
/// </summary>
public class HeldDeadPlatoonLoadTests
{
    /// <summary>
    /// The loading-screen steps the background load is given, a short pause after each so the build thread finishes.
    /// </summary>
    const int LoadingTries = 200;

    /// <summary>
    /// A synthetic town's world with population, player, movement and bodies; <paramref name="background"/> builds the population on its thread.
    /// </summary>
    static SimWorld NewWorld(PopulationData data, bool background)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body;
        var settings = new PopulationSettings { CheckEveryTicks = 1, Background = background };
        var systems = SyntheticTown.Standard(data, walk, parts, settings);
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
    /// Loads the save into the world and brings the town's platoons in round its centre, as the synchronous tests do.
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
    /// Runs the loading screen's population step at the town centre until it says the population is in, as GameHost's warm-up does every frame;
    /// whether it did within <see cref="LoadingTries"/> steps.
    /// </summary>
    static bool PrepareInBackground(SimWorld world)
    {
        for (int i = 0; i < LoadingTries; i++)
        {
            if (world.PreparePopulation(SyntheticTown.Centre)) return true;

            Thread.Sleep(5);
        }

        return false;
    }

    /// <summary>
    /// The database with the resident <c>Patrol</c> template regenerating and of people only (<see cref="RegeneratingPeople"/>).
    /// </summary>
    static PopulationData RegeneratingPatrolData() =>
        SyntheticTown.Data(SyntheticTown.Database(anatomy: true, changePatrol: RegeneratingPeople));

    /// <summary>
    /// Makes the <c>Patrol</c> template regenerate and leaves out its dog, which has no body to kill.
    /// </summary>
    static void RegeneratingPeople(FcsRecord patrol)
    {
        patrol.Bools["regenerates"] = true;
        patrol.References.Remove("animals");
    }

    /// <summary>
    /// A save whose Patrol platoon (<c>10-t</c>) had every member killed in the world: world <paramref name="a"/> makes the town, world
    /// <paramref name="b"/> loads it and kills the squad; the save's name of that platoon.
    /// </summary>
    static (SaveGame Save, string Platoon) SaveWithDeadPatrol(PopulationData data, SimWorld a, SimWorld b, string root)
    {
        a.Systems.OfType<PopulationSystem>().Single().StartPlayer(a, NewGameStart.From(data.Db.Find("40-t")!));
        a.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        a.RunTicks(40);
        var save0 = RoundTrip(SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null), root);

        var loadedB = LoadAtTown(b, save0, data);
        var squad = b.Squads.All.First(s => s.Restored && s.TemplateId == "10-t" && s.Members.Count > 0);
        string platoon = b.Characters.Cold(squad.Members[0].Slot)!.Save!.PlatoonName;

        // Every member dies where it stands; the corpses stay, so the save keeps them in the platoon's list.
        foreach (var member in squad.Members.ToList())
        {
            var cold = b.Characters.Cold(member.Slot)!;
            cold.Medical!.Butcher();
            cold.DiedTick = b.Tick;
        }

        b.RunTicks(2);
        return (RoundTrip(SaveCapture.Capture(b, data, loadedB.Clock, loadedB), root), platoon);
    }

    /// <summary>
    /// The save's Patrol platoon with only its dead is held (unloaded, waiting to leave) and the background loading screen still finishes.
    /// </summary>
    [Fact]
    public void A_held_dead_platoon_lets_the_background_loading_screen_finish()
    {
        var data = RegeneratingPatrolData();
        string root = Temp("held-dead-platoon");
        var a = NewWorld(data, background: false);
        var b = NewWorld(data, background: false);
        var c = NewWorld(data, background: true);
        try
        {
            var (save, name) = SaveWithDeadPatrol(data, a, b, root);
            var saved = save.Platoons.Single(p => p.Name == name);

            Assert.NotEmpty(saved.Characters);

            var trace = new TownLifecycleTrace();
            c.AddSystem(trace);
            SaveLoader.Load(c, save, data);
            c.TellReady(true);
            Assert.Empty(trace.Events);
            c.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = c.Tick });

            Assert.True(PrepareInBackground(c), "the loading screen never finished");
            var visit = Assert.Single(trace.Events);
            Assert.Equal((true, "inst", c.Tick, Environment.CurrentManagedThreadId), (visit.Loaded, visit.Placement, visit.Tick, visit.Thread));

            var held = c.Platoons.All.Single(p => p.Saved?.Name == name);

            Assert.Equal((PlatoonState.Unloaded, true), (held.State, held.AwaitsLeave));
        }
        finally
        {
            foreach (var w in new[] { a, b, c }) Dispose(w);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
