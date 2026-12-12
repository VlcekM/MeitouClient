using System.Diagnostics;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Simulation;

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
    #region Joining

    /// <summary>
    /// The attempt connecting: its cancellation and its work; null when none.
    /// </summary>
    (CancellationTokenSource Cancel, Task<ReplicaAttempt> Work)? _attempt;

    /// <summary>
    /// The epoch of the title's world the attempt started over (<see cref="ClientSession.Epoch"/>): entering drops that world, never another.
    /// </summary>
    long _attemptWorld;

    /// <summary>
    /// Why the last attempt failed, until the Multiplayer window takes it.
    /// </summary>
    string? _failure;

    /// <inheritdoc/>
    public bool Connecting => _attempt is not null;

    /// <summary>
    /// Why the last attempt failed, until the Multiplayer window takes it (<see cref="TakeFailure"/>); null when it did not.
    /// </summary>
    internal string? LastFailure => _failure;

    /// <inheritdoc/>
    public bool Start(JoinRequest request, string playerId) => StartAttempt(request, playerId, hostToken: null);

    /// <inheritdoc/>
    public void Cancel()
    {
        if (_attempt is not { } attempt) return;

        _attempt = null;
        attempt.Cancel.Cancel();
        attempt.Work.ContinueWith(_ => CloseLate(attempt), TaskScheduler.Default);
        EndHostedServer();
        Console.WriteLine("multiplayer  join cancelled");
    }

    /// <inheritdoc/>
    public string? TakeFailure()
    {
        string? failure = _failure;
        _failure = null;
        return failure;
    }

    /// <summary>
    /// Once a frame between ticks: an attempt that ended is taken once no load runs: its server entered, its mods offered to fix
    /// (<see cref="ModParityPrompt"/>) or its failure kept for the window. An attempt is given up when another world replaced the title's meanwhile (a
    /// new game or a save started), since entering would drop that game.
    /// </summary>
    internal void Step()
    {
        if (_attempt is null || host.Transitions.ActiveSceneLoad is not null) return;
        if (host.Session.Epoch != _attemptWorld)
        {
            Cancel();
            return;
        }

        if (_attempt is not { Work.IsCompleted: true } attempt) return;

        _attempt = null;
        attempt.Cancel.Dispose();
        var result = attempt.Work.IsCompletedSuccessfully
            ? attempt.Work.Result
            : new ReplicaAttempt(null, attempt.Work.Exception?.GetBaseException().Message, 3, null);
        if (result.Connection is { } connection)
        {
            Enter(connection, result.Join);
            return;
        }

        EndHostedServer();
        if (result.Refusal is { } refusal) OfferModSync(refusal);
        else _failure = Loc.Tr("Could not join the game: {1}", result.Failure ?? "?");
    }

    /// <summary>
    /// Starts an attempt on a worker; <paramref name="hostToken"/> goes only to this server: the token of the server this game started, else null.
    /// False, with the reason kept for the window, when an attempt cannot start now.
    /// </summary>
    bool StartAttempt(JoinRequest request, string playerId, string? hostToken)
    {
        if (!CanJoin() || host.Scene.Database is not { } db)
        {
            _failure = Loc.Tr("Another join or a load is still running.");
            return false;
        }

        var (options, _) = GameOptions.Split([.. request.Arguments, "--player-id", playerId]);
        options.NetImpairment = host.GameOptions.NetImpairment;
        var cancel = new CancellationTokenSource();
        var levels = host.SaveLevels;
        var work = Task.Run(() => ReplicaStart.Open(host.Install, db, Records(db, levels), options, hostToken, cancel.Token));
        (_attempt, _attemptWorld, _failure) = ((cancel, work), host.Session.Epoch, null);
        Console.WriteLine($"multiplayer  joining {request.Display} as {playerId}{(hostToken is null ? "" : " (host)")}");
        return true;
    }

    /// <summary>
    /// Whether an attempt can start: none is connecting, the game shows the title over its own world (whose game a join may drop) and no load runs.
    /// </summary>
    bool CanJoin() => _attempt is null && host.Replica is null && host.Player.TitleOpen && host.Transitions.ActiveSceneLoad is null;

    /// <summary>
    /// The records the server's frames name: the game data, then the level data's zone databases (the host's, read with the world, else read here).
    /// </summary>
    WorldRecords Records(Data.GameDatabase db, WorldLevelData? levels) => new(db, levels ?? WorldLevelData.Load(host.Install));

    /// <summary>
    /// Closes the connection of an attempt that was given up, once its work ended.
    /// </summary>
    static void CloseLate((CancellationTokenSource Cancel, Task<ReplicaAttempt> Work) attempt)
    {
        if (attempt.Work.IsCompletedSuccessfully) attempt.Work.Result.Connection?.Dispose();

        attempt.Cancel.Dispose();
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
    /// Shows the server <paramref name="connection"/> is seated on, under the loading screen: the navmesh's runtime state of the title's world cleared
    /// round the seat's characters, then the session swapped and <paramref name="join"/> shown to the friends.
    /// </summary>
    void Enter(ReplicaConnection connection, Meitou.Join.JoinTarget? join)
    {
        host.Player.MultiplayerDialog.Close();
        host.Sound.AudioGameStarts();
        var leader = ReplicaStart.SeatLeader(connection.Latest!.Current)?.Position;
        host.Transitions.StartSceneLoad(host.Player.TitleOpen, null,
            SceneTransitions.Stage("navmesh", () => PrepareNavmesh(connection, leader)),
            SceneTransitions.Stage("build", () =>
            {
                SwapToServer(connection, leader);
                ShareJoin(join);
                return null;
            }));
        host.Transitions.SkyArrival?.ClimbAtOnce();   // from the Meitou title the flight waits to be told, as a new game's does
    }

    /// <summary>
    /// Clears the navmesh's runtime state and the ground patches of the title's world and loads the zones round <paramref name="leader"/>; a load that
    /// fails before the swap puts them back and closes <paramref name="connection"/>.
    /// </summary>
    Task PrepareNavmesh(ReplicaConnection connection, Vector3? leader)
    {
        var load = host.Transitions.ActiveSceneLoad;
        if (load is not null) load.Rollback = connection.Dispose;

        var task = host.Saves.PrepareEmptyNavmesh(leader, out var rollback);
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
    /// The swap: the replica session over <paramref name="connection"/> in place of the title's world, the host's world state dropped, the camera on
    /// the seat's leader with the view's heading, pitch and distance.
    /// </summary>
    void SwapToServer(ReplicaConnection connection, Vector3? leader)
    {
        var view = host.Session.Camera.Current;
        var (ground, walkability) = host.BootHost.SessionBase;
        var session = host.BootHost.MakeReplicaSession(connection, ground, walkability, host.Session.Bindings);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;

        host.Replica = connection;
        _joined = true;
        Swap(session);
        host.BootHost.ConfigureSession();
        host.BootHost.ConfigureLevelEditor();
        host.Player.HostMenu.Connection = connection;
        ForgetOwnWorld();

        if (leader is { } at) host.Session.Camera.Place(new Vector2(at.X, at.Z), view.Yaw, view.Pitch, view.Distance, at.Y);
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
    /// Leaves the server for the title (the main menu, or the link lost): the title's world loads under the loading screen, then the replica session is
    /// swapped for it and closed; <paramref name="notice"/> then shows in a message box. Waits while another load runs.
    /// </summary>
    internal void Leave(string? notice)
    {
        if (_leaving || host.Replica is null || host.Transitions.ActiveSceneLoad is not null) return;

        _leaving = true;
        host.NewGame.LoadTitleWorld(InstallTitleSession, notice, AwaitHostedServer);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = () => _leaving = false;
    }

    /// <summary>
    /// A link that ended while the game plays (<see cref="GameHost.RunStopping"/>): true when this process goes back to the title (a server joined from
    /// the title, or a game the Multiplayer window started, <see cref="GameRelaunch.ReturnToTitleVariable"/>), so the run goes on; false when the run
    /// ends as a <c>--connect</c> run does (exit code 3).
    /// </summary>
    internal bool TakeEndedLink(ReplicaConnection connection)
    {
        if (_leaving) return true;
        if (!_joined && Environment.GetEnvironmentVariable(GameRelaunch.ReturnToTitleVariable) is not "1") return false;
        if (host.Transitions.ActiveSceneLoad is not null) return true;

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
        var (ground, walkability) = host.BootHost.SessionBase;
        var constants = host.PopData?.Bodies.Constants;
        var session = host.BootHost.MakeWorldSession(ground, walkability, built.Systems, constants, host.Session.Bindings);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;

        host.Replica = null;
        host.Player.HostMenu.Connection = null;
        (_leaving, _joined) = (false, false);
        SteamSession.Current?.Unshare();
        Swap(session);
        host.BootHost.ConfigureWorldSession();
        host.BootHost.ConfigureLevelEditor();
        Console.WriteLine("multiplayer  left the server");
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

    /// <inheritdoc/>
    public bool HostsServer => _hostedServer is not null;

    /// <inheritdoc/>
    public bool StartHosted(JoinRequest request, string playerId, Process server, string hostToken)
    {
        _hostedServer = server;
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
            if (!server.WaitForExit(HostedServerWait)) HostLauncher.Kill(server);
            Console.WriteLine("multiplayer  the hosted server stopped");
            server.Dispose();
        });
    }

    /// <summary>
    /// At the end of the run (Exit, the window closed), once the session said goodbye: waits for a server this game hosts to save its game and stop, as
    /// leaving for the title does, so it is not left running without its host and the goodbye reaches it.
    /// </summary>
    internal void AwaitHostedServerAtExit()
    {
        if (AwaitHostedServer() is not { } stop) return;

        Console.WriteLine("multiplayer  waiting for the hosted server to save and stop");
        stop.Wait();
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
