using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LiteNetLib;
using Meitou.Online;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// One LiteNetLib manager with its sockets and threads: a listener's (many peers) or a client's (one). It turns the library's events into the
/// <see cref="UdpConnection"/> of each peer. Events arrive on the library's own threads (<c>UnsyncedEvents</c>), so each handler only touches
/// thread-safe state.
/// </summary>
sealed class UdpHost : IDisposable
{
    #region State

    /// <summary>
    /// The key a connection request must carry: a client of another program or kind of link is refused.
    /// </summary>
    const string ConnectionKey = "Meitou.Replication";

    /// <summary>
    /// LiteNetLib 2.1.5 keeps 1,000 packets by default, just two per peer at 500 players. Keep room for two four-datagram frames per player on a
    /// listener. The pool grows on demand and only keeps packet buffers up to NetConstants.MaxPacketSize (1,432 bytes) until shutdown.
    /// </summary>
    const int ListenerPacketLimit = 8 * Hub.HubSettings.MostDedicatedPlayers;

    /// <summary>
    /// How long a client's manager runs on after its link ended, so the disconnect packet is sent again if it was lost.
    /// </summary>
    static readonly TimeSpan ShutdownLinger = TimeSpan.FromMilliseconds(700);

    /// <summary>
    /// The bounds and timings.
    /// </summary>
    readonly UdpOptions _options;

    /// <summary>
    /// The library's manager.
    /// </summary>
    readonly NetManager _manager;

    /// <summary>
    /// Whether this host takes connection requests (a listener's) or makes one connection (a client's).
    /// </summary>
    readonly bool _accepting;

    /// <summary>
    /// The accepted connections not yet taken.
    /// </summary>
    readonly ConcurrentQueue<UdpConnection> _waiting = new();

    /// <summary>
    /// The connections that are up, by id.
    /// </summary>
    readonly ConcurrentDictionary<int, UdpConnection> _live = new();

    /// <summary>
    /// Completed with the connection when a client's attempt succeeds, or with the failure.
    /// </summary>
    readonly TaskCompletionSource<UdpConnection> _connecting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 1 once <see cref="Dispose"/> ran.
    /// </summary>
    int _disposed;

    /// <summary>
    /// A host for a listener (<paramref name="accepting"/>) or a client.
    /// </summary>
    public UdpHost(UdpOptions options, bool accepting)
    {
        _options = options;
        _accepting = accepting;
        _manager = new NetManager(CreateListener()) { UnconnectedMessagesEnabled = accepting };
        if (accepting) _manager.PacketPoolSize = Math.Max(_manager.PacketPoolSize, ListenerPacketLimit);

        Configure(_manager, options);
    }

    /// <summary>
    /// The port the sockets are bound to.
    /// </summary>
    public int Port => _manager.LocalPort;

    /// <summary>
    /// Sets the manager's timings and bounds from <paramref name="options"/>.
    /// </summary>
    static void Configure(NetManager manager, UdpOptions options)
    {
        manager.EnableStatistics = true;
        manager.UnsyncedEvents = true;
        manager.UnsyncedReceiveEvent = true;
        manager.UnsyncedDeliveryEvent = true;
        manager.AutoRecycle = true;
        manager.UpdateTime = (int)options.UpdateInterval.TotalMilliseconds;
        manager.PingInterval = (int)options.PingInterval.TotalMilliseconds;
        manager.DisconnectTimeout = (int)options.DisconnectTimeout.TotalMilliseconds;
        manager.MtuDiscovery = options.MtuDiscovery;
        manager.ReconnectDelay = 500;
        manager.MaxConnectAttempts = Math.Max(1, (int)(options.ConnectTimeout.TotalMilliseconds / manager.ReconnectDelay));
        manager.MaxFragmentsCount = (ushort)(IConnection.MaxMessageBytes / (NetConstants.InitialMtu - NetConstants.FragmentedHeaderTotalSize) + 1);
    }

