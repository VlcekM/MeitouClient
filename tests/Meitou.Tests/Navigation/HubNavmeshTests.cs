using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using Meitou.Simulation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// The navmesh pipeline on The Hub (zones 20.32 and 21.32) against the Kenshi install.
/// </summary>
[Slow]
[Collection(InstallNavmeshCollection.Name)]
public class HubNavmeshTests
{
    static readonly ZoneCoordinate West = new(20, 32), East = new(21, 32);

    static string Pin(PathResult path) =>
        path.Found
            ? string.Join("\n", path.Points.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.X:R},{p.Y:R},{p.Z:R}")))
            : "none";

    [Fact]
    public void The_hub_paths_keep_their_exact_points()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");
        var west = InstallNavmesh.Zone(West).Full;
        var east = InstallNavmesh.Zone(East).Full;
        var doors = new NavDoors();
        var house = new NavQuery(NavWorld.Empty.With(west.WithoutPruned()), doors);
        var street = new Vector3(-51290, 1566, 2625);
        var floor = new Vector3(-51158, 1579, 2664);
        Assert.Equal(HubPathPins.StreetToHouseFloor.ReplaceLineEndings("\n"), Pin(house.FindPath(street, floor)));
        Assert.Equal(HubPathPins.HouseFloorToStreet.ReplaceLineEndings("\n"), Pin(house.FindPath(floor, street)));
        // With the Storm House door (placement 4933) closed the room is shut (its walls are solid).
        doors.Close("20.32:4933-Newwworld-INGAME");
        Assert.False(house.FindPath(street, floor).Found);
        doors.Open("20.32:4933-Newwworld-INGAME");
        Assert.True(house.FindPath(street, floor).Found);
        var query = new NavQuery(NavWorld.Empty.With(west.WithoutPruned()).With(east.WithoutPruned()));
        Vector3 At(float x, float z) => new(x, 0, z);
        var outsideWest = At(-53500, 2000);
        var centre = At(-51000, 2900);
        var outsideEast = At(-49500, 3500);
        Assert.Equal(HubPathPins.WestToCentre.ReplaceLineEndings("\n"), Pin(query.FindPath(outsideWest, centre)));
        Assert.Equal(HubPathPins.CentreToEast.ReplaceLineEndings("\n"), Pin(query.FindPath(centre, outsideEast)));
        Assert.Equal(HubPathPins.WestToEast.ReplaceLineEndings("\n"), Pin(query.FindPath(outsideWest, outsideEast)));
        var doorsClosed = new NavAgent { DoorsClosed = true };
        Assert.Equal(HubPathPins.WestToCentreDoorsClosed.ReplaceLineEndings("\n"), Pin(query.FindPath(outsideWest, centre, doorsClosed)));
    }

    /// <summary>
    /// A polygon over a hollow north of the Hub, its corners on the ground, reads the ground where it leaves its plane by ~40
    /// (the original's mesh: 1246.5), not the plane (docs/game/pathfinding.md "Polygon heights"; a walker there was blocked on every step north).
    /// </summary>
    [Fact]
    public void A_polygon_over_a_hollow_reads_the_ground_not_its_plane()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");
        Assert.True(InstallNavmesh.Zone(West).Full.TryHighestAt(-50695, 807, out float height));
        Assert.InRange(height, 1242, 1251);
    }
}
