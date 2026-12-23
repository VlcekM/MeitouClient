namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes a <see cref="CharSet"/> as a change from the previous send's (or whole, as a keyframe) and applies one to a replica's characters
/// (docs/replication.md "Zone chunks and overlays"). The layout: the number of characters that left, each as a slot gap (varint) and a generation
/// (zigzag varint); the number of records, each a header of slot gap and an enter bit (varint), the generation (zigzag varint), the mask of units
/// that follow (varint) and those units' bytes. An entering character's mask lists the units that differ from a default snapshot, a changed
/// character's the units whose bytes differ from the previous send's.
/// </summary>
internal static class CharSetCodec
{
    /// <summary>
    /// Shared empty character delta bytes (zero leaves, zero records).
    /// </summary>
    static readonly byte[] EmptyCharacters = [0, 0];

    /// <summary>
    /// The writers the two sections of a delta are made in, one pair for each thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_left;

    /// <summary>
    /// The writer of the records section.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_records;

    /// <summary>
    /// The writer used to assemble the combined delta payload, one per thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_all;

    #region Writing

    /// <summary>
    /// What changed from <paramref name="previous"/> (null: nothing before) to <paramref name="current"/>; empty when nothing did.
    /// <paramref name="rebased"/>: <paramref name="previous"/> is an older send's set than the one <paramref name="current"/> was encoded after, so
    /// a character that is the same snapshot object in both is compared by its bytes (the ring has refilled such objects since).
    /// </summary>
    public static byte[] WriteDelta(CharSet? previous, CharSet current, bool rebased = false)
    {
        var all = s_all ??= new WireWriter(8192);
        all.Reset();
        return WriteDeltaInto(previous, current, all, rebased) ? all.ToArray() : [];
    }

    /// <summary>
    /// Writes what changed from <paramref name="previous"/> (null: nothing before) to <paramref name="current"/> directly into
    /// <paramref name="destination"/>, avoiding an intermediate byte array copy; returns false (writing nothing) when unchanged.
    /// </summary>
    public static bool WriteDeltaInto(CharSet? previous, CharSet current, WireWriter destination, bool rebased = false)
    {
        // CharSet.Again shares all three immutable arrays, including across a rebased send.
        if (previous is not null && ReferenceEquals(previous.Ids, current.Ids)
            && ReferenceEquals(previous.Data, current.Data) && ReferenceEquals(previous.Shared, current.Shared))
        {
            return false;
        }

        var left = s_left ??= new WireWriter(1024);
        var records = s_records ??= new WireWriter(8192);
        left.Reset();
        records.Reset();

        var (leftCount, recordCount) = Merge(previous, current, !rebased && current.Continues, left, records);
        if (leftCount == 0 && recordCount == 0) return false;

        destination.WriteVarUInt((ulong)leftCount);
        destination.WriteBytes(left.Written);
        destination.WriteVarUInt((ulong)recordCount);
        destination.WriteBytes(records.Written);
        return true;
    }

    /// <summary>
    /// Writes <paramref name="current"/> whole directly into <paramref name="destination"/> (zero leaves and zero records when empty).
    /// </summary>
    public static void WriteKeyframeInto(CharSet current, WireWriter destination)
    {
        if (!WriteDeltaInto(null, current, destination)) destination.WriteBytes(EmptyCharacters);
    }

    /// <summary>
    /// <paramref name="current"/> whole: every character enters.
    /// </summary>
    public static byte[] WriteKeyframe(CharSet current) => WriteDelta(null, current) is { Length: > 0 } bytes ? bytes : EmptyDelta();

    /// <summary>
    /// A delta of no leaves and no records.
    /// </summary>
    static byte[] EmptyDelta() => EmptyCharacters;

