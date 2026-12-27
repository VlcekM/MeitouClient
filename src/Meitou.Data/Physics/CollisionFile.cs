using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace Meitou.Data.Physics;

/// <summary>
/// A rigid transform <c>R · p + T</c> with the 3 × 3 rotation stored by rows, as the NxuStream files write it (docs/formats/collision.md, "File
/// format").
/// </summary>
public readonly record struct Pose(Vector3 Row0, Vector3 Row1, Vector3 Row2, Vector3 Translation)
{
    /// <summary>
    /// The pose that changes nothing.
    /// </summary>
    public static readonly Pose Identity = new(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Zero);

    /// <summary>
    /// The point <paramref name="p"/> moved by the pose: <c>R · p + T</c>.
    /// </summary>
    public Vector3 Apply(Vector3 p) =>
        new(Vector3.Dot(Row0, p) + Translation.X, Vector3.Dot(Row1, p) + Translation.Y, Vector3.Dot(Row2, p) + Translation.Z);

    /// <summary>
    /// Rotation only (a direction).
    /// </summary>
    public Vector3 Rotate(Vector3 d) => new(Vector3.Dot(Row0, d), Vector3.Dot(Row1, d), Vector3.Dot(Row2, d));

    /// <summary>
    /// The pose that applies <paramref name="inner"/> first, then this one: <c>this(inner(p))</c>.
    /// </summary>
    public Pose Compose(Pose inner)
    {
        // Columns of inner's rotation, each rotated by this.
        var c0 = Rotate(new Vector3(inner.Row0.X, inner.Row1.X, inner.Row2.X));
        var c1 = Rotate(new Vector3(inner.Row0.Y, inner.Row1.Y, inner.Row2.Y));
        var c2 = Rotate(new Vector3(inner.Row0.Z, inner.Row1.Z, inner.Row2.Z));
        return new Pose(new Vector3(c0.X, c1.X, c2.X), new Vector3(c0.Y, c1.Y, c2.Y), new Vector3(c0.Z, c1.Z, c2.Z), Apply(inner.Translation));
    }

    /// <summary>
    /// Reads the 12 numbers of a <c>globalPose</c> / <c>localPose</c> element: three rotation rows, then the translation.
    /// </summary>
    public static Pose Parse(string text)
    {
        Span<float> v = stackalloc float[12];
        int n = 0;
        foreach (var part in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (n == 12) throw new InvalidDataException($"Pose has more than 12 numbers: '{text}'");
            v[n++] = float.Parse(part, CultureInfo.InvariantCulture);
        }

        if (n != 12) throw new InvalidDataException($"Pose needs 12 numbers, got {n}: '{text}'");
        return new Pose(new(v[0], v[1], v[2]), new(v[3], v[4], v[5]), new(v[6], v[7], v[8]), new(v[9], v[10], v[11]));
    }
}

/// <summary>
/// PhysX 2.8 shape types as the game's triangulation knows them (docs/formats/collision.md).
/// </summary>
public enum CollisionShapeKind
{
    /// <summary>
    /// An infinite plane (<c>NxPlaneShapeDesc</c>).
    /// </summary>
    Plane,

    /// <summary>
    /// A sphere of <see cref="CollisionShape.Radius"/> (<c>NxSphereShapeDesc</c>).
    /// </summary>
    Sphere,

    /// <summary>
    /// A box of <see cref="CollisionShape.HalfExtents"/> (<c>NxBoxShapeDesc</c>).
    /// </summary>
    Box,

    /// <summary>
    /// A capsule of <see cref="CollisionShape.Radius"/> and <see cref="CollisionShape.Height"/> (<c>NxCapsuleShapeDesc</c>).
    /// </summary>
    Capsule,

    /// <summary>
    /// A convex hull of <see cref="CollisionShape.Mesh"/>'s vertices (<c>NxConvexShapeDesc</c>).
    /// </summary>
    Convex,

