using System.Text.Json;
using Meitou.Online;

namespace Meitou.Game.Host;

/// <summary>
/// Keeps a <c>--public</c> server on Meitou's public server list (<see cref="ServerList"/>, docs/replication.md "Server list"): a worker asks the
/// service to list the server's UDP port at once and every <see cref="ServerList.AnnounceSeconds"/> after, and takes it off the list when the
/// server stops. What the service answered is logged when it changes, and kept for the hosted game's player (<see cref="TakeNotice"/>).
/// </summary>
sealed class ServerListing : IDisposable
{
    /// <summary>
    /// How long a stopping server waits for the service to take it off the list.
    /// </summary>
    static readonly TimeSpan WithdrawWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// What the hosting player is told when the list service got no answer from the server ({1}: the port).
    /// </summary>
    static readonly string ClosedPortNotice =
        Loc.Mark("This server is not on the public server list: its UDP port {1} is not open to the internet. Forward it on your router.");

    /// <summary>
    /// The UDP port the server is reached on from the internet.
    /// </summary>
    readonly int _port;

    /// <summary>
    /// Optional hostname for the service to verify with each listing.
    /// </summary>
    readonly string? _publicHost;

    /// <summary>
    /// The link to the service, over IPv4.
    /// </summary>
    readonly HttpClient _http = ServerList.NewAnnounceClient();

    /// <summary>
    /// Ends the worker.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// The last state logged, so a state is logged once.
    /// </summary>
    string _logged = "";

    /// <summary>
    /// The last state the player was given a notice of, so a state that comes back (the service was away for a request) is not told again.
    /// </summary>
    string _told = "";

    /// <summary>
    /// Whether the service listed the server at the last request.
    /// </summary>
    volatile bool _listed;

    /// <summary>
    /// What to tell the hosted game's player, not yet taken.
    /// </summary>
    string? _notice;

    /// <summary>
    /// Starts listing the server reached on UDP <paramref name="port"/>.
    /// </summary>
    public ServerListing(int port) : this(port, null) { }

    /// <summary>
    /// Starts listing the UDP port with an optional hostname.
    /// </summary>
    public ServerListing(int port, string? publicHost)
    {
        _port = port;
        _publicHost = publicHost;
        _ = Task.Run(Run);
    }

    /// <summary>
    /// What the last change of the listing means for the player who hosts this server, once: that it is listed and where, or that its port is not
    /// open to the internet; null when nothing changed since the last call.
    /// </summary>
    public string? TakeNotice() => Interlocked.Exchange(ref _notice, null);

    /// <summary>
    /// The worker: a request now and one every <see cref="ServerList.AnnounceSeconds"/> until the server stops.
    /// </summary>
    async Task Run()
    {
        try
        {
            while (true)
            {
                await Announce().ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(ServerList.AnnounceSeconds), _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The server stops.
        }
    }

    /// <summary>
    /// One request to be listed; a service that cannot be reached is logged and asked again at the next one.
    /// </summary>
    async Task Announce()
    {
        try
        {
            Report(await ServerList.AnnounceAsync(_http, _port, _publicHost, _stop.Token).ConfigureAwait(false));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !_stop.IsCancellationRequested))
        {
            _listed = false;
            Log($"not listed: the list service cannot be reached ({e.Message})");
        }
    }

    /// <summary>
    /// Takes the service's <paramref name="answer"/>: the log line, and the notice for the player when the server became listed or unreachable.
    /// </summary>
    void Report(ListingAnswer answer)
    {
        _listed = answer.Listed;
        string state = answer.Listed ? $"listed as {answer.Address}" : $"not listed: {Reason(answer.Reason)}";
        bool tells = answer.Listed || answer.Reason == ServerList.Unreachable;
        if (!Log(state) || !tells || state == _told) return;

        _told = state;
        if (answer.Listed) _notice = Loc.Tr("This server is on the public server list as {1}.", answer.Address ?? "");
        else _notice = Loc.Tr(ClosedPortNotice, _port);
    }

    /// <summary>
    /// The service's <paramref name="reason"/> for not listing the server, for the log.
    /// </summary>
    string Reason(string? reason) => reason switch
    {
        ServerList.Unreachable => $"UDP port {_port} got no answer from the internet (forward it, or name the forwarded port with --public-port)",
        "ipv6" => "the list service saw an IPv6 address, and the server listens on IPv4",
        "blocked" => "the list service blocks this address",
        "full" => "this address has as many servers listed as the list allows",
        _ => reason ?? "no reason given",
    };

    /// <summary>
    /// Logs <paramref name="state"/> when it is not the one logged last; whether it did.
    /// </summary>
    bool Log(string state)
    {
        if (state == _logged) return false;

        _logged = state;
        Console.WriteLine($"listing   {state}");
        return true;
    }

    /// <summary>
    /// Stops the worker and, for a listed server, asks the service to take it off the list, waiting <see cref="WithdrawWait"/> at most.
    /// </summary>
    public void Dispose()
    {
        _stop.Cancel();
        if (_listed) Withdraw();

        _http.Dispose();
        _stop.Dispose();
    }

    /// <summary>
    /// The request to be taken off the list; a service that cannot be reached drops the server by itself a few minutes later.
    /// </summary>
    void Withdraw()
    {
        try
        {
            ServerList.WithdrawAsync(_http, _port).Wait(WithdrawWait);
        }
        catch (AggregateException)
        {
            // Not reached: the entry runs out.
        }
    }
}
