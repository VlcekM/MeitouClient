namespace Meitou.Simulation.Replication;

/// <summary>
/// A lossless patch of a record's encoded bytes. Each run has a gap from the preceding end and a length of one to eight, packed into a varint.
/// Zero ends a run sequence. A leading zero introduces a variable-length splice for list and panel records.
/// </summary>
internal static class ByteRunPatch
{
    /// <summary>
    /// Bound both retained bytes and the work one small patch can request. Larger records always travel whole.
    /// </summary>
    internal const int MaxLength = 2048;

    /// <summary>
    /// Scratch for a candidate patch, separate from the record list currently being written.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_patch;

    /// <summary>
    /// Writes a patch only if it beats a literal, including the two forms' markers and the patch terminator.
    /// </summary>
    internal static bool TryWrite(WireWriter writer, ReadOnlySpan<byte> before, ReadOnlySpan<byte> current, ulong patchMarker, ulong literalMarker)
    {
        if (current.Length > MaxLength || before.Length > MaxLength) return false;

        int budget = current.Length + WireWriter.VarUIntLength(literalMarker) - WireWriter.VarUIntLength(patchMarker);
        if (current.Length != before.Length) return TrySplice(writer, before, current, patchMarker, budget);

        // Reserve the zero terminator. Even the shortest run takes a header and one byte.
        int limit = budget - 1;
        if (limit <= 2) return false;

        var patch = s_patch ??= new WireWriter(256);
        patch.Reset();

        if (!BuildRuns(patch, before, current, limit)) return false;

        writer.WriteVarUInt(patchMarker);
        writer.WriteBytes(patch.Written);
        writer.WriteByte(0);

        return true;
    }

    /// <summary>
    /// Writes replacement runs as long as their combined size stays below <paramref name="limit"/>.
    /// </summary>
    static bool BuildRuns(WireWriter patch, ReadOnlySpan<byte> before, ReadOnlySpan<byte> current, int limit)
    {
        int offset = 0;
        while (offset < current.Length)
        {
            int gap = current[offset..].CommonPrefixLength(before[offset..]);
            offset += gap;
            if (offset == current.Length) break;

            int length = RunLength(before[offset..], current[offset..]);
            patch.WriteVarUInt((ulong)((gap << 3) + length));
            patch.WriteBytes(current.Slice(offset, length));
            if (patch.Length >= limit) return false;

            offset += length;
        }

        return patch.Length != 0;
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
    /// Applies a splice or fixed-length runs without modifying the previous record shared by other frames and slots.
    /// </summary>
    internal static byte[] Apply(WireReader reader, byte[] before)
    {
        if (before.Length > MaxLength) throw new WireException("Patch baseline exceeds record limit.");

        ulong first = reader.ReadVarUInt();
        if (first == 0) return ReadSplice(reader, before);

        var bytes = new byte[before.Length];
        ApplyRuns(reader, before, bytes, first);
        return bytes;
    }

    /// <summary>
    /// Reconstructs the record in caller-provided storage and returns its length.
    /// </summary>
    internal static int Apply(WireReader reader, ReadOnlySpan<byte> before, Span<byte> destination)
    {
        ulong first = reader.ReadVarUInt();
        if (first == 0) throw new WireException("Expected a fixed-length record patch.");

        return ApplyRuns(reader, before, destination, first);
    }

    /// <summary>
    /// Copies the baseline and replaces each nonoverlapping run until its zero terminator.
    /// </summary>
    static int ApplyRuns(WireReader reader, ReadOnlySpan<byte> before, Span<byte> destination, ulong header)
    {
        if (before.Length > MaxLength || before.Length > destination.Length)
            throw new WireException("Patch baseline exceeds record limit.");

        var bytes = destination[..before.Length];
        before.CopyTo(bytes);

        int offset = 0;
        while (header != 0)
        {
            if (header > MaxLength * 8) throw new WireException("Patch gap exceeds record limit.");

            int length = ((int)(header - 1) & 7) + 1;
            offset += (int)(header - 1) >> 3;
            if (offset + length > bytes.Length) throw new WireException("Patch exceeds its baseline.");

            reader.ReadBytes(length).CopyTo(bytes[offset..]);
            offset += length;
            header = reader.ReadVarUInt();
        }

        return bytes.Length;
    }

    /// <summary>
    /// For a record that changed length, reuse the longest matching ends and send the middle literally. A leading zero distinguishes
    /// the splice from a nonempty sequence of fixed-length runs.
    /// </summary>
    static bool TrySplice(WireWriter writer, ReadOnlySpan<byte> before, ReadOnlySpan<byte> current, ulong marker, int budget)
    {
        int prefix = current.CommonPrefixLength(before);
        int limit = Math.Min(current.Length, before.Length) - prefix;
        int suffix = 0;
        while (suffix < limit && current[^(suffix + 1)] == before[^(suffix + 1)]) suffix++;

        var middle = current[prefix..^suffix];
        int header = 1 + WireWriter.VarUIntLength((ulong)prefix) + WireWriter.VarUIntLength((ulong)suffix)
            + WireWriter.VarUIntLength((ulong)middle.Length);
        if (header + middle.Length >= budget) return false;

        writer.WriteVarUInt(marker);
        writer.WriteByte(0);
        writer.WriteVarUInt((ulong)prefix);
        writer.WriteVarUInt((ulong)suffix);
        writer.WriteVarUInt((ulong)middle.Length);
        writer.WriteBytes(middle);
        return true;
    }

    /// <summary>
    /// Copy disjoint ends from the immutable baseline. Bound each length before converting it or allocating the new record.
    /// </summary>
    static byte[] ReadSplice(WireReader reader, ReadOnlySpan<byte> before)
    {
        ulong prefix = reader.ReadVarUInt();
        ulong suffix = reader.ReadVarUInt();
        ulong middle = reader.ReadVarUInt();
        if (prefix > (ulong)before.Length || suffix > (ulong)before.Length - prefix || middle > MaxLength - prefix - suffix)
        {
            throw new WireException("Record splice exceeds its baseline or size limit.");
        }

        var literal = reader.ReadBytes((int)middle);
        var bytes = new byte[(int)(prefix + middle + suffix)];
        before[..(int)prefix].CopyTo(bytes);
        literal.CopyTo(bytes.AsSpan((int)prefix));
        before[^(int)suffix..].CopyTo(bytes.AsSpan((int)(prefix + middle)));

        return bytes;
    }
}
