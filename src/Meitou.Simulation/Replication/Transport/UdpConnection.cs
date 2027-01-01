using System.Text;
using LiteNetLib;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// A UDP link over LiteNetLib: one reliable-ordered channel, so each message arrives whole and in the order sent (a message larger than the path's
/// MTU is split and joined by the library). <see cref="TrySend"/> and <see cref="TryReceive"/> never block; the library's threads move the
/// datagrams. What was sent and not yet acknowledged is <see cref="QueuedBytes"/> (bounded by <see cref="UdpOptions.MaxOutboundBytes"/>), and how
/// long none was acknowledged is <see cref="StalledFor"/>.
/// </summary>
public sealed class UdpConnection : IConnection
{
    #region State

    /// <summary>
    /// The numbers handed out to connections (<see cref="Id"/>).
    /// </summary>
    static int s_nextId;

    /// <summary>
    /// The characters of a close reason sent to the peer (a disconnect packet carries less than one datagram).
    /// </summary>
    const int MaxReasonChars = 64;

    /// <summary>
    /// LiteNetLib returns the user data once per delivered message, including fragmented sends. Share immutable length boxes for small frames
    /// across all peers. A larger frame gets a single uncached box, so a keyframe never grows the cache.
    /// </summary>
    static readonly object[] DeliveryLengths = MakeDeliveryLengths();

    /// <summary>
    /// The library's peer.
    /// </summary>
    readonly NetPeer _peer;

    /// <summary>
    /// The bounds and timings.
    /// </summary>
    readonly UdpOptions _options;

    /// <summary>
    /// The bytes sent and not yet acknowledged.
    /// </summary>
    readonly ByteBudget _outbound;

    /// <summary>
    /// The datagrams waiting in the library's queue at the last read of <see cref="StalledFor"/>.
    /// </summary>
    int _datagramsWaiting;

    /// <summary>
    /// The messages received.
    /// </summary>
    readonly MessageQueue _inbound = new(int.MaxValue);

    /// <summary>
    /// The reason the link closed (null while it is open).
    /// </summary>
    string? _reason;

    /// <summary>
    /// Whether the other end closed the link on purpose (<see cref="IConnection.ClosedByPeer"/>); written before the reason.
    /// </summary>
    bool _closedByPeer;

    /// <summary>
    /// 1 once the peer was told to disconnect, or it is gone.
    /// </summary>
    int _disconnected;

    /// <summary>
    /// Message bytes the peer acknowledged.
    /// </summary>
    long _bytesSent;

    /// <summary>
    /// Message bytes taken by <see cref="TryReceive"/>.
    /// </summary>
    long _bytesReceived;

    /// <summary>
    /// Who is offered an unreliable message before it is queued (<see cref="UnreliableReceived"/>).
    /// </summary>
    UnreliableHandler? _unreliableReceived;

    /// <summary>
    /// The last round trip the library measured, in milliseconds.
    /// </summary>
    int _roundTripMs;

    /// <summary>
    /// A connection over <paramref name="peer"/>, which is up.
    /// </summary>
    internal UdpConnection(NetPeer peer, UdpOptions options)
    {
        _peer = peer;
        _options = options;
        _outbound = new ByteBudget(options.MaxOutboundBytes);
        Id = Interlocked.Increment(ref s_nextId);
        Remote = peer.ToString();
    }

