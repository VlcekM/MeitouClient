using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Where water and land join on the navmesh (docs/game/pathfinding.md "Terrain", "Banks"): over a bank up to the terrain's slope limit, not over a
/// steeper one, however little of it stands out of the water.
/// </summary>
[Collection(InstallNavmeshCollection.Name)]
public sealed class RiverBankTests
{
    /// <summary>
    /// The zone of a Hive village with a river through it.
    /// </summary>
    static readonly ZoneCoordinate HiveVillage = new(8, 34);

    /// <summary>
    /// How far from the waterline the point on land and the point in the water are.
    /// </summary>
    const float Beside = 8;

    /// <summary>
    /// How far from the place a way between the two may lead: farther off it is another bank's.
    /// </summary>
    const float Reach = 24;

    /// <summary>
    /// Banks of 52 to 57 degrees, which the original's tile keeps apart: a place on the waterline and the way to land.
    /// </summary>
    static readonly (Vector2 Middle, Vector2 ToLand)[] Steep =
    [
        (new(-109249, 10209), new(0.788f, -0.615f)),
        (new(-109308, 10238), new(-0.764f, 0.645f)),
        (new(-109274, 10274), new(-0.710f, 0.704f)),
    ];

    /// <summary>
    /// Banks of 28 to 29 degrees, over which the original's tile joins water and land.
    /// </summary>
    static readonly (Vector2 Middle, Vector2 ToLand)[] Gentle =
    [
        (new(-109033, 10538), new(0.676f, -0.737f)),
        (new(-109021, 10743), new(-0.897f, 0.441f)),
        (new(-109287, 13160), new(0.885f, -0.465f)),
    ];

    /// <summary>
    /// Builds the Hive village river zone once and verifies steep banks stay separate while gentle banks join water and land.
    /// </summary>
    [Fact, Slow]
    public void Water_and_land_join_where_the_original_joins_them()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");

        using var gatherer = InstallNavmesh.Gatherer();
        var mesh = NavMeshPipeline.BuildZone(gatherer, gatherer.Gather(HiveVillage), InstallNavmesh.Settings, out _, interiors: false);

        foreach (var (bank, joined, cases) in new[] { ("steep", false, Steep), ("gentle", true, Gentle) })
        {
            foreach (var (middle, toLand) in cases)
            {
                int land = FaceAt(mesh, middle + toLand * Beside, (x, z) => gatherer.TerrainHeight(x, z));
                int water = FaceAt(mesh, middle - toLand * Beside, (x, z) => gatherer.TerrainHeight(x, z));
                Assert.True(land >= 0 && water >= 0, $"{bank} bank at {middle}: no face on land ({land}) or in the water ({water})");
                Assert.True(Joined(mesh, land, water, middle) == joined, $"{bank} bank at {middle}: joined is not {joined}");
                Assert.True(NavArea.IsWater(mesh.Areas[water]), $"{bank} bank at {middle}: the river is not water");
            }
        }
    }

    /// <summary>
    /// A long route's slope test on a bank that starts under the water: the ground's real rise counts, not the rise over the surface.
    /// </summary>
    [Theory]
    [InlineData(45, true)]
    [InlineData(35, false)]
    public void A_long_route_takes_a_bank_by_its_real_slope(float degrees, bool tooSteep)
    {
        float rise = MathF.Tan(degrees * MathF.PI / 180);
        float Bank(float x, float z) => WorldWater.Height + (x - CoarseRoute.SlopeStep / 2) * rise;

        Assert.Equal(tooSteep, CoarseRoute.TooSteep(Bank, Vector2.Zero, new Vector2(CoarseRoute.SlopeStep, 0), CoarseRoute.SteepestRise));
    }

    /// <summary>
    /// Under the water the ground's slope does not count: the surface is flat.
    /// </summary>
    [Fact]
    public void A_long_route_swims_over_a_steep_river_bed()
    {
        static float Bed(float x, float z) => WorldWater.Height - 200 + x;

        Assert.False(CoarseRoute.TooSteep(Bed, Vector2.Zero, new Vector2(4 * CoarseRoute.SlopeStep, 0), CoarseRoute.SteepestRise));
    }

    /// <summary>
    /// The face at a point, at the ground's height or the water's where that is higher; -1 for none.
    /// </summary>
    static int FaceAt(ZoneNavMesh mesh, Vector2 at, Func<float, float, float> terrain)
    {
        float y = MathF.Max(terrain(at.X, at.Y), WorldWater.Height);
        var faces = new List<int>();
        mesh.PolygonsAt(at.X, at.Y, faces);
        return faces.Where(p => MathF.Abs(mesh.HeightAt(p, at.X, at.Y) - y) < 14).DefaultIfEmpty(-1).First();
    }

    /// <summary>
    /// Whether faces lead from one to the other over shared edges within <see cref="Reach"/> of <paramref name="middle"/>.
    /// </summary>
    static bool Joined(ZoneNavMesh mesh, int from, int to, Vector2 middle)
    {
        var seen = new HashSet<int> { from };
        var open = new Queue<int>(seen);
        while (open.TryDequeue(out int p))
        {
            if (p == to) return true;

            foreach (var (next, edge) in EdgesOf(mesh, p))
            {
                if (DistanceToEdge(mesh, p, edge, middle) <= Reach && seen.Add(next)) open.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>
    /// The faces beside a face, each with the number of the edge it shares.
    /// </summary>
    static IEnumerable<(int Next, int Edge)> EdgesOf(ZoneNavMesh mesh, int p)
    {
        for (int k = 0; k < mesh.Polygons[p].Length; k++)
            if (mesh.Neighbours[p][k] >= 0) yield return (mesh.Neighbours[p][k], k);

        var links = mesh.LinksOf(p).ToArray();
        for (int i = 0; i + 1 < links.Length; i += 2) yield return (links[i + 1], links[i]);
    }

    /// <summary>
    /// The distance in plan from <paramref name="at"/> to an edge of a face.
    /// </summary>
    static float DistanceToEdge(ZoneNavMesh mesh, int p, int edge, Vector2 at)
    {
        var polygon = mesh.Polygons[p];
        var (a3, b3) = (mesh.Vertices[polygon[edge]], mesh.Vertices[polygon[(edge + 1) % polygon.Length]]);
        var (a, b) = (new Vector2(a3.X, a3.Z), new Vector2(b3.X, b3.Z));
        float t = Math.Clamp(Vector2.Dot(at - a, b - a) / MathF.Max((b - a).LengthSquared(), 1e-6f), 0, 1);
        return Vector2.Distance(at, Vector2.Lerp(a, b, t));
    }
}
