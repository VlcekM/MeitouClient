using System.Diagnostics;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The shown pair of a replica: the snapshot of the newest frame applied and the one before it, with the clock times they came at. One object per
/// applied frame, handed from the receive thread to the game's thread whole.
/// </summary>
/// <param name="Previous">The snapshot of the frame before (the newest again for the first).</param>
/// <param name="Current">The snapshot of the newest frame.</param>
/// <param name="Epoch">The epoch of this process's session of that world (never repeated, never 0).</param>
/// <param name="ArrivedAt">The <see cref="Stopwatch.GetTimestamp"/> the newest frame was applied at.</param>
/// <param name="Interval">The smoothed seconds between the frames.</param>
public sealed record ReplicaFrame(WorldSnapshot Previous, WorldSnapshot Current, long Epoch, long ArrivedAt, double Interval)
{
    /// <summary>
    /// The server tick of <see cref="Current"/>.
    /// </summary>
    public long Tick => Current.Tick;

    /// <summary>
    /// Wire epoch and receive queue and decode timestamps, all from the receive thread.
    /// </summary>
    internal (int Epoch, long Queued, long Started) Timing { get; init; }

    /// <summary>
    /// Which frame of the connection this is: 1 for the first applied, one more for each next (0 for a pair made elsewhere).
    /// </summary>
    public long Sequence { get; init; }
}

/// <summary>
/// How a host request ended, as the server answered it.
/// </summary>
/// <param name="Kind">The request.</param>
/// <param name="Result">How it ended.</param>
/// <param name="Serial">Which answer this is (1 for the first of the connection), so a reader notices a new one of the same kind.</param>
public sealed record HostReply(HostRequestKind Kind, HostResult Result, int Serial);

/// <summary>
/// How an admin login ended, as the server answered it.
/// </summary>
/// <param name="Answer">How it ended.</param>
/// <param name="Serial">Which answer this is (1 for the first of the connection), so the login shows each once.</param>
public sealed record AdminReply(AdminAnswer Answer, int Serial);

/// <summary>
/// What the server said of the chat: a line it delivered, or the refusal of a message of this connection.
/// </summary>
/// <param name="Line">The line (null for a refusal).</param>
/// <param name="Refusal">Why a message was refused (meaningful when <paramref name="Line"/> is null).</param>
public readonly record struct ChatArrival(ChatLine? Line, ChatRefusal Refusal)
{
    /// <summary>
    /// The world the line arrived in. A message queued across a load belongs in chat history only.
    /// </summary>
    internal long Epoch { get; init; }

    /// <summary>
    /// A translation of an earlier line (docs/replication.md "Chat translation"); null for a line or a refusal.
    /// </summary>
    public ChatTranslatedLine? Translated { get; init; }
}

/// <summary>
/// The server's machine translation of chat line <paramref name="Id"/> (<see cref="ChatLine.Id"/>): its <paramref name="Text"/>, made by
/// <paramref name="By"/>.
/// </summary>
public sealed record ChatTranslatedLine(uint Id, string Text, Meitou.Translation.TranslatorKind By);

/// <summary>
/// A replica's connection to a server (docs/replication.md "Replica session"): the link (UDP or TCP), the receive thread that applies each frame to the
/// seat's replica (<see cref="ReplicaAssembler"/>) and decodes its events, and the sends the game's thread makes. The game's thread reads
/// <see cref="Latest"/> once a frame.
/// </summary>
public sealed class ReplicaConnection : IDisposable
{
    #region Connection

    /// <summary>
    /// The seconds between the keep-alives (the server drops a client that is silent for a minute).
    /// </summary>
    const double KeepAliveEvery = 5;

    /// <summary>
    /// The seconds between the pings that measure the round trip (<see cref="Pings"/>).
    /// </summary>
    const double PingEvery = 0.5;

    /// <summary>
    /// The link; its receiving side is the receive thread's.
    /// </summary>
    readonly ReplicaLink _link;

    /// <summary>
    /// Reads the events segments.
    /// </summary>
    readonly WorldEventDecoder _decoder;

