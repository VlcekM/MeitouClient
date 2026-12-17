// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The Beaufort presets for water: one value per Beaufort scale value 0 to 11, the last for 12 and above. A fractional Beaufort value
/// interpolates linearly between its two neighbours, and values past 12 extrapolate the last segment.
/// </summary>
static class BeaufortPresets
{
    /// <summary>
    /// The wave amplitude scale.
    /// </summary>
    public static ReadOnlySpan<float> Amplitude => [0.1f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f];

    /// <summary>
    /// The wind speed in metres per second.
    /// </summary>
    public static ReadOnlySpan<float> WindSpeed => [0.1f, 0.8f, 2.4f, 4.3f, 6.7f, 9.3f, 12.3f, 15.5f, 18.9f, 22.6f, 26.4f, 30.5f, 40.0f];

    /// <summary>
    /// The wind fetch in metres.
    /// </summary>
    public static ReadOnlySpan<float> WindDistance =>
    [
        10000.0f, 15000.0f, 20000.0f, 25000.0f, 30000.0f, 55000.0f, 75000.0f, 85000.0f, 100000.0f, 120000.0f, 150000.0f, 180000.0f, 250000.0f,
    ];

    /// <summary>
    /// The JONSWAP spectrum peaking.
    /// </summary>
    public static ReadOnlySpan<float> SpectrumPeaking => [1.0f, 3.3f, 3.3f, 3.3f, 3.3f, 5.0f, 5.0f, 5.0f, 5.0f, 5.0f, 5.0f, 5.0f, 5.0f];

    /// <summary>
    /// The lateral displacement scale (unitless).
    /// </summary>
    public static ReadOnlySpan<float> Choppiness => [1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f];

    /// <summary>
    /// The foam whitecaps threshold (unitless).
    /// </summary>
    public static ReadOnlySpan<float> FoamWhitecapsThreshold =>
        [0.50f, 0.50f, 0.40f, 0.35f, 0.38f, 0.50f, 0.50f, 0.50f, 0.50f, 0.50f, 0.50f, 0.50f, 0.50f];

    /// <summary>
    /// The foam generation threshold (unitless).
    /// </summary>
    public static ReadOnlySpan<float> FoamGenerationThreshold =>
        [0.1f, 0.1f, 0.1f, 0.05f, 0.15f, 0.23f, 0.25f, 0.25f, 0.25f, 0.25f, 0.25f, 0.25f, 0.25f];

    /// <summary>
    /// The foam generation rate, per second.
    /// </summary>
    public static ReadOnlySpan<float> FoamGenerationRate => [0.0f, 0.0f, 0.0f, 6.0f, 6.0f, 6.0f, 7.5f, 7.5f, 7.5f, 7.5f, 7.5f, 7.5f, 7.5f];

    /// <summary>
    /// The foam spread speed, in metres per second.
    /// </summary>
    public static ReadOnlySpan<float> FoamSpreadSpeed =>
        [0.0f, 0.0f, 0.0f, 0.3125f, 0.3906f, 1.5625f, 1.5625f, 1.5625f, 1.5625f, 1.5625f, 1.9531f, 2.3438f, 2.3438f];

    /// <summary>
    /// The fraction of the foam energy left after one second.
    /// </summary>
    public static ReadOnlySpan<float> FoamRetentionPerSecond =>
        [0.470f, 0.470f, 0.470f, 0.364f, 0.470f, 0.470f, 0.470f, 0.547f, 0.470f, 0.605f, 0.636f, 0.669f, 0.704f];

    /// <summary>
    /// The value of <paramref name="table"/> between entries <paramref name="index"/> and <paramref name="index"/> + 1, piece-wise linear.
    /// </summary>
    public static float Interpolate(ReadOnlySpan<float> table, int index, float fraction)
    {
        return MathF.FusedMultiplyAdd(fraction, table[index + 1] - table[index], table[index]);
    }
}