    /// <summary>
    /// A triangle mesh, <see cref="CollisionShape.Mesh"/> (<c>NxTriangleMeshShapeDesc</c>).
    /// </summary>
    TriangleMesh
}

/// <summary>
/// A decoded cooked mesh: convex hull vertices (no indices) or triangle mesh vertices and indices.
/// </summary>
public sealed class CookedMesh(Vector3[] vertices, int[] indices)
{
    /// <summary>
    /// The mesh's vertices in the shape's local space.
    /// </summary>
    public Vector3[] Vertices { get; } = vertices;

    /// <summary>
    /// Three indices per triangle; empty for a convex mesh (its hull is built from the vertices).
    /// </summary>
    public int[] Indices { get; } = indices;
}

/// <summary>
/// One shape of an NxuStream file. <see cref="Pose"/> is <c>globalPose × localPose</c>, in the exporter's space (Z up).
/// </summary>
public sealed class CollisionShape
{
    /// <summary>
    /// The PhysX shape type.
    /// </summary>
    public required CollisionShapeKind Kind { get; init; }
    /// <summary>
    /// The shape's pose in the file's space: its actor's global pose applied after the shape's local pose.
    /// </summary>
    public required Pose Pose { get; init; }
    /// <summary>
    /// Box: half the size along each local axis (the <c>dimensions</c> attribute); zero for other kinds.
    /// </summary>
    public Vector3 HalfExtents { get; init; }
    /// <summary>
    /// Sphere and capsule: the radius (the <c>radius</c> attribute); 0 when absent.
    /// </summary>
    public float Radius { get; init; }

    /// <summary>
    /// Capsule: distance between the two sphere centres, along the local Y axis.
    /// </summary>
    public float Height { get; init; }
    /// <summary>
    /// Convex and triangle-mesh shapes: the decoded mesh their <c>meshData</c> names; null for the other kinds.
    /// </summary>
    public CookedMesh? Mesh { get; init; }
    /// <summary>
    /// The shape's <c>name</c> attribute in its <c>NxShapeDesc</c>; empty when it has none.
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// The file's own PhysX group of the shape (the game assigns its own per placed object).
    /// </summary>
    public int Group { get; init; }
    /// <summary>
    /// Whether the shape's actor has <c>hasBody="true"</c> (a dynamic body) rather than being static.
    /// </summary>
    public bool ActorHasBody { get; init; }
}

/// <summary>
/// A PhysX 2.8 NxuStream2 XML collision file (<c>xml collision</c> of BUILDING_PART, <c>collision</c> of FOLIAGE_MESH): the shapes of all its actors
/// with poses, and the cooked convex / triangle meshes decoded (docs/formats/collision.md).
/// </summary>
public sealed partial class CollisionFile
{
    /// <summary>
    /// The shapes of every actor of every scene, in file order.
    /// </summary>
    public List<CollisionShape> Shapes { get; } = [];
    /// <summary>
    /// How many convex mesh descriptions (<c>NxConvexMeshDesc</c>) the file has.
    /// </summary>
    public int ConvexMeshCount { get; internal set; }
    /// <summary>
    /// How many triangle mesh descriptions (<c>NxTriangleMeshDesc</c>) the file has.
    /// </summary>
    public int TriangleMeshCount { get; internal set; }

    /// <summary>
    /// The collision the game takes from the XML at <paramref name="path"/>: its cooked file beside it (<see cref="CollisionPaths.CookedBeside"/>)
    /// where the two differ, else the XML (docs/formats/collision.md, "File lookup"). The XML also when the cooked file holds a mesh with no data or
    /// a block <see cref="CookedCollisionReader"/> does not know.
    /// </summary>
    public static CollisionFile ReadFile(string path)
    {
        var cooked = CollisionPaths.CookedBeside(path) is { } bin ? CookedCollisionReader.TryReadFile(bin) : null;
        CollisionFile text;
        try
        {
            using var s = File.OpenRead(path);
            text = Read(s);
        }
        catch (Exception e) when (cooked is not null && e is InvalidDataException or IOException or XmlException or FormatException)
        {
            return cooked;
        }
        return cooked is null || text.SameAs(cooked) ? text : cooked;
    }