    /// <summary>
    /// The receive thread.
    /// </summary>
    readonly Thread _thread;

    /// <summary>
    /// Ends the thread.
    /// </summary>
    volatile bool _stopping;

    /// <summary>
    /// What this machine's mods add to a world (<see cref="Mods"/>).
    /// </summary>
    volatile SimulationExtensions? _mods;

    /// <summary>
    /// Connects to <paramref name="address"/> as player <paramref name="playerId"/> and starts receiving. Throws when the server cannot be reached
    /// (<see cref="Transports.IsConnectFailure"/>).
    /// </summary>
    public ReplicaConnection(TransportAddress address, string playerId, IWireRecords records, IModSoundAssets? assets = null)
        : this(Transports.ConnectAsync(address).GetAwaiter().GetResult(), address.ToString(), playerId, records, assets)
    {
    }

    /// <summary>
    /// Connects to <paramref name="host"/>:<paramref name="port"/> over the default transport (UDP) as player <paramref name="playerId"/> and starts
    /// receiving; kept for callers that give a host and a port.
    /// </summary>
    public ReplicaConnection(string host, int port, string playerId, IWireRecords records, IModSoundAssets? assets = null)
        : this(new TransportAddress(TransportKind.Udp, host, port), playerId, records, assets)
    {
    }

    /// <summary>
    /// Plays over <paramref name="connection"/>, a link already made to the server at <paramref name="remote"/> (whichever transport made it), as player
    /// <paramref name="playerId"/>, and starts receiving.
    /// </summary>
    public ReplicaConnection(IConnection connection, string remote, string playerId, IWireRecords records, IModSoundAssets? assets = null)
        : this(connection, remote, playerId, records, assets, null)
    {
    }

    /// <summary>
    /// Connects to <paramref name="address"/> as player <paramref name="playerId"/> and, with a <paramref name="hostToken"/>, proves itself the host's
    /// (<see cref="IsHost"/>); starts receiving. Throws when the server cannot be reached.
    /// </summary>
    public ReplicaConnection(TransportAddress address, string playerId, IWireRecords records, IModSoundAssets? assets, string? hostToken)
        : this(Transports.ConnectAsync(address).GetAwaiter().GetResult(), address.ToString(), playerId, records, assets, hostToken)
    {
    }

    /// <summary>
    /// Plays over <paramref name="connection"/> to the server at <paramref name="remote"/> as player <paramref name="playerId"/> with a key made for
    /// this connection alone and, with a <paramref name="hostToken"/>, proves itself the host's; starts receiving.
    /// </summary>
    public ReplicaConnection(IConnection connection, string remote, string playerId, IWireRecords records, IModSoundAssets? assets, string? hostToken)
        : this(connection, remote, playerId, records, assets, hostToken, null)
    {
    }

    /// <summary>
    /// Plays over <paramref name="connection"/> to the server at <paramref name="remote"/> as the player named <paramref name="playerName"/> holding
    /// <paramref name="key"/> (null: a key made for this connection alone; the caller keeps one it gave) and, with a <paramref name="hostToken"/>,
    /// proves itself the host's; starts receiving.
    /// </summary>
    public ReplicaConnection(IConnection connection, string remote, string playerName, IWireRecords records, IModSoundAssets? assets, string? hostToken,
        PlayerKey? key)
        : this(connection, remote, playerName, records, assets, hostToken, key, null)
    {
    }

