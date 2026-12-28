using System.Collections.Concurrent;
using System.Diagnostics;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// The connections and listen sockets of one Steam client: it makes the links (<see cref="SteamP2PConnection"/>, <see cref="SteamP2PListener"/>), takes the
/// connection status callbacks (id 1221: an incoming connection is accepted, a peer's close is seen) and moves received messages from the library's poll group
/// to the connection they came on. Peer-to-peer over Steam Datagram Relay is <see cref="ListenP2P"/> and <see cref="ConnectP2P"/>; a socket opened by hand
/// (the live check opens loopback UDP ones) joins through <see cref="Listen"/> and <see cref="Register"/>.
/// </summary>
sealed unsafe class SteamNetwork : IDisposable
{
    #region Links

    /// <summary>
    /// The id of <c>SteamNetConnectionStatusChangedCallback_t</c>, whose first 4 bytes are the connection's handle.
    /// </summary>
    const int StatusChangedId = 1221;

    /// <summary>
    /// <c>k_ESteamNetworkingConfig_SendBufferSize</c>: the bytes a connection may hold unsent; large enough for the biggest message.
    /// </summary>
    const int SendBufferOption = 9;

    /// <summary>
    /// <c>k_ESteamNetworkingConfig_SendRateMin</c>, in bytes per second. The library does not estimate the link yet and sends at 256 KiB/s unless both
    /// rate options are set (to the same value), which is too slow for a world's keyframes.
    /// </summary>
    const int SendRateMinOption = 10;

    /// <summary>
    /// <c>k_ESteamNetworkingConfig_SendRateMax</c>, in bytes per second.
    /// </summary>
    const int SendRateMaxOption = 11;

    /// <summary>
    /// The send buffer: a message of <see cref="Simulation.Replication.Transport.IConnection.MaxMessageBytes"/> and the bound on what is queued before it.
    /// </summary>
    const int SendBufferBytes = 16 * 1024 * 1024;

    /// <summary>
    /// The send rate of a connection, in bytes per second: a replica's keyframe of several MB arrives in a few seconds, and the steady stream
    /// (docs/replication.md "Transport and fan-out") is far below it.
    /// </summary>
    const int SendRateBytes = 2 * 1024 * 1024;

    /// <summary>
    /// The number of <c>SteamNetworkingConfigValue_t</c> <see cref="WriteOptions"/> writes.
    /// </summary>
    public const int OptionCount = 3;

    /// <summary>
    /// The messages taken from the library at once.
    /// </summary>
    const int ReceiveBatch = 64;

    /// <summary>
    /// How often the connections' queued bytes are read from the library.
    /// </summary>
    static readonly TimeSpan StatusEvery = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// The sockets.
    /// </summary>
    readonly SteamSockets _sockets;

    /// <summary>
    /// The library's poll group every connection's messages are received from.
    /// </summary>
    readonly uint _group;

    /// <summary>
    /// The connections by handle.
    /// </summary>
    readonly ConcurrentDictionary<uint, SteamP2PConnection> _connections = new();

    /// <summary>
    /// The listeners by listen socket handle.
    /// </summary>
    readonly ConcurrentDictionary<uint, SteamP2PListener> _listeners = new();

    /// <summary>
    /// The stopwatch timestamp of the last status read.
    /// </summary>
    long _statusAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// The network of <paramref name="sockets"/>; its status callbacks come through <paramref name="callbacks"/>.
    /// </summary>
    public SteamNetwork(SteamSockets sockets, SteamCallbackPump callbacks)
    {
        _sockets = sockets;
        _group = sockets.CreatePollGroup();
        callbacks.Subscribe(StatusChangedId, OnStatusChanged);
    }

