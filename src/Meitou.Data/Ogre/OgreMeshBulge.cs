using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// A radial edit in mesh space: centre, affected side (exactly zero: all round), reach and signed strength (<see cref="OgreMeshBulge"/>).
/// </summary>
public readonly record struct MeshBulge(Vector3 Centre, Vector3 Forward, float Radius, float Push)
{
    /// <summary>
    /// The reach along the axes of <see cref="Axes"/> as shares of <see cref="Radius"/>: (1, 1, 1) a ball, a longer axis an ellipsoid along it.
    /// </summary>
    public Vector3 Stretch { get; init; } = Vector3.One;

    /// <summary>
    /// The turn from the mesh's axes to the axes <see cref="Stretch"/> scales along (identity: the mesh's own).
    /// </summary>
    public Quaternion Axes { get; init; } = Quaternion.Identity;
}

/// <summary>
/// A vertex at fractional reach t (its distance from the centre over the reach along its ray: the radius, scaled by the stretch along the bulge's
/// axes) along ray d moves along d by Push * facing * (1 - t)², where facing is max(0, d·Forward), or 1 all round. Inward edits also multiply by
/// 2t so no vertex is drawn through the centre. In both cases the new distance increases with the old distance along every ray, so a point
/// outside another along a ray stays outside it. Normals follow the deformation's inverse transpose. See docs/modding.md "Look bulges".
/// </summary>
public static class OgreMeshBulge
{
    /// <summary>
    /// Largest absolute strength as a share of the shortest reach. For both signs the radial derivative is at least 1 - 2 * MaxPushShare.
    /// </summary>
    public const float MaxPushShare = 0.45f;

    /// <summary>
    /// The shortest side vector taken as a side; a shorter nonzero one is refused rather than read as all round.
    /// </summary>
    public const float MinSide = 1e-6f;

    /// <summary>
    /// The step of the numeric derivative the normals are moved by, as a share of the shortest reach.
    /// </summary>
    const float DerivativeStep = 0.001f;

    /// <summary>
    /// A checked, pre-unpacked bulge ready for repeated evaluation: unit forward (zero: all round), inverse rotation into the stretch's axes,
    /// reciprocal reach per axis, push clamped to <see cref="MaxPushShare"/> of the shortest reach, and the numeric derivative step.
    /// </summary>
    public readonly record struct PreparedBulge(
        Vector3 Centre,
        Vector3 Forward,
        Quaternion IntoAxes,
        Vector3 InverseReach,
        float Push,
        float Step)
    {
        /// <summary>
        /// Whether this bulge affects only the hemisphere facing <see cref="Forward"/> (false: all round).
        /// </summary>
        public bool Directional => Forward != Vector3.Zero;

        /// <summary>
        /// Largest outward radial shift this bulge can add (0 for inward pulls).
        /// </summary>
        public float OutwardGrow => Push > 0f ? Push : 0f;

        /// <summary>
        /// Where <paramref name="p"/> goes under this checked bulge.
        /// </summary>
        public Vector3 Displace(Vector3 p)
        {
            var from = p - Centre;
            float r = from.Length();
            float t = Reach(from);
            if (!(r > 0 && t < 1)) return p;

            var d = from / r;
            float facing = Forward == Vector3.Zero ? 1 : Vector3.Dot(d, Forward);
            if (facing <= 0) return p;

            float fall = 1 - t;
            float shift = Push * facing * fall * fall;
            if (shift < 0) shift *= 2 * t;

            return p + d * shift;
        }

        /// <summary>
        /// The share of the reach <paramref name="from"/> (from <see cref="Centre"/>) is at: 1 on the ellipsoid's surface.
        /// </summary>
        internal float Reach(Vector3 from) => (Vector3.Transform(from, IntoAxes) * InverseReach).Length();
    }

    /// <summary>
    /// Applies <paramref name="bulge"/> to every vertex block of <paramref name="mesh"/> in place: positions, and normals where the block has
    /// float normals. Returns how many vertices moved.
    /// </summary>
    public static int Apply(OgreMesh mesh, MeshBulge bulge)
    {
        if (Prepare(bulge) is not { } edit) return 0;

        int moved = 0;
        if (mesh.SharedVertexData is { } shared) moved += Apply(shared, edit);
        foreach (var sub in mesh.SubMeshes)
            if (!sub.UseSharedVertices && sub.VertexData is { } own) moved += Apply(own, edit);

        return moved;
    }

    /// <summary>
    /// Whether <paramref name="bulge"/> can move anything: valid (<see cref="Problem"/>) with a nonzero push.
    /// </summary>
    public static bool Moves(MeshBulge bulge) => Prepare(bulge) is not null;

