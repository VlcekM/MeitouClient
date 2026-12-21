using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The walkable collision triangles of a zone's buildings and foliage (exterior and interiors), kept beside the navmesh for heights. The mesh's
/// polygons are only planar between their corners, so on stairs and ramps a polygon spanning several steps lies several units above or below the
/// treads; a character's height is taken from the real surface the polygon stands for
/// (<see cref="NavmeshWalkability.GroundHeight(float, float, float)"/>).
/// </summary>
public sealed class NavSurfaces
{
    /// <summary>
    /// Grid cell of the index (units).
    /// </summary>
    const float Cell = 32;

    /// <summary>
    /// How far (units) beside a surface's edge its edge height still counts (engine choice: two Recast cells). The mesh reaches a cell or two past
    /// the edge of a raised floor (Observed: the landing at the Hub bar's door), where nothing but the terrain far below is under it.
    /// </summary>
    public const float EdgeReach = 4;

    /// <summary>
    /// Three corners per triangle, world coordinates.
    /// </summary>
    public Vector3[] Corners { get; }

    /// <summary>
    /// The index grid's corner (X, Z): the smallest X and Z of the triangles.
    /// </summary>
    readonly Vector2 _min;
    /// <summary>
    /// The index grid's columns (along X) and rows (along Z) of <see cref="Cell"/> units.
    /// </summary>
    readonly int _columns, _rows;
    /// <summary>
    /// First entry in <see cref="_cellTris"/> for each grid cell (row-major: z x columns + x), plus a trailing sentinel; empty when no triangles.
    /// </summary>
    readonly int[] _cellOffsets;
    /// <summary>
    /// Flat triangle indices whose box meets each grid cell, sliced by <see cref="_cellOffsets"/>.
    /// </summary>
    readonly int[] _cellTris;

    /// <summary>
    /// Per-cell-entry contiguous AABB minimum X aligned with <see cref="_cellTris"/> for SIMD culling in <see cref="TryNear"/> and
    /// <see cref="Covers"/>.
    /// </summary>
    readonly float[] _cellX0;
    /// <summary>
    /// Per-cell-entry contiguous AABB maximum X aligned with <see cref="_cellTris"/>.
    /// </summary>
    readonly float[] _cellX1;
    /// <summary>
    /// Per-cell-entry contiguous AABB minimum Y aligned with <see cref="_cellTris"/>.
    /// </summary>
    readonly float[] _cellY0;
    /// <summary>
    /// Per-cell-entry contiguous AABB maximum Y aligned with <see cref="_cellTris"/>.
    /// </summary>
    readonly float[] _cellY1;
    /// <summary>
    /// Per-cell-entry contiguous AABB minimum Z aligned with <see cref="_cellTris"/>.
    /// </summary>
    readonly float[] _cellZ0;
    /// <summary>
    /// Per-cell-entry contiguous AABB maximum Z aligned with <see cref="_cellTris"/>.
    /// </summary>
    readonly float[] _cellZ1;

    /// <summary>
    /// A triangle's bounds on each axis.
    /// </summary>
    readonly record struct Box(float X0, float X1, float Y0, float Y1, float Z0, float Z1);

