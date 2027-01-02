using System.Collections.Concurrent;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A collection a stream sends element by element (docs/replication.md "Zone chunks and overlays"): each element's bytes are kept, an element that is
/// the same object as the previous send's keeps its bytes without being encoded, and a delta carries only the places whose bytes changed, and for a
/// place whose bytes the previous list holds somewhere else (the list shifted) just where. The payload is the list's length (varint), the number of
/// places that follow (varint) and for each place its index (varint), a source (varint: 0 the element's bytes follow, n the bytes of place n - 1 of
/// the list before) and the element. A machine source one past the previous count carries a patch against that same place.
/// </summary>
internal sealed class ElementList
{
    #region State

    /// <summary>
    /// Log2 of the number of elements stored per immutable block.
    /// </summary>
    const int BlockShift = 6;

    /// <summary>
    /// Number of elements stored per immutable block so partial updates clone only touched blocks.
    /// </summary>
    const int BlockSize = 1 << BlockShift;

    /// <summary>
    /// Bitmask for an element's slot within its block.
    /// </summary>
    const int BlockMask = BlockSize - 1;

    /// <summary>
    /// A list of no elements: what a place that holds none is.
    /// </summary>
    public static readonly ElementList None = new([], [], 0, null);

    /// <summary>
    /// The encoded element bytes in 64-element blocks; an unchanged block or element is the previous send's array.
    /// </summary>
    readonly byte[][][] _itemBlocks;

    /// <summary>
    /// The element objects the bytes are of (null for elements that are values), in matching 64-element blocks.
    /// </summary>
    readonly object?[][] _sourceBlocks;

    /// <summary>
    /// The collection the elements came from.
    /// </summary>
    readonly object? _collection;

    /// <summary>
    /// The number of elements in the list.
    /// </summary>
    public int Count { get; }

    /// <summary>
    /// Whether the list has no element.
    /// </summary>
    public bool IsEmpty => Count == 0;

    /// <summary>
    /// A list of encoded elements.
    /// </summary>
    ElementList(byte[][][] itemBlocks, object?[][] sourceBlocks, int count, object? collection) =>
        (_itemBlocks, _sourceBlocks, Count, _collection) = (itemBlocks, sourceBlocks, count, collection);

    /// <summary>
    /// The encoded bytes of element <paramref name="i"/>.
    /// </summary>
    byte[] ItemAt(int i) => _itemBlocks[i >> BlockShift][i & BlockMask];

    /// <summary>
    /// The source object of element <paramref name="i"/> (null for value elements).
    /// </summary>
    object? SourceAt(int i) => _sourceBlocks[i >> BlockShift][i & BlockMask];

    /// <summary>
    /// Number of blocks needed to hold <paramref name="count"/> elements.
    /// </summary>
    static int BlockCount(int count) => (count + BlockMask) >> BlockShift;

    /// <summary>
    /// Length of <paramref name="block"/> within a list of <paramref name="count"/> elements.
    /// </summary>
    static int BlockLength(int count, int block) => Math.Min(BlockSize, count - (block << BlockShift));

    #endregion

    #region Encoding

    /// <summary>
    /// The collection <paramref name="collection"/> as elements; <paramref name="previous"/> (null: none) lends the bytes of an element that is the same
    /// object, and is the result itself when no element differs. When <paramref name="sharedBytes"/> is provided, encoded element bytes are shared
    /// across streams by object reference so identical public elements are serialized once per send.
    /// </summary>
    public static ElementList Encode(ElementShape shape, object? collection, ElementList? previous,
        ConcurrentDictionary<object, byte[]>? sharedBytes = null)
    {
        if (previous is not null && MemberEncoder.TrustReferences)
        {
            if (ReferenceEquals(previous._collection, collection)) return previous;
            if (collection is MachinePicks picks && previous._collection is MachinePicks before && picks.Follows(before))
                return previous.Continued(shape, picks, sharedBytes);
        }

        return Encode(shape, shape.Split(collection), collection, previous, sharedBytes);
    }

