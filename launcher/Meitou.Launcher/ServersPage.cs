using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Meitou.Join;
using Meitou.Online;

namespace Meitou.Launcher;

/// <summary>
/// What the Servers page takes from the window: the version Play starts (null: none installed) and the start of the game on a server.
/// </summary>
sealed record ServersHost(Func<string?> PlayedVersion, Func<JoinTarget, string[]?, Task> Join);

/// <summary>
/// The Servers page (docs/launcher.md "Servers"): the public server list (docs/replication.md "Server list") with favorite toggles,
/// players, mode, mods, version, last joined time and ping, sortable headers, a search box, filters and Refresh; Join starts the game on the
/// server. The list is gathered by the same worker as the game's browser (<see cref="ServerScan"/>). Built in code and in the launcher's
/// language whenever it is built, so the window's translation walk leaves it alone (<see cref="LauncherText"/>).
/// </summary>
public sealed class ServersPage : UserControl
{
    #region Page

    /// <summary>
    /// The table's columns: favorite, name, players, mode, mods, version, last joined, ping and Join.
    /// </summary>
    const string Columns = "30,*,76,84,64,120,96,56,96";

    /// <summary>
    /// Vector icon (16x16 coordinate space) for the favorite toggle.
    /// </summary>
    static readonly Geometry StarGeometry = Geometry.Parse("M8,1.5 L9.9,5.6 L14.4,6.1 L11.1,9.1 L12,13.6 L8,11.3 L4,13.6 L4.9,9.1 L1.6,6.1 L6.1,5.6 Z");

    /// <summary>
    /// Vector icon (16x16 coordinate space) for password-protected servers.
    /// </summary>
    static readonly Geometry LockGeometry = Geometry.Parse("M4.5,7 V5 A3.5,3.5 0 0 1 11.5,5 V7 M3,7 H13 V14 H3 Z");

    /// <summary>
    /// Shield with a check cut out, matching the game's vector badge.
    /// </summary>
    static readonly Geometry ShieldGeometry = Geometry.Parse(
        "M9,1 L16,3.5 V8 L15,11.5 L13,14 L9,17 L5,14 L3,11.5 L2,8 V3.5 Z M8,12 L13.5,6.5 L12,5 L8,9 L6,7 L4.5,8.5 Z");

    /// <summary>
    /// Brass gold for an active star.
    /// </summary>
    static readonly IBrush ActiveIconBrush = SolidColorBrush.Parse("#d9b56e");

    /// <summary>
    /// Outline of an inactive star.
    /// </summary>
    static readonly IBrush InactiveIconBrush = SolidColorBrush.Parse("#6e685d");

    /// <summary>
    /// Background tint of a favorite server.
    /// </summary>
    static readonly IBrush FavoriteRowBrush = SolidColorBrush.Parse("#1c816635");

    /// <summary>
    /// Shows the servers gathered so far while a run is under way.
    /// </summary>
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    /// <summary>
    /// The window's services, null until <see cref="Attach"/>.
    /// </summary>
    ServersHost? _host;

    /// <summary>
    /// The list and its worker.
    /// </summary>
    ServerScan? _scan;

    /// <summary>
    /// The search text.
    /// </summary>
    string _search = "";

    /// <summary>
    /// The address typed in the direct-connect box.
    /// </summary>
    string _directAddress = "";

    /// <summary>
    /// Whether the saved direct-connect address was loaded from <c>meitou.user.json</c>.
    /// </summary>
    bool _directAddressLoaded;

    /// <summary>
    /// Active filters: hide full servers, hide other versions, favorites only.
    /// </summary>
    bool _hideFull, _hideOthers, _favoritesOnly;

    /// <summary>
    /// Active table sort column and direction.
    /// </summary>
    ServerSort _sort = new(ServerSortColumn.Players, false);

    /// <summary>
    /// Favorite server addresses (loaded from <c>meitou.user.json</c>).
    /// </summary>
    HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Last-joined UTC timestamps by server address (loaded from <c>meitou.user.json</c>).
    /// </summary>
    Dictionary<string, DateTime> _recent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The header's count of servers and players.
    /// </summary>
    TextBlock? _summary;

