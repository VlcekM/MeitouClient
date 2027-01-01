using System.Diagnostics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Where a connection is in joining.
/// </summary>
enum ClientPhase
{
    /// <summary>
    /// Connected; the hello has not come.
    /// </summary>
    AwaitHello,

    /// <summary>
    /// The hello came and was answered with a challenge; the proof has not come.
    /// </summary>
    AwaitProof,

    /// <summary>
    /// A proven transfer link has no seat and never enters the queue.
    /// </summary>
    Downloading,

    /// <summary>
    /// The player proved its identity and is waiting in the login queue for admission.
    /// </summary>
    Queued,

    /// <summary>
    /// The player proved its identity; the seat is being made or looked up.
    /// </summary>
    Joining,

    /// <summary>
    /// Seated: commands are taken and frames sent.
    /// </summary>
    Active,
}

/// <summary>
/// Outcome of a connection's <see cref="ClientMessage.PasswordAuth"/> before <see cref="ClientMessage.Proof"/>.
/// </summary>
enum PasswordCheck : byte
{
    /// <summary>
    /// No join password proof was sent.
    /// </summary>
    None,

    /// <summary>
    /// The join password proof matched the server's password.
    /// </summary>
    Ok,

    /// <summary>
    /// The join password proof was wrong.
    /// </summary>
    Wrong,

    /// <summary>
    /// Too many wrong join passwords came from this address.
    /// </summary>
    LockedOut,
}

/// <summary>
/// One connection as the hub holds it. Two threads own its parts: the tick thread (the pump) the phase, the seat and the inbound counters; the
/// fan-out worker the baselines (what the client holds of each stream). They meet only through the atomically read fields.
/// </summary>
sealed class HubClient(IConnection connection)
{
    #region Pump state

    /// <summary>
    /// Content address requested instead of a seat, checked against the server's published snapshots.
    /// </summary>
    public string? Download { get; set; }

    /// <summary>
    /// Send the offered packages only after checking the password and player identity.
    /// </summary>
    public bool OfferMods { get; set; }


    /// <summary>
    /// The seat, written atomically.
    /// </summary>
    PlayerSeat? _seat;

    /// <summary>
    /// The faction the seat plays, written atomically.
    /// </summary>
    int _factionIndex = -1;

    /// <summary>
    /// Where the client's voice frames go, written atomically.
    /// </summary>
    VoiceRoute? _voiceRoute;

    /// <summary>
    /// Where the client's voice frames go while it speaks (<see cref="HubVoice"/>; null: not speaking, or not to be heard); set on the tick thread,
    /// read by the transport's.
    /// </summary>
    public VoiceRoute? VoiceRoute
    {
        get => Volatile.Read(ref _voiceRoute);
        set => Volatile.Write(ref _voiceRoute, value);
    }

    /// <summary>
    /// The link.
    /// </summary>
    public IConnection Connection { get; } = connection;

    /// <summary>
    /// The world settings the client was last sent (<see cref="HubHost.SendWorldSettings"/>, tick thread); null: none yet.
    /// </summary>
    public string? WorldSettingsSent { get; set; }

    /// <summary>
    /// Where the client is in joining (tick thread).
    /// </summary>
    public ClientPhase Phase { get; set; }

    /// <summary>
    /// Count this connection once, even when loading another world causes a fresh seat assignment.
    /// </summary>
    internal bool CountedJoin { get; set; }

    /// <summary>
    /// The player's identity (docs/replication.md "Identity"): set once its proof was verified; null before.
    /// </summary>
    public string? PlayerId { get; set; }

    /// <summary>
    /// The proven local key, including on Steam.
    /// </summary>
    public string KeyId { get; set; } = "";

    /// <summary>
    /// The original member in the current world, resolved separately from the login used for moderation.
    /// </summary>
    public string? MemberId { get; set; }

    /// <summary>
    /// The player's name the hello gave (shown to players; not who the player is).
    /// </summary>
    public string? PlayerName { get; set; }

    /// <summary>
    /// The public key the hello gave (<see cref="Protocol.PlayerKey.PublicKey"/>).
    /// </summary>
    public byte[] PublicKey { get; set; } = [];

    /// <summary>
    /// The challenge the connection was given; null before its hello was taken.
    /// </summary>
    public byte[]? Nonce { get; set; }

    /// <summary>
    /// Whether the token matched. Host privileges begin only once the player key is also proven.
    /// </summary>
    public bool HostTokenProven { get; set; }

    /// <summary>
    /// Whether this connection proved the server's join password before <see cref="ClientMessage.Proof"/>.
    /// </summary>
    public PasswordCheck PasswordState { get; set; }

    /// <summary>
    /// Who the client is in the server's log: its name, the short form of its identity and its address.
    /// </summary>
    public string LogName =>
        $"{PlayerName ?? "?"} ({(PlayerId is { } id ? Protocol.JoinProof.Short(id) : "unproven")}) from {Connection.Remote}";

