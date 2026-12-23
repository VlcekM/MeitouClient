namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// <c>ISteamNetworkingSockets</c> (interface version <see cref="Version"/>) of the Steam client, called through its virtual table. Connection and
/// listen-socket handles are the interface's own 32-bit numbers. Every method may be called from any thread.
/// </summary>
sealed unsafe class SteamSockets(SteamInterface sockets)
{
    /// <summary>
    /// The interface version asked of the client; older clients lack it and Meitou then uses its other transports.
    /// </summary>
    public const string Version = "SteamNetworkingSockets013";

    /// <summary>
    /// <c>k_EResultOK</c>.
    /// </summary>
    public const int ResultOk = 1;

    /// <summary>
    /// <c>k_nSteamNetworkingSend_Reliable | k_nSteamNetworkingSend_NoNagle</c>: every message is reliable and ordered and goes out at once.
    /// </summary>
    public const int ReliableNoNagle = 8 | 1;

    /// <summary>
    /// <c>k_nSteamNetworkingSend_Unreliable | k_nSteamNetworkingSend_NoDelay</c>: best-effort datagram sent immediately or dropped if it cannot go out.
    /// </summary>
    public const int UnreliableNoDelay = 4;

    /// <summary>
    /// The bytes of one <c>SteamNetworkingConfigValue_t</c> (an int value, an int data type and an 8-byte union).
    /// </summary>
    public const int ConfigValueBytes = 16;

    /// <summary>
    /// The bytes of a <c>SteamNetworkingIdentity</c>: a type, a size and 128 bytes of union.
    /// </summary>
    public const int IdentityBytes = 136;

    /// <summary>
    /// The bytes of a <c>SteamNetConnectionInfo_t</c>.
    /// </summary>
    public const int InfoBytes = 696;

    /// <summary>
    /// The bytes a <c>SteamNetConnectionRealTimeStatus_t</c> may take (120, with room to spare).
    /// </summary>
    public const int StatusBytes = 256;

    /// <summary>
    /// Whether the client has the interface.
    /// </summary>
    public bool IsAvailable => !sockets.IsNull;

    /// <summary>
    /// The identity of the signed-in user as a Steam id (<c>GetIdentity</c>, slot 21); 0 when there is none.
    /// </summary>
    public ulong LocalSteamId()
    {
        byte* identity = stackalloc byte[IdentityBytes];
        new Span<byte>(identity, IdentityBytes).Clear();
        bool known = ((delegate* unmanaged[Cdecl]<nint, byte*, byte>)sockets.Method(21))(sockets.Pointer, identity) != 0;
        return known ? SteamIdOf(identity) : 0;
    }

    /// <summary>
    /// The Steam id in a <c>SteamNetworkingIdentity</c> (type 16: a Steam id after the type and the size); 0 for any other kind.
    /// </summary>
    public static ulong SteamIdOf(byte* identity) => *(int*)identity == 16 ? *(ulong*)(identity + 8) : 0;

    /// <summary>
    /// Starts accepting peer-to-peer connections on virtual port <paramref name="virtualPort"/> (<c>CreateListenSocketP2P</c>, slot 2); 0 when it fails.
    /// </summary>
    public uint CreateListenSocketP2P(int virtualPort, byte* options, int optionCount) =>
        ((delegate* unmanaged[Cdecl]<nint, int, int, byte*, uint>)sockets.Method(2))(sockets.Pointer, virtualPort, optionCount, options);

    /// <summary>
    /// Connects to the user <paramref name="steamId"/> on its virtual port <paramref name="virtualPort"/>, over Steam Datagram Relay or a direct path
    /// (<c>ConnectP2P</c>, slot 3); 0 when it fails.
    /// </summary>
    public uint ConnectP2P(ulong steamId, int virtualPort, byte* options, int optionCount)
    {
        byte* identity = stackalloc byte[IdentityBytes];
        new Span<byte>(identity, IdentityBytes).Clear();
        *(int*)identity = 16;
        *(int*)(identity + 4) = 8;
        *(ulong*)(identity + 8) = steamId;
        var connect = (delegate* unmanaged[Cdecl]<nint, byte*, int, int, byte*, uint>)sockets.Method(3);
        return connect(sockets.Pointer, identity, virtualPort, optionCount, options);
    }

    /// <summary>
    /// Listens on a UDP port of this machine (<c>CreateListenSocketIP</c>, slot 0), <paramref name="address"/> a <c>SteamNetworkingIPAddr</c> (16 bytes of
    /// IPv6 and a port), with <paramref name="optionCount"/> options; 0 when it fails.
    /// </summary>
    public uint CreateListenSocketIp(byte* address, byte* options, int optionCount) =>
        ((delegate* unmanaged[Cdecl]<nint, byte*, int, byte*, uint>)sockets.Method(0))(sockets.Pointer, address, optionCount, options);

    /// <summary>
    /// Connects to a UDP address (<c>ConnectByIPAddress</c>, slot 1); 0 when it fails.
    /// </summary>
    public uint ConnectByIpAddress(byte* address, byte* options, int optionCount) =>
        ((delegate* unmanaged[Cdecl]<nint, byte*, int, byte*, uint>)sockets.Method(1))(sockets.Pointer, address, optionCount, options);

