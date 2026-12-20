// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The constants of the foam passes, per cascade: blur foam and calculate gradients and moments, inject and blur foam
/// (WIND_WAVES_FOAM_CONSTANTS). The foam settings are per second and in metres, the shaders take the values for one simulation step.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct WindWavesFoamConstants
{
    /// <summary>
    /// g_simulationGridSize: the cascade's resolution.
    /// </summary>
    public uint SimulationGridSize;

    /// <summary>
    /// g_texelsPerMeter.
    /// </summary>
    public float TexelsPerMeter;

    /// <summary>
    /// g_foamTemporalDissipation: the energy factor for one simulation step.
    /// </summary>
    public float FoamTemporalDissipation;

    /// <summary>
    /// g_foamSpatialDissipation: the blur offset in UV for one simulation step.
    /// </summary>
    public float FoamSpatialDissipation;

    /// <summary>
    /// g_foamGenerationThreshold.
    /// </summary>
    public float FoamGenerationThreshold;

    /// <summary>
    /// g_foamGenerationAmount: the energy for one simulation step.
    /// </summary>
    public float FoamGenerationAmount;
}

/// <summary>
/// The constants of the pass that copies the cascades into the output texture arrays (WIND_WAVES_COPY_CONSTANTS).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct WindWavesCopyConstants
{
    /// <summary>
    /// g_sourceMipSize: the side of the textures copied.
    /// </summary>
    public uint SourceMipSize;

    /// <summary>
    /// g_targetTextureSize: the side of the texture arrays.
    /// </summary>
    public uint TargetTextureSize;

    /// <summary>
    /// pad0 (a uint2).
    /// </summary>
    public uint Pad0X, Pad0Y;
}

/// <summary>
/// The constants of a mip generation pass (WAVEWORKS_MIP_CONSTANTS).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct WindWavesMipConstants
{
    /// <summary>
    /// g_sourceMipSize: the side of the mip level the pass reads.
    /// </summary>
    public uint SourceMipSize;

    /// <summary>
    /// pad0 to pad2.
    /// </summary>
    public uint Pad0, Pad1, Pad2;
}

/// <summary>
/// The constants of the displacement readbacks pass (WIND_WAVES_READBACK_CONSTANTS).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct WindWavesReadbackConstants
{
    /// <summary>
    /// g_numberOfReadbackSamples.
    /// </summary>
    public uint ReadbackCount;

    /// <summary>
    /// g_numberOfIterations, clamped to <see cref="WindWavesParameters.MaxReadbackIterations"/>.
    /// </summary>
    public uint IterationCount;

    /// <summary>
    /// g_UVWarpingAmplitude.
    /// </summary>
    public float UvWarpingAmplitude;

    /// <summary>
    /// g_UVWarpingFrequency.
    /// </summary>
    public float UvWarpingFrequency;

    /// <summary>
    /// g_UVScales: per cascade 1 / its period.
    /// </summary>
    public Vector4 UvScales;

    /// <summary>
    /// g_UVShifts: per cascade 0.5 / its resolution.
    /// </summary>
    public Vector4 UvShifts;
}

/// <summary>
/// The foam constants of the four cascades.
/// </summary>
[InlineArray(WindWavesParameters.CascadeCount)]
struct WindWavesFoamConstantsArray
{
    /// <summary>
    /// The first cascade's (the inline array's element).
    /// </summary>
    WindWavesFoamConstants _first;
}

/// <summary>
/// The mip constants of the two passes.
/// </summary>
[InlineArray(2)]
struct WindWavesMipConstantsArray
{
    /// <summary>
    /// The first pass's (the inline array's element).
    /// </summary>
    WindWavesMipConstants _first;
}

/// <summary>
/// The constants of the GPU passes that follow the CPU simulation in a step, as UpdateSimulation_WindWaves fills them for the CPU backend:
/// per cascade the foam passes (both take the same constants), the copy into the texture arrays, the two mip passes (the same constants for
/// the displacements, the gradients and the moments) and the readbacks. The layouts are the HLSL constant buffers'.
/// </summary>
struct WindWavesDispatchConstants
{
    /// <summary>
    /// Per cascade: blur foam and calculate gradients and moments, then inject and blur foam.
    /// </summary>
    public WindWavesFoamConstantsArray Foam;