    /// <summary>
    /// Accepts peer-to-peer connections to virtual port <paramref name="virtualPort"/> of this user (<c>CreateListenSocketP2P</c>). Null when the library
    /// refuses.
    /// </summary>
    public SteamP2PListener? ListenP2P(int virtualPort)
    {
        byte* options = stackalloc byte[OptionCount * SteamSockets.ConfigValueBytes];
        WriteOptions(options);
        uint socket = _sockets.CreateListenSocketP2P(virtualPort, options, OptionCount);
        return socket == 0 ? null : Listen(socket, $"steam:{virtualPort}");
    }

    /// <summary>
    /// Connects to the user <paramref name="steamId"/>'s virtual port <paramref name="virtualPort"/> (<c>ConnectP2P</c>). Null when the library refuses.
    /// </summary>
    public SteamP2PConnection? ConnectP2P(ulong steamId, int virtualPort)
    {
        byte* options = stackalloc byte[OptionCount * SteamSockets.ConfigValueBytes];
        WriteOptions(options);
        uint handle = _sockets.ConnectP2P(steamId, virtualPort, options, OptionCount);
        return handle == 0 ? null : Register(handle, $"steam:{steamId}", steamId, connected: false);
    }

    /// <summary>
    /// Writes the connection options (<see cref="OptionCount"/> of them, <see cref="SteamSockets.ConfigValueBytes"/> each) at <paramref name="options"/>.
    /// </summary>
    public static void WriteOptions(byte* options)
    {
        WriteInt32Option(options, SendBufferOption, SendBufferBytes);
        WriteInt32Option(options + SteamSockets.ConfigValueBytes, SendRateMinOption, SendRateBytes);
        WriteInt32Option(options + 2 * SteamSockets.ConfigValueBytes, SendRateMaxOption, SendRateBytes);
    }

    /// <summary>
    /// Writes a <c>SteamNetworkingConfigValue_t</c>: the option's id, a data type of 1 (a 32-bit integer) and the integer in the 8-byte union.
    /// </summary>
    static void WriteInt32Option(byte* option, int id, int value)
    {
        *(int*)option = id;
        *(int*)(option + 4) = 1;
        *(long*)(option + 8) = value;
    }

    /// <summary>
    /// A listener on a listen socket the caller opened; the connections made to it are accepted as they come.
    /// </summary>
    public SteamP2PListener Listen(uint listenSocket, string endpoint)
    {
        var listener = new SteamP2PListener(this, listenSocket, endpoint);
        _listeners[listenSocket] = listener;
        return listener;
    }

    /// <summary>
    /// A link over a connection the caller opened to or from the Steam user <paramref name="steamId"/> (0: none known), its messages received from
    /// now on.
    /// </summary>
    public SteamP2PConnection Register(uint handle, string remote, ulong steamId, bool connected)
    {
        var connection = new SteamP2PConnection(_sockets, this, handle, remote, steamId, connected);
        _connections[handle] = connection;
        _sockets.SetPollGroup(handle, _group);
        return connection;
    }

    /// <summary>
    /// Stops listening on <paramref name="listener"/>'s socket.
    /// </summary>
    internal void StopListening(SteamP2PListener listener)
    {
        if (_listeners.TryRemove(listener.ListenSocket, out _)) _sockets.CloseListenSocket(listener.ListenSocket);
    }

    /// <summary>
    /// A connection closed: it no longer gets messages.
    /// </summary>
    internal void Forget(SteamP2PConnection connection) => _connections.TryRemove(connection.Handle, out _);

    /// <summary>
    /// Whether there are no connections, so no message can arrive and the Steam thread may look less often.
    /// </summary>
    public bool IsIdle => _connections.IsEmpty;

    /// <summary>
    /// Closes every connection and listener and removes the poll group.
    /// </summary>
    public void Dispose()
    {
        foreach (var listener in _listeners.Values) listener.Dispose();
        foreach (var connection in _connections.Values) connection.Dispose();

        _sockets.DestroyPollGroup(_group);
    }

    #endregion

    #region Status

    /// <summary>
    /// A connection changed state: an incoming one is accepted, the peer's answer and close are passed on.
    /// </summary>
    void OnStatusChanged(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 4) return;

