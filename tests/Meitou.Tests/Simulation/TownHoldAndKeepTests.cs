using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Named town holds (<see cref="PopulationSystem.HoldTown(int, string, bool)"/>), spawn-tick squad defection
/// (<see cref="Defection.DefectSquad"/>), rehoming sleeping residents (<see cref="PopulationSystem.RehomePlatoon"/>), and saving retagged
/// kept residents over a pre-cloned save base (<see cref="SaveCapture.PrepareBase"/>).
/// </summary>
public class TownHoldAndKeepTests
{
    static readonly Vector3 TownA = SyntheticTown.Centre;
    static readonly Vector3 TownB = SyntheticTown.Centre + new Vector3(20000, 0, 0);
    static readonly Vector3 Away = new(-50000, 0, -50000);
    static readonly ZoneCoordinate ZoneA = WorldLayout.ZoneOf(TownA.X, TownA.Z);

    static readonly TownPlacement[] TwoTowns =
    [
        new TownPlacement("inst-a", "30-t", TownA, null),
        new TownPlacement("inst-b", "31-t", TownB, null),
    ];

    static readonly SaveCaptureOptions TwoTownOptions = new() { Placements = TwoTowns };

    static PopulationData DataWithBedAndTwoTowns(IWorldStates states)
    {
        var bedFn = SyntheticTown.Rec("64-t", FcsRecordType.BuildingFunctionality, "BedFn");
        bedFn.Ints["function"] = TownBuildings.BedFunction;
        var bed = SyntheticTown.Rec("63-t", FcsRecordType.Building, "Bed");
        bed.References["functionality"] = [SyntheticTown.Ref("64-t")];
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        var townB = SyntheticTown.Rec("31-t", FcsRecordType.Town, "Refugeville");
        townB.References["faction"] = [SyntheticTown.Ref("20-t")];
        townB.Floats["size radius"] = 500;
        townB.Floats["town radius mult"] = 1;

        var db = PopulationTests.OverrideDb(extra: [bedFn, bed, house, townB]);
        List<TownBuilding> buildingsA =
        [
            new TownBuilding("house", "61-t", "house", TownA + new Vector3(15, 0, 15), 0, false, false, []) { Zone = ZoneA },
            new TownBuilding("bed", "63-t", "bed", TownA + new Vector3(20, 0, 15), 0, false, false, []) { Zone = ZoneA },
        ];
        var made = PopulationData.Create(db, TwoTowns, buildings: new Dictionary<string, List<TownBuilding>> { ["inst-a"] = buildingsA });
        return PopulationTests.WithStates(made, states);
    }

