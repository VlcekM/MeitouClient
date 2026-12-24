namespace Meitou.Simulation.Replication;

/// <summary>
/// What <see cref="MemberEncoder"/> made of a stream's members: the bytes of each (a collection member has the shared <see cref="MemberEncoder.Element"/>
/// marker instead and its elements in <see cref="Collections"/>), the object and gate value each was made from.
/// </summary>
/// <param name="Bytes">The bytes of each member, then of each extra.</param>
/// <param name="Collections">The elements of each collection member (null for the others).</param>
/// <param name="Values">The object each member had.</param>
/// <param name="Gates">The value of each member's gate when the bytes were made.</param>
internal sealed record EncodedMembers(byte[][] Bytes, ElementList?[] Collections, object?[] Values, object?[] Gates);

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
    /// <paramref name="extras"/> (bytes made by the caller, each of which becomes the previous send's array when equal to it). <paramref name="previous"/>
    /// is the stream's state in the send before (null: none).
    /// </summary>
    public static EncodedMembers Encode(IReadOnlyList<WorldMember> members, WorldSnapshot snapshot, StreamState? previous,
        ReadOnlySpan<byte[]> extras)
    {
        int count = members.Count + extras.Length;
        var made = new EncodedMembers(new byte[count][], new ElementList?[count], new object?[count], new object?[count]);

        for (int i = 0; i < members.Count; i++) EncodeMember(made, i, members[i], snapshot, previous);

        // Extras already compared their scratch bytes with the previous send before making a copy.
        extras.CopyTo(made.Bytes.AsSpan(members.Count));

        return made;
    }

    /// <summary>
    /// Encodes member <paramref name="i"/> into <paramref name="made"/>.
    /// </summary>
    static void EncodeMember(EncodedMembers made, int i, WorldMember member, WorldSnapshot snapshot, StreamState? previous)
    {
        var value = made.Values[i] = member.Get(snapshot);
        var gate = made.Gates[i] = member.Gate?.Get(snapshot);

        if (member.Shape is { } shape)
        {
            made.Bytes[i] = Element;
            var before = previous?.Collections[i];

            if (Unchanged(i, member, value, gate, previous)) made.Collections[i] = before;
            else if (member.Name == nameof(WorldSnapshot.TheftContainers) && value is IReadOnlySet<string> ids)
            {
                made.Collections[i] = ElementList.EncodeStableSet(shape, ids, before);
            }
            else made.Collections[i] = ElementList.Encode(shape, value, before);

            return;
        }

        made.Bytes[i] = Unchanged(i, member, value, gate, previous) ? previous!.Members[i] : EncodeBytes(i, member, value, previous);
    }

    /// <summary>
    /// Whether member <paramref name="index"/> cannot have changed since the previous send.
    /// </summary>
    static bool Unchanged(int index, WorldMember member, object? value, object? gate, StreamState? previous)
    {
        if (previous is null || !TrustReferences) return false;
        if (member.Gate is not null && index < previous.GateValues.Length && Equals(gate, previous.GateValues[index])) return true;
        if (index >= previous.Values.Length) return false;

        var before = previous.Values[index];
        if (value is null) return before is null;
        if (value.GetType().IsValueType) return value.Equals(before);

        return ReferenceEquals(value, before);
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
