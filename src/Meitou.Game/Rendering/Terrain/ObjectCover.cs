using System.Numerics;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Where static objects stand round a point, as a coarse grid over X and Z: tells which marks can lie on one of them. Conservative: an object
/// covers every cell its bounding sphere reaches, whatever its height.
/// </summary>
sealed class ObjectCover
{
    /// <summary>
    /// The cells along a side, and the words of a row (a bit a cell).
    /// </summary>
    const int Side = 256, Words = Side / 64;

    /// <summary>
    /// The covered cells, row after row.
    /// </summary>
    readonly ulong[] _rows = new ulong[Side * Words];

    /// <summary>
    /// The grid's corner of least X and Z.
    /// </summary>
    Vector2 _corner;

    /// <summary>
    /// The edge of a cell in world units.
    /// </summary>
    float _cell = 1;

    /// <summary>
    /// Whether no object covers any cell.
    /// </summary>
    public bool Empty { get; private set; } = true;

    /// <summary>
    /// Starts an empty grid reaching <paramref name="reach"/> units from <paramref name="centre"/> along each axis.
    /// </summary>
    public void Begin(Vector3 centre, float reach)
    {
        if (!Empty) Array.Clear(_rows);
        Empty = true;
        _cell = 2 * MathF.Max(reach, 1) / Side;
        _corner = new Vector2(centre.X - reach, centre.Z - reach);
    }

    /// <summary>
    /// Covers the cells an object's bounding sphere (xyz centre, w radius) reaches.
    /// </summary>
    public void Add(Vector4 sphere)
    {
        var (first, last) = Rows(sphere.Z, sphere.W);
        for (int z = first; z <= last; z++)
        {
            var (from, to) = Columns(z, sphere.X, sphere.Z, sphere.W);
            for (int x = from; x <= to; x = (x | 63) + 1) _rows[z * Words + (x >> 6)] |= Bits(x, to);
            if (from <= to) Empty = false;
        }
    }

    /// <summary>
    /// Whether an object may stand within <paramref name="radius"/> of <paramref name="centre"/> (false outside the grid).
    /// </summary>
    public bool Touches(Vector3 centre, float radius)
    {
        if (Empty) return false;

        var (first, last) = Rows(centre.Z, radius);
        for (int z = first; z <= last; z++)
        {
            var (from, to) = Columns(z, centre.X, centre.Z, radius);
            for (int x = from; x <= to; x = (x | 63) + 1)
                if ((_rows[z * Words + (x >> 6)] & Bits(x, to)) != 0) return true;
        }

        return false;
    }

    /// <summary>
    /// The rows a circle reaches (none: the first past the last).
    /// </summary>
    (int First, int Last) Rows(float z, float radius) => Cells(z - _corner.Y, radius);

    /// <summary>
    /// The cells of row <paramref name="row"/> a circle reaches (none: the first past the last).
    /// </summary>
    (int From, int To) Columns(int row, float x, float z, float radius)
    {
        float low = _corner.Y + row * _cell;
        float away = z - Math.Clamp(z, low, low + _cell);
        float half = MathF.Sqrt(MathF.Max(radius * radius - away * away, 0));
        return Cells(x - _corner.X, half);
    }

    /// <summary>
    /// The cells along one axis within <paramref name="half"/> of <paramref name="at"/> units from the corner, cut to the grid (none: the first past
    /// the last).
    /// </summary>
    (int From, int To) Cells(float at, float half) =>
        ((int)Math.Clamp(MathF.Floor((at - half) / _cell), 0, Side), (int)Math.Clamp(MathF.Floor((at + half) / _cell), -1, Side - 1));

    /// <summary>
    /// The bits of the word holding cell <paramref name="from"/>, from it up to cell <paramref name="to"/> or the word's end.
    /// </summary>
    static ulong Bits(int from, int to)
    {
        int count = Math.Min(to, from | 63) - from + 1;
        return (count == 64 ? ulong.MaxValue : (1ul << count) - 1) << (from & 63);
    }
}
