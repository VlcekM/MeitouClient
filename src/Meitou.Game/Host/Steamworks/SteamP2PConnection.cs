using System.Buffers;
using System.Diagnostics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// A link over one <c>ISteamNetworkingSockets</c> connection (peer to peer through Steam Datagram Relay, <see cref="SteamNetwork"/>): reliable, ordered
/// whole messages like <see cref="TcpConnection"/>, cut into chunks for Steam's smaller messages (<see cref="SteamMessageFraming"/>). Sending never blocks:
/// the library queues the chunks. The Steam thread delivers what arrives.
/// </summary>
sealed unsafe class SteamP2PConnection : IConnection
{
    #region State

    /// <summary>
    /// The bytes sent and not yet acknowledged that <see cref="TrySend"/> allows before it refuses (as <see cref="TcpOptions.MaxOutboundBytes"/>).
    /// </summary>
    const int MaxOutboundBytes = IConnection.DefaultOutboundBytes;

    /// <summary>
    /// The received bytes that wait to be taken before the connection is closed as too slow a reader.
    /// </summary>
    const int MaxInboundBytes = 64 * 1024 * 1024;

    /// <summary>
    /// The numbers handed out to connections (<see cref="Id"/>).
    /// </summary>
    static int s_nextId;

    /// <summary>
    /// The connection is made and no peer answered yet.
    /// </summary>
    const int Connecting = 0;

    /// <summary>
    /// The peer answered.
    /// </summary>
    const int Connected = 1;

    /// <summary>
    /// The connection ended.
    /// </summary>
    const int Closed = 2;

    /// <summary>
    /// The sockets the connection is on.
    /// </summary>
    readonly SteamSockets _sockets;

    /// <summary>
    /// The network that owns the connection's registration.
    /// </summary>
    readonly SteamNetwork _network;

    /// <summary>
    /// The received messages, whole.
    /// </summary>
    readonly MessageQueue _inbound = new(int.MaxValue);

    /// <summary>
    /// Puts the received chunks together.
    /// </summary>
    readonly SteamMessageAssembler _assembler = new();

    /// <summary>
    /// Held while one message's chunks are sent, so two threads' chunks never interleave.
    /// </summary>
    readonly Lock _sendGate = new();

    /// <summary>
    /// <see cref="Connecting"/>, <see cref="Connected"/> or <see cref="Closed"/>.
    /// </summary>
    int _state;

    /// <summary>
    /// The reason the link closed (null while it is open).
    /// </summary>
    string? _reason;

    /// <summary>
    /// Whether the other end closed the link on purpose (<see cref="IConnection.ClosedByPeer"/>); written before the reason.
    /// </summary>
    bool _closedByPeer;

    /// <summary>
    /// Bytes sent and waiting (taken from the library's status, plus what was sent since).
    /// </summary>
    int _queued;

    /// <summary>
    /// The stopwatch timestamp at which <see cref="_queued"/> last fell or was zero.
    /// </summary>
    long _progress = Stopwatch.GetTimestamp();

    /// <summary>
    /// Message bytes handed to the library.
    /// </summary>
    long _bytesSent;

    /// <summary>
    /// Message bytes received.
    /// </summary>
    long _bytesReceived;

    /// <summary>
    /// Who is offered an unreliable message before it is queued (<see cref="UnreliableReceived"/>).
    /// </summary>
    UnreliableHandler? _unreliableReceived;

    /// <summary>
    /// A connection on <paramref name="handle"/> to <paramref name="remote"/>; <see cref="SteamNetwork"/> makes them.
    /// </summary>
    internal SteamP2PConnection(SteamSockets sockets, SteamNetwork network, uint handle, string remote, ulong steamId, bool connected)
    {
        (_sockets, _network, Handle, Remote) = (sockets, network, handle, remote);
        PeerIdentity = steamId != 0 ? Meitou.Simulation.Replication.Protocol.JoinProof.SteamIdentity(steamId) : null;
        _state = connected ? Connected : Connecting;
        Id = Interlocked.Increment(ref s_nextId);
    }

    /// <summary>
    /// The library's handle of the connection.
    /// </summary>
    internal uint Handle { get; }

    /// <inheritdoc />
    public int Id { get; }

    /// <inheritdoc />
    public string Remote { get; }

    /// <summary>
    /// The Steam user at the other end, as Steam's networking authenticated it (null when Steam named none).
    /// </summary>
    public string? PeerIdentity { get; }

    /// <inheritdoc />
    public bool IsOpen => Volatile.Read(ref _state) != Closed;

    /// <summary>
    /// Whether the peer has answered and the link is open.
    /// </summary>
    public bool IsConnected => Volatile.Read(ref _state) == Connected;

    /// <inheritdoc />
    public string? CloseReason => _reason;

    /// <inheritdoc />
    public bool ClosedByPeer => Volatile.Read(ref _closedByPeer);

    /// <inheritdoc />
    public int QueuedBytes => Volatile.Read(ref _queued);

