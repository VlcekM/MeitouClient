namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Takes an unreliable message on the transport's own thread; false leaves it to the receive queue.
/// </summary>
public delegate bool UnreliableHandler(ReadOnlySpan<byte> message);

/// <summary>
/// One end of a reliable, ordered, message-oriented link between a server and a client (docs/replication.md "Transport and fan-out"). A message
/// is a byte sequence of at most <see cref="MaxMessageBytes"/>, delivered whole and in the order sent; sending never blocks.
/// </summary>
public interface IConnection : IDisposable
{
    /// <summary>
    /// The largest message either end sends or accepts (a longer one closes the link).
    /// </summary>
    public const int MaxMessageBytes = 8 * 1024 * 1024;

    /// <summary>
    /// The bytes of messages a transport holds for a peer that takes them slower than they are sent before <see cref="TrySend"/> refuses, by default:
    /// 1 MiB beside a message of the largest size. One bound for both would refuse the small messages after a large one until it is through; the hub
    /// answers a refused frame with the whole view again, the largest message there is, so a client with a large view would be sent nothing else.
    /// </summary>
    public const int DefaultOutboundBytes = MaxMessageBytes + 1024 * 1024;

    /// <summary>
    /// The largest unreliable datagram message (voice frames), kept under a typical path MTU so it never fragments.
    /// </summary>
    public const int MaxUnreliableBytes = 1200;

    /// <summary>
    /// A number unique among the connections of this process.
    /// </summary>
    int Id { get; }

    /// <summary>
    /// Where the other end is (an address, or "loopback").
    /// </summary>
    string Remote { get; }

    /// <summary>
    /// Whether the link is up: false once either end closed it or it failed (messages the other end sent before may still be received).
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// Why the link closed (null while it is open).
    /// </summary>
    string? CloseReason { get; }

    /// <summary>
    /// Whether the other end closed the link on purpose (it said so: a goodbye, its server stopping, a cull), as against a link that was lost (a
    /// timeout, a network error) or closed at this end; false while it is open. A client connects again only after a loss.
    /// </summary>
    bool ClosedByPeer => false;

    /// <summary>
    /// Who the transport says the other end is, when it vouches for it (a Steam user, <c>steam_&lt;id&gt;</c>: Steam authenticated it); null for a
    /// transport that does not (UDP, TCP), whose players are who holds their key (docs/replication.md "Identity").
    /// </summary>
    string? PeerIdentity => null;

    /// <summary>
    /// The bytes of messages sent and not yet taken by the other end (written to its socket, or read by its reader).
    /// </summary>
    int QueuedBytes { get; }

    /// <summary>
    /// How long the sent messages have waited without any being taken (zero when none wait): a stalled peer.
    /// </summary>
    TimeSpan StalledFor { get; }

    /// <summary>
    /// Message bytes taken by the other end so far (the framing's length prefixes not counted).
    /// </summary>
    long BytesSent { get; }

    /// <summary>
    /// Message bytes received so far.
    /// </summary>
    long BytesReceived { get; }

    /// <summary>
    /// Queues a copy of <paramref name="message"/>; false (nothing queued) when the link is closed or its queue is full: a sender that must not
    /// lose a message in a sequence treats it as having to resend a keyframe.
    /// </summary>
    bool TrySend(ReadOnlySpan<byte> message);

    /// <summary>
    /// Sends <paramref name="message"/> best-effort without head-of-line blocking or reliable retransmission where the transport supports it
    /// (UDP, Steam P2P); falls back to <see cref="TrySend"/> on stream transports. Messages over <see cref="MaxUnreliableBytes"/> are refused.
    /// </summary>
    bool TrySendUnreliable(ReadOnlySpan<byte> message) => message.Length <= MaxUnreliableBytes && TrySend(message);

    /// <summary>
    /// Offered each unreliable message as it arrives, before the receive queue, on the transport's own thread: what must not wait for the reader's
    /// next pass (a voice frame to relay). A transport without unreliable messages never calls it, and they all come out of <see cref="TryReceive"/>.
    /// </summary>
    UnreliableHandler? UnreliableReceived
    {
        get => null;
        set { }
    }

    /// <summary>
    /// Takes the oldest received message; false when none is waiting. The caller disposes it. Messages received before the link closed can still be
    /// taken.
    /// </summary>
    bool TryReceive(out PooledMessage message);

    /// <summary>
    /// Closes the link (a reason for the log).
    /// </summary>
    void Close(string reason);
}

/// <summary>
/// The accepting end of a transport: connections made to it come out of <see cref="TryAccept"/>.
/// </summary>
public interface IListener : IDisposable
{
    /// <summary>
    /// The most accepted connections waiting for a hub pump, including peers that have already disconnected.
    /// </summary>
    internal const int MaxPending = 128;

    /// <summary>
    /// Where clients connect (a port, or "loopback").
    /// </summary>
    string Endpoint { get; }

    /// <summary>
    /// Takes the next connection that was made; false when none waits.
    /// </summary>
    bool TryAccept(out IConnection connection);
}
