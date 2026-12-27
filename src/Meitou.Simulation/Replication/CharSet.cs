using System.Collections.Concurrent;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The encoded units of a list of characters, in slot order: what one send holds of a zone (or of a faction's revealed sneakers, or of the characters
/// an overlay singles out), kept to diff the next send against and to write a keyframe from. The bytes are immutable across sends.
/// A character's blob is each unit's length (a varint) and bytes in table order. The one shared unit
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
    /// Byte offset of each character within its block.
    /// </summary>
    internal int[] Starts { get; }

    /// <summary>
    /// Immutable blocks in slot order. No block holds a reference to the previous send.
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
    /// send's objects while the current capture is still intact. Only per-send overlay copies remain safe to read for unit comparisons.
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
    /// The blob of character <paramref name="index"/> (the shared unit not in it).
    /// </summary>
    public ReadOnlySpan<byte> Blob(int index)
    {
        var block = Data[index / BlockSize];
        int next = index + 1;
        int end = next == Count || next % BlockSize == 0 ? block.Length : Starts[next];

        return block.AsSpan(Starts[index], end - Starts[index]);
    }

    /// <summary>
    /// Finds where each unit of character <paramref name="index"/> is: its start in the block and its length (the shared unit has the length of
    /// its own bytes and a start of -1).
    /// </summary>
    public void Locate(int index, Span<int> starts, Span<int> lengths)
    {
        var blob = Data[index / BlockSize];
        int at = Starts[index];

        for (int u = 0; u < Table.Units.Length; u++)
        {
            if (u == Table.SharedIndex)
            {
                (starts[u], lengths[u]) = (-1, Shared![index]!.Length);
                continue;
            }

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

            (starts[u], lengths[u]) = (at, length);
            at += length;
        }
    }

    /// <summary>
    /// The bytes of unit <paramref name="unit"/> of character <paramref name="index"/> once <see cref="Locate"/> found them.
    /// </summary>
    public ReadOnlySpan<byte> Unit(int index, int unit, ReadOnlySpan<int> starts, ReadOnlySpan<int> lengths) =>
        starts[unit] < 0 ? Shared![index] : Data[index / BlockSize].AsSpan(starts[unit], lengths[unit]);

    /// <summary>
    /// Finds the framed (varint length prefix plus payload) span of each non-shared unit of character <paramref name="index"/> inside its block.
    /// </summary>
    public void LocateFramed(int index, Span<int> starts, Span<int> lengths)
    {
        var blob = Data[index / BlockSize];
        int at = Starts[index];

        for (int u = 0; u < Table.Units.Length; u++)
        {
            if (u == Table.SharedIndex)
            {
                (starts[u], lengths[u]) = (-1, 0);
                continue;
            }

            int frameStart = at;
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

            at += length;
            (starts[u], lengths[u]) = (frameStart, at - frameStart);
        }
    }

    /// <summary>
    /// The framed (length-prefixed) bytes of non-shared unit <paramref name="unit"/> of character <paramref name="index"/> once
    /// <see cref="LocateFramed"/> found them.
    /// </summary>
    public ReadOnlySpan<byte> FramedUnit(int index, int unit, ReadOnlySpan<int> starts, ReadOnlySpan<int> lengths) =>
        Data[index / BlockSize].AsSpan(starts[unit], lengths[unit]);
}

/// <summary>
/// Makes <see cref="CharSet"/>s from snapshots. Each thread has writers of its own, so zones are encoded in parallel.
/// </summary>
internal static class CharSetEncoder
{
    /// <summary>
    /// Scratch for one block of character blobs.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_data;

    /// <summary>
    /// One unit's bytes, before its length is known.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_unit;

    /// <summary>
    /// Keeps identical bytes from the previous send. Only consecutive zone publishes can also trust snapshot identity and skip encoding. When
    /// <paramref name="sharedBlobs"/> is supplied for a table without a shared unit, individual character blobs are cached by snapshot reference
    /// across streams in the same send. When <paramref name="reuseUnits"/> is true (for per-send overlay copies not stored in the snapshot ring),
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
        var blobs = table.SharedIndex < 0 ? sharedBlobs : null;
        var data = s_data ??= new WireWriter(1024);
        var unit = s_unit ??= new WireWriter(1024);
        var ids = IdsOf(characters, previous);
        var starts = previous?.Count == count ? previous.Starts : new int[count];
        var blocks = new byte[(count + CharSet.BlockSize - 1) / CharSet.BlockSize][];
        byte[]?[]? shared = table.SharedIndex < 0 ? null : new byte[count][];
        var sources = new CharacterSnapshot[count];
        int before = 0;
        int beforeId = 0;

