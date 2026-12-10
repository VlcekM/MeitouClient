namespace Meitou.Simulation.Replication;

/// <summary>
/// A big list a stream sends element by element: each element's bytes are kept, an element that is the same object as the previous send's keeps its
/// bytes without being encoded, and a delta carries only the places whose bytes changed (the machines of a server: hundreds, a few changing a tick).
/// The payload is the list's length (varint), the number of places that follow (varint) and each place's index (varint) and element.
/// </summary>
internal sealed class ElementList
{
    /// <summary>
    /// The bytes of each element; one that did not change is the previous send's array.
    /// </summary>
    public byte[][] Items { get; }

    /// <summary>
    /// The element objects the bytes are of, to tell an element the publish gave again.
    /// </summary>
    readonly object[] _sources;

    /// <summary>
    /// The list the elements came from.
    /// </summary>
    readonly object _list;

    /// <summary>
    /// A list of encoded elements.
    /// </summary>
    ElementList(byte[][] items, object[] sources, object list) => (Items, _sources, _list) = (items, sources, list);

    /// <summary>
    /// The list <paramref name="list"/> as elements; <paramref name="previous"/> (null: none) lends the bytes of an element that is the same object.
    /// </summary>
    public static ElementList Encode<T>(IReadOnlyList<T> list, WireCodec<T> codec, ElementList? previous) where T : class
    {
        if (previous is not null && MemberEncoder.TrustReferences && ReferenceEquals(previous._list, list)) return previous;

        var items = new byte[list.Count][];
        var sources = new object[list.Count];
        var w = MemberEncoder.Scratch;

        for (int i = 0; i < list.Count; i++)
        {
            sources[i] = list[i];

            if (previous is not null && MemberEncoder.TrustReferences && i < previous.Items.Length && ReferenceEquals(previous._sources[i], list[i]))
            {
                items[i] = previous.Items[i];
                continue;
            }

            w.Reset();
            codec.Write(w, list[i]);
            var bytes = w.ToArray();
            items[i] = previous is not null && i < previous.Items.Length && bytes.AsSpan().SequenceEqual(previous.Items[i]) ? previous.Items[i] : bytes;
        }

        return new ElementList(items, sources, list);
    }

    /// <summary>
    /// The change from <paramref name="previous"/>; empty when there is none.
    /// </summary>
    public byte[] WriteDelta(ElementList previous)
    {
        if (ReferenceEquals(previous, this)) return [];

        var changed = new List<int>();

        for (int i = 0; i < Items.Length; i++)
        {
            if (i >= previous.Items.Length || !ReferenceEquals(Items[i], previous.Items[i])) changed.Add(i);
        }

        return changed.Count == 0 && Items.Length == previous.Items.Length ? [] : Write(changed);
    }

    /// <summary>
    /// A payload that changes nothing (the list's length and no places).
    /// </summary>
    public byte[] WriteUnchanged() => Write([]);

    /// <summary>
    /// The whole list.
    /// </summary>
    public byte[] WriteKeyframe() => Write(Enumerable.Range(0, Items.Length).ToList());

    /// <summary>
    /// Writes the length and the places in <paramref name="places"/>.
    /// </summary>
    byte[] Write(List<int> places)
    {
        using var w = new WireWriter(1024);
        w.WriteVarUInt((ulong)Items.Length);
        w.WriteVarUInt((ulong)places.Count);

        foreach (int i in places)
        {
            w.WriteVarUInt((ulong)i);
            w.WriteBytes(Items[i]);
        }

        return w.ToArray();
    }

    /// <summary>
    /// Applies bytes <see cref="WriteDelta"/> or <see cref="WriteKeyframe"/> made to the list a replica holds (null: none) and returns the new list; an
    /// element that was not named is the same object.
    /// </summary>
    public static IReadOnlyList<T> Apply<T>(WireReader r, WireCodec<T> codec, IReadOnlyList<T>? held) where T : class
    {
        int length = r.ReadCount(8);
        int places = r.ReadCount(8);
        if (places == 0 && held is not null && held.Count == length) return held;

        var list = new T[length];

        for (int i = 0; held is not null && i < Math.Min(length, held.Count); i++) list[i] = held[i];

        for (int k = 0; k < places; k++)
        {
            int index = (int)r.ReadVarUInt();
            if ((uint)index >= (uint)length) throw new WireException("An element is placed at " + index + " of " + length + ".");

            r.ClearStrings();
            list[index] = codec.Read(r);
            r.AlignToByte();
        }

        if (Array.IndexOf(list, null) >= 0) throw new WireException("A list has a place no element was sent for.");

        return list;
    }
}
