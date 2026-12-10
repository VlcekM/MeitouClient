namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes what changed between two sends of an element unit (<see cref="ElementUnits"/>), from the bytes the unit wrote in each.
/// </summary>
internal delegate void WriteElementDelta(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, WireWriter w);

/// <summary>
/// How a unit of a collection member goes into a record that changes a character: only the elements whose bytes changed, in place of the whole
/// collection.
/// </summary>
/// <param name="Write">Writes the change from the previous send's bytes of the unit to this send's.</param>
/// <param name="Read">Applies what <paramref name="Write"/> wrote to the collection the snapshot holds.</param>
internal sealed record ElementDelta(WriteElementDelta Write, Action<WireReader, CharacterSnapshot, WireTables> Read);

/// <summary>
/// Units of a collection member (a list, a dictionary) that a record carries element by element (docs/replication.md "Zone chunks and overlays",
/// <see cref="ElementShape"/>). A record that enters a character, and a keyframe, carry the unit whole: a number (0: the collection is null, else the
/// count and one more), then each element as its length (varint) and bytes, written on a string table of its own. A record that changes a character
/// carries a delta (<see cref="ElementDelta"/>): the same number, the places that follow (varint), and for each its index, its length and its bytes,
/// the elements the collection the reader holds keeps being those of the places not named. The elements are compared by their bytes, so a collection
/// whose elements are new objects with the same values costs nothing.
/// </summary>
internal static class ElementUnits
{
    /// <summary>
    /// The writer one element is made in, before its length is known.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_element;

    /// <summary>
    /// A unit of the collection <typeparamref name="T"/> a snapshot member holds (<paramref name="get"/> may give null, and then <paramref name="set"/>
    /// is handed null), read and written through <paramref name="get"/> and <paramref name="set"/>; <paramref name="copy"/> is the unit's
    /// <see cref="CharacterUnit.Copy"/>, <paramref name="members"/> its members.
    /// </summary>
    public static CharacterUnit Of<T>(string name, IReadOnlyList<string> members, Func<CharacterSnapshot, T?> get, Action<CharacterSnapshot, T> set,
        Action<CharacterSnapshot, CharacterSnapshot> copy) where T : class
    {
        var shape = ElementShape.Of(typeof(T)) ?? throw new ArgumentException(typeof(T) + " has no elements to send one by one.", nameof(T));

        return new CharacterUnit
        {
            Name = name,
            Members = members,
            Write = (w, c, _) => WriteWhole(w, shape, get(c)),
            Read = (r, c, _) => set(c, (T)ReadWhole(r, shape)!),
            Copy = copy,
            Delta = new ElementDelta((previous, current, w) => WriteChange(w, previous, current),
                (r, c, _) => set(c, (T)ReadChange(r, shape, get(c))!)),
        };
    }

    /// <summary>
    /// A unit of a snapshot member that is the collection <typeparamref name="T"/> itself.
    /// </summary>
    public static CharacterUnit Of<T>(string name, Func<CharacterSnapshot, T?> get, Action<CharacterSnapshot, T> set) where T : class =>
        Of(name, [name], get, set, (from, to) => set(to, get(from)!));

    #region Writing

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

        var items = shape.Split(collection);
        w.WriteVarUInt((ulong)items.Count + 1);

        foreach (var item in items) WriteElement(w, shape, item);
    }

    /// <summary>
    /// Writes one element as its length and its bytes.
    /// </summary>
    static void WriteElement(WireWriter w, ElementShape shape, object item)
    {
        var scratch = s_element ??= new WireWriter(256);
        scratch.Reset();
        shape.Write(scratch, item);

        w.WriteVarUInt((ulong)scratch.Length);
        w.WriteBytes(scratch.Written);
    }

    /// <summary>
    /// Writes the places of <paramref name="current"/> (a unit's bytes as <see cref="WriteWhole"/> made them) whose bytes differ from the same places of
    /// <paramref name="previous"/>.
    /// </summary>
    static void WriteChange(WireWriter w, ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current)
    {
        int at = 0;
        ulong head = ReadVarUInt(current, ref at);
        w.WriteVarUInt(head);
        if (head == 0) return;

        var before = Elements(previous);
        var after = Elements(current);
        var changed = new List<int>();

        for (int i = 0; i < after.Count; i++)
        {
            var now = current.Slice(after[i].Start, after[i].Length);
            if (i >= before.Count || !previous.Slice(before[i].Start, before[i].Length).SequenceEqual(now)) changed.Add(i);
        }

        w.WriteVarUInt((ulong)changed.Count);

        foreach (int i in changed)
        {
            w.WriteVarUInt((ulong)i);
            w.WriteVarUInt((ulong)after[i].Length);
            w.WriteBytes(current.Slice(after[i].Start, after[i].Length));
        }
    }

    /// <summary>
    /// Where each element of a unit's bytes (<see cref="WriteWhole"/>'s) is: its start and length. None for a null collection.
    /// </summary>
    static List<(int Start, int Length)> Elements(ReadOnlySpan<byte> unit)
    {
        int at = 0;
        ulong head = ReadVarUInt(unit, ref at);
        var elements = new List<(int, int)>();

        for (ulong i = 1; i < head; i++)
        {
            int length = (int)ReadVarUInt(unit, ref at);
            elements.Add((at, length));
            at += length;
        }

        return elements;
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
    /// Reads a collection written whole.
    /// </summary>
    static object? ReadWhole(WireReader r, ElementShape shape)
    {
        ulong head = r.ReadVarUInt();
        if (head == 0) return null;

        int count = CountOf(r, head);
        var items = new object[count];

        for (int i = 0; i < count; i++)
        {
            r.ReadVarUInt();
            items[i] = ReadElement(r, shape);
        }

        return shape.Assemble(items);
    }

    /// <summary>
    /// Applies a change to <paramref name="held"/> (null: none held, as empty): the places named take their elements, the others stay.
    /// </summary>
    static object? ReadChange(WireReader r, ElementShape shape, object? held)
    {
        ulong head = r.ReadVarUInt();
        if (head == 0) return null;

        int count = (int)Math.Min(head - 1, int.MaxValue);
        var items = held is null ? [] : shape.Split(held);
        int places = r.ReadCount(8);
        if (count > items.Count + places) throw new WireException($"A list of {count} elements has {places} places and {items.Count} held.");

        var list = new object?[count];
        for (int i = 0; i < Math.Min(count, items.Count); i++) list[i] = items[i];

        for (int k = 0; k < places; k++) ReadPlace(r, shape, list);

        if (Array.IndexOf(list, null) >= 0) throw new WireException("A list has a place no element was sent for.");

        return shape.Assemble(list!);
    }

    /// <summary>
    /// Reads one place of a change: its index, its length and its element.
    /// </summary>
    static void ReadPlace(WireReader r, ElementShape shape, object?[] list)
    {
        int index = (int)r.ReadVarUInt();
        if ((uint)index >= (uint)list.Length) throw new WireException("An element is placed at " + index + " of " + list.Length + ".");

        r.ReadVarUInt();
        list[index] = ReadElement(r, shape);
    }

    /// <summary>
    /// Reads one element, on a string table of its own.
    /// </summary>
    static object ReadElement(WireReader r, ElementShape shape)
    {
        r.ClearStrings();
        var item = shape.Read(r);
        r.AlignToByte();
        return item;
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
