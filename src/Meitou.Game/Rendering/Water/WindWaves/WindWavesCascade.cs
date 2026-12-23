// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// One cascade of the CPU simulation (WindWavesCPUCascade): its buffers and the math of the WindWaves_UpdateOmega, WindWaves_UpdateH0,
/// WindWaves_UpdateHtAndRows and WindWaves_UpdateColumnsAndWriteDisplacements shaders, by ranges of rows and columns that tasks on any
/// threads can run side by side. The buffers are pinned and stay for the simulation's life: no allocation after the constructor.
/// </summary>
sealed unsafe class WindWavesCascade
{
    #region Buffers

    /// <summary>
    /// The cascade's spectrum, set for each step.
    /// </summary>
    public WindWavesCascadeConstants Constants;

    /// <summary>
    /// The side of the FFT, a power of 2.
    /// </summary>
    public readonly int Resolution;

    /// <summary>
    /// N x N RGBA16_SFLOAT texels: the x and y lateral displacements, the height (metres), and 0.
    /// </summary>
    public readonly ushort[] Displacements;

    /// <summary>
    /// The cascade's Gaussian noise, N x N.
    /// </summary>
    public readonly Vector2[] Gauss;

    /// <summary>
    /// (N + 1) x (N + 1) complex amplitudes, laid out as the H0 buffer of the GPU simulation; the last row and column are zero.
    /// </summary>
    readonly float* _h0;

    /// <summary>
    /// (N / 2 + 1) x (N / 2 + 1) angular frequencies, laid out as the omega buffer of the GPU simulation.
    /// </summary>
    readonly float* _omega;

    /// <summary>
    /// The height and the x and y displacements after the FFT along the rows, (N / 2 + 1) rows of N, the real and the imaginary parts
    /// apart (the original interleaves them: the values are the same).
    /// </summary>
    readonly float*[] _rowsRe = new float*[3], _rowsIm = new float*[3];

    /// <summary>
    /// exp(2 pi i j / N) for j in [0, N / 2).
    /// </summary>
    readonly float* _twiddleRe, _twiddleIm;

    /// <summary>
    /// i with its log2(N) bits reversed.
    /// </summary>
    readonly int* _bitReversal;

    /// <summary>
    /// The pinned arrays behind the pointers, kept alive with the cascade.
    /// </summary>
    readonly object[] _pins;

    /// <summary>
    /// A cascade of side <paramref name="resolution"/> with the noise <paramref name="gauss"/>.
    /// </summary>
    public WindWavesCascade(int resolution, Vector2[] gauss)
    {
        Resolution = resolution;
        Gauss = gauss;
        Displacements = GC.AllocateArray<ushort>(4 * resolution * resolution, pinned: true);

        int halfN = resolution / 2;
        var pins = new List<object>();
        _h0 = Pinned(pins, 2 * (resolution + 1) * (resolution + 1));
        _omega = Pinned(pins, (halfN + 1) * (halfN + 1));
        for (int signal = 0; signal < 3; signal++)
        {
            _rowsRe[signal] = Pinned(pins, (halfN + 1) * resolution);
            _rowsIm[signal] = Pinned(pins, (halfN + 1) * resolution);
        }

        _twiddleRe = Pinned(pins, halfN);
        _twiddleIm = Pinned(pins, halfN);
        int[] bitReversal = GC.AllocateArray<int>(resolution, pinned: true);
        pins.Add(bitReversal);
        _bitReversal = (int*)Unsafe.AsPointer(ref bitReversal[0]);
        _pins = [.. pins];

        InitTwiddles();
        InitBitReversal();
    }

    /// <summary>
    /// A zeroed pinned float array of <paramref name="length"/>, added to <paramref name="pins"/>.
    /// </summary>
    static float* Pinned(List<object> pins, int length)
    {
        float[] array = GC.AllocateArray<float>(length, pinned: true);
        pins.Add(array);
        return (float*)Unsafe.AsPointer(ref array[0]);
    }