    /// <summary>
    /// Indexes the triangles of <paramref name="corners"/> (three corners each) into the grid; an empty array gives an empty index.
    /// </summary>
    public NavSurfaces(Vector3[] corners)
    {
        Corners = corners;
        int triCount = corners.Length / 3;
        if (triCount == 0)
        {
            _cellOffsets = [];
            _cellTris = [];
            _cellX0 = _cellX1 = _cellY0 = _cellY1 = _cellZ0 = _cellZ1 = [];
            return;
        }

        var lo = new Vector2(float.MaxValue);
        var hi = new Vector2(float.MinValue);
        foreach (var c in corners)
        {
            lo = Vector2.Min(lo, new(c.X, c.Z));
            hi = Vector2.Max(hi, new(c.X, c.Z));
        }

        _min = lo;
        _columns = (int)((hi.X - lo.X) / Cell) + 1;
        _rows = (int)((hi.Y - lo.Y) / Cell) + 1;
        int cellCount = _columns * _rows;
        var counts = new int[cellCount];
        var boxes = new Box[triCount];
        for (int t = 0; t < triCount; t++)
        {
            var a = corners[t * 3];
            var b = corners[t * 3 + 1];
            var c = corners[t * 3 + 2];
            var box = new Box(
                MathF.Min(a.X, MathF.Min(b.X, c.X)), MathF.Max(a.X, MathF.Max(b.X, c.X)),
                MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), MathF.Max(a.Y, MathF.Max(b.Y, c.Y)),
                MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), MathF.Max(a.Z, MathF.Max(b.Z, c.Z)));
            boxes[t] = box;
            int x0 = Col(box.X0), x1 = Col(box.X1);
            int z0 = Row(box.Z0), z1 = Row(box.Z1);
            for (int z = z0; z <= z1; z++)
            {
                int row = z * _columns;
                for (int x = x0; x <= x1; x++) counts[row + x]++;
            }
        }

        _cellOffsets = new int[cellCount + 1];
        int total = 0;
        for (int i = 0; i < cellCount; i++)
        {
            _cellOffsets[i] = total;
            total += counts[i];
            counts[i] = _cellOffsets[i];
        }

        _cellOffsets[cellCount] = total;
        _cellTris = new int[total];
        _cellX0 = new float[total];
        _cellX1 = new float[total];
        _cellY0 = new float[total];
        _cellY1 = new float[total];
        _cellZ0 = new float[total];
        _cellZ1 = new float[total];
        for (int t = 0; t < triCount; t++)
        {
            ref readonly var box = ref boxes[t];
            int x0 = Col(box.X0), x1 = Col(box.X1);
            int z0 = Row(box.Z0), z1 = Row(box.Z1);
            for (int z = z0; z <= z1; z++)
            {
                int row = z * _columns;
                for (int x = x0; x <= x1; x++)
                {
                    int at = counts[row + x]++;
                    _cellTris[at] = t;
                    _cellX0[at] = box.X0;
                    _cellX1[at] = box.X1;
                    _cellY0[at] = box.Y0;
                    _cellY1[at] = box.Y1;
                    _cellZ0[at] = box.Z0;
                    _cellZ1[at] = box.Z1;
                }
            }
        }
    }

    /// <summary>
    /// The number of triangles.
    /// </summary>
    public int TriangleCount => Corners.Length / 3;

    /// <summary>
    /// The grid column of world X <paramref name="x"/>, clamped into the grid.
    /// </summary>
    int Col(float x) => Math.Clamp((int)((x - _min.X) / Cell), 0, _columns - 1);

    /// <summary>
    /// The grid row of world Z <paramref name="z"/>, clamped into the grid.
    /// </summary>
    int Row(float z) => Math.Clamp((int)((z - _min.Y) / Cell), 0, _rows - 1);

    /// <summary>
    /// The height of the surface at (x, z) nearest to <paramref name="y"/>, when one is within <paramref name="range"/>. A surface beside the point
    /// within <see cref="EdgeReach"/> counts with its edge height, its distance added to the difference (a steep side under the point loses to the
    /// top beside it).
    /// </summary>
    public bool TryNear(float x, float z, float y, float range, out float height) => TryNear(x, z, y, range, out height, out _);

    /// <inheritdoc cref="TryNear(float, float, float, float, out float)"/>
    /// <param name="beside">The height is a surface's edge beside the point, none being over it.</param>
    public bool TryNear(float x, float z, float y, float range, out float height, out bool beside)
    {
        height = y;
        beside = false;
        if (_cellTris.Length == 0) return false;

        float best = range;
        float bestEdge = range;
        float edgeHeight = y;
        bool found = false;
        bool foundEdge = false;
        int x0 = Math.Max(0, (int)MathF.Floor((x - EdgeReach - _min.X) / Cell));
        int x1 = Math.Min(_columns - 1, (int)MathF.Floor((x + EdgeReach - _min.X) / Cell));
        int z0 = Math.Max(0, (int)MathF.Floor((z - EdgeReach - _min.Y) / Cell));
        int z1 = Math.Min(_rows - 1, (int)MathF.Floor((z + EdgeReach - _min.Y) / Cell));
        ref float rX0 = ref MemoryMarshal.GetArrayDataReference(_cellX0);
        ref float rX1 = ref MemoryMarshal.GetArrayDataReference(_cellX1);
        ref float rY0 = ref MemoryMarshal.GetArrayDataReference(_cellY0);
        ref float rY1 = ref MemoryMarshal.GetArrayDataReference(_cellY1);
        ref float rZ0 = ref MemoryMarshal.GetArrayDataReference(_cellZ0);
        ref float rZ1 = ref MemoryMarshal.GetArrayDataReference(_cellZ1);
        float xPlus = x + EdgeReach, xMinus = x - EdgeReach;
        float zPlus = z + EdgeReach, zMinus = z - EdgeReach;
        for (int cz = z0; cz <= z1; cz++)
        {
            for (int cx = x0; cx <= x1; cx++)
            {
                int cell = cz * _columns + cx;
                int i = _cellOffsets[cell], end = _cellOffsets[cell + 1];

                if (Vector256.IsHardwareAccelerated)
                {
                    var vxPlus = Vector256.Create(xPlus);
                    var vxMinus = Vector256.Create(xMinus);
                    var vzPlus = Vector256.Create(zPlus);
                    var vzMinus = Vector256.Create(zMinus);
                    for (; i + 8 <= end; i += 8)
                    {
                        float reachY = MathF.Max(best, bestEdge);
                        var vyHi = Vector256.Create(y + reachY);
                        var vyLo = Vector256.Create(y - reachY);
                        var pass = Vector256.GreaterThanOrEqual(vxPlus, Vector256.LoadUnsafe(ref rX0, (nuint)i))
                            & Vector256.LessThanOrEqual(vxMinus, Vector256.LoadUnsafe(ref rX1, (nuint)i))
                            & Vector256.GreaterThanOrEqual(vzPlus, Vector256.LoadUnsafe(ref rZ0, (nuint)i))
                            & Vector256.LessThanOrEqual(vzMinus, Vector256.LoadUnsafe(ref rZ1, (nuint)i))
                            & Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref rY0, (nuint)i), vyHi)
                            & Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref rY1, (nuint)i), vyLo);
                        for (uint mask = Vector256.ExtractMostSignificantBits(pass); mask != 0; mask &= mask - 1)
                        {
                            int idx = i + BitOperations.TrailingZeroCount(mask);
                            TestNearTriangle(idx, x, z, y, ref best, ref height, ref found, ref bestEdge, ref edgeHeight, ref foundEdge);
                        }
                    }
                }
                else if (Vector128.IsHardwareAccelerated)
                {
                    var vxPlus = Vector128.Create(xPlus);
                    var vxMinus = Vector128.Create(xMinus);
                    var vzPlus = Vector128.Create(zPlus);
                    var vzMinus = Vector128.Create(zMinus);
                    for (; i + 4 <= end; i += 4)
                    {
                        float reachY = MathF.Max(best, bestEdge);
                        var vyHi = Vector128.Create(y + reachY);
                        var vyLo = Vector128.Create(y - reachY);
                        var pass = Vector128.GreaterThanOrEqual(vxPlus, Vector128.LoadUnsafe(ref rX0, (nuint)i))
                            & Vector128.LessThanOrEqual(vxMinus, Vector128.LoadUnsafe(ref rX1, (nuint)i))
                            & Vector128.GreaterThanOrEqual(vzPlus, Vector128.LoadUnsafe(ref rZ0, (nuint)i))
                            & Vector128.LessThanOrEqual(vzMinus, Vector128.LoadUnsafe(ref rZ1, (nuint)i))
                            & Vector128.LessThanOrEqual(Vector128.LoadUnsafe(ref rY0, (nuint)i), vyHi)
                            & Vector128.GreaterThanOrEqual(Vector128.LoadUnsafe(ref rY1, (nuint)i), vyLo);
                        for (uint mask = Vector128.ExtractMostSignificantBits(pass); mask != 0; mask &= mask - 1)
                        {
                            int idx = i + BitOperations.TrailingZeroCount(mask);
                            TestNearTriangle(idx, x, z, y, ref best, ref height, ref found, ref bestEdge, ref edgeHeight, ref foundEdge);
                        }
                    }
                }

                for (; i < end; i++)
                {
                    // The vector lanes' tests, complemented: every triangle passes or fails the box alike on any CPU and at any index.
                    float reachY = MathF.Max(best, bestEdge);
                    if (xPlus < _cellX0[i] || xMinus > _cellX1[i] || zPlus < _cellZ0[i] || zMinus > _cellZ1[i]
                        || _cellY0[i] > y + reachY || _cellY1[i] < y - reachY)
                        continue;

                    TestNearTriangle(i, x, z, y, ref best, ref height, ref found, ref bestEdge, ref edgeHeight, ref foundEdge);
                }
            }
        }

        if (foundEdge && (!found || bestEdge < best)) (height, beside) = (edgeHeight, true);

        return found || foundEdge;
    }

    /// <summary>
    /// Evaluates triangle entry <paramref name="idx"/> in <see cref="_cellTris"/> for <see cref="TryNear(float, float, float, float, out float, out bool)"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void TestNearTriangle(int idx, float x, float z, float y, ref float best, ref float height, ref bool found,
        ref float bestEdge, ref float edgeHeight, ref bool foundEdge)
    {
        float reachY = MathF.Max(best, bestEdge);
        if (_cellY0[idx] - y > reachY || y - _cellY1[idx] > reachY) return;

        int t = _cellTris[idx];
        var a = Corners[t * 3];
        var b = Corners[t * 3 + 1];
        var c = Corners[t * 3 + 2];
        if (NavGeometry.Barycentric(x, z, a, b, c, out float l1, out float l2, out float l3) && l1 >= -1e-4f
            && l2 >= -1e-4f && l3 >= -1e-4f)
        {
            float h = l1 * a.Y + l2 * b.Y + l3 * c.Y;
            float d = MathF.Abs(h - y);
            if (d > best) return;

            best = d;
            height = h;
            found = true;
        }
        else if (EdgeHeight(a, b, c, x, z, out float reach) is { } e && MathF.Abs(e - y) + reach <= bestEdge)
        {
            bestEdge = MathF.Abs(e - y) + reach;
            edgeHeight = e;
            foundEdge = true;
        }
    }

    /// <summary>
    /// Whether a surface lies under (x, z) itself, not only beside it, at a height within <paramref name="range"/> of <paramref name="y"/>.
    /// </summary>
    internal bool Covers(float x, float z, float y, float range)
    {
        if (_cellTris.Length == 0) return false;

        int cell = Row(z) * _columns + Col(x);
        int i = _cellOffsets[cell], end = _cellOffsets[cell + 1];
        ref float rX0 = ref MemoryMarshal.GetArrayDataReference(_cellX0);
        ref float rX1 = ref MemoryMarshal.GetArrayDataReference(_cellX1);
        ref float rY0 = ref MemoryMarshal.GetArrayDataReference(_cellY0);
        ref float rY1 = ref MemoryMarshal.GetArrayDataReference(_cellY1);
        ref float rZ0 = ref MemoryMarshal.GetArrayDataReference(_cellZ0);
        ref float rZ1 = ref MemoryMarshal.GetArrayDataReference(_cellZ1);

        if (Vector256.IsHardwareAccelerated)
        {
            var vx = Vector256.Create(x);
            var vz = Vector256.Create(z);
            var vyHi = Vector256.Create(y + range);
            var vyLo = Vector256.Create(y - range);
            for (; i + 8 <= end; i += 8)
            {
                var pass = Vector256.GreaterThanOrEqual(vx, Vector256.LoadUnsafe(ref rX0, (nuint)i))
                    & Vector256.LessThanOrEqual(vx, Vector256.LoadUnsafe(ref rX1, (nuint)i))
                    & Vector256.GreaterThanOrEqual(vz, Vector256.LoadUnsafe(ref rZ0, (nuint)i))
                    & Vector256.LessThanOrEqual(vz, Vector256.LoadUnsafe(ref rZ1, (nuint)i))
                    & Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref rY0, (nuint)i), vyHi)
                    & Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref rY1, (nuint)i), vyLo);
                for (uint mask = Vector256.ExtractMostSignificantBits(pass); mask != 0; mask &= mask - 1)
                {
                    if (CoversTriangle(_cellTris[i + BitOperations.TrailingZeroCount(mask)], x, z, y, range)) return true;
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            var vx = Vector128.Create(x);
            var vz = Vector128.Create(z);
            var vyHi = Vector128.Create(y + range);
            var vyLo = Vector128.Create(y - range);
            for (; i + 4 <= end; i += 4)
            {
                var pass = Vector128.GreaterThanOrEqual(vx, Vector128.LoadUnsafe(ref rX0, (nuint)i))
                    & Vector128.LessThanOrEqual(vx, Vector128.LoadUnsafe(ref rX1, (nuint)i))
                    & Vector128.GreaterThanOrEqual(vz, Vector128.LoadUnsafe(ref rZ0, (nuint)i))
                    & Vector128.LessThanOrEqual(vz, Vector128.LoadUnsafe(ref rZ1, (nuint)i))
                    & Vector128.LessThanOrEqual(Vector128.LoadUnsafe(ref rY0, (nuint)i), vyHi)
                    & Vector128.GreaterThanOrEqual(Vector128.LoadUnsafe(ref rY1, (nuint)i), vyLo);
                for (uint mask = Vector128.ExtractMostSignificantBits(pass); mask != 0; mask &= mask - 1)
                {
                    if (CoversTriangle(_cellTris[i + BitOperations.TrailingZeroCount(mask)], x, z, y, range)) return true;
                }
            }
        }

        for (; i < end; i++)
        {
            if (x < _cellX0[i] || x > _cellX1[i] || z < _cellZ0[i] || z > _cellZ1[i] || _cellY0[i] > y + range || _cellY1[i] < y - range) continue;
            if (CoversTriangle(_cellTris[i], x, z, y, range)) return true;
        }

        return false;
    }

    /// <summary>
    /// Exact barycentric cover check for triangle <paramref name="t"/> in <see cref="Covers"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool CoversTriangle(int t, float x, float z, float y, float range)
    {
        var a = Corners[t * 3];
        var b = Corners[t * 3 + 1];
        var c = Corners[t * 3 + 2];
        if (!NavGeometry.Barycentric(x, z, a, b, c, out float l1, out float l2, out float l3)) return false;
        if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) return false;
        return MathF.Abs(l1 * a.Y + l2 * b.Y + l3 * c.Y - y) <= range;
    }

    /// <summary>
    /// The height of the triangle's edge point nearest to (x, z) seen from above, when it is within <see cref="EdgeReach"/>.
    /// </summary>
    static float? EdgeHeight(Vector3 a, Vector3 b, Vector3 c, float x, float z, out float reach)
    {
        float bestD = EdgeReach * EdgeReach;
        float? h = null;
        reach = EdgeReach;
        for (int k = 0; k < 3; k++)
        {
            var (p, q) = k switch { 0 => (a, b), 1 => (b, c), _ => (c, a) };
            float dx = q.X - p.X;
            float dz = q.Z - p.Z;
            float len2 = dx * dx + dz * dz;
            float t = len2 < 1e-9f ? 0 : Math.Clamp(((x - p.X) * dx + (z - p.Z) * dz) / len2, 0, 1);
            float ex = p.X + t * dx - x;
            float ez = p.Z + t * dz - z;
            float d = ex * ex + ez * ez;
            if (d > bestD) continue;

            bestD = d;
            reach = MathF.Sqrt(d);
            h = p.Y + t * (q.Y - p.Y);
        }

        return h;
    }

    /// <summary>
    /// The walkable non-terrain triangles of gathered geometry (buildings and foliage) whose box touches the zone box grown by
    /// <paramref name="margin"/>, without their parts inside a solid (<see cref="ZoneGeometry.Solids"/>, the builder's rule): a stair box's top face
    /// goes on inside the foundation it leans on, and a walker's height followed it down under the floor (docs/game/pathfinding.md, "Solids").
    /// </summary>
    internal static Vector3[] From(ZoneGeometry g, Vector2 zoneMin, Vector2 zoneMax, float margin = 8)
    {
        var list = new List<Vector3>();
        var pieces = new List<List<Vector3>>();
        var next = new List<List<Vector3>>();
        var v = g.Vertices;
        for (int t = g.BuildingFirstTriangle; t < g.TriangleCount; t++)
        {
            if (g.Areas[t] != NavArea.Ground) continue;

            int ia = g.Indices[t * 3] * 3;
            int ib = g.Indices[t * 3 + 1] * 3;
            int ic = g.Indices[t * 3 + 2] * 3;
            var a = new Vector3(v[ia], v[ia + 1], v[ia + 2]);
            var b = new Vector3(v[ib], v[ib + 1], v[ib + 2]);
            var c = new Vector3(v[ic], v[ic + 1], v[ic + 2]);
            if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < zoneMin.X - margin || MathF.Min(a.X, MathF.Min(b.X, c.X)) > zoneMax.X + margin
                || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < zoneMin.Y - margin || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > zoneMax.Y + margin)
                continue;

            pieces.Clear();
            pieces.Add([a, b, c]);
            float x0 = MathF.Min(a.X, MathF.Min(b.X, c.X));
            float x1 = MathF.Max(a.X, MathF.Max(b.X, c.X));
            float z0 = MathF.Min(a.Z, MathF.Min(b.Z, c.Z));
            float z1 = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            foreach (var solid in g.Solids)
            {
                if (x1 < solid.Min.X || x0 > solid.Max.X || z1 < solid.Min.Y || z0 > solid.Max.Y) continue;

                next.Clear();
                foreach (var piece in pieces)
                    Outside(piece, solid, next);

                (pieces, next) = (next, pieces);
                if (pieces.Count == 0) break;
            }

            foreach (var piece in pieces)
            {
                for (int k = 1; k + 1 < piece.Count; k++)
                {
                    list.Add(piece[0]);
                    list.Add(piece[k]);
                    list.Add(piece[k + 1]);
                }
            }
        }

        return [.. list];
    }

    /// <summary>
    /// Adds the parts of a convex polygon outside the solid to <paramref name="output"/> (convex pieces). Inside means as in the builder: below every
    /// face, by more than <see cref="NavSolidCarving.SolidTopInset"/> under the upward ones, so the solid's own top stays.
    /// </summary>
    static void Outside(List<Vector3> polygon, NavSolid solid, List<List<Vector3>> output)
    {
        // Wholly outside one face: kept whole (most polygons near a solid, its own top among them).
        foreach (var plane in solid.Planes)
        {
            var n = new Vector3(plane.X, plane.Y, plane.Z);
            float d = plane.W + (plane.Y > 0 ? NavSolidCarving.SolidTopInset : 0);
            bool all = true;
            foreach (var p in polygon)
            {
                if (Vector3.Dot(n, p) + d < 0)
                {
                    all = false;
                    break;
                }
            }

            if (all)
            {
                output.Add(polygon);
                return;
            }
        }

        var rest = polygon;
        foreach (var plane in solid.Planes)
        {
            var n = new Vector3(plane.X, plane.Y, plane.Z);
            float d = plane.W + (plane.Y > 0 ? NavSolidCarving.SolidTopInset : 0);
            List<Vector3> outside = [];
            List<Vector3> inside = [];
            for (int i = 0; i < rest.Count; i++)
            {
                var p = rest[i];
                var q = rest[(i + 1) % rest.Count];
                float dp = Vector3.Dot(n, p) + d;
                float dq = Vector3.Dot(n, q) + d;
                (dp >= 0 ? outside : inside).Add(p);
                if (dp >= 0 != dq >= 0)
                {
                    var cut = Vector3.Lerp(p, q, dp / (dp - dq));
                    outside.Add(cut);
                    inside.Add(cut);
                }
            }

            if (outside.Count >= 3) output.Add(outside);

            if (inside.Count < 3) return;

            rest = inside;
        }
    }
}