    /// <summary>
    /// Walks the two sets (both in slot order) and writes the leaves and the records; <paramref name="trustSources"/>: a character that is the same
    /// snapshot object in both is unchanged.
    /// </summary>
    static (int Left, int Records) Merge(CharSet? previous, CharSet current, bool trustSources, WireWriter left, WireWriter records)
    {
        int leftCount = 0, recordCount = 0;
        int p = 0, c = 0;
        int pn = previous?.Count ?? 0, cn = current.Count;
        int leftSlot = 0, recordSlot = 0;
        Span<int> pStarts = stackalloc int[64], pLengths = stackalloc int[64], cStarts = stackalloc int[64], cLengths = stackalloc int[64];

        while (p < pn || c < cn)
        {
            int order = p >= pn ? 1 : c >= cn ? -1 : Compare(previous!.Ids[p], current.Ids[c]);

            if (order < 0)
            {
                WriteLeave(left, previous!.Ids[p++], ref leftSlot);
                leftCount++;
            }
            else if (order > 0)
            {
                WriteEnter(records, current, c++, ref recordSlot, cStarts, cLengths);
                recordCount++;
            }
            else if (WriteChange(records, previous!, p++, current, c++, trustSources, ref recordSlot, pStarts, pLengths, cStarts, cLengths))
            {
                recordCount++;
            }
        }

        return (leftCount, recordCount);
    }

