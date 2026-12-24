using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Trading;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Player shop counter reach (<see cref="Counter.Hand"/>): uses <see cref="ContainerAccess.InReach"/> rather than raw 3D distance to
/// <see cref="BuildSite.Position"/> (#3556).
/// </summary>
public class ExchangeReachTests
{
    static SimWorld WorldWithCustomer(Vector3 customerPos, out PlayerSeat seat)
    {
        var world = new SimWorld(new WorldSettings { Seed = 1, Threads = 1, PublishSnapshots = false },
            new OpenGroundWalkability((_, _) => 0), []);
        seat = world.Players.Seats[0];
        var bag = new Inventory(10, 10);
        var cold = new CharacterCold { Name = "buyer", Faction = seat.Faction.Index, IsPlayer = true, Inventory = bag };
        var id = world.Characters.Spawn(new CharacterHot { Position = customerPos, Health = 100 }, cold, 0);
        seat.Selection.Add(id);
        return world;
    }

    static BuildSite Site(Vector3 position, out Inventory stock, out ItemInstance item)
    {
        var site = new BuildSite
        {
            Id = "counter-1",
            Record = "shop-counter",
            Position = position,
            Owner = 1,
            Complete = true,
            Materials = [],
        };
        stock = new Inventory(10, 10);
        item = new ItemInstance { Record = "ration-t", Name = "Ration", Width = 1, Height = 1, Quantity = 1, MaxCharges = 1, Charges = 1 };
        Assert.True(stock.Add(item));
        return site;
    }

    [Fact]
    public void Buying_from_shop_counter_uses_container_reach_on_same_floor()
    {
        // Horizontal distance 19 <= ContainerReach (20) and |dY| = 8 <= ContainerFloorSlack (20),
        // even though raw 3D distance^2 = 425 > 400.
        using var world = WorldWithCustomer(new Vector3(19, 8, 0), out var seat);
        var site = Site(Vector3.Zero, out var stock, out var item);
        var counter = new Counter(seat.Faction);

        string? error = counter.Hand(world, seat, site, [(stock, null)], stock, item, buy: true);

        Assert.Null(error);
        Assert.Empty(stock.Items);
        Assert.Single(world.Characters.Cold(seat.Selection[0].Slot)!.Inventory!.Items);
    }

    [Fact]
    public void Buying_from_shop_counter_rejects_out_of_reach_or_other_floor()
    {
        using var farWorld = WorldWithCustomer(new Vector3(25, 0, 0), out var farSeat);
        var farSite = Site(Vector3.Zero, out var farStock, out var farItem);
        Assert.Equal("It is too far away.", new Counter(farSeat.Faction).Hand(farWorld, farSeat, farSite, [(farStock, null)], farStock, farItem, buy: true));

        using var floorWorld = WorldWithCustomer(new Vector3(0, 25, 0), out var floorSeat);
        var floorSite = Site(Vector3.Zero, out var floorStock, out var floorItem);
        Assert.Equal("It is too far away.", new Counter(floorSeat.Faction).Hand(floorWorld, floorSeat, floorSite, [(floorStock, null)], floorStock, floorItem, buy: true));
    }
}
