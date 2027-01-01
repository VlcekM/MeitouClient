using System.Numerics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// Where a <see cref="ReplicaLink"/> is.
/// </summary>
public enum LinkState
{
    /// <summary>
    /// The hello is sent; the welcome has not come.
    /// </summary>
    Joining,

    /// <summary>
    /// Seated: frames arrive and commands can be sent.
    /// </summary>
    Seated,

    /// <summary>
    /// The server refused the hello (<see cref="ReplicaLink.RejectReason"/>).
    /// </summary>
    Rejected,

    /// <summary>
    /// The connection closed.
    /// </summary>
    Closed,
}

/// <summary>
/// Called after a frame was applied (<see cref="ReplicaLink.FrameApplied"/>).
/// </summary>
/// <param name="Snapshot">The snapshot the frame made.</param>
/// <param name="Tick">The frame's tick.</param>
/// <param name="Epoch">The frame's epoch.</param>
/// <param name="Events">The frame's event segments (see <see cref="WorldEventDecoder.Decode"/>).</param>
public delegate void FrameHandler(WorldSnapshot snapshot, long tick, int epoch, IReadOnlyList<ReadOnlyMemory<byte>> events);

/// <summary>
/// Called on the pumping thread after a frame applied, handing a replay recorder the raw wire bytes, the resulting snapshot, and a lazy builder for
/// a self-contained keyframe of the assembler's state at this tick.
/// </summary>
/// <param name="RawFrame">The raw <see cref="ReplicationFrame"/> bytes received from the server (valid only during the call).</param>
/// <param name="Snapshot">The snapshot the frame made.</param>
/// <param name="Tick">The frame's tick.</param>
/// <param name="Epoch">The frame's epoch.</param>
/// <param name="WasReset">Whether the server frame carried <see cref="FrameFlags.Reset"/>.</param>
/// <param name="BuildKeyframe">Builds a self-contained keyframe frame for the assembler's current state when a periodic seek point is due.</param>
public delegate void RawFrameHandler(ReadOnlyMemory<byte> rawFrame, WorldSnapshot snapshot, long tick, int epoch, bool wasReset,
    Func<byte[]> buildKeyframe);

/// <summary>
/// Called for an answer to a query (<see cref="ReplicaLink.ReplyReceived"/>).
/// </summary>
public delegate void ReplyHandler(uint id, QueryKind kind, WireReader answer);

/// <summary>
/// The client end of the hub's protocol (docs/replication.md "Transport and fan-out"): says hello, takes the welcome, feeds each frame to a
/// <see cref="ReplicaAssembler"/> and sends commands, the view and keep-alives. <see cref="Pump"/> (and so the assembler and the events below) is one
/// thread's; the <c>Send</c> members may be called from any thread. It does no I/O of its own beyond the connection's queues.
/// </summary>
public sealed class ReplicaLink : IDisposable
{
    #region Link

    /// <summary>
    /// How many frames in a row may fail to apply before the link gives up.
    /// </summary>
    const int MaxFailedFrames = 8;

    /// <summary>
    /// The connection.
    /// </summary>
    readonly IConnection _connection;

    /// <summary>
    /// The game data the assembler reads records from.
    /// </summary>
    readonly IWireRecords _records;

    /// <summary>
    /// Reads messages.
    /// </summary>
    readonly WireReader _reader = new();

    /// <summary>
    /// Builds messages.
    /// </summary>
    readonly WireWriter _writer = new(512);

    /// <summary>
    /// Encodes the commands.
    /// </summary>
    readonly CommandWire _wire;

    /// <summary>
    /// Guards <see cref="_writer"/>: the sends come from the game's thread, a failed frame's resync from the pumping thread.
    /// </summary>
    readonly Lock _sendGate = new();

    /// <summary>
    /// Frames that failed to apply since one applied.
    /// </summary>
    int _failedFrames;

    /// <summary>
    /// Whether a frame failed and the replica was made again: frames are dropped until the hub's restart arrives (<see cref="FrameFlags.Reset"/>).
    /// </summary>
    bool _awaitingReset;

