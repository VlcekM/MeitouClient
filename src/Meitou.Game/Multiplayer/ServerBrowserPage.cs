using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Steamworks;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Online;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The Servers page of the Multiplayer window (docs/replication.md "Server list"): the public servers with their players, mode, mods, build and
/// ping, a search box, two filters and Refresh; Join joins the selected one. Both UIs show this state: the Faithful one binds the widgets of
/// <see cref="MultiplayerLayouts.Dialog"/>, the Meitou one draws it (<see cref="MeitouMultiplayerWindow"/>).
/// </summary>
sealed class ServerBrowserPage(MultiplayerDialog dialog, PlayerInterface player)
{
    #region State

    /// <summary>
    /// The page's widgets: the summary line, the list, the search box with its label, the filter buttons, Refresh, Favorite and Join IP.
    /// </summary>
    internal const string SummaryLabel = "lbServers", ListName = "ServerList", SearchLabel = "lbServerSearch", SearchBox = "ServerSearchEdit",
        FullButton = "HideFullButton", BuildButton = "HideBuildButton", FavoritesButton = "FavoritesOnlyButton", RefreshButton = "RefreshButton",
        FavoriteButton = "FavoriteServerButton", JoinIpButton = "JoinIpButton";

    /// <summary>
    /// The widgets only this page shows.
    /// </summary>
    internal static readonly string[] Widgets =
    [
        SummaryLabel, ListName, SearchLabel, SearchBox, FullButton, BuildButton, FavoritesButton, RefreshButton, FavoriteButton, JoinIpButton,
    ];

    /// <summary>
    /// The colour of a row this game cannot join (another build), in the Faithful list.
    /// </summary>
    const string GreyedColour = "0.5 0.5 0.5";

    /// <summary>
    /// The link to the list service.
    /// </summary>
    static readonly HttpClient Http = ServerList.NewReadClient();

    /// <summary>
    /// The address of the selected server; empty: none.
    /// </summary>
    string _selected = "";

    /// <summary>
    /// The hash of this game's mods, once a worker made it; null before, and without <see cref="LocalMods"/>.
    /// </summary>
    volatile string? _localMods;

    /// <summary>
    /// Whether the worker that makes <see cref="_localMods"/> was started.
    /// </summary>
    bool _askedLocalMods;

    /// <summary>
    /// Initial sort: most players first.
    /// </summary>
    static readonly ServerSort InitialSort = new(ServerSortColumn.Players, false);

    /// <summary>
    /// The rows as made last, with what they were made from: the servers, the search text, filters, sort and favorite revision.
    /// </summary>
    (IReadOnlyList<ScannedServer> From, string Search, bool HideFull, bool HideBuilds, bool FavOnly, ServerSort Sort, int Rev,
        List<ScannedServer> Rows) _rows = ([], "", false, false, false, InitialSort, -1, []);

    /// <summary>
    /// Active sort column and direction.
    /// </summary>
    ServerSort _sort = InitialSort;

    /// <summary>
    /// Incremented whenever favorites or recents change so <see cref="Rows"/> re-sorts.
    /// </summary>
    int _revision;

    /// <summary>
    /// The list and its worker.
    /// </summary>
    internal ServerScan Scan { get; } = new(Http);

    /// <summary>
    /// Active sort column and direction.
    /// </summary>
    internal ServerSort Sort => _sort;

    /// <summary>
    /// The hash of this game's mod parity manifest (docs/replication.md "Mod parity"), asked once, on a worker: making it reads and hashes
    /// every mod. Set by the host of the game; null: unknown.
    /// </summary>
    internal Func<string?>? LocalMods { get; set; }

    /// <summary>
    /// The address of the selected server (<c>host:port</c>) while it is among the rows; empty: none.
    /// </summary>
    internal string SelectedAddress => SelectedServer?.Entry.Address ?? "";

    /// <summary>
    /// The selected server while it is among the rows; null when none is selected.
    /// </summary>
    internal ScannedServer? SelectedServer => Rows.FirstOrDefault(row => row.Entry.Address == _selected);

