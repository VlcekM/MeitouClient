// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The arithmetic the simulation shares, written to give the original's results bit for bit. The original is C++ built with clang, which
/// contracts a multiplication and an addition in the same expression into a fused multiply-add on ARM64: the port spells out each fused
/// multiply-add the original's build makes (MathF.FusedMultiplyAdd, Vector128.FusedMultiplyAdd) and keeps every other operation unfused
/// and in the original's order.
/// </summary>
static class WindWavesMath
{
    #region Constants

    /// <summary>
    /// Pi as a float.
    /// </summary>
    public const float Pi = 3.14159265358979323846f;

    /// <summary>
    /// The constants of the shaders: gravity (m/s²), the surface tension of water (N/m) and its density (kg/m³).
    /// </summary>
    public const float Gravity = 9.810f, SurfaceTension = 0.074f, Density = 1000.0f;

    /// <summary>
    /// 2 / pi, and pi / 2 split into 3 floats to keep the precision of the remainder.
    /// </summary>
    const float TwoOverPi = 0.636619772f, HalfPi0 = 1.5703125f, HalfPi1 = 4.83751297e-4f, HalfPi2 = 7.54978995e-8f;

    /// <summary>
    /// The minimax polynomials of sine and cosine on [-pi / 4, pi / 4], from Cephes.
    /// </summary>
    const float Sin1 = -1.6666654611e-1f, Sin2 = 8.3321608736e-3f, Sin3 = -1.9515295891e-4f;

    /// <summary>
    /// See <see cref="Sin1"/>.
    /// </summary>
    const float Cos1 = 4.166664568298827e-2f, Cos2 = -1.388731625493765e-3f, Cos3 = 2.443315711809948e-5f;

    #endregion

    #region Scalar

    /// <summary>
    /// std::max: <paramref name="b"/> if <paramref name="a"/> &lt; <paramref name="b"/>, else <paramref name="a"/> (a NaN in
    /// <paramref name="a"/> stays, one in <paramref name="b"/> is dropped, unlike MathF.Max).
    /// </summary>
    public static float StdMax(float a, float b)
    {
        return a < b ? b : a;
    }

    /// <summary>
    /// std::min: <paramref name="b"/> if <paramref name="b"/> &lt; <paramref name="a"/>, else <paramref name="a"/>.
    /// </summary>
    public static float StdMin(float a, float b)
    {
        return b < a ? b : a;
    }

    /// <summary>
    /// The sine and the cosine of the wave phases, which are in [0, 2 pi) or close to it, within a few ulps.
    /// </summary>
    public static void SinCos(float x, out float sinX, out float cosX)
    {
        // x - quadrant * pi / 2, in three steps
        float quadrant = MathF.Floor(MathF.FusedMultiplyAdd(x, TwoOverPi, 0.5f));
        float r = MathF.FusedMultiplyAdd(-quadrant, HalfPi0, x);
        r = MathF.FusedMultiplyAdd(-quadrant, HalfPi1, r);
        r = MathF.FusedMultiplyAdd(-quadrant, HalfPi2, r);

        float r2 = r * r;
        float s = MathF.FusedMultiplyAdd(r * r2, MathF.FusedMultiplyAdd(r2, MathF.FusedMultiplyAdd(r2, Sin3, Sin2), Sin1), r);
        float c = MathF.FusedMultiplyAdd(r2 * r2, MathF.FusedMultiplyAdd(r2, MathF.FusedMultiplyAdd(r2, Cos3, Cos2), Cos1),
            MathF.FusedMultiplyAdd(r2, -0.5f, 1.0f));

        switch ((int)quadrant & 3)
        {
            case 0: sinX = s; cosX = c; break;
            case 1: sinX = c; cosX = -s; break;
            case 2: sinX = -s; cosX = -c; break;
            default: sinX = -c; cosX = s; break;
        }
    }

    /// <summary>
    /// The half nearest to <paramref name="value"/>, ties to even, as the GPU rounds when it writes a RGBA16_SFLOAT texture.
    /// </summary>
    public static ushort FloatToHalf(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        uint sign = bits & 0x80000000u;
        bits ^= sign;

        uint half;
        if (bits >= 0x47800000u)
        {
            // 65536 and above: infinity, and NaN stays a NaN
            half = bits > 0x7f800000u ? 0x7e00u : 0x7c00u;
        }
        else if (bits < 0x38800000u)
        {
            // Below 2^-14, the smallest normal half: adding 0.5 rounds the mantissa into place
            float absolute = BitConverter.UInt32BitsToSingle(bits) + 0.5f;
            half = BitConverter.SingleToUInt32Bits(absolute) - 0x3f000000u;
        }
        else
        {
            // Rebiases the exponent from 127 to 15 and rounds the mantissa to the nearest even
            uint mantissaOdd = (bits >> 13) & 1u;
            half = (bits + 0xc8000fffu + mantissaOdd) >> 13;
        }

        return (ushort)(half | (sign >> 16));
    }

