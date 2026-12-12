using System.Globalization;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// <c>--transport steam</c> (docs/replication.md "## Steam"): the replication links over peer-to-peer Steam Datagram Relay connections keyed by Steam id. A
/// host listens on a virtual port (<c>--listen &lt;port&gt;</c> is that number); a client connects to <c>--connect &lt;steamid64&gt;[:&lt;port&gt;]</c> (port 0 when
/// left out), which a lobby join fills in.
/// </summary>
static class SteamTransports
{
    /// <summary>
    /// The name <c>--transport</c> takes for this transport.
    /// </summary>
    public const string Name = "steam";

    /// <summary>
    /// How long a client waits for the host to answer.
    /// </summary>
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether <paramref name="options"/> choose this transport.
    /// </summary>
    public static bool Wanted(GameOptions options) => options.Transport == Name;

    /// <summary>
    /// Listens on virtual port <paramref name="virtualPort"/> of the signed-in user; null, with <paramref name="problem"/>, when Steam is not available or
    /// refuses.
    /// </summary>
    public static IListener? Listen(int virtualPort, out string? problem)
    {
        var runtime = Online(out problem);
        if (runtime is null) return null;

        runtime.InitRelayNetworkAccess();
        var listener = runtime.Network.ListenP2P(virtualPort);
        if (listener is null) problem = "Steam would not listen on that virtual port";
        return listener;
    }

    /// <summary>
    /// Connects to <paramref name="address"/> (<c>&lt;steamid64&gt;[:&lt;port&gt;]</c>) and waits for the host to answer; null, with <paramref name="problem"/>,
    /// when it cannot.
    /// </summary>
    public static IConnection? Connect(string address, out string? problem)
    {
        var runtime = Online(out problem);
        if (runtime is null) return null;

        if (!TryParse(address, out ulong steamId, out int port))
        {
            problem = "--connect with --transport steam needs <steamid64>[:<port>]";
            return null;
        }

        runtime.InitRelayNetworkAccess();
        var connection = runtime.Network.ConnectP2P(steamId, port);
        if (connection is null)
        {
            problem = "Steam would not start the connection";
            return null;
        }

        if (connection.WaitConnected(ConnectTimeout)) return connection;

        problem = connection.CloseReason ?? "the host did not answer";
        connection.Dispose();
        return null;
    }

    /// <summary>
    /// Reads <c>&lt;steamid64&gt;</c> or <c>&lt;steamid64&gt;:&lt;port&gt;</c>.
    /// </summary>
    public static bool TryParse(string address, out ulong steamId, out int port)
    {
        port = 0;
        steamId = 0;
        string[] parts = address.Split(':');
        if (parts.Length > 2 || !ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out steamId) || steamId == 0) return false;

        return parts.Length == 1 || int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 0 and < 65536;
    }

    /// <summary>
    /// The running session's connection to the Steam client; null, with <paramref name="problem"/>, when there is none.
    /// </summary>
    static SteamRuntime? Online(out string? problem)
    {
        problem = SteamSession.Current?.OnlineProblem ?? "Steam is not running";
        var runtime = SteamSession.Current?.Online;
        if (runtime is not null) problem = null;
        return runtime;
    }
}
