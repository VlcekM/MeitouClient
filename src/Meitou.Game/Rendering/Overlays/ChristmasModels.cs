using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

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
    /// Props indexed by their Blender collection names.
    /// </summary>
    internal readonly Surface[] Hat, Beard, Belly, Present, Sleigh, Tree, Snowman, Garland, Reins, Sleeve, Cuff;

    /// <summary>
    /// Read once when the shared vertex buffer is assembled, independently of the installed game and mods.
    /// </summary>
    internal ChristmasModels(List<float> data)
    {
        using var pack = typeof(ChristmasModels).Assembly.GetManifestResourceStream("Christmas.mtx.gz")
            ?? throw new InvalidDataException("Missing Christmas mesh pack.");
        using var stream = new GZipStream(pack, CompressionMode.Decompress);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x3258544d) throw new InvalidDataException("Expected MTX2 mesh pack.");
        stream.ReadExactly(Masks);

        var models = new Dictionary<string, Surface[]>(StringComparer.Ordinal);
        for (int length = stream.ReadByte(); length >= 0; length = stream.ReadByte())
        {
            string name = new(reader.ReadChars(length));
            var surfaces = new Surface[reader.ReadByte()];
            for (int i = 0; i < surfaces.Length; i++) surfaces[i] = ReadSurface(reader, data);

            models.Add(name, surfaces);
        }

        Hat = models[nameof(Hat)];
        Beard = models[nameof(Beard)];
        Belly = models[nameof(Belly)];
        Present = models[nameof(Present)];
        Sleigh = models[nameof(Sleigh)];
        Tree = models[nameof(Tree)];
        Snowman = models[nameof(Snowman)];
        Garland = models[nameof(Garland)];
        Reins = models[nameof(Reins)];
        Sleeve = models[nameof(Sleeve)];
        Cuff = models[nameof(Cuff)];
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