    /// <summary>
    /// How far apart two numbers of a file's XML and cooked form may lie and still be the same number (engine choice: the XML's are decimals, up to
    /// 0.00005 off the cooked ones in the base game). Within it the XML is read.
    /// </summary>
    const float SameWithin = 0.01f;

    /// <summary>
    /// Whether <paramref name="other"/> holds the same shapes in the same order, each number within <see cref="SameWithin"/>.
    /// </summary>
    bool SameAs(CollisionFile other)
    {
        if (Shapes.Count != other.Shapes.Count) return false;

        for (int i = 0; i < Shapes.Count; i++)
        {
            var (a, b) = (Shapes[i], other.Shapes[i]);
            if (a.Kind != b.Kind || !Near(a.Pose.Row0, b.Pose.Row0) || !Near(a.Pose.Row1, b.Pose.Row1) || !Near(a.Pose.Row2, b.Pose.Row2)
                || !Near(a.Pose.Translation, b.Pose.Translation) || !Near(a.HalfExtents, b.HalfExtents)
                || !(MathF.Abs(a.Radius - b.Radius) <= SameWithin) || !(MathF.Abs(a.Height - b.Height) <= SameWithin))
                return false;
            if (a.Mesh is not { } mine || b.Mesh is not { } its) continue;
            if (mine.Vertices.Length != its.Vertices.Length || !mine.Indices.AsSpan().SequenceEqual(its.Indices)) return false;

            for (int v = 0; v < mine.Vertices.Length; v++)
                if (!Near(mine.Vertices[v], its.Vertices[v])) return false;
        }
        return true;

        static bool Near(Vector3 a, Vector3 b) =>
            MathF.Abs(a.X - b.X) <= SameWithin && MathF.Abs(a.Y - b.Y) <= SameWithin && MathF.Abs(a.Z - b.Z) <= SameWithin;
    }

    /// <summary>
    /// Reads an NxuStream2 XML file: its mesh descriptions, then every actor's shapes. <see cref="InvalidDataException"/> when it is not one or
    /// is malformed.
    /// </summary>
    public static CollisionFile Read(Stream stream)
    {
        // A few files carry a bare "&" in a file name attribute; escape such ampersands so the XML parses.
        var text = BareAmpersand().Replace(new StreamReader(stream).ReadToEnd(), "&amp;");
        var doc = XDocument.Parse(text);
        var root = doc.Root ?? throw new InvalidDataException("Empty XML");
        if (root.Name.LocalName != "NXUSTREAM2")
            throw new InvalidDataException($"Not an NxuStream2 file: <{root.Name.LocalName}>");

        var collection = root.Element("NxuPhysicsCollection") ?? throw new InvalidDataException("No NxuPhysicsCollection");
        var file = new CollisionFile();
        var convex = new Dictionary<string, CookedMesh>(StringComparer.Ordinal);
        var triangle = new Dictionary<string, CookedMesh>(StringComparer.Ordinal);
        ReadMeshes(collection, convex, triangle);
        file.ConvexMeshCount = convex.Count;
        file.TriangleMeshCount = triangle.Count;
        AddActors(file, collection, convex, triangle);
        return file;
    }

    /// <summary>
    /// The convex and triangle mesh descriptions of the collection, by id.
    /// </summary>
    static void ReadMeshes(XElement collection, Dictionary<string, CookedMesh> convex, Dictionary<string, CookedMesh> triangle)
    {
        foreach (var e in collection.Elements("NxConvexMeshDesc"))
            convex[(string?)e.Attribute("id") ?? ""] = Mesh(e, hull: true);

        foreach (var e in collection.Elements("NxTriangleMeshDesc"))
            triangle[(string?)e.Attribute("id") ?? ""] = Mesh(e, hull: false);
    }

