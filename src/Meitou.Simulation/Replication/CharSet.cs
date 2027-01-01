using System.Collections.Concurrent;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The encoded units of a list of characters, in slot order: what one send holds of a zone (or of a faction's revealed sneakers, or of the characters
/// an overlay singles out), kept to diff the next send against and to write a keyframe from. The bytes are immutable across sends.
/// Each group holds its units' lengths (varints) and bytes in table order. The one shared unit
/// (<see cref="CharacterUnit.Shared"/>) is not in the blob but in <see cref="Shared"/>.
/// </summary>
internal sealed class CharSet
{
    /// <summary>
    /// A set of no characters.
    /// </summary>
    public static CharSet Empty(UnitTable table) => table.EmptySet;

    /// <summary>
    /// The units the blobs are made of.
    /// </summary>
    public UnitTable Table { get; }

    /// <summary>
    /// The characters, in slot order.
    /// </summary>
    public CharacterId[] Ids { get; }

    /// <summary>
    /// Characters per immutable block. Amortizes array headers in busy zones while a moving character only replaces its own block.
    /// </summary>
    internal const int BlockSize = 4;

    /// <summary>
    /// Byte offset of each character within its block, one entry per group.
    /// </summary>
    internal int[] Starts { get; }

    /// <summary>
    /// Immutable blocks in slot order, one array per group. No block holds a reference to the previous send.
    /// </summary>
    public byte[][] Data { get; }

    /// <summary>
    /// For each character the bytes of the shared unit (null without one).
    /// </summary>
    public byte[]?[]? Shared { get; }

    /// <summary>
    /// The snapshot objects the characters were encoded from; cleared once a newer send supersedes this one so paced clients do not pin old
    /// snapshots in gen2.
    /// </summary>
    CharacterSnapshot[]? _sources;

    /// <summary>
    /// The snapshot objects the characters were encoded from. Public snapshots support identity checks only. The ring may refill a previous
    /// send's objects while the current capture is still intact. Comparing units requires a guarantee that both overlay captures remain intact.
    /// </summary>
    public CharacterSnapshot[] Sources => _sources ?? [];

    /// <summary>
    /// Drops the reference to <see cref="_sources"/> once this set is no longer the immediate previous send (a shared <see cref="Again"/> copy keeps
    /// its own field reference intact).
    /// </summary>
    internal void DetachSources() => _sources = null;

    /// <summary>
    /// Whether the set was made from the set of the publish just before, so a snapshot object in both is the same character unchanged
    /// (<see cref="Sources"/>); a set made without one cannot tell that, as the ring refills snapshot objects.
    /// </summary>
    public bool Continues { get; }

    /// <summary>
    /// A set made by <see cref="CharSetEncoder"/>.
    /// </summary>
    public CharSet(UnitTable table, CharacterId[] ids, int[] starts, byte[][] data, byte[]?[]? shared, CharacterSnapshot[] sources,
        bool continues = false)
    {
        Continues = continues;
        _sources = sources;
        Table = table;
        Ids = ids;
        Starts = starts;
        Data = data;
        Shared = shared;
    }

    /// <summary>
    /// How many characters.
    /// </summary>
    public int Count => Ids.Length;

    /// <summary>
    /// Whether the set holds exactly <paramref name="characters"/>: the same snapshot objects (<see cref="Sources"/>) with the same ids, in the same
    /// order, so a set of them made from this one copies every blob of it in turn.
    /// </summary>
    public bool Holds(IReadOnlyList<CharacterSnapshot> characters)
    {
        if (characters.Count != Count || Sources.Length < Count) return false;

        for (int i = 0; i < Count; i++)
        {
            if (!ReferenceEquals(Sources[i], characters[i]) || Ids[i] != characters[i].Id) return false;
        }

        return true;
    }

    /// <summary>
    /// The set <see cref="CharSetEncoder.Encode"/> makes of this set's own characters from this set (<see cref="Holds"/>): the same ids, blobs,
    /// shared bytes and sources, made from the set just before (<see cref="Continues"/>). It shares this set's arrays, which no set changes.
    /// </summary>
    public CharSet Again() => new(Table, Ids, Starts, Data, Shared, Sources, continues: true);

    /// <summary>
    /// Byte array for one group of character <paramref name="index"/>'s block.
    /// </summary>
    byte[] Block(int index, int group) => Data[index / BlockSize * Table.Groups + group];

    /// <summary>
    /// The framed units of one group of character <paramref name="index"/> (the shared unit not in it).
    /// </summary>
    internal ReadOnlySpan<byte> Blob(int index, int group)
    {
        var block = Block(index, group);
        int start = Starts[index * Table.Groups + group];
        int next = index + 1;
        int end = next == Count || next % BlockSize == 0 ? block.Length : Starts[next * Table.Groups + group];

        return block.AsSpan(start, end - start);
    }

    /// <summary>
    /// Checks the framed units, including both groups on a public or detail stream.
    /// </summary>
    internal bool SameBlob(int index, CharSet other, int otherIndex)
    {
        for (int group = 0; group < Table.Groups; group++)
        {
            if (!Blob(index, group).SequenceEqual(other.Blob(otherIndex, group))) return false;
        }

        return true;
    }

    /// <summary>
    /// Finds each unit's offset within its group's block and its length. The shared unit has a start of -1.
    /// </summary>
    public void Locate(int index, Span<int> starts, Span<int> lengths) => Locate(index, starts, lengths, framed: false);

    /// <summary>
    /// Includes the length prefix for each non-shared unit so the next send can copy the whole frame.
    /// </summary>
    internal void LocateFramed(int index, Span<int> starts, Span<int> lengths) => Locate(index, starts, lengths, framed: true);

    /// <summary>
    /// Each group advances independently, in wire order, from the character's first byte in each block.
    /// </summary>
    void Locate(int index, Span<int> starts, Span<int> lengths, bool framed)
    {
        Span<int> offsets = stackalloc int[2];
        Starts.AsSpan(index * Table.Groups, Table.Groups).CopyTo(offsets);

        for (int u = 0; u < Table.Units.Length; u++)
        {
            if (u == Table.SharedIndex)
            {
                (starts[u], lengths[u]) = (-1, framed ? 0 : Shared![index]!.Length);
                continue;
            }

            int group = Table.GroupOf[u];
            var blob = Block(index, group);
            int frameStart = offsets[group];
            int at = frameStart;
            int length = 0;
            int shift = 0;
            byte b;

            do
            {
                b = blob[at++];
                length |= (b & 0x7F) << shift;
                shift += 7;
            }
            while ((b & 0x80) != 0);

            int start = framed ? frameStart : at;
            offsets[group] = at + length;
            (starts[u], lengths[u]) = (start, offsets[group] - start);
        }
    }

    /// <summary>
    /// The bytes of unit <paramref name="unit"/> of character <paramref name="index"/> once located, including the prefix for framed offsets.
    /// </summary>
    public ReadOnlySpan<byte> Unit(int index, int unit, ReadOnlySpan<int> starts, ReadOnlySpan<int> lengths) =>
        starts[unit] < 0 ? Shared![index] : Block(index, Table.GroupOf[unit]).AsSpan(starts[unit], lengths[unit]);
}

/// <summary>
/// Makes <see cref="CharSet"/>s from snapshots. Each thread has writers of its own, so zones are encoded in parallel.
/// </summary>
internal static class CharSetEncoder
{
    /// <summary>
    /// Scratch for a block, with separate writers for slow and frequently changing units.
    /// </summary>
    [ThreadStatic]
    static WireWriter[]? s_data;

    /// <summary>
    /// One unit's bytes, before its length is known.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_unit;

    /// <summary>
    /// Keeps identical bytes from the previous send. Only consecutive zone publishes can also trust snapshot identity and skip encoding. When
    /// <paramref name="sharedBlobs"/> is supplied for a single group without a shared unit, individual character blobs are cached by snapshot reference
    /// across streams in the same send. When <paramref name="reuseUnits"/> is true (overlay copies still held across consecutive publishes),
    /// individual units whose <see cref="CharacterUnit.Unchanged"/> predicate holds copy their previously framed bytes directly.
    /// </summary>
    public static CharSet Encode(UnitTable table, WireTables tables, IReadOnlyList<CharacterSnapshot> characters,
        CharSet? previous = null, bool consecutive = false, ConcurrentDictionary<CharacterSnapshot, byte[]>? sharedBlobs = null,
        bool reuseUnits = false)
    {
        int count = characters.Count;
        if (count == 0) return CharSet.Empty(table);
        if (previous?.Table != table) previous = null;

        bool hasSources = previous is not null && previous.Sources.Length == previous.Count;
        bool trust = consecutive && hasSources;
        if (trust && previous!.Holds(characters)) return previous.Again();

        bool canReuseUnits = reuseUnits && hasSources && MemberEncoder.TrustReferences && table.HasUnchanged;
        var blobs = table.SharedIndex < 0 && table.Groups == 1 ? sharedBlobs : null;
        var data = s_data ??= [new WireWriter(1024), new WireWriter(1024)];
        var unit = s_unit ??= new WireWriter(1024);
        var ids = IdsOf(characters, previous);
        var aligned = previous?.Count == count ? previous : null;
        int blockCount = (count + CharSet.BlockSize - 1) / CharSet.BlockSize;
        var starts = aligned?.Starts ?? new int[count * table.Groups];
        var blocks = aligned?.Data ?? new byte[blockCount * table.Groups][];
        byte[]?[]? shared = table.SharedIndex < 0 ? null : aligned?.Shared ?? new byte[count][];

        // A per-send seat array is already frozen until the baseline releases it. Public input lists can be reused by the next publish.
        var frozen = reuseUnits ? characters as CharacterSnapshot[] : null;
        var sources = frozen ?? new CharacterSnapshot[count];
        int before = 0;
        int beforeId = 0;

        for (int block = 0; block < blockCount; block++)
        {
            for (int g = 0; g < table.Groups; g++) data[g].Reset();

            int first = block * CharSet.BlockSize;
            int end = Math.Min(count, first + CharSet.BlockSize);
            for (int i = first; i < end; i++) Append(i);

            FinishBlock(block, table.Groups, data, previous, aligned, ref blocks);
        }

        return new CharSet(table, ids, starts, blocks, shared, sources, continues: trust);

        void Append(int i)
        {
            var c = characters[i];
            if (frozen is null) sources[i] = c;

            RecordStarts(i, table.Groups, data, aligned, ref starts);

            int same = trust ? Find(previous!, c, ref before) : -1;
            if (shared is not null)
            {
                var look = same >= 0 ? previous!.Shared![same] : table.Units[table.SharedIndex].Shared!(c);
                MemberEncoder.Set(ref shared, aligned?.Shared, i, look);
            }

            if (same >= 0)
            {
                for (int g = 0; g < table.Groups; g++) data[g].WriteBytes(previous!.Blob(same, g));
                return;
            }

            if (blobs is not null)
            {
                WriteSharedBlob(table, tables, c, data, unit, blobs);
                return;
            }

            int prior = canReuseUnits ? FindId(previous!, c.Id, ref beforeId) : -1;
            EncodeCharacter(table, tables, c, data, unit, previous, prior);
        }
    }

    /// <summary>
    /// Offsets usually survive movement. Copy before the first change so older deltas and keyframes keep their layout.
    /// </summary>
    static void RecordStarts(int character, int groups, WireWriter[] data, CharSet? aligned, ref int[] starts)
    {
        for (int g = 0; g < groups; g++)
        {
            int index = character * groups + g;
            if (starts[index] == data[g].Length) continue;

            if (ReferenceEquals(starts, aligned?.Starts)) starts = (int[])starts.Clone();
            starts[index] = data[g].Length;
        }
    }

    /// <summary>
    /// Retain the immutable bytes of each matching group even when other groups in this block changed.
    /// </summary>
    static void FinishBlock(int block, int groups, WireWriter[] data, CharSet? previous, CharSet? aligned, ref byte[][] blocks)
    {
        for (int g = 0; g < groups; g++)
        {
            int index = block * groups + g;
            var held = previous is not null && index < previous.Data.Length ? previous.Data[index] : null;
            var bytes = held is not null && data[g].Written.SequenceEqual(held) ? held : data[g].ToArray();
            MemberEncoder.Set(ref blocks, aligned?.Data, index, bytes);
        }
    }

    /// <summary>
    /// Appends the cached blob of <paramref name="c"/> from <paramref name="blobs"/>, encoding and storing it on first encounter in this send.
    /// </summary>
    static void WriteSharedBlob(UnitTable table, WireTables tables, CharacterSnapshot c, WireWriter[] data, WireWriter unit,
        ConcurrentDictionary<CharacterSnapshot, byte[]> blobs)
    {
        if (blobs.TryGetValue(c, out var cached))
        {
            data[0].WriteBytes(cached);
            return;
        }

        int start = data[0].Length;
        EncodeCharacter(table, tables, c, data, unit);
        blobs.TryAdd(c, data[0].Written[start..].ToArray());
    }

    /// <summary>
    /// Shares the immutable id list while membership and generations are unchanged.
    /// </summary>
    static CharacterId[] IdsOf(IReadOnlyList<CharacterSnapshot> characters, CharSet? previous)
    {
        if (previous?.Count == characters.Count)
        {
            int same = 0;
            while (same < characters.Count && characters[same].Id == previous.Ids[same]) same++;
            if (same == characters.Count) return previous.Ids;
        }

        var ids = new CharacterId[characters.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = characters[i].Id;

        return ids;
    }

    /// <summary>
    /// Finds a snapshot object carried over from the previous publish in slot order. A reused slot must also match generation.
    /// </summary>
    static int Find(CharSet previous, CharacterSnapshot c, ref int from)
    {
        while (from < previous.Count && previous.Ids[from].Slot < c.Id.Slot) from++;

        return from < previous.Count && previous.Ids[from] == c.Id && ReferenceEquals(previous.Sources[from], c) ? from : -1;
    }

    /// <summary>
    /// Finds a character id carried over from the previous send in slot order (matching slot and generation).
    /// </summary>
    static int FindId(CharSet previous, CharacterId id, ref int from)
    {
        while (from < previous.Count && previous.Ids[from].Slot < id.Slot) from++;

        return from < previous.Count && previous.Ids[from] == id ? from : -1;
    }

    /// <summary>
    /// Appends each unit to its group, copying framed bytes directly from <paramref name="previous"/> when the earlier snapshot is available
    /// and <see cref="CharacterUnit.Unchanged"/> matches.
    /// </summary>
    static void EncodeCharacter(UnitTable table, WireTables tables, CharacterSnapshot c, WireWriter[] groups, WireWriter unit,
        CharSet? previous = null, int prior = -1)
    {
        var units = table.Units;
        int count = prior < 0 ? 0 : units.Length;
        Span<int> starts = stackalloc int[count];
        Span<int> lengths = stackalloc int[count];
        if (prior >= 0) previous!.LocateFramed(prior, starts, lengths);

        for (int u = 0; u < units.Length; u++)
        {
            if (u == table.SharedIndex) continue;

            var data = groups[table.GroupOf[u]];
            var def = units[u];
            if (def.IsDefault is { } isDefault && isDefault(c))
            {
                data.WriteBytes(table.FramedDefaultOf(u));
                continue;
            }

            if (prior >= 0 && def.Unchanged is { } unchanged && unchanged(c, previous!.Sources[prior]))
            {
                data.WriteBytes(previous!.Unit(prior, u, starts, lengths));
                continue;
            }

            unit.Reset();
            table.WriteUnit(u, unit, c, tables);
            data.WriteVarUInt((ulong)unit.Length);
            data.WriteBytes(unit.Written);
        }
    }
}
