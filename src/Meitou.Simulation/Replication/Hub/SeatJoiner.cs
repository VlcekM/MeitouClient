using System.Diagnostics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Seats the connections that said hello (docs/replication.md "Transport and fan-out", "Joining"), on the tick thread. A player id already seated
/// gets its seat again (a reconnect: the old connection of that seat is closed and the seat is no longer <see cref="Player.PlayerSeat.Away"/>); a
/// new one is put in by the host's own session command (<see cref="SeatJoinCommand"/>, which the world applies in its next inputs phase) and seated
/// once the roster has it. Seat 0 is never given.
/// </summary>
sealed class SeatJoiner(HubSettings settings, HubReplies replies)
{
    /// <summary>
    /// The text a clan founded for a player is named by.
    /// </summary>
    const string ClanPrefix = "clan_";

    /// <summary>
    /// The longest clan name a join asks for (characters of the player id).
    /// </summary>
    const int MaxClanName = 32;

    /// <summary>
    /// Whether <see cref="HubSettings.Mode"/> was put to the world already.
    /// </summary>
    bool _modeSet;

    /// <summary>
    /// Forgets that the mode was set (a new world).
    /// </summary>
    public void NewWorld() => _modeSet = false;

    /// <summary>
    /// Moves every client that is joining one step on: its seat found, or its join asked for, or refused when it takes too long.
    /// </summary>
    public void Step(World world, IReadOnlyList<HubClient> clients, int epoch, int sendTicks)
    {
        SetMode(world);
        foreach (var client in clients.Where(c => c.Phase == ClientPhase.Joining).ToList())
        {
            if (FindSeat(world, client.PlayerId!) is { } seat) Seat(world, client, seat, clients, epoch, sendTicks);
            else AskJoin(world, client);
        }

        foreach (var client in clients.Where(c => c.Phase != ClientPhase.Active)) CheckTimeout(client);
    }

    /// <summary>
    /// Puts the roster in the configured mode, once, while the host holds the only seat.
    /// </summary>
    void SetMode(World world)
    {
        if (_modeSet || settings.Mode is not { } mode) return;

        _modeSet = true;
        if (world.Players.Mode != mode && world.Players.Seats.Count == 1) world.Commands.Enqueue(new PlayerModeCommand(mode) { Tick = world.Tick });
    }

    /// <summary>
    /// The remote seat held by <paramref name="playerId"/>, or null.
    /// </summary>
    static PlayerSeat? FindSeat(World world, string playerId) => world.Players.Seats.FirstOrDefault(s => s.Id >= 1 && s.PlayerId == playerId);

    /// <summary>
    /// Enqueues the host's join for the player, once; the seat shows up in a later pump.
    /// </summary>
    static void AskJoin(World world, HubClient client)
    {
        if (client.JoinRequested) return;

        client.JoinRequested = true;
        string id = client.PlayerId!;
        string name = id.Length > MaxClanName ? id[..MaxClanName] : id;
        world.Commands.Enqueue(new SeatJoinCommand(ClanPrefix + id, name) { PlayerId = id, Tick = world.Tick });
    }

    /// <summary>
    /// Gives <paramref name="client"/> <paramref name="seat"/>: any other connection holding it is closed, the players are told it joined unless it took
    /// the seat over or was told before a load (<see cref="SeatAnnouncer"/>), the client is welcomed and its view starts at its characters.
    /// </summary>
    void Seat(World world, HubClient client, PlayerSeat seat, IReadOnlyList<HubClient> clients, int epoch, int sendTicks)
    {
        bool held = false;
        foreach (var other in clients.Where(c => c != client && c.Seat == seat))
        {
            other.Connection.Close("replaced by a new connection");
            held = true;
        }

        if (!held && !client.Announced) SeatAnnouncer.Joined(world, seat);
        client.Announced = true;

        seat.Away = false;
        client.Seat = seat;
        client.FactionIndex = seat.Faction.Index;
        client.NeedsResync = true;
        client.Phase = ClientPhase.Active;
        replies.Welcome(client, new Welcome(seat.Id, epoch, world.Tick, sendTicks));
    }

    /// <summary>
    /// Refuses a connection that has been joining for longer than <see cref="HubSettings.JoinTimeout"/>.
    /// </summary>
    void CheckTimeout(HubClient client)
    {
        if (Stopwatch.GetElapsedTime(client.JoiningSince) <= settings.JoinTimeout) return;

        replies.Reject(client, client.Phase == ClientPhase.AwaitHello ? "no hello" : "no seat could be made");
    }
}
