using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation.Navigation;
using static Meitou.Tests.Gameplay.EconomyTests;

namespace Meitou.Tests.Game;

/// <summary>
/// The indoor and outdoor rules of <see cref="PlacementCheck"/> (docs/game/buildings-production.md "Placement").
/// </summary>
public sealed class PlacementCheckTests
{
    /// <summary>
    /// Flat empty ground at height 0 with no footprints, towns or other buildings.
    /// </summary>
    static readonly PlacementServices Open = new()
    {
        Ground = (_, _) => 0,
        Footprint = _ => null,
        StaticAround = (_, _) => [],
    };

    /// <summary>
    /// A ghost of <paramref name="building"/> at the origin on the open ground, placed by the player.
    /// </summary>
    static PlacementQuery Ghost(BuildingBuildData building) =>
        new(building, Vector3.Zero, Quaternion.Identity, 0, 0, [], [], [], [], [], "player", Open);

    /// <summary>
    /// The floor of a level building the player owns, round the origin.
    /// </summary>
    static GhostFloor OwnedFloor() => new("house", [new(-100, -100), new(100, -100), new(100, 100), new(-100, 100)], 0, "house-1", true);

    /// <summary>
    /// A bare building, a rain collector when <paramref name="rain"/>.
    /// </summary>
    static BuildingBuildData Building(bool rain) => new() { Id = "b", Name = "b", IsRainCollector = rain };

    [Fact]
    public void A_rain_collector_may_not_stand_on_a_buildings_floor()
    {
        var query = Ghost(Building(rain: true)) with { On = OwnedFloor() };

        Assert.Equal(PlacementFailure.MustBeOutside, PlacementCheck.Evaluate(query));
    }

    [Fact]
    public void A_rain_collector_may_stand_on_the_ground_or_a_roof()
    {
        Assert.Equal(PlacementFailure.None, PlacementCheck.Evaluate(Ghost(Building(rain: true))));
        Assert.Equal(PlacementFailure.None, PlacementCheck.Evaluate(Ghost(Building(rain: true)) with { Surface = 0 }));
    }

    [Fact]
    public void Other_buildings_may_stand_on_a_buildings_floor()
    {
        var query = Ghost(Building(rain: false)) with { On = OwnedFloor() };

        Assert.Equal(PlacementFailure.None, PlacementCheck.Evaluate(query));
    }

    /// <summary>
    /// Interior furniture.
    /// </summary>
    static BuildingBuildData Furniture() => new() { Id = "f", Name = "f", IsInteriorFurniture = true };

    /// <summary>
    /// A ceiling fixture and furniture directly beneath it may be queued in either order. Two pieces sharing the same volume still collide.
    /// </summary>
    [Theory]
    [InlineData(12, 0, PlacementFailure.None)]
    [InlineData(0, 12, PlacementFailure.None)]
    [InlineData(0, 0, PlacementFailure.TooCloseToBuilding)]
    public void Queued_indoor_furniture_uses_its_3D_footprint(int ghostY, int queuedY, PlacementFailure expected)
    {
        var part = Db(Rec("part", FcsRecordType.BuildingPart, r => r.Bools["affects footprint"] = true)).Find("part")!;
        PlacedMesh[] parts = [new("mesh", Matrix4x4.Identity, part, part, "part", PlacedKind.BuildingPart)];
        var footprint = new BuildingFootprint([new(-2, -2), new(2, -2), new(2, 2), new(-2, 2)], 0, 4);
        var services = new PlacementServices
        {
            Ground = (_, _) => 0,
            Footprint = _ => footprint,
            PartBounds = _ => (new Vector3(-2, 0, -2), new Vector3(2, 4, 2)),
            StaticAround = (_, _) => [],
        };
        var at = Vector3.UnitY * queuedY;
        var queued = new QueuedGhost(Furniture(), at, Quaternion.Identity, 0, footprint.Hull, "house")
        {
            Boxes = PlacementCheck.FootprintBoxes(parts, services.PartBounds, at, Quaternion.Identity),
        };
        var query = Ghost(Furniture()) with
        {
            On = OwnedFloor(), Position = Vector3.UnitY * ghostY, Queued = [queued], Parts = parts, Services = services,
        };

        Assert.Equal(expected, PlacementCheck.Evaluate(query));
    }

    [Fact]
    public void Interior_furniture_may_stand_on_a_carriers_open_floor_but_not_on_bare_ground()
    {
        var carrier = Meitou.Simulation.Carriers.CarrierId.Of("test-carriers", 1);

        Assert.Equal(PlacementFailure.MustBeInside, PlacementCheck.Evaluate(Ghost(Furniture())));
        Assert.Equal(PlacementFailure.None, PlacementCheck.Evaluate(Ghost(Furniture()) with { Carrier = carrier }));
    }

    [Fact]
    public void A_mods_rule_says_what_a_carriers_floor_takes_with_its_own_text()
    {
        var carrier = Meitou.Simulation.Carriers.CarrierId.Of("test-carriers", 1);
        var services = new PlacementServices
        {
            Ground = (_, _) => 0,
            Footprint = _ => null,
            StaticAround = (_, _) => [],
            Refuse = q => q.Carrier == carrier && !q.Building.IsInteriorFurniture ? "not on my carrier" : null,
        };
        PlacementQuery On(BuildingBuildData building) =>
            new(building, Vector3.Zero, Quaternion.Identity, 0, 0, [], [], [], [], [], "player", services) { Carrier = carrier };

        Assert.Equal(PlacementFailure.RefusedByMod, PlacementCheck.Evaluate(On(Building(rain: false)), out string? refusal));
        Assert.Equal("not on my carrier", refusal);
        Assert.Equal(PlacementFailure.None, PlacementCheck.Evaluate(On(Furniture()), out _));
    }
}
