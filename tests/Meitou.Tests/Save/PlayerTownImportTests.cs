using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Population;
using Meitou.Tests.Bodies;
using Meitou.Tests.Simulation;
using Xunit;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// Player-town save import rules (docs/formats/save.md "Towns").
/// </summary>
public class PlayerTownImportTests
{
    /// <summary>
    /// The player faction id used in the synthetic saves.
    /// </summary>
    const string Player = "204-gamedata.base";
    /// <summary>
    /// A different faction whose towns must remain untouched.
    /// </summary>
    const string Foreign = "20-t";

    /// <summary>
    /// An empty headless world on flat walkable ground.
    /// </summary>
    static SimWorld World()
    {
        // The synthetic "building" record is a house (an interior), so it counts for its town's centre.
        var house = new FcsRecord { StringId = "building", Flags = 0x10, Name = "House", RecordType = FcsRecordType.Building };
        house.References["interior"] = [new FcsReference("interior-t", 0, 0, 0)];
        var file = new FcsFile();
        file.Records.Add(house);
        var db = new GameDatabase();
        db.Apply(file, "houses.mod");
        var construction = new ConstructionSystem(db, BodyFixtures.BaseGame, BodyOptions.Default, new ItemFactory(db, BodyFixtures.BaseGame), [], "",
            new ConstructionSettings());
        return new SimWorld(new WorldSettings { Seed = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 300), [construction]);
    }

    /// <summary>
    /// A complete synthetic player building assigned to the given outpost number.
    /// </summary>
    static BuildSite Site(string id, Vector3 position, int town) => new()
    {
        Id = id,
        Record = "building",
        Position = position,
        Town = town,
        Owner = 7,
        Materials = [],
        Target = 1,
        Rate = 1,
        Complete = true,
    };

    /// <summary>
    /// Builds a synthetic outpost instance list linked to the supplied states.
    /// </summary>
    static (SaveGame Save, FcsRecord InstanceList) SaveWithInstances(params (string Id, Vector3 Position, SaveTown[] States)[] towns)
    {
        var builder = new SaveBuilder(7);
        var list = new FcsRecord { Type = (int)FcsRecordType.GamestateTownInstanceList, StringId = "towns" };
        foreach (var (id, position, states) in towns)
        {
            var instance = new FcsInstance { Id = id, Target = PlayerTown.Template, Position = position };
            instance.States.AddRange(states.Select(s => s.Record.StringId));
            list.Instances.Add(instance);
        }
        builder.Game.TownInstanceList = list;
        return (builder.Game, list);
    }

    /// <summary>
    /// Adds a town state with explicit ownership, handle, public flag and optional radius.
    /// </summary>
    static SaveTown Town(SaveBuilder builder, string name, string instance, string faction, Hand handle, bool publicTown = true, float? overrideRadius = null)
    {
        var town = builder.AddTown(name, instance, faction, isNest: false, zone: null, hand: handle);
        town.Record.Bools["public"] = publicTown;
        town.Record.Bools["discovered"] = true;
        if (overrideRadius is { } radius) town.Record.Floats["override"] = radius;
        return town;
    }

    /// <summary>
    /// NPC-town, missing and normalized-away player-town handles map to town zero across saves without a custom unresolved flag.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    public void Non_outpost_building_handles_round_trip_as_town_zero(bool unresolved, bool removedOutpost)
    {
        var builder = new SaveBuilder(7);
        var handle = new Hand((int)FcsRecordType.Town, 4, 55, 2, 9);

        var record = new FcsRecord { StringId = "building", RecordType = FcsRecordType.Building };
        var db = new GameDatabase();
        var file = new FcsFile();
        file.Records.Add(record);
        db.Apply(file, "test.mod");
        using (var source = World())
        {
            source.Buildings.Add(Site("1-zone16.16-INGAME", Vector3.Zero, 0));
            BuildingSave.Write(builder.Game, source, Player);
        }
        if (!unresolved) Town(builder, "Town state NPC", "npc", Foreign, handle);
        if (removedOutpost)
        {
            var first = Town(builder, "Town state Removed", "removed", Player, handle);
            var second = Town(builder, "Town state Survivor", "survivor", Player, new Hand((int)FcsRecordType.Town, 5, 56, 2, 10));
            var (_, list) = SaveWithInstances(("removed", Vector3.Zero, [first]), ("survivor", new Vector3(100, 300, 0), [second]));
            builder.Game.TownInstanceList = list;
        }
        var state = Assert.Single(builder.Game.Zones.Values).BuildingStates.Single();
        handle.Write(state, "town");
        state.Bools["meitou unresolved town"] = true;
        using var world = World();
        BuildingSave.Read(builder.Game, world, db, Player, 7);
        Assert.Equal(0, Assert.Single(world.Buildings.All).Town);

        BuildingSave.Write(builder.Game, world, Player);
        using var reloaded = World();
        BuildingSave.Read(builder.Game, reloaded, db, Player, 7);
        Assert.Equal(0, Assert.Single(reloaded.Buildings.All).Town);
        Assert.False(state.Bools.ContainsKey("meitou unresolved town"));
    }

