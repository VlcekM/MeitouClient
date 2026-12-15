using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// A radial edit in mesh space: centre, affected side (zero: all round), reach and signed strength (<see cref="OgreMeshBulge"/>).
/// </summary>
public readonly record struct MeshBulge(Vector3 Centre, Vector3 Forward, float Radius, float Push)
{
    /// <summary>
    /// The reach along the mesh's X, Y and Z axes as shares of <see cref="Radius"/>: (1, 1, 1) a ball, a longer axis an ellipsoid along it.
    /// </summary>
    public Vector3 Stretch { get; init; } = Vector3.One;
}

/// <summary>
/// A vertex at fractional reach t (its distance from the centre over the reach along its ray: the radius, scaled per axis by the stretch) along
/// ray d moves along d by Push * facing * (1 - t)², where facing is max(0, d·Forward), or 1 all round. Inward edits also multiply by 2t so no
/// vertex is drawn through the centre. In both cases the new distance increases with the old distance along every ray, keeping clothing
/// outside the body. Normals follow the deformation's inverse transpose. See docs/modding.md "Look bulges".
/// </summary>
public static class OgreMeshBulge
{
    /// <summary>
    /// Largest absolute strength as a share of the shortest reach. For both signs the radial derivative is at least 1 - 2 * MaxPushShare.
    /// </summary>
    public const float MaxPushShare = 0.45f;

    /// <summary>
    /// The step of the numeric derivative the normals are moved by, as a share of the shortest reach.
    /// </summary>
    const float DerivativeStep = 0.001f;

    /// <summary>
    /// A checked edit: the unit side (zero: all round), one over the reach per axis, the capped strength and the derivative's step.
    /// </summary>
    readonly record struct Edit(Vector3 Centre, Vector3 Forward, Vector3 InverseReach, float Push, float Step);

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
    /// The normal at <paramref name="p"/> after the move: <paramref name="n"/> by the inverse transpose of the move's derivative there.
    /// </summary>
    public static Vector3 MoveNormal(Vector3 p, Vector3 n, MeshBulge bulge) =>
        Prepared(bulge) is { } edit ? NormalAt(p, n, edit) : n;

    /// <summary>
    /// Where <paramref name="p"/> goes under a checked edit.
    /// </summary>
    static Vector3 Displace(Vector3 p, Edit edit)
    {
        var from = p - edit.Centre;
        float r = from.Length();
        float t = (from * edit.InverseReach).Length();
        if (!(r > 0 && t < 1)) return p;

        var d = from / r;
        float facing = edit.Forward == Vector3.Zero ? 1 : Vector3.Dot(d, edit.Forward);
        if (facing <= 0) return p;

        float fall = 1 - t;
        float shift = edit.Push * facing * fall * fall;
        if (shift < 0) shift *= 2 * t;

        return p + d * shift;
    }

    /// <summary>
    /// The normal at <paramref name="p"/> under a checked edit, by central differences of the move.
    /// </summary>
    static Vector3 NormalAt(Vector3 p, Vector3 n, Edit edit)
    {
        if (((p - edit.Centre) * edit.InverseReach).LengthSquared() >= 1) return n;

        float h = edit.Step;
        var dx = (Displace(p + Vector3.UnitX * h, edit) - Displace(p - Vector3.UnitX * h, edit)) / (2 * h);
        var dy = (Displace(p + Vector3.UnitY * h, edit) - Displace(p - Vector3.UnitY * h, edit)) / (2 * h);
        var dz = (Displace(p + Vector3.UnitZ * h, edit) - Displace(p - Vector3.UnitZ * h, edit)) / (2 * h);

        // Columns of the derivative are dx, dy, dz; a normal moves by its inverse transpose, the cofactor matrix up to scale.
        var moved = Vector3.Cross(dy, dz) * n.X + Vector3.Cross(dz, dx) * n.Y + Vector3.Cross(dx, dy) * n.Z;
        return moved.LengthSquared() > 1e-12f ? Vector3.Normalize(moved) : n;
    }

    /// <summary>
    /// <paramref name="b"/> checked once per mesh: finite, a positive radius and stretch, a nonzero push; its side made unit (zero stays all
    /// round) and its push capped either way at <see cref="MaxPushShare"/> of its shortest reach. Null when it can move nothing.
    /// </summary>
    static Edit? Prepared(MeshBulge b)
    {
        if (!float.IsFinite(b.Radius) || b.Radius <= 0 || !float.IsFinite(b.Push) || b.Push == 0) return null;
        if (!Finite(b.Centre) || !Finite(b.Forward) || !Finite(b.Stretch)) return null;
        if (!(b.Stretch.X > 0 && b.Stretch.Y > 0 && b.Stretch.Z > 0)) return null;

        float length = b.Forward.Length();
        var forward = length > 1e-6f ? b.Forward / length : Vector3.Zero;
        var reach = b.Radius * b.Stretch;
        float shortest = MathF.Min(reach.X, MathF.Min(reach.Y, reach.Z));
        float limit = MaxPushShare * shortest;
        return new Edit(b.Centre, forward, Vector3.One / reach, Math.Clamp(b.Push, -limit, limit), shortest * DerivativeStep);
    }

    /// <summary>
    /// Whether every component of <paramref name="v"/> is a finite number.
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Moves one vertex block's float positions and normals.
    /// </summary>
    static int Apply(OgreVertexData data, Edit edit)
    {
        if (data.Find(OgreVertexSemantic.Position) is not { Type: OgreVertexElementType.Float3 } position) return 0;
        if (!data.Buffers.TryGetValue(position.Source, out var positions)) return 0;

        var normal = data.Find(OgreVertexSemantic.Normal) is { Type: OgreVertexElementType.Float3 } n && data.Buffers.ContainsKey(n.Source) ? n : null;
        int moved = 0;
        for (int v = 0; v < data.VertexCount; v++)
        {
            var p = Read(positions, position, v);
            var q = Displace(p, edit);
            if (q == p) continue;

            if (normal is not null)
            {
                var normals = data.Buffers[normal.Source];
                Write(normals, normal, v, NormalAt(p, Read(normals, normal, v), edit));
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