    /// <summary>
    /// Adds the shapes of every actor of every scene, each with its pose.
    /// </summary>
    static void AddActors(
        CollisionFile file, XElement collection, Dictionary<string, CookedMesh> convex, Dictionary<string, CookedMesh> triangle)
    {
        foreach (var scene in collection.Elements("NxSceneDesc"))
            foreach (var actor in scene.Elements("NxActorDesc"))
            {
                var global = Pose.Parse(Field(actor, "globalPose")?.Value ?? "1 0 0 0 1 0 0 0 1 0 0 0");
                bool body = string.Equals((string?)actor.Attribute("hasBody"), "true", StringComparison.OrdinalIgnoreCase);
                foreach (var el in actor.Elements())
                {
                    var kind = el.Name.LocalName switch
                    {
                        "NxPlaneShapeDesc" => CollisionShapeKind.Plane,
                        "NxSphereShapeDesc" => CollisionShapeKind.Sphere,
                        "NxBoxShapeDesc" => CollisionShapeKind.Box,
                        "NxCapsuleShapeDesc" => CollisionShapeKind.Capsule,
                        "NxConvexShapeDesc" => CollisionShapeKind.Convex,
                        "NxTriangleMeshShapeDesc" => CollisionShapeKind.TriangleMesh,
                        _ => (CollisionShapeKind?)null,
                    };
                    if (kind is null) continue;

                    // A few hand-made files (tents) carry bare shapes with no NxShapeDesc: identity local pose, group 0.
                    var desc = el.Element("NxShapeDesc") ?? new XElement("NxShapeDesc");
                    var local = Pose.Parse(Field(desc, "localPose")?.Value ?? "1 0 0 0 1 0 0 0 1 0 0 0");
                    CookedMesh? mesh = null;
                    if (kind is CollisionShapeKind.Convex or CollisionShapeKind.TriangleMesh)
                    {
                        string id = (string?)el.Attribute("meshData") ?? "";
                        var table = kind == CollisionShapeKind.Convex ? convex : triangle;
                        mesh = table.GetValueOrDefault(id) ?? throw new InvalidDataException($"Shape refers to unknown mesh '{id}'");
                    }

                    file.Shapes.Add(new CollisionShape
                    {
                        Kind = kind.Value,
                        Pose = global.Compose(local),
                        HalfExtents = kind == CollisionShapeKind.Box ? ParseVector((string?)el.Attribute("dimensions")) : default,
                        Radius = Float(el.Attribute("radius")),
                        Height = Float(el.Attribute("height")),
                        Mesh = mesh,
                        Name = (string?)desc.Attribute("name") ?? "",
                        Group = int.TryParse(Field(desc, "group")?.Value, CultureInfo.InvariantCulture, out var g) ? g : 0,
                        ActorHasBody = body,
                    });
                }
            }
    }

    /// <summary>
    /// An <c>&amp;</c> that does not start an XML entity or character reference.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"&(?!(amp|lt|gt|quot|apos|#[0-9]+|#x[0-9a-fA-F]+);)")]
    private static partial System.Text.RegularExpressions.Regex BareAmpersand();

