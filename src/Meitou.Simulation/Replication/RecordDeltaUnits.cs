namespace Meitou.Simulation.Replication;

/// <summary>
/// Character units of nullable records whose codec reproduces the same bytes from a decoded value. Keyframes and enters carry their ordinary
/// value. A change carries a literal or byte runs against the client's held record, including when a send is rebased.
/// </summary>
internal static class RecordDeltaUnits
{
    /// <summary>
    /// A change that carries a complete value, including null.
    /// </summary>
    const ulong Literal = 0;

    /// <summary>
    /// A change that patches a previously held value.
    /// </summary>
    const ulong Patch = 1;

    /// <summary>
    /// Scratch for re-encoding a held value.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_baseline;

    /// <summary>
    /// Scratch for the patched result, decoded before the next change.
    /// </summary>
    [ThreadStatic]
    static byte[]? s_result;

    /// <summary>
    /// A unit of one nullable record member, with an optional bit-exact <paramref name="same"/> comparator for per-unit framed byte reuse.
    /// </summary>
    internal static CharacterUnit Of<T>(string name, Func<CharacterSnapshot, T?> get, Action<CharacterSnapshot, T?> set,
        Func<T, T, bool>? same = null) where T : struct
    {
        var codec = WireCodecs.For<T?>();

        return new CharacterUnit
        {
            Name = name,
            Members = [name],
            Write = (w, c, _) => codec.Write(w, get(c)),
            Read = (r, c, _) => set(c, codec.Read(r)),
            Copy = (from, to) => set(to, get(from)),
            IsDefault = c => get(c) is null,
            Unchanged = same is null
                ? null
                : (a, b) =>
                {
                    var va = get(a);
                    var vb = get(b);
                    return va is null ? vb is null : vb is not null && same(va.Value, vb.Value);
                },
            Delta = new UnitDelta(WriteChange, (r, c, _) => set(c, ReadChange(r, codec, get(c)))),
        };
    }

    /// <summary>
    /// Compares the exact encoded units from the two sends. Changes in length and transitions to or from null carry the current value whole.
    /// </summary>
    static void WriteChange(ReadOnlySpan<byte> before, ReadOnlySpan<byte> current, WireWriter writer)
    {
        if (before.Length == current.Length && before.Length > 1 && ByteRunPatch.TryWrite(writer, before, current, Patch, Literal)) return;

        writer.WriteVarUInt(Literal);
        writer.WriteBytes(current);
    }

    /// <summary>
    /// Reads a complete record or reconstructs it from the receiver's actual held value.
    /// </summary>
    static T? ReadChange<T>(WireReader reader, WireCodec<T?> codec, T? held) where T : struct
    {
        ulong marker = reader.ReadVarUInt();
        if (marker == Literal) return codec.Read(reader);

        if (marker != Patch || held is null) throw new WireException("Invalid character record patch or missing baseline.");

        var baseline = s_baseline ??= new WireWriter(32);
        baseline.Reset();
        codec.Write(baseline, held);

        var bytes = s_result ??= new byte[ByteRunPatch.MaxLength];
        int length = ByteRunPatch.Apply(reader, baseline.Written, bytes);

        var record = reader.ReadRecord(bytes, 0, length);
        var result = codec.Read(record);
        if (!record.IsAtEnd || result is null) throw new WireException("Invalid data in patched character record.");

        return result;
    }
}