    /// <summary>
    /// The twiddles, in double precision and rounded.
    /// </summary>
    void InitTwiddles()
    {
        for (int j = 0; j < Resolution / 2; j++)
        {
            double angle = 2.0 * 3.14159265358979323846 * j / Resolution;
            _twiddleRe[j] = (float)Math.Cos(angle);
            _twiddleIm[j] = (float)Math.Sin(angle);
        }
    }

    /// <summary>
    /// The bit reversal table.
    /// </summary>
    void InitBitReversal()
    {
        int log2N = BitOperations.Log2((uint)Resolution);
        for (int i = 0; i < Resolution; i++)
        {
            int reversed = 0;
            for (int bit = 0; bit < log2N; bit++)
                reversed |= ((i >> bit) & 1) << (log2N - 1 - bit);

            _bitReversal[i] = reversed;
        }
    }

    #endregion

    #region H0 and omega

    /// <summary>
    /// WindWaves_UpdateOmega and WindWaves_UpdateH0 for the rows [<paramref name="rowBegin"/>, <paramref name="rowEnd"/>) of the
    /// (N + 1) x (N + 1) grid.
    /// </summary>
    public void UpdateH0(int rowBegin, int rowEnd)
    {
        int n = Resolution;
        int halfN = n / 2;

        for (int row = rowBegin; row < rowEnd; row++)
        {
            // The last row and the last column are zero
            float* h0Row = _h0 + (2 * row * (n + 1));
            if (row == n)
            {
                new Span<float>(h0Row, 2 * (n + 1)).Clear();
                continue;
            }

            int ny = row - halfN;
            UpdateH0Row(h0Row, row, ny);
            if (row <= halfN) UpdateOmegaRow(_omega + (row * (halfN + 1)), ny);
        }
    }

    /// <summary>
    /// The amplitudes of a row of H0: the spectrum's amplitude times the noise.
    /// </summary>
    void UpdateH0Row(float* h0Row, int row, int ny)
    {
        int n = Resolution;
        int halfN = n / 2;
        for (int column = 0; column < n; column++)
        {
            float amplitude = WindWavesSpectrum.Amplitude(column - halfN, ny, Constants);
            Vector2 g = Gauss[(row * n) + column];
            h0Row[2 * column] = amplitude * g.X;
            h0Row[(2 * column) + 1] = amplitude * g.Y;
        }

        h0Row[2 * n] = 0.0f;
        h0Row[(2 * n) + 1] = 0.0f;
    }

    /// <summary>
    /// A row of omega, the columns with nx &lt;= 0.
    /// </summary>
    void UpdateOmegaRow(float* omegaRow, int ny)
    {
        int halfN = Resolution / 2;
        for (int column = 0; column <= halfN; column++)
            omegaRow[column] = WindWavesSpectrum.Omega(column - halfN, ny, Constants.FrequencyScale);
    }

    #endregion

    #region Ht and rows

    /// <summary>
    /// 1 / (2 pi) and 2 pi in double precision, for the phases.
    /// </summary>
    const double OneOverTwoPi = 0.15915494309189533576888376337251, TwoPi = 6.283185307179586476925286766559;

    /// <summary>
    /// WindWaves_UpdateHtAndRows for the rows [<paramref name="rowBegin"/>, <paramref name="rowEnd"/>) of the half spectrum, the rows with
    /// ny = row - N / 2 &lt;= 0, 4 rows at a time.
    /// </summary>
    [SkipLocalsInit]
    public void UpdateHtAndRows(double time, int rowBegin, int rowEnd)
    {
        int n = Resolution;

        // The spectra of the height and of the x and y displacements, as FFT inputs: the real parts, then the imaginary parts
        float* height = stackalloc float[8 * n];
        float* lateralX = stackalloc float[8 * n];
        float* lateralY = stackalloc float[8 * n];

        for (int firstRow = rowBegin; firstRow < rowEnd; firstRow += 4)
        {
            int laneNum = Math.Min(4, rowEnd - firstRow);
            UpdateHt(time, firstRow, laneNum, height, lateralX, lateralY);

            WindWavesFft.Inverse4(lateralX, lateralX + (4 * n), n, _twiddleRe, _twiddleIm);
            StoreRows(1, lateralX, firstRow, laneNum);
            WindWavesFft.Inverse4(lateralY, lateralY + (4 * n), n, _twiddleRe, _twiddleIm);
            StoreRows(2, lateralY, firstRow, laneNum);
            WindWavesFft.Inverse4(height, height + (4 * n), n, _twiddleRe, _twiddleIm);
            StoreRows(0, height, firstRow, laneNum);
        }
    }