    /// <summary>
    /// The seat the connection plays (null until <see cref="ClientPhase.Active"/>); set on the tick thread, read by the fan-out.
    /// </summary>
    public PlayerSeat? Seat
    {
        get => Volatile.Read(ref _seat);
        set
        {
            if (Volatile.Read(ref _seat) is { } left) left.SeesClockVoters = false;
            if (value is not null) value.SeesClockVoters = IsAdmin;
            Volatile.Write(ref _seat, value);
        }
    }

    /// <summary>
    /// The faction the seat plays now (-1 none); the tick thread refreshes it, the fan-out reads it.
    /// </summary>
    public int FactionIndex
    {
        get => Volatile.Read(ref _factionIndex);
        set => Volatile.Write(ref _factionIndex, value);
    }

    /// <summary>
    /// Where the view is until the first interest message gives one: the seat's first character (null: not known yet).
    /// </summary>
    public System.Numerics.Vector3? FallbackView { get; set; }

    /// <summary>
    /// <see cref="WantedStreams"/> as an int for the atomic read.
    /// </summary>
    int _wanted;

    /// <summary>
    /// The event streams the client turned on (its last seat interest message; none until it sends one): what <see cref="EventViewer"/> admits. Set on
    /// the tick thread, read by the fan-out.
    /// </summary>
    public EventStreams WantedStreams
    {
        get => (EventStreams)Volatile.Read(ref _wanted);
        set => Volatile.Write(ref _wanted, (int)value);
    }

    /// <summary>
    /// The clock (<see cref="Stopwatch.GetTimestamp"/>) when the connection was made, or when it last started joining (its proof was taken, or a new
    /// world sent every client back to joining): joining times out from it.
    /// </summary>
    public long JoiningSince { get; set; } = Stopwatch.GetTimestamp();

    /// <summary>
    /// The clock when the client last received a <see cref="Protocol.ServerMessage.QueueStatus"/> update (0: none sent yet).
    /// </summary>
    public long LastQueueSentAt { get; set; }

    /// <summary>
    /// The last <see cref="Protocol.QueueStatus"/> sent to this client while queued (null: none sent yet).
    /// </summary>
    public Protocol.QueueStatus? LastQueueSent { get; set; }

    /// <summary>
    /// The clock when a message last came.
    /// </summary>
    public long LastMessageAt { get; set; } = Stopwatch.GetTimestamp();

    /// <summary>
    /// Last time this host polled the open Players window, or null until opened.
    /// </summary>
    public long? PlayersAskedAt { get; set; }

    /// <summary>
    /// When this guest first waited for a host assignment. Zero after the window closes, until the next load.
    /// </summary>
    public long? RecoverySince { get; set; }

    /// <summary>
    /// Whether a <see cref="SeatJoinCommand"/> was enqueued for the player (so it is not enqueued again while it waits).
    /// </summary>
    public bool JoinRequested { get; set; }

    /// <summary>
    /// Whether the players were told this connection's player joined, or it took a seat another connection held (<see cref="SeatAnnouncer"/>): what
    /// makes its leaving told. Kept through a load, so a load does not announce everyone again.
    /// </summary>
    public bool Announced { get; set; }

    /// <summary>
    /// Messages that could not be read or were out of order.
    /// </summary>
    public int BadMessages { get; set; }

    /// <summary>
    /// Whether the connection proved itself the host's with the host token (tick thread). On the connection, not the seat: a load numbers the seats
    /// again.
    /// </summary>
    public bool IsHost { get; set; }

    /// <summary>
    /// Whether the connection logged in with the admin password, or is the host's (tick thread): its debug commands (cheats) pass the gate. On the
    /// connection, not the seat, as <see cref="IsHost"/>; the seat it plays is told (<see cref="PlayerSeat.SeesClockVoters"/>).
    /// </summary>
    public bool IsAdmin
    {
        get;
        set
        {
            field = value;
            if (Seat is { } seat) seat.SeesClockVoters = value;
        }
    }

    /// <summary>
    /// Colour of this admin's future chat lines, independent of permissions.
    /// </summary>
    public bool BlueAdminName { get; set; } = true;

    /// <summary>
    /// Ticket selected in this connection's inbox, zero for the default.
    /// </summary>
    public int TicketId { get; set; }

    /// <summary>
    /// The language the client reads chat in (a locale code such as <c>de_DE</c>; "" not told), for chat translation (tick thread).
    /// </summary>
    public string ChatLanguage { get; set; } = "";

    /// <summary>
    /// The player's chat translation choices (tick thread); both until told otherwise, so a player opts out.
    /// </summary>
    public ChatTranslationChoice ChatTranslation { get; set; } = ChatTranslationChoice.Both;

    /// <summary>
    /// The round trip to the client in milliseconds, as the client measured it with its pings (smoothed); -1 until it reports one.
    /// </summary>
    public int PingMs { get; set; } = -1;

    #endregion

    #region Baselines

    /// <summary>
    /// <see cref="NeedsResync"/> as an int for the atomic take; a new client starts with its first frame to send as a reset.
    /// </summary>
    int _needsResync = 1;

    /// <summary>
    /// Whether the next frame must restart every stream from its keyframe (the first frame, after a skipped or failed one, after a request, after a
    /// world load). Set by anyone, taken by the fan-out.
    /// </summary>
    public bool NeedsResync
    {
        get => Volatile.Read(ref _needsResync) != 0;
        set => Volatile.Write(ref _needsResync, value ? 1 : 0);
    }

    /// <summary>
    /// The zones the client holds a baseline of (fan-out thread).
    /// </summary>
    public HashSet<int> Zones { get; } = [];

    /// <summary>
    /// Building streams in range at the last send, including those without a baseline because they were empty.
    /// </summary>
    public HashSet<int> BuildingView { get; } = [];

    /// <summary>
    /// Whether the zones in <see cref="Zones"/> are to be sent whole again in the next frame (fan-out thread).
    /// </summary>
    public bool ZonesStale { get; set; }

    /// <summary>
    /// Whether the client holds the global part's baseline (fan-out thread).
    /// </summary>
    public bool HasGlobal { get; set; }

    /// <summary>
    /// The faction whose overlay the client holds a baseline of (-1 none; fan-out thread).
    /// </summary>
    public int BaselineFaction { get; set; } = -1;

    /// <summary>
    /// The seat whose overlay the client holds a baseline of (-1 none; fan-out thread).
    /// </summary>
    public int BaselineSeat { get; set; } = -1;

    /// <summary>
    /// The send the client's last frame was made of: its baselines are that send's streams, and its next frame's deltas are made from them (null: none
    /// yet, or a new world; fan-out thread).
    /// </summary>
    public ReplicationSend? Base { get; set; }

    /// <summary>
    /// The events of the sends the client was not sent a frame of, oldest first: its next frame carries them (fan-out thread).
    /// </summary>
    public List<WorldEventSend> HeldEvents { get; } = [];

    /// <summary>
    /// Per-seat send diagnostics, owned by the fan-out worker serving this connection.
    /// </summary>
    public SendLag Lag { get; } = new();

    /// <summary>
    /// How often the client is sent a frame (fan-out thread).
    /// </summary>
    public SendPacer Pacer { get; } = new();

    /// <summary>
    /// The size of the last large frame (<see cref="FanOut"/>: most often one that sent the whole view; fan-out thread).
    /// </summary>
    public int LargeFrameBytes { get; set; }

    /// <summary>
    /// The connection's <see cref="IConnection.BytesSent"/> once that frame has gone through (fan-out thread).
    /// </summary>
    public long LargeFrameEnd { get; set; }

    /// <summary>
    /// The bytes of the last large frame still queued: the back-pressure does not count them, since that one frame can be larger than the limit and
    /// would otherwise have every frame after it dropped and the whole view sent again, over and over, on a slow link.
    /// </summary>
    public int LargeFrameQueued => (int)Math.Clamp(LargeFrameEnd - Connection.BytesSent, 0, LargeFrameBytes);

    /// <summary>
    /// Takes the resync request: true once per request.
    /// </summary>
    public bool TakeResync() => Interlocked.Exchange(ref _needsResync, 0) != 0;

    /// <summary>
    /// Forgets what the client holds of the global part and the overlays, and marks its zones to be sent whole again: the frame that follows is a reset
    /// made of keyframes (fan-out thread).
    /// </summary>
    public void ForgetStreams()
    {
        HasGlobal = false;
        BaselineFaction = -1;
        BaselineSeat = -1;
        ZonesStale = true;
    }

    /// <summary>
    /// Forgets every baseline, zones included (a new world: the receiver starts over by itself).
    /// </summary>
    public void ClearBaselines()
    {
        Base = null;
        HeldEvents.Clear();
        Zones.Clear();
        BuildingView.Clear();
        ForgetStreams();
        ZonesStale = false;
    }

    #endregion

    #region Rates

    /// <summary>
    /// The bytes the socket had taken at <see cref="_rateAt"/>.
    /// </summary>
    long _rateBytes;

    /// <summary>
    /// The clock at the last rate reading.
    /// </summary>
    long _rateAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// How many times the client was sent keyframes again after its first frame.
    /// </summary>
    public int Resyncs { get; set; }

    /// <summary>
    /// The bytes per second the socket took over the last reading.
    /// </summary>
    public double BytesPerSecond { get; private set; }

    /// <summary>
    /// Reads the rate over the time since the last reading.
    /// </summary>
    public void ReadRate()
    {
        long now = Stopwatch.GetTimestamp();
        long bytes = Connection.BytesSent;
        double seconds = Stopwatch.GetElapsedTime(_rateAt, now).TotalSeconds;
        if (seconds <= 0) return;

        BytesPerSecond = (bytes - _rateBytes) / seconds;
        (_rateBytes, _rateAt) = (bytes, now);
    }

    #endregion
}
