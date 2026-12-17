// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The wave spectrum of one wind (SpectrumSettings): the local wind's sea or the swell of distant winds.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct SpectrumSettings
{
    /// <summary>
    /// The direction of the wind inducing the waves; any length but zero.
    /// </summary>
    public Vector2 WindDirection;

    /// <summary>
    /// The speed of the wind inducing the waves. If <see cref="WindWavesSettings.UseBeaufortScale"/> is set, this is interpreted as a
    /// Beaufort scale value (base spectrum only). Otherwise, it is interpreted as metres per second.
    /// </summary>
    public float WindSpeed;

    /// <summary>
    /// The distance over which the wind was blowing at that speed to develop the waves, the "fetch" of the JONSWAP spectrum, in km.
    /// </summary>
    public float WindDistance;

    /// <summary>
    /// The degree to which the waves move in the wind direction (vs. randomly moving waves), in the [0, 1] range.
    /// </summary>
    public float WindDependency;

    /// <summary>
    /// The amplification of the dominant wavelengths' peak in the JONSWAP spectrum, normally in the [3.3, 7] range.
    /// </summary>
    public float SpectrumPeaking;

    /// <summary>
    /// The spectrum can be low-pass filtered to eliminate wavelengths that could end up under-sampled: the upper limit (metres) of the
    /// wavelengths that count as small.
    /// </summary>
    public float SmallWavesCutoffLength;

    /// <summary>
    /// How much the small waves (<see cref="SmallWavesCutoffLength"/>) are damped, in the [0, 1] range.
    /// </summary>
    public float SmallWavesCutoffPower;

    /// <summary>
    /// The scale of the simulated wave amplitudes.
    /// </summary>
    public float AmplitudeMultiplier;

    /// <summary>
    /// Whether the settings are usable. With the Beaufort scale (<paramref name="presetsReplaceSettings"/>), the fetch, the spectrum
    /// peaking and the amplitude come from the presets and are not checked.
    /// </summary>
    public readonly bool IsValid(bool presetsReplaceSettings)
    {
        bool presetSettingsValid = presetsReplaceSettings
            || (float.IsFinite(WindDistance) && WindDistance > 0 && float.IsFinite(SpectrumPeaking) && SpectrumPeaking > 0
                && float.IsFinite(AmplitudeMultiplier) && AmplitudeMultiplier >= 0);

        return presetSettingsValid
            && float.IsFinite(WindDirection.X) && float.IsFinite(WindDirection.Y) && (WindDirection.X != 0 || WindDirection.Y != 0)
            && float.IsFinite(WindSpeed) && WindSpeed >= 0
            && WindDependency >= 0 && WindDependency <= 1
            && float.IsFinite(SmallWavesCutoffLength) && SmallWavesCutoffLength >= 0
            && SmallWavesCutoffPower >= 0 && SmallWavesCutoffPower <= 1;
    }

    /// <summary>
    /// Whether the two settings have the same bits: every field counts, and a NaN equals itself so that it doesn't regenerate the
    /// spectrum on every step (the original compares them with memcmp).
    /// </summary>
    public static bool BitwiseEquals(in SpectrumSettings a, in SpectrumSettings b)
    {
        ReadOnlySpan<byte> left = MemoryMarshal.AsBytes(new ReadOnlySpan<SpectrumSettings>(in a));
        ReadOnlySpan<byte> right = MemoryMarshal.AsBytes(new ReadOnlySpan<SpectrumSettings>(in b));
        return left.SequenceEqual(right);
    }
}