    /// <summary>
    /// Connects to <paramref name="host"/> and <paramref name="port"/>; throws when it cannot (<see cref="TimeoutException"/> without an answer,
    /// <see cref="IOException"/> when refused, <see cref="System.Net.Sockets.SocketException"/> when the name is unknown).
    /// </summary>
    public static async Task<UdpConnection> ConnectAsync(string host, int port, UdpOptions? options = null, CancellationToken cancel = default)
    {
        var udp = new UdpHost(options ?? new UdpOptions(), accepting: false);
        try
        {
            return await udp.ConnectAsync(host, port, cancel).ConfigureAwait(false);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Pre-box lengths through 4 KiB once for the process.
    /// </summary>
    static object[] MakeDeliveryLengths()
    {
        var lengths = new object[4 * 1024 + 1];
        for (int i = 0; i < lengths.Length; i++) lengths[i] = i;

        return lengths;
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
    /// Why the link closed: the text the closing end gave, or "timed out" for a peer that went silent (null while it is open).
    /// </summary>
    public string? CloseReason => Volatile.Read(ref _reason);

    /// <inheritdoc />
    public bool ClosedByPeer => Volatile.Read(ref _closedByPeer);

    /// <summary>
    /// The bytes sent and not yet acknowledged.
    /// </summary>
    public int QueuedBytes => _outbound.Bytes;

    /// <summary>
    /// How long the unacknowledged bytes have waited without any being acknowledged. A message's bytes are released only once all of it is
    /// acknowledged, which takes a large one on a slow link longer than a stall may last, so datagrams leaving the library's queue (its window moves on
    /// as they are acknowledged) between two reads count too.
    /// </summary>
    public TimeSpan StalledFor
    {
        get
        {
            int waiting = _peer.GetPacketsCountInReliableQueue(0, true);
            if (waiting < Interlocked.Exchange(ref _datagramsWaiting, waiting)) _outbound.MarkProgress();

            return _outbound.StalledFor;
        }
    }

    /// <summary>
    /// Message bytes the peer acknowledged.
    /// </summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>
    /// Age of the last received UDP packet including transport control traffic.
    /// </summary>
    internal double PacketAgeMs => _peer.TimeSinceLastPacket;

    /// <summary>
    /// Finds peer statistics even when the link is wrapped for latency simulation.
    /// </summary>
    internal static UdpConnection? Of(IConnection connection) => connection switch
    {
        UdpConnection udp => udp,
        DelayedConnection delayed => Of(delayed.Inner),
        _ => null,
    };

    /// <summary>
    /// Cumulative outbound packet loss reported by LiteNetLib for this peer.
    /// </summary>
    internal long PacketLoss => _peer.Statistics.PacketLoss;

    /// <summary>
    /// Message bytes taken by <see cref="TryReceive"/>.
    /// </summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>
    /// The last round trip to the peer in milliseconds (0 before the first ping).
    /// </summary>
    public int RoundTripMs => Volatile.Read(ref _roundTripMs);

    /// <summary>
    /// Hands a copy of <paramref name="message"/> to the library's reliable-ordered channel; false when the link is closed, the message is over
    /// <see cref="IConnection.MaxMessageBytes"/> or the unacknowledged bytes are at their bound.
    /// </summary>
    public bool TrySend(ReadOnlySpan<byte> message)
    {
        if (!IsOpen || message.Length > IConnection.MaxMessageBytes) return false;
        if (_peer.ConnectionState != ConnectionState.Connected) return false;
        if (!_outbound.TryAdd(message.Length)) return false;

        object length = message.Length < DeliveryLengths.Length ? DeliveryLengths[message.Length] : message.Length;
        _peer.SendWithDeliveryEvent(message, 0, DeliveryMethod.ReliableOrdered, length);
        return true;
    }

    /// <summary>
    /// Sends <paramref name="message"/> as a single unreliable datagram on channel 0 without consuming the reliable acknowledgement budget or
    /// stalling the ordered replication stream.
    /// </summary>
    public bool TrySendUnreliable(ReadOnlySpan<byte> message)
    {
        if (!IsOpen || message.Length > IConnection.MaxUnreliableBytes) return false;
        if (_peer.ConnectionState != ConnectionState.Connected) return false;

        _peer.Send(message, 0, DeliveryMethod.Unreliable);
        return true;
    }

    /// <inheritdoc />
    public UnreliableHandler? UnreliableReceived
    {
        get => Volatile.Read(ref _unreliableReceived);
        set => Volatile.Write(ref _unreliableReceived, value);
    }

    /// <summary>
    /// Takes the oldest message received.
    /// </summary>
    public bool TryReceive(out PooledMessage message)
    {
        if (!_inbound.TryRead(out message)) return false;

        Interlocked.Add(ref _bytesReceived, message.Length);
        return true;
    }

    /// <summary>
    /// Closes the link: no more messages are accepted, those sent are given <see cref="UdpOptions.CloseGrace"/> to be acknowledged, then the peer is
    /// told <paramref name="reason"/> and disconnected. What was received can still be taken.
    /// </summary>
    public void Close(string reason)
    {
        if (Interlocked.CompareExchange(ref _reason, reason, null) is not null) return;

        if (_outbound.Bytes == 0) Disconnect();
        else _ = Task.Delay(_options.CloseGrace).ContinueWith(_ => Disconnect(), TaskScheduler.Default);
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

    #region Library events

    /// <summary>
    /// A message arrived on channel 0: reliable-ordered messages are queued for <see cref="TryReceive"/> (over-limit or backed-up closes the link);
    /// unreliable voice datagrams are dropped silently if oversized or when the receive queue is over half full.
    /// </summary>
    internal void OnMessage(NetPacketReader reader, byte channel, DeliveryMethod method)
    {
        if (channel != 0) return;

        var bytes = reader.GetRemainingBytesSpan();
        if (method == DeliveryMethod.Unreliable)
        {
            OnUnreliable(bytes);
            return;
        }

        if (method != DeliveryMethod.ReliableOrdered) return;

        if (bytes.Length > IConnection.MaxMessageBytes) Close($"message of {bytes.Length} bytes");
        else if (_inbound.Bytes > _options.MaxInboundBytes || !_inbound.TryWrite(bytes)) Close("receive queue full");
    }

    /// <summary>
    /// An unreliable message: taken by <see cref="UnreliableReceived"/> at once, else queued while there is room.
    /// </summary>
    void OnUnreliable(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > IConnection.MaxUnreliableBytes) return;

        if (UnreliableReceived?.Invoke(bytes) == true)
        {
            Interlocked.Add(ref _bytesReceived, bytes.Length);
            return;
        }

        if (_inbound.Bytes <= _options.MaxInboundBytes / 2) _inbound.TryWrite(bytes);
    }

    /// <summary>
    /// The peer acknowledged a message of <paramref name="length"/> bytes; a closing link with nothing more to be acknowledged disconnects.
    /// </summary>
    internal void OnDelivered(int length)
    {
        _outbound.Release(length);
        Interlocked.Add(ref _bytesSent, length);

        if (!IsOpen && _outbound.Bytes == 0) _ = Task.Run(Disconnect);
    }

    /// <summary>
    /// The library measured a round trip of <paramref name="milliseconds"/>.
    /// </summary>
    internal void OnRoundTrip(int milliseconds) => Volatile.Write(ref _roundTripMs, milliseconds);

    /// <summary>
    /// The peer is gone (it closed, timed out, or the manager stopped) for <paramref name="reason"/>: the link is closed, and what was received can
    /// still be taken. <paramref name="byPeer"/>: the peer disconnected on purpose.
    /// </summary>
    internal void OnPeerGone(string reason, bool byPeer)
    {
        if (byPeer && IsOpen) Volatile.Write(ref _closedByPeer, true);

        Volatile.Write(ref _disconnected, 1);
        Interlocked.CompareExchange(ref _reason, reason, null);
        _inbound.Complete();
    }

    #endregion

    #region Closing

    /// <summary>
    /// Tells the peer to disconnect, with the close reason, once.
    /// </summary>
    void Disconnect()
    {
        if (Interlocked.Exchange(ref _disconnected, 1) == 1) return;

        _peer.Disconnect(Encoding.UTF8.GetBytes(Truncate(CloseReason ?? "closed")));
    }

    /// <summary>
    /// <paramref name="reason"/> cut to <see cref="MaxReasonChars"/>.
    /// </summary>
    static string Truncate(string reason) => reason.Length <= MaxReasonChars ? reason : reason[..MaxReasonChars];

    #endregion
}
