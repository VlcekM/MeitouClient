using System.Globalization;
using System.Net;
using System.Text.Json;
using Meitou.Localisation;

namespace Meitou.Online;

/// <summary>
/// A server as a server browser shows it: its entry of the public list, what it said of itself last (the list's copy until it answered the
/// browser's own question) and the round trip.
/// </summary>
/// <param name="Entry">The server's entry of the list.</param>
/// <param name="Info">What the server said of itself last.</param>
/// <param name="PingMs">The round trip in ms; <see cref="NotAsked"/> or <see cref="NoAnswer"/> without one.</param>
public sealed record ScannedServer(ServerEntry Entry, ServerInfo Info, int PingMs)
{
    /// <summary>
    /// The ping of a server not asked yet, and of one that did not answer.
    /// </summary>
    public const int NotAsked = -1, NoAnswer = -2;

    /// <summary>
    /// Whether the server has as many players as it seats.
    /// </summary>
    public bool IsFull => Info.MaxPlayers > 0 && Info.Players >= Info.MaxPlayers;

    /// <summary>
    /// The players connected, and the most the server seats when it has a limit: <c>3/8</c>, <c>3</c>.
    /// </summary>
    public string PlayersText
    {
        get
        {
            string players = Info.Players.ToString(CultureInfo.InvariantCulture);
            return Info.MaxPlayers > 0 ? $"{players}/{Info.MaxPlayers.ToString(CultureInfo.InvariantCulture)}" : players;
        }
    }

    /// <summary>
    /// The round trip in ms; dots while the server is asked, a dash when it did not answer.
    /// </summary>
    public string PingText => PingMs switch
    {
        NotAsked => "...",
        NoAnswer => "-",
        _ => PingMs.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The mode in English words, for the browser to translate; a mode this build does not know as the server wrote it.
    /// </summary>
    public string ModeCaption => Info.Mode switch
    {
        "coop" => Loc.Mark("Co-op"),
        "clans" => Loc.Mark("Clans"),
        _ => Info.Mode,
    };
}

/// <summary>
/// The public server list as a server browser gathers it (docs/replication.md "Server list"), the game's and the launcher's alike: a worker
/// reads the list from Meitou's service and asks every server what it is, a few at once, and the browser reads the servers gathered so far.
/// Nothing here blocks the caller.
/// </summary>
public sealed class ServerScan(HttpClient http)
{
    #region State

    /// <summary>
    /// How many servers are asked at once.
    /// </summary>
    const int AskedAtOnce = 24;

    /// <summary>
    /// How often a server is asked before it counts as not answering.
    /// </summary>
    const int Questions = 2;

    /// <summary>
    /// How long each question waits for its answer.
    /// </summary>
    static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// Guards the replacing of <see cref="_servers"/> by the workers that ask the servers.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The servers gathered by the run in progress, or the last one: replaced whole, never changed in place.
    /// </summary>
    ScannedServer[] _servers = [];

    /// <summary>
    /// The run in progress, or the last one; a newer run or <see cref="Stop"/> cancels it.
    /// </summary>
    volatile CancellationTokenSource? _run;

    /// <summary>
    /// Whether a run is reading the list or still asking servers.
    /// </summary>
    volatile bool _loading;

    /// <summary>
    /// Why the last run could not read the list; null when it could.
    /// </summary>
    volatile string? _failure;

    /// <summary>
    /// The servers gathered so far, in the list's order.
    /// </summary>
    public IReadOnlyList<ScannedServer> Servers => Volatile.Read(ref _servers);

    /// <summary>
    /// Whether a run is under way.
    /// </summary>
    public bool Loading => _loading;

    /// <summary>
    /// Whether a run was ever started.
    /// </summary>
    public bool Started => _run is not null;

    /// <summary>
    /// Why the last run could not read the list; null when it could.
    /// </summary>
    public string? Failure => _failure;

    #endregion

    #region Runs

