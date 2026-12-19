using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// How a link's messages (up to <see cref="IConnection.MaxMessageBytes"/>) travel over Steam's messages, which are at most 512 KiB: a message is cut into
/// chunks of <see cref="MaxChunkBytes"/>, each led by a byte that says whether more follow. The connection is reliable and ordered, so the chunks of one
/// message arrive together and in order.
/// </summary>
static class SteamMessageFraming
{
    /// <summary>
    /// The lead byte of a message's last chunk (and of a message of one chunk).
    /// </summary>
    public const byte Last = 0;

    /// <summary>
    /// The lead byte of a chunk that more follow.
    /// </summary>
    public const byte More = 1;

    /// <summary>
    /// The lead byte of a single-packet unreliable datagram (bypasses ordered chunk assembly).
    /// </summary>
    public const byte Unreliable = 2;

    /// <summary>
    /// The most message bytes in a chunk; with the lead byte it is under <c>k_cbMaxSteamNetworkingSocketsMessageSizeSend</c>, 512 KiB.
    /// </summary>
    public const int MaxChunkBytes = 480 * 1024;

    /// <summary>
    /// The bytes after the lead byte of chunk number <paramref name="index"/> of a message of <paramref name="length"/> bytes.
    /// </summary>
    public static (int Offset, int Length, byte Lead) Chunk(int length, int index)
    {
        int offset = index * MaxChunkBytes;
        int size = Math.Min(MaxChunkBytes, length - offset);
        return (offset, size, offset + size >= length ? Last : More);
    }

    /// <summary>
    /// The number of chunks a message of <paramref name="length"/> bytes takes (an empty message takes one).
    /// </summary>
    public static int ChunkCount(int length) => Math.Max(1, (length + MaxChunkBytes - 1) / MaxChunkBytes);
}

/// <summary>
/// Puts a connection's chunks back into messages (<see cref="SteamMessageFraming"/>).
/// </summary>
sealed class SteamMessageAssembler
{
    /// <summary>
    /// The chunks of the message not yet complete; null between messages.
    /// </summary>
    MemoryStream? _partial;

    /// <summary>
    /// Takes one chunk; true with the message when it completes one. Throws <see cref="InvalidDataException"/> for an empty chunk, an unknown lead byte or
    /// a message over <see cref="IConnection.MaxMessageBytes"/>.
    /// </summary>
    public bool TryAdd(ReadOnlySpan<byte> chunk, out PooledMessage message)
    {
        message = default;
        if (chunk.Length == 0 || chunk[0] > SteamMessageFraming.More) throw new InvalidDataException("a malformed chunk");

        var body = chunk[1..];
        if (_partial is null && chunk[0] == SteamMessageFraming.Last)
        {
            message = PooledMessage.Copy(body);
            return true;
        }

        _partial ??= new MemoryStream();
        if (_partial.Length + body.Length > IConnection.MaxMessageBytes) throw new InvalidDataException("a message over the size limit");

        _partial.Write(body);
        if (chunk[0] == SteamMessageFraming.More) return false;

        message = PooledMessage.Copy(_partial.GetBuffer().AsSpan(0, (int)_partial.Length));
        _partial = null;
        return true;
    }
}
