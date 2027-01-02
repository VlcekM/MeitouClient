using System.Diagnostics;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Everything the hub takes from its clients, on the tick thread (docs/replication.md "Transport and fan-out"): new connections, the hello, commands
/// (read with the connection's seat, through <see cref="CommandGate"/>, enqueued), interest messages (set the seat's view), chat messages (to
/// <see cref="HubChat"/>), and the drop of connections that closed, stalled or went quiet.
/// </summary>
sealed class HubInbound(HubSettings settings, HubStats stats, CommandWire wire, HubReplies replies, HubHost host, HubAdmins admins,
    HubModeration moderation, HubRules rules, HubChat chat, HubChatChannels chatChannels, HubVoice voice, HubTickets tickets)
{
    #region Connections

    /// <summary>
    /// Wrong join passwords so far, by client address.
    /// </summary>
    readonly LoginLockout _passwordLockout = new();

    /// <summary>
    /// Decides what a client's commands may do.
    /// </summary>
    readonly CommandGate _gate = new(wire);

    /// <summary>
    /// Reads the messages.
    /// </summary>
    readonly WireReader _reader = new();

    /// <summary>
    /// Answers the clients' queries.
    /// </summary>
    readonly HubQueries _queries = new(replies, host);

    /// <summary>
    /// The clients of the pump in progress (for the host's requests and queries).
    /// </summary>
    IReadOnlyList<HubClient> _clients = [];

    /// <summary>
    /// Optional dedicated operator feed of admin actions accepted from connected clients on the tick thread.
    /// </summary>
    internal Action<AdminAuditEvent>? AdminAction { get; set; }

    /// <summary>
    /// Accepts a batch within the total or pending connection budget. Count unseated clients only once, on the first arrival.
    /// </summary>
    public void Accept(IListener listener, List<HubClient> clients)
    {
        int remaining = settings.MaxClients > 0 ? settings.MaxClients - clients.Count : int.MaxValue;
        for (int i = 0; i < IListener.MaxPending && listener.TryAccept(out var connection); i++)
        {
            if (i == 0 && settings.MaxUnseated > 0)
            {
                int pending = clients.Count(c => c.Seat is null);
                remaining = Math.Min(remaining, settings.MaxUnseated - pending);
            }

            if (remaining <= 0)
            {
                connection.Close(HubProtocol.LoginQueueFullRefusal);
                connection.Dispose();
                continue;
            }

            remaining--;
            clients.Add(new HubClient(connection));
        }
    }

    /// <summary>
    /// Drops the clients whose connection closed, stalled or has been quiet too long. Their seats stay, away and
    /// looking nowhere (<see cref="LeaveSeat"/>).
    /// </summary>
    public void Cull(World world, List<HubClient> clients)
    {
        bool anyLeftSeat = false;
        for (int i = 0; i < clients.Count;)
        {
            var client = clients[i];
            var connection = client.Connection;
            if (connection.StalledFor > settings.StallTimeout) connection.Close("stalled");
            else if (Stopwatch.GetElapsedTime(client.LastMessageAt) > settings.IdleTimeout) connection.Close("idle");

            if (connection.IsOpen)
            {
                i++;
                continue;
            }

            bool wasSeated = client.Seat is { AwaitingRules: false };
            if (client.CountedJoin) stats.Activity.Disconnect();
            clients.RemoveAt(i);
            connection.Dispose();
            LeaveSeat(world, client, clients);
            if (wasSeated) anyLeftSeat = true;
        }

        if (anyLeftSeat) chatChannels.BroadcastRosters(clients);
    }

    /// <summary>
    /// Clear a member's pending rules only after its last connection leaves, even when it never got a seat.
    /// The seat of a client that is gone is marked <see cref="Player.PlayerSeat.Away"/> and stops looking anywhere (so the simulation no longer keeps
    /// what is round its view at full rate and its faction can fall asleep), unless another connection holds the seat now. The players are told it
    /// left when they were told it joined. A faction nobody plays any more sits down (<see cref="AwayRest"/>).
    /// </summary>
    static void LeaveSeat(World world, HubClient client, List<HubClient> rest)
    {
        var seat = client.Seat;
        string? pending = client.MemberId;
        foreach (var other in rest)
        {
            if (other.MemberId == pending) pending = null;
            if (other.Seat == seat) seat = null;
            if (pending is null && seat is null) return;
        }

        if (pending is not null) world.Players.ClearAwaitingRules(pending);
        if (seat is null) return;

        bool awaitingRules = seat.AwaitingRules;
        seat.AwaitingRules = false;
        seat.ViewPosition = null;
        seat.LoadingView = null;
        seat.Away = true;
        Population.SessionCommands.AbandonCreation(world, seat);
        Population.SessionCommands.EnsureCoopCreator(world);
        if (client.Announced) SeatAnnouncer.Left(world, seat);
        world.DepartOffline();
        if (!awaitingRules && !seat.Retired) AwayRest.Left(world, seat);
    }

    /// <summary>
    /// Sends every client back to joining (a world was loaded: the seats are the new world's).
    /// </summary>
    public static void Reseat(IEnumerable<HubClient> clients)
    {
        foreach (var client in clients.Where(c => c.Phase >= ClientPhase.Joining))
        {
            client.Phase = ClientPhase.Joining;
            client.Seat = null;
            client.FactionIndex = -1;
            client.FallbackView = null;
            client.MemberId = null;
            client.PlayersAskedAt = null;
            client.RecoverySince = null;
            client.JoinRequested = false;
            client.JoiningSince = Stopwatch.GetTimestamp();
            client.ClearBaselines();
            client.NeedsResync = true;
        }
    }

    /// <summary>
    /// The seated clients' faction (it can change: a client whose seat moved to another is sent everything again) and, for one that has said nothing
    /// of its view, a view at its first character.
    /// </summary>
    public void Refresh(World world, IEnumerable<HubClient> clients)
    {
        foreach (var client in clients)
        {
            if (client.Phase != ClientPhase.Active) continue;

            var seat = client.Seat!;
            if (client.FactionIndex != seat.Faction.Index) client.NeedsResync = true;   // the seat moved to another faction: its overlays start over
            client.FactionIndex = seat.Faction.Index;
            if (seat.ViewPosition is null && client.FallbackView is null) client.FallbackView = FirstCharacter(world, seat);
        }
    }

    /// <summary>
    /// Where the first shown (alive, not departed) character of the active squad of <paramref name="seat"/> is drawn, else of its faction, or null:
    /// the one the last publish's character list would give, read from the table so no publish is forced.
    /// </summary>
    static Vector3? FirstCharacter(World world, Player.PlayerSeat seat)
    {
        var table = world.Characters;
        var hot = table.Previous;
        Vector3? first = null;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (!hot[slot].Alive || table.Cold(slot) is not { IsPlayer: true, Departed: false } c || c.Faction != seat.Faction.Index) continue;
            if (c.SquadId == seat.Squad) return world.DrawnPositionOf(slot);

            first ??= world.DrawnPositionOf(slot);
        }

        return first;
    }

    #endregion

    #region Messages

    /// <summary>
    /// Takes up to <see cref="HubSettings.MaxMessagesPerPump"/> messages from each client.
    /// </summary>
    public void Receive(World world, IReadOnlyList<HubClient> clients)
    {
        _clients = clients;
        foreach (var client in clients)
        {
            for (int i = 0; i < settings.MaxMessagesPerPump && client.Connection.TryReceive(out var message); i++)
            {
                using (message) Handle(world, client, message);
            }

            if (client.BadMessages > settings.MaxBadMessages) replies.Reject(client, "too many unreadable messages");
        }
    }

    /// <summary>
    /// Acts on one message.
    /// </summary>
    void Handle(World world, HubClient client, PooledMessage message)
    {
        client.LastMessageAt = Stopwatch.GetTimestamp();
        if (message.Length == 0)
        {
            client.BadMessages++;
            return;
        }

        _reader.Reset(message.Memory[1..]);
        try
        {
            Dispatch(world, client, (ClientMessage)message.Span[0]);
        }
        catch (WireException)
        {
            client.BadMessages++;
        }
    }

    /// <summary>
    /// Acts on a message of <paramref name="kind"/>, its fields in the reader.
    /// </summary>
    void Dispatch(World world, HubClient client, ClientMessage kind)
    {
        switch (kind)
        {
            case ClientMessage.Hello:
                Hello(client);
                break;
            case ClientMessage.ModList:
                ModList(client);
                break;
            case ClientMessage.Proof:
                Proof(world.Players, client);
                break;
            case ClientMessage.Command:
                Command(world, client);
                break;
            case ClientMessage.Interest:
                Interest(client);
                break;
            case ClientMessage.SeatInterest:
                SeatInterest(world, client);
                break;
            case ClientMessage.Query:
                Query(world, client);
                break;
            case ClientMessage.Resync:
                client.NeedsResync = true;
                break;
            case ClientMessage.HostAuth:
                HostAuth(client);
                break;
            case ClientMessage.PasswordAuth:
                PasswordAuth(client);
                break;
            case ClientMessage.HostRequest:
                HostRequest(world, client);
                break;
            case ClientMessage.AdminAuth:
                AdminAuth(client);
                break;
            case ClientMessage.ToggleAdminColour:
                admins.ToggleColour(client);
                break;
            case ClientMessage.AdminLogout:
                admins.LogOut(world, client, _clients);
                break;
            case ClientMessage.Bye:
                host.SaidBye(client);
                client.Connection.Close("left");
                break;
            case ClientMessage.Ping:
                Ping(world, client);
                break;
            case ClientMessage.Chat:
                Chat(world, client);
                break;
            case ClientMessage.ChatChannelAction:
                ChatChannelAction(client);
                break;
            case ClientMessage.ChatTranslation:
                (client.ChatLanguage, client.ChatTranslation) = HubProtocol.ReadChatTranslation(_reader);
                break;
            case ClientMessage.Voice:
                Voice(world, client);
                break;
            case ClientMessage.Ticket:
                tickets.Receive(client, _clients, _reader);
                break;
            case ClientMessage.WarningSeen:
                WarningSeen(client);
                break;
            case ClientMessage.RulesAccepted:
                RulesAccepted(world, client);
                break;
            case ClientMessage.KeepAlive:
                break;
            default:
                client.BadMessages++;
                break;
        }
    }

    /// <summary>
    /// The hello: the protocol and the commands' schema must match, the name must be one, where the hub checks mods the client's manifest hash must be
    /// the server's, and it must carry a key; then the client is challenged. A hello of another version is read no further than its version.
    /// </summary>
    void Hello(HubClient client)
    {
        var (version, schema, name) = HubProtocol.ReadHello(_reader);
        if (client.Phase != ClientPhase.AwaitHello) client.BadMessages++;
        else if (version != HubProtocol.Version) replies.Reject(client, VersionRefusal(version));
        else if (schema != CommandWire.SchemaHash) replies.Reject(client, "the client's commands are not the server's (another game version)");
        else if (!HubProtocol.IsPlayerId(name)) replies.Reject(client, "no valid player name");
        else Challenge(client, name!);
    }

    /// <summary>
    /// The question for the server's mods, asked in the hello's place: they are sent and the connection is closed.
    /// </summary>
    void ModList(HubClient client)
    {
        if (client.Phase != ClientPhase.AwaitHello) client.BadMessages++;
        else if (settings.ModParity is { } parity) replies.ModList(client, parity);
        else replies.Reject(client, "the server does not tell its mods");
    }

    /// <summary>
    /// The refusal of a hello of protocol <paramref name="version"/>, which says which side is older.
    /// </summary>
    static string VersionRefusal(int version) => version < HubProtocol.Version
        ? $"the game is older than the server's (protocol {version}, the server's {HubProtocol.Version}): update the game to the server's version"
        : $"the server is older than the game (protocol {HubProtocol.Version}, the game's {version}): join with the server's game version";

    /// <summary>
    /// The rest of a hello of this version: the mods must be the server's and the key one; then the client is sent its challenge.
    /// </summary>
    void Challenge(HubClient client, string name)
    {
        string? modsHash = HubProtocol.ReadHelloModsHash(_reader);
        byte[] key = HubProtocol.ReadHelloKey(_reader);
        if (settings.ModDownloads is not null && modsHash?.StartsWith(ModPublisher.Prefix, StringComparison.Ordinal) == true)
        {
            client.Download = modsHash[ModPublisher.Prefix.Length..];
        }
        else if (settings.ModParity is { } parity && (modsHash != parity.Hash || CachedModsDiffer()))
        {
            if (settings.ModDownloads is null)
            {
                replies.RejectMods(client, parity);
                return;
            }

            client.OfferMods = true;
        }

        if (key.Length == 0)
        {
            replies.Reject(client, "the hello carries no player key");
            return;
        }

        (client.PlayerName, client.PublicKey, client.Nonce) = (name, key, JoinProof.NewNonce());
        client.Phase = ClientPhase.AwaitProof;
        replies.Challenge(client, client.Nonce);
    }

    /// <summary>
    /// A session using cached assets must refresh when only textures, meshes or sounds changed.
    /// </summary>
    bool CachedModsDiffer()
    {
        if (settings.ModDownloads is not { } downloads) return false;

        int left = Data.Parity.ModParityManifest.MaxMods;
        while (!_reader.IsAtEnd)
        {
            if (--left < 0) throw new WireException("Too many cached mods.");

            string? name = _reader.ReadString();
            string? digest = _reader.ReadString();
            if (name is null || digest is null) return true;
            if (downloads.Manifest.Packages.TryGetValue(name, out var package) && package.Digest != digest) return true;
        }

        return false;
    }

    /// <summary>
    /// The proof: the challenge must be signed by the hello's key. The player is then who the transport vouches for (a Steam user) or else who holds
    /// the key; a kicked or banned identity, or one that did not prove the server's join password, is refused unless the connection proved the host
    /// token (sent before the proof); else the client is joining.
    /// </summary>
    void Proof(PlayerRoster players, HubClient client)
    {
        byte[] signature = HubProtocol.ReadAnswer(_reader);
        if (client.Phase != ClientPhase.AwaitProof)
        {
            client.BadMessages++;
            return;
        }

        if (!JoinProof.Verify(client.PublicKey, client.Nonce, signature))
        {
            replies.Reject(client, "the player key's proof is wrong");
            return;
        }

        host.PlayerProven(client);
        client.KeyId = JoinProof.IdentityOf(client.PublicKey);
        string identity = client.Connection.PeerIdentity ?? (client.IsHost && settings.LocalSteamId != 0
            ? JoinProof.SteamIdentity(settings.LocalSteamId)
            : client.KeyId);

        if (moderation.Refusal(client, identity) is { } refusal) replies.Reject(client, refusal);
        else if (PasswordRefusal(client) is { } passwordRefusal) replies.Reject(client, passwordRefusal);
        else if (client.OfferMods) replies.RejectMods(client, settings.ModDownloads!.Manifest);
        else if (client.Download is { } digest)
        {
            client.Phase = ClientPhase.Downloading;
            settings.ModDownloads!.Serve(client.Connection, digest);
        }
        else EnterJoinOrQueue(players, client, identity);
    }

    /// <summary>
    /// Refusal reason when the server has a join password and <paramref name="client"/> (not the host) has not proven it; null when admitted.
    /// </summary>
    string? PasswordRefusal(HubClient client)
    {
        if (client.IsHost || settings.ServerPassword is not { Length: > 0 }) return null;

        return client.PasswordState switch
        {
            PasswordCheck.Ok => null,
            PasswordCheck.LockedOut => HubProtocol.PasswordLockedOutRefusal,
            PasswordCheck.Wrong => HubProtocol.WrongPasswordRefusal,
            _ => HubProtocol.PasswordRequiredRefusal,
        };
    }

    /// <summary>
    /// Moves a verified client into <see cref="ClientPhase.Queued"/> when the login queue or join rate limiter is enabled (host and admins bypass),
    /// or directly into <see cref="ClientPhase.Joining"/> otherwise. Rejects when the queue itself is full.
    /// </summary>
    void EnterJoinOrQueue(PlayerRoster players, HubClient client, string identity)
    {
        admins.Restore(client, identity);
        bool useQueue = !client.IsHost && !client.IsAdmin && (settings.JoinRate > 0 || settings.MaxQueue > 0);
        if (useQueue && settings.MaxQueue > 0 && QueuedCount(client) >= settings.MaxQueue)
        {
            replies.Reject(client, HubProtocol.LoginQueueFullRefusal);
            return;
        }

        client.PlayerId = identity;

        // Refuse a taken name before a long wait. Admission checks again because names can change while queued.
        if (useQueue && settings.Dedicated && !moderation.CheckName(players, client)) return;
        if (!settings.Dedicated) moderation.NoteConnection(client);

        client.LastQueueSent = null;
        client.LastQueueSentAt = 0;
        client.Phase = useQueue ? ClientPhase.Queued : ClientPhase.Joining;

        // A slow handshake must not use up the time its seat needs: the seat would be made for a client already refused.
        client.JoiningSince = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Counts other open connections currently waiting in <see cref="ClientPhase.Queued"/>.
    /// </summary>
    int QueuedCount(HubClient excluding)
    {
        int count = 0;
        for (int i = 0; i < _clients.Count; i++)
        {
            var other = _clients[i];
            if (other != excluding && other.Phase == ClientPhase.Queued && other.Connection.IsOpen) count++;
        }

        return count;
    }

    /// <summary>
    /// The join password proof (once challenged, before <see cref="Proof"/>): verified against <see cref="HubSettings.ServerPassword"/> with per-IP
    /// lockout on failures.
    /// </summary>
    void PasswordAuth(HubClient client)
    {
        byte[] answer = HubProtocol.ReadAnswer(_reader);
        if (client.Phase != ClientPhase.AwaitProof || client.Nonce is not { } nonce)
        {
            client.BadMessages++;
            return;
        }

        if (settings.ServerPassword is not { Length: > 0 } expected)
        {
            client.PasswordState = PasswordCheck.Ok;
            return;
        }

        string address = HubAdmins.AddressOf(client.Connection.Remote);
        if (_passwordLockout.IsLockedOut(address))
        {
            client.PasswordState = PasswordCheck.LockedOut;
            return;
        }

        if (JoinProof.ProvesPassword(expected, nonce, answer))
        {
            _passwordLockout.Forget(address);
            client.PasswordState = PasswordCheck.Ok;
        }
        else
        {
            _passwordLockout.CountFailure(address);
            client.PasswordState = PasswordCheck.Wrong;
        }
    }

    /// <summary>
    /// A ping: answered at once with the world's tick; the round trip the client measured is its ping in the host's list.
    /// </summary>
    void Ping(World world, HubClient client)
    {
        uint token = (uint)_reader.ReadVarUInt();
        int roundTripMs = HubProtocol.ReadRoundTrip(_reader);
        replies.Pong(client, token, world.Tick);
        if (roundTripMs >= 0) client.PingMs = roundTripMs;
    }

    /// <summary>
    /// The host proof (once challenged): the connection becomes the host's when it proves the server's token.
    /// </summary>
    void HostAuth(HubClient client)
    {
        byte[] answer = HubProtocol.ReadAnswer(_reader);
        if (client.Phase != ClientPhase.AwaitProof || client.Nonce is not { } nonce) client.BadMessages++;
        else host.Authenticate(client, nonce, answer);
    }

    /// <summary>
    /// An admin login (after the player's proof): the connection becomes an admin's when it proves the server's password.
    /// </summary>
    void AdminAuth(HubClient client)
    {
        byte[] answer = HubProtocol.ReadAnswer(_reader);
        if (client.Phase < ClientPhase.Queued) client.BadMessages++;
        else admins.Authenticate(client, client.Nonce!, answer, _clients);
    }

    /// <summary>
    /// A host request: carried out for the host's connection, refused for any other.
    /// </summary>
    void HostRequest(World world, HubClient client)
    {
        if (client.PlayerId is null)
        {
            client.BadMessages++;
            return;
        }

        var kind = (HostRequestKind)_reader.ReadByte();
        string text = _reader.ReadString() ?? "";
        host.Request(world, client, _clients, kind, text);
    }

    /// <summary>
    /// A command of a seated client: read with the connection's seat (never the payload's), through the gate (which lets an admin's debug commands by),
    /// then into the world's queue.
    /// </summary>
    void Command(World world, HubClient client)
    {
        if (client.Seat is not { } seat || seat.AwaitingRules) return;

        if (!wire.TryDecode(_reader, seat.Id, out var command, out _))
        {
            client.BadMessages++;
            stats.CountCommand(false);
            return;
        }

        if (command is Player.OrderCommand order && MoveRoutes.Read(_reader) is { } routes) command = order with { Routes = routes };

        bool taken = _gate.Admit(world, command!, client.IsAdmin, out var admitted) == CommandVerdict.Accepted;
        if (taken)
        {
            seat.LoadingView = null;
            if (admitted is not (Bodies.CameraViewCommand or FocusCommand)) seat.CommandedTick = world.Tick;
            if (admitted is Construction.DebugRemovePlayerBuilding remove) AuditBuildingRemoval(world, client, remove);
            stats.Activity.Command(world, seat, admitted);
            world.Commands.Enqueue(admitted);
        }

        stats.CountCommand(taken);
    }

    /// <summary>
    /// Logs an admin's level-editor deletion of a player-built site (with its children and stored item stacks) to stdout and <see cref="AdminAction"/>.
    /// </summary>
    void AuditBuildingRemoval(World world, HubClient client, Construction.DebugRemovePlayerBuilding remove)
    {
        if (world.Buildings.Find(remove.Site) is not { LevelPlacement: null } doomed) return;

        var sites = Construction.ConstructionSystem.EditorRemovalSites(world.Buildings, doomed);
        int items = CountStoredItems(world, sites);
        int children = sites.Count - 1;
        string building = !string.IsNullOrEmpty(doomed.CustomName) ? doomed.CustomName : doomed.Name.Length > 0 ? doomed.Name : doomed.Record;
        string faction = world.Players.Of(doomed.Owner)?.FactionName ?? EventLog.FactionName(world, doomed.Owner);
        string actor = string.IsNullOrWhiteSpace(client.PlayerName) ? client.PlayerId ?? "admin" : client.PlayerName;
        string actorTag = string.IsNullOrEmpty(client.PlayerId) ? "" : $" ({client.PlayerId})";
        string childWord = children == 1 ? "child" : "children";
        string stackWord = items == 1 ? "item stack" : "item stacks";
        string detail = $"unbuild {doomed.Id} ({building}) by {actor}{actorTag}, {children} {childWord}, {items} {stackWord}";
        int x = (int)doomed.Position.X;
        int z = (int)doomed.Position.Z;

        Console.WriteLine($"admin     {detail} [owner={faction}, X={x}, Z={z}]");
        AdminAction?.Invoke(new AdminAuditEvent(world, actor, faction, x, z, detail));
    }

    /// <summary>
    /// Counts the stored item stacks held in fixtures and machines across <paramref name="sites"/>.
    /// </summary>
    static int CountStoredItems(World world, List<Construction.BuildSite> sites)
    {
        int items = 0;
        foreach (var site in sites)
        {
            foreach (var fixture in world.Fixtures.OfBuilding(site.Id))
                if (fixture.Contents is { } grid) items += grid.Items.Count;

            if (world.Machines.Find(site.Id) is { } machine) items += Saving.MachineSave.Items(machine).Count;
        }

        return items;
    }

    /// <summary>
    /// An interest message: where the seat's player looks, if it is a place in the world.
    /// </summary>
    void Interest(HubClient client)
    {
        var view = _reader.ReadVector3();
        if (client.Seat is not { } seat) return;

        if (!IsInWorld(view))
        {
            client.BadMessages++;
            return;
        }

        if (!seat.AwaitingRules) seat.LoadingView = null;
        SetView(seat, view);
    }

    /// <summary>
    /// Both view message formats contribute to the same counter. Ignore repeats at the same point.
    /// </summary>
    void SetView(PlayerSeat seat, Vector3 view)
    {
        if (seat.ViewPosition == view) return;

        stats.Activity.ViewChanged();
        seat.ViewPosition = view;
    }

    /// <summary>
    /// A seat interest message: the seat's view, pointer, windows and settings, put on the seat, and the streams its connection wants. Values that are
    /// not places in the world are ignored.
    /// </summary>
    void SeatInterest(World world, HubClient client)
    {
        var message = SeatInterestMessage.Read(_reader);
        if (client.Seat is not { } seat) return;

        // The game first sends seat interest when the loading screen releases the session clock.
        if (!seat.AwaitingRules) seat.LoadingView = null;
        if (message.View is { } view && IsInWorld(view)) SetView(seat, view);

        var highlight = message.HighlightCentre is { } centre && IsInWorld(centre) ? centre : (Vector3?)null;
        bool machinesChanged = !message.ShownMachines.SequenceEqual(seat.ShownMachines);
        bool publishedChanged = machinesChanged
            || seat.Pointed != message.Pointed
            || seat.HighlightCentre != highlight
            || seat.HighlightReach != message.HighlightReach
            || seat.AllSelectedGrids != message.AllSelectedGrids
            || seat.VoiceMuted != message.VoiceMuted;

        seat.Pointed = message.Pointed;
        seat.HighlightCentre = highlight;
        seat.HighlightReach = message.HighlightReach;
        if (machinesChanged) seat.ShownMachines = message.ShownMachines;

        seat.AllSelectedGrids = message.AllSelectedGrids;
        seat.ShownInteriors = message.ShownInteriors;
        seat.Reach = message.Near > 0 ? new Player.PlayerSeat.ViewReach(message.Near, message.Gigantic > 0 ? message.Gigantic : message.Near) : null;
        seat.FormationDrag = message.FormationDrag;
        seat.SquadFormations = message.SquadFormations;
        seat.VoiceMuted = message.VoiceMuted;
        client.WantedStreams = message.Wanted;
        if (publishedChanged)
        {
            stats.Activity.InterestChanged();
            world.MarkSeatInterestChanged();
        }
    }

    /// <summary>
    /// A chat message: a quicksave or quickload command runs as the host's quick command when the server allows players the quick pair
    /// (<see cref="ServerScaling.PlayerQuicksaves"/>; its checks and refusals are the chat's, <see cref="HubChat.QuickCommandChecked"/>, while
    /// the server does not allow the pair the line is chat text like any unknown command); anything else is checked and delivered at once by
    /// the chat (a client not seated yet is ignored there).
    /// </summary>
    void Chat(World world, HubClient client)
    {
        if (client.Seat is not { AwaitingRules: false }) return;

        var (channel, text, customId, items, recipient) = HubProtocol.ReadChatPacket(_reader);
        if (world.Settings.Server?.PlayerQuicksaves == true && HubChat.IsQuickCommand(text, out var kind))
        {
            if (chat.QuickCommandChecked(client)) host.Commands(world, client, kind);
            return;
        }

        chat.Receive(world, client, _clients, channel, text, customId, items, recipient);
    }

    /// <summary>
    /// A custom chat channel action (join, create, leave, delete, invite, kick, or setting update).
    /// </summary>
    void ChatChannelAction(HubClient client)
    {
        var (kind, channel, arg, flags) = HubProtocol.ReadChatChannelAction(_reader);
        chatChannels.HandleAction(client, _clients, kind, channel, arg, flags);
    }

    /// <summary>
    /// A proximity voice frame: checked and relayed unreliably to nearby recipients.
    /// </summary>
    void Voice(World world, HubClient client)
    {
        var (sequence, payload) = HubProtocol.ReadClientVoice(_reader);
        voice.Receive(world, client, _clients, sequence, payload);
    }

    /// <summary>
    /// The player confirmed a warning shown to them; one from a connection that does not play yet is a bad message.
    /// </summary>
    void WarningSeen(HubClient client)
    {
        long id = (long)_reader.ReadVarUInt();
        if (client.Phase != ClientPhase.Active)
        {
            client.BadMessages++;
            return;
        }

        moderation.Seen(client, id);
    }

    /// <summary>
    /// The player accepted the server's join rules; one from a connection that does not play yet is a bad message. Releases the seat into the world
    /// when it was held awaiting acceptance, or re-sends the latest rules when the server's rules changed in the meantime.
    /// </summary>
    void RulesAccepted(World world, HubClient client)
    {
        string hash = _reader.ReadString() ?? "";
        if (client.Phase != ClientPhase.Active)
        {
            client.BadMessages++;
            return;
        }

        if (!rules.Accept(client, hash))
        {
            if (client.Seat is { AwaitingRules: true }) rules.Remind(client);
            return;
        }

        if (client.Seat is { AwaitingRules: true } seat)
        {
            SeatJoiner.ReleaseRules(world, client, seat);
            if (seat.ViewPosition is null) client.FallbackView = FirstCharacter(world, seat);
            chatChannels.BroadcastRosters(_clients);
        }
    }

    /// <summary>
    /// A query: answered at once, from the world as it stands between ticks.
    /// </summary>
    void Query(World world, HubClient client)
    {
        uint id = (uint)_reader.ReadVarUInt();
        var kind = (QueryKind)_reader.ReadByte();
        _queries.Answer(world, client, _clients, id, kind);
    }

    /// <summary>
    /// Whether <paramref name="view"/> is finite and within the world's bounds (with the margin the cameras overshoot by).
    /// </summary>
    static bool IsInWorld(Vector3 view)
    {
        const float limit = WorldLayout.WorldSize;
        return float.IsFinite(view.X) && float.IsFinite(view.Y) && float.IsFinite(view.Z) && Math.Abs(view.X) <= limit && Math.Abs(view.Z) <= limit;
    }

    #endregion
}
