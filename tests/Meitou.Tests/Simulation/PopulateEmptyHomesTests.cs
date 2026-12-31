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
/// Spawning a town version's residents into empty homes only (<see cref="PopulationSystem.PopulateEmptyHomes"/>).
/// </summary>
public class PopulateEmptyHomesTests
{
    static readonly Vector3 Centre = SyntheticTown.Centre;
    static readonly Vector3 Away = new(-50000, 0, -50000);
    static readonly ZoneCoordinate Zone = WorldLayout.ZoneOf(Centre.X, Centre.Z);
    static readonly TownPlacement[] Placements = [new TownPlacement("inst", "30-t", Centre, null)];
    static readonly SaveCaptureOptions Options = new() { Placements = Placements };

    static PopulationData MakeData(IWorldStates states)
    {
        var door = SyntheticTown.Rec("60-t", FcsRecordType.Building, "Door");
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        house.References["doors"] = [SyntheticTown.Ref("60-t")];
        house.Filenames["destroyed mesh"] = "ruin.mesh";

        // Override version B (51-t) houses template 12-t in up to 4 homes (count 4).
        var b = new FcsRecord { StringId = "51-t", Flags = 0x11, Name = "B (override)", RecordType = FcsRecordType.Town };
        b.References["faction"] = [SyntheticTown.Ref("21-t")];
        b.References["residents"] = [SyntheticTown.Ref("12-t", 4, 100)];
        b.References["world state"] = [SyntheticTown.Ref("91-t", 1), SyntheticTown.Ref("92-t", 1)];
        b.Floats["size radius"] = 500;
        b.Floats["town radius mult"] = 1;

        var town30 = new FcsRecord { StringId = "30-t", Flags = 0x11, Name = "Testville", RecordType = FcsRecordType.Town };
        town30.References["residents"] = [SyntheticTown.Ref("10-t", 1, 100)];
        town30.Bools["residents override"] = true;

        var db = PopulationTests.OverrideDb(extra: [door, house, b, town30]);
        List<TownBuilding> buildings =
        [
            new TownBuilding("h0", "61-t", "h0", Centre + new Vector3(20, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 1, HandleSerial = 1 },
            new TownBuilding("h1", "61-t", "h1", Centre + new Vector3(60, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 2, HandleSerial = 2 },
            new TownBuilding("h2", "61-t", "h2", Centre + new Vector3(100, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 3, HandleSerial = 3 },
            new TownBuilding("h3", "61-t", "h3", Centre + new Vector3(140, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 4, HandleSerial = 4 },
        ];
        var made = PopulationData.Create(db, Placements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = buildings });
        return PopulationTests.WithStates(made, states);
    }

    static (SimWorld World, PopulationSystem Population) MakeWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var std = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, walk, std.Systems);
        world.Player.Faction = data.PlayerFaction;
        return (world, world.SystemOf<PopulationSystem>()!);
    }

    static void Focus(SimWorld world, Vector3 at, int ticks)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick });
        world.RunTicks(ticks);
    }

    [Fact]
    public void PopulateEmptyHomes_fills_only_free_standing_non_player_homes_and_persists_through_save()
    {
        var states = new PopulationTests.FixedStates();
        var data = MakeData(states);
        var (world, pop) = MakeWorld(data);
        using var _ = world;

        // Refused while unloaded or for an invalid site index.
        Assert.Equal(0, pop.PopulateEmptyHomes(world, -1));
        Assert.Equal(0, pop.PopulateEmptyHomes(world, 99));
        Assert.Equal(0, pop.PopulateEmptyHomes(world, 0));

        // First visit: original town (30-t) puts its single resident squad (10-t) in h0. h1, h2, h3 are empty.
        Focus(world, Centre, 4);
        var keptOriginal = Assert.Single(world.Squads.All, s => s.HomeBuilding is not null);
        Assert.Equal("h0", keptOriginal.HomeBuilding!.InstanceId);

        // Player takes over h1, and h2 is ruined. Only h3 remains free and standing.
        string h1Key = BuildingKey.Of(Zone, "h1");
        string h2Key = BuildingKey.Of(Zone, "h2");
        string h3Key = BuildingKey.Of(Zone, "h3");
        Assert.True(world.Fixtures.TakeOverBuilding(world, h1Key));
        Assert.True(world.Fixtures.SetRuined(world, h2Key, destroyed: true));

        // Leave, apply override B keeping residents, and return without waiting for kept platoon activation yet (tests unloaded-platoon guard).
        Focus(world, Away, 180);
        Assert.True(pop.ApplyTownVersion(world, 0, "51-t", keepResidents: true));
        Focus(world, Centre, 2);

        // Refused during parallel phase as well.
        world.Characters.Phase = TablePhase.Parallel;
        Assert.Equal(0, pop.PopulateEmptyHomes(world, 0));
        world.Characters.Phase = TablePhase.Inputs;

        // PopulateEmptyHomes sees h0 occupied by the unloaded kept platoon, h1 player-owned, h2 ruined, and fills ONLY h3.
        Assert.Equal(1, pop.PopulateEmptyHomes(world, 0));
        Assert.Equal("12-t", world.Fixtures.ResidentsTemplate(data.Sites[0].Buildings.First(b => b.Key == h3Key)));
        Assert.Equal(data.FactionIndex("21-t"), world.Fixtures.Find(h3Key + "#0")!.Owner);
        // Calling a second time is idempotent.
        Assert.Equal(0, pop.PopulateEmptyHomes(world, 0));

        // Wait for the kept platoon in h0 to finish activating too.
        Focus(world, Centre, 170);
        var housed = world.Squads.All.Where(s => s.HomeBuilding is not null).ToList();
        Assert.Equal(2, housed.Count);
        Assert.Contains(housed, s => s.TemplateId == "10-t" && s.HomeBuilding!.Key == BuildingKey.Of(Zone, "h0"));
        Assert.Contains(housed, s => s.TemplateId == "12-t" && s.HomeBuilding!.Key == h3Key);
        Assert.DoesNotContain(housed, s => s.HomeBuilding!.Key == h1Key);
        Assert.DoesNotContain(housed, s => s.HomeBuilding!.Key == h2Key);
        Assert.True(world.Fixtures.OwnsBuilding(h1Key, data.PlayerFaction));

        // Save, reload, and revisit: both squads return in their own homes, h1 stays player-owned, h2 stays ruined, no duplicates.
        string root = Temp("populate-empty-homes");
        try
        {
            string dir = Path.Combine(root, QuickSave.Name);
            var builder = SaveCapture.PrepareBase(data, null, Options);
            if (!builder.Game.Zones.TryGetValue(Zone, out var saveZone))
                builder.Game.Zones[Zone] = saveZone = new SaveZone(Zone, new SaveFile());
            var file = saveZone.File;
            int next = Math.Max(file.Data.NextId, file.Records.Count == 0 ? 0 : file.Records.Max(r => r.Id)) + 1;
            var list = new FcsRecord
                { Type = (int)FcsRecordType.InstanceCollection, Id = next, Name = "0", StringId = WorldLevelData.BuildingListId };
            foreach (var b in data.Sites[0].Buildings)
            {
                var inst = new FcsInstance { Id = b.InstanceId, Target = b.BuildingId, Position = b.Position };
                inst.States.Add(b.InstanceId + "-S23");
                list.Instances.Add(inst);
                var st = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Id = ++next, Name = "0", StringId = b.InstanceId + "-S23" };
                new Hand((int)FcsRecordType.Building, SaveZone.ContainerIdOf(Zone), 0, b.HandleSlot, b.HandleSerial).Write(st, "handle");
                file.Records.Add(st);
            }
            file.Records.Add(list);
            SaveCapture.Capture(world, data, new SaveClock(1, 12, 0), null, Options, builder).Write(dir);

            var data2 = MakeData(states);
            var (world2, pop2) = MakeWorld(data2);
            using var __ = world2;
            SaveLoader.Load(world2, SaveGame.Load(dir), data2, new SaveLoadOptions { ApplyRelations = false });
            Focus(world2, Centre, 170);

            var reloaded = world2.Squads.All.Where(s => s.HomeBuilding is not null).ToList();
            Assert.Equal(2, reloaded.Count);
            Assert.Contains(reloaded, s => s.TemplateId == "10-t" && s.HomeBuilding!.Key == BuildingKey.Of(Zone, "h0"));
            Assert.Contains(reloaded, s => s.TemplateId == "12-t" && s.HomeBuilding!.Key == h3Key);
            Assert.True(world2.Fixtures.OwnsBuilding(h1Key, data2.PlayerFaction));
            Assert.True(world2.Fixtures.IsDestroyed(data2.Sites[0].Buildings.First(b => b.Key == h2Key)));
            Assert.Equal(0, pop2.PopulateEmptyHomes(world2, 0));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PopulateEmptyHomes_skips_ruin_only_templates_respects_guest_rules_and_handles_empty_uniques()
    {
        var door = SyntheticTown.Rec("60-t", FcsRecordType.Building, "Door");
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        house.References["doors"] = [SyntheticTown.Ref("60-t")];

        var ruinedTpl = SyntheticTown.Rec("70-t", FcsRecordType.SquadTemplate, "RuinedOnly");
        ruinedTpl.Bools["building ruined"] = true;

        var uniqueNpc = SyntheticTown.Rec("75-t", FcsRecordType.Character, "LoneUnique");
        uniqueNpc.Bools["unique"] = true;
        uniqueNpc.References["race"] = [SyntheticTown.Ref("1-t", 100)];
        var uniqueTpl = SyntheticTown.Rec("76-t", FcsRecordType.SquadTemplate, "UniqueHouse");
        uniqueTpl.References["leader"] = [SyntheticTown.Ref("75-t", 1)];
        uniqueTpl.References["faction"] = [SyntheticTown.Ref("21-t")];

        var guestTpl = SyntheticTown.Rec("77-t", FcsRecordType.SquadTemplate, "GuestHouse");
        guestTpl.References["squad"] = [SyntheticTown.Ref("2-t", 2)];
        guestTpl.References["faction"] = [SyntheticTown.Ref("21-t")];

        var playerTown = SyntheticTown.Rec("35-t", FcsRecordType.Town, "Playerville");
        playerTown.References["faction"] = [SyntheticTown.Ref("204-gamedata.base")];
        playerTown.References["residents"] =
        [
            SyntheticTown.Ref("70-t", 1, 100),
            SyntheticTown.Ref("76-t", 1, 100),
            SyntheticTown.Ref("77-t", 1, 100),
        ];
        playerTown.Bools["residents override"] = true;
        playerTown.Floats["size radius"] = 500;
        playerTown.Floats["town radius mult"] = 1;

        var db = PopulationTests.OverrideDb(extra: [door, house, ruinedTpl, uniqueNpc, uniqueTpl, guestTpl, playerTown]);
        var playerPlacements = new[] { new TownPlacement("inst", "35-t", Centre, null) };
        List<TownBuilding> buildings =
        [
            new TownBuilding("h0", "61-t", "h0", Centre + new Vector3(20, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 1, HandleSerial = 1 },
            new TownBuilding("h1", "61-t", "h1", Centre + new Vector3(60, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 2, HandleSerial = 2 },
            new TownBuilding("h2", "61-t", "h2", Centre + new Vector3(100, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 3, HandleSerial = 3 },
        ];
        var states = new PopulationTests.FixedStates();
        var data = PopulationTests.WithStates(
            PopulationData.Create(db, playerPlacements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = buildings }), states);
        var (world, pop) = MakeWorld(data);
        using var _ = world;

        // Pre-claim the unique so uniqueTpl spawns 0 members and must not leak a ghost squad.
        Assert.True(world.Uniques.TryClaim("75-t"));
        world.Uniques.Died("75-t", byPlayer: false);

        Focus(world, Centre, 4);
        // Player town without AllowGuestResidents spawns nothing.
        Assert.Equal(0, pop.PopulateEmptyHomes(world, 0));

        // Grant AllowGuestResidents: ruinedTpl is skipped, uniqueTpl spawns 0 members and is discarded, only guestTpl spawns 1 squad.
        Assert.True(pop.AllowGuestResidents(world, 0, "test.mod", allowed: true));
        Assert.Equal(1, pop.PopulateEmptyHomes(world, 0));
        var spawned = Assert.Single(world.Squads.All, s => s.HomeBuilding is not null);
        Assert.Equal("77-t", spawned.TemplateId);
        Assert.DoesNotContain(world.Squads.All, s => s.Members.Count == 0);
        Assert.True(pop.PoolsOf(0)!.Started);
        Assert.False(pop.PoolsOf(0)!.Ded);
    }
}
