using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// Rasterises roads and foliage removal discs into the world's 8192×8192 overlay paint map (alpha channel: 0..255 road, 2 foliage clearing),
/// matching the original's centripetal Catmull-Rom curve subdivision (<c>FUN_14076cd20</c>), antialiased line brush (<c>FUN_1409fa1f0</c>) and
/// disc brush (<c>FUN_1409faae0</c>).
/// </summary>
public static class RoadBrush
{
    /// <summary>
    /// Side of the whole-world paint map in pixels, and world units per pixel (36).
    /// </summary>
    public const int MapSize = 8192;

    /// <summary>
    /// World units per overlay pixel.
    /// </summary>
    public const float PixelSize = (float)WorldLayout.WorldSize / MapSize;

    /// <summary>
    /// Subdivisions per road segment along the centripetal Catmull-Rom curve (the original's 10).
    /// </summary>
    const int CurveSteps = 10;

    /// <summary>
    /// Overlay alpha value painted for hidden roads and foliage removal discs (clears foliage without drawing road dirt).
    /// </summary>
    public const byte FoliageClearValue = 2;

    /// <summary>
    /// Paints or erases <paramref name="road"/> into <paramref name="buffer"/> covering pixel rectangle
    /// [<paramref name="col0"/>, <paramref name="col0"/> + <paramref name="cols"/>) ×
    /// [<paramref name="row0"/>, <paramref name="row0"/> + <paramref name="rows"/>). Returns true if any pixel in the buffer changed.
    /// </summary>
    public static bool PaintRoad(RoadDraftRoad road, int col0, int row0, int cols, int rows, Span<byte> buffer, bool erase)
    {
        if (road.Points.Count < 2) return false;

        float minX = col0 * PixelSize - WorldLayout.HalfWorldSize;
        float minZ = row0 * PixelSize - WorldLayout.HalfWorldSize;
        float maxX = (col0 + cols) * PixelSize - WorldLayout.HalfWorldSize;
        float maxZ = (row0 + rows) * PixelSize - WorldLayout.HalfWorldSize;

        float width = road.Width;
        float fade = MathF.Min(width * 0.6f, 80f);
        byte value = erase ? (byte)0 : road.Hidden ? FoliageClearValue : (byte)255;
        bool dirty = false;

        var pts = road.Points;
        int count = pts.Count;
        for (int i = 0; i + 1 < count; i++)
        {
            var p1 = pts[i];
            var p2 = pts[i + 1];

            float segMinX = MathF.Min(p1.X, p2.X) - width;
            float segMaxX = MathF.Max(p1.X, p2.X) + width;
            float segMinZ = MathF.Min(p1.Z, p2.Z) - width;
            float segMaxZ = MathF.Max(p1.Z, p2.Z) + width;
            if (segMaxX < minX || segMinX > maxX || segMaxZ < minZ || segMinZ > maxZ) continue;

            var p0 = i > 0 ? pts[i - 1] : p1;
            var p3 = i + 2 < count ? pts[i + 2] : p2;

            var (c1, c2, c3) = CatmullRomCoefficients(p0, p1, p2, p3);
            var prev = p1;
            for (int step = 1; step <= CurveSteps; step++)
            {
                float t = step / (float)CurveSteps;
                float t2 = t * t;
                var next = p1 + c1 * t + c2 * t2 + c3 * (t2 * t);
                if (DrawSegment(prev, next, width, fade, value, erase, col0, row0, cols, rows, buffer)) dirty = true;
                prev = next;
            }
        }

        return dirty;
    }

    /// <summary>
    /// Paints or erases <paramref name="disc"/> into <paramref name="buffer"/> covering the given pixel rectangle. Returns true if any pixel changed.
    /// </summary>
    public static bool PaintDisc(RoadDraftDisc disc, int col0, int row0, int cols, int rows, Span<byte> buffer, bool erase)
    {
        if (disc.Radius <= 0) return false;

        float r = disc.Radius / PixelSize;
        float cx = (disc.Position.X + WorldLayout.HalfWorldSize) / PixelSize;
        float cz = (disc.Position.Z + WorldLayout.HalfWorldSize) / PixelSize;

        int cMin = Math.Max(col0, (int)MathF.Floor(cx - r + 0.5f));
        int cMax = Math.Min(col0 + cols - 1, (int)MathF.Floor(cx + r + 0.5f));
        if (cMin > cMax) return false;

        byte value = erase ? (byte)0 : FoliageClearValue;
        bool dirty = false;
        for (int col = cMin; col <= cMax; col++)
        {
            double dx = (col + 0.5) - cx;
            double rem = r * r - dx * dx;
            if (rem < 0) continue;

            float dz = (float)Math.Sqrt(rem);
            int rMin = Math.Max(row0, (int)MathF.Floor(cz - dz + 0.5f));
            int rMax = Math.Min(row0 + rows - 1, (int)MathF.Floor(cz + dz + 0.5f));
            for (int row = rMin; row <= rMax; row++)
            {
                int idx = (row - row0) * cols + (col - col0);
                if (erase)
                {
                    if (buffer[idx] != 0)
                    {
                        buffer[idx] = 0;
                        dirty = true;
                    }
                }
                else if (buffer[idx] < value)
                {
                    buffer[idx] = value;
                    dirty = true;
                }
            }
        }

        return dirty;
    }

