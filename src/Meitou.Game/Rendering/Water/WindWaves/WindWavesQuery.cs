// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// How the queries sample the cascades, with the settings of the step simulated last: per cascade the UV of a world position is
/// position * scale + shift, then warped.
/// </summary>
struct WindWavesSampling
{
    /// <summary>
    /// Per cascade 1 / its period.
    /// </summary>
    public Vector4 UvScales;

    /// <summary>
    /// Per cascade half a texel, 0.5 / its resolution.
    /// </summary>
    public Vector4 UvShifts;

    /// <summary>
    /// The UV warping of the settings.
    /// </summary>
    public float UvWarpingAmplitude, UvWarpingFrequency;
}

/// <summary>
/// WindWaves_CalculateDisplacementReadbacks on the CPU (QueryDisplacements_WindWaves): the water surface at world positions, from the
/// cascades' displacement texels. The CPU interpolates the cascades exactly where GPU texture filtering rounds to 1/256 of a texel, a few
/// millimetres at most.
/// </summary>
static class WindWavesQuery
{
    /// <summary>
    /// For each position: xyz the displacement of the water surface point found above it, w its remaining horizontal distance to the
    /// position (metres). The search for the point is a fixed point iteration of <paramref name="iterations"/> steps (clamped to
    /// <see cref="WindWavesParameters.MaxReadbackIterations"/>); 0 takes the displacement of the point at the position itself.
    /// <paramref name="texels"/>: a copy of each cascade's displacement texels to read in place of the cascades' own (null: their own).
    /// </summary>
    public static void Query(WindWavesCascade[] cascades, in WindWavesSampling sampling, ReadOnlySpan<Vector2> positions, Span<Vector4> results,
        int iterations, ushort[][]? texels = null)
    {
        iterations = Math.Min(iterations, WindWavesParameters.MaxReadbackIterations);
        for (int i = 0; i < positions.Length; i++)
        {
            Vector2 position = positions[i];

            // Fixed point iteration for the undisplaced point that lateral displacement moves to the position
            Vector2 undisplaced = position;
            Vector3 displacement;
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                displacement = Displacement(cascades, texels, sampling, undisplaced.X, undisplaced.Y);
                undisplaced = new Vector2(position.X - displacement.X, position.Y - displacement.Y);
            }

            displacement = Displacement(cascades, texels, sampling, undisplaced.X, undisplaced.Y);
            float dx = undisplaced.X + displacement.X - position.X;
            float dy = undisplaced.Y + displacement.Y - position.Y;
            results[i] = new Vector4(displacement, MathF.Sqrt(MathF.FusedMultiplyAdd(dx, dx, dy * dy)));
        }
    }

    /// <summary>
    /// Band-scaled displacement (metres) of the surface point over <paramref name="position"/>, and the converged undisplaced point
    /// <paramref name="undisplaced"/>: cascades below <paramref name="swellCascades"/> scale by <paramref name="swellScale"/>, the rest by
    /// <paramref name="chopScale"/>, and the lateral shift is capped at <paramref name="maxShift"/> (metres), matching <c>MeitouVertex</c>. Uses a
    /// damped fixed-point search so steep or folded storm crests stay convergent instead of oscillating into a neighbouring trough.
    /// </summary>
    public static Vector3 QueryScaled(WindWavesCascade[] cascades, in WindWavesSampling sampling, ushort[][] texels, Vector2 position,
        float swellScale, float chopScale, float maxShift, int swellCascades, out Vector2 undisplaced)
    {
        Vector2 candidate = position;
        undisplaced = position;
        Vector3 best = default;
        float bestError = float.PositiveInfinity;
        for (int iteration = 0; iteration < 6; iteration++)
        {
            Vector3 d = ScaledDisplacement(cascades, texels, sampling, candidate.X, candidate.Y, swellScale, chopScale, maxShift, swellCascades);
            float ex = position.X - (candidate.X + d.X);
            float ey = position.Y - (candidate.Y + d.Y);
            float error = ex * ex + ey * ey;
            if (error < bestError)
            {
                bestError = error;
                best = d;
                undisplaced = candidate;
            }
            if (error < 1e-4f) break;

            float alpha = iteration < 3 ? 0.7f : 0.45f;
            candidate = new Vector2(candidate.X + ex * alpha, candidate.Y + ey * alpha);
        }

        return best;
    }

    /// <summary>
    /// The band-scaled displacement (metres) at undisplaced position (<paramref name="px"/>, <paramref name="py"/>) with lateral clamp
    /// <paramref name="maxShift"/>.
    /// </summary>
    public static Vector3 ScaledDisplacement(WindWavesCascade[] cascades, ushort[][] copies, in WindWavesSampling sampling, float px, float py,
        float swellScale, float chopScale, float maxShift, int swellCascades)
    {
        Vector3 swell = Vector3.Zero, chop = Vector3.Zero;
        for (int cascade = 0; cascade < cascades.Length; cascade++)
        {
            float scale = cascade < swellCascades ? swellScale : chopScale;
            if (scale <= 0) continue;

            float u = MathF.FusedMultiplyAdd(px, sampling.UvScales[cascade], sampling.UvShifts[cascade]);
            float v = MathF.FusedMultiplyAdd(py, sampling.UvScales[cascade], sampling.UvShifts[cascade]);
            if (sampling.UvWarpingAmplitude != 0.0f)
            {
                WindWavesMath.SinCos(v * sampling.UvWarpingFrequency, out _, out float cosV);
                WindWavesMath.SinCos(u * sampling.UvWarpingFrequency, out float sinU, out _);
                u = MathF.FusedMultiplyAdd(sampling.UvWarpingAmplitude, cosV, u);
                v = MathF.FusedMultiplyAdd(sampling.UvWarpingAmplitude, sinU, v);
            }

            if (cascade < swellCascades) AddCascade(cascades[cascade].Resolution, copies[cascade], u, v, ref swell);
            else AddCascade(cascades[cascade].Resolution, copies[cascade], u, v, ref chop);
        }

        Vector3 d = swell * swellScale + chop * chopScale;
        float shiftSq = d.X * d.X + d.Y * d.Y;
        if (float.IsFinite(maxShift) && shiftSq > maxShift * maxShift)
        {
            float clamp = maxShift / MathF.Max(MathF.Sqrt(shiftSq), 1e-4f);
            d.X *= clamp;
            d.Y *= clamp;
        }

        return d;
    }

    /// <summary>
    /// The displacement of the water surface point with the undisplaced position (<paramref name="px"/>, <paramref name="py"/>), summed over
    /// the cascades.
    /// </summary>
    static Vector3 Displacement(WindWavesCascade[] cascades, ushort[][]? copies, in WindWavesSampling sampling, float px, float py)
    {
        Vector3 displacement = Vector3.Zero;
        for (int cascade = 0; cascade < cascades.Length; cascade++)
        {
            float u = MathF.FusedMultiplyAdd(px, sampling.UvScales[cascade], sampling.UvShifts[cascade]);
            float v = MathF.FusedMultiplyAdd(py, sampling.UvScales[cascade], sampling.UvShifts[cascade]);

            if (sampling.UvWarpingAmplitude != 0.0f)
            {
                WindWavesMath.SinCos(v * sampling.UvWarpingFrequency, out _, out float cosV);
                WindWavesMath.SinCos(u * sampling.UvWarpingFrequency, out float sinU, out _);
                u = MathF.FusedMultiplyAdd(sampling.UvWarpingAmplitude, cosV, u);
                v = MathF.FusedMultiplyAdd(sampling.UvWarpingAmplitude, sinU, v);
            }

            AddCascade(cascades[cascade].Resolution, copies?[cascade] ?? cascades[cascade].Displacements, u, v, ref displacement);
        }

        return displacement;
    }

    /// <summary>
    /// Adds the displacement of a cascade of <paramref name="n"/>² <paramref name="texels"/> at (<paramref name="u"/>, <paramref name="v"/>), sampled bilinearly with wrapping as the GPU
    /// samples the displacement texture.
    /// </summary>
    static void AddCascade(int n, ReadOnlySpan<ushort> texels, float u, float v, ref Vector3 displacement)
    {

        // The texel centres are at (i + 0.5) / N
        float x = MathF.FusedMultiplyAdd(u - MathF.Floor(u), n, -0.5f);
        float y = MathF.FusedMultiplyAdd(v - MathF.Floor(v), n, -0.5f);
        float xFloor = MathF.Floor(x);
        float yFloor = MathF.Floor(y);
        float fx = x - xFloor;
        float fy = y - yFloor;

        int x0 = (int)((uint)((int)xFloor + n) % (uint)n);
        int y0 = (int)((uint)((int)yFloor + n) % (uint)n);
        int x1 = (x0 + 1) % n;
        int y1 = (y0 + 1) % n;

        displacement.X += Bilinear(texels, (4 * ((y0 * n) + x0)) + 0, (4 * ((y0 * n) + x1)) + 0, (4 * ((y1 * n) + x0)) + 0,
            (4 * ((y1 * n) + x1)) + 0, fx, fy);
        displacement.Y += Bilinear(texels, (4 * ((y0 * n) + x0)) + 1, (4 * ((y0 * n) + x1)) + 1, (4 * ((y1 * n) + x0)) + 1,
            (4 * ((y1 * n) + x1)) + 1, fx, fy);
        displacement.Z += Bilinear(texels, (4 * ((y0 * n) + x0)) + 2, (4 * ((y0 * n) + x1)) + 2, (4 * ((y1 * n) + x0)) + 2,
            (4 * ((y1 * n) + x1)) + 2, fx, fy);
    }

    /// <summary>
    /// The bilinear interpolation of the halves at <paramref name="i00"/>, <paramref name="i10"/> (along x), <paramref name="i01"/> (along
    /// y) and <paramref name="i11"/>.
    /// </summary>
    static float Bilinear(ReadOnlySpan<ushort> texels, int i00, int i10, int i01, int i11, float fx, float fy)
    {
        float t00 = WindWavesMath.HalfToFloat(texels[i00]);
        float t10 = WindWavesMath.HalfToFloat(texels[i10]);
        float t01 = WindWavesMath.HalfToFloat(texels[i01]);
        float t11 = WindWavesMath.HalfToFloat(texels[i11]);
        float top = MathF.FusedMultiplyAdd(fx, t10 - t00, t00);
        float bottom = MathF.FusedMultiplyAdd(fx, t11 - t01, t01);
        return MathF.FusedMultiplyAdd(fy, bottom - top, top);
    }
}
