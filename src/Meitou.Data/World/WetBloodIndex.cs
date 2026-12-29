using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Data.World;

/// <summary>
/// Which of a cell's pools and splashes can wet a foot at a place, by the squares of a fine grid over the cell: a battlefield's cell holds thousands
/// of them, and every footfall asks (docs/game/blood-decals.md "Bloody footprints").
/// </summary>
sealed class WetBloodIndex
{
    /// <summary>
    /// The grid's squares along a side of the cell.
    /// </summary>
    const int Side = 32;

    /// <summary>
    /// The share of a decal's half size that is opaque, in cell lengths of a stored half size: its transparent fringe cannot wet a sole.
    /// </summary>
    const float OpaqueRadius = .65f / 40960f;

    /// <summary>
    /// The half size (size x texels x 10) of the largest drop a bleeding character leaves on its way (size 0.5 of a 512 texel pool texture). A pool
    /// up to it wets no foot, or a wounded character would step in every drop of its own and leave prints beside them.
    /// </summary>
    const int LargestDrop = 2560;

    /// <summary>
    /// The indices, in the cell's list, of the decals reaching into each square, ascending (the newest last); null for a square none reaches.
    /// </summary>
    readonly List<int>?[] _squares = new List<int>?[Side * Side];

    /// <summary>
    /// The index of <paramref name="decals"/>.
    /// </summary>
    public WetBloodIndex(List<TerrainDecal> decals)
    {
        var span = CollectionsMarshal.AsSpan(decals);
        for (int i = 0; i < span.Length; i++) Add(span[i], i);
    }

    /// <summary>
    /// Adds the decal at <paramref name="index"/> of the cell's list, or its new reach when it has grown.
    /// </summary>
    public void Add(in TerrainDecal mark, int index)
    {
        if (mark.Type is not (TerrainDecalType.Pool or TerrainDecalType.Splash)) return;

        int half = Math.Max(mark.HalfWidth, mark.HalfHeight);
        if (mark.Type == TerrainDecalType.Pool && half <= LargestDrop) return;

        float reach = half * OpaqueRadius;
        if (!(reach > 0)) return;

        float x = mark.LocalX / 1000f, z = mark.LocalZ / 1000f;
        for (int row = SquareOf(z - reach); row <= SquareOf(z + reach); row++)
        {
            for (int column = SquareOf(x - reach); column <= SquareOf(x + reach); column++) Put(ref _squares[row * Side + column], index);
        }
    }

    /// <summary>
    /// The newest pool or splash of <paramref name="decals"/> (the indexed list) still wet at <paramref name="clock"/> whose opaque part holds
    /// <paramref name="at"/>, a place in cell lengths from the cell's origin; -1 for none.
    /// </summary>
    public int NewestAt(List<TerrainDecal> decals, Vector2 at, float clock)
    {
        if (_squares[SquareOf(at.Y) * Side + SquareOf(at.X)] is not { } square) return -1;

        var span = CollectionsMarshal.AsSpan(decals);
        for (int k = square.Count - 1; k >= 0; k--)
        {
            ref readonly var mark = ref span[square[k]];
            if (mark.Life - clock > 0 && Holds(mark, at)) return square[k];
        }

        return -1;
    }

    /// <summary>
    /// The square a place along one side falls in; one beyond the cell's edge falls in the last.
    /// </summary>
    static int SquareOf(float along) => Math.Clamp((int)MathF.Floor(along * Side), 0, Side - 1);

    /// <summary>
    /// Puts <paramref name="index"/> in its order into a square, unless it is there.
    /// </summary>
    static void Put(ref List<int>? square, int index)
    {
        square ??= [];
        int at = square.Count > 0 && square[^1] >= index ? square.BinarySearch(index) : ~square.Count;
        if (at < 0) square.Insert(~at, index);
    }

    /// <summary>
    /// Whether the inner ellipse of the rotated decal holds the place.
    /// </summary>
    static bool Holds(in TerrainDecal mark, Vector2 at)
    {
        float width = mark.HalfWidth * OpaqueRadius, height = mark.HalfHeight * OpaqueRadius;
        if (width <= 0 || height <= 0) return false;

        var delta = at - new Vector2(mark.LocalX, mark.LocalZ) / 1000;
        if (delta.LengthSquared() > MathF.Max(width, height) * MathF.Max(width, height)) return false;

        var (sin, cos) = MathF.SinCos(mark.Rotation / 1000f);
        float u = (delta.X * sin + delta.Y * cos) / width;
        float v = (delta.X * cos - delta.Y * sin) / height;
        return u * u + v * v <= 1;
    }
}
