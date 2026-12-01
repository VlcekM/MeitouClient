using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The height difference below which a worker has arrived at a building (<c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>,
/// docs/game/buildings-production.md "Work distance").
/// </summary>
public class SiteReachTests
{
    [Fact]
    public void A_worker_arrives_within_130_of_a_door_45_of_an_outdoor_building_and_15_of_one_inside_a_building()
    {
        Assert.Equal(130, SiteReach.HeightLimit(door: true, inBuilding: true));
        Assert.Equal(130, SiteReach.HeightLimit(door: true, inBuilding: false));
        Assert.Equal(45, SiteReach.HeightLimit(door: false, inBuilding: false));
        Assert.Equal(15, SiteReach.HeightLimit(door: false, inBuilding: true));
    }

    /// <summary>
    /// A ghost on a building's lower floor whose floor the navmesh lacks under it (cut by a wall beside it) has its own height as the floor, not the
    /// storey above (docs/game/buildings-production.md "Work distance"); the worker's spot then stays downstairs.
    /// </summary>
    [Fact]
    public void A_site_over_a_hole_in_the_lower_floor_takes_its_own_height_not_the_storey_above()
    {
        var site = new Vector3(100, 191, 100);

        Assert.Equal(191, SiteReach.FloorAt(new Storeys(lowerFloorCut: true), site));
    }

    /// <summary>
    /// Where the navmesh has a floor at or just above the site, that floor is the height.
    /// </summary>
    [Theory]
    [InlineData(185)]
    [InlineData(191)]
    [InlineData(200)]
    public void A_site_over_a_floor_takes_the_floor(float floor)
    {
        var site = new Vector3(100, 191, 100);

        Assert.Equal(floor, SiteReach.FloorAt(new Storeys(lowerFloorCut: false, lower: floor), site));
    }

    /// <summary>
    /// A table's saved origin can sit just below its room floor where the navmesh sees only terrain under the house (#1811).
    /// A wall fixture below an overhead slab still uses the floor beneath it.
    /// </summary>
    [Theory]
    [InlineData(549.4342f, 549.4342f)]
    [InlineData(585, 532.34485f)]
    public void A_site_uses_its_room_floor_even_with_roundoff_but_skips_an_overhead_slab(float roomFloor, float expected)
    {
        var site = new Vector3(100, 549.4319f, 100);
        var walk = new Storeys(lowerFloorCut: false, lower: 532.34485f);

        Assert.Equal(expected, SiteReach.FloorAt(walk, site, roomFloor));
    }

    /// <summary>
    /// A two-storey building's navmesh: the lower floor at <c>lower</c> (missing where <c>lowerFloorCut</c>) and the upper at 335.
    /// </summary>
    sealed class Storeys(bool lowerFloorCut, float lower = 191) : IWalkability
    {
        public float GroundHeight(float x, float z) => lowerFloorCut ? 335 : lower;
        public float GroundHeight(float x, float z, float nearY) => GroundHeight(x, z);
        public bool IsWalkable(float x, float z) => true;
        public PathResult FindPath(Vector3 from, Vector3 to) => new([from, to]);
    }
}
