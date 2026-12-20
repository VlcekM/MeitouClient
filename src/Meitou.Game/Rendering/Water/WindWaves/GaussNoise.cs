// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The Gaussian noise of the wave amplitudes (initGaussData, InitGaussData_WindWaves): generated once at the largest resolution, so that
/// the wave patterns are the same at every quality, each cascade taking a window around the centre.
/// </summary>
static class GaussNoise
{
    /// <summary>
    /// The row stride of the full map: the maps were generated 4 wider than the largest resolution.
    /// </summary>
    const int FullWidth = WindWavesParameters.MaxResolution + 4;

    /// <summary>
    /// The noise of each cascade at <paramref name="quality"/>, row after row: the window of the cascade's side at the centre of the full map.
    /// </summary>
    public static Vector2[][] Maps(WindWavesQuality quality)
    {
        Vector2[] full = FullMap();
        var maps = new Vector2[WindWavesParameters.CascadeCount][];
        for (int cascade = 0; cascade < maps.Length; cascade++)
            maps[cascade] = Window(full, WindWavesParameters.CascadeResolution(quality, cascade));

        return maps;
    }

    /// <summary>
    /// The window of side <paramref name="resolution"/> at the centre of the full map.
    /// </summary>
    static Vector2[] Window(Vector2[] full, int resolution)
    {
        var map = new Vector2[resolution * resolution];
        int first = (WindWavesParameters.MaxResolution - resolution) / 2 * (1 + FullWidth);
        for (int i = 0; i < resolution; i++)
            full.AsSpan(first + (i * FullWidth), resolution).CopyTo(map.AsSpan(i * resolution, resolution));

        return map;
    }

    /// <summary>
    /// The full map: (largest resolution + 1) rows of <see cref="FullWidth"/> numbers, the last 3 of each row zero. Pairs of Gaussian
    /// numbers in row order, from the same generator state every time.
    /// </summary>
    static Vector2[] FullMap()
    {
        const int side = WindWavesParameters.MaxResolution + 1;
        var map = new Vector2[FullWidth * side];
        var generator = new Generator();

        // Skipping the first number keeps the Gauss maps, and so the wave patterns, identical to the earlier versions
        generator.Next();
        for (int i = 0; i < side; i++)
        {
            for (int j = 0; j < side; j++)
            {
                float x = generator.Gauss();
                float y = generator.Gauss();
                map[(i * FullWidth) + j] = new Vector2(x, y);
            }
        }

        return map;
    }

    /// <summary>
    /// The XOR shift random number generator, starting from the same state every time so that the Gauss maps never change.
    /// </summary>
    struct Generator()
    {
        /// <summary>
        /// The generator's state.
        /// </summary>
        uint _x = 123456789, _y = 362436069, _z = 521288629, _w = 88675123;

        /// <summary>
        /// The next number of the sequence.
        /// </summary>
        public uint Next()
        {
            uint t = _x ^ (_x << 11);
            _x = _y;
            _y = _z;
            _z = _w;
            _w = _w ^ (_w >> 19) ^ (t ^ (t >> 8));
            return _w;
        }

        /// <summary>
        /// A uniform number in [0, 1]: the float rounding of the largest numbers gives 1.
        /// </summary>
        public float Uniform01()
        {
            return (float)Next() / 4294967296.0f;
        }

        /// <summary>
        /// A Gaussian random number with mean 0 and standard deviation 1 (Box-Muller).
        /// </summary>
        public float Gauss()
        {
            float u1 = Uniform01();
            float u2 = Uniform01();
            if (u1 < 1e-6f) u1 = 1e-6f;
            return MathF.Sqrt(-2.0f * MathF.Log(u1)) * MathF.Cos(2.0f * WindWavesMath.Pi * u2);
        }
    }
}
