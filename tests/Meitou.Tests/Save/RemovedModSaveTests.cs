using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// A save made with a mod that put its own TOWN in a town's place, loaded without that mod (docs/formats/save.md "Towns"): the town stands as its
/// own record and keeps the saved version and its people for the mod's return.
/// </summary>
public class RemovedModSaveTests
{
    /// <summary>
    /// The TOWN id no data has: the removed mod's.
    /// </summary>
    const string Gone = "gone-t";

    /// <summary>
    /// A world of the synthetic town on <paramref name="data"/>, with population and movement, checking every tick.
    /// </summary>
    static SimWorld NewWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 });
        return new SimWorld(new WorldSettings { Seed = 11, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
    }

    /// <summary>
    /// A town saved in a version the data lacks, its residents that version's, loads as its own record with no one in it, but is not wiped out
    /// (its saved residents are the original's unresolved resident handles), takes no override in the meantime (its own would win), and the next
    /// save writes the version back. Catches the load dropping the version and the wipe check marking the town dead for good, which emptied a
    /// vassal town of the Settlement Claims mod after it was turned off, saved and turned on again.
    /// </summary>
    [Fact]
    public void A_town_saved_in_a_version_the_data_lacks_keeps_it_and_is_not_wiped_out_while_its_residents_cannot_be_made()
    {
        // Its own override would win at its zone's load once 91 and 92 hold, as they do in the world loading the save.
        var made = SyntheticTown.Data(PopulationTests.OverrideDb());
        var data = PopulationTests.WithStates(made, new PopulationTests.FixedStates());
        var holding = PopulationTests.WithStates(made, new PopulationTests.FixedStates("91-t", "92-t"));
        var options = new SaveCaptureOptions { Placements = [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null)] };
        string root = Temp("removed-mod");
        using var a = NewWorld(data);
        using var b = NewWorld(holding);
        try
        {
            a.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
            a.RunTicks(40);
            string folder = Path.Combine(root, QuickSave.Name);
            SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null, options).Write(folder);
            var game = SaveGame.Load(folder);
            var town = game.Towns.Single(t => t.Instance == "inst");
            var own = game.Platoons.Where(p => p.Record.Strings.GetValueOrDefault("basetown") == "30-t").ToList();

            Assert.Contains(own, p => p.SquadTemplate == "10-t");

            // The save as the removed mod left it: the town in the mod's version, alive with no roaming pool left, all its platoons that
            // version's (base town and squad template the mod's), its residents each with a home building as the game writes a resident's.
            town.Record.Strings["replacementTown"] = Gone;
            (town.Record.Bools["started"], town.Record.Bools["ded"], town.Record.Floats["pop2"]) = (true, false, 0);
            for (int i = 0; i < own.Count; i++)
            {
                var record = own[i].Record;
                if (own[i].SquadTemplate == "10-t")
                    new Hand((int)FcsRecordType.Building, 1, 77, i, 0).Write(record, "homebuilding");

                (record.Strings["basetown"], record.Strings["squad template"]) = (Gone, "gone-squad-t");
            }

            SaveLoader.Load(b, game, holding);
            b.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = b.Tick });
            b.RunTicks(200);
            var pools = b.Systems.OfType<PopulationSystem>().Single().PoolsOf(0);

            Assert.Equal((null, Gone), (data.Sites[0].Replacement?.Id, data.Sites[0].UnknownReplacement));
            Assert.DoesNotContain(b.Squads.All, s => s.TemplateId == "gone-squad-t");
            Assert.False(pools!.Ded);

            var again = SaveCapture.Capture(b, holding, new SaveClock(3, 8, 0), null, options);

            Assert.Equal(Gone, again.Towns.Single(t => t.Instance == "inst").Record.Strings["replacementTown"]);
        }
        finally
        {
            data.ClearReplacements();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
