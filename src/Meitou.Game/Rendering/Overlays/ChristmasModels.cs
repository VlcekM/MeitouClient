using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Characters;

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
    /// Side length of each imported colour map.
    /// </summary>
    internal const int AtlasSize = 1024;

    /// <summary>
    /// Sleigh upholstery and boards share a UV atlas.
    /// </summary>
    internal readonly byte[] Boards = new byte[AtlasSize * AtlasSize * 4];

    /// <summary>
    /// Spine-relative deformation shared by the body and its skinned clothing.
    /// </summary>
    internal static readonly LookBulge BellyShape = new("Bip01 Spine", new Vector3(0, 2.08f, -.55f), 5, 2.05f)
    {
        Stretch = new Vector3(.92f, 1, 2.8f),
    };

    /// <summary>
    /// Christmas tree, ornaments and stand share one colour map.
    /// </summary>
    internal readonly byte[] TreeAtlas = new byte[AtlasSize * AtlasSize * 4];

    /// <summary>
    /// Installed limb diffuse map when the snowman uses Skeleton Arms.
    /// </summary>
    internal readonly Meitou.Data.Textures.RgbaImage? Arms;

    /// <summary>
    /// Props indexed by their Blender collection names.
    /// </summary>
    internal readonly Surface[] Present, Sleigh, Tree, Snowman, Garland, Reins, Traces, Spark;

    /// <summary>
    /// Build the shared vertex buffer once. The installed Skeleton Arms replace the workshop pair when available.
    /// </summary>
    internal ChristmasModels(List<float> data, Func<string, string?> find)
    {
        using var pack = typeof(ChristmasModels).Assembly.GetManifestResourceStream("Christmas.mtx.gz")
            ?? throw new InvalidDataException("Missing Christmas mesh pack.");
        using var stream = new GZipStream(pack, CompressionMode.Decompress);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x3558544d) throw new InvalidDataException("Expected MTX5 mesh pack.");
        stream.ReadExactly(Masks);
        stream.ReadExactly(Boards);
        stream.ReadExactly(TreeAtlas);

        var models = new Dictionary<string, Surface[]>(StringComparer.Ordinal);
        for (int length = stream.ReadByte(); length >= 0; length = stream.ReadByte())
        {
            string name = new(reader.ReadChars(length));
            var surfaces = new Surface[reader.ReadByte()];
            for (int i = 0; i < surfaces.Length; i++) surfaces[i] = ReadSurface(reader, data);

            models.Add(name, surfaces);
        }

        Present = models[nameof(Present)];
        Sleigh = models[nameof(Sleigh)];
        Tree = models[nameof(Tree)];
        Snowman = SnowmanArms.Fit(data, models[nameof(Snowman)], find, out Arms);
        Garland = models[nameof(Garland)];
        Traces = models[nameof(Traces)];
        Spark = models[nameof(Spark)];
        Reins = models[nameof(Reins)];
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
