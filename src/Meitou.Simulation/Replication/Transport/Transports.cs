using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// The kinds of link a hub listens on and a client connects over (docs/replication.md "Transport and fan-out", "UDP transport").
/// </summary>
public enum TransportKind
{
    /// <summary>
    /// LiteNetLib reliable-ordered UDP (<see cref="UdpConnection"/>): the default.
    /// </summary>
    Udp,

    /// <summary>
    /// A TCP stream (<see cref="TcpConnection"/>).
    /// </summary>
    Tcp,
}

/// <summary>
/// Where a client connects: a transport, a host and a port. Written <c>udp://host:port</c>, <c>tcp://host:port</c>, or <c>host:port</c> for the
/// default kind.
/// </summary>
public readonly record struct TransportAddress(TransportKind Kind, string Host, int Port)
{
    /// <summary>
    /// Reads <paramref name="text"/>; a bare <c>host:port</c> gets <paramref name="defaultKind"/>. False when the scheme is not a transport, or the
    /// host or port is missing or out of range.
    /// </summary>
    public static bool TryParse(string text, TransportKind defaultKind, out TransportAddress address)
    {
        address = default;
        var kind = defaultKind;
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            if (!TryParseKind(text[..scheme], out kind)) return false;

            text = text[(scheme + 3)..];
        }

        int colon = text.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is <= 0 or >= 65536) return false;

        address = new TransportAddress(kind, text[..colon].Trim('[', ']'), port);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="text"/> has a scheme (<c>udp://</c>, <c>tcp://</c>) of a kind other than <paramref name="kind"/>.
    /// </summary>
    public static bool NamesOther(string text, TransportKind kind) => TryParse(text, kind, out var address) && address.Kind != kind;

    /// <summary>
    /// The kind <paramref name="name"/> (<c>udp</c> or <c>tcp</c>, any case) names.
    /// </summary>
    public static bool TryParseKind(string name, out TransportKind kind)
    {
        kind = TransportKind.Udp;
        if (name.Equals("udp", StringComparison.OrdinalIgnoreCase)) return true;

        kind = TransportKind.Tcp;
        return name.Equals("tcp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The scheme form, <c>udp://host:port</c>.
    /// </summary>
    public override string ToString() => $"{Kind.ToString().ToLowerInvariant()}://{Host}:{Port}";
}

/// <summary>
/// Opens a listener or a connection of a <see cref="TransportKind"/>: the one place that maps a kind to its implementation.
/// </summary>
public static class Transports
{
    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port) over <paramref name="kind"/>.
    /// </summary>
    public static IListener Listen(TransportKind kind, int port) => Listen(kind, port, null);

    /// <summary>
    /// Starts listening on <paramref name="port"/> (0: any free port) over <paramref name="kind"/> at <paramref name="bind"/> (null: every address;
    /// <c>--listen-bind</c>).
    /// </summary>
    public static IListener Listen(TransportKind kind, int port, IPAddress? bind) =>
        Listen(kind, port, bind, null);

    /// <summary>
    /// Opens the server listener with the host's UDP connection policy.
    /// </summary>
    internal static IListener Listen(TransportKind kind, int port, IPAddress? bind, UdpOptions? udp) =>
        kind == TransportKind.Udp ? new UdpServerListener(port, udp, bind) : new TcpServerListener(port, null, bind);

    /// <summary>
    /// The one way to read a listener's bind address: null for every address (none given, <c>0.0.0.0</c> or <c>::</c>), an IPv4-mapped IPv6 address
    /// as its IPv4 address, else <paramref name="bind"/>. Never bind a listener to a <c>--listen-bind</c> address without it.
    /// </summary>
    public static IPAddress? SpecificBind(IPAddress? bind)
    {
        if (bind is null || bind.Equals(IPAddress.Any) || bind.Equals(IPAddress.IPv6Any)) return null;

        return bind.IsIPv4MappedToIPv6 ? bind.MapToIPv4() : bind;
    }

    /// <summary>
    /// A listener's <see cref="IListener.Endpoint"/>: <paramref name="kind"/>, then the port, or the address and port when it is bound to one.
    /// </summary>
    internal static string EndpointText(string kind, IPAddress? bind, int port) =>
        bind is null ? $"{kind}:{port}" : $"{kind}:{new IPEndPoint(bind, port)}";

    /// <summary>
    /// Connects to <paramref name="address"/>; throws when it cannot (see <see cref="IsConnectFailure"/>).
    /// </summary>
    public static async Task<IConnection> ConnectAsync(TransportAddress address, CancellationToken cancel = default)
    {
        if (address.Kind == TransportKind.Udp) return await UdpConnection.ConnectAsync(address.Host, address.Port, cancel: cancel).ConfigureAwait(false);

        return await TcpConnection.ConnectAsync(address.Host, address.Port, cancel: cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether <paramref name="e"/> is a connection that could not be made (unreachable, refused, no answer, unknown name) rather than a bug.
    /// </summary>
    public static bool IsConnectFailure(Exception e) => e is SocketException or TimeoutException or IOException;
}
