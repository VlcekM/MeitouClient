using Meitou.Data.Parity;
using Meitou.Data.World;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// What bounds the replication hub (docs/replication.md "Transport and fan-out"). How often it sends is <see cref="ServerScaling.SendRate"/>.
/// </summary>
public sealed record HubSettings
{
    /// <summary>
    /// The private server greeting sent on each successful join.
    /// </summary>
    public string? Motd { get; init; }

    /// <summary>
    /// Optional Discord invite URL shown in the MOTD window (<c>--discord-url</c>).
    /// </summary>
    public string? DiscordUrl { get; init; }

    /// <summary>
    /// Optional Ko-fi page URL shown in the MOTD window (<c>--kofi-url</c>).
    /// </summary>
    public string? KofiUrl { get; init; }

    /// <summary>
    /// Enables the dedicated server's support inbox.
    /// </summary>
    public string? TicketFile { get; init; }

    /// <summary>
    /// Public server display name for the help menu.
    /// </summary>
    public string TicketServer { get; init; } = "";

    /// <summary>
    /// Shared persistent store supplied by the dedicated server. Standalone hubs can still use the individual files.
    /// </summary>
    internal IServerStore? Store { get; init; }

    /// <summary>
    /// Only a dedicated server reserves player names and owns remembered F10 logins in its data directory.
    /// </summary>
    internal bool Dedicated { get; init; }

    /// <summary>
    /// Receives committed events for optional server notifications.
    /// </summary>
    public Action<ServerNotice>? Notify { get; init; }

    /// <summary>
    /// The most clients connected at once; 0 or less: no limit. A connection beyond it is closed at once.
    /// </summary>
    public int MaxClients { get; init; } = ConnectionLimit;

    /// <summary>
    /// Bounds unfinished logins on servers without a player cap. Zero disables this separate check.
    /// </summary>
    internal int MaxUnseated { get; init; }

    /// <summary>
    /// Default transport ceiling for a hosted roster, the largest queue and handshake slots.
    /// </summary>
    internal const int ConnectionLimit = MostPlayers + MostQueue + HandshakeSlots;

    /// <summary>
    /// Extra connections available for handshakes and reconnects even when the login queue is full.
    /// </summary>
    internal const int HandshakeSlots = 16;

    /// <summary>
    /// The most players seated at once, the host's own connection among them; 0 or less: no limit. A player beyond it is refused with "the server is
    /// full" when its join would seat it (<see cref="SeatJoiner"/>); its own seat never counts against it, so a player whose dropped connection still
    /// holds the seat gets it back. The host and admins are never refused.
    /// </summary>
    public int MaxPlayers { get; init; }

    /// <summary>
    /// The largest explicit player limit in the Host window and on Steam. Also bounds pending logins when seats are unlimited.
    /// </summary>
    public const int MostPlayers = 200;

    /// <summary>
    /// The largest explicit player limit on a dedicated UDP or TCP server.
    /// </summary>
    internal const int MostDedicatedPlayers = 500;

    /// <summary>
    /// The default dedicated-server login admission rate, in players per second (<c>--join-rate</c>).
    /// </summary>
    public const double DefaultJoinRate = 6.0;

    /// <summary>
    /// The highest <see cref="JoinRate"/> a server is given (<c>--join-rate</c>).
    /// </summary>
    public const double MostJoinRate = 50.0;

    /// <summary>
    /// The default maximum number of proven clients waiting in a dedicated server's login queue (<c>--max-queue</c>).
    /// </summary>
    public const int DefaultMaxQueue = 500;

    /// <summary>
    /// The highest <see cref="MaxQueue"/> a server is given (<c>--max-queue</c>).
    /// </summary>
    public const int MostQueue = 500;

    /// <summary>
    /// The default cap on full keyframe (<see cref="Protocol.FrameFlags.Reset"/>) frames built in a single send on a dedicated server.
    /// </summary>
    public const int DefaultMaxKeyframesPerSend = 4;

    /// <summary>
    /// The most players admitted from the login queue per second; 0 or less: unlimited. Non-host, non-admin proven clients wait in
    /// <see cref="ClientPhase.Queued"/> and are admitted in FIFO order (slowed further when the server is overloaded).
    /// </summary>
    public double JoinRate { get; init; }

    /// <summary>
    /// The most proven clients allowed to wait in the login queue when the server is full or pacing joins; 0 or less: no full-server queue
    /// (excess players past <see cref="MaxPlayers"/> are rejected immediately).
    /// </summary>
    public int MaxQueue { get; init; }

    /// <summary>
    /// The most full-keyframe (<see cref="Protocol.FrameFlags.Reset"/>) frames <see cref="FanOut"/> builds in a single send; 0 or less: unlimited.
    /// Remaining resyncing clients receive their keyframes on the next send, smoothing bandwidth and CPU spikes on restarts and world loads.
    /// </summary>
    public int MaxKeyframesPerSend { get; init; }

    /// <summary>
    /// When a client's connection has this many bytes queued (beyond the last large frame's), the hub holds its frames until it drains; the frame
    /// that follows is a delta from the last send the client was sent, so nothing is restarted.
    /// </summary>
    public int MaxQueuedBytes { get; init; } = 256 * 1024;

    /// <summary>
    /// A client held this long without a frame is restarted from keyframes once its queue has drained to a quarter of <see cref="MaxQueuedBytes"/>,
    /// which lets go of the old send its deltas would be made from (the last resort of the pacing).
    /// </summary>
    public TimeSpan MaxHeld { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A client whose queued bytes have waited this long without the socket taking any is dropped.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// A client that sends no message (not even <see cref="Protocol.ClientMessage.KeepAlive"/>) for this long is dropped.
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A connection that has not proven its key this long after it was made, or has no seat this long after that, is dropped.
    /// </summary>
    public TimeSpan JoinTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The most messages taken from one client in a frame of the host's loop; the rest wait for the next (a flood is slowed, not dropped).
    /// </summary>
    public int MaxMessagesPerPump { get; init; } = 64;

    /// <summary>
    /// A client that sends this many messages the hub cannot read is dropped.
    /// </summary>
    public int MaxBadMessages { get; init; } = 16;

    /// <summary>
    /// The threads that build the clients' frames of one send (1 builds them on one).
    /// </summary>
    public int FanOutThreads { get; init; } = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    /// <summary>
    /// The threads a send's encode runs on beside the world's ticks (1 encodes on one).
    /// </summary>
    public int EncodeThreads { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>
    /// The mode the roster is put in before the first remote seat joins (null: left as it is). Applied only while the host holds the only seat.
    /// </summary>
    public PlayerMode? Mode { get; init; }

    /// <summary>
    /// Whether each world the server runs starts with mutual war on (<see cref="PlayerRoster.MutualWar"/>; <c>--mutual-war</c>); the host may
    /// still turn it off.
    /// </summary>
    public bool MutualWar { get; init; }

    /// <summary>
    /// Disable player transactions at shop counters.
    /// </summary>
    public bool NoPlayerShops { get; init; }

    /// <summary>
    /// Whether only admins see who asks for which speed on a clans server (<see cref="PlayerRoster.HideClockVoters"/>;
    /// <c>--hide-speed-voters</c>).
    /// </summary>
    public bool HideSpeedVoters { get; init; }

    /// <summary>
    /// The least time between two feedback saves of one player (capturing a save holds the world for a moment, for every player).
    /// </summary>
    public TimeSpan FeedbackSaveInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The mods this server runs (docs/replication.md "Mod parity"): a hello whose mod manifest hash is not this one's is refused with the manifest, so
    /// the client can show what differs. Null (the default: tests, the bots' own hub) checks nothing.
    /// </summary>
    public ModParityManifest? ModParity { get; init; }

    /// <summary>
    /// Optional allowlisted snapshots served on authenticated connections before seating.
    /// </summary>
    public ModPublisher? ModDownloads { get; init; }

    /// <summary>
    /// The Steam account of an in-game Steam server, for its token-authenticated loopback host only.
    /// </summary>
    internal ulong LocalSteamId { get; init; }

    /// <summary>
    /// The host token: the connection that proves it with <see cref="Protocol.ClientMessage.HostAuth"/> is the host's (saves, loads, the mode, kicks).
    /// Null or empty: the server has no host and refuses every host request.
    /// </summary>
    public string? HostToken { get; init; }

    /// <summary>
    /// The admin password: a connection that proves it with <see cref="Protocol.ClientMessage.AdminAuth"/> is an admin's and may send the debug
    /// commands (cheats). Null or empty: nobody logs in as an admin (the host's connection still is one).
    /// </summary>
    public string? AdminPassword { get; init; }

    /// <summary>
    /// The server join password: a connection that is not the host's must prove it with <see cref="Protocol.ClientMessage.PasswordAuth"/> before
    /// joining. Null or empty: everyone may join without a password.
    /// </summary>
    public string? ServerPassword { get; init; }

    /// <summary>
    /// The server's moderation file, with bans, mutes, warnings and join rule acceptances (docs/replication.md "Moderation"); null keeps them in memory for the run.
    /// </summary>
    public string? ModerationFile { get; init; }

    /// <summary>
    /// The server's join rules file (docs/replication.md "Server join rules"): one rule per non-empty line, lines starting with <c>#</c> ignored.
    /// Null or missing means no rules prompt is shown on join.
    /// </summary>
    public string? RulesFile { get; init; }

    /// <summary>
    /// The server's persistent custom chat channels file (docs/replication.md "Chat"); null keeps channels in memory for the run.
    /// </summary>
    public string? ChannelsFile { get; init; }

    /// <summary>
    /// Whether non-admin players may create and manage their own custom chat channels (<c>--player-chat-channels</c>; default off).
    /// </summary>
    public bool PlayerChatChannels { get; init; }

    /// <summary>
    /// Whether players may opt out of built-in Global chat (<c>--global-chat-opt-out</c>; default off).
    /// </summary>
    public bool GlobalChatOptOut { get; init; }

    /// <summary>
    /// How far a Local chat message carries (docs/replication.md "Chat", <c>--chat-local-radius</c>): a player hears it when a living character of
    /// their faction stands within this horizontal distance of the speaker, in world units; by default the camera leash's
    /// (<see cref="KenshiCamera.LeashRadius"/>).
    /// </summary>
    public float ChatLocalRadius { get; init; } = KenshiCamera.LeashRadius;

    /// <summary>
    /// The longest <see cref="ChatLocalRadius"/> a server is given (<c>--chat-local-radius</c>).
    /// </summary>
    public const float MostChatLocalRadius = 100_000;

    /// <summary>
    /// Horizontal distance for nearby clan tags, in world units.
    /// </summary>
    public const float LocalRange = 1000;

    /// <summary>
    /// Whether players with a Meitou-grade weapon in any of their characters' inventories have their name highlighted yellow in chat with an
    /// explanatory tooltip (docs/replication.md "Chat"; on by default, off with <c>--no-meitou-chat-highlight</c>).
    /// </summary>
    public bool MeitouChatHighlight { get; init; } = true;

    /// <summary>
    /// The machine translation service chat lines are translated through (docs/replication.md "Chat translation"); null: no translation.
    /// </summary>
    public Meitou.Translation.IMachineTranslator? ChatTranslator { get; init; }

    /// <summary>
    /// The most characters sent to <see cref="ChatTranslator"/> a day (UTC), each target language counting the line again; 0 no limit.
    /// </summary>
    public long ChatTranslationDailyChars { get; init; } = DefaultChatTranslationDailyChars;

    /// <summary>
    /// <see cref="ChatTranslationDailyChars"/> by default: a month of it stays within Google's free 500,000 characters.
    /// </summary>
    public const long DefaultChatTranslationDailyChars = 16_000;

    /// <summary>
    /// The channels whose lines are translated (Global and Local by default).
    /// </summary>
    public IReadOnlySet<ChatChannel> ChatTranslationChannels { get; init; } =
        new HashSet<ChatChannel> { ChatChannel.Global, ChatChannel.Local };

    /// <summary>
    /// The most chat messages a player may send at once before the rate holds them back (<see cref="ChatRefill"/> gives one back).
    /// </summary>
    public int ChatBurst { get; init; } = 5;

    /// <summary>
    /// How long a player waits for each chat message the rate gives back after a burst.
    /// </summary>
    public TimeSpan ChatRefill { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether proximity voice chat is enabled on this hub (on by default, off with <c>--no-voice</c>).
    /// </summary>
    public bool VoiceEnabled { get; init; } = true;

    /// <summary>
    /// How far proximity voice chat carries from the speaker, in world units (<c>--voice-radius</c>; default <see cref="ServerScaling.DefaultVoiceRadius"/>).
    /// </summary>
    public float VoiceRadius { get; init; } = ServerScaling.DefaultVoiceRadius;

    /// <summary>
    /// The most voice packets a player may burst at once before the rate limiter drops excess frames.
    /// </summary>
    public int VoiceBurst { get; init; } = 75;

    /// <summary>
    /// How many voice packets a second the rate limiter refills per player (50 pps at 20 ms frames, plus headroom for jitter).
    /// </summary>
    public double VoiceRatePerSecond { get; init; } = 60;
}
