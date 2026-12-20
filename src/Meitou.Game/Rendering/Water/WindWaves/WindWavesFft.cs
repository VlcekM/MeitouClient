// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The FFT of the CPU simulation (FFT4_CPU): radix-2, transforming 4 rows or 4 columns side by side, one in each lane.
/// </summary>
static unsafe class WindWavesFft
{
    /// <summary>
    /// Inverse FFT of 4 signals at once, as in the shaders: positive exponent and no normalization. Element i of the signal in lane j is at
    /// re[4 * i + j] and im[4 * i + j], in bit-reversed order on input and in natural order on output. The twiddles are exp(2 pi i k / n)
    /// for k in [0, n / 2). The butterflies are unfused multiplications and additions, as the original's intrinsics.
    /// </summary>
    public static void Inverse4(float* re, float* im, int n, float* twiddleRe, float* twiddleIm)
    {
        for (int half = 1; half < n; half <<= 1)
        {
            int twiddleStride = n / (2 * half);
            for (int j = 0; j < half; j++)
            {
                Vector128<float> wr = Vector128.Create(twiddleRe[j * twiddleStride]);
                Vector128<float> wi = Vector128.Create(twiddleIm[j * twiddleStride]);

                // The butterflies sharing this twiddle, one per block of 2 * half elements
                for (int a = 4 * j; a < 4 * n; a += 8 * half)
                    Butterfly(re + a, im + a, 4 * half, wr, wi);
            }
        }
    }

    /// <summary>
    /// One butterfly of the 4 lanes at <paramref name="aRe"/>, <paramref name="aIm"/> and <paramref name="offset"/> floats past them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Butterfly(float* aRe, float* aIm, int offset, Vector128<float> wr, Vector128<float> wi)
    {
        float* bRe = aRe + offset;
        float* bIm = aIm + offset;

        Vector128<float> bR = Vector128.Load(bRe);
        Vector128<float> bI = Vector128.Load(bIm);
        Vector128<float> tR = (wr * bR) - (wi * bI);
        Vector128<float> tI = (wi * bR) + (wr * bI);
        Vector128<float> aR = Vector128.Load(aRe);
        Vector128<float> aI = Vector128.Load(aIm);
        Vector128.Store(aR - tR, bRe);
        Vector128.Store(aI - tI, bIm);
        Vector128.Store(aR + tR, aRe);
        Vector128.Store(aI + tI, aIm);
    }
}
