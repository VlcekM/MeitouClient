using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using System.Text;

namespace Meitou.Data.Physics;

/// <summary>
/// Clean-room reader of a cooked NxuStream file (<c>.bin</c>), the binary form the game cooks a collision XML into and reads instead of it
/// (docs/formats/collision.md, "Cooked files"): nested blocks of a type, a size and a mark, of which it takes the meshes and the actors' shapes.
/// </summary>
public static class CookedCollisionReader
{
    /// <summary>
    /// The file's first bytes.
    /// </summary>
    static ReadOnlySpan<byte> FileMagic => "NXUSTREAM\0"u8;

    /// <summary>
    /// The first bytes of a cooked PhysX mesh, convex or not.
    /// </summary>
    static ReadOnlySpan<byte> MeshMagic => "NXS\u0001"u8;

    /// <summary>
    /// The mark after a block's type and size (<c>0x01234567</c>, little-endian).
    /// </summary>
    static ReadOnlySpan<byte> BlockMark => [0x67, 0x45, 0x23, 0x01];

    /// <summary>
    /// The size of a block's type, size and mark, which its size counts too.
    /// </summary>
    const int HeaderSize = 12;

    /// <summary>
    /// The block types read: the whole file's, the collection's, the mesh descriptions', the scene's, the actor's and the part all shapes share.
    /// </summary>
    const int FileBlock = 0, Collection = 106, ConvexMesh = 5, TriangleMesh = 9, Scene = 102, Actor = 42, ShapeBase = 32;

    /// <summary>
    /// The actors' shape block types.
    /// </summary>
    const int BoxShape = 33, PlaneShape = 34, SphereShape = 35, CapsuleShape = 36, ConvexShape = 38, TriangleMeshShape = 39;

    /// <summary>
    /// The files whose unknown content was reported, so each is named once however many caches read it.
    /// </summary>
    static readonly ConcurrentDictionary<string, bool> Reported = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One block: its type and its content's range in the file.
    /// </summary>
    readonly record struct Block(int Type, int Start, int End);

