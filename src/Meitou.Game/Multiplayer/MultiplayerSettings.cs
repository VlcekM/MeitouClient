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
    /// The player's name, which is the id the server knows the player by (the same name takes the same seat again); empty: <c>player-</c> and the
    /// user's name.
    /// </summary>
    public string PlayerName { get; set; } = "";

    /// <summary>
    /// The name every join plays as, the window's, an invite's and a <c>--connect</c> run's without <c>--player-id</c>: <see cref="PlayerName"/>, else
    /// <see cref="DefaultPlayerName"/>.
    /// </summary>
    public string PlayerId => PlayerName.Length > 0 ? PlayerName : DefaultPlayerName;

    /// <summary>
    /// Whether <see cref="PlayerId"/> is still the automatic <c>player-</c> user name (<see cref="DefaultPlayerName"/>).
    /// </summary>
    internal bool UsesDefaultName => string.Equals(PlayerId, DefaultPlayerName, StringComparison.Ordinal);

    /// <summary>
    /// The name when the player has chosen none: <c>player-</c> and the user's name, or <c>player</c> when that is no player id.
    /// </summary>
    public static string DefaultPlayerName
    {
        get
        {
            string id = "player-" + Environment.UserName;
            return Meitou.Simulation.Replication.Protocol.HubProtocol.IsPlayerId(id) ? id : "player";
        }
    }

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
    /// Characters each player in a faction adds to its character cap in Clans mode (<c>--characters-per-player</c>); 1 to 256 (default 10).
    /// </summary>
    public int CharactersPerPlayer { get; set; } = Simulation.ServerScaling.DefaultCharactersPerPlayer;

    /// <summary>
    /// Total character limit of the shared faction in Co-op mode (<c>--coop-faction-size</c>); 1 to 256 (default 30).
    /// </summary>
    public int CoopFactionSize { get; set; } = Simulation.ServerScaling.DefaultCoopMaxFactionSize;

    /// <summary>
    /// Maximum members in one squad in Co-op mode (<c>--coop-squad-size</c>); 1 to 256 (default 20).
    /// </summary>
    public int CoopSquadSize { get; set; } = Simulation.ServerScaling.DefaultCoopMaxSquadSize;

    /// <summary>
    /// Maximum squads the shared faction may create in Co-op mode (<c>--coop-max-squads</c>); 1 to 256 (default 10).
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
    /// Addresses (<c>host:port</c>) marked as favorites in the server browser.
    /// </summary>
    public List<string> Favorites { get; set; } = [];

    /// <summary>
    /// Addresses (<c>host:port</c>) pinned to the top of the server browser.
    /// </summary>
    public List<string> Pinned { get; set; } = [];

    /// <summary>
    /// Whether the player has accepted the warning that multiplayer is still in development (shown before the window opens until then).
    /// </summary>
    public bool DisclaimerAccepted { get; set; }

    /// <summary>
    /// Whether the player has been prompted once to replace the automatic <c>player-</c> name after opening the Multiplayer window.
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
    /// Whether <paramref name="address"/> is pinned to the top of the server browser.
    /// </summary>
    public bool IsPinned(string address) => Pinned.Any(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Toggles <paramref name="address"/> in <see cref="Favorites"/>.
    /// </summary>
    public void ToggleFavorite(string address)
    {
        if (Favorites.RemoveAll(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase)) == 0) Favorites.Add(address);
    }

    /// <summary>
    /// Toggles <paramref name="address"/> in <see cref="Pinned"/>.
    /// </summary>
    public void TogglePinned(string address)
    {
        if (Pinned.RemoveAll(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase)) == 0) Pinned.Add(address);
    }

    /// <summary>
    /// When <paramref name="address"/> was last joined (UTC), or null if never joined.
    /// </summary>
    public DateTime? LastJoinedUtc(string address) =>
        Recent.FirstOrDefault(r => string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase))?.UsedUtc;
}
