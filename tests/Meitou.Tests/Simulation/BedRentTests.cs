using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The beds a faction would pay rent for (<see cref="BedRents"/>, <see cref="WorldSnapshot.RentableBeds"/>) and the object each bed is drawn as
/// (<see cref="BedSpot.Piece"/>), on the synthetic town with one house and one bed.
/// </summary>
public class BedRentTests
{
    /// <summary>
    /// Where the house stands.
    /// </summary>
    static readonly Vector3 HouseAt = SyntheticTown.Centre + new Vector3(0, 0, 100);

    /// <summary>
    /// The house's zone.
    /// </summary>
    static readonly ZoneCoordinate HouseZone = WorldLayout.ZoneOf(HouseAt.X, HouseAt.Z);

    /// <summary>
    /// The house's key in its zone.
    /// </summary>
    static readonly string HouseKey = BuildingKey.Of(HouseZone, "house");

    /// <summary>
    /// The bed's fixture id.
    /// </summary>
    static readonly string BedId = HouseKey + "@bed0";

    /// <summary>
    /// The innkeepers' template: public beds at 25 a night.
    /// </summary>
    const string InnTemplate = "13-t";

    [Fact]
    public void A_public_bed_of_another_faction_charges_its_rent()
    {
        var (world, data) = Make();
        using var _ = world;
        var beds = new BedSystem(data);
        Housed(world, data);

        var rents = new BedRents(beds).Of(world, data.PlayerFaction);

        Assert.Equal(new Dictionary<string, int> { [BedId] = 25 }, rents);
    }

    [Fact]
    public void A_bed_of_a_house_that_lets_none_and_the_owners_own_beds_charge_nothing()
    {
        var (world, data) = Make();
        using var _ = world;
        var beds = new BedSystem(data);
        int owner = world.Fixtures.Find(BedId)!.Owner;

        Assert.Empty(new BedRents(beds).Of(world, data.PlayerFaction));

        Housed(world, data);
        Assert.Empty(new BedRents(beds).Of(world, owner));
        Assert.Empty(new BedRents(beds).Of(world, -1));
    }

    [Fact]
    public void A_factions_rents_are_kept_for_the_refresh_ticks()
    {
        var (world, data) = Make();
        using var _ = world;
        var rents = new BedRents(new BedSystem(data));

        Assert.Empty(rents.Of(world, data.PlayerFaction));
        Housed(world, data);
        Assert.Empty(rents.Of(world, data.PlayerFaction));

        world.RunTicks(BedRents.RefreshTicks);
        Assert.Equal(25, rents.Of(world, data.PlayerFaction)[BedId]);
    }

    [Fact]
    public void An_indoor_beds_spot_names_the_layout_object_it_is_drawn_as()
    {
        var (world, _) = Make(piece: HouseKey + "/1");
        using var w = world;

        Assert.Equal(HouseKey + "/1", Assert.Single(world.Fixtures.BedSpots).Piece);
    }

    [Fact]
    public void A_bed_without_a_layout_object_is_drawn_as_its_building()
    {
        var (world, _) = Make(piece: null);
        using var w = world;

        Assert.Equal(HouseKey, Assert.Single(world.Fixtures.BedSpots).Piece);
    }

    /// <summary>
    /// The innkeepers take the house as their home.
    /// </summary>
    static void Housed(SimWorld world, PopulationData data) =>
        world.Fixtures.NoteAssigned(HouseKey, SquadTemplate.From(data.Db.Find(InnTemplate)!));

    /// <summary>
    /// The synthetic town with a house of one bed (its spot's layout object <paramref name="piece"/>) and the innkeepers' template, once registered.
    /// </summary>
    static (SimWorld World, PopulationData Data) Make(string? piece = "house/1")
    {
        var sleep = SyntheticTown.Rec("55-t", FcsRecordType.BuildingFunctionality, "Bed");
        sleep.Ints["function"] = TownBuildings.BedFunction;
        var cot = SyntheticTown.Rec("56-t", FcsRecordType.Building, "Bed");
        cot.References["functionality"] = [SyntheticTown.Ref("55-t")];
        var house = SyntheticTown.Rec("52-t", FcsRecordType.Building, "House");
        var inn = SyntheticTown.Rec(InnTemplate, FcsRecordType.SquadTemplate, "Innkeepers");
        inn.Bools["public beds"] = true;
        inn.Ints["bed usage cost"] = 25;
        var db = SyntheticTown.Database(extra: [sleep, cot, house, inn]);

        HomeSpot[] spots = [new HomeSpot(HomeSpotKind.Bed, HouseAt + new Vector3(-10, 0, 0), 0) { Record = "56-t", Piece = piece }];
        var home = new TownBuilding("house", "52-t", "house", HouseAt, 0, false, false, spots) { Zone = HouseZone };
        var data = PopulationData.Create(db, [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null)],
            buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = [home] });

        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        const StandardParts parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement;
        var systems = SyntheticTown.Standard(data, walk, parts, new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, walk, systems.Systems);
        world.Fixtures.RegisterSite(world, data, 0);
        return (world, data);
    }
}
