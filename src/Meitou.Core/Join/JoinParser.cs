using System.Globalization;

namespace Meitou.Join;

/// <summary>
/// Reads join targets from the texts that carry them (docs/replication.md "## Steam"): the value of <c>+connect</c>, the invite link, and the game's
/// command line. Strict: anything that is not exactly one of the forms is refused, since a link comes from a browser or a chat.
/// </summary>
public static class JoinParser
{
    /// <summary>
    /// The command-line switch Steam's Join Game and the invite links start the game with: <c>+connect &lt;value&gt;</c>.
    /// </summary>
    public const string ConnectSwitch = "+connect";

    /// <summary>
    /// The command-line switch Steam starts a game with when a lobby invite is accepted: <c>+connect_lobby &lt;lobby id&gt;</c>.
    /// </summary>
    public const string ConnectLobbySwitch = "+connect_lobby";

    /// <summary>
    /// The port a server listens on when none is given.
    /// </summary>
    public const int DefaultServerPort = 27015;

    /// <summary>
    /// The longest text read (a Rich Presence value is at most 255 bytes).
    /// </summary>
    const int MaxTextLength = 300;

    /// <summary>
    /// Reads <c>lobby:&lt;id&gt;</c> or <c>ip:&lt;host&gt;:&lt;port&gt;</c>.
    /// </summary>
    public static bool TryParseConnectValue(string? text, out JoinTarget target)
    {
        target = default;
        if (text is null || text.Length > MaxTextLength) return false;

        if (text.StartsWith(JoinTarget.LobbyPrefix, StringComparison.Ordinal)) return TryParseLobby(text[JoinTarget.LobbyPrefix.Length..], out target);
        if (text.StartsWith(JoinTarget.AddressPrefix, StringComparison.Ordinal))
            return TryParseAddress(text[JoinTarget.AddressPrefix.Length..], out target);

        return false;
    }

    /// <summary>
    /// Reads a Rich Presence <c>connect</c> value (<c>+connect &lt;value&gt;</c>, as <see cref="JoinTarget.PresenceValue"/> writes it).
    /// </summary>
    public static bool TryParsePresence(string? text, out JoinTarget target)
    {
        target = default;
        string prefix = ConnectSwitch + " ";
        return text is not null && text.StartsWith(prefix, StringComparison.Ordinal) && TryParseConnectValue(text[prefix.Length..], out target);
    }

