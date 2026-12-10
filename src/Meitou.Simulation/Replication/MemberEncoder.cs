namespace Meitou.Simulation.Replication;

/// <summary>
/// Encodes the members of a <see cref="WorldSnapshot"/> a stream carries, keeping the previous send's bytes (the same array) for a member that did not
/// change, so a send costs the encoding of what moved. A member is unchanged without being encoded when the object is the one before (the publish gives
/// the last list again while it is unchanged, docs/simulation.md "Snapshots") or its gate (a revision, <see cref="WorldMember.Gate"/>) did not move;
/// otherwise it is encoded and its bytes compared. <see cref="TrustReferences"/> turns the two shortcuts off, for a check.
/// </summary>
internal static class MemberEncoder
{
    /// <summary>
    /// Whether an object seen again, or a gate that did not move, stands for an unchanged member.
    /// </summary>
    public static bool TrustReferences { get; set; } = true;

    /// <summary>
    /// The bytes, objects and gate values of <paramref name="members"/> in <paramref name="snapshot"/>, followed by the <paramref name="extras"/>
    /// (bytes made by the caller, each of which becomes the previous send's array when equal to it). <paramref name="previous"/> is the stream's state
    /// in the send before (null: none).
    /// </summary>
    public static (byte[][] Bytes, object?[] Values, object?[] Gates) Encode(IReadOnlyList<WorldMember> members, WorldSnapshot snapshot,
        StreamState? previous, byte[][] extras)
    {
        int count = members.Count + extras.Length;
        var bytes = new byte[count][];
        var values = new object?[count];
        var gates = new object?[count];

        for (int i = 0; i < members.Count; i++)
        {
            var member = members[i];
            values[i] = member.Get(snapshot);
            gates[i] = member.Gate?.Get(snapshot);
            bytes[i] = Unchanged(i, member, values[i], gates[i], previous) ?? EncodeMember(i, member, snapshot, previous);
        }

        for (int k = 0; k < extras.Length; k++) bytes[members.Count + k] = SameAs(extras[k], previous, members.Count + k);

        return (bytes, values, gates);
    }

    /// <summary>
    /// The previous send's bytes of a member that cannot have changed (null: encode it).
    /// </summary>
    static byte[]? Unchanged(int index, WorldMember member, object? value, object? gate, StreamState? previous)
    {
        if (previous is null || !TrustReferences) return null;
        if (member.Gate is not null && Equals(gate, previous.GateValues[index])) return previous.Members[index];

        return value is not null && !value.GetType().IsValueType && ReferenceEquals(value, previous.Values[index]) ? previous.Members[index] : null;
    }

    /// <summary>
    /// Encodes a member and takes the previous send's array when the bytes are the same.
    /// </summary>
    static byte[] EncodeMember(int index, WorldMember member, WorldSnapshot snapshot, StreamState? previous) =>
        SameAs(member.Encode(snapshot, Scratch), previous, index);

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
    /// <paramref name="bytes"/>, or the previous send's array for member <paramref name="index"/> when it holds the same bytes.
    /// </summary>
    public static byte[] SameAs(byte[] bytes, StreamState? previous, int index) =>
        previous is not null && bytes.AsSpan().SequenceEqual(previous.Members[index]) ? previous.Members[index] : bytes;
}
