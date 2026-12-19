namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Which terrain normal maps are authored the other way round from the frame the game lights them in (docs/render-terrain.md, "Normal map frame"),
/// and the switch that turns their red channel round. The game's terrain shader reads a layer's tangent along world -X and binormal along +Z while
/// the layer's u runs along +X and v along +Z: that frame lights a map right when R = +dh/du and G = -dh/dv. A map authored with R = -dh/du (the
/// usual DirectX way) is lit mirrored on u.
/// </summary>
public static class NormalFrame
{
    /// <summary>
    /// True (the default) when the maps found <see cref="IsMirrored"/> have their red turned round (r to 1 - r) where they are sampled; false lights
    /// them as the game does. Read by the terrain constants every frame (<c>uCliffExtra.z</c>).
    /// </summary>
    public static bool Fix { get; set; } = true;

    /// <summary>
    /// The side of the level the curl test reads.
    /// </summary>
    public const int WholeSize = 512;

    /// <summary>
    /// The side of the level the chirality test reads.
    /// </summary>
    public const int LocalSize = 128;

    /// <summary>
    /// The least ratio of the two readings' residuals (larger over smaller) for a verdict.
    /// </summary>
    const double MinRatio = 1.2;

    /// <summary>
    /// True when the normal map, given as RGBA8 at <see cref="WholeSize"/>² and <see cref="LocalSize"/>², is authored with R = -dh/du. It must be
    /// integrable clearly better read that way (the share of its slopes no height explains, <see cref="NormalHeight.CurlShare"/>, under the
    /// terrain reading's by <see cref="MinRatio"/>) and its slopes must turn the way of that convention locally (<see cref="Chirality"/> above 0).
    /// </summary>
    public static bool IsMirrored(byte[] whole, byte[] local)
    {
        double terrain = NormalHeight.CurlShare(whole, WholeSize, false), standard = NormalHeight.CurlShare(whole, WholeSize, true);
        double ratio = Math.Max(terrain, standard) / Math.Max(Math.Min(terrain, standard), 1e-9);
        return standard < terrain && ratio >= MinRatio && Chirality(local, LocalSize) > 0;
    }

    /// <summary>
    /// The correlation of dp/dv (central differences along the rows, wrapping) with dq/du (along the columns), each with its mean removed, for the
    /// slopes p = x / z and q = y / z: about -1 for a height field read in the terrain convention, +1 in the standard one.
    /// </summary>
    static double Chirality(byte[] rgba, int size)
    {
        int count = size * size;
        float[] p = new float[count], q = new float[count];
        NormalHeight.Slopes(rgba, count, p, q);
        for (int i = 0; i < count; i++) q[i] = -q[i];

        double[] dpdv = new double[count], dqdu = new double[count];
        double meanA = 0, meanB = 0;
        for (int v = 0; v < size; v++)
            for (int u = 0; u < size; u++)
            {
                int i = v * size + u;
                dpdv[i] = p[(v + 1) % size * size + u] - p[(v + size - 1) % size * size + u];
                dqdu[i] = q[v * size + (u + 1) % size] - q[v * size + (u + size - 1) % size];
                meanA += dpdv[i];
                meanB += dqdu[i];
            }
        meanA /= count;
        meanB /= count;

        double ab = 0, aa = 0, bb = 0;
        for (int i = 0; i < count; i++)
        {
            double a = dpdv[i] - meanA, b = dqdu[i] - meanB;
            ab += a * b;
            aa += a * a;
            bb += b * b;
        }
        return aa > 0 && bb > 0 ? ab / Math.Sqrt(aa * bb) : 0;
    }
}