    /// <summary>
    /// Container holding the sortable table header so it updates when the sort changes.
    /// </summary>
    Border? _headHost;

    /// <summary>
    /// The table's rows.
    /// </summary>
    StackPanel? _rows;

    /// <summary>
    /// The Refresh button, off while a run is under way.
    /// </summary>
    Button? _refresh;

    /// <summary>
    /// The direct-connect Join button, enabled when the typed address parses.
    /// </summary>
    Button? _directJoin;

    /// <summary>
    /// Connects the page to the window; called once.
    /// </summary>
    internal void Attach(ServersHost host)
    {
        _host = host;
        _scan = new ServerScan(ServerList.NewReadClient());
        _timer.Tick += (_, _) =>
        {
            if (!RowInUse()) ShowServers();
        };
    }

    /// <summary>
    /// The page became visible: loads shared user state, builds in the launcher's language, and reads the list the first time.
    /// </summary>
    public void Shown()
    {
        if (_scan is null) return;

        LoadUserState();
        Rebuild();
        if (!_scan.Started) Refresh();
    }

    /// <summary>
    /// Loads favorites, recent join times and the last direct-connect address from the shared <c>meitou.user.json</c>.
    /// </summary>
    void LoadUserState()
    {
        var settings = GameSettings.Load();
        _favorites = new(settings.GetMultiplayerStrings("favorites"), StringComparer.OrdinalIgnoreCase);
        _recent = settings.GetMultiplayerRecent();
        if (!_directAddressLoaded)
        {
            _directAddress = settings.GetMultiplayerString("address");
            _directAddressLoaded = true;
        }
    }

    /// <summary>
    /// Saves favorites back to <c>meitou.user.json</c>.
    /// </summary>
    void SaveUserState()
    {
        var settings = GameSettings.Load();
        settings.SetMultiplayerStrings("favorites", _favorites);
        settings.Save(settings.Version ?? 1);
    }

    /// <summary>
    /// Records the gateway or verified IP mapping to <paramref name="entry"/>'s stable address, before the game starts and reads it.
    /// </summary>
    static void RememberGateway(ServerEntry entry)
    {
        var settings = GameSettings.Load();
        bool changed = false;
        if (entry.JoinEndpoint != entry.Address)
        {
            settings.SetMultiplayerGateway(entry.JoinEndpoint, entry.Address);
            changed = true;
        }
        else if (settings.ClearMultiplayerGateway(entry.Endpoint))
        {
            changed = true;
        }

        if (entry.Gateway is not null && entry.PublicHost is not null)
        {
            settings.SetMultiplayerGateway(entry.Endpoint, entry.Address);
            changed = true;
        }

        if (changed) settings.Save(settings.Version ?? 1);
    }

    /// <summary>
    /// Records <paramref name="address"/> as just joined in <c>meitou.user.json</c>.
    /// </summary>
    internal void RememberServer(string address)
    {
        var entry = _scan?.Servers.FirstOrDefault(server => server.Entry.JoinEndpoint == address || server.Entry.Endpoint == address)?.Entry;
        address = entry?.Address ?? address;
        _recent[address] = DateTime.UtcNow;
        var settings = GameSettings.Load();
        settings.RememberMultiplayerServer(address);
        settings.Save(settings.Version ?? 1);
        ShowServers();
    }

    /// <summary>
    /// The language changed: everything is built again in it.
    /// </summary>
    public void LanguageChanged()
    {
        if (_scan is not null && Content is not null) Rebuild();
    }

    /// <summary>
    /// The window closes: a run under way is given up.
    /// </summary>
    public void Stop()
    {
        _timer.Stop();
        _scan?.Stop();
    }

    /// <summary>
    /// <paramref name="text"/> in the launcher's language, its holes filled.
    /// </summary>
    static string Tr(string text, params object?[] args) => LauncherText.Translate(text, args);

    /// <summary>
    /// Reads the list again and asks every server; the rows follow as the answers come.
    /// </summary>
    void Refresh()
    {
        _scan!.Refresh();
        _timer.Start();
        ShowServers();
    }

