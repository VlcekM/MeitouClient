using System.Globalization;

namespace Meitou.Data.World;

/// <summary>
/// The random numbers of Kenshi's foliage placer (docs/formats/foliage.md, "Random numbers"): a 32-bit Mersenne Twister
/// (MT19937, the standard initialisation and tempering), reseeded for every foliage layer of every zone, with the game's
/// float draw (in double precision, <c>u / (2^32 − 1)</c>, inclusive of both ends) and its integer draw (mask rejection).
/// </summary>
public sealed class FoliageRandom
{
    /// <summary>
    /// MT19937's state size (n) and shift offset (m), in words.
    /// </summary>
    const int N = 624, M = 397;
    /// <summary>
    /// The generator's state words.
    /// </summary>
    readonly uint[] _state = new uint[N];
    /// <summary>
    /// The next state word to temper; the block is twisted first when it reaches <see cref="N"/>.
    /// </summary>
    int _index;

    /// <summary>
    /// A generator seeded with <paramref name="seed"/>.
    /// </summary>
    public FoliageRandom(uint seed) => Seed(seed);

    /// <summary>
    /// A generator in the same state, which then draws on its own.
    /// </summary>
    public FoliageRandom Clone()
    {
        var copy = new FoliageRandom(0) { _index = _index, Count = Count };
        _state.CopyTo(copy._state, 0);
        return copy;
    }

    /// <summary>
    /// Number of 32-bit results drawn since the last seed.
    /// </summary>
    public int Count { get; private set; }

    /// <summary>
    /// Seeds the generator with MT19937's standard initialisation and resets <see cref="Count"/>.
    /// </summary>
    public void Seed(uint seed)
    {
        _state[0] = seed;
        for (int i = 1; i < N; i++)
            _state[i] = unchecked(1812433253u * (_state[i - 1] ^ (_state[i - 1] >> 30)) + (uint)i);
        // The game regenerates the block right after seeding (the first draw then reads index 0).
        Twist();
        Count = 0;
    }

    /// <summary>
    /// Twists the block in three runs, so no index wraps (a modulo per word was 40% of a grass page's time; grass reseeds per page and patch).
    /// </summary>
    void Twist()
    {
        var s = _state.AsSpan();
        int i = 0;
        for (; i < N - M; i++) s[i] = Mix(s[i], s[i + 1], s[i + M]);
        for (; i < N - 1; i++) s[i] = Mix(s[i], s[i + 1], s[i + M - N]);
        s[N - 1] = Mix(s[N - 1], s[0], s[M - 1]);
        _index = 0;
    }

    /// <summary>
    /// MT19937's step for one word: the top bit of <paramref name="current"/> and the low bits of <paramref name="next"/>, mixed into
    /// <paramref name="far"/>.
    /// </summary>
    static uint Mix(uint current, uint next, uint far)
    {
        uint y = (current & 0x80000000u) | (next & 0x7FFFFFFFu);
        return far ^ (y >> 1) ^ (0u - (y & 1) & 0x9908B0DFu);
    }

    /// <summary>
    /// The next tempered 32-bit result.
    /// </summary>
    public uint Next()
    {
        if (_index >= N) Twist();
        uint y = _state[_index++];
        y ^= y >> 11;
        y ^= (y << 7) & 0x9D2C5680u;
        y ^= (y << 15) & 0xEFC60000u;
        y ^= y >> 18;
        Count++;
        return y;
    }

    /// <summary>
    /// The game's float draw: <c>min + u / (2^32 − 1) × (max − min)</c> in double precision, rounded to single.
    /// </summary>
    public float Float(float min, float max) => (float)(Next() * (1.0 / uint.MaxValue) * (double)(max - min) + min);

    /// <summary>
    /// The game's integer draw in [0, <paramref name="range"/>]: results masked to the smallest all-ones mask covering the
    /// range, redrawn while above it.
    /// </summary>
    public uint IntUpTo(uint range)
    {
        uint mask = range;
        mask |= mask >> 1;
        mask |= mask >> 2;
        mask |= mask >> 4;
        mask |= mask >> 8;
        mask |= mask >> 16;
        uint v;
        do v = Next() & mask; while (v > range);
        return v;
    }

