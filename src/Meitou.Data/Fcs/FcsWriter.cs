using System.Buffers;
using System.Numerics;

namespace Meitou.Data.Fcs;

/// <summary>
/// Writes <see cref="FcsFile"/>s in the same layout <see cref="FcsReader"/> reads.
/// </summary>
public static class FcsWriter
{
    /// <summary>
    /// Writes <paramref name="file"/> to a new file at <paramref name="path"/> (real record sizes).
    /// </summary>
    public static void WriteFile(FcsFile file, string path)
    {
        using var stream = File.Create(path);
        Write(file, stream);
    }

    /// <summary>
    /// Writes <paramref name="file"/> to <paramref name="stream"/>, which is left open. Strings are encoded with <see cref="LosslessUtf8"/>, so the
    /// bytes a string was read from are written back unchanged.
    /// </summary>
    /// <param name="keepByteSizes">
    /// Write each record's <see cref="FcsRecord.ByteSize"/> as stored instead of its real size. World-state files
    /// (<c>.zone</c>, <c>.level</c>) contain sizes that don't match their records; this keeps them byte-exact.
    /// </param>
    /// <remarks>A file of a type below V15 is written as the editor saves it (<see cref="AsEditorSaves"/>).</remarks>
    public static void Write(FcsFile file, Stream stream, bool keepByteSizes = false)
    {
        if (file.FileType < FcsFileType.V15) file = AsEditorSaves(file);

        using var w = new BinaryWriter(stream, FcsReader.Encoding, leaveOpen: true);
        w.Write((int)file.FileType);

        if (file.FileType == FcsFileType.V17)
        {
            var header = new MemoryStream();
            using (var hw = new BinaryWriter(header, FcsReader.Encoding, leaveOpen: true))
                WriteHeaderBody(hw, file);
            w.Write(checked((int)header.Length));
            header.WriteTo(stream);
        }
        else if (file.FileType != FcsFileType.V15)
        {
            WriteHeaderBody(w, file);
        }

        w.Write(file.NextId);
        w.Write(file.Records.Count);

        // One buffer for the records whose size field needs their real size, made at the first such record.
        MemoryStream? sized = null;
        foreach (var record in file.Records)
            WriteRecord(w, record, keepByteSizes, ref sized);
    }

    /// <summary>
    /// <paramref name="file"/> as the editor saves a file of an old type (docs/formats/fcs-mod.md, "Game loader"): type V17 with its header fields and
    /// the bookkeeping of a fresh header (save counter 1, nothing merged, no delete requests) unless it has its own; the records as they are.
    /// </summary>
    static FcsFile AsEditorSaves(FcsFile file)
    {
        var saved = new FcsFile
        {
            FileType = FcsFileType.V17,
            Version = file.Version,
            Author = file.Author,
            Description = file.Description,
            Merge = file.Merge ?? new FcsMergeInfo(1, 0, []),
            DeleteRequests = file.DeleteRequests ?? [],
            HeaderTail = file.HeaderTail,
            NextId = file.NextId,
        };
        saved.Dependencies.AddRange(file.Dependencies);
        saved.References.AddRange(file.References);
        saved.Records.AddRange(file.Records);
        return saved;
    }

    /// <summary>
    /// Writes the header from the version on; for V17 also the merge info, the delete requests and <see cref="FcsFile.HeaderTail"/>. Delete requests
    /// without merge info throw, since the reader could not tell them apart.
    /// </summary>
    static void WriteHeaderBody(BinaryWriter w, FcsFile file)
    {
        w.Write(file.Version);
        WriteString(w, file.Author);
        WriteString(w, file.Description);
        WriteString(w, string.Join(',', file.Dependencies));
        WriteString(w, string.Join(',', file.References));
        if (file.FileType != FcsFileType.V17) return;

        if (file.Merge is { } merge)
        {
            w.Write(merge.SaveCounter);
            w.Write(merge.LastMergeResolve);
            w.Write(checked((byte)merge.Merged.Count));
            foreach (var m in merge.Merged)
            {
                WriteString(w, m.File);
                w.Write(m.Value1);
                w.Write(m.Value2);
            }
        }
        if (file.DeleteRequests is { } deletes)
        {
            if (file.Merge is null)
                throw new InvalidOperationException("A header with delete requests must also have merge info.");
            w.Write(checked((byte)deletes.Count));
            foreach (var d in deletes)
            {
                WriteString(w, d.File);
                w.Write(d.Version);
                WriteString(w, string.Join(':', d.Items));
            }
        }
        w.Write(file.HeaderTail);
    }

