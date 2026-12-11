namespace Meitou.Simulation.Replication;

/// <summary>
/// What one send holds of a stream that is not a zone (the global part, a faction's overlay, a seat's): the bytes of each member, in a fixed order, and
/// the character sets the stream carries. It is the state the next send diffs against and the keyframe is written from, and it makes the payload that
/// goes into a frame: a flag byte (1: a keyframe), what the stream starts with (<see cref="Preamble"/>), the mask of the members that follow (varint, a
/// bit each) and their bytes, then for each character set its leaves and records (<see cref="CharSetCodec"/>).
/// </summary>
internal sealed class StreamState
{
    /// <summary>
    /// The bytes of each member; a member unchanged since the previous send is the same array.
    /// </summary>
    public byte[][] Members { get; }

    /// <summary>
    /// The elements of each collection member (null for the others, whose bytes are in <see cref="Members"/>).
    /// </summary>
    public ElementList?[] Collections { get; }

    /// <summary>
    /// The value each member had (the object, for the next send to see it is the same one).
    /// </summary>
    public object?[] Values { get; }

    /// <summary>
    /// The value of each member's gate (a revision) when the bytes were made.
    /// </summary>
    public object?[] GateValues { get; }

    /// <summary>
    /// The character sets.
    /// </summary>
    public CharSet[] Sets { get; }

    /// <summary>
    /// The lists sent element by element (<see cref="ElementList"/>), after the character sets in a payload.
    /// </summary>
    public ElementList[] Lists { get; }

    /// <summary>
    /// What the stream starts with, written after the flag byte: given the writer and whether the payload is a keyframe (null: nothing).
    /// </summary>
    public Action<WireWriter, bool>? Preamble { get; }

    /// <summary>
    /// The change from the previous send's state (a keyframe when there was none): empty when nothing changed.
    /// </summary>
    public byte[] Delta { get; }

    /// <summary>
    /// The keyframe, written when first asked for.
    /// </summary>
    byte[]? _keyframe;

    /// <summary>
    /// <see cref="PackedKeyframe"/> once made.
    /// </summary>
    PackedSegment? _packedKeyframe;

    /// <summary>
    /// <see cref="PackedDelta"/> once made.
    /// </summary>
    PackedSegment? _packedDelta;

    /// <summary>
    /// A state of the given members and sets; <paramref name="preambleChanged"/> says whether what the preamble writes grew since
    /// <paramref name="previous"/>, which makes the delta.
    /// </summary>
    public StreamState(EncodedMembers members, CharSet[] sets, ElementList[] lists, Action<WireWriter, bool>? preamble, bool preambleChanged,
        StreamState? previous)
    {
        Lists = lists;
        Members = members.Bytes;
        Collections = members.Collections;
        Values = members.Values;
        GateValues = members.Gates;
        Sets = sets;
        Preamble = preamble;
        Delta = previous is null ? Keyframe : MakeDelta(previous, preamble, preambleChanged, rebased: false);
    }

    /// <summary>
    /// The state whole (written once, kept).
    /// </summary>
    public byte[] Keyframe => _keyframe ??= Write(keyframe: true, Preamble, MembersMask(null), [], []);

    /// <summary>
    /// <see cref="Keyframe"/> as it goes on the wire, packed once and kept (any thread).
    /// </summary>
    public PackedSegment PackedKeyframe => _packedKeyframe ??= SegmentPacking.Pack(Keyframe);

    /// <summary>
    /// <see cref="Delta"/> as it goes on the wire, packed once and kept (any thread).
    /// </summary>
    public PackedSegment PackedDelta => _packedDelta ??= SegmentPacking.Pack(Delta);

    /// <summary>
    /// The change from <paramref name="held"/>, this stream's state in an older send than the one this was made after (a client that was not sent the
    /// sends between): <paramref name="preamble"/> writes what the stream starts with as of <paramref name="held"/>, and
    /// <paramref name="preambleChanged"/> says whether that grew since. Empty when nothing changed.
    /// </summary>
    public byte[] DeltaFrom(StreamState held, Action<WireWriter, bool>? preamble, bool preambleChanged) =>
        MakeDelta(held, preamble, preambleChanged, rebased: true);