    /// <summary>
    /// This list, made of the machines <paramref name="picks"/> follow, with those of them that changed encoded again.
    /// </summary>
    ElementList Continued(ElementShape shape, MachinePicks picks, ConcurrentDictionary<object, byte[]>? sharedBytes)
    {
        var w = MemberEncoder.Scratch;
        byte[][][]? itemBlocks = null;
        object?[][]? sourceBlocks = null;

        foreach (int i in picks.Changed)
        {
            var element = picks[i];
            var encoded = EncodeElementShared(shape, w, this, i, element, sharedBytes);
            int b = i >> BlockShift;
            int slot = i & BlockMask;
            var current = itemBlocks is null ? _itemBlocks[b][slot] : itemBlocks[b][slot];
            if (ReferenceEquals(encoded, current)) continue;

            if (itemBlocks is null)
            {
                itemBlocks = (byte[][][])_itemBlocks.Clone();
                sourceBlocks = (object?[][])_sourceBlocks.Clone();
            }

            if (ReferenceEquals(itemBlocks[b], _itemBlocks[b]))
            {
                itemBlocks[b] = (byte[][])_itemBlocks[b].Clone();
                sourceBlocks![b] = (object?[])_sourceBlocks[b].Clone();
            }

            itemBlocks[b][slot] = encoded;
            sourceBlocks![b][slot] = element;
        }

        return itemBlocks is null ? new ElementList(_itemBlocks, _sourceBlocks, Count, picks) : new ElementList(itemBlocks, sourceBlocks!, Count, picks);
    }

    /// <summary>
    /// The elements <paramref name="elements"/> (made from <paramref name="collection"/>, or from nothing) as a list, as
    /// <see cref="Encode(ElementShape, object?, ElementList?, ConcurrentDictionary{object, byte[]}?)"/>.
    /// </summary>
    public static ElementList Encode(ElementShape shape, IReadOnlyList<object> elements, object? collection, ElementList? previous,
        ConcurrentDictionary<object, byte[]>? sharedBytes = null) =>
        EncodePlaces(shape, elements, collection, previous, sharedBytes, null);

    /// <summary>
    /// Encodes the elements at the frozen zone indices, or all elements when no indices are supplied. Keeps the collection only for identity checks.
    /// </summary>
    internal static ElementList EncodePlaces(ElementShape shape, IReadOnlyList<object> elements, object? collection, ElementList? previous,
        ConcurrentDictionary<object, byte[]>? sharedBytes, List<int>? places)
    {
        int count = places?.Count ?? elements.Count;
        if (count == 0)
        {
            if (previous is { IsEmpty: true }) return previous;

            return collection is null ? None : new ElementList([], [], 0, collection);
        }

        int blocks = BlockCount(count);
        var w = MemberEncoder.Scratch;
        bool mayReuseAll = previous is not null && previous.Count == count;
        byte[][][]? itemBlocks = mayReuseAll ? null : new byte[blocks][][];
        object?[][]? sourceBlocks = mayReuseAll ? null : new object?[blocks][];

        for (int b = 0; b < blocks; b++)
        {
            var (items, sources, reused) = EncodeBlock(shape, elements, previous, w, b, count, sharedBytes, places);
            if (itemBlocks is null)
            {
                if (reused) continue;

                itemBlocks = new byte[blocks][][];
                sourceBlocks = new object?[blocks][];
                Array.Copy(previous!._itemBlocks, itemBlocks, b);
                Array.Copy(previous._sourceBlocks, sourceBlocks, b);
            }

            itemBlocks[b] = items;
            sourceBlocks![b] = sources;
        }

        return itemBlocks is null ? previous! : new ElementList(itemBlocks, sourceBlocks!, count, collection);
    }

