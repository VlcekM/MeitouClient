using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The seats an outpost offers its squads' sitting around (docs/simulation.md "Sitting"): chairs in a public building or standing on their own,
/// each public itself too.
/// </summary>
public sealed class OutpostSeatsTests
{
    [Fact]
    public void A_chair_closed_to_the_public_is_no_seat_even_in_an_open_house()
    {
        var (world, data, number) = Outpost();
        var house = Site(world, "house", "b-house", number, null);
        var open = Site(world, "open", "b-chair", number, house.Id);
        var closed = Site(world, "closed", "b-chair", number, house.Id);
        var alone = Site(world, "alone", "b-chair", number, null);
        closed.Public = false;
        alone.Public = false;

        var seen = new HashSet<string>();
        var (seats, _) = new OutpostSeats(data).Of(world, number, seen);

        Assert.Equal([open.Id], seats.Select(s => s.Building.RuntimeKey));
        Assert.DoesNotContain(closed.Id, seen);
    }

    [Fact]
    public void Every_chair_of_an_open_house_is_a_seat_by_default()
    {
        var (world, data, number) = Outpost();
        var house = Site(world, "house", "b-house", number, null);
        Site(world, "a", "b-chair", number, house.Id);
        Site(world, "b", "b-chair", number, house.Id);

        var (seats, _) = new OutpostSeats(data).Of(world, number, []);

        Assert.Equal(2, seats.Count);
    }

    /// <summary>
    /// A world with one outpost of faction 0, and data with a chair (functionality 17) and a house.
    /// </summary>
    static (SimWorld World, PopulationData Data, int Number) Outpost()
    {
        var db = Db(
            Rec("f-chair", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = TownBuildings.ChairFunction),
            Rec("b-chair", FcsRecordType.Building, r => r.References["functionality"] = [new("f-chair", 0, 0, 0)]),
            Rec("b-house", FcsRecordType.Building));
        var data = PopulationData.Create(db, []);
        var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0), []);
        var town = world.Buildings.AddTown(Vector3.Zero, 0);
        return (world, data, town.Number);
    }

    /// <summary>
    /// A complete piece of faction 0 in the outpost, inside <paramref name="parent"/> when given.
    /// </summary>
    static BuildSite Site(SimWorld world, string id, string record, int town, string? parent)
    {
        var site = new BuildSite
        {
            Id = id, Record = record, Materials = [], Position = new Vector3(10, 0, 10), Complete = true, Owner = 0, Town = town, Parent = parent,
        };
        world.Buildings.Add(site);
        return site;
    }
}
