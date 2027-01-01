using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Joining a server, playing on it and leaving it in this process (docs/replication.md "Host and join"). The window, the device, the game data and the
/// mods stay; under the loading screen the session is swapped, the title's world for the server's replica and back. One attempt at a time connects on
/// a worker and can be given up, a connection it makes after that being closed. The main menu, or a link that ends while the game plays, loads the
/// title's world again. A server this game started for its host (<see cref="HostLauncher"/>) is this game's: it ends with the hosted game, which
/// waits for it, so its port is free again on the title.
/// </summary>
sealed class ServerSessions(GameHost host) : IServerJoin
{
    /// <summary>
    /// The world settings of the server played on.
    /// </summary>
    internal ServerWorldSettings WorldSettings { get; } = new(host);

    #region Joining

    /// <summary>
    /// The attempt connecting: its cancellation, its work and the join it makes; null when none.
    /// </summary>
    (CancellationTokenSource Cancel, Task<ReplicaAttempt> Work, PlayedJoin Join)? _attempt;

    /// <summary>
    /// The epoch of the title's world the attempt started over (<see cref="ClientSession.Epoch"/>): entering drops that world, never another.
    /// </summary>
    long _attemptWorld;

    /// <summary>
    /// Why the last attempt failed, until the Multiplayer window takes it.
    /// </summary>
    string? _failure;

    /// <summary>
    /// Pending password prompt when a server refused a join because a password is required or wrong.
    /// </summary>
    (JoinRequest Request, string PlayerId, bool Wrong)? _passwordPrompt;

    /// <summary>
    /// Wait between automatic slot probes when a server refuses a join with "the server is full".
    /// </summary>
    static readonly TimeSpan FullRetryWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Current login queue status reported by the server for the active join attempt, or null when not queued.
    /// </summary>
    QueueStatus? _queueStatus;

    /// <summary>
    /// Clock when the active join first entered a server-side queue (0 when not queued yet).
    /// </summary>
    long _queueStartedAt;

    /// <summary>
    /// Client-side wait-for-slot queue when a server refused because it, or its login queue, is full; null when not retrying.
    /// </summary>
    (PlayedJoin Join, long StartedAt, long NextRetryAt, bool LoginQueue)? _fullQueue;

    /// <summary>
    /// Faithful UI message box currently showing the join queue; null when not shown.
    /// </summary>
    Title.FrontendScreens.Confirmation? _queueBox;

    /// <summary>
    /// Last queue state rendered into <see cref="_queueBox"/> so it updates only when visible values change.
    /// </summary>
    JoinQueueState? _shownQueueBox;

    /// <summary>
    /// Last queue status displayed in the reconnect dialog so it refreshes only when the position or reason changes.
    /// </summary>
    QueueStatus? _shownReconnectQueue;

    /// <inheritdoc/>
    public bool Connecting => _attempt is not null || _fullQueue is not null;

    /// <inheritdoc/>
    public QueueStatus? QueueStatus => Volatile.Read(ref _queueStatus);

    /// <inheritdoc/>
    public JoinQueueState? QueueState => BuildQueueState();

    /// <summary>
    /// Localised status line for a client waiting in the server's login queue.
    /// </summary>
    internal static string FormatQueue(QueueStatus queue) => queue.Reason switch
    {
        QueueReason.Full => Loc.Tr("In login queue: position {1} of {2} (server full)", queue.Position, queue.Total),
        QueueReason.Busy => Loc.Tr("In login queue: position {1} of {2} (server busy)", queue.Position, queue.Total),
        _ => Loc.Tr("In login queue: position {1} of {2}", queue.Position, queue.Total),
    };

    /// <summary>
    /// Formats whole queue wait seconds as <c>m:ss</c>.
    /// </summary>
    internal static string FormatElapsed(int seconds)
    {
        int clamped = Math.Max(0, seconds);
        return $"{clamped / 60}:{clamped % 60:00}";
    }

    /// <summary>
    /// Why the last attempt failed, until the Multiplayer window takes it (<see cref="TakeFailure"/>); null when it did not.
    /// </summary>
    internal string? LastFailure => _failure;

    /// <inheritdoc/>
    public bool Start(JoinRequest request, string playerId, string? serverPassword = null) =>
        StartAttempt(request, playerId, hostToken: null, serverPassword);

    /// <inheritdoc/>
    public void Cancel()
    {
        if (_reconnect is not null) return;   // the window's Cancel: a reconnect has a box of its own

        bool hadQueue = _fullQueue is not null;
        ClearQueueUi();
        if (!DropAttempt() && !hadQueue) return;

        EndHostedServer();
        Console.WriteLine("multiplayer  join cancelled");
    }

    /// <summary>
    /// Gives up the attempt that connects, its late connection closed; false when none runs.
    /// </summary>
    bool DropAttempt()
    {
        if (_attempt is not { } attempt) return false;

        _attempt = null;
        Volatile.Write(ref _queueStatus, null);
        Volatile.Write(ref _queueStartedAt, 0);
        attempt.Cancel.Cancel();
        attempt.Work.ContinueWith(_ => CloseLate(attempt.Cancel, attempt.Work), TaskScheduler.Default);
        return true;
    }

