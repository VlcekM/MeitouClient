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
    /// A list of no elements: what a place that holds none is.
    /// </summary>
    public static readonly ElementList None = new([], [], null);

    /// <summary>
    /// The bytes of each element; one that did not change is the previous send's array.
    /// </summary>
    public byte[][] Items { get; }

    /// <summary>
    /// The element objects the bytes are of (null for elements that are values), to tell an element the publish gave again.
    /// </summary>
    readonly object?[] _sources;

    /// <summary>
    /// The collection the elements came from.
    /// </summary>
    readonly object? _collection;

    /// <summary>
    /// A list of encoded elements.
    /// </summary>
    ElementList(byte[][] items, object?[] sources, object? collection) => (Items, _sources, _collection) = (items, sources, collection);

    /// <summary>
    /// Whether the list has no element.
    /// </summary>
    public bool IsEmpty => Items.Length == 0;

    #endregion

    #region Encoding

    /// <summary>
    /// The collection <paramref name="collection"/> as elements; <paramref name="previous"/> (null: none) lends the bytes of an element that is the same
    /// object, and is the result itself when no element differs.
    /// </summary>
    public static ElementList Encode(ElementShape shape, object? collection, ElementList? previous)
    {
        if (previous is not null && MemberEncoder.TrustReferences)
        {
            if (ReferenceEquals(previous._collection, collection)) return previous;
            if (collection is MachinePicks picks && previous._collection is MachinePicks before && picks.Follows(before))
                return previous.Continued(shape, picks);
        }

        return Encode(shape, shape.Split(collection), collection, previous);
    }

    /// <summary>
    /// This list, made of the machines <paramref name="picks"/> follow, with those of them that changed encoded again.
    /// </summary>
    ElementList Continued(ElementShape shape, MachinePicks picks)
    {
        var w = MemberEncoder.Scratch;
        var items = (byte[][])Items.Clone();
        var sources = (object?[])_sources.Clone();
        foreach (int i in picks.Changed)
        {
            items[i] = EncodeElement(shape, w, this, i, picks[i]);
            sources[i] = picks[i];
        }

        return new ElementList(items, sources, picks);
    }

    /// <summary>
    /// The elements <paramref name="elements"/> (made from <paramref name="collection"/>, or from nothing) as a list, as
    /// <see cref="Encode(ElementShape, object?, ElementList?)"/>.
    /// </summary>
    public static ElementList Encode(ElementShape shape, IReadOnlyList<object> elements, object? collection, ElementList? previous)
    {
        int count = elements.Count;
        if (count == 0)
        {
            if (previous is { IsEmpty: true }) return previous;

            return collection is null ? None : new ElementList([], [], collection);
        }

        var w = MemberEncoder.Scratch;
        bool mayReuseAll = previous is not null && previous.Items.Length == count;
        byte[][]? items = mayReuseAll ? null : new byte[count][];
        object?[]? sources = mayReuseAll ? null : new object?[count];

        for (int i = 0; i < count; i++)
        {
            var element = elements[i];
            var encoded = Reused(shape, previous, i, element) ?? EncodeElement(shape, w, previous, i, element);

            if (items is null)
            {
                if (ReferenceEquals(encoded, previous!.Items[i])) continue;

                items = new byte[count][];
                sources = new object?[count];
                Array.Copy(previous.Items, items, i);
                Array.Copy(previous._sources, sources, i);
            }

            sources![i] = shape.IdentifiesElements ? element : null;
            items[i] = encoded;
        }

        return items is null ? previous! : new ElementList(items, sources!, collection);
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
        int shared = Math.Min(elements.Length, previous._sources.Length);

        for (int i = 0; i < shared; i++)
        {
            var id = (string)previous._sources[i]!;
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
        if (previous is null || !MemberEncoder.TrustReferences || !shape.IdentifiesElements || i >= previous.Items.Length) return null;

        return ReferenceEquals(previous._sources[i], element) ? previous.Items[i] : null;
    }

    /// <summary>
    /// Encodes one element, and takes the previous send's bytes of the place when they are the same (compared before they are copied out, so an
    /// unchanged element allocates nothing).
    /// </summary>
    static byte[] EncodeElement(ElementShape shape, WireWriter w, ElementList? previous, int i, object element)
    {
        w.Reset();
        shape.Write(w, element);

        bool same = previous is not null && i < previous.Items.Length && w.Written.SequenceEqual(previous.Items[i]);
        return same ? previous!.Items[i] : w.ToArray();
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
    /// The writer payloads are assembled in, one per thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_write;

    /// <summary>
    /// Scratch indices of changed places for <see cref="WriteDelta"/>, one per thread.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_changed;

    /// <summary>
    /// Scratch source indices in the previous list for <see cref="WriteDelta"/>, one per thread.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_moved;

    /// <summary>
    /// The change from <paramref name="previous"/>; empty when there is none.
    /// </summary>
    public byte[] WriteDelta(ElementList previous)
    {
        if (ReferenceEquals(previous, this)) return [];

        var changed = s_changed ??= [];
        FillChangedPlaces(previous, changed);
        if (changed.Count == 0 && Items.Length == previous.Items.Length) return [];

        List<int>? moved = null;
        if (changed.Count > 0)
        {
            moved = s_moved ??= [];
            FillMovedSources(previous, changed, moved);
        }

        return Write(previous, changed, moved);
    }

    /// <summary>
    /// A payload that changes nothing (the list's length and no places).
    /// </summary>
    public byte[] WriteUnchanged()
    {
        var w = s_write ??= new WireWriter(1024);
        w.Reset();
        w.WriteVarUInt((ulong)Items.Length);
        w.WriteVarUInt(0);
        return w.ToArray();
    }

    /// <summary>
    /// The whole list.
    /// </summary>
    public byte[] WriteKeyframe()
    {
        var w = s_write ??= new WireWriter(1024);
        w.Reset();
        w.WriteVarUInt((ulong)Items.Length);
        w.WriteVarUInt((ulong)Items.Length);

        for (int i = 0; i < Items.Length; i++)
        {
            w.WriteVarUInt((ulong)i);
            w.WriteVarUInt(0);
            w.WriteBytes(Items[i]);
        }

        return w.ToArray();
    }

    /// <summary>
    /// Fills <paramref name="changed"/> with the places whose bytes are not the previous list's at the same place.
    /// </summary>
    void FillChangedPlaces(ElementList previous, List<int> changed)
    {
        changed.Clear();

        for (int i = 0; i < Items.Length; i++)
        {
            if (i >= previous.Items.Length || !ReferenceEquals(Items[i], previous.Items[i])) changed.Add(i);
        }
    }

    /// <summary>
    /// Fills <paramref name="moved"/> with, for each changed place, the place of the previous list it came from: one that held the same bytes and
    /// holds others now or is past the new end (-1: none). An element that repeats one still in its place is sent again.
    /// </summary>
    void FillMovedSources(ElementList previous, List<int> changed, List<int> moved)
    {
        moved.Clear();
        if (changed.Count == 1 && previous.Items.Length <= Items.Length)
        {
            moved.Add(-1);
            return;
        }

        var where = s_where ??= new Dictionary<byte[], int>(ByteContent.Instance);
        for (int k = 0; k < changed.Count && changed[k] < previous.Items.Length; k++) where.TryAdd(previous.Items[changed[k]], changed[k]);
        for (int i = Items.Length; i < previous.Items.Length; i++) where.TryAdd(previous.Items[i], i);

        for (int k = 0; k < changed.Count; k++) moved.Add(where.GetValueOrDefault(Items[changed[k]], -1));

        where.Clear();   // it holds the previous list's arrays only for this call
    }

    /// <summary>
    /// Writes the length and the places in <paramref name="places"/>, the bytes of a place that <paramref name="moved"/> found in the list before as a
    /// reference to it.
    /// </summary>
    byte[] Write(ElementList previous, List<int> places, List<int>? moved)
    {
        var w = s_write ??= new WireWriter(1024);
        w.Reset();
        w.WriteVarUInt((ulong)Items.Length);
        w.WriteVarUInt((ulong)places.Count);

        for (int k = 0; k < places.Count; k++)
        {
            int from = moved is null ? -1 : moved[k];
            int index = places[k];
            w.WriteVarUInt((ulong)index);

            if (from < 0 && _sources[index] is Production.MachineSnapshot && index < previous.Items.Length)
            {
                if (MachineDelta.TryWrite(w, previous.Items, index, Items[index])) continue;
            }

            w.WriteVarUInt((ulong)(from + 1));
            if (from < 0) w.WriteBytes(Items[index]);
        }

        return w.ToArray();
    }

    #endregion

    #region Reading

    /// <summary>
    /// Applies bytes <see cref="WriteDelta"/> or <see cref="WriteKeyframe"/> made to the elements a replica holds (null: none) and returns the new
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
