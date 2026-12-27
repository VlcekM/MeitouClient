using System.Runtime.CompilerServices;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Units of a collection member (a list, a dictionary) that a record carries element by element (docs/replication.md "Zone chunks and overlays",
/// <see cref="ElementShape"/>). A record that enters a character, and a keyframe, carry the unit whole: a number (0: the collection is null, else the
/// count and one more), then each element as its length (varint) and bytes, written on a string table of its own. A record that changes a character
/// carries a delta (<see cref="UnitDelta"/>): the same number, the places that follow (varint), and for each its index, its length and its bytes,
/// with the held elements kept at unnamed places. An opted-in unit can write zero in place of a changed row's length, followed by a byte patch
/// against the held row at that place. The elements are compared by their bytes, so new objects with the same values cost nothing.
/// </summary>
internal static class ElementUnits
{
    #region Units

    /// <summary>
    /// A unit of the collection <typeparamref name="T"/> a snapshot member holds (<paramref name="get"/> may give null, and then <paramref name="set"/>
    /// is handed null), read and written through <paramref name="get"/> and <paramref name="set"/>; <paramref name="copy"/> is the unit's
    /// <see cref="CharacterUnit.Copy"/>, <paramref name="members"/> its members. Enable <paramref name="patchRows"/> for rows whose literal bytes
    /// always have a positive length.
    /// </summary>
    public static CharacterUnit Of<T>(string name, IReadOnlyList<string> members, Func<CharacterSnapshot, T?> get, Action<CharacterSnapshot, T> set,
        Action<CharacterSnapshot, CharacterSnapshot> copy, bool patchRows = false) where T : class
    {
        var shape = ElementShape.Of(typeof(T)) ?? throw new ArgumentException(typeof(T) + " has no elements to send one by one.", nameof(T));

        return new CharacterUnit
        {
            Name = name,
            Members = members,
            Write = (w, c, _) => WriteWhole(w, shape, get(c)),
            Read = (r, c, _) => set(c, (T)ReadWhole(r, shape, patchRows)!),
            Copy = copy,
            Unchanged = (a, b) => ReferenceEquals(get(a), get(b)),
            Delta = new UnitDelta((previous, current, w) => WriteChange(w, previous, current, patchRows),
                (r, c, _) => set(c, (T)ReadChange(r, shape, get(c), patchRows)!)),
        };
    }

    /// <summary>
    /// A unit of a snapshot member that is the collection <typeparamref name="T"/> itself.
    /// </summary>
    public static CharacterUnit Of<T>(string name, Func<CharacterSnapshot, T?> get, Action<CharacterSnapshot, T> set, bool patchRows = false)
        where T : class =>
        Of(name, [name], get, set, (from, to) => set(to, get(from)!), patchRows);

    #endregion

    #region Writing

    /// <summary>
    /// The writer one element is made in, before its length is known.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_element;

    /// <summary>
    /// Offsets only, never the captured buffers. Comparing encoded bytes calls no other encoder on this thread.
    /// </summary>
    [ThreadStatic]
    static List<(int Index, int Start, int Length, int OldStart, int OldLength)>? s_changes;

    /// <summary>
    /// Writes the collection whole.
    /// </summary>
    static void WriteWhole(WireWriter w, ElementShape shape, object? collection)
    {
        if (collection is null)
        {
            w.WriteVarUInt(0);
            return;
        }

        shape.WriteWhole(w, collection, s_element ??= new WireWriter(256));
    }

    /// <summary>
    /// Writes the places of <paramref name="current"/> (a unit's bytes as <see cref="WriteWhole"/> made them) whose bytes differ from the same places of
    /// <paramref name="previous"/>.
    /// </summary>
    static void WriteChange(WireWriter w, ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, bool patchRows)
    {
        int at = 0;
        ulong head = ReadVarUInt(current, ref at);
        w.WriteVarUInt(head);
        if (head == 0) return;

        var changes = s_changes ??= [];
        FindChanges(previous, current, at, head - 1, changes);

        w.WriteVarUInt((ulong)changes.Count);
        foreach (var change in changes)
        {
            w.WriteVarUInt((ulong)change.Index);

            var row = current.Slice(change.Start, change.Length);
            if (patchRows && change.OldStart >= 0
                && ByteRunPatch.TryWrite(w, previous.Slice(change.OldStart, change.OldLength), row, patchMarker: 0, literalMarker: (ulong)row.Length))
            {
                continue;
            }

            w.WriteVarUInt((ulong)row.Length);
            w.WriteBytes(row);
        }
    }

    /// <summary>
    /// Both streams are in element order. Keep the changed ranges and their baselines until the count has been written.
    /// </summary>
    static void FindChanges(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int at, ulong count,
        List<(int Index, int Start, int Length, int OldStart, int OldLength)> changes)
    {
        int prior = 0;
        ulong priorHead = ReadVarUInt(previous, ref prior);
        changes.Clear();

        for (int i = 0; (ulong)i < count; i++)
        {
            int length = (int)ReadVarUInt(current, ref at);
            int start = at;
            at += length;

            if ((ulong)i + 1 >= priorHead)
            {
                changes.Add((i, start, length, -1, 0));
                continue;
            }

            int oldLength = (int)ReadVarUInt(previous, ref prior);
            int oldStart = prior;
            prior += oldLength;

            if (oldLength == length && previous.Slice(oldStart, length).SequenceEqual(current.Slice(start, length))) continue;

            changes.Add((i, start, length, oldStart, oldLength));
        }
    }

    /// <summary>
    /// Reads a varint at <paramref name="at"/>.
    /// </summary>
    static ulong ReadVarUInt(ReadOnlySpan<byte> bytes, ref int at)
    {
        ulong value = 0;
        int shift = 0;
        byte b;

        do
        {
            b = bytes[at++];
            value |= (ulong)(b & 0x7F) << shift;
            shift += 7;
        }
        while ((b & 0x80) != 0);

        return value;
    }

    #endregion

    #region Reading

    /// <summary>
    /// Exact bytes of patchable rows, held for as long as their decoded collection. Rows above the patch bound have no baseline.
    /// </summary>
    static readonly ConditionalWeakTable<object, byte[]?[]> Baselines = new();

    /// <summary>
    /// Reads a collection written whole.
    /// </summary>
    static object? ReadWhole(WireReader r, ElementShape shape, bool patchRows)
    {
        ulong head = r.ReadVarUInt();
        if (head == 0) return null;

        int count = CountOf(r, head);
        var items = new object[count];
        var records = RowBaselines(patchRows, null, count);

        for (int i = 0; i < count; i++) items[i] = ReadLiteral(r, shape, r.ReadVarUInt(), records, i);

        return Assemble(shape, items, records);
    }

    /// <summary>
    /// Applies a change to <paramref name="held"/> (null: none held, as empty): the places named take their elements, the others stay.
    /// </summary>
    static object? ReadChange(WireReader r, ElementShape shape, object? held, bool patchRows)
    {
        ulong head = r.ReadVarUInt();
        if (head == 0) return null;

        ulong declared = head - 1;
        var items = held is null ? [] : shape.Split(held);
        int places = r.ReadCount(16);
        if (declared > int.MaxValue || declared > (ulong)items.Count + (ulong)places || (ulong)places > declared)
            throw new WireException($"A list of {declared} elements has {places} places and {items.Count} held.");

        int count = (int)declared;
        var list = new object?[count];
        for (int i = 0; i < Math.Min(count, items.Count); i++) list[i] = items[i];

        var records = RowBaselines(patchRows, held, count);
        int last = -1;
        for (int k = 0; k < places; k++) last = ReadPlace(r, shape, list, records, last, patchRows);

        if (Array.IndexOf(list, null) >= 0) throw new WireException("A list has a place no element was sent for.");

        return Assemble(shape, list!, records);
    }

    /// <summary>
    /// Reads one changed place in index order, using only the preceding collection as the source for any patch.
    /// </summary>
    static int ReadPlace(WireReader r, ElementShape shape, object?[] list, byte[]?[]? records, int last, bool patchRows)
    {
        ulong place = r.ReadVarUInt();
        if (place >= (ulong)list.Length || (int)place <= last) throw new WireException("Invalid changed element index " + place + ".");

        int index = (int)place;
        ulong length = r.ReadVarUInt();
        list[index] = patchRows && length == 0
            ? ReadPatch(r, shape, records!, index)
            : ReadLiteral(r, shape, length, records, index);

        return index;
    }

    /// <summary>
    /// Reads a literal within its declared length, remembering the exact bytes for opted-in units.
    /// </summary>
    static object ReadLiteral(WireReader r, ElementShape shape, ulong length, byte[]?[]? records, int index)
    {
        int remaining = r.Remaining;
        var item = shape.ReadExact(r.ReadRecord(length));

        if (records is not null) records[index] = length <= ByteRunPatch.MaxLength ? r.CopyConsumed(remaining) : null;

        return item;
    }

    /// <summary>
    /// Applies a patch to the preceding row's immutable bytes and reads the resulting element.
    /// </summary>
    static object ReadPatch(WireReader r, ElementShape shape, byte[]?[] records, int index)
    {
        if (records[index] is not { } before) throw new WireException("Missing row patch baseline.");

        var bytes = ByteRunPatch.Apply(r, before);
        var item = shape.ReadExact(r.ReadRecord(bytes));
        records[index] = bytes;
        return item;
    }

    /// <summary>
    /// Starts a new baseline table with the rows shared by the held list, without mutating that list's table or bytes.
    /// </summary>
    static byte[]?[]? RowBaselines(bool patchRows, object? held, int count)
    {
        if (!patchRows || count == 0) return null;

        var rows = new byte[count][];
        if (held is not null && Baselines.TryGetValue(held, out var before)) Array.Copy(before, rows, Math.Min(before.Length, count));

        return rows;
    }

    /// <summary>
    /// Assembles the decoded collection and pairs it with its baseline table when it accepts patches.
    /// </summary>
    static object Assemble(ElementShape shape, object[] items, byte[]?[]? records)
    {
        var collection = shape.Assemble(items);
        if (records is not null) Baselines.Add(collection, records);

        return collection;
    }

    /// <summary>
    /// The number of elements a head of <see cref="WriteWhole"/> says, as far as the bytes left allow.
    /// </summary>
    static int CountOf(WireReader r, ulong head)
    {
        if (head - 1 > (ulong)r.BitsLeft / 8) throw new WireException("A list of " + (head - 1) + " elements has no room in the bytes left.");

        return (int)(head - 1);
    }

    #endregion
}