    /// <inheritdoc/>
    public string? TakeFailure()
    {
        string? failure = _failure;
        _failure = null;
        return failure;
    }

    /// <inheritdoc/>
    public (JoinRequest Request, string PlayerId, bool Wrong)? TakePasswordPrompt()
    {
        var prompt = _passwordPrompt;
        _passwordPrompt = null;
        return prompt;
    }

    /// <summary>
    /// Once a frame between ticks: the server's world settings; a reconnect's next attempt starts when due; an attempt that ended is taken once no
    /// load runs: its server entered, its mods offered to fix (<see cref="ModParityPrompt"/>) or its failure kept for the window (a reconnect's tries
    /// again or gives up). An attempt is given up when another world replaced the one it started over meanwhile (a new game or a save started), since
    /// entering would drop that game.
    /// </summary>
    internal void Step()
    {
        WorldSettings.Step();
        if (host.Transitions.ActiveSceneLoad is not null) return;
        if (_hostedEnded)
        {
            _hostedEnded = false;
            TakeHostedSave(atExit: false);
        }

        if (_saveFailure is { } failure && host.Player.Frontend.PendingConfirmation is null)
        {
            _saveFailure = null;
            host.Player.PlainMessageBox("MULTIPLAYER", failure);
        }

        StepReconnect();
        StepFriendJoin();
        StepFullQueue();
        SyncQueueUi();
        if (_attempt is null) return;
        if (host.Session.Epoch != _attemptWorld)
        {
            Cancel();
            return;
        }

        if (_attempt is not { Work.IsCompleted: true } attempt) return;

        _attempt = null;
        Volatile.Write(ref _queueStatus, null);
        long queueStarted = Volatile.Read(ref _queueStartedAt);
        Volatile.Write(ref _queueStartedAt, 0);
        attempt.Cancel.Dispose();
        var result = attempt.Work.IsCompletedSuccessfully
            ? attempt.Work.Result
            : new ReplicaAttempt(null, attempt.Work.Exception?.GetBaseException().Message, 3, null);
        if (result.Connection is { } connection)
        {
            ClearQueueUi();
            Enter(connection, result.Join, attempt.Join);
            return;
        }

        if (_reconnect is not null)
        {
            RetryFailed(result);
            return;
        }

        if (result.ServerFull)
        {
            long started = _fullQueue?.StartedAt ?? (queueStarted > 0 ? queueStarted : Stopwatch.GetTimestamp());
            _fullQueue = (attempt.Join, started, Due(FullRetryWait), result.LoginQueueFull);
            SyncQueueUi();
            return;
        }

        ClearQueueUi();
        EndHostedServer();
        if (result.Refusal is { } refusal) OfferModSync(refusal);
        else if (result.PasswordRefused)
            _passwordPrompt = (attempt.Join.Request, attempt.Join.PlayerId, result.RejectReason == HubProtocol.WrongPasswordRefusal);
        else _failure = Loc.Tr("Could not join the game: {1}", result.Failure ?? "?");

        LeavesServerMods();   // at once, while the reason is not yet the window's
    }

    /// <summary>
    /// The arguments of the title that starts once this run has ended, on the player's own mods (<see cref="LeavesServerMods"/>); null for none.
    /// </summary>
    internal string[]? TitleArguments { get; private set; }

    /// <summary>
    /// Whether this run ends because the join it was started for on a server's mods (<see cref="GameOptions.TitleOnServerMods"/>) was given up or
    /// failed for good: nothing of it connects, waits in a queue, asks the player or loads any more, however that came about (Cancel, Esc, a closed
    /// window, a refusal, no server). The title then starts again on the player's own mods, with the reason of a failure
    /// (<see cref="GameRelaunch.StartTitle"/>).
    /// </summary>
    internal bool LeavesServerMods()
    {
        if (TitleArguments is not null) return true;

        var game = host.GameOptions;
        if (!game.TitleOnServerMods || game.PendingJoin is not null || Connecting || ModParityPrompt.Busy) return false;
        if (host.Player.Frontend.PendingConfirmation is not null || host.Transitions.ActiveSceneLoad is not null) return false;
        if (_passwordPrompt is not null && host.Player.MultiplayerDialog.IsOpen) return false;

        TitleArguments = TakeFailure() is { } failure ? ["--title-notice", failure] : [];
        Console.WriteLine("multiplayer  the join ended on the server's mods: starting the title again on the player's own");
        host.Player.RaiseScreenAction(new("menu", "ExitGameButton", "exit"));
        return true;
    }

    /// <summary>
    /// Computes the live <see cref="JoinQueueState"/> for the active server-side queue or client-side full-server retry wait.
    /// </summary>
    JoinQueueState? BuildQueueState()
    {
        if (_reconnect is not null) return null;

        long now = Stopwatch.GetTimestamp();
        if (_attempt is { } attempt && QueueStatus is { } serverQueue)
        {
            long started = _fullQueue?.StartedAt ?? Volatile.Read(ref _queueStartedAt);
            int elapsed = started > 0 ? (int)Stopwatch.GetElapsedTime(started, now).TotalSeconds : 0;
            return new(attempt.Join.Request.Display, serverQueue, Math.Max(0, elapsed), 0, false);
        }

        if (_fullQueue is not { } full) return null;

        int waited = (int)Stopwatch.GetElapsedTime(full.StartedAt, now).TotalSeconds;
        int retryIn = _attempt is not null || now >= full.NextRetryAt
            ? 0
            : (int)Math.Ceiling((full.NextRetryAt - now) / (double)Stopwatch.Frequency);
        return new(full.Join.Request.Display, null, Math.Max(0, waited), retryIn, full.LoginQueue);
    }