    static (SimWorld World, PopulationSystem Population) MakeWorld(PopulationData data, params ITickSystem[] extra)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var std = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false }, walk, [.. std.Systems, .. extra]);
        return (world, world.SystemOf<PopulationSystem>()!);
    }

    static void Focus(SimWorld world, Vector3 at, int ticks)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick });
        world.RunTicks(ticks);
    }

    [Fact]
    public void Named_town_holds_enforce_ownership_hash_and_block_overrides()
    {
        var states = new PopulationTests.FixedStates("91-t", "92-t");
        var data = PopulationTests.WithStates(SyntheticTown.Data(PopulationTests.OverrideDb()), states);
        var (world, population) = MakeWorld(data);
        using var _ = world;

        ulong baseHash = world.StateHash();

        Assert.False(population.IsTownHeld(0));
        Assert.Null(population.TownHoldOwner(0));
        Assert.False(population.HoldTown(-1, "mod.a", true));
        Assert.False(population.HoldTown(99, "mod.a", true));
        Assert.False(population.HoldTown(0, "", true));
        Assert.False(population.HoldTown(0, "mod.a", false));
        Assert.False(population.IsTownHeld(-1));
        Assert.Null(population.TownHoldOwner(-1));

        // Mod A takes a named hold; idempotent for Mod A, refused for Mod B and unnamed callers.
        Assert.True(population.HoldTown(0, "mod.a", true));
        Assert.True(population.HoldTown(0, "mod.a", true));
        Assert.True(population.IsTownHeld(0));
        Assert.Equal("mod.a", population.TownHoldOwner(0));

        ulong modAHash = world.StateHash();
        Assert.NotEqual(baseHash, modAHash);

        Assert.False(population.HoldTown(0, "mod.b", true));
        Assert.False(population.HoldTown(0, "mod.b", false));
        Assert.False(population.HoldTown(0, true));
        Assert.False(population.HoldTown(0, false));

        // Held town skips override checks and zone-load overrides, but still allows explicit ApplyTownVersion.
        Assert.False(population.CheckOverrides(world, 0));
        Focus(world, TownA, 4);
        Assert.Null(data.Sites[0].Replacement);

        Focus(world, Away, 180);
        Assert.True(population.ApplyTownVersion(world, 0, "51-t"));
        Assert.Equal("51-t", data.Sites[0].Replacement?.Id);

        // Only Mod A releases its hold; hash returns to unheld baseline and Mod B can then hold with a distinct hash.
        ulong heldModAHash = world.StateHash();
        Assert.True(population.HoldTown(0, "mod.a", false));
        Assert.False(population.HoldTown(0, "mod.a", false));
        Assert.False(population.IsTownHeld(0));
        Assert.Null(population.TownHoldOwner(0));
        ulong unheldHash = world.StateHash();
        Assert.NotEqual(heldModAHash, unheldHash);

        Assert.True(population.HoldTown(0, "mod.b", true));
        Assert.NotEqual(heldModAHash, world.StateHash());
        Assert.NotEqual(unheldHash, world.StateHash());
        Assert.True(population.HoldTown(0, "mod.b", false));
        Assert.Equal(unheldHash, world.StateHash());

        // Unnamed hold blocks named holds until released; named release is refused while held unnamed.
        Assert.True(population.HoldTown(0, true));
        Assert.True(population.IsTownHeld(0));
        Assert.Null(population.TownHoldOwner(0));
        Assert.False(population.HoldTown(0, "mod.a", true));
        Assert.False(population.HoldTown(0, "mod.a", false));
        Assert.True(population.IsTownHeld(0));
        Assert.True(population.HoldTown(0, false));
        Assert.False(population.IsTownHeld(0));
        Assert.Equal(unheldHash, world.StateHash());
    }

    sealed class DefectOnLoadObserver(int targetFaction) : IPlatoonObserver
    {
        public int Attempts { get; private set; }
        public int Succeeded { get; private set; }

        public void Tick(SimWorld world, float dt) { }

        public void PlatoonChanged(SimWorld world, in PlatoonNotice notice)
        {
            if (notice.Kind != PlatoonEvent.Loaded) return;
            var pop = world.SystemOf<PopulationSystem>();
            var p = notice.Platoon;
            if (pop is null || p.SquadId < 0 || p.Faction == targetFaction) return;

            Attempts++;
            if (pop.DefectSquad(world, p.SquadId, targetFaction)) Succeeded++;
        }
    }

    [Fact]
    public void DefectSquad_succeeds_inside_PlatoonChanged_Loaded_and_refuses_all_dead_squads()
    {
        var states = new PopulationTests.FixedStates();
        var data = PopulationTests.WithStates(SyntheticTown.Data(PopulationTests.OverrideDb()), states);
        int others = data.FactionIndex("21-t");
        var observer = new DefectOnLoadObserver(others);
        var (world, population) = MakeWorld(data, observer);
        using var _ = world;

        // First visit makes residents and stores them on leave; second visit activates the stored platoon and fires PlatoonEvent.Loaded.
        Focus(world, TownA, 4);
        Focus(world, Away, 180);
        Focus(world, TownA, 170);

        Assert.True(observer.Attempts > 0);
        Assert.Equal(observer.Attempts, observer.Succeeded);
        var squad = world.Squads.All.First(s => s.TemplateId == "10-t");
        Assert.Equal(others, squad.Faction);
        Assert.All(squad.Members, id => Assert.Equal(others, world.Characters.Cold(id.Slot)!.Faction));

        // An all-dead squad is refused (both Medical.Dead and DiedTick).
        int original = data.FactionIndex("20-t");
        foreach (var id in squad.Members)
        {
            var med = new MedicalState([]);
            med.Kill();
            world.Characters.Cold(id.Slot)!.Medical = med;
        }
        Assert.False(population.DefectSquad(world, squad.Id, original));
        foreach (var id in squad.Members)
        {
            var cold = world.Characters.Cold(id.Slot)!;
            cold.Medical = null;
            cold.DiedTick = world.Tick;
        }
        Assert.False(population.DefectSquad(world, squad.Id, original));
    }

    [Fact]
    public void RehomePlatoon_clears_old_town_beds_for_stored_and_saved_platoons()
    {
        var states = new PopulationTests.FixedStates();
        var data = DataWithBedAndTwoTowns(states);
        var (world, population) = MakeWorld(data);
        using var _ = world;

        // Visit TownA and put a resident into TownA's outdoor bed.
        Focus(world, TownA, 4);
        var squad = world.Squads.All.First(s => s.TemplateId == "10-t");
        var sleeper = squad.Members[0];
        var bed = Assert.Single(world.Fixtures.Beds);
        Assert.True(world.Fixtures.EnterBed(world, sleeper, bed));
        Assert.Equal(HeldState.Bed, world.Characters.Cold(sleeper.Slot)!.InSomething);

        // Save while sleeping in TownA's bed so Part B tests the SavedPlatoon + PreparedBase path.
        var save = SaveCapture.Capture(world, data, new SaveClock(1, 10, 0), null, TwoTownOptions,
            SaveCapture.PrepareBase(data, null, TwoTownOptions));

        // Part A (stored platoon): leave TownA, rehome to TownB, visit TownB. Sleeper spawns at TownB, not TownA's bed.
        Focus(world, Away, 180);
        var platoon = world.Platoons.All.First(p => p.Origin == 0 && p.Pinned && p.Stored is { Members: { Count: > 0 } ms }
            && ms.Any(m => m.Cold.InSomething == HeldState.Bed));
        Assert.True(population.RehomePlatoon(world, platoon.Id, 1));

        Focus(world, TownB, 170);
        var movedSquad = Assert.Single(world.Squads.All, s => s.PlatoonId == platoon.Id);
        foreach (var id in movedSquad.Members)
        {
            var cold = world.Characters.Cold(id.Slot)!;
            var pos = world.Characters.Previous[id.Slot].Position;
            Assert.Equal(HeldState.None, cold.InSomething);
            Assert.Null(cold.InWhat);
            Assert.True(Vector2.Distance(new Vector2(pos.X, pos.Z), new Vector2(TownB.X, TownB.Z)) < 500,
                $"Expected member near TownB, got {pos}");
        }

        // Part B (saved platoon + PreparedBase cloned before RehomePlatoon): load save, PrepareBase, Rehome, save before visit, reload.
        string root = Temp("rehome-bed");
        try
        {
            string dir1 = Path.Combine(root, "save1", QuickSave.Name);
            string dir2 = Path.Combine(root, "save2", QuickSave.Name);
            save.Write(dir1);

            var data2 = DataWithBedAndTwoTowns(states);
            var (world2, pop2) = MakeWorld(data2);
            using var __ = world2;
            var loaded1 = SaveLoader.Load(world2, SaveGame.Load(dir1), data2, new SaveLoadOptions { ApplyRelations = false });

            // Pre-clone base BEFORE RehomePlatoon (mirrors GameSaves.PreparedBase).
            var prepared = SaveCapture.PrepareBase(data2, loaded1, TwoTownOptions);
            var savedPlatoon = world2.Platoons.All.First(p => p.Origin == 0 && p.Pinned && p.Saved is { } sp
                && sp.Members.Any(m => HeldSave.StateOf(m.Source.GameState) == HeldState.Bed));
            string rehomedName = savedPlatoon.Saved!.Name;
            Assert.True(pop2.RehomePlatoon(world2, savedPlatoon.Id, 1));

            var save2 = SaveCapture.Capture(world2, data2, new SaveClock(1, 11, 0), loaded1, TwoTownOptions, prepared);
            save2.Write(dir2);

            var data3 = DataWithBedAndTwoTowns(states);
            var (world3, _) = MakeWorld(data3);
            using var ___ = world3;
            SaveLoader.Load(world3, SaveGame.Load(dir2), data3, new SaveLoadOptions { ApplyRelations = false });

            // Register TownA's fixtures first (so TownA's bed exists in world3 if anything tried to rebind to it), then visit TownB.
            world3.Fixtures.RegisterSite(world3, data3, 0);
            var guestPlatoon = Assert.Single(world3.Platoons.All, p => p.Saved?.Name == rehomedName);
            Focus(world3, TownB, 170);

            var guestSquad = Assert.Single(world3.Squads.All, s => s.PlatoonId == guestPlatoon.Id);
            foreach (var id in guestSquad.Members)
            {
                var cold = world3.Characters.Cold(id.Slot)!;
                var pos = world3.Characters.Previous[id.Slot].Position;
                Assert.Equal(HeldState.None, cold.InSomething);
                Assert.Null(cold.InWhat);
                Assert.True(Vector2.Distance(new Vector2(pos.X, pos.Z), new Vector2(TownB.X, TownB.Z)) < 500,
                    $"Expected reloaded guest near TownB, got {pos}");
            }
            // Part C (rehome + PreparedBase + visit TownB BEFORE saving): saving over pre-cloned base still strips TownA's bed.
            string dir3 = Path.Combine(root, "save3", QuickSave.Name);
            var data2b = DataWithBedAndTwoTowns(states);
            var (world2b, pop2b) = MakeWorld(data2b);
            using var world2bScope = world2b;
            var loaded1b = SaveLoader.Load(world2b, SaveGame.Load(dir1), data2b, new SaveLoadOptions { ApplyRelations = false });
            var preparedB = SaveCapture.PrepareBase(data2b, loaded1b, TwoTownOptions);
            var savedPlatoonB = world2b.Platoons.All.First(p => p.Origin == 0 && p.Pinned && p.Saved is { } sp
                && sp.Members.Any(m => HeldSave.StateOf(m.Source.GameState) == HeldState.Bed));
            string rehomedNameB = savedPlatoonB.Saved!.Name;
            savedPlatoonB.Imprisoned = true;
            savedPlatoonB.CagedAtLoad = true;
            Assert.True(pop2b.RehomePlatoon(world2b, savedPlatoonB.Id, 1));
            Assert.False(savedPlatoonB.Imprisoned);
            Assert.False(savedPlatoonB.CagedAtLoad);
            Assert.False(savedPlatoonB.Captive);

            // Visit TownB first, defect the freed guest squad, then save over the pre-cloned base while loaded at TownB.
            Focus(world2b, TownB, 170);
            var visitedGuest = Assert.Single(world2b.Squads.All, s => s.PlatoonId == savedPlatoonB.Id);
            Assert.True(pop2b.DefectSquad(world2b, visitedGuest.Id, data2b.FactionIndex("21-t")));
            var save3 = SaveCapture.Capture(world2b, data2b, new SaveClock(1, 12, 0), loaded1b, TwoTownOptions, preparedB);
            save3.Write(dir3);

            var data3b = DataWithBedAndTwoTowns(states);
            var (world3b, _) = MakeWorld(data3b);
            using var world3bScope = world3b;
            SaveLoader.Load(world3b, SaveGame.Load(dir3), data3b, new SaveLoadOptions { ApplyRelations = false });
            world3b.Fixtures.RegisterSite(world3b, data3b, 0);
            var guestPlatoonB = Assert.Single(world3b.Platoons.All, p => p.Saved?.Name == rehomedNameB);
            Assert.False(guestPlatoonB.Imprisoned);
            Focus(world3b, TownB, 170);
            var guestSquadB = Assert.Single(world3b.Squads.All, s => s.PlatoonId == guestPlatoonB.Id);
            foreach (var id in guestSquadB.Members)
            {
                var cold = world3b.Characters.Cold(id.Slot)!;
                var pos = world3b.Characters.Previous[id.Slot].Position;
                Assert.Equal(HeldState.None, cold.InSomething);
                Assert.Null(cold.InWhat);
                Assert.True(Vector2.Distance(new Vector2(pos.X, pos.Z), new Vector2(TownB.X, TownB.Z)) < 500,
                    $"Expected visited-then-saved guest near TownB, got {pos}");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ApplyTownVersion_keepResidents_writes_retagged_basetown_over_prepared_base()
    {
        var states = new PopulationTests.FixedStates();
        var data1 = DataWithBedAndTwoTowns(states);
        var (world1, _) = MakeWorld(data1);
        using var _ = world1;

        Focus(world1, TownA, 4);
        int expectedSquads = world1.Squads.All.Count();
        int expectedMembers = world1.Squads.All.Sum(s => s.Members.Count);

        string root = Temp("retag-basetown");
        try
        {
            string dir1 = Path.Combine(root, "save1", QuickSave.Name);
            string dir2 = Path.Combine(root, "save2", QuickSave.Name);
            SaveCapture.Capture(world1, data1, new SaveClock(1, 10, 0), null, TwoTownOptions,
                SaveCapture.PrepareBase(data1, null, TwoTownOptions)).Write(dir1);

            var data2 = DataWithBedAndTwoTowns(states);
            var (world2, pop2) = MakeWorld(data2);
            using var __ = world2;
            var loaded1 = SaveLoader.Load(world2, SaveGame.Load(dir1), data2, new SaveLoadOptions { ApplyRelations = false });

            // Pre-clone base BEFORE ApplyTownVersion(..., keepResidents: true), also exercising a legacy Meitou save's platoon.
            var prepared = SaveCapture.PrepareBase(data2, loaded1, TwoTownOptions);
            Assert.True(pop2.ApplyTownVersion(world2, 0, "51-t", keepResidents: true));
            Assert.All(world2.Platoons.All.Where(p => p.Origin == 0 && p.Pinned && p.Saved is not null),
                p => Assert.False(p.Saved!.LegacyBaseTown));

            var save2 = SaveCapture.Capture(world2, data2, new SaveClock(1, 11, 0), loaded1, TwoTownOptions, prepared);
            var townPlatoons = save2.Platoons.Where(p => p.Record.Bools.GetValueOrDefault("is resident")).ToList();
            Assert.Equal(expectedSquads, townPlatoons.Count);
            Assert.All(townPlatoons, sp =>
            {
                Assert.Equal("51-t", sp.Record.Strings.GetValueOrDefault("basetown"));
                Assert.True(sp.Record.Bools.GetValueOrDefault(SavedPlatoon.BaseTownKey));
            });
            save2.Write(dir2);

            // Reload and visit TownA: kept platoons activate cleanly without being rejected as outdated.
            var data3 = DataWithBedAndTwoTowns(states);
            var (world3, _) = MakeWorld(data3);
            using var ___ = world3;
            SaveLoader.Load(world3, SaveGame.Load(dir2), data3, new SaveLoadOptions { ApplyRelations = false });
            Assert.Equal("51-t", data3.Sites[0].Replacement?.Id);

            Focus(world3, TownA, 170);
            Assert.Equal(expectedSquads, world3.Squads.All.Count());
            Assert.Equal(expectedMembers, world3.Squads.All.Sum(s => s.Members.Count));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