    /// <summary>
    /// NO_TOWN is a fixed live handle, including in a new save with no faction-less level buildings carrying it.
    /// </summary>
    [Fact]
    public void The_canonical_no_town_handle_round_trips_without_a_non_player_carrier()
    {
        var builder = new SaveBuilder(7);
        var db = new GameDatabase();
        var file = new FcsFile();
        file.Records.Add(new FcsRecord { StringId = "building", RecordType = FcsRecordType.Building });
        db.Apply(file, "test.mod");
        using (var source = World())
        {
            var site = Site("1-zone16.16-INGAME", new Vector3(100, 300, 100), 0);
            site.ForeignTown = Hand.NoTown;
            site.InNoTown = true;
            source.Buildings.Add(site);
            BuildingSave.Write(builder.Game, source, Player);
        }

        using var world = World();
        Assert.Equal(1, BuildingSave.Read(builder.Game, world, db, Player, 7));
        var read = Assert.Single(world.Buildings.All);

        Assert.Equal(0, read.Town);
        Assert.Equal(Hand.NoTown, read.ForeignTown);
        Assert.True(read.InNoTown);
        BuildingSave.Write(builder.Game, world, Player);
        var state = Assert.Single(builder.Game.Zones.Values).BuildingStates.Single();
        Assert.Equal(Hand.NoTown, Hand.Read(state, "town"));
    }

    /// <summary>
    /// All states linked by id or instance keep the live public/radius values after writing and both town-load passes.
    /// </summary>
    [Theory]
    [InlineData(true)]
    public void Multiple_town_states_round_trip_the_live_public_flag_and_radius(bool includePopulation)
    {
        var builder = new SaveBuilder(7);
        var first = Town(builder, "Town state First Camp", "merged", Player, Hand.Null, false);
        var second = Town(builder, "Town state ", "merged", Player, new Hand(13, 6, 57, 3, 11), true, 2800);
        var (_, list) = SaveWithInstances(("merged", new Vector3(100, 300, 200), [first, second]));
        builder.Game.TownInstanceList = list;
        var third = Town(builder, "Town state ", "merged", Player, Hand.Null, true, 2800);
        var db = SyntheticTown.Database();
        var population = includePopulation ? PopulationData.Create(db, []) : null;
        using var world = World();
        BuildingSave.Read(builder.Game, world, db, Player, 7, population);
        var town = Assert.Single(world.Buildings.Towns);
        town.Public = false;
        town.Override = 3400;

        BuildingSave.Write(builder.Game, world, Player);
        using var reloaded = World();
        BuildingSave.Read(builder.Game, reloaded, db, Player, 7, population);
        var restored = Assert.Single(reloaded.Buildings.Towns);
        Assert.False(restored.Public);
        Assert.Equal(3400, restored.Override);
        Assert.All(new[] { first, second, third }, state =>
        {
            Assert.False(state.Record.Bools["public"]);
            Assert.Equal(3400, state.Record.Floats["override"]);
        });
    }

    /// <summary>
    /// A level placement can resolve a player-town state even when the save has no outpost instance list.
    /// </summary>
    [Fact]
    public void A_player_level_town_is_imported_without_a_town_instance_list()
    {
        // Catches losing a player outpost when the save has only a level-town state and PopulationData supplies its site.
        var db = SyntheticTown.Database();
        var data = PopulationData.Create(db, [new TownPlacement("level-outpost", "30-t", SyntheticTown.Centre, null)]);
        var builder = new SaveBuilder(7);
        var state = Town(builder, "Town state Level Camp", "level-outpost", Player, new Hand((int)FcsRecordType.Town, 8, 58, 4, 12), false, 1900);

        using var world = World();
        BuildingSave.Read(builder.Game, world, db, Player, 7, data);
        var town = Assert.Single(world.Buildings.Towns);
        Assert.Equal(("Level Camp", SyntheticTown.Centre, 7, false, 1900f), (town.Name, town.Position, town.Owner, town.Public, town.Override));
    }

    /// <summary>
    /// A removed outpost's number is never given to a later outpost.
    /// </summary>
    [Fact]
    public void A_removed_outposts_number_is_not_reused()
    {
        // Catches CampaignTown.OfPlayer(number) in AI state pointing at a different, later outpost.
        using var world = World();
        world.Buildings.AddTown(Vector3.Zero, 7);
        var last = world.Buildings.AddTown(new Vector3(9000, 300, 0), 7);
        ConstructionSystem.ReassessTown(world, last);
        Assert.Single(world.Buildings.Towns);

        Assert.Equal(3, world.Buildings.AddTown(new Vector3(20000, 300, 0), 7).Number);
    }

    /// <summary>
    /// The full runtime name takes precedence over its record label and survives a rename and reload.
    /// </summary>
    [Fact]
    public void Runtime_town_name_survives_a_rename_round_trip()
    {
        var builder = new SaveBuilder(7);
        var state = Town(builder, "Town state Stale label", "camp", Player, new Hand(13, 4, 55, 2, 9));
        state.Record.Strings["name"] = "Runtime name";
        var (_, list) = SaveWithInstances(("camp", new Vector3(100, 300, 200), [state]));
        builder.Game.TownInstanceList = list;
        using var world = World();
        BuildingSave.Read(builder.Game, world, new GameDatabase(), Player, 7);
        var town = Assert.Single(world.Buildings.Towns);
        Assert.Equal("Runtime name", town.Name);
        town.Name = "Renamed camp";

        BuildingSave.Write(builder.Game, world, Player);

        Assert.Equal("Renamed camp", state.Record.Strings["name"]);
        state.Record.Name = "Town state Another stale label";
        using var reloaded = World();
        BuildingSave.Read(builder.Game, reloaded, new GameDatabase(), Player, 7);
        Assert.Equal("Renamed camp", Assert.Single(reloaded.Buildings.Towns).Name);
    }
}
