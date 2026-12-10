using System.Numerics;
using Meitou.Simulation.Cadence;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The far cadence's disc lookup (<see cref="ProximityGrid"/>, docs/simulation.md "Far cadence"): its answer is the plain scan's, whatever the grid
/// does inside (cells, the reach set, the few-discs scan).
/// </summary>
public class ProximityGridTests
{
    #region Reference

    /// <summary>
    /// A disc as the grid takes it.
    /// </summary>
    /// <param name="Centre">Where the disc is.</param>
    /// <param name="Radius">How far it reaches.</param>
    sealed record Disc(Vector3 Centre, float Radius);

    /// <summary>
    /// The radii the random discs take: the widest sets the grid's cell, the others sit inside it.
    /// </summary>
    static readonly float[] Radii = [40, 100, 100, 250];

    /// <summary>
    /// The grid's cell width for discs of the widest radius <paramref name="widest"/> (<c>ProximityGrid.Build</c>'s: a margin over the radius).
    /// </summary>
    static float CellWidth(float widest) => MathF.Max(widest * 1.001f, 1);

    /// <summary>
    /// The answer the grid must give: does any disc cover the point, by looking at every disc (the distance at most the radius, on the ground
    /// plane when <paramref name="planar"/>).
    /// </summary>
    static bool ScanCovers(IEnumerable<Disc> discs, Vector3 at, bool planar)
    {
        foreach (var disc in discs)
        {
            if (DistanceSquared(disc.Centre, at, planar) <= disc.Radius * disc.Radius) return true;
        }

        return false;
    }

    /// <summary>
    /// The squared distance, on the ground plane when <paramref name="planar"/>.
    /// </summary>
    static float DistanceSquared(Vector3 a, Vector3 b, bool planar)
    {
        if (!planar) return Vector3.DistanceSquared(a, b);

        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    #endregion

    #region Inputs

    /// <summary>
    /// <paramref name="count"/> discs of whole-number centres in a 4000 by 4000 square (a few heights) with the radii of <see cref="Radii"/>.
    /// </summary>
    static List<Disc> RandomDiscs(Random random, int count)
    {
        var discs = new List<Disc>();

        for (int i = 0; i < count; i++)
        {
            var centre = new Vector3(random.Next(-2000, 2000), random.Next(-3, 4) * 40, random.Next(-2000, 2000));
            discs.Add(new Disc(centre, Radii[random.Next(Radii.Length)]));
        }

        return discs;
    }

    /// <summary>
    /// A grid holding <paramref name="discs"/>, built.
    /// </summary>
    static ProximityGrid GridOf(IEnumerable<Disc> discs, bool planar)
    {
        var grid = new ProximityGrid(planar);
        foreach (var disc in discs) grid.Add(disc.Centre, disc.Radius);

        grid.Build();
        return grid;
    }

    /// <summary>
    /// Points a lookup could get wrong: random ones over the discs' square, and for each disc points exactly on its radius (along both axes and a
    /// 3-4-5 diagonal, exact in floats), one step inside and one step outside them, and straight above it.
    /// </summary>
    static List<Vector3> PointsAround(Random random, IReadOnlyList<Disc> discs)
    {
        var points = new List<Vector3>();
        for (int i = 0; i < 2000; i++) points.Add(new Vector3(random.Next(-2600, 2600), random.Next(-3, 4) * 40, random.Next(-2600, 2600)));

        foreach (var disc in discs)
        {
            var c = disc.Centre;
            float r = disc.Radius;
            float k = r / 5;

            Vector3[] onEdge = [c + new Vector3(r, 0, 0), c - new Vector3(r, 0, 0), c + new Vector3(0, 0, r), c - new Vector3(0, 0, r),
                c + new Vector3(3 * k, 0, 4 * k), c + new Vector3(-4 * k, 0, 3 * k)];

            foreach (var edge in onEdge)
            {
                points.Add(edge);
                points.Add(edge + (edge - c) * 0.001f);
                points.Add(edge - (edge - c) * 0.001f);
            }

            points.Add(c + new Vector3(0, r, 0));
            points.Add(c + new Vector3(0, r + 1, 0));
            points.Add(c + new Vector3(0, 3 * r, 0));
        }

        return points;
    }

    /// <summary>
    /// Points on the grid's cell borders and a step either side of each: the columns and rows <paramref name="cell"/> apart, across the discs'
    /// square.
    /// </summary>
    static List<Vector3> BorderPoints(float cell)
    {
        var points = new List<Vector3>();
        int span = (int)(2600 / cell) + 1;

        for (int column = -span; column <= span; column++)
        for (int row = -span; row <= span; row += 3)
        {
            float x = column * cell, z = row * cell;
            points.Add(new Vector3(x, 0, z));
            points.Add(new Vector3(MathF.BitDecrement(x), 0, MathF.BitIncrement(z)));
            points.Add(new Vector3(MathF.BitIncrement(x), 0, MathF.BitDecrement(z)));
        }

        return points;
    }

    #endregion

    #region Equivalence

    /// <summary>
    /// Fails when the grid's answer differs from the scan's at any of <paramref name="points"/>; returns how many it covered, so a test can see it
    /// asked a mix of covered and uncovered points.
    /// </summary>
    static int AssertSameAsScan(ProximityGrid grid, IReadOnlyList<Disc> discs, IEnumerable<Vector3> points, bool planar)
    {
        int covered = 0;

        foreach (var at in points)
        {
            bool expected = ScanCovers(discs, at, planar);
            Assert.True(expected == grid.Covers(at), $"{at} (planar {planar}, {discs.Count} discs): the scan says {expected}");
            if (expected) covered++;
        }

        return covered;
    }

    /// <summary>
    /// Random points and points on every disc's radius answer as a scan of the discs does, for few discs (scanned by the grid itself), just past
    /// that limit (cells) and many, measured in 3D or on the ground plane. Catches a cell lookup that misses a neighbouring cell's disc, a distance
    /// compared with <c>&lt;</c> rather than <c>&lt;=</c>, or a plane measured in 3D (and the other way round).
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(40, false)]
    [InlineData(40, true)]
    [InlineData(600, false)]
    [InlineData(600, true)]
    public void A_lookup_answers_as_a_scan_of_the_discs_does(int count, bool planar)
    {
        var random = new Random(count * 2 + (planar ? 1 : 0));
        var discs = RandomDiscs(random, count);
        var points = PointsAround(random, discs);
        var grid = GridOf(discs, planar);

        int covered = AssertSameAsScan(grid, discs, points, planar);

        Assert.InRange(covered, 1, points.Count - 1);
    }

