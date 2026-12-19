using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Meitou.Online;

namespace Meitou.Services;

/// <summary>
/// A server's request to be listed: the UDP port it is reached on. Its address is the request's.
/// </summary>
sealed record ServerAnnounce(int Port);

/// <summary>
/// The answer to <see cref="ServerAnnounce"/>: whether the server is listed, under which address, or why not (<c>unreachable</c>, <c>ipv6</c>,
/// <c>blocked</c>, <c>full</c>).
/// </summary>
sealed record ServerListed(bool Listed, string? Address, string? Reason);

/// <summary>
/// One server of <c>GET /servers</c>: where it is and what it answered last.
/// </summary>
sealed record ServerRow(
    string Host, int Port, string Name, string Version, int Protocol, string Mode, int Players, int MaxPlayers, string ModsHash, int ModCount);

/// <summary>
/// <c>GET /servers</c>.
/// </summary>
sealed record ServerListBody(List<ServerRow> Servers);

/// <summary>
/// The answer to blocking an address: how many of its servers left the list.
/// </summary>
sealed record ServersBlocked(int Removed);

/// <summary>
/// The public server list (docs/replication.md "Server list"), kept in memory: a server is listed under the address its request came from once
/// it answered the service's own question on its UDP port (<see cref="ServerPing"/>), with what it answered, and stays while it asks again.
/// Nothing a request's body says of the server is believed but the port.
/// </summary>
sealed class Servers(Store store, ILogger<Servers> log)
{
    #region State

    /// <summary>
    /// How long a server stays listed after its last answered request: three of its requests (<c>ServerList.AnnounceSeconds</c>).
    /// </summary>
    static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);

    /// <summary>
    /// How long the service waits for a server's answer, each time it asks.
    /// </summary>
    static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// How long the list's JSON is served before it is built again.
    /// </summary>
    static readonly TimeSpan ListAge = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How often the service asks a server before it calls it unreachable.
    /// </summary>
    const int Questions = 2;

    /// <summary>
    /// The most servers listed under one address.
    /// </summary>
    const int MaxPerAddress = 8;

    /// <summary>
    /// The listed servers, each with when it answered last.
    /// </summary>
    readonly ConcurrentDictionary<(string Host, int Port), (ServerInfo Info, DateTimeOffset At)> _listed = new();

    /// <summary>
    /// The addresses kept off the list (the store's, read at the start).
    /// </summary>
    readonly ConcurrentDictionary<string, bool> _blocked = new();

    /// <summary>
    /// The list's JSON as built last, and when; a server taken off the list (its own stop, a block) empties it, so the next reader builds it
    /// again.
    /// </summary>
    (byte[] Json, DateTimeOffset At) _built = ([], DateTimeOffset.MinValue);

    #endregion

    #region Listing

    /// <summary>
    /// Lists the server at <paramref name="ip"/> (the request's address) and UDP <paramref name="port"/> when it answers the service's question,
    /// with what it answered; a listed server that no longer answers leaves the list.
    /// </summary>
    public async Task<ServerListed> Announce(string ip, int port, CancellationToken cancel)
    {
        if (Ipv4(ip) is not { } address) return new(false, null, "ipv6");

        string host = address.ToString();
        if (_blocked.ContainsKey(host)) return new(false, null, "blocked");
        if (!_listed.ContainsKey((host, port)) && Live().Count(s => s.Key.Host == host) >= MaxPerAddress) return new(false, null, "full");

        if (await ServerPing.AskAsync(new IPEndPoint(address, port), AnswerWait, Questions, cancel) is not { } answer)
        {
            _listed.TryRemove((host, port), out _);
            return new(false, null, "unreachable");
        }

        if (_listed.TryAdd((host, port), (answer.Info, DateTimeOffset.UtcNow))) log.LogInformation("Listed {Host}:{Port}", host, port);
        else _listed[(host, port)] = (answer.Info, DateTimeOffset.UtcNow);

        return new(true, $"{host}:{port}", null);
    }

    /// <summary>
    /// Takes the server at <paramref name="ip"/> and <paramref name="port"/> off the list (the request comes from the server's own address).
    /// </summary>
    public void Withdraw(string ip, int port)
    {
        if (Ipv4(ip) is { } address && _listed.TryRemove((address.ToString(), port), out _)) _built = ([], DateTimeOffset.MinValue);
    }

    /// <summary>
    /// The list as JSON (<see cref="ServerListBody"/>), the servers with the most players first; built at most every <see cref="ListAge"/>.
    /// </summary>
    public byte[] List()
    {
        var built = _built;
        var now = DateTimeOffset.UtcNow;
        if (now - built.At < ListAge) return built.Json;

        var rows = Live()
            .OrderByDescending(s => s.Value.Info.Players)
            .ThenBy(s => s.Value.Info.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => Row(s.Key.Host, s.Key.Port, s.Value.Info))
            .ToList();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new ServerListBody(rows), ServicesJson.Default.ServerListBody);
        _built = (json, now);
        return json;
    }

    /// <summary>
    /// The servers still listed; those not heard from for <see cref="Lifetime"/> leave the list here.
    /// </summary>
    List<KeyValuePair<(string Host, int Port), (ServerInfo Info, DateTimeOffset At)>> Live()
    {
        var oldest = DateTimeOffset.UtcNow - Lifetime;
        foreach (var server in _listed)
        {
            if (server.Value.At < oldest) _listed.TryRemove(server);
        }

        return [.. _listed];
    }

    /// <summary>
    /// A server's row of the list.
    /// </summary>
    static ServerRow Row(string host, int port, ServerInfo info) =>
        new(host, port, info.Name, info.Version, info.Protocol, info.Mode, info.Players, info.MaxPlayers, info.ModsHash, info.ModCount);

    /// <summary>
    /// <paramref name="ip"/> as an IPv4 address (an IPv4-mapped IPv6 one as its IPv4 address); null for anything else: a UDP listener is IPv4.
    /// </summary>
    static IPAddress? Ipv4(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address)) return null;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        return address.AddressFamily == AddressFamily.InterNetwork ? address : null;
    }

    #endregion

    #region Blocking

    /// <summary>
    /// Reads the blocked addresses from the store, at the start.
    /// </summary>
    public async Task LoadBlocked()
    {
        foreach (string ip in await store.BlockedServers()) _blocked[ip] = true;
    }

    /// <summary>
    /// Keeps <paramref name="ip"/> off the list from now on and removes its servers; how many left, null when it is no IPv4 address.
    /// </summary>
    public async Task<int?> Block(string ip)
    {
        if (Ipv4(ip) is not { } address) return null;

        string host = address.ToString();
        await store.BlockServer(host);
        _blocked[host] = true;

        int removed = 0;
        foreach (var server in _listed.Where(s => s.Key.Host == host))
        {
            if (_listed.TryRemove(server)) removed++;
        }

        _built = ([], DateTimeOffset.MinValue);
        log.LogInformation("Blocked {Host}, {Removed} servers removed", host, removed);
        return removed;
    }

    /// <summary>
    /// Lets <paramref name="ip"/> on the list again; false when it was not blocked.
    /// </summary>
    public async Task<bool> Unblock(string ip)
    {
        if (Ipv4(ip) is not { } address) return false;

        _blocked.TryRemove(address.ToString(), out _);
        return await store.UnblockServer(address.ToString());
    }

    #endregion
}
