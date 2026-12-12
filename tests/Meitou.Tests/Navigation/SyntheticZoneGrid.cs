using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Synthetic zone meshes without a game install: each zone is a grid of flat square cells, every cell one polygon, so that neighbouring zones'
/// border cells line up. Which cells are joined, how high each lies and which are kept by their own seeds come from a seed, so a zone with the
/// same seed is always the same mesh.
/// </summary>
internal static class SyntheticZoneGrid
{
    /// <summary>
    /// Cells along a zone side.
    /// </summary>
    public const int Cells = 4;

    /// <summary>
    /// Cell heights 6 apart: only the cell across a border at the same height is claimed by (the pruner's seed reach is 4 high) and linked to
    /// (the world's step is 5.5).
    /// </summary>
    public static readonly float[] Apart = [0, 6, 12, 18];

    /// <summary>
    /// Cell heights that differ by 3 or by 6 and more: the cell across a border is claimed and linked at a difference of 3 or none, not at 6 or
    /// more.
    /// </summary>
    public static readonly float[] Mixed = [0, 3, 9, 12];

    /// <summary>
    /// A zone's mesh from <paramref name="seed"/>: random heights from <paramref name="cellHeights"/>, interior walls and own-seed kept cells (closed over the cells' joins, as a
    /// pruned mesh is).
    /// </summary>
    public static ZoneNavMesh Zone(ZoneCoordinate zone, int seed, float[] cellHeights)
    {
        var random = new Random(Mix(zone, seed));
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        float cell = WorldLayout.ZoneSize / (float)Cells;
        var heights = Enumerable.Range(0, Cells * Cells).Select(_ => cellHeights[random.Next(cellHeights.Length)]).ToArray();
        var neighbours = Joins(random);
        var kept = KeptCells(random, neighbours);

        return new ZoneNavMesh
        {
            ZoneX = zone.X,
            ZoneZ = zone.Y,
            Vertices = [.. Enumerable.Range(0, Cells * Cells).SelectMany(c => Corners(c, (float)ox, (float)oz, cell, heights[c]))],
            Polygons = [.. Enumerable.Range(0, Cells * Cells).Select(c => new[] { 4 * c, 4 * c + 1, 4 * c + 2, 4 * c + 3 })],
            Neighbours = neighbours,
            Areas = new byte[Cells * Cells],
            Kept = kept,
            BoundsMin = new((float)ox, (float)oz),
            BoundsMax = new((float)ox + WorldLayout.ZoneSize, (float)oz + WorldLayout.ZoneSize),
        };
    }

    /// <summary>
    /// A random seed for the zone and variant, mixed so that neighbouring zones' sequences are unrelated (<see cref="Random"/> seeded with nearby
    /// numbers gives similar first values).
    /// </summary>
    static int Mix(ZoneCoordinate zone, int variant)
    {
        ulong z = (ulong)(zone.X * 7919 + zone.Y * 104729 + variant * 1299709) + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return (int)((z ^ (z >> 31)) >> 33);
    }

    /// <summary>
    /// The middle of cell <paramref name="cell"/> of the zone <paramref name="mesh"/>, at its height.
    /// </summary>
    public static Vector3 Middle(ZoneNavMesh mesh, int cell) =>
        (mesh.Vertices[4 * cell] + mesh.Vertices[4 * cell + 2]) / 2;

    /// <summary>
    /// The four corners of a cell, counter-clockwise seen from above: edge 0 faces -Z, 1 faces +X, 2 faces +Z, 3 faces -X.
    /// </summary>
    static IEnumerable<Vector3> Corners(int c, float ox, float oz, float cell, float y)
    {
        float x0 = ox + c % Cells * cell, z0 = oz + c / Cells * cell;
        yield return new(x0, y, z0);
        yield return new(x0 + cell, y, z0);
        yield return new(x0 + cell, y, z0 + cell);
        yield return new(x0, y, z0 + cell);
    }

    /// <summary>
    /// Per cell, the cell behind each of its four edges: the next cell where the two are joined (about a third), -1 on the zone's border and at a wall.
    /// </summary>
    static int[][] Joins(Random random)
    {
        var neighbours = Enumerable.Range(0, Cells * Cells).Select(_ => new[] { -1, -1, -1, -1 }).ToArray();
        for (int c = 0; c < Cells * Cells; c++)
        {
            if (c % Cells < Cells - 1 && random.Next(20) < 7) Join(neighbours, c, 1, c + 1, 3);
            if (c / Cells < Cells - 1 && random.Next(20) < 7) Join(neighbours, c, 2, c + Cells, 0);
        }

        return neighbours;
    }

    /// <summary>
    /// Joins cell <paramref name="a"/>'s edge <paramref name="edgeA"/> to cell <paramref name="b"/>'s edge <paramref name="edgeB"/>.
    /// </summary>
    static void Join(int[][] neighbours, int a, int edgeA, int b, int edgeB)
    {
        neighbours[a][edgeA] = b;
        neighbours[b][edgeB] = a;
    }

    /// <summary>
    /// One cell in sixteen kept by their own seeds, with everything joined to them.
    /// </summary>
    static bool[] KeptCells(Random random, int[][] neighbours)
    {
        var kept = new bool[Cells * Cells];
        var queue = new Queue<int>();
        for (int c = 0; c < kept.Length; c++)
        {
            if (random.Next(16) != 0) continue;

            kept[c] = true;
            queue.Enqueue(c);
        }

        while (queue.TryDequeue(out int cell))
        {
            foreach (int next in neighbours[cell].Where(n => n >= 0 && !kept[n]))
            {
                kept[next] = true;
                queue.Enqueue(next);
            }
        }

        return kept;
    }
}