    /// <summary>
    /// Seed of a foliage layer in a zone: the leading integer of the layer record's string id (its number), minus the
    /// truncated <c>(h / 2^30) × 16777215 − 16777215</c> for the integer noise hash <c>h</c> of the zone's minimum corner.
    /// </summary>
    public static uint LayerSeed(string layerStringId, float zoneMinX, float zoneMinZ)
    {
        int id = LeadingInteger(layerStringId);
        uint h = FoliageNoise.Hash((int)zoneMinX, (int)zoneMinZ);
        double v = h * (1.0 / 1073741824) * 16777215.0 - 16777215.0;
        return unchecked((uint)(id - (int)v));
    }

    /// <summary>
    /// Like a C++ stream read of an int: optional sign, then digits; 0 when there are none.
    /// </summary>
    public static int LeadingInteger(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        int start = i;
        if (i < s.Length && (s[i] == '-' || s[i] == '+')) i++;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        return int.TryParse(s.AsSpan(start, i - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v) ? v : 0;
    }
}

/// <summary>
/// Kenshi's value noise for grass coverage and per-position randomness (docs/formats/foliage.md, "Noise"): an integer
/// hash (the classic value-noise hash with other multipliers), smoothed over the 3 × 3 neighbourhood, cosine interpolated, summed over five octaves.
/// </summary>
public static class FoliageNoise
{
    /// <summary>
    /// The exe's π for the cosine interpolation (a double constant 3.1415927).
    /// </summary>
    const double Pi = 3.1415927;

    /// <summary>
    /// The exe's integer hash <c>n = x + 57 z; n ^= n &lt;&lt; 13; (n (n² 60493 + 19990303) + 1376312589) &amp; 0x7FFFFFFF</c>:
    /// not the textbook 15731 / 789221 multipliers. The exe adds 0xD208DD0D, which is 1376312589 under the mask.
    /// </summary>
    public static uint Hash(int x, int z)
    {
        unchecked
        {
            uint n = (uint)(z * 57 + x);
            n ^= n << 13;
            return (n * (n * n * 60493u + 19990303u) + 1376312589u) & 0x7FFFFFFFu;
        }
    }

    /// <summary>
    /// The hash as a value in (−1, 1]: <c>1 − h / 2^30</c>.
    /// </summary>
    public static double Value(int x, int z) => 1.0 - Hash(x, z) * (1.0 / 1073741824);

    /// <summary>
    /// The value at an integer point smoothed with its neighbours: sides / 8, corners / 16, centre / 4.
    /// </summary>
    public static float Smooth(float x, float z)
    {
        int ix = (int)x, iz = (int)z, xm = (int)(x - 1), xp = (int)(x + 1), zm = (int)(z - 1), zp = (int)(z + 1);
        double sides = Value(xp, iz) + Value(xm, iz) + Value(ix, zm) + Value(ix, zp);
        double corners = Value(xp, zm) + Value(xm, zm) + Value(xm, zp) + Value(xp, zp);
        float s = (float)(sides * 0.125);
        s += (float)(corners * 0.0625);
        s += (float)(Value(ix, iz) * 0.25);
        return s;
    }

    /// <summary>
    /// <see cref="Smooth"/> at an integer point given as integers: the same sums in the same order (exact while the float coordinates are, below
    /// 2^24).
    /// </summary>
    static float SmoothAt(int ix, int iz)
    {
        double sides = Value(ix + 1, iz) + Value(ix - 1, iz) + Value(ix, iz - 1) + Value(ix, iz + 1);
        double corners = Value(ix + 1, iz - 1) + Value(ix - 1, iz - 1) + Value(ix - 1, iz + 1) + Value(ix + 1, iz + 1);
        float s = (float)(sides * 0.125);
        s += (float)(corners * 0.0625);
        s += (float)(Value(ix, iz) * 0.25);
        return s;
    }

    /// <summary>
    /// Entries of a thread's <see cref="NoiseCache"/>: lattice cells and cosine weights, each a power of two.
    /// </summary>
    const int CellSlots = 1024, WeightSlots = 4096;

    /// <summary>
    /// A thread's last lattice cells (the four smoothed corners of each, a function of the cell alone) and cosine weights (a function of the
    /// fraction alone), direct-mapped. A zone's grass coverage samples each cell and each pixel column's fraction many times over: computed once,
    /// the smoothing was three quarters of a zone's foliage placement.
    /// </summary>
    sealed class NoiseCache
    {
        public readonly long[] Cells = new long[CellSlots];
        public readonly float[] Corners = new float[CellSlots * 4];
        public readonly uint[] Fractions = new uint[WeightSlots];
        public readonly double[] Weights = new double[WeightSlots];

