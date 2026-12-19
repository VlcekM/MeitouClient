using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Meitou.Join;
using Meitou.Online;

namespace Meitou.Launcher;

/// <summary>
/// What the Servers page takes from the window: the shared HTTP client, the version Play starts (null: none installed) and the start of the
/// game on a server.
/// </summary>
sealed record ServersHost(HttpClient Http, Func<string?> PlayedVersion, Func<JoinTarget, Task> Join);

/// <summary>
/// The Servers page (docs/launcher.md "Servers"): the public server list (docs/replication.md "Server list") with each server's players, mode,
/// mods, version and ping, a search box, two filters and Refresh; Join starts the game on the server. The list is gathered by the same worker
/// as the game's browser (<see cref="ServerScan"/>). Built in code and in the launcher's language whenever it is built, so the window's
/// translation walk leaves it alone (<see cref="LauncherText"/>).
/// </summary>
public sealed class ServersPage : UserControl
{
    #region Page

    /// <summary>
    /// The table's columns: the name, the players, the mode, the mods, the version, the ping and Join.
    /// </summary>
    const string Columns = "*,80,90,70,150,60,110";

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
    /// Whether full servers, and servers of another version than the one Play starts, are left out.
    /// </summary>
    bool _hideFull, _hideOthers;

    /// <summary>
    /// The header's count of servers and players, and the table's rows: filled by <see cref="ShowServers"/>.
    /// </summary>
    TextBlock? _summary;

    /// <summary>
    /// The table's rows.
    /// </summary>
    StackPanel? _rows;

    /// <summary>
    /// The Refresh button, off while a run is under way.
    /// </summary>
    Button? _refresh;

    /// <summary>
    /// Connects the page to the window; called once.
    /// </summary>
    internal void Attach(ServersHost host)
    {
        _host = host;
        _scan = new ServerScan(host.Http);
        _timer.Tick += (_, _) => ShowServers();
    }

