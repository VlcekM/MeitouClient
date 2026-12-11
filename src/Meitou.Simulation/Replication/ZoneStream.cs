namespace Meitou.Simulation.Replication;

/// <summary>
/// One zone's stream in a send: its characters' encoded units, the spatial members' elements in it, the change from the send before and the keyframe.
/// The payload is the characters' section (<see cref="CharSetCodec"/>), then the mask of the spatial members that follow (varint, a bit each by
/// <see cref="SpatialMember.Ordinal"/>) and each one's elements (<see cref="ElementList"/>: the places that changed, or all of them in a keyframe).
/// </summary>
internal sealed class ZoneStream
{
    #region State

    /// <summary>
    /// The encoded characters.
    /// </summary>
    public CharSet Set { get; }

    /// <summary>
    /// The spatial members' elements in the zone, by member ordinal (null: none).
    /// </summary>
    public ElementList?[] Lists { get; }

    /// <summary>
    /// The change from the send before (the whole zone as entering characters and new elements when the zone was not in it); empty when nothing changed.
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
    /// A stream of <paramref name="set"/> and <paramref name="lists"/> after <paramref name="delta"/>.
    /// </summary>
    ZoneStream(CharSet set, ElementList?[] lists, byte[] delta) => (Set, Lists, Delta) = (set, lists, delta);

    /// <summary>
    /// Whether the zone holds a character or an element.
    /// </summary>
    public bool HasContent => Set.Count > 0 || Lists.Any(static l => l is { IsEmpty: false });

    /// <summary>
    /// The whole zone as entering characters and new elements, written once and kept (any thread).
    /// </summary>
    public byte[] Keyframe => _keyframe ??= WriteKeyframe(Set, Lists);

    /// <summary>
    /// <see cref="Keyframe"/> as it goes on the wire, packed once and kept (any thread).
    /// </summary>
    public PackedSegment PackedKeyframe => _packedKeyframe ??= SegmentPacking.Pack(Keyframe);

    /// <summary>
    /// <see cref="Delta"/> as it goes on the wire, packed once and kept (any thread).
    /// </summary>
    public PackedSegment PackedDelta => _packedDelta ??= SegmentPacking.Pack(Delta);

    #endregion

    #region Encoding

    /// <summary>
    /// Encodes the zone's characters and the change from <paramref name="previous"/> (null: the zone was not in the send before).
    /// </summary>
    public static ZoneStream Encode(IReadOnlyList<CharacterSnapshot> characters, ElementList?[]? lists, ZoneStream? previous, WireTables tables,
        bool consecutive)
    {
        var set = CharSetEncoder.Encode(PublicUnits.Table, tables, characters, consecutive ? previous?.Set : null);
        lists ??= new ElementList?[SpatialMembers.All.Count];

        return new ZoneStream(set, lists, WriteDelta(previous?.Set, set, previous?.Lists, lists));
    }

    /// <summary>
    /// The change from <paramref name="held"/>, this zone's stream in an older send than the one this was encoded after (a client that was not sent
    /// the sends between); empty when nothing changed.
    /// </summary>
    public byte[] DeltaFrom(ZoneStream held) => WriteDelta(held.Set, Set, held.Lists, Lists, rebased: true);

    /// <summary>
    /// The change from the previous send's zone to this one (or from an older send's, <paramref name="rebased"/>); empty when nothing changed.
    /// </summary>
    static byte[] WriteDelta(CharSet? previousSet, CharSet set, ElementList?[]? previousLists, ElementList?[] lists, bool rebased = false)
    {
        var characters = CharSetCodec.WriteDelta(previousSet, set, rebased);
        var bytesOf = new byte[lists.Length][];
        ulong mask = 0;

        for (int k = 0; k < lists.Length; k++)
        {
            var (before, now) = (previousLists?[k] ?? ElementList.None, lists[k] ?? ElementList.None);
            if (ReferenceEquals(before, now) || now.WriteDelta(before) is not { Length: > 0 } bytes) continue;

            mask |= 1UL << k;
            bytesOf[k] = bytes;
        }

        return characters.Length == 0 && mask == 0 ? [] : Assemble(characters, mask, bytesOf);
    }

    /// <summary>
    /// The keyframe's bytes.
    /// </summary>
    static byte[] WriteKeyframe(CharSet set, ElementList?[] lists)
    {
        ulong mask = 0;
        var bytesOf = new byte[lists.Length][];

        for (int k = 0; k < lists.Length; k++)
        {
            if (lists[k] is not { IsEmpty: false } list) continue;

            mask |= 1UL << k;
            bytesOf[k] = list.WriteKeyframe();
        }

        return Assemble(CharSetCodec.WriteKeyframe(set), mask, bytesOf);
    }

    /// <summary>
    /// Joins the characters' section, the mask and the lists' bytes.
    /// </summary>
    static byte[] Assemble(byte[] characters, ulong mask, byte[][] bytesOf)
    {
        using var w = new WireWriter(characters.Length + 64);
        w.WriteBytes(characters.Length > 0 ? characters : [0, 0]);
        w.WriteVarUInt(mask);

        for (int k = 0; k < bytesOf.Length; k++)
        {
            if ((mask & (1UL << k)) != 0) w.WriteBytes(bytesOf[k]);
        }

        return w.ToArray();
    }

    #endregion
}
