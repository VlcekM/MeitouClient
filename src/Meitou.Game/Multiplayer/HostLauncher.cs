using System.Diagnostics;
using System.Security.Cryptography;
using Meitou.Game.Host;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What a hosted game starts from.
/// </summary>
/// <param name="SaveFolder">The save folder the server loads; null: a new game.</param>
/// <param name="StartName">With no save: the new game's start (null: the default start).</param>
/// <param name="Port">The port the server listens on.</param>
/// <param name="Mode">The players' mode, <c>coop</c> or <c>clans</c>.</param>
/// <param name="Transport">The transport (<see cref="HostTransports"/>).</param>
/// <param name="PlayerId">The id the host plays as.</param>
public sealed record HostGameRequest(string? SaveFolder, string? StartName, int Port, string Mode, string Transport, string PlayerId)
{
    /// <summary>
    /// Suspend offline factions and protect their characters and buildings.
    /// </summary>
    public bool FreezeOffline { get; init; }

    /// <summary>
    /// Prevent hostile campaigns against offline factions.
    /// </summary>
    public bool NoOfflineRaids { get; init; }

    /// <summary>
    /// Let clients' cameras leave their squads (the server's <c>--no-camera-leash</c>); off: only admins' may.
    /// </summary>
    public bool FreeCamera { get; init; }

    /// <summary>
    /// A war needs both factions to declare it; factions not at war cannot attack or rob each other (<c>--mutual-war</c>).
    /// </summary>
    public bool MutualWar { get; init; }

    /// <summary>
    /// Blueprints and map items are read in place for the reader's faction and never move (docs/game/loot-recovery.md "Learn in place").
    /// </summary>
    public bool LearnInPlace { get; init; }

    /// <summary>
    /// How long picking and cutting locks take, as a multiple of the game's time (<c>--interaction-time</c>); 1: the game's.
    /// </summary>
    public float InteractionTime { get; init; } = 1;

    /// <summary>
    /// The private server greeting sent on each successful join.
    /// </summary>
    public string? Motd { get; init; }

    /// <summary>
    /// The server's admin password (<see cref="ServerHubHost.AdminPasswordVariable"/>); empty: the one in this game's environment, if any.
    /// </summary>
    public string AdminPassword { get; init; } = "";

    /// <summary>
    /// The server's join password (<see cref="ServerHubHost.ServerPasswordVariable"/>); empty: no password required to join.
    /// </summary>
    public string ServerPassword { get; init; } = "";

    /// <summary>
    /// The most players the server seats at once, the host among them (<c>--max-players</c>); 0: no limit.
    /// </summary>
    public int MaxPlayers { get; init; }

    /// <summary>
    /// Whether the server asks to be on the public server list (<c>--public</c>; a UDP server only).
    /// </summary>
    public bool Public { get; init; }

    /// <summary>
    /// The server's name in the server browser (<c>--server-name</c>); empty: the server's default.
    /// </summary>
    public string ServerName { get; init; } = "";

    /// <summary>
    /// Characters per player in a faction in Clans mode (<c>--characters-per-player</c>).
    /// </summary>
    public int CharactersPerPlayer { get; init; } = Simulation.ServerScaling.DefaultCharactersPerPlayer;

    /// <summary>
    /// Total character limit of the shared faction in Co-op mode (<c>--coop-faction-size</c>).
    /// </summary>
    public int CoopFactionSize { get; init; } = Simulation.ServerScaling.DefaultCoopMaxFactionSize;

    /// <summary>
    /// Maximum members in one squad in Clans and Co-op modes (<c>--coop-squad-size</c>).
    /// </summary>
    public int CoopSquadSize { get; init; } = Simulation.ServerScaling.DefaultCoopMaxSquadSize;

    /// <summary>
    /// Maximum squads a human faction may create in Clans and Co-op modes (<c>--coop-max-squads</c>).
    /// </summary>
    public int CoopMaxSquads { get; init; } = Simulation.ServerScaling.DefaultCoopMaxSquads;

    /// <summary>
    /// More server options, as the command line takes them: the Server rules list's (<see cref="ServerRules.Arguments"/>).
    /// </summary>
    public IReadOnlyList<string> RuleArguments { get; init; } = [];

    /// <summary>
    /// Per-world advanced difficulty arguments (<see cref="Title.NewGameSettings.ToArguments"/>), passed only when hosting a new game.
    /// </summary>
    public IReadOnlyList<string> WorldSettingArguments { get; init; } = [];
}

/// <summary>
/// Where <see cref="HostLauncher"/> is.
/// </summary>
public enum HostLaunchState
{
    /// <summary>
    /// Nothing started.
    /// </summary>
    Idle,