        uint handle = BitConverter.ToUInt32(payload);
        byte* info = stackalloc byte[SteamSockets.InfoBytes];
        new Span<byte>(info, SteamSockets.InfoBytes).Clear();
        if (!_sockets.GetInfo(handle, info)) return;

        // SteamNetConnectionInfo_t: m_hListenSocket at 144, m_eState at 176, m_eEndReason at 180, m_szEndDebug at 184, then the description at 312.
        uint listenSocket = *(uint*)(info + 144);
        int state = *(int*)(info + 176);
        switch (state)
        {
            case 1 when listenSocket != 0:
                Accept(handle, listenSocket, info);
                break;
            case 3:
                if (_connections.TryGetValue(handle, out var up)) up.MarkConnected();
                break;
            case 4 or 5:
                Ended(handle, state, info);
                break;
        }
    }

    /// <summary>
    /// Accepts the incoming connection <paramref name="handle"/> to <paramref name="listenSocket"/> and hands it to the listener.
    /// </summary>
    void Accept(uint handle, uint listenSocket, byte* info)
    {
        if (!_listeners.TryGetValue(listenSocket, out var listener) || listener.Full
            || (!listener.UnlimitedPlayers && _connections.Count >= Simulation.Replication.Hub.HubSettings.ConnectionLimit)
            || _sockets.AcceptConnection(handle) != SteamSockets.ResultOk)
        {
            _sockets.CloseConnection(handle, linger: false);
            return;
        }

        ulong steamId = SteamSockets.SteamIdOf(info);
        string remote = steamId != 0 ? $"steam:{steamId}" : SteamInterface.ReadText(info + 312);
        listener.Enqueue(Register(handle, remote, steamId, connected: false));
    }

    /// <summary>
    /// The peer closed (state 4) or the connection failed (state 5): what it sent first is delivered, then the link closes with the library's reason.
    /// </summary>
    void Ended(uint handle, int state, byte* info)
    {
        if (!_connections.TryGetValue(handle, out var connection))
        {
            _sockets.CloseConnection(handle, linger: false);
            return;
        }

        Receive();
        string detail = SteamInterface.ReadText(info + 184);
        string cause = state == 4 ? "closed by the peer" : "the connection failed";
        connection.Close(detail.Length > 0 ? $"{cause}: {detail}" : $"{cause} (code {*(int*)(info + 180)})", byPeer: state == 4);
    }

    #endregion

    #region Receiving

    /// <summary>
    /// Moves what arrived to the connections and, every <see cref="StatusEvery"/>, refreshes their queued bytes; the number of messages moved.
    /// </summary>
    public int Poll()
    {
        int moved = Receive();
        if (Stopwatch.GetElapsedTime(_statusAt) >= StatusEvery)
        {
            _statusAt = Stopwatch.GetTimestamp();
            foreach (var connection in _connections.Values) connection.RefreshStatus();
        }

        return moved;
    }

    /// <summary>
    /// Takes every received message from the poll group and gives each to its connection.
    /// </summary>
    int Receive()
    {
        nint* messages = stackalloc nint[ReceiveBatch];
        int total = 0, taken;
        do
        {
            taken = _sockets.Receive(_group, messages, ReceiveBatch);
            for (int i = 0; i < taken; i++) Deliver(messages[i]);

            total += Math.Max(taken, 0);
        }
        while (taken == ReceiveBatch);

        return total;
    }

    /// <summary>
    /// Gives a received message's bytes to its connection and returns the message to the library.
    /// </summary>
    void Deliver(nint message)
    {
        if (_connections.TryGetValue(SteamSockets.MessageConnection(message), out var connection))
            connection.Deliver(new ReadOnlySpan<byte>(SteamSockets.MessageData(message), SteamSockets.MessageSize(message)));

        SteamSockets.ReleaseMessage(message);
    }

    #endregion
}