    /// <summary>
    /// Centripetal Catmull-Rom polynomial coefficients (<c>p(t) = p1 + c1*t + c2*t² + c3*t³</c>), matching <c>FUN_14076cd20</c>.
    /// </summary>
    static (Vector3 C1, Vector3 C2, Vector3 C3) CatmullRomCoefficients(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
    {
        float dt0 = MathF.Pow(Vector3.DistanceSquared(p0, p1), 0.25f);
        float dt1 = MathF.Pow(Vector3.DistanceSquared(p1, p2), 0.25f);
        float dt2 = MathF.Pow(Vector3.DistanceSquared(p2, p3), 0.25f);

        if (dt1 < 1e-4f) dt1 = 1;
        if (dt0 < 1e-4f) dt0 = dt1;
        if (dt2 < 1e-4f) dt2 = dt1;

        var t1 = ((p1 - p0) / dt0 - (p2 - p0) / (dt0 + dt1) + (p2 - p1) / dt1) * dt1;
        var t2 = ((p2 - p1) / dt1 - (p3 - p1) / (dt1 + dt2) + (p3 - p2) / dt2) * dt1;

        var c1 = t1;
        var c2 = 3 * (p2 - p1) - 2 * t1 - t2;
        var c3 = 2 * (p1 - p2) + t1 + t2;
        return (c1, c2, c3);
    }

    /// <summary>
    /// Draws one straight line segment in world space onto the pixel rectangle using <c>FUN_1409fa1f0</c>'s major/minor stepping, fade and end caps.
    /// </summary>
    static bool DrawSegment(Vector3 a, Vector3 b, float widthWorld, float fadeWorld, byte value, bool erase,
        int col0, int row0, int cols, int rows, Span<byte> buffer)
    {
        // Note: in FUN_140781c50, x = pixel row (Z) and y = pixel column (X).
        float ax = (a.Z + WorldLayout.HalfWorldSize) / PixelSize;
        float ay = (a.X + WorldLayout.HalfWorldSize) / PixelSize;
        float bx = (b.Z + WorldLayout.HalfWorldSize) / PixelSize;
        float by = (b.X + WorldLayout.HalfWorldSize) / PixelSize;

        float dx = bx - ax;
        float dy = by - ay;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6f) return false;

        float width = widthWorld / PixelSize;
        float fade = fadeWorld / PixelSize;
        float invFade = fade > 0 ? -1f / fade : -1e8f;
        float capInner = width * width * 0.25f - 1f;
        float capWidth = capInner <= 0 ? 0 : MathF.Sqrt(capInner);

        bool dirty = false;
        if (MathF.Abs(dx) <= MathF.Abs(dy))
        {
            // Major axis is column (Y), minor axis is row (X).
            int startRow = (int)MathF.Floor(ax);
            float frac = ax - startRow;
            int startCol = (int)MathF.Floor(ay);
            int steps = (int)MathF.Ceiling(MathF.Abs(dy));
            int span = (int)MathF.Ceiling(MathF.Abs(dy / len) + width * 0.5f);
            float stepRow = dx / MathF.Abs(dy);
            int dirCol = dy >= 0 ? 1 : -1;

            int cap = span > 1 ? 1 : 0;
            float rowPos = ax - cap * stepRow;
            int col = startCol - cap * dirCol;
            for (int s = -cap; s < steps + cap; s++, col += dirCol, rowPos += stepRow)
            {
                if (col < col0 || col >= col0 + cols) continue;

                float w = s < 0 || s >= steps ? capWidth : width;
                int baseRow = (int)MathF.Floor(rowPos);
                float rowFrac = rowPos - baseRow;

                for (int i = -span; i <= span; i++)
                {
                    int row = baseRow + i;
                    if (row < row0 || row >= row0 + rows) continue;

                    if (ApplyPixel(buffer, (row - row0) * cols + (col - col0), MathF.Abs(i - rowFrac), w, invFade, value, erase))
                        dirty = true;
                }
            }
        }
        else
        {
            // Major axis is row (X), minor axis is column (Y).
            int startRow = (int)MathF.Floor(ax);
            int startCol = (int)MathF.Floor(ay);
            float frac = ay - startCol;
            int steps = (int)MathF.Ceiling(MathF.Abs(dx));
            int span = (int)MathF.Ceiling(MathF.Abs(dx / len) + width * 0.5f);
            float stepCol = dy / MathF.Abs(dx);
            int dirRow = dx >= 0 ? 1 : -1;

            int cap = span > 1 ? 1 : 0;
            float colPos = ay - cap * stepCol;
            int row = startRow - cap * dirRow;
            for (int s = -cap; s < steps + cap; s++, row += dirRow, colPos += stepCol)
            {
                if (row < row0 || row >= row0 + rows) continue;

                float w = s < 0 || s >= steps ? capWidth : width;
                int baseCol = (int)MathF.Floor(colPos);
                float colFrac = colPos - baseCol;

                for (int i = -span; i <= span; i++)
                {
                    int col = baseCol + i;
                    if (col < col0 || col >= col0 + cols) continue;

                    if (ApplyPixel(buffer, (row - row0) * cols + (col - col0), MathF.Abs(i - colFrac), w, invFade, value, erase))
                        dirty = true;
                }
            }
        }

        return dirty;
    }

    /// <summary>
    /// Applies one pixel sample to <paramref name="buffer"/> at <paramref name="index"/>: sets 0 when erasing, else takes the max with the faded
    /// brush value.
    /// </summary>
    static bool ApplyPixel(Span<byte> buffer, int index, float dist, float width, float invFade, byte value, bool erase)
    {
        if (erase)
        {
            if (buffer[index] == 0) return false;

            buffer[index] = 0;
            return true;
        }

        float alpha = Math.Clamp((dist - width * 0.5f) * invFade, 0f, 1f);
        byte painted = (byte)(int)(value * alpha);
        if (buffer[index] >= painted) return false;

        buffer[index] = painted;
        return true;
    }
}