    /// <summary>
    /// The server process runs and loads the world; it does not listen yet.
    /// </summary>
    Starting,

    /// <summary>
    /// The server listens: this game is to join it (<see cref="HostLauncher.HandOver"/>).
    /// </summary>
    Ready,

    /// <summary>
    /// The server stopped before it listened, or never started (<see cref="HostLauncher.Failure"/> says why).
    /// </summary>
    Failed,
}

/// <summary>
/// Hosting from the title (docs/replication.md "Host and join"): starts the game's own executable as a server (<c>--server --no-gpu --listen</c>, a
/// host token in its environment and <c>--stop-with-host</c>, which ends it when the host's connection is gone), waits until it accepts connections
/// (a background watch of its log, so the window stays alive and the transport does not matter; it also notices the server stopping, for a port that
/// is taken or a save that does not load), and then hands the server over to this game, which joins it with the same token
/// (<see cref="ServerSessions"/>).
/// </summary>
sealed class HostLauncher
{
    #region State

    /// <summary>
    /// How long the server has to start listening (a large save with many mods loads for minutes).
    /// </summary>
    static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The log file name the server writes (this game holds log.txt).
    /// </summary>
    const string ServerLogName = "server.log";

    /// <summary>
    /// The server's log: next to the executable, like log.txt.
    /// </summary>
    static string ServerLogPath => Path.Combine(AppContext.BaseDirectory, ServerLogName);

    /// <summary>
    /// The server process.
    /// </summary>
    Process? _server;

    /// <summary>
    /// Stops the probe.
    /// </summary>
    CancellationTokenSource? _cancel;

    /// <summary>
    /// The request being started.
    /// </summary>
    HostGameRequest? _request;

    /// <summary>
    /// The host token of the session in the making.
    /// </summary>
    string _token = "";

    /// <summary>
    /// The <see cref="HostLaunchState"/> as a number, written by the probe's thread.
    /// </summary>
    int _state;

    /// <summary>
    /// The failure, written before <see cref="_state"/> becomes <see cref="HostLaunchState.Failed"/>.
    /// </summary>
    string _failure = "";

    /// <summary>
    /// The clock when the start began.
    /// </summary>
    long _startedAt;

    /// <summary>
    /// Where the launch is.
    /// </summary>
    public HostLaunchState State => (HostLaunchState)Volatile.Read(ref _state);

    /// <summary>
    /// Why the start failed (empty before).
    /// </summary>
    public string Failure => _failure;

    /// <summary>
    /// The seconds since the start began.
    /// </summary>
    public int Seconds => (int)Stopwatch.GetElapsedTime(_startedAt).TotalSeconds;

    #endregion

    #region Start

    /// <summary>
    /// Starts the server of <paramref name="request"/> (a new token for the session) and watches for it to listen.
    /// </summary>
    public void Start(HostGameRequest request)
    {
        Cancel();
        _request = request;
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _failure = "";
        _startedAt = Stopwatch.GetTimestamp();
        ForgetServerLog();
        _server = GameRelaunch.StartServer(ServerArguments(request), ServerEnvironment(request));
        if (_server is null)
        {
            Fail("The server could not be started.");
            return;
        }

        Volatile.Write(ref _state, (int)HostLaunchState.Starting);
        _cancel = new CancellationTokenSource();
        var (process, cancel) = (_server, _cancel.Token);
        _ = Task.Run(() => WatchAsync(process, cancel));
    }

