using System.Collections.Concurrent;
using System.Diagnostics;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// What only the host's connection may do (docs/replication.md "Host and join"), on the tick thread: proving itself with the host token (which also
/// makes it an admin's, <see cref="HubAdmins"/>), saving, loading, switching the players' mode, the allowlist and giving a faction; the gate of the
/// moderation requests, which an admin's connection may make too (<see cref="HubModeration"/>); and the feedback saves any seated player may ask
/// for (<see cref="HostRequestKind.FeedbackSave"/>); and, when the server turns it on (<see cref="ServerScaling.PlayerQuicksaves"/>), a seated
/// player's quicksave and quickload. The host flag is on the connection
/// (<see cref="HubClient.IsHost"/>), not the seat: a load numbers the seats again.
/// </summary>
sealed class HubHost(HubSettings settings, HubReplies replies, HubAllowlist allowlist, HubModeration moderation)
{
    #region Authority

    /// <summary>
    /// What the host's saves and loads go through (set by the game).
    /// </summary>
    public IHubHostActions? Actions { get; set; }

    /// <summary>
    /// Whether the host's connection last ended with its <see cref="ClientMessage.Bye"/>, until a host proves the token again.
    /// </summary>
    public bool Left { get; private set; }

    /// <summary>
    /// The host proof: the connection is the host's when <paramref name="answer"/> proves the server's token for its challenge
    /// <paramref name="nonce"/>. A server without a token (none or empty) has no host.
    /// </summary>
    public void Authenticate(HubClient client, byte[] nonce, byte[] answer)
    {
        bool granted = settings.HostToken is { Length: > 0 } expected && JoinProof.Proves(expected, host: true, nonce, answer);
        client.IsHost = granted;
        if (granted) (client.IsAdmin, Left) = (true, false);   // the host owns the server: its connection may cheat as an admin's

        replies.HostGrant(client, granted);
    }

    /// <summary>
    /// <paramref name="client"/> said <see cref="ClientMessage.Bye"/>: when it is the host's, the host left in order (<see cref="Left"/>).
    /// </summary>
    public void SaidBye(HubClient client)
    {
        if (client.IsHost) Left = true;
    }

    #endregion

    #region Requests

    /// <summary>
    /// The least time between two quicksaves or two quickloads carried out for players (a world rewind for everyone, and a save whose target
    /// just changed, so they cannot come one after another).
    /// </summary>
    internal static readonly TimeSpan QuickGap = TimeSpan.FromMinutes(1);

    /// <summary>
    /// When the quicksave and the quickload last asked for by a player were carried out (<see cref="Stopwatch"/> timestamps,
    /// 0: never): each kind has its own clock, so a save does not block a load; a load rewinds the world for every player and a save overwrites
    /// what that load would return to, so neither kind may come more than once per <see cref="QuickGap"/>. The minute is the carried-out
    /// command's (<see cref="AnswerEndedSaves"/>): a load that found nothing to load spends it too, so the checks a refused load runs cannot
    /// be asked for without limit.
    /// </summary>
    long _lastQuickSave, _lastQuickLoad;

    /// <summary>
    /// The clients whose quicksave and quickload the chat commands made due at the tick's end (<see cref="CarryDueCommands"/>, which empties
    /// both): a command that passes the gate arrives here, because the game's save side is only reached on the tick thread.
    /// </summary>
    readonly ConcurrentQueue<HubClient> _savesDue = new(), _loadsDue = new();

    /// <summary>
    /// The answers to the players' quick commands, made at the gate (<see cref="Commands"/>), at the tick's end
    /// (<see cref="CarryDueCommands"/>) or at the write's end, drained by <see cref="AnswerEndedSaves"/>: answers of the kinds the host window
    /// takes for its own requests, so the chat window speaks only of the commands it sent (<c>ChatLog</c>).
    /// </summary>
    readonly ConcurrentQueue<(HubClient Client, HostRequestKind Kind, HostResult Result)> _playerSaves = new();

