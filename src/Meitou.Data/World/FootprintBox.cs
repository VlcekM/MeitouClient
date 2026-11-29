using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// One of a placement ghost's footprint boxes (docs/game/buildings-production.md "Placement", "Too close to another building"): the mesh bounds of a
/// BUILDING_PART with <c>affects footprint</c>, turned and moved with the part. Tells whether it meets another box, a triangle or a convex solid by the
/// separating axis test.
/// </summary>
/// <param name="Centre">The box's centre in the world.</param>
/// <param name="Axes">The box's three unit axes in the world (the part's turn and the ghost's).</param>
/// <param name="Half">The box's half extents along <paramref name="Axes"/>.</param>
public readonly record struct FootprintBox(Vector3 Centre, (Vector3 X, Vector3 Y, Vector3 Z) Axes, Vector3 Half)
{
    #region Making

    /// <summary>
    /// The box of a part's mesh bounds (<paramref name="min"/>, <paramref name="max"/>, in the mesh's own space) placed by <paramref name="place"/>
    /// (mesh space to world, row vectors; its scale is uniform).
    /// </summary>
    public static FootprintBox Of(Vector3 min, Vector3 max, Matrix4x4 place)
    {
        var half = (max - min) / 2;
        var x = Vector3.TransformNormal(Vector3.UnitX, place);
        var y = Vector3.TransformNormal(Vector3.UnitY, place);
        var z = Vector3.TransformNormal(Vector3.UnitZ, place);
        var scaled = new Vector3(half.X * x.Length(), half.Y * y.Length(), half.Z * z.Length());

        return new FootprintBox(Vector3.Transform((min + max) / 2, place), (Unit(x), Unit(y), Unit(z)), scaled);
    }

    /// <summary>
    /// This box seen from a frame at <paramref name="position"/> turned by <paramref name="rotation"/>: its centre and axes in that frame's space.
    /// </summary>
    public FootprintBox Into(Vector3 position, Quaternion rotation)
    {
        var back = Quaternion.Conjugate(rotation);

        return new FootprintBox(Vector3.Transform(Centre - position, back),
            (Vector3.Transform(Axes.X, back), Vector3.Transform(Axes.Y, back), Vector3.Transform(Axes.Z, back)), Half);
    }

    /// <summary>
    /// <paramref name="v"/> at unit length; the X axis when it has none.
    /// </summary>
    static Vector3 Unit(Vector3 v) => v.LengthSquared() < 1e-12f ? Vector3.UnitX : Vector3.Normalize(v);

    #endregion

    #region Overlap

    /// <summary>
    /// Whether this box and <paramref name="other"/> share any point: no face axis of either, nor any cross of their axes, separates them.
    /// </summary>
    public bool Meets(FootprintBox other)
    {
        Span<Vector3> own = [Axes.X, Axes.Y, Axes.Z];
        Span<Vector3> theirs = [other.Axes.X, other.Axes.Y, other.Axes.Z];
        var gap = other.Centre - Centre;

        foreach (var axis in own)
            if (Separates(axis, gap, other)) return false;
        foreach (var axis in theirs)
            if (Separates(axis, gap, other)) return false;
        foreach (var a in own)
        {
            foreach (var b in theirs)
                if (Separates(Vector3.Cross(a, b), gap, other)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the triangle (<paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>) shares any point with this box.
    /// </summary>
    public bool Meets(Vector3 a, Vector3 b, Vector3 c)
    {
        // In the box's own space the box is centred on the origin with its faces on the axes.
        var p = Local(a);
        var q = Local(b);
        var r = Local(c);
        if (OutsideFaces(p, q, r)) return false;

        Span<Vector3> edges = [q - p, r - q, p - r];
        if (Separates(Vector3.Cross(edges[0], edges[1]), p, q, r)) return false;
        Span<Vector3> faces = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        foreach (var face in faces)
        {
            foreach (var edge in edges)
                if (Separates(Vector3.Cross(face, edge), p, q, r)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether this box's centre lies inside the closed convex solid whose surface is <paramref name="triangles"/> (three corners each) from
    /// <paramref name="start"/>, <paramref name="count"/> corners long: on the inner side of every face's plane. A box that only touches the solid's
    /// surface meets one of its triangles instead.
    /// </summary>
    public bool Inside(ReadOnlySpan<Vector3> triangles, int start, int count)
    {
        if (count < 12) return false;

        var middle = Vector3.Zero;
        for (int i = start; i < start + count; i++) middle += triangles[i];
        middle /= count;

        for (int i = start; i + 2 < start + count; i += 3)
        {
            var a = triangles[i];
            var normal = Vector3.Cross(triangles[i + 1] - a, triangles[i + 2] - a);
            // Whichever way the face is wound, the solid's middle is on its inner side.
            float side = Vector3.Dot(middle - a, normal);
            if (side * Vector3.Dot(Centre - a, normal) < 0) return false;
        }

        return true;
    }

    /// <summary>
    /// <paramref name="world"/> in the box's own space (its centre at the origin, its axes the unit axes).
    /// </summary>
    Vector3 Local(Vector3 world)
    {
        var d = world - Centre;

        return new Vector3(Vector3.Dot(d, Axes.X), Vector3.Dot(d, Axes.Y), Vector3.Dot(d, Axes.Z));
    }

    /// <summary>
    /// Whether the triangle (box space) lies wholly past one of the box's faces.
    /// </summary>
    bool OutsideFaces(Vector3 p, Vector3 q, Vector3 r) =>
        MathF.Min(p.X, MathF.Min(q.X, r.X)) > Half.X || MathF.Max(p.X, MathF.Max(q.X, r.X)) < -Half.X
        || MathF.Min(p.Y, MathF.Min(q.Y, r.Y)) > Half.Y || MathF.Max(p.Y, MathF.Max(q.Y, r.Y)) < -Half.Y
        || MathF.Min(p.Z, MathF.Min(q.Z, r.Z)) > Half.Z || MathF.Max(p.Z, MathF.Max(q.Z, r.Z)) < -Half.Z;

    /// <summary>
    /// Whether <paramref name="axis"/> (box space) separates the box from the triangle (<paramref name="p"/>, <paramref name="q"/>,
    /// <paramref name="r"/>); never for a degenerate axis.
    /// </summary>
    bool Separates(Vector3 axis, Vector3 p, Vector3 q, Vector3 r)
    {
        if (axis.LengthSquared() < 1e-12f) return false;

        float radius = Half.X * MathF.Abs(axis.X) + Half.Y * MathF.Abs(axis.Y) + Half.Z * MathF.Abs(axis.Z);
        float a = Vector3.Dot(p, axis);
        float b = Vector3.Dot(q, axis);
        float c = Vector3.Dot(r, axis);

        return MathF.Min(a, MathF.Min(b, c)) > radius || MathF.Max(a, MathF.Max(b, c)) < -radius;
    }

    /// <summary>
    /// Whether <paramref name="axis"/> (world) separates this box from <paramref name="other"/>, whose centre is <paramref name="gap"/> from this
    /// one's; never for a degenerate axis.
    /// </summary>
    bool Separates(Vector3 axis, Vector3 gap, FootprintBox other)
    {
        if (axis.LengthSquared() < 1e-12f) return false;

        return MathF.Abs(Vector3.Dot(gap, axis)) > Radius(axis) + other.Radius(axis);
    }

    /// <summary>
    /// How far the box reaches from its centre along <paramref name="axis"/> (world).
    /// </summary>
    float Radius(Vector3 axis) =>
        Half.X * MathF.Abs(Vector3.Dot(Axes.X, axis)) + Half.Y * MathF.Abs(Vector3.Dot(Axes.Y, axis)) + Half.Z * MathF.Abs(Vector3.Dot(Axes.Z, axis));

    #endregion
}
