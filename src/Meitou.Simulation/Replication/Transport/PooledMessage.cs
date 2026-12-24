using System.Buffers;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// One message on a connection, in a buffer rented from <see cref="ArrayPool{T}"/>: whoever takes it <see cref="Dispose"/>s it exactly once.
/// </summary>
public readonly struct PooledMessage : IDisposable
{
    /// <summary>
    /// The rented buffer (null for the default value).
    /// </summary>
    readonly byte[]? _buffer;

    /// <summary>
    /// A message holding <paramref name="buffer"/>'s first <paramref name="length"/> bytes.
    /// </summary>
    PooledMessage(byte[] buffer, int length)
    {
        _buffer = buffer;
        Length = length;
    }

    /// <summary>
    /// Local stopwatch time the transport queued the complete message, or zero for an unstamped message.
    /// </summary>
    internal long QueuedAt { get; init; }

    /// <summary>
    /// The message's bytes.
    /// </summary>
    public int Length { get; }

    /// <summary>
    /// The message's bytes; valid until it is disposed.
    /// </summary>
    public ReadOnlySpan<byte> Span => _buffer is null ? default : _buffer.AsSpan(0, Length);

    /// <summary>
    /// The message's bytes as memory; valid until it is disposed.
    /// </summary>
    public ReadOnlyMemory<byte> Memory => _buffer is null ? default : _buffer.AsMemory(0, Length);

    /// <summary>
    /// A message with a copy of <paramref name="bytes"/> in a rented buffer.
    /// </summary>
    public static PooledMessage Copy(ReadOnlySpan<byte> bytes)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(bytes.Length, 1));
        bytes.CopyTo(buffer);
        return new PooledMessage(buffer, bytes.Length);
    }

    /// <summary>
    /// A message of <paramref name="length"/> bytes a socket read fills, in a rented buffer.
    /// </summary>
    public static PooledMessage Rent(int length) => new(ArrayPool<byte>.Shared.Rent(Math.Max(length, 1)), length);

    /// <summary>
    /// The message's buffer, to fill after <see cref="Rent"/>.
    /// </summary>
    public Memory<byte> Fill => _buffer is null ? default : _buffer.AsMemory(0, Length);

    /// <summary>
    /// Gives the buffer back.
    /// </summary>
    public void Dispose()
    {
        if (_buffer is not null) ArrayPool<byte>.Shared.Return(_buffer);
    }
}
