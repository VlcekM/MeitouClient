using System.Buffers.Binary;
using System.Text;
using Meitou.Data.World;

namespace Meitou.Data.Save;

/// <summary>
/// The terrain patches of a save (Meitou-only, docs/game/terrain-patches.md), kept in <see cref="SaveFolder.TerrainPatchesName"/> beside the
/// original's files, which are not touched. Little-endian: the magic <c>MTRP</c>, the format (int32, 1), the patch count (int32), then each patch
/// in force order: its id's UTF-8 byte count (int32) and bytes, its first column and row, columns and rows (int32 each), whether every sample
/// applies (one byte, 1 or 0), the samples (uint16 each, row-major), and when not every one applies a bit per sample (row-major, lowest bit first)
/// marking those that do. A file that is missing reads as no patches; one that is unreadable or of another format as null.
/// </summary>
public static class SaveTerrainPatches
{
    /// <summary>
    /// The file's first four bytes.
    /// </summary>
    static ReadOnlySpan<byte> Magic => "MTRP"u8;

    /// <summary>
    /// The file format this code writes and reads.
    /// </summary>
    const int Format = 1;

    /// <summary>
    /// The most patches a file may hold.
    /// </summary>
    public const int MaxPatches = 4096;

    /// <summary>
    /// UTF-8 that throws on a broken byte sequence.
    /// </summary>
    static readonly UTF8Encoding Strict = new(false, true);

    #region Writing

    /// <summary>
    /// The file of <paramref name="patches"/>; null for none, so a save without patches has no file.
    /// </summary>
    public static byte[]? Write(TerrainPatches patches)
    {
        if (patches.IsEmpty) return null;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Format);
        writer.Write(patches.Count);
        foreach (var patch in patches.All) WritePatch(writer, patch);

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// One patch.
    /// </summary>
    static void WritePatch(BinaryWriter writer, TerrainPatch patch)
    {
        var id = Encoding.UTF8.GetBytes(patch.Id);
        writer.Write(id.Length);
        writer.Write(id);
        foreach (int part in (int[])[patch.Column0, patch.Row0, patch.Columns, patch.Rows]) writer.Write(part);
        writer.Write(patch.OwnsAll ? (byte)1 : (byte)0);
        foreach (ushort sample in patch.Raw) writer.Write(sample);
        if (!patch.OwnsAll) writer.Write(OwnedBits(patch));
    }

    /// <summary>
    /// A bit per sample of <paramref name="patch"/>, set where it applies.
    /// </summary>
    static byte[] OwnedBits(TerrainPatch patch)
    {
        var bits = new byte[(patch.Columns * patch.Rows + 7) / 8];
        for (int j = 0, k = 0; j < patch.Rows; j++)
        {
            for (int i = 0; i < patch.Columns; i++, k++)
            {
                if (patch.Owns(i, j)) bits[k >> 3] |= (byte)(1 << (k & 7));
            }
        }

        return bits;
    }

    #endregion

    #region Reading

    /// <summary>
    /// The patches in <paramref name="file"/>: none when it is null, null when it cannot be read.
    /// </summary>
    public static TerrainPatches? Read(byte[]? file)
    {
        if (file is null) return TerrainPatches.Empty;

        try
        {
            return ReadFile(file);
        }
        catch (Exception e) when (e is EndOfStreamException or ArgumentException or InvalidDataException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// The patches of a file; throws where it breaks off or holds a patch out of bounds.
    /// </summary>
    static TerrainPatches ReadFile(byte[] file)
    {
        if (file.Length < 12 || !file.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("not a terrain patch file");
        if (BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4)) != Format) throw new InvalidDataException("another format");

        using var reader = new BinaryReader(new MemoryStream(file, 8, file.Length - 8));
        int count = reader.ReadInt32();
        if (count is < 0 or > MaxPatches) throw new InvalidDataException($"{count} patches");

        var patches = new List<TerrainPatch>(count);
        for (int k = 0; k < count; k++) patches.Add(ReadPatch(reader));

        return TerrainPatches.Of(patches);
    }

    /// <summary>
    /// One patch.
    /// </summary>
    static TerrainPatch ReadPatch(BinaryReader reader)
    {
        int idLength = reader.ReadInt32();
        if (idLength is < 1 or > TerrainPatch.MaxIdBytes) throw new InvalidDataException($"an id of {idLength} bytes");

        var idBytes = reader.ReadBytes(idLength);
        if (idBytes.Length != idLength) throw new EndOfStreamException();

        string id = Strict.GetString(idBytes);
        int column0 = reader.ReadInt32(), row0 = reader.ReadInt32(), columns = reader.ReadInt32(), rows = reader.ReadInt32();
        if (columns is < 1 or > TerrainPatch.MaxSide || rows is < 1 or > TerrainPatch.MaxSide) throw new InvalidDataException("a patch too big");

        bool ownsAll = reader.ReadByte() == 1;
        var raw = new ushort[columns * rows];
        for (int k = 0; k < raw.Length; k++) raw[k] = reader.ReadUInt16();

        var owned = ownsAll ? null : Owned(reader.ReadBytes((raw.Length + 7) / 8), raw.Length);
        return new TerrainPatch(id, column0, row0, columns, rows, raw, owned);
    }

    /// <summary>
    /// The <paramref name="count"/> owned marks in <paramref name="bits"/>.
    /// </summary>
    static bool[] Owned(byte[] bits, int count)
    {
        if (bits.Length != (count + 7) / 8) throw new EndOfStreamException();

        var owned = new bool[count];
        for (int k = 0; k < count; k++) owned[k] = (bits[k >> 3] & (1 << (k & 7))) != 0;
        return owned;
    }

    #endregion
}