        for (int block = 0; block < blocks.Length; block++) blocks[block] = EncodeBlock(block);

        return new CharSet(table, ids, starts, blocks, shared, sources, continues: trust);

        byte[] EncodeBlock(int block)
        {
            data.Reset();
            int first = block * CharSet.BlockSize;
            int end = Math.Min(count, first + CharSet.BlockSize);
            for (int i = first; i < end; i++)
            {
                var c = characters[i];
                sources[i] = c;

                // Offsets usually survive movement. Copy before the first change so older deltas and keyframes keep their layout.
                if (starts[i] != data.Length)
                {
                    if (ReferenceEquals(starts, previous?.Starts)) starts = (int[])starts.Clone();
                    starts[i] = data.Length;
                }

                int same = trust ? Find(previous!, c, ref before) : -1;
                if (same >= 0)
                {
                    data.WriteBytes(previous!.Blob(same));
                    if (shared is not null) shared[i] = previous.Shared![same];
                }
                else if (blobs is not null)
                {
                    WriteSharedBlob(table, tables, c, data, unit, blobs);
                }
                else if (canReuseUnits && FindId(previous!, c.Id, ref beforeId) is >= 0 and var prevIdx)
                {
                    EncodeCharacterWithReuse(table, tables, c, previous!, prevIdx, data, unit, shared, i);
                }
                else
                {
                    EncodeCharacter(table, tables, c, data, unit, shared, i);
                }
            }

            var held = previous is not null && block < previous.Data.Length ? previous.Data[block] : null;
            return held is not null && data.Written.SequenceEqual(held) ? held : data.ToArray();
        }
    }

    /// <summary>
    /// Appends the cached blob of <paramref name="c"/> from <paramref name="blobs"/>, encoding and storing it on first encounter in this send.
    /// </summary>
    static void WriteSharedBlob(UnitTable table, WireTables tables, CharacterSnapshot c, WireWriter data, WireWriter unit,
        ConcurrentDictionary<CharacterSnapshot, byte[]> blobs)
    {
        if (blobs.TryGetValue(c, out var cached))
        {
            data.WriteBytes(cached);
            return;
        }

        int start = data.Length;
        EncodeCharacter(table, tables, c, data, unit, null, 0);
        blobs.TryAdd(c, data.Written[start..].ToArray());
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
    /// Appends the blob of one character, copying framed unit bytes directly from <paramref name="previous"/> at <paramref name="prevIdx"/> whenever
    /// a unit's <see cref="CharacterUnit.Unchanged"/> predicate matches the previous send's snapshot.
    /// </summary>
    static void EncodeCharacterWithReuse(UnitTable table, WireTables tables, CharacterSnapshot c, CharSet previous, int prevIdx, WireWriter data,
        WireWriter unit, byte[]?[]? shared, int index)
    {
        var units = table.Units;
        int sharedIndex = table.SharedIndex;
        var prevSnap = previous.Sources[prevIdx];
        Span<int> prevStarts = stackalloc int[units.Length];
        Span<int> prevLengths = stackalloc int[units.Length];
        previous.LocateFramed(prevIdx, prevStarts, prevLengths);

        for (int u = 0; u < units.Length; u++)
        {
            if (u == sharedIndex)
            {
                shared![index] = units[u].Shared!(c);
                continue;
            }

            var def = units[u];
            if (def.IsDefault is { } isDefault && isDefault(c))
            {
                data.WriteBytes(table.FramedDefaultOf(u));
                continue;
            }

            if (def.Unchanged is { } unchanged && unchanged(c, prevSnap))
            {
                data.WriteBytes(previous.FramedUnit(prevIdx, u, prevStarts, prevLengths));
                continue;
            }

            unit.Reset();
            table.WriteUnit(u, unit, c, tables);
            data.WriteVarUInt((ulong)unit.Length);
            data.WriteBytes(unit.Written);
        }
    }

    /// <summary>
    /// Appends the blob of one character (and sets its shared bytes).
    /// </summary>
    static void EncodeCharacter(UnitTable table, WireTables tables, CharacterSnapshot c, WireWriter data, WireWriter unit, byte[]?[]? shared, int index)
    {
        var units = table.Units;
        int sharedIndex = table.SharedIndex;
        for (int u = 0; u < units.Length; u++)
        {
            if (u == sharedIndex)
            {
                shared![index] = units[u].Shared!(c);
                continue;
            }

            if (units[u].IsDefault is { } isDefault && isDefault(c))
            {
                data.WriteBytes(table.FramedDefaultOf(u));
                continue;
            }

            unit.Reset();
            table.WriteUnit(u, unit, c, tables);
            data.WriteVarUInt((ulong)unit.Length);
            data.WriteBytes(unit.Written);
        }
    }
}
