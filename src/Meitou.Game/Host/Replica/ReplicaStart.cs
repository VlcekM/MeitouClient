using System.Diagnostics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Parity;
using Meitou.Data.World;
using Meitou.Game.Host.Steamworks;
using Meitou.Game.Rendering.Frame;
using Meitou.Join;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The start of a <c>--connect</c> run (docs/replication.md "Replica session", docs/launch-options.md): reads the game data, connects to the server, waits
/// for the seat and the first frame, and puts the scene round the seat's characters before the game loads it. The connection is pumped from here on, so
/// the server does not drop a client that is still loading.
/// </summary>
static class ReplicaStart
{
    /// <summary>
    /// How long the server has to seat the client and send its first frame.
    /// </summary>
    static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Why the last <see cref="Connect"/> failed (null: it did not); what the title shows when the game is started from the Multiplayer window.
    /// </summary>
    public static string? Failure { get; private set; }

    /// <summary>
    /// What a <c>--connect</c> that is not an address says.
    /// </summary>
    const string AddressProblem = "--connect needs host:port, udp://host:port or tcp://host:port";

    /// <summary>
    /// Connects as <c>--player-id</c> (else the saved multiplayer name), with the host token of this process's environment, and puts the scene at the seat's
    /// characters (<paramref name="world"/>'s place). Returns the exit code when the run cannot go on (2: a bad address, 3: refused or no answer),
    /// else null with the game data in <paramref name="db"/> and the connection in <paramref name="connection"/>.
    /// </summary>
    public static int? Connect(GameInstall install, GameOptions game, ModDataPhase dataPhase, WorldOptions world, out GameDatabase? db, out ReplicaConnection? connection)
    {
        (db, connection) = (null, null);
        if (!TryAddress(game, out _))
        {
            Failure = AddressProblem;
            Console.Error.WriteLine(Failure);
            return 2;
        }

        db = dataPhase.LoadData();
        var records = new WorldRecords(db, WorldLevelData.Load(install));
        string? hostToken = Environment.GetEnvironmentVariable(ServerHubHost.HostTokenVariable);
        game.JoinPassword ??= Relaunch.TakeJoinPassword();
        bool interactive = !world.Headless && !world.NoGpu && world.Screenshot is null && !game.NoPopulation;
        bool queuedForTitle = false;
        using var cancel = new CancellationTokenSource();
        var attempt = Open(install, db, records, game, hostToken, cancel.Token, status =>
        {
            if (!interactive || status is not { Reason: QueueReason.Full or QueueReason.Busy }) return;

            queuedForTitle = true;
            cancel.Cancel();
        });
        if (attempt.Connection is null)
        {
            if (interactive && (queuedForTitle || attempt.ServerFull || attempt.PasswordRefused)) return DeferToTitle(game, world);

            Failure = attempt.Failure;
            return attempt.Refusal is { } refusal ? RefusedForMods(refusal, game, world) : attempt.ExitCode;
        }

        connection = attempt.Connection;
        Share(attempt.Join);
        PlaceScene(connection, world);
        return null;
    }

    /// <summary>
    /// Connects to the server <paramref name="game"/> names (<c>--connect</c>, <c>--transport</c>, <c>--player-id</c>) and waits for the seat and the
    /// first frame; blocks, so a game that keeps running calls it on a worker. <paramref name="hostToken"/> goes only to this server: the token of the
    /// server this process hosts, else null. <paramref name="cancel"/> ends the wait. The game data and the manifest of the local mods must be
    /// loaded (<paramref name="db"/>). Shows the friends nothing: the caller shares the attempt's join once it plays on the server (<see cref="Share"/>).
    /// </summary>
    internal static ReplicaAttempt Open(GameInstall install, GameDatabase db, IWireRecords records, GameOptions game, string? hostToken,
        CancellationToken cancel, Action<QueueStatus?>? onQueue = null)
    {
        if (!TryAddress(game, out var address)) return Failed(AddressProblem, 2);

        if (game.PlayerId is not { } playerId || !HubProtocol.IsPlayerId(playerId))
            return Failed("Invalid multiplayer name", 2);

        bool steam = SteamTransports.Wanted(game);
        var mods = ModParityLocal.Of(install, db);
        var (connection, problem) = steam
            ? ConnectSteam(game, playerId, records, hostToken)
            : ConnectSocket(game, address, playerId, records, hostToken, cancel);
        if (connection is null) return Failed(problem ?? "cannot connect", 3);

        if (AwaitSeat(connection, cancel, onQueue) is { } failure) return Unseated(connection, failure, mods, game, playerId, install);

        Console.WriteLine($"replica   seat {connection.Welcome!.Value.Seat} as {playerId} on {connection.Remote}, tick {connection.Latest!.Tick}");
        return new(connection, null, 0, null) { Join = JoinShown(game, address) };
    }

    /// <summary>
    /// A Steam lobby join (<c>+connect lobby:&lt;id&gt;</c>, docs/replication.md "Steam"): the lobby's host becomes <c>--connect</c> over the Steam
    /// transport. Why not when Steam lets nobody in; null for that and for any other join. Blocks while Steam answers (up to 20 s).
    /// </summary>
    internal static string? ResolveLobby(GameOptions game)
    {
        if (game.Join is not { IsLobby: true } lobby) return null;

        game.Connect = SteamLobbyJoin.Resolve(lobby.LobbyId, out string? problem);
        game.Transport = SteamTransports.Name;
        return game.Connect is null ? $"cannot join the lobby {lobby.LobbyId}: {problem}" : null;
    }

    /// <summary>
    /// Whether <c>--connect</c> is an address over the transport <paramref name="game"/> names (a Steam id is taken as it is, with a default address).
    /// </summary>
    static bool TryAddress(GameOptions game, out TransportAddress address)
    {
        address = default;
        return SteamTransports.Wanted(game) || TransportAddress.TryParse(game.Connect!, game.EffectiveTransport, out address);
    }

    /// <summary>
    /// A failed attempt with <paramref name="reason"/>, printed.
    /// </summary>
    static ReplicaAttempt Failed(string reason, int exitCode)
    {
        Console.Error.WriteLine(reason);
        return new(null, reason, exitCode, null);
    }

    /// <summary>
    /// The attempt the server did not seat (printed): the connection closed, and, when the server sent its manifest, what differs from the local mods
    /// (logged).
    /// </summary>
    static ReplicaAttempt Unseated(ReplicaConnection connection, string failure, ModParityManifest mods, GameOptions game, string playerId,
        GameInstall install)
    {
        Console.Error.WriteLine(failure);
        var serverMods = connection.ServerManifest;
        bool rejected = connection.State == LinkState.Rejected;
        string? rejectReason = connection.RejectReason;
        bool RefusedAs(string reason) => rejected && string.Equals(rejectReason, reason, StringComparison.OrdinalIgnoreCase)
            || string.Equals(connection.Link.CloseReason, reason, StringComparison.OrdinalIgnoreCase);

        bool loginQueueFull = RefusedAs(HubProtocol.LoginQueueFullRefusal);
        bool serverFull = loginQueueFull || RefusedAs(HubProtocol.ServerFullRefusal);
        connection.Dispose();
        var refusal = serverMods is null
            ? null
            : ModParityRefusal.TryCreate(serverMods, mods, game.Connect!, Relaunch.JoinOptions(game), playerId, install) is { } differs
            ? differs with { Password = ResolveJoinPassword(game), Socket = SteamTransports.Wanted(game) ? null : game.EffectiveTransport }
            : null;
        refusal?.Log();
        return new(null, failure, 3, refusal)
        {
            Rejected = rejected,
            RejectReason = rejectReason,
            ServerFull = serverFull,
            LoginQueueFull = loginQueueFull,
        };
    }

    /// <summary>
    /// Connects over UDP or TCP; null, with the reason, when the server cannot be reached or <paramref name="cancel"/> ends the attempt.
    /// </summary>
    static (ReplicaConnection?, string?) ConnectSocket(GameOptions game, TransportAddress address, string playerId, IWireRecords records,
        string? hostToken, CancellationToken cancel)
    {
        try
        {
            var link = Impaired(Transports.ConnectAsync(address, cancel).GetAwaiter().GetResult(), game);
            string? joinPassword = ResolveJoinPassword(game);
            return (new ReplicaConnection(link, address.ToString(), playerId, records, null, hostToken, Multiplayer.PlayerKeyFile.Key, joinPassword), null);
        }
        catch (Exception e) when (Transports.IsConnectFailure(e) || e is OperationCanceledException)
        {
            return (null, $"cannot connect to {address}: {e.Message}");
        }
    }

    /// <summary>
    /// Connects to the Steam user <c>--connect</c> names (<c>--transport steam</c>); null, with the reason, when it cannot.
    /// </summary>
    static (ReplicaConnection?, string?) ConnectSteam(GameOptions game, string playerId, IWireRecords records, string? hostToken)
    {
        if (SteamTransports.Connect(game.Connect!, out string? problem) is not { } link)
            return (null, $"cannot connect over Steam to {game.Connect}: {problem}");

        var connection = Impaired(link, game);
        string? joinPassword = ResolveJoinPassword(game);
        return (new ReplicaConnection(connection, $"steam:{game.Connect}", playerId, records, null, hostToken, Multiplayer.PlayerKeyFile.Key, joinPassword),
            null);
    }

    /// <summary>
    /// Resolves the join password from <paramref name="game"/> or <see cref="ServerHubHost.ServerPasswordVariable"/>.
    /// </summary>
    static string? ResolveJoinPassword(GameOptions game) =>
        game.JoinPassword is { Length: > 0 } pw ? pw : Environment.GetEnvironmentVariable(ServerHubHost.ServerPasswordVariable);

    /// <summary>
    /// <paramref name="link"/>, made to behave as over a worse network when <c>--net-delay</c>, <c>--net-jitter</c> or <c>--net-loss</c> is given (a test aid,
    /// <see cref="DelayedConnection"/>).
    /// </summary>
    static IConnection Impaired(IConnection link, GameOptions game) =>
        game.NetImpairment is { Active: true } conditions ? new DelayedConnection(link, conditions) : link;

    /// <summary>
    /// Whether <paramref name="host"/> is this machine (a hub run beside the game): friends cannot join that, and the hub's own invite must stay.
    /// </summary>
    static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address);

    /// <summary>
    /// What the friends are shown of a join (Rich Presence <c>connect</c>, so their Join Game follows): the lobby or address that was given, else the
    /// address; null for a direct Steam id, which has no lobby to show, and for a server on this machine.
    /// </summary>
    static JoinTarget? JoinShown(GameOptions game, TransportAddress address) =>
        game.Join ?? (SteamTransports.Wanted(game) || IsLocal(address.Host) ? null : JoinTarget.ForAddress(address.Host, address.Port));

    /// <summary>
    /// Shows the friends <paramref name="join"/>, the server this game plays on (<see cref="ReplicaAttempt.Join"/>); nothing for null.
    /// </summary>
    internal static void Share(JoinTarget? join)
    {
        if (join is { } target) SteamSession.Current?.Share(target);
    }

    /// <summary>
    /// The server refused the client's mods: logs what differs, then exits 3 without a window (<c>--no-gpu</c>), else lets the game start on its title
    /// (null) where <see cref="ModParityPrompt"/> offers to fix it, as no server's world is shown.
    /// </summary>
    static int? RefusedForMods(ModParityRefusal refusal, GameOptions game, WorldOptions world)
    {
        if (world.NoGpu) return 3;

        ModParityPrompt.Set(refusal, fromTitle: false);
        (world.X, world.Z, world.Town, world.Zone) = (Title.TitleComposition.Focus.X, Title.TitleComposition.Focus.Z, null, null);
        game.BootsToTitle = world.Screenshot is null;
        game.TitleOnServerMods = ModParityPrompt.OnSessionList();
        game.Connect = null;
        return null;
    }

    /// <summary>
    /// Hands an interactive startup join over to the title screen, which joins again with this run's mods: a full or queued one, so the player sees the
    /// join queue UI instead of an error box or a windowless wait, and one refused for the server's password, which the title asks for. A join given
    /// up there on a server's mods starts the title again on the player's own (<see cref="GameOptions.TitleOnServerMods"/>).
    /// </summary>
    static int? DeferToTitle(GameOptions game, WorldOptions world)
    {
        game.PendingJoin = game.Join is { } join ? Multiplayer.JoinInput.FromInvite(join) : new(Relaunch.JoinOptions(game), game.Connect!);
        (world.X, world.Z, world.Town, world.Zone) = (Title.TitleComposition.Focus.X, Title.TitleComposition.Focus.Z, null, null);
        game.BootsToTitle = true;
        game.TitleOnServerMods = ModParityPrompt.OnSessionList();
        game.Connect = null;
        game.Join = null;
        game.Transport = null;
        return null;
    }

    /// <summary>
    /// Waits for the seat and the first frame; why not when the server refuses or does not answer, or <paramref name="cancel"/> ends the wait.
    /// While the server reports a login queue position, the timeout is held and <paramref name="onQueue"/> is told whenever it changes.
    /// </summary>
    static string? AwaitSeat(ReplicaConnection connection, CancellationToken cancel, Action<QueueStatus?>? onQueue)
    {
        var watch = Stopwatch.StartNew();
        QueueStatus? shown = null;
        while (connection.Latest is null)
        {
            if (connection.Ended) return connection.EndReason;
            if (cancel.IsCancellationRequested) return "cancelled";

            var queue = connection.Queue;
            if (queue is not null) watch.Restart();
            if (queue != shown)
            {
                shown = queue;
                onQueue?.Invoke(queue);
            }

            if (watch.Elapsed > Wait) return "the server sent nothing";

            Thread.Sleep(10);
        }

        if (shown is not null) onQueue?.Invoke(null);
        return null;
    }

    /// <summary>
    /// Puts the scene (its focus, so the world's data loads) at the leader of the seat's active squad (else its first character, else any player's);
    /// the camera starts there.
    /// </summary>
    static void PlaceScene(ReplicaConnection connection, WorldOptions world)
    {
        if (SeatLeader(connection.Latest!.Current) is not { } lead) return;

        (world.X, world.Z, world.Town, world.Zone) = (lead.Position.X, lead.Position.Z, null, null);
    }

    /// <summary>
    /// The leader of the seat's active squad in <paramref name="snapshot"/> (else another of its squads' characters, else any character of the seat's
    /// faction); null when it shows none of the seat's characters. The camera goes there when the seat starts and when the server's world changes.
    /// </summary>
    internal static CharacterSnapshot? SeatLeader(WorldSnapshot snapshot)
    {
        if (ActiveLeader(snapshot) is { } lead) return lead;

        foreach (var squad in snapshot.PlayerSquads)
        {
            if (FirstShown(snapshot, squad) is { } found) return found;
        }

        int faction = snapshot.Viewer.Faction;
        return faction >= 0
            ? snapshot.Characters.FirstOrDefault(c => c.IsPlayer && c.Faction == faction)
            : snapshot.Characters.FirstOrDefault(c => c.IsPlayer);
    }

    /// <summary>
    /// The leader of the seat's active squad in <paramref name="snapshot"/>, else another of its members; null while it shows none of them. In a
    /// faction several players share, a joining player's own characters come back a moment after the others' are shown, or once the server's rules
    /// are accepted: <see cref="SeatLeader"/> is then somebody else's.
    /// </summary>
    internal static CharacterSnapshot? ActiveLeader(WorldSnapshot snapshot) =>
        snapshot.PlayerSquads.FirstOrDefault(s => s.Id == snapshot.ActiveSquad) is { } active ? FirstShown(snapshot, active) : null;

    /// <summary>
    /// The leader of <paramref name="squad"/> in <paramref name="snapshot"/>, else the first of its members it shows; null when it shows none.
    /// </summary>
    static CharacterSnapshot? FirstShown(WorldSnapshot snapshot, SquadView squad)
    {
        foreach (var id in squad.Members.Prepend(squad.Leader))
        {
            if (snapshot.Characters.FirstOrDefault(c => c.Id == id) is { } found) return found;
        }

        return null;
    }
}

