using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// An admin action sent by a connected client and recorded in the server's admin history.
/// </summary>
internal readonly record struct AdminAuditEvent(World World, string Actor, string Faction, int X, int Z, string Detail);

/// <summary>
/// The server side of replication (docs/replication.md "Transport and fan-out"): clients connect through an <see cref="IListener"/>, are seated, send
/// commands and where they look, and get the world's state in frames. The host calls <see cref="Frame"/> once per loop frame on the thread that runs
/// the world's ticks, after the ticks: it takes what the clients sent (commands into the world's queue, views into the seats), seats new clients,
/// and, <see cref="ServerScaling.SendRate"/> times a second, encodes the publish and fans the clients' frames out on worker threads. A disconnect
/// leaves the seat (the offline sleepers look after it, docs/simulation.md "Server scaling").
/// </summary>
public sealed class ReplicationHub : IDisposable
{
    #region Hub

    /// <summary>
    /// How often the rates and the log's figures are read.
    /// </summary>
    static readonly TimeSpan RateEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Where clients connect.
    /// </summary>
    readonly IListener _listener;

    /// <summary>
    /// The clients, in the order they connected (tick thread; the fan-out gets copies).
    /// </summary>
    readonly List<HubClient> _clients = [];

    /// <summary>
    /// What the hub's pieces share.
    /// </summary>
    readonly HubSettings _settings;

    /// <summary>
    /// The messages that are not frames.
    /// </summary>
    readonly HubReplies _replies = new();

    /// <summary>
    /// What is taken from the clients.
    /// </summary>
    readonly HubInbound _inbound;

    /// <summary>
    /// The host's authority and the pings.
    /// </summary>
    readonly HubHost _host;

    /// <summary>
    /// The kicks, bans and mutes.
    /// </summary>
    readonly HubModeration _moderation;

    /// <summary>
    /// The text chat.
    /// </summary>
    readonly HubChat _chat;

    /// <summary>
    /// Custom chat channels and Global chat opt-out.
    /// </summary>
    readonly HubChatChannels _chatChannels;

    /// <summary>
    /// The proximity voice relay.
    /// </summary>
    readonly HubVoice _voice;

    /// <summary>
    /// Optional dedicated operator feed of accepted messages on the tick thread.
    /// </summary>
    internal Action<ChatLine>? Published
    {
        set => _chat.Published = value;
    }

    /// <summary>
    /// Optional dedicated operator feed of admin actions accepted from connected clients on the tick thread.
    /// </summary>
    internal Action<AdminAuditEvent>? AdminAction
    {
        set => _inbound.AdminAction = value;
    }

    /// <summary>
    /// How clients get seats.
    /// </summary>
    readonly SeatJoiner _joiner;

    /// <summary>
    /// What is sent to the clients.
    /// </summary>
    readonly HubSender _sender;

    /// <summary>
    /// The threads a send is encoded and fanned out on. Not the thread pool: its threads share the E-cores with the navmesh builds, the path
    /// searches and the gate labelling, where the encode took over twice as long and every tenth send was skipped.
    /// </summary>
    readonly ThreadScheduler _sendThreads;

    /// <summary>
    /// The world the clients are seated in.
    /// </summary>
    World? _world;

    /// <summary>
    /// Dedicated server support tickets.
    /// </summary>
    readonly HubTickets _tickets;

    /// <summary>
    /// The clock at the last rate reading.
    /// </summary>
    long _ratesAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// A hub accepting from <paramref name="listener"/>, which it owns (it disposes it). <paramref name="mods"/> lets a code mod's commands through
    /// (null: none).
    /// </summary>
    public ReplicationHub(IListener listener, HubSettings? settings = null, Network.ModCommands? mods = null)
    {
        _listener = listener;
        _settings = settings ?? new HubSettings();
        Stats = new HubStats();
        _moderation = new HubModeration(_settings, _replies);
        var rules = new HubRules(_settings.RulesFile, _replies, _moderation);
        _host = new HubHost(_settings, _replies, _moderation);
        _tickets = new HubTickets(_settings, _replies);
        var admins = new HubAdmins(_settings, _replies) { Tickets = _tickets };
        _chat = new HubChat(_settings, _moderation, Stats);
        _chatChannels = new HubChatChannels(_settings, _moderation);
        _chat.Channels = _chatChannels;
        admins.ChatChannels = _chatChannels;
        _moderation.Admins = admins;
        _voice = new HubVoice(_settings, _moderation, _chat);
        _inbound = new HubInbound(_settings, Stats, new CommandWire(mods), _replies, _host, admins, _moderation, rules, _chat,
            _chatChannels, _voice, _tickets);
        _joiner = new SeatJoiner(_settings, _replies, _moderation, rules, _chatChannels, _tickets, Stats.Activity);
        int threads = Math.Max(1, Math.Max(_settings.EncodeThreads, _settings.FanOutThreads));
        _sendThreads = new ThreadScheduler("meitou-send", threads, Platform.LinuxAffinity.PinCurrentToSend);
        _sender = new HubSender(Stats, new FanOut(_settings, Stats, _sendThreads), _sendThreads, _settings);
    }