    /// <summary>
    /// Writes a record with its leading size field: the stored <see cref="FcsRecord.ByteSize"/> when kept or 0, written straight to the output
    /// (every save file), else the real size, for which the body goes through <paramref name="sized"/> first (one buffer for all such records of a
    /// file, made on first use).
    /// </summary>
    static void WriteRecord(BinaryWriter output, FcsRecord record, bool keepByteSize, ref MemoryStream? sized)
    {
        if (keepByteSize || record.ByteSize == 0)
        {
            output.Write(record.ByteSize);
            WriteRecordBody(output, record);
            return;
        }

        sized ??= new MemoryStream();
        sized.SetLength(0);
        using (var w = new BinaryWriter(sized, FcsReader.Encoding, leaveOpen: true))
            WriteRecordBody(w, record);
        output.Write(checked((uint)sized.Length + 4));
        output.Write(sized.GetBuffer(), 0, (int)sized.Length);
    }

    /// <summary>
    /// Writes a record after its size field: fixed fields, the seven value maps, the reference lists and the instances.
    /// </summary>
    static void WriteRecordBody(BinaryWriter w, FcsRecord record)
    {
        w.Write(record.Type);
        w.Write(record.Id);
        WriteString(w, record.Name);
        WriteString(w, record.StringId);
        w.Write(record.Flags);

        WriteMap(w, record.BoolsOrNull, static (w, v) => w.Write((byte)(v ? 1 : 0)));
        WriteMap(w, record.FloatsOrNull, static (w, v) => w.Write(v));
        WriteMap(w, record.IntsOrNull, static (w, v) => w.Write(v));
        WriteMap(w, record.Vector3SOrNull, WriteVector3);
        WriteMap(w, record.Vector4SOrNull, WriteVector4);
        WriteMap(w, record.StringsOrNull, WriteString);
        WriteMap(w, record.FilenamesOrNull, WriteString);

        if (record.ReferencesOrNull is { Count: > 0 } references)
        {
            w.Write(references.Count);
            foreach (var (category, list) in references)
            {
                WriteString(w, category);
                w.Write(list.Count);
                foreach (var reference in list)
                {
                    WriteString(w, reference.TargetStringId);
                    w.Write(reference.Value0);
                    w.Write(reference.Value1);
                    w.Write(reference.Value2);
                }
            }
        }
        else w.Write(0);

        if (record.InstancesOrNull is { Count: > 0 } instances)
        {
            w.Write(instances.Count);
            foreach (var instance in instances)
            {
                WriteString(w, instance.Id);
                WriteString(w, instance.Target);
                WriteVector3(w, instance.Position);
                WriteRotation(w, instance.Rotation);
                w.Write(instance.States.Count);
                foreach (var state in instance.States)
                    WriteString(w, state);
            }
        }
        else w.Write(0);
    }

    /// <summary>
    /// Writes the count and each key-value pair of <paramref name="map"/> in its order, or 0 when null/empty without instantiating it.
    /// </summary>
    static void WriteMap<T>(BinaryWriter w, OrderedDictionary<string, T>? map, Action<BinaryWriter, T> writeValue)
    {
        if (map is not { Count: > 0 })
        {
            w.Write(0);
            return;
        }

        w.Write(map.Count);
        foreach (var (key, value) in map)
        {
            WriteString(w, key);
            writeValue(w, value);
        }
    }

    /// <summary>
    /// Writes x, y, z.
    /// </summary>
    static void WriteVector3(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    /// <summary>
    /// Writes x, y, z, w (the stored order of quaternion fields).
    /// </summary>
    static void WriteVector4(BinaryWriter w, Vector4 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
        w.Write(v.W);
    }

    /// <summary>
    /// Writes an instance rotation as w, x, y, z.
    /// </summary>
    static void WriteRotation(BinaryWriter w, Quaternion q)
    {
        w.Write(q.W);
        w.Write(q.X);
        w.Write(q.Y);
        w.Write(q.Z);
    }

    /// <summary>
    /// Writes a length-prefixed string, its escaped bytes as they were read (<see cref="LosslessUtf8"/>), without allocating per string.
    /// </summary>
    static void WriteString(BinaryWriter w, string s)
    {
        if (s.Length == 0)
        {
            w.Write(0);
            return;
        }

        int byteCount = LosslessUtf8.GetByteCount(s);
        w.Write(byteCount);
        if (byteCount <= 512)
        {
            Span<byte> buf = stackalloc byte[byteCount];
            LosslessUtf8.GetBytes(s, buf);
            w.Write(buf);
            return;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            LosslessUtf8.GetBytes(s, rented.AsSpan(0, byteCount));
            w.Write(rented, 0, byteCount);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
