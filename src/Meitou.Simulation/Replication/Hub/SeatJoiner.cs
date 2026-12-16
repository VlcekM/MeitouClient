using System.Diagnostics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Seats the connections that proved who they are (docs/replication.md "Transport and fan-out", "Identity"), on the tick thread. An identity
/// already seated gets its seat again (a reconnect: the old connection of that seat is closed and the seat is no longer <see cref="Player.PlayerSeat.Away"/>); a
/// new one is put in by the host's own session command (<see cref="SeatJoinCommand"/>, which the world applies in its next inputs phase) and seated
/// once the roster has it. Seat 0 is never given. A player beyond <see cref="HubSettings.MaxPlayers"/> is refused.
/// </summary>
sealed class SeatJoiner(HubSettings settings, HubReplies replies)
{
    /// <summary>
    /// The most characters of the player's name a join's clan name takes.
    /// </summary>
    const int MaxClanName = 32;

    /// <summary>
    /// The refusal of a player beyond <see cref="HubSettings.MaxPlayers"/>.
    /// </summary>
    const string FullRefusal = "the server is full";

    /// <summary>
    /// Whether <see cref="HubSettings.Mode"/> and <see cref="HubSettings.MutualWar"/> were put to the world already.
    /// </summary>
    bool _modeSet;

    /// <summary>
    /// Forgets that the mode and mutual war were set (a new world).
    /// </summary>
    public void NewWorld() => _modeSet = false;

    /// <summary>
    /// Moves every client that is joining one step on: its seat found, or its join asked for, or refused when it takes too long; then the Meitou
    /// returns' notices owed reach the players whose client has the world (<see cref="Trading.MeitouReturns.Deliver"/>).
    /// </summary>
    public void Step(World world, IReadOnlyList<HubClient> clients, int epoch, int sendRate)
    {
        SetMode(world);
        foreach (var client in clients.Where(c => c.Phase == ClientPhase.Joining).ToList())
        {
            if (Full(client, clients)) replies.Reject(client, FullRefusal);
            else if (FindSeat(world, client.PlayerId!) is { } seat) Seat(world, client, seat, clients, epoch, sendRate);
            else AskJoin(world, client);
        }

        foreach (var client in clients.Where(c => c.Phase != ClientPhase.Active)) CheckTimeout(client);
        world.MeitouLimit.Returns.Deliver(world, ReadySeats(clients));
    }

    /// <summary>
    /// The seats of the clients that play and run the world (their first whole frame sent and a seat interest message back), so a message posted
    /// now reaches them.
    /// </summary>
    static IEnumerable<PlayerSeat> ReadySeats(IReadOnlyList<HubClient> clients) =>
        clients
            .Where(c => c.Phase == ClientPhase.Active && !c.NeedsResync && c.Interested)
            .Select(c => c.Seat)
            .OfType<PlayerSeat>();

    /// <summary>
    /// Puts the roster in the configured mode, once, while the host holds the only seat; and turns mutual war on when configured, once per world.
    /// </summary>
    void SetMode(World world)
    {
        if (_modeSet) return;

        _modeSet = true;
        if (settings.Mode is { } mode && world.Players.Mode != mode && world.Players.Seats.Count == 1)
            world.Commands.Enqueue(new PlayerModeCommand(mode) { Tick = world.Tick });
        world.Players.Exchange.Disabled = settings.NoPlayerShops;
        if (settings.MutualWar && !world.Players.MutualWar) world.Commands.Enqueue(new MutualWarCommand(true) { Tick = world.Tick });
    }

    /// <summary>
    /// Whether seating <paramref name="client"/> would go beyond <see cref="HubSettings.MaxPlayers"/>: the other players, seated or with their join
    /// asked for, its own identity left out (a reconnect while its dropped connection lingers), already fill it. Never for the host.
    /// </summary>
    bool Full(HubClient client, IReadOnlyList<HubClient> clients)
    {
        if (settings.MaxPlayers <= 0 || client.IsHost) return false;

        int players = clients
            .Where(c => c != client && c.PlayerId != client.PlayerId && Counted(c))
            .Select(c => c.PlayerId)
            .Distinct()
            .Count();
        return players >= settings.MaxPlayers;
    }

