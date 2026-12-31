using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Unloaded platoon defection (<see cref="PopulationSystem.DefectPlatoon"/>) and splitting (<see cref="PopulationSystem.SplitUnloadedPlatoon"/>),
/// for both stored and saved platoons across activation and save/reload.
/// </summary>
public class UnloadedPlatoonDefectSplitTests
{
    static readonly Vector3 TownA = SyntheticTown.Centre;
    static readonly Vector3 TownB = SyntheticTown.Centre + new Vector3(20000, 0, 0);
    static readonly Vector3 Away = new(-50000, 0, -50000);
    static readonly TownPlacement[] TwoTowns =
    [
        new TownPlacement("inst-a", "30-t", TownA, null),
        new TownPlacement("inst-b", "31-t", TownB, null),
    ];
    static readonly SaveCaptureOptions TwoTownOptions = new() { Placements = TwoTowns };

    static PopulationData MakeData()
    {
        var townB = SyntheticTown.Rec("31-t", FcsRecordType.Town, "Refugeville");
        townB.References["faction"] = [SyntheticTown.Ref("20-t")];
        townB.Floats["size radius"] = 500;
        townB.Floats["town radius mult"] = 1;
        var db = PopulationTests.OverrideDb(extra: [townB]);
        return PopulationTests.WithStates(PopulationData.Create(db, TwoTowns), new PopulationTests.FixedStates());
    }