    /// <summary>
    /// The page's whole content: the header, the search box with the filters and Refresh, the direct-connect bar, and the table.
    /// </summary>
    void Rebuild()
    {
        _summary = new TextBlock { Classes = { "aside" }, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel();
        DockPanel.SetDock(_summary, Dock.Right);
        header.Children.Add(_summary);
        header.Children.Add(new TextBlock { Text = Tr("Servers") });
        var headerBar = new Border { Classes = { "header" }, Margin = new(0, 0, 0, 10), Child = header };

        _headHost = new Border { Classes = { "table-head" }, Child = HeadGrid() };
        _rows = new StackPanel();
        DockPanel.SetDock(_headHost, Dock.Top);
        var table = new DockPanel { Children = { _headHost, new ScrollViewer { Content = _rows } } };

        var tools = Tools();
        tools.Margin = new(0, 0, 12, 10);
        DockPanel.SetDock(tools, Dock.Top);

        var direct = DirectConnectBar();
        direct.Margin = new(0, 0, 12, 10);
        DockPanel.SetDock(direct, Dock.Top);

        DockPanel.SetDock(headerBar, Dock.Top);
        var page = new DockPanel();
        page.Children.Add(headerBar);
        page.Children.Add(tools);
        page.Children.Add(direct);
        page.Children.Add(new Border { Classes = { "table" }, Margin = new(0, 0, 12, 6), Child = table });
        Content = page;
        ShowServers();
    }

    /// <summary>
    /// The direct-connect row: an address input (<c>host:port</c>, <c>udp://</c>, bare host or invite link) and Join beside it.
    /// </summary>
    StackPanel DirectConnectBar()
    {
        var address = new TextBox
        {
            Text = _directAddress,
            PlaceholderText = Tr("Direct connect (host:port)"),
            Width = 320,
            MaxLength = 300,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _directJoin = new Button
        {
            Content = Tr("Join"),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = JoinParser.TryParseDirectConnect(_directAddress, out _),
        };
        address.TextChanged += (_, _) =>
        {
            _directAddress = address.Text ?? "";
            _directJoin.IsEnabled = JoinParser.TryParseDirectConnect(_directAddress, out _);
        };
        address.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;

            e.Handled = true;
            _ = JoinDirectAsync();
        };
        _directJoin.Click += (_, _) => _ = JoinDirectAsync();

        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { address, _directJoin } };
    }

    /// <summary>
    /// Starts the game directly on the address in the direct-connect box, remembering it in <c>meitou.user.json</c>.
    /// </summary>
    async Task JoinDirectAsync()
    {
        if (_host is not { } host || _directJoin is { IsEnabled: false }) return;
        if (!JoinParser.TryParseDirectConnect(_directAddress, out var target)) return;

        if (_directJoin is not null) _directJoin.IsEnabled = false;
        try
        {
            var settings = GameSettings.Load();
            settings.SetMultiplayerString("address", _directAddress.Trim());
            if (!target.IsLobby) settings.ClearMultiplayerGateway(target.HostAndPort);
            settings.Save(settings.Version ?? 1);

            await host.Join(target, null);
        }
        finally
        {
            if (_directJoin is not null) _directJoin.IsEnabled = JoinParser.TryParseDirectConnect(_directAddress, out _);
        }
    }

