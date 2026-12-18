using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Perception;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The location of a character held in a cage or bed (<see cref="SightMap.LocationOf"/>): the building the cage stands in when the cage has no
/// room of its own, so a medic inside a house keeps treating the prisoner in a cage placed there (the medic finder compares the two), and a guard
/// watches it only from that house (<see cref="CaptiveSystem.ProcessTarget"/>).
/// </summary>
public sealed class HeldLocationTests
{
    [Fact]
    public void A_prisoner_in_a_cage_placed_in_a_house_is_in_the_house()
    {
        using var world = World(parent: "house");
        var medic = Spawn(world, new Vector3(5, 0, 5));
        var prisoner = Imprisoned(world, new Vector3(-5, 0, -5));

        Settle(world);

        Assert.True(world.Sight.LocationOf(medic.Slot) >= 0, "the medic stands in the house");
        Assert.Equal(world.Sight.LocationOf(medic.Slot), world.Sight.LocationOf(prisoner.Slot));
        Assert.Equal("house", world.Sight.LocationBuildingOf(prisoner.Slot));
    }

    [Fact]
    public void A_prisoner_in_a_cage_placed_in_a_town_house_is_in_the_house()
    {
        // A piece placed in a town building names its instance id as the parent; the town building's room is keyed by its full key.
        var cageAt = new Vector3(-5, 0, -5);
        using var world = World(parent: "townhouse", townRoomAt: cageAt);
        var medic = Spawn(world, new Vector3(5, 0, 5));
        var prisoner = Imprisoned(world, cageAt);

        Settle(world);

        Assert.True(world.Sight.LocationOf(medic.Slot) >= 0, "the medic stands in the town house");
        Assert.Equal(world.Sight.LocationOf(medic.Slot), world.Sight.LocationOf(prisoner.Slot));
    }

    [Fact]
    public void A_prisoner_in_a_cage_on_an_upper_floor_of_a_house_is_on_that_floor()
    {
        // A placed cage stores its parent's floor (FixtureRegistry.FloorOf), under the house's id rather than its own.
        var at = new Vector3(-5, 0, -5);
        using var world = World(parent: "house");
        var prisoner = Imprisoned(world, at, new FixtureFloor("house", 1));

        Settle(world);

        Assert.Equal("house", world.Sight.LocationBuildingOf(prisoner.Slot));
        Assert.Equal(1, world.Sight.FloorOf(prisoner.Slot, at));
    }

    [Fact]
    public void A_prisoner_in_a_cage_standing_outdoors_is_outdoors()
    {
        using var world = World(parent: null);
        Spawn(world, new Vector3(5, 0, 5));
        var prisoner = Imprisoned(world, new Vector3(300, 0, 300));

        Settle(world);

        Assert.Equal(-1, world.Sight.LocationOf(prisoner.Slot));
    }

    [Fact]
    public void A_cage_placed_in_a_house_is_in_the_house_on_its_floor()
    {
        var at = new Vector3(-5, 0, -5);
        using var world = World(parent: "house");
        var cage = new Fixture { Id = "cage-1", Building = "cage", Kind = FixtureKind.Cage, Owner = 0, Position = at, Floor = new("house", 1) };

        Settle(world);

        Assert.Equal("house", world.Sight.BuildingOfFixture(world, cage));
        Assert.Equal(1, world.Sight.FloorOfFixture(world, cage));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("house", false)]
    public void A_guard_outdoors_watches_a_town_cage_only_when_it_stands_outdoors(string? parent, bool watched)
    {
        // The watchers' finder (183) takes a cage in the guard's building only, both outdoors counting as one: a cage placed in a house is in the
        // house, though it has no room of its own. The house's room reaches 100 out, so the guard at x 120 is outdoors, within watch range.
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a");
        var captives = new CaptiveSystem(data, null);
        using var world = World(parent, owner: city, systems: [captives]);
        var cage = new Fixture { Id = "cage-1", Building = "cage", Kind = FixtureKind.Cage, Owner = city, Site = 0, Position = new(-5, 0, -5) };
        world.Fixtures.RegisterSite(world, data, 0);
        world.Fixtures.IndexBuilding(cage.Building, [cage]);
        var guard = world.Characters.Spawn(new CharacterHot { Position = new(120, 0, 0), Health = 100 },
                new CharacterCold { Name = "G", Faction = city }, 0);
        var prisoner = world.Characters.Spawn(new CharacterHot { Position = cage.Position, Health = 100 },
                new CharacterCold { Name = "P", Race = Human, Medical = MedicalState.Create(Human, 50) }, 0);
        Assert.True(world.Fixtures.Imprison(world, prisoner, cage));

        Settle(world);
        var target = captives.ProcessTarget(world, guard.Slot, world.Characters.Cold(guard.Slot)!, 0, watching: true);

        Assert.Null(world.Sight.LocationBuildingOf(guard.Slot));
        Assert.Equal(watched, target == cage);
    }