    /// <summary>
    /// A link over <paramref name="connection"/> that says hello for <paramref name="playerId"/> at once, with the hash of this process's mod manifest
    /// (<see cref="Data.Parity.ModParity.Hash"/>; none before the process made it, which a server that checks mods refuses).
    /// </summary>
    public ReplicaLink(IConnection connection, string playerId, IWireRecords records, CommandWire? wire = null)
        : this(connection, playerId, records, wire, null)
    {
    }

    /// <summary>
    /// A link over <paramref name="connection"/> that says hello for <paramref name="playerId"/> at once with a key made for it (a new player to the
    /// server each time) and, with a <paramref name="hostToken"/>, proves itself the host's once challenged (<see cref="IsHost"/> says whether the
    /// server took it).
    /// </summary>
    public ReplicaLink(IConnection connection, string playerId, IWireRecords records, CommandWire? wire, string? hostToken)
        : this(connection, playerId, records, wire, hostToken, null)
    {
    }

    /// <summary>
    /// A link over <paramref name="connection"/> that says hello for the player named <paramref name="playerName"/> holding <paramref name="key"/>
    /// (null: a key made for this link alone) at once, answers the server's challenge with it and, with a <paramref name="hostToken"/>, proves itself
    /// the host's (<see cref="IsHost"/> says whether the server took it). The caller keeps a key it gave.
    /// </summary>
    public ReplicaLink(IConnection connection, string playerName, IWireRecords records, CommandWire? wire, string? hostToken, PlayerKey? key)
        : this(connection, playerName, records, wire, hostToken, key, null)
    {
    }

