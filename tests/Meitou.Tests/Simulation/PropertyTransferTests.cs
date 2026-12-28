using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Tests.Navigation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Transferring a house or plot (<see cref="PropertyTransfers.Give"/>) also transfers leftover interior furniture owned by other factions such as
/// <c>Nameless</c>, while leaving unrelated outside furniture alone (#4036, #4059).
/// </summary>
public class PropertyTransferTests
{
    /// <summary>
    /// Creates an empty simulation world with no population database, so synthetic building records pass house checks.
    /// </summary>
    static SimWorld EmptyWorld() => new(new WorldSettings { Seed = 1 }, new OpenGroundWalkability(SyntheticTown.Ground), []);

    /// <summary>
    /// Giving a town-built house moves the seller's interior bench and leftover <c>Nameless</c> furniture inside it, not outside furniture.
    /// </summary>
    [Fact]
    public void Giving_a_house_transfers_leftover_interior_furniture_from_other_factions()
    {
        using var world = EmptyWorld();
        world.Player.Faction = 1;
        world.Players.AddFaction(2);
        world.Players.AddFaction(3);

        var house = new BuildSite
        {
            Id = "house-1", Record = "b-house", Materials = [], Position = Vector3.Zero, Owner = 2, TownBuilt = true, Complete = true,
        };
        var sellerBench = new BuildSite
        {
            Id = "bench-1", Record = "b-bench", Materials = [], Position = Vector3.Zero, Owner = 2,
            Parent = "house-1", Complete = true,
        };
        var namelessChair = new BuildSite
        {
            Id = "chair-in", Record = "b-chair", Materials = [], Position = Vector3.Zero, Owner = 1,
            Parent = "house-1", Complete = true,
        };
        var outsideChair = new BuildSite
        {
            Id = "chair-out", Record = "b-chair", Materials = [], Position = new Vector3(100, 0, 100), Owner = 1, Complete = true,
        };
        world.Buildings.Add(house);
        world.Buildings.Add(sellerBench);
        world.Buildings.Add(namelessChair);
        world.Buildings.Add(outsideChair);

        var scope = PropertyScope.Of(world, PropertyRef.House("house-1"), 2);
        Assert.NotNull(scope);

        PropertyTransfers.Give(world, scope!, 3);

        Assert.Equal(3, house.Owner);
        Assert.Equal(3, sellerBench.Owner);
        Assert.Equal(3, namelessChair.Owner);
        Assert.Equal(1, outsideChair.Owner);
    }

    /// <summary>
    /// Giving an outpost plot house moves the seller's interior bench and leftover <c>Nameless</c> furniture inside it, not outside furniture.
    /// </summary>
    [Fact]
    public void Giving_a_plot_transfers_leftover_interior_furniture_from_other_factions()
    {
        using var world = EmptyWorld();
        world.Players.Mode = PlayerMode.FreeClans;
        world.Player.Faction = 1;
        world.Players.AddFaction(2);
        world.Players.AddFaction(3);

        var town = world.Buildings.AddTown(Vector3.Zero, 2, "Outpost");
        var plot = new BuildSite
        {
            Id = "plot-1", Record = "b-house", Materials = [], Position = Vector3.Zero, Owner = 2, Town = town.Number, Complete = true,
        };
        var sellerBench = new BuildSite
        {
            Id = "bench-1", Record = "b-bench", Materials = [], Position = Vector3.Zero, Owner = 2, Town = town.Number,
            Parent = "plot-1", Complete = true,
        };
        var namelessChair = new BuildSite
        {
            Id = "chair-in", Record = "b-chair", Materials = [], Position = Vector3.Zero, Owner = 1, Town = town.Number,
            Parent = "plot-1", Complete = true,
        };
        var outsideChair = new BuildSite
        {
            Id = "chair-out", Record = "b-chair", Materials = [], Position = new Vector3(100, 0, 100), Owner = 1, Complete = true,
        };
        world.Buildings.Add(plot);
        world.Buildings.Add(sellerBench);
        world.Buildings.Add(namelessChair);
        world.Buildings.Add(outsideChair);

        var scope = PropertyScope.Of(world, PropertyRef.Plot(town.Number, "plot-1"), 2);
        Assert.NotNull(scope);

        PropertyTransfers.Give(world, scope!, 3);

        Assert.Equal(3, plot.Owner);
        Assert.Equal(3, sellerBench.Owner);
        Assert.Equal(3, namelessChair.Owner);
        Assert.Equal(1, outsideChair.Owner);
    }
}