    /// <summary>
    /// The spectra of 4 rows from <paramref name="firstRow"/> at <paramref name="time"/>, in bit-reversed order: the height H(k, t) and the
    /// lateral displacements i n / |n| H(k, t) along x and y. Lanes past <paramref name="laneNum"/> repeat the last row and are not stored.
    /// </summary>
    void UpdateHt(double time, int firstRow, int laneNum, float* height, float* lateralX, float* lateralY)
    {
        int n = Resolution;
        int halfN = n / 2;
        Vector128<int> lanes = Vector128.Min(Vector128.Create(0, 1, 2, 3), Vector128.Create(laneNum - 1));
        Vector128<int> rows = Vector128.Create(firstRow) + lanes;
        Vector128<int> ny = Vector128.Create(firstRow - halfN) + Vector128.Create(0, 1, 2, 3);
        Vector128<int> nySquared = ny * ny;
        Vector128<float> nyFloat = Vector128.ConvertToSingle(ny);

        for (int i = 0; i < n; i++)
        {
            // nx = m - N / 2 at the position of m in bit-reversed order
            int m = _bitReversal[i];
            Spectrum(rows, m, time, out Vector128<float> re, out Vector128<float> im);
            Vector128.Store(re, height + (4 * i));
            Vector128.Store(im, height + (4 * n) + (4 * i));

            // The lateral displacements i n / |n| H(k, t), along x then along y
            int nx = m - halfN;
            Vector128<int> lengthSquared = Vector128.Create(nx * nx) + nySquared;
            Vector128<float> inverseLength = Vector128.Create(1.0f) / Vector128.Sqrt(Vector128.ConvertToSingle(lengthSquared));
            inverseLength = Vector128.AndNot(inverseLength, Vector128.Equals(lengthSquared, Vector128<int>.Zero).AsSingle());
            Vector128<float> scaleX = Vector128.Create((float)nx) * inverseLength;
            Vector128<float> scaleY = nyFloat * inverseLength;
            Vector128.Store(-im * scaleX, lateralX + (4 * i));
            Vector128.Store(re * scaleX, lateralX + (4 * n) + (4 * i));
            Vector128.Store(-im * scaleY, lateralY + (4 * i));
            Vector128.Store(re * scaleY, lateralY + (4 * n) + (4 * i));
        }
    }

    /// <summary>
    /// H(k, t) = H0(k) exp(i omega t) + conj(H0(-k)) exp(-i omega t) for column <paramref name="m"/> of 4 rows.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Spectrum(Vector128<int> rows, int m, double time, out Vector128<float> re, out Vector128<float> im)
    {
        int n = Resolution;
        int halfN = n / 2;
        int lastH0Index = ((n + 1) * (n + 1)) - 1;
        int omegaColumn = m < halfN ? m : n - m;

        Gather(rows, m, lastH0Index, out Vector128<float> sumX, out Vector128<float> sumY, out Vector128<float> differenceX,
            out Vector128<float> differenceY);
        Vector128<float> omega = Vector128.Create(
            _omega[(rows[0] * (halfN + 1)) + omegaColumn], _omega[(rows[1] * (halfN + 1)) + omegaColumn],
            _omega[(rows[2] * (halfN + 1)) + omegaColumn], _omega[(rows[3] * (halfN + 1)) + omegaColumn]);

        WindWavesMath.SinCos(Phase(omega, time), out Vector128<float> sinPhase, out Vector128<float> cosPhase);
        re = Vector128.FusedMultiplyAdd(sumX, cosPhase, -(sumY * sinPhase));
        im = Vector128.FusedMultiplyAdd(differenceX, sinPhase, differenceY * cosPhase);
    }

