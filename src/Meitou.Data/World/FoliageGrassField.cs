namespace Meitou.Data.World;

/// <summary>
/// The grass blades of one GRASS patch over a square page of its zone (docs/formats/foliage.md, "Grass blades"), by the game
/// grass loader's rule: <c>density × 0.005 × area × grass density setting</c> candidates, each at a uniform random point;
/// kept when the ground's slope there is at most the grass's <c>max slope</c>, a random number is below the density map
/// (0..1) there, and (when either altitude limit is set) the height is inside them. A kept blade gets one random scale
/// (0..1, used for both width and height) and a random yaw. The game draws its numbers from a table it fills from the clock
/// each time a zone is loaded (docs/formats/foliage.md, "Grass blades"), so its blades stand elsewhere every session; this
/// field is seeded by page and grass instead: deterministic, by the same rule.
/// </summary>
public static class FoliageGrassField
{
    /// <summary>
    /// Floats per blade: x, y, z, scale (0..1), yaw (radians).
    /// </summary>
    public const int Stride = 5;

    /// <summary>
    /// Each worker thread's blade buffer: a page's blades are collected here and copied out at their exact size (a list sized for the candidates was
    /// mostly empty and on the large object heap).
    /// </summary>
    [ThreadStatic] static List<float>? s_scratch;
    /// <summary>
    /// Each worker thread's generator, reseeded per page and patch (its 2.5 KB state was a new array every call).
    /// </summary>
    [ThreadStatic] static FoliageRandom? s_random;

    /// <summary>
    /// Checkpoints in <see cref="BladesWithPrefixes"/>: the blade count after each 1/<see cref="PrefixSteps"/> of the candidates.
    /// </summary>
    public const int PrefixSteps = 64;

    /// <summary>
    /// The blades in the page from (<paramref name="x0"/>, <paramref name="z0"/>) of side <paramref name="size"/>, as
    /// <see cref="Stride"/> floats each.
    /// </summary>
    public static float[] Blades(FoliageGrassPatch patch, FoliageGround ground, float x0, float z0, float size, float densitySetting = 1) =>
        BladesWithPrefixes(patch, ground, x0, z0, size, out _, densitySetting);

    /// <summary>
    /// <see cref="Blades"/> plus <paramref name="prefixes"/> (<see cref="PrefixSteps"/> + 1 entries): how many blades the first
    /// i/<see cref="PrefixSteps"/> of the candidates gave. The candidates come from one random sequence in order, so the blades
    /// for a lower density setting are exactly the first ones of a higher setting's, and a page generated at the highest
    /// setting can show any lower one by drawing a prefix (<see cref="PrefixCount"/>).
    /// </summary>
    public static float[] BladesWithPrefixes(FoliageGrassPatch patch, FoliageGround ground, float x0, float z0, float size, out int[] prefixes,
        float densitySetting = 1) =>
        Generate(patch, ground, x0, z0, size, out prefixes, densitySetting) is { } blades ? [.. blades] : [];

    /// <summary>
    /// <see cref="BladesWithPrefixes"/> into an array rented from <see cref="System.Buffers.ArrayPool{T}.Shared"/> (empty, not rented, without
    /// blades): its first <paramref name="floats"/> hold the blades. The caller returns it.
    /// </summary>
    public static float[] RentBladesWithPrefixes(FoliageGrassPatch patch, FoliageGround ground, float x0, float z0, float size, out int[] prefixes,
        out int floats, float densitySetting = 1)
    {
        var blades = Generate(patch, ground, x0, z0, size, out prefixes, densitySetting);
        floats = blades?.Count ?? 0;
        if (floats == 0) return [];
        var rented = System.Buffers.ArrayPool<float>.Shared.Rent(floats);
        blades!.CopyTo(rented);
        return rented;
    }