    /// <summary>
    /// Launches the next slot probe when waiting in <see cref="_fullQueue"/> and its retry timer has elapsed.
    /// </summary>
    void StepFullQueue()
    {
        if (_fullQueue is not { } full) return;
        if (host.Session.Epoch != _attemptWorld)
        {
            Cancel();
            return;
        }

        if (_attempt is not null || Stopwatch.GetTimestamp() < full.NextRetryAt) return;

        Launch(full.Join);
    }

    /// <summary>
    /// Keeps the Faithful UI queue message box in sync with <see cref="QueueState"/> (Meitou UI renders <see cref="MeitouJoinQueueWindow"/> directly).
    /// </summary>
    void SyncQueueUi()
    {
        var state = QueueState;
        if (state is null || host.Player.UiMode == UiMode.Meitou)
        {
            CloseQueueBox();
            return;
        }

        if (state == _shownQueueBox && ReferenceEquals(host.Player.Frontend.PendingConfirmation, _queueBox)) return;

        _shownQueueBox = state;
        host.Player.PlainMessageBox("Server queue", FormatQueueBoxText(state.Value), CancelFromQueueBox, button: "Cancel");
        _queueBox = host.Player.Frontend.PendingConfirmation;
    }

    /// <summary>
    /// Cancels the queued join from the Faithful UI queue box and clears the Multiplayer window's connecting line.
    /// </summary>
    void CancelFromQueueBox()
    {
        Cancel();
        host.Player.MultiplayerDialog.ClearStatus();
    }

    /// <summary>
    /// Clears client-side full-server queue state and closes any open Faithful queue message box.
    /// </summary>
    void ClearQueueUi()
    {
        _fullQueue = null;
        Volatile.Write(ref _queueStartedAt, 0);
        CloseQueueBox();
    }

    /// <summary>
    /// Closes the Faithful UI queue message box when open. A run that ends before it has an interface (no usable GPU) never opened one.
    /// </summary>
    void CloseQueueBox()
    {
        _shownQueueBox = null;
        if (_queueBox is not { } box) return;

        _queueBox = null;
        host.Player.CloseMessageBox(box);
    }

    /// <summary>
    /// Builds the multi-line body text for the Faithful UI server join queue dialog.
    /// </summary>
    static string FormatQueueBoxText(JoinQueueState state)
    {
        string detail = state.ServerQueue is { } queue
            ? FormatQueue(queue)
            : state.RetryInSeconds > 0
            ? $"{state.Refusal}\n{Loc.Tr("Waiting for a slot (retrying in {1}s)...", state.RetryInSeconds)}"
            : $"{state.Refusal}\n{Loc.Tr("Checking for an open slot...")}";
        string waited = Loc.Tr("Time in queue: {1}", FormatElapsed(state.ElapsedSeconds));
        return $"{state.ServerDisplay}\n\n{detail}\n{waited}";
    }

    /// <summary>
    /// Starts an attempt on a worker; <paramref name="hostToken"/> goes only to this server: the token of the server this game started, else null.
    /// False, with the reason kept for the window, when an attempt cannot start now.
    /// </summary>
    bool StartAttempt(JoinRequest request, string playerId, string? hostToken, string? serverPassword = null)
    {
        if (!CanJoin())
        {
            _failure = Loc.Tr("Another join or a load is still running.");
            return false;
        }

        Launch(new(request, playerId, hostToken, serverPassword));
        return true;
    }

    /// <summary>
    /// Starts connecting on a worker to the server <paramref name="join"/> names, over the world in play.
    /// </summary>
    void Launch(PlayedJoin join)
    {
        var db = host.Scene.Database!;
        var (options, _) = GameOptions.Split([.. join.Request.Arguments, "--player-id", join.PlayerId]);
        options.NetImpairment = host.GameOptions.NetImpairment;
        options.JoinPassword = join.ServerPassword;
        var cancel = new CancellationTokenSource();
        var levels = host.SaveLevels;
        if (options.Join is { IsLobby: true }) SteamSession.StartOnlineLate(host.Install, host.GameOptions);   // the lobby and its transport

        Volatile.Write(ref _queueStatus, null);
        Volatile.Write(ref _queueStartedAt, 0);
        var work = Task.Run(() => Open(db, levels, options, join.HostToken, cancel.Token));
        (_attempt, _attemptWorld, _failure) = ((cancel, work, join), host.Session.Epoch, null);
        Console.WriteLine($"multiplayer  joining {join.Request.Display} as {join.PlayerId}{(join.HostToken is null ? "" : " (host)")}");
    }

