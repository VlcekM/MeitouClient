using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// A radial edit in mesh space: centre, affected side, reach and signed strength (<see cref="OgreMeshBulge"/>).
/// </summary>
public readonly record struct MeshBulge(Vector3 Centre, Vector3 Forward, float Radius, float Push);

/// <summary>
/// A vertex at fractional radius t along ray d moves along d by Push * max(0, d·Forward) * (1 - t)². Inward edits also multiply by 2t
/// so the centre stays fixed. In both cases the new distance increases with the old distance along every ray, keeping clothing outside the
/// body. Normals follow the deformation's inverse transpose. See docs/modding.md "Look bulges".
/// </summary>
public static class OgreMeshBulge
{
    /// <summary>
    /// Largest absolute strength as a share of radius. For both signs the radial derivative is at least 1 - 2 * MaxPushShare.
    /// </summary>
    public const float MaxPushShare = 0.45f;

    /// <summary>
    /// The step of the numeric derivative the normals are moved by, as a share of the radius.
    /// </summary>
    const float DerivativeStep = 0.001f;

    /// <summary>
    /// Applies <paramref name="bulge"/> to every vertex block of <paramref name="mesh"/> in place: positions, and normals where the block has
    /// float normals. Returns how many vertices moved.
    /// </summary>
    public static int Apply(OgreMesh mesh, MeshBulge bulge)
    {
        if (Prepared(bulge) is not { } edit) return 0;

        int moved = 0;
        if (mesh.SharedVertexData is { } shared) moved += Apply(shared, edit);
        foreach (var sub in mesh.SubMeshes)
            if (!sub.UseSharedVertices && sub.VertexData is { } own) moved += Apply(own, edit);

        return moved;
    }

    /// <summary>
    /// Where <paramref name="p"/> goes under <paramref name="bulge"/>.
    /// </summary>
    public static Vector3 Move(Vector3 p, MeshBulge bulge) => Prepared(bulge) is { } edit ? Displace(p, edit) : p;

    /// <summary>
    /// Applies a validated edit with a unit axis and capped strength.
    /// </summary>
    static Vector3 Displace(Vector3 p, MeshBulge bulge)
    {
        var from = p - bulge.Centre;
        float r = from.Length();
        if (!(r > 0 && r < bulge.Radius)) return p;

        var d = from / r;
        float facing = Vector3.Dot(d, bulge.Forward);
        if (facing <= 0) return p;

        float t = r / bulge.Radius;
        float fall = 1 - t;
        float shift = bulge.Push * facing * fall * fall;
        if (shift < 0) shift *= 2 * t;

        return p + d * shift;
    }

    /// <summary>
    /// The normal at <paramref name="p"/> after the move: <paramref name="n"/> by the inverse transpose of the move's derivative there.
    /// </summary>
    public static Vector3 MoveNormal(Vector3 p, Vector3 n, MeshBulge bulge) =>
        Prepared(bulge) is { } edit ? NormalAt(p, n, edit) : n;

    /// <summary>
    /// Transforms a normal using the same prepared deformation as its vertex.
    /// </summary>
    static Vector3 NormalAt(Vector3 p, Vector3 n, MeshBulge bulge)
    {
        if (Vector3.DistanceSquared(p, bulge.Centre) >= bulge.Radius * bulge.Radius) return n;

        float h = bulge.Radius * DerivativeStep;
        var dx = (Displace(p + Vector3.UnitX * h, bulge) - Displace(p - Vector3.UnitX * h, bulge)) / (2 * h);
        var dy = (Displace(p + Vector3.UnitY * h, bulge) - Displace(p - Vector3.UnitY * h, bulge)) / (2 * h);
        var dz = (Displace(p + Vector3.UnitZ * h, bulge) - Displace(p - Vector3.UnitZ * h, bulge)) / (2 * h);

        // Columns of the derivative are dx, dy, dz; a normal moves by its inverse transpose, the cofactor matrix up to scale.
        var moved = Vector3.Cross(dy, dz) * n.X + Vector3.Cross(dz, dx) * n.Y + Vector3.Cross(dx, dy) * n.Z;
        return moved.LengthSquared() > 1e-12f ? Vector3.Normalize(moved) : n;
    }

    /// <summary>
    /// Checks an edit once per mesh, normalizes its axis and caps its strength in either direction.
    /// </summary>
    static MeshBulge? Prepared(MeshBulge b)
    {
        if (!float.IsFinite(b.Radius) || b.Radius <= 0 || !float.IsFinite(b.Push) || b.Push == 0) return null;
        if (!float.IsFinite(b.Centre.X) || !float.IsFinite(b.Centre.Y) || !float.IsFinite(b.Centre.Z)) return null;

        float length = b.Forward.Length();
        if (!float.IsFinite(length) || length <= 1e-6f) return null;

        float limit = MaxPushShare * b.Radius;
        return b with { Forward = b.Forward / length, Push = Math.Clamp(b.Push, -limit, limit) };
    }

    /// <summary>
    /// Moves one vertex block's float positions and normals.
    /// </summary>
    static int Apply(OgreVertexData data, MeshBulge bulge)
    {
        if (data.Find(OgreVertexSemantic.Position) is not { Type: OgreVertexElementType.Float3 } position) return 0;
        if (!data.Buffers.TryGetValue(position.Source, out var positions)) return 0;

        var normal = data.Find(OgreVertexSemantic.Normal) is { Type: OgreVertexElementType.Float3 } n && data.Buffers.ContainsKey(n.Source) ? n : null;
        int moved = 0;
        for (int v = 0; v < data.VertexCount; v++)
        {
            var p = Read(positions, position, v);
            var q = Displace(p, bulge);
            if (q == p) continue;

            if (normal is not null)
            {
                var normals = data.Buffers[normal.Source];
                Write(normals, normal, v, NormalAt(p, Read(normals, normal, v), bulge));
            }

            Write(positions, position, v, q);
            moved++;
        }

        return moved;
    }

    /// <summary>
    /// Vertex <paramref name="v"/>'s value of a float-3 element.
    /// </summary>
    static Vector3 Read(OgreVertexBuffer buffer, OgreVertexElement element, int v)
    {
        var span = buffer.Data.AsSpan(v * buffer.VertexSize + element.Offset, 12);
        return new Vector3(BitConverter.ToSingle(span), BitConverter.ToSingle(span[4..]), BitConverter.ToSingle(span[8..]));
    }

    /// <summary>
    /// Sets vertex <paramref name="v"/>'s value of a float-3 element.
    /// </summary>
    static void Write(OgreVertexBuffer buffer, OgreVertexElement element, int v, Vector3 value)
    {
        var span = buffer.Data.AsSpan(v * buffer.VertexSize + element.Offset, 12);
        BitConverter.TryWriteBytes(span, value.X);
        BitConverter.TryWriteBytes(span[4..], value.Y);
        BitConverter.TryWriteBytes(span[8..], value.Z);
    }
}
