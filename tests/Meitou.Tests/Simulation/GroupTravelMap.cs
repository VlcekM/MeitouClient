using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Flat ground over a block of zones with walls on it, as navmeshes from the game's own builder (no install needed). Coordinates are units from
/// the first zone's corner.
/// </summary>
sealed class GroupTravelMap
{
    /// <summary>
    /// The height of the ground, above the water.
    /// </summary>
    public const float Ground = 200;

    /// <summary>
    /// How far a zone's geometry goes on past its border, and how far from the border its seeds lie.
    /// </summary>
    const float Margin = 72, SeedInset = 100;

    /// <summary>
    /// The first zone.
    /// </summary>
    static readonly ZoneCoordinate First = new(32, 32);

    /// <summary>
    /// The builder's settings.
    /// </summary>
    static readonly NavBuildSettings Settings = new() { Threads = 2 };

    /// <summary>
    /// The walls, from corner to corner.
    /// </summary>
    readonly (float X0, float Z0, float X1, float Z1)[] _walls;

    /// <summary>
    /// A map of <paramref name="columns"/> by <paramref name="rows"/> zones.
    /// </summary>
    public GroupTravelMap(int columns, int rows, params (float X0, float Z0, float X1, float Z1)[] walls)
    {
        _walls = walls;
        var meshes = new ConcurrentDictionary<ZoneCoordinate, ZoneNavMesh>();
        Parallel.For(0, columns * rows, k =>
        {
            var zone = new ZoneCoordinate(First.X + k % columns, First.Y + k / columns);
            meshes[zone] = Build(zone);
        });
        Meshes = meshes;
    }

    /// <summary>
    /// The zones' meshes.
    /// </summary>
    public IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> Meshes { get; }

    /// <summary>
    /// The place at <paramref name="x"/>, <paramref name="z"/>.
    /// </summary>
    public static Vector3 At(float x, float z) => Corner(First) + new Vector3(x, 0, z);

    /// <summary>
    /// The corner of a zone, on the ground.
    /// </summary>
    static Vector3 Corner(ZoneCoordinate zone)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        return new((float)x, Ground, (float)z);
    }

    /// <summary>
    /// One zone's mesh, with the parts of the walls near it.
    /// </summary>
    ZoneNavMesh Build(ZoneCoordinate zone)
    {
        const float size = WorldLayout.ZoneSize;
        var min = Corner(zone);
        var geometry = new ZoneGeometry { Zone = zone, ZoneMin = new(min.X, min.Z), ZoneMax = new(min.X + size, min.Z + size), Margin = Margin };
        AddGround(geometry, min - new Vector3(Margin, 0, Margin), size + 2 * Margin);
        foreach (var wall in _walls)
        {
            var from = Vector3.Max(At(wall.X0, wall.Z0), min - new Vector3(4 * Margin));
            var to = Vector3.Min(At(wall.X1, wall.Z1), min + new Vector3(size + 4 * Margin));
            if (from.X < to.X && from.Z < to.Z) AddWall(geometry, from, to);
        }

        foreach (float x in (float[])[SeedInset, size - SeedInset])
            foreach (float z in (float[])[SeedInset, size - SeedInset])
                geometry.Seeds.Add(min + new Vector3(x, 0, z));

        return ZoneNavMeshBuilder.Build(geometry, Settings, out _).WithoutPruned();
    }

    /// <summary>
    /// A square of ground, facing up.
    /// </summary>
    static void AddGround(ZoneGeometry geometry, Vector3 corner, float size)
    {
        int a = geometry.AddVertex(corner), b = geometry.AddVertex(corner + new Vector3(size, 0, 0));
        int c = geometry.AddVertex(corner + new Vector3(size, 0, size)), d = geometry.AddVertex(corner + new Vector3(0, 0, size));
        geometry.AddTriangle(a, d, c, NavArea.Ground);
        geometry.AddTriangle(a, c, b, NavArea.Ground);
    }

    /// <summary>
    /// A solid wall 70 high: its six faces, outward-facing, and the ground under it cut out.
    /// </summary>
    static void AddWall(ZoneGeometry geometry, Vector3 from, Vector3 to)
    {
        float low = Ground - 10, high = Ground + 70;
        var v = new int[8];
        for (int i = 0; i < 8; i++)
            v[i] = geometry.AddVertex(new((i & 1) == 0 ? from.X : to.X, (i & 2) == 0 ? low : high, (i & 4) == 0 ? from.Z : to.Z));

        foreach (int[] q in (int[][])[[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]])
        {
            geometry.AddTriangle(v[q[0]], v[q[1]], v[q[2]], NavArea.Null);
            geometry.AddTriangle(v[q[0]], v[q[2]], v[q[3]], NavArea.Null);
        }

        geometry.Carvers.Add(new NavVolume([new(from.X, from.Z), new(to.X, from.Z), new(to.X, to.Z), new(from.X, to.Z)], low, high));
    }
}