    /// <summary>
    /// The attempt's work, on the worker: a Steam lobby resolved to its host, then the connection made and seated (<see cref="ReplicaStart.Open"/>).
    /// </summary>
    ReplicaAttempt Open(Data.GameDatabase db, WorldLevelData? levels, GameOptions options, string? hostToken, CancellationToken cancel)
    {
        if (ReplicaStart.ResolveLobby(options) is { } problem) return new(null, problem, 3, null);

        return ReplicaStart.Open(host.Install, db, Records(db, levels), options, hostToken, cancel, status =>
        {
            Volatile.Write(ref _queueStatus, status);
            if (status is not null && Volatile.Read(ref _queueStartedAt) == 0)
                Volatile.Write(ref _queueStartedAt, Stopwatch.GetTimestamp());
        });
    }

    /// <summary>
    /// Whether an attempt can start: none is connecting, the game shows the title over its own world (whose game a join may drop) and no load runs.
    /// </summary>
    bool CanJoin() => _attempt is null && _fullQueue is null && host.Replica is null && host.Player.TitleOpen
        && host.Transitions.ActiveSceneLoad is null && host.Scene.Database is not null;

    /// <summary>
    /// The records the server's frames name: the game data, then the level data's zone databases (the host's, read with the world, else read here).
    /// </summary>
    WorldRecords Records(Data.GameDatabase db, WorldLevelData? levels) => new(db, levels ?? WorldLevelData.Load(host.Install));

    /// <summary>
    /// Closes the connection of an attempt that was given up, once its work ended.
    /// </summary>
    static void CloseLate(CancellationTokenSource cancel, Task<ReplicaAttempt> work)
    {
        if (work.IsCompletedSuccessfully) work.Result.Connection?.Dispose();

        cancel.Dispose();
    }

    /// <summary>
    /// The server refused this game's mods: the window closes and the title offers to fix them (a sync or a mod switch starts the game again).
    /// </summary>
    void OfferModSync(ModParityRefusal refusal)
    {
        host.Player.MultiplayerDialog.Close();
        ModParityPrompt.Set(refusal, fromTitle: true);
    }

    #endregion

    #region Entering

    /// <summary>
    /// Whether the game plays on a server it joined from its own title (not one a <c>--connect</c> run started on).
    /// </summary>
    bool _joined;

    /// <summary>
    /// Shows the server <paramref name="connection"/> is seated on (joined as <paramref name="played"/>), under the loading screen: the navmesh's runtime
    /// state of the world in play cleared round the seat's characters (a reconnect's: where the camera looked), then the session swapped and
    /// <paramref name="join"/> shown to the friends.
    /// </summary>
    void Enter(ReplicaConnection connection, Meitou.Join.JoinTarget? join, PlayedJoin played)
    {
        host.Player.MultiplayerDialog.Close();
        host.Sound.AudioGameStarts();
        var reconnectFocus = _reconnect?.Focus;
        var focus = reconnectFocus ?? ReplicaStart.SeatLeader(connection.Latest!.Current)?.Position;
        Vector3? FocusNow() => focus ?? ReplicaStart.SeatLeader(connection.Latest!.Current)?.Position;
        host.Transitions.StartSceneLoad(host.Player.TitleOpen, null,
            SceneTransitions.Stage("navmesh", () => PrepareNavmesh(connection, FocusNow())),
            SceneTransitions.Stage("build", () =>
            {
                SwapToServer(connection, reconnectFocus, focus, played);
                ShareJoin(join);
                return null;
            }));
        host.Loader.Screen?.SetMultiplayerSlides(connection.Latest?.Current);
        host.Transitions.SkyArrival?.ClimbAtOnce();   // from the Meitou title the flight waits to be told, as a new game's does
    }

    /// <summary>
    /// Clears the navmesh's runtime state and the ground patches of the title's world and loads the zones round <paramref name="leader"/>; a load that
    /// fails before the swap puts them back and closes <paramref name="connection"/>.
    /// </summary>
    Task PrepareNavmesh(ReplicaConnection connection, Vector3? focus)
    {
        var load = host.Transitions.ActiveSceneLoad;
        if (load is not null) load.Rollback = connection.Dispose;

        var task = host.Saves.PrepareEmptyNavmesh(focus, out var rollback);
        if (load is not null)
        {
            load.Rollback = () =>
            {
                host.Saves.RestoreNavmesh(rollback);
                connection.Dispose();
            };
        }

        return task;
    }

    /// <summary>
    /// The swap: the replica session over <paramref name="connection"/> in place of the world in play, the host's world state dropped, the camera on
    /// <paramref name="reconnectFocus"/> (where a reconnect's camera looked), else the seat's leader in the latest snapshot (or
    /// <paramref name="focus"/>), else kept at the current view until the seat's characters arrive.
    /// </summary>
    void SwapToServer(ReplicaConnection connection, Vector3? reconnectFocus, Vector3? focus, PlayedJoin played)
    {
        var view = host.Session.Camera.Current;
        var (ground, walkability) = host.BootHost.SessionBase;
        var session = host.BootHost.MakeReplicaSession(connection, ground, walkability, host.Session.Bindings);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;

        host.Replica = connection;
        (_joined, _played) = (true, played);
        host.GameOptions.TitleOnServerMods = false;
        EndReconnect();
        Swap(session);
        host.Player.MessageRoller.Clear();
        host.BootHost.ConfigureSession();
        host.BootHost.ConfigureLevelEditor();
        host.Player.HostMenu.Connection = connection;
        ForgetOwnWorld();

        var target = reconnectFocus ?? ReplicaStart.SeatLeader(session.CurrentSnapshot)?.Position ?? focus;
        if (target is { } at)
        {
            host.Session.Camera.Place(new Vector2(at.X, at.Z), view.Yaw, view.Pitch, view.Distance, at.Y);
            session.MarkCameraPlaced(kept: reconnectFocus is not null);
        }
        else
        {
            // Keep the previous view rather than leaving the fresh rig at the origin (the Deadlands) until the seat's characters arrive.
            host.Session.Camera.Place(new Vector2(view.Target.X, view.Target.Z), view.Yaw, view.Pitch, view.Distance, view.Target.Y);
        }

        host.Transitions.SettleServerWorld();
        Console.WriteLine($"multiplayer  playing on {connection.Remote}");
    }