    /// <summary>
    /// The shapes of the cooked file at <paramref name="path"/>; null when a mesh of it holds no data (a cooking that failed), and when it cannot be
    /// read or holds something unknown, which is reported once.
    /// </summary>
    public static CollisionFile? TryReadFile(string path)
    {
        try
        {
            return Read(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (Reported.TryAdd(path, true)) Console.Error.WriteLine($"collision {path}: cooked file not read, its XML is used: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// The shapes of a cooked file's bytes; null when a mesh of it holds no data. <see cref="InvalidDataException"/> when it is not a cooked file, is
    /// malformed or has a shape of an unknown type.
    /// </summary>
    public static CollisionFile? Read(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith(FileMagic)) throw new InvalidDataException("not a cooked NxuStream file");

        var file = new CollisionFile();
        var whole = WholeFile(data);
        var collections = Blocks(data, whole.Start, whole.End).FindAll(b => b.Type == Collection);
        if (collections.Count == 0) throw new InvalidDataException("no collection in the file");

        foreach (var collection in collections)
            if (!AddCollection(file, data, collection)) return null;

        return file;
    }

    /// <summary>
    /// The block that holds the whole file, the first one. The closing block after it is not read: its size runs 4 bytes past the end of every file.
    /// </summary>
    static Block WholeFile(ReadOnlySpan<byte> data)
    {
        int mark = data.IndexOf(BlockMark);
        int header = mark - 8;
        if (header < FileMagic.Length) throw new InvalidDataException("no blocks in the file");

        var whole = BlockAt(data, header, data.Length);
        return whole.Type == FileBlock ? whole : throw new InvalidDataException($"file starts with block {whole.Type}");
    }

    /// <summary>
    /// Adds the shapes of every actor in <paramref name="collection"/>; false when one of its meshes holds no data.
    /// </summary>
    static bool AddCollection(CollisionFile file, ReadOnlySpan<byte> data, Block collection)
    {
        var meshes = new Dictionary<(int Type, string Id), CookedMesh>();
        var blocks = Blocks(data, collection.Start, collection.End);
        foreach (var b in blocks)
        {
            if (b.Type is not (ConvexMesh or TriangleMesh)) continue;

            int p = b.Start;
            string id = String(data, ref p, b.End);
            int at = data[p..b.End].IndexOf(MeshMagic);
            if (at < 0) return false;

            // The cooked mesh's size stands before it.
            at += p;
            int from = at - 4;
            int size = I32(data, ref from, b.End);
            if (size < 0 || size > b.End - at) throw new InvalidDataException($"mesh '{id}' of {size} bytes ends past its block");

            var mesh = data.Slice(at, size);
            meshes[(b.Type, id)] = b.Type == ConvexMesh ? CookedMeshReader.ReadConvex(mesh) : CookedMeshReader.ReadTriangleMesh(mesh);
            if (b.Type == ConvexMesh) file.ConvexMeshCount++;
            else file.TriangleMeshCount++;
        }

        var scenes = blocks.FindAll(b => b.Type == Scene);
        if (scenes.Count == 0) throw new InvalidDataException("no scene in the collection");

        foreach (var scene in scenes)
        {
            foreach (var actor in Blocks(data, scene.Start, scene.End))
                if (actor.Type == Actor) AddActor(file, data, actor, meshes);
        }
        return true;
    }

    /// <summary>
    /// Adds an actor's shapes: the block holds its id, its user properties, whether it has a body, its name and its global pose, then its blocks.
    /// </summary>
    static void AddActor(CollisionFile file, ReadOnlySpan<byte> data, Block actor, Dictionary<(int Type, string Id), CookedMesh> meshes)
    {
        int p = actor.Start;
        String(data, ref p, actor.End);
        String(data, ref p, actor.End);
        bool body = I32(data, ref p, actor.End) != 0;
        String(data, ref p, actor.End);
        var global = ReadPose(data, ref p, actor.End);

        foreach (var b in Blocks(data, p, actor.End))
        {
            // Only shapes hold the shapes' common part; the others (a body) give no collision.
            var common = Blocks(data, b.Start, b.End).Find(c => c.Type == ShapeBase);
            if (common.Type != ShapeBase) continue;

            file.Shapes.Add(ReadShape(data, b, common, global, body, meshes));
        }
    }

    /// <summary>
    /// One shape: its own fields stand before the common part, which holds the user properties, the name and the local pose.
    /// </summary>
    static CollisionShape ReadShape(ReadOnlySpan<byte> data, Block shape, Block common, Pose global, bool body,
        Dictionary<(int Type, string Id), CookedMesh> meshes)
    {
        int c = common.Start;
        String(data, ref c, common.End);
        string name = String(data, ref c, common.End);
        var pose = global.Compose(ReadPose(data, ref c, common.End));

        int p = shape.Start;
        var kind = shape.Type switch
        {
            BoxShape => CollisionShapeKind.Box,
            PlaneShape => CollisionShapeKind.Plane,
            SphereShape => CollisionShapeKind.Sphere,
            CapsuleShape => CollisionShapeKind.Capsule,
            ConvexShape => CollisionShapeKind.Convex,
            TriangleMeshShape => CollisionShapeKind.TriangleMesh,
            _ => throw new InvalidDataException($"unknown shape block {shape.Type}"),
        };
        CookedMesh? mesh = null;
        if (kind is CollisionShapeKind.Convex or CollisionShapeKind.TriangleMesh)
        {
            string id = String(data, ref p, common.Start);
            mesh = meshes.GetValueOrDefault((kind == CollisionShapeKind.Convex ? ConvexMesh : TriangleMesh, id))
                ?? throw new InvalidDataException($"shape refers to unknown mesh '{id}'");
        }

        return new CollisionShape
        {
            Kind = kind,
            Pose = pose,
            HalfExtents = kind == CollisionShapeKind.Box ? Vector(data, ref p, common.Start) : default,
            Radius = kind is CollisionShapeKind.Sphere or CollisionShapeKind.Capsule ? F32(data, ref p, common.Start) : 0,
            Height = kind == CollisionShapeKind.Capsule ? F32(data, ref p, common.Start) : 0,
            Mesh = mesh,
            Name = name,
            ActorHasBody = body,
        };
    }

    /// <summary>
    /// The blocks directly in <paramref name="start"/> to <paramref name="end"/>, found by their mark: a parent's own fields may stand before,
    /// between and after them. <see cref="InvalidDataException"/> for a mark whose block does not fit the range, as in a file cut short.
    /// </summary>
    static List<Block> Blocks(ReadOnlySpan<byte> data, int start, int end)
    {
        var blocks = new List<Block>();
        for (int from = start; from < end;)
        {
            int at = data[from..end].IndexOf(BlockMark);
            if (at < 0) break;

            int header = from + at - 8;
            if (header < from) throw new InvalidDataException("block mark without a type and a size");

            var block = BlockAt(data, header, end);
            blocks.Add(block);
            from = block.End;
        }
        return blocks;
    }

    /// <summary>
    /// The block whose type stands at <paramref name="header"/>; <see cref="InvalidDataException"/> when it does not end by <paramref name="end"/>.
    /// </summary>
    static Block BlockAt(ReadOnlySpan<byte> data, int header, int end)
    {
        int type = BinaryPrimitives.ReadInt32LittleEndian(data[header..]);
        int size = BinaryPrimitives.ReadInt32LittleEndian(data[(header + 4)..]);
        if (size < HeaderSize || size > end - header) throw new InvalidDataException($"block {type} of {size} bytes does not fit where it stands");

        return new Block(type, header + HeaderSize, header + size);
    }

    /// <summary>
    /// A pose: each rotation row followed by the translation's number of that axis.
    /// </summary>
    static Pose ReadPose(ReadOnlySpan<byte> data, ref int p, int end)
    {
        var x = Vector(data, ref p, end);
        float tx = F32(data, ref p, end);
        var y = Vector(data, ref p, end);
        float ty = F32(data, ref p, end);
        var z = Vector(data, ref p, end);
        float tz = F32(data, ref p, end);
        return new Pose(x, y, z, new Vector3(tx, ty, tz));
    }

    /// <summary>
    /// A text: its length, then unless that is 0 its bytes and a zero byte.
    /// </summary>
    static string String(ReadOnlySpan<byte> data, ref int p, int end)
    {
        int length = I32(data, ref p, end);
        if (length == 0) return "";
        if (length < 0 || length >= end - p) throw new InvalidDataException($"text of {length} bytes ends past its block");

        string text = Encoding.Latin1.GetString(data.Slice(p, length));
        p += length + 1;
        return text;
    }

    /// <summary>
    /// Three finite floats.
    /// </summary>
    static Vector3 Vector(ReadOnlySpan<byte> data, ref int p, int end) => new(F32(data, ref p, end), F32(data, ref p, end), F32(data, ref p, end));

    /// <summary>
    /// The finite little-endian float at <paramref name="p"/>, which moves past it.
    /// </summary>
    static float F32(ReadOnlySpan<byte> data, ref int p, int end)
    {
        float v = BitConverter.Int32BitsToSingle(I32(data, ref p, end));
        return float.IsFinite(v) ? v : throw new InvalidDataException("number that is not finite");
    }

    /// <summary>
    /// The little-endian int32 at <paramref name="p"/>, which moves past it; <see cref="InvalidDataException"/> past <paramref name="end"/>.
    /// </summary>
    static int I32(ReadOnlySpan<byte> data, ref int p, int end)
    {
        if (p < 0 || p > end - 4) throw new InvalidDataException("block is cut short");

        int v = BinaryPrimitives.ReadInt32LittleEndian(data[p..]);
        p += 4;
        return v;
    }
}
