using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// A town override's reset of its zone's buildings (docs/game/factions-squads-towns.md "Town overrides"), live and through a save.
/// </summary>
public class TownOverrideSaveTests
{
    static readonly ZoneCoordinate Zone = WorldLayout.ZoneOf(SyntheticTown.Centre.X, SyntheticTown.Centre.Z);
    static readonly Vector3 HouseAt = SyntheticTown.Centre + new Vector3(0, 0, 50), ShedAt = SyntheticTown.Centre + new Vector3(50, 0, 0);
    static readonly string HouseKey = BuildingKey.Of(Zone, "house"), ShedKey = BuildingKey.Of(Zone, "shed");
    static readonly TownPlacement[] Placements = [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null)];
    static readonly SaveCaptureOptions Options = new() { Placements = Placements };

    /// <summary>
    /// The override town with a house of one door and a shed with no fixtures, both in the town's zone; B takes over when 91 and 92 hold.
    /// </summary>
    static PopulationData Data(IWorldStates states)
    {
        var door = SyntheticTown.Rec("60-t", FcsRecordType.Building, "Door");
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        house.References["doors"] = [SyntheticTown.Ref("60-t")];
        var shed = SyntheticTown.Rec("62-t", FcsRecordType.Building, "Shed");
        var db = PopulationTests.OverrideDb(extra: [door, house, shed]);
        List<TownBuilding> buildings =
        [
            new TownBuilding("house", "61-t", "house", HouseAt, 0, false, false, []) { Zone = Zone },
            new TownBuilding("shed", "62-t", "shed", ShedAt, 0, false, false, []) { Zone = Zone },
        ];
        var made = PopulationData.Create(db, Placements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = buildings });
        return PopulationTests.WithStates(made, states);
    }

    static SimWorld World(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        return new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, walk,
            SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Player | StandardParts.Movement,
                    new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 }).Systems);
    }

    static void Focus(SimWorld world, Vector3 at, int ticks)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick });
        world.RunTicks(ticks);
    }

    /// <summary>
    /// A state as an old save holds it: the house's door locked at 77, both buildings the old faction's, the shed destroyed.
    /// </summary>
    static FcsRecord Stale(string stringId, bool house)
    {
        var state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Name = "0", StringId = stringId };
        state.Strings["owner faction ID"] = "20-t";
        if (house) (state.Ints["lock lvl0"], state.Bools["locked0"]) = (77, true);
        else state.Bools["destroyed"] = true;
        return state;
    }

    [Fact]
    public void A_replaced_town_resets_its_zone_buildings_to_the_level_and_a_save_keeps_them_so()
    {
        var states = new PopulationTests.FixedStates();
        var data = Data(states);
        int others = data.FactionIndex("21-t");
        using var a = World(data);
        a.Fixtures.Saved = new Dictionary<string,
                FcsRecord> { [HouseKey] = Stale("house-S23", house: true), [ShedKey] = Stale("shed-S23", house: false) };

        // First visit: no override qualifies; the house takes its saved state.
        Focus(a, SyntheticTown.Centre, 2);
        var door = a.Fixtures.Find(HouseKey + "#0")!;

        Assert.Equal((77, true, data.FactionIndex("20-t")), (door.Lock!.Level, door.Lock.Locked, door.Owner));

        // B takes over at the next load: the house is the level's again (a fresh roll, unlocked), the new faction's.
        Focus(a, new Vector3(-50000, 0, -50000), 180);   // the block's 4 s, then the 1 s grace
        states.Holding.UnionWith(["91-t", "92-t"]);
        Focus(a, SyntheticTown.Centre, 2);

        Assert.Equal("51-t", data.Sites[0].Replacement?.Id);

        door = a.Fixtures.Find(HouseKey + "#0")!;

        Assert.Equal((false, others), (door.Lock!.Locked, door.Owner));
        Assert.NotEqual(77, door.Lock.Level);

        // A save made over the old records writes the reset into them, the shed's too, which has no fixture to write.
        var builder = SaveCapture.PrepareBase(data, null, Options);
        if (!builder.Game.Zones.TryGetValue(Zone, out var saveZone))
            builder.Game.Zones[Zone] = saveZone = new SaveZone(Zone, new SaveFile());
        var file = saveZone.File;
        int next = Math.Max(file.Data.NextId, file.Records.Count == 0 ? 0 : file.Records.Max(r => r.Id)) + 1;
        var list = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Id = next, Name = "0", StringId = WorldLevelData.BuildingListId };
        foreach (var (id, target, at) in new[] { ("house", "61-t", HouseAt), ("shed", "62-t", ShedAt) })
        {
            var instance = new FcsInstance { Id = id, Target = target, Position = at };
            instance.States.Add(id + "-S23");
            list.Instances.Add(instance);
            var state = Stale(id + "-S23", id == "house");
            state.Id = ++next;
            file.Records.Add(state);
        }
        file.Records.Add(list);
        var save = SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null, Options, builder);
        var written = HeldSave.BuildingStates(save);

        Assert.Equal(("21-t", false, false),
                (written[HouseKey].Strings["owner faction ID"], written[HouseKey].Bools["locked0"], written[HouseKey].Ints["lock lvl0"] == 77));
        Assert.Equal(("21-t", false), (written[ShedKey].Strings["owner faction ID"], written[ShedKey].Bools["destroyed"]));

        // Loaded: B is back in place and the house is the new faction's.
        string folder = Path.Combine(Temp("override"), QuickSave.Name);
        try
        {
            save.Write(folder);
            data.ClearReplacements();
            using var b = World(data);
            SaveLoader.Load(b, SaveGame.Load(folder), data);

            Assert.Equal("51-t", data.Sites[0].Replacement?.Id);

            b.Fixtures.RegisterSite(b, data, 0);

            Assert.Equal(others, b.Fixtures.Find(HouseKey + "#0")!.Owner);
            Assert.Equal("21-t", b.Fixtures.Saved![ShedKey].Strings["owner faction ID"]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    /// <summary>
    /// Five houses with a door and a destroyed mesh, the last two in the next zone; B's default resident is a ruined template
    /// (docs/game/buildings-production.md "Ruined by residents"), its one resident entry takes a house.
    /// </summary>
    static (PopulationData Data, List<TownBuilding> Houses) RuinData(IWorldStates states)
    {
        var door = SyntheticTown.Rec("60-t", FcsRecordType.Building, "Door");
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        house.References["doors"] = [SyntheticTown.Ref("60-t")];
        house.Filenames["destroyed mesh"] = "ruin.mesh";
        var ruined = SyntheticTown.Rec("70-t", FcsRecordType.SquadTemplate, "Ruined");
        ruined.Bools["building ruined"] = true;
        var b = new FcsRecord { StringId = "51-t", Flags = 0x11, Name = "B (override)", RecordType = FcsRecordType.Town };
        b.References["default resident"] = [SyntheticTown.Ref("70-t")];
        var db = PopulationTests.OverrideDb(extra: [door, house, ruined, b]);
        var next = new ZoneCoordinate(Zone.X + 1, Zone.Y);
        var houses = Enumerable.Range(0,
                5).Select(i => new TownBuilding($"h{i}", "61-t", $"h{i}", SyntheticTown.Centre + new Vector3(40 * i, 0, 50), 0, false, false, [])
            { Zone = i >= 3 ? next : Zone, CanHouse = true }).ToList();
        var made = PopulationData.Create(db, Placements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = houses });
        return (PopulationTests.WithStates(made, states), houses);
    }

    [Fact]
    public void A_replaced_towns_ruined_residents_ruin_their_homes_in_and_out_of_its_zone_and_a_save_keeps_them()
    {
        var states = new PopulationTests.FixedStates();
        var (data, houses) = RuinData(states);
        using var a = World(data);
        Focus(a, SyntheticTown.Centre, 2);

        Assert.Empty(a.Fixtures.Ruins);

        // B takes over: every house but the one its resident entry takes is a ruin, without its door, in the next zone too.
        Focus(a, new Vector3(-50000, 0, -50000), 180);
        states.Holding.UnionWith(["91-t", "92-t"]);
        Focus(a, SyntheticTown.Centre, 2);

        Assert.Equal(4, a.Fixtures.Ruins.Count);
        Assert.Contains(a.Fixtures.Ruins, r => r.Building.Zone != Zone);

        foreach (var h in houses) Assert.Equal(!a.Fixtures.IsDestroyed(h), a.Fixtures.Find(h.Key + "#0") is not null);

        // Saved and loaded: the same ruins.
        var options = new SaveCaptureOptions { Placements = Placements };
        var save = SaveCapture.Capture(a, data, new SaveClock(3, 7, 45), null, options, SaveCapture.PrepareBase(data, null, options));
        string folder = Path.Combine(Temp("override-ruins"), QuickSave.Name);
        try
        {
            save.Write(folder);
            data.ClearReplacements();
            using var b = World(data);
            SaveLoader.Load(b, SaveGame.Load(folder), data);

            Assert.Equal(a.Fixtures.Ruins.Select(r => r.Building.Key).Order(), b.Fixtures.Ruins.Select(r => r.Building.Key).Order());

            b.Fixtures.RegisterSite(b, data, 0);
            foreach (var h in houses) Assert.Equal(!b.Fixtures.IsDestroyed(h), b.Fixtures.Find(h.Key + "#0") is not null);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    [Fact]
    public void A_house_taken_over_after_its_town_was_replaced_keeps_its_new_furniture_and_owner()
    {
        var states = new PopulationTests.FixedStates();
        var (data, buildings) = TakeOverData(states, levelRuin: false, levelFurnished: false);
        int player = data.PlayerFaction;
        using var a = World(data);
        a.Player.Faction = player;
        Focus(a, SyntheticTown.Centre, 2);
        Focus(a, new Vector3(-50000, 0, -50000), 180);
        states.Holding.UnionWith(["91-t", "92-t"]);
        Focus(a, SyntheticTown.Centre, 2);

        foreach (var h in buildings) Assert.True(a.Fixtures.TakeOverBuilding(a, h.Key));

        // Still listed: the host shows the new furniture, not the level's.
        Assert.Contains(a.Fixtures.Ruins, r => r.Building.Key == HouseKey);

        using var b = SaveAndLoadWithItem(a, data, buildings, "override-taken");

        Assert.Single(Coffer(b).Contents!.Items);
        Assert.All(buildings, h => Assert.True(b.Fixtures.OwnsBuilding(h.Key, player), h.Key));
    }

    [Fact]
    public void A_house_taken_over_after_its_new_faction_refurnished_it_keeps_each_items_container_after_a_load()
    {
        var states = new PopulationTests.FixedStates();
        var (data, buildings) = TakeOverData(states, levelRuin: false, levelFurnished: false, factionSwap: true);
        using var a = World(data);
        a.Player.Faction = data.PlayerFaction;
        Focus(a, SyntheticTown.Centre, 2);
        Focus(a, new Vector3(-50000, 0, -50000), 180);
        states.Holding.UnionWith(["91-t", "92-t"]);
        Focus(a, SyntheticTown.Centre, 2);
        Assert.True(a.Fixtures.TakeOverBuilding(a, HouseKey));

        // The new faction has no chest: the coffer is the house's first container, the item's, after one load and after two.
        using var b = SaveAndLoadWithItem(a, data, buildings, "override-swapped");
        Assert.Single(Coffer(b).Contents!.Items);

        using var c = SaveAndLoad(b, data, buildings, "override-swapped-again");
        Assert.Single(Coffer(c).Contents!.Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_level_ruin_stood_up_and_taken_over_keeps_its_furniture(bool byTownChange)
    {
        // A mod stands it up with the level file's layout, or the town's new residents do with theirs.
        var states = new PopulationTests.FixedStates();
        var (data, buildings) = TakeOverData(states, levelRuin: true, levelFurnished: !byTownChange);
        using var a = World(data);
        a.Player.Faction = data.PlayerFaction;
        Focus(a, SyntheticTown.Centre, 2);
        if (byTownChange)
        {
            Focus(a, new Vector3(-50000, 0, -50000), 180);
            states.Holding.UnionWith(["91-t", "92-t"]);
            Focus(a, SyntheticTown.Centre, 2);
        }
        else Assert.True(a.Fixtures.SetRuined(a, HouseKey, false));

        Assert.True(a.Fixtures.TakeOverBuilding(a, HouseKey));

        using var b = SaveAndLoadWithItem(a, data, buildings, "level-ruin-taken");

        Assert.Single(Coffer(b).Contents!.Items);
    }

    [Fact]
    public void A_replaced_towns_ruined_home_a_mod_stood_up_stands_after_a_load()
    {
        var states = new PopulationTests.FixedStates();
        var (data, houses) = RuinData(states);
        using var a = World(data);
        Focus(a, SyntheticTown.Centre, 2);
        Focus(a, new Vector3(-50000, 0, -50000), 180);
        states.Holding.UnionWith(["91-t", "92-t"]);
        Focus(a, SyntheticTown.Centre, 2);

        // One ruined house in the town's zone and one in the next zone.
        TownBuilding[] stood =
        [
            houses.First(h => h.Zone == Zone && a.Fixtures.IsDestroyed(h)),
            houses.First(h => h.Zone != Zone && a.Fixtures.IsDestroyed(h)),
        ];

        foreach (var h in stood) Assert.True(a.Fixtures.SetRuined(a, h.Key, false));

        using var b = SaveAndLoad(a, data, houses, "override-stood");

        Assert.All(stood, h => Assert.NotNull(b.Fixtures.Find(h.Key + "#0")));
        Assert.Equal(2, b.Fixtures.Ruins.Count(r => r.Destroyed));
    }

    /// <summary>
    /// The one container of the house.
    /// </summary>
    static Fixture Coffer(SimWorld world) => Assert.Single(world.Fixtures.OfBuilding(HouseKey), f => f.Contents is not null);

    /// <summary>
    /// <see cref="SaveAndLoad"/> with an item put in the house's coffer first.
    /// </summary>
    static SimWorld SaveAndLoadWithItem(SimWorld world, PopulationData data, List<TownBuilding> buildings, string name)
    {
        Assert.True(Coffer(world).Contents!.Add(data.Items.Create("70-t")!));

        return SaveAndLoad(world, data, buildings, name);
    }

    /// <summary>
    /// Saves over zone files that list <paramref name="buildings"/>, as a save of a visited town does, and loads that into a new world with the
    /// town registered.
    /// </summary>
    static SimWorld SaveAndLoad(SimWorld world, PopulationData data, List<TownBuilding> buildings, string name)
    {
        var builder = SaveCapture.PrepareBase(data, null, Options);
        ListBuildings(builder, buildings);
        var save = SaveCapture.Capture(world, data, new SaveClock(3, 7, 45), null, Options, builder);
        string folder = Path.Combine(Temp(name), QuickSave.Name);
        try
        {
            save.Write(folder);
            data.ClearReplacements();
            var loaded = World(data);
            SaveLoader.Load(loaded, SaveGame.Load(folder), data);
            loaded.Fixtures.RegisterSite(loaded, data, 0);
            return loaded;
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    /// <summary>
    /// Adds each building's building-list entry and empty building state to its zone file.
    /// </summary>
    static void ListBuildings(SaveBuilder builder, List<TownBuilding> buildings)
    {
        foreach (var group in buildings.GroupBy(h => h.Zone))
        {
            if (!builder.Game.Zones.TryGetValue(group.Key, out var saveZone))
                builder.Game.Zones[group.Key] = saveZone = new SaveZone(group.Key, new SaveFile());
            var file = saveZone.File;
            int next = Math.Max(file.Data.NextId, file.Records.Count == 0 ? 0 : file.Records.Max(r => r.Id)) + 1;
            var list = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Id = next, Name = "0", StringId = WorldLevelData.BuildingListId };
            foreach (var h in group)
            {
                var instance = new FcsInstance { Id = h.InstanceId, Target = h.BuildingId, Position = h.Position };
                instance.States.Add(h.InstanceId + "-S23");
                list.Instances.Add(instance);
                var state = new FcsRecord
                    { Type = (int)FcsRecordType.GamestateBuilding, Id = ++next, Name = "0", StringId = h.InstanceId + "-S23" };
                file.Records.Add(state);
            }

            file.Records.Add(list);
        }
    }

    /// <summary>
    /// <see cref="Data"/> with a house that can be lived in, which its new residents furnish with a coffer; <paramref name="levelRuin"/>: the
    /// level file has it destroyed; <paramref name="levelFurnished"/>: the level file names that layout; <paramref name="factionSwap"/>: the layout
    /// has a chest before the coffer, which the new faction's building swaps leave out.
    /// </summary>
    static (PopulationData Data, List<TownBuilding> Buildings) TakeOverData(IWorldStates states, bool levelRuin, bool levelFurnished,
        bool factionSwap = false)
    {
        var door = SyntheticTown.Rec("60-t", FcsRecordType.Building, "Door");
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        house.References["doors"] = [SyntheticTown.Ref("60-t")];
        house.Filenames["destroyed mesh"] = "ruin.mesh";
        var shed = SyntheticTown.Rec("62-t", FcsRecordType.Building, "Shed");
        var coffer = SyntheticTown.Rec("63-t", FcsRecordType.Building, "Coffer");
        coffer.Bools["has inventory"] = true;
        var layout = SyntheticTown.Rec("65-t", FcsRecordType.InstanceCollection, "Furnished");
        layout.Strings["associated building"] = "61-t";
        var chest = SyntheticTown.Rec("64-t", FcsRecordType.Building, "Chest");
        chest.Bools["has inventory"] = true;
        var noChest = SyntheticTown.Rec("67-t", FcsRecordType.BuildingsSwap, "No chest");
        noChest.References["to replace"] = [SyntheticTown.Ref("64-t")];
        if (factionSwap) layout.Instances.Add(new FcsInstance { Id = "0", Target = "64-t" });
        layout.Instances.Add(new FcsInstance { Id = "1", Target = "63-t" });
        var level = SyntheticTown.Rec("66-t", FcsRecordType.GamestateBuilding, "0");
        level.Bools["destroyed"] = levelRuin;
        if (levelFurnished) level.Strings["interior layout name"] = "Furnished";
        var residents = new FcsRecord { StringId = "12-t", Flags = 0x11, Name = "Faction folk", RecordType = FcsRecordType.SquadTemplate };
        residents.Strings["layout interior"] = "Furnished";
        var db = PopulationTests.OverrideDb(items: true, extra: [door, house, shed, coffer, chest, noChest, layout, level, residents]);
        if (factionSwap) db.Find("21-t")!.ReferenceList("buildings replacements")["67-t"] = default;
        var placement = new BuildingPlacement(Zone, "house", "61-t", HouseAt, Quaternion.Identity, "66-t", HouseAt.Y) { Key = HouseKey };
        List<TownBuilding> buildings =
        [
            new TownBuilding("house", "61-t", "house", HouseAt, 0, false, false, [])
            {
                Zone = Zone, CanHouse = true, HasInterior = true, Destroyed = levelRuin, LevelState = db.Find("66-t"),
                Resolved = new ResolvedBuilding(placement, db.Find("61-t")!, HouseAt, levelRuin),
                InteriorLayouts = new HashSet<string> { "Furnished" },
            },
            // Its id has a placed building's pattern, as some level buildings' do.
            new TownBuilding($"1-zone{Zone.X}.{Zone.Y}-INGAME", "62-t", "shed", ShedAt, 0, false, false, []) { Zone = Zone },
        ];
        var made = PopulationData.Create(db, Placements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = buildings });
        var data = PopulationTests.WithStates(made, states);
        data.Layouts = new BuildingLayouts(db, db);
        data.Layouts.UseSwaps(BuildingSwaps.From(db), new Dictionary<string, string>());
        data.Swaps = new TownSwaps(db, new WorldLevelData(), data.Layouts, (x, z) => SyntheticTown.Ground((float)x, (float)z));
        return (data, buildings);
    }
}
