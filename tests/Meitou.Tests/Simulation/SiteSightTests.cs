using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Perception;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Incremental sight updates keep the room identities and the order in which the sampler adds player lamps.
/// </summary>
public sealed class SiteSightTests
{
    /// <summary>
    /// An older site completed after the newer one still lights first. A replacement with its id is a new placement at the end.
    /// </summary>
    [Fact]
    public void Lamp_order_follows_registration_across_completion_and_replacement()
    {
        using var world = World();
        var first = Lamp("first");
        first.Complete = false;
        world.Buildings.Add(first);
        world.Buildings.Add(Lamp("second"));
        Assert.Equal("second", Assert.Single(Lamps(world)));

        // A mod's changes are picked up when an unrelated structural edit advances the registry revision.
        first.Complete = true;
        world.Buildings.Add(Lamp("third"));
        Assert.Equal(new[] { "first", "second", "third" }, Lamps(world));

        world.Buildings.Remove(first);
        world.Buildings.Add(Lamp("first"));
        Assert.Equal(new[] { "second", "third", "first" }, Lamps(world));

        world.Buildings.Move(world.Buildings.Find("second")!, new Vector3(1000, 0, 0), Quaternion.Identity);
        world.Buildings.Add(Lamp("fourth"));
        var moved = Lamps(world);
        Assert.Equal(new[] { "third", "first", "fourth" }, moved);

        world.Buildings.Changed();
        Assert.Equal(moved, Lamps(world));
    }

    /// <summary>
    /// Removing and restoring the parent updates its unchanged fixture, including the room previously assigned to that building.
    /// </summary>
    [Fact]
    public void A_ceiling_lamp_follows_the_room_when_only_its_parent_changes()
    {
        using var world = World();
        var house = new BuildSite { Id = "home", Record = "house", Complete = true, Materials = [] };
        world.Buildings.Add(house);
        world.Buildings.Add(Lamp("ceiling", house.Id));

        int room = LampRoom(world);
        Assert.True(room >= 0);
        Assert.Equal(room, world.Sight.PlaceAt(Vector3.Zero));

        world.Buildings.Remove(house);
        Assert.Equal(-1, LampRoom(world));
        Assert.Equal(-1, world.Sight.PlaceAt(Vector3.Zero));

        world.Buildings.Add(house);
        Assert.Equal(room, LampRoom(world));
        Assert.Equal(room, world.Sight.PlaceAt(Vector3.Zero));
    }

    /// <summary>
    /// Names in the cell's accumulation order after the current edits.
    /// </summary>
    static string[] Lamps(SimWorld world)
    {
        world.Sight.Update(world);
        return world.Sight.LampsAt(-1, Vector3.Zero)
            .Select(l => l.Light.PlacementId)
            .ToArray();
    }

    /// <summary>
    /// The room assigned to the cell's only light after the current edits.
    /// </summary>
    static int LampRoom(SimWorld world)
    {
        world.Sight.Update(world);
        return Assert.Single(world.Sight.LampsAt(-1, Vector3.Zero)).Room;
    }

    /// <summary>
    /// A complete lamp, optionally mounted on a ceiling.
    /// </summary>
    static BuildSite Lamp(string id, string? parent = null) =>
        new() { Id = id, Record = "lamp", Parent = parent, Complete = true, Materials = [] };

    /// <summary>
    /// A sight source registered through an unlit town building.
    /// </summary>
    static SimWorld World()
    {
        var settings = new WorldSettings { Seed = 1, Threads = 1, PublishSnapshots = false };
        var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 0), []);
        world.Sight.Add(new Source(), new TownBuilding("town", "tower", "Tower", Vector3.Zero, 0, false, false, []));

        return world;
    }

    /// <summary>
    /// A single indoor volume and one small light per lamp.
    /// </summary>
    sealed class Source : ISightSource
    {
        /// <summary>
        /// The town has no room.
        /// </summary>
        public InteriorVolume? Room(TownBuilding building) => null;

        /// <summary>
        /// The town has no lights.
        /// </summary>
        public IReadOnlyList<WorldLight> Lights(TownBuilding building) => [];

        /// <summary>
        /// The player's house encloses the origin.
        /// </summary>
        public InteriorVolume? SiteRoom(BuildSite site) => site.Record == "house"
            ? new InteriorVolume(site.Id, [new(-10, -10), new(10, -10), new(10, 10), new(-10, 10)], -10, 10)
            : null;

        /// <summary>
        /// A parented lamp hangs from its ceiling.
        /// </summary>
        public bool HangsFromCeiling(string record) => record == "lamp";

        /// <summary>
        /// The light carries its placement id so the order is observable.
        /// </summary>
        public IReadOnlyList<WorldLight> SiteLights(BuildSite site)
        {
            if (site.Record != "lamp") return [];

            return [new WorldLight(site.Position, Vector3.One, 1, 10, WorldLightType.Point, Vector3.UnitY, 0, 0, 0,
                WorldLightEffect.None, WorldLightRule.Night, false, 0, "light", site.Record, site.Id)];
        }
    }
}