    /// <summary>
    /// H0(k) + H0(-k) and H0(k) - H0(-k) of column <paramref name="m"/> of 4 rows, x and y apart.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Gather(Vector128<int> rows, int m, int lastH0Index, out Vector128<float> sumX, out Vector128<float> sumY,
        out Vector128<float> differenceX, out Vector128<float> differenceY)
    {
        int h0Width = Resolution + 1;
        int i0 = (rows[0] * h0Width) + m, i1 = (rows[1] * h0Width) + m, i2 = (rows[2] * h0Width) + m, i3 = (rows[3] * h0Width) + m;
        int j0 = lastH0Index - i0, j1 = lastH0Index - i1, j2 = lastH0Index - i2, j3 = lastH0Index - i3;

        Vector128<float> hiX = Vector128.Create(_h0[2 * i0], _h0[2 * i1], _h0[2 * i2], _h0[2 * i3]);
        Vector128<float> hiY = Vector128.Create(_h0[(2 * i0) + 1], _h0[(2 * i1) + 1], _h0[(2 * i2) + 1], _h0[(2 * i3) + 1]);
        Vector128<float> hjX = Vector128.Create(_h0[2 * j0], _h0[2 * j1], _h0[2 * j2], _h0[2 * j3]);
        Vector128<float> hjY = Vector128.Create(_h0[(2 * j0) + 1], _h0[(2 * j1) + 1], _h0[(2 * j2) + 1], _h0[(2 * j3) + 1]);
        sumX = hiX + hjX;
        sumY = hiY + hjY;
        differenceX = hiX - hjX;
        differenceY = hiY - hjY;
    }

    /// <summary>
    /// The phases omega t modulo 2 pi, in double precision as in the shader, rounded to float.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Phase(Vector128<float> omega, double time)
    {
        Vector128<double> t = Vector128.Create(time);
        Vector128<double> low = Vector128.WidenLower(omega) * t;
        Vector128<double> high = Vector128.WidenUpper(omega) * t;

        // The number of whole turns is taken in float, as the original does
        Vector128<double> oneOverTwoPi = Vector128.Create(OneOverTwoPi);
        Vector128<float> turns = Vector128.Floor(Vector128.Narrow(low * oneOverTwoPi, high * oneOverTwoPi));
        Vector128<double> twoPi = Vector128.Create(TwoPi);
        low = Vector128.FusedMultiplyAdd(-Vector128.WidenLower(turns), twoPi, low);
        high = Vector128.FusedMultiplyAdd(-Vector128.WidenUpper(turns), twoPi, high);
        return Vector128.Narrow(low, high);
    }

    /// <summary>
    /// Copies the FFT results of the rows in the first <paramref name="laneNum"/> lanes into the rows of <paramref name="signal"/>.
    /// </summary>
    void StoreRows(int signal, float* source, int firstRow, int laneNum)
    {
        int n = Resolution;
        float* re = source;
        float* im = source + (4 * n);
        for (int lane = 0; lane < laneNum; lane++)
        {
            float* rowRe = _rowsRe[signal] + ((firstRow + lane) * n);
            float* rowIm = _rowsIm[signal] + ((firstRow + lane) * n);
            for (int x = 0; x < n; x++)
            {
                rowRe[x] = re[(4 * x) + lane];
                rowIm[x] = im[(4 * x) + lane];
            }
        }
    }

    #endregion

    #region Columns and displacements

    /// <summary>
    /// WindWaves_UpdateColumnsAndWriteDisplacements for the columns [<paramref name="columnBegin"/>, <paramref name="columnEnd"/>), 4 at a
    /// time. The rows with ny &gt; 0 are the complex conjugates of the rows with -ny, as the displacements are real.
    /// </summary>
    [SkipLocalsInit]
    public void UpdateColumns(int columnBegin, int columnEnd)
    {
        int n = Resolution;

        // The FFT inputs of the height and the x and y displacements: the real parts, then the imaginary parts
        float* height = stackalloc float[8 * n];
        float* lateralX = stackalloc float[8 * n];
        float* lateralY = stackalloc float[8 * n];

        for (int firstColumn = columnBegin; firstColumn < columnEnd; firstColumn += 4)
        {
            LoadColumns(0, firstColumn, height);
            LoadColumns(1, firstColumn, lateralX);
            LoadColumns(2, firstColumn, lateralY);
            WindWavesFft.Inverse4(height, height + (4 * n), n, _twiddleRe, _twiddleIm);
            WindWavesFft.Inverse4(lateralX, lateralX + (4 * n), n, _twiddleRe, _twiddleIm);
            WindWavesFft.Inverse4(lateralY, lateralY + (4 * n), n, _twiddleRe, _twiddleIm);
            WriteTexels(firstColumn, height, lateralX, lateralY);
        }
    }

    /// <summary>
    /// The 4 columns from <paramref name="firstColumn"/> of <paramref name="signal"/>'s rows, in bit-reversed order of ny.
    /// </summary>
    void LoadColumns(int signal, int firstColumn, float* destination)
    {
        int n = Resolution;
        int halfN = n / 2;
        float* rowsRe = _rowsRe[signal] + firstColumn;
        float* rowsIm = _rowsIm[signal] + firstColumn;
        for (int i = 0; i < n; i++)
        {
            // ny = m - N / 2 at the position of m in bit-reversed order
            int m = _bitReversal[i];
            bool conjugate = m >= halfN;
            int row = conjugate ? n - m : m;
            Vector128<float> imSign = Vector128.Create(conjugate ? -1.0f : 1.0f);
            Vector128.Store(Vector128.Load(rowsRe + (row * n)), destination + (4 * i));
            Vector128.Store(Vector128.Load(rowsIm + (row * n)) * imSign, destination + (4 * n) + (4 * i));
        }
    }

    /// <summary>
    /// The texels of the 4 columns from <paramref name="firstColumn"/>: the height to the z channel, the x and y displacements (times the
    /// lateral multiplier) to the x and y channels, 0 to w.
    /// </summary>
    void WriteTexels(int firstColumn, float* height, float* lateralX, float* lateralY)
    {
        int n = Resolution;
        Vector128<float> heightScale = Vector128.Create(1.0f);
        Vector128<float> lateralScale = Vector128.Create(Constants.ChoppyScale);

        // The spectrum is centred at N / 2 in both directions, which alternates the signs of the results
        Vector128<float> evenSigns = Vector128.Create(1.0f, -1.0f, 1.0f, -1.0f);
        Vector128<float> oddSigns = -evenSigns;
        bool evenColumn = (firstColumn & 1) == 0;

        ulong* texels = (ulong*)Unsafe.AsPointer(ref Displacements[0]);
        for (int y = 0; y < n; y++)
        {
            Vector128<float> sign = ((y & 1) == 0) == evenColumn ? evenSigns : oddSigns;
            Vector128<uint> x = WindWavesMath.FloatToHalf(Vector128.Load(lateralX + (4 * y)) * sign * lateralScale);
            Vector128<uint> yHalf = WindWavesMath.FloatToHalf(Vector128.Load(lateralY + (4 * y)) * sign * lateralScale);
            Vector128<uint> z = WindWavesMath.FloatToHalf(Vector128.Load(height + (4 * y)) * sign * heightScale);

            // Each texel is the 4 halves x, y, z, 0 from the low address up
            Vector128<uint> xy = x | (yHalf << 16);
            Vector128<ulong> low = Vector128.WidenLower(xy) | (Vector128.WidenLower(z) << 32);
            Vector128<ulong> high = Vector128.WidenUpper(xy) | (Vector128.WidenUpper(z) << 32);
            ulong* row = texels + (y * n) + firstColumn;
            Vector128.Store(low, row);
            Vector128.Store(high, row + 2);
        }
    }

    #endregion
}