    /// <summary>
    /// Whether full servers are left out (kept in the settings).
    /// </summary>
    internal bool HideFull
    {
        get => dialog.Settings.HideFullServers;
        set => dialog.Settings.HideFullServers = value;
    }

    /// <summary>
    /// Whether servers of another build, which this game cannot join, are left out (kept in the settings).
    /// </summary>
    internal bool HideOtherBuilds
    {
        get => dialog.Settings.HideOtherBuilds;
        set => dialog.Settings.HideOtherBuilds = value;
    }

    /// <summary>
    /// Whether only favorited servers are shown (kept in the settings).
    /// </summary>
    internal bool FavoritesOnly
    {
        get => dialog.Settings.FavoritesOnly;
        set => dialog.Settings.FavoritesOnly = value;
    }

    /// <summary>
    /// Whether <paramref name="server"/> is marked as a favorite.
    /// </summary>
    internal bool IsFavorite(ScannedServer server) => server.Entry.IsFavorite(dialog.Settings.IsFavorite);

    #endregion

    #region Rows

    /// <summary>
    /// The servers shown (<see cref="ServerScan.Arrange"/>): filtered and sorted with favorites kept at the top.
    /// </summary>
    internal IReadOnlyList<ScannedServer> Rows
    {
        get
        {
            var servers = Scan.Servers;
            string search = dialog.Text(SearchBox).Trim();
            bool same = _rows.Search == search && _rows.HideFull == HideFull && _rows.HideBuilds == HideOtherBuilds
                && _rows.FavOnly == FavoritesOnly && _rows.Sort == _sort && _rows.Rev == _revision;
            if (ReferenceEquals(_rows.From, servers) && same) return _rows.Rows;

            var rows = ServerScan.Arrange(servers, search, HideFull, HideOtherBuilds, Joinable, FavoritesOnly,
                IsFavorite, LastJoinedUtc, _sort);
            _rows = (servers, search, HideFull, HideOtherBuilds, FavoritesOnly, _sort, _revision, rows);

            return _rows.Rows;
        }
    }

    /// <summary>
    /// Whether <paramref name="server"/> runs this game's build and protocol: a server of another refuses the join.
    /// </summary>
    internal static bool Joinable(ScannedServer server) =>
        server.Info.Protocol == HubProtocol.Version && server.Info.Version == SteamLobbyData.Version();

    #endregion

    #region Texts

    /// <summary>
    /// The line over the list: that the list is being read, why it could not be, or how many servers and players it has.
    /// </summary>
    internal string Summary
    {
        get
        {
            if (Scan.Failure is { } failure) return Loc.Tr("The server list cannot be read: {1}", failure);

            var servers = Scan.Servers;
            if (Scan.Loading && servers.Count == 0) return Loc.Tr("Reading the server list...");
            if (servers.Count == 0) return Loc.Tr("No public servers right now.");

            return Loc.Tr("Servers: {1}, players: {2}", servers.Count, servers.Sum(server => server.Info.Players));
        }
    }

