using System.Globalization;

namespace Meitou.Join;

/// <summary>
/// Where a join leads (docs/replication.md "## Steam"): a Steam lobby, which names the host to connect to peer to peer, or a host and port of a server
/// that listens on one. Made only by <see cref="ForLobby"/> and <see cref="ForAddress"/> (and the parsers on <see cref="JoinParser"/>), which check
/// their input; the text forms are the one source of the <c>+connect</c> argument, the Rich Presence <c>connect</c> value and the invite link.
/// </summary>
public readonly record struct JoinTarget
{
    /// <summary>
    /// The prefix of the connect value that names a lobby.
    /// </summary>
    public const string LobbyPrefix = "lobby:";

    /// <summary>
    /// The prefix of the connect value that names an address.
    /// </summary>
    public const string AddressPrefix = "ip:";

    /// <summary>
    /// The scheme and host of an invite link, up to the kind of target.
    /// </summary>
    public const string LinkPrefix = "meitou://join/";

    /// <summary>
    /// The longest host name (a DNS name is at most 253 characters).
    /// </summary>
    const int MaxHostLength = 253;

    /// <summary>
    /// The Steam universe of a public lobby id (<c>k_EUniversePublic</c>), in the top byte of the id.
    /// </summary>
    const ulong PublicUniverse = 1;

    /// <summary>
    /// The account type of a lobby's Steam id (<c>k_EAccountTypeChat</c>), in the four bits below the universe.
    /// </summary>
    const ulong ChatAccountType = 8;

    /// <summary>
    /// A lobby target; only <see cref="ForLobby"/> and the parsers make one.
    /// </summary>
    JoinTarget(ulong lobbyId, string host, int port)
    {
        LobbyId = lobbyId;
        Host = host;
        Port = port;
    }

    /// <summary>
    /// The lobby's Steam id; 0 for an address.
    /// </summary>
    public ulong LobbyId { get; }

    /// <summary>
    /// The host name or address, an IPv6 address without its brackets; empty for a lobby.
    /// </summary>
    public string Host { get; }

    /// <summary>
    /// The port; 0 for a lobby.
    /// </summary>
    public int Port { get; }

    /// <summary>
    /// Whether this target is a lobby (otherwise an address).
    /// </summary>
    public bool IsLobby => LobbyId != 0;

    /// <summary>
    /// The target of the lobby <paramref name="lobbyId"/>; null when it is not a Steam lobby id.
    /// </summary>
    public static JoinTarget? ForLobby(ulong lobbyId) => IsLobbyId(lobbyId) ? new JoinTarget(lobbyId, "", 0) : null;

    /// <summary>
    /// The target of <paramref name="host"/> and <paramref name="port"/>; null when the host is not a plain name or address or the port is not 1 to 65535.
    /// </summary>
    public static JoinTarget? ForAddress(string host, int port) => IsHost(host) && port is > 0 and < 65536 ? new JoinTarget(0, host, port) : null;

    /// <summary>
    /// Whether <paramref name="id"/> is a Steam lobby id: the public universe and the chat account type.
    /// </summary>
    public static bool IsLobbyId(ulong id) => id >> 56 == PublicUniverse && (id >> 52 & 0xF) == ChatAccountType;

    /// <summary>
    /// The value after <c>+connect</c> and in the Rich Presence <c>connect</c> key: <c>lobby:&lt;id&gt;</c> or <c>ip:&lt;host&gt;:&lt;port&gt;</c> (an IPv6 host
    /// in brackets).
    /// </summary>
    public string ConnectValue => IsLobby
        ? LobbyPrefix + LobbyId.ToString(CultureInfo.InvariantCulture)
        : AddressPrefix + HostAndPort;

    /// <summary>
    /// The Rich Presence <c>connect</c> value a friend's Join Game hands to the game: <c>+connect</c> and <see cref="ConnectValue"/>.
    /// </summary>
    public string PresenceValue => "+connect " + ConnectValue;

    /// <summary>
    /// The invite link: <c>meitou://join/lobby/&lt;id&gt;</c> or <c>meitou://join/ip/&lt;host&gt;:&lt;port&gt;</c>.
    /// </summary>
    public string Link => IsLobby
        ? LinkPrefix + "lobby/" + LobbyId.ToString(CultureInfo.InvariantCulture)
        : LinkPrefix + "ip/" + HostAndPort;

    /// <summary>
    /// <c>host:port</c>, the host in brackets when it is an IPv6 address.
    /// </summary>
    public string HostAndPort => (Host.Contains(':') ? "[" + Host + "]" : Host) + ":" + Port.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The connect value.
    /// </summary>
    public override string ToString() => ConnectValue;

    /// <summary>
    /// Whether <paramref name="host"/> is a host name (letters, digits, dots and hyphens) or an IP address (an IPv6 one has hex digits and colons).
    /// </summary>
    static bool IsHost(string host)
    {
        if (host.Length is 0 or > MaxHostLength) return false;
        if (host.Contains(':')) return IsIpv6(host);

        return host.All(IsHostCharacter) && host[0] != '-' && host[0] != '.';
    }

    /// <summary>
    /// Whether <paramref name="host"/> is an IPv6 address.
    /// </summary>
    static bool IsIpv6(string host) =>
        System.Net.IPAddress.TryParse(host, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;

    /// <summary>
    /// Whether <paramref name="c"/> may be in a host name.
    /// </summary>
    static bool IsHostCharacter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '.';
}