    /// <summary>
    /// Starts a run: the list is read again and every server asked; a run under way is given up.
    /// </summary>
    public void Refresh()
    {
        _run?.Cancel();
        var run = new CancellationTokenSource();
        (_run, _loading, _failure) = (run, true, null);
        _ = Task.Run(() => Load(run));
    }

    /// <summary>
    /// Gives up a run under way (the browser closes); the servers gathered stay.
    /// </summary>
    public void Stop()
    {
        _run?.Cancel();
        _loading = false;
    }

    /// <summary>
    /// A run, on a worker: the list, then each server's own answer.
    /// </summary>
    async Task Load(CancellationTokenSource run)
    {
        try
        {
            var entries = await ServerList.FetchAsync(http, run.Token).ConfigureAwait(false);
            Publish(run, [.. entries.Select(entry => new ScannedServer(entry, entry.Info, ScannedServer.NotAsked))]);

            var options = new ParallelOptions { MaxDegreeOfParallelism = AskedAtOnce, CancellationToken = run.Token };
            await Parallel.ForEachAsync(Enumerable.Range(0, entries.Count), options, (index, cancel) => Ask(run, entries[index], index, cancel))
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !run.IsCancellationRequested))
        {
            if (_run == run) _failure = e.Message;
        }
        catch (OperationCanceledException)
        {
            // A newer run or the browser's close took over.
        }
        finally
        {
            if (_run == run) _loading = false;
        }
    }

    /// <summary>
    /// Asks the server of <paramref name="entry"/> what it is and puts its answer, or that none came, at <paramref name="index"/>.
    /// </summary>
    async ValueTask Ask(CancellationTokenSource run, ServerEntry entry, int index, CancellationToken cancel)
    {
        var address = new IPEndPoint(IPAddress.Parse(entry.Host), entry.Port);
        var answer = await ServerPing.AskAsync(address, AnswerWait, Questions, cancel).ConfigureAwait(false);
        var server = answer is null
            ? new ScannedServer(entry, entry.Info, ScannedServer.NoAnswer)
            : new ScannedServer(entry, answer.Info, answer.PingMs);

        lock (_gate)
        {
            if (_run != run) return;

            var servers = (ScannedServer[])_servers.Clone();
            servers[index] = server;
            Volatile.Write(ref _servers, servers);
        }
    }

    /// <summary>
    /// Shows <paramref name="servers"/> as the servers of <paramref name="run"/>, while it is the run in progress.
    /// </summary>
    void Publish(CancellationTokenSource run, ScannedServer[] servers)
    {
        lock (_gate)
        {
            if (_run == run) Volatile.Write(ref _servers, servers);
        }
    }

    #endregion

    #region Rows

    /// <summary>
    /// <paramref name="servers"/> as a browser's rows: those whose name or address holds <paramref name="search"/>, without the full ones
    /// (<paramref name="hideFull"/>) and those the browser's build cannot join (<paramref name="hideOthers"/>, by <paramref name="joinable"/>);
    /// the joinable first, then by players (most first), ping and name.
    /// </summary>
    public static List<ScannedServer> Arrange(IReadOnlyList<ScannedServer> servers, string search, bool hideFull, bool hideOthers,
        Func<ScannedServer, bool> joinable) =>
    [
        .. servers
            .Where(server => !(hideFull && server.IsFull) && !(hideOthers && !joinable(server)) && Matches(server, search))
            .OrderByDescending(joinable)
            .ThenByDescending(server => server.Info.Players)
            .ThenBy(server => server.PingMs < 0 ? int.MaxValue : server.PingMs)
            .ThenBy(server => server.Info.Name, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// Whether <paramref name="server"/>'s name or address holds <paramref name="search"/> (any case); every server for an empty search.
    /// </summary>
    static bool Matches(ScannedServer server, string search) => search.Length == 0
        || server.Info.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || server.Entry.Address.Contains(search, StringComparison.OrdinalIgnoreCase);

    #endregion
}