    /// <summary>
    /// The mask of the members that differ from <paramref name="previous"/> (every member for none).
    /// </summary>
    ulong MembersMask(StreamState? previous)
    {
        ulong mask = 0;

        for (int i = 0; i < Members.Length; i++)
        {
            if (previous is null || !SameMember(previous, i)) mask |= 1UL << i;
        }

        return mask;
    }

    /// <summary>
    /// Whether member <paramref name="i"/> is what <paramref name="previous"/> held: the same bytes, or the same elements.
    /// </summary>
    bool SameMember(StreamState previous, int i) =>
        Collections[i] is null ? ReferenceEquals(Members[i], previous.Members[i]) : ReferenceEquals(Collections[i], previous.Collections[i]);

    /// <summary>
    /// The payload of what changed since <paramref name="previous"/>, empty if nothing did; <paramref name="rebased"/>: <paramref name="previous"/> is
    /// an older send's state than the one this was made after.
    /// </summary>
    byte[] MakeDelta(StreamState previous, Action<WireWriter, bool>? preamble, bool preambleChanged, bool rebased)
    {
        ulong mask = MembersMask(previous);
        var setDeltas = new byte[Sets.Length + Lists.Length][];
        var collectionDeltas = CollectionDeltas(previous, mask);
        bool changed = mask != 0 || preambleChanged;

        for (int i = 0; i < Sets.Length; i++)
        {
            setDeltas[i] = CharSetCodec.WriteDelta(previous.Sets[i], Sets[i], rebased);
            changed |= setDeltas[i].Length > 0;
        }

        for (int i = 0; i < Lists.Length; i++)
        {
            setDeltas[Sets.Length + i] = Lists[i].WriteDelta(previous.Lists[i]);
            changed |= setDeltas[Sets.Length + i].Length > 0;
        }

        return changed ? Write(keyframe: false, preamble, mask, setDeltas, collectionDeltas) : [];
    }

    /// <summary>
    /// What each collection member of <paramref name="mask"/> changed since <paramref name="previous"/> (null for the other members).
    /// </summary>
    byte[]?[] CollectionDeltas(StreamState previous, ulong mask)
    {
        var deltas = new byte[]?[Members.Length];

        for (int i = 0; i < deltas.Length; i++)
        {
            if ((mask & (1UL << i)) == 0 || Collections[i] is not { } elements) continue;

            deltas[i] = previous.Collections[i] is { } before ? elements.WriteDelta(before) : elements.WriteKeyframe();
            if (deltas[i]!.Length == 0) deltas[i] = elements.WriteUnchanged();
        }

        return deltas;
    }

    /// <summary>
    /// Writes a payload that starts with what <paramref name="preamble"/> writes.
    /// </summary>
    byte[] Write(bool keyframe, Action<WireWriter, bool>? preamble, ulong mask, byte[][] setDeltas, byte[]?[] collectionDeltas)
    {
        using var w = new WireWriter(1024);
        w.WriteByte(keyframe ? (byte)1 : (byte)0);
        preamble?.Invoke(w, keyframe);
        w.WriteVarUInt(mask);

        for (int i = 0; i < Members.Length; i++)
        {
            if ((mask & (1UL << i)) != 0) w.WriteBytes(MemberBytes(i, keyframe, collectionDeltas));
        }

        for (int i = 0; i < Sets.Length; i++)
        {
            var bytes = keyframe ? CharSetCodec.WriteKeyframe(Sets[i]) : setDeltas[i];
            w.WriteBytes(bytes.Length > 0 ? bytes : [0, 0]);
        }

        for (int i = 0; i < Lists.Length; i++)
        {
            var bytes = keyframe ? Lists[i].WriteKeyframe() : setDeltas[Sets.Length + i];
            w.WriteBytes(bytes.Length > 0 ? bytes : Lists[i].WriteUnchanged());
        }

        return w.ToArray();
    }

    /// <summary>
    /// The bytes member <paramref name="i"/> goes into a payload as: its own, or for a collection its elements (all of them in a keyframe, else what
    /// changed).
    /// </summary>
    byte[] MemberBytes(int i, bool keyframe, byte[]?[] collectionDeltas)
    {
        if (Collections[i] is not { } elements) return Members[i];

        return keyframe ? elements.WriteKeyframe() : collectionDeltas[i]!;
    }
}