    /// <summary>
    /// The listener the manager reports its events to.
    /// </summary>
    EventBasedNetListener CreateListener()
    {
        var listener = new EventBasedNetListener();
        listener.ConnectionRequestEvent += OnConnectionRequest;
        listener.PeerConnectedEvent += OnPeerConnected;
        listener.PeerDisconnectedEvent += OnPeerDisconnected;
        listener.NetworkReceiveEvent += OnNetworkReceive;
        listener.DeliveryEvent += OnMessageDelivered;
        listener.NetworkLatencyUpdateEvent += OnLatencyUpdate;
        listener.NetworkReceiveUnconnectedEvent += OnUnconnectedMessage;
        return listener;
    }

    #endregion

    #region Listening

    /// <summary>
    /// Binds the sockets to <paramref name="port"/> (0: any free port) on <paramref name="bind"/> (a specific address,
    /// <see cref="Transports.SpecificBind"/>; null: every address) and starts the library's threads. A bound host is IPv4 only: the library
    /// always opens an IPv4 socket and says nothing when an IPv6 bind fails, so an IPv6 address is refused.
    /// </summary>
    public void Listen(int port, IPAddress? bind)
    {
        if (bind is { AddressFamily: AddressFamily.InterNetworkV6 }) throw new ArgumentException($"a UDP listener binds an IPv4 address, not {bind}");
        if (Start(port, bind)) return;

        throw new IOException(bind is null ? $"cannot open UDP port {port}" : $"cannot open UDP port {port} on {bind}");
    }

    /// <summary>
    /// Starts the manager on <paramref name="port"/> at <paramref name="bind"/> (null: every address, IPv6 too); false when the port cannot be bound.
    /// </summary>
    bool Start(int port, IPAddress? bind)
    {
        if (bind is null) return _manager.Start(port);

        _manager.IPv6Enabled = false;
        return _manager.Start(bind, IPAddress.IPv6Any, port);
    }

    /// <summary>
    /// Takes the next accepted connection.
    /// </summary>
    public bool TryAccept(out IConnection connection)
    {
        bool taken = _waiting.TryDequeue(out var accepted);
        connection = accepted!;
        return taken;
    }

    /// <summary>
    /// Takes the request when it carries the key and there is room, else refuses it.
    /// </summary>
    void OnConnectionRequest(ConnectionRequest request)
    {
        bool full = _options.MaxConnections > 0 && _manager.ConnectedPeersCount >= _options.MaxConnections;
        if (!_accepting || full || _waiting.Count >= IListener.MaxPending)
        {
            request.Reject();
            return;
        }

        request.AcceptIfKey(ConnectionKey);
    }

    #endregion

    #region Server query

    /// <summary>
    /// How many questions are answered.
    /// </summary>
    readonly QueryBudget _queryBudget = new();

    /// <summary>
    /// What a listener says of its server to anyone who asks without connecting (<see cref="ServerQuery"/>, docs/replication.md "Server list");
    /// null, or a null answer: questions are not answered. Called on the library's threads.
    /// </summary>
    public Func<ServerInfo?>? Query { get; set; }

    /// <summary>
    /// A datagram from no peer: a server question is answered with what <see cref="Query"/> says, to the address it came from. The answer is never
    /// longer than the question (<see cref="ServerQuery.PayloadBytes"/>).
    /// </summary>
    void OnUnconnectedMessage(IPEndPoint remote, NetPacketReader reader, UnconnectedMessageType type)
    {
        if (type != UnconnectedMessageType.BasicMessage || Query is not { } query) return;
        if (!ServerQuery.TryReadRequest(reader.GetRemainingBytesSpan(), out ulong nonce) || !_queryBudget.Take(remote.Address)) return;

        if (query() is { } info) _manager.SendUnconnectedMessage(ServerQuery.Reply(nonce, info), remote);
    }

    #endregion

    #region Connecting

