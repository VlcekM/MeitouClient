using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// What a TCP connection bounds (docs/replication.md "Transport and fan-out").
/// </summary>
public sealed record TcpOptions
{
    /// <summary>
    /// The bytes a connection queues for sending before <see cref="IConnection.TrySend"/> refuses (a peer that reads slower than the sender writes).
    /// </summary>
    public int MaxOutboundBytes { get; init; } = IConnection.DefaultOutboundBytes;

    /// <summary>
    /// The bytes of received messages waiting to be taken before the connection stops reading its socket (TCP's own flow control then slows the peer).
    /// </summary>
    public int MaxInboundBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>
    /// How long a closing connection may take to write what it still holds before its socket is dropped.
    /// </summary>
    public TimeSpan CloseGrace { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// A TCP link: each message is a 4-byte little-endian length and its bytes; Nagle's algorithm is off. A reader task and a writer task (the thread
/// pool's) move the bytes; <see cref="TrySend"/> and <see cref="TryReceive"/> never block. The writer joins the queued messages into one write.
/// </summary>
public sealed class TcpConnection : IConnection
{
    #region State

    /// <summary>
    /// The numbers handed out to connections (<see cref="Id"/>).
    /// </summary>
    static int s_nextId;

    /// <summary>
    /// The writer's buffer size: queued messages are joined into writes up to about half of it.
    /// </summary>
    const int SendBufferBytes = 64 * 1024;

    /// <summary>
    /// The bytes of a message's length prefix.
    /// </summary>
    const int HeaderBytes = 4;

    /// <summary>
    /// How long the reader waits before it looks again at a full inbound queue.
    /// </summary>
    static readonly TimeSpan ThrottlePoll = TimeSpan.FromMilliseconds(2);

    /// <summary>
    /// Time to finish one message after its first byte, even if a peer keeps sending small pieces.
    /// </summary>
    static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The connected socket.
    /// </summary>
    readonly Socket _socket;

    /// <summary>
    /// The bounds.
    /// </summary>
    readonly TcpOptions _options;

    /// <summary>
    /// The messages to write.
    /// </summary>
    readonly MessageQueue _outbound;

    /// <summary>
    /// The messages read.
    /// </summary>
    readonly MessageQueue _inbound = new(int.MaxValue);

    /// <summary>
    /// Ends the reader and the writer: cancelled when the link fails, or a closing connection's grace ends.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// The reason the link closed (null while it is open).
    /// </summary>
    string? _reason;

    /// <summary>
    /// Whether the other end closed the link on purpose (<see cref="IConnection.ClosedByPeer"/>); written before the reason.
    /// </summary>
    bool _closedByPeer;

    /// <summary>
    /// Message bytes written to the socket.
    /// </summary>
    long _bytesSent;

    /// <summary>
    /// Message bytes queued since the start.
    /// </summary>
    long _bytesAccepted;

    /// <summary>
    /// Message bytes read from the socket and taken from <see cref="_inbound"/>.
    /// </summary>
    long _bytesReceived;

    /// <summary>
    /// A connection over the connected <paramref name="socket"/>; call <see cref="Start"/> to begin moving bytes.
    /// </summary>
    TcpConnection(Socket socket, TcpOptions options)
    {
        socket.NoDelay = true;
        _socket = socket;
        _options = options;
        _outbound = new MessageQueue(options.MaxOutboundBytes);
        Id = Interlocked.Increment(ref s_nextId);
        Remote = socket.RemoteEndPoint?.ToString() ?? "unknown";
    }

    /// <summary>
    /// Wraps an accepted or connected <paramref name="socket"/> and starts moving its bytes.
    /// </summary>
    internal static TcpConnection Adopt(Socket socket, TcpOptions? options)
    {
        var connection = new TcpConnection(socket, options ?? new TcpOptions());
        connection.Start();
        return connection;
    }

    /// <summary>
    /// Connects to <paramref name="host"/> and <paramref name="port"/>; throws when it cannot.
    /// </summary>
    public static async Task<TcpConnection> ConnectAsync(string host, int port, TcpOptions? options = null, CancellationToken cancel = default)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(host, port, cancel).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return Adopt(socket, options);
    }

    /// <summary>
    /// Starts the reader and the writer.
    /// </summary>
    void Start()
    {
        _ = Task.Run(ReadLoop);
        _ = Task.Run(WriteLoop);
    }

    #endregion

    #region IConnection

    /// <summary>
    /// A number unique among the connections of this process.
    /// </summary>
    public int Id { get; }

    /// <summary>
    /// The peer's address and port.
    /// </summary>
    public string Remote { get; }

    /// <summary>
    /// Whether the link has not been closed or failed.
    /// </summary>
    public bool IsOpen => Volatile.Read(ref _reason) is null;

    /// <summary>
    /// Why the link closed (null while it is open).
    /// </summary>
    public string? CloseReason => Volatile.Read(ref _reason);

    /// <inheritdoc />
    public bool ClosedByPeer => Volatile.Read(ref _closedByPeer);

    /// <summary>
    /// The bytes queued for the socket.
    /// </summary>
    public int QueuedBytes => (int)Math.Max(0, Interlocked.Read(ref _bytesAccepted) - Interlocked.Read(ref _bytesSent));

    /// <summary>
    /// How long the queued bytes have waited without the socket taking any.
    /// </summary>
    public TimeSpan StalledFor => _outbound.StalledFor;

    /// <summary>
    /// Message bytes written to the socket.
    /// </summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>
    /// Message bytes taken by <see cref="TryReceive"/>.
    /// </summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>
    /// Queues a copy of <paramref name="message"/>; false when the link is closed, the message is over <see cref="IConnection.MaxMessageBytes"/> or
    /// the queue is full.
    /// </summary>
    public bool TrySend(ReadOnlySpan<byte> message) => IsOpen && message.Length <= IConnection.MaxMessageBytes && Accept(message);

    /// <summary>
    /// Queues a small unreliable message over TCP only when the outbound queue is light, so voice never adds latency to a congested stream.
    /// </summary>
    public bool TrySendUnreliable(ReadOnlySpan<byte> message) =>
        IsOpen && message.Length <= IConnection.MaxUnreliableBytes && QueuedBytes <= 64 * 1024 && Accept(message);

    /// <summary>
    /// Queues a copy of <paramref name="message"/> for the writer and counts its bytes; false when the queue is full or closed.
    /// </summary>
    bool Accept(ReadOnlySpan<byte> message)
    {
        if (!_outbound.TryWrite(message)) return false;

        Interlocked.Add(ref _bytesAccepted, message.Length);
        return true;
    }

    /// <summary>
    /// Takes the oldest message read.
    /// </summary>
    public bool TryReceive(out PooledMessage message)
    {
        if (!_inbound.TryRead(out message)) return false;

        Interlocked.Add(ref _bytesReceived, message.Length);
        return true;
    }

    /// <summary>
    /// Closes the link: no more messages are accepted, those queued are written (within <see cref="TcpOptions.CloseGrace"/>), then the socket is
    /// dropped. What was received can still be taken.
    /// </summary>
    public void Close(string reason)
    {
        if (Interlocked.CompareExchange(ref _reason, reason, null) is not null) return;

        _outbound.Complete();
        _stop.CancelAfter(_options.CloseGrace);
    }

    /// <summary>
    /// Closes the link and drops what was not received.
    /// </summary>
    public void Dispose()
    {
        Close("disposed");
        _inbound.Discard();
    }

    #endregion

    #region Reading

    /// <summary>
    /// Reads length-prefixed messages into <see cref="_inbound"/> until the link ends; a message over the limit or a socket error closes it.
    /// </summary>
    async Task ReadLoop()
    {
        var header = new byte[HeaderBytes];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await WaitForRoom().ConfigureAwait(false);
                int read = await Receive(header, _stop.Token).ConfigureAwait(false);
                deadline.CancelAfter(ReadTimeout);
                if (read < HeaderBytes) await ReadExactly(header.AsMemory(read), deadline.Token).ConfigureAwait(false);

                await ReadMessage(BinaryPrimitives.ReadInt32LittleEndian(header), deadline.Token).ConfigureAwait(false);
                deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (e is EndOfStreamException && IsOpen) Volatile.Write(ref _closedByPeer, true);   // the peer shut its end: a close it chose

            Close(Describe(e));
            _stop.Cancel();
        }
    }