    /// <summary>
    /// Plays over <paramref name="connection"/> to the server at <paramref name="remote"/> as the player named <paramref name="playerName"/> holding
    /// <paramref name="key"/> (null: a key made for this connection alone; the caller keeps one it gave) and, with a <paramref name="hostToken"/> or
    /// <paramref name="serverPassword"/>, proves them before the key's signature; starts receiving.
    /// </summary>
    public ReplicaConnection(IConnection connection, string remote, string playerName, IWireRecords records, IModSoundAssets? assets, string? hostToken,
        PlayerKey? key, string? serverPassword)
    {
        _link = new ReplicaLink(connection, playerName, records, new CommandWire(() => Mods?.Commands), hostToken, key, serverPassword);
        _decoder = new WorldEventDecoder(assets);
        _link.FrameApplied += OnFrame;
        _link.ReplyReceived += OnReply;
        _link.HostAnswered += OnHostAnswered;
        _link.AdminAnswered += OnAdminAnswered;
        _link.ChatReceived += line => _chat.Enqueue(new ChatArrival(line, default) { Epoch = Latest?.Epoch ?? 0 });
        _link.ChatRefused += refusal => _chat.Enqueue(new ChatArrival(null, refusal));
        _link.ChatTranslatedReceived += t => _chat.Enqueue(new ChatArrival(null, default) { Translated = new(t.Id, t.Text, t.By) });
        _link.ChatChannelsReceived += _channelRosters.Enqueue;
        _link.ChatChannelNoticeReceived += _channelNotices.Enqueue;
        _link.VoiceReceived += packet => Volatile.Read(ref _onVoice)?.Invoke(packet);
        _link.WarningReceived += _warnings.Enqueue;
        _link.TicketReceived += _tickets.Enqueue;
        Remote = remote;
        _thread = new Thread(Receive) { IsBackground = true, Name = "Meitou.Replica", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>
    /// The server's address as given.
    /// </summary>
    public string Remote { get; }

    /// <summary>
    /// Where the link is (the seat comes with <see cref="LinkState.Seated"/>).
    /// </summary>
    public LinkState State => _link.State;

    /// <summary>
    /// The server's reason when it refused the hello.
    /// </summary>
    public string? RejectReason => _link.RejectReason;

    /// <summary>
    /// The server's greeting when it sent one (<c>--motd</c>); null otherwise.
    /// </summary>
    public string? Motd => _link.Motd;

    /// <summary>
    /// The server's optional Discord invite link (<c>--discord-url</c>); null when unset.
    /// </summary>
    public string? DiscordUrl => _link.DiscordUrl;

    /// <summary>
    /// The server's optional Ko-fi link (<c>--kofi-url</c>); null when unset.
    /// </summary>
    public string? KofiUrl => _link.KofiUrl;

    /// <summary>
    /// The server's join rules when it sent any (<c>multiplayer/rules.txt</c>); null otherwise.
    /// </summary>
    public ServerRulesPayload? ServerRules => _link.ServerRules;

    /// <summary>
    /// The client's place in the server's login queue while waiting to be seated; null otherwise.
    /// </summary>
    public QueueStatus? Queue => _link.Queue;

    /// <summary>
    /// Whether the link has ended: the server closed it or refused this client (a kick), or the network lost it.
    /// </summary>
    public bool Ended => State is LinkState.Closed or LinkState.Rejected;

    /// <summary>
    /// Whether the link was lost rather than ended by the server: no refusal (a kick, a ban, the mods) and no close the server chose (it stopped, it
    /// culled this client, another connection took the seat). A game that joined from its title connects again after a loss.
    /// </summary>
    public bool Lost => State == LinkState.Closed && !_link.ClosedByPeer;

    /// <summary>
    /// Why the link ended, as the log and the title say it (meaningful once <see cref="Ended"/>).
    /// </summary>
    public string EndReason => State switch
    {
        LinkState.Rejected when RejectReason == HubProtocol.NameTakenRefusal => Loc.Tr("That player name is taken. Choose a different name."),
        LinkState.Rejected when RejectReason == HubProtocol.NameUnavailableRefusal =>
            Loc.Tr("The server could not reserve your player name. Try again later."),
        LinkState.Rejected => $"the server refused: {RejectReason}",
        _ => $"the connection closed: {Link.CloseReason}{(Link.LastFailure is { } failure ? "; " + failure : "")}",
    };

    /// <summary>
    /// The server's mod manifest (<c>ModParityManifest.Encode</c>'s bytes) when it refused the hello for this client's mods; null otherwise.
    /// </summary>
    public byte[]? ServerManifest => _link.ServerManifest;

    /// <summary>
    /// What the welcome said (null before it).
    /// </summary>
    public Welcome? Welcome => _link.Welcome;

    /// <summary>
    /// Whether the server took this connection for the host's (the host token matched): the host menu and the host-only commands are for it.
    /// </summary>
    public bool IsHost => _link.IsHost;

    /// <summary>
    /// Whether this connection may send the debug commands (it logged in as an admin, or is the host's): the F10 menu's cheats are for it.
    /// </summary>
    public bool IsAdmin => _link.IsAdmin;

    /// <summary>
    /// The link's counters, for the log.
    /// </summary>
    public ReplicaLink Link => _link;

    /// <summary>
    /// What this machine's mods add to a world, set once they are loaded (the connection is made before): the command types its sends and receipts
    /// know (docs/modding.md "Networked commands") and the snapshot extra types each frame is decoded with ("Networked snapshot extras"). Null: none.
    /// </summary>
    internal SimulationExtensions? Mods
    {
        get => _mods;
        set => _mods = value;
    }

    /// <summary>
    /// Says goodbye and closes the connection.
    /// </summary>
    public void Dispose()
    {
        _stopping = true;
        _thread.Join(TimeSpan.FromSeconds(2));
        _link.Dispose();
    }

    #endregion

    #region Receiving

    /// <summary>
    /// The newest pair, replaced whole by the receive thread (null before the first frame).
    /// </summary>
    ReplicaFrame? _latest;

    /// <summary>
    /// The server's epoch of the frames shown, and the process epoch given to it.
    /// </summary>
    (int Server, long Local) _epoch;

    /// <summary>
    /// The tick of the last frame applied: a frame of a new server epoch at the same tick is the world published again (a paused world does, as its
    /// interface changes), not another world.
    /// </summary>
    long _tick;

    /// <summary>
    /// The clock of the last applied frame (<see cref="Stopwatch.GetTimestamp"/>), 0 before the first.
    /// </summary>
    long _lastArrival;

    /// <summary>
    /// The smoothed seconds between frames.
    /// </summary>
    double _interval = 1.0 / 15;

    /// <summary>
    /// The newest pair of frames the receive thread applied; null before the first.
    /// </summary>
    public ReplicaFrame? Latest => Volatile.Read(ref _latest);

    /// <summary>
    /// Gives each applied frame the code mods' snapshot extras back from its bytes, through <see cref="Mods"/>' codecs.
    /// </summary>
    readonly ReplicaModExtras _modExtras = new();

    /// <summary>
    /// How many of the newest frames <see cref="Recent"/> holds.
    /// </summary>
    const int RecentFrames = 16;

    /// <summary>
    /// The newest frames of the current world, the oldest first, replaced whole by the receive thread: what the picture is chosen from
    /// (<see cref="ReplicaTimeline"/>). Empty before the first frame.
    /// </summary>
    public IReadOnlyList<ReplicaFrame> Recent => Volatile.Read(ref _recent);

    /// <summary>
    /// The frames <see cref="Recent"/> holds.
    /// </summary>
    ReplicaFrame[] _recent = [];

    /// <summary>
    /// The sequence number of the last frame applied.
    /// </summary>
    long _sequence;

    /// <summary>
    /// The bytes of the Events segments received so far.
    /// </summary>
    long _eventBytes;

    /// <summary>
    /// The bytes of the Events segments received so far, for the statistics.
    /// </summary>
    public long EventBytes => Interlocked.Read(ref _eventBytes);

    /// <summary>
    /// Where the events of each frame go (set by the session before frames are shown).
    /// </summary>
    public Action<IReadOnlyList<WorldEvent>>? Events { get; set; }

    /// <summary>
    /// Takes what arrives until the connection is disposed; sends the keep-alive.
    /// </summary>
    void Receive()
    {
        long keepAliveAt = Stopwatch.GetTimestamp(), pingAt = keepAliveAt;
        while (!_stopping)
        {
            int frames = _link.Pump(64);
            if (_link.State is LinkState.Closed or LinkState.Rejected) return;

            if (_link.State == LinkState.Seated && Stopwatch.GetElapsedTime(pingAt).TotalSeconds >= PingEvery)
            {
                _link.SendPing();
                pingAt = Stopwatch.GetTimestamp();
            }

            if (Stopwatch.GetElapsedTime(keepAliveAt).TotalSeconds >= KeepAliveEvery)
            {
                _link.SendKeepAlive();
                keepAliveAt = Stopwatch.GetTimestamp();
            }

            if (frames == 0) Thread.Sleep(1);
        }
    }

    /// <summary>
    /// A frame was applied: its events are decoded and handed on, and its snapshot becomes the newest with the one before it.
    /// </summary>
    void OnFrame(WorldSnapshot snapshot, long tick, int epoch, IReadOnlyList<ReadOnlyMemory<byte>> events)
    {
        foreach (var segment in events)
        {
            Interlocked.Add(ref _eventBytes, segment.Length);
            var decoded = _decoder.Decode(segment);
            if (decoded.Count > 0) Events?.Invoke(decoded);
        }

        snapshot = _modExtras.Fill(snapshot, Mods?.SnapshotExtras);

        long now = Stopwatch.GetTimestamp();
        if (_lastArrival != 0) _interval += (Math.Clamp(Stopwatch.GetElapsedTime(_lastArrival, now).TotalSeconds, 0.005, 0.5) - _interval) * 0.2;

        _lastArrival = now;
        bool newWorld = _latest is null || (epoch != _epoch.Server && tick != _tick);
        _epoch = newWorld ? (epoch, SessionEpochs.Next()) : (epoch, _epoch.Local);
        _tick = tick;

        var previous = newWorld ? snapshot : _latest!.Current;
        var frame = new ReplicaFrame(previous, snapshot, _epoch.Local, now, _interval)
        {
            Sequence = ++_sequence,
            Timing = (epoch, _link.FrameQueuedAt, _link.FrameStartedAt),
        };
        Volatile.Write(ref _recent, newWorld ? [frame] : [.. _recent.TakeLast(RecentFrames - 1), frame]);
        Volatile.Write(ref _latest, frame);
    }

    #endregion

    #region Sending

    /// <summary>
    /// The answer to the last Faction tab query (the lines of its two lists), or null before one came.
    /// </summary>
    public (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events)? FactionInfo { get; private set; }

    /// <summary>
    /// Whether the last Faction tab answer had the player in the Thieves Guild (false before one came).
    /// </summary>
    public bool ThievesGuildMember { get; private set; }

    /// <summary>
    /// Sends a command (the server stamps it with this seat).
    /// </summary>
    public bool Send(SimCommand command) => _link.SendCommand(command);

    /// <summary>
    /// The round trip the pings measured (<see cref="PingEvery"/> apart, and one after each command the replica echoes).
    /// </summary>
    public ReplicaPings Pings => _link.Pings;

    /// <summary>
    /// Sends a ping now; its token (0: not queued) names the answer in <see cref="Pings"/>.
    /// </summary>
    public uint SendPing() => _link.SendPing();

    /// <summary>
    /// Sends the seat's interest message.
    /// </summary>
    public bool Send(SeatInterestMessage message) => _link.SendSeatInterest(message);

    /// <summary>
    /// Asks the Faction tab's contracts and events; the answer lands in <see cref="FactionInfo"/>.
    /// </summary>
    public void AskFactionInfo() => _link.SendQuery(QueryKind.FactionInfo);

    /// <summary>
    /// The server's last players list (null before one came; only the host's and the admins' connections are answered).
    /// </summary>
    public IReadOnlyList<HostPlayer>? HostPlayers { get; private set; }

    /// <summary>
    /// The server's last bans list (null before one came; only the host's and the admins' connections are answered).
    /// </summary>
    public IReadOnlyList<HostBan>? HostBans { get; private set; }

    /// <summary>
    /// The server's last warnings list (null before one came; only the host's and the admins' connections are answered).
    /// </summary>
    public IReadOnlyList<HostWarning>? HostWarnings { get; private set; }

    /// <summary>
    /// The host's last saves list (null before one came).
    /// </summary>
    public IReadOnlyList<HostSave>? HostSaves { get; private set; }

    /// <summary>
    /// The last map of the other clans (null before one came; only the host's and the admins' connections are answered).
    /// </summary>
    public IReadOnlyList<HostMapClan>? HostMap { get; private set; }

    /// <summary>
    /// How the last host request ended (null before one was answered).
    /// </summary>
    public HostReply? LastHostReply { get; private set; }

    /// <summary>
    /// The last completed save answer, kept separately so a moderation reply in the same frame cannot hide it from the quicksave shortcut.
    /// </summary>
    internal HostReply? LastSaveReply { get; private set; }

    /// <summary>
    /// The host replies so far, which numbers each (<see cref="HostReply.Serial"/>).
    /// </summary>
    int _hostReplies;

    /// <summary>
    /// Asks the server's players list; the answer lands in <see cref="HostPlayers"/>.
    /// </summary>
    public void AskHostPlayers() => _link.SendQuery(QueryKind.HostPlayers);

    /// <summary>
    /// Asks the server's bans list; the answer lands in <see cref="HostBans"/>.
    /// </summary>
    public void AskHostBans() => _link.SendQuery(QueryKind.HostBans);

    /// <summary>
    /// Asks the server's warnings list; the answer lands in <see cref="HostWarnings"/>.
    /// </summary>
    public void AskHostWarnings() => _link.SendQuery(QueryKind.HostWarnings);

    /// <summary>
    /// Asks the host's saves list; the answer lands in <see cref="HostSaves"/>.
    /// </summary>
    public void AskHostSaves() => _link.SendQuery(QueryKind.HostSaves);

    /// <summary>
    /// Asks where the other clans' characters stand; the answer lands in <see cref="HostMap"/>.
    /// </summary>
    public void AskHostMap() => _link.SendQuery(QueryKind.HostMap);

    /// <summary>
    /// Asks the server to carry out a host request (a moderation request or the world settings refused unless <see cref="IsAdmin"/>, any other
    /// unless <see cref="IsHost"/>; a feedback save and the world settings go through <see cref="AskHost"/>); the answer lands in
    /// <see cref="LastHostReply"/>.
    /// </summary>
    public bool SendHostRequest(HostRequestKind kind, string text) => _link.SendHostRequest(kind, text);

    /// <summary>
    /// Sends a host request and waits for the server's answer of that kind; null when it could not be sent, the connection ended or no answer came
    /// within <paramref name="timeout"/>. A feedback save's and the world settings' answers come only here, never to
    /// <see cref="LastHostReply"/>.
    /// </summary>
    public async Task<HostResult?> AskHost(HostRequestKind kind, string text, TimeSpan timeout)
    {
        var answer = new TaskCompletionSource<HostResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Answered(HostRequestKind k, HostResult result)
        {
            if (k == kind) answer.TrySetResult(result);
        }

        _link.HostAnswered += Answered;
        try
        {
            if (!_link.SendHostRequest(kind, text)) return null;

            long start = Stopwatch.GetTimestamp();
            while (true)
            {
                try
                {
                    return await answer.Task.WaitAsync(TimeSpan.FromSeconds(1));
                }
                catch (TimeoutException) when (!Ended && Stopwatch.GetElapsedTime(start) < timeout)
                {
                }
                catch (TimeoutException)
                {
                    return null;
                }
            }
        }
        finally
        {
            _link.HostAnswered -= Answered;
        }
    }

    /// <summary>
    /// Takes a Faction tab answer: its lists and the Thieves Guild membership.
    /// </summary>
    void ReadFactionInfo(WireReader answer)
    {
        FactionInfo = QueryAnswers.ReadFactionInfo(answer);
        ThievesGuildMember = QueryAnswers.ReadThievesGuildMember(answer);
    }

    /// <summary>
    /// An answer arrived (receive thread).
    /// </summary>
    void OnReply(uint id, QueryKind kind, WireReader answer)
    {
        if (kind == QueryKind.FactionInfo) ReadFactionInfo(answer);
        else if (kind == QueryKind.HostPlayers) HostPlayers = HostAnswers.ReadPlayers(answer);
        else if (kind == QueryKind.HostSaves) HostSaves = HostAnswers.ReadSaves(answer);
        else if (kind == QueryKind.HostBans) HostBans = HostAnswers.ReadBans(answer);
        else if (kind == QueryKind.HostWarnings) HostWarnings = HostAnswers.ReadWarnings(answer);
        else if (kind == QueryKind.HostMap) HostMap = HostAnswers.ReadMap(answer);
    }

    /// <summary>
    /// A host request was answered (receive thread).
    /// </summary>
    void OnHostAnswered(HostRequestKind kind, HostResult result)
    {
        // The feedback form's and the settings menu's, through AskHost: not a server window's request.
        if (kind is HostRequestKind.FeedbackSave or HostRequestKind.WorldSettings) return;


        var reply = new HostReply(kind, result, Interlocked.Increment(ref _hostReplies));
        if (kind == HostRequestKind.Save && result != HostResult.Soon) LastSaveReply = reply;

        LastHostReply = reply;
    }

    /// <summary>
    /// How the last admin login or logout ended (null before one was answered).
    /// </summary>
    public AdminReply? LastAdminAnswer { get; private set; }

    /// <summary>
    /// The admin logins and logouts answered so far.
    /// </summary>
    int _adminAnswers;

    /// <summary>
    /// Logs in with the admin password the player typed; the answer lands in <see cref="LastAdminAnswer"/>.
    /// </summary>
    public bool SendAdminLogin(string password) => _link.SendAdminLogin(password);

    /// <summary>
    /// Logs out of admin (the host's connection stays an admin's); the answer lands in <see cref="LastAdminAnswer"/>.
    /// </summary>
    public bool SendAdminLogout() => _link.SendAdminLogout();

    /// <summary>
    /// Server-confirmed display of this admin's chat name.
    /// </summary>
    public bool BlueAdminName => _link.BlueAdminName;

    /// <summary>
    /// Change how other players see this admin's name on future lines.
    /// </summary>
    public bool ToggleAdminColour() => _link.ToggleAdminColour();

    /// <summary>
    /// An admin login or logout was answered (receive thread).
    /// </summary>
    void OnAdminAnswered(AdminAnswer answer) => LastAdminAnswer = new(answer, Interlocked.Increment(ref _adminAnswers));

    #endregion

    #region Chat

    /// <summary>
    /// The chat's arrivals, queued by the receive thread for the game's (docs/replication.md "Chat").
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<ChatArrival> _chat = new();

    /// <summary>
    /// Updated custom chat channel rosters queued by the receive thread.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<ChatChannelRoster> _channelRosters = new();

    /// <summary>
    /// Custom chat channel notices queued by the receive thread.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<ChatChannelNotice> _channelNotices = new();

    /// <summary>
    /// Sends a chat message on <paramref name="channel"/>; the server's line or refusal comes back through <see cref="TryTakeChat"/>.
    /// </summary>
    public bool SendChat(ChatChannel channel, string text) => _link.SendChat(channel, text);

    /// <summary>
    /// Sends a chat message on <paramref name="channel"/> carrying <paramref name="items"/>.
    /// </summary>
    public bool SendChat(ChatChannel channel, string text, IReadOnlyList<ChatItemLink>? items) => _link.SendChat(channel, text, items);

    /// <summary>
    /// Sends a chat message on custom channel <paramref name="channelId"/>.
    /// </summary>
    public bool SendCustomChat(ushort channelId, string text) => _link.SendCustomChat(channelId, text);

    /// <summary>
    /// Sends a chat message on custom channel <paramref name="channelId"/> carrying <paramref name="items"/>.
    /// </summary>
    public bool SendCustomChat(ushort channelId, string text, IReadOnlyList<ChatItemLink>? items) =>
        _link.SendCustomChat(channelId, text, items);

    /// <summary>
    /// Sends a private whisper to the player named <paramref name="recipient"/>.
    /// </summary>
    public bool SendWhisper(string recipient, string text) => _link.SendWhisper(recipient, text);

    /// <summary>
    /// Sends a private whisper to the player named <paramref name="recipient"/> carrying <paramref name="items"/>.
    /// </summary>
    public bool SendWhisper(string recipient, string text, IReadOnlyList<ChatItemLink>? items) => _link.SendWhisper(recipient, text, items);

    /// <summary>
    /// Sends the player's chat translation choices: the language they read chat in and what they allow (docs/replication.md "Chat translation").
    /// </summary>
    public bool SendChatTranslation(string language, ChatTranslationChoice choice) => _link.SendChatTranslation(language, choice);

    /// <summary>
    /// Sends a custom chat channel action to the server.
    /// </summary>
    public bool SendChatChannelAction(ChatChannelActionKind kind, string channel, string arg = "", byte flags = 0) =>
        _link.SendChatChannelAction(kind, channel, arg, flags);

    /// <summary>
    /// Takes the oldest chat arrival not taken yet (game's thread); false when there is none.
    /// </summary>
    public bool TryTakeChat(out ChatArrival arrival) => _chat.TryDequeue(out arrival);

    /// <summary>
    /// Takes the oldest queued custom chat channel roster update (game's thread); false when there is none.
    /// </summary>
    public bool TryTakeChannelRoster(out ChatChannelRoster? roster) => _channelRosters.TryDequeue(out roster);

    /// <summary>
    /// Takes the oldest queued custom chat channel notice (game's thread); false when there is none.
    /// </summary>
    public bool TryTakeChannelNotice(out ChatChannelNotice? notice) => _channelNotices.TryDequeue(out notice);

    #endregion

    #region Tickets

    /// <summary>
    /// Private inbox changes from the receive thread.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<TicketPage> _tickets = new();

    /// <summary>
    /// Takes the next change on the game thread.
    /// </summary>
    internal bool TryTakeTicket(out TicketPage? page) => _tickets.TryDequeue(out page);

    /// <summary>
    /// Sends one operation to the dedicated server.
    /// </summary>
    internal bool SendTicket(TicketAction action, int id, string text = "", string context = "") =>
        _link.SendTicket(action, id, text, context);

    #endregion

    #region Warnings

    /// <summary>
    /// The moderators' warnings the server showed this player, queued by the receive thread until the game shows them (docs/replication.md
    /// "Moderation").
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<HostWarning> _warnings = new();

    /// <summary>
    /// Takes the oldest warning not shown yet (game's thread); false when there is none.
    /// </summary>
    public bool TryTakeWarning(out HostWarning? warning) => _warnings.TryDequeue(out warning);

    /// <summary>
    /// Tells the server the player confirmed the warning <paramref name="id"/>; until it hears, it shows the warning again on every join.
    /// </summary>
    public bool ConfirmWarning(long id) => _link.SendWarningSeen(id);

    /// <summary>
    /// Tells the server the player accepted its join rules matching <paramref name="hash"/>; until it hears, it requires acceptance on the next join.
    /// </summary>
    public bool ConfirmServerRules(string hash) => _link.SendRulesAccepted(hash);

    #endregion

    #region Voice

    /// <summary>
    /// Handler invoked directly on the receive thread for each relayed proximity voice packet so audio playback has minimal jitter.
    /// </summary>
    Action<VoicePacket>? _onVoice;

    /// <summary>
    /// Sets the handler invoked on the receive thread whenever a proximity voice packet arrives (null: ignore incoming voice).
    /// </summary>
    public Action<VoicePacket>? OnVoice
    {
        get => Volatile.Read(ref _onVoice);
        set => Volatile.Write(ref _onVoice, value);
    }

    /// <summary>
    /// Sends a proximity voice frame unreliably (empty payload marks end of speech). Thread-safe.
    /// </summary>
    public bool SendVoice(ushort sequence, ReadOnlySpan<byte> payload) => _link.SendVoice(sequence, payload);

    #endregion
}