    /// <summary>
    /// The first child element named <paramref name="name"/> ignoring case, as the game's NxuStream reader finds a field's element (<c>_stricmp</c>;
    /// docs/formats/collision.md): Less Buggy Bughouse writes <c>globalpose</c>. Null when there is none.
    /// </summary>
    static XElement? Field(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The attribute's value as an invariant float; 0 when it is absent.
    /// </summary>
    static float Float(XAttribute? a) => a is null ? 0 : float.Parse(a.Value, CultureInfo.InvariantCulture);

    /// <summary>
    /// Three whitespace-separated numbers as a vector; <see cref="InvalidDataException"/> when there are not exactly three.
    /// </summary>
    static Vector3 ParseVector(string? text)
    {
        var parts = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) throw new InvalidDataException($"Vector needs 3 numbers: '{text}'");

        return new Vector3(
            float.Parse(parts[0], CultureInfo.InvariantCulture),
            float.Parse(parts[1], CultureInfo.InvariantCulture),
            float.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// A mesh description's mesh: its cooked data, or when that is empty its plain <c>NxSimpleTriangleMesh</c> lists. Cooked descriptions carry an
    /// empty <c>NxSimpleTriangleMesh</c> too, so its presence alone does not make a plain mesh.
    /// </summary>
    static CookedMesh Mesh(XElement desc, bool hull)
    {
        if (string.IsNullOrWhiteSpace(Field(desc, "cookedData")?.Value) && desc.Element("NxSimpleTriangleMesh") is { } plain)
            return Plain(plain, hull);

        return hull ? CookedMeshReader.ReadConvex(Cooked(desc)) : CookedMeshReader.ReadTriangleMesh(Cooked(desc));
    }

    /// <summary>
    /// A mesh given as plain <c>points</c> (x y z each) and <c>triangles</c> (three indices each) in an <c>NxSimpleTriangleMesh</c> instead of cooked
    /// data, as the files of some mods are (Building Collision Fix: the Longhouse); the game cooks it itself when it loads. A convex hull keeps the
    /// points only.
    /// </summary>
    static CookedMesh Plain(XElement simple, bool hull)
    {
        static string[] Words(string? text) => (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        var numbers = Words(Field(simple, "points")?.Value);
        if (numbers.Length % 3 != 0)
            throw new InvalidDataException($"points: {numbers.Length} numbers, not a multiple of 3");
        if (numbers.Length == 0) throw new InvalidDataException("Mesh has neither cooked data nor points");

        // The cooked readers' limits.
        if (numbers.Length / 3 > (hull ? 1 << 16 : 1 << 20))
            throw new InvalidDataException("Implausible mesh vertex count");

        var vertices = new Vector3[numbers.Length / 3];
        for (int i = 0; i < vertices.Length; i++)
        {
            var v = vertices[i] = new(
                float.Parse(numbers[3 * i], CultureInfo.InvariantCulture),
                float.Parse(numbers[3 * i + 1], CultureInfo.InvariantCulture),
                float.Parse(numbers[3 * i + 2], CultureInfo.InvariantCulture));
            if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))
                throw new InvalidDataException("Non-finite mesh vertex");
        }

        if (hull) return new CookedMesh(vertices, []);

        var corners = Words(Field(simple, "triangles")?.Value);
        if (corners.Length % 3 != 0)
            throw new InvalidDataException($"triangles: {corners.Length} indices, not a multiple of 3");
        if (corners.Length / 3 > 1 << 20) throw new InvalidDataException("Implausible mesh triangle count");

        var indices = new int[corners.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = int.Parse(corners[i], CultureInfo.InvariantCulture);
            if ((uint)indices[i] >= (uint)vertices.Length)
                throw new InvalidDataException($"triangle index {indices[i]} of {vertices.Length} points");
        }

        return new CookedMesh(vertices, indices);
    }

    /// <summary>
    /// The <c>cookedData</c> hex blob of a mesh description (whitespace between the lines ignored), checked against <c>cookedDataSize</c>.
    /// </summary>
    static byte[] Cooked(XElement mesh)
    {
        var hex = string.Concat((Field(mesh, "cookedData")?.Value ?? "").Where(c => !char.IsWhiteSpace(c)));
        var bytes = Convert.FromHexString(hex);
        if (int.TryParse(Field(mesh, "cookedDataSize")?.Value, CultureInfo.InvariantCulture, out var size) && size != bytes.Length)
            throw new InvalidDataException($"cookedDataSize {size} but {bytes.Length} bytes");

        return bytes;
    }
}