    /// <summary>
    /// Copy to texture arrays.
    /// </summary>
    public WindWavesCopyConstants Copy;

    /// <summary>
    /// The 1st mip pass writes mip levels 1 to 5 from level 0, the 2nd levels 6 to 10 from level 5.
    /// </summary>
    public WindWavesMipConstantsArray Mips;

    /// <summary>
    /// The displacement readbacks, when <see cref="HasReadbacks"/>.
    /// </summary>
    public WindWavesReadbackConstants Readbacks;

    /// <summary>
    /// Whether the step reads back positions (its settings' <see cref="WindWavesSettings.ReadbackCount"/> is not 0): without, the readback
    /// pass is left out.
    /// </summary>
    public bool HasReadbacks;

    /// <summary>
    /// The constants for <paramref name="settings"/> at <paramref name="quality"/>.
    /// </summary>
    public static WindWavesDispatchConstants From(in WindWavesSettings settings, WindWavesQuality quality)
    {
        WindWavesParameters.Build(settings, quality, out WindWavesParameters parameters);

        // The foam persists between steps: a negative or non-finite time step counts as no time passing
        float deltaTime = float.IsFinite(settings.ElapsedTime) && settings.ElapsedTime > 0.0f ? settings.ElapsedTime : 0.0f;

        WindWavesDispatchConstants constants = default;
        for (int i = 0; i < WindWavesParameters.CascadeCount; i++)
            constants.Foam[i] = FoamConstants(parameters.Cascades[i], deltaTime);

        // The last cascade is the closest one and has the highest resolution
        uint textureArraysSize = (uint)parameters.Cascades[WindWavesParameters.CascadeCount - 1].FftResolution;
        constants.Copy.SourceMipSize = textureArraysSize;
        constants.Copy.TargetTextureSize = textureArraysSize;
        constants.Mips[0].SourceMipSize = textureArraysSize;
        constants.Mips[1].SourceMipSize = Math.Max(textureArraysSize / 32, 1u);

        constants.HasReadbacks = settings.ReadbackCount > 0;
        if (constants.HasReadbacks) constants.Readbacks = ReadbackConstants(settings, parameters);
        return constants;
    }

    /// <summary>
    /// The foam constants of a cascade for a step of <paramref name="deltaTime"/> seconds.
    /// </summary>
    static WindWavesFoamConstants FoamConstants(in WindWavesCascadeParameters cascade, float deltaTime)
    {
        float texelSize = cascade.SimulationPeriod / cascade.FftResolution;

        WindWavesFoamConstants constants = default;
        constants.SimulationGridSize = (uint)cascade.FftResolution;
        constants.TexelsPerMeter = 1.0f / texelSize;
        constants.FoamTemporalDissipation = MathF.Pow(WindWavesMath.StdMax(cascade.FoamRetentionPerSecond, 0.0f), deltaTime);

        // At most half a texel per step, so that the 4 taps of the blur kernel don't skip texels
        float spread = WindWavesMath.StdMin(0.5f, cascade.FoamSpreadSpeed * deltaTime / texelSize);
        constants.FoamSpatialDissipation = spread / cascade.FftResolution;
        constants.FoamGenerationThreshold = cascade.FoamGenerationThreshold;
        constants.FoamGenerationAmount = cascade.FoamGenerationRate * deltaTime;
        return constants;
    }

    /// <summary>
    /// The readback constants: the cascades sampled the same way the ocean surface is rendered.
    /// </summary>
    static WindWavesReadbackConstants ReadbackConstants(in WindWavesSettings settings, in WindWavesParameters parameters)
    {
        WindWavesReadbackConstants constants = default;
        constants.ReadbackCount = settings.ReadbackCount;
        constants.IterationCount = Math.Min(settings.ReadbackIterations, (uint)WindWavesParameters.MaxReadbackIterations);
        constants.UvWarpingAmplitude = settings.UvWarpingAmplitude;
        constants.UvWarpingFrequency = settings.UvWarpingFrequency;
        constants.UvScales = parameters.UvScales();
        constants.UvShifts = parameters.UvShifts();
        return constants;
    }
}
