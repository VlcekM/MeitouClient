using System.Diagnostics;
using Meitou.Game.Host.Steamworks;
using Meitou.Data.Parity;
using Meitou.Game.Multiplayer;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Network;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host;

/// <summary>
/// The replication hub of a <c>--server --listen &lt;port&gt;</c> run (docs/replication.md "Transport and fan-out"): listens on the port and is given the
/// world once per loop frame, after the world's ticks. Logs the hub's figures and the world's tick time every <see cref="LogEvery"/>, then the
/// tick profile over that time.
/// </summary>
sealed class ServerHubHost : IDisposable
{
    /// <summary>
    /// The environment variable holding the host token (not a command line argument, which log.txt records).
    /// </summary>
    public const string HostTokenVariable = "MEITOU_HOST_TOKEN";

    /// <summary>
    /// The environment variable holding the chat translation service's key (overrides <c>chatTranslationKey</c> in <c>meitou.server.json</c>).
    /// </summary>
    public const string ChatTranslationKeyVariable = "MEITOU_CHAT_TRANSLATION_KEY";

    /// <summary>
    /// The connection the chat translator sends its requests over, shared for the life of the process.
    /// </summary>
    static readonly HttpClient TranslationHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// The environment variable holding the admin password a player logs in with to use the cheats (not a command line argument, which log.txt
    /// records).
    /// </summary>
    public const string AdminPasswordVariable = "MEITOU_ADMIN_PASSWORD";

    /// <summary>
    /// The environment variable holding the server join password (overrides <c>serverPassword</c> in <c>meitou.server.json</c>; never a command
    /// line argument, which log.txt records).
    /// </summary>
    public const string ServerPasswordVariable = "MEITOU_SERVER_PASSWORD";

    /// <summary>
    /// The start of the line logged once the hub accepts connections (the Host dialog's <c>HostLauncher</c> waits for it in the server's log).
    /// </summary>
    public const string ListeningLine = "hub       listening on";

    /// <summary>
    /// The seconds between the log lines.
    /// </summary>
    internal static readonly TimeSpan LogEvery = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The hub.
    /// </summary>
    readonly ReplicationHub _hub;

    /// <summary>
    /// Administration data for this server's data directory.
    /// </summary>
    readonly Administration.ServerDatabase? _database;

    /// <summary>
    /// Optional outgoing staff notifications, independent of the tick loop.
    /// </summary>
    readonly DiscordAlerts? _alerts;

    /// <summary>
    /// The lobby and presence of a hub that listens over Steam (null otherwise).
    /// </summary>
    readonly SteamHosting? _hosting;

    /// <summary>
    /// Ends the server with its host (<c>--stop-with-host</c>); null without it.
    /// </summary>
    readonly HostWatchdog? _watchdog;

    /// <summary>
    /// Dedicated server position history, independent of the web dashboard.
    /// </summary>
    readonly PlayerPositionHistory? _positions;

    /// <summary>
    /// Dedicated server Meitou weapon possession log, independent of the web dashboard.
    /// </summary>
    readonly MeitouHolderLog? _meitouLog;

    /// <summary>
    /// Dedicated server 30-day economy statistics and monitoring, independent of the web dashboard.
    /// </summary>
    readonly Administration.EconomyMonitor? _economy;

    /// <summary>
    /// Dedicated server economy monitor, or null on client-hosted runs.
    /// </summary>
    internal Administration.EconomyMonitor? Economy => _economy;

    /// <summary>
    /// Distinct logins in server history, including players absent from the current world.
    /// </summary>
    internal long? TotalPlayers => _database?.TotalPlayers;

    /// <summary>
    /// What the server says of itself to anyone who asks on its UDP port.
    /// </summary>
    readonly ServerIdentity _identity;

    /// <summary>
    /// Keeps the server on the public server list (<c>--public</c>); null without it.
    /// </summary>
    readonly ServerListing? _listing;

    /// <summary>
    /// What the listing has to tell the hosted game's player, until the host is seated to hear it.
    /// </summary>
    string? _listingNotice;

    /// <summary>
    /// The clock at the last log line.
    /// </summary>
    long _loggedAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// Sends already counted in completed log intervals.
    /// </summary>
    long _loggedSends;

    /// <summary>
    /// Optional snapshots of shareable data mods.
    /// </summary>
    readonly ModPublisher? _publisher;

    /// <summary>
    /// A host for a hub accepting on <paramref name="port"/> over the transport of <paramref name="options"/>, with the roster put in its player mode before
    /// the first client joins, the loose sound files of <paramref name="mods"/> named on the wire and the mods' <paramref name="commands"/> taken from
    /// players (docs/modding.md "Networked commands").
    /// </summary>
    ServerHubHost(Content.GameInstall install, GameOptions options, int port, Func<IReadOnlyList<LoadedMod>> mods, ModCommands? commands,
        ModParityManifest parity, IHubHostActions hostActions)
    {
        var listener = OpenListener(options, port);
        bool dedicated = !options.StopWithHost;
        string? adminPassword = ResolveAdminPassword(options);

        try
        {
            if (dedicated || File.Exists(ServerFiles.Database)) _database = new(adminPassword, dedicated);
        }
        catch (Exception e)
        {
            listener.Dispose();
            throw new ListenFailedException("storage", $"Cannot open {ServerFiles.Database}: {e.Message}", e);
        }

        double joinRate = options.JoinRate ?? (dedicated ? HubSettings.DefaultJoinRate : 0);
        string? password = ResolveServerPassword(options);
        _identity = new ServerIdentity(options, parity, password is { Length: > 0 });
        if (dedicated) _alerts = DiscordAlerts.Start(options, _identity.Info.Name, _database);

        if (!string.IsNullOrWhiteSpace(options.ShareMods)) _publisher = new ModPublisher(install, parity, options.ShareMods);

        var settings = new HubSettings
        {
            Mode = options.PlayerMode,
            NoPlayerShops = options.NoPlayerShops,
            HideSpeedVoters = options.HideSpeedVoters,
            MutualWar = options.MutualWar,
            Motd = options.Motd,
            DiscordUrl = options.DiscordUrl,
            KofiUrl = options.KofiUrl,
            ModParity = parity,
            ModDownloads = _publisher,
            HostToken = ResolveHostToken(options),
            LocalSteamId = options.StopWithHost && SteamTransports.Wanted(options) ? SteamSession.Current?.Online?.LocalSteamId ?? 0 : 0,
            AdminPassword = adminPassword,
            ServerPassword = password,
            Store = _database,
            Dedicated = dedicated,
            TicketServer = _identity.Info.Name,
            TicketFile = dedicated ? ServerFiles.Database : null,
            Notify = _alerts is null ? null : _alerts.Enqueue,
            ModerationFile = _database is null ? ServerFiles.Moderation : ServerFiles.Database,
            RulesFile = Multiplayer.ServerFiles.Rules,
            ChannelsFile = _database is null ? ServerFiles.Channels : ServerFiles.Database,
            PlayerChatChannels = options.PlayerChatChannels,
            GlobalChatOptOut = options.GlobalChatOptOut,
            MaxClients = options.ClientLimit,
            MaxUnseated = options.MaxPlayers > 0 ? 0 : HubSettings.MostPlayers + options.PendingSlots,
            MaxPlayers = options.MaxPlayers,
            JoinRate = joinRate,
            MaxQueue = options.QueueSlots,
            MaxKeyframesPerSend = dedicated ? HubSettings.DefaultMaxKeyframesPerSend : 0,
            ChatLocalRadius = options.ChatLocalRadius,
            MeitouChatHighlight = !options.NoMeitouChatHighlight,
            VoiceEnabled = !options.NoVoice,
            VoiceRadius = options.EffectiveVoiceRadius,
            ChatTranslator = ChatTranslator(options),
            ChatTranslationDailyChars = options.ChatTranslationDailyChars,
            ChatTranslationChannels = options.ChatTranslationChannels,
        };
        _hub = new ReplicationHub(listener, settings, commands) { SoundAssets = new ModSoundAssets(mods), HostActions = hostActions };
        if (options.StopWithHost && settings.HostToken is { Length: > 0 }) _watchdog = new HostWatchdog();
        Console.WriteLine($"{ListeningLine} {_hub.Endpoint}{SecretsNote(settings)}");
        if (SteamTransports.Wanted(options)) _hosting = SteamHosting.Start(port, options.MaxPlayers);

        if (listener is UdpServerListener udp) udp.Query = () => _identity.Info;
        if (!options.StopWithHost)
        {
            _positions = new PlayerPositionHistory();
            _meitouLog = new MeitouHolderLog();
            _economy = new Administration.EconomyMonitor();
        }
        if (options.Public) _listing = new ServerListing(options.PublicPort ?? port, options.PublicHost);
    }

    /// <summary>
    /// What the listening line says of the host token, admin password and join password (whether each is set, never its value).
    /// </summary>
    static string SecretsNote(HubSettings settings)
    {
        string note = settings.HostToken is { Length: > 0 } ? ", host token set" : "";
        if (settings.AdminPassword is { Length: > 0 }) note += ", admin password set";
        if (settings.ServerPassword is { Length: > 0 }) note += ", server password set";
        if (settings.MaxPlayers > 0) note += $", at most {settings.MaxPlayers} players";
        return note;
    }

    /// <summary>
    /// The listener of <c>--transport</c>: UDP (the default) or TCP on <paramref name="port"/>, or the Steam peer-to-peer one on that virtual port
    /// (with a loopback TCP listener on <c>127.0.0.1:&lt;port&gt;</c> alongside it when <c>--stop-with-host</c> is set, so the host's own game connects
    /// locally while friends join over Steam). Throws <see cref="ListenFailedException"/> when the port is taken or Steam refuses.
    /// </summary>
    static IListener OpenListener(GameOptions options, int port) => ListenFailure.Guard("hub", port, () => OpenListenerOn(options, port));

    /// <summary>
    /// <see cref="OpenListener"/>'s listeners, which throw what they meet.
    /// </summary>
    static IListener OpenListenerOn(GameOptions options, int port)
    {
        if (!SteamTransports.Wanted(options))
        {
            var udp = new UdpOptions { MaxConnections = options.UdpLimit };
            return Transports.Listen(options.EffectiveTransport, port, ListenBind(options), udp);
        }

        var steam = SteamTransports.Listen(port, out string? problem)
            ?? throw new ListenFailedException("hub", $"Steam refused port {port}: {problem}");
        steam.UnlimitedPlayers = options.MaxPlayers <= 0;
        if (!options.StopWithHost) return steam;

        try
        {
            return new CompositeListener(steam, new TcpServerListener(port, null, loopbackOnly: true));
        }
        catch
        {
            steam.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The address <c>--listen-bind</c> names (checked when the options were read); null without it: every address.
    /// </summary>
    static System.Net.IPAddress? ListenBind(GameOptions options) => options.ListenBind is { } bind ? System.Net.IPAddress.Parse(bind) : null;

    /// <summary>
    /// The server's admin password: <see cref="AdminPasswordVariable"/> when set and non-empty, else <see cref="GameOptions.AdminPassword"/>
    /// from <c>meitou.server.json</c>; null when neither is set.
    /// </summary>
    public static string? ResolveAdminPassword(GameOptions options) =>
        ServerConfigFile.ResolveSecret(AdminPasswordVariable, options.AdminPassword);

    /// <summary>
    /// The server's join password: <see cref="ServerPasswordVariable"/> when set and non-empty, else <see cref="GameOptions.ServerPassword"/>
    /// from <c>meitou.server.json</c>; null when neither is set.
    /// </summary>
    public static string? ResolveServerPassword(GameOptions options) =>
        ServerConfigFile.ResolveSecret(ServerPasswordVariable, options.ServerPassword);

    /// <summary>
    /// The translator of <c>--chat-translation</c> with its key (<see cref="ChatTranslationKeyVariable"/>, else <c>chatTranslationKey</c>); null when
    /// off, or when Google or Azure has no key (said in the log).
    /// </summary>
    static Meitou.Translation.IMachineTranslator? ChatTranslator(GameOptions options)
    {
        if (options.ChatTranslation == Meitou.Translation.TranslatorKind.Off) return null;

        string key = ServerConfigFile.ResolveSecret(ChatTranslationKeyVariable, options.ChatTranslationKey) ?? "";
        var settings = new Meitou.Translation.TranslatorSettings(options.ChatTranslation, options.ChatTranslationUrl, key,
            options.ChatTranslationRegion);
        var translator = Meitou.Translation.MachineTranslators.Create(settings, TranslationHttp);
        string name = Meitou.Translation.TranslatorSettings.NameOf(options.ChatTranslation);
        Console.WriteLine(translator is null
            ? $"chat      translation off: {name} needs a key ({ChatTranslationKeyVariable} or chatTranslationKey in meitou.server.json)"
            : $"chat      translation by {name}, at most {options.ChatTranslationDailyChars} characters a day");
        return translator;
    }

    /// <summary>
    /// The server's host token: <see cref="HostTokenVariable"/> when set and non-empty, else <see cref="GameOptions.HostToken"/> from
    /// <c>meitou.server.json</c>; null when neither is set.
    /// </summary>
    public static string? ResolveHostToken(GameOptions options) =>
        ServerConfigFile.ResolveSecret(HostTokenVariable, options.HostToken);

    /// <summary>
    /// Starts the hub of <paramref name="options"/>; null without <c>--listen</c>. <paramref name="parity"/> makes the server's mod manifest (docs/replication.md
    /// "Mod parity") once the hub is to listen: a client whose mods differ is refused with it. <paramref name="commands"/> are the mods' command types
    /// players may send (null: none). <paramref name="hostActions"/> carry out the host's saves and loads.
    /// </summary>
    public static ServerHubHost? Start(Content.GameInstall install, GameOptions options, Func<IReadOnlyList<LoadedMod>> mods, ModCommands? commands,
        Func<ModParityManifest> parity, IHubHostActions hostActions) =>
        options.Listen is { } port ? new ServerHubHost(install, options, port, mods, commands, parity(), hostActions) : null;

    /// <summary>
    /// Whether the server's host is gone (<c>--stop-with-host</c>) and the run is to end.
    /// </summary>
    public bool StopRequested => _watchdog?.Expired == true;

    /// <summary>
    /// What the hub measures.
    /// </summary>
    public HubStats Stats => _hub.Stats;

    /// <summary>
    /// The hub, for its operator's moderation commands.
    /// </summary>
    public ReplicationHub Hub => _hub;

    /// <summary>
    /// One log interval, complete or in progress. A paused interval has no profile and advances no game time.
    /// </summary>
    internal sealed record Report(long At, long Epoch, double Seconds, double GameSeconds, double SendsPerSecond, TickWindow? Profile)
    {
        /// <summary>
        /// Mean game milliseconds per step, the tick budget at 1x even across a cadence change.
        /// </summary>
        internal double? BudgetMs => Profile is null ? null : GameSeconds * 1000 / Profile.Ticks;

        /// <summary>
        /// Game seconds advanced per real second.
        /// </summary>
        internal double EffectiveSpeed => GameSeconds / Seconds;
    }

    /// <summary>
    /// Last completed interval, shared by the dashboard history and live panel on the frame thread.
    /// </summary>
    internal Report? LastReport { get; private set; }

    /// <summary>
    /// Samples the current interval between ticks without resetting the log counters. Use the completed interval until enough time has
    /// passed for a meaningful rate.
    /// </summary>
    internal Report? LiveReport(World world, long minimumMs)
    {
        var elapsed = Stopwatch.GetElapsedTime(_loggedAt);
        if (elapsed.TotalMilliseconds >= minimumMs) return Measure(world, elapsed.TotalSeconds);

        return LastReport?.Epoch == world.Epoch ? LastReport : null;
    }

    /// <summary>
    /// Tick and send rates share the same elapsed time for live figures and completed history.
    /// </summary>
    Report Measure(World world, double seconds) =>
        new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), world.Epoch, seconds, world.Profile.GameSeconds,
            (Stats.Sends - _loggedSends) / seconds, TickWindow.Of(world));

    /// <summary>
    /// One loop frame: the hub takes the clients' messages and sends the state when it is due. <paramref name="tickMs"/> is the world's average
    /// tick time, for the log.
    /// </summary>
    public void Frame(World world, double tickMs, bool overloaded = false)
    {
        _hub.Frame(world, overloaded);
        _positions?.Sample(_hub, world);
        _meitouLog?.Sample(world);
        if (_economy is not null)
        {
            world.Economy ??= _economy;
            _economy.Sample(world);
        }
        _watchdog?.Observe(_hub.HostConnected, _hub.HostLeft);
        _identity.Update(_hub, world);
        TellHostOfListing();
        long now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_loggedAt, now);
        if (elapsed < LogEvery) return;

        _loggedAt = now;
        string time = DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var paths = world.SystemOf<Meitou.Simulation.Movement.MovementSystem>()?.Paths;
        string routes = $"routes {paths?.RoutesAccepted} accepted {paths?.RoutesRejected} rejected";
        Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{time} {_hub.Stats.Summary()}; {routes}; world tick {tickMs:0.00} ms"));
        LogTickProfile(world, time, elapsed.TotalSeconds);
    }

    /// <summary>
    /// The line after the hub's: the world's tick profile summed since the last one (the loop keeps it on while the hub runs), as ms a tick by
    /// phase, system, slow world system and part (<see cref="TickProfileText.Summary"/>); none when no tick ran. The window is kept for the
    /// dashboard (<see cref="LastReport"/>) and the profile then starts over.
    /// </summary>
    void LogTickProfile(World world, string time, double seconds)
    {
        LastReport = Measure(world, seconds);
        _loggedSends = Stats.Sends;
        if (LastReport.Profile is { } window) Console.WriteLine($"{time} tickprof  {TickProfileText.Summary(window)}");

        world.Profile.Clear();
    }

    /// <summary>
    /// A hosted game's player (<c>--stop-with-host</c>) is told in the chat when the server became listed, or that its port is closed: the host
    /// alone, once it is seated to read it. A dedicated server only logs it.
    /// </summary>
    void TellHostOfListing()
    {
        _listingNotice = _listing?.TakeNotice() ?? _listingNotice;
        if (_watchdog is null) _listingNotice = null;
        if (_listingNotice is not null && _hub.TellHost(_listingNotice)) _listingNotice = null;
    }

    /// <summary>
    /// Closes the connections and stops listening.
    /// </summary>
    public void Dispose()
    {
        _listing?.Dispose();
        _hosting?.Dispose();
        _hub.Dispose();
        _publisher?.Dispose();
        _alerts?.Dispose();
        _database?.Dispose();
        _positions?.Dispose();
        _economy?.Dispose();
    }
}