    /// <summary>
    /// Orders ids by slot, then generation.
    /// </summary>
    static int Compare(CharacterId a, CharacterId b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.Generation.CompareTo(b.Generation);

    /// <summary>
    /// Writes a character that left: its slot as a gap from the last one written, and its generation.
    /// </summary>
    static void WriteLeave(WireWriter w, CharacterId id, ref int lastSlot)
    {
        w.WriteVarUInt((ulong)(id.Slot - lastSlot));
        w.WriteVarInt(id.Generation);
        lastSlot = id.Slot;
    }

    /// <summary>
    /// Writes the record of a character that enters: the units that are not what a default snapshot holds.
    /// </summary>
    static void WriteEnter(WireWriter w, CharSet set, int index, ref int lastSlot, Span<int> starts, Span<int> lengths)
    {
        var table = set.Table;
        set.Locate(index, starts, lengths);

        ulong mask = 0;
        for (int u = 0; u < table.Units.Length; u++)
        {
            if (!set.Unit(index, u, starts, lengths).SequenceEqual(table.DefaultOf(u))) mask |= 1UL << u;
        }

        WriteHeader(w, set.Ids[index], enter: true, mask, ref lastSlot);
        WriteUnits(w, set, index, mask, starts, lengths);
    }

    /// <summary>
    /// Writes the record of a character in both sets if any of its units differ; returns whether one was written.
    /// </summary>
    static bool WriteChange(WireWriter w, CharSet previous, int p, CharSet current, int c, bool trustSources, ref int lastSlot,
        Span<int> beforeStarts, Span<int> beforeLengths, Span<int> afterStarts, Span<int> afterLengths)
    {
        if (trustSources && ReferenceEquals(previous.Sources[p], current.Sources[c]) && previous.Ids[p] == current.Ids[c]) return false;
        if ((current.Table.SharedIndex < 0 || ReferenceEquals(previous.Shared![p], current.Shared![c]))
            && previous.Blob(p).SequenceEqual(current.Blob(c)))
        {
            return false;
        }

        previous.Locate(p, beforeStarts, beforeLengths);
        current.Locate(c, afterStarts, afterLengths);

        ulong mask = 0;
        for (int u = 0; u < current.Table.Units.Length; u++)
        {
            if (u == current.Table.SharedIndex && ReferenceEquals(previous.Shared![p], current.Shared![c])) continue;

            var was = previous.Unit(p, u, beforeStarts, beforeLengths);
            var now = current.Unit(c, u, afterStarts, afterLengths);
            if (!was.SequenceEqual(now)) mask |= 1UL << u;
        }

        if (mask == 0) return false;

        WriteHeader(w, current.Ids[c], enter: false, mask, ref lastSlot);
        WriteChanges(w, previous, p, beforeStarts, beforeLengths, current, c, afterStarts, afterLengths, mask);
        return true;
    }

    /// <summary>
    /// Writes a record's header.
    /// </summary>
    static void WriteHeader(WireWriter w, CharacterId id, bool enter, ulong mask, ref int lastSlot)
    {
        w.WriteVarUInt(((ulong)(id.Slot - lastSlot) << 1) | (enter ? 1UL : 0));
        w.WriteVarInt(id.Generation);
        w.WriteVarUInt(mask);
        lastSlot = id.Slot;
    }

    /// <summary>
    /// Writes the units of <paramref name="mask"/> of a character that is in both sets: a unit of a collection as the elements that changed, the others
    /// whole.
    /// </summary>
    static void WriteChanges(WireWriter w, CharSet previous, int p, ReadOnlySpan<int> beforeStarts, ReadOnlySpan<int> beforeLengths,
        CharSet current, int c, ReadOnlySpan<int> afterStarts, ReadOnlySpan<int> afterLengths, ulong mask)
    {
        for (int u = 0; u < current.Table.Units.Length; u++)
        {
            if ((mask & (1UL << u)) == 0) continue;

            var now = current.Unit(c, u, afterStarts, afterLengths);

            if (current.Table.Units[u].Delta is { } delta) delta.Write(previous.Unit(p, u, beforeStarts, beforeLengths), now, w);
            else w.WriteBytes(now);

        }
    }

    /// <summary>
    /// Writes the bytes of the units of <paramref name="mask"/>.
    /// </summary>
    static void WriteUnits(WireWriter w, CharSet set, int index, ulong mask, ReadOnlySpan<int> starts, ReadOnlySpan<int> lengths)
    {
        for (int u = 0; u < set.Table.Units.Length; u++)
        {
            if ((mask & (1UL << u)) != 0) w.WriteBytes(set.Unit(index, u, starts, lengths));
        }
    }

    #endregion

    #region Reading

    /// <summary>
    /// Applies bytes <see cref="WriteDelta"/> or <see cref="WriteKeyframe"/> made to a replica's characters: a character that leaves is removed, one
    /// that enters is made from a default snapshot. Changes update the private holders of <paramref name="owner"/> in place. Standalone callers get
    /// a copy of each changed character. Throws <see cref="WireException"/> for a character that is not held and is not entering.
    /// </summary>
    public static void Apply(WireReader r, UnitTable table, WireTables tables, Dictionary<CharacterId, CharacterSnapshot> characters,
        ReplicaCharacters? owner = null)
    {
        int leftCount = r.ReadCount(16);
        int lastSlot = 0;

        for (int i = 0; i < leftCount; i++)
        {
            lastSlot += (int)r.ReadVarUInt();
            characters.Remove(new CharacterId(lastSlot, (int)r.ReadVarInt()));
        }

        int recordCount = r.ReadCount(24);
        lastSlot = 0;

        for (int i = 0; i < recordCount; i++) ApplyRecord(r, table, tables, characters, owner, ref lastSlot);
    }

    /// <summary>
    /// Applies one record.
    /// </summary>
    static void ApplyRecord(WireReader r, UnitTable table, WireTables tables, Dictionary<CharacterId, CharacterSnapshot> characters,
        ReplicaCharacters? owner, ref int lastSlot)
    {
        ulong header = r.ReadVarUInt();
        lastSlot += (int)(header >> 1);
        var id = new CharacterId(lastSlot, (int)r.ReadVarInt());
        ulong mask = r.ReadVarUInt();

        bool enters = (header & 1) != 0;
        CharacterSnapshot character;
        if (enters)
        {
            character = new CharacterSnapshot { Id = id };
        }
        else
        {
            if (!characters.TryGetValue(id, out var held)) throw new WireException("A record changes character " + id + ", which is not held.");

            owner?.Invalidate(id, held);
            character = owner is null ? held.Copy() : held;
        }

        table.ReadUnits(r, mask, character, tables, enters);
        if (enters || owner is null) characters[id] = character;
    }

    #endregion
}