    /// <summary>
    /// Deletes the server log of an earlier run, so a listening line in it is this run's (the log is kept across runs otherwise).
    /// </summary>
    static void ForgetServerLog()
    {
        try
        {
            File.Delete(ServerLogPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Stops what <see cref="Start"/> began: the server is ended and the state goes back to idle.
    /// </summary>
    public void Cancel()
    {
        _cancel?.Cancel();
        _cancel = null;
        if (_server is { HasExited: false } running) Kill(running);

        _server = null;
        Volatile.Write(ref _state, (int)HostLaunchState.Idle);
    }

    /// <summary>
    /// The server's command line for <paramref name="request"/>.
    /// </summary>
    internal static List<string> ServerArguments(HostGameRequest request)
    {
        List<string> args = ["--server", "--no-gpu", "--listen", request.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--player-mode", request.Mode, "--stop-with-host", .. HostTransports.ServerArguments(request.Transport)];
        if (request.MaxPlayers > 0) args.AddRange(["--max-players", request.MaxPlayers.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (request.CharactersPerPlayer != Simulation.ServerScaling.DefaultCharactersPerPlayer)
            args.AddRange(["--characters-per-player", request.CharactersPerPlayer.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (request.CoopFactionSize != Simulation.ServerScaling.DefaultCoopMaxFactionSize)
            args.AddRange(["--coop-faction-size", request.CoopFactionSize.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (request.CoopSquadSize != Simulation.ServerScaling.DefaultCoopMaxSquadSize)
            args.AddRange(["--coop-squad-size", request.CoopSquadSize.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (request.CoopMaxSquads != Simulation.ServerScaling.DefaultCoopMaxSquads)
            args.AddRange(["--coop-max-squads", request.CoopMaxSquads.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (request.FreezeOffline) args.Add("--freeze-offline");
        if (request.NoOfflineRaids) args.Add("--no-offline-raids");
        if (request.FreeCamera) args.Add("--no-camera-leash");
        if (request.MutualWar) args.Add("--mutual-war");
        if (request.LearnInPlace) args.Add("--learn-in-place");
        if (request.InteractionTime != 1)
            args.AddRange(["--interaction-time", request.InteractionTime.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(request.Motd)) args.AddRange(["--motd", request.Motd]);
        if (request.Public) args.Add("--public");
        if (request.ServerName.Length > 0) args.AddRange(["--server-name", request.ServerName]);
        args.AddRange(request.RuleArguments);

        if (request.SaveFolder is { } folder) args.AddRange(["--load", folder]);
        else
        {
            args.AddRange(request.StartName is { Length: > 0 } start ? ["--new-game", start] : ["--new-game"]);
            args.AddRange(request.WorldSettingArguments);
        }

        string? control = GameRelaunch.ValueOf("--control-port") ?? Environment.GetEnvironmentVariable("MEITOU_CONTROL_PORT");
        if (int.TryParse(control, out int port))
        {
            int serverPort = port is > 0 and < 65535 ? port + 1 : 0;
            args.AddRange(["--control-port", serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }

        return args;
    }

    /// <summary>
    /// The server's environment: the host token, its own log file, no control channel of this game's, and the request's admin password (without one
    /// the server inherits this game's).
    /// </summary>
    Dictionary<string, string?> ServerEnvironment(HostGameRequest request)
    {
        var environment = new Dictionary<string, string?>
        {
            [ServerHubHost.HostTokenVariable] = _token,
            [GameConsole.LogNameVariable] = ServerLogName,
            ["MEITOU_CONTROL_PORT"] = null,
        };

        Relaunch.ServerDefaults((name, value) => environment[name] = value);
        if (request.AdminPassword.Length > 0) environment[ServerHubHost.AdminPasswordVariable] = request.AdminPassword;
        if (request.ServerPassword.Length > 0) environment[ServerHubHost.ServerPasswordVariable] = request.ServerPassword;
        return environment;
    }

    #endregion

    #region Watching

    /// <summary>
    /// Until the server accepts a connection, stops, or the time is up: sets the state.
    /// </summary>
    async Task WatchAsync(Process server, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            if (server.HasExited)
            {
                Fail(Loc.Tr("The server stopped with exit code {1}; server.log says why.", server.ExitCode));
                return;
            }

            if (Listens())
            {
                Volatile.Write(ref _state, (int)HostLaunchState.Ready);
                return;
            }

            if (Stopwatch.GetElapsedTime(_startedAt) > StartTimeout)
            {
                Fail(Loc.Tr("The server did not start listening in time."));
                Kill(server);
                return;
            }

            await Task.Delay(500, cancel).ContinueWith(static _ => { }, CancellationToken.None);
        }
    }

    /// <summary>
    /// Whether the server has logged that its hub listens (the line <see cref="ServerHubHost"/> writes once the listener is open, whichever transport).
    /// </summary>
    static bool Listens()
    {
        try
        {
            using var file = new FileStream(ServerLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return reader.ReadToEnd().Contains(ServerHubHost.ListeningLine, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Records the failure and ends the start.
    /// </summary>
    void Fail(string reason)
    {
        _failure = reason;
        Volatile.Write(ref _state, (int)HostLaunchState.Failed);
    }

    /// <summary>
    /// Ends the server process and what it started.
    /// </summary>
    internal static void Kill(Process server)
    {
        try
        {
            server.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    #endregion

    #region Leave

    /// <summary>
    /// The server listens: hands it over with its token and request to this game, which joins it and ends it with the hosted game; the launcher goes
    /// back to idle without ending it.
    /// </summary>
    public (Process Server, string Token, HostGameRequest Request) HandOver()
    {
        var handed = (_server!, _token, _request!);
        _cancel?.Cancel();
        _cancel = null;
        _server = null;
        Volatile.Write(ref _state, (int)HostLaunchState.Idle);
        return handed;
    }

    #endregion
}
