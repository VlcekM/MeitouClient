using System.Numerics;
using System.Reflection;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Perception;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The location of a character held in a cage or bed (<see cref="SightMap.LocationOf"/>): the building the cage stands in when the cage has no
/// room of its own, so a medic inside a house keeps treating the prisoner in a cage placed there (the medic finder compares the two).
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
    public void A_prisoner_in_a_cage_standing_outdoors_is_outdoors()
    {
        using var world = World(parent: null);
        Spawn(world, new Vector3(5, 0, 5));
        var prisoner = Imprisoned(world, new Vector3(300, 0, 300));

        Settle(world);

        Assert.Equal(-1, world.Sight.LocationOf(prisoner.Slot));
    }

    /// <summary>
    /// A world with a player house (a 100-unit box room at the origin) and a cage site placed in <paramref name="parent"/>.
    /// </summary>
    static SimWorld World(string? parent)
    {
        var world = new SimWorld(new WorldSettings { Seed = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0));
        world.Buildings.Add(new BuildSite { Id = "house", Record = "house", Owner = 0, Complete = true, Materials = [] });
        world.Buildings.Add(new BuildSite { Id = "cage", Record = "cage", Owner = 0, Complete = true, Materials = [], Parent = parent });
        world.Sight.Add(new HouseSight(), new TownBuilding("far", "far", "Far", new Vector3(5000, 0, 5000), 0, false, false, []));
        return world;
    }

    static CharacterId Spawn(SimWorld world, Vector3 at) =>
        world.Characters.Spawn(new CharacterHot { Position = at, Health = 100 }, new CharacterCold { Name = "C" }, 0);

    /// <summary>
    /// A character held in the cage site's cage, which stands at <paramref name="at"/>.
    /// </summary>
    static CharacterId Imprisoned(SimWorld world, Vector3 at)
    {
        var cage = new Fixture { Id = "cage-1", Building = "cage", Kind = FixtureKind.Cage, Owner = 0, Position = at };
        var index = typeof(FixtureRegistry).GetMethod("IndexBuilding", BindingFlags.Instance | BindingFlags.NonPublic)!;
        index.Invoke(world.Fixtures, [cage.Building, new List<Fixture> { cage }]);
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
        public InteriorVolume? Room(TownBuilding building) => null;

        public IReadOnlyList<WorldLight> Lights(TownBuilding building) => [];

        public InteriorVolume? SiteRoom(BuildSite site) =>
            site.Id == "house" ? new InteriorVolume(site.Id, [new(-100, -100), new(100, -100), new(100, 100), new(-100, 100)], -50, 200) : null;
    }
}
