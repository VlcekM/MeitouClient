using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Xunit;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

public sealed class PublicTownSitesTests
{
    [Fact]
    public void PlacePublicSites_PlacesUnownedBuildingInsideNpcTown_WhilePlayerPlacementIsBlocked()
    {
        var db = ConstructionTests.Database();
        var items = new ItemFactory(db, ConstructionTests.Constants);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var hubTown = new TownData { Id = "hub-1", Name = "The Hub", Type = TownType.Town, Faction = "holy-nation" };
        var towns = new[] { new PlacementTown(hubTown, new Vector2(1000f, 2000f)) };
        var construction = new ConstructionSystem(db, ConstructionTests.Constants, BodyOptions.Default, items, towns,
            playerFactionId: "player-faction", new ConstructionSettings());

        using var world = new SimWorld(
            new WorldSettings { Seed = 6, Threads = 1, MinPartitionSize = 1 },
            walk,
            [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), construction]);
        world.Player.Faction = 2;

        var plan = new PlannedBuilding(ConstructionTests.Outpost, new Vector3(1020f, 300f, 2010f), Quaternion.Identity);

        var playerPlaced = construction.PlaceSites(world, [plan], complete: true);
        Assert.Null(playerPlaced[0]);

        var publicPlaced = construction.PlacePublicSites(world, [plan], complete: true);
        Assert.NotNull(publicPlaced[0]);
        Assert.Equal(-1, publicPlaced[0]!.Owner);
        Assert.True(publicPlaced[0]!.TownBuilt);
        Assert.True(publicPlaced[0]!.Complete);
        Assert.Equal(0, publicPlaced[0]!.Town);

        var badPlan = new PlannedBuilding(ConstructionTests.Outpost, new Vector3(float.NaN, 0f, 0f), Quaternion.Identity);
        Assert.Null(construction.PlacePublicSites(world, [badPlan], complete: true)[0]);
    }
}