    /// <summary>
    /// A host request: a moderation request or a change of the world settings is carried out for an admin's connection (the host's is one), a
    /// feedback save for any seated player's, any other for the host's alone; the client is told how it ended (a feedback save once it is
    /// uploaded, a save once it is written, unless refused at once). A seated player's empty save and load are the chat commands' own
    /// (<see cref="Commands"/>), asked for no other way, and are refused here rather than carried out unanswered.
    /// </summary>
    public void Request(World world, HubClient client, IReadOnlyList<HubClient> clients, HostRequestKind kind, string text)
    {
        if (kind == HostRequestKind.FeedbackSave)
        {
            // answered when the save is uploaded (AnswerEndedSaves), unless refused now
            if (FeedbackSave(world, client, text) is var refused and not HostResult.Ok) replies.HostAnswered(client, kind, refused);
            return;
        }

        if (kind == HostRequestKind.Save && client.IsHost)
        {
            // answered when the save is written (AnswerEndedSaves), unless refused now
            if (HostSave(client, text) is var refused and not HostResult.Ok) replies.HostAnswered(client, kind, refused);
            return;
        }

        if (!client.IsHost && text.Trim().Length == 0 && kind is HostRequestKind.Save or HostRequestKind.Load)
        {
            // the chat command's protocol placeholder: refused at once, never carried out (a named save or load of a not-host is Authorized's own)
            replies.HostAnswered(client, kind, world.Settings.Server?.PlayerQuicksaves == true ? HostResult.Failed : HostResult.Off);
            return;
        }

        replies.HostAnswered(client, kind, Authorized(world, client, clients, kind, text));
    }

    /// <summary>
    /// A player's quick command, from the chat line that is only <c>/quicksave</c> or <c>/quickload</c>
    /// (<see cref="HubChat.IsQuickCommand"/>, <see cref="HubInbound.Chat"/>, docs/replication.md "Chat"): nothing is carried out and answered
    /// at once (a load that runs, and a save once its write has ended, through <see cref="AnswerEndedSaves"/>), so the request's answer of
    /// <see cref="HostResult"/> never reaches the player's chat window, which is only the one its own answer ever reaches; only the quicksave
    /// and the quickload (never a named one), in the players' own slot (<see cref="QuickSave.PlayerQuicksaveName"/>, never the host's quicksave),
    /// only when the server turns the pair on (<see cref="ServerScaling.PlayerQuicksaves"/>) and, in Clans, only for an admin's, the sender
    /// seated, and one of each kind at most per <see cref="QuickGap"/>.
    /// </summary>
    public void Commands(World world, HubClient client, HostRequestKind kind)
    {
        if (QuickGate(world, client, kind) is { } refused)
        {
            _playerSaves.Enqueue((client, kind, refused));
            return;
        }

        _playerSaves.Enqueue((client, kind, HostResult.Soon));
        if (kind == HostRequestKind.Save) _savesDue.Enqueue(client);
        else _loadsDue.Enqueue(client);
    }

    /// <summary>
    /// Carries out the request when <paramref name="client"/> may make it (the world settings: the host or an admin); else why not.
    /// </summary>
    HostResult Authorized(World world, HubClient client, IReadOnlyList<HubClient> clients, HostRequestKind kind, string text)
    {
        if (kind == HostRequestKind.WorldSettings) return client.IsAdmin ? Carry(world, clients, kind, text) : HostResult.NotAdmin;
        if (!HubModeration.Moderates(kind)) return client.IsHost ? Carry(world, clients, kind, text) : HostResult.NotHost;
        if (!client.IsAdmin) return HostResult.NotAdmin;

        var actor = new ModerationActor(client.PlayerId!, client.PlayerName ?? "");
        return moderation.Carry(world, clients, actor, kind, text);
    }

    /// <summary>
    /// Carries out the quick commands the chat made due, on the tick thread (<see cref="AnswerEndedSaves"/>: the game's save side is only
    /// reached there), by name so they reach the players' slot (<see cref="QuickSave.PlayerQuicksaveName"/>); the answers, and the write's end
    /// for a queued save, go to <see cref="_playerSaves"/>.
    /// </summary>
    void CarryDueCommands()
    {
        while (_savesDue.TryDequeue(out var saver))
        {
            // The Ok comes back from the callback when the write has ended; anything else is how it ended at once.
            var started = Actions?.Save(QuickSave.PlayerQuicksaveName, result => _playerSaves.Enqueue((saver, HostRequestKind.Save, result)));
            if (started != HostResult.Ok)
                _playerSaves.Enqueue((saver, HostRequestKind.Save, started ?? HostResult.Busy));
        }

        while (_loadsDue.TryDequeue(out var loader))
            _playerSaves.Enqueue((loader, HostRequestKind.Load, Actions?.Load(QuickSave.PlayerQuicksaveName) ?? HostResult.Busy));
    }

