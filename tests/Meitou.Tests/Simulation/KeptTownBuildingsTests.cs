using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Non-human building ownership transfers on kept town changes (<see cref="PopulationSystem.ApplyTownVersion(SimWorld, int, string?, bool)"/>)
/// and kept-town building updates (<see cref="PopulationSystem.ApplyTownBuildings"/>).
/// </summary>
public class KeptTownBuildingsTests
{
    static readonly Vector3 Centre = SyntheticTown.Centre;
    static readonly Vector3 Away = new(-50000, 0, -50000);
    static readonly ZoneCoordinate Zone = WorldLayout.ZoneOf(Centre.X, Centre.Z);
    static readonly TownPlacement[] Placements = [new TownPlacement("inst", "30-t", Centre, null)];
    static readonly SaveCaptureOptions Options = new() { Placements = Placements };

    static PopulationData MakeData(IWorldStates states)
    {
        var door = SyntheticTown.Rec("60-t", FcsRecordType.Building, "Door");
        var cageFn = SyntheticTown.Rec("65-t", FcsRecordType.BuildingFunctionality, "CageFn");
        cageFn.Ints["function"] = TownBuildings.CageFunction;
        var cage = SyntheticTown.Rec("66-t", FcsRecordType.Building, "Cage");
        cage.References["functionality"] = [SyntheticTown.Ref("65-t")];

        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        house.References["doors"] = [SyntheticTown.Ref("60-t")];
        house.Filenames["destroyed mesh"] = "ruin.mesh";

        var ruined = SyntheticTown.Rec("70-t", FcsRecordType.SquadTemplate, "Ruined");
        ruined.Bools["building ruined"] = true;

        var standing = SyntheticTown.Rec("71-t", FcsRecordType.SquadTemplate, "Standing");

        // Fresh override town IDs (not colliding with OverrideDb's 51-t): 55-t ruins every non-kept house via default resident.
        var bRuined = SyntheticTown.Rec("55-t", FcsRecordType.Town, "RuinedOverride");
        bRuined.References["faction"] = [SyntheticTown.Ref("21-t")];
        bRuined.References["default resident"] = [SyntheticTown.Ref("70-t")];
        bRuined.Bools["residents override"] = true;
        bRuined.Floats["size radius"] = 500;
        bRuined.Floats["town radius mult"] = 1;

        // 56-t stands up non-kept houses again via standing default resident.
        var bStanding = SyntheticTown.Rec("56-t", FcsRecordType.Town, "StandingOverride");
        bStanding.References["faction"] = [SyntheticTown.Ref("20-t")];
        bStanding.References["default resident"] = [SyntheticTown.Ref("71-t")];
        bStanding.Bools["residents override"] = true;
        bStanding.Floats["size radius"] = 500;
        bStanding.Floats["town radius mult"] = 1;

        var db = PopulationTests.OverrideDb(extra: [door, cageFn, cage, house, ruined, standing, bRuined, bStanding]);
        List<TownBuilding> buildings =
        [
            new TownBuilding("h0", "61-t", "h0", Centre + new Vector3(20, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 1, HandleSerial = 1 },
            new TownBuilding("h1", "61-t", "h1", Centre + new Vector3(60, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 2, HandleSerial = 2 },
            new TownBuilding("h2", "61-t", "h2", Centre + new Vector3(100, 0, 0), 0, false, false, [])
                { Zone = Zone, CanHouse = true, HandleSlot = 3, HandleSerial = 3 },
            new TownBuilding("cage0", "66-t", "cage0", Centre + new Vector3(140, 0, 0), 0, false, false, [])
                { Zone = Zone, HandleSlot = 4, HandleSerial = 4 },
        ];
        var made = PopulationData.Create(db, Placements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = buildings });
        return PopulationTests.WithStates(made, states);
    }

    static (SimWorld World, PopulationSystem Population) MakeWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var std = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 23, PublishSnapshots = false }, walk, std.Systems);
        world.Player.Faction = data.PlayerFaction;
        return (world, world.SystemOf<PopulationSystem>()!);
    }

    static void Focus(SimWorld world, Vector3 at, int ticks)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick });
        world.RunTicks(ticks);
    }

    static SaveBuilder PrepareZoneBase(PopulationData data, string ownerId)
    {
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
            var st = new FcsRecord
                { Type = (int)FcsRecordType.GamestateBuilding, Id = ++next, Name = "0", StringId = b.InstanceId + "-S23" };
            st.Strings["owner faction ID"] = ownerId;
            new Hand((int)FcsRecordType.Building, SaveZone.ContainerIdOf(Zone), 0, b.HandleSlot, b.HandleSerial).Write(st, "handle");
            file.Records.Add(st);
        }
        file.Records.Add(list);
        return builder;
    }

    [Fact]
    public void Keep_residents_transfers_non_human_owners_and_ApplyTownBuildings_updates_only_non_kept_buildings()
    {
        var states = new PopulationTests.FixedStates();
        var data = MakeData(states);
        int oldFaction = data.FactionIndex("20-t");
        int newFaction = data.FactionIndex("21-t");
        var (world, pop) = MakeWorld(data);
        using var _ = world;

        string h0Key = BuildingKey.Of(Zone, "h0");
        string h1Key = BuildingKey.Of(Zone, "h1");
        string h2Key = BuildingKey.Of(Zone, "h2");
        string cageKey = BuildingKey.Of(Zone, "cage0");

        // Visit town and take over h1 for the player.
        Focus(world, Centre, 4);
        Assert.Equal(oldFaction, world.Fixtures.Find(h0Key + "#0")!.Owner);
        Assert.Equal(oldFaction, world.Fixtures.Find(cageKey)!.Owner);
        Assert.True(world.Fixtures.TakeOverBuilding(world, h1Key));

        // Refused while town is loaded, for invalid site, or during parallel phase.
        Assert.False(pop.ApplyTownBuildings(world, 0));
        Assert.False(pop.ApplyTownBuildings(world, -1));
        Assert.False(pop.ApplyTownBuildings(world, 99));

        // Leave town, pre-clone save base with old faction owners, then apply keepResidents takeover to 55-t (ruined default resident).
        Focus(world, Away, 180);
        world.Characters.Phase = TablePhase.Parallel;
        Assert.False(pop.ApplyTownBuildings(world, 0));
        world.Characters.Phase = TablePhase.Inputs;

        var preSwitchBase = PrepareZoneBase(data, "20-t");
        Assert.True(pop.ApplyTownVersion(world, 0, "55-t", keepResidents: true));

        // KeepOffscreen transferred non-human doors/cages/properties to newFaction while sparing player-owned h1 and leaving buildings standing.
        Assert.Equal(newFaction, world.Fixtures.Find(h0Key + "#0")!.Owner);
        Assert.Equal(newFaction, world.Fixtures.Find(h2Key + "#0")!.Owner);
        Assert.Equal(newFaction, world.Fixtures.Find(cageKey)!.Owner);
        Assert.Equal(data.PlayerFaction, world.Fixtures.Find(h1Key + "#0")!.Owner);
        Assert.Empty(world.Fixtures.Ruins);

        // ApplyTownBuildings keeping h0 (occupied): 55-t ruins every non-kept house (so h0 is spared ONLY by keepBuildings), while h2 becomes ruined.
        var keep = new HashSet<string>(StringComparer.Ordinal) { h0Key };
        Assert.True(pop.ApplyTownBuildings(world, 0, keep));

        Assert.False(world.Fixtures.IsDestroyed(data.Sites[0].Buildings.First(b => b.Key == h0Key)));
        Assert.False(world.Fixtures.IsDestroyed(data.Sites[0].Buildings.First(b => b.Key == h1Key)));
        Assert.True(world.Fixtures.IsDestroyed(data.Sites[0].Buildings.First(b => b.Key == h2Key)));
        Assert.Null(world.Fixtures.Find(h2Key + "#0"));   // ruined house lost its doors
        Assert.Equal(newFaction, world.Fixtures.Find(h0Key + "#0")!.Owner);
        Assert.Equal(data.PlayerFaction, world.Fixtures.Find(h1Key + "#0")!.Owner);
        Assert.Equal(newFaction, world.Fixtures.Find(cageKey)!.Owner);

        // Save over the pre-switch PreparedBase and reload: transferred owners, player house, h0 spared by keepBuildings, and h2 ruin all persist.
        string root = Temp("kept-buildings");
        try
        {
            string dir = Path.Combine(root, QuickSave.Name);
            var save = SaveCapture.Capture(world, data, new SaveClock(1, 14, 0), null, Options, preSwitchBase);
            var written = HeldSave.BuildingStates(save);
            Assert.Equal("21-t", written[h0Key].Strings["owner faction ID"]);
            Assert.Equal("21-t", written[cageKey].Strings["owner faction ID"]);
            Assert.Equal(data.FactionRecord(data.PlayerFaction).Id, written[h1Key].Strings["owner faction ID"]);
            Assert.True(written[h2Key].Bools["destroyed"]);
            Assert.False(written[h0Key].Bools.GetValueOrDefault("destroyed"));
            save.Write(dir);

            var data2 = MakeData(states);
            var (world2, pop2) = MakeWorld(data2);
            using var __ = world2;
            var loaded = SaveLoader.Load(world2, SaveGame.Load(dir), data2, new SaveLoadOptions { ApplyRelations = false });
            world2.Fixtures.RegisterSite(world2, data2, 0);

            Assert.Equal(newFaction, world2.Fixtures.Find(h0Key + "#0")!.Owner);
            Assert.Equal(newFaction, world2.Fixtures.Find(cageKey)!.Owner);
            Assert.Equal(data2.PlayerFaction, world2.Fixtures.Find(h1Key + "#0")!.Owner);
            Assert.False(world2.Fixtures.IsDestroyed(data2.Sites[0].Buildings.First(b => b.Key == h0Key)));
            Assert.False(world2.Fixtures.IsDestroyed(data2.Sites[0].Buildings.First(b => b.Key == h1Key)));
            Assert.True(world2.Fixtures.IsDestroyed(data2.Sites[0].Buildings.First(b => b.Key == h2Key)));

            // Switching to standing override 56-t + ApplyTownBuildings stands ruined h2 back up and re-registers its door under oldFaction,
            // without mutating the loaded save's FcsRecord dictionary in place.
            var origSavedRecord = world2.Fixtures.Saved![h0Key];
            Assert.True(pop2.ApplyTownVersion(world2, 0, "56-t", keepResidents: true));
            Assert.Equal("21-t", origSavedRecord.Strings["owner faction ID"]);   // cloned, not mutated in place
            Assert.True(pop2.ApplyTownBuildings(world2, 0, keep));
            Assert.False(world2.Fixtures.IsDestroyed(data2.Sites[0].Buildings.First(b => b.Key == h2Key)));
            Assert.Equal(oldFaction, world2.Fixtures.Find(h2Key + "#0")!.Owner);   // stood-up house door re-registered under new owner
            Assert.Equal(oldFaction, world2.Fixtures.Find(h0Key + "#0")!.Owner);
            Assert.Equal(data2.PlayerFaction, world2.Fixtures.Find(h1Key + "#0")!.Owner);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
