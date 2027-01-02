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
sealed class SeatJoiner(HubSettings settings, HubReplies replies, HubModeration moderation, HubRules rules, HubChatChannels chatChannels,
    HubTickets tickets, HubActivity activity)
{
    /// <summary>
    /// The most characters of the player's name a join's clan name takes.
    /// </summary>
    const int MaxClanName = 32;

    /// <summary>
    /// The capped admission rate (players per second) used while the server is under sustained tick load.
    /// </summary>
    const double BusyJoinRate = 2.0;

    /// <summary>
    /// How often a queued client is re-sent its <see cref="QueueStatus"/> even when its position has not changed.
    /// </summary>
    const double QueueRefreshSeconds = 2.0;

    /// <summary>
    /// Whether <see cref="HubSettings.Mode"/> and <see cref="HubSettings.MutualWar"/> were put to the world already.
    /// </summary>
    bool _modeSet;

    /// <summary>
    /// The clock when <see cref="StepQueue"/> last refilled <see cref="_admitTokens"/> (0: none yet).
    /// </summary>
    long _lastQueueTick;

    /// <summary>
    /// Fractional login admission slots accumulated at the active join rate.
    /// </summary>
    double _admitTokens;

    /// <summary>
    /// Reusable list of queued clients for <see cref="StepQueue"/> so idle frames allocate nothing.
    /// </summary>
    readonly List<HubClient> _queued = [];

    /// <summary>
    /// Distinct members counted against the player limit. The tick thread clears their identities after each admission check.
    /// </summary>
    readonly HashSet<string?> _countedMembers = [];

    /// <summary>
    /// Forgets that the mode and mutual war were set (a new world).
    /// </summary>
    public void NewWorld() => _modeSet = false;

    /// <summary>
    /// Moves queued clients toward admission, then moves every joining client one step on: its seat found, or its join asked for, or refused when
    /// it takes too long.
    /// </summary>
    public void Step(World world, IReadOnlyList<HubClient> clients, int epoch, int sendRate, bool overloaded = false)
    {
        SetMode(world);
        StepQueue(world, clients, overloaded);

        bool anySeated = false;
        for (int i = 0; i < clients.Count; i++)
        {
            var client = clients[i];
            if (client.Phase != ClientPhase.Joining) continue;
            if (!Admit(world.Players, client, clients)) continue;

            if (FindSeat(world, client.MemberId!) is { } seat)
            {
                if (Seat(world, client, seat, clients, epoch, sendRate)) anySeated = true;
            }
            else if (!WaitForRecovery(world.Players, client, clients)) AskJoin(world, client, clients);
        }

        if (anySeated) chatChannels.BroadcastRosters(clients);

        for (int i = 0; i < clients.Count; i++)
        {
            var client = clients[i];
            if (client.Phase is not (ClientPhase.Active or ClientPhase.Queued)) CheckTimeout(client);
        }
    }

    /// <summary>
    /// Admits queued clients in FIFO order at the configured (or load-reduced) join rate while capacity allows (host and admins bypass immediately),
    /// and sends updated <see cref="QueueStatus"/> messages to those still waiting.
    /// </summary>
    void StepQueue(World world, IReadOnlyList<HubClient> clients, bool overloaded)
    {
        _queued.Clear();
        long now = 0;
        for (int i = 0; i < clients.Count; i++)
        {
            var c = clients[i];
            if (c.Phase != ClientPhase.Queued || !c.Connection.IsOpen) continue;
            if (c.IsHost || c.IsAdmin)
            {
                if (now == 0) now = Stopwatch.GetTimestamp();
                AdmitFromQueue(c, now);
                continue;
            }

            _queued.Add(c);
        }

        if (_queued.Count == 0) return;

        if (now == 0) now = Stopwatch.GetTimestamp();
        // A fixed 15 Hz clock alone says nothing about spare time. The host still reports actual overload.
        bool shifted = world.Settings.Server?.FixedSlowshift != true && world.TickSeconds > world.Settings.TickSeconds;
        bool busy = overloaded || world.ReduceBackgroundWork || shifted;
        double rate = settings.JoinRate > 0 ? (busy ? Math.Min(settings.JoinRate, BusyJoinRate) : settings.JoinRate) : 0;
        if (rate > 0) RefillAdmitTokens(rate, now);

        bool serverFull = false;
        int firstWaiting = 0;
        while (firstWaiting < _queued.Count && (rate <= 0 || _admitTokens >= 1.0))
        {
            var client = _queued[firstWaiting];
            string memberId = client.MemberId ?? world.Players.Logins.Resolve(world.Players, client.PlayerId!, client.KeyId);
            if (FullFor(client, memberId, clients))
            {
                if (settings.MaxQueue <= 0)
                {
                    replies.Reject(client, HubProtocol.ServerFullRefusal);
                    firstWaiting++;
                    continue;
                }

                serverFull = true;
                break;
            }

            AdmitFromQueue(client, now);
            if (rate > 0) _admitTokens -= 1.0;

            firstWaiting++;
        }

        int total = _queued.Count - firstWaiting;
        if (total <= 0) return;

        var reason = serverFull ? QueueReason.Full : busy ? QueueReason.Busy : QueueReason.Pacing;
        for (int i = firstWaiting; i < _queued.Count; i++)
        {
            var client = _queued[i];
            var status = new QueueStatus(i - firstWaiting + 1, total, reason);
            if (status != client.LastQueueSent || Stopwatch.GetElapsedTime(client.LastQueueSentAt, now).TotalSeconds >= QueueRefreshSeconds)
            {
                client.LastQueueSent = status;
                client.LastQueueSentAt = now;
                replies.QueueStatus(client, status);
            }
        }
    }

    /// <summary>
    /// Refills <see cref="_admitTokens"/> from elapsed time at <paramref name="rate"/> players per second, keeping a small burst cap so low-rate
    /// server frames sustain the configured rate without dumping a large backlog after idle periods.
    /// </summary>
    void RefillAdmitTokens(double rate, long now)
    {
        if (_lastQueueTick == 0)
        {
            _lastQueueTick = now;
            _admitTokens = 1.0;
            return;
        }

        double elapsed = Stopwatch.GetElapsedTime(_lastQueueTick, now).TotalSeconds;
        _lastQueueTick = now;
        double cap = Math.Max(1.0, rate * 0.25);
        _admitTokens = Math.Min(cap, _admitTokens + elapsed * rate);
    }

    /// <summary>
    /// Moves a queued client into <see cref="ClientPhase.Joining"/> and resets its join timer and queue notice state.
    /// </summary>
    static void AdmitFromQueue(HubClient client, long now)
    {
        client.Phase = ClientPhase.Joining;
        client.JoiningSince = now;
        client.LastQueueSent = null;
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
        world.Players.HideClockVoters = settings.HideSpeedVoters;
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
            if (settings.MaxQueue > 0 && QueuedCount(clients, client) < settings.MaxQueue)
            {
                client.MemberId = null;
                client.Phase = ClientPhase.Queued;
                client.LastQueueSent = null;
                client.LastQueueSentAt = 0;
                return false;
            }

            replies.Reject(client, HubProtocol.ServerFullRefusal);
            return false;
        }

        if (settings.Dedicated && !moderation.CheckName(players, client, clients)) return false;

        bool Pending(string alias) => clients.Any(c => c.MemberId == alias && Counted(c));
        players.Logins.Remember(players, client.MemberId, login, client.KeyId, Pending);
        return true;
    }

    /// <summary>
    /// Whether seating <paramref name="client"/> would go beyond <see cref="HubSettings.MaxPlayers"/>: the other players, seated or with their join
    /// asked for, its own identity left out (a reconnect while its dropped connection lingers), already fill it. Never for the host or an admin.
    /// </summary>
    bool Full(HubClient client, IReadOnlyList<HubClient> clients) => FullFor(client, client.MemberId, clients);

    /// <summary>
    /// Capacity check for <paramref name="client"/> under resolved <paramref name="memberId"/> without mutating the client.
    /// </summary>
    bool FullFor(HubClient client, string? memberId, IReadOnlyList<HubClient> clients)
    {
        if (settings.MaxPlayers <= 0 || client.IsHost || client.IsAdmin) return false;

        for (int i = 0; i < clients.Count && _countedMembers.Count < settings.MaxPlayers; i++)
        {
            var other = clients[i];
            if (other != client && other.MemberId != memberId && Counted(other)) _countedMembers.Add(other.MemberId);
        }

        bool full = _countedMembers.Count >= settings.MaxPlayers;
        _countedMembers.Clear();
        return full;
    }

    /// <summary>
    /// Counts other open connections currently waiting in <see cref="ClientPhase.Queued"/>.
    /// </summary>
    static int QueuedCount(IReadOnlyList<HubClient> clients, HubClient excluding)
    {
        int count = 0;
        for (int i = 0; i < clients.Count; i++)
        {
            var other = clients[i];
            if (other != excluding && other.Phase == ClientPhase.Queued && other.Connection.IsOpen) count++;
        }

        return count;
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
    static PlayerSeat? FindSeat(World world, string playerId)
    {
        var seats = world.Players.Seats;
        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            if (seat.Id >= 1 && seat.PlayerId == playerId) return seat;
        }

        return null;
    }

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
    /// Enqueues the host's join for the player, once, under a name no other player goes by (<see cref="FreeName"/>); the seat shows up in a later
    /// pump. A clan founded for it is named after the player (<see cref="Factions.ClanMembership.DefaultName"/>); its id is a free one, never the
    /// player's identity (which every player would see). The host's connection on a world loaded from a save names the player faction instead, so the
    /// host plays the save's own party.
    /// </summary>
    void AskJoin(World world, HubClient client, IReadOnlyList<HubClient> clients)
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
        if (!settings.Dedicated) client.PlayerName = FreeName(client, clients);
        world.Commands.Enqueue(new SeatJoinCommand(clanId, clanName) { PlayerId = id, PlayerName = client.PlayerName, Tick = world.Tick });
    }

    /// <summary>
    /// The player faction's record id, or null when the world has no relation table or the table lacks it.
    /// </summary>
    static string? PlayerFactionId(World world) => EventLog.Relations(world)?.FactionOf(world.Players.Factions[0].Index)?.Id;

    /// <summary>
    /// Gives <paramref name="client"/> <paramref name="seat"/>: any other connection holding it is closed, the seat takes the name the player joined
    /// with now (<see cref="FreeName"/>), the players are told it joined unless it took the seat over or was told before a load
    /// (<see cref="SeatAnnouncer"/>), the client is welcomed and its view starts at its characters. Returns true when a roster broadcast is needed.
    /// </summary>
    bool Seat(World world, HubClient client, PlayerSeat seat, IReadOnlyList<HubClient> clients, int epoch, int sendRate)
    {
        if (!client.IsHost && clients.Any(c => c.Seat == seat && c.IsHost && c.Connection.IsOpen))
        {
            replies.Reject(client, "the host is playing this seat");
            return false;
        }

        client.RecoverySince = 0;
        if (!settings.Dedicated) client.PlayerName = FreeName(client, clients);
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

        if (!client.CountedJoin)
        {
            activity.Join(reconnected: !client.JoinRequested);
            client.CountedJoin = true;
        }

        client.Seat = seat;
        client.FactionIndex = seat.Faction.Index;
        client.NeedsResync = true;
        client.Phase = ClientPhase.Active;
        replies.Welcome(client, new Welcome(seat.Id, epoch, world.Tick, sendRate));
        if (!string.IsNullOrWhiteSpace(settings.Motd)
            || !string.IsNullOrWhiteSpace(settings.DiscordUrl)
            || !string.IsNullOrWhiteSpace(settings.KofiUrl))
            replies.Greet(client, settings.Motd, settings.DiscordUrl, settings.KofiUrl);
        rules.Remind(client);
        moderation.Remind(client);
        tickets.Refresh(client);
        return !awaitingRules;
    }

    /// <summary>
    /// The name <paramref name="client"/> goes by in the world: its own, or, while another player seated or joining goes by it (any case),
    /// "Name (2)", "Name (3)" and so on. The same player's older connection does not count. Whispers, channel invites, ignores and the server's console
    /// find a player by the name shown, so two of one name could not be reached (engine choice, #4672). The player keeps it while connected.
    /// </summary>
    internal static string FreeName(HubClient client, IReadOnlyList<HubClient> clients, Func<string, bool>? reserved = null)
    {
        string name = client.PlayerName!;
        for (int i = 0; i < clients.Count; i++)
        {
            var other = clients[i];
            if (Competes(client, other) && string.Equals(name, other.PlayerName, StringComparison.OrdinalIgnoreCase))
                return NumberedName(client, clients, reserved);
        }

        return name;
    }

    /// <summary>
    /// Whether this other connection reserves its name for a different player.
    /// </summary>
    static bool Competes(HubClient client, HubClient other) =>
        other != client && other.MemberId != client.MemberId && other.PlayerName is not null && Counted(other);

    /// <summary>
    /// Only a collision needs a set for repeated suffix checks.
    /// </summary>
    static string NumberedName(HubClient client, IReadOnlyList<HubClient> clients, Func<string, bool>? reserved)
    {
        string name = client.PlayerName!;
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < clients.Count; i++)
        {
            var other = clients[i];
            if (Competes(client, other)) taken.Add(other.PlayerName!);
        }

        for (int n = 2; ; n++)
        {
            string suffix = $" ({n})";
            string start = name;
            while (!HubProtocol.IsPlayerId(start + suffix)) start = start[..^1];

            string free = start + suffix;
            if (!taken.Contains(free) && reserved?.Invoke(free) != true) return free;
        }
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
        if (client.Phase == ClientPhase.Downloading) return;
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
