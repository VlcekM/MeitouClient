namespace Meitou.Simulation.Replication;

/// <summary>
/// Character sections in wire order, held inline. A seat carries the first, a faction all three and the global stream none.
/// A present but empty section still writes the two empty counts.
/// </summary>
internal readonly record struct StreamSets(CharSet? Characters, CharSet? Revealed = null, CharSet? Details = null);

/// <summary>
/// What one send holds of a stream that is not a zone (the global part, a faction's overlay, a seat's): the bytes of each member, in a fixed order, and
/// the character sets the stream carries. It is the state the next send diffs against and the keyframe is written from, and it makes the payload that
/// goes into a frame: a flag byte (1: a keyframe, 2: a compact clock update), what the stream starts with (<see cref="Preamble"/>), the mask of the
/// members that follow (varint, a bit each) and their bytes, then for each character set its leaves and records (<see cref="CharSetCodec"/>).
/// </summary>
internal sealed class StreamState : ReplicationStream
{
    #region State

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
    /// The value of each member's gate (a revision) when the bytes were made.
    /// </summary>
    public object?[] GateValues { get; }

    /// <summary>
    /// The character sets.
    /// </summary>
    public StreamSets Sets { get; }

    /// <summary>
    /// The list after the character sets, either global site order, faction machines or absent for seats.
    /// </summary>
    public ElementList? MachineList { get; }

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
    public StreamState(EncodedMembers members, StreamSets sets, ElementList? machineList, Action<WireWriter, bool>? preamble, bool preambleChanged,
        StreamState? previous, ClockDelta? clock = null)
    {
        MachineList = machineList;
        Members = members.Bytes;
        Collections = members.Collections;
        _values = members.Values;
        GateValues = members.Gates;
        Sets = sets;
        Preamble = preamble;
        Clock = clock;

        if (previous is not null) _delta = Write(previous, preamble, preambleChanged, rebased: false);
    }

    /// <summary>
    /// Reuse an overlay once its previous delta was already empty and every captured section, including its source references, is unchanged.
    /// A nonempty previous delta belongs to its own baseline and must never be replayed as the next delta.
    /// </summary>
    internal static StreamState Overlay(EncodedMembers members, StreamSets sets, ElementList? machines, StreamState? previous, int seatFaction = -1)
    {
        if (previous is { _delta.Length: 0 } && previous.SeatFaction == seatFaction && previous.Sets == sets
            && ReferenceEquals(previous.MachineList, machines) && ReferenceEquals(previous.Members, members.Bytes)
            && ReferenceEquals(previous.Collections, members.Collections) && ReferenceEquals(previous.GateValues, members.Gates)
            && ReferenceEquals(previous.Values, members.Values))
        {
            return previous;
        }

        return new StreamState(members, sets, machines, null, false, previous) { SeatFaction = seatFaction };
    }

    /// <summary>
    /// Drops this stream's reference when superseded. The next send may still share the entire immutable source column.
    /// </summary>
    internal void DetachSources()
    {
        _values = null;
        Sets.Characters?.DetachSources();
        Sets.Revealed?.DetachSources();
        Sets.Details?.DetachSources();
    }

    #endregion

    #region Payloads

    /// <summary>
    /// Writes every member and character set.
    /// </summary>
    protected override byte[] BuildKeyframe() => Write(null, Preamble, preambleChanged: true, rebased: false);

    /// <summary>
    /// The change from <paramref name="held"/>, this stream's state in an older send than the one this was made after (a client that was not sent the
    /// sends between): <paramref name="preamble"/> writes what the stream starts with as of <paramref name="held"/>, and
    /// <paramref name="preambleChanged"/> says whether that grew since. Empty when nothing changed.
    /// </summary>
    public byte[] DeltaFrom(StreamState held, Action<WireWriter, bool>? preamble, bool preambleChanged) =>
        Write(held, preamble, preambleChanged, rebased: true);

    /// <summary>
    /// The mask of the members that differ from <paramref name="previous"/> (every member for none).
    /// </summary>
    ulong MembersMask(StreamState? previous)
    {
        if (previous is not null && ReferenceEquals(Members, previous.Members) && ReferenceEquals(Collections, previous.Collections)) return 0;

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
    /// Writes each section into a single scratch writer. Only a changed payload needs its own array. A null baseline writes the whole
    /// stream, and a rebased delta compares against an older send than the one this was made after.
    /// </summary>
    byte[] Write(StreamState? previous, Action<WireWriter, bool>? preamble, bool preambleChanged, bool rebased)
    {
        bool keyframe = previous is null;
        ulong mask = MembersMask(previous);
        var clock = previous is not null && Clock is { } current && (mask & (1UL << ClockDelta.Ordinal)) != 0 && current.CanPatch(previous.Clock)
            ? current
            : null;

        var w = s_write ??= new WireWriter(1024);
        w.Reset();
        byte flags = keyframe ? (byte)1 : (byte)0;
        if (clock is not null) flags |= ClockDelta.Flag;
        w.WriteByte(flags);
        preamble?.Invoke(w, keyframe);
        w.WriteVarUInt(mask);
        WriteMembers(w, mask, previous, clock);

        bool changed = keyframe || mask != 0 || preambleChanged;
        changed |= WriteCharacters(w, previous, rebased);
        if (MachineList is not null) changed |= WriteList(w, MachineList, previous?.MachineList);

        return changed ? w.ToArray() : [];
    }

    /// <summary>
    /// Writes the selected members, including the list length and zero changes for a selected collection with the same contents.
    /// </summary>
    void WriteMembers(WireWriter w, ulong mask, StreamState? previous, ClockDelta? clock)
    {
        if (mask == 0) return;

        for (int i = 0; i < Members.Length; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;

            if (clock is not null && i == ClockDelta.Ordinal) clock.Write(w);
            else if (Collections[i] is { } list) WriteList(w, list, previous?.Collections[i]);
            else w.WriteBytes(Members[i]);
        }
    }

    /// <summary>
    /// Writes the character sections, including an empty marker for an unchanged set.
    /// </summary>
    bool WriteCharacters(WireWriter w, StreamState? previous, bool rebased)
    {
        bool changed = WriteSet(w, Sets.Characters, previous?.Sets.Characters, rebased);
        changed |= WriteSet(w, Sets.Revealed, previous?.Sets.Revealed, rebased);
        changed |= WriteSet(w, Sets.Details, previous?.Sets.Details, rebased);

        return changed;
    }

    /// <summary>
    /// An absent section has no bytes. An unchanged section still needs the counts before the next one.
    /// </summary>
    static bool WriteSet(WireWriter w, CharSet? set, CharSet? previous, bool rebased)
    {
        if (set is null) return false;
        if (CharSetCodec.WriteDeltaInto(previous, set, w, rebased)) return true;

        w.WriteBytes(EmptyCharacters);
        return false;
    }

    /// <summary>
    /// Writes one list, reporting whether its contents changed.
    /// </summary>
    static bool WriteList(WireWriter w, ElementList list, ElementList? previous)
    {
        if (previous is null)
        {
            list.WriteKeyframeInto(w);
            return true;
        }

        if (list.WriteDeltaInto(previous, w)) return true;

        list.WriteUnchangedInto(w);
        return false;
    }

    #endregion
}
