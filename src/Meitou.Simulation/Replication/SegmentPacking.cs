using System.Buffers;
using System.IO.Compression;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A segment's payload as it goes on the wire: the bytes the encoders made, or those packed with <see cref="SegmentPacking"/>.
/// </summary>
/// <param name="Bytes">What goes on the wire.</param>
/// <param name="IsPacked">Whether <paramref name="Bytes"/> are packed (the segment's kind byte says so).</param>
public sealed record PackedSegment(ReadOnlyMemory<byte> Bytes, bool IsPacked);

/// <summary>
/// Brotli packing of the segments big enough to gain by it (docs/replication.md "Zone chunks and overlays"): a keyframe is mostly appearances, which pack
/// to a fifth. A packed payload is the unpacked length (varint) and the Brotli stream. The streams write their payloads once and share them between
/// the clients, so the packing is done once too, by the first fan-out thread that asks.
/// </summary>
public static class SegmentPacking
{
    /// <summary>
    /// The shortest payload tried by the default packer (keyframes).
    /// </summary>
    public const int MinLength = 512;

    /// <summary>
    /// The longest unpacked payload a reader takes (the transport's message limit).
    /// </summary>
    public const int MaxUnpacked = 8 * 1024 * 1024;

    /// <summary>
    /// Brotli's quality: 3 packs keyframes to 17 % at 0.13 ms a zone (quality 1: 19 %, 0.065 ms; 5: 14 %, 0.3 ms; Observed, probe).
    /// </summary>
    const int Quality = 3;

    /// <summary>
    /// Small zone deltas recur every send. In the co-op capture, trying 256-byte deltas saved another 5.6 % of payload bytes at quality 5.
    /// </summary>
    const int DeltaMinLength = 256;

    /// <summary>
    /// The quality for deltas. Larger values gave little further reduction in the same capture.
    /// </summary>
    const int DeltaQuality = 5;

    /// <summary>
    /// Brotli's window (log2 of bytes).
    /// </summary>
    const int Window = 22;

    /// <summary>
    /// A payload is kept packed when it is under this share of its length (percent).
    /// </summary>
    const int WorthPercent = 90;

    /// <summary>
    /// <paramref name="bytes"/> packed when that makes them clearly smaller, else as they are.
    /// </summary>
    public static PackedSegment Pack(byte[] bytes) => Pack(bytes, MinLength, Quality);

    /// <summary>
    /// Packs a change from the preceding send or a client's older baseline.
    /// </summary>
    internal static PackedSegment PackDelta(byte[] bytes) => Pack(bytes, DeltaMinLength, DeltaQuality);

    /// <summary>
    /// Tries the chosen compression settings and keeps the original bytes if the saving is too small.
    /// </summary>
    static PackedSegment Pack(byte[] bytes, int minimum, int quality)
    {
        if (bytes.Length < minimum) return new PackedSegment(bytes, false);

        int maxLength = VarUIntLength(bytes.Length) + BrotliEncoder.GetMaxCompressedLength(bytes.Length);
        var scratch = ArrayPool<byte>.Shared.Rent(maxLength);
        try
        {
            int head = WriteVarUInt(scratch, bytes.Length);
            if (!BrotliEncoder.TryCompress(bytes, scratch.AsSpan(head, maxLength - head), out int written, quality, Window))
                return new PackedSegment(bytes, false);

            int total = head + written;
            if (total * 100 >= bytes.Length * WorthPercent) return new PackedSegment(bytes, false);

            var packed = new byte[total];
            scratch.AsSpan(0, total).CopyTo(packed);
            return new PackedSegment(packed, true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>
    /// The payload <paramref name="packed"/> was made from. Throws <see cref="WireException"/> for bytes that are not a packed payload.
    /// </summary>
    public static byte[] Unpack(ReadOnlySpan<byte> packed)
    {
        int at = 0;
        ulong length = ReadVarUInt(packed, ref at);
        if (length > MaxUnpacked) throw new WireException("A packed segment unpacks to more than the message limit.");

        var bytes = new byte[(int)length];
        bool ok = BrotliDecoder.TryDecompress(packed[at..], bytes, out int written);
        if (!ok || written != bytes.Length) throw new WireException("A packed segment does not unpack to its length.");

        return bytes;
    }

    /// <summary>
    /// How many bytes <paramref name="value"/> takes as a varint.
    /// </summary>
    static int VarUIntLength(int value)
    {
        int length = 1;
        for (uint rest = (uint)value >> 7; rest != 0; rest >>= 7) length++;

        return length;
    }

    /// <summary>
    /// Writes <paramref name="value"/> as a varint at the start of <paramref name="into"/>; returns its length.
    /// </summary>
    static int WriteVarUInt(byte[] into, int value)
    {
        int at = 0;
        uint rest = (uint)value;

        while (rest >= 0x80)
        {
            into[at++] = (byte)(rest | 0x80);
            rest >>= 7;
        }
        into[at++] = (byte)rest;

        return at;
    }

    /// <summary>
    /// Reads a varint of <paramref name="span"/> at <paramref name="at"/>.
    /// </summary>
    static ulong ReadVarUInt(ReadOnlySpan<byte> span, ref int at)
    {
        ulong value = 0;

        for (int shift = 0; shift < 35; shift += 7)
        {
            if (at >= span.Length) throw new WireException("A packed segment ends inside its length.");

            byte b = span[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }

        throw new WireException("The length of a packed segment is too long.");
    }
}
