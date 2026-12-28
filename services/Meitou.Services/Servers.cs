using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Meitou.Online;

namespace Meitou.Services;

/// <summary>
/// The public UDP port and optional DNS name. The source IP always comes from the request.
/// </summary>
sealed record ServerAnnounce(int Port, string? PublicHost = null);

/// <summary>
/// The answer to <see cref="ServerAnnounce"/>: whether the server is listed, under which address, or why not (<c>unreachable</c>, <c>ipv6</c>,
/// <c>blocked</c>, <c>full</c>).
/// </summary>
sealed record ServerListed(bool Listed, string? Address, string? Reason);

/// <summary>
/// One server of <c>GET /servers</c>: where it is and what it answered last.
/// </summary>
sealed record ServerRow(
    string Host, int Port, string Name, string Version, int Protocol, string Mode, int Players, int MaxPlayers, string ModsHash, int ModCount,
    string? PublicHost);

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
/// A DNS name is optional and must resolve exclusively to the address that sent the request.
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
    /// Serializes capacity checks with listing changes and cache invalidation. Never held across a network request.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Bounds simultaneous UDP sockets even for requests from many addresses.
    /// </summary>
    readonly SemaphoreSlim _probes = new(64, 64);

    /// <summary>
    /// The listed servers, each with when it answered last.
    /// </summary>
    readonly Dictionary<(string Host, int Port), (ServerInfo Info, string? PublicHost, DateTimeOffset At)> _listed = new();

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
    public async Task<ServerListed> Announce(string ip, int port, string? publicHost, CancellationToken cancel)
    {
        if (Ipv4(ip) is not { } address) return new(false, null, "ipv6");

        if (!ServerAddresses.Public(address)) return new(false, null, "blocked");

        string host = address.ToString();
        lock (_gate)
        {
            if (Refusal(host, port) is { } reason) return new(false, null, reason);
        }

        if (!_probes.Wait(0)) return new(false, null, "full");

        ServerAnswer? answer;
        string? verified;
        try
        {
            answer = await ServerPing.AskAsync(new IPEndPoint(address, port), AnswerWait, Questions, cancel);
            verified = answer is null ? null : await VerifyName(publicHost, address, cancel);
        }
        finally
        {
            _probes.Release();
        }

        return Record(host, port, answer, verified);
    }

    /// <summary>
    /// Only resolve names for responsive public servers. A missing, ambiguous or stale A record leaves a working IPv4 listing.
    /// The final dot prevents local search suffixes from changing the name under verification.
    /// </summary>
    static async Task<string?> VerifyName(string? publicHost, IPAddress source, CancellationToken cancel)
    {
        if (ServerAddresses.DnsName(publicHost) is not { } name) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(AnswerWait);
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(name + ".", AddressFamily.InterNetwork, timeout.Token);
            return addresses.Length > 0 && addresses.All(source.Equals) ? name : null;
        }
        catch (SocketException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Rechecks capacity and blocks after the probe, when other announcements may have finished first.
    /// </summary>
    ServerListed Record(string host, int port, ServerAnswer? answer, string? publicHost)
    {
        lock (_gate)
        {
            if (answer is null)
            {
                _listed.Remove((host, port));
                return new(false, null, "unreachable");
            }

            if (Refusal(host, port) is { } reason) return new(false, null, reason);

            if (!_listed.ContainsKey((host, port))) log.LogInformation("Listed {Host}:{Port}", host, port);
            if (publicHost is not null) ClearPreviousName(publicHost, host, port);
            _listed[(host, port)] = (answer.Info, publicHost, DateTimeOffset.UtcNow);

            return new(true, $"{publicHost ?? host}:{port}", null);
        }
    }

    /// <summary>
    /// During an IP migration the previous address may still be listed for three minutes. Keep its IP row distinct.
    /// </summary>
    void ClearPreviousName(string name, string host, int port)
    {
        foreach (var (key, value) in _listed)
        {
            if (key.Port != port || key.Host == host || value.PublicHost != name) continue;

            _listed[key] = (value.Info, null, value.At);
        }
    }

    /// <summary>
    /// Why an announcement is refused. A refresh needs no new slot.
    /// </summary>
    string? Refusal(string host, int port)
    {
        if (_blocked.ContainsKey(host)) return "blocked";
        if (_listed.ContainsKey((host, port))) return null;

        Expire();
        if (_listed.Count >= ServerAddresses.MaxServers) return "full";

        return _listed.Keys.Count(key => key.Host == host) >= MaxPerAddress ? "full" : null;
    }

    /// <summary>
    /// Takes the server at <paramref name="ip"/> and <paramref name="port"/> off the list (the request comes from the server's own address).
    /// </summary>
    public void Withdraw(string ip, int port)
    {
        if (Ipv4(ip) is not { } address) return;

        lock (_gate)
        {
            if (_listed.Remove((address.ToString(), port))) _built = ([], DateTimeOffset.MinValue);
        }
    }

    /// <summary>
    /// The list as JSON (<see cref="ServerListBody"/>), the servers with the most players first; built at most every <see cref="ListAge"/>.
    /// </summary>
    public byte[] List()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _built.At < ListAge) return _built.Json;

            Expire();
            var rows = _listed
                .OrderByDescending(s => s.Value.Info.Players)
                .ThenBy(s => s.Value.Info.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => Row(s.Key.Host, s.Key.Port, s.Value.Info, s.Value.PublicHost))
                .ToList();
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(new ServerListBody(rows), ServicesJson.Default.ServerListBody);
            _built = (json, now);

            return json;
        }
    }

    /// <summary>
    /// Frees slots whose last answer is older than the listing lifetime.
    /// </summary>
    void Expire()
    {
        var oldest = DateTimeOffset.UtcNow - Lifetime;
        foreach (var server in _listed)
        {
            if (server.Value.At < oldest) _listed.Remove(server.Key);
        }
    }

    /// <summary>
    /// A server's row of the list.
    /// </summary>
    static ServerRow Row(string host, int port, ServerInfo info, string? publicHost) =>
        new(host, port, info.Name, info.Version, info.Protocol, info.Mode, info.Players, info.MaxPlayers, info.ModsHash, info.ModCount, publicHost);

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
        lock (_gate)
        {
            foreach (var key in _listed.Keys)
            {
                if (key.Host == host && _listed.Remove(key)) removed++;
            }

            _built = ([], DateTimeOffset.MinValue);
        }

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