    /// <summary>
    /// Encodes one 64-element block, returning the previous block's arrays unchanged when every slot in the block matches.
    /// </summary>
    static (byte[][] Items, object?[] Sources, bool Reused) EncodeBlock(ElementShape shape, IReadOnlyList<object> elements, ElementList? previous,
        WireWriter w, int block, int count, ConcurrentDictionary<object, byte[]>? sharedBytes, List<int>? places)
    {
        int start = block << BlockShift;
        int len = BlockLength(count, block);
        bool canReuse = previous is not null && block < previous._itemBlocks.Length && previous._itemBlocks[block].Length == len;
        var prevItems = canReuse ? previous!._itemBlocks[block] : null;
        var prevSources = canReuse ? previous!._sourceBlocks[block] : null;
        byte[][]? items = canReuse ? null : new byte[len][];
        object?[]? sources = canReuse ? null : new object?[len];
        bool identify = shape.IdentifiesElements;

        for (int j = 0; j < len; j++)
        {
            int i = start + j;
            var element = elements[places is null ? i : places[i]];
            var encoded = Reused(shape, previous, i, element) ?? EncodeElementShared(shape, w, previous, i, element, sharedBytes);

            if (items is null)
            {
                if (ReferenceEquals(encoded, prevItems![j])) continue;

                items = new byte[len][];
                sources = new object?[len];
                Array.Copy(prevItems, items, j);
                Array.Copy(prevSources!, sources, j);
            }

            sources![j] = identify ? element : null;
            items[j] = encoded;
        }

        return items is null ? (prevItems!, prevSources!, true) : (items, sources!, false);
    }

    /// <summary>
    /// Encodes an unordered set of fixture ids, retaining the slots of survivors in range. Additions and survivors beyond the new length
    /// fill the remaining slots, so a change sends only the affected places.
    /// </summary>
    public static ElementList EncodeStableSet(ElementShape shape, IReadOnlySet<string> ids, ElementList? previous)
    {
        if (previous is null || previous.IsEmpty || ids.Count == 0) return Encode(shape, ids, previous);

        var remaining = new HashSet<string>(ids, StringComparer.Ordinal);
        var elements = new object[remaining.Count];
        int shared = Math.Min(elements.Length, previous.Count);

        for (int i = 0; i < shared; i++)
        {
            var id = (string)previous.SourceAt(i)!;
            if (remaining.Remove(id)) elements[i] = id;
        }

        int next = 0;
        foreach (var id in remaining)
        {
            while (elements[next] is not null) next++;
            elements[next++] = id;
        }

        return Encode(shape, elements, ids, previous);
    }

    /// <summary>
    /// The previous send's bytes of element <paramref name="i"/> when it is the same object (null: encode it).
    /// </summary>
    static byte[]? Reused(ElementShape shape, ElementList? previous, int i, object element)
    {
        if (previous is null || !MemberEncoder.TrustReferences || !shape.IdentifiesElements || i >= previous.Count) return null;

        return ReferenceEquals(previous.SourceAt(i), element) ? previous.ItemAt(i) : null;
    }

    /// <summary>
    /// Encodes one element, reusing a send-wide cached byte array from <paramref name="sharedBytes"/> when supplied, and taking the previous send's
    /// bytes of the place when equal.
    /// </summary>
    static byte[] EncodeElementShared(ElementShape shape, WireWriter w, ElementList? previous, int i, object element,
        ConcurrentDictionary<object, byte[]>? sharedBytes)
    {
        if (sharedBytes is null || !shape.IdentifiesElements) return EncodeElement(shape, w, previous, i, element);

        if (!sharedBytes.TryGetValue(element, out var bytes))
            bytes = sharedBytes.GetOrAdd(element, EncodeElement(shape, w, previous, i, element));

        bool same = previous is not null && i < previous.Count && bytes.AsSpan().SequenceEqual(previous.ItemAt(i));
        return same ? previous!.ItemAt(i) : bytes;
    }

    /// <summary>
    /// Encodes one element, and takes the previous send's bytes of the place when they are the same (compared before they are copied out, so an
    /// unchanged element allocates nothing).
    /// </summary>
    static byte[] EncodeElement(ElementShape shape, WireWriter w, ElementList? previous, int i, object element)
    {
        w.Reset();
        shape.Write(w, element);

        bool same = previous is not null && i < previous.Count && w.Written.SequenceEqual(previous.ItemAt(i));
        return same ? previous!.ItemAt(i) : w.ToArray();
    }

    #endregion

    #region Writing

    /// <summary>
    /// The places of a previous list by their bytes (<see cref="FillMovedSources"/>): one per thread, as the zones are encoded in parallel, and empty
    /// between calls.
    /// </summary>
    [ThreadStatic]
    static Dictionary<byte[], int>? s_where;

    /// <summary>
    /// Scratch indices of changed places for <see cref="WriteDeltaInto"/>, one per thread.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_changed;

    /// <summary>
    /// Scratch source indices in the previous list for <see cref="WriteDeltaInto"/>, one per thread.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_moved;