    /// <summary>
    /// The row over the table: the search box, the three filters and Refresh.
    /// </summary>
    DockPanel Tools()
    {
        var search = new TextBox { Text = _search, PlaceholderText = Tr("Search"), Width = 240, MaxLength = 64 };
        search.TextChanged += (_, _) => SetSearch(search.Text ?? "");

        var full = new CheckBox { Content = Tr("Hide full"), IsChecked = _hideFull, VerticalAlignment = VerticalAlignment.Center };
        full.IsCheckedChanged += (_, _) => SetFilters(full.IsChecked == true, _hideOthers, _favoritesOnly);

        var others = new CheckBox { Content = Tr("Hide other versions"), IsChecked = _hideOthers, VerticalAlignment = VerticalAlignment.Center };
        others.IsCheckedChanged += (_, _) => SetFilters(_hideFull, others.IsChecked == true, _favoritesOnly);

        var favs = new CheckBox { Content = Tr("Favorites"), IsChecked = _favoritesOnly, VerticalAlignment = VerticalAlignment.Center };
        favs.IsCheckedChanged += (_, _) => SetFilters(_hideFull, _hideOthers, favs.IsChecked == true);

        _refresh = new Button { Content = Tr("Refresh"), VerticalAlignment = VerticalAlignment.Center };
        _refresh.Click += (_, _) => Refresh();

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { search, full, others, favs } };
        var tools = new DockPanel();
        DockPanel.SetDock(_refresh, Dock.Right);
        tools.Children.Add(_refresh);
        tools.Children.Add(left);
        return tools;
    }

    /// <summary>
    /// Takes the search text and shows the rows it keeps.
    /// </summary>
    void SetSearch(string text)
    {
        _search = text.Trim();
        ShowServers();
    }

    /// <summary>
    /// Takes the filters and shows the rows they keep.
    /// </summary>
    void SetFilters(bool hideFull, bool hideOthers, bool favoritesOnly)
    {
        (_hideFull, _hideOthers, _favoritesOnly) = (hideFull, hideOthers, favoritesOnly);
        ShowServers();
    }

    /// <summary>
    /// Toggles sorting by <paramref name="column"/> and updates the header and rows.
    /// </summary>
    void SortBy(ServerSortColumn column)
    {
        _sort = ServerSort.Toggle(_sort, column);
        if (_headHost is not null) _headHost.Child = HeadGrid();
        ShowServers();
    }

    /// <summary>
    /// Toggles favorite state for <paramref name="entry"/>, persists it and refreshes rows.
    /// </summary>
    void ToggleFavorite(ServerEntry entry)
    {
        entry.ToggleFavorite(_favorites.Contains, Toggle);
        SaveUserState();
        ShowServers();

        void Toggle(string address)
        {
            if (!_favorites.Remove(address)) _favorites.Add(address);
        }
    }

    #endregion

    #region Table

    /// <summary>
    /// Fills the header's count and the table's rows from the servers gathered so far; the timer stops with the run.
    /// </summary>
    void ShowServers()
    {
        if (_scan is null || _rows is null || _summary is null) return;

        // Read completion before the rows. A run finishing during this draw still gets a final tick.
        bool loading = _scan.Loading;
        var servers = _scan.Servers;
        var shown = ServerScan.Arrange(servers, _search, _hideFull, _hideOthers, SameVersion, _favoritesOnly,
            IsFavorite, LastJoinedUtc, _sort);
        string summary = Summary(servers, loading);

        _summary.Text = summary;
        _rows.Children.Clear();
        for (int i = 0; i < shown.Count; i++) _rows.Children.Add(ServerRow(shown[i], alt: i % 2 == 1, last: i == shown.Count - 1));
        if (shown.Count == 0) _rows.Children.Add(EmptyRow(servers.Count == 0 ? summary : Tr("No server matches the search and filters.")));

        if (_refresh is not null) _refresh.IsEnabled = !loading;
        if (!loading) _timer.Stop();
    }

    /// <summary>
    /// Whether the player is at one of the rows' buttons: over or pressing it, waiting for the Join it began, or reading its popup. Drawing the
    /// rows again would take that button away, so the timer waits (a click is a press and a release on the same button).
    /// </summary>
    bool RowInUse() => _rows is not null && _rows.GetVisualDescendants().OfType<Button>()
        .Any(button => button.IsPointerOver || button.IsPressed || !button.IsEnabled || button.Flyout is { IsOpen: true });

    /// <summary>
    /// When <paramref name="server"/> was last joined (UTC), or null if never joined.
    /// </summary>
    DateTime? LastJoinedUtc(ScannedServer server) =>
        server.Entry.LastJoined(address => _recent.TryGetValue(address, out var utc) ? utc : null);

    /// <summary>
    /// The line beside the title: that the list is being read, why it could not be, or how many servers and players it has.
    /// </summary>
    string Summary(IReadOnlyList<ScannedServer> servers, bool loading)
    {
        if (_scan!.Failure is { } failure) return Tr("The server list cannot be read: {1}", failure);
        if (loading && servers.Count == 0) return Tr("Reading the server list...");
        if (servers.Count == 0) return Tr("No public servers right now.");

        return Tr("Servers: {1}, players: {2}", servers.Count, servers.Sum(server => server.Info.Players));
    }

    /// <summary>
    /// Whether <paramref name="server"/> runs the version Play starts (a tag's leading <c>v</c> left out); true when the launcher cannot tell
    /// (no version installed, a development build), so nothing is marked or hidden on a guess.
    /// </summary>
    bool SameVersion(ScannedServer server)
    {
        if (_host?.PlayedVersion() is not { } played) return true;

        return string.Equals(server.Info.Version.TrimStart('v'), played.TrimStart('v'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The clickable column headers with sort indicators.
    /// </summary>
    Grid HeadGrid()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new(12, 7) };
        (string Caption, ServerSortColumn Column, int Index)[] headers =
        [
            (Tr("Name"), ServerSortColumn.Name, 1), (Tr("Players"), ServerSortColumn.Players, 2), (Tr("Mode"), ServerSortColumn.Mode, 3),
            (Tr("Mods"), ServerSortColumn.Mods, 4), (Tr("Version"), ServerSortColumn.Version, 5),
            (Tr("Last joined"), ServerSortColumn.LastJoined, 6), (Tr("Ping"), ServerSortColumn.Ping, 7),
        ];
        foreach (var (caption, col, idx) in headers) grid.Children.Add(HeaderCell(caption, col, idx));

        return grid;
    }

    /// <summary>
    /// One clickable column header that toggles sorting by <paramref name="column"/>.
    /// </summary>
    Border HeaderCell(string caption, ServerSortColumn column, int gridColumn)
    {
        bool active = _sort.Column == column;
        string label = active ? $"{caption} {(_sort.Ascending ? "▲" : "▼")}" : caption;
        var text = new TextBlock
        {
            Classes = { "caps" }, Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (active) text.Foreground = ActiveIconBrush;

        var cell = new Border
        {
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Margin = new(0, 0, 10, 0), Child = text,
        };
        cell.PointerPressed += (_, _) => SortBy(column);
        Grid.SetColumn(cell, gridColumn);
        return cell;
    }

    /// <summary>
    /// A server's row: favorite toggles, name (address tooltip), players, mode, mod count, version, last joined, ping and Join.
    /// </summary>
    Border ServerRow(ScannedServer server, bool alt, bool last)
    {
        bool fav = IsFavorite(server);
        var mods = new ServerMods(server);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new(12, 5) };
        grid.Children.Add(RowIcons(server.Entry, fav));

        var name = NameCell(server);
        grid.Children.Add(name);
        grid.Children.Add(Cell(server.PlayersText, 2, "desc"));
        grid.Children.Add(Cell(Tr(server.ModeCaption), 3, "desc"));
        grid.Children.Add(ModsCell(server, mods));
        grid.Children.Add(VersionCell(server));
        grid.Children.Add(Cell(ServerAge.TimeAgo(LastJoinedUtc(server), DateTime.UtcNow, Tr), 6, "desc"));
        grid.Children.Add(Cell(server.PingText, 7, "desc"));
        grid.Children.Add(JoinButton(server, mods));

        var row = new Border { Classes = { "table-row" }, Child = grid };
        if (fav) row.Background = FavoriteRowBrush;
        row.Classes.Set("alt", alt && !fav);
        row.Classes.Set("last", last);
        return row;
    }

    /// <summary>
    /// Favorite toggle in column 0.
    /// </summary>
    StackPanel RowIcons(ServerEntry entry, bool favorite)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(IconToggle(StarGeometry, favorite, favorite ? Tr("Remove favorite") : Tr("Favorite"), () => ToggleFavorite(entry)));
        Grid.SetColumn(panel, 0);
        return panel;
    }

    /// <summary>
    /// Keep the address tooltip on the name and reserve space for each badge before trimming the text.
    /// </summary>
    static Control NameCell(ScannedServer server)
    {
        var panel = new DockPanel { Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (server.IsOfficial) panel.Children.Add(NameIcon(ShieldGeometry, 18, Tr(ScannedServer.OfficialTooltip), filled: true));
        if (server.Info.PasswordRequired) panel.Children.Add(NameIcon(LockGeometry, 12, Tr("Password required"), filled: false));

        var text = new TextBlock
        {
            Classes = { "name" },
            Text = server.DisplayName,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(text, server.Entry.Address);
        panel.Children.Add(text);
        Grid.SetColumn(panel, 1);

        return panel;
    }

    /// <summary>
    /// An icon before the server name with its own rectangular hover area, including the check cutout.
    /// </summary>
    static Control NameIcon(Geometry data, double size, string tooltip, bool filled)
    {
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = data,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Fill = filled ? ActiveIconBrush : null,
            Stroke = filled ? null : ActiveIconBrush,
            StrokeThickness = filled ? 0 : 1.4,
        };
        var box = new Border
        {
            Child = icon,
            Background = Brushes.Transparent,
            Margin = new(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(box, Dock.Left);
        ToolTip.SetTip(box, tooltip);

        return box;
    }

    /// <summary>
    /// One 16x16 vector icon toggle button with tooltip.
    /// </summary>
    static Border IconToggle(Geometry geometry, bool active, string tooltip, Action onClick)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = geometry,
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Fill = active ? ActiveIconBrush : Brushes.Transparent,
            Stroke = active ? ActiveIconBrush : InactiveIconBrush,
            StrokeThickness = 1.2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var box = new Border
        {
            Width = 22,
            Height = 22,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = path,
        };
        ToolTip.SetTip(box, tooltip);
        box.PointerPressed += (_, _) => onClick();
        return box;
    }

    /// <summary>
    /// Favorites lead every sort and supply the favorites filter.
    /// </summary>
    bool IsFavorite(ScannedServer server) => server.Entry.IsFavorite(_favorites.Contains);

    /// <summary>
    /// Click the count or info glyph to read the server's load order in a dismissible popup.
    /// </summary>
    static Button ModsCell(ScannedServer server, ServerMods mods)
    {
        var text = new TextBlock { Text = "\u2026", MaxWidth = 340, TextWrapping = TextWrapping.Wrap };
        var button = new Button
        {
            Content = server.Info.ModCount.ToString(CultureInfo.InvariantCulture) + "  \u24D8",
            Padding = new(4, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = new Flyout { Content = new ScrollViewer { Content = text, MaxHeight = 260 } },
        };
        Grid.SetColumn(button, 4);

        button.Click += async (_, _) =>
        {
            var names = await mods.ReadAsync();
            text.Text = names switch
            {
                null => Tr("Unavailable"),
                [] => Tr("Mods") + " (0)",
                _ => string.Join("\n", names),
            };
        };

        return button;
    }

    /// <summary>
    /// The version of <paramref name="server"/>; in the warning colour, with what to do as its tooltip, when Play starts another.
    /// </summary>
    TextBlock VersionCell(ScannedServer server)
    {
        bool same = SameVersion(server);
        var cell = Cell(server.Info.Version, 5, same ? "desc" : "warn");
        if (!same) ToolTip.SetTip(cell, Tr("This server runs another version than yours. Pick its version on the Versions page to join."));

        return cell;
    }

    /// <summary>
    /// Join: remembers the join time and starts the game on <paramref name="server"/>.
    /// </summary>
    Button JoinButton(ScannedServer server, ServerMods mods)
    {
        var join = new Button
        {
            Content = Tr("Join"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new(14, 3),
        };
        Grid.SetColumn(join, 8);
        join.Click += async (_, _) =>
        {
            if (_host is not { } host || JoinTarget.ForAddress(server.Entry.JoinHost, server.Entry.Port) is not { } target) return;

            join.IsEnabled = false;
            var names = await mods.ReadAsync();
            join.IsEnabled = true;

            RememberGateway(server.Entry);
            await host.Join(target, names);
        };
        return join;
    }

    /// <summary>
    /// The one row of a table without servers: why.
    /// </summary>
    static Border EmptyRow(string text)
    {
        var line = new TextBlock { Classes = { "empty" }, Text = text, Margin = new(12, 18), HorizontalAlignment = HorizontalAlignment.Center };
        return new Border { Classes = { "table-row", "last" }, Child = line };
    }

    /// <summary>
    /// A cell's text in column <paramref name="column"/>, cut with dots where it has no room.
    /// </summary>
    static TextBlock Cell(string text, int column, string style)
    {
        var cell = new TextBlock
        {
            Classes = { style }, Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new(0, 0, 10, 0),
        };
        Grid.SetColumn(cell, column);
        return cell;
    }

    #endregion
}
