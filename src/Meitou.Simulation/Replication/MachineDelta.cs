using System.Collections.ObjectModel;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A machine source one past the previous count carries a byte patch against that place.
/// </summary>
internal static class MachineDelta
{
    /// <summary>
    /// Writes a patch only if it beats a literal. The source refers to the client's actual baseline, including on a rebased send.
    /// </summary>
    internal static bool TryWrite(WireWriter writer, ReadOnlySpan<byte> previousItem, int previousCount, ReadOnlySpan<byte> current) =>
        ByteRunPatch.TryWrite(writer, previousItem, current, (ulong)previousCount + 1, literalMarker: 0);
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
        _records[index] = remaining - reader.Remaining <= ByteRunPatch.MaxLength ? reader.CopyConsumed(remaining) : null;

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

        var bytes = ByteRunPatch.Apply(reader, baseline);
        var machine = shape.ReadExact(reader.ReadRecord(bytes));

        _records[index] = bytes;
        return machine;
    }
}