    /// <summary>
    /// The mods of <paramref name="server"/>: that they are this game's (no sync on joining), else how many it loads.
    /// </summary>
    internal string ModsText(ScannedServer server)
    {
        if (_localMods is { Length: > 0 } local && local == server.Info.ModsHash) return Loc.Tr("Same as yours");

        return server.Info.ModCount == 0 ? Loc.Tr("None") : server.Info.ModCount.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Also recognize joins made before the server advertised a DNS name.
    /// </summary>
    DateTime? LastJoinedUtc(ScannedServer server) => server.Entry.LastJoined(dialog.Settings.LastJoinedUtc);

    /// <summary>
    /// Relative time since <paramref name="server"/> was last joined (e.g. "3h ago"), or "-" when never joined.
    /// </summary>
    internal string LastJoinedText(ScannedServer server) =>
        ServerAge.TimeAgo(LastJoinedUtc(server), DateTime.UtcNow, (text, args) => Loc.Tr(text, args));

    #endregion

    #region Actions

    /// <summary>
    /// The page is shown: the list is read when it never was.
    /// </summary>
    internal void Shown()
    {
        _revision++;
        if (!Scan.Started) Scan.Refresh();
        if (_askedLocalMods || LocalMods is not { } localMods) return;

        _askedLocalMods = true;
        _ = Task.Run(() => _localMods = localMods());
    }

    /// <summary>
    /// Selects the server at <paramref name="address"/>.
    /// </summary>
    internal void Select(string address) => _selected = address;

    /// <summary>
    /// Toggles sorting by <paramref name="column"/>.
    /// </summary>
    internal void SortBy(ServerSortColumn column) => _sort = ServerSort.Toggle(_sort, column);

    /// <summary>
    /// Toggles favorite state for <paramref name="address"/> and saves settings.
    /// </summary>
    internal void ToggleFavorite(string address)
    {
        if (address.Length == 0) return;

        var entry = Rows.FirstOrDefault(row => row.Entry.Address == address)?.Entry;
        if (entry is null) return;

        entry.ToggleFavorite(dialog.Settings.IsFavorite, dialog.Settings.ToggleFavorite);
        _revision++;
        dialog.SaveSettings?.Invoke();
    }

    /// <summary>
    /// Flips the full servers' filter, or the other builds' (<paramref name="builds"/>), and keeps it.
    /// </summary>
    internal void Toggle(bool builds)
    {
        if (builds) HideOtherBuilds = !HideOtherBuilds;
        else HideFull = !HideFull;

        dialog.SaveSettings?.Invoke();
    }

    /// <summary>
    /// Flips the favorites-only filter and keeps it.
    /// </summary>
    internal void ToggleFavoritesOnly()
    {
        FavoritesOnly = !FavoritesOnly;
        dialog.SaveSettings?.Invoke();
    }

    /// <summary>
    /// An event of the page's widgets; true when it was one.
    /// </summary>
    internal bool Action(MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case ListName when e.Action == "select": Select(e.Text); return true;
            case FullButton: Toggle(builds: false); return true;
            case BuildButton: Toggle(builds: true); return true;
            case FavoritesButton: ToggleFavoritesOnly(); return true;
            case FavoriteButton: ToggleFavorite(SelectedAddress); return true;
            case JoinIpButton: dialog.OpenJoinIpPrompt(); return true;
            case RefreshButton: Scan.Refresh(); return true;
            default: return false;
        }
    }

    #endregion

    #region Bindings

    /// <summary>
    /// The page's captions, list and buttons in the Faithful window.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        b.Text[SummaryLabel] = Summary;
        b.Text[SearchLabel] = Loc.Tr("Search");
        BindButton(b, FullButton, Loc.Tr("Hide full"), HideFull);
        BindButton(b, BuildButton, Loc.Tr("Hide other builds"), HideOtherBuilds);
        BindButton(b, FavoritesButton, Loc.Tr("Favorites"), FavoritesOnly);
        BindButton(b, RefreshButton, FrontendScreens.UpperCaption("Refresh"), false);
        BindButton(b, JoinIpButton, FrontendScreens.UpperCaption("Join IP"), false);

