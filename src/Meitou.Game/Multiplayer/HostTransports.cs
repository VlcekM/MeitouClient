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
    /// UDP (the server's default transport), TCP, and Steam peer-to-peer (with a loopback TCP listener for the host's own game).
    /// </summary>
    public const string Udp = "udp", Tcp = "tcp", Steam = "steam";

    /// <summary>
    /// The transports offered, the default first.
    /// </summary>
    public static IReadOnlyList<HostTransport> All { get; } = [new(Udp, "UDP"), new(Tcp, "TCP"), new(Steam, "Steam")];

    /// <summary>
    /// The server arguments that choose transport <paramref name="id"/>: none for the default.
    /// </summary>
    public static string[] ServerArguments(string id) => id is Tcp or Steam ? ["--transport", id] : [];

    /// <summary>
    /// The address the host's own game connects to its server at over transport <paramref name="id"/>.
    /// </summary>
    public static string LocalAddress(string id, int port) =>
        (id is Tcp or Steam ? "tcp://" : "") + "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
