using System.Numerics;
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
/// A save made at the end of the tick in which people come into the world or leave it writes them as that tick left them: between two ticks the
/// table's state being computed is still the tick before's, and a save that read it dropped everyone just made from their squad for good.
/// </summary>
public class SaveOnSpawnTickTests
{
    /// <summary>
    /// The save of a town made in world <paramref name="a"/>, its residents in it.
    /// </summary>
    static SaveGame TownSave(SimWorld a, PopulationData data, string root)
    {
        a.Systems.OfType<PopulationSystem>().Single().StartPlayer(a, NewGameStart.From(data.Db.Find("40-t")!));
        a.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        a.RunTicks(40);
        return RoundTrip(SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null), root);
    }

    /// <summary>
    /// How many characters each NPC platoon of the save lists, by name.
    /// </summary>
    static Dictionary<string, int> People(SaveGame save, IEnumerable<string> names) =>
        names.ToDictionary(n => n, n => save.Platoons.FirstOrDefault(p => p.Name == n)?.Characters.Count ?? -1);

    /// <summary>
    /// The ticks in which a loaded save's squads round the focus have come in, their 5 s in the zone included.
    /// </summary>
    const int ArrivalTicks = 400;

    /// <summary>
    /// A loaded save's squads come into the world in play: a save made at the end of the very tick a squad came in lists everyone, and the next
    /// load makes them all. A server finishes its save only after the world has ticked on (<paramref name="late"/>).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_save_on_the_tick_a_squad_comes_in_keeps_its_people(bool late)
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(residentSquads: 6, anatomy: true));
        string root = Temp("spawn-tick");
        var a = NewWorld(data);
        var b = NewWorld(data);
        var c = NewWorld(data);
        try
        {
            var save0 = TownSave(a, data, root);
            var loaded = SaveLoader.Load(b, save0, data);
            var names = b.Platoons.All.Where(p => p.Saved is not null).Select(p => p.Saved!.Name).ToList();
            var before = People(save0, names);

            Assert.NotEmpty(names);
            Assert.All(before.Values, n => Assert.True(n > 0));

            b.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = b.Tick });
            int arrivals = 0;
            SaveGame? atArrival = null;
            for (int i = 0; i < ArrivalTicks; i++)
            {
                int squads = b.Squads.All.Count(s => s.Restored);
                b.RunTick();
                if (b.Squads.All.Count(s => s.Restored) == squads) continue;

                arrivals++;
                var pending = SaveCapture.BeginState(b, data, loaded.Clock, loaded, null, null);
                if (late) b.RunTick();

                var save = pending.Finish();
                save.UpdateDerived();
                atArrival = RoundTrip(save, root);
                Assert.Equal(before, People(save, names));
            }

            Assert.True(arrivals > 0, "no squad came in");

            SaveLoader.Load(c, atArrival!, data);
            c.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = c.Tick });
            c.RunTicks(ArrivalTicks);
            foreach (string name in names)
            {
                Assert.Equal(before[name], c.Squads.All.Where(s => s.Restored && c.Platoons.Find(s.PlatoonId)?.Saved?.Name == name)
                    .Sum(s => s.Members.Count));
            }
        }
        finally
        {
            Dispose(a, b, c);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A character removed in the tick the save is made after is out of its platoon's list, not written as the loaded save had it.
    /// </summary>
    [Fact]
    public void A_save_on_the_tick_a_corpse_goes_leaves_it_out()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(anatomy: true));
        string root = Temp("removal-tick");
        var a = NewWorld(data);
        var b = NewWorld(data);
        try
        {
            var save0 = TownSave(a, data, root);
            var loaded = SaveLoader.Load(b, save0, data);
            b.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = b.Tick });
            b.RunTicks(ArrivalTicks);
            var squad = b.Squads.All.First(s => s.Restored && s.Faction != data.PlayerFaction && s.Members.Count > 1);
            var victim = squad.Members.First(m => m != squad.Leader);
            var cold = b.Characters.Cold(victim.Slot)!;
            var link = cold.Save!;
            int before = save0.Platoons.Single(p => p.Name == link.PlatoonName).Characters.Count;
            cold.Medical!.Butcher();
            cold.DiedTick = b.Tick;
            b.RunTick();

            // Removed inside a tick, as the corpse's decay does.
            bool removed = false;
            void Decay(SimWorld world, string phase)
            {
                if (phase == "slow world") removed = world.Characters.Remove(victim);
            }

            b.AfterPhase += Decay;
            b.RunTick();
            b.AfterPhase -= Decay;
            Assert.True(removed);

            var platoon = SaveCapture.Capture(b, data, loaded.Clock, loaded).Platoons.Single(p => p.Name == link.PlatoonName);

            Assert.Equal(before - 1, platoon.Characters.Count);
            Assert.DoesNotContain(platoon.Characters, x => x.Handle.I == link.Slot);
        }
        finally
        {
            Dispose(a, b);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Where the residents of the town stand, in the world or stored by a platoon that is not in it.
    /// </summary>
    static List<Vector3> Residents(SimWorld world) =>
    [
        .. world.Squads.All.Where(s => s.Town >= 0).SelectMany(s => s.Members).Select(m => world.Characters.Next[m.Slot].Position),
        .. world.Platoons.All.Where(p => p.State != PlatoonState.Loaded).SelectMany(p => p.Stored?.Members ?? []).Select(m => m.Position),
    ];

    /// <summary>
    /// Ticks a world whose town waits for its navmesh to 12 ticks before the zones run out: the camera looks at the town, then leaves, and the zones
    /// stay 4 s.
    /// </summary>
    static void RunToLastTicksOfTown(SimWorld world)
    {
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        world.RunTicks(5);
        world.Commands.Enqueue(new FocusCommand(new Vector3(-50000, 0, -50000)) { Tick = world.Tick });
        world.RunTicks(108);
    }

    /// <summary>
    /// A town that comes in a few squads a tick and leaves again before it is done keeps everyone, where they stood: those made in the tick it
    /// leaves are stored as the others are.
    /// </summary>
    [Fact]
    public void A_town_that_leaves_half_made_keeps_its_people()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(residentSquads: 80, anatomy: true));
        var settings = new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 0, TownUnloadGraceSeconds = 0, Background = true };
        var whole = NewWorld(data, settings);
        var half = NewWorld(data, settings);
        try
        {
            var made = whole.Systems.OfType<PopulationSystem>().Single();
            whole.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
            Assert.True(TestWaits.TickUntil(whole, () => made.StatusOf(0) == SiteStatus.Loaded), "the town never came in");
            int all = Residents(whole).Count;

            var town = half.Systems.OfType<PopulationSystem>().Single();
            bool open = false;
            town.ZoneGate = _ => open;
            RunToLastTicksOfTown(half);
            open = true;
            half.RunTick();

            // That tick asked the build thread for the town, which must be done before the few ticks left run out.
            Assert.True(SpinWait.SpinUntil(() => town.TownBuilt, TestWaits.Deadline), "the town was never built");
            Assert.True(TestWaits.TickUntil(half, () => half.Squads.All.Any(s => s.Town >= 0)), "nobody came in");

            Assert.Equal(SiteStatus.Loading, town.StatusOf(0));
            Assert.InRange(Residents(half).Count, 1, all - 1);

            Assert.True(TestWaits.TickUntil(half, () => town.StatusOf(0) != SiteStatus.Loading), "the town never left");

            Assert.Equal(SiteStatus.Unloaded, town.StatusOf(0));   // not Loaded first: it left half made
            var stored = Residents(half);
            Assert.Equal(all, stored.Count);
            Assert.All(stored, at => Assert.InRange(Vector3.Distance(at, SyntheticTown.Centre), 0, 1000));
        }
        finally
        {
            Dispose(whole, half);
        }
    }
}
