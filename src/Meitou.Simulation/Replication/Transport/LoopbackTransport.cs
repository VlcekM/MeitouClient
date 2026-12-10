namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// An in-process link (tests, and bots in the server's own process): the two ends of a <see cref="LoopbackConnection"/> hand each other's messages
/// over through bounded queues, with no thread and no socket.
/// </summary>
public sealed class LoopbackConnection : IConnection
{
    #region Link

    /// <summary>
    /// The numbers handed out to connections (<see cref="Id"/>).
    /// </summary>
    static int s_nextId;

    /// <summary>
    /// What both ends share: whether the link is up and why it closed.
    /// </summary>
    sealed class Link
    {
        /// <summary>
        /// The reason the link closed; null while it is up.
        /// </summary>
        public string? Reason;
    }

    /// <summary>
    /// The messages this end received (the other end's sends).
    /// </summary>
    readonly MessageQueue _inbound;

    /// <summary>
    /// The other end.
    /// </summary>
    LoopbackConnection _peer = null!;

    /// <summary>
    /// What both ends share.
    /// </summary>
    readonly Link _link;

    /// <summary>
    /// Message bytes this end took from its queue.
    /// </summary>
    long _bytesReceived;

    /// <summary>
    /// An end whose receive queue holds at most <paramref name="maxQueuedBytes"/>.
    /// </summary>
    LoopbackConnection(int maxQueuedBytes, Link link, string remote)
    {
        _inbound = new MessageQueue(maxQueuedBytes);
        _link = link;
        Remote = remote;
        Id = Interlocked.Increment(ref s_nextId);
    }

    /// <summary>
    /// A connected pair: what one sends the other receives. Each end's receive queue holds at most <paramref name="maxQueuedBytes"/>.
    /// </summary>
    public static (LoopbackConnection Server, LoopbackConnection Client) CreatePair(int maxQueuedBytes = 4 * 1024 * 1024)
    {
        var link = new Link();
        var server = new LoopbackConnection(maxQueuedBytes, link, "loopback client");
        var client = new LoopbackConnection(maxQueuedBytes, link, "loopback server");
        (server._peer, client._peer) = (client, server);
        return (server, client);
    }

    #endregion

    #region IConnection

    /// <summary>
    /// A number unique among the connections of this process.
    /// </summary>
    public int Id { get; }

    /// <summary>
    /// "loopback client" at the server's end, "loopback server" at the client's.
    /// </summary>
    public string Remote { get; }

    /// <summary>
    /// Whether neither end has closed the link.
    /// </summary>
    public bool IsOpen => Volatile.Read(ref _link.Reason) is null;

    /// <summary>
    /// Why the link closed (null while it is open).
    /// </summary>
    public string? CloseReason => Volatile.Read(ref _link.Reason);

    /// <summary>
    /// The bytes the other end has not yet taken.
    /// </summary>
    public int QueuedBytes => _peer._inbound.Bytes;

    /// <summary>
    /// How long the other end has left what was sent untaken.
    /// </summary>
    public TimeSpan StalledFor => _peer._inbound.StalledFor;

    /// <summary>
    /// Message bytes the other end has taken.
    /// </summary>
    public long BytesSent => Interlocked.Read(ref _peer._bytesReceived);

    /// <summary>
    /// Message bytes this end has taken.
    /// </summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>
    /// Queues a copy of <paramref name="message"/> for the other end; false when the link is closed or the other end's queue is full.
    /// </summary>
    public bool TrySend(ReadOnlySpan<byte> message) => IsOpen && message.Length <= IConnection.MaxMessageBytes && _peer._inbound.TryWrite(message);

    /// <summary>
    /// Takes the oldest message sent by the other end.
    /// </summary>
    public bool TryReceive(out PooledMessage message)
    {
        if (!_inbound.TryRead(out message)) return false;

        Interlocked.Add(ref _bytesReceived, message.Length);
        return true;
    }

    /// <summary>
    /// Closes both ends; what is queued can still be received.
    /// </summary>
    public void Close(string reason) => Interlocked.CompareExchange(ref _link.Reason, reason, null);

    /// <summary>
    /// Closes the link and drops what this end has not received.
    /// </summary>
    public void Dispose()
    {
        Close("disposed");
        _inbound.Discard();
    }

    #endregion
}

/// <summary>
/// The accepting end of the in-process transport: <see cref="Connect"/> makes a client and queues the server's end for <see cref="TryAccept"/>.
/// </summary>
public sealed class LoopbackListener : IListener
{
    /// <summary>
    /// The server ends not yet accepted.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<LoopbackConnection> _waiting = new();

    /// <summary>
    /// Whether the listener was disposed.
    /// </summary>
    volatile bool _closed;

    /// <summary>
    /// "loopback".
    /// </summary>
    public string Endpoint => "loopback";

    /// <summary>
    /// Connects a new client: its end of the link is returned, the server's waits for <see cref="TryAccept"/>.
    /// </summary>
    public LoopbackConnection Connect()
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        var (server, client) = LoopbackConnection.CreatePair();
        _waiting.Enqueue(server);
        return client;
    }

    /// <summary>
    /// Takes the server end of the next client that connected.
    /// </summary>
    public bool TryAccept(out IConnection connection)
    {
        bool taken = _waiting.TryDequeue(out var server);
        connection = server!;
        return taken;
    }

    /// <summary>
    /// Stops accepting and closes the connections not yet accepted.
    /// </summary>
    public void Dispose()
    {
        _closed = true;
        while (_waiting.TryDequeue(out var server)) server.Dispose();
    }
}