    /// <summary>
    /// Points on the borders between cells, and a float step either side of them, answer as the scan does: a disc whose cell is next to the point's
    /// is still found.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Points_on_cell_borders_answer_as_a_scan_does(bool planar)
    {
        var random = new Random(77);
        var discs = RandomDiscs(random, 120);
        var grid = GridOf(discs, planar);
        var points = BorderPoints(CellWidth(discs.Max(d => d.Radius)));

        int covered = AssertSameAsScan(grid, discs, points, planar);

        Assert.InRange(covered, 1, points.Count - 1);
    }

    /// <summary>
    /// Points far outside the discs' square (and so far outside every cell with a disc in or next to it) are covered by none, as the scan says, and
    /// a point just outside the square is still answered right.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(300)]
    public void Points_far_outside_the_grid_are_covered_by_none(int count)
    {
        var random = new Random(5);
        var discs = RandomDiscs(random, count);
        var grid = GridOf(discs, planar: false);
        var far = new List<Vector3>();

        foreach (float distance in new[] { 3000f, 5000f, 1e5f, 1e8f })
        {
            far.AddRange([new(distance, 0, 0), new(-distance, 0, 5), new(0, 0, distance), new(7, 100, -distance), new(distance, 0, -distance)]);
        }

        AssertSameAsScan(grid, discs, far, planar: false);
        Assert.All(far.Where(p => MathF.Abs(p.X) >= 1e5f || MathF.Abs(p.Z) >= 1e5f), at => Assert.False(grid.Covers(at), $"{at}"));
    }

    #endregion

    #region Empty and reused

    /// <summary>
    /// A grid with no disc covers nothing, built or not, and one emptied by <see cref="ProximityGrid.Clear"/> covers nothing again.
    /// </summary>
    [Fact]
    public void An_empty_grid_covers_nothing_and_a_cleared_one_forgets_its_discs()
    {
        var grid = new ProximityGrid();
        grid.Build();

        Assert.True(grid.Empty);
        Assert.False(grid.Covers(Vector3.Zero));
        Assert.False(grid.Covers(new Vector3(1e6f, 0, -1e6f)));

        var random = new Random(9);
        var discs = RandomDiscs(random, 50);
        foreach (var disc in discs) grid.Add(disc.Centre, disc.Radius);

        grid.Build();

        Assert.False(grid.Empty);
        Assert.True(grid.Covers(discs[0].Centre));

        grid.Clear();
        grid.Build();

        Assert.True(grid.Empty);
        Assert.All(discs, disc => Assert.False(grid.Covers(disc.Centre)));
    }

    /// <summary>
    /// A grid refilled with other discs (the cadence does it every tick, many discs then few and back) answers for the new ones only: nothing of the
    /// last fill's cells is left behind.
    /// </summary>
    [Fact]
    public void A_refilled_grid_answers_for_its_new_discs_only()
    {
        var random = new Random(31);
        var grid = new ProximityGrid();

        foreach (int count in new[] { 200, 7, 90, 3, 0, 150 })
        {
            var discs = RandomDiscs(random, count);
            grid.Clear();
            foreach (var disc in discs) grid.Add(disc.Centre, disc.Radius);

            grid.Build();

            AssertSameAsScan(grid, discs, PointsAround(random, discs), planar: false);
        }
    }

    #endregion
}
