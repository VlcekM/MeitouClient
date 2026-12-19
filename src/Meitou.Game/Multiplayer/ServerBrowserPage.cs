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
    /// The page's widgets: the summary line, the list, the search box with its label, the two filter buttons and Refresh.
    /// </summary>
    internal const string SummaryLabel = "lbServers", ListName = "ServerList", SearchLabel = "lbServerSearch", SearchBox = "ServerSearchEdit",
        FullButton = "HideFullButton", BuildButton = "HideBuildButton", RefreshButton = "RefreshButton";

    /// <summary>
    /// The widgets only this page shows.
    /// </summary>
    internal static readonly string[] Widgets = [SummaryLabel, ListName, SearchLabel, SearchBox, FullButton, BuildButton, RefreshButton];

    /// <summary>
    /// The colour of a row this game cannot join (another build), in the Faithful list.
    /// </summary>
    const string GreyedColour = "0.5 0.5 0.5";

    /// <summary>
    /// The link to the list service.
    /// </summary>
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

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
    /// The rows as made last, with what they were made from: the servers, the search text and the filters.
    /// </summary>
    (IReadOnlyList<ScannedServer> From, string Search, bool HideFull, bool HideBuilds, List<ScannedServer> Rows) _rows = ([], "", false, false, []);

    /// <summary>
    /// The list and its worker.
    /// </summary>
    internal ServerScan Scan { get; } = new(Http);

    /// <summary>
    /// The hash of this game's mod parity manifest (docs/replication.md "Mod parity"), asked once, on a worker: making it reads and hashes
    /// every mod. Set by the host of the game; null: unknown.
    /// </summary>
    internal Func<string?>? LocalMods { get; set; }

    /// <summary>
    /// The address of the selected server (<c>host:port</c>) while it is among the rows; empty: none.
    /// </summary>
    internal string SelectedAddress => Rows.Any(row => row.Entry.Address == _selected) ? _selected : "";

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

    #endregion

    #region Rows

    /// <summary>
    /// The servers shown (<see cref="ServerScan.Arrange"/>): those the search text and the filters keep, the ones this game can join first.
    /// </summary>
    internal IReadOnlyList<ScannedServer> Rows
    {
        get
        {
            var servers = Scan.Servers;
            string search = dialog.Text(SearchBox).Trim();
            bool sameFilters = _rows.Search == search && _rows.HideFull == HideFull && _rows.HideBuilds == HideOtherBuilds;
            if (ReferenceEquals(_rows.From, servers) && sameFilters) return _rows.Rows;

            var rows = ServerScan.Arrange(servers, search, HideFull, HideOtherBuilds, Joinable);
            _rows = (servers, search, HideFull, HideOtherBuilds, rows);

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

    #endregion

    #region Actions

    /// <summary>
    /// The page is shown: the list is read when it never was.
    /// </summary>
    internal void Shown()
    {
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
    /// Flips the full servers' filter, or the other builds' (<paramref name="builds"/>), and keeps it.
    /// </summary>
    internal void Toggle(bool builds)
    {
        if (builds) HideOtherBuilds = !HideOtherBuilds;
        else HideFull = !HideFull;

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
        BindButton(b, RefreshButton, FrontendScreens.UpperCaption("Refresh"), false);
        BindList(b);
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
            new(Loc.Tr("Name"), 170 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Players"), 80 * scale), new(Loc.Tr("Mode"), 80 * scale),
            new(Loc.Tr("Mods"), 120 * scale), new(Loc.Tr("Build"), 100 * scale), new(Loc.Tr("Ping"), 60 * scale),
        ];
        var rows = Rows;
        b.Lists[ListName] = [.. rows.Select((server, index) => Row(server, index))];
        b.SelectedItems[ListName] = rows.ToList().FindIndex(server => server.Entry.Address == _selected);
    }

    /// <summary>
    /// The row of <paramref name="server"/>, the <paramref name="index"/>th: its cells, and sort keys that keep the page's order under every
    /// column but the name's.
    /// </summary>
    UiListItem Row(ScannedServer server, int index)
    {
        string name = MyGuiColours.Literal(server.Info.Name);
        string order = index.ToString("D5", CultureInfo.InvariantCulture);
        string ping = (server.PingMs < 0 ? 99999 : server.PingMs).ToString("D5", CultureInfo.InvariantCulture);
        string[] cells = [name, server.PlayersText, Loc.Tr(server.ModeCaption), ModsText(server), server.Info.Version, server.PingText];
        string[] keys = [server.Info.Name.ToLowerInvariant(), order, server.Info.Mode + order, order, server.Info.Version + order, ping];
        return new UiListItem(server.Entry.Address, name, cells, keys, Joinable(server) ? null : GreyedColour);
    }

    #endregion
}