    /// <summary>
    /// A link over <paramref name="connection"/> that says hello for the player named <paramref name="playerName"/> holding <paramref name="key"/>
    /// (null: a key made for this link alone) at once, answers the server's challenge with it and, with a <paramref name="hostToken"/> or
    /// <paramref name="serverPassword"/>, proves them before the key's signature. The caller keeps a key it gave.
    /// </summary>
    public ReplicaLink(IConnection connection, string playerName, IWireRecords records, CommandWire? wire, string? hostToken, PlayerKey? key,
        string? serverPassword)
    {
        _connection = connection;
        _records = records;
        _wire = wire ?? new CommandWire();
        PlayerId = playerName;
        (_key, _ownsKey) = key is null ? (PlayerKey.Create(), true) : (key, false);
        _hostToken = hostToken is { Length: > 0 } ? hostToken : null;
        _serverPassword = serverPassword is { Length: > 0 } ? serverPassword : null;
        _writer.Reset();
        HubProtocol.WriteHello(_writer, playerName, Data.Parity.ModParity.Hash, _key.PublicKey);
        foreach (var (name, digest) in Data.Parity.ModCache.Active)
        {
            _writer.WriteString(name);
            _writer.WriteString(digest);
        }

        _connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// The player's name the hello gave.
    /// </summary>
    public string PlayerId { get; }

    /// <summary>
    /// Where the link is.
    /// </summary>
    public LinkState State { get; private set; } = LinkState.Joining;

    /// <summary>
    /// What the welcome said (null before it).
    /// </summary>
    public Welcome? Welcome { get; private set; }

    /// <summary>
    /// The seat's replica (null before the welcome).
    /// </summary>
    public ReplicaAssembler? Assembler { get; private set; }

    /// <summary>
    /// Whether the server took the host token: this connection is the host's (<see cref="HostRequestKind"/>s are carried out for it).
    /// </summary>
    public bool IsHost => Volatile.Read(ref _isHost);

    /// <summary>
    /// <see cref="IsHost"/>'s value.
    /// </summary>
    bool _isHost;

    /// <summary>
    /// Raised on the pumping thread when the server answered a host request: its kind and how it ended.
    /// </summary>
    public event Action<HostRequestKind, HostResult>? HostAnswered;

    /// <summary>
    /// Whether this connection may send the debug commands (cheats): it logged in with the admin password, or is the host's.
    /// </summary>
    public bool IsAdmin => Volatile.Read(ref _adminGranted) || IsHost;

    /// <summary>
    /// Whether the server took an admin login of this connection.
    /// </summary>
    bool _adminGranted;

    /// <summary>
    /// Last confirmed chat colour for this connection.
    /// </summary>
    volatile bool _blueAdminName = true;

    /// <summary>
    /// Whether this admin's new chat lines use the blue name.
    /// </summary>
    public bool BlueAdminName => _blueAdminName;

    /// <summary>
    /// Raised on the pumping thread when the server answered an admin login.
    /// </summary>
    public event Action<AdminAnswer>? AdminAnswered;

    /// <summary>
    /// Raised on the pumping thread for each chat line the server delivered (docs/replication.md "Chat").
    /// </summary>
    public event Action<ChatLine>? ChatReceived;

    /// <summary>
    /// Raised on the pumping thread for each translation of a chat line the server sent (docs/replication.md "Chat translation"): the line's
    /// <see cref="ChatLine.Id"/>, the text and the service that made it.
    /// </summary>
    public event Action<(uint Id, string Text, Meitou.Translation.TranslatorKind By)>? ChatTranslatedReceived;

    /// <summary>
    /// Raised on the pumping thread when the server refused a chat message of this connection.
    /// </summary>
    public event Action<ChatRefusal>? ChatRefused;

    /// <summary>
    /// Raised on the pumping thread when the server sends the updated custom chat channel roster.
    /// </summary>
    public event Action<ChatChannelRoster>? ChatChannelsReceived;

    /// <summary>
    /// Raised on the pumping thread when the server sends a custom chat channel notice.
    /// </summary>
    public event Action<ChatChannelNotice>? ChatChannelNoticeReceived;

    /// <summary>
    /// Raised on the pumping thread for each proximity voice frame relayed by the server (docs/replication.md "Proximity voice chat").
    /// </summary>
    public event Action<VoicePacket>? VoiceReceived;

    /// <summary>
    /// Raised on the pumping thread for each moderator's warning the server shows this player (docs/replication.md "Moderation").
    /// </summary>
    public event Action<HostWarning>? WarningReceived;

    /// <summary>
    /// A private ticket page received from the server.
    /// </summary>
    public event Action<TicketPage>? TicketReceived;

    /// <summary>
    /// Requests a page or acts on a particular ticket.
    /// </summary>
    public bool SendTicket(TicketAction action, int id, string text) => SendTicket(action, id, text, "");

    /// <summary>
    /// Only new requests attach private diagnostics.
    /// </summary>
    internal bool SendTicket(TicketAction action, int id, string text, string context)
    {
        if (text.Length > TicketPage.Limit) return false;

        lock (_sendGate)
        {
            _writer.Reset();
            _writer.WriteByte((byte)ClientMessage.Ticket);
            _writer.WriteByte((byte)action);
            _writer.WriteVarInt(id);
            _writer.WriteString(text);
            if (action == TicketAction.Submit) _writer.WriteString(context);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// The server's reason, when it refused the hello.
    /// </summary>
    public string? RejectReason { get; private set; }

    /// <summary>
    /// The server's mod manifest (<c>ModParityManifest.Encode</c>'s bytes), when it refused the hello because the client's mods are not its own; null
    /// otherwise. It comes before the <see cref="RejectReason"/>.
    /// </summary>
    public byte[]? ServerManifest { get; private set; }

    /// <summary>
    /// The server's greeting (<see cref="ServerMessage.Motd"/>) when it sent one; null otherwise.
    /// </summary>
    public string? Motd => Volatile.Read(ref _motd)?.Text is { Length: > 0 } text ? text : null;

    /// <summary>
    /// Optional verified Discord invite URL from <see cref="ServerMessage.Motd"/>; null when unset.
    /// </summary>
    public string? DiscordUrl => Volatile.Read(ref _motd)?.DiscordUrl is { Length: > 0 } url ? url : null;

    /// <summary>
    /// Optional verified Ko-fi URL from <see cref="ServerMessage.Motd"/>; null when unset.
    /// </summary>
    public string? KofiUrl => Volatile.Read(ref _motd)?.KofiUrl is { Length: > 0 } url ? url : null;

    /// <summary>
    /// The received <see cref="ServerMessage.Motd"/> payload.
    /// </summary>
    MotdPayload? _motd;

    /// <summary>
    /// The server's join rules (<see cref="ServerMessage.ServerRules"/>) when configured; null otherwise.
    /// </summary>
    public ServerRulesPayload? ServerRules => Volatile.Read(ref _serverRules);

    /// <summary>
    /// <see cref="ServerRules"/>'s value.
    /// </summary>
    ServerRulesPayload? _serverRules;

    /// <summary>
    /// The settings the server's world plays by, as last sent (<see cref="ServerMessage.WorldSettings"/>); null before the first. Each message is a new
    /// string, so a reader tells a new one by reference.
    /// </summary>
    public string? WorldSettings => Volatile.Read(ref _worldSettings);

    /// <summary>
    /// <see cref="WorldSettings"/>'s value.
    /// </summary>
    string? _worldSettings;

    /// <summary>
    /// The client's place in the server's login queue (<see cref="ServerMessage.QueueStatus"/>) while waiting to be seated; null otherwise.
    /// </summary>
    public QueueStatus? Queue => Volatile.Read(ref _queue);

    /// <summary>
    /// <see cref="Queue"/>'s value.
    /// </summary>
    QueueStatus? _queue;

    /// <summary>
    /// Frames applied.
    /// </summary>
    public long FramesApplied { get; private set; }

    /// <summary>
    /// Frames that could not be applied (each asked the server for keyframes).
    /// </summary>
    public long FramesFailed { get; private set; }

    /// <summary>
    /// What the last frame that did not apply said (null: none failed).
    /// </summary>
    public string? LastFailure { get; private set; }

    /// <summary>
    /// Raised on the pumping thread after each applied frame, with the snapshot it made, its tick and epoch and the event segments it carried (their
    /// bytes are valid only during the call: decode them there).
    /// </summary>
    public event FrameHandler? FrameApplied;

    /// <summary>
    /// Raised on the pumping thread after each applied frame with its raw wire bytes and a lazy keyframe builder, for recording multiplayer replays.
    /// </summary>
    public event RawFrameHandler? RawFrameApplied;

    /// <summary>
    /// Raised on the pumping thread for each answer to a <see cref="SendQuery"/>: the request id, the kind and the reader at the answer's fields (valid
    /// only during the call).
    /// </summary>
    public event ReplyHandler? ReplyReceived;

    /// <summary>
    /// The milliseconds the assembler took to apply the frames (the replica's CPU cost).
    /// </summary>
    public double ApplyMs { get; private set; }

    /// <summary>
    /// Why the connection closed (null while it is open).
    /// </summary>
    public string? CloseReason => _connection.CloseReason;

    /// <summary>
    /// Whether the server closed the link on purpose (<see cref="IConnection.ClosedByPeer"/>).
    /// </summary>
    public bool ClosedByPeer => _connection.ClosedByPeer;

    /// <summary>
    /// Connection supplying local diagnostics, including peer loss counters where available.
    /// </summary>
    internal IConnection Transport => _connection;

    /// <summary>
    /// Stopwatch time the current frame entered the inbound queue.
    /// </summary>
    internal long FrameQueuedAt { get; private set; }

    /// <summary>
    /// Stopwatch time decoding began, including frames that fail to apply.
    /// </summary>
    internal long FrameStartedAt { get; private set; }

    /// <summary>
    /// Message bytes received.
    /// </summary>
    public long BytesReceived => _connection.BytesReceived;

    /// <summary>
    /// Closes the connection (a goodbye first) and gives the buffers back.
    /// </summary>
    public void Dispose()
    {
        if (_connection.IsOpen) SendBare(ClientMessage.Bye);

        _connection.Close("left");
        _connection.Dispose();
        _writer.Dispose();
        if (_ownsKey) _key.Dispose();
    }

    #endregion

    #region Receiving

    /// <summary>
    /// Takes up to <paramref name="maxMessages"/> received messages: the welcome or refusal, and frames to the assembler. Returns the frames applied.
    /// </summary>
    public int Pump(int maxMessages = int.MaxValue)
    {
        int frames = 0;
        for (int i = 0; i < maxMessages && _connection.TryReceive(out var message); i++)
        {
            using (message) frames += Handle(message) ? 1 : 0;
        }

        if (State is LinkState.Joining or LinkState.Seated && !_connection.IsOpen) State = LinkState.Closed;
        return frames;
    }

    /// <summary>
    /// Acts on one message; true when it was a frame that applied.
    /// </summary>
    bool Handle(PooledMessage message)
    {
        if (message.Length == 0) return false;

        var kind = (ServerMessage)message.Span[0];
        _reader.Reset(message.Memory[1..]);
        try
        {
            switch (kind)
            {
                case ServerMessage.Welcome:
                    Seat(HubProtocol.ReadWelcome(_reader));
                    return false;
                case ServerMessage.Reject:
                    Volatile.Write(ref _queue, null);
                    RejectReason = _reader.ReadString();
                    State = LinkState.Rejected;
                    return false;
                case ServerMessage.Frame:
                    FrameQueuedAt = message.QueuedAt;
                    FrameStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    return ApplyFrame(message.Memory[1..]);
                case ServerMessage.Reply:
                    Reply();
                    return false;
                case ServerMessage.ModManifest:
                    ServerManifest = HubProtocol.ReadModManifest(_reader);
                    return false;
                case ServerMessage.Challenge:
                    Answer(HubProtocol.ReadChallenge(_reader));
                    return false;
                case ServerMessage.Pong:
                    Pings.Answered((uint)_reader.ReadVarUInt(), (long)_reader.ReadVarUInt());
                    return false;
                case ServerMessage.HostGrant:
                    Volatile.Write(ref _isHost, _reader.ReadByte() != 0);
                    return false;
                case ServerMessage.HostResult:
                    HostAnswered?.Invoke((HostRequestKind)_reader.ReadByte(), (HostResult)_reader.ReadByte());
                    return false;
                case ServerMessage.AdminColour:
                    _blueAdminName = _reader.ReadByte() != 0;
                    return false;
                case ServerMessage.AdminGrant:
                    AdminGranted((AdminAnswer)_reader.ReadByte());
                    return false;
                case ServerMessage.Chat:
                    ChatReceived?.Invoke(HubProtocol.ReadChatLine(_reader));
                    return false;
                case ServerMessage.ChatTranslated:
                    ChatTranslatedReceived?.Invoke(HubProtocol.ReadChatTranslated(_reader));
                    return false;
                case ServerMessage.ChatRefused:
                    ChatRefused?.Invoke((ChatRefusal)_reader.ReadByte());
                    return false;
                case ServerMessage.ChatChannels:
                    ChatChannelsReceived?.Invoke(HubProtocol.ReadChatChannels(_reader));
                    return false;
                case ServerMessage.ChatChannelNotice:
                    ChatChannelNoticeReceived?.Invoke(HubProtocol.ReadChatChannelNotice(_reader));
                    return false;
                case ServerMessage.Motd:
                    Volatile.Write(ref _motd, HubProtocol.ReadMotd(_reader));
                    return false;
                case ServerMessage.Voice:
                    VoiceReceived?.Invoke(HubProtocol.ReadServerVoice(_reader));
                    return false;
                case ServerMessage.Ticket:
                    TicketReceived?.Invoke(TicketPage.Read(_reader));
                    return false;
                case ServerMessage.Warning:
                    WarningReceived?.Invoke(HubProtocol.ReadWarning(_reader));
                    return false;
                case ServerMessage.WorldSettings:
                    Volatile.Write(ref _worldSettings, _reader.ReadString());
                    return false;
                case ServerMessage.ServerRules:
                    Volatile.Write(ref _serverRules, HubProtocol.ReadServerRules(_reader));
                    return false;
                case ServerMessage.QueueStatus:
                    Volatile.Write(ref _queue, HubProtocol.ReadQueueStatus(_reader));
                    return false;
                default:
                    return false;
            }
        }
        catch (WireException)
        {
            return false;
        }
    }

    /// <summary>
    /// An answer to a query: handed to <see cref="ReplyReceived"/> with the reader at its fields.
    /// </summary>
    void Reply()
    {
        uint id = (uint)_reader.ReadVarUInt();
        var kind = (QueryKind)_reader.ReadByte();
        ReplyReceived?.Invoke(id, kind, _reader);
    }

    /// <summary>
    /// The welcome: the replica of the seat is made.
    /// </summary>
    void Seat(Welcome welcome)
    {
        Volatile.Write(ref _queue, null);
        Welcome = welcome;
        Assembler = new ReplicaAssembler(welcome.Seat, _records);
        State = LinkState.Seated;
    }

    /// <summary>
    /// Applies a frame to the replica. One that fails makes the replica anew and asks the server for keyframes; frames are dropped until the restart
    /// comes, and too many failed restarts in a row close the link.
    /// </summary>
    bool ApplyFrame(ReadOnlyMemory<byte> frame)
    {
        if (Assembler is null) return false;

        bool restart = frame.Length > 2 && (frame.Span[2] & (byte)FrameFlags.Reset) != 0;
        if (_awaitingReset && !restart) return false;

        try
        {
            Assembler.Apply(frame.Span);
        }
        catch (Exception e) when (e is WireException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            Fail(e);
            return false;
        }

        ApplyMs += System.Diagnostics.Stopwatch.GetElapsedTime(FrameStartedAt).TotalMilliseconds;
        (_failedFrames, _awaitingReset) = (0, false);
        FramesApplied++;
        TellApplied(Assembler, frame, restart);
        return true;
    }

    /// <summary>
    /// Hands the applied frame to <see cref="FrameApplied"/> and <see cref="RawFrameApplied"/> with its event segments.
    /// </summary>
    void TellApplied(ReplicaAssembler assembler, ReadOnlyMemory<byte> rawFrame, bool restart)
    {
        IReadOnlyList<ReadOnlyMemory<byte>>? events = null;

        if (FrameApplied is { } handler)
        {
            events = assembler.CopyEventSegments();
            handler(assembler.Current!, assembler.Tick, assembler.Epoch, events);
        }

        if (RawFrameApplied is { } rawHandler)
        {
            events ??= assembler.CopyEventSegments();
            var captured = events;
            rawHandler(rawFrame, assembler.Current!, assembler.Tick, assembler.Epoch, restart, () => assembler.EncodeKeyframe(captured));
        }
    }

    /// <summary>
    /// A frame did not apply: the replica starts over and the server is asked to restart the streams.
    /// </summary>
    void Fail(Exception e)
    {
        FramesFailed++;
        LastFailure = e.ToString();
        Assembler = new ReplicaAssembler(Welcome!.Value.Seat, _records);
        _awaitingReset = true;
        SendBare(ClientMessage.Resync);
        if (++_failedFrames > MaxFailedFrames) _connection.Close($"frames do not apply: {e.Message}");
    }

    #endregion

    #region Sending

    /// <summary>
    /// Sends <paramref name="command"/> to the server, which stamps it with this connection's seat.
    /// </summary>
    public bool SendCommand(SimCommand command)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteCommand(_writer, _wire, command);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Tells the server where the player looks, which sets what the server sends.
    /// </summary>
    public bool SendInterest(Vector3 view)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteInterest(_writer, view);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Tells the server what the player looks at and wants (the view, the pointer, the open windows, the near radii, the event streams).
    /// </summary>
    public bool SendSeatInterest(SeatInterestMessage message)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteSeatInterest(_writer, message);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Asks the server a question; the answer comes to <see cref="ReplyReceived"/> with the id this returns (0: the message was not queued).
    /// </summary>
    public uint SendQuery(QueryKind kind)
    {
        uint id = (uint)Interlocked.Increment(ref _queryIds);
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteQuery(_writer, id, kind);
            return _connection.TrySend(_writer.Written) ? id : 0;
        }
    }

    /// <summary>
    /// Asks the server to carry out a host request (the server refuses a moderation request unless <see cref="IsAdmin"/>, a feedback save unless
    /// the player is seated, any other unless <see cref="IsHost"/>); the answer comes to <see cref="HostAnswered"/>.
    /// </summary>
    public bool SendHostRequest(HostRequestKind kind, string text)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteHostRequest(_writer, kind, text);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Sends a chat message on <paramref name="channel"/>: the server finds who says it and who hears it (<see cref="ChatReceived"/>, or
    /// <see cref="ChatRefused"/>).
    /// </summary>
    public bool SendChat(ChatChannel channel, string text) => SendChat(channel, text, 0, null);

    /// <summary>
    /// Sends a chat message on <paramref name="channel"/> carrying <paramref name="items"/>.
    /// </summary>
    public bool SendChat(ChatChannel channel, string text, IReadOnlyList<ChatItemLink>? items) => SendChat(channel, text, 0, items);

    /// <summary>
    /// Sends a chat message on <see cref="ChatChannel.Custom"/> channel <paramref name="channelId"/>.
    /// </summary>
    public bool SendCustomChat(ushort channelId, string text) => SendChat(ChatChannel.Custom, text, channelId, null);

    /// <summary>
    /// Sends a chat message on <see cref="ChatChannel.Custom"/> channel <paramref name="channelId"/> carrying <paramref name="items"/>.
    /// </summary>
    public bool SendCustomChat(ushort channelId, string text, IReadOnlyList<ChatItemLink>? items) =>
        SendChat(ChatChannel.Custom, text, channelId, items);

    /// <summary>
    /// Sends a private whisper to the player named <paramref name="recipient"/>.
    /// </summary>
    public bool SendWhisper(string recipient, string text) => SendChat(ChatChannel.Whisper, text, 0, null, recipient);

    /// <summary>
    /// Sends a private whisper to the player named <paramref name="recipient"/> carrying <paramref name="items"/>.
    /// </summary>
    public bool SendWhisper(string recipient, string text, IReadOnlyList<ChatItemLink>? items) =>
        SendChat(ChatChannel.Whisper, text, 0, items, recipient);

    /// <summary>
    /// Sends a chat message on <paramref name="channel"/> with an optional <paramref name="customChannelId"/>, <paramref name="items"/>, and
    /// <paramref name="recipient"/>.
    /// </summary>
    bool SendChat(ChatChannel channel, string text, ushort customChannelId, IReadOnlyList<ChatItemLink>? items, string recipient = "")
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteChat(_writer, channel, text, customChannelId, items, recipient);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Sends the player's chat translation choices (<see cref="ClientMessage.ChatTranslation"/>): the language they read and what they allow.
    /// </summary>
    public bool SendChatTranslation(string language, ChatTranslationChoice choice)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteChatTranslation(_writer, language, choice);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Sends a custom chat channel action (<see cref="ClientMessage.ChatChannelAction"/>).
    /// </summary>
    public bool SendChatChannelAction(ChatChannelActionKind kind, string channel, string arg = "", byte flags = 0)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteChatChannelAction(_writer, kind, channel, arg, flags);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Sends a proximity voice frame unreliably (where the transport supports it): <paramref name="sequence"/> and Opus <paramref name="payload"/>
    /// (empty marks end of speech).
    /// </summary>
    public bool SendVoice(ushort sequence, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > HubProtocol.MaxVoiceFrameBytes) return false;

        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteClientVoice(_writer, sequence, payload);
            return _connection.TrySendUnreliable(_writer.Written);
        }
    }

    /// <summary>
    /// Logs in with the admin password the player typed, proven with the server's challenge (the server answers to <see cref="AdminAnswered"/>;
    /// <see cref="IsAdmin"/> once it took it); false before the challenge came.
    /// </summary>
    public bool SendAdminLogin(string password)
    {
        if (Volatile.Read(ref _nonce) is not { } nonce) return false;

        return SendAnswer(ClientMessage.AdminAuth, JoinProof.AdminAnswer(password, nonce));
    }

    /// <summary>
    /// Asks the server to take the admin's flag from this connection (the server answers <see cref="AdminAnswer.LoggedOut"/> to
    /// <see cref="AdminAnswered"/>; the host's connection stays an admin's).
    /// </summary>
    public bool SendAdminLogout() => SendBare(ClientMessage.AdminLogout);

    /// <summary>
    /// Ask the server to change the chat name colour without dropping admin access.
    /// </summary>
    public bool ToggleAdminColour() => IsAdmin && SendBare(ClientMessage.ToggleAdminColour);

    /// <summary>
    /// The server answered an admin login or logout (pumping thread).
    /// </summary>
    void AdminGranted(AdminAnswer answer)
    {
        if (answer is AdminAnswer.Granted or AdminAnswer.LoggedOut) Volatile.Write(ref _adminGranted, answer == AdminAnswer.Granted);

        AdminAnswered?.Invoke(answer);
    }

    /// <summary>
    /// The last query id handed out.
    /// </summary>
    int _queryIds;

    /// <summary>
    /// The pings sent and the round trip they measured.
    /// </summary>
    public ReplicaPings Pings { get; } = new();

    /// <summary>
    /// Sends a ping with the round trip measured so far (the server's host list shows it) and returns its token (<see cref="ReplicaPings.TickOf"/>
    /// has the answer's tick once it came); 0 when it was not queued.
    /// </summary>
    public uint SendPing()
    {
        int roundTripMs = Pings.Samples > 0 ? (int)Math.Round(Pings.Rtt * 1000) : -1;
        uint token = Pings.Sent();
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WritePing(_writer, token, roundTripMs);
            return _connection.TrySend(_writer.Written) ? token : 0;
        }
    }