    /// <summary>
    /// The blades into this thread's scratch list (valid until its next call); null when the page can have none.
    /// </summary>
    static List<float>? Generate(FoliageGrassPatch patch, FoliageGround ground, float x0, float z0, float size, out int[] prefixes,
        float densitySetting)
    {
        var grass = patch.Grass;
        prefixes = new int[PrefixSteps + 1];
        int candidates = (int)(grass.PerSquareUnit * densitySetting * size * size);
        if (candidates <= 0) return null;
        // Where the patch's density is 0 throughout the page every candidate is dropped (it keeps a blade only for a random number below the
        // density), so none is drawn: most pages of a zone's patches, and most of a town's loading-screen grass time.
        if (!AnyDensity(patch, x0, z0, size)) return null;
        uint seed = FoliageNoise.Hash((int)MathF.Floor(x0 + patch.OriginX), (int)MathF.Floor(z0 + patch.OriginZ))
            ^ (uint)FoliageRandom.LeadingInteger(grass.StringId) * 2654435761u
            ^ (uint)patch.Channel;
        var rng = s_random ??= new FoliageRandom(seed);
        rng.Seed(seed);
        bool limits = grass.MinAltitude != 0 || grass.MaxAltitude != 0;
        float lo = grass.MinAltitude == 0 ? float.NegativeInfinity : grass.MinAltitude;
        float hi = grass.MaxAltitude == 0 ? float.PositiveInfinity : grass.MaxAltitude;
        var result = s_scratch ??= new List<float>(1 << 16);
        result.Clear();
        int step = 1;
        for (int n = 0; n < candidates; n++)
        {
            while (step <= PrefixSteps && (long)n * PrefixSteps >= (long)step * candidates) prefixes[step++] = result.Count / Stride;
            float x = x0 + size * rng.Float(0, 1);
            float z = z0 + size * rng.Float(0, 1);
            if (ground.Slope(x, z) > grass.MaxSlope) continue;
            float r = rng.Float(0, 1);
            if (DensityAt(patch, x, z) <= r) continue;
            float y = ground.Height(x, z);
            if (limits && (y < lo || y > hi)) continue;
            result.Add(x);
            result.Add(y);
            result.Add(z);
            result.Add(rng.Float(0, 1));
            result.Add(rng.Float(0, MathF.Tau));
        }
        while (step <= PrefixSteps) prefixes[step++] = result.Count / Stride;
        return result;
    }

    /// <summary>
    /// The number of leading blades that a density setting of <paramref name="fraction"/> (0..1) of the generated one shows.
    /// </summary>
    public static int PrefixCount(int[] prefixes, float fraction)
    {
        float at = Math.Clamp(fraction, 0, 1) * PrefixSteps;
        int i = Math.Min((int)at, PrefixSteps - 1);
        return prefixes[i] + (int)((prefixes[i + 1] - prefixes[i]) * (at - i));
    }

    /// <summary>
    /// Whether a sample of the patch's density map that <see cref="DensityAt"/> can read anywhere in the square is above 0.
    /// </summary>
    static bool AnyDensity(FoliageGrassPatch patch, float x0, float z0, float size)
    {
        const int n = FoliageGround.Size;
        if (x0 + size < patch.X0 || x0 > patch.X1 || z0 + size < patch.Z0 || z0 > patch.Z1) return false;

        int i0 = Math.Clamp((int)MapCoordinate(x0, patch.X0, patch.X1), 0, n - 1);
        int i1 = Math.Clamp((int)MapCoordinate(x0 + size, patch.X0, patch.X1) + 1, 0, n - 1);
        int j0 = Math.Clamp((int)MapCoordinate(z0, patch.Z0, patch.Z1), 0, n - 1);
        int j1 = Math.Clamp((int)MapCoordinate(z0 + size, patch.Z0, patch.Z1) + 1, 0, n - 1);
        var d = patch.Density;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
                if (d[j * n + i] != 0) return true;
        return false;
    }

    /// <summary>
    /// The patch's density (0..1) at a world point, by the game's bilinear density map read (<c>FUN_140a6bd10</c>, <b>Verified</b> by disassembly):
    /// 0 outside [left, right) × [top, bottom) of the zone, the map coordinate from <see cref="MapCoordinate"/>, 0 when it reaches the last column
    /// or row, and each texel scaled to 0..1 before the two blends (X, then Z).
    /// </summary>
    public static float DensityAt(FoliageGrassPatch patch, float x, float z)
    {
        const int n = FoliageGround.Size;
        if (x < patch.X0 || x >= patch.X1 || z < patch.Z0 || z >= patch.Z1) return 0;

        float u = MapCoordinate(x, patch.X0, patch.X1), v = MapCoordinate(z, patch.Z0, patch.Z1);
        int i = (int)u, j = (int)v;
        if (i >= n - 1 || j >= n - 1) return 0;

        float fu = u - i, fv = v - j;
        var d = patch.Density;
        float top = (1 - fu) * Texel(d, j * n + i) + fu * Texel(d, j * n + i + 1);
        float bottom = (1 - fu) * Texel(d, (j + 1) * n + i) + fu * Texel(d, (j + 1) * n + i + 1);
        return (1 - fv) * top + fv * bottom;
    }

    /// <summary>
    /// A world coordinate as a density map coordinate, texel <c>k</c> at <c>k</c> (<c>FUN_140a6bd10</c>): (map size − 2) × the distance from the
    /// zone's edge / its width − 0.5, then + 1.0 in double, so the edge lies half a texel in and the 129 texels span 127 cells. Float arithmetic as
    /// the game's.
    /// </summary>
    static float MapCoordinate(float v, float left, float right) =>
        (float)((double)((FoliageGround.Size - 2) * (v - left) / (right - left) - 0.5f) + 1.0);

    /// <summary>
    /// A density map byte as 0..1 (× the game's 1/255 constant).
    /// </summary>
    static float Texel(byte[] d, int index) => d[index] * (1f / 255f);
}