    /// <summary>
    /// Shows the friends the server this game now plays on (Rich Presence, the invite file), the connection to the Steam client started for it when the
    /// run has none yet; the title takes it back (<see cref="InstallTitleSession"/>).
    /// </summary>
    void ShareJoin(Meitou.Join.JoinTarget? join)
    {
        if (join is null) return;

        SteamSession.StartOnlineLate(host.Install, host.GameOptions);
        ReplicaStart.Share(join);
    }

    /// <summary>
    /// What the host kept of its own world, which a replica has none of: the population, the squad, the save in use.
    /// </summary>
    void ForgetOwnWorld()
    {
        host.Population = null;
        host.PlayerSquad = null;
        host.Saves.StartedNew();
    }

    /// <summary>
    /// Puts <paramref name="next"/> in the old session's place: the control tick's handlers, the interface and the camera's settings follow it; the old
    /// session is disposed (a replica's closes its connection).
    /// </summary>
    void Swap(ClientSession next)
    {
        var old = host.Session;
        old.HandTo(next);
        host.Session = next;
        host.Player.UseSession(next);
        SettingsLink.ApplyUserConfig(host, null);
        old.Dispose();
    }

    #endregion

    #region Leaving

    /// <summary>
    /// Whether the title's world is loading in place of the server's.
    /// </summary>
    bool _leaving;

    /// <summary>
    /// Clears multiplayer client/host UI state, reconnect timers, Steam join sharing, and any locally hosted server when transitioning directly from
    /// multiplayer into standalone Replay Mode.
    /// </summary>
    internal void DisconnectForReplay()
    {
        EndReconnect();
        DropAttempt();
        EndHostedServer();
        host.Replica = null;
        host.Player.HostMenu.Connection = null;
        host.Player.Motd.Forget();
        host.Player.Warning.Forget();
        host.Player.RulesPrompt.Forget();
        (_leaving, _joined, _played) = (false, false, null);
        SteamSession.Current?.Unshare();
    }

    /// <summary>
    /// Leaves the server for the title (the main menu, or the link lost): the title's world loads under the loading screen, then the replica session is
    /// swapped for it and closed; <paramref name="notice"/> then shows in a message box. Waits while another load runs.
    /// </summary>
    internal void Leave(string? notice)
    {
        if (_leaving || host.Replica is null || host.Transitions.ActiveSceneLoad is not null) return;

        EndReconnect();
        ClearQueueUi();
        DropAttempt();
        _leaving = true;
        host.NewGame.LoadTitleWorld(InstallTitleSession, notice, AwaitHostedServer);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = () => _leaving = false;
    }

    /// <summary>
    /// A link that ended while the game plays (<see cref="GameHost.RunStopping"/>): true when this process goes back to the title (a server joined from
    /// the title, or a player's start on a server, <see cref="GameRelaunch.ReturnsToTitle"/>), so the run goes on; false when the run ends as a
    /// <c>--connect</c> run does (exit code 3).
    /// </summary>
    internal bool TakeEndedLink(ReplicaConnection connection)
    {
        if (_leaving || _reconnect is not null) return true;
        if (!_joined && !GameRelaunch.ReturnsToTitle(host.GameOptions, host.WorldOptions)) return false;
        if (host.Transitions.ActiveSceneLoad is not null) return true;
        if (TryReconnect(connection)) return true;

        Console.WriteLine($"replica   {connection.EndReason}");
        Leave(Loc.Tr("The connection to the server ended: {1}", connection.EndReason));
        return true;
    }

    /// <summary>
    /// The title's world session in place of the replica's: made of <paramref name="built"/>'s systems on the boot's ground, the host's link to the
    /// server dropped and no longer shown to the friends.
    /// </summary>
    void InstallTitleSession(StandardSystemSet built)
    {
        var view = host.Session.Camera.Current;
        var (ground, walkability) = host.BootHost.SessionBase;
        var constants = host.PopData?.Bodies.Constants;
        var session = host.BootHost.MakeWorldSession(ground, walkability, built.Systems, constants, host.Session.Bindings);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;

        host.Replica = null;
        host.Player.HostMenu.Connection = null;
        host.Player.Motd.Forget();
        host.Player.Warning.Forget();
        host.Player.RulesPrompt.Forget();
        (_leaving, _joined, _played) = (false, false, null);
        SteamSession.Current?.Unshare();
        Swap(session);
        host.Session.Camera.Place(new Vector2(view.Target.X, view.Target.Z), view.Yaw, view.Pitch, view.Distance, view.Target.Y);
        host.BootHost.ConfigureWorldSession();
        host.BootHost.ConfigureLevelEditor();
        Console.WriteLine("multiplayer  left the server");
    }

