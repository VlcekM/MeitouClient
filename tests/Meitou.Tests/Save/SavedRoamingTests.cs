using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// Saved roaming squads retain nearby wounded members and count only conscious members in off-screen fights before their bodies are built.
/// </summary>
public class SavedRoamingTests
{
    /// <summary>
    /// An off-screen position outside the synthetic towns' active zones.
    /// </summary>
    static readonly Vector3 Far = new(20000, 300, 20000);

    /// <summary>
    /// A synthetic world with population and player state; no body ticks alter the medical state under test.
    /// </summary>
    static SimWorld NewWorld(PopulationData data, bool background = false, bool keepRoamers = true)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var settings = new PopulationSettings { CheckEveryTicks = 1, Background = background, KeepRoamers = keepRoamers, RoamingShare = 0.7f };
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Player, settings);
        return new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
    }

    /// <summary>
    /// Disposes the world and its population worker, if present.
    /// </summary>
    static void Dispose(SimWorld world)
    {
        world.Dispose();
        foreach (var system in world.Systems) (system as IDisposable)?.Dispose();
    }

    /// <summary>
    /// Captures the synthetic towns with their two loaded roaming squads, ready to load into another world.
    /// </summary>
    static SaveGame SavedTown(PopulationData data)
    {
        var world = NewWorld(data);
        try
        {
            var population = world.Systems.OfType<PopulationSystem>().Single();
            population.StartPlayer(world, NewGameStart.From(data.Db.Find("40-t")!));
            world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
            world.RunTicks(700);
            Assert.Equal(2, world.Platoons.Count);
            Assert.All(world.Platoons.All, p => Assert.Equal(PlatoonState.Loaded, p.State));
            return SaveCapture.Capture(world, data, new SaveClock(3, 7, 45));
        }
        finally
        {
            Dispose(world);
        }
    }

    /// <summary>
    /// The captured roaming squads, excluding the player's and the town's resident and bar squads.
    /// </summary>
    static SavePlatoon[] Roamers(SaveGame save) =>
        save.Platoons.Where(p => p.SquadTemplate == "12-t" && p.Record.Ints.GetValueOrDefault("sqt") == 2).ToArray();

    /// <summary>
    /// Nearby unconscious members of a kept roamer load despite a distant leader, once their own navigation zone is ready. Awake, dead or caged
    /// members do not hold that squad, and disabling KeepRoamers preserves Faithful behaviour. Checks positions and asynchronous loading too.
    /// </summary>
    [Theory]
    [InlineData(true, false, false, true, false, true)]
    [InlineData(true, false, false, true, true, true)]
    [InlineData(false, false, false, true, false, false)]
    [InlineData(true, true, false, true, false, false)]
    [InlineData(true, false, true, true, false, false)]
    [InlineData(true, false, false, false, false, false)]
    public void Nearby_wounded_members_load_with_their_saved_roamer(bool unconscious, bool dead, bool caged, bool keepRoamers,
        bool background, bool expected)
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(roaming: true, anatomy: true));
        var save = SavedTown(data);
        var source = Roamers(save).First();
        source.Position = Far;
        foreach (var member in source.Characters) member.Position = Far;
        var wounded = source.Characters.Last(c => !c.IsLeader);
        wounded.Position = SyntheticTown.Centre;
        wounded.Medical!.Bools["unconcious"] = unconscious;
        wounded.Medical.Bools["dead"] = dead;
        wounded.Medical.Floats["KO"] = 600;
        wounded.GameState!.Ints["in something"] = caged ? 2 : 0;
        var world = NewWorld(data, background, keepRoamers);
        try
        {
            SaveLoader.Load(world, save, data);
            var platoon = world.Platoons.All.Single(p => p.Saved?.Name == source.Name);
            var population = world.Systems.OfType<PopulationSystem>().Single();
            population.ZoneGate = _ => false;
            world.PreparePopulation(SyntheticTown.Centre);
            Assert.Equal(PlatoonState.Unloaded, platoon.State);

            // Only the camera's zones become ready: the leader's zone stays unavailable.
            population.ZoneGate = zone => zone != WorldLayout.ZoneOf(Far.X, Far.Z);
            bool ready = false;
            for (int i = 0; i < 200 && !ready; i++)
            {
                ready = world.PreparePopulation(SyntheticTown.Centre);
                if (background && !ready) Thread.Sleep(5);
            }

            Assert.True(ready);
            Assert.Equal(expected ? PlatoonState.Loaded : PlatoonState.Unloaded, platoon.State);
            Assert.Equal(new Vector2(Far.X, Far.Z), platoon.Position);
            if (!expected) return;

            var saved = platoon.Saved!;
            Assert.All(saved.Members, m => Assert.False(m.Live.IsNone));
            foreach (var member in saved.Members)
                Assert.Equal(member.Source.Position, world.Characters.Previous[member.Live.Slot].Position);
            Assert.True(world.Characters.Cold(saved.Members.Single(m => m.Source == wounded).Live.Slot)!.Medical!.Unconscious);
        }
        finally
        {
            Dispose(world);
        }
    }

    /// <summary>
    /// Two hostile saved squads with nobody conscious cannot fight. Awake records still fight, and an updated medical state overrides an old
    /// unconscious save flag. The pair stays unloaded throughout, so no character build supplies the missing medical state.
    /// </summary>
    [Theory]
    [InlineData(true, false, 2)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 1)]
    public void Offscreen_fights_read_saved_consciousness_before_members_spawn(bool unconscious, bool awakeNow, int survivors)
    {
        var raiders = SyntheticTown.Rec("95-t", FcsRecordType.Faction, "Raiders");
        raiders.Ints["default relation"] = -100;
        var data = SyntheticTown.Data(SyntheticTown.Database(roaming: true, anatomy: true, extra: [raiders]));
        var save = SavedTown(data);
        var sources = Roamers(save);
        Assert.Equal(2, sources.Length);
        sources[1].FactionId = "95-t";
        foreach (var source in sources)
        {
            source.Position = Far;
            foreach (var member in source.Characters)
            {
                member.Position = Far;
                member.Medical!.Bools["unconcious"] = unconscious;
                member.Medical.Floats["KO"] = 600;
            }
        }

        var world = NewWorld(data);
        try
        {
            SaveLoader.Load(world, save, data);
            var pair = world.Platoons.All.Where(p => sources.Any(s => p.Saved?.Name == s.Name)).ToArray();
            Assert.Equal(2, pair.Length);
            foreach (var platoon in pair)
            {
                Assert.Equal(PlatoonState.Unloaded, platoon.State);
                Assert.True(PopulationSystem.HoldPlatoon(world, platoon.Id, true));
                foreach (var member in platoon.Saved!.Members)
                {
                    Assert.Null(member.Medical);
                    if (awakeNow) member.Medical = new MedicalState([]);
                }
            }

            world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
            world.RunTicks(600);

            Assert.Equal(survivors, pair.Count(p => world.Platoons.Find(p.Id) is not null));
            Assert.All(pair, p => Assert.Equal(PlatoonState.Unloaded, p.State));
            Assert.All(pair.SelectMany(p => p.Saved!.Members), m => Assert.True(m.Live.IsNone));
        }
        finally
        {
            Dispose(world);
        }
    }
}