    /// <summary>
    /// Why a player's quick <paramref name="kind"/> may not run, or null when it may: the pair is off with the server rule
    /// (<see cref="HostResult.Off"/>), a client not seated is <see cref="HostResult.NoSuchPlayer"/>, in Clans a client that is no admin's is
    /// <see cref="HostResult.NotAdmin"/> (one player rewinding every clan is co-op's case, not this mode's), and another of the same kind
    /// within <see cref="QuickGap"/> of that kind's last is <see cref="HostResult.Busy"/>.
    /// </summary>
    HostResult? QuickGate(World world, HubClient client, HostRequestKind kind)
    {
        if (world.Settings.Server?.PlayerQuicksaves != true) return HostResult.Off;
        if (client.Seat is null) return HostResult.NoSuchPlayer;
        if (world.Players.Mode == PlayerMode.FreeClans && !client.IsAdmin) return HostResult.NotAdmin;

        long last = kind == HostRequestKind.Save ? _lastQuickSave : _lastQuickLoad;
        if (last > 0 && Stopwatch.GetElapsedTime(last, Stopwatch.GetTimestamp()) < QuickGap) return HostResult.Busy;

        return null;
    }

    /// <summary>
    /// Gives a faction or recovers an ownership (<see cref="HostRequestKind.GiveFaction"/>, <see cref="HostRequestKind.RecoverOwnership"/>) for the
    /// server's operator (RCON), as the host's request does but applied at once, also while paused. Any other kind is refused as bad text.
    /// </summary>
    public static HostResult Operate(World world, IReadOnlyList<HubClient> clients, HostRequestKind kind, string text)
    {
        SimCommand? command = null;
        var result = kind switch
        {
            HostRequestKind.GiveFaction => GiveFaction(world, clients, text, out command),
            HostRequestKind.RecoverOwnership => RecoverOwnership(world, clients, text, out command),
            _ => HostResult.BadText,
        };
        if (command is not null) world.ApplyOperatorCommands([command]);
        return result;
    }

    /// <summary>
    /// Enqueues the <paramref name="command"/> a request made (null: it was refused) and hands on its <paramref name="result"/>.
    /// </summary>
    static HostResult Enqueued(World world, HostResult result, SimCommand? command)
    {
        if (command is not null) world.Commands.Enqueue(command);
        return result;
    }

    /// <summary>
    /// Carries out a request of the host (its save is answered when written, <see cref="HostSave"/>).
    /// </summary>
    HostResult Carry(World world, IReadOnlyList<HubClient> clients, HostRequestKind kind, string text) => kind switch
    {
        HostRequestKind.Load => Actions?.Load(text.Trim()) ?? HostResult.Busy,
        HostRequestKind.Import => Import(text),
        HostRequestKind.SetMode => SetMode(world, text),
        HostRequestKind.SetMutualWar => SetMutualWar(world, text),
        HostRequestKind.Allow => Allow(world, text),
        HostRequestKind.GiveFaction => Enqueued(world, GiveFaction(world, clients, text, out var give), give),
        HostRequestKind.RecoverOwnership => Enqueued(world, RecoverOwnership(world, clients, text, out var recover), recover),
        HostRequestKind.WorldSettings => Actions?.ChangeWorldSettings(text) ?? HostResult.Busy,
        _ => HostResult.BadText,
    };

    /// <summary>
    /// Parses a <see cref="HostRequestKind.Import"/> request (<see cref="HubProtocol.TryParseImportRequest"/>) and queues the save import.
    /// </summary>
    HostResult Import(string text)
    {
        if (!HubProtocol.TryParseImportRequest(text, out string name, out var options)) return HostResult.BadText;

        return Actions?.Import(name, options) ?? HostResult.Busy;
    }

    /// <summary>
    /// Enqueues the host's own mode command (as the host's seat 0, as the host's menu does in a single game); a mode the world may not change to
    /// is refused here, since the command would be dropped without a word.
    /// </summary>
    static HostResult SetMode(World world, string text)
    {
        PlayerMode? mode = text switch { "coop" => PlayerMode.SharedCoop, "clans" => PlayerMode.FreeClans, _ => null };
        if (mode is null) return HostResult.BadText;
        if (!world.Players.Mode.MayBecome(mode.Value)) return HostResult.ModeKept;

        world.Commands.Enqueue(new PlayerModeCommand(mode.Value) { Tick = world.Tick });
        return HostResult.Ok;
    }

