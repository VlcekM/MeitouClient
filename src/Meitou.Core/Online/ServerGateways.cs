using System.Net;

namespace Meitou.Online;

/// <summary>
/// The gateways of one run of a server browser (docs/replication.md "Server list"): where a listed server's DNS name leads from here when that is
/// not the address the directory verified, as with DNS that answers by region. A name is its operator's to point anywhere, so an address is
/// refused when it is not public or is a listed server's own, and it counts only when what answers there is the server the directory describes.
/// </summary>
/// <param name="servers">The servers of the list.</param>
/// <param name="answerWait">How long each question waits for its answer.</param>
/// <param name="questions">How often a gateway is asked; finding and asking one never takes longer than so many waits.</param>
sealed class ServerGateways(IReadOnlyList<ServerEntry> servers, TimeSpan answerWait, int questions)
{
    /// <summary>
    /// Guards <see cref="_asked"/>: the servers are asked side by side.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The endpoints the directory verified: no other server's name leads to one of them.
    /// </summary>
    readonly HashSet<string> _listed = [.. servers.Select(server => server.Endpoint)];

    /// <summary>
    /// The one question to each gateway of this run by its address and port, shared by every listing whose name leads there: none can take it
    /// from another, and more listings send it no more traffic.
    /// </summary>
    readonly Dictionary<(string Host, int Port), Task<ServerAnswer?>> _asked = [];

    /// <summary>
    /// <paramref name="entry"/> with the gateway an earlier run found for it, for a join before this run has its answer; without one that is a
    /// listed server's address now.
    /// </summary>
    public ServerEntry Recall(ServerEntry entry, IReadOnlyList<ScannedServer> earlier)
    {
        var known = earlier.FirstOrDefault(server => server.Entry.Gateway is not null && server.Entry.Endpoint == entry.Endpoint
            && server.Entry.PublicHost == entry.PublicHost)?.Entry;

        return known is null || _listed.Contains(known.JoinEndpoint) ? entry : entry with { Gateway = known.Gateway };
    }

    /// <summary>
    /// The gateway of <paramref name="entry"/> from here and its answer; null when it has none, or none that answers as this server. The official
    /// server keeps its verified address.
    /// </summary>
    public async Task<(string Host, ServerAnswer Answer)?> AskAsync(ServerEntry entry, CancellationToken cancel)
    {
        if (entry.PublicHost is not { } name || entry.IsOfficial) return null;

        try
        {
            return await FindAsync(name, entry, cancel).WaitAsync(answerWait * questions, cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves <paramref name="name"/> and asks the first address it gives, as a direct connection to the name takes it.
    /// </summary>
    async Task<(string Host, ServerAnswer Answer)?> FindAsync(string name, ServerEntry entry, CancellationToken cancel)
    {
        var addresses = await ServerAddresses.ResolveAsync(name, answerWait, cancel).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(address => address.ToString() == entry.Host)) return null;

        var gateway = addresses[0];
        if (!ServerAddresses.Public(gateway) || Question(gateway, entry.Port, cancel) is not { } question) return null;

        var answer = await question.ConfigureAwait(false);
        return answer is not null && Describes(entry.Info, answer.Info) ? (gateway.ToString(), answer) : null;
    }

    /// <summary>
    /// The question to the gateway at <paramref name="address"/> and <paramref name="port"/>, asked by the first listing that leads there; null
    /// for a listed server's own endpoint, and past <see cref="ServerAddresses.MaxPerAddress"/> ports of one address.
    /// </summary>
    Task<ServerAnswer?>? Question(IPAddress address, int port, CancellationToken cancel)
    {
        string host = address.ToString();
        if (_listed.Contains($"{host}:{port}")) return null;

        lock (_gate)
        {
            if (_asked.TryGetValue((host, port), out var asked)) return asked;
            if (_asked.Keys.Count(key => key.Host == host) >= ServerAddresses.MaxPerAddress) return null;

            return _asked[(host, port)] = ServerPing.AskAsync(new IPEndPoint(address, port), answerWait, questions, cancel);
        }
    }

    /// <summary>
    /// Whether <paramref name="answer"/> is of the server the directory asked as <paramref name="listed"/>: its name, build, protocol, mode and
    /// mods, which stay while a server runs.
    /// </summary>
    static bool Describes(ServerInfo listed, ServerInfo answer) =>
        listed.Name == answer.Name
        && listed.Version == answer.Version
        && listed.Protocol == answer.Protocol
        && listed.Mode == answer.Mode
        && listed.ModsHash == answer.ModsHash;
}
