using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Accepts TCP clients on a port (both IPv4 and IPv6 where the system has IPv6): each is a <see cref="TcpConnection"/> that waits for
/// <see cref="TryAccept"/>.
/// </summary>
public sealed class TcpServerListener : IListener
{
    #region Listening

    /// <summary>
    /// The listening socket.
    /// </summary>
    readonly Socket _socket;

    /// <summary>
    /// The bounds each accepted connection gets.
    /// </summary>
    readonly TcpOptions _options;

    /// <summary>
    /// The accepted connections not yet taken.
    /// </summary>
    readonly ConcurrentQueue<TcpConnection> _waiting = new();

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
    public TcpServerListener(int port, TcpOptions? options, bool loopbackOnly)
    {
        _options = options ?? new TcpOptions();
        _socket = OpenSocket(port, loopbackOnly);
        Port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>
    /// The port listened on.
    /// </summary>
    public int Port { get; }

    /// <summary>
    /// "tcp:" and the port.
    /// </summary>
    public string Endpoint => $"tcp:{Port}";

    /// <summary>
    /// A socket bound to <paramref name="port"/> on every address (IPv6 dual-mode; IPv4 only where the system has none), or on <c>127.0.0.1</c> only
    /// when <paramref name="loopbackOnly"/> is true.
    /// </summary>
    static Socket OpenSocket(int port, bool loopbackOnly)
    {
        Socket socket;
        if (loopbackOnly)
        {
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
        }
        else if (Socket.OSSupportsIPv6)
        {
            socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { DualMode = true };
            socket.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
        }
        else
        {
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
        }

        socket.Listen(128);
        return socket;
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
    /// Stops listening and closes the connections not yet taken.
    /// </summary>
    public void Dispose()
    {
        _stop.Cancel();
        _socket.Dispose();
        while (_waiting.TryDequeue(out var accepted)) accepted.Dispose();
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
                _waiting.Enqueue(TcpConnection.Adopt(client, _options));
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