    /// <summary>
    /// Enqueues the host's own mutual war command (as the host's seat 0).
    /// </summary>
    static HostResult SetMutualWar(World world, string text)
    {
        bool? on = text switch { "on" => true, "off" => false, _ => null };
        if (on is null) return HostResult.BadText;

        world.Commands.Enqueue(new MutualWarCommand(on.Value) { Tick = world.Tick });
        return HostResult.Ok;
    }

    /// <summary>
    /// Adds the player of a seat whose identity is <paramref name="playerId"/> to the allowlist, named after the seat's player.
    /// </summary>
    HostResult Allow(World world, string playerId)
    {
        string member = world.Players.Logins.MemberOf(playerId);
        var seat = world.Players.Seats.FirstOrDefault(s => s.Id >= 1 && s.PlayerId == member);
        if (seat is null) return HostResult.NoSuchPlayer;

        return allowlist.Add(playerId, seat.Name) ? HostResult.Ok : HostResult.NoAllowlist;
    }

    /// <summary>
    /// Makes the host's <see cref="SeatFactionCommand"/> for <paramref name="text"/> (an identity of a seat, a line break, the id of a human faction no
    /// present seat plays).
    /// </summary>
    static HostResult GiveFaction(World world, IReadOnlyList<HubClient> clients, string text, out SimCommand? command)
    {
        command = null;
        if (text.Split('\n') is not [var playerId, var factionId]) return HostResult.BadText;

        string member = world.Players.Logins.MemberOf(playerId);
        bool waiting = clients.Any(c => c.PlayerId == playerId && c.RecoverySince > 0);
        if (!waiting && !world.Players.IsSeated(member)) return HostResult.NoSuchPlayer;

        var faction = world.Snapshot.HumanFactions.FirstOrDefault(f => f.Id == factionId);
        if (faction.Id is null || world.Players.Seats.Any(s => s.Faction.Index == faction.Index && !s.Away)) return HostResult.BadText;

        command = new SeatFactionCommand(member, factionId) { Tick = world.Tick };
        return HostResult.Ok;
    }

    /// <summary>
    /// Resolves the selected connection to its saved member key and checks the faction the host confirmed.
    /// </summary>
    static HostResult RecoverOwnership(World world, IReadOnlyList<HubClient> clients, string text, out SimCommand? command)
    {
        command = null;
        if (text.Split('\n') is not [var login, var factionId]) return HostResult.BadText;
        if (clients.FirstOrDefault(c => c.PlayerId == login)?.Seat is not { PlayerId: { } member } seat) return HostResult.NoSuchPlayer;

        var faction = world.Snapshot.HumanFactions.FirstOrDefault(f => f.Id == factionId);
        if (faction.Id is null) return HostResult.BadText;

        var recovery = new RecoverOwnershipCommand(member, faction.Index) { Tick = world.Tick };
        if (Leadership.RecoveryTarget(world, recovery) != seat) return HostResult.BadText;

        command = recovery;
        return HostResult.Ok;
    }

    #endregion

    #region World settings

    /// <summary>
    /// Sends the server's world settings to each seated client that does not have them as they are now: a client that just joined, or everyone after
    /// the host changed one.
    /// </summary>
    public void SendWorldSettings(IReadOnlyList<HubClient> clients)
    {
        if (Actions?.WorldSettings is not { } current) return;

        foreach (var client in clients)
        {
            if (client.Phase != ClientPhase.Active || ReferenceEquals(client.WorldSettingsSent, current)) continue;

            client.WorldSettingsSent = current;
            replies.WorldSettings(client, current);
        }
    }

    #endregion

    #region Saves answered when they end

    /// <summary>
    /// The feedback saves and the host's saves that have ended (any thread), answered on the next frame.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<(HubClient Client, HostRequestKind Kind, HostResult Result)> _savesDone = new();

    /// <summary>
    /// When each player last had a feedback save queued (<see cref="System.Diagnostics.Stopwatch"/> timestamps), by identity.
    /// </summary>
    readonly Dictionary<string, long> _feedbackSaveAsked = new(StringComparer.Ordinal);

