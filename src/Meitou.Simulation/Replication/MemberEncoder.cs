namespace Meitou.Simulation.Replication;

/// <summary>
/// What <see cref="MemberEncoder"/> made of a stream's members: the bytes of each (a collection member has the shared <see cref="MemberEncoder.Element"/>
/// marker instead and its elements in <see cref="Collections"/>), the object and gate value each was made from.
/// </summary>
/// <param name="Bytes">The bytes of each member, then of each extra.</param>
/// <param name="Collections">The elements of each collection member (null for the others).</param>
/// <param name="Values">The object each member had.</param>
/// <param name="Gates">The value of each member's gate when the bytes were made.</param>
internal readonly record struct EncodedMembers(byte[][] Bytes, ElementList?[] Collections, object?[] Values, object?[] Gates);

/// <summary>
/// One encoded member or extra and the source and revision used to recognize it on the next send.
/// </summary>
internal readonly record struct EncodedMember(byte[] Bytes, object? Value = null, object? Gate = null, ElementList? Collection = null);

/// <summary>
/// Encodes the members of a <see cref="WorldSnapshot"/> a stream carries, keeping the previous send's bytes (the same array) for a member that did not
/// change, so a send costs the encoding of what moved. A member is unchanged without being encoded when the object is the one before (the publish gives
/// the last list again while it is unchanged, docs/simulation.md "Snapshots") or its gate (a revision, <see cref="WorldMember.Gate"/>) did not move;
/// otherwise it is encoded and its bytes compared. A collection member is kept as its elements (<see cref="ElementList"/>), so a change costs the
/// elements that moved. <see cref="TrustReferences"/> turns the two shortcuts off, for a check.
/// </summary>
internal static class MemberEncoder
{
    #region Settings

    /// <summary>
    /// Whether an object seen again, or a gate that did not move, stands for an unchanged member.
    /// </summary>
    public static bool TrustReferences { get; set; } = true;

    /// <summary>
    /// What a collection member has in the place of its bytes: its elements are in the stream's collections.
    /// </summary>
    public static readonly byte[] Element = [];

    #endregion

    #region Encoding

    /// <summary>
    /// The bytes, elements, objects and gate values of <paramref name="members"/> in <paramref name="snapshot"/>, followed by the
    /// <paramref name="extras"/> already compared by the caller. Each column stays shared with the last send until its first change.
    /// An older baseline may have detached its source references without dropping any of its encoded bytes.
    /// </summary>
    public static EncodedMembers Encode<T>(IReadOnlyList<WorldMember> members, in T snapshot, StreamState? previous,
        ReadOnlySpan<EncodedMember> extras)
    {
        int count = members.Count + extras.Length;
        var bytes = previous?.Members ?? new byte[count][];
        var collections = previous?.Collections ?? new ElementList?[count];
        var gates = previous?.GateValues ?? new object?[count];
        var sources = previous?.Values;
        var values = sources is { Length: > 0 } ? sources : new object?[count];

        for (int i = 0; i < count; i++)
        {
            var item = i < members.Count ? EncodeMember(i, members[i], in snapshot, previous) : extras[i - members.Count];
            Set(ref bytes, previous?.Members, i, item.Bytes);
            Set(ref collections, previous?.Collections, i, item.Collection);
            Set(ref gates, previous?.GateValues, i, item.Gate);
            Set(ref values, sources, i, item.Value);
        }

        return new EncodedMembers(bytes, collections, values, gates);
    }

    /// <summary>
    /// An older send can still be writing a keyframe or a catch-up delta. Only write to this send's own array.
    /// </summary>
    internal static void Set<T>(ref T[] column, T[]? previous, int i, T value) where T : class?
    {
        if (ReferenceEquals(column, previous))
        {
            if (ReferenceEquals(column[i], value)) return;

            column = (T[])column.Clone();
        }

        column[i] = value;
    }

    /// <summary>
    /// Encodes member <paramref name="i"/>, retaining equal boxed values so a scalar alone does not force its column to be copied.
    /// </summary>
    static EncodedMember EncodeMember<T>(int i, WorldMember member, in T snapshot, StreamState? previous)
    {
        var value = Read(in snapshot, member, previous?.Values, i);
        var gate = member.Gate is { } revision ? Read(in snapshot, revision, previous?.GateValues, i) : null;

        if (previous is not null && Unchanged(i, member, value, gate, previous))
            return new EncodedMember(previous.Members[i], value, gate, previous.Collections[i]);

        if (member.Shape is not { } shape) return new EncodedMember(EncodeBytes(i, member, value, previous), value, gate);

        var before = previous?.Collections[i];
        var elements = member.Name == nameof(WorldSnapshot.TheftContainers) && value is IReadOnlySet<string> ids
            ? ElementList.EncodeStableSet(shape, ids, before)
            : ElementList.Encode(shape, value, before);

        return new EncodedMember(Element, value, gate, elements);
    }

    /// <summary>
    /// Value members compare by value. Collections and other reference members must keep the actual source identity.
    /// </summary>
    static object? Read<T>(in T snapshot, WorldMember member, object?[]? previous, int i)
    {
        var held = TrustReferences && previous is not null && i < previous.Length ? previous[i] : null;
        if (snapshot is not WorldSnapshot world) return OverlayMembers<T>.Read(in snapshot, member, held);

        var value = member.Get(world);
        if (held is not null && value is not null && value.GetType().IsValueType && value.Equals(held)) return held;

        return value;
    }

    /// <summary>
    /// Whether member <paramref name="index"/> cannot have changed since the previous send.
    /// </summary>
    static bool Unchanged(int index, WorldMember member, object? value, object? gate, StreamState previous)
    {
        if (!TrustReferences) return false;
        if (member.Gate is not null && index < previous.GateValues.Length && Equals(gate, previous.GateValues[index])) return true;

        return index < previous.Values.Length && ReferenceEquals(value, previous.Values[index]);
    }

    /// <summary>
    /// Encodes a member whole into the scratch writer and takes the previous send's array when the bytes are the same, without copying.
    /// </summary>
    static byte[] EncodeBytes(int index, WorldMember member, object? value, StreamState? previous)
    {
        var w = Scratch;
        w.Reset();
        member.Write(w, value);
        return SameAs(w.Written, previous, index);
    }

    #endregion

    #region Writers

    /// <summary>
    /// The writer members are encoded in, one for each thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_scratch;

    /// <summary>
    /// This thread's writer.
    /// </summary>
    public static WireWriter Scratch => s_scratch ??= new WireWriter(4096);

    /// <summary>
    /// A copy of <paramref name="bytes"/>, or the previous send's array for member <paramref name="index"/> when it holds the same bytes.
    /// </summary>
    public static byte[] SameAs(ReadOnlySpan<byte> bytes, StreamState? previous, int index) =>
        previous is not null && bytes.SequenceEqual(previous.Members[index]) ? previous.Members[index] : bytes.ToArray();

    #endregion
}