    /// <summary>
    /// Tells the server the connection is alive (a client that sends commands or its view often needs not).
    /// </summary>
    public bool SendKeepAlive() => SendBare(ClientMessage.KeepAlive);

    /// <summary>
    /// Asks the server for every stream's keyframe.
    /// </summary>
    public bool RequestResync() => SendBare(ClientMessage.Resync);

    /// <summary>
    /// Tells the server the player confirmed the warning <paramref name="id"/> (<see cref="WarningReceived"/>).
    /// </summary>
    public bool SendWarningSeen(long id)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteWarningSeen(_writer, id);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Tells the server the player accepted the server's join rules matching <paramref name="hash"/> (<see cref="ServerRules"/>).
    /// </summary>
    public bool SendRulesAccepted(string hash)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteRulesAccepted(_writer, hash);
            return _connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Sends a message of <paramref name="kind"/> with no fields.
    /// </summary>
    bool SendBare(ClientMessage kind)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteBare(_writer, kind);
            return _connection.TrySend(_writer.Written);
        }
    }

    #endregion

    #region Identity

    /// <summary>
    /// The key the link proves its player with.
    /// </summary>
    readonly PlayerKey _key;

    /// <summary>
    /// Whether the link made <see cref="_key"/> and disposes it.
    /// </summary>
    readonly bool _ownsKey;

    /// <summary>
    /// The host token to prove once challenged; null without one, or once proven.
    /// </summary>
    string? _hostToken;

    /// <summary>
    /// The server join password to prove once challenged; null without one, or once proven.
    /// </summary>
    string? _serverPassword;

    /// <summary>
    /// The server's challenge of this connection; null until it came.
    /// </summary>
    byte[]? _nonce;

    /// <summary>
    /// The server's challenge (pumping thread): answered with the host token's proof when the link has one (first: a host gets in where a server
    /// password or a kick would refuse its identity), then the server join password's proof when given, then the key's signature.
    /// </summary>
    void Answer(byte[] nonce)
    {
        if (Volatile.Read(ref _nonce) is not null) return;

        Volatile.Write(ref _nonce, nonce);
        if (_hostToken is { } token) SendAnswer(ClientMessage.HostAuth, JoinProof.HostAnswer(token, nonce));
        _hostToken = null;
        if (_serverPassword is { } password) SendAnswer(ClientMessage.PasswordAuth, JoinProof.PasswordAnswer(password, nonce));
        _serverPassword = null;
        SendAnswer(ClientMessage.Proof, _key.Sign(nonce));
    }

    /// <summary>
    /// Sends a message of <paramref name="kind"/> carrying <paramref name="answer"/>.
    /// </summary>
    bool SendAnswer(ClientMessage kind, byte[] answer)
    {
        lock (_sendGate)
        {
            _writer.Reset();
            HubProtocol.WriteAnswer(_writer, kind, answer);
            return _connection.TrySend(_writer.Written);
        }
    }

    #endregion
}
