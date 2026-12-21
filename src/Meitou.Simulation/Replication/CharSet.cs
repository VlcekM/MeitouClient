namespace Meitou.Simulation.Replication;

/// <summary>
/// The encoded units of a list of characters, in slot order: what one send holds of a zone (or of a faction's revealed sneakers, or of the characters
/// an overlay singles out), kept to diff the next send against and to write a keyframe from. It owns its bytes: nothing of the snapshots it was made
/// from outlives <see cref="CharSetBuilder"/>. A character's blob is each unit's length (a varint) and bytes in table order; the one shared unit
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
    /// Where each character's blob starts in <see cref="Data"/>, then where the last one ends.
    /// </summary>
    readonly int[] _starts;

    /// <summary>
    /// The blobs.
    /// </summary>
    public byte[] Data { get; }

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
    /// The snapshot objects the characters were encoded from. Never read: only compared, to tell that a snapshot the publish gave again (a far
    /// character the cadence skipped, <c>WorldPublish.Fresh</c>) is the one encoded before, and so has the same bytes.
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
    public CharSet(UnitTable table, CharacterId[] ids, int[] starts, byte[] data, byte[]?[]? shared, CharacterSnapshot[] sources, bool continues = false)
    {
        Continues = continues;
        _sources = sources;
        Table = table;
        Ids = ids;
        _starts = starts;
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
    public CharSet Again() => new(Table, Ids, _starts, Data, Shared, Sources, continues: true);

    /// <summary>
    /// The blob of character <paramref name="index"/> (the shared unit not in it).
    /// </summary>
    public ReadOnlySpan<byte> Blob(int index) => Data.AsSpan(_starts[index], _starts[index + 1] - _starts[index]);

    /// <summary>
    /// Finds where each unit of character <paramref name="index"/> is: its start in <see cref="Data"/> and its length (the shared unit has the length of
    /// its own bytes and a start of -1).
    /// </summary>
    public void Locate(int index, Span<int> starts, Span<int> lengths)
    {
        int at = _starts[index];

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
                b = Data[at++];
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
        starts[unit] < 0 ? Shared![index] : Data.AsSpan(starts[unit], lengths[unit]);
}

/// <summary>
/// Makes <see cref="CharSet"/>s from snapshots. Each thread has writers of its own, so zones are encoded in parallel.
/// </summary>
internal static class CharSetEncoder
{
    /// <summary>
    /// Framed bytes for an absent <see cref="CharacterUnit.Reference{T}"/> unit: varint length 1 followed by presence bit 0.
    /// </summary>
    static readonly byte[] NullReferenceUnit = [1, 0];

    /// <summary>
    /// The blobs of the set being made.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_data;

    /// <summary>
    /// One unit's bytes, before its length is known.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_unit;

    /// <summary>
    /// The set of <paramref name="characters"/> (in slot order) as <paramref name="table"/>'s units; it owns its bytes. A character that is the same
    /// snapshot object as in <paramref name="unchanged"/> (the set of the publish just before, or null) is not encoded again: its bytes are copied,
    /// and a set of the very characters of <paramref name="unchanged"/> shares its arrays (<see cref="CharSet.Again"/>).
    /// </summary>
    public static CharSet Encode(UnitTable table, WireTables tables, IReadOnlyList<CharacterSnapshot> characters, CharSet? unchanged = null)
    {
        if (characters.Count == 0) return CharSet.Empty(table);
        if (unchanged is not null && ReferenceEquals(unchanged.Table, table) && unchanged.Holds(characters)) return unchanged.Again();

        var data = s_data ??= new WireWriter(16384);
        var unit = s_unit ??= new WireWriter(1024);
        data.Reset();

        var ids = new CharacterId[characters.Count];
        var starts = new int[characters.Count + 1];
        var shared = table.SharedIndex < 0 ? null : new byte[characters.Count][];
        var sources = new CharacterSnapshot[characters.Count];
        int before = 0;

        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            (ids[i], starts[i], sources[i]) = (c.Id, data.Length, c);

            int same = unchanged is null ? -1 : Find(unchanged, c, ref before);
            if (same >= 0) CopyCharacter(unchanged!, same, data, shared, i);
            else EncodeCharacter(table, tables, c, data, unit, shared, i);
        }

        starts[^1] = data.Length;
        return new CharSet(table, ids, starts, data.ToArray(), shared, sources, continues: unchanged is not null);
    }

    /// <summary>
    /// Where <paramref name="c"/> is in <paramref name="previous"/> if that holds this very snapshot object (-1 otherwise); <paramref name="from"/>
    /// walks the set, which is in slot order like the characters asked for.
    /// </summary>
    static int Find(CharSet previous, CharacterSnapshot c, ref int from)
    {
        while (from < previous.Count && previous.Ids[from].Slot < c.Id.Slot) from++;

        return from < previous.Count && ReferenceEquals(previous.Sources[from], c) && previous.Ids[from] == c.Id ? from : -1;
    }

    /// <summary>
    /// Appends the blob of character <paramref name="index"/> of another set.
    /// </summary>
    static void CopyCharacter(CharSet from, int index, WireWriter data, byte[]?[]? shared, int into)
    {
        data.WriteBytes(from.Blob(index));
        if (shared is not null) shared[into] = from.Shared![index];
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

            if (units[u].IsNullReference is { } isNull && isNull(c))
            {
                data.WriteBytes(NullReferenceUnit);
                continue;
            }

            unit.Reset();
            table.WriteUnit(u, unit, c, tables);
            data.WriteVarUInt((ulong)unit.Length);
            data.WriteBytes(unit.Written);
        }
    }
}
