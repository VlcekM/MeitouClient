using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Baked Blender props. The embedded pack supplies the same position and normal pairs as the overlay buffer on both backends.
/// </summary>
sealed class ChristmasModels
{
    /// <summary>
    /// A contiguous group of triangles with one paint colour.
    /// </summary>
    internal readonly record struct Surface(int First, int Count, Vector4 Paint);

    /// <summary>
    /// Width and height of the packed RGBA8 weathering map.
    /// </summary>
    internal const int Size = 256;

    /// <summary>
    /// Seamless material masks shared by every prop.
    /// </summary>
    internal readonly byte[] Masks = new byte[Size * Size * 4];

    /// <summary>
    /// Size of the painted board texture, with bare timber in alpha.
    /// </summary>
    internal const int BoardSize = 512;

    /// <summary>
    /// Sleigh panels and deck share one wood grain.
    /// </summary>
    internal readonly byte[] Boards = new byte[BoardSize * BoardSize * 4];

    /// <summary>
    /// The jacket pivot is the spine joint, so the same model-space offset fits both the skinned body and the baked jacket.
    /// </summary>
    internal static readonly LookBulge BellyShape = new("Bip01 Spine", new Vector3(0, 2.08f, -.55f), 5, 2.05f)
    {
        Stretch = new Vector3(.92f, 1, 2.8f),
    };

    /// <summary>
    /// Jacket with its front panels displaced for the optional belly.
    /// </summary>
    internal readonly Surface[] RoomyJacket;

    /// <summary>
    /// Props indexed by their Blender collection names.
    /// </summary>
    internal readonly Surface[] Hat, Jacket, Present, Sleigh, Tree, Snowman, Garland, Reins, Traces, Spark, Sleeve, Cuff;

    /// <summary>
    /// Read once when the shared vertex buffer is assembled, independently of the installed game and mods.
    /// </summary>
    internal ChristmasModels(List<float> data)
    {
        using var pack = typeof(ChristmasModels).Assembly.GetManifestResourceStream("Christmas.mtx.gz")
            ?? throw new InvalidDataException("Missing Christmas mesh pack.");
        using var stream = new GZipStream(pack, CompressionMode.Decompress);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x3358544d) throw new InvalidDataException("Expected MTX3 mesh pack.");
        stream.ReadExactly(Masks);
        stream.ReadExactly(Boards);

        var models = new Dictionary<string, Surface[]>(StringComparer.Ordinal);
        for (int length = stream.ReadByte(); length >= 0; length = stream.ReadByte())
        {
            string name = new(reader.ReadChars(length));
            var surfaces = new Surface[reader.ReadByte()];
            for (int i = 0; i < surfaces.Length; i++) surfaces[i] = ReadSurface(reader, data);

            models.Add(name, surfaces);
        }

        Hat = models[nameof(Hat)];
        Jacket = models[nameof(Jacket)];
        RoomyJacket = FitJacket(data, Jacket);
        Present = models[nameof(Present)];
        Sleigh = models[nameof(Sleigh)];
        Tree = models[nameof(Tree)];
        Snowman = models[nameof(Snowman)];
        Garland = models[nameof(Garland)];
        Traces = models[nameof(Traces)];
        Spark = models[nameof(Spark)];
        Reins = models[nameof(Reins)];
        Sleeve = models[nameof(Sleeve)];
        Cuff = models[nameof(Cuff)];
    }

    /// <summary>
    /// Append the second cut once at upload time, using the character deformation for positions and normals.
    /// </summary>
    static Surface[] FitJacket(List<float> data, Surface[] jacket)
    {
        var edit = MeshEdits.ModelBulge(BellyShape, Vector3.Zero);
        var result = new Surface[jacket.Length];
        for (int i = 0; i < jacket.Length; i++)
        {
            var surface = jacket[i];
            int start = data.Count;
            result[i] = surface with { First = start / 6 };
            CollectionsMarshal.SetCount(data, start + surface.Count * 6);
            var vectors = MemoryMarshal.Cast<float, Vector3>(CollectionsMarshal.AsSpan(data));
            var source = vectors.Slice(surface.First * 2, surface.Count * 2);
            var target = vectors[(start / 3)..];

            for (int j = 0; j < source.Length; j += 2)
            {
                target[j] = OgreMeshBulge.Move(source[j], edit);
                target[j + 1] = OgreMeshBulge.MoveNormal(source[j], source[j + 1], edit);
            }
        }

        return result;
    }

    /// <summary>
    /// RGB8, finish index and vertex count followed by little-endian float triples for each position and normal.
    /// </summary>
    static Surface ReadSurface(BinaryReader reader, List<float> data)
    {
        var colour = new Vector3(reader.ReadByte(), reader.ReadByte(), reader.ReadByte()) / 255;
        byte finish = reader.ReadByte();
        int count = reader.ReadInt32();
        if (count <= 0 || count % 3 != 0) throw new InvalidDataException("Invalid Christmas triangle count.");

        int start = data.Count;
        CollectionsMarshal.SetCount(data, checked(start + count * 6));
        var vertices = CollectionsMarshal.AsSpan(data)[start..];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(vertices));

        return new Surface(start / 6, count, new Vector4(colour, finish));
    }
}