    /// <summary>
    /// What the hub measures.
    /// </summary>
    public HubStats Stats { get; }

    /// <summary>
    /// What the host's save and load requests go through (set by the game before the first client; null: they are refused as busy).
    /// </summary>
    public IHubHostActions? HostActions
    {
        get => _host.Actions;
        set => _host.Actions = value;
    }

    /// <summary>
    /// Whether the host's connection (the one that proved the host token) is open.
    /// </summary>
    public bool HostConnected => _clients.Any(c => c.IsHost && c.Connection.IsOpen);

    /// <summary>
    /// Whether the host left in order (its connection said <see cref="ClientMessage.Bye"/>) and has not come back: no reconnect is coming.
    /// </summary>
    public bool HostLeft => _host.Left && !HostConnected;

    /// <summary>
    /// What a loose sound file of a mod is called on the wire (set before the first frame; null: such sounds are not sent).
    /// </summary>
    public IModSoundAssets? SoundAssets { get; set; }

    /// <summary>
    /// Where clients connect.
    /// </summary>
    public string Endpoint => _listener.Endpoint;

    /// <summary>
    /// Stops accepting, waits for the send in flight and closes every connection.
    /// </summary>
    public void Dispose()
    {
        _sender.Dispose();
        _sendThreads.Dispose();
        _listener.Dispose();
        foreach (var client in _clients) client.Connection.Dispose();

        _clients.Clear();
        _replies.Dispose();
        _chat.Dispose();
        _chatChannels.Dispose();
        _voice.Dispose();
    }

    #endregion

    #region Frame

    /// <summary>
    /// Reports the dedicated host's completed frame work in seconds, excluding the limiter, for the next send decision.
    /// </summary>
    internal void ObserveLoopWork(double seconds) => _sender.ObserveLoopWork(seconds);

    /// <summary>
    /// One loop frame, on the tick thread, after the world's ticks: the clients' messages and joins, then the send when one is due. Does nothing for
    /// a world that is not a server's.
    /// </summary>
    public void Frame(World world) => Frame(world, overloaded: false);

    /// <summary>
    /// One loop frame, on the tick thread, after the world's ticks: the clients' messages and joins (slowed when <paramref name="overloaded"/>),
    /// then the send when one is due. Does nothing for a world that is not a server's.
    /// </summary>
    public void Frame(World world, bool overloaded)
    {
        if (world.Settings.Server is not { } server) return;

        long start = Stopwatch.GetTimestamp();
        if (!ReferenceEquals(world, _world)) NewWorld(world);

        _sender.Collect();
        EnsureCollector(world);
        _inbound.Accept(_listener, _clients);
        _inbound.Receive(world, _clients);
        _host.AnswerEndedSaves();
        int sendRate = Math.Max(1, server.SendRate);
        _joiner.Step(world, _clients, _sender.Epoch, sendRate, overloaded);
        _host.SendWorldSettings(_clients);
        _inbound.Refresh(world, _clients);
        _voice.Refresh(world, _clients);
        _inbound.Cull(world, _clients);
        foreach (string line in world.TakeAnnouncements()) _chat.AnnounceWorld(_clients, line);
        _chat.Translation.Deliver();
        Stats.Pump.Add(HubStats.MsSince(start));

        _sender.Publish(world, _clients, sendRate);
        ReadRates();
    }

    /// <summary>
    /// A world other than the one the clients were seated in (a load, a new game): the send in flight finishes, the last send is forgotten and every
    /// client joins again.
    /// </summary>
    void NewWorld(World world)
    {
        _sender.Settle();
        _joiner.NewWorld();
        HubInbound.Reseat(_clients);
        HubVoice.DropRoutes(_clients);
        _world = world;
    }

    /// <summary>
    /// The world's event collector (a load makes a world without one), with the assets the hub names a mod's sound files by.
    /// </summary>
    void EnsureCollector(World world)
    {
        var collector = world.EventCollector ?? new WorldEventCollector(world);
        collector.Assets = SoundAssets;
    }

    #endregion

    #region Moderation

    /// <summary>
    /// Carries out the moderation request <paramref name="kind"/> (<see cref="HostRequestKind.Kick"/>, <see cref="HostRequestKind.Ban"/>, ...) with
    /// <paramref name="text"/> as the server's operator (the control channel, docs/replication.md "Moderation"), on the tick thread. Busy before the
    /// first frame; any other kind is refused as bad text.
    /// </summary>
    public HostResult Moderate(HostRequestKind kind, string text)
    {
        if (!HubModeration.Moderates(kind)) return HostResult.BadText;

        return _world is { } world ? _moderation.Carry(world, _clients, ModerationActor.Server, kind, text) : HostResult.Busy;
    }

    /// <summary>
    /// Gives a faction or recovers an ownership as the server's operator (<see cref="HubHost.Operate"/>), on the tick thread. Busy before the first
    /// frame.
    /// </summary>
    internal HostResult Operate(HostRequestKind kind, string text) =>
        _world is { } world ? HubHost.Operate(world, _clients, kind, text) : HostResult.Busy;

