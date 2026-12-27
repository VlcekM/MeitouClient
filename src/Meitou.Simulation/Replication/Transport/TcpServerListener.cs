using System.Threading.Channels;
using System.Net;
using System.Net.Sockets;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Accepts TCP clients on a port (both IPv4 and IPv6 where the system has IPv6; one address when bound to it): starts a <see cref="TcpConnection"/>
/// only when the hub takes the socket.
/// </summary>
public sealed class TcpServerListener : IListener
{
    #region Listening

    /// <summary>
    /// The listening socket.
    /// </summary>
    readonly Socket _socket;

    /// <summary>
    /// The address listened on; null: every address.
    /// </summary>
    readonly IPAddress? _bind;

    /// <summary>
    /// The bounds each accepted connection gets.
    /// </summary>
    readonly TcpOptions _options;

    /// <summary>
    /// The accepted connections not yet taken.
    /// </summary>
    readonly Channel<Socket> _waiting = Channel.CreateBounded<Socket>(IListener.MaxPending);

    /// <summary>
    /// Ends the accept loop.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port, then <see cref="Port"/> says which).
    /// </summary>
    public TcpServerListener(int port, TcpOptions? options = null) : this(port, options, loopbackOnly: false) { }

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port, then <see cref="Port"/> says which); with <paramref name="loopbackOnly"/>,
    /// binds only to IPv4 loopback (<c>127.0.0.1</c>) so only local clients can connect.
    /// </summary>
    public TcpServerListener(int port, TcpOptions? options, bool loopbackOnly) : this(port, options, loopbackOnly ? IPAddress.Loopback : null) { }

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port, then <see cref="Port"/> says which) at <paramref name="bind"/>
    /// (null, <c>0.0.0.0</c> or <c>::</c>: every address; <see cref="Transports.SpecificBind"/>).
    /// </summary>
    public TcpServerListener(int port, TcpOptions? options, IPAddress? bind)
    {
        _options = options ?? new TcpOptions();
        _bind = Transports.SpecificBind(bind);
        _socket = OpenSocket(port, _bind);
        Port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>
    /// The port listened on.
    /// </summary>
    public int Port { get; }

    /// <summary>
    /// "tcp:" and the port (the address and port when bound to one).
    /// </summary>
    public string Endpoint => Transports.EndpointText("tcp", _bind, Port);

    /// <summary>
    /// A socket bound to <paramref name="port"/> on every address (IPv6 dual-mode; IPv4 only where the system has none), or on
    /// <paramref name="bind"/> only when it is set.
    /// </summary>
    static Socket OpenSocket(int port, IPAddress? bind)
    {
        var address = bind ?? (Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any);
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (bind is null && address.AddressFamily == AddressFamily.InterNetworkV6) socket.DualMode = true;
            socket.Bind(new IPEndPoint(address, port));
            socket.Listen(IListener.MaxPending);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Takes the next accepted connection.
    /// </summary>
    public bool TryAccept(out IConnection connection)
    {
        while (_waiting.Reader.TryRead(out var socket))
        {
            try
            {
                connection = TcpConnection.Adopt(socket, _options);
                return true;
            }
            catch (SocketException)
            {
                socket.Dispose();
            }
        }

        connection = null!;
        return false;
    }

    /// <summary>
    /// Stops listening and closes the connections not yet taken.
    /// </summary>
    public void Dispose()
    {
        _waiting.Writer.TryComplete();
        _stop.Cancel();
        _socket.Dispose();
        while (_waiting.Reader.TryRead(out var accepted)) accepted.Dispose();
    }

    #endregion

    #region Accept loop

    /// <summary>
    /// Accepts clients until the listener is disposed.
    /// </summary>
    async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _socket.AcceptAsync(_stop.Token).ConfigureAwait(false);
                if (!_waiting.Writer.TryWrite(client)) client.Dispose();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // A client that gave up while it was being accepted: the next one is still welcome.
            }
        }
    }

    #endregion
}
