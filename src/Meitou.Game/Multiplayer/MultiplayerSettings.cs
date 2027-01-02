namespace Meitou.Game.Multiplayer;

/// <summary>
/// A server the player joined, remembered for the Join page's list.
/// </summary>
/// <param name="Address">The address as it connects (<c>host:port</c>).</param>
/// <param name="UsedUtc">When it was last joined (UTC).</param>
public sealed record RecentServer(string Address, DateTime UsedUtc);

/// <summary>
/// What the Multiplayer window remembers (meitou.user.json, <see cref="Host.UserConfig.Multiplayer"/>): the choices of the Host and Join pages and the
/// servers joined last, so the next game starts from them.
/// </summary>
public sealed class MultiplayerSettings
{
    /// <summary>
    /// The server rules of the Host page's Server rules list (<see cref="ServerRules"/>), by the rule's <c>meitou.server.json</c> key
    /// (<c>vendorRespawn</c>): <c>true</c> for a switch that is on, a number or a text as typed. A rule without an entry is the server's own.
    /// </summary>
    public Dictionary<string, string> Rules { get; set; } = [];

    /// <summary>
    /// Suspend offline factions and protect their characters and buildings. This and the six settings after it are how older files kept
    /// these rules: read once into <see cref="Rules"/> when the window opens (<see cref="ServerRules.AdoptOlderSettings"/>).
    /// </summary>
    public bool FreezeOffline { get; set; }

    /// <summary>
    /// Prevent hostile campaigns against offline factions.
    /// </summary>
    public bool NoOfflineRaids { get; set; }

    /// <summary>
    /// Let clients' cameras leave their squads (the server's <c>--no-camera-leash</c>); off: only admins' may.
    /// </summary>
    public bool FreeCamera { get; set; }

    /// <summary>
    /// A war needs both factions to declare it; factions not at war cannot attack or rob each other (<c>--mutual-war</c>).
    /// </summary>
    public bool MutualWar { get; set; }

    /// <summary>
    /// Blueprints and map items are read in place for the reader's faction and never move (docs/game/loot-recovery.md "Learn in place").
    /// </summary>
    public bool LearnInPlace { get; set; }

    /// <summary>
    /// How long picking and cutting locks take, as a multiple of the game's time (the server's <c>--interaction-time</c>); 1: the game's.
    /// </summary>
    public float InteractionTime { get; set; } = 1;

    /// <summary>
    /// The private server greeting sent on each successful join.
    /// </summary>
    public string? Motd { get; set; }

    /// <summary>
    /// The port a server listens on when none is chosen.
    /// </summary>
    public const int DefaultPort = 27015;

    /// <summary>
    /// How many recent servers are kept.
    /// </summary>
    public const int MaxRecent = 50;

    /// <summary>
    /// The display name saved for multiplayer.
    /// </summary>
    public string PlayerName { get; set; } = "";

    /// <summary>
    /// Whether the player explicitly saved the name since automatic names were retired.
    /// </summary>
    public bool NameChosen { get; set; }

    /// <summary>
    /// The saved name for joins and invites. Older settings can contain the automatic name even if the player cancelled the prompt.
    /// </summary>
    public string PlayerId => !NameChosen && Host.UserName.IsLegacyPlayer(PlayerName) ? "" : PlayerName;

    /// <summary>
    /// Kept for API compatibility. No name is supplied before the player chooses one.
    /// </summary>
    public static string DefaultPlayerName => "";

    /// <summary>
    /// The port the Host page listens on.
    /// </summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>
    /// How the players share the world: <c>coop</c> or <c>clans</c> (the server's <c>--player-mode</c>).
    /// </summary>
    public string Mode { get; set; } = "coop";

    /// <summary>
    /// The transport the host's server listens on (<see cref="HostTransports"/>).
    /// </summary>
    public string Transport { get; set; } = HostTransports.Udp;

    /// <summary>
    /// The most players the host's server seats at once, the host among them (the server's <c>--max-players</c>); 0: no limit.
    /// </summary>
    public int MaxPlayers { get; set; }

    /// <summary>
    /// Characters each player in a faction adds to its character cap in Clans mode (<c>--characters-per-player</c>); 1 to 2048 (default 10).
    /// </summary>
    public int CharactersPerPlayer { get; set; } = Simulation.ServerScaling.DefaultCharactersPerPlayer;

    /// <summary>
    /// Total character limit of the shared faction in Co-op mode (<c>--coop-faction-size</c>); 1 to 2048 (default 30).
    /// </summary>
    public int CoopFactionSize { get; set; } = Simulation.ServerScaling.DefaultCoopMaxFactionSize;

    /// <summary>
    /// Maximum members in one squad in Clans and Co-op modes (<c>--coop-squad-size</c>); 1 to 2048 (default 20).
    /// </summary>
    public int CoopSquadSize { get; set; } = Simulation.ServerScaling.DefaultCoopMaxSquadSize;

    /// <summary>
    /// Maximum squads a human faction may create in Clans and Co-op modes (<c>--coop-max-squads</c>); 1 to 2048 (default 10).
    /// </summary>
    public int CoopMaxSquads { get; set; } = Simulation.ServerScaling.DefaultCoopMaxSquads;

    /// <summary>
    /// The save the Host page had selected (its folder name); empty: a new game.
    /// </summary>
    public string Save { get; set; } = "";

    /// <summary>
    /// The address typed on the Join page last.
    /// </summary>
    public string Address { get; set; } = "";

    /// <summary>
    /// Whether the hosted server asks to be on the public server list (the server's <c>--public</c>): its address becomes public.
    /// </summary>
    public bool ListPublicly { get; set; }

    /// <summary>
    /// The hosted server's name in the server browser (<c>--server-name</c>); empty: the player's name and "'s game".
    /// </summary>
    public string ServerName { get; set; } = "";

    /// <summary>
    /// Whether the Servers page leaves out servers with as many players as they seat.
    /// </summary>
    public bool HideFullServers { get; set; }

    /// <summary>
    /// Whether the Servers page leaves out servers of another build, which this game cannot join.
    /// </summary>
    public bool HideOtherBuilds { get; set; }

    /// <summary>
    /// Whether the Join page shows only favorited servers.
    /// </summary>
    public bool FavoritesOnly { get; set; }

    /// <summary>
    /// Addresses (<c>host:port</c>) marked as favorites, which the server browser keeps at the top.
    /// </summary>
    public List<string> Favorites { get; set; } = [];

    /// <summary>
    /// Whether the player has accepted the warning that multiplayer is still in development (shown before the window opens until then).
    /// </summary>
    public bool DisclaimerAccepted { get; set; }

    /// <summary>
    /// Compatibility flag for older clients. Only a valid name allows entry.
    /// </summary>
    public bool NamePrompted { get; set; }

    /// <summary>
    /// Whether the player has dismissed the Clans mode onboarding guide at least once (shown automatically on first join to a Clans server, even
    /// when the server has no MOTD).
    /// </summary>
    public bool ClansGuideSeen { get; set; }

    /// <summary>
    /// The servers joined, the newest first (at most <see cref="MaxRecent"/>).
    /// </summary>
    public List<RecentServer> Recent { get; set; } = [];

    /// <summary>
    /// The gateways and verified IPs joined through (<see cref="Online.ServerEntry.JoinEndpoint"/>), each mapped to its server's stable address
    /// (<see cref="Online.ServerEntry.Address"/>): the lists below stay under that key whichever way a join takes. The launcher writes it too.
    /// </summary>
    public Dictionary<string, string> Gateways { get; set; } = [];

    /// <summary>
    /// Per-server chat channel names (keyed by lower-cased server address) that the player chose to opt out of or hide.
    /// </summary>
    public Dictionary<string, List<string>> ChannelOptOuts { get; set; } = [];

    /// <summary>
    /// Per-server player names (keyed by lower-cased server address) locally muted in proximity voice chat.
    /// </summary>
    public Dictionary<string, List<string>> VoiceMutes { get; set; } = [];

    /// <summary>
    /// Per-server player names (keyed by lower-cased server address) locally ignored in chat and voice (<c>/ignore</c> or Players window).
    /// </summary>
    public Dictionary<string, List<string>> IgnoredPlayers { get; set; } = [];

    /// <summary>
    /// Records a validated name from the prompt or the multiplayer window.
    /// </summary>
    internal void ChooseName(string name)
    {
        PlayerName = name;
        NameChosen = true;
        NamePrompted = true;
    }

    /// <summary>
    /// Puts <paramref name="address"/> first in <see cref="Recent"/> (an older entry of it goes), keeping <see cref="MaxRecent"/>.
    /// </summary>
    public void Remember(string address)
    {
        Recent.RemoveAll(r => string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, new RecentServer(address, DateTime.UtcNow));
        if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
    }

    /// <summary>
    /// Whether <paramref name="address"/> is marked as a favorite.
    /// </summary>
    public bool IsFavorite(string address) => Favorites.Any(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Toggles <paramref name="address"/> in <see cref="Favorites"/>.
    /// </summary>
    public void ToggleFavorite(string address)
    {
        if (Favorites.RemoveAll(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase)) == 0) Favorites.Add(address);
    }

    /// <summary>
    /// When <paramref name="address"/> was last joined (UTC), or null if never joined.
    /// </summary>
    public DateTime? LastJoinedUtc(string address) =>
        Recent.FirstOrDefault(r => string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase))?.UsedUtc;
}