    /// <summary>
    /// Appends the changes since <paramref name="previous"/> to a stream, writing nothing when the list is unchanged.
    /// </summary>
    public bool WriteDeltaInto(ElementList previous, WireWriter destination)
    {
        if (ReferenceEquals(previous, this) || (Count == previous.Count && ReferenceEquals(_itemBlocks, previous._itemBlocks))) return false;

        var changed = s_changed ??= [];
        bool followed = _collection is MachinePicks picks && previous._collection is MachinePicks before
            && picks.Follows(before) && Count == previous.Count;
        if (followed) FillFollowedChanges((MachinePicks)_collection!, previous, changed);
        else FillChangedPlaces(previous, changed);

        if (changed.Count == 0 && Count == previous.Count) return false;

        List<int>? moved = null;
        if (changed.Count > 0 && !followed)
        {
            moved = s_moved ??= [];
            FillMovedSources(previous, changed, moved);
        }

        Write(destination, previous, changed, moved);

        return true;
    }

    /// <summary>
    /// Fills <paramref name="changed"/> from <paramref name="picks"/>'s dirty places without scanning the unchanged elements.
    /// </summary>
    void FillFollowedChanges(MachinePicks picks, ElementList previous, List<int> changed)
    {
        changed.Clear();
        foreach (int i in picks.Changed)
        {
            if (!ReferenceEquals(ItemAt(i), previous.ItemAt(i))) changed.Add(i);
        }
    }

    /// <summary>
    /// A payload that changes nothing (the list's length and no places).
    /// </summary>
    public void WriteUnchangedInto(WireWriter destination)
    {
        destination.WriteVarUInt((ulong)Count);
        destination.WriteVarUInt(0);
    }

    /// <summary>
    /// Appends all elements directly to the keyframe being built.
    /// </summary>
    public void WriteKeyframeInto(WireWriter w)
    {
        w.WriteVarUInt((ulong)Count);
        w.WriteVarUInt((ulong)Count);

        for (int b = 0; b < _itemBlocks.Length; b++)
        {
            var block = _itemBlocks[b];
            int start = b << BlockShift;
            for (int j = 0; j < block.Length; j++)
            {
                w.WriteVarUInt((ulong)(start + j));
                w.WriteVarUInt(0);
                w.WriteBytes(block[j]);
            }
        }
    }

    /// <summary>
    /// Fills <paramref name="changed"/> with the places whose bytes are not the previous list's at the same place, skipping shared unchanged blocks.
    /// </summary>
    void FillChangedPlaces(ElementList previous, List<int> changed)
    {
        changed.Clear();

        for (int b = 0; b < _itemBlocks.Length; b++)
        {
            var cur = _itemBlocks[b];
            int start = b << BlockShift;
            if (b < previous._itemBlocks.Length)
            {
                var prev = previous._itemBlocks[b];
                if (ReferenceEquals(cur, prev)) continue;

                int shared = Math.Min(cur.Length, prev.Length);
                for (int j = 0; j < shared; j++)
                {
                    if (!ReferenceEquals(cur[j], prev[j])) changed.Add(start + j);
                }

                for (int j = shared; j < cur.Length; j++) changed.Add(start + j);
            }
            else
            {
                for (int j = 0; j < cur.Length; j++) changed.Add(start + j);
            }
        }
    }

    /// <summary>
    /// Fills <paramref name="moved"/> with, for each changed place, the place of the previous list it came from: one that held the same bytes and
    /// holds others now or is past the new end (-1: none). An element that repeats one still in its place is sent again.
    /// </summary>
    void FillMovedSources(ElementList previous, List<int> changed, List<int> moved)
    {
        moved.Clear();
        if (changed.Count == 1 && previous.Count <= Count)
        {
            moved.Add(-1);
            return;
        }

        var where = s_where ??= new Dictionary<byte[], int>(ByteContent.Instance);
        for (int k = 0; k < changed.Count && changed[k] < previous.Count; k++) where.TryAdd(previous.ItemAt(changed[k]), changed[k]);
        for (int i = Count; i < previous.Count; i++) where.TryAdd(previous.ItemAt(i), i);

        for (int k = 0; k < changed.Count; k++) moved.Add(where.GetValueOrDefault(ItemAt(changed[k]), -1));

        where.Clear();   // it holds the previous list's arrays only for this call
    }