    #endregion

    #region Reconnecting

    /// <summary>
    /// The waits before each attempt to join again after a lost link (docs/replication.md "Same process"): five attempts over about half a minute.
    /// </summary>
    static readonly TimeSpan[] RetryWaits = [.. new[] { 1, 2, 4, 8, 15 }.Select(s => TimeSpan.FromSeconds(s))];

    /// <summary>
    /// The server played on, as it was joined: what joining again repeats; null off a server, and on the one a run started on until its link is lost
    /// (<see cref="StartedJoin"/>).
    /// </summary>
    PlayedJoin? _played;

    /// <summary>
    /// The reconnect under way: the attempts made, the clock when the next is due, where the camera looked and why the link was lost; null when none.
    /// </summary>
    (int Attempts, long NextAt, Vector3 Focus, string Reason)? _reconnect;

    /// <summary>
    /// The box that says the game is joining again, with its Cancel; null when none.
    /// </summary>
    Title.FrontendScreens.Confirmation? _reconnectBox;

    /// <summary>
    /// Whether the game is joining its server again after a lost link.
    /// </summary>
    internal bool Reconnecting => _reconnect is not null;

    /// <summary>
    /// A link that ended while the game plays a server it joined: when it was lost (<see cref="ReplicaConnection.Lost"/>: not refused, not closed by
    /// the server) and a server this game hosts still runs, joining it again starts, the world shown as it was meanwhile; false otherwise.
    /// </summary>
    bool TryReconnect(ReplicaConnection connection)
    {
        if (!connection.Lost || _hostedServer is { HasExited: true }) return false;

        _played ??= StartedJoin();
        if (_played is null) return false;

        _reconnect = (0, Due(RetryWaits[0]), host.Session.Camera.Current.Target, connection.EndReason);
        Console.WriteLine($"multiplayer  the link was lost ({connection.EndReason}): joining again");
        ShowReconnect();
        return true;
    }

    /// <summary>
    /// The join of a run that started on its server (<see cref="ReplicaStart.Connect"/>), from its command line and the host token of its environment;
    /// null for a run that started elsewhere.
    /// </summary>
    PlayedJoin? StartedJoin()
    {
        var game = host.GameOptions;
        if (game.Connect is not { } address || game.PlayerId is not { } playerId) return null;

        var request = game.Join is { } join ? JoinInput.FromInvite(join) : new(Relaunch.JoinOptions(game), address);
        return new(request, playerId, Environment.GetEnvironmentVariable(ServerHubHost.HostTokenVariable), game.JoinPassword);
    }

    /// <summary>
    /// While reconnecting and no attempt runs: the next attempt once its wait is over, or giving up after the last.
    /// </summary>
    void StepReconnect()
    {
        if (_reconnect is not { } reconnect) return;

        var queue = QueueStatus;
        if (queue != _shownReconnectQueue)
        {
            _shownReconnectQueue = queue;
            ShowReconnect();
        }

        if (_attempt is not null || Stopwatch.GetTimestamp() < reconnect.NextAt) return;
        if (reconnect.Attempts >= RetryWaits.Length)
        {
            GiveUp(reconnect.Reason, null);
            return;
        }

        _reconnect = reconnect with { Attempts = reconnect.Attempts + 1 };
        Launch(_played!.Value);
        ShowReconnect();
    }

    /// <summary>
    /// An attempt to join again failed: a refusal (a kick, a ban, the mods) or a server this game hosts that has stopped gives up, as the last attempt
    /// does; else, also while the server or its login queue is full, the next waits.
    /// </summary>
    void RetryFailed(ReplicaAttempt result)
    {
        var reconnect = _reconnect!.Value;
        bool final = (result.Rejected && !result.ServerFull) || result.Refusal is not null || _hostedServer is { HasExited: true }
            || reconnect.Attempts >= RetryWaits.Length;
        if (final)
        {
            GiveUp(result.Failure ?? reconnect.Reason, result.Refusal);
            return;
        }

        _reconnect = reconnect with { NextAt = Due(RetryWaits[reconnect.Attempts]) };
    }

    /// <summary>
    /// The box's Cancel (and the control channel's <c>join --cancel</c>): joining again stops and the title loads, saying why the link was lost.
    /// </summary>
    internal void CancelReconnect()
    {
        if (_reconnect is not { } reconnect) return;

        Console.WriteLine("multiplayer  joining again cancelled");
        GiveUp(reconnect.Reason, null);
    }

    /// <summary>
    /// Stops joining again and leaves for the title with <paramref name="reason"/>, or with the mod prompt for a server that refused the mods.
    /// </summary>
    void GiveUp(string reason, ModParityRefusal? refusal)
    {
        EndReconnect();
        ClearQueueUi();
        DropAttempt();
        if (refusal is not null) ModParityPrompt.Set(refusal, fromTitle: true);

        Leave(refusal is null ? Loc.Tr("The connection to the server ended: {1}", reason) : null);
    }

