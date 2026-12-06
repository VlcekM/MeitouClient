using System.Text;
using Meitou.Data.World;

namespace Meitou.Data.Save;

/// <summary>
/// The parts the save's patch files write alike (<see cref="SaveTerrainPatches"/>, <see cref="SaveMapPatches"/>): a text as its UTF-8 byte count
/// (int32) and bytes, and a patch's owned marks as a bit per sample (row-major, lowest bit first).
/// </summary>
internal static class SavePatchParts
{
    /// <summary>
    /// UTF-8 that throws on a broken byte sequence.
    /// </summary>
    static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>
    /// Writes <paramref name="text"/>: its UTF-8 byte count and bytes.
    /// </summary>
    public static void WriteText(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    /// <summary>
    /// Reads a text of 1 to <paramref name="maxBytes"/> UTF-8 bytes; throws on another length or a broken byte sequence.
    /// </summary>
    public static string ReadText(BinaryReader reader, int maxBytes)
    {
        int length = reader.ReadInt32();
        if (length < 1 || length > maxBytes) throw new InvalidDataException($"a text of {length} bytes");

        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();

        return Strict.GetString(bytes);
    }

    /// <summary>
    /// A bit per sample of <paramref name="patch"/>, set where it applies.
    /// </summary>
    public static byte[] OwnedBits(GridPatch patch)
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

    /// <summary>
    /// Reads the bits of <paramref name="count"/> owned marks.
    /// </summary>
    public static bool[] ReadOwned(BinaryReader reader, int count)
    {
        var bits = reader.ReadBytes((count + 7) / 8);
        if (bits.Length != (count + 7) / 8) throw new EndOfStreamException();

        var owned = new bool[count];
        for (int k = 0; k < count; k++) owned[k] = (bits[k >> 3] & (1 << (k & 7))) != 0;
        return owned;
    }
}