    /// <summary>
    /// The float of a half, exactly.
    /// </summary>
    public static float HalfToFloat(ushort half)
    {
        // Multiplying by 2^112 rebiases the exponent from 15 to 127, and turns denormal halves into normal floats
        const uint magicBits = (254u - 15u) << 23;
        float value = BitConverter.UInt32BitsToSingle((uint)(half & 0x7fff) << 13) * BitConverter.UInt32BitsToSingle(magicBits);
        uint bits = BitConverter.SingleToUInt32Bits(value);

        // Infinity and NaN keep their exponent
        if (bits >= (127u + 16u) << 23) bits |= 255u << 23;
        bits |= (uint)(half & 0x8000) << 16;
        return BitConverter.UInt32BitsToSingle(bits);
    }

    #endregion

    #region Four lanes

    /// <summary>
    /// <see cref="SinCos(float, out float, out float)"/> of four phases, with the same operations in each lane.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SinCos(Vector128<float> x, out Vector128<float> sinX, out Vector128<float> cosX)
    {
        Vector128<float> quadrant = Vector128.Floor(Vector128.FusedMultiplyAdd(x, Vector128.Create(TwoOverPi), Vector128.Create(0.5f)));
        Vector128<float> minusQuadrant = -quadrant;
        Vector128<float> r = Vector128.FusedMultiplyAdd(minusQuadrant, Vector128.Create(HalfPi0), x);
        r = Vector128.FusedMultiplyAdd(minusQuadrant, Vector128.Create(HalfPi1), r);
        r = Vector128.FusedMultiplyAdd(minusQuadrant, Vector128.Create(HalfPi2), r);

        Vector128<float> r2 = r * r;
        Vector128<float> sinPolynomial = Vector128.FusedMultiplyAdd(r2, Vector128.Create(Sin3), Vector128.Create(Sin2));
        sinPolynomial = Vector128.FusedMultiplyAdd(r2, sinPolynomial, Vector128.Create(Sin1));
        Vector128<float> s = Vector128.FusedMultiplyAdd(r * r2, sinPolynomial, r);
        Vector128<float> cosPolynomial = Vector128.FusedMultiplyAdd(r2, Vector128.Create(Cos3), Vector128.Create(Cos2));
        cosPolynomial = Vector128.FusedMultiplyAdd(r2, cosPolynomial, Vector128.Create(Cos1));
        Vector128<float> cosStart = Vector128.FusedMultiplyAdd(r2, Vector128.Create(-0.5f), Vector128.Create(1.0f));
        Vector128<float> c = Vector128.FusedMultiplyAdd(r2 * r2, cosPolynomial, cosStart);

        // Odd quadrants swap the sine and the cosine; the sine is negative in quadrants 2 and 3, the cosine in quadrants 1 and 2
        Vector128<int> q = Vector128.ConvertToInt32(quadrant);
        Vector128<float> swap = Vector128.Equals(q & Vector128.Create(1), Vector128.Create(1)).AsSingle();
        Vector128<uint> sinSign = (q & Vector128.Create(2)).AsUInt32() << 30;
        Vector128<uint> cosSign = ((q + Vector128.Create(1)) & Vector128.Create(2)).AsUInt32() << 30;
        sinX = (Vector128.ConditionalSelect(swap, c, s).AsUInt32() ^ sinSign).AsSingle();
        cosX = (Vector128.ConditionalSelect(swap, s, c).AsUInt32() ^ cosSign).AsSingle();
    }

    /// <summary>
    /// <see cref="FloatToHalf(float)"/> of four values, each half in the low 16 bits of its lane.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> FloatToHalf(Vector128<float> value)
    {
        Vector128<uint> bits = value.AsUInt32();
        Vector128<uint> sign = bits & Vector128.Create(0x80000000u);
        bits ^= sign;

        Vector128<uint> overflow = Vector128.ConditionalSelect(Vector128.GreaterThan(bits, Vector128.Create(0x7f800000u)),
            Vector128.Create(0x7e00u), Vector128.Create(0x7c00u));
        Vector128<uint> denormal = (bits.AsSingle() + Vector128.Create(0.5f)).AsUInt32() - Vector128.Create(0x3f000000u);
        Vector128<uint> mantissaOdd = (bits >>> 13) & Vector128.Create(1u);
        Vector128<uint> normal = (bits + Vector128.Create(0xc8000fffu) + mantissaOdd) >>> 13;

        Vector128<uint> half = Vector128.ConditionalSelect(Vector128.LessThan(bits, Vector128.Create(0x38800000u)), denormal, normal);
        half = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(bits, Vector128.Create(0x47800000u)), overflow, half);
        return half | (sign >>> 16);
    }

    #endregion
}
