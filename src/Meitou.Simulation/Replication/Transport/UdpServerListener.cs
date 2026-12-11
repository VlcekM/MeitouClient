namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Accepts UDP clients on a port (IPv4 and, where the system has it, IPv6): each is a <see cref="UdpConnection"/> that waits for
/// <see cref="TryAccept"/>.
/// </summary>
public sealed class UdpServerListener : IListener
{
    #region Listening

    /// <summary>
    /// The library's manager and its sockets.
    /// </summary>
    readonly UdpHost _host;

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port, then <see cref="Port"/> says which); throws when the port cannot be bound.
    /// </summary>
    public UdpServerListener(int port, UdpOptions? options = null)
    {
        _host = new UdpHost(options ?? new UdpOptions(), accepting: true);
        try
        {
            _host.Listen(port);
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
    /// "udp:" and the port.
    /// </summary>
    public string Endpoint => $"udp:{Port}";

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
