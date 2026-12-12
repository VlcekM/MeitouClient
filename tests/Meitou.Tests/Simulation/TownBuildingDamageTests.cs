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
/// <see cref="FixtureRegistry.DamageBuilding"/>, <see cref="FixtureRegistry.SetRuined"/> and <see cref="ITownBuildingObserver"/> (docs/modding.md
/// "Damaging town buildings"): a code mod wears a town building down to a ruin and stands it up again, the observers hear of it, and a save keeps
/// the condition.
/// </summary>
public class TownBuildingDamageTests
{
    /// <summary>
    /// A system that records what it hears.
    /// </summary>
    sealed class Recorder : ITownBuildingObserver
    {
        /// <summary>
        /// The damages heard, in order.
        /// </summary>
        public List<TownBuildingDamage> Damages { get; } = [];

        /// <summary>
        /// The ruin changes heard, in order.
        /// </summary>
        public List<TownBuildingRuin> Ruins { get; } = [];

        /// <summary>
        /// Records a damage.
        /// </summary>
        public void BuildingDamaged(SimWorld world, in TownBuildingDamage damage) => Damages.Add(damage);

        /// <summary>
        /// Records a ruin change.
        /// </summary>
        public void BuildingRuinChanged(SimWorld world, in TownBuildingRuin ruin) => Ruins.Add(ruin);
    }

    /// <summary>
    /// A town of the faction <c>owner</c> with two buildings with a door: a house (function 19, for sale) with a destroyed mesh and a shop stock
    /// chest, a ruin in the level file when <paramref name="levelRuin"/>, and a shack without a destroyed mesh.
    /// </summary>
    static (PopulationData Data, TownBuilding House, TownBuilding Shack) Setup(bool levelRuin = false)
    {
        var db = Db(
            Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
            Rec("owner", FcsRecordType.Faction),
            Rec("town", FcsRecordType.Town, r => { r.Ints["type"] = 2; r.References["faction"] = [new("owner", 0, 0, 0)]; }),
            Rec("shell", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = 19),
            Rec("house", FcsRecordType.Building, r => Building(r, "ruin.mesh")),
            Rec("shack", FcsRecordType.Building, r => Building(r, null)),
            Rec("door", FcsRecordType.Building),
            Rec("chest", FcsRecordType.Building),
            Rec("state", FcsRecordType.GamestateBuilding));
        var shell = new TownBuilding("house-1", "house", "House", new(100, 0, 100), 0, true, false, [])
        { LevelState = db.Find("state"), Destroyed = levelRuin };
        var house = shell with { Fixtures = [Chest(shell)] };
        var shack = new TownBuilding("shack-1", "shack", "Shack", new(140, 0, 100), 0, false, false, []);
        var data = PopulationData.Create(db, [new TownPlacement("town-instance", "town", house.Position, null)],
            buildings: new Dictionary<string, List<TownBuilding>> { ["town-instance"] = [house, shack] });
        return (data, house, shack);
    }

    /// <summary>
    /// A building record with a door and, when given, a destroyed mesh.
    /// </summary>
    static void Building(FcsRecord r, string? destroyedMesh)
    {
        r.Ints["build materials"] = 32;
        r.References["doors"] = [new("door", 0, 0, 0)];
        if (destroyedMesh is null) return;

        r.Filenames["destroyed mesh"] = destroyedMesh;
        r.References["functionality"] = [new("shell", 0, 0, 0)];
    }

    /// <summary>
    /// A 4 x 4 shop stock chest of the building.
    /// </summary>
    static TownFixture Chest(TownBuilding b) => new($"{b.Key}/chest", "chest", false, b.Position, 0)
    { Function = TownBuildings.ShopFunction, StorageWidth = 4, StorageHeight = 4 };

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