    /// <inheritdoc />
    public TimeSpan StalledFor => QueuedBytes == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));

    /// <summary>
    /// Message bytes the peer took: those sent less those still waiting.
    /// </summary>
    public long BytesSent => Math.Max(0, Interlocked.Read(ref _bytesSent) - QueuedBytes);

    /// <inheritdoc />
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>
    /// Waits until the peer answers; false when the link closes first or <paramref name="timeout"/> passes.
    /// </summary>
    public bool WaitConnected(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (_state == Connecting && watch.Elapsed < timeout) Thread.Sleep(5);

        return IsConnected;
    }

    #endregion

    #region Sending

    /// <inheritdoc />
    public bool TrySend(ReadOnlySpan<byte> message)
    {
        if (!IsOpen || message.Length > IConnection.MaxMessageBytes) return false;

        int queued = QueuedBytes;
        if (queued > 0 && (long)queued + message.Length > MaxOutboundBytes) return false;

        lock (_sendGate)
        {
            if (!SendChunks(message)) return false;
        }

        Interlocked.Add(ref _queued, message.Length);
        Interlocked.Add(ref _bytesSent, message.Length);
        return true;
    }

    /// <inheritdoc />
    public UnreliableHandler? UnreliableReceived
    {
        get => Volatile.Read(ref _unreliableReceived);
        set => Volatile.Write(ref _unreliableReceived, value);
    }

    /// <summary>
    /// Sends a single unreliable datagram prefixed with <see cref="SteamMessageFraming.Unreliable"/> without blocking or consuming the reliable chunk stream.
    /// </summary>
    public bool TrySendUnreliable(ReadOnlySpan<byte> message)
    {
        if (!IsOpen || message.Length > IConnection.MaxUnreliableBytes) return false;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(message.Length + 1);
        try
        {
            buffer[0] = SteamMessageFraming.Unreliable;
            message.CopyTo(buffer.AsSpan(1));
            fixed (byte* data = buffer) return _sockets.SendUnreliable(Handle, data, message.Length + 1) == SteamSockets.ResultOk;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Queues the chunks of <paramref name="message"/>. False when the first is refused (nothing sent); a refusal after that closes the link, since the
    /// peer would otherwise read half a message.
    /// </summary>
    bool SendChunks(ReadOnlySpan<byte> message)
    {
        int count = SteamMessageFraming.ChunkCount(message.Length);
        for (int index = 0; index < count; index++)
        {
            var (offset, size, lead) = SteamMessageFraming.Chunk(message.Length, index);
            if (SendChunk(lead, message.Slice(offset, size))) continue;
            if (index > 0) Close("a send failed in the middle of a message");

            return false;
        }

        return true;
    }

    /// <summary>
    /// Queues one chunk: the lead byte and <paramref name="body"/>.
    /// </summary>
    bool SendChunk(byte lead, ReadOnlySpan<byte> body)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(body.Length + 1);
        try
        {
            buffer[0] = lead;
            body.CopyTo(buffer.AsSpan(1));
            fixed (byte* data = buffer) return _sockets.Send(Handle, data, body.Length + 1) == SteamSockets.ResultOk;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    #endregion

    #region Receiving

    /// <inheritdoc />
    public bool TryReceive(out PooledMessage message) => _inbound.TryRead(out message);

    /// <summary>
    /// A chunk arrived (the Steam thread): the message it completes is queued. A malformed chunk or a reader that falls too far behind closes the link.
    /// </summary>
    internal void Deliver(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length > 0 && chunk[0] == SteamMessageFraming.Unreliable)
        {
            var body = chunk[1..];
            if (body.Length > IConnection.MaxUnreliableBytes) return;

            bool taken = UnreliableReceived?.Invoke(body) == true;
            if (!taken && _inbound.Bytes > MaxInboundBytes / 2) return;

            Interlocked.Add(ref _bytesReceived, body.Length);
            if (!taken) _inbound.TryWrite(body);
            return;
        }

        try
        {
            if (!_assembler.TryAdd(chunk, out var message)) return;

            Interlocked.Add(ref _bytesReceived, message.Length);
            if (_inbound.Bytes > MaxInboundBytes)
            {
                message.Dispose();
                Close("the reader is too slow");
            }
            else if (!_inbound.TryAdopt(message))
            {
                message.Dispose();
            }
        }
        catch (InvalidDataException e)
        {
            Close(e.Message);
        }
    }

    /// <summary>
    /// The peer answered.
    /// </summary>
    internal void MarkConnected() => Interlocked.CompareExchange(ref _state, Connected, Connecting);

    /// <summary>
    /// Reads the library's figures for the bytes still to send: queued, not yet sent or sent and not acknowledged.
    /// </summary>
    internal void RefreshStatus()
    {
        if (!IsOpen) return;

        byte* status = stackalloc byte[SteamSockets.StatusBytes];
        new Span<byte>(status, SteamSockets.StatusBytes).Clear();
        if (!_sockets.GetStatus(Handle, status)) return;

        // SteamNetConnectionRealTimeStatus_t: m_cbPendingUnreliable, m_cbPendingReliable and m_cbSentUnackedReliable at offsets 36, 40 and 44.
        int pending = *(int*)(status + 36) + *(int*)(status + 40) + *(int*)(status + 44);
        if (pending < Volatile.Read(ref _queued) || pending == 0) Volatile.Write(ref _progress, Stopwatch.GetTimestamp());

        Volatile.Write(ref _queued, pending);
    }

    #endregion

    #region Closing

    /// <inheritdoc />
    public void Close(string reason)
    {
        if (Interlocked.Exchange(ref _state, Closed) == Closed) return;

        _reason = reason;
        _network.Forget(this);
        _sockets.CloseConnection(Handle, linger: true);
        _inbound.Complete();
    }

    /// <summary>
    /// Closes the link for <paramref name="reason"/>; <paramref name="byPeer"/>: the peer closed it on purpose (<see cref="ClosedByPeer"/>).
    /// </summary>
    internal void Close(string reason, bool byPeer)
    {
        if (byPeer && IsOpen) Volatile.Write(ref _closedByPeer, true);

        Close(reason);
    }

    /// <summary>
    /// Closes the link.
    /// </summary>
    public void Dispose() => Close("disposed");

    #endregion
}