    /// <summary>
    /// Writes the length and the places in <paramref name="places"/>, the bytes of a place that <paramref name="moved"/> found in the list before as a
    /// reference to it.
    /// </summary>
    void Write(WireWriter w, ElementList previous, List<int> places, List<int>? moved)
    {
        w.WriteVarUInt((ulong)Count);
        w.WriteVarUInt((ulong)places.Count);

        for (int k = 0; k < places.Count; k++)
        {
            int from = moved is null ? -1 : moved[k];
            int index = places[k];
            w.WriteVarUInt((ulong)index);

            if (from < 0 && SourceAt(index) is Production.MachineSnapshot && index < previous.Count)
            {
                if (MachineDelta.TryWrite(w, previous.ItemAt(index), previous.Count, ItemAt(index))) continue;
            }

            w.WriteVarUInt((ulong)(from + 1));
            if (from < 0) w.WriteBytes(ItemAt(index));
        }
    }

    #endregion

    #region Reading

    /// <summary>
    /// Applies bytes <see cref="WriteDeltaInto"/> or <see cref="WriteKeyframeInto"/> made to the elements a replica holds (null: none) and returns the new
    /// elements; an element that was not named is the same object, and the array is <paramref name="held"/> itself when nothing changed.
    /// </summary>
    public static IReadOnlyList<object> Apply(WireReader r, ElementShape shape, IReadOnlyList<object>? held)
    {
        ulong declared = r.ReadVarUInt();
        int places = r.ReadCount(8);
        int heldCount = held?.Count ?? 0;
        if (declared > (ulong)(heldCount + places)) throw new WireException($"A list of {declared} elements has {places} places and {heldCount} held.");

        int length = (int)declared;
        if (places == 0 && held is not null && held.Count == length) return held;

        var list = new object?[length];
        for (int i = 0; held is not null && i < Math.Min(length, held.Count); i++) list[i] = held[i];

        var machines = shape.IsMachineList ? new MachineBaseline(list!, held as MachineBaseline) : null;
        for (int k = 0; k < places; k++) ApplyPlace(r, shape, held, list, machines);

        if (Array.IndexOf(list, null) >= 0) throw new WireException("A list has a place no element was sent for.");

        return machines is null ? list! : machines;
    }

    /// <summary>
    /// Reads one place: its index, where its element comes from, and the element when it is sent.
    /// </summary>
    static void ApplyPlace(WireReader r, ElementShape shape, IReadOnlyList<object>? held, object?[] list, MachineBaseline? machines)
    {
        ulong place = r.ReadVarUInt();
        if (place >= (ulong)list.Length) throw new WireException("An element is placed at " + place + " of " + list.Length + ".");

        int index = (int)place;
        ulong source = r.ReadVarUInt();
        if (machines is not null && held is MachineBaseline before && source == (ulong)before.Count + 1)
        {
            list[index] = machines.Patch(r, shape, before, index);
            return;
        }

        if (source > 0)
        {
            if (held is null || source > (ulong)held.Count)
            {
                throw new WireException("An element is copied from place " + (source - 1) + ", which is not held.");
            }

            int from = (int)source - 1;
            list[index] = held[from];
            machines?.Move((MachineBaseline)held, from, index);
            return;
        }

        int remaining = r.Remaining;
        r.ClearStrings();
        list[index] = shape.Read(r);
        r.AlignToByte();
        machines?.Remember(r, remaining, index);
    }

    #endregion
}

/// <summary>
/// Compares byte arrays by what they hold.
/// </summary>
internal sealed class ByteContent : IEqualityComparer<byte[]>
{
    /// <summary>
    /// The one comparer.
    /// </summary>
    public static readonly ByteContent Instance = new();

    /// <summary>
    /// Whether the arrays hold the same bytes.
    /// </summary>
    public bool Equals(byte[]? a, byte[]? b) => a is not null && b is not null && a.AsSpan().SequenceEqual(b);

    /// <summary>
    /// A hash of the bytes.
    /// </summary>
    public int GetHashCode(byte[] bytes)
    {
        var hash = new HashCode();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }
}
