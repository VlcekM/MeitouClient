using System.Collections.ObjectModel;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A machine's changing values (rotation, power, production) usually touch a few short runs in the encoded record. Compare the exact wire
/// bytes so quantisation, optional fields and new members need no second schema. Full records and moves retain the normal list format.
/// </summary>
internal static class MachineDelta
{
    /// <summary>
    /// Bound both retained bytes and the work one small patch can request. Larger records always travel whole.
    /// </summary>
    internal const int MaxLength = 2048;

    /// <summary>
    /// Scratch for a candidate patch, separate from the element list currently being written.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_patch;

    /// <summary>
    /// Writes a patch only if it beats a literal. Each run has a gap from the preceding end and a length of one to eight, packed into
    /// one varint. Zero ends the patch. The source refers to the client's actual baseline, including on a rebased send.
    /// </summary>
    internal static bool TryWrite(WireWriter writer, byte[][] previous, int index, ReadOnlySpan<byte> current)
    {
        var before = previous[index].AsSpan();
        if (current.Length > MaxLength || current.Length != before.Length) return false;

        var patch = s_patch ??= new WireWriter(256);
        patch.Reset();
        int offset = 0;
        while (offset < current.Length)
        {
            int gap = current[offset..].CommonPrefixLength(before[offset..]);
            offset += gap;
            if (offset == current.Length) break;

            int length = RunLength(before[offset..], current[offset..]);
            patch.WriteVarUInt((ulong)((gap << 3) + length));
            patch.WriteBytes(current.Slice(offset, length));

            // Allow one terminator and up to four extra bytes for the source varint.
            if (patch.Length + 5 >= current.Length) return false;

            offset += length;
        }

        if (patch.Length == 0) return false;

        writer.WriteVarUInt((ulong)previous.Length + 1);
        writer.WriteBytes(patch.Written);
        writer.WriteByte(0);
        return true;
    }

    /// <summary>
    /// Keep a single matching byte between differences when it costs no more than opening another run.
    /// </summary>
    static int RunLength(ReadOnlySpan<byte> before, ReadOnlySpan<byte> current)
    {
        int length = 1;
        for (int i = 1; i < Math.Min(current.Length, 8); i++)
        {
            if (before[i] != current[i]) length = i + 1;
            else if (i > length) break;
        }

        return length;
    }

    /// <summary>
    /// Applies strictly forward runs, all bounded by the previous record. Never modifies bytes held by a previous frame or another slot.
    /// </summary>
    internal static byte[] Apply(WireReader reader, byte[] before)
    {
        var bytes = (byte[])before.Clone();
        int offset = 0;
        while (true)
        {
            ulong header = reader.ReadVarUInt();
            if (header == 0) return bytes;

            if (header > MaxLength * 8) throw new WireException("Machine patch gap exceeds record limit.");

            int length = ((int)(header - 1) & 7) + 1;
            offset += (int)(header - 1) >> 3;
            if (offset + length > bytes.Length) throw new WireException("Machine patch exceeds its baseline.");

            reader.ReadBytes(length).CopyTo(bytes.AsSpan(offset));
            offset += length;
        }
    }
}

/// <summary>
/// The machine objects of one held list and the wire representation each was decoded from. Unchanged and moved records share their bytes
/// with the previous list. A keyframe starts with no baseline.
/// </summary>
internal sealed class MachineBaseline : ReadOnlyCollection<object>
{
    /// <summary>
    /// Exact bytes per slot, null for a record too large to patch.
    /// </summary>
    readonly byte[]?[] _records;

    /// <summary>
    /// Starts with the previous list's surviving prefix, just like the decoded elements.
    /// </summary>
    internal MachineBaseline(object[] machines, MachineBaseline? before) : base(machines)
    {
        _records = new byte[machines.Length][];
        if (before is not null) Array.Copy(before._records, _records, Math.Min(before.Count, Count));
    }

    /// <summary>
    /// Keeps the bytes of a literal after reading it, including its final alignment padding.
    /// </summary>
    internal void Remember(WireReader reader, int remaining, int index) =>
        _records[index] = remaining - reader.Remaining <= MachineDelta.MaxLength ? reader.CopyConsumed(remaining) : null;

    /// <summary>
    /// A moved element takes its wire bytes along.
    /// </summary>
    internal void Move(MachineBaseline before, int from, int index) => _records[index] = before._records[from];

    /// <summary>
    /// Reconstructs and reads one complete machine through the same codec as a literal.
    /// </summary>
    internal object Patch(WireReader reader, ElementShape shape, MachineBaseline before, int index)
    {
        if (index >= before.Count || before._records[index] is not { } baseline) throw new WireException("Missing machine baseline.");

        var bytes = MachineDelta.Apply(reader, baseline);
        var record = reader.RecordReader;
        record.Reset(bytes);
        record.Strict = reader.Strict;
        record.Records = reader.Records;

        var machine = shape.Read(record);
        if (!record.IsAtEnd) throw new WireException("Trailing data in patched machine.");

        _records[index] = bytes;
        return machine;
    }
}
