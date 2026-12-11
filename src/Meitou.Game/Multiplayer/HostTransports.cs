namespace Meitou.Game.Multiplayer;

/// <summary>
/// One way a hosted server accepts its players, as the Host page offers it.
/// </summary>
/// <param name="Id">The value of the server's <c>--transport</c> option (<see cref="HostTransports.Udp"/> is the server's default and passes none).</param>
/// <param name="Caption">The name the page shows (a protocol name, not translated).</param>
public sealed record HostTransport(string Id, string Caption);

/// <summary>
/// The transports the Host page offers (docs/replication.md "Host and join"): one row each. A transport the server understands (<c>--transport &lt;id&gt;</c>) is added here.
/// </summary>
public static class HostTransports
{
    /// <summary>
    /// UDP, the server's default transport, and TCP.
    /// </summary>
    public const string Udp = "udp", Tcp = "tcp";

    /// <summary>
    /// The transports offered, the default first. Steam's (<c>--transport steam</c>) is a link a player reaches through a Steam id, which the host's own
    /// game does not connect to its server by, so it is not offered here.
    /// </summary>
    public static IReadOnlyList<HostTransport> All { get; } = [new(Udp, "UDP"), new(Tcp, "TCP")];

    /// <summary>
    /// The server arguments that choose transport <paramref name="id"/>: none for the default.
    /// </summary>
    public static string[] ServerArguments(string id) => id == Tcp ? ["--transport", Tcp] : [];

    /// <summary>
    /// The address the host's own game connects to its server at over transport <paramref name="id"/>.
    /// </summary>
    public static string LocalAddress(string id, int port) =>
        (id == Tcp ? "tcp://" : "") + "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
