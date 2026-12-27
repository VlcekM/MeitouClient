namespace Meitou.Simulation.Replication;

/// <summary>
/// What a segment of a frame carries.
/// </summary>
public enum SegmentKind : byte
{
    /// <summary>
    /// A zone's characters and spatial members, or a separate player building stream (<see cref="ZoneKeys.BuildingStream"/>).
    /// </summary>
    Zone = 1,

    /// <summary>
    /// The public views that belong to no zone, and the tables the other segments name strings and clips by.
    /// </summary>
    Global = 2,

    /// <summary>
    /// A faction's overlay; the key is the faction's index.
    /// </summary>
    Faction = 3,

    /// <summary>
    /// A seat's overlay; the key is the seat's id.
    /// </summary>
    Seat = 4,

    /// <summary>
    /// The client's view left a zone: it drops it. No bytes.
    /// </summary>
    ZoneLeave = 5,

    /// <summary>
    /// The events of a send a client's streams wanted (<see cref="WorldEventSend.Segment"/>); the bytes <see cref="WorldEventDecoder"/> reads.
    /// </summary>
    Events = 6,

    /// <summary>
    /// The building streams in range, including empty zones so a replica can distinguish an unload from a demolition.
    /// </summary>
    BuildingView = 7,
}

/// <summary>
/// One segment of a frame.
/// </summary>
/// <param name="Kind">What it carries.</param>
/// <param name="Key">Its stream: a zone key, a faction index, a seat id, or 0.</param>
/// <param name="Keyframe">Whether it replaces the stream's state (otherwise it changes it).</param>
/// <param name="Payload">The bytes the encoders made.</param>
public readonly record struct FrameSegment(SegmentKind Kind, int Key, bool Keyframe, ReadOnlyMemory<byte> Payload);

/// <summary>
/// The wire frame (docs/replication.md "Zone chunks and overlays"): a header, then segments. The header is the magic byte, the version, a flags byte, the
/// epoch and the tick (varints); a segment is a kind byte (the keyframe flag in its top bit, the packed flag in the next), its key (varint), its length (varint)
/// and its bytes (a packed payload is unpacked on reading).
/// </summary>
public static class ReplicationFrame
{
    /// <summary>
    /// The first byte of a frame.
    /// </summary>
    public const byte Magic = 0xA7;

    /// <summary>
    /// The format's version.
    /// </summary>
    public const byte Version = 4;

    /// <summary>
    /// The bit of a segment's kind byte that says it is a keyframe.
    /// </summary>
    const byte KeyframeBit = 0x80;

    /// <summary>
    /// The bit of a segment's kind byte that says its payload is packed (<see cref="SegmentPacking"/>).
    /// </summary>
    const byte PackedBit = 0x40;

    /// <summary>
    /// Writes the header of a frame.
    /// </summary>
    public static void WriteHeader(WireWriter w, int epoch, long tick, byte flags = 0)
    {
        w.WriteByte(Magic);
        w.WriteByte(Version);
        w.WriteByte(flags);
        w.WriteVarUInt((ulong)epoch);
        w.WriteVarUInt((ulong)tick);
    }

    /// <summary>
    /// Writes one segment.
    /// </summary>
    public static void WriteSegment(WireWriter w, FrameSegment segment) => WriteSegment(w, segment, false);

    /// <summary>
    /// Writes one segment whose payload is <paramref name="packed"/> (<see cref="SegmentPacking.Pack"/>) or not.
    /// </summary>
    public static void WriteSegment(WireWriter w, FrameSegment segment, bool packed)
    {
        w.WriteByte((byte)((byte)segment.Kind | (segment.Keyframe ? KeyframeBit : 0) | (packed ? PackedBit : 0)));
        w.WriteVarUInt((uint)segment.Key);
        w.WriteVarUInt((ulong)segment.Payload.Length);
        w.WriteBytes(segment.Payload.Span);
    }

    /// <summary>
    /// Reads the header and the segments of <paramref name="frame"/>: each segment's payload is a slice of <paramref name="frame"/>, or its unpacked copy for a packed one. Throws
    /// <see cref="WireException"/> for bytes that are not a frame.
    /// </summary>
    public static (int Epoch, long Tick, byte Flags) Read(ReadOnlyMemory<byte> frame, List<FrameSegment> segments) =>
        Read(frame, segments, includeEvents: true);

    /// <summary>
    /// Reads the header and the segments of <paramref name="frame"/>, optionally skipping <see cref="SegmentKind.Events"/> without unpacking them.
    /// </summary>
    public static (int Epoch, long Tick, byte Flags) Read(ReadOnlyMemory<byte> frame, List<FrameSegment> segments, bool includeEvents)
    {
        var span = frame.Span;
        int at = 0;
        if (span.Length < 3 || span[0] != Magic || span[1] != Version) throw new WireException("Not a replication frame.");

        byte flags = span[2];
        at = 3;
        int epoch = (int)ReadVar(span, ref at);
        long tick = (long)ReadVar(span, ref at);

        while (at < span.Length)
        {
            byte kind = span[at++];
            int key = (int)(uint)ReadVar(span, ref at);
            int length = checked((int)ReadVar(span, ref at));
            if (length > span.Length - at) throw new WireException("A segment is longer than the frame.");

            var segmentKind = (SegmentKind)(kind & ~(KeyframeBit | PackedBit));
            if (includeEvents || segmentKind != SegmentKind.Events)
            {
                var payload = frame.Slice(at, length);
                if ((kind & PackedBit) != 0) payload = SegmentPacking.Unpack(payload.Span);

                segments.Add(new FrameSegment(segmentKind, key, (kind & KeyframeBit) != 0, payload));
            }

            at += length;
        }

        return (epoch, tick, flags);
    }

    /// <summary>
    /// Reads only segments whose <see cref="SegmentKind"/> equals <paramref name="wanted"/> from <paramref name="frame"/>, skipping and never
    /// unpacking all other segments.
    /// </summary>
    public static void ReadKind(ReadOnlyMemory<byte> frame, SegmentKind wanted, List<ReadOnlyMemory<byte>> payloads)
    {
        var span = frame.Span;
        int at = 0;
        if (span.Length < 3 || span[0] != Magic || span[1] != Version) return;

        at = 3;
        ReadVar(span, ref at);
        ReadVar(span, ref at);

        while (at < span.Length)
        {
            byte kind = span[at++];
            ReadVar(span, ref at);
            int length = checked((int)ReadVar(span, ref at));
            if (length > span.Length - at) return;

            if ((SegmentKind)(kind & ~(KeyframeBit | PackedBit)) == wanted)
            {
                var payload = frame.Slice(at, length);
                if ((kind & PackedBit) != 0) payload = SegmentPacking.Unpack(payload.Span);
                payloads.Add(payload);
            }

            at += length;
        }
    }

    /// <summary>
    /// Reads a varint of <paramref name="span"/> at <paramref name="at"/>.
    /// </summary>
    static ulong ReadVar(ReadOnlySpan<byte> span, ref int at)
    {
        ulong value = 0;

        for (int shift = 0; shift < 70; shift += 7)
        {
            if (at >= span.Length) throw new WireException("The frame ends inside a number.");

            byte b = span[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }

        throw new WireException("A number in the frame is too long.");
    }
}
