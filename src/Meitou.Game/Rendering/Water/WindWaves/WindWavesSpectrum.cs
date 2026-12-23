// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The spectrum of one wind for a cascade, as the FFT simulation takes it (WindWavesSpectrumConstants).
/// </summary>
struct WindWavesSpectrumConstants
{
    /// <summary>
    /// Where the wind blows to, normalized.
    /// </summary>
    public Vector2 WindDirection;

    /// <summary>
    /// The wind speed (m/s) and fetch (m).
    /// </summary>
    public float WindSpeed, WindDistance;

    /// <summary>
    /// As in <see cref="SpectrumSettings"/>.
    /// </summary>
    public float WindDependency, SmallWavesCutoffLength, SmallWavesCutoffPower, SpectrumPeaking;

    /// <summary>
    /// The amplitude multiplier divided by the cascade's period.
    /// </summary>
    public float LinearScale;

    /// <summary>
    /// The CPU's own: the angle of the wind direction (radians), and the JONSWAP peak frequency and alpha of the wind, which the shader
    /// computes for every wave from the fields above. The same functions of the same values, so the same results.
    /// </summary>
    public float WindAngle, OmegaP, Alpha;

    /// <summary>
    /// The constants of <paramref name="settings"/> for a cascade with the period <paramref name="simulationPeriod"/>.
    /// </summary>
    public static WindWavesSpectrumConstants From(in SpectrumSettings settings, float simulationPeriod)
    {
        WindWavesSpectrumConstants constants = default;

        Vector2 direction = settings.WindDirection;
        float length = MathF.Sqrt(MathF.FusedMultiplyAdd(direction.X, direction.X, direction.Y * direction.Y));
        constants.WindDirection = length > 0 ? new Vector2(direction.X / length, direction.Y / length) : new Vector2(1.0f, 0.0f);

        constants.WindSpeed = settings.WindSpeed;
        constants.WindDistance = settings.WindDistance;
        constants.WindDependency = settings.WindDependency;
        constants.SmallWavesCutoffLength = settings.SmallWavesCutoffLength;
        constants.SmallWavesCutoffPower = settings.SmallWavesCutoffPower;
        constants.SpectrumPeaking = settings.SpectrumPeaking;
        constants.LinearScale = settings.AmplitudeMultiplier / simulationPeriod;

        const float g = WindWavesMath.Gravity;
        float v = WindWavesMath.StdMax(constants.WindSpeed, 0.000001f);
        float distance = constants.WindDistance;
        constants.OmegaP = 22.0f * MathF.Pow(MathF.Abs(g * g / (v * distance)), 0.33f);
        constants.Alpha = 0.076f * MathF.Pow(MathF.Abs(v * v / (distance * g)), 0.22f);
        constants.WindAngle = MathF.Atan2(constants.WindDirection.Y, constants.WindDirection.X);
        return constants;
    }
}

/// <summary>
/// The spectrum of a cascade as the FFT simulation takes it, on the GPU and on the CPU (WindWavesCascadeConstants).
/// </summary>
struct WindWavesCascadeConstants
{
    /// <summary>
    /// The side of the cascade's FFT.
    /// </summary>
    public int FftResolution;

    /// <summary>
    /// The cascade's band in texels from DC.
    /// </summary>
    public float WindowIn, WindowOut;

    /// <summary>
    /// The wave number of one texel: 2 pi / period.
    /// </summary>
    public float FrequencyScale;

    /// <summary>
    /// The scale of the lateral displacements.
    /// </summary>
    public float ChoppyScale;

    /// <summary>
    /// The local wind's sea.
    /// </summary>
    public WindWavesSpectrumConstants Base;

    /// <summary>
    /// The swell.
    /// </summary>
    public WindWavesSpectrumConstants Swell;

    /// <summary>
    /// The constants of <paramref name="cascade"/>.
    /// </summary>
    public static WindWavesCascadeConstants From(in WindWavesCascadeParameters cascade)
    {
        WindWavesCascadeConstants constants = default;
        constants.FftResolution = cascade.FftResolution;
        constants.WindowIn = cascade.WindowIn;
        constants.WindowOut = cascade.WindowOut;
        constants.FrequencyScale = 2.0f * WindWavesMath.Pi / cascade.SimulationPeriod;
        constants.ChoppyScale = cascade.LateralMultiplier;
        constants.Base = WindWavesSpectrumConstants.From(cascade.BaseSpectrum, cascade.SimulationPeriod);
        constants.Swell = WindWavesSpectrumConstants.From(cascade.SwellSpectrum, cascade.SimulationPeriod);
        return constants;
    }
}