    /// <summary>
    /// Accepts an incoming connection (<c>AcceptConnection</c>, slot 4): its result is <see cref="ResultOk"/> when it did.
    /// </summary>
    public int AcceptConnection(uint connection) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, int>)sockets.Method(4))(sockets.Pointer, connection);

    /// <summary>
    /// Closes a connection (<c>CloseConnection</c>, slot 5), sending what it still holds first when <paramref name="linger"/>.
    /// </summary>
    public void CloseConnection(uint connection, bool linger)
    {
        // k_ESteamNetConnectionEnd_App_Generic: the application ended the connection normally.
        const int appGeneric = 1000;
        var close = (delegate* unmanaged[Cdecl]<nint, uint, int, byte*, byte, byte>)sockets.Method(5);
        close(sockets.Pointer, connection, appGeneric, null, linger ? (byte)1 : (byte)0);
    }

    /// <summary>
    /// Stops listening (<c>CloseListenSocket</c>, slot 6).
    /// </summary>
    public void CloseListenSocket(uint listenSocket) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, byte>)sockets.Method(6))(sockets.Pointer, listenSocket);

    /// <summary>
    /// Queues <paramref name="length"/> bytes at <paramref name="data"/> on a connection (<c>SendMessageToConnection</c>, slot 11); the result is
    /// <see cref="ResultOk"/> when it was queued.
    /// </summary>
    public int Send(uint connection, byte* data, int length)
    {
        var send = (delegate* unmanaged[Cdecl]<nint, uint, byte*, uint, int, long*, int>)sockets.Method(11);
        return send(sockets.Pointer, connection, data, (uint)length, ReliableNoNagle, null);
    }

    /// <summary>
    /// Sends <paramref name="length"/> bytes at <paramref name="data"/> unreliably without delay (<c>SendMessageToConnection</c>, slot 11).
    /// </summary>
    public int SendUnreliable(uint connection, byte* data, int length)
    {
        var send = (delegate* unmanaged[Cdecl]<nint, uint, byte*, uint, int, long*, int>)sockets.Method(11);
        return send(sockets.Pointer, connection, data, (uint)length, UnreliableNoDelay, null);
    }

    /// <summary>
    /// Fills <paramref name="info"/> (<see cref="InfoBytes"/> zeroed bytes) with the connection's state (<c>GetConnectionInfo</c>, slot 15).
    /// </summary>
    public bool GetInfo(uint connection, byte* info) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, byte*, byte>)sockets.Method(15))(sockets.Pointer, connection, info) != 0;

    /// <summary>
    /// Fills <paramref name="status"/> (<see cref="StatusBytes"/> zeroed bytes, no lanes) with the connection's live figures
    /// (<c>GetConnectionRealTimeStatus</c>, slot 16).
    /// </summary>
    public bool GetStatus(uint connection, byte* status) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, byte*, int, byte*, int>)sockets.Method(16))(sockets.Pointer, connection, status, 0, null) == ResultOk;

    /// <summary>
    /// Makes a group the messages of its connections are received from together (<c>CreatePollGroup</c>, slot 24).
    /// </summary>
    public uint CreatePollGroup() => ((delegate* unmanaged[Cdecl]<nint, uint>)sockets.Method(24))(sockets.Pointer);

    /// <summary>
    /// Removes a group (<c>DestroyPollGroup</c>, slot 25).
    /// </summary>
    public void DestroyPollGroup(uint group) => ((delegate* unmanaged[Cdecl]<nint, uint, byte>)sockets.Method(25))(sockets.Pointer, group);

    /// <summary>
    /// Puts a connection in a group (<c>SetConnectionPollGroup</c>, slot 26).
    /// </summary>
    public bool SetPollGroup(uint connection, uint group) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, uint, byte>)sockets.Method(26))(sockets.Pointer, connection, group) != 0;

    /// <summary>
    /// Takes up to <paramref name="capacity"/> received messages of a group into <paramref name="messages"/> (<c>ReceiveMessagesOnPollGroup</c>, slot 27);
    /// each is a <c>SteamNetworkingMessage_t</c> to give back with <see cref="ReleaseMessage"/>.
    /// </summary>
    public int Receive(uint group, nint* messages, int capacity) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int, int>)sockets.Method(27))(sockets.Pointer, group, messages, capacity);

    /// <summary>
    /// The first byte of a received message's data.
    /// </summary>
    public static byte* MessageData(nint message) => *(byte**)message;

    /// <summary>
    /// The size of a received message's data.
    /// </summary>
    public static int MessageSize(nint message) => *(int*)(message + 8);

    /// <summary>
    /// The connection a received message came on (the message's <c>m_conn</c>).
    /// </summary>
    public static uint MessageConnection(nint message) => *(uint*)(message + 12);

    /// <summary>
    /// Gives a received message back to the library through its own release function (at offset 184 of <c>SteamNetworkingMessage_t</c>; the library
    /// exports no flat function for it).
    /// </summary>
    public static void ReleaseMessage(nint message) => ((delegate* unmanaged[Cdecl]<nint, void>)*(nint*)(message + 184))(message);
}