    /// <summary>
    /// Whether <paramref name="client"/> takes a place under <see cref="HubSettings.MaxPlayers"/>: seated, or joining with its seat asked for (so two
    /// new players in one pump cannot both pass the last place).
    /// </summary>
    static bool Counted(HubClient client) =>
        client.Phase == ClientPhase.Active && client.Seat is not null || client.Phase == ClientPhase.Joining && client.JoinRequested;

    /// <summary>
    /// The remote seat held by the identity <paramref name="playerId"/>, or null.
    /// </summary>
    static PlayerSeat? FindSeat(World world, string playerId) => world.Players.Seats.FirstOrDefault(s => s.Id >= 1 && s.PlayerId == playerId);

    /// <summary>
    /// Enqueues the host's join for the player, once; the seat shows up in a later pump. A clan founded for it is named after the player
    /// (<see cref="Factions.ClanMembership.DefaultName"/>); its id is a free one, never the player's identity (which every player would see). The
    /// host's connection on a world loaded from a save names the player faction instead, so the host plays the save's own party.
    /// </summary>
    static void AskJoin(World world, HubClient client)
    {
        if (client.JoinRequested) return;

        client.JoinRequested = true;
        string id = client.PlayerId!;
        string name = client.PlayerName!;
        string clanName = Factions.ClanMembership.DefaultName(name.Length > MaxClanName ? name[..MaxClanName] : name);
        string? clanId = client.IsHost && world.Start.FromSave ? PlayerFactionId(world) : null;
        world.Commands.Enqueue(new SeatJoinCommand(clanId, clanName) { PlayerId = id, PlayerName = name, Tick = world.Tick });
    }

    /// <summary>
    /// The player faction's record id, or null when the world has no relation table or the table lacks it.
    /// </summary>
    static string? PlayerFactionId(World world) => EventLog.Relations(world)?.FactionOf(world.Players.Factions[0].Index)?.Id;

    /// <summary>
    /// Gives <paramref name="client"/> <paramref name="seat"/>: any other connection holding it is closed, the seat takes the name the player joined
    /// with now, the players are told it joined unless it took the seat over or was told before a load (<see cref="SeatAnnouncer"/>), the client is
    /// welcomed and its view starts at its characters.
    /// </summary>
    void Seat(World world, HubClient client, PlayerSeat seat, IReadOnlyList<HubClient> clients, int epoch, int sendRate)
    {
        seat.PlayerName = client.PlayerName;
        bool held = false;
        foreach (var other in clients.Where(c => c != client && c.Seat == seat))
        {
            other.Connection.Close("replaced by a new connection");
            held = true;
        }

        if (!held && !client.Announced) SeatAnnouncer.Joined(world, seat);
        client.Announced = true;

        seat.Away = false;
        world.SystemOf<Population.PopulationSystem>()?.WakeSleepers(world, seat.Faction);
        world.ReturnDeparted();
        world.MeitouLimit.Returns.Sweep(world);
        Population.SessionCommands.EnsureCoopCreator(world);
        client.Seat = seat;
        client.FactionIndex = seat.Faction.Index;
        client.NeedsResync = true;
        client.Phase = ClientPhase.Active;
        replies.Welcome(client, new Welcome(seat.Id, epoch, world.Tick, sendRate));
        if (!string.IsNullOrWhiteSpace(settings.Motd)) replies.Greet(client, settings.Motd);
    }

    /// <summary>
    /// Refuses a connection that has been joining for longer than <see cref="HubSettings.JoinTimeout"/>.
    /// </summary>
    void CheckTimeout(HubClient client)
    {
        if (Stopwatch.GetElapsedTime(client.JoiningSince) <= settings.JoinTimeout) return;

        string reason = client.Phase switch
        {
            ClientPhase.AwaitHello => "no hello",
            ClientPhase.AwaitProof => "no proof of the player key",
            _ => "no seat could be made",
        };
        replies.Reject(client, reason);
    }
}
