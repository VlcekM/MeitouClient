using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// <see cref="FixtureRegistry.TakeOverBuilding"/> (docs/modding.md "Taking over buildings"): a town building given to the player keeps its
/// contents, its residents move out, and a save keeps both.
/// </summary>
public class BuildingTakeOverTests
{
    /// <summary>
    /// A town of the faction <c>owner</c> with one building and a stock chest in it: a house (function 19) or a shop that is no house.
    /// </summary>
    static (PopulationData Data, TownBuilding Building) Setup(bool house)
    {
        var db = Db(
            Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
            Rec("owner", FcsRecordType.Faction),
            Rec("town", FcsRecordType.Town, r => { r.Ints["type"] = 2; r.References["faction"] = [new("owner", 0, 0, 0)]; }),
            Rec("shell", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = 19),
            Rec("building", FcsRecordType.Building, r => Building(r, house)),
            Rec("door", FcsRecordType.Building),
            Rec("chest", FcsRecordType.Building),
            Rec("ration", FcsRecordType.Item),
            Rec("tenant", FcsRecordType.SquadTemplate),
            Rec("state", FcsRecordType.GamestateBuilding));
        var shell = new TownBuilding("home", "building", "Home", new(100, 0, 100), 0, !house, false, [])
        { LevelState = db.Find("state"), ResidentsTemplate = "tenant" };
        var building = shell with { Fixtures = [Chest(shell)] };
        var data = PopulationData.Create(db, [new TownPlacement("town-instance", "town", building.Position, null)],
            buildings: new Dictionary<string, List<TownBuilding>> { ["town-instance"] = [building] });
        return (data, building);
    }

    /// <summary>
    /// The building record: a door, and the house's function.
    /// </summary>
    static void Building(FcsRecord r, bool house)
    {
        r.Ints["build materials"] = 32;
        r.References["doors"] = [new("door", 0, 0, 0)];
        if (house) r.References["functionality"] = [new("shell", 0, 0, 0)];
    }

    /// <summary>
    /// A 4 x 4 shop stock chest of the building.
    /// </summary>
    static TownFixture Chest(TownBuilding b) => new($"{b.Key}/chest", "chest", false, b.Position, 0)
    { Function = TownBuildings.ShopFunction, StorageWidth = 4, StorageHeight = 4 };

    /// <summary>
    /// A world of the player's faction with the town registered.
    /// </summary>
    static SimWorld World(PopulationData data, IReadOnlyDictionary<string, FcsRecord>? saved = null)
    {
        var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0),
            [new PlayerSystem(), new LockSystem(GameConstants.FromDatabase(data.Db), BodyOptions.Default), new AiSystem(data)]);
        world.Player.Faction = data.PlayerFaction;
        world.Fixtures.Saved = saved;
        world.Fixtures.Items = data.Items;   // as the save loader sets it
        world.Fixtures.RegisterSite(world, data, 0);
        return world;
    }

    /// <summary>
    /// The building's stock chest.
    /// </summary>
    static Fixture ChestOf(SimWorld world, TownBuilding b) => world.Fixtures.OfBuilding(b.Key).Single(f => f.Contents is not null);

    /// <summary>
    /// A squad of the town living in the building and trading from its chest.
    /// </summary>
    static Squad Residents(SimWorld world, PopulationData data, TownBuilding b)
    {
        int owner = data.FactionIndex("owner");
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "tenant", Faction = owner, Town = 0, HomeBuilding = b };
        squad.Shop = Shop.ForBuilding(b, new Trader(0, owner));
        world.Squads.Add(squad);
        return squad;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Taking_over_keeps_the_contents_and_moves_the_residents_out(bool house)
    {
        var (data, building) = Setup(house);
        using var world = World(data);
        var squad = Residents(world, data, building);
        Assert.True(ChestOf(world, building).Contents!.Add(new ItemInstance { Record = "ration" }));

        Assert.True(world.Fixtures.TakeOverBuilding(world, building.Key));

        var chest = ChestOf(world, building);
        Assert.Equal("ration", Assert.Single(chest.Contents!.Items).Record);
        Assert.All(world.Fixtures.OfBuilding(building.Key), f => Assert.Equal(data.PlayerFaction, f.Owner));
        Assert.All(world.Fixtures.OfBuilding(building.Key).Where(f => f.Kind == FixtureKind.Door), d => Assert.NotEqual(DoorMotion.Closed, d.Motion));
        Assert.False(world.Fixtures.IsEmptied(building.Key));
        Assert.Contains(building.Key, world.Fixtures.OwnedProperties(data.PlayerFaction));
        Assert.Null(squad.HomeBuilding);   // no other house of the town is for sale
        Assert.True(squad.MovedOut);
        Assert.Null(squad.Shop!.Building);   // homeless: a squad stock, the goods left in the chest
        Assert.False(world.Fixtures.TakeOverBuilding(world, building.Key));   // the player's already
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_save_keeps_a_taken_over_buildings_owner_and_contents(bool house)
    {
        var (data, building) = Setup(house);
        using var world = World(data);
        Assert.True(ChestOf(world, building).Contents!.Add(new ItemInstance { Record = "ration" }));
        Assert.True(world.Fixtures.TakeOverBuilding(world, building.Key));
        var state = Rec("saved", FcsRecordType.GamestateBuilding);

        Assert.True(world.Fixtures.WriteBuilding(building.Key, state));
        Assert.Equal("204-gamedata.base", state.Strings["owner faction ID"]);
        Assert.True(state.Bools["meitou taken over"]);

        using var loaded = World(data, new Dictionary<string, FcsRecord> { [building.Key] = state });

        Assert.True(loaded.Fixtures.OwnsBuilding(building.Key, data.PlayerFaction));
        Assert.True(loaded.Fixtures.IsTakenOver(building.Key));
        Assert.False(loaded.Fixtures.IsEmptied(building.Key));
        Assert.Equal("ration", Assert.Single(ChestOf(loaded, building).Contents!.Items).Record);
        Assert.All(loaded.Fixtures.OfBuilding(building.Key), f => Assert.Equal(data.PlayerFaction, f.Owner));
    }
}