    static (SimWorld World, PopulationSystem Population) MakeWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var std = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 29, PublishSnapshots = false }, walk, std.Systems);
        return (world, world.SystemOf<PopulationSystem>()!);
    }

    static void Focus(SimWorld world, Vector3 at, int ticks)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick });
        world.RunTicks(ticks);
    }

    [Fact]
    public void DefectPlatoon_and_SplitUnloadedPlatoon_work_on_stored_and_saved_platoons_and_persist()
    {
        var data = MakeData();
        int oldFaction = data.FactionIndex("20-t");
        int newFaction = data.FactionIndex("21-t");
        var (world, pop) = MakeWorld(data);
        using var _ = world;

        // Visit TownA so its squads spawn, then save for the SavedPlatoon half (Part B) and leave for the StoredSquad half (Part A).
        Focus(world, TownA, 4);
        var save1 = SaveCapture.Capture(world, data, new SaveClock(1, 10, 0), null, TwoTownOptions,
            SaveCapture.PrepareBase(data, null, TwoTownOptions));

        // Part A: StoredSquad split + defect + rehome.
        Focus(world, Away, 180);
        var storedPlatoon = world.Platoons.All.First(p => p.Origin == 0 && p.Pinned && p.Stored is { Members.Count: >= 2 });
        int totalBefore = storedPlatoon.Stored!.Members.Count;

        // Parallel phase and invalid split requests return false/-1 and change nothing.
        world.Characters.Phase = TablePhase.Parallel;
        Assert.False(pop.DefectPlatoon(world, storedPlatoon.Id, newFaction));
        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, [0]));
        world.Characters.Phase = TablePhase.Inputs;

        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, []));
        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, [-1]));
        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, [99]));
        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, Enumerable.Range(0, totalBefore).ToList()));
        Assert.Equal(totalBefore, storedPlatoon.Stored.Members.Count);

        // Captive and townless platoons are refused by SplitUnloadedPlatoon.
        storedPlatoon.Imprisoned = true;
        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, [0]));
        storedPlatoon.Imprisoned = false;

        // Split out member 0 into an independent platoon, rehome it to TownB, and defect the remaining platoon to newFaction.
        int splitId = pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, [0]);
        Assert.True(splitId >= 0);
        Assert.Equal(totalBefore - 1, storedPlatoon.Stored.Members.Count);
        var splitPlatoon = world.Platoons.Find(splitId)!;
        Assert.Single(splitPlatoon.Stored!.Members);
        Assert.Null(splitPlatoon.Stored.HomeBuilding);
        Assert.Equal(-1, splitPlatoon.SeparatedFrom);
        Assert.False(splitPlatoon.SlaveCreated);

        Assert.True(pop.RehomePlatoon(world, splitId, 1));
        Assert.True(pop.DefectPlatoon(world, storedPlatoon.Id, newFaction));
        Assert.False(pop.DefectPlatoon(world, storedPlatoon.Id, newFaction));   // already newFaction
        Assert.False(pop.DefectPlatoon(world, storedPlatoon.Id, data.PlayerFaction));   // player faction refused
        Assert.False(pop.DefectPlatoon(world, storedPlatoon.Id, -1));
        Assert.False(pop.DefectPlatoon(world, storedPlatoon.Id, 9999));

        // Visit TownA: remaining members spawn under newFaction; visit TownB: split member spawns under oldFaction.
        Focus(world, TownA, 170);
        var defectedSquad = Assert.Single(world.Squads.All, s => s.PlatoonId == storedPlatoon.Id);
        Assert.Equal(newFaction, defectedSquad.Faction);
        Assert.Equal(totalBefore - 1, defectedSquad.Members.Count);
        Assert.All(defectedSquad.Members, id => Assert.Equal(newFaction, world.Characters.Cold(id.Slot)!.Faction));

        // Refused while loaded.
        Assert.Equal(PlatoonState.Loaded, storedPlatoon.State);
        Assert.False(pop.DefectPlatoon(world, storedPlatoon.Id, oldFaction));
        Assert.Equal(-1, pop.SplitUnloadedPlatoon(world, storedPlatoon.Id, [0]));

        Focus(world, TownB, 170);
        var refugeeSquad = Assert.Single(world.Squads.All, s => s.PlatoonId == splitId);
        Assert.Equal(oldFaction, refugeeSquad.Faction);
        Assert.Single(refugeeSquad.Members);

        // Part B: SavedPlatoon defect + split on the same platoon over a pre-cloned PreparedBase, saved BEFORE visiting, then reloaded.
        string root = Temp("unloaded-defect-split");
        try
        {
            string dir1 = Path.Combine(root, "save1", QuickSave.Name);
            string dir2 = Path.Combine(root, "save2", QuickSave.Name);
            save1.Write(dir1);

            var data2 = MakeData();
            var (world2, pop2) = MakeWorld(data2);
            using var __ = world2;
            var loaded1 = SaveLoader.Load(world2, SaveGame.Load(dir1), data2, new SaveLoadOptions { ApplyRelations = false });
            var prepared = SaveCapture.PrepareBase(data2, loaded1, TwoTownOptions);

            var candidates = world2.Platoons.All
                .Where(p => p.Origin == 0 && p.Pinned && p.Saved is { } sp && sp.Members.Count(m => !m.Gone && !m.IsDead) >= 2)
                .ToList();
            Assert.True(candidates.Count >= 2, $"candidates={candidates.Count}, total={world2.Platoons.All.Count()}");
            var defectedOnly = candidates[0];
            var both = candidates[1];
            string defectedName = defectedOnly.Saved!.Name;
            string bothName = both.Saved!.Name;
            int bothTotal = both.Saved.Members.Count(m => !m.Gone && !m.IsDead);
            string origSavedFaction = defectedOnly.Saved.Source.Record.Strings.GetValueOrDefault("faction stringID", "");
            Assert.NotEmpty(origSavedFaction);

            // Defect defectedOnly; defect AND split the same SavedPlatoon (both), rehoming the split member to TownB.
            Assert.True(pop2.DefectPlatoon(world2, defectedOnly.Id, newFaction), "DefectPlatoon failed on untouched platoon");
            // Loaded save record was NOT mutated in place.
            Assert.Equal(origSavedFaction, defectedOnly.Saved.Source.Record.Strings.GetValueOrDefault("faction stringID", ""));

            Assert.True(pop2.DefectPlatoon(world2, both.Id, newFaction), "DefectPlatoon failed on split platoon");
            int splitSavedId = pop2.SplitUnloadedPlatoon(world2, both.Id, [0]);
            Assert.True(splitSavedId >= 0, $"SplitUnloadedPlatoon returned {splitSavedId}");
            Assert.True(pop2.RehomePlatoon(world2, splitSavedId, 1), "RehomePlatoon failed");

            // Save over pre-cloned PreparedBase BEFORE visiting either town.
            var save2 = SaveCapture.Capture(world2, data2, new SaveClock(1, 11, 0), loaded1, TwoTownOptions, prepared);
            save2.Write(dir2);

            // Reload save2: verify both defected platoons, pruned member removal, and ModSplit not mistaken for SlaveCreated.
            var data3 = MakeData();
            var (world3, _) = MakeWorld(data3);
            using var ___ = world3;
            SaveLoader.Load(world3, SaveGame.Load(dir2), data3, new SaveLoadOptions { ApplyRelations = false });

            var loadedDefector = Assert.Single(world3.Platoons.All, p => p.Saved?.Name == defectedName);
            Assert.Equal(newFaction, loadedDefector.Faction);
            var loadedBoth = Assert.Single(world3.Platoons.All, p => p.Saved?.Name == bothName);
            Assert.Equal(newFaction, loadedBoth.Faction);
            Assert.Equal(bothTotal - 1, loadedBoth.Saved!.Members.Count(m => !m.Gone && !m.IsDead));
            var loadedGuest = Assert.Single(world3.Platoons.All, p => p.Guest && p.Origin == 1);
            Assert.Equal(newFaction, loadedGuest.Faction);
            Assert.False(loadedGuest.CanRegenerate);
            Assert.False(loadedGuest.SlaveCreated);

            Focus(world3, TownA, 170);
            var sqDefected = Assert.Single(world3.Squads.All, s => s.PlatoonId == loadedDefector.Id);
            Assert.Equal(newFaction, sqDefected.Faction);
            Assert.All(sqDefected.Members, id => Assert.Equal(newFaction, world3.Characters.Cold(id.Slot)!.Faction));
            var sqRemaining = Assert.Single(world3.Squads.All, s => s.PlatoonId == loadedBoth.Id);
            Assert.Equal(newFaction, sqRemaining.Faction);
            Assert.Equal(bothTotal - 1, sqRemaining.Members.Count);
            Assert.All(sqRemaining.Members, id => Assert.Equal(newFaction, world3.Characters.Cold(id.Slot)!.Faction));

            Focus(world3, TownB, 170);
            var sqGuest = Assert.Single(world3.Squads.All, s => s.PlatoonId == loadedGuest.Id);
            Assert.Single(sqGuest.Members);
            Assert.Equal(newFaction, sqGuest.Faction);
            Assert.All(sqGuest.Members, id => Assert.Equal(newFaction, world3.Characters.Cold(id.Slot)!.Faction));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DefectPlatoon_accepts_unmade_saved_platoon_and_spawns_under_new_faction()
    {
        var data = MakeData();
        int oldFaction = data.FactionIndex("20-t");
        int newFaction = data.FactionIndex("21-t");
        var (world, pop) = MakeWorld(data);
        using var _ = world;

        var rec = new FcsRecord { Type = (int)FcsRecordType.Platoon, Id = 500, Name = "unmade_0", StringId = "unmade-0" };
        rec.Strings["faction stringID"] = "20-t";
        rec.Strings["basetown"] = "30-t";
        rec.Bools["never been activated"] = true;
        rec.Bools["persistent"] = true;
        var saved = new SavedPlatoon
        {
            Source = new SavePlatoon(rec, null),
            Pinned = true,
            Anchor = new Vector2(TownA.X, TownA.Z),
        };
        var p = new Platoon
        {
            Id = world.Platoons.NextId(),
            Origin = 0,
            TemplateId = "12-t",
            Faction = oldFaction,
            Key = 0,
            Size = 2,
            Position = new Vector2(TownA.X, TownA.Z),
            State = PlatoonState.Unloaded,
            Persistent = true,
            Guest = true,
            Unmade = true,
            Saved = saved,
        };
        saved.PlatoonId = p.Id;
        world.Platoons.Add(p);

        Assert.True(pop.DefectPlatoon(world, p.Id, newFaction));
        Assert.Equal(newFaction, p.Faction);
        Assert.Equal("20-t", saved.Source.Record.Strings["faction stringID"]);   // not mutated in place

        Focus(world, TownA, 170);
        var sq = Assert.Single(world.Squads.All, s => s.PlatoonId == p.Id);
        Assert.Equal(newFaction, sq.Faction);
        Assert.All(sq.Members, id => Assert.Equal(newFaction, world.Characters.Cold(id.Slot)!.Faction));
    }
}
