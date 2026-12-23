// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// What the renderer needs to sample the wind waves (OutputDetails, the wind waves' fields): the size of the texture arrays and how a
/// world position maps to each cascade's UV.
/// </summary>
struct WindWavesOutputDetails
{
    /// <summary>
    /// The side of the output texture arrays (the most detailed cascade's resolution).
    /// </summary>
    public int Width, Height;

    /// <summary>
    /// The slices of the output texture arrays, one per cascade.
    /// </summary>
    public int ArraySliceCount;

    /// <summary>
    /// The mip levels of the output texture arrays.
    /// </summary>
    public int MipLevelCount;

    /// <summary>
    /// The folding measure past which the crests are covered with foam, adjusted for the simulation period (see
    /// <see cref="FoamSettings.WhitecapsThreshold"/>).
    /// </summary>
    public float FoamWhitecapsThreshold;

    /// <summary>
    /// Per cascade (x the largest) the UV of one metre: 1 / the cascade's period.
    /// </summary>
    public Vector4 UvScales;

    /// <summary>
    /// Per cascade the UV offset of the texel centres: 0.5 / the cascade's resolution.
    /// </summary>
    public Vector4 UvOffsets;

    /// <summary>
    /// The ratio of the periods of two successive cascades.
    /// </summary>
    public float CascadeToCascadeScale;

    /// <summary>
    /// An overestimate of the largest displacement (metres): 3 times the significant wave heights of the base and the swell spectra.
    /// </summary>
    public float MaxDisplacementEstimate;

    /// <summary>
    /// The details for <paramref name="settings"/> at <paramref name="quality"/> (GetOutputDetails_WindWaves).
    /// </summary>
    public static WindWavesOutputDetails From(in WindWavesSettings settings, WindWavesQuality quality)
    {
        WindWavesParameters.Build(settings, quality, out WindWavesParameters parameters);
        int resolution = WindWavesParameters.Resolution(quality);

        WindWavesOutputDetails details = default;
        details.Width = resolution;
        details.Height = resolution;
        details.ArraySliceCount = WindWavesParameters.CascadeCount;
        details.MipLevelCount = BitOperations.Log2((uint)resolution) + 1;
        details.FoamWhitecapsThreshold = parameters.FoamWhitecapsThreshold;
        details.UvScales = parameters.UvScales();
        details.UvOffsets = parameters.UvShifts();
        details.CascadeToCascadeScale = WindWavesParameters.CascadeScale;
        details.MaxDisplacementEstimate = MaxDisplacement(parameters.Cascades[0]);
        return details;
    }

    /// <summary>
    /// 3 times the significant wave heights of the base and the swell spectra (cascade 0's, the same in all the cascades). Wave heights
    /// have a Rayleigh distribution, so the probability to meet a wave higher than about 2 Hs is about 1/2000: 3 Hs overestimates further.
    /// </summary>
    static float MaxDisplacement(in WindWavesCascadeParameters cascade)
    {
        float baseHs = 4.0f * MathF.Sqrt(PiersonMoskowitzM0(cascade.BaseSpectrum, false));
        float swellHs = 4.0f * MathF.Sqrt(PiersonMoskowitzM0(cascade.SwellSpectrum, true));
        return 3.0f * (baseHs + swellHs);
    }

    /// <summary>
    /// m0, the area under the Pierson-Moskowitz spectrum (JONSWAP with peakedness 1), analytically, divided by the JONSWAP / PM
    /// normalization factor: the displacements are not normalized to PM, so the estimate takes the inverted factor. This overestimates Hs
    /// when the peakedness is above 1, as only the area round the peak is peaked, but an overestimate is what is needed.
    /// </summary>
    static float PiersonMoskowitzM0(in SpectrumSettings spectrum, bool swell)
    {
        float v = WindWavesMath.StdMax(spectrum.WindSpeed, 0.0001f);
        float d = WindWavesMath.StdMax(spectrum.WindDistance, 0.0001f);

        // The original writes the swell's product d * v, the base's v * d: the same float
        float omegaP = 22.0f * MathF.Pow(9.81f * 9.81f / (swell ? d * v : v * d), 0.33f);
        float alpha = 0.076f * MathF.Pow(v * v / (d * 9.81f), 0.22f);
        float m0 = 0.25f * alpha * 9.81f * 9.81f / MathF.Pow(omegaP, 4.0f);
        m0 /= MathF.FusedMultiplyAdd(-0.287f, MathF.Log(spectrum.SpectrumPeaking), 1.0f);
        return m0;
    }
}