        public NoiseCache()
        {
            Array.Fill(Cells, long.MinValue);   // no cell: a cached one's coordinates are below 2^23
            Array.Fill(Fractions, uint.MaxValue);   // a NaN's bits: no fraction in [0, 1) has them
        }
    }

    [ThreadStatic]
    static NoiseCache? s_threadCache;

    /// <summary>
    /// The cosine weight <c>(1 − cos(f π)) / 2</c> of fraction <paramref name="f"/>, from the thread's cache.
    /// </summary>
    static double Weight(NoiseCache cache, float f)
    {
        uint bits = BitConverter.SingleToUInt32Bits(f);
        int slot = (int)((bits ^ (bits >> 12)) & (WeightSlots - 1));
        if (cache.Fractions[slot] == bits) return cache.Weights[slot];
        double w = (1.0 - StrictMath.Cos(f * Pi)) * 0.5;
        (cache.Fractions[slot], cache.Weights[slot]) = (bits, w);
        return w;
    }

    /// <summary>
    /// Smoothed values at the four surrounding integer points, cosine interpolated.
    /// </summary>
    public static float Interpolated(float x, float z)
    {
        float fx0 = MathF.Floor(x), fz0 = MathF.Floor(z);
        float n00, n10, n01, n11;
        double wx, wz;
        if (MathF.Abs(fx0) < 8388608f && MathF.Abs(fz0) < 8388608f)
        {
            // Integers exact as floats, x ± 1 too: the cached path computes what Smooth would.
            var cache = s_threadCache ??= new NoiseCache();
            wx = Weight(cache, x - fx0);
            wz = Weight(cache, z - fz0);
            int ix = (int)fx0, iz = (int)fz0;
            long key = ((long)ix << 32) | (uint)iz;
            int slot = (int)(Hash(ix, iz) & (CellSlots - 1));
            var c = cache.Corners.AsSpan(slot * 4, 4);
            if (cache.Cells[slot] != key)
            {
                (c[0], c[1], c[2], c[3]) = (SmoothAt(ix, iz), SmoothAt(ix + 1, iz), SmoothAt(ix, iz + 1), SmoothAt(ix + 1, iz + 1));
                cache.Cells[slot] = key;
            }
            (n00, n10, n01, n11) = (c[0], c[1], c[2], c[3]);
        }
        else
        {
            wx = (1.0 - StrictMath.Cos((x - fx0) * Pi)) * 0.5;
            wz = (1.0 - StrictMath.Cos((z - fz0) * Pi)) * 0.5;
            float fx1 = fx0 + 1, fz1 = fz0 + 1;
            (n00, n10, n01, n11) = (Smooth(fx0, fz0), Smooth(fx1, fz0), Smooth(fx0, fz1), Smooth(fx1, fz1));
        }
        float top = (float)(n00 * (1.0 - wx) + n10 * wx);
        float bottom = (float)(n01 * (1.0 - wx) + n11 * wx);
        return (float)(top * (1.0 - wz) + bottom * wz);
    }

    /// <summary>
    /// The grass coverage noise at world (x, z), clamped to [0, 1] as the original does: its ceiling is a global that stays 1.0, never a
    /// record's <c>cap</c> (docs/formats/foliage.md, "Noise").
    /// </summary>
    public static float Coverage(double x, double z, double scale, float cutoff, float boost) => Coverage(x, z, scale, cutoff, boost, 1);

    /// <summary>
    /// The grass coverage noise at world (x, z): five octaves (frequency 2^o / scale, amplitude 0.5^o) mapped to
    /// <c>0.5 + 0.5 n</c>, zero at or below <paramref name="cutoff"/> and rescaled above it, times
    /// <paramref name="boost"/>, clamped to [0, <paramref name="cap"/>]. The game always clamps to 1: use the overload without a cap.
    /// </summary>
    public static float Coverage(double x, double z, double scale, float cutoff, float boost, float cap)
    {
        double sum = 0;
        float frequency = 1;
        double amplitude = 1;
        for (int o = 0; o < 5; o++)
        {
            float u = (float)(frequency * x / scale);
            float v = (float)((double)frequency * z / scale);
            sum += Interpolated(u, v) * amplitude;
            frequency *= 2;
            amplitude *= 0.5;
        }
        double n = sum * 0.5 + 0.5;
        double r = n <= cutoff ? 0.0 : (float)(((float)n - cutoff) / (1f - cutoff));
        r *= boost;
        if (r < 0) r = 0;
        return r > cap ? cap : (float)r;
    }
}