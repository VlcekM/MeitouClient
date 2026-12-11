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
    /// Connects as <c>--player-id</c> (else the user's name) and puts the scene at the seat's characters (<paramref name="world"/>'s place). Returns the
    /// exit code when the run cannot go on (2: a bad address, 3: refused or no answer), else null with the game data in <paramref name="db"/> and the
    /// connection in <paramref name="connection"/>.
    /// </summary>
    public static int? Connect(GameInstall install, GameOptions game, ModDataPhase dataPhase, WorldOptions world, out GameDatabase? db, out ReplicaConnection? connection)
    {
        (db, connection) = (null, null);
        string host = "";
        int port = 0;
        if (!SteamTransports.Wanted(game) && !TryParse(game.Connect!, out host, out port))
        {
            Console.Error.WriteLine("--connect needs host:port");
            return 2;
        }

        db = dataPhase.LoadData();
        string playerId = game.PlayerId ?? DefaultPlayerId();
        var records = new WorldRecords(db, WorldLevelData.Load(install));
        var mods = ModParityLocal.Of(install, db);
        connection = SteamTransports.Wanted(game) ? ConnectSteam(game, playerId, records) : ConnectTcp(host, port, playerId, records);
        if (connection is null) return 3;

        if (AwaitSeat(connection) is { } exit)
        {
            if (connection.ServerManifest is null) return exit;

            var refusal = ModParityRefusal.TryCreate(connection.ServerManifest, mods, game.Connect!, playerId, install);
            connection.Dispose();
            connection = null;
            return refusal is null ? exit : RefusedForMods(refusal, game, world);
        }

        PlaceScene(connection, world);
        Console.WriteLine($"replica   seat {connection.Welcome!.Value.Seat} as {playerId} on {connection.Remote}, tick {connection.Latest!.Tick}");
        ShareJoin(game, host, port);
        return null;
    }

    /// <summary>
    /// Connects over TCP; null, with the reason printed, when the server cannot be reached.
    /// </summary>
    static ReplicaConnection? ConnectTcp(string host, int port, string playerId, IWireRecords records)
    {
        try
        {
            return new ReplicaConnection(host, port, playerId, records);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or TimeoutException)
        {
            Console.Error.WriteLine($"cannot connect to {host}:{port}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Connects to the Steam user <c>--connect</c> names (<c>--transport steam</c>); null, with the reason printed, when it cannot.
    /// </summary>
    static ReplicaConnection? ConnectSteam(GameOptions game, string playerId, IWireRecords records)
    {
        if (SteamTransports.Connect(game.Connect!, out string? problem) is not { } link)
        {
            Console.Error.WriteLine($"cannot connect over Steam to {game.Connect}: {problem}");
            return null;
        }

        return new ReplicaConnection(link, $"steam:{game.Connect}", playerId, records);
    }

    /// <summary>
    /// Whether <paramref name="host"/> is this machine (a hub run beside the game): friends cannot join that, and the hub's own invite must stay.
    /// </summary>
    static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address);

    /// <summary>
    /// Shows the friends what this player joined (Rich Presence <c>connect</c>, so their Join Game follows): the lobby or address that was given, else the
    /// TCP address. A direct Steam id has no lobby to show.
    /// </summary>
    static void ShareJoin(GameOptions game, string host, int port)
    {
        var target = game.Join ?? (SteamTransports.Wanted(game) || IsLocal(host) ? null : JoinTarget.ForAddress(host, port));
        if (target is { } join) SteamSession.Current?.Share(join);
    }

    /// <summary>
    /// The server refused the client's mods: logs what differs, then exits 3 without a window (<c>--no-gpu</c>), else lets the game start on its title
    /// (null) where <see cref="ModParityPrompt"/> offers to fix it, as no server's world is shown.
    /// </summary>
    static int? RefusedForMods(ModParityRefusal refusal, GameOptions game, WorldOptions world)
    {
        refusal.Log();
        if (world.NoGpu) return 3;

        ModParityPrompt.Set(refusal);
        (world.X, world.Z, world.Town, world.Zone) = (Title.TitleComposition.Focus.X, Title.TitleComposition.Focus.Z, null, null);
        game.BootsToTitle = world.Screenshot is null;
        game.Connect = null;
        return null;
    }

    /// <summary>
    /// Splits <paramref name="address"/> at its last colon.
    /// </summary>
    static bool TryParse(string address, out string host, out int port)
    {
        int colon = address.LastIndexOf(':');
        host = colon > 0 ? address[..colon] : "";
        port = 0;
        host = host.Trim('[', ']');
        return colon > 0 && int.TryParse(address[(colon + 1)..], out port) && port is > 0 and < 65536;
    }

    /// <summary>
    /// The player id when none is given: the user's name.
    /// </summary>
    static string DefaultPlayerId()
    {
        string id = "player-" + Environment.UserName;
        return HubProtocol.IsPlayerId(id) ? id : "player";
    }

    /// <summary>
    /// Waits for the seat and the first frame; the exit code when the server refuses or does not answer.
    /// </summary>
    static int? AwaitSeat(ReplicaConnection connection)
    {
        var watch = Stopwatch.StartNew();
        while (connection.Latest is null)
        {
            if (connection.State == LinkState.Rejected)
            {
                Console.Error.WriteLine($"the server refused: {connection.RejectReason}");
                return 3;
            }

            if (connection.State == LinkState.Closed || watch.Elapsed > Wait)
            {
                Console.Error.WriteLine(connection.State == LinkState.Closed
                    ? $"the connection closed: {connection.Link.CloseReason}{(connection.Link.LastFailure is { } failure ? "; " + failure : "")}"
                    : "the server sent nothing");
                return 3;
            }

            Thread.Sleep(10);
        }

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
    /// The leader of the seat's active squad in <paramref name="snapshot"/> (else the first of its characters in it, else any player's); null when it
    /// shows no player character. The camera goes there when the seat starts and when the server's world changes.
    /// </summary>
    internal static CharacterSnapshot? SeatLeader(WorldSnapshot snapshot)
    {
        var squad = snapshot.PlayerSquads.FirstOrDefault(s => s.Id == snapshot.ActiveSquad) ?? snapshot.PlayerSquads.FirstOrDefault();
        var wanted = squad is null ? [] : squad.Members.Prepend(squad.Leader).ToList();
        return wanted.Select(id => snapshot.Characters.FirstOrDefault(c => c.Id == id)).FirstOrDefault(c => c is not null)
            ?? snapshot.Characters.FirstOrDefault(c => c.IsPlayer);
    }
}