    /// <summary>
    /// The reconnect is over (the server entered again, or left): its box closes.
    /// </summary>
    void EndReconnect()
    {
        _reconnect = null;
        _shownReconnectQueue = null;
        host.Player.CloseMessageBox(_reconnectBox);
        _reconnectBox = null;
    }

    /// <summary>
    /// Puts up the box with the reason, the attempt (or login queue position) and Cancel.
    /// </summary>
    void ShowReconnect()
    {
        var reconnect = _reconnect!.Value;
        int attempt = Math.Max(reconnect.Attempts, 1);
        string text = QueueStatus is { } queue
            ? FormatQueue(queue)
            : Loc.Tr("The connection to the server was lost: {1}. Joining it again, attempt {2} of {3}...", reconnect.Reason, attempt,
                RetryWaits.Length);
        host.Player.MessageBox("Connection lost", text, CancelReconnect, button: "Cancel");
        _reconnectBox = host.Player.Frontend.PendingConfirmation;
    }

    /// <summary>
    /// The clock <paramref name="wait"/> from now, jittered by +-25% so clients disconnected together do not retry in lockstep.
    /// </summary>
    static long Due(TimeSpan wait)
    {
        double jitter = 0.75 + Random.Shared.NextDouble() * 0.5;
        return Stopwatch.GetTimestamp() + (long)(wait.TotalSeconds * jitter * Stopwatch.Frequency);
    }

    #endregion

    #region Friends' joins

    /// <summary>
    /// How long a friend's join waits for the title after the player left the game in play for it.
    /// </summary>
    static readonly TimeSpan FriendJoinWait = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The friend's join waiting for the title (the game in play is being left for it), and the clock when it was asked; null when none.
    /// </summary>
    (JoinRequest Join, long At)? _friendJoin;

    /// <summary>
    /// A friend's Join Game or an accepted invite (<see cref="SteamSession.JoinHandler"/>): at the title the join starts in the Multiplayer window; in a
    /// game the player is asked first, and the join starts once that game was left for the title. Ignored while a join or a load runs.
    /// </summary>
    internal void JoinFriend(Meitou.Join.JoinTarget target)
    {
        var request = JoinInput.FromInvite(target);
        if (CanJoin())
        {
            StartFriendJoin(request);
            return;
        }

        if (_attempt is not null || _reconnect is not null || host.Transitions.ActiveSceneLoad is not null) return;

        string text = host.Player.HostsServer
            ? Loc.Tr("Leave the game in play to join {1}? The server saves the game and stops, and the other players are disconnected.", request.Display)
            : CharactersStayOnLeave
            ? Loc.Tr("Leave the game in play to join {1}? Your characters are in combat, near enemies or held captive and will stay in the world "
                + "if you leave now.", request.Display)
            : host.Player.Viewer.SeatId > 0
            ? Loc.Tr("Leave the game in play to join {1}?", request.Display)
            : Loc.Tr("Leave the game in play to join {1}? Unsaved progress will be lost.", request.Display);
        host.Player.Confirm("Join a friend's game", text, () => LeaveFor(request), "Join");
    }

    /// <summary>
    /// The player's yes: the game in play is left for the title (a server's as Main menu leaves it), where <see cref="StepFriendJoin"/> joins.
    /// </summary>
    void LeaveFor(JoinRequest join)
    {
        _friendJoin = (join, Stopwatch.GetTimestamp());
        if (host.Replica is not null) Leave(notice: null);
        else host.NewGame.MainMenuRequested = true;
    }

    /// <summary>
    /// Resumes a launch request or an invite at the title. An invite waiting longer than <see cref="FriendJoinWait"/> is dropped.
    /// </summary>
    void StepFriendJoin()
    {
        if (host.GameOptions.PendingJoin is { } request)
        {
            if (!CanJoin() || host.Player.Frontend.PendingConfirmation is not null) return;

            string? password = host.GameOptions.JoinPassword;
            (host.GameOptions.PendingJoin, host.GameOptions.JoinPassword) = (null, null);
            StartFriendJoin(request, password);
            return;
        }

        if (_friendJoin is not { } pending) return;
        if (Stopwatch.GetElapsedTime(pending.At) > FriendJoinWait)
        {
            _friendJoin = null;
            return;
        }

        if (!CanJoin()) return;

        _friendJoin = null;
        StartFriendJoin(pending.Join);
    }

    /// <summary>
    /// Starts an invite or deferred startup join (with the <paramref name="password"/> it was given) only after the player has chosen a name.
    /// </summary>
    void StartFriendJoin(JoinRequest request, string? password = null)
    {
        var dialog = host.Player.MultiplayerDialog;
        dialog.WithUsername(() =>
        {
            if (Start(request, dialog.PlayerId, password)) dialog.ShowJoining(request.Display);
        });
    }

    #endregion

    #region Hosted server

    /// <summary>
    /// How long a hosted server has to stop by itself once the host's connection closed: it stops at once on the host's goodbye (8 s after a lost
    /// link), saving its game first (<see cref="Multiplayer.HostedServerStop.SaveLimit"/>).
    /// </summary>
    static readonly TimeSpan HostedServerWait = Multiplayer.HostedServerStop.SaveLimit + TimeSpan.FromSeconds(15);

