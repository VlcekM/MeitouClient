// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The parameters of one cascade (WindWavesDetailedSimulationParameters::Cascade), derived from the settings.
/// </summary>
struct WindWavesCascadeParameters
{
    /// <summary>
    /// The side of the displacement texture, and so of the cascade's FFT.
    /// </summary>
    public int FftResolution;

    /// <summary>
    /// The repeat interval of the cascade, in metres.
    /// </summary>
    public float SimulationPeriod;

    /// <summary>
    /// The local wind's spectrum, its fetch in metres.
    /// </summary>
    public SpectrumSettings BaseSpectrum;

    /// <summary>
    /// The swell's spectrum, its fetch in metres.
    /// </summary>
    public SpectrumSettings SwellSpectrum;

    /// <summary>
    /// The band of the cascade's spectrum in texels from the centre (DC): the wave numbers in [WindowIn, WindowOut).
    /// </summary>
    public float WindowIn, WindowOut;

    /// <summary>
    /// The UV warping, as in the settings.
    /// </summary>
    public float UvWarpingAmplitude, UvWarpingFrequency;

    /// <summary>
    /// The foam parameters, per cascade as these might require per-cascade tweaking.
    /// </summary>
    public float FoamGenerationThreshold, FoamGenerationRate, FoamSpreadSpeed, FoamRetentionPerSecond;

    /// <summary>
    /// The scale of the lateral displacements.
    /// </summary>
    public float LateralMultiplier;
}

/// <summary>
/// The four cascades, the first the largest in world space.
/// </summary>
[InlineArray(WindWavesParameters.CascadeCount)]
struct WindWavesCascadeParametersArray
{
    /// <summary>
    /// The first cascade (the inline array's element).
    /// </summary>
    WindWavesCascadeParameters _first;
}

/// <summary>
/// The parameters of the wind waves derived from the settings (WindWavesDetailedSimulationParameters and
/// InitDetailedWindWavesSimulationParams): the cascades' periods, resolutions and bands, and the Beaufort presets applied.
/// </summary>
struct WindWavesParameters
{
    /// <summary>
    /// The cascades of the simulation.
    /// </summary>
    public const int CascadeCount = 4;

    /// <summary>
    /// The FFT resolution of the most detailed cascade at <see cref="WindWavesQuality.Extreme"/>.
    /// </summary>
    public const int MaxResolution = 512;

    /// <summary>
    /// The largest FFT resolution of a cascade that is not the most detailed one.
    /// </summary>
    public const int LodResolution = 256;

    /// <summary>
    /// The ratio of the periods of two successive cascades: not a whole number (to hide repeats), high enough to cover a high dynamic
    /// range of wavelengths.
    /// </summary>
    public const float CascadeScale = 5.23f;

    /// <summary>
    /// The highest wave number (texels from DC) of a cascade that is not the most detailed one, chosen to satisfy: minimal FFT size *
    /// sqrt(2) &gt;= 4 * this, for reasons of symmetry and Nyquist.
    /// </summary>
    public const float LodMaxWaveNumber = 1.4141f * 128.0f / 4.0f;

    /// <summary>
    /// More surface search iterations than this are clamped.
    /// </summary>
    public const int MaxReadbackIterations = 32;

    /// <summary>
    /// The foam whitecaps threshold, common to the cascades.
    /// </summary>
    public float FoamWhitecapsThreshold;

    /// <summary>
    /// The cascades, the first the largest in world space.
    /// </summary>
    public WindWavesCascadeParametersArray Cascades;

    /// <summary>
    /// The FFT resolution of the most detailed cascade at <paramref name="quality"/>.
    /// </summary>
    public static int Resolution(WindWavesQuality quality)
    {
        return quality switch
        {
            WindWavesQuality.Normal => MaxResolution / 4,
            WindWavesQuality.High => MaxResolution / 2,
            _ => MaxResolution,
        };
    }

    /// <summary>
    /// The FFT resolution of cascade <paramref name="cascade"/> at <paramref name="quality"/>: the most detailed cascade (the last)
    /// takes the quality's, the others at most <see cref="LodResolution"/>.
    /// </summary>
    public static int CascadeResolution(WindWavesQuality quality, int cascade)
    {
        int resolution = Resolution(quality);
        return cascade == CascadeCount - 1 ? resolution : Math.Min(resolution, LodResolution);
    }

    /// <summary>
    /// The parameters for <paramref name="settings"/>. The FFT resolutions come from <paramref name="quality"/>, the simulation's, not from
    /// the settings' quality: the settings can ask for another quality than the simulation was created with.
    /// </summary>
    public static void Build(in WindWavesSettings settings, WindWavesQuality quality, out WindWavesParameters parameters)
    {
        parameters = default;
        BeaufortIndex(settings.BaseSpectrum.WindSpeed, out int beaufortInteger, out float beaufortFractional);
        parameters.FoamWhitecapsThreshold = WhitecapsThreshold(settings, beaufortInteger, beaufortFractional);

        for (int i = 0; i < CascadeCount; i++)
        {
            ref WindWavesCascadeParameters cascade = ref parameters.Cascades[i];
            FromSettings(ref cascade, settings, quality, i);
            if (settings.UseBeaufortScale) ApplyBeaufort(ref cascade, beaufortInteger, beaufortFractional);

            // The windows keep the wavelengths of the cascades from overlapping: the most detailed cascade allows all the high frequencies,
            // the largest covers all the frequencies at the low end, and each other one starts where the previous one ends
            cascade.WindowOut = i == CascadeCount - 1 ? cascade.FftResolution : LodMaxWaveNumber;
            cascade.WindowIn = i > 0
                ? parameters.Cascades[i - 1].WindowOut * cascade.SimulationPeriod / parameters.Cascades[i - 1].SimulationPeriod
                : 0f;
        }
    }