    /// <summary>
    /// A world with a house (a 100-unit box room at the origin) and a cage site placed in <paramref name="parent"/>, both of faction
    /// <paramref name="owner"/>, running <paramref name="systems"/>; with <paramref name="townRoomAt"/>, the house is instead town building
    /// <c>townhouse</c> of the zone of that point (the cage site stands there).
    /// </summary>
    static SimWorld World(string? parent, Vector3? townRoomAt = null, int owner = 0, List<ITickSystem>? systems = null)
    {
        var world = new SimWorld(new WorldSettings { Seed = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0), systems ?? []);
        var cageAt = townRoomAt ?? Vector3.Zero;
        if (townRoomAt is null) world.Buildings.Add(new BuildSite { Id = "house", Record = "house", Owner = owner, Complete = true, Materials = [] });
        world.Buildings.Add(new BuildSite
        {
            Id = "cage", Record = "cage", Owner = owner, Complete = true, Materials = [], Parent = parent, Position = cageAt,
        });
        var source = new HouseSight();
        world.Sight.Add(source, new TownBuilding("far", "far", "Far", new Vector3(5000, 0, 5000), 0, false, false, []));
        if (townRoomAt is { } at)
            world.Sight.Add(source, new TownBuilding("townhouse", "house", "House", Vector3.Zero, 0, false, false, []) { Zone = WorldLayout.ZoneOf(at.X, at.Z) });

        return world;
    }

    static CharacterId Spawn(SimWorld world, Vector3 at) =>
        world.Characters.Spawn(new CharacterHot { Position = at, Health = 100 }, new CharacterCold { Name = "C" }, 0);

    /// <summary>
    /// A character held in the cage site's cage, which stands at <paramref name="at"/>.
    /// </summary>
    static CharacterId Imprisoned(SimWorld world, Vector3 at, FixtureFloor? floor = null)
    {
        var cage = new Fixture { Id = "cage-1", Building = "cage", Kind = FixtureKind.Cage, Owner = 0, Position = at, Floor = floor };
        world.Fixtures.IndexBuilding(cage.Building, [cage]);
        var id = Spawn(world, at);
        Assert.True(world.Fixtures.Imprison(world, id, cage));
        return id;
    }

    /// <summary>
    /// Two sight updates: the first reads the player buildings' rooms, the second places the characters in them.
    /// </summary>
    static void Settle(SimWorld world)
    {
        world.RunTick();
        world.Sight.Update(world);
        world.Sight.Update(world);
    }

    sealed class HouseSight : ISightSource
    {
        public InteriorVolume? Room(TownBuilding building) => building.InstanceId == "townhouse" ? Box(building.Key) : null;

        public IReadOnlyList<WorldLight> Lights(TownBuilding building) => [];

        public InteriorVolume? SiteRoom(BuildSite site) => site.Id == "house" ? Box(site.Id) : null;

        static InteriorVolume Box(string key) => new(key, [new(-100, -100), new(100, -100), new(100, 100), new(-100, 100)], -50, 200);
    }
}
