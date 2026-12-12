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
    /// The server's admin password (<see cref="ServerHubHost.AdminPasswordVariable"/>); empty: the one in this game's environment, if any.
    /// </summary>
    public string AdminPassword { get; init; } = "";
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
    /// The server listens: this game is to leave for one that plays on it.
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
/// is taken or a save that does not load), and then starts this game again as the host's client (<see cref="GameRelaunch"/>) with the same token.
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
    static List<string> ServerArguments(HostGameRequest request)
    {
        List<string> args = ["--server", "--no-gpu", "--listen", request.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--player-mode", request.Mode, "--stop-with-host", .. HostTransports.ServerArguments(request.Transport)];
        if (request.SaveFolder is { } folder) args.AddRange(["--load", folder]);
        else args.AddRange(request.StartName is { Length: > 0 } start ? ["--new-game", start] : ["--new-game"]);

        if (GameRelaunch.ValueOf("--control-dir") is { } control) args.AddRange(["--control-dir", control + "-server"]);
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
            ["MEITOU_CONTROL_DIR"] = Environment.GetEnvironmentVariable("MEITOU_CONTROL_DIR") is { Length: > 0 } dir ? dir + "-server" : null,
        };

        if (request.AdminPassword.Length > 0) environment[ServerHubHost.AdminPasswordVariable] = request.AdminPassword;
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
    static void Kill(Process server)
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
    /// The server listens: starts this game again as the host's client (the token in its environment) and returns true; the caller ends this run.
    /// False (and the state failed) when the game could not start.
    /// </summary>
    public bool EnterGame()
    {
        var request = _request!;
        var environment = GameRelaunch.FromTitle();
        environment[ServerHubHost.HostTokenVariable] = _token;
        string[] connect = ["--connect", HostTransports.LocalAddress(request.Transport, request.Port), "--player-id", request.PlayerId];
        if (GameRelaunch.Start(connect, environment) is { } game)
        {
            game.Dispose();
            return true;
        }

        Fail(Loc.Tr("The game could not be started again."));
        Kill(_server!);
        return false;
    }

    #endregion
}