    /// <summary>
    /// Reads an invite link: <c>meitou://join/lobby/&lt;id&gt;</c> or <c>meitou://join/ip/&lt;host&gt;:&lt;port&gt;</c> (the scheme in any case, one slash at the
    /// end allowed).
    /// </summary>
    public static bool TryParseLink(string? text, out JoinTarget target)
    {
        target = default;
        if (text is null || text.Length > MaxTextLength || !text.StartsWith(JoinTarget.LinkPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        string path = text[JoinTarget.LinkPrefix.Length..].TrimEnd('/');
        if (text.EndsWith("//", StringComparison.Ordinal)) return false;
        if (path.StartsWith("lobby/", StringComparison.Ordinal)) return TryParseLobby(path["lobby/".Length..], out target);
        if (path.StartsWith("ip/", StringComparison.Ordinal)) return TryParseAddress(path["ip/".Length..], out target);

        return false;
    }

    /// <summary>
    /// Reads a direct-connect address typed or pasted by the player: an invite link, a <c>+connect</c> text, a connect value
    /// (<c>ip:host:port</c>, <c>lobby:id</c>), or a server address (<c>host</c>, <c>host:port</c>, <c>[ipv6]:port</c>, bare IPv6, with an optional
    /// <c>udp://</c> prefix; <paramref name="defaultPort"/> when no port is given).
    /// </summary>
    public static bool TryParseDirectConnect(string? text, out JoinTarget target, int defaultPort = DefaultServerPort)
    {
        target = default;
        string trimmed = text?.Trim() ?? "";
        if (trimmed.Length is 0 or > MaxTextLength) return false;

        if (TryParseLink(trimmed, out target) || TryParsePresence(trimmed, out target) || TryParseConnectValue(trimmed, out target))
            return true;

        if (trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return false;

        int scheme = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            if (!trimmed[..scheme].Equals("udp", StringComparison.OrdinalIgnoreCase)) return false;

            trimmed = trimmed[(scheme + 3)..];
            if (trimmed.Length == 0) return false;
        }

        return TryParseAddress(WithDefaultPort(trimmed, defaultPort), out target);
    }

    /// <summary>
    /// <paramref name="hostAndPort"/> with <paramref name="defaultPort"/> when it has no port (a bare host, or an IPv6 address, which gets its
    /// brackets).
    /// </summary>
    public static string WithDefaultPort(string hostAndPort, int defaultPort = DefaultServerPort)
    {
        string port = defaultPort.ToString(CultureInfo.InvariantCulture);
        if (hostAndPort.StartsWith('[')) return hostAndPort.EndsWith(']') ? $"{hostAndPort}:{port}" : hostAndPort;

        int colons = hostAndPort.Count(c => c == ':');
        return colons switch
        {
            0 => $"{hostAndPort}:{port}",
            1 => hostAndPort,
            _ => $"[{hostAndPort}]:{port}",
        };
    }

    /// <summary>
    /// Whether <paramref name="arg"/> is in the invite links' scheme (<c>meitou://</c>, any case), well formed or not.
    /// </summary>
    public static bool IsLink(string arg) => arg.StartsWith("meitou://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Finds the join on a command line: <c>+connect &lt;value&gt;</c>, <c>+connect_lobby &lt;id&gt;</c> or an invite link as an argument. Says
    /// <paramref name="problem"/> when a join is malformed or there are two; the arguments without the join are <paramref name="rest"/>. No join: null
    /// target, no problem, all the arguments in <paramref name="rest"/>.
    /// </summary>
    public static JoinTarget? FromCommandLine(IReadOnlyList<string> args, out string[] rest, out string? problem)
    {
        var kept = new List<string>();
        JoinTarget? found = null;
        problem = null;
        for (int i = 0; i < args.Count && problem is null; i++)
        {
            string arg = args[i];
            bool isLink = IsLink(arg);
            bool isSwitch = arg is ConnectSwitch or ConnectLobbySwitch;
            if (!isLink && !isSwitch)
            {
                kept.Add(arg);
                continue;
            }

            string value = isSwitch ? ValueAfter(args, ref i) : arg;
            if (found is not null) problem = "more than one join on the command line";
            else if (ReadArgument(arg, value) is { } target) found = target;
            else problem = $"cannot read the join '{value}': use +connect lobby:<id> or ip:<host>:<port>, or a meitou://join/ link";
        }

        rest = [.. kept];
        return problem is null ? found : null;
    }

    /// <summary>
    /// The argument after the one at <paramref name="index"/> (the index moves onto it); empty when there is none.
    /// </summary>
    static string ValueAfter(IReadOnlyList<string> args, ref int index)
    {
        if (index + 1 >= args.Count) return "";

        index++;
        return args[index];
    }

    /// <summary>
    /// The target of the join argument <paramref name="name"/> with <paramref name="value"/>; null when it is malformed.
    /// </summary>
    static JoinTarget? ReadArgument(string name, string value)
    {
        JoinTarget target;
        bool read = name == ConnectLobbySwitch ? TryParseLobby(value, out target)
            : name == ConnectSwitch ? TryParseConnectValue(value, out target)
            : TryParseLink(value, out target);
        return read ? target : null;
    }

    /// <summary>
    /// Reads a lobby id: decimal digits only.
    /// </summary>
    static bool TryParseLobby(string text, out JoinTarget target)
    {
        target = default;
        if (!IsDigits(text) || !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)) return false;

        if (JoinTarget.ForLobby(id) is not { } lobby) return false;

        target = lobby;
        return true;
    }

    /// <summary>
    /// Reads <c>host:port</c> (an IPv6 host in brackets).
    /// </summary>
    static bool TryParseAddress(string text, out JoinTarget target)
    {
        target = default;
        int colon = text.LastIndexOf(':');
        if (colon <= 0 || !IsDigits(text[(colon + 1)..])) return false;
        if (!int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port)) return false;

        string host = text[..colon];
        bool bracketed = host.StartsWith('[') && host.EndsWith(']');
        if (host.Contains('[') != bracketed || host.Contains(']') != bracketed) return false;
        if (bracketed) host = host[1..^1];
        if (host.Contains(':') != bracketed) return false;

        if (JoinTarget.ForAddress(host, port) is not { } address) return false;

        target = address;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="text"/> is one or more ASCII digits, at most 20.
    /// </summary>
    static bool IsDigits(string text) => text.Length is > 0 and <= 20 && text.All(char.IsAsciiDigit);
}
