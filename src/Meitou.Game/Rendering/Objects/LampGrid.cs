using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using static Meitou.Game.Rendering.Objects.WorldLamps;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Bin lamps across a whole town even from its far side. Keep the 128-unit cells and pack only the square covering the accepted lamps.
/// </summary>
sealed class LampGrid
{
    /// <summary>
    /// A lamp's reach in grid cells, inclusive on both ends.
    /// </summary>
    readonly record struct Reach(int Left, int Top, int Right, int Bottom);

    /// <summary>
    /// Rectangles in lamp row order, clipped once for both the capacity check and the two packing passes.
    /// </summary>
    readonly Reach[] _lamps = new Reach[MaxLamps];

    /// <summary>
    /// Each cell's first entry in the index and its lamp count.
    /// </summary>
    readonly Vector2[] _cells = new Vector2[Cells * Cells];

    /// <summary>
    /// Lamp row indices, one contiguous list per cell.
    /// </summary>
    readonly float[] _index = new float[IndexWidth * IndexRows];

    /// <summary>
    /// World origin of the full search area.
    /// </summary>
    float _x, _z;

    /// <summary>
    /// Occupied cell bounds and the lengths of the two lists for this frame.
    /// </summary>
    int _left, _top, _right, _bottom, _count, _entries;

    /// <summary>
    /// Begin accepting lamps from the camera's grid.
    /// </summary>
    internal void Reset(float x, float z)
    {
        _x = x;
        _z = z;
        _left = _top = Cells;
        _right = _bottom = -1;
        _count = _entries = 0;
    }

    /// <summary>
    /// Reserve exactly the entries this lamp will write. A lamp touching only the outside edge needs no row.
    /// </summary>
    internal bool TryAdd(WorldLight lamp)
    {
        float x = lamp.Position.X - _x, z = lamp.Position.Z - _z, r = lamp.Radius;
        int left = Math.Max(0, Cell(x - r)), top = Math.Max(0, Cell(z - r));
        int right = Math.Min(Cells - 1, Cell(x + r)), bottom = Math.Min(Cells - 1, Cell(z + r));
        if (right < left || bottom < top) return false;

        int size = (right - left + 1) * (bottom - top + 1);
        if (_entries + size > _index.Length) return false;

        _lamps[_count++] = new(left, top, right, bottom);
        _entries += size;
        _left = Math.Min(_left, left);
        _top = Math.Min(_top, top);
        _right = Math.Max(_right, right);
        _bottom = Math.Max(_bottom, bottom);
        return true;
    }

    /// <summary>
    /// Grid coordinate of a point relative to the search origin.
    /// </summary>
    static int Cell(float offset) => (int)MathF.Floor(offset / CellSize);

    /// <summary>
    /// Write a nonempty grid at the texture origin. The shader bounds checks against this frame's side, so old texels beyond it are unreachable.
    /// </summary>
    internal Vector4 Upload(IGpuUploadBatch batch, GpuTexture cells, GpuTexture index)
    {
        int side = Math.Max(_right - _left, _bottom - _top) + 1;
        var active = _cells.AsSpan(0, side * side);
        active.Clear();
        Bin(side, countOnly: true);

        float first = 0;
        foreach (ref var cell in active)
        {
            float count = cell.Y;
            cell = new(first, 0);
            first += count;
        }

        Bin(side, countOnly: false);

        int rows = (_entries + IndexWidth - 1) / IndexWidth;
        batch.Write(cells, 0, 0, new PixelRect(0, 0, (uint)side, (uint)side), MemoryMarshal.AsBytes(active));
        batch.Write(index, 0, 0, new PixelRect(0, 0, IndexWidth, (uint)rows), MemoryMarshal.AsBytes(_index.AsSpan(0, rows * IndexWidth)));

        return new(_x + _left * CellSize, _z + _top * CellSize, CellSize, side);
    }

    /// <summary>
    /// Count the lamps in each cell, then fill its reserved range in nearest-first order.
    /// </summary>
    void Bin(int side, bool countOnly)
    {
        for (int k = 0; k < _count; k++)
        {
            var reach = _lamps[k];
            for (int z = reach.Top; z <= reach.Bottom; z++)
            {
                int row = (z - _top) * side - _left;
                for (int x = reach.Left; x <= reach.Right; x++)
                {
                    ref var cell = ref _cells[row + x];
                    if (!countOnly) _index[(int)(cell.X + cell.Y)] = k;
                    cell.Y++;
                }
            }
        }
    }
}