    /// <summary>
    /// Per cascade the UV of one metre, 1 / its period, as the renderer, the readbacks and the queries sample the cascades.
    /// </summary>
    public readonly Vector4 UvScales()
    {
        return new Vector4(1.0f / Cascades[0].SimulationPeriod, 1.0f / Cascades[1].SimulationPeriod, 1.0f / Cascades[2].SimulationPeriod,
            1.0f / Cascades[3].SimulationPeriod);
    }

    /// <summary>
    /// Per cascade the UV of half a texel, 0.5 / its resolution: the texel centres.
    /// </summary>
    public readonly Vector4 UvShifts()
    {
        return new Vector4(0.5f / Cascades[0].FftResolution, 0.5f / Cascades[1].FftResolution, 0.5f / Cascades[2].FftResolution,
            0.5f / Cascades[3].FftResolution);
    }

    /// <summary>
    /// The Beaufort table entry and the fraction past it for the wind speed. Past entry 11 the last segment is extrapolated.
    /// </summary>
    static void BeaufortIndex(float windSpeed, out int integer, out float fractional)
    {
        // A negative speed would underflow the index into the Beaufort tables
        float beaufort = WindWavesMath.StdMax(windSpeed, 0f);
        uint beaufortInteger = (uint)MathF.Floor(beaufort);
        fractional = beaufort - MathF.Floor(beaufort);
        if (beaufortInteger > 11)
        {
            beaufortInteger = 11;
            fractional = beaufort - 11;
        }

        integer = (int)beaufortInteger;
    }

    /// <summary>
    /// The foam whitecaps threshold, scaled in an attempt to make the whitecaps invariant with the simulation period (the Beaufort table
    /// is optimized for a period of 1000 m).
    /// </summary>
    static float WhitecapsThreshold(in WindWavesSettings settings, int beaufortInteger, float beaufortFractional)
    {
        float threshold = settings.UseBeaufortScale
            ? BeaufortPresets.Interpolate(BeaufortPresets.FoamWhitecapsThreshold, beaufortInteger, beaufortFractional)
            : settings.Foam.WhitecapsThreshold;

        threshold /= 0.5f * (1.0f + MathF.Log2(1.0f + settings.SimulationPeriod / 1000.0f));
        return threshold;
    }

    /// <summary>
    /// Cascade <paramref name="i"/>'s period and resolution, and the settings it takes as they are; the fetches turned into metres, as
    /// the JONSWAP formulas need them.
    /// </summary>
    static void FromSettings(ref WindWavesCascadeParameters cascade, in WindWavesSettings settings, WindWavesQuality quality, int i)
    {
        cascade.SimulationPeriod = settings.SimulationPeriod / MathF.Pow(CascadeScale, i);
        cascade.FftResolution = CascadeResolution(quality, i);
        cascade.UvWarpingAmplitude = settings.UvWarpingAmplitude;
        cascade.UvWarpingFrequency = settings.UvWarpingFrequency;

        cascade.BaseSpectrum = settings.BaseSpectrum;
        cascade.SwellSpectrum = settings.SwellSpectrum;
        cascade.BaseSpectrum.WindDistance *= 1000.0f;
        cascade.SwellSpectrum.WindDistance *= 1000.0f;

        cascade.FoamSpreadSpeed = settings.Foam.SpreadSpeed;
        cascade.FoamRetentionPerSecond = settings.Foam.RetentionPerSecond;
        cascade.FoamGenerationRate = settings.Foam.GenerationRate;
        cascade.FoamGenerationThreshold = settings.Foam.GenerationThreshold;
        cascade.LateralMultiplier = settings.LateralMultiplier;
    }

    /// <summary>
    /// The Beaufort presets in place of the settings: the base spectrum's speed, fetch (already in metres), peaking and amplitude, the
    /// foam and the lateral multiplier. Unlike WaveWorks, the settings' amplitude multiplier scales the preset's instead of being dropped.
    /// </summary>
    static void ApplyBeaufort(ref WindWavesCascadeParameters cascade, int index, float fraction)
    {
        cascade.LateralMultiplier = BeaufortPresets.Interpolate(BeaufortPresets.Choppiness, index, fraction);
        cascade.BaseSpectrum.AmplitudeMultiplier *= BeaufortPresets.Interpolate(BeaufortPresets.Amplitude, index, fraction);
        cascade.BaseSpectrum.WindSpeed = BeaufortPresets.Interpolate(BeaufortPresets.WindSpeed, index, fraction);
        cascade.BaseSpectrum.WindDistance = BeaufortPresets.Interpolate(BeaufortPresets.WindDistance, index, fraction);
        cascade.BaseSpectrum.SpectrumPeaking = BeaufortPresets.Interpolate(BeaufortPresets.SpectrumPeaking, index, fraction);
        cascade.FoamGenerationThreshold = BeaufortPresets.Interpolate(BeaufortPresets.FoamGenerationThreshold, index, fraction);
        cascade.FoamGenerationRate = BeaufortPresets.Interpolate(BeaufortPresets.FoamGenerationRate, index, fraction);
        cascade.FoamSpreadSpeed = BeaufortPresets.Interpolate(BeaufortPresets.FoamSpreadSpeed, index, fraction);
        cascade.FoamRetentionPerSecond = BeaufortPresets.Interpolate(BeaufortPresets.FoamRetentionPerSecond, index, fraction);
    }
}
