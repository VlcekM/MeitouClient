using System.Net;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Accepts UDP clients on a port (IPv4 and, where the system has it, IPv6; one IPv4 address when bound to it): each is a <see cref="UdpConnection"/>
/// that waits for <see cref="TryAccept"/>.
/// </summary>
public sealed class UdpServerListener : IListener
{
    #region Listening

    /// <summary>
    /// The library's manager and its sockets.
    /// </summary>
    readonly UdpHost _host;

    /// <summary>
    /// The address listened on; null: every address.
    /// </summary>
    readonly IPAddress? _bind;

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port, then <see cref="Port"/> says which); throws when the port cannot be bound.
    /// </summary>
    public UdpServerListener(int port, UdpOptions? options = null) : this(port, options, null) { }

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port, then <see cref="Port"/> says which) at <paramref name="bind"/>
    /// (null, <c>0.0.0.0</c> or <c>::</c>: every address; else an IPv4 address, <see cref="UdpHost.Listen"/>); throws when the port cannot be bound.
    /// </summary>
    public UdpServerListener(int port, UdpOptions? options, IPAddress? bind)
    {
        _bind = Transports.SpecificBind(bind);
        _host = new UdpHost(options ?? new UdpOptions(), accepting: true);
        try
        {
            _host.Listen(port, _bind);
        }
        catch
        {
            _host.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The port listened on.
    /// </summary>
    public int Port => _host.Port;

    /// <summary>
    /// "udp:" and the port (the address and port when bound to one).
    /// </summary>
    public string Endpoint => Transports.EndpointText("udp", _bind, Port);

    /// <summary>
    /// What the server says of itself to anyone who asks on this port without connecting (<see cref="Meitou.Online.ServerQuery"/>,
    /// docs/replication.md "Server list"); null, or a null answer: questions are not answered. Called on the library's threads, so it only reads
    /// what is safe to read from any thread.
    /// </summary>
    public Func<Meitou.Online.ServerInfo?>? Query
    {
        get => _host.Query;
        set => _host.Query = value;
    }

    /// <summary>
    /// Takes the next accepted connection.
    /// </summary>
    public bool TryAccept(out IConnection connection) => _host.TryAccept(out connection);

    /// <summary>
    /// Stops listening: the connections accepted so far end too (their sockets are the listener's), and those not yet taken are closed.
    /// </summary>
    public void Dispose() => _host.Dispose();

    #endregion
}
