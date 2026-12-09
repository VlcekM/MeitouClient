using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// A bulge in a mesh's own space: centre, the way it pushes, reach and the push at the centre's front (<see cref="OgreMeshBulge"/>).
/// </summary>
public readonly record struct MeshBulge(Vector3 Centre, Vector3 Forward, float Radius, float Push);

/// <summary>
/// Pushes a mesh's vertices out from a centre (Meitou's look bulges, docs/modding.md "Look bulges"). A vertex at distance r from the centre in
/// direction d moves out along d by <c>Push * max(0, d·Forward) * (1 - r/Radius)²</c>. The move depends on the direction only through the
/// factor, and along any ray from the centre the new distance grows with the old one (the push is held below <see cref="MaxPushShare"/> of the
/// radius), so two surfaces one inside the other (a body and its shirt) stay in that order: a bulge adds no clipping. Normals follow the
/// deformation's inverse transpose.
/// </summary>
public static class OgreMeshBulge
{
    /// <summary>
    /// The largest push as a share of the radius: below a half, the new distance along a ray keeps growing with the old.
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
        if (!Valid(bulge)) return 0;

        int moved = 0;
        if (mesh.SharedVertexData is { } shared) moved += Apply(shared, bulge);
        foreach (var sub in mesh.SubMeshes)
            if (!sub.UseSharedVertices && sub.VertexData is { } own) moved += Apply(own, bulge);

        return moved;
    }

    /// <summary>
    /// Where <paramref name="p"/> goes under <paramref name="bulge"/>.
    /// </summary>
    public static Vector3 Move(Vector3 p, MeshBulge bulge)
    {
        var from = p - bulge.Centre;
        float r = from.Length();
        if (r >= bulge.Radius || r < 1e-6f) return p;

        var d = from / r;
        float facing = Vector3.Dot(d, Vector3.Normalize(bulge.Forward));
        if (facing <= 0) return p;

        float fall = 1 - r / bulge.Radius;
        float push = Math.Min(bulge.Push, MaxPushShare * bulge.Radius);
        return p + d * (push * facing * fall * fall);
    }

    /// <summary>
    /// The normal at <paramref name="p"/> after the move: <paramref name="n"/> by the inverse transpose of the move's derivative there.
    /// </summary>
    public static Vector3 MoveNormal(Vector3 p, Vector3 n, MeshBulge bulge)
    {
        if (Vector3.DistanceSquared(p, bulge.Centre) >= bulge.Radius * bulge.Radius) return n;

        float h = bulge.Radius * DerivativeStep;
        var dx = (Move(p + Vector3.UnitX * h, bulge) - Move(p - Vector3.UnitX * h, bulge)) / (2 * h);
        var dy = (Move(p + Vector3.UnitY * h, bulge) - Move(p - Vector3.UnitY * h, bulge)) / (2 * h);
        var dz = (Move(p + Vector3.UnitZ * h, bulge) - Move(p - Vector3.UnitZ * h, bulge)) / (2 * h);

        // Columns of the derivative are dx, dy, dz; a normal moves by its inverse transpose, the cofactor matrix up to scale.
        var moved = Vector3.Cross(dy, dz) * n.X + Vector3.Cross(dz, dx) * n.Y + Vector3.Cross(dx, dy) * n.Z;
        return moved.LengthSquared() > 1e-12f ? Vector3.Normalize(moved) : n;
    }

    /// <summary>
    /// Whether a bulge can move anything: finite, a positive radius and push, a direction.
    /// </summary>
    static bool Valid(MeshBulge b) =>
        float.IsFinite(b.Radius) && float.IsFinite(b.Push) && b.Radius > 0 && b.Push > 0 && b.Forward.LengthSquared() > 1e-12f
        && float.IsFinite(b.Centre.X) && float.IsFinite(b.Centre.Y) && float.IsFinite(b.Centre.Z);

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
            var q = Move(p, bulge);
            if (q == p) continue;

            if (normal is not null)
            {
                var normals = data.Buffers[normal.Source];
                Write(normals, normal, v, MoveNormal(p, Read(normals, normal, v), bulge));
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