    /// <summary>
    /// The page became visible: built in the launcher's language, the list read the first time.
    /// </summary>
    public void Shown()
    {
        if (_scan is null) return;

        Rebuild();
        if (!_scan.Started) Refresh();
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
    /// The page's whole content: the header, the search box with the filters and Refresh, and the table.
    /// </summary>
    void Rebuild()
    {
        _summary = new TextBlock { Classes = { "aside" }, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel();
        DockPanel.SetDock(_summary, Dock.Right);
        header.Children.Add(_summary);
        header.Children.Add(new TextBlock { Text = Tr("Servers") });
        var headerBar = new Border { Classes = { "header" }, Margin = new(0, 0, 0, 10), Child = header };

        _rows = new StackPanel();
        var table = new StackPanel { Children = { HeadRow(), _rows } };
        var body = new StackPanel { Margin = new(0, 0, 12, 6), Spacing = 10 };
        body.Children.Add(Tools());
        body.Children.Add(new Border { Classes = { "table" }, Child = table });

        DockPanel.SetDock(headerBar, Dock.Top);
        var page = new DockPanel();
        page.Children.Add(headerBar);
        page.Children.Add(new ScrollViewer { Classes = { "page" }, Content = body });
        Content = page;
        ShowServers();
    }

    /// <summary>
    /// The row over the table: the search box, the two filters and Refresh.
    /// </summary>
    DockPanel Tools()
    {
        var search = new TextBox { Text = _search, PlaceholderText = Tr("Search"), Width = 260, MaxLength = 64 };
        search.TextChanged += (_, _) => SetSearch(search.Text ?? "");

        var full = new CheckBox { Content = Tr("Hide full"), IsChecked = _hideFull, VerticalAlignment = VerticalAlignment.Center };
        full.IsCheckedChanged += (_, _) => SetFilters(full.IsChecked == true, _hideOthers);

        var others = new CheckBox { Content = Tr("Hide other versions"), IsChecked = _hideOthers, VerticalAlignment = VerticalAlignment.Center };
        others.IsCheckedChanged += (_, _) => SetFilters(_hideFull, others.IsChecked == true);

        _refresh = new Button { Content = Tr("Refresh"), VerticalAlignment = VerticalAlignment.Center };
        _refresh.Click += (_, _) => Refresh();

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { search, full, others } };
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
    /// Takes the two filters and shows the rows they keep.
    /// </summary>
    void SetFilters(bool hideFull, bool hideOthers)
    {
        (_hideFull, _hideOthers) = (hideFull, hideOthers);
        ShowServers();
    }

    #endregion

    #region Table

    /// <summary>
    /// Fills the header's count and the table's rows from the servers gathered so far; the timer stops with the run.
    /// </summary>
    void ShowServers()
    {
        if (_scan is null || _rows is null || _summary is null) return;

        var servers = _scan.Servers;
        var shown = ServerScan.Arrange(servers, _search, _hideFull, _hideOthers, SameVersion);
        _summary.Text = Summary(servers);
        _rows.Children.Clear();
        for (int i = 0; i < shown.Count; i++) _rows.Children.Add(ServerRow(shown[i], alt: i % 2 == 1, last: i == shown.Count - 1));
        if (shown.Count == 0) _rows.Children.Add(EmptyRow(servers.Count == 0 ? Summary(servers) : Tr("No server matches the search and filters.")));

        if (_refresh is not null) _refresh.IsEnabled = !_scan.Loading;
        if (!_scan.Loading) _timer.Stop();
    }

    /// <summary>
    /// The line beside the title: that the list is being read, why it could not be, or how many servers and players it has.
    /// </summary>
    string Summary(IReadOnlyList<ScannedServer> servers)
    {
        if (_scan!.Failure is { } failure) return Tr("The server list cannot be read: {1}", failure);
        if (_scan.Loading && servers.Count == 0) return Tr("Reading the server list...");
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
    /// The captions over the columns.
    /// </summary>
    static Border HeadRow()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new(12, 7) };
        string[] captions = [Tr("Name"), Tr("Players"), Tr("Mode"), Tr("Mods"), Tr("Version"), Tr("Ping")];
        for (int i = 0; i < captions.Length; i++) grid.Children.Add(Cell(captions[i], i, "caps"));

        return new Border { Classes = { "table-head" }, Child = grid };
    }

    /// <summary>
    /// A server's row: its name (its address as the tooltip), players, mode, mod count, version (marked when it is not the one Play starts)
    /// and ping, and Join.
    /// </summary>
    Border ServerRow(ScannedServer server, bool alt, bool last)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new(12, 5) };
        var name = Cell(server.Info.Name, 0, "name");
        ToolTip.SetTip(name, server.Entry.Address);
        grid.Children.Add(name);
        grid.Children.Add(Cell(server.PlayersText, 1, "desc"));
        grid.Children.Add(Cell(Tr(server.ModeCaption), 2, "desc"));
        grid.Children.Add(Cell(server.Info.ModCount.ToString(System.Globalization.CultureInfo.InvariantCulture), 3, "desc"));
        grid.Children.Add(VersionCell(server));
        grid.Children.Add(Cell(server.PingText, 5, "desc"));
        grid.Children.Add(JoinButton(server));

        var row = new Border { Classes = { "table-row" }, Child = grid };
        row.Classes.Set("alt", alt);
        row.Classes.Set("last", last);
        return row;
    }

    /// <summary>
    /// The version of <paramref name="server"/>; in the warning colour, with what to do as its tooltip, when Play starts another.
    /// </summary>
    TextBlock VersionCell(ScannedServer server)
    {
        bool same = SameVersion(server);
        var cell = Cell(server.Info.Version, 4, same ? "desc" : "warn");
        if (!same) ToolTip.SetTip(cell, Tr("This server runs another version than yours. Pick its version on the Versions page to join."));

        return cell;
    }

    /// <summary>
    /// Join: starts the game on <paramref name="server"/>.
    /// </summary>
    Button JoinButton(ScannedServer server)
    {
        var join = new Button
        {
            Content = Tr("Join"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new(14, 3),
        };
        Grid.SetColumn(join, 6);
        join.Click += async (_, _) =>
        {
            if (_host is { } host && JoinTarget.ForAddress(server.Entry.Host, server.Entry.Port) is { } target) await host.Join(target);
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
