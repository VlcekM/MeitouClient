namespace Meitou.Simulation.Replication;

/// <summary>
/// What one send holds of a stream that is not a zone (the global part, a faction's overlay, a seat's): the bytes of each member, in a fixed order, and
/// the character sets the stream carries. It is the state the next send diffs against and the keyframe is written from, and it makes the payload that
/// goes into a frame: a flag byte (1: a keyframe, 2: a compact clock update), what the stream starts with (<see cref="Preamble"/>), the mask of the
/// members that follow (varint, a bit each) and their bytes, then for each character set its leaves and records (<see cref="CharSetCodec"/>).
/// </summary>
internal sealed class StreamState : ReplicationStream
{
    /// <summary>
    /// The faction this seat's private overlay was captured for. Ignored for non-seat streams.
    /// </summary>
    internal int SeatFaction { get; init; } = -1;

    /// <summary>
    /// Shared empty character delta bytes (zero leaves, zero records).
    /// </summary>
    static readonly byte[] EmptyCharacters = [0, 0];

    /// <summary>
    /// Scratch writer for assembling stream payloads, one per thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_write;

    /// <summary>
    /// The delta when there is a previous send. The first send uses the keyframe.
    /// </summary>
    readonly byte[]? _delta;

    /// <summary>
    /// The bytes of each member; a member unchanged since the previous send is the same array.
    /// </summary>
    public byte[][] Members { get; }

    /// <summary>
    /// The elements of each collection member (null for the others, whose bytes are in <see cref="Members"/>).
    /// </summary>
    public ElementList?[] Collections { get; }

    /// <summary>
    /// The global clock's state for compact deltas, kept when the source snapshot references are detached.
    /// </summary>
    public ClockDelta? Clock { get; }

    /// <summary>
    /// The value each member had (cleared once a newer send supersedes this one so slow clients holding this baseline do not pin old snapshots).
    /// </summary>
    object?[]? _values;

    /// <summary>
    /// The value each member had (the object, for the next send to see it is the same one).
    /// </summary>
    public object?[] Values => _values ?? [];

    /// <summary>
    /// Releases retained snapshot object references once this stream is no longer the immediate previous send.
    /// </summary>
    internal void DetachSources()
    {
        _values = null;
        for (int i = 0; i < Sets.Length; i++) Sets[i].DetachSources();
    }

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
    public override byte[] Delta => _delta ?? Keyframe;

    /// <summary>
    /// A state of the given members and sets; <paramref name="preambleChanged"/> says whether what the preamble writes grew since
    /// <paramref name="previous"/>, which makes the delta.
    /// </summary>
    public StreamState(EncodedMembers members, CharSet[] sets, ElementList[] lists, Action<WireWriter, bool>? preamble, bool preambleChanged,
        StreamState? previous, ClockDelta? clock = null)
    {
        Lists = lists;
        Members = members.Bytes;
        Collections = members.Collections;
        _values = members.Values;
        GateValues = members.Gates;
        Sets = sets;
        Preamble = preamble;
        Clock = clock;

        if (previous is not null) _delta = MakeDelta(previous, preamble, preambleChanged, rebased: false);
    }

    /// <summary>
    /// Writes every member and character set.
    /// </summary>
    protected override byte[] BuildKeyframe() => Write(keyframe: true, Preamble, MembersMask(null), [], []);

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
        var clock = Clock is { } current && (mask & (1UL << ClockDelta.Ordinal)) != 0 && current.CanPatch(previous.Clock) ? current : null;
        int tailCount = Sets.Length + Lists.Length;
        byte[][] setDeltas = tailCount > 0 ? new byte[tailCount][] : [];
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

        return changed ? Write(keyframe: false, preamble, mask, setDeltas, collectionDeltas, clock) : [];
    }

    /// <summary>
    /// What each collection member of <paramref name="mask"/> changed since <paramref name="previous"/> (null for the other members).
    /// </summary>
    byte[]?[] CollectionDeltas(StreamState previous, ulong mask)
    {
        if (mask == 0) return [];

        byte[]?[]? deltas = null;

        for (int i = 0; i < Members.Length; i++)
        {
            if ((mask & (1UL << i)) == 0 || Collections[i] is not { } elements) continue;

            deltas ??= new byte[]?[Members.Length];
            deltas[i] = previous.Collections[i] is { } before ? elements.WriteDelta(before) : elements.WriteKeyframe();
            if (deltas[i]!.Length == 0) deltas[i] = elements.WriteUnchanged();
        }

        return deltas ?? [];
    }

    /// <summary>
    /// Writes a payload that starts with what <paramref name="preamble"/> writes.
    /// </summary>
    byte[] Write(bool keyframe, Action<WireWriter, bool>? preamble, ulong mask, byte[][] setDeltas, byte[]?[] collectionDeltas,
        ClockDelta? clock = null)
    {
        var w = s_write ??= new WireWriter(1024);
        w.Reset();
        byte flags = keyframe ? (byte)1 : (byte)0;
        if (clock is not null) flags |= ClockDelta.Flag;
        w.WriteByte(flags);
        preamble?.Invoke(w, keyframe);
        w.WriteVarUInt(mask);

        for (int i = 0; i < Members.Length; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;

            if (clock is not null && i == ClockDelta.Ordinal) clock.Write(w);
            else w.WriteBytes(MemberBytes(i, keyframe, collectionDeltas));
        }

        for (int i = 0; i < Sets.Length; i++)
        {
            var bytes = keyframe ? CharSetCodec.WriteKeyframe(Sets[i]) : setDeltas[i];
            w.WriteBytes(bytes.Length > 0 ? bytes : EmptyCharacters);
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