    /// <summary>
    /// Connects to <paramref name="host"/> and <paramref name="port"/> and returns the connection once the server accepted; throws when it did not
    /// within the options' time, refused, or could not be reached.
    /// </summary>
    public async Task<UdpConnection> ConnectAsync(string host, int port, CancellationToken cancel)
    {
        var address = await Resolve(host, cancel).ConfigureAwait(false);
        Listen(0, ClientBind(address));
        _manager.Connect(new IPEndPoint(address, port), ConnectionKey);

        return await _connecting.Task.WaitAsync(_options.ConnectTimeout + TimeSpan.FromSeconds(1), cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Where a client's sockets bind to reach <paramref name="server"/>: the loopback address of its family for a server on this machine, so the
    /// client opens nothing to the network (and Windows Firewall does not ask about it); null (every address) for any other server.
    /// </summary>
    static IPAddress? ClientBind(IPAddress server)
    {
        if (!IPAddress.IsLoopback(server)) return null;

        return server.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
    }

    /// <summary>
    /// The address of <paramref name="host"/>: a literal as it is, a name as its first IPv4 address (else its first address).
    /// </summary>
    static async Task<IPAddress> Resolve(string host, CancellationToken cancel)
    {
        if (IPAddress.TryParse(host, out var literal)) return literal.IsIPv4MappedToIPv6 ? literal.MapToIPv4() : literal;

        var addresses = await Dns.GetHostAddressesAsync(host, cancel).ConfigureAwait(false);
        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);
    }

    #endregion

    #region Events

    /// <summary>
    /// A peer is up: its connection goes to the client that is connecting, or to the accept queue.
    /// </summary>
    void OnPeerConnected(NetPeer peer)
    {
        var connection = new UdpConnection(peer, _options);
        peer.Tag = connection;
        peer.ResendRttMultiplier = _options.ResendRttMultiplier;
        _live[connection.Id] = connection;

        if (_accepting) _waiting.Enqueue(connection);
        else _connecting.TrySetResult(connection);
    }

    /// <summary>
    /// A peer is gone (closed, timed out, refused): its connection ends, or the client's attempt fails.
    /// </summary>
    void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
    {
        string reason = Describe(info);
        if (peer.Tag is UdpConnection connection)
        {
            _live.TryRemove(connection.Id, out _);
            connection.OnPeerGone(reason, info.Reason == DisconnectReason.RemoteConnectionClose);
        }
        else
        {
            _connecting.TrySetException(ConnectFailure(info.Reason, reason));
        }

        if (!_accepting) _ = Task.Delay(ShutdownLinger).ContinueWith(_ => Dispose(), TaskScheduler.Default);
    }

    /// <summary>
    /// A message arrived from <paramref name="peer"/>.
    /// </summary>
    static void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method) =>
        (peer.Tag as UdpConnection)?.OnMessage(reader, channel, method);

    /// <summary>
    /// The peer acknowledged a message (<paramref name="userData"/> is its length).
    /// </summary>
    static void OnMessageDelivered(NetPeer peer, object userData) => (peer.Tag as UdpConnection)?.OnDelivered((int)userData);

    /// <summary>
    /// The round trip to <paramref name="peer"/> was measured.
    /// </summary>
    static void OnLatencyUpdate(NetPeer peer, int latency) => (peer.Tag as UdpConnection)?.OnRoundTrip(latency);

    /// <summary>
    /// The exception a failed attempt throws: no answer is a timeout, anything else an I/O failure naming the reason.
    /// </summary>
    static Exception ConnectFailure(DisconnectReason reason, string text) => reason is DisconnectReason.ConnectionFailed or DisconnectReason.Timeout
        ? new TimeoutException("no answer from the server")
        : new IOException($"cannot connect: {text}");

    /// <summary>
    /// The reason a peer left in words: the text the other end gave when it closed, else the library's reason.
    /// </summary>
    static string Describe(DisconnectInfo info)
    {
        if (info.AdditionalData is { AvailableBytes: > 0 } data) return Encoding.UTF8.GetString(data.GetRemainingBytesSpan());

        return info.Reason switch
        {
            DisconnectReason.Timeout => "timed out",
            DisconnectReason.ConnectionRejected => "rejected",
            DisconnectReason.RemoteConnectionClose => "closed by the peer",
            DisconnectReason.DisconnectPeerCalled => "closed",
            DisconnectReason.HostUnreachable or DisconnectReason.NetworkUnreachable => "unreachable",
            _ => info.Reason.ToString(),
        };
    }

    #endregion

    #region Stopping

    /// <summary>
    /// Stops the library's threads and sockets, ends every connection that is up and drops those not yet taken.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        _manager.Stop();
        foreach (var connection in _live.Values) connection.OnPeerGone("stopped", byPeer: false);

        _live.Clear();
        _connecting.TrySetException(new ObjectDisposedException(nameof(UdpHost)));
        while (_waiting.TryDequeue(out var waiting)) waiting.Dispose();
    }

    #endregion
}