    /// <summary>
    /// Gives ownership to the queue only on success. A partial read, cancellation or closed queue returns the rental here.
    /// </summary>
    async Task ReadMessage(int length, CancellationToken cancel)
    {
        if ((uint)length > IConnection.MaxMessageBytes) throw new InvalidDataException($"message of {length} bytes");

        var message = PooledMessage.Rent(length);
        try
        {
            await ReadExactly(message.Fill, cancel).ConfigureAwait(false);
            if (!_inbound.TryAdopt(message)) throw new InvalidDataException("receive queue full");

            message = default;
        }
        finally
        {
            message.Dispose();
        }
    }

    /// <summary>
    /// Fills <paramref name="buffer"/> from the socket; the peer closing first is an <see cref="EndOfStreamException"/>.
    /// </summary>
    async Task ReadExactly(Memory<byte> buffer, CancellationToken cancel)
    {
        while (buffer.Length > 0)
        {
            int n = await Receive(buffer, cancel).ConfigureAwait(false);
            buffer = buffer[n..];
        }
    }

    /// <summary>
    /// Receives the next bytes or signals that the peer closed its end.
    /// </summary>
    async ValueTask<int> Receive(Memory<byte> buffer, CancellationToken cancel)
    {
        int n = await _socket.ReceiveAsync(buffer, SocketFlags.None, cancel).ConfigureAwait(false);

        return n > 0 ? n : throw new EndOfStreamException("closed by the peer");
    }

