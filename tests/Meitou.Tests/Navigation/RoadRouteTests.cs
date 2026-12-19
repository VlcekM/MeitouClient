using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Towns;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Long routes by the roads past the player's buildings (docs/game/pathfinding.md "Roads"), on flat synthetic terrain with no zone loaded, so the
/// whole answer is the long route.
/// </summary>
public class RoadRouteTests
{
    /// <summary>
    /// The flat terrain's height (above <see cref="WorldWater.Height"/>, so dry).
    /// </summary>
    const float Ground = 200;

    /// <summary>
    /// Half the walled square's side, centred on the world origin.
    /// </summary>
    const float Half = 1000;

    /// <summary>
    /// A wall's thickness.
    /// </summary>
    const float Thick = 20;

    /// <summary>
    /// A walled square over a road that runs straight through it north to south (-Z to +Z), its only gap in the south wall beside the road, as in a
    /// player save (docs/game/pathfinding.md "Roads"): a walker inside bound north on the road walked it to the north wall and turned back there.
    /// </summary>
    [Fact]
    public void A_road_route_out_of_a_walled_town_leaves_by_the_gate_not_along_the_road_to_the_wall()
    {
        var walk = new NavmeshWalkability((x, z) => Ground) { Roads = new RoadNetwork([Road()]) };
        walk.Coarse.SetPlayerObstacles(Walls());
        var from = new Vector3(0, Ground, 300);
        var to = new Vector3(0, Ground, -20000);

        Assert.True(walk.Coarse.CrossesPlayerBuildings(from, to), "the straight way must cross the north wall, or the test no longer discriminates");

        var path = walk.FindPath(from, to, new NavAgent { RoadPreference = 0.3f });

        Assert.True(path.Found);
        for (int i = 1; i < path.Points.Count; i++)
        {
            var (a, b) = (path.Points[i - 1], path.Points[i]);
            Assert.False(walk.Coarse.CrossesPlayerBuildings(a, b), $"leg {i} from {a} to {b} crosses a wall");
        }

        // It heads south for the gate first, not north along the road.
        var first = path.Points.First(p => Vector3.Distance(p, from) > 1);
        Assert.True(first.Z > from.Z, $"the route's first step goes to {first}, away from the gate");
    }

    /// <summary>
    /// Without the player's buildings the road is walked as it lies.
    /// </summary>
    [Fact]
    public void A_road_with_no_player_building_across_it_is_followed()
    {
        var walk = new NavmeshWalkability((x, z) => Ground) { Roads = new RoadNetwork([Road()]) };
        var from = new Vector3(0, Ground, 300);
        var to = new Vector3(0, Ground, -20000);

        var path = walk.FindPath(from, to, new NavAgent { RoadPreference = 0.3f });

        Assert.True(path.Found);
        Assert.All(path.Points, p => Assert.InRange(p.X, -200, 200));
    }

    /// <summary>
    /// An unreachable goal over <see cref="RoadNetwork.LoadedMinTrip"/> away on loaded ground still returns <see cref="PathResult.ShutOff"/> (and
    /// is remembered unreachable) even when a road runs between start and goal.
    /// </summary>
    [Fact]
    public void An_unreachable_goal_over_loaded_min_trip_with_a_road_between_is_shut_off()
    {
        var zone = new ZoneCoordinate(32, 32);
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        float x0 = (float)ox, z0 = (float)oz;
        float cz = z0 + 2000;
        var mesh = new ZoneNavMesh
        {
            ZoneX = zone.X,
            ZoneZ = zone.Y,
            Vertices =
            [
                new(x0 + 200, Ground, cz - 200), new(x0 + 600, Ground, cz - 200),
                new(x0 + 600, Ground, cz + 200), new(x0 + 200, Ground, cz + 200),
                new(x0 + 3200, Ground, cz - 200), new(x0 + 3600, Ground, cz - 200),
                new(x0 + 3600, Ground, cz + 200), new(x0 + 3200, Ground, cz + 200),
            ],
            Polygons = [[0, 1, 2, 3], [4, 5, 6, 7]],
            Neighbours = [[-1, -1, -1, -1], [-1, -1, -1, -1]],
            Areas = [0, 0],
            Kept = [true, true],
            BoundsMin = new(x0, z0),
            BoundsMax = new(x0 + WorldLayout.ZoneSize, z0 + WorldLayout.ZoneSize),
        };

        var roadPoints = Enumerable.Range(0, 10).Select(i => new Vector3(x0 + 200 + i * 400, Ground, cz)).ToList();
        var roads = new RoadNetwork([new RoadPath("across", 80, 1, 2, 3600, roadPoints)]);
        var walk = new NavmeshWalkability((x, z) => Ground) { Roads = roads };
        walk.SetWorld(NavWorld.Empty.With(mesh));

        var from = new Vector3(x0 + 400, Ground, cz);
        var to = new Vector3(x0 + 3400, Ground, cz);
        var agent = new NavAgent { RoadPreference = 0.3f };

        Assert.NotNull(roads.Route(new(from.X, from.Z), new(to.X, to.Z), agent.RoadPreference, RoadNetwork.LoadedMinTrip));

        var first = walk.FindPath(from, to, agent);
        Assert.False(first.Found);
        Assert.True(first.Unreachable);

        var remembered = walk.FindPath(from + new Vector3(10, 0, 0), to, agent);
        Assert.False(remembered.Found);
        Assert.True(remembered.Unreachable);
    }

    /// <summary>
    /// One road along x = 0 from z 20000 to z -30000, a point every 1000.
    /// </summary>
    static RoadPath Road()
    {
        var points = Enumerable.Range(0, 51).Select(i => new Vector3(0, Ground, 20000 - i * 1000)).ToList();
        return new RoadPath("road", 40, 1, 2, 50000, points);
    }

    /// <summary>
    /// The square's four walls as footprints, the corners overlapping; the south wall has a gap from x 400 to 700.
    /// </summary>
    static List<Vector2[]> Walls() =>
    [
        Box(-Half - Thick, -Half - Thick, Half + Thick, -Half),
        Box(-Half - Thick, -Half - Thick, -Half, Half + Thick),
        Box(Half, -Half - Thick, Half + Thick, Half + Thick),
        Box(-Half - Thick, Half, 400, Half + Thick),
        Box(700, Half, Half + Thick, Half + Thick),
    ];

    /// <summary>
    /// An axis-aligned rectangle's corners (X/Z).
    /// </summary>
    static Vector2[] Box(float x0, float z0, float x1, float z1) => [new(x0, z0), new(x1, z0), new(x1, z1), new(x0, z1)];
}