    /// <summary>
    /// A ready world of the player's faction with the town registered and <paramref name="recorder"/> among its systems.
    /// </summary>
    static SimWorld World(PopulationData data, Recorder recorder, IReadOnlyDictionary<string, FcsRecord>? saved = null)
    {
        var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0),
            [new PlayerSystem(), new LockSystem(GameConstants.FromDatabase(data.Db), BodyOptions.Default), new AiSystem(data), recorder]);
        world.Player.Faction = data.PlayerFaction;
        world.Fixtures.Saved = saved;
        world.Fixtures.Items = data.Items;
        world.Fixtures.RuinsFromSave(world, data);   // as the save loader reads them
        world.Fixtures.RegisterSite(world, data, 0);
        world.TellReady(saved is not null);
        return world;
    }

    /// <summary>
    /// The building of <paramref name="key"/> as the town lists it now.
    /// </summary>
    static TownBuilding Current(PopulationData data, string key) => data.Sites[0].Buildings.Single(b => b.Key == key);

    [Fact]
    public void A_mod_cannot_ruin_the_players_building_or_one_with_no_ruin()
    {
        var (data, house, shack) = Setup();
        using var world = World(data, new Recorder());

        Assert.True(world.Fixtures.CanRuin(world, house.Key));
        Assert.False(world.Fixtures.CanRuin(world, shack.Key));
        Assert.False(world.Fixtures.DamageBuilding(world, shack.Key, 0.5f));
        Assert.False(world.Fixtures.CanRuin(world, "no-such-building"));
        Assert.False(world.Fixtures.DamageBuilding(world, house.Key, float.NaN));

        Assert.True(world.Fixtures.TakeOverBuilding(world, house.Key));
        Assert.False(world.Fixtures.CanRuin(world, house.Key));
        Assert.False(world.Fixtures.SetRuined(world, house.Key, true));
        Assert.Equal(1f, world.Fixtures.Condition(shack.Key));
    }

    [Fact]
    public void Damage_wears_a_building_down_to_a_ruin_and_standing_it_up_makes_it_whole()
    {
        var (data, house, _) = Setup();
        var recorder = new Recorder();
        using var world = World(data, recorder);
        Assert.Contains(world.Fixtures.OfBuilding(house.Key), f => f.Kind == FixtureKind.Door);

        Assert.True(world.Fixtures.DamageBuilding(world, house.Key, 0.6f, attacker: 1));
        Assert.Equal(0.4f, world.Fixtures.Condition(house.Key), 5);
        Assert.False(world.Fixtures.IsDestroyed(Current(data, house.Key)));

        Assert.True(world.Fixtures.DamageBuilding(world, house.Key, 0.6f));
        Assert.Equal(0f, world.Fixtures.Condition(house.Key));
        Assert.True(world.Fixtures.IsDestroyed(Current(data, house.Key)));
        Assert.DoesNotContain(world.Fixtures.OfBuilding(house.Key), f => f.Kind == FixtureKind.Door);
        Assert.False(world.Fixtures.DamageBuilding(world, house.Key, 0.1f));   // a ruin takes no more

        Assert.Equal(new[] { 0.4f, 0f }, recorder.Damages.Select(d => MathF.Round(d.Condition, 5)));
        Assert.Equal(1, recorder.Damages[0].Attacker);
        Assert.Equal(0.4f, recorder.Damages[1].Amount, 5);   // only what was left
        Assert.Equal(new TownBuildingRuin(world.Tick, house.Key, true), Assert.Single(recorder.Ruins));

        Assert.True(world.Fixtures.SetRuined(world, house.Key, false));
        Assert.False(world.Fixtures.SetRuined(world, house.Key, false));   // standing already
        Assert.False(world.Fixtures.IsDestroyed(Current(data, house.Key)));
        Assert.Equal(1f, world.Fixtures.Condition(house.Key));
        Assert.Contains(world.Fixtures.OfBuilding(house.Key), f => f.Kind == FixtureKind.Door);
        Assert.Equal(new[] { true, false }, recorder.Ruins.Select(r => r.Destroyed));
    }

    [Fact]
    public void A_save_keeps_the_condition_and_the_ruin()
    {
        var (data, house, _) = Setup();
        using var world = World(data, new Recorder());
        Assert.True(world.Fixtures.DamageBuilding(world, house.Key, 0.25f));
        var state = Rec("saved", FcsRecordType.GamestateBuilding);
        var states = new Dictionary<string, FcsRecord> { [house.Key] = state };

        world.Fixtures.WriteResets(states);
        Assert.Equal(0.75f, state.Floats["meitou condition"], 5);

        var (loadedData, _, _) = Setup();
        var recorder = new Recorder();
        using var loaded = World(loadedData, recorder, states);
        Assert.Equal(0.75f, loaded.Fixtures.Condition(house.Key), 5);
        Assert.Equal(world.Fixtures.PublishedConditions(), loaded.Fixtures.PublishedConditions());

        Assert.True(loaded.Fixtures.SetRuined(loaded, house.Key, true));
        loaded.Fixtures.WriteResets(states);
        Assert.True(state.Bools["destroyed"]);
        Assert.Equal(0f, state.Floats["meitou condition"]);

        var (ruinData, _, _) = Setup();
        var later = new Recorder();
        using var ruined = World(ruinData, later, states);
        Assert.True(ruined.Fixtures.IsDestroyed(Current(ruinData, house.Key)));
        Assert.Empty(later.Ruins);   // the load restores the ruin without a notice

        Assert.True(ruined.Fixtures.SetRuined(ruined, house.Key, false));
        ruined.Fixtures.WriteResets(states);
        Assert.False(state.Floats.ContainsKey("meitou condition"));
        Assert.False(state.Bools["destroyed"]);   // the saved ruin stands again
    }

    [Fact]
    public void A_ruin_a_mod_makes_sends_its_residents_and_their_shop_out()
    {
        var (data, house, _) = Setup();
        using var world = World(data, new Recorder());
        var squad = Residents(world, data, house);
        squad.Shop!.Fills = 3;
        Assert.NotNull(world.Fixtures.SalePrice(house.Key, world.Player.Faction));   // for sale: the house it leaves must not be its new home

        Assert.True(world.Fixtures.DamageBuilding(world, house.Key, 1));

        Assert.True(world.Fixtures.IsDestroyed(Current(data, house.Key)));
        Assert.Null(squad.HomeBuilding);   // no other house of the town is for sale
        Assert.True(squad.MovedOut);
        Assert.Null(squad.Shop!.Building);   // a squad stock now
        Assert.Equal(3, squad.Shop.Fills);
    }

    [Fact]
    public void A_level_ruin_a_mod_stood_up_stands_after_a_load_until_ruined_again()
    {
        var (data, house, _) = Setup(levelRuin: true);
        using var world = World(data, new Recorder());
        Assert.True(world.Fixtures.IsDestroyed(Current(data, house.Key)));
        Assert.True(world.Fixtures.SetRuined(world, house.Key, false));
        var state = Rec("saved", FcsRecordType.GamestateBuilding);
        var states = new Dictionary<string, FcsRecord> { [house.Key] = state };

        world.Fixtures.WriteResets(states);
        Assert.False(state.Bools["destroyed"]);
        Assert.True(state.Bools["meitou stood up"]);

        var (loadedData, _, _) = Setup(levelRuin: true);
        using var loaded = World(loadedData, new Recorder(), states);
        Assert.False(loaded.Fixtures.IsDestroyed(Current(loadedData, house.Key)));
        Assert.Contains(loaded.Fixtures.OfBuilding(house.Key), f => f.Kind == FixtureKind.Door);

        Assert.True(loaded.Fixtures.SetRuined(loaded, house.Key, true));
        loaded.Fixtures.WriteResets(states);
        Assert.True(state.Bools["destroyed"]);
        Assert.False(state.Bools.ContainsKey("meitou stood up"));

        var (ruinData, _, _) = Setup(levelRuin: true);
        using var ruined = World(ruinData, new Recorder(), states);
        Assert.True(ruined.Fixtures.IsDestroyed(Current(ruinData, house.Key)));
    }
}