    /// <summary>
    /// Waits until the received messages waiting to be taken are under <see cref="TcpOptions.MaxInboundBytes"/>: reading stops meanwhile, and the
    /// peer's sends back up through TCP.
    /// </summary>
    async Task WaitForRoom()
    {
        while (_inbound.Bytes > _options.MaxInboundBytes) await Task.Delay(ThrottlePoll, _stop.Token).ConfigureAwait(false);
    }

    #endregion

    #region Writing

    /// <summary>
    /// Writes the queued messages, joined, until the queue is completed and empty (a closing connection) or the socket fails; then drops the socket.
    /// </summary>
    async Task WriteLoop()
    {
        var buffer = ArrayPool<byte>.Shared.Rent(SendBufferBytes);
        try
        {
            while (await _outbound.WaitToReadAsync(_stop.Token).ConfigureAwait(false))
            {
                int used = await FillBuffer(buffer).ConfigureAwait(false);
                await Write(buffer, used).ConfigureAwait(false);
            }

            Close("closed");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Close(Describe(e));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            _outbound.Discard();
            _stop.Cancel();
            _socket.Dispose();
        }
    }

    /// <summary>
    /// Moves queued messages into <paramref name="buffer"/> (each with its length prefix) until it is about half full, and returns the bytes
    /// used. A message too large for the buffer is written on its own, straight from its own buffer.
    /// </summary>
    async Task<int> FillBuffer(byte[] buffer)
    {
        int used = 0;
        while (used < buffer.Length / 2 && _outbound.TryRead(out var message))
        {
            using (message)
            {
                int needed = HeaderBytes + message.Length;
                if (used + needed > buffer.Length)
                {
                    await Write(buffer, used).ConfigureAwait(false);
                    used = 0;
                }

                if (needed > buffer.Length) await WriteLarge(buffer, message).ConfigureAwait(false);
                else used += Append(buffer, used, message);

                Interlocked.Add(ref _bytesSent, message.Length);
            }
        }

        return used;
    }

    /// <summary>
    /// Copies <paramref name="message"/> and its length prefix into <paramref name="buffer"/> at <paramref name="at"/>; returns the bytes taken.
    /// </summary>
    static int Append(byte[] buffer, int at, PooledMessage message)
    {
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(at), message.Length);
        message.Span.CopyTo(buffer.AsSpan(at + HeaderBytes));
        return HeaderBytes + message.Length;
    }

    /// <summary>
    /// Writes <paramref name="message"/>, which does not fit the write buffer with its prefix, as the prefix and then the message.
    /// </summary>
    async Task WriteLarge(byte[] buffer, PooledMessage message)
    {
        BinaryPrimitives.WriteInt32LittleEndian(buffer, message.Length);
        await Write(buffer, HeaderBytes).ConfigureAwait(false);
        await Write(message.Memory).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the first <paramref name="count"/> bytes of <paramref name="buffer"/> to the socket.
    /// </summary>
    Task Write(byte[] buffer, int count) => count == 0 ? Task.CompletedTask : Write(buffer.AsMemory(0, count));

    /// <summary>
    /// Writes <paramref name="bytes"/> to the socket and notes the progress.
    /// </summary>
    async Task Write(ReadOnlyMemory<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            int n = await _socket.SendAsync(bytes, SocketFlags.None, _stop.Token).ConfigureAwait(false);
            bytes = bytes[n..];
        }

        _outbound.MarkProgress();
    }

    /// <summary>
    /// A close reason for <paramref name="e"/>.
    /// </summary>
    static string Describe(Exception e) => e is OperationCanceledException ? "closed" : e.Message;

    #endregion
}
