namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// What a UDP link (<see cref="UdpConnection"/>, <see cref="UdpServerListener"/>) bounds and how it keeps itself alive (docs/replication.md "UDP transport").
/// </summary>
public sealed record UdpOptions
{
    /// <summary>
    /// The bytes a connection holds for its peer, sent and not yet acknowledged, before <see cref="IConnection.TrySend"/> refuses (a peer that
    /// acknowledges slower than the sender writes).
    /// </summary>
    public int MaxOutboundBytes { get; init; } = IConnection.DefaultOutboundBytes;

    /// <summary>
    /// The bytes of received messages waiting to be taken before the connection closes (UDP has no flow control to slow the peer with).
    /// </summary>
    public int MaxInboundBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>
    /// How long a closing connection may take to get what it still holds acknowledged before it disconnects anyway.
    /// </summary>
    public TimeSpan CloseGrace { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a peer may be silent (not even the library's pings) before the link counts as dropped.
    /// </summary>
    public TimeSpan DisconnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The seconds between the library's keep-alive pings, which also measure the round trip.
    /// </summary>
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a client tries to connect before it gives up.
    /// </summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The period of the library's send and resend loop: a queued message leaves within it.
    /// </summary>
    public TimeSpan UpdateInterval { get; init; } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// How many round trips (the connection's average) a sent datagram waits for its acknowledgement, after a fixed 25 ms, before it is sent again: a
    /// lost datagram holds back every message after it until then. The library's own 2.1 resends late, which a lossy link feels as long stalls.
    /// </summary>
    public float ResendRttMultiplier { get; init; } = 1.0f;

    /// <summary>
    /// The connections a listener accepts at once; 0 or less: no limit. A request over it is refused.
    /// </summary>
    public int MaxConnections { get; init; } = Hub.HubSettings.ConnectionLimit;

    /// <summary>
    /// Whether a link probes its path's MTU (up to 1432 bytes a datagram) after it starts at 1024; off keeps 1024.
    /// </summary>
    public bool MtuDiscovery { get; init; } = true;
}