    /// <summary>
    /// The server this game started and plays on as its host; null when none.
    /// </summary>
    Process? _hostedServer;

    /// <summary>
    /// When this game took over the server it plays on as its host.
    /// </summary>
    DateTime _hostedSince;

    /// <summary>
    /// When the hosted server stopped, by itself or ended by this game; set before <see cref="_hostedEnded"/>.
    /// </summary>
    DateTime _hostedUntil;

    /// <summary>
    /// What to say about a hosted game whose last save failed, once no other message box is open; null for nothing.
    /// </summary>
    string? _saveFailure;

    /// <summary>
    /// Whether the hosted server has stopped and its save is still to be taken (<see cref="TakeHostedSave"/>); set on a worker.
    /// </summary>
    volatile bool _hostedEnded;

    /// <inheritdoc/>
    public bool HostsServer => _hostedServer is not null;

    /// <inheritdoc/>
    public bool CharactersStayOnLeave =>
        host.Session is ReplicaSession replica && LeaveCheck.CharactersStay(replica.CurrentSnapshot, replica.FoughtTick);

    /// <inheritdoc/>
    public bool StartHosted(JoinRequest request, string playerId, Process server, string hostToken)
    {
        (_hostedServer, _hostedSince, _hostedEnded) = (server, DateTime.UtcNow, false);
        if (StartAttempt(request, playerId, hostToken)) return true;

        EndHostedServer();
        return false;
    }

    /// <summary>
    /// After leaving a server this game hosts, under the loading screen: waits for the server to save its game and stop (the host's connection said
    /// goodbye), ending it after <see cref="HostedServerWait"/>; null when the game hosts none.
    /// </summary>
    Task? AwaitHostedServer()
    {
        if (_hostedServer is not { } server) return null;

        _hostedServer = null;
        return Task.Run(() =>
        {
            bool stopped = server.WaitForExit(HostedServerWait);
            _hostedUntil = stopped ? server.ExitTime.ToUniversalTime() : DateTime.UtcNow;
            if (!stopped) HostLauncher.Kill(server);
            Console.WriteLine("multiplayer  the hosted server stopped");
            server.Dispose();
            _hostedEnded = true;
        });
    }

    /// <summary>
    /// The hosted server has stopped: the newest save it wrote is the one Continue and the Host page go on from, and the autosaves go on after its
    /// newest one (this game's settings do not follow the server's meanwhile, <see cref="UserConfig.SaveHostedMarks"/>). When the server wrote none
    /// in the <see cref="HostedServerStop.SaveLimit"/> before it stopped, the play since its last save is lost, which the title says
    /// (<see cref="_saveFailure"/>); nothing does <paramref name="atExit"/>.
    /// </summary>
    void TakeHostedSave(bool atExit)
    {
        var written = SaveCatalog.Scan(QuickSave.DefaultRoot).Where(s => s.ModifiedUtc >= _hostedSince).ToList();
        var autosaves = Enumerable.Range(0, QuickSave.AutosaveSlots).Select(i => QuickSave.AutosaveFolder(i)).ToList();
        if (written.Find(s => autosaves.Contains(s.Folder)) is { } autosave) host.Config.AutosaveIndex = autosaves.IndexOf(autosave.Folder);

        var last = written.FirstOrDefault();
        if (last is not null) host.Config.NoteHostedSave(last.Folder);
        host.Config.Save();
        if (atExit) return;

        host.Player.Frontend.RefreshSaveSlots();   // the title listed the saves before the server had written its last
        if (last?.ModifiedUtc >= _hostedUntil - HostedServerStop.SaveLimit) return;

        _saveFailure = last is null
            ? Loc.Tr("The hosted game could not be saved when its server stopped.")
            : Loc.Tr("The hosted game could not be saved when its server stopped. Its last save is {1}.", last.Name);
    }

    /// <summary>
    /// At the end of the run (Exit, the window closed), once the session said goodbye: waits for a server this game hosts to save its game and stop, as
    /// leaving for the title does, so it is not left running without its host and the goodbye reaches it.
    /// </summary>
    internal void AwaitHostedServerAtExit()
    {
        bool hadQueue = _fullQueue is not null;
        ClearQueueUi();
        if (DropAttempt() || hadQueue)
        {
            EndHostedServer();   // still joining: nothing to save, and a server waiting for its host would keep the game for minutes
            return;
        }

        if (AwaitHostedServer() is not { } stop) return;

        Console.WriteLine("multiplayer  waiting for the hosted server to save and stop");
        stop.Wait();
        TakeHostedSave(atExit: true);
    }

    /// <summary>
    /// Ends the server this game started for a join that failed or was given up.
    /// </summary>
    void EndHostedServer()
    {
        if (_hostedServer is not { } server) return;

        _hostedServer = null;
        if (!server.HasExited) HostLauncher.Kill(server);
        server.Dispose();
    }

    #endregion
}

/// <summary>
/// A join as it was made: the server's request, the player id and the host token of a server this game hosts (null for any other), so joining again
/// repeats it.
/// </summary>
readonly record struct PlayedJoin(JoinRequest Request, string PlayerId, string? HostToken, string? ServerPassword = null);
