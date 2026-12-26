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
sealed class SeatJoiner(HubSettings settings, HubReplies replies, HubModeration moderation, HubRules rules, HubChatChannels chatChannels)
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
    /// Moves every client that is joining one step on: its seat found, or its join asked for, or refused when it takes too long.
    /// </summary>
    public void Step(World world, IReadOnlyList<HubClient> clients, int epoch, int sendRate)
    {
        SetMode(world);
        for (int i = 0; i < clients.Count; i++)
        {
            var client = clients[i];
            if (client.Phase != ClientPhase.Joining) continue;
            if (!Admit(world.Players, client, clients)) continue;

            if (FindSeat(world, client.MemberId!) is { } seat) Seat(world, client, seat, clients, epoch, sendRate);
            else if (!WaitForRecovery(world.Players, client, clients)) AskJoin(world, client);
        }

        for (int i = 0; i < clients.Count; i++)
        {
            var client = clients[i];
            if (client.Phase != ClientPhase.Active) CheckTimeout(client);
        }
    }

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
    /// Resolves the member once per world, checking capacity before recording a new association.
    /// </summary>
    bool Admit(PlayerRoster players, HubClient client, IReadOnlyList<HubClient> clients)
    {
        if (client.MemberId is not null) return true;

        string login = client.PlayerId!;
        client.MemberId = players.Logins.Resolve(players, login, client.KeyId);
        if (Full(client, clients))
        {
            replies.Reject(client, FullRefusal);
            return false;
        }

        bool Pending(string alias) => clients.Any(c => c.MemberId == alias && Counted(c));
        players.Logins.Remember(players, client.MemberId, login, client.KeyId, Pending);
        return true;
    }

    /// <summary>
    /// Whether seating <paramref name="client"/> would go beyond <see cref="HubSettings.MaxPlayers"/>: the other players, seated or with their join
    /// asked for, its own identity left out (a reconnect while its dropped connection lingers), already fill it. Never for the host.
    /// </summary>
    bool Full(HubClient client, IReadOnlyList<HubClient> clients)
    {
        if (settings.MaxPlayers <= 0 || client.IsHost) return false;

        int players = clients
            .Where(c => c != client && c.MemberId != client.MemberId && Counted(c))
            .Select(c => c.MemberId)
            .Distinct()
            .Count();
        return players >= settings.MaxPlayers;
    }

    /// <summary>
    /// Whether <paramref name="client"/> takes a place under <see cref="HubSettings.MaxPlayers"/>: seated, or joining with its seat asked for (so two
    /// new players in one pump cannot both pass the last place).
    /// </summary>
    static bool Counted(HubClient client) =>
        client.Phase == ClientPhase.Active && client.Seat is not null
        || client.Phase == ClientPhase.Joining && (client.JoinRequested || client.RecoverySince > 0);

    /// <summary>
    /// The remote seat held by the identity <paramref name="playerId"/>, or null.
    /// </summary>
    static PlayerSeat? FindSeat(World world, string playerId) => world.Players.Seats.FirstOrDefault(s => s.Id >= 1 && s.PlayerId == playerId);

    /// <summary>
    /// While the host watches Players, offer an unbound guest a vacant clan before founding one. The client waits up to 60 seconds for Welcome.
    /// </summary>
    static bool WaitForRecovery(PlayerRoster players, HubClient client, IReadOnlyList<HubClient> clients)
    {
        if (client.JoinRequested || client.IsHost || client.Announced || client.RecoverySince == 0) return false;
        if (players.Mode != PlayerMode.FreeClans || players.FactionOfPlayer(client.MemberId) is not null) return false;

        long now = Stopwatch.GetTimestamp();
        bool watching = clients.Any(c => c.IsHost && c.PlayersAskedAt is { } asked && Stopwatch.GetElapsedTime(asked, now).TotalSeconds < 3);
        if (!watching || !players.Factions.Skip(1).Any(f => !f.Dissolved && players.PresentSeatsOf(f) == 0)) return false;

        client.RecoverySince ??= now;
        if (Stopwatch.GetElapsedTime(client.RecoverySince.Value, now).TotalSeconds >= 30) return false;

        client.JoiningSince = now;
        return true;
    }

    /// <summary>
    /// Enqueues the host's join for the player, once; the seat shows up in a later pump. A clan founded for it is named after the player
    /// (<see cref="Factions.ClanMembership.DefaultName"/>); its id is a free one, never the player's identity (which every player would see). The
    /// host's connection on a world loaded from a save names the player faction instead, so the host plays the save's own party.
    /// </summary>
    void AskJoin(World world, HubClient client)
    {
        if (client.JoinRequested) return;

        client.RecoverySince = 0;
        client.JoinRequested = true;
        string id = client.MemberId!;
        if (rules.MustAccept(client)) world.Players.MarkAwaitingRules(id);
        else world.Players.ClearAwaitingRules(id);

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
        if (!client.IsHost && clients.Any(c => c.Seat == seat && c.IsHost && c.Connection.IsOpen))
        {
            replies.Reject(client, "the host is playing this seat");
            return;
        }

        client.RecoverySince = 0;
        seat.PlayerName = client.PlayerName;
        bool held = false;
        foreach (var other in clients.Where(c => c != client && c.Seat == seat))
        {
            other.Connection.Close("replaced by a new connection");
            held = true;
        }

        bool awaitingRules = rules.MustAccept(client);
        if (awaitingRules)
        {
            seat.AwaitingRules = true;
            seat.Away = true;
            if (!OfflineProtection.Held(world, seat)) seat.LoadingView ??= new JoinHold(world, seat);
        }
        else
        {
            bool joining = !client.Announced;
            EnterWorld(world, client, seat, announce: !held && !client.Announced, holdLoading: joining);
        }

        client.Seat = seat;
        client.FactionIndex = seat.Faction.Index;
        client.NeedsResync = true;
        client.Phase = ClientPhase.Active;
        replies.Welcome(client, new Welcome(seat.Id, epoch, world.Tick, sendRate));
        if (!string.IsNullOrWhiteSpace(settings.Motd)) replies.Greet(client, settings.Motd);
        rules.Remind(client);
        moderation.Remind(client);
        if (!awaitingRules) chatChannels.BroadcastRosters(clients);
    }

    /// <summary>
    /// Releases a seat held for server join rules acceptance into the live world: marks it present, wakes sleepers, returns departed characters,
    /// selects a leader when none is selected yet, and requests a resync frame.
    /// </summary>
    internal static void ReleaseRules(World world, HubClient client, PlayerSeat seat)
    {
        seat.LoadingView = null;
        EnterWorld(world, client, seat, announce: !client.Announced, holdLoading: false);
        if (seat.Selection.Count == 0) Factions.SquadManagement.SelectLeader(world, seat);
        client.NeedsResync = true;
    }

    /// <summary>
    /// Brings <paramref name="seat"/> into the active world: clears awaiting-rules and away flags, wakes sleepers, returns departed characters, and
    /// optionally announces arrival and sets <see cref="PlayerSeat.LoadingView"/>.
    /// </summary>
    static void EnterWorld(World world, HubClient client, PlayerSeat seat, bool announce, bool holdLoading)
    {
        seat.AwaitingRules = false;
        world.Players.ClearAwaitingRules(seat.PlayerId);
        if (announce) SeatAnnouncer.Joined(world, seat);
        client.Announced = true;

        seat.Away = false;
        world.SystemOf<Population.PopulationSystem>()?.WakeSleepers(world, seat.Faction);
        world.ReturnDeparted();
        Population.SessionCommands.EnsureCoopCreator(world);
        if ((announce || holdLoading) && seat.Faction.DismantleStash is { RemovedCount: > 0 } stash)
            world.Post(seat.Faction, stash.LoginNotice());

        // A server-side load re-seats existing clients without a new client loading screen.
        if (holdLoading && !OfflineProtection.Held(world, seat)) seat.LoadingView ??= new JoinHold(world, seat);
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
