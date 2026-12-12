using System.Globalization;
using Meitou.Join;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What a Join starts the game with: the command line options that make it connect, and the text the Join page remembers it by.
/// </summary>
/// <param name="Arguments">The options: <c>--connect &lt;address&gt;</c>, or <c>+connect &lt;lobby:id&gt;</c> for a Steam lobby.</param>
/// <param name="Display">The server as the recent list shows it.</param>
public sealed record JoinRequest(string[] Arguments, string Display)
{
    /// <summary>
    /// Whether the request joins a Steam lobby (<c>+connect lobby:&lt;id&gt;</c>), which needs the game started as a multiplayer run (docs/replication.md
    /// "Steam").
    /// </summary>
    public bool IsLobby => Arguments is [JoinParser.ConnectSwitch, ..];
}

/// <summary>
/// Turns what the player typed or pasted into the Join page's address box into a <see cref="JoinRequest"/>.
/// </summary>
public static class JoinInput
{
    /// <summary>
    /// The longest address text taken.
    /// </summary>
    const int MaxLength = 512;

    /// <summary>
    /// The request <paramref name="text"/> names: an invite link, a <c>+connect</c> text or a connect value (<see cref="JoinParser"/>: a Steam lobby or
    /// <c>ip:host:port</c>), else an address, <c>host</c>, <c>host:port</c>, <c>udp://host:port</c> or <c>tcp://host:port</c> (the default port without one).
    /// </summary>
    public static bool TryParse(string? text, out JoinRequest request)
    {
        request = null!;
        string trimmed = text?.Trim() ?? "";
        if (trimmed.Length is 0 or > MaxLength) return false;

        if (!TryParseInvite(trimmed, out var target)) return TryParseAddress(trimmed, out request);

        request = FromInvite(target);
        return true;
    }

    /// <summary>
    /// The request an invite's <paramref name="target"/> makes: the lobby through <c>+connect</c>, an address through <c>--connect</c> (the default
    /// transport, which the invite's server listens on).
    /// </summary>
    internal static JoinRequest FromInvite(JoinTarget target) =>
        target.IsLobby
            ? new([JoinParser.ConnectSwitch, target.ConnectValue], target.ConnectValue)
            : new(["--connect", target.HostAndPort], target.HostAndPort);

    /// <summary>
    /// The call site of the invite parsing: a meitou://join link, a <c>+connect</c> text or a connect value pasted into the box.
    /// </summary>
    static bool TryParseInvite(string text, out JoinTarget target) =>
        JoinParser.TryParseLink(text, out target) || JoinParser.TryParsePresence(text, out target) || JoinParser.TryParseConnectValue(text, out target);

    /// <summary>
    /// <paramref name="text"/> as an address a hub listens on: an optional <c>udp://</c> or <c>tcp://</c>, then <c>host</c>, <c>host:port</c>,
    /// <c>[ipv6]:port</c> or a bare IPv6 address (the default port where none is given).
    /// </summary>
    static bool TryParseAddress(string text, out JoinRequest request)
    {
        request = null!;
        if (text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return false;

        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        string prefix = scheme < 0 ? "" : text[..(scheme + 3)];
        string address = prefix + WithPort(text[prefix.Length..]);
        if (!TransportAddress.TryParse(address, TransportKind.Udp, out var parsed) || parsed.Host.Length == 0) return false;

        request = new(["--connect", address], address);
        return true;
    }

    /// <summary>
    /// <paramref name="hostAndPort"/> with the default port when it has none (a bare host, or an IPv6 address, which gets its brackets).
    /// </summary>
    static string WithPort(string hostAndPort)
    {
        string port = MultiplayerSettings.DefaultPort.ToString(CultureInfo.InvariantCulture);
        if (hostAndPort.StartsWith('[')) return hostAndPort.EndsWith(']') ? $"{hostAndPort}:{port}" : hostAndPort;

        int colons = hostAndPort.Count(c => c == ':');
        return colons switch
        {
            0 => $"{hostAndPort}:{port}",
            1 => hostAndPort,
            _ => $"[{hostAndPort}]:{port}",
        };
    }
}