/// <summary>
/// The spectrum of WindWaves_UpdateOmega and WindWaves_UpdateH0 (SpectrumAmplitude_CPU, SpectrumEnergy_CPU): the amplitudes of the waves
/// and their angular frequencies, from the dispersion of deep water with surface tension.
/// </summary>
static class WindWavesSpectrum
{
    /// <summary>
    /// The amplitude of the wave with the wave index (<paramref name="nx"/>, <paramref name="ny"/>), with the wind sea and the swell adding
    /// up by energy; 0 at DC and outside the cascade's band.
    /// </summary>
    public static float Amplitude(int nx, int ny, in WindWavesCascadeConstants c)
    {
        float n = MathF.Sqrt((nx * nx) + (ny * ny));
        if ((nx == 0 && ny == 0) || n < c.WindowIn || n >= c.WindowOut) return 0.0f;

        float kx = nx * c.FrequencyScale;
        float ky = ny * c.FrequencyScale;
        float kl = MathF.Sqrt(MathF.FusedMultiplyAdd(kx, kx, ky * ky));
        float tension = kl * kl * kl * WindWavesMath.SurfaceTension / WindWavesMath.Density;
        float omega = MathF.Sqrt(MathF.FusedMultiplyAdd(kl, WindWavesMath.Gravity, tension));
        float domegaDk = 0.5f * (WindWavesMath.Gravity + (3.0f * kl * kl * WindWavesMath.SurfaceTension / WindWavesMath.Density))
            / MathF.Sqrt(MathF.FusedMultiplyAdd(kl, WindWavesMath.Gravity, tension));
        float waveDirection = MathF.Atan2(ky / kl, kx / kl);
        float wavelength = 2.0f * WindWavesMath.Pi / kl;

        float baseEnergy = Energy(c.Base, omega, domegaDk, kl, waveDirection, wavelength);
        float swellEnergy = Energy(c.Swell, omega, domegaDk, kl, waveDirection, wavelength);
        return MathF.Sqrt(MathF.FusedMultiplyAdd(c.Base.LinearScale * c.Base.LinearScale, baseEnergy,
            c.Swell.LinearScale * c.Swell.LinearScale * swellEnergy));
    }

    /// <summary>
    /// The angular frequency of the wave with the wave index (<paramref name="nx"/>, <paramref name="ny"/>).
    /// </summary>
    public static float Omega(int nx, int ny, float frequencyScale)
    {
        float kx = nx * frequencyScale;
        float ky = ny * frequencyScale;
        float k = MathF.Sqrt(MathF.FusedMultiplyAdd(kx, kx, ky * ky));
        return MathF.Sqrt(MathF.FusedMultiplyAdd(WindWavesMath.Gravity, k, k * k * k * WindWavesMath.SurfaceTension / WindWavesMath.Density));
    }

    /// <summary>
    /// The directional JONSWAP spectrum for the wind sea or the swell: the energy of the wave with the given angular frequency, its
    /// derivative by the wave number, the wave number, direction (radians) and wavelength (m).
    /// </summary>
    static float Energy(in WindWavesSpectrumConstants s, float omega, float domegaDk, float kl, float waveDirection, float wavelength)
    {
        const float g = WindWavesMath.Gravity;
        float omegaP = s.OmegaP;
        float alpha = s.Alpha;
        float gamma = s.SpectrumPeaking;
        float sigma = omega < omegaP ? 0.07f : 0.09f;
        float r = MathF.Exp(-(omega - omegaP) * (omega - omegaP) / (2.0f * sigma * sigma * omegaP * omegaP));

        float jonswap = alpha * g * g * MathF.Exp(-1.25f * MathF.Pow(omegaP / omega, 4.0f));
        jonswap *= MathF.Pow(MathF.Abs(gamma), r) / MathF.Pow(MathF.Abs(omega), 5.0f);
        jonswap *= 0.5f * 4.0f * WindWavesMath.Pi * WindWavesMath.Pi * domegaDk / (kl * 2.0f);
        jonswap *= DirectionalSpread(s, omega / omegaP, waveDirection);

        if (wavelength < s.SmallWavesCutoffLength) jonswap *= 1.0f - s.SmallWavesCutoffPower;
        return jonswap;
    }

    /// <summary>
    /// The Donelan-Banner directional distribution of the waves round the wind, blended with an even spread by the wind dependency.
    /// </summary>
    static float DirectionalSpread(in WindWavesSpectrumConstants s, float omegaToOmegaP, float waveDirection)
    {
        const float pi = WindWavesMath.Pi;
        float beta = 1.24f;
        if (omegaToOmegaP < 1.6f) beta = 2.28f * MathF.Pow(omegaToOmegaP, -1.3f);
        if (omegaToOmegaP < 0.95f) beta = 2.61f * MathF.Pow(omegaToOmegaP, 1.3f);

        float theta = waveDirection - s.WindAngle;
        if (theta > pi) theta -= 2.0f * pi;
        if (theta < -pi) theta += 2.0f * pi;

        // The original's powf(sech, 2.0f) is a square: clang turns pow(x, 2) into x * x
        float sech = Sech(beta * theta);
        float directed = s.WindDependency * beta * (sech * sech) / (2.0f * Tanh(beta * pi));
        return MathF.FusedMultiplyAdd(1.0f / (2.0f * pi), 1.0f - s.WindDependency, directed);
    }

    /// <summary>
    /// The hyperbolic secant, as the shader computes it.
    /// </summary>
    static float Sech(float a)
    {
        return 2.0f / (MathF.Exp(a) + MathF.Exp(-a));
    }

    /// <summary>
    /// The hyperbolic tangent, as the shader computes it.
    /// </summary>
    static float Tanh(float a)
    {
        float exp2a = MathF.Exp(2.0f * a);
        return (exp2a - 1.0f) / (exp2a + 1.0f);
    }
}