    /// <summary>
    /// A seated player asks for a feedback save for the report whose upload token is <paramref name="token"/>: refused when the server turns
    /// them off (<see cref="ServerScaling.NoFeedbackSaves"/>), the player is not seated, the token is not one, or the player asked within
    /// <see cref="HubSettings.FeedbackSaveInterval"/>; otherwise the game queues it (<see cref="IHubHostActions.FeedbackSave"/>).
    /// </summary>
    HostResult FeedbackSave(World world, HubClient client, string token)
    {
        if (world.Settings.Server?.NoFeedbackSaves == true || Actions is null) return HostResult.Off;
        if (client.Seat is null || client.PlayerId is not { } playerId) return HostResult.NoSuchPlayer;
        if (!IsUploadToken(token)) return HostResult.BadText;

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_feedbackSaveAsked.TryGetValue(playerId, out long last)
            && System.Diagnostics.Stopwatch.GetElapsedTime(last, now) < settings.FeedbackSaveInterval) return HostResult.Busy;

        var result = Actions.FeedbackSave(token, done => _savesDone.Enqueue((client, HostRequestKind.FeedbackSave, done)));
        if (result == HostResult.Ok) _feedbackSaveAsked[playerId] = now;
        return result;
    }

    /// <summary>
    /// The host's menu asks for a save named <paramref name="name"/> (empty: the quicksave): the game queues it and says when its write ended
    /// (<see cref="IHubHostActions.Save(string, Action{HostResult})"/>); <see cref="HostResult.Busy"/> while the game gives no saves.
    /// </summary>
    HostResult HostSave(HubClient client, string name) =>
        Actions?.Save(name.Trim(), done => _savesDone.Enqueue((client, HostRequestKind.Save, done))) ?? HostResult.Busy;

    /// <summary>
    /// Whether <paramref name="token"/> has the form of a reports service upload token (services/Meitou.Services <c>Feedback.ValidToken</c>): 32
    /// lower-case hex digits.
    /// </summary>
    static bool IsUploadToken(string token) => token.Length == 32 && token.All(char.IsAsciiHexDigitLower);

    /// <summary>
    /// On the tick thread: carries out the quick commands the chat made due, telling each player whose feedback save, host's save or quick command
    /// has ended how it ended (a player who has left is not told); the minute of each quick kind is spent by its commands carried out here.
    /// </summary>
    public void AnswerEndedSaves()
    {
        // The minute of each kind is spent by what of it was carried out, so a save leaves the load's clock as it was.
        if (!_savesDue.IsEmpty) _lastQuickSave = Stopwatch.GetTimestamp();
        if (!_loadsDue.IsEmpty) _lastQuickLoad = Stopwatch.GetTimestamp();
        CarryDueCommands();

        while (_savesDone.TryDequeue(out var done) || _playerSaves.TryDequeue(out done))
        {
            if (done.Client.Connection.IsOpen) replies.HostAnswered(done.Client, done.Kind, done.Result);
        }
    }

    #endregion

    #region Answers

    /// <summary>
    /// The open host roster offers waiting guests for recovery. Zero here means no remote seat yet.
    /// </summary>
    List<HostPlayer> Players(World world, HubClient client, IReadOnlyList<HubClient> clients)
    {
        var players = moderation.Players(world, clients);
        if (!client.IsHost) return players;

        client.PlayersAskedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var guest in clients.Where(c => c.RecoverySince > 0))
        {
            players.Add(new HostPlayer(0, guest.PlayerId!, "", -1, false, true) { Name = guest.PlayerName! });
        }

        return players;
    }

    /// <summary>
    /// Answers a host query to <paramref name="client"/>: the players, the bans, the warnings and the map of the other clans to an admin's connection
    /// (the host's is one), the saves to the host's; nothing to another.
    /// </summary>
    public bool Answer(World world, HubClient client, IReadOnlyList<HubClient> clients, QueryKind kind, WireWriter writer)
    {
        switch (kind)
        {
            case QueryKind.HostPlayers when client.IsAdmin:
                HostAnswers.WritePlayers(writer, Players(world, client, clients));
                return true;
            case QueryKind.HostBans when client.IsAdmin:
                HostAnswers.WriteBans(writer, moderation.Bans());
                return true;
            case QueryKind.HostWarnings when client.IsAdmin:
                HostAnswers.WriteWarnings(writer, moderation.Warnings());
                return true;
            case QueryKind.HostSaves when client.IsHost:
                HostAnswers.WriteSaves(writer, Actions?.Saves() ?? []);
                return true;
            case QueryKind.HostMap when client is { IsAdmin: true, Seat: { } seat }:
                HostAnswers.WriteMap(writer, HostMapAnswer.Clans(world, seat));
                return true;
            default:
                return false;
        }
    }

    #endregion
}
