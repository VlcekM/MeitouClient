using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// Compact uniform 3D grid over a triangle soup for fast nearest-triangle distance, closest-point and ray-triangle intersection queries.
/// </summary>
internal sealed class TriangleGrid
{
    #region Data

    /// <summary>
    /// Grid cells per axis (16³ = 4,096 cells).
    /// </summary>
    const int Cells = 16;

    /// <summary>
    /// Flattened triangle corners (3 per triangle).
    /// </summary>
    readonly Vector3[] _tris;

    /// <summary>
    /// Minimum corner of the accelerated bounds.
    /// </summary>
    readonly Vector3 _min;

    /// <summary>
    /// Maximum corner of the accelerated bounds.
    /// </summary>
    readonly Vector3 _max;

    /// <summary>
    /// Cell edge lengths along each axis.
    /// </summary>
    readonly Vector3 _cellSize;

    /// <summary>
    /// Inverse cell edge lengths.
    /// </summary>
    readonly Vector3 _invCell;

    /// <summary>
    /// Minimum cell edge length, for shell-expansion early-out in nearest-distance queries.
    /// </summary>
    readonly float _minCellSize;

    /// <summary>
    /// Triangle indices per cell; null for empty cells.
    /// </summary>
    readonly List<int>?[] _buckets = new List<int>?[Cells * Cells * Cells];

    /// <summary>
    /// Number of triangles in the mesh.
    /// </summary>
    public int TriangleCount => _tris.Length / 3;

    /// <summary>
    /// Minimum corner of the accelerated bounds.
    /// </summary>
    public Vector3 BoundsMin => _min;

    /// <summary>
    /// Maximum corner of the accelerated bounds.
    /// </summary>
    public Vector3 BoundsMax => _max;

