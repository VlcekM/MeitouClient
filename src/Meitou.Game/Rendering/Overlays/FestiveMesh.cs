using System.Numerics;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Builds the seasonal props once, grouping triangles by paint so each colour needs only one draw per prop.
/// </summary>
sealed class FestiveMesh
{
    /// <summary>
    /// A range in the shared position and normal buffer.
    /// </summary>
    internal readonly record struct Surface(int First, int Count, Vector4 Paint);

    /// <summary>
    /// Flat shaded vertices by RGB.
    /// </summary>
    readonly Dictionary<int, List<float>> _groups = [];

    /// <summary>
    /// Bake one model into the marker buffer.
    /// </summary>
    internal Surface[] Bake(List<float> data, Action build)
    {
        build();
        var result = new List<Surface>();
        foreach (var (rgb, vertices) in _groups)
        {
            var colour = new Vector3(rgb >> 16, rgb >> 8 & 255, rgb & 255) / 255;
            result.Add(new(data.Count / 6, vertices.Count / 6, new Vector4(colour, 1)));
            data.AddRange(vertices);
        }

        _groups.Clear();
        return [.. result];
    }

    /// <summary>
    /// A faceted ellipsoid.
    /// </summary>
    internal void Ball(int paint, Vector3 at, float x, float y, float z, int sides = 12)
    {
        for (int i = 0; i < sides / 2; i++)
        {
            float a = MathF.Tau * i / sides - MathF.PI / 2;
            float b = a + MathF.Tau / sides;
            Ring(paint, at + Vector3.UnitY * (y * MathF.Sin(a)), at + Vector3.UnitY * (y * MathF.Sin(b)),
                new(x, z), MathF.Cos(a), MathF.Cos(b), sides);
        }
    }

    /// <summary>
    /// Horizontal rings joined to form a tapered or leaning section.
    /// </summary>
    internal void Ring(int paint, Vector3 bottom, Vector3 top, Vector2 size, float from, float to, int sides = 16)
    {
        Vector3 Radius(int i)
        {
            float angle = MathF.Tau * i / sides;
            return new(size.X * MathF.Cos(angle), 0, size.Y * MathF.Sin(angle));
        }

        for (int i = 0; i < sides; i++)
        {
            var a = Radius(i);
            var b = Radius(i + 1);
            Quad(paint, bottom + from * a, top + to * a, top + to * b, bottom + from * b);
        }
    }

    /// <summary>
    /// A solid rectangular block, optionally rotated around its centre.
    /// </summary>
    internal void Box(int paint, Vector3 centre, Vector3 size, float roll = 0, float pitch = 0)
    {
        var turn = Quaternion.CreateFromYawPitchRoll(0, pitch, roll);
        var x = Vector3.Transform(Vector3.UnitX * size.X / 2, turn);
        var y = Vector3.Transform(Vector3.UnitY * size.Y / 2, turn);
        var z = Vector3.Transform(Vector3.UnitZ * size.Z / 2, turn);
        Faces(x, y, z);
        Faces(y, z, x);
        Faces(z, x, y);

        void Faces(Vector3 a, Vector3 b, Vector3 n)
        {
            var p = centre + n;
            var q = centre - n;
            Quad(paint, p - a - b, p + a - b, p + a + b, p - a + b);
            Quad(paint, q - a - b, q - a + b, q + a + b, q + a - b);
        }
    }

    /// <summary>
    /// Split a quad along its diagonal.
    /// </summary>
    void Quad(int paint, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Triangle(paint, a, b, c);
        Triangle(paint, a, c, d);
    }

    /// <summary>
    /// Omit degenerate triangles at a pole.
    /// </summary>
    void Triangle(int paint, Vector3 a, Vector3 b, Vector3 c)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (n.LengthSquared() < 1e-10f) return;

        n = Vector3.Normalize(n);
        if (!_groups.TryGetValue(paint, out var vertices)) _groups[paint] = vertices = [];
        Vertex(a);
        Vertex(b);
        Vertex(c);

        void Vertex(Vector3 p) => vertices.AddRange([p.X, p.Y, p.Z, n.X, n.Y, n.Z]);
    }
}
