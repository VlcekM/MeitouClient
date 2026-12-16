using System.Buffers.Binary;
using Meitou.Data.Fcs;

namespace Meitou.Data.Save;

/// <summary>
/// One file of a save folder (<c>quick.save</c>, <c>*.platoon</c>, <c>*.zone</c>): an FCS file of type 15 followed by the slot lists
/// (docs/formats/save.md "Object handles and slot lists"). A list is an int32 count and that many ascending int32; <c>quick.save</c> has four, a zone
/// file one, a platoon file none. Strings are read losslessly (<see cref="Fcs.LosslessUtf8"/>). The game writes every file as type 15, except that a
/// V17 header-carrying platoon file was seen in a quicksave folder (docs/formats/save.md), so any FCS file type is accepted. Reading and writing
/// again gives the same bytes.
/// </summary>
public sealed class SaveFile
{
    /// <summary>
    /// The buffer of <see cref="WriteFile"/>'s stream: the writer hands it a few bytes at a time.
    /// </summary>
    const int WriteBufferSize = 1 << 16;

    /// <summary>
    /// The FCS part: header and records.
    /// </summary>
    public FcsFile Data { get; init; } = new() { FileType = FcsFileType.V15 };

    /// <summary>
    /// The slot lists after the records, in file order.
    /// </summary>
    public List<int[]> SlotLists { get; } = [];

    /// <summary>
    /// The records of <see cref="Data"/>.
    /// </summary>
    public List<FcsRecord> Records => Data.Records;

    /// <summary>
    /// Reads the file at <paramref name="path"/>.
    /// </summary>
    public static SaveFile ReadFile(string path) => Read(File.ReadAllBytes(path));

    /// <summary>
    /// Reads a save file: its FCS part losslessly, then slot lists to the end; a list longer than the bytes left or stray bytes
    /// throw <see cref="FcsFormatException"/>.
    /// </summary>
    public static SaveFile Read(byte[] bytes) => ReadPrefix(bytes, bytes.Length);

    /// <summary>
    /// <see cref="Read(byte[])"/> of the first <paramref name="length"/> bytes of <paramref name="bytes"/>.
    /// </summary>
    static SaveFile ReadPrefix(byte[] bytes, int length)
    {
        using var stream = new MemoryStream(bytes, 0, length, writable: false);
        var data = FcsReader.Read(stream);
        var file = new SaveFile { Data = data };
        long at = stream.Position;
        while (at < length)
        {
            if (length - at < 4) throw new FcsFormatException($"{length - at} stray bytes after the records.", at);
            int count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)at));
            if (count < 0 || (long)count * 4 > length - at - 4)
                throw new FcsFormatException($"Slot list declares {count} entries but {length - at - 4} bytes follow.", at);
            var list = new int[count];
            for (int i = 0; i < count; i++)
                list[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)at + 4 + 4 * i));
            file.SlotLists.Add(list);
            at += 4 + 4L * count;
        }
        return file;
    }

    /// <summary>
    /// Writes the FCS part (record sizes kept, strings lossless) and then each slot list as its count and entries.
    /// </summary>
    public void Write(Stream stream)
    {
        // Record sizes are written as held: the game's own files hold the child count there (docs/formats/save.md "byteSize").
        FcsWriter.Write(Data, stream, keepByteSizes: true);
        using var w = new BinaryWriter(stream, FcsReader.Encoding, leaveOpen: true);
        foreach (var list in SlotLists)
        {
            w.Write(list.Length);
            foreach (int v in list) w.Write(v);
        }
    }

    /// <summary>
    /// The file's bytes, as <see cref="Write"/> writes them.
    /// </summary>
    public byte[] ToBytes()
    {
        var ms = new MemoryStream();
        Write(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// A deep copy, written to memory and read back (nothing is shared with this one): the bytes are read where they were written, not copied out
    /// first as <see cref="ToBytes"/> does.
    /// </summary>
    internal SaveFile Copy()
    {
        using var buffer = new MemoryStream();
        Write(buffer);
        return ReadPrefix(buffer.GetBuffer(), checked((int)buffer.Length));
    }

    /// <summary>
    /// Writes the file to <paramref name="path"/> as <see cref="Write"/> writes it, straight into the file (buffered), never whole in memory: a large
    /// save's <c>quick.save</c> would need a buffer of its size and a copy of it. A write that throws leaves the file cut short; a save writes into a
    /// working folder that replaces the old save only once every file is written (<see cref="SaveWriter.Write"/>).
    /// </summary>
    public void WriteFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, WriteBufferSize);
        Write(stream);
    }
}