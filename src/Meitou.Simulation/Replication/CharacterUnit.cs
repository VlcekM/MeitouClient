namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes what changed between two sends of a character unit, from the bytes the unit wrote in each.
/// </summary>
internal delegate void WriteUnitDelta(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, WireWriter w);

/// <summary>
/// The wire representation of a changed unit relative to the recipient's last state.
/// </summary>
/// <param name="Write">Writes the change from the previous send's bytes of the unit to this send's.</param>
/// <param name="Read">Applies what <paramref name="Write"/> wrote to the held snapshot.</param>
internal sealed record UnitDelta(WriteUnitDelta Write, Action<WireReader, CharacterSnapshot, WireTables> Read);

/// <summary>
/// One independently replicated piece of a <see cref="CharacterSnapshot"/> (docs/replication.md "Zone chunks and overlays"): a member or a few members that
/// change together, written to whole bytes on its own so a delta can carry the units that changed and leave the rest. Each unit is written with its own
/// string table, so any of its bytes can be spliced next to any other's.
/// </summary>
internal sealed class CharacterUnit
{
    /// <summary>
    /// The unit's name (the member's, or what the members have in common).
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The snapshot members the unit carries, by name.
    /// </summary>
    public required IReadOnlyList<string> Members { get; init; }

    /// <summary>
    /// Writes the unit's members of a snapshot.
    /// </summary>
    public required Action<WireWriter, CharacterSnapshot, WireTables> Write { get; init; }

    /// <summary>
    /// Reads what <see cref="Write"/> wrote into a snapshot.
    /// </summary>
    public required Action<WireReader, CharacterSnapshot, WireTables> Read { get; init; }

    /// <summary>
    /// Copies the unit's members from the first snapshot to the second.
    /// </summary>
    public required Action<CharacterSnapshot, CharacterSnapshot> Copy { get; init; }

    /// <summary>
    /// For a unit that is large and changes rarely: the bytes <see cref="Write"/> would write, made once for what the snapshot holds and shared by every
    /// send that holds it, instead of copied into each send's character data. Null for the other units.
    /// </summary>
    public Func<CharacterSnapshot, byte[]>? Shared { get; init; }

    /// <summary>
    /// Optional fast-path predicate: returns true when the unit's value matches a default <see cref="CharacterSnapshot"/>'s bytes, so
    /// <see cref="CharSetEncoder"/> can emit <see cref="UnitTable.FramedDefaultOf"/> directly without resetting the scratch writer or invoking the
    /// codec.
    /// </summary>
    public Func<CharacterSnapshot, bool>? IsDefault { get; init; }

    /// <summary>
    /// Optional fast-path comparator between the current snapshot and the previous send's snapshot for the same character: when it returns true,
    /// <see cref="CharSetEncoder"/> copies the previously framed unit bytes directly instead of re-encoding.
    /// </summary>
    public Func<CharacterSnapshot, CharacterSnapshot, bool>? Unchanged { get; init; }

    /// <summary>
    /// How to send this unit against the last state the recipient holds. Null sends the whole unit even in a change record.
    /// </summary>
    public UnitDelta? Delta { get; init; }

    /// <summary>
    /// A unit of one member, written by its generic codec, with an optional <paramref name="isDefault"/> fast-path predicate matching the default
    /// <see cref="CharacterSnapshot"/>'s bytes and an optional <paramref name="unchanged"/> comparator against the previous send's snapshot.
    /// </summary>
    public static CharacterUnit Value<T>(string name, Func<CharacterSnapshot, T> get, Action<CharacterSnapshot, T> set,
        Func<CharacterSnapshot, bool>? isDefault = null, Func<CharacterSnapshot, CharacterSnapshot, bool>? unchanged = null)
    {
        var codec = WireCodecs.For<T>();

        return new CharacterUnit
        {
            Name = name,
            Members = [name],
            Write = (w, c, _) => codec.Write(w, get(c)),
            Read = (r, c, _) => set(c, codec.Read(r)),
            Copy = (from, to) => set(to, get(from)),
            IsDefault = isDefault,
            Unchanged = unchanged,
        };
    }

    /// <summary>
    /// A unit of one member that is a reference and may be null: a presence bit, then the generic codec's bytes.
    /// </summary>
    public static CharacterUnit Reference<T>(string name, Func<CharacterSnapshot, T?> get, Action<CharacterSnapshot, T?> set) where T : class
    {
        var codec = WireCodecs.For<T>();

        return new CharacterUnit
        {
            Name = name,
            Members = [name],
            Write = (w, c, _) => WriteReference(w, codec, get(c)),
            Read = (r, c, _) => set(c, r.ReadBit() ? codec.Read(r) : null),
            Copy = (from, to) => set(to, get(from)),
            IsDefault = c => get(c) is null,
            Unchanged = (a, b) => ReferenceEquals(get(a), get(b)),
        };
    }

    /// <summary>
    /// Writes a presence bit and, for a value, its bytes.
    /// </summary>
    static void WriteReference<T>(WireWriter w, WireCodec<T> codec, T? value) where T : class
    {
        w.WriteBit(value is not null);
        if (value is not null) codec.Write(w, value);
    }

    /// <summary>
    /// A unit of boolean members, one bit each in a varint.
    /// </summary>
    public static CharacterUnit Flags(string name, IReadOnlyList<FlagBit> bits)
    {
        return new CharacterUnit
        {
            Name = name,
            Members = [.. bits.Select(static b => b.Member)],
            Write = (w, c, _) => w.WriteVarUInt(Pack(bits, c)),
            Read = (r, c, _) => Unpack(bits, c, r.ReadVarUInt()),
            Copy = (from, to) => Unpack(bits, to, Pack(bits, from)),
        };
    }

    /// <summary>
    /// The flags of a snapshot as one number.
    /// </summary>
    static ulong Pack(IReadOnlyList<FlagBit> bits, CharacterSnapshot c)
    {
        ulong packed = 0;

        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i].Get(c)) packed |= 1UL << i;
        }

        return packed;
    }

    /// <summary>
    /// Sets the flags of a snapshot from a number <see cref="Pack"/> made.
    /// </summary>
    static void Unpack(IReadOnlyList<FlagBit> bits, CharacterSnapshot c, ulong packed)
    {
        for (int i = 0; i < bits.Count; i++) bits[i].Set(c, (packed & (1UL << i)) != 0);
    }
}

/// <summary>
/// A boolean member as one bit of a flags unit.
/// </summary>
/// <param name="Member">The member's name.</param>
/// <param name="Get">Reads it.</param>
/// <param name="Set">Sets it.</param>
internal readonly record struct FlagBit(string Member, Func<CharacterSnapshot, bool> Get, Action<CharacterSnapshot, bool> Set);
