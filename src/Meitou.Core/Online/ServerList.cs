using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Meitou.Online;

/// <summary>
/// The list service's answer to a server that asked to be listed.
/// </summary>
/// <param name="Listed">Whether the server is on the list.</param>
/// <param name="Address">The address it is listed under (<c>host:port</c>); null when it is not.</param>
/// <param name="Reason">Why it is not: <see cref="ServerList.Unreachable"/>, <c>ipv6</c>, <c>blocked</c>, <c>full</c>; null when it is.</param>
public sealed record ListingAnswer(bool Listed, string? Address, string? Reason);

/// <summary>
/// The public server list of Meitou's service (<see cref="MeitouService"/>, docs/replication.md "Server list"): reading it, and a server's
/// requests to be on it and off it. JSON is read by hand: the launcher is published Native AOT.
/// </summary>
public static class ServerList
{
    #region Wire

    /// <summary>
    /// The reason of a server the service's own question got no answer from: its UDP port is not open to the internet.
    /// </summary>
    public const string Unreachable = "unreachable";

    /// <summary>
    /// The seconds between a listed server's requests; the service drops a server it has not heard from for three of them.
    /// </summary>
    public const int AnnounceSeconds = 60;

    /// <summary>
    /// The list's address.
    /// </summary>
    const string Endpoint = MeitouService.Url + "/servers";

    /// <summary>
    /// The longest version, mode or hash kept.
    /// </summary>
    const int MaxToken = 64;

    #endregion

    #region Reading

    /// <summary>
    /// The HTTP client of a server browser: the list compressed, each read on a connection of its own. Networks that cut a Cloudflare
    /// connection off after about 16 KB (docs/replication.md "Server list") then still let a whole read through.
    /// </summary>
    public static HttpClient NewReadClient() =>
        new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.Zero });

    /// <summary>
    /// The listed servers; throws <see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/> or <see cref="JsonException"/> when the
    /// list cannot be read.
    /// </summary>
    public static async Task<IReadOnlyList<ServerEntry>> FetchAsync(HttpClient http, CancellationToken cancel = default) =>
        Parse(await http.GetStringAsync(Endpoint, cancel).ConfigureAwait(false));

    /// <summary>
    /// The directory keeps a numeric host even when it also advertises a verified DNS name in <c>publicHost</c>:
    /// an entry whose host is no IPv4 address or whose port is out of range is left out, and every text is cleaned (<see cref="ServerText"/>).
    /// </summary>
    public static IReadOnlyList<ServerEntry> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var servers = new List<ServerEntry>();
        if (!document.RootElement.TryGetProperty("servers", out var rows) || rows.ValueKind != JsonValueKind.Array) return servers;

        foreach (var row in rows.EnumerateArray())
        {
            if (servers.Count >= ServerAddresses.MaxServers) break;
            if (ReadEntry(row) is { } entry) servers.Add(entry);
        }

        return servers;
    }

    /// <summary>
    /// One row of the list; null when it names no server a join can reach.
    /// </summary>
    static ServerEntry? ReadEntry(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) return null;

        string host = Text(row, "host");
        int port = Number(row, "port");
        bool reachable = IPAddress.TryParse(host, out var address) && ServerAddresses.Public(address) && port is > 0 and < 65536;
        if (!reachable) return null;

        bool passwordRequired = row.TryGetProperty("passwordRequired", out var pw) && pw.ValueKind == JsonValueKind.True;
        var info = new ServerInfo(ServerText.CleanName(Text(row, "name")), ServerText.CleanToken(Text(row, "version"), MaxToken),
            Number(row, "protocol"), ServerText.CleanToken(Text(row, "mode"), MaxToken), Number(row, "players"), Number(row, "maxPlayers"),
            ServerText.CleanToken(Text(row, "modsHash"), MaxToken), Number(row, "modCount"))
        {
            PasswordRequired = passwordRequired,
        };
        return new ServerEntry(address!.ToString(), port, info) { PublicHost = ServerAddresses.DnsName(Text(row, "publicHost")) };
    }

    /// <summary>
    /// The text of <paramref name="row"/>'s <paramref name="name"/>; empty when it has none.
    /// </summary>
    static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>
    /// The whole number of <paramref name="row"/>'s <paramref name="name"/>, never negative; 0 when it has none.
    /// </summary>
    static int Number(JsonElement row, string name)
    {
        bool found = row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number;
        return found && value.TryGetInt32(out int number) ? Math.Max(0, number) : 0;
    }

    #endregion

    #region Listing a server

    /// <summary>
    /// An HTTP client that reaches the service over IPv4 only: the service lists a server under the address its request came from, and a UDP
    /// listener is IPv4 (docs/replication.md "UDP transport").
    /// </summary>
    public static HttpClient NewAnnounceClient() =>
        new(new SocketsHttpHandler { ConnectCallback = ConnectOverIpv4 }) { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// Asks the service to list the server of this machine's public address and UDP <paramref name="port"/>, and again each
    /// <see cref="AnnounceSeconds"/> to stay listed: the service asks the server what it is (<see cref="ServerQuery"/>) and lists what it answered.
    /// Throws as <see cref="FetchAsync"/> does when the service cannot be reached or refuses the request.
    /// </summary>
    public static Task<ListingAnswer> AnnounceAsync(HttpClient http, int port, CancellationToken cancel = default) =>
        AnnounceAsync(http, port, null, cancel);

    /// <summary>
    /// Requests an optional DNS name alongside the observed public IP. Only normalized DNS characters enter the JSON.
    /// </summary>
    public static async Task<ListingAnswer> AnnounceAsync(HttpClient http, int port, string? publicHost, CancellationToken cancel)
    {
        string field = ServerAddresses.DnsName(publicHost) is { } name ? ",\"publicHost\":\"" + name + "\"" : "";
        string body = "{\"port\":" + port.ToString(CultureInfo.InvariantCulture) + field + "}";
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(Endpoint, content, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
        var root = document.RootElement;
        bool listed = root.TryGetProperty("listed", out var value) && value.ValueKind == JsonValueKind.True;
        return listed ? new(true, Text(root, "address"), null) : new(false, null, ServerText.CleanToken(Text(root, "reason"), MaxToken));
    }

    /// <summary>
    /// Takes the server of this machine's public address and <paramref name="port"/> off the list (a server that stops).
    /// </summary>
    public static async Task WithdrawAsync(HttpClient http, int port, CancellationToken cancel = default)
    {
        using var response = await http.DeleteAsync($"{Endpoint}/{port.ToString(CultureInfo.InvariantCulture)}", cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Connects to the service's IPv4 address.
    /// </summary>
    static async ValueTask<Stream> ConnectOverIpv4(SocketsHttpConnectionContext context, CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, cancel).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    #endregion
}