    /// <summary>
    /// Announces <paramref name="text"/> to every player as the server's operator (the control channel's <c>server-say</c>, docs/replication.md "Chat"),
    /// on the tick thread. Busy before the first frame; bad text for none or more than a chat message holds.
    /// </summary>
    public HostResult Announce(string text)
    {
        if (_world is null) return HostResult.Busy;

        return _chat.Announce(_clients, text) ? HostResult.Ok : HostResult.BadText;
    }

    /// <summary>
    /// Sends a private operator message (<paramref name="text"/>) to the seated client(s) matching <paramref name="identity"/> (RCON
    /// <c>tell</c>/<c>whisper</c>), on the tick thread. Busy before the first frame; bad text for none or too long; no such player when offline.
    /// </summary>
    public HostResult Tell(string identity, string text)
    {
        if (_world is null) return HostResult.Busy;

        return _chat.Tell(_clients, identity, text);
    }

    /// <summary>
    /// Tells the hosted game's player alone <paramref name="text"/> in the chat, as the server (what a server has to say of itself: its public
    /// listing), on the tick thread. False while no host is seated to read it.
    /// </summary>
    public bool TellHost(string text) => _chat.TellHost(_clients, text);

    /// <summary>
    /// Runs an operator RCON <c>channels</c> command against this hub's custom chat channels on the tick thread.
    /// </summary>
    public string ChatChannelsRcon(string args) => _chatChannels.ExecuteRcon(_clients, args);

    /// <summary>
    /// The players' list the host and the admins are shown (empty before the first frame).
    /// </summary>
    public IReadOnlyList<HostPlayer> Players => _world is { } world ? _moderation.Players(world, _clients) : [];

    /// <summary>
    /// Active players at their local chat speaker, falling back to the view centre when no living character is selected.
    /// </summary>
    internal IEnumerable<(string Name, System.Numerics.Vector3 Position, bool Camera)> PlayerLocations()
    {
        if (_world is not { } world) yield break;

        foreach (var client in HubChat.Seated(_clients))
        {
            var seat = client.Seat!;
            var speaker = HubChat.Speaker(world, seat);
            var position = speaker?.Position ?? seat.ViewPosition;
            if (position is { } point) yield return (seat.Name, point, speaker is null);
        }
    }

    /// <summary>
    /// The bans in force, the newest first.
    /// </summary>
    public IReadOnlyList<HostBan> Bans => _moderation.Bans();

    /// <summary>
    /// Every warning, the newest first.
    /// </summary>
    public IReadOnlyList<HostWarning> Warnings => _moderation.Warnings();

    /// <summary>
    /// Whether this hub stores player tickets.
    /// </summary>
    internal bool TicketsEnabled => _tickets.Enabled;

    /// <summary>
    /// Incremented whenever a ticket is created, resolved or acknowledged.
    /// </summary>
    internal int TicketsVersion => _tickets.Version;

    /// <summary>
    /// Stored support tickets, oldest first, or null when disabled or unreadable.
    /// </summary>
    internal IReadOnlyList<SupportTicket>? Tickets => _tickets.All();

    /// <summary>
    /// Resolves an open ticket from the server's operator dashboard on the tick thread.
    /// </summary>
    internal SupportTicket? ResolveTicket(int id, string text, TicketAction action = TicketAction.Resolve) =>
        _tickets.ChangeAsServer(_clients, id, text, action);

    /// <summary>
    /// Whether the identity <paramref name="playerId"/> is muted in the chat.
    /// </summary>
    public bool IsMuted(string playerId) => _moderation.IsMuted(playerId);

    #endregion

    #region Rates

    /// <summary>
    /// Once a second: each client's bytes a second and the hub's totals.
    /// </summary>
    void ReadRates()
    {
        if (Stopwatch.GetElapsedTime(_ratesAt) < RateEvery) return;

        _ratesAt = Stopwatch.GetTimestamp();
        int seated = 0;
        foreach (var client in _clients)
        {
            client.ReadRate();
            if (client is { Connection.IsOpen: true, Phase: ClientPhase.Active, Seat.AwaitingRules: false }) seated++;
        }

        Stats.Seated = seated;
        Stats.Clients = _clients.Count;
        Stats.BytesPerSecond = _clients.Sum(c => c.BytesPerSecond);
        Stats.PerClient = _clients.Select(ClientStatsOf).ToList();
    }

    /// <summary>
    /// <paramref name="client"/> as the log shows it.
    /// </summary>
    static ClientStats ClientStatsOf(HubClient client) =>
        new(client.Seat?.Id ?? -1, client.PlayerId, client.Connection.Remote, client.BytesPerSecond, client.Connection.QueuedBytes, client.Resyncs)
        {
            Stride = client.Pacer.Stride,
            PingMs = client.PingMs,
            Loss = UdpConnection.Of(client.Connection)?.PacketLoss ?? -1,
        };

    #endregion
}
