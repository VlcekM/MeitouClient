using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The terrain the navmesh is built from (docs/game/pathfinding.md, "Terrain"): triangles over every <see cref="SampleStep"/>-th heightmap sample
/// (36 units), on even samples, each quad cut from its (i, j) corner to its (i + 1, j + 1) corner, each corner raised to the water's height. The
/// builder adds them as geometry (<see cref="ZoneGeometryGatherer"/>'s <c>AddTerrain</c>); <see cref="TryHeightAt"/> reads their height at a point.
/// </summary>
internal static class NavTerrainTriangles
{
    /// <summary>
    /// Heightmap samples per terrain quad edge.
    /// </summary>
    public const int SampleStep = 2;

    /// <summary>
    /// The height at world (<paramref name="x"/>, <paramref name="z"/>) on the triangles over <paramref name="ground"/>, a full-resolution window
    /// (<see cref="HeightWindow.Step"/> 1) such as <see cref="ZoneNavMesh.Terrain"/>. A point between the window's last even sample and its edge
    /// takes the nearest quad's edge; false outside the window.
    /// </summary>
    public static bool TryHeightAt(HeightWindow ground, float x, float z, out float height)
    {
        height = 0;
        if (ground.Step != 1) return false;

        var (column, row) = WorldLayout.ToSample(x, z);
        if (!TryQuad(column, ground.Column0, ground.Columns, out int i, out float fu)) return false;
        if (!TryQuad(row, ground.Row0, ground.Rows, out int j, out float fv)) return false;

        float a = Corner(ground, i, j);
        float b = Corner(ground, i + SampleStep, j);
        float c = Corner(ground, i, j + SampleStep);
        float d = Corner(ground, i + SampleStep, j + SampleStep);

        // The quad's triangles (a, c, d) and (a, d, b) meet along its a-d diagonal, as AddTerrain cuts it.
        height = fv >= fu ? a + fu * (d - c) + fv * (c - a) : a + fu * (b - a) + fv * (d - b);
        return true;
    }

    /// <summary>
    /// The window index of the first corner of the quad holding <paramref name="sample"/> (a heightmap column or row) along one axis of a window of
    /// <paramref name="count"/> samples from <paramref name="first"/>, and the sample's fraction across it (0 to 1); false when the sample lies
    /// outside the window or the window holds no whole quad.
    /// </summary>
    static bool TryQuad(double sample, int first, int count, out int index, out float fraction)
    {
        (index, fraction) = (0, 0);
        int last = first + count - 1;
        int low = FloorTo(first + SampleStep - 1, SampleStep);
        int high = FloorTo(last, SampleStep);
        if (high - low < SampleStep || sample < first || sample > last) return false;

        double clamped = Math.Clamp(sample, low, high);
        int corner = Math.Min(FloorTo((int)Math.Floor(clamped), SampleStep), high - SampleStep);
        fraction = (float)((clamped - corner) / SampleStep);
        index = corner - first;
        return true;
    }

    /// <summary>
    /// A triangle corner's height: the window's sample, the water's height where the ground lies under it (as AddTerrain puts the vertex).
    /// </summary>
    static float Corner(HeightWindow ground, int i, int j) => MathF.Max(ground.Height(i, j), WorldWater.Height);

    /// <summary>
    /// <paramref name="value"/> rounded down to a multiple of <paramref name="step"/> (towards negative infinity).
    /// </summary>
    public static int FloorTo(int value, int step) => (int)Math.Floor(value / (double)step) * step;
}