        string selected = SelectedAddress;
        bool hasSelection = selected.Length > 0;
        BindToggleAction(b, FavoriteButton, Loc.Tr("Favorite"), SelectedServer is { } server && IsFavorite(server), hasSelection);
        BindList(b);
    }

    /// <summary>
    /// A button that is active only when <paramref name="enabled"/>.
    /// </summary>
    static void BindToggleAction(UiBindings b, string name, string caption, bool on, bool enabled)
    {
        b.Text[name] = caption;
        b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = on ? "true" : "false" };
        if (!enabled) return;

        b.Disabled.Remove(name);
        b.Actions[name] = name;
    }

    /// <summary>
    /// A live button with <paramref name="caption"/>, down while <paramref name="on"/>.
    /// </summary>
    static void BindButton(UiBindings b, string name, string caption, bool on)
    {
        b.Text[name] = caption;
        b.Disabled.Remove(name);
        b.Actions[name] = name;
        b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = on ? "true" : "false" };
    }

    /// <summary>
    /// The servers as rows, a server this game cannot join greyed; a name's <c>#</c> is written so the list shows it as it is.
    /// </summary>
    void BindList(UiBindings b)
    {
        float scale = player.UiScale;
        b.Columns[ListName] =
        [
            new(Loc.Tr("Name"), 150 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Players"), 72 * scale), new(Loc.Tr("Mode"), 74 * scale),
            new(Loc.Tr("Mods"), 100 * scale), new(Loc.Tr("Build"), 90 * scale), new(Loc.Tr("Last joined"), 95 * scale),
            new(Loc.Tr("Ping"), 55 * scale),
        ];
        var rows = Rows;
        b.Lists[ListName] = [.. rows.Select(Row)];
        b.SelectedItems[ListName] = rows.ToList().FindIndex(server => server.Entry.Address == _selected);
    }

    /// <summary>
    /// Put the badge over the Faithful name cell after sorting and scrolling. Leave selection and double clicks with the row.
    /// </summary>
    internal void AddShield(List<UiControl> controls)
    {
        if (Rows.FirstOrDefault(server => server.IsOfficial) is not { } official) return;

        int index = controls.FindIndex(IsNameCell);
        if (index < 0) return;

        var cell = controls[index];
        var row = cell.Bounds;
        float size = Math.Min(18 * player.UiScale, row.Height);
        var bounds = new UiRect(row.X + 3 * player.UiScale, row.Y + (row.Height - size) / 2, size, size);
        var props = new Dictionary<string, string>(cell.Properties)
        {
            ["TextPadding"] = new UiInsets(size + 5 * player.UiScale, 0, 0, 0).ToString(),
        };
        controls[index] = cell with { Properties = props };

        var tip = new Dictionary<string, string>
        {
            [UiTooltips.Type] = "0",
            [UiTooltips.Text] = Loc.Tr(ScannedServer.OfficialTooltip),
        };
        controls.Add(new("CommunityShield", ServerShield.ControlType, bounds, "", "", "", true, tip,
            new(0.95f, 0.75f, 0.36f, 1), Pickable: false, Clip: cell.Clip));

        bool IsNameCell(UiControl control) =>
            control.Argument == official.Entry.Address && control.Name.StartsWith(ListName + "@column0-list@row", StringComparison.Ordinal);
    }

    /// <summary>
    /// The row of <paramref name="server"/>: its cells, and sort keys for each column (favorites before the others).
    /// </summary>
    UiListItem Row(ScannedServer server)
    {
        bool favorite = IsFavorite(server);
        string rawName = MyGuiColours.Literal(server.DisplayName);
        if (server.Info.PasswordRequired) rawName = Loc.Tr("[Password] {1}", rawName);
        string name = favorite ? Loc.Tr("[*] {1}", rawName) : rawName;

        // The list turns the whole key round when it sorts descending, so the favorites' digit turns with it to keep them at the top.
        bool descending = player.FaithfulScreens.SortsDescending(MultiplayerLayouts.DialogScreen, ListName);
        string rank = favorite == descending ? "1" : "0";
        string playersKey = rank + (99999 - server.Info.Players).ToString("D5", CultureInfo.InvariantCulture);
        string modsKey = rank + server.Info.ModCount.ToString("D5", CultureInfo.InvariantCulture);
        string pingKey = rank + (server.PingMs < 0 ? 99999 : server.PingMs).ToString("D5", CultureInfo.InvariantCulture);
        var lastUtc = LastJoinedUtc(server);
        string joinedKey = rank + (lastUtc is { } u
            ? (DateTime.MaxValue.Ticks - u.Ticks).ToString("D20", CultureInfo.InvariantCulture)
            : "99999999999999999999");

        string[] cells =
        [
            name, server.PlayersText, Loc.Tr(server.ModeCaption), ModsText(server), server.Info.Version, LastJoinedText(server), server.PingText,
        ];
        string[] keys =
        [
            rank + server.Info.Name.ToLowerInvariant(), playersKey, rank + server.Info.Mode, modsKey,
            rank + server.Info.Version.ToLowerInvariant(), joinedKey, pingKey,
        ];
        return new UiListItem(server.Entry.Address, name, cells, keys, Joinable(server) ? null : GreyedColour);
    }

    #endregion
}