/// <summary>
/// How an attempt to join a server ended (<see cref="ReplicaStart.Open"/>).
/// </summary>
/// <param name="Connection">The seated connection with its first frame; null when the attempt failed.</param>
/// <param name="Failure">Why it failed; null when it did not.</param>
/// <param name="ExitCode">What a <c>--connect</c> run ends with when it failed: 2 for a bad address, 3 refused or no answer.</param>
/// <param name="Refusal">What differs from the server's mods when the server refused the client's; null otherwise.</param>
sealed record ReplicaAttempt(ReplicaConnection? Connection, string? Failure, int ExitCode, ModParityRefusal? Refusal)
{
    /// <summary>
    /// What the friends are shown once the game plays on the server (<see cref="ReplicaStart.Share"/>); null for nothing.
    /// </summary>
    public JoinTarget? Join { get; init; }

    /// <summary>
    /// Whether the server refused this client (a kick, a ban, its mods): joining again is not tried.
    /// </summary>
    public bool Rejected { get; init; }

    /// <summary>
    /// Raw reject reason from the server when <see cref="Rejected"/> is true; null otherwise.
    /// </summary>
    public string? RejectReason { get; init; }

    /// <summary>
    /// Whether the server refused this client for its password: none given, or the wrong one.
    /// </summary>
    public bool PasswordRefused => Rejected && RejectReason is HubProtocol.PasswordRequiredRefusal or HubProtocol.WrongPasswordRefusal;

    /// <summary>
    /// Whether the server rejected or closed the connection because it, or its login queue, is full.
    /// </summary>
    public bool ServerFull { get; init; }

    /// <summary>
    /// Whether <see cref="ServerFull"/> is about the login queue only.
    /// </summary>
    public bool LoginQueueFull { get; init; }
}