    /// <summary>
    /// Where <paramref name="p"/> goes under <paramref name="bulge"/>.
    /// </summary>
    public static Vector3 Move(Vector3 p, MeshBulge bulge) => Prepare(bulge) is { } edit ? edit.Displace(p) : p;

    /// <summary>
    /// The normal at <paramref name="p"/> after the move: <paramref name="n"/> by the inverse transpose of the move's derivative there.
    /// </summary>
    public static Vector3 MoveNormal(Vector3 p, Vector3 n, MeshBulge bulge) =>
        Prepare(bulge) is { } edit ? NormalAt(p, n, edit) : n;

    /// <summary>
    /// Why a bulge with these values can move nothing however it is pushed, null when it is valid: the radius, push, side, stretch and axes must
    /// be finite, the radius and every stretch positive, the side exactly zero (all round) or at least <see cref="MinSide"/> long, the axes a
    /// turn. The one check for look bulges (<c>LookBulge</c>) and mesh bulges alike.
    /// </summary>
    public static string? Problem(float radius, float push, Vector3 side, Vector3 stretch, Quaternion axes)
    {
        if (!float.IsFinite(radius) || radius <= 0) return "its radius is not a positive number";
        if (!float.IsFinite(push)) return "its push is not a number";
        if (!Finite(side) || (side != Vector3.Zero && side.Length() < MinSide)) return "its direction is neither zero nor a direction";
        if (!Finite(stretch) || !(stretch.X > 0 && stretch.Y > 0 && stretch.Z > 0)) return "its stretch is not positive on every axis";
        if (!Finite(axes) || MathF.Abs(axes.Length() - 1) > 1e-3f) return "its axes are not a turn";
        return null;
    }

    /// <summary>
    /// The normal at <paramref name="p"/> under a checked edit, by central differences of the move.
    /// </summary>
    static Vector3 NormalAt(Vector3 p, Vector3 n, PreparedBulge edit)
    {
        if (edit.Reach(p - edit.Centre) >= 1) return n;

        float h = edit.Step;
        var dx = (edit.Displace(p + Vector3.UnitX * h) - edit.Displace(p - Vector3.UnitX * h)) / (2 * h);
        var dy = (edit.Displace(p + Vector3.UnitY * h) - edit.Displace(p - Vector3.UnitY * h)) / (2 * h);
        var dz = (edit.Displace(p + Vector3.UnitZ * h) - edit.Displace(p - Vector3.UnitZ * h)) / (2 * h);

        // Columns of the derivative are dx, dy, dz; a normal moves by its inverse transpose, the cofactor matrix up to scale.
        var moved = Vector3.Cross(dy, dz) * n.X + Vector3.Cross(dz, dx) * n.Y + Vector3.Cross(dx, dy) * n.Z;
        return moved.LengthSquared() > 1e-12f ? Vector3.Normalize(moved) : n;
    }

    /// <summary>
    /// <paramref name="b"/> checked once (<see cref="Problem"/>, a finite centre, a nonzero push): its side made unit (exactly zero stays all
    /// round) and its push capped either way at <see cref="MaxPushShare"/> of its shortest reach. Null when it can move nothing.
    /// </summary>
    public static PreparedBulge? Prepare(MeshBulge b)
    {
        if (b.Push == 0 || !Finite(b.Centre) || Problem(b.Radius, b.Push, b.Forward, b.Stretch, b.Axes) is not null) return null;

        var forward = b.Forward == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(b.Forward);
        var reach = b.Radius * b.Stretch;
        float shortest = MathF.Min(reach.X, MathF.Min(reach.Y, reach.Z));
        float limit = MaxPushShare * shortest;
        var into = Quaternion.Inverse(Quaternion.Normalize(b.Axes));
        return new PreparedBulge(b.Centre, forward, into, Vector3.One / reach, Math.Clamp(b.Push, -limit, limit), shortest * DerivativeStep);
    }

    /// <summary>
    /// Whether every component of <paramref name="v"/> is a finite number.
    /// </summary>
    internal static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Whether every component of <paramref name="q"/> is a finite number.
    /// </summary>
    internal static bool Finite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    /// <summary>
    /// Moves one vertex block's float positions and normals.
    /// </summary>
    static int Apply(OgreVertexData data, PreparedBulge edit)
    {
        if (data.Find(OgreVertexSemantic.Position) is not { Type: OgreVertexElementType.Float3 } position) return 0;
        if (!data.Buffers.TryGetValue(position.Source, out var positions)) return 0;

        var normal = data.Find(OgreVertexSemantic.Normal) is { Type: OgreVertexElementType.Float3 } n && data.Buffers.ContainsKey(n.Source)
            ? n
            : null;
        int moved = 0;
        for (int v = 0; v < data.VertexCount; v++)
        {
            var p = Read(positions, position, v);
            var q = edit.Displace(p);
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