    /// <summary>
    /// Indexes <paramref name="tris"/> across [<paramref name="min"/>, <paramref name="max"/>].
    /// </summary>
    public TriangleGrid(Vector3[] tris, Vector3 min, Vector3 max)
    {
        _tris = tris;
        var pad = new Vector3(0.05f);
        _min = min - pad;
        var extent = Vector3.Max((max + pad) - _min, new Vector3(0.1f));
        _max = _min + extent;
        _cellSize = extent / Cells;
        _invCell = Vector3.One / _cellSize;
        _minCellSize = MathF.Min(_cellSize.X, MathF.Min(_cellSize.Y, _cellSize.Z));

        int triCount = tris.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            var a = tris[t * 3];
            var b = tris[t * 3 + 1];
            var c = tris[t * 3 + 2];
            var lo = CellOf(Vector3.Min(a, Vector3.Min(b, c)));
            var hi = CellOf(Vector3.Max(a, Vector3.Max(b, c)));

            for (int z = lo.Z; z <= hi.Z; z++)
            {
                int zOff = z * Cells * Cells;
                for (int y = lo.Y; y <= hi.Y; y++)
                {
                    int yOff = zOff + y * Cells;
                    for (int x = lo.X; x <= hi.X; x++)
                    {
                        ref var list = ref _buckets[yOff + x];
                        list ??= [];
                        list.Add(t);
                    }
                }
            }
        }
    }

    #endregion

    #region Spatial queries

    /// <summary>
    /// Nearest Euclidean distance from <paramref name="p"/> to any triangle in the mesh, or <paramref name="fallback"/> when empty.
    /// </summary>
    public float NearestDistance(Vector3 p, int[] stamps, ref int stamp, float fallback) =>
        ClosestPoint(p, stamps, ref stamp, out _, out _, out float bestD2) >= 0 ? MathF.Sqrt(Math.Max(bestD2, 0f)) : fallback;

    /// <summary>
    /// Index of the triangle nearest <paramref name="p"/> along with its exact <paramref name="closest"/> point and barycentric weights
    /// <paramref name="bary"/>; returns -1 when the grid is empty.
    /// </summary>
    public int ClosestPoint(Vector3 p, int[] stamps, ref int stamp, out Vector3 closest, out Vector3 bary) =>
        ClosestPoint(p, stamps, ref stamp, out closest, out bary, out _);

    /// <summary>
    /// Nearest positive hit distance along ray (<paramref name="origin"/>, unit <paramref name="dir"/>) up to <paramref name="maxDist"/> via
    /// exact 3D DDA traversal clipped to the grid AABB, or <paramref name="maxDist"/> when no triangle is hit.
    /// </summary>
    public float NearestRayHit(Vector3 origin, Vector3 dir, float maxDist, int[] stamps, ref int stamp) =>
        TraceRay(origin, dir, maxDist, stamps, ref stamp, farthest: false);

    /// <summary>
    /// Farthest positive hit distance along ray (<paramref name="origin"/>, unit <paramref name="dir"/>) strictly below <paramref name="maxDist"/>
    /// via exact 3D DDA traversal, or <c>-1</c> when no triangle is hit.
    /// </summary>
    public float FarthestRayHit(Vector3 origin, Vector3 dir, float maxDist, int[] stamps, ref int stamp) =>
        TraceRay(origin, dir, maxDist, stamps, ref stamp, farthest: true);

    /// <summary>
    /// Clips [<paramref name="tEnter"/>, <paramref name="tExit"/>] against one axis slab [<paramref name="lo"/>, <paramref name="hi"/>].
    /// </summary>
    internal static bool ClipAxis(float o, float d, float lo, float hi, ref float tEnter, ref float tExit)
    {
        if (MathF.Abs(d) < 1e-8f) return o >= lo && o <= hi;

        float inv = 1f / d;
        float t0 = (lo - o) * inv;
        float t1 = (hi - o) * inv;
        if (t0 > t1) (t0, t1) = (t1, t0);
        if (t0 > tEnter) tEnter = t0;
        if (t1 < tExit) tExit = t1;
        return tEnter <= tExit;
    }

    /// <summary>
    /// Expanding-shell search for the triangle closest to <paramref name="p"/>, returning its index, <paramref name="closest"/> point,
    /// barycentric <paramref name="bary"/> and squared distance <paramref name="bestD2"/>.
    /// </summary>
    int ClosestPoint(Vector3 p, int[] stamps, ref int stamp, out Vector3 closest, out Vector3 bary, out float bestD2)
    {
        var (cx, cy, cz) = CellOf(p);
        int bestTri = -1;
        bestD2 = float.MaxValue;
        closest = Vector3.Zero;
        bary = new Vector3(1f, 0f, 0f);
        int s = ++stamp;

        for (int rad = 0; rad < Cells; rad++)
        {
            int x0 = Math.Max(0, cx - rad), x1 = Math.Min(Cells - 1, cx + rad);
            int y0 = Math.Max(0, cy - rad), y1 = Math.Min(Cells - 1, cy + rad);
            int z0 = Math.Max(0, cz - rad), z1 = Math.Min(Cells - 1, cz + rad);

            for (int z = z0; z <= z1; z++)
            {
                bool zEdge = z == cz - rad || z == cz + rad;
                int zOff = z * Cells * Cells;
                for (int y = y0; y <= y1; y++)
                {
                    bool yzEdge = zEdge || y == cy - rad || y == cy + rad;
                    int yOff = zOff + y * Cells;
                    for (int x = x0; x <= x1; x++)
                    {
                        if (rad > 0 && !yzEdge && x != cx - rad && x != cx + rad) continue;
                        if (_buckets[yOff + x] is not { } list) continue;

                        for (int k = 0; k < list.Count; k++)
                        {
                            int t = list[k];
                            if (stamps[t] == s) continue;
                            stamps[t] = s;
                            float d2 = ClosestPointOnTriangle(p, _tris[t * 3], _tris[t * 3 + 1], _tris[t * 3 + 2], out var pt, out var bw);
                            if (d2 < bestD2)
                            {
                                bestD2 = d2;
                                bestTri = t;
                                closest = pt;
                                bary = bw;
                            }
                        }
                    }
                }
            }

            // Stop expanding shells once the best distance is closer than the minimum possible distance to the next shell.
            if (bestTri >= 0 && rad > 0)
            {
                float shellMin = (rad - 1) * _minCellSize;
                if (bestD2 <= shellMin * shellMin) break;
            }
        }

        return bestTri;
    }

    /// <summary>
    /// Exact 3D DDA ray traversal returning either the nearest hit (or <paramref name="maxDist"/> on miss) or the farthest hit below
    /// <paramref name="maxDist"/> (or <c>-1</c> on miss).
    /// </summary>
    float TraceRay(Vector3 origin, Vector3 dir, float maxDist, int[] stamps, ref int stamp, bool farthest)
    {
        if (!ClipRay(origin, dir, maxDist, out float tEnter, out float tExit)) return farthest ? -1f : maxDist;

        float limit = MathF.Min(maxDist, tExit + 1e-4f);
        float best = farthest ? -1f : maxDist;
        int s = ++stamp;
        var start = origin + dir * tEnter;
        var (x, y, z) = CellOf(start);

        int stepX = dir.X > 0f ? 1 : dir.X < 0f ? -1 : 0;
        int stepY = dir.Y > 0f ? 1 : dir.Y < 0f ? -1 : 0;
        int stepZ = dir.Z > 0f ? 1 : dir.Z < 0f ? -1 : 0;

        float tDeltaX = stepX != 0 ? MathF.Abs(_cellSize.X / dir.X) : float.PositiveInfinity;
        float tDeltaY = stepY != 0 ? MathF.Abs(_cellSize.Y / dir.Y) : float.PositiveInfinity;
        float tDeltaZ = stepZ != 0 ? MathF.Abs(_cellSize.Z / dir.Z) : float.PositiveInfinity;

        float tMaxX = stepX > 0 ? tEnter + (_min.X + (x + 1) * _cellSize.X - start.X) / dir.X
            : stepX < 0 ? tEnter + (_min.X + x * _cellSize.X - start.X) / dir.X
            : float.PositiveInfinity;
        float tMaxY = stepY > 0 ? tEnter + (_min.Y + (y + 1) * _cellSize.Y - start.Y) / dir.Y
            : stepY < 0 ? tEnter + (_min.Y + y * _cellSize.Y - start.Y) / dir.Y
            : float.PositiveInfinity;
        float tMaxZ = stepZ > 0 ? tEnter + (_min.Z + (z + 1) * _cellSize.Z - start.Z) / dir.Z
            : stepZ < 0 ? tEnter + (_min.Z + z * _cellSize.Z - start.Z) / dir.Z
            : float.PositiveInfinity;

        float tCurrent = tEnter;
        while (tCurrent <= (farthest ? limit : MathF.Min(best, limit)) && (uint)x < Cells && (uint)y < Cells && (uint)z < Cells)
        {
            if (_buckets[(z * Cells + y) * Cells + x] is { } list)
            {
                for (int k = 0; k < list.Count; k++)
                {
                    int t = list[k];
                    if (stamps[t] == s) continue;
                    stamps[t] = s;
                    float hit = RayTriangleHit(origin, dir, _tris[t * 3], _tris[t * 3 + 1], _tris[t * 3 + 2]);
                    if (hit <= 1e-4f || hit >= maxDist) continue;
                    if (farthest ? hit > best : hit < best) best = hit;
                }
            }

            if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
            {
                tCurrent = tMaxX;
                tMaxX += tDeltaX;
                x += stepX;
            }
            else if (tMaxY <= tMaxZ)
            {
                tCurrent = tMaxY;
                tMaxY += tDeltaY;
                y += stepY;
            }
            else
            {
                tCurrent = tMaxZ;
                tMaxZ += tDeltaZ;
                z += stepZ;
            }
        }

        return best;
    }

    /// <summary>
    /// Clamped cell index containing <paramref name="p"/>.
    /// </summary>
    (int X, int Y, int Z) CellOf(Vector3 p)
    {
        var c = (p - _min) * _invCell;
        return (
            Math.Clamp((int)MathF.Floor(c.X), 0, Cells - 1),
            Math.Clamp((int)MathF.Floor(c.Y), 0, Cells - 1),
            Math.Clamp((int)MathF.Floor(c.Z), 0, Cells - 1));
    }

    /// <summary>
    /// Slab intersection of ray (<paramref name="origin"/>, <paramref name="dir"/>) against [<see cref="_min"/>, <see cref="_max"/>] within
    /// [0, <paramref name="maxDist"/>].
    /// </summary>
    bool ClipRay(Vector3 origin, Vector3 dir, float maxDist, out float tEnter, out float tExit)
    {
        tEnter = 0f;
        tExit = maxDist;
        if (!ClipAxis(origin.X, dir.X, _min.X, _max.X, ref tEnter, ref tExit)) return false;
        if (!ClipAxis(origin.Y, dir.Y, _min.Y, _max.Y, ref tEnter, ref tExit)) return false;
        return ClipAxis(origin.Z, dir.Z, _min.Z, _max.Z, ref tEnter, ref tExit);
    }

    #endregion

    #region Triangle primitives

    /// <summary>
    /// Moller-Trumbore ray-triangle intersection (double-sided); returns -1 on miss.
    /// </summary>
    static float RayTriangleHit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a;
        var e2 = c - a;
        var pv = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, pv);
        if (MathF.Abs(det) < 1e-10f) return -1f;

        float inv = 1f / det;
        var tv = o - a;
        float u = Vector3.Dot(tv, pv) * inv;
        if (u < 0f || u > 1f) return -1f;

        var qv = Vector3.Cross(tv, e1);
        float v = Vector3.Dot(d, qv) * inv;
        if (v < 0f || u + v > 1f) return -1f;

        return Vector3.Dot(e2, qv) * inv;
    }

    /// <summary>
    /// Exact closest point <paramref name="closest"/> and barycentric coordinates <paramref name="bary"/> on triangle (<paramref name="a"/>,
    /// <paramref name="b"/>, <paramref name="c"/>) from <paramref name="p"/>, returning squared distance (Ericson, Real-Time Collision Detection
    /// §5.1.5).
    /// </summary>
    static float ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 closest, out Vector3 bary)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f)
        {
            closest = a;
            bary = new Vector3(1f, 0f, 0f);
            return Vector3.DistanceSquared(p, a);
        }

        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3)
        {
            closest = b;
            bary = new Vector3(0f, 1f, 0f);
            return Vector3.DistanceSquared(p, b);
        }

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float edgeDenom = d1 - d3;
            float v = edgeDenom > 0f ? d1 / edgeDenom : 0f;
            closest = a + ab * v;
            bary = new Vector3(1f - v, v, 0f);
            return Vector3.DistanceSquared(p, closest);
        }

        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6)
        {
            closest = c;
            bary = new Vector3(0f, 0f, 1f);
            return Vector3.DistanceSquared(p, c);
        }

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float edgeDenom = d2 - d6;
            float w = edgeDenom > 0f ? d2 / edgeDenom : 0f;
            closest = a + ac * w;
            bary = new Vector3(1f - w, 0f, w);
            return Vector3.DistanceSquared(p, closest);
        }

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            float d43 = d4 - d3;
            float edgeDenom = d43 + (d5 - d6);
            float w = edgeDenom > 0f ? d43 / edgeDenom : 0f;
            closest = b + (c - b) * w;
            bary = new Vector3(0f, 1f - w, w);
            return Vector3.DistanceSquared(p, closest);
        }

        float areaSum = va + vb + vc;
        if (!(areaSum > 0f))
        {
            closest = a;
            bary = new Vector3(1f, 0f, 0f);
            return Vector3.DistanceSquared(p, a);
        }

        float denom = 1f / areaSum;
        float vn = vb * denom;
        float wn = vc * denom;
        closest = a + ab * vn + ac * wn;
        bary = new Vector3(1f - vn - wn, vn, wn);
        return Vector3.DistanceSquared(p, closest);
    }

    #endregion
}
