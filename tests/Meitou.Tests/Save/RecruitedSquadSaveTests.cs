using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// A save's NPC platoon whose every member joined the player is declared dead and left out of the next save, so the load after it does not make
/// the squad afresh from its template (a recruited prisoner's one-man squad came back as a whole squad at the cage).
/// </summary>
public class RecruitedSquadSaveTests
{
    /// <summary>
    /// A synthetic town's world with population, player, movement and bodies.
    /// </summary>
    static SimWorld NewWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body;
        var systems = SyntheticTown.Standard(data, walk, parts, new PopulationSettings { CheckEveryTicks = 1 });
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
    /// The characters of the world's squads made for the save's platoon <paramref name="name"/>.
    /// </summary>
    static int MembersOf(SimWorld world, string name) => world.Squads.All
        .Where(s => s.PlatoonId >= 0 && world.Platoons.Find(s.PlatoonId)?.Saved?.Name == name)
        .Sum(s => s.Members.Count);

    /// <summary>
    /// Whether <paramref name="squad"/> is a reloaded NPC squad with members, none of them an animal.
    /// </summary>
    static bool IsRestoredNpcSquadOfPeople(SimWorld world, PopulationData data, Squad squad)
    {
        if (!squad.Restored || squad.Faction == data.PlayerFaction || squad.Members.Count == 0) return false;

        return squad.Members.All(m => !SquadRegistry.IsAnimal(world.Characters.Cold(m.Slot)!));
    }

    /// <summary>
    /// Every member of a reloaded NPC squad joins the player: the next save has no record of its platoon, and the load after it makes no one for it.
    /// </summary>
    [Fact]
    public void A_platoon_whose_members_all_joined_the_player_is_left_out_of_the_next_save()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(anatomy: true));
        string root = Temp("recruited-squad");
        var a = NewWorld(data);
        var b = NewWorld(data);
        var c = NewWorld(data);
        try
        {
            a.Systems.OfType<PopulationSystem>().Single().StartPlayer(a, NewGameStart.From(data.Db.Find("40-t")!));
            a.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
            a.RunTicks(40);
            var save0 = RoundTrip(SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null), root);

            // Every member of a reloaded NPC squad of people joins the player, as a recruit does.
            var loadedB = LoadAtTown(b, save0, data);
            var squad = b.Squads.All.First(s => IsRestoredNpcSquadOfPeople(b, data, s));
            string name = b.Characters.Cold(squad.Members[0].Slot)!.Save!.PlatoonName;
            foreach (var m in squad.Members.ToArray())
            {
                Assert.True(b.Characters.TryResolveNext(m, out int slot));
                Assert.True(DialogueSystem.JoinPlayer(b, data, slot));
            }

            b.RunTicks(3);
            var save1 = RoundTrip(SaveCapture.Capture(b, data, loadedB.Clock, loadedB), root);

            Assert.Contains(save0.Platoons, p => p.Name == name);
            Assert.DoesNotContain(save1.Platoons, p => p.Name == name);

            // The next load makes no one for it.
            LoadAtTown(c, save1, data);

            Assert.Equal(0, MembersOf(c, name));
        }
        finally
        {
            foreach (var w in new[] { a, b, c }) Dispose(w);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
