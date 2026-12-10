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
    /// A state of the given members and sets; <paramref name="preambleChanged"/> says whether what the preamble writes grew since
    /// <paramref name="previous"/>, which makes the delta.
    /// </summary>
    public StreamState(byte[][] members, object?[] values, object?[] gateValues, CharSet[] sets, ElementList[] lists,
        Action<WireWriter, bool>? preamble, bool preambleChanged, StreamState? previous)
    {
        Lists = lists;
        Members = members;
        Values = values;
        GateValues = gateValues;
        Sets = sets;
        Preamble = preamble;
        Delta = previous is null ? Keyframe : MakeDelta(previous, preambleChanged);
    }

    /// <summary>
    /// The state whole (written once, kept).
    /// </summary>
    public byte[] Keyframe => _keyframe ??= Write(keyframe: true, MembersMask(null), []);

    /// <summary>
    /// The mask of the members that differ from <paramref name="previous"/> (every member for none).
    /// </summary>
    ulong MembersMask(StreamState? previous)
    {
        ulong mask = 0;

        for (int i = 0; i < Members.Length; i++)
        {
            if (previous is null || !ReferenceEquals(Members[i], previous.Members[i])) mask |= 1UL << i;
        }

        return mask;
    }

    /// <summary>
    /// The payload of what changed since <paramref name="previous"/>, empty if nothing did.
    /// </summary>
    byte[] MakeDelta(StreamState previous, bool preambleChanged)
    {
        ulong mask = MembersMask(previous);
        var setDeltas = new byte[Sets.Length + Lists.Length][];
        bool changed = mask != 0 || preambleChanged;

        for (int i = 0; i < Sets.Length; i++)
        {
            setDeltas[i] = CharSetCodec.WriteDelta(previous.Sets[i], Sets[i]);
            changed |= setDeltas[i].Length > 0;
        }

        for (int i = 0; i < Lists.Length; i++)
        {
            setDeltas[Sets.Length + i] = Lists[i].WriteDelta(previous.Lists[i]);
            changed |= setDeltas[Sets.Length + i].Length > 0;
        }

        return changed ? Write(keyframe: false, mask, setDeltas) : [];
    }

    /// <summary>
    /// Writes a payload.
    /// </summary>
    byte[] Write(bool keyframe, ulong mask, byte[][] setDeltas)
    {
        using var w = new WireWriter(1024);
        w.WriteByte(keyframe ? (byte)1 : (byte)0);
        Preamble?.Invoke(w, keyframe);
        w.WriteVarUInt(mask);

        for (int i = 0; i < Members.Length; i++)
        {
            if ((mask & (1UL << i)) != 0) w.WriteBytes(Members[i]);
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
}
