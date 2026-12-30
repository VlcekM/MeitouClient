using System.Globalization;
using System.Net;
using System.Text.Json;
using Meitou.Localisation;

namespace Meitou.Online;

/// <summary>
/// Which column a server browser sorts by.
/// </summary>
public enum ServerSortColumn
{
    /// <summary>
    /// The browser's default order: favorites, joinable, most players, lowest ping, name.
    /// </summary>
    Default,

    /// <summary>
    /// Server name.
    /// </summary>
    Name,

    /// <summary>
    /// Connected player count.
    /// </summary>
    Players,

    /// <summary>
    /// Game mode.
    /// </summary>
    Mode,

    /// <summary>
    /// Loaded mod count.
    /// </summary>
    Mods,

    /// <summary>
    /// Server build / version.
    /// </summary>
    Version,

    /// <summary>
    /// When the player last joined the server.
    /// </summary>
    LastJoined,

    /// <summary>
    /// Round-trip ping in milliseconds.
    /// </summary>
    Ping,
}

/// <summary>
/// A server browser's active sort column and direction.
/// </summary>
/// <param name="Column">The sorted column (<see cref="ServerSortColumn.Default"/> for the default order).</param>
/// <param name="Ascending">True for ascending order, false for descending.</param>
public sealed record ServerSort(ServerSortColumn Column, bool Ascending)
{
    /// <summary>
    /// The default sort order.
    /// </summary>
    public static readonly ServerSort None = new(ServerSortColumn.Default, false);

