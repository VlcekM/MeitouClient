namespace Meitou.Simulation.Replication;

/// <summary>
/// One zone's stream in a send: its characters' encoded units, the spatial members' elements in it, the change from the send before and the keyframe.
/// The payload is the characters' section (<see cref="CharSetCodec"/>), then the mask of the spatial members that follow (varint, a bit each by
/// <see cref="SpatialMember.Ordinal"/>) and each one's elements (<see cref="ElementList"/>: the places that changed, or all of them in a keyframe).
/// </summary>
internal sealed class ZoneStream : ReplicationStream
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
    public override byte[] Delta { get; }

    /// <summary>
    /// A stream of <paramref name="set"/> and <paramref name="lists"/> after <paramref name="delta"/>.
    /// </summary>
    ZoneStream(CharSet set, ElementList?[] lists, byte[] delta) => (Set, Lists, Delta) = (set, lists, delta);

    /// <summary>
    /// Shared empty character delta bytes (zero leaves, zero records).
    /// </summary>
    static readonly byte[] EmptyCharacters = [0, 0];

    /// <summary>
    /// Shared empty spatial list array for zones without spatial elements.
    /// </summary>
    static readonly ElementList?[] EmptyLists = new ElementList?[SpatialMembers.All.Count];

    /// <summary>
    /// Scratch writer for assembling zone payloads, one per thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_assemble;

    /// <summary>
    /// Releases retained snapshot references on <see cref="Set"/> once a newer send supersedes this one.
    /// </summary>
    internal void DetachSources() => Set.DetachSources();

    /// <summary>
    /// Whether the zone holds a character or an element.
    /// </summary>
    public bool HasContent
    {
        get
        {
            if (Set.Count > 0) return true;
            if (ReferenceEquals(Lists, EmptyLists)) return false;

            for (int i = 0; i < Lists.Length; i++)
            {
                if (Lists[i] is { IsEmpty: false }) return true;
            }

            return false;
        }
    }

    #endregion

    #region Encoding

    /// <summary>
    /// Encodes the zone's characters and the change from <paramref name="previous"/> (null: the zone was not in the send before).
    /// </summary>
    public static ZoneStream Encode(IReadOnlyList<CharacterSnapshot> characters, ElementList?[]? lists, ZoneStream? previous, WireTables tables,
        bool consecutive)
    {
        var set = CharSetEncoder.Encode(PublicUnits.Table, tables, characters, previous?.Set, consecutive);
        lists ??= EmptyLists;
        if (previous is not null && ReferenceEquals(set.Data, previous.Set.Data) && ReferenceEquals(set.Ids, previous.Set.Ids)
            && ReferenceEquals(set.Shared, previous.Set.Shared) && SameLists(previous.Lists, lists))
        {
            return new ZoneStream(set, lists, []);
        }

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
        var w = s_assemble ??= new WireWriter(1024);
        w.Reset();
        bool charsChanged = CharSetCodec.WriteDeltaInto(previousSet, set, w, rebased);
        byte[][]? bytesOf = null;   // made at the first list that changed: most zones' lists do not
        ulong mask = 0;

        for (int k = 0; k < lists.Length; k++)
        {
            var (before, now) = (previousLists?[k] ?? ElementList.None, lists[k] ?? ElementList.None);
            if (ReferenceEquals(before, now) || now.WriteDelta(before) is not { Length: > 0 } bytes) continue;

            mask |= 1UL << k;
            bytesOf ??= new byte[lists.Length][];
            bytesOf[k] = bytes;
        }

        if (!charsChanged && mask == 0) return [];
        if (!charsChanged) w.WriteBytes(EmptyCharacters);

        w.WriteVarUInt(mask);
        if (bytesOf is not null)
        {
            for (int k = 0; k < bytesOf.Length; k++)
            {
                if ((mask & (1UL << k)) != 0) w.WriteBytes(bytesOf[k]);
            }
        }

        return w.ToArray();
    }

    /// <summary>
    /// The keyframe's bytes.
    /// </summary>
    protected override byte[] BuildKeyframe()
    {
        var w = s_assemble ??= new WireWriter(1024);
        w.Reset();
        CharSetCodec.WriteKeyframeInto(Set, w);
        ulong mask = 0;
        var bytesOf = new byte[Lists.Length][];

        for (int k = 0; k < Lists.Length; k++)
        {
            if (Lists[k] is not { IsEmpty: false } list) continue;

            mask |= 1UL << k;
            bytesOf[k] = list.WriteKeyframe();
        }

        w.WriteVarUInt(mask);
        for (int k = 0; k < bytesOf.Length; k++)
        {
            if ((mask & (1UL << k)) != 0) w.WriteBytes(bytesOf[k]);
        }

        return w.ToArray();
    }

    /// <summary>
    /// Whether two spatial list arrays carry the same <see cref="ElementList"/> instance at every ordinal.
    /// </summary>
    static bool SameLists(ElementList?[] a, ElementList?[] b)
    {
        if (ReferenceEquals(a, b)) return true;

        for (int k = 0; k < a.Length; k++)
        {
            if (!ReferenceEquals(a[k] ?? ElementList.None, b[k] ?? ElementList.None)) return false;
        }

        return true;
    }

    #endregion
}