    /// <summary>
    /// Clicking <paramref name="column"/>: reverses direction when already active, otherwise switches to it with its natural default direction.
    /// </summary>
    public static ServerSort Toggle(ServerSort current, ServerSortColumn column)
    {
        if (current.Column == column) return new(column, !current.Ascending);

        bool ascending = column is not (ServerSortColumn.Players or ServerSortColumn.LastJoined);
        return new(column, ascending);
    }
}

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
    /// The tooltip for the community server shield, translated by each browser in its own language.
    /// </summary>
    public static readonly string OfficialTooltip = Loc.Mark("This is the official Meitou Community Server");

    /// <summary>
    /// Whether the shield is shown (<see cref="ServerEntry.IsOfficial"/>).
    /// </summary>
    public bool IsOfficial => Entry.IsOfficial;

    /// <summary>
    /// The name and advertised DNS address as shown in both browsers.
    /// </summary>
    public string DisplayName => Entry.PublicHost is null ? Info.Name : string.Concat(Info.Name, "  (", Entry.Address, ")");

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
    /// Both browsers bound the directory request even when their HTTP client allows unlimited download time.
    /// </summary>
    static readonly TimeSpan DirectoryTimeout = TimeSpan.FromSeconds(15);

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
            var entries = await FetchDirectory(run.Token).ConfigureAwait(false);
            var gateways = new ServerGateways(entries, AnswerWait, Questions);
            var earlier = Servers;
            Publish(run, [.. entries.Select(entry => new ScannedServer(gateways.Recall(entry, earlier), entry.Info, ScannedServer.NotAsked))]);

            var options = new ParallelOptions { MaxDegreeOfParallelism = AskedAtOnce, CancellationToken = run.Token };
            await Parallel.ForEachAsync(Enumerable.Range(0, entries.Count), options,
                (index, cancel) => Ask(run, entries[index], index, gateways, cancel)).ConfigureAwait(false);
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
    /// Limit just the HTTP request. The individual server pings have their own deadlines.
    /// </summary>
    async Task<IReadOnlyList<ServerEntry>> FetchDirectory(CancellationToken cancel)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        request.CancelAfter(DirectoryTimeout);

        return await ServerList.FetchAsync(http, request.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the server of <paramref name="entry"/> what it is and puts its answer, or that none came, at <paramref name="index"/>. The
    /// address the directory verified and the gateway its name leads to from here are asked side by side; a gateway that answers is the way in.
    /// </summary>
    async ValueTask Ask(CancellationTokenSource run, ServerEntry entry, int index, ServerGateways gateways, CancellationToken cancel)
    {
        var address = new IPEndPoint(IPAddress.Parse(entry.Host), entry.Port);
        using var directCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var direct = ServerPing.AskAsync(address, AnswerWait, Questions, directCancel.Token);
        var gateway = await gateways.AskAsync(entry, cancel).ConfigureAwait(false);

        ServerAnswer? answer;
        if (gateway is { } found)
        {
            await directCancel.CancelAsync().ConfigureAwait(false);
            answer = found.Answer;
            try
            {
                await direct.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
            }
        }
        else
        {
            answer = await direct.ConfigureAwait(false);
        }

        entry = entry with { Gateway = gateway?.Host };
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
        Arrange(servers, search, hideFull, hideOthers, joinable, favoritesOnly: false, _ => false, _ => null, ServerSort.None);

    /// <summary>
    /// <paramref name="servers"/> as a browser's rows, filtered by search, fullness, build compatibility and favorites, with favorites kept
    /// at the top and the rest ordered by <paramref name="sort"/> (or the default order when <see cref="ServerSortColumn.Default"/>).
    /// </summary>
    public static List<ScannedServer> Arrange(IReadOnlyList<ScannedServer> servers, string search, bool hideFull, bool hideOthers,
        Func<ScannedServer, bool> joinable, bool favoritesOnly, Func<ScannedServer, bool> isFavorite, Func<ScannedServer, DateTime?> lastJoinedUtc,
        ServerSort sort)
    {
        var filtered = servers.Where(server =>
            !(hideFull && server.IsFull)
            && !(hideOthers && !joinable(server))
            && (!favoritesOnly || isFavorite(server))
            && Matches(server, search));

        var ordered = filtered.OrderByDescending(isFavorite);
        ordered = sort.Column switch
        {
            ServerSortColumn.Name => sort.Ascending
                ? ordered.ThenBy(s => s.Info.Name, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenByDescending(s => s.Info.Name, StringComparer.OrdinalIgnoreCase),
            ServerSortColumn.Players => sort.Ascending
                ? ordered.ThenBy(s => s.Info.Players)
                : ordered.ThenByDescending(s => s.Info.Players),
            ServerSortColumn.Mode => sort.Ascending
                ? ordered.ThenBy(s => s.Info.Mode, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenByDescending(s => s.Info.Mode, StringComparer.OrdinalIgnoreCase),
            ServerSortColumn.Mods => sort.Ascending
                ? ordered.ThenBy(s => s.Info.ModCount)
                : ordered.ThenByDescending(s => s.Info.ModCount),
            ServerSortColumn.Version => sort.Ascending
                ? ordered.ThenBy(s => s.Info.Version, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenByDescending(s => s.Info.Version, StringComparer.OrdinalIgnoreCase),
            ServerSortColumn.LastJoined => sort.Ascending
                ? ordered.ThenByDescending(s => lastJoinedUtc(s).HasValue).ThenBy(s => lastJoinedUtc(s) ?? DateTime.MaxValue)
                : ordered.ThenByDescending(s => lastJoinedUtc(s).HasValue).ThenByDescending(s => lastJoinedUtc(s) ?? DateTime.MinValue),
            ServerSortColumn.Ping => sort.Ascending
                ? ordered.ThenBy(s => s.PingMs < 0).ThenBy(s => s.PingMs)
                : ordered.ThenBy(s => s.PingMs < 0).ThenByDescending(s => s.PingMs),
            _ => ordered
                .ThenByDescending(joinable)
                .ThenByDescending(s => s.Info.Players)
                .ThenBy(s => s.PingMs < 0 ? int.MaxValue : s.PingMs),
        };

        return [.. ordered.ThenBy(s => s.Info.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Whether <paramref name="server"/>'s name or address holds <paramref name="search"/> (any case); every server for an empty search.
    /// </summary>
    static bool Matches(ScannedServer server, string search) => search.Length == 0
        || server.Info.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || server.Entry.Address.Contains(search, StringComparison.OrdinalIgnoreCase)
        || server.Entry.Endpoint.Contains(search, StringComparison.OrdinalIgnoreCase);

    #endregion
}
