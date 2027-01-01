using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Meitou.Content;
using Meitou.Join;
using Meitou.Localisation;
using Meitou.Settings;
using Meitou.Steam;

namespace Meitou.Launcher;

/// <summary>
/// The launcher's window: the Home (news), Mods, Versions, Graphics, Benchmark and Settings pages, the footer with Play, and the custom title bar.
/// </summary>
public sealed partial class MainWindow : Window
{
    #region Window

    /// <summary>
    /// Win32 window styles: caption, system menu, minimise and maximise boxes (<see cref="ConfigureWindowStyle"/>).
    /// </summary>
    const uint WsCaption = 0x00C00000, WsSysmenu = 0x00080000, WsMinimizebox = 0x00020000, WsMaximizebox = 0x00010000;

    /// <summary>
    /// The launcher's settings, saved as they change.
    /// </summary>
    readonly LauncherConfig _config;

    /// <summary>
    /// The one HTTP client for GitHub: releases, news and downloads.
    /// </summary>
    static readonly HttpClient Http = Releases.CreateClient();

    /// <summary>
    /// The repository's release list.
    /// </summary>
    readonly Releases _releases = new(Http);

    /// <summary>
    /// Downloads and unpacks game releases.
    /// </summary>
    readonly ReleaseInstaller _installer = new(Http);

    /// <summary>
    /// The Home page's posts.
    /// </summary>
    readonly NewsFeed _news = new(Http);

    /// <summary>
    /// The pictures and videos of posts and release notes.
    /// </summary>
    readonly NewsMediaCache _newsMedia = new(Http);

    /// <summary>
    /// The launcher's own updates.
    /// </summary>
    readonly LauncherUpdater _updater;

    /// <summary>
    /// The mod list's rows, in load order.
    /// </summary>
    readonly ObservableCollection<ModRow> _mods = [];

    /// <summary>
    /// Reorders the mod list by dragging a row's handle or Alt+arrows, moving all selected rows together.
    /// </summary>
    readonly ModListDrag _modDrag;

    /// <summary>
    /// The frameless window's resize grips.
    /// </summary>
    readonly WindowResizeGrips _grips;

    /// <summary>
    /// Every release GitHub listed, newest first.
    /// </summary>
    List<Release> _allReleases = [];

    /// <summary>
    /// The installed game versions, newest first.
    /// </summary>
    List<string> _installedVersions = [];

    /// <summary>
    /// The menu of Play's arrow: Latest, then each installed version.
    /// </summary>
    readonly MenuFlyout _versionMenu = new() { Placement = PlacementMode.TopEdgeAlignedRight };

    /// <summary>
    /// The Kenshi folder in use, null when none is set.
    /// </summary>
    GameInstall? _install;

    /// <summary>
    /// The running download's cancellation, null when none runs.
    /// </summary>
    CancellationTokenSource? _download;

    /// <summary>
    /// Whether the older installed versions are being removed.
    /// </summary>
    bool _removingOlderVersions;

    /// <summary>
    /// Each translated control's English text, so a language switch translates from the original.
    /// </summary>
    readonly Dictionary<Control, string> _originalUiText = [];

    /// <summary>
    /// Whether the constructor has set the language up; a language switch before then is ignored.
    /// </summary>
    bool _languageReady;

    /// <summary>
    /// Whether the mod list has loaded; until then it is not saved.
    /// </summary>
    bool _modsReady;

    /// <summary>
    /// The launcher release the update button offers, for a language switch.
    /// </summary>
    string? _launcherUpdateVersion;

    /// <summary>
    /// <paramref name="text"/> in the launcher's language, its <c>{1}</c>, <c>{2}</c>... filled from <paramref name="args"/>.
    /// </summary>
    static string Tr(string text, params object?[] args) => LauncherText.Translate(text, args);

    /// <summary>
    /// The launcher's own version, three parts.
    /// </summary>
    static string LauncherVersion => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// The window with the saved settings and the Kenshi folder found on this machine.
    /// </summary>
    public MainWindow() : this(LauncherConfig.Load(), GameInstall.Locate()) { }

    /// <summary>
    /// The window with <paramref name="config"/> and the Kenshi folder <paramref name="found"/> (null: none).
    /// </summary>
    public MainWindow(LauncherConfig config, GameInstall? found)
    {
        this._config = config;
        _updater = new LauncherUpdater(_releases, config.IncludePrereleases);
        InitializeComponent();
        _modDrag = new ModListDrag(ModListBox, _mods, ModListDropOverlay, RunModBatch);
        _ = SmoothWheelScroll.Attach(this);
        RestoreWindowSize(config);
        _grips = new WindowResizeGrips(this);
        LauncherText.Use(StartLanguage(found), found);
        PopulateLanguageOptions(found);
        LauncherText.TranslateTree(this, _originalUiText);
        _languageReady = true;
        ConfigureWindowStyle();
        PlayVersionButton.Flyout = _versionMenu;
        TrackPointer();
        WireModList();
        WireKanban();
        ApplyModsViewMode();
        ModDetailsToggle.IsChecked = config.ModDetailsShown;
        ShowModDetails();
        AnimateModDetails();
        ShowModsSummary();
        ShowReleaseTabs();
        ConfigureOptions(config);
        ShowBuiltTexts();
        InstallPathBox.Text = LauncherConfig.InstallDirectory;
        LauncherVersionText.Text = $"v{LauncherVersion} · {Releases.OwnChannel}";
        RefreshPresets();
        RefreshInstalled();
        AttachBenchmark();
        AttachServers();
        UseKenshi(found);
        if (!config.FoldersConfirmed) ShowSetup();
        WireWindowEvents();
    }

    /// <summary>
    /// Windows animates minimise, maximise and restore only for windows with a caption style. Avalonia sizes the client area of an
    /// undecorated window to the whole window whatever its styles, so the caption bits add the animations and no frame.
    /// </summary>
    void ConfigureWindowStyle()
    {
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWindowStylesCallback(this,
                (style, exStyle) => (style | WsCaption | WsSysmenu | WsMinimizebox | WsMaximizebox, exStyle));
        }
    }

    /// <summary>
    /// The mod list: its items, and the drag and reorder pointer handlers.
    /// </summary>
    void WireModList()
    {
        ModListBox.ItemsSource = _mods;
        _mods.CollectionChanged += (_, _) => { if (_modsReady && !_checksSuspended) ModListChanged(); };   // a drag or Alt+arrow move changes what loads first
        ModListBox.AddHandler(PointerPressedEvent, ModListBox_PointerPressed, RoutingStrategies.Tunnel);
        ModListBox.AddHandler(PointerMovedEvent, _modDrag.Moved, RoutingStrategies.Bubble, handledEventsToo: true);
        ModListBox.AddHandler(PointerReleasedEvent, _modDrag.Released, RoutingStrategies.Bubble, handledEventsToo: true);
        var captureRoutes = RoutingStrategies.Direct | RoutingStrategies.Bubble;
        ModListBox.AddHandler(PointerCaptureLostEvent, (_, _) => _modDrag.End(), captureRoutes, handledEventsToo: true);
        ModListBox.AddHandler(ContextRequestedEvent, ModListBox_ContextRequested);
    }

    /// <summary>
    /// Starts a pending row-body drag in Load order mode.
    /// </summary>
    void ModListBox_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ShowsLoadOrder) _modDrag.PressRow(sender, e);
    }

    /// <summary>
    /// The launch options and the settings boxes, each shown only where its platform has it.
    /// </summary>
    void ConfigureOptions(LauncherConfig config)
    {
        ArgumentsBox.Text = config.LaunchArguments;
        SteamRow.IsVisible = SteamAppIdFiles.SteamPlatform;
        SteamBox.IsChecked = config.LaunchAsSteamKenshi;
        AppMenuRow.IsVisible = AppMenuEntry.IsAvailable;
        ShowAppMenu();
        JoinLinksRow.IsVisible = JoinLinkHandler.IsAvailable;
        ShowJoinLinks();
        MetalBudgetRow.IsVisible = MacSupport.AppleSilicon;
        MetalBudgetHighItem.IsVisible = MacSupport.CanUseHighBudget;
        if (OperatingSystem.IsMacOS() && !MacSupport.CanUseHighBudget && config.MetalMemoryBudget == 8120) config.MetalMemoryBudget = 5120;
        MetalBudgetBox.SelectedIndex = config.MetalMemoryBudget switch { 8120 => 3, 6144 => 2, 5120 => 1, _ => 0 };
        MetalBudgetBox.SelectionChanged += MetalBudget_Changed;
        NightlyBox.IsChecked = config.IncludePrereleases;
        AutoUpdateBox.IsChecked = config.AutoUpdateLauncher;
        AutoUpdateBox.IsEnabled = _updater.IsInstalled;

        HideDisabledMods.IsChecked = config.HideDisabledMods;
        LeaveNewModsDisabled.IsChecked = config.LeaveNewModsDisabled;
        UpdateModFiltersBadge();
        SetLauncherScale(config.LauncherScale);
        AddHandler(KeyDownEvent, ResetScale, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// The window's own events: saving on close, a refresh of Continue when the window is activated, and the first news and releases once it opens.
    /// </summary>
    void WireWindowEvents()
    {
        Closing += (_, e) =>
        {
            if (_removingOlderVersions)
            {
                e.Cancel = true;
                return;
            }

            SaveWindowSize();
            _workshopSync.Stop();
            BenchmarkPage.Stop();
            ServersPage.Stop();
            if (_graphicsSave?.IsEnabled == true) SaveGame();
        };

        // A save made in the game since: Continue names it.
        Activated += (_, _) => _ = RefreshContinueAsync();
        _serverRefresh.Tick += RefreshServerCount;
        _serverRefresh.Start();
        Closed += (_, _) => _serverRefresh.Stop();
        Opened += async (_, _) =>
        {
            // Apply after Avalonia has attached control templates; the constructor pass runs before some text presenters exist.
            LauncherText.TranslateTree(this, _originalUiText);
            if (_config.FoldersConfirmed) await OfferDataMoveAsync();
            if (_config.FoldersConfirmed && ReadJoinLink() is { } join) await StartGame(continueSave: false, join);
            await OfferIntelRemovalAsync();   // before the releases, whose check may restart the launcher into its update
            await Task.WhenAll(LoadNewsAsync(), RefreshReleasesAsync(updateLauncher: true));
        };
    }

    /// <summary>
    /// Shows <paramref name="text"/> (translated) in the status line.
    /// </summary>
    void Status(string text) => SetText(StatusText, text);

    /// <summary>
    /// The labels whose text holds a value (the data folder, the version, the launcher update) and so cannot be looked up whole:
    /// they are built again for a language switch, which only walks the layout's own texts otherwise.
    /// </summary>
    void ShowBuiltTexts()
    {
        DataFolderText.Text = Tr("Meitou's settings, saves and caches: {1}", LauncherConfig.DataDirectory);
        ShowLauncherAbout();
        if (_launcherUpdateVersion is { } version)
        {
            LauncherUpdateButton.Content = Tr(_updater.IsInstalled ? "Update to {1}" : "Get launcher {1}", version);
            TitleLauncherUpdateText.Text = Tr(_updater.IsInstalled ? "Update launcher to {1}" : "Get launcher {1}", version);
        }
        UpdateMetalBudgetHint();
    }

    /// <summary>
    /// The Settings row's version line for the running launcher.
    /// </summary>
    void ShowLauncherAbout() =>
        LauncherAbout.Text = Tr(_updater.IsInstalled
            ? "Version {1} for {2}. Updates itself from GitHub."
            : "Version {1} for {2}. Not installed by its Setup, so updates open the release page.", LauncherVersion, Releases.OwnChannel);

    /// <summary>
    /// Sets a text block to <paramref name="text"/> translated, as an inline (a language pass then leaves it alone).
    /// </summary>
    void SetText(TextBlock block, string text) => block.Inlines = [new Run(Tr(text))];

    #endregion

    #region Title bar and frame

    /// <summary>
    /// A press on the title bar: a double click maximizes or restores, else the window is dragged.
    /// </summary>
    void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) ToggleMaximize();
        else BeginMoveDrag(e);
    }

    /// <summary>
    /// The title bar's minimize button.
    /// </summary>
    void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>
    /// The title bar's maximize button.
    /// </summary>
    void Maximize_Click(object? sender, RoutedEventArgs e) => ToggleMaximize();

    /// <summary>
    /// The title bar's close button.
    /// </summary>
    void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Maximizes the window, or restores it when maximized.
    /// </summary>
    void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// A resize grip pressed (<see cref="WindowResizeGrips"/>).
    /// </summary>
    void Grip_PointerPressed(object? sender, PointerPressedEventArgs e) => _grips.Pressed(sender, e);

    /// <summary>
    /// A resize grip dragged.
    /// </summary>
    void Grip_PointerMoved(object? sender, PointerEventArgs e) => _grips.Moved(sender, e);

    /// <summary>
    /// A resize grip let go.
    /// </summary>
    void Grip_PointerReleased(object? sender, PointerReleasedEventArgs e) => _grips.Released(sender, e);

    /// <summary>
    /// A resize grip lost the pointer.
    /// </summary>
    void Grip_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _grips.CaptureLost(sender, e);

    /// <summary>
    /// Maximised, the plate fills the screen: no shadow margin, square corners, no grips.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && WindowState == WindowState.Normal) _normalSize = ClientSize;
        if (change.Property != WindowStateProperty || Plate is null) return;
        bool max = WindowState == WindowState.Maximized;
        Plate.Margin = new Thickness(max ? 0 : 8);
        Plate.CornerRadius = new CornerRadius(max ? 0 : 8);
        PlateTintBorder.CornerRadius = new CornerRadius(max ? 0 : 7);
        SetupHost.Margin = max ? new Thickness(0, 46, 0, 0) : new Thickness(8, 54, 8, 8);
        SetupHost.CornerRadius = new CornerRadius(0, 0, max ? 0 : 8, max ? 0 : 8);
        Grips.IsVisible = !max;
        MaximizeIcon.Data = Avalonia.Media.Geometry.Parse(max ? "M2,0 H10 V8 M0,2 H8 V10 H0 Z" : "M0,0 H10 V10 H0 Z");
    }

    /// <summary>
    /// The window's size the last time it was neither maximised nor full screen, saved on close; null until known.
    /// </summary>
    Size? _normalSize;

    /// <summary>
    /// The size and state <c>launcher.json</c> kept from the last close: the size within the primary screen's working area, then
    /// maximised or full screen again.
    /// </summary>
    void RestoreWindowSize(LauncherConfig config)
    {
        if (config.WindowWidth is { } width && config.WindowHeight is { } height)
        {
            var screen = Screens.Primary;
            var area = screen is null ? new Size(width, height) : screen.WorkingArea.Size.ToSize(screen.Scaling);
            Width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, area.Width));
            Height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, area.Height));
        }

        if (config.WindowState is WindowState.Maximized or WindowState.FullScreen) WindowState = config.WindowState;
    }

    /// <summary>
    /// Keeps the window's normal size and whether it is maximised or full screen in <c>launcher.json</c>.
    /// </summary>
    void SaveWindowSize()
    {
        var size = _normalSize ?? ClientSize;
        _config.WindowWidth = size.Width;
        _config.WindowHeight = size.Height;
        _config.WindowState = WindowState is WindowState.Maximized or WindowState.FullScreen ? WindowState : WindowState.Normal;
        _config.Save();
    }

    #endregion

    #region Language: one choice for the game (Kenshi's settings.cfg) and the launcher

    /// <summary>
    /// Set while the language box is refilled, so its selection changes are not taken as a choice.
    /// </summary>
    bool _populatingLanguages;

    /// <summary>
    /// The language to start in: the Kenshi folder's settings.cfg choice, else the launcher's last one.
    /// </summary>
    string StartLanguage(GameInstall? found) =>
        (found is null ? null : KenshiSettingsFile.Get(found, "language")) is { Length: > 0 } game ? game : _config.Language;

    /// <summary>
    /// A language picked: saved, applied to the launcher and written to Kenshi's settings.cfg (said in the status).
    /// </summary>
    void Language_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_languageReady || _populatingLanguages) return;
        if (LanguageBox.SelectedItem is not ComboBoxItem item || item.Tag is not string code || code == LauncherText.Code)
            return;
        _config.Language = code;
        _config.Save();
        LauncherText.Use(code, _install);
        if (_install is not null)
        {
            try
            {
                KenshiSettingsFile.Set(_install, ("language", code));
                Status(Tr("Game language set to {1}. It applies when the game starts.", code));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Status(Tr("Could not update Kenshi's language setting: {1}", error.Message));
            }
        }
        LauncherText.TranslateTree(this, _originalUiText);
        ShowBuiltTexts();
        foreach (var row in _mods) row.LanguageChanged();
        if (_modsReady) ShowDependencyProblems();
        if (_modsReady) ShowPortPairs();
        ShowModDetails();
        ShowModsSummary();
        UpdateModFiltersBadge();
        RebuildKanban();
        ShowReleases();
        BenchmarkPage.LanguageChanged();
        ServersPage.LanguageChanged();
        _ = RefreshContinueAsync();

        // Refilling the box inside its own SelectionChanged throws (Avalonia's selection is still committing), so it waits for the next turn.
        Dispatcher.UIThread.Post(() => PopulateLanguageOptions(_install));
    }

    /// <summary>
    /// Opening the list reads the catalogs again, so a meitou.po added or edited meanwhile shows up.
    /// </summary>
    void Language_DropDownOpened(object? sender, EventArgs e)
    {
        LauncherText.Use(LauncherText.Code, _install);
        PopulateLanguageOptions(_install);
        LauncherText.TranslateTree(this, _originalUiText);
        ShowBuiltTexts();
    }

    /// <summary>
    /// English, Kenshi's own languages, the locale folders of the install and the languages Meitou has texts for; the current one selected.
    /// </summary>
    void PopulateLanguageOptions(GameInstall? gameInstall)
    {
        var codes = new List<string> { GameLanguage.DefaultCode };
        foreach (string code in GameLanguage.SteamLanguages.Select(l => l.Code)
            .Concat(MeitouTranslations.EmbeddedCodes).Concat(InstalledLocaleCodes(gameInstall)))
            if (!codes.Any(known => SameLanguage(known, code))) codes.Add(code);
        _populatingLanguages = true;
        LanguageBox.Items.Clear();
        foreach (string code in codes)
        {
            bool translated = code == GameLanguage.DefaultCode || MeitouTranslations.Has(code, LauncherText.LocaleFolder(gameInstall, code));
            string name = translated ? GameLanguageName(code) : $"{GameLanguageName(code)} ({Tr("Meitou's texts not yet translated")})";
            LanguageBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        }
        LanguageBox.SelectedItem = LanguageBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is string code && SameLanguage(code, LauncherText.Code))
            ?? LanguageBox.Items.OfType<ComboBoxItem>().First();
        _populatingLanguages = false;
    }

    /// <summary>
    /// Whether two locale codes are the same language ('_' and '-' alike, any case).
    /// </summary>
    static bool SameLanguage(string left, string right) => left.Replace('_', '-').Equals(right.Replace('_', '-'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The locale folders of the Kenshi install (those not starting with '_'); none without an install or when the folder cannot be read.
    /// </summary>
    static IEnumerable<string> InstalledLocaleCodes(GameInstall? gameInstall)
    {
        if (gameInstall is null) return [];
        try
        {
            string root = Path.Combine(gameInstall.Root, "locale");
            return Directory.Exists(root)
                ? Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().Where(code => !code.StartsWith('_')).ToArray()
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The English name of a game locale code; the code itself for one not listed.
    /// </summary>
    static string GameLanguageName(string code) => code.Replace('_', '-').ToLowerInvariant() switch
    {
        "en-gb" => "English",
        "de-de" => "German",
        "fr-fr" => "French",
        "ru-ru" => "Russian",
        "it-it" => "Italian",
        "pt-br" => "Portuguese (Brazil)",
        "es-es" => "Spanish",
        "zh-cn" => "Chinese",
        "ja-jp" => "Japanese",
        "ko-kr" => "Korean",
        "uk-ua" => "Ukrainian",
        _ => code,
    };

    #endregion

    #region Pages

    /// <summary>
    /// A page button: shows its page and checks it, unchecking the others.
    /// </summary>
    void Nav_Click(object? sender, RoutedEventArgs e)
    {
        var pages = new (ToggleButton, Control)[]
        {
            (NavHome, HomePage), (NavMods, ModsPage), (NavVersions, VersionsPage), (NavGraphics, GraphicsPage), (NavBenchmark, BenchmarkPage),
            (NavServers, ServersPage), (NavSettings, SettingsPage),
        };
        foreach (var (nav, page) in pages)
        {
            nav.IsChecked = nav == sender;
            page.IsVisible = nav == sender;
        }
        if (sender == NavGraphics) ShowGraphics();
        if (sender == NavBenchmark) BenchmarkPage.Shown();
        if (sender == NavServers) ServersPage.Shown();
        Control? selectedPage = sender == NavHome ? HomePage
            : sender == NavMods ? ModsPage
            : sender == NavVersions ? VersionsPage
            : sender == NavGraphics ? GraphicsPage
            : sender == NavSettings ? SettingsPage : null;
        if (selectedPage is not null)
        {
            EventHandler? applyAfterLayout = null;
            applyAfterLayout = (_, _) =>
            {
                selectedPage.LayoutUpdated -= applyAfterLayout;
                LauncherText.TranslateTree(selectedPage, _originalUiText);
            };
            selectedPage.LayoutUpdated += applyAfterLayout;
        }
    }

    /// <summary>
    /// Gives the Servers page the version Play starts and the game's start on a server.
    /// </summary>
    void AttachServers() => ServersPage.Attach(new ServersHost(() => PlayVersion, (join, mods) => StartGame(false, join, mods)));

    /// <summary>
    /// Gives the Benchmark page the window's HTTP client, installer, settings, release list, Kenshi folder, the game Play starts (for its tier
    /// recommendation) and whether that game runs.
    /// </summary>
    void AttachBenchmark()
    {
        BenchmarkPage.Attach(new Benchmarks.BenchmarkHost(Http, _installer, _config, () => _allReleases, () => _install, BenchmarkDetectGame,
            () => _running is { HasExited: false },
            (title, body, choices) => ChooseAsync(title, body, choices, cancel: null)));
    }

    /// <summary>
    /// The game Play starts and its preset detection flag, null when that version cannot detect.
    /// </summary>
    (string Exe, string Flag)? BenchmarkDetectGame()
    {
        if (PlaySchema().Schema?.Presets?.Detect is not { Length: > 0 } flag || PlayVersion is not { } version) return null;
        return Releases.FindGame(Releases.VersionDirectory(version)) is { } exe ? (exe, flag) : null;
    }

    #endregion

    #region Home: news

    /// <summary>
    /// Fetches the news and shows a card per post (or why there is none) with the count.
    /// </summary>
    async Task LoadNewsAsync()
    {
        NewsCount.Text = Tr("Loading");
        var (posts, problem) = await _news.FetchAsync();
        NewsPanel.Children.Clear();
        foreach (var post in posts) NewsPanel.Children.Add(PostCard(post));
        if (posts.Count == 0)
            NewsPanel.Children.Add(new TextBlock { Classes = { "desc" }, Text = problem ?? "No news yet." });
        NewsCount.Text = NewsFeed.LocalFolder is not null ? $"Debug: local news/, {posts.Count} posts"
            : posts.Count == 0 ? ""
            : problem is not null ? Tr("Offline: saved posts")
            : posts.Count == 1 ? Tr("1 post")
            : Tr("{1} posts", posts.Count);
    }

    /// <summary>
    /// A news post's card: its cover (playing the post's video when it has one), the title with the date and author, and the Markdown body.
    /// </summary>
    Control PostCard(NewsPost post)
    {
        var card = new StackPanel { Spacing = 10 };
        if (post.Image is { } cover)
        {
            (string Url, Action<string> Open)? play = post.Video is { } video ? (NewsFeed.Resolve(post, video), OpenLink) : null;
            card.Children.Add(MarkdownView.Image(NewsFeed.Resolve(post, cover), _newsMedia, play));
        }
        // The title in bleached paper ink, with "19 October 2026 | author" seated in a subtle dark-iron chip on its right.
        var heading = new DockPanel();
        string? date = post.Date?.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var byline = string.Join(" | ", new[] { date, post.Author }.Where(s => !string.IsNullOrEmpty(s)));
        if (byline.Length > 0)
        {
            var aside = new Border
            {
                Classes = { "chip" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
                Child = new TextBlock { Classes = { "desc" }, Text = byline },
            };
            DockPanel.SetDock(aside, Dock.Right);
            heading.Children.Add(aside);
        }
        heading.Children.Add(new TextBlock
        {
            Text = post.Title, FontSize = 21, Foreground = MarkdownView.Brush("PaperLight"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        });
        card.Children.Add(heading);
        card.Children.Add(new Border { Classes = { "rule-soft" } });
        card.Children.Add(MarkdownView.Render(post, _newsMedia, OpenLink));
        return new Border { Classes = { "post" }, Child = card };
    }

    /// <summary>
    /// Links in posts open in the browser; only web addresses.
    /// </summary>
    async void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            await this.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// Opens the Ko-fi page.
    /// </summary>
    void Kofi_Click(object? sender, RoutedEventArgs e) => OpenLink("https://ko-fi.com/martinvlcek");

    #endregion

    #region Kenshi folder

    /// <summary>
    /// Uses <paramref name="found"/> as the Kenshi install: the path box, Continue, the status and badge, the saved path, the language (from its
    /// settings.cfg) and the mod list.
    /// </summary>
    void UseKenshi(GameInstall? found)
    {
        _install = found;
        MeitouSkin.Apply(found);
        KenshiPathBox.Text = found?.Root ?? _config.KenshiPath ?? "";
        _ = RefreshContinueAsync();
        KenshiStatus.Text = found is null ? "Not found: browse to the folder with data/gamedata.base."
            : found.WorkshopDirectory is null ? "The folder with data/gamedata.base."
            : "The folder with data/gamedata.base; Steam workshop mods found.";
        KenshiBadge.Text = found is null ? "Kenshi not found: set its folder in Settings" : found.Root;
        if (found is not null && _config.KenshiPath != found.Root)
        {
            _config.KenshiPath = found.Root;
            _config.Save();
        }
        if (_languageReady)
        {
            LauncherText.Use(StartLanguage(found), found);
            PopulateLanguageOptions(found);
            LauncherText.TranslateTree(this, _originalUiText);
            ShowBuiltTexts();
        }
        LoadMods();
    }

    /// <summary>
    /// Detect: searches for the Kenshi install again.
    /// </summary>
    void DetectKenshi_Click(object? sender, RoutedEventArgs e) => UseKenshi(GameInstall.Locate());

    /// <summary>
    /// Browse for the Kenshi folder.
    /// </summary>
    async void BrowseKenshi_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Kenshi folder" });
        if (folders is [var folder] && folder.TryGetLocalPath() is { } path)
            SetKenshiPath(path);
    }

    /// <summary>
    /// The typed Kenshi path, when it changed, is used.
    /// </summary>
    void KenshiPath_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (KenshiPathBox.Text is { } path && path != _install?.Root)
            SetKenshiPath(path.Trim().Trim('"'));
    }

    /// <summary>
    /// Uses <paramref name="path"/> when it is a Kenshi folder, else says it is not one.
    /// </summary>
    void SetKenshiPath(string path)
    {
        if (GameInstall.IsValid(path)) UseKenshi(GameInstall.Open(path));
        else KenshiStatus.Text = Tr("'{1}' is not a Kenshi folder (data/gamedata.base not found).", path);
    }

    #endregion

    #region Settings

    /// <summary>
    /// Adds the launcher to the app menu, or removes it when it is there.
    /// </summary>
    void AppMenu_Click(object? sender, RoutedEventArgs e)
    {
        bool adding = !AppMenuEntry.IsAdded;
        try
        {
            if (adding) AppMenuEntry.Add();
            else AppMenuEntry.Remove();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not change the app menu entry: {1}", ex.Message));
            return;
        }

        Status(Tr(adding ? "Meitou Launcher was added to the app menu." : "Meitou Launcher was removed from the app menu."));
        ShowAppMenu();
    }

    /// <summary>
    /// The app menu row's text and button for whether the entry exists.
    /// </summary>
    void ShowAppMenu()
    {
        bool added = AppMenuEntry.IsAdded;
        SetText(AppMenuStatus, added ? "Meitou Launcher is in your desktop's app launcher."
            : "Add Meitou Launcher, with its icon, to your desktop's app launcher.");
        AppMenuButton.Content = Tr(added ? "Remove" : "Add");
    }

    /// <summary>
    /// Makes this launcher the handler of <c>meitou://</c> links, or takes that away when it is.
    /// </summary>
    void JoinLinks_Click(object? sender, RoutedEventArgs e)
    {
        bool registering = !JoinLinkHandler.IsRegistered;
        try
        {
            if (registering) JoinLinkHandler.Register();
            else JoinLinkHandler.Unregister();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Status(Tr("Could not change the join link handler: {1}", ex.Message));
            return;
        }

        Status(Tr(registering ? "Join links now open in Meitou." : "Join links no longer open in Meitou."));
        ShowJoinLinks();
    }

    /// <summary>
    /// The join links row's text and button for whether the launcher is their handler.
    /// </summary>
    void ShowJoinLinks()
    {
        bool registered = JoinLinkHandler.IsRegistered;
        SetText(JoinLinksStatus, registered ? "meitou://join/ links open in Meitou, which starts the game and joins."
            : "Open meitou://join/ links (from a friend, Discord or a web page) in Meitou: it starts the game and joins.");
        JoinLinksButton.Content = Tr(registered ? "Unregister" : "Register");
    }

    /// <summary>
    /// Copies the invite link of the game that is hosting now.
    /// </summary>
    async void CopyInvite_Click(object? sender, RoutedEventArgs e)
    {
        if (InviteFile.Read() is not { } invite)
        {
            Status("No game is hosting right now.");
            return;
        }

        if (GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetValueAsync(DataFormat.Text, invite.Link);
        Status(Tr("Copied the invite link {1}.", invite.Link));
    }

    /// <summary>
    /// The join the launcher was started on (<c>meitou://join/...</c> as its argument, from the OS's link handler); null when it was started plainly.
    /// A link that is not exactly one of the forms is refused and says so. The game is started on the join as the launcher writes it, never on the
    /// link's text.
    /// </summary>
    JoinTarget? ReadJoinLink()
    {
        string[] arguments = Environment.GetCommandLineArgs().Skip(1).Where(a => a.StartsWith("meitou:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (arguments.Length == 0) return null;

        var target = JoinParser.FromCommandLine(arguments, out _, out string? problem);
        if (target is null) Status("That join link is not valid, so no game was started.");
        return target;
    }

    /// <summary>
    /// Saves the typed launch arguments.
    /// </summary>
    void Arguments_LostFocus(object? sender, RoutedEventArgs e)
    {
        _config.LaunchArguments = ArgumentsBox.Text ?? "";
        _config.Save();
    }

    /// <summary>
    /// macOS Metal memory budget picked: saved, with its hint and the status.
    /// </summary>
    void MetalBudget_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (MetalBudgetBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int mb))
        {
            _config.MetalMemoryBudget = mb;
            _config.Save();
            UpdateMetalBudgetHint();
            Status(_config.MetalMemoryBudget == 0 ? Tr("Metal memory budget: automatic.") : Tr("Metal memory budget: {1} MB.", _config.MetalMemoryBudget));
        }
    }

    /// <summary>
    /// The Metal memory budget hint for the chosen budget.
    /// </summary>
    void UpdateMetalBudgetHint()
    {
        SetText(MetalBudgetHint, _config.MetalMemoryBudget switch
        {
            8120 => "High: keeps the most textures, terrain and objects resident. Best on a 16 GB-or-larger Mac with other memory-heavy apps closed.",
            6144 => "Balanced: more resident detail than Safe, with some headroom for macOS and other apps.",
            5120 => "Safe: a fixed 5120 MB; the guard shortens ranges and evicts caches sooner.",
            _ => "Auto: about a third of this Mac's memory, from 5120 to 10240 MB, so a larger Mac keeps more resident.",
        });
    }

    /// <summary>
    /// Opens the guide to running Kenshi's data on macOS.
    /// </summary>
    async void KenshiHelp_Click(object? sender, RoutedEventArgs e) =>
        await this.Launcher.LaunchUriAsync(new Uri("https://github.com/VlcekM/MeitouClient/blob/master/docs/kenshi-on-macos.md"));

    /// <summary>
    /// Nightly builds switched: turning them on asks first (they are untested); the version list is shown again.
    /// </summary>
    async void Nightly_Click(object? sender, RoutedEventArgs e)
    {
        if (NightlyBox.IsChecked == true && !_config.IncludePrereleases)
        {
            bool sure = await AskAsync("Nightly builds",
                "Nightly builds are made twice a day from the newest code and are not tested. "
                + "They may be unstable, crash, and corrupt your save files: back up your saves before playing one.\n\n"
                + "Continue with nightly builds?", "Yes", "No");
            if (!sure)
            {
                NightlyBox.IsChecked = false;
                return;
            }
        }
        _config.IncludePrereleases = NightlyBox.IsChecked == true;
        _config.Save();
        ShowReleases();
    }

    /// <summary>
    /// "latest nightly" or "latest", as the version menu names the newest one.
    /// </summary>
    string Latest => _config.IncludePrereleases ? "latest nightly" : "latest";

    /// <summary>
    /// Removes multiplayer downloads from the selected data folder while the game is closed.
    /// </summary>
    async void ClearMultiplayerCache_Click(object? sender, RoutedEventArgs e)
    {
        if (_running is { HasExited: false } || Releases.GameRuns())
        {
            Status(Tr("Close the game first."));
            return;
        }

        string question = Tr("Delete cached multiplayer mods? Installed mods and Steam subscriptions will be kept.");
        if (!await ChooseAsync(Tr("Multiplayer mod cache"), [Wrapped(question)], [("Cancel", false), ("Clear cache", true)], cancel: false)) return;

        try
        {
            await MultiplayerCache.ClearAsync();
            Status(Tr("Mod cache cleared."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status(error.Message);
        }
    }

    /// <summary>
    /// Opens the launcher's data folder.
    /// </summary>
    async void OpenDataFolder_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(LauncherConfig.DataDirectory);
        await FileManager.OpenFolderAsync(this, LauncherConfig.DataDirectory);
    }

    /// <summary>
    /// Browse for the install folder (not during a download or while the game runs): asks whether Meitou's data and the installed versions move
    /// there, with or without the caches, or stay where they are; the versions list then shows what the new folder holds.
    /// </summary>
    async void BrowseInstall_Click(object? sender, RoutedEventArgs e)
    {
        if (DataMoveBlocked() is { } reason)
        {
            InstallStatus.Text = reason;
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Install folder" });
        if (folders is not [var folder] || folder.TryGetLocalPath() is not { } path || path == LauncherConfig.InstallDirectory)
            return;

        if (await MoveDataAsked(path) is { Switch: true } moved) UseInstallFolder(path, moved.Status);
    }

    /// <summary>
    /// Why Meitou's data cannot move now (a download or the game running); null when it can.
    /// </summary>
    string? DataMoveBlocked() =>
        _removingOlderVersions ? Tr("Uninstalling older versions...")
        : _download is not null ? Tr("Wait for the download to finish first.")
        : _running is { HasExited: false } ? Tr("Close the game first.")
        : null;

    /// <summary>
    /// When the data or install folder holds Meitou's data or versions, asks whether they move to <paramref name="path"/> and moves them if so.
    /// Switch is false when the question was closed or the settings could not move; Status says what stayed behind.
    /// </summary>
    async Task<(bool Switch, string? Status)> MoveDataAsked(string path)
    {
        string data = LauncherConfig.DataDirectory;
        string install = LauncherConfig.InstallDirectory;
        if (!Releases.HasInstalled(install) && !DataMove.HasData(data)) return (true, null);

        var text = Tr("Move Meitou's settings, saves, caches and installed versions from {1} to {2}? Kept, they stay where they are and the new "
            + "folder starts with only what it holds.", data == install ? data : string.Join(", ", data, install), path);
        var choice = await AskDataMoveAsync("Install folder", text, data, "Keep them");
        if (choice is not { } chosen) return (false, null);

        return chosen == DataMoveChoice.Keep ? (true, null) : await MoveDataAsync(data, install, path, chosen);
    }

    /// <summary>
    /// Asks <paramref name="text"/> with <paramref name="keep"/>, "Move, delete caches (size)" when <paramref name="data"/> holds caches, and
    /// "Move them"; null for Escape.
    /// </summary>
    async Task<DataMoveChoice?> AskDataMoveAsync(string title, string text, string data, string keep)
    {
        long caches = await Task.Run(() => DataMove.CacheBytes(data));
        var choices = new List<(string, DataMoveChoice?)> { (keep, DataMoveChoice.Keep) };
        if (caches > 0) choices.Add((Tr("Move, delete caches ({1})", DataMove.Size(caches)), DataMoveChoice.MoveWithoutCaches));
        choices.Add(("Move them", DataMoveChoice.Move));
        return await ChooseAsync(title, [Wrapped(text)], choices, cancel: null);
    }

    /// <summary>
    /// Moves the data in <paramref name="data"/> and the versions in <paramref name="install"/> to <paramref name="path"/> as
    /// <paramref name="choice"/> says. Switch is false (the reason in the install status) when the settings and saves could not move; Status says
    /// what of the versions and caches stayed behind.
    /// </summary>
    async Task<(bool Switch, string? Status)> MoveDataAsync(string data, string install, string path, DataMoveChoice choice)
    {
        InstallStatus.Text = Tr("Moving Meitou's data…");
        try
        {
            var left = await Task.Run(() => DataMove.Move(data, install, path, choice));
            return (true, left is null ? null : Tr("Moved to {1}; some files stayed in {2}: {3}", path, data, left));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InstallStatus.Text = Tr("Could not move Meitou's data to {1}: {2}", path, ex.Message);
            RefreshInstalled();
            return (false, null);
        }
    }

    /// <summary>
    /// Saves <paramref name="path"/> as the install and data folder and shows the versions installed there, and <paramref name="status"/> (else
    /// what the folder is for).
    /// </summary>
    void UseInstallFolder(string path, string? status)
    {
        _config.InstallFolder = LauncherConfig.StoredInstallFolder(path);
        _config.DataInInstallFolder = true;
        _config.Save();

        InstallPathBox.Text = LauncherConfig.InstallDirectory;
        InstallStatus.Text = status ?? Tr("Where versions are installed; changing it asks whether they move.");
        ShowBuiltTexts();
        RefreshInstalled();
        ShowReleases();
    }

    /// <summary>
    /// A launcher.json from before the data followed the install folder: when the home folder still holds Meitou's data, asks at each start whether
    /// it moves to the install folder (Later keeps it at home); with nothing to move, the install folder is used at once.
    /// </summary>
    async Task OfferDataMoveAsync()
    {
        if (!_config.DataLeftAtHome || DataMoveBlocked() is not null) return;

        string home = LauncherConfig.HomeDirectory;
        string install = LauncherConfig.InstallDirectory;
        DataMoveChoice? choice = DataMoveChoice.Move;
        if (DataMove.HasData(home))
        {
            var text = Tr("Meitou can keep its settings, saves and caches in the install folder, {1}, instead of {2}. Move them there?", install, home);
            choice = await AskDataMoveAsync("Data folder", text, home, "Later");
        }
        if (choice is not { } chosen || chosen == DataMoveChoice.Keep) return;

        var moved = await MoveDataAsync(home, install, install, chosen);
        if (moved.Switch) UseInstallFolder(install, moved.Status);
    }

    /// <summary>
    /// Opens the install folder.
    /// </summary>
    async void OpenInstallFolder_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(LauncherConfig.InstallDirectory);
        await FileManager.OpenFolderAsync(this, LauncherConfig.InstallDirectory);
    }

    /// <summary>
    /// Shows the first-start dialog over the window; its Continue saves the folders and uses the Kenshi install chosen.
    /// </summary>
    void ShowSetup()
    {
        var setup = new SetupOverlay(_config, _install);
        setup.Confirmed += chosen =>
        {
            SetupHost.IsVisible = false;
            SetupHost.Child = null;
            InstallPathBox.Text = LauncherConfig.InstallDirectory;
            SteamBox.IsChecked = _config.LaunchAsSteamKenshi;
            ShowAppMenu();
            RefreshInstalled();
            ShowReleases();
            UseKenshi(chosen);
        };
        SetupHost.Child = setup;
        SetupHost.IsVisible = true;
    }

    #endregion

    #region Mods

    /// <summary>
    /// The number of the latest mod list load; an older one still running drops its result.
    /// </summary>
    int _modsLoad;

    /// <summary>
    /// A mods.cfg save is posted and not yet run, so further changes meanwhile wait for it.
    /// </summary>
    bool _toggleSavePending;

    /// <summary>
    /// While ApplyOrder rebuilds the list: the mod count and the dependency check wait for the end.
    /// </summary>
    bool _checksSuspended;

    /// <summary>
    /// The rows the last load found new to the launcher (<see cref="ModEntry.New"/>), ticked or not by its setting rather than the player:
    /// <b>Leave new mods disabled</b> flips them in place until the list is next saved, and Hide disabled mods keeps showing them.
    /// </summary>
    readonly HashSet<string> _newMods = new(StringComparer.Ordinal);

    /// <summary>
    /// Workshop ids of the ports the player just subscribed to from the port question: the next load enables them whatever the setting.
    /// </summary>
    readonly HashSet<ulong> _subscribedPorts = [];

    /// <summary>
    /// What the version Play starts holds its code mods to (<see cref="ReadPlayTerms"/>): its release, null when not known (then <c>gameVersion</c>
    /// is left to the game), and its code-mod API range, null for a release whose schema does not say (then this launcher's own is used).
    /// </summary>
    (CodeModVersion? Game, CodeModApiRange? Api) _playTerms;

    /// <summary>
    /// The check for mods that blank earlier ones, with the scans of the data files it has read.
    /// </summary>
    readonly ModBlankingCheck _blanking = new();

    /// <summary>
    /// On-demand record, asset and dependency conflict analyzer across enabled mods.
    /// </summary>
    readonly ModConflictCheck _conflictCheck = new();

    /// <summary>
    /// Most recent conflict analysis report, null before running Check conflicts or after Refresh.
    /// </summary>
    ModConflictReport? _conflictReport;

    /// <summary>
    /// True while a conflict scan is running off the UI thread.
    /// </summary>
    bool _checkingConflicts;

    /// <summary>
    /// True during bulk tick/untick actions so individual row toggles do not relocate rows one by one.
    /// </summary>
    bool _suppressDisabledMove;

    /// <summary>
    /// Kanban board view of the Mods page, built once on startup.
    /// </summary>
    ModKanbanBoard? _kanban;

    /// <summary>
    /// A blanking check is posted and has not started: the changes until then share it (Select all ticks every row).
    /// </summary>
    bool _blankingQueued;

    /// <summary>
    /// The Steam Workshop sync of the mods page: at most one at a time.
    /// </summary>
    readonly WorkshopSyncRunner _workshopSync = new();

    /// <summary>
    /// True while Steam is asked to subscribe to endorsed ports (<see cref="SubscribeToPorts"/>) or mods are removed
    /// (<see cref="RemoveModsAsync"/>, which may ask Steam to unsubscribe): one request at a time.
    /// </summary>
    bool _subscribing;

    /// <summary>
    /// Off the UI thread, so a large workshop folder does not hold up the window: listing the folders and reading every header (for the
    /// dependency order and the authors) is file work per mod. Until it is done the list is not saved (Play, presets), so a click
    /// meanwhile cannot write an empty mods.cfg. A later load (another Kenshi folder, Refresh) supersedes an unfinished one.
    /// </summary>
    async void LoadMods()
    {
        _beforeImport = null;
        UndoImport.IsVisible = false;
        int load = ++_modsLoad;
        _modsReady = false;
        UpdateSaveCurrentPreset();
        _blanking.Reset();
        _conflictCheck.Reset();
        _conflictReport = null;
        _mods.Clear();
        ShowModSort();
        ModsEmpty.IsVisible = false;
        ShowMisnamedFolders([]);
        SyncWorkshopButton.IsVisible = WorkshopSync.CanSync(_install);
        var gameInstall = _install;
        if (gameInstall is not null && ModRemoval.ForgetDeleted(_config.WorkshopUnsubscribed, gameInstall)) _config.Save();
        var unsubscribed = _config.WorkshopUnsubscribed.ToHashSet();
        bool newModsEnabled = !_config.LeaveNewModsDisabled;
        var subscribedPorts = _subscribedPorts.ToHashSet();
        _subscribedPorts.Clear();
        List<ModRow> rows;
        List<MisnamedModFolder> misnamed;
        List<string> newMods;

        try
        {
            (rows, misnamed, newMods) = gameInstall is null
                ? ([], [], [])
                : await Task.Run(() => ReadModRows(gameInstall, unsubscribed, newModsEnabled, subscribedPorts));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (load != _modsLoad) return;
            ModsEmpty.IsVisible = true;
            ModsEmpty.Text = Tr("Could not read the mods: {1}", e.Message);
            return;
        }

        if (load != _modsLoad) return;

        foreach (var row in rows) _mods.Add(row);
        ShowMisnamedFolders(misnamed);
        _newMods.Clear();
        _newMods.UnionWith(newMods);

        // Only a toggle changes the checks; the checks' own Notes changes must not start them again.
        foreach (var row in _mods)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(ModRow.Enabled)) return;
                if (!_checksSuspended && !_suppressDisabledMove) RelocateOnToggle(row);
                if (_config.HideDisabledMods && !_checksSuspended) ApplyModFilters();

                ModListChanged();
            };
        }

        ApplyModCategories();
        UpdateModLoadOrderNumbers();
        _modsReady = true;
        UpdateSaveCurrentPreset();
        ShowDependencyProblems();
        QueueBlankingCheck();
        MarkPorts();
        ShowPortPairs();
        ApplyModFilters();
        ShowModSort();
        ShowNewModsLeftDisabled();
        OfferPorts();
    }

    /// <summary>
    /// Under <b>Leave new mods disabled</b>, names the new mods the load left disabled in the status line, so a subscription is not missed.
    /// </summary>
    void ShowNewModsLeftDisabled()
    {
        var waiting = _mods
            .Where(m => !m.Enabled && _newMods.Contains(m.Name))
            .Select(m => m.Name)
            .ToList();
        if (!_config.LeaveNewModsDisabled || waiting.Count == 0) return;

        Status(Tr("New mods left disabled (tick to load them): {1}.", string.Join(", ", waiting)));
    }

    /// <summary>
    /// The rows of the mods of <paramref name="install"/> in the launcher's order, and the folders of its <c>mods</c> directory whose
    /// <c>.mod</c> file is named unlike them, and the names of the mods new to the launcher. A new mod starts enabled when
    /// <paramref name="newModsEnabled"/>, and always when it is a port in <paramref name="subscribedPorts"/>, which then counts as the
    /// player's choice, not a new mod. File work: off the UI thread.
    /// </summary>
    static (List<ModRow> Rows, List<MisnamedModFolder> Misnamed, List<string> NewMods) ReadModRows(GameInstall install,
        IReadOnlySet<ulong> unsubscribed, bool newModsEnabled, IReadOnlySet<ulong> subscribedPorts)
    {
        var entries = ModList.LauncherOrder(install, ModList.Discover(install, unsubscribed), newModsEnabled)
            .Select(e => EnableSubscribed(e, subscribedPorts))
            .ToList();
        var newMods = entries
            .Where(e => e.New)
            .Select(e => e.Mod.Name)
            .ToList();
        var rows = entries
            .Select(ReadModRow)
            .ToList();

        return (rows, ModList.FindMisnamedFolders(install), newMods);
    }

    /// <summary>
    /// <paramref name="entry"/> enabled, and no longer new, when it is a new mod whose workshop item is in <paramref name="subscribedPorts"/>.
    /// </summary>
    static ModEntry EnableSubscribed(ModEntry entry, IReadOnlySet<ulong> subscribedPorts) =>
        entry.New && CoveredMods.WorkshopId(entry.Mod) is { } id && subscribedPorts.Contains(id)
            ? entry with { Enabled = true, New = false }
            : entry;

    /// <summary>
    /// Warns above the list of each folder of the <c>mods</c> directory that no mod is taken from because its <c>.mod</c> file is named
    /// unlike it (docs/launcher.md "Mod list"); hidden when there is none.
    /// </summary>
    void ShowMisnamedFolders(IReadOnlyList<MisnamedModFolder> misnamed)
    {
        ModsMisnamed.Text = string.Join("\n", misnamed.Select(MisnamedFolderLine));
        ModsMisnamed.IsVisible = misnamed.Count > 0;
    }

    /// <summary>
    /// The warning line of the misnamed mod folder <paramref name="folder"/>, naming the <c>.mod</c> files it holds.
    /// </summary>
    static string MisnamedFolderLine(MisnamedModFolder folder) =>
        Tr("Mod folder '{1}' is skipped: Kenshi loads mods/<name>/<name>.mod, and it holds {2}. Rename the folder to the .mod file's name.",
            folder.Name, string.Join(", ", folder.ModFiles));

    /// <summary>
    /// Reads the header, RE_Kenshi metadata and code manifest for the row, and snapshots the file dates for sorting.
    /// </summary>
    static ModRow ReadModRow(ModEntry entry)
    {
        var mod = entry.Mod;
        _ = mod.Header;
        _ = mod.ReKenshi;
        var code = CodeModDependencies.ReadEntry(mod, entry.Enabled);

        return new ModRow(mod, entry.Enabled, code) { Dates = ReadModDates(mod) };
    }

    /// <summary>
    /// Reads when the installed <c>.mod</c> file was created and when any file in the mod's folder was last written: Steam rewrites only the files
    /// an update changed, so the <c>.mod</c> alone can predate the download. An inaccessible or missing file sorts last by date.
    /// </summary>
    static (DateTime Added, DateTime Modified) ReadModDates(ModInfo mod)
    {
        try
        {
            var file = new FileInfo(mod.Path);
            if (!file.Exists) return default;

            var written = new DirectoryInfo(mod.Folder).EnumerateFiles("*", SearchOption.AllDirectories)
                .Max(f => f.LastWriteTimeUtc);
            return (file.CreationTimeUtc, written);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    /// <summary>
    /// Updates the display order when the sort choice changes.
    /// </summary>
    void ModSortBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_languageReady) ShowModSort();
    }

    /// <summary>
    /// Shows the chosen ordering. Only the load order view uses the live collection so manual moves remain edits to that order.
    /// </summary>
    void ShowModSort()
    {
        int sort = ModSortBox.SelectedIndex;
        bool loadOrder = ShowsLoadOrder;

        foreach (var row in _mods) row.CanReorder = loadOrder;

        var byName = StringComparer.CurrentCultureIgnoreCase;
        ModListBox.ItemsSource = sort switch
        {
            1 => _mods.OrderBy(m => m.Name, byName)
                .ToList(),
            2 => _mods.OrderByDescending(m => m.Dates.Added)
                .ThenBy(m => m.Name, byName)
                .ToList(),
            3 => _mods.OrderByDescending(m => m.Dates.Modified)
                .ThenBy(m => m.Name, byName)
                .ToList(),
            _ => _mods,
        };

        ShowModMoves();
    }

    /// <summary>
    /// Whether the list shows the load order, the one view where mods can be moved.
    /// </summary>
    bool ShowsLoadOrder => ModSortBox.SelectedIndex <= 0;

    /// <summary>
    /// Updates visibility when the search text changes.
    /// </summary>
    void ModSearch_TextChanged(object? sender, TextChangedEventArgs e) => ApplyModFilters();

    /// <summary>
    /// Updates visibility when the compatibility filter changes.
    /// </summary>
    void ModFilter_Click(object? sender, RoutedEventArgs e)
    {
        _config.HideDisabledMods = HideDisabledMods.IsChecked == true;
        _config.Save();
        UpdateModFiltersBadge();
        ApplyModFilters();
    }

    /// <summary>
    /// Ensures the Filters flyout's checkboxes are translated in the active language each time it opens.
    /// </summary>
    void ModFiltersFlyout_Opening(object? sender, EventArgs e) => LauncherText.TranslateTree(ModFiltersPanel, _originalUiText);

    /// <summary>
    /// Updates the Filters button label and highlight to reflect how many filter toggles are active.
    /// </summary>
    void UpdateModFiltersBadge()
    {
        int active = (HideDisabledMods.IsChecked == true ? 1 : 0)
            + (HideIncompatiblePlugins.IsChecked == true ? 1 : 0)
            + (LeaveNewModsDisabled.IsChecked == true ? 1 : 0);
        ModFiltersText.Inlines = [new Run(active == 0 ? Tr("Filters") : Tr("Filters ({1})", active))];
        ModFiltersButton.Classes.Set("update", active > 0);
    }

    /// <summary>
    /// <b>Leave new mods disabled</b>: saves the choice and, until the list is next saved, ticks or unticks the new mods of this load in
    /// place (nothing is saved, as at load; the selection and the import's Undo stay).
    /// </summary>
    void LeaveNewModsDisabled_Click(object? sender, RoutedEventArgs e)
    {
        _config.LeaveNewModsDisabled = LeaveNewModsDisabled.IsChecked == true;
        _config.Save();
        UpdateModFiltersBadge();
        if (!_modsReady || _newMods.Count == 0) return;

        _checksSuspended = true;
        try
        {
            foreach (var row in _mods.Where(m => _newMods.Contains(m.Name))) row.Enabled = !_config.LeaveNewModsDisabled;
        }
        finally
        {
            _checksSuspended = false;
        }

        ApplyModFilters();
        ShowNewModsLeftDisabled();
    }

    /// <summary>
    /// Shows only rows passing the search and compatibility filters, with an empty message when no rows pass.
    /// </summary>
    void ApplyModFilters()
    {
        string search = ModSearch.Text?.Trim() ?? "";
        bool hidePlugins = HideIncompatiblePlugins?.IsChecked == true;

        foreach (var row in _mods)
        {
            bool shownByState = !_config.HideDisabledMods || row.Enabled || _newMods.Contains(row.Name);
            row.IsShown = shownByState && (!hidePlugins || !row.HasIncompatiblePlugin) && row.Matches(search);
        }

        if (ModListBox?.SelectedItems is { } selected)
        {
            var hiddenSelection = selected.OfType<ModRow>()
                .Where(m => !m.IsShown)
                .ToList();

            foreach (var row in hiddenSelection) selected.Remove(row);
        }

        ShowModsSummary();
        RebuildKanban();

        // Until a load ends the empty line is the load's own (its error, or nothing).
        if (!_modsReady) return;

        bool none = _mods.Count == 0;
        ModsEmpty.IsVisible = !_mods.Any(m => m.IsShown);
        ModsEmpty.Text = !none
            ? Tr(hidePlugins ? "No mods match the filters." : "No mods match the search.")
            : Tr(_install is null ? "Set the Kenshi folder in Settings to list its mods."
                : "No mods found in Kenshi's mods folder or among its Steam workshop items.");
    }

    /// <summary>
    /// Tells each row of an RE_Kenshi mod with an endorsed port whether the list holds it (<see cref="CoveredMods.Endorsed"/>), and shows Get
    /// missing ports while one lacks it.
    /// </summary>
    void MarkPorts()
    {
        var mods = _mods
            .Select(r => r.Mod)
            .ToList();

        foreach (var row in _mods) row.RefreshPort(mods);
        GetMissingPorts.IsVisible = _mods.Any(r => r.PortPage is not null);
    }

    /// <summary>
    /// A click on Get missing ports offers, in one question, the endorsed port of every listed RE_Kenshi mod whose port is not installed,
    /// enabled or not.
    /// </summary>
    async void GetMissingPorts_Click(object? sender, RoutedEventArgs e)
    {
        if (SetupHost.IsVisible) return;

        var rows = _mods
            .Where(r => r.PortPage is not null)
            .ToList();
        if (rows.Count > 0) await OfferPortsAsync(rows);
    }

    /// <summary>
    /// Once per mod, in one question for all of them: the enabled RE_Kenshi mods with an endorsed port that is not installed are offered
    /// (<see cref="OfferPortsAsync"/>). Asked or not, each is remembered (<see cref="LauncherConfig.OfferedPorts"/>), and the row keeps its
    /// button. Not over another question or the first-start dialog: the next listing asks.
    /// </summary>
    async void OfferPorts()
    {
        if (SetupHost.IsVisible) return;

        var rows = _mods
            .Where(r => (r.Enabled || _newMods.Contains(r.Name)) && r.PortPage is not null && !_config.OfferedPorts.Contains(r.Name))
            .ToList();
        if (rows.Count == 0) return;

        _config.OfferedPorts.AddRange(rows.Select(r => r.Name));
        _config.Save();
        await OfferPortsAsync(rows);
    }

    /// <summary>
    /// Asks whether to subscribe to the endorsed ports of <paramref name="rows"/> on the Steam workshop, as a table of each RE_Kenshi mod
    /// beside its port and maintainer, and does what is chosen: subscribe through Steam, open the ports' workshop pages, or nothing.
    /// Subscribing is offered only where Steam can be asked (<see cref="SteamLibrary.Locate"/>).
    /// </summary>
    async Task OfferPortsAsync(IReadOnlyList<ModRow> rows)
    {
        var ports = rows
            .Select(r => r.Port!)
            .DistinctBy(p => p.PortWorkshopId)
            .ToList();
        string? library = _subscribing ? null : SteamLibrary.Locate(_install);
        string intro = Tr("The plugins of these RE_Kenshi mods do not run in Meitou.") + " "
            + Tr("Each has a port for Meitou on the Steam workshop, kept up by its maintainer and endorsed by Meitou:");
        string both = Tr("Keep each mod and its port both enabled.");
        string question = library is null ? Tr("Want to look at them on Steam?") : Tr("Do you want to subscribe now?");
        // Capped: a long list (Get missing ports) would push the buttons out of the window.
        var table = new ScrollViewer { MaxHeight = 320, Content = PortTable(rows) };
        Control[] body = [Wrapped(intro), table, Wrapped(both), Wrapped(question)];

        var choice = await ChooseAsync(Tr("Meitou ports of your mods"), body, PortChoices(ports.Count, library is not null), PortChoice.None);
        if (choice == PortChoice.Pages) await OpenPortPages(ports);
        if (choice == PortChoice.Subscribe) await SubscribeToPorts(library!, ports);
    }

    /// <summary>
    /// The buttons of the port offer for <paramref name="count"/> ports: no, their workshop pages and, when Steam can be asked, subscribing
    /// (the main button).
    /// </summary>
    static List<(string Label, PortChoice Value)> PortChoices(int count, bool canSubscribe)
    {
        string open = count == 1 ? Tr("Open its page") : Tr("Open {1} pages", count);
        List<(string, PortChoice)> choices = [(Tr("No thanks"), PortChoice.None), (open, PortChoice.Pages)];
        if (canSubscribe) choices.Add((Tr("Subscribe"), PortChoice.Subscribe));

        return choices;
    }

    /// <summary>
    /// Opens the Steam workshop page of each of <paramref name="ports"/>, where the player subscribes.
    /// </summary>
    async Task OpenPortPages(IEnumerable<EndorsedPort> ports)
    {
        foreach (var port in ports) await this.Launcher.LaunchUriAsync(CoveredMods.WorkshopPage(port.PortWorkshopId));
    }

    /// <summary>
    /// Has Steam subscribe the account to <paramref name="ports"/> (<see cref="WorkshopSubscribeProcess"/>), says how it went and lists the
    /// mods again; for the ports Steam did not subscribe to, with the reasons, it offers their workshop pages instead.
    /// </summary>
    async Task SubscribeToPorts(string library, IReadOnlyList<EndorsedPort> ports)
    {
        _subscribing = true;
        Status(Tr("Asking Steam to subscribe..."));
        var result = await WorkshopSubscribeProcess.RunAsync(library, [.. ports.Select(p => p.PortWorkshopId)]);
        _subscribing = false;
        KeepSubscribed(result);

        var failed = ports
            .Where(p => result.Items.FirstOrDefault(i => i.Id == p.PortWorkshopId) is not { Problem: null })
            .ToList();
        Status(SubscribeSummary(result, ports, failed));
        if (failed.Count > 0) await OfferPagesOfFailed(result, failed);

        if (failed.Count == ports.Count) return;

        _subscribedPorts.UnionWith(ports.Except(failed).Select(p => p.PortWorkshopId));
        LoadMods();
    }

    /// <summary>
    /// Shows again the items just subscribed to that the last sync found unsubscribed.
    /// </summary>
    void KeepSubscribed(WorkshopSubscribeResult result)
    {
        int removed = _config.WorkshopUnsubscribed.RemoveAll(id => result.Items.Any(i => i.Id == id && i.Problem is null));
        if (removed > 0) _config.Save();
    }

    /// <summary>
    /// The status line after subscribing: the ports subscribed to and whether Steam is still downloading them, or that none was.
    /// </summary>
    static string SubscribeSummary(WorkshopSubscribeResult result, IReadOnlyList<EndorsedPort> ports, IReadOnlyList<EndorsedPort> failed)
    {
        var subscribed = ports
            .Except(failed)
            .ToList();
        if (subscribed.Count == 0) return Tr("Steam did not subscribe to anything.");

        string done = Tr("Subscribed on Steam: {1}.", string.Join(", ", subscribed.Select(p => p.Port)));
        bool installed = subscribed.All(p => result.Items.Any(i => i.Id == p.PortWorkshopId && i.Installed));
        return installed ? done : done + " " + Tr("Steam is still downloading; press Refresh when it is done.");
    }

    /// <summary>
    /// Says why Steam did not subscribe to <paramref name="failed"/> (one reason for all when Steam could not be asked, else one per port)
    /// and offers to open their workshop pages instead.
    /// </summary>
    async Task OfferPagesOfFailed(WorkshopSubscribeResult result, IReadOnlyList<EndorsedPort> failed)
    {
        var reasons = result.Problem is { } problem
            ? [Tr(problem)]
            : failed.Select(p => p.Port + ": " + Tr(result.Items.FirstOrDefault(i => i.Id == p.PortWorkshopId)?.Problem ?? "Steam gave no answer."));
        string text = string.Join("\n", reasons) + "\n\n" + Tr("You can subscribe on the Steam workshop page instead.");
        string open = failed.Count == 1 ? Tr("Open its page") : Tr("Open {1} pages", failed.Count);
        if (await AskAsync(Tr("Steam could not subscribe"), text, open, Tr("No thanks"))) await OpenPortPages(failed);
    }

    /// <summary>
    /// The ports of <see cref="OfferPortsAsync"/> as a table: a header row, then each RE_Kenshi mod beside its port and the port's maintainer.
    /// </summary>
    Grid PortTable(IReadOnlyList<ModRow> rows)
    {
        var table = new Grid
        {
            ColumnDefinitions = new("*,*,Auto"), ColumnSpacing = 16, Margin = new(0, 8),
            RowDefinitions = new(string.Join(",", Enumerable.Repeat("Auto", rows.Count + 1))),
        };
        var line = (Avalonia.Media.IBrush)this.FindResource("PlateRim")!;
        AddRowLine(table, 0, line);
        AddCell(table, 0, 0, Tr("RE_Kenshi mod"), header: true);
        AddCell(table, 0, 1, Tr("Meitou port"), header: true);
        AddCell(table, 0, 2, Tr("Maintained by"), header: true);
        for (int i = 0; i < rows.Count; i++)
        {
            if (i < rows.Count - 1) AddRowLine(table, i + 1, line);
            AddCell(table, i + 1, 0, rows[i].Name, header: false);
            AddCell(table, i + 1, 1, rows[i].Port!.Port, header: false);
            AddCell(table, i + 1, 2, rows[i].Port!.Maintainer, header: false);
        }

        return table;
    }

    /// <summary>
    /// A line under row <paramref name="row"/> of <paramref name="table"/>, across its columns.
    /// </summary>
    static void AddRowLine(Grid table, int row, Avalonia.Media.IBrush brush)
    {
        var line = new Border { BorderBrush = brush, BorderThickness = new(0, 0, 0, 1) };
        Grid.SetRow(line, row);
        Grid.SetColumnSpan(line, table.ColumnDefinitions.Count);
        table.Children.Add(line);
    }

    /// <summary>
    /// A wrapped cell of <paramref name="table"/> at <paramref name="row"/>, <paramref name="column"/>: a header muted, a value in medium weight.
    /// </summary>
    static void AddCell(Grid table, int row, int column, string text, bool header)
    {
        var cell = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new(0, 5) };
        if (header) cell.Classes.Add("desc");
        else cell.FontWeight = Avalonia.Media.FontWeight.Medium;

        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        table.Children.Add(cell);
    }

    /// <summary>
    /// The code-mod rules the game applies at start that need no code (docs/modding-dependencies.md "Launcher"), shown on each row as the list
    /// changes and when another version is picked to play. A preliminary check: DLLs and initialization are tried only by the game. Mods set to
    /// data only cannot serve as dependencies. Judged as the version Play starts judges them (<see cref="_playTerms"/>): its release against
    /// <c>gameVersion</c>, its API range against <c>apiVersion</c>.
    /// </summary>
    void ShowDependencyProblems()
    {
        if (_checksSuspended) return;
        var (game, api) = _playTerms;
        var problems = CodeModChecks.Check(DependencyEntries(), game, api ?? CodeModApiRange.Current);
        foreach (var row in _mods)
        {
            row.DependencyProblems = problems.TryGetValue(row.Name, out var lines) ? lines : [];
            row.GameVersionJudged = game is not null;
        }
    }

    /// <summary>
    /// Reads <see cref="_playTerms"/> from the version Play starts: what its <c>settings-schema.json</c> says
    /// (<see cref="SettingsSchema.ReadCodeModTerms"/>), its release otherwise taken from its folder's name (an install's folder is its tag without
    /// the <c>v</c>, <see cref="Releases.VersionDirectory"/>).
    /// </summary>
    void ReadPlayTerms()
    {
        if (PlaySchemaPath() is not { } path)
        {
            _playTerms = default;
            return;
        }

        var (game, api) = SettingsSchema.ReadCodeModTerms(path);
        _playTerms = (game ?? CodeModVersion.ParseOrNull(PlayVersion), api);
    }

    /// <summary>
    /// Warns on each RE_Kenshi mod and endorsed port that are not both enabled (<see cref="PortPairs"/>), as the list changes.
    /// </summary>
    void ShowPortPairs()
    {
        if (_checksSuspended) return;

        foreach (var row in _mods) row.PairWarning = PortPairs.Warning(row, _mods);
    }

    /// <summary>
    /// Posts one check for mods that blank earlier ones (<see cref="ShowBlanking"/>) for the changes of this turn of the UI thread.
    /// </summary>
    void QueueBlankingCheck()
    {
        if (_blankingQueued || !_modsReady) return;

        _blankingQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _blankingQueued = false;
            ShowBlanking();
        });
    }

    /// <summary>
    /// Marks the enabled mods that empty the file paths of mods above them (docs/launcher.md "Mod list"): a stub patch that belongs above the
    /// mods it names. The data files are scanned off the UI thread, each once; a list that changed meanwhile drops the result for its own.
    /// </summary>
    async void ShowBlanking()
    {
        if (!_modsReady || _install is not { } install) return;

        var enabled = _mods.Where(m => m.Enabled).Select(m => (m.Name, m.Mod.Path)).ToList();
        var blanked = await _blanking.RunAsync(install, enabled);
        if (blanked is null) return;

        foreach (var row in _mods) row.Blanks = row.Enabled && blanked.TryGetValue(row.Name, out var mods) ? mods : [];
    }

    /// <summary>
    /// Every mod as the dependency rules read it: its code entry with the current tick and its .mod header's dependencies.
    /// </summary>
    List<CodeModEntry> DependencyEntries() =>
        [.. _mods.Select(m => m.Code with { Enabled = m.Enabled, HeaderDependencies = m.Mod.Header?.Dependencies })];

    /// <summary>
    /// One graph of the enabled mods' code and .mod header dependencies; the proposed order is shown and applied only when accepted, and is
    /// saved once accepted. A contradiction is shown and changes nothing.
    /// </summary>
    async void ArrangeMods_Click(object? sender, RoutedEventArgs e)
    {
        if (!ModsReady()) return;
        var result = CodeModDependencies.Arrange(DependencyEntries());
        if (result.HasCycle)
        {
            ShowArrangeCycle(result.Cycle);
            return;
        }
        var moves = ArrangeMoves(result.Order);
        if (moves.Count == 0)
        {
            Status(Tr("The mod order already meets every dependency."));
            return;
        }
        if (!await AskAsync(Tr("Arrange mods"), Tr("Proposed moves:") + "\n" + string.Join("\n", moves), Tr("Apply"), Tr("Cancel")))
            return;
        var enabled = _mods.ToDictionary(m => m.Name, m => m.Enabled, StringComparer.Ordinal);
        ApplyOrder(result.Order.Select(name => (name, enabled[name])));
        int left = _mods.Count(m => m.DependencyProblems.Count > 0);
        Status(left == 0 ? Tr("Mods arranged by their dependencies.")
            : Tr("Mods arranged by their dependencies; {1} still need attention.", left));
    }

    /// <summary>
    /// Shows the dependencies that contradict each other when Arrange cannot order the mods.
    /// </summary>
    void ShowArrangeCycle(IReadOnlyList<OrderConstraint> cycle)
    {
        string lines = string.Join("\n", cycle.Select(c => Tr("{1} after {2} ({3})", c.After, c.Before, c.Why)));
        string text = Tr("These dependencies contradict each other, so nothing was moved:") + "\n" + lines;
        _ = ChooseAsync(Tr("Arrange mods"), [Wrapped(text)], [(Tr("OK"), true)], cancel: false);
    }

    /// <summary>
    /// One line per mod whose position changes, in the new order: "3 → 1  Framework"; long lists are cut.
    /// </summary>
    List<string> ArrangeMoves(IReadOnlyList<string> order)
    {
        var before = _mods.Select((m, i) => (m.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.Ordinal);
        var moves = order.Select((name, i) => (name, from: before[name], to: i)).Where(m => m.from != m.to).ToList();
        return Shortened([.. moves.Select(m => $"{m.from + 1} → {m.to + 1}  {m.name}")], shown: 12);
    }

    /// <summary>
    /// False while the list is loading or after it could not be read; Status says why.
    /// </summary>
    bool ModsReady()
    {
        if (!_modsReady)
            Status(ModsEmpty.IsVisible ? ModsEmpty.Text ?? "" : "The mod list is still loading; try again in a moment.");
        return _modsReady;
    }

    /// <summary>
    /// Writes the mod list to the install's mods.cfg; false (said in the status) without a Kenshi folder, before the list is read or when it cannot
    /// be written.
    /// </summary>
    bool SaveMods()
    {
        if (_install is null)
        {
            Status("Set the Kenshi folder first (Settings).");
            return false;
        }
        if (!ModsReady()) return false;
        try
        {
            ModList.Save(_install, _mods.Select(m => new ModEntry(m.Mod, m.Enabled)));
            if (_newMods.Count == 0) return true;

            _newMods.Clear();
            if (_config.HideDisabledMods) ApplyModFilters();

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not save the mod list: {1}", e.Message));
            return false;
        }
    }

    /// <summary>
    /// A tick, drag or move saves mods.cfg at once, so the game reads what the list shows (docs/launcher.md "Mod list"). Select all / none
    /// change many rows: one save after them. ApplyOrder (presets, Arrange, From save) holds this and saves once itself.
    /// </summary>
    void ModListChanged()
    {
        UpdateModLoadOrderNumbers();
        ShowDependencyProblems();
        ShowPortPairs();
        QueueBlankingCheck();
        ShowModDetails();
        ShowModsSummary();
        RebuildKanban();
        if (_checksSuspended || !_modsReady || _toggleSavePending) return;

        _toggleSavePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _toggleSavePending = false;
            if (_modsReady && SaveMods()) Status(Tr("Mod list saved: {1} enabled.", _mods.Count(m => m.Enabled)));
        });
    }

    /// <summary>
    /// Reads the mod list again.
    /// </summary>
    void RefreshMods_Click(object? sender, RoutedEventArgs e) => LoadMods();

    /// <summary>
    /// Has the running Steam client download or update the subscribed Kenshi workshop mods (the button reads Stop meanwhile), then lists the mods
    /// again. Steam is not started: without it the status says so.
    /// </summary>
    async void SyncWorkshop_Click(object? sender, RoutedEventArgs e)
    {
        if (_workshopSync.Running)
        {
            _workshopSync.Stop();
            return;
        }

        SetText(SyncWorkshopText, "Stop syncing");
        Status(Tr("Asking Steam for your workshop mods..."));
        var result = await _workshopSync.RunAsync(_install?.Root,
            (installed, total) => Dispatcher.UIThread.Post(() => ShowSyncProgress(installed, total)));

        SetText(SyncWorkshopText, "Sync workshop");
        Status(SyncSummary(result));
        if (result is { Problem: null, Stopped: false })
        {
            _config.WorkshopUnsubscribed = [.. result.Unsubscribed];
            _config.Save();
        }
        LoadMods();
    }

    /// <summary>
    /// The status line while Steam downloads.
    /// </summary>
    void ShowSyncProgress(int installed, int total)
    {
        if (_workshopSync.Running) Status(Tr("Steam is downloading your workshop mods: {1} of {2} installed.", installed, total));
    }

    /// <summary>
    /// What a finished, stopped or failed sync says.
    /// </summary>
    string SyncSummary(WorkshopSyncResult result)
    {
        if (result.Problem is { } problem) return Tr(problem);
        if (result.Total == 0) return Tr("You have no subscribed Kenshi workshop mods.");
        if (result.Stopped)
            return Tr("Sync stopped with {1} of {2} workshop mods installed; Steam keeps downloading in the background.", result.Installed, result.Total);

        string done = Tr("Workshop synchronised: {1} of {2} mods installed.", result.Installed, result.Total);
        return result.Refused == 0 ? done : done + Tr(" Steam would not download {1}.", result.Refused);
    }

    /// <summary>
    /// The Select all button's icon: a ticked box.
    /// </summary>
    static readonly Avalonia.Media.Geometry SelectAllIcon = Avalonia.Media.Geometry.Parse("F0 M0,0 H14 V14 H0 Z M3.5,6 L2.5,7 L6,10.5 L11.5,5 L10.5,4 L6,8.5 Z");

    /// <summary>
    /// The Select none button's icon: an empty box.
    /// </summary>
    static readonly Avalonia.Media.Geometry SelectNoneIcon = Avalonia.Media.Geometry.Parse("F0 M0,0 H14 V14 H0 Z M2,2 V12 H12 V2 Z");

    /// <summary>
    /// Ticks every mod the search shows, or unticks them all when every one is ticked.
    /// </summary>
    void SelectToggle_Click(object? sender, RoutedEventArgs e)
    {
        bool tick = !AllShownEnabled();
        _suppressDisabledMove = true;
        try
        {
            foreach (var m in _mods.Where(m => m.IsShown)) m.Enabled = tick;
        }
        finally
        {
            _suppressDisabledMove = false;
        }

        UpdateModLoadOrderNumbers();
        RebuildKanban();
    }

    /// <summary>
    /// Whether the search shows mods and every one of them is ticked.
    /// </summary>
    bool AllShownEnabled() => _mods.Any(m => m.IsShown) && _mods.Where(m => m.IsShown).All(m => m.Enabled);

    /// <summary>
    /// The header's count (the mods, those the search shows, those enabled) and the Select all / Select none button for the shown mods.
    /// </summary>
    void ShowModsSummary()
    {
        int shown = _mods.Count(m => m.IsShown);
        int enabled = _mods.Count(m => m.Enabled);
        string count = shown == _mods.Count
            ? Tr("{1} mods, {2} enabled", _mods.Count, enabled)
            : Tr("{1} of {2} mods shown, {3} enabled", shown, _mods.Count, enabled);

        // An inline, as SetText's: the language pass when the window opens would put a plain Text back to its first value.
        ModCount.Inlines = [new Run(count)];

        bool untick = AllShownEnabled();
        SetText(SelectToggleText, untick ? "Select none" : "Select all");
        SelectToggleIcon.Data = untick ? SelectNoneIcon : SelectAllIcon;
        ToolTip.SetTip(SelectToggle, Tr(untick ? "Untick every mod the search shows" : "Tick every mod the search shows"));
    }

    /// <summary>
    /// Alt+Up / Alt+Down move the selected mods one shown row, Alt+Home / Alt+End move to top/bottom, Escape cancels an active drag, and Delete
    /// removes them (<see cref="RemoveModsAsked"/>).
    /// </summary>
    async void ModListBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _modDrag.IsDragging)
        {
            _modDrag.End();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            await RemoveModsAsked(SelectedModRows());
            return;
        }

        if (!ShowsLoadOrder || e.KeyModifiers != KeyModifiers.Alt) return;

        if (e.Key is Key.Home or Key.End)
        {
            _modDrag.MoveSelectionToEdge(e.Key == Key.Home);
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Up or Key.Down)) return;

        _modDrag.MoveSelectionByShown(e.Key == Key.Up ? -1 : 1);
        e.Handled = true;
    }

    /// <summary>
    /// A move button moves the selected mods to top/bottom or by the shown rows its tag holds (negative is up).
    /// </summary>
    void MoveMods_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string tag }) return;
        if (tag == "top") _modDrag.MoveSelectionToEdge(true);
        else if (tag == "bottom") _modDrag.MoveSelectionToEdge(false);
        else if (int.TryParse(tag, out int steps)) _modDrag.MoveSelectionByShown(steps);
    }

    /// <summary>
    /// The move buttons work while the list shows the load order and a mod is selected, as the drag handles do.
    /// </summary>
    void ShowModMoves() => ModMoveButtons.IsEnabled = ShowsLoadOrder && !IsKanbanView && ModListBox.SelectedItems?.Count > 0;

    /// <summary>
    /// A press on a row's drag handle starts dragging the row (<see cref="ModListDrag"/>).
    /// </summary>
    void DragHandle_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ShowsLoadOrder) _modDrag.PressHandle(sender, e);
    }

    /// <summary>
    /// A click on a workshop mod's link icon opens its Steam workshop page; a local mod's row has no icon.
    /// </summary>
    async void ModPage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ModRow { WorkshopPage: { } page } }) await this.Launcher.LaunchUriAsync(page);
    }

    /// <summary>
    /// A click on the Get the port button of an RE_Kenshi mod with an endorsed port that is not installed offers that port.
    /// </summary>
    async void GetPort_Click(object? sender, RoutedEventArgs e)
    {
        if (SetupHost.IsVisible || sender is not Control { DataContext: ModRow { PortPage: not null } row }) return;

        await OfferPortsAsync([row]);
    }

    /// <summary>
    /// A click on the Request button of an RE_Kenshi mod Meitou does not cover opens the public wishlist, where the player asks for it.
    /// </summary>
    async void RequestPage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ModRow { RequestPage: { } page } })
            await this.Launcher.LaunchUriAsync(page);
    }

    /// <summary>
    /// A mod selected: its details in the side pane, and the move buttons work.
    /// </summary>
    void ModListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ShowModDetails();
        ShowModMoves();
        _kanban?.SetSelected(ModListBox.SelectedItem as ModRow);
    }

    /// <summary>
    /// The Details button shows or hides the side pane; the choice is kept in <c>launcher.json</c>.
    /// </summary>
    void ModDetailsToggle_Click(object? sender, RoutedEventArgs e)
    {
        _config.ModDetailsShown = ModDetailsToggle.IsChecked == true;
        _config.Save();
        ShowModDetails();
    }

    /// <summary>
    /// The side pane's width when open: its rule with the margins around it, then the details.
    /// </summary>
    const double ModDetailsWidth = 381;

    /// <summary>
    /// How long the side pane takes to slide open or shut.
    /// </summary>
    static readonly TimeSpan ModDetailsSlideTime = TimeSpan.FromMilliseconds(220);

    /// <summary>
    /// Makes the side pane slide (its width) and fade from now on; set after the first <see cref="ShowModDetails"/>, so the window opens with
    /// the pane already where it was left.
    /// </summary>
    void AnimateModDetails()
    {
        var easing = new CubicEaseOut();
        ModDetailsSlide.Transitions =
        [
            new DoubleTransition { Property = WidthProperty, Duration = ModDetailsSlideTime, Easing = easing },
            new DoubleTransition { Property = OpacityProperty, Duration = ModDetailsSlideTime, Easing = easing },
        ];
    }

    /// <summary>
    /// The side pane: open with the selected mod's details (<see cref="ModDetailsView"/>) while Details is on and a mod is selected, else shut.
    /// </summary>
    void ShowModDetails()
    {
        var row = _config.ModDetailsShown ? ModListBox.SelectedItem as ModRow : null;
        ModDetailsSlide.Width = row is null ? 0 : ModDetailsWidth;
        ModDetailsSlide.Opacity = row is null ? 0 : 1;

        // Shutting, the pane keeps the last mod's details while it slides away.
        if (row is not null) ModDetails.Content = ModDetailsView.Render(row, dependency => IsAvailableBefore(dependency, row), OpenLink);
    }

    /// <summary>
    /// A dependency is met by a core file or by an enabled mod earlier in the list, matched by name as the load order does
    /// (<see cref="ModList.DependencyName"/>).
    /// </summary>
    bool IsAvailableBefore(string dependency, ModRow row)
    {
        string name = ModList.DependencyName(dependency);
        if (dependency == "gamedata.base" || ModList.CoreModNames.Contains(name)) return true;

        foreach (var m in _mods)
        {
            if (m == row) return false;
            if (m.Enabled && m.Name == name) return true;
        }
        return false;
    }

    #endregion

    #region Mod categories, Kanban and conflicts

    /// <summary>
    /// Whether the Mods page is currently showing the Kanban board instead of the vertical list.
    /// </summary>
    bool IsKanbanView => _config.ModsViewMode == "kanban";

    /// <summary>
    /// Runs a batch reorder on <see cref="_mods"/> with change notifications suspended, then triggers one clean <see cref="ModListChanged"/>.
    /// </summary>
    void RunModBatch(Action edit)
    {
        _checksSuspended = true;
        try
        {
            edit();
        }
        finally
        {
            _checksSuspended = false;
        }

        if (_modsReady) ModListChanged();
    }

    /// <summary>
    /// Creates and attaches <see cref="_kanban"/> inside <c>ModKanbanHost</c>.
    /// </summary>
    void WireKanban()
    {
        _kanban = new ModKanbanBoard(new ModKanbanActions
        {
            Select = row =>
            {
                ModListBox.SelectedItems?.Clear();
                ModListBox.SelectedItem = row;
            },
            ContextMenu = (row, anchor) => OpenModContextMenu([row], anchor, showAtPointer: false),
            DropMod = DropModInKanban,
            CreateCategory = CreateCategory,
            AddStarterCategories = AddStarterCategories,
            RenameCategory = category => _ = RenameCategoryAsync(category),
            RecolorCategory = RecolorCategory,
            MoveCategory = MoveCategory,
            SetCategoryEnabled = SetCategoryEnabled,
            DeleteCategory = category => _ = DeleteCategoryAsync(category),
        });
        ModKanbanHost.Children.Add(_kanban);
    }

    /// <summary>
    /// Switches between vertical List view and Kanban category columns.
    /// </summary>
    void ModsViewMode_Click(object? sender, RoutedEventArgs e)
    {
        bool kanban = sender == ModsViewKanban;
        _config.ModsViewMode = kanban ? "kanban" : "list";
        _config.Save();
        ApplyModsViewMode();
    }

    /// <summary>
    /// Synchronizes visibility of List vs Kanban views and their toolbar controls.
    /// </summary>
    void ApplyModsViewMode()
    {
        bool kanban = IsKanbanView;
        ModsViewList.IsChecked = !kanban;
        ModsViewKanban.IsChecked = kanban;
        ModListWell.IsVisible = !kanban;
        ModKanbanHost.IsVisible = kanban;
        ModMoveGroup.IsVisible = !kanban;
        ModSortBox.IsVisible = !kanban;
        ShowModMoves();
        if (kanban) RebuildKanban();
    }

    /// <summary>
    /// Rebuilds the Kanban board when it is active and mods have loaded.
    /// </summary>
    void RebuildKanban()
    {
        if (!IsKanbanView || _kanban is null || !_modsReady) return;

        _kanban.Rebuild(_config.ModCategories, _mods, _config.HideDisabledMods, ModListBox.SelectedItem as ModRow);
    }

    /// <summary>
    /// Updates contiguous one-based load-order numbers (<c>#1</c>, <c>#2</c>, ...) on enabled mods and clears them on disabled mods.
    /// </summary>
    void UpdateModLoadOrderNumbers()
    {
        int order = 0;
        foreach (var row in _mods) row.LoadOrderIndex = row.Enabled ? ++order : 0;
    }

    /// <summary>
    /// Moves a freshly toggled mod so disabled mods do not leave gaps inside the enabled load order: unticking moves the mod immediately after the
    /// last enabled mod, and ticking moves a disabled mod to the end of the enabled section (or its category's enabled block when categorized).
    /// </summary>
    void RelocateOnToggle(ModRow row)
    {
        int current = _mods.IndexOf(row);
        if (current < 0) return;

        int target;
        if (!row.Enabled)
        {
            int lastEnabled = -1;
            for (int i = _mods.Count - 1; i >= 0; i--)
            {
                if (_mods[i].Enabled)
                {
                    lastEnabled = i;
                    break;
                }
            }

            if (current > lastEnabled) return;
            target = lastEnabled;
        }
        else
        {
            if (IsKanbanView && _config.ModCategories.Count > 0)
            {
                SyncOrderFromKanban();
                return;
            }

            int firstDisabled = -1;
            for (int i = 0; i < _mods.Count; i++)
            {
                if (!_mods[i].Enabled)
                {
                    firstDisabled = i;
                    break;
                }
            }

            if (firstDisabled < 0 || current < firstDisabled) return;
            target = firstDisabled;
        }

        if (target == current) return;

        _checksSuspended = true;
        try
        {
            _mods.Move(current, target);
        }
        finally
        {
            _checksSuspended = false;
        }

        if (!ShowsLoadOrder) ShowModSort();
    }

    /// <summary>
    /// Maps saved category assignments from <see cref="LauncherConfig.ModCategoryMap"/> onto every loaded <see cref="ModRow"/>.
    /// </summary>
    void ApplyModCategories()
    {
        var byId = _config.ModCategories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var row in _mods)
        {
            row.Category = _config.ModCategoryMap.TryGetValue(row.Name, out string? id) && byId.TryGetValue(id, out var cat)
                ? cat
                : null;
        }
    }

    /// <summary>
    /// Context-menu submenu allowing the player to assign <paramref name="rows"/> to any category, uncategorize them or create a new category.
    /// </summary>
    MenuItem CategoryContextSubmenu(IReadOnlyList<ModRow> rows)
    {
        var submenu = new MenuItem { Header = Tr("Category") };
        string? commonId = rows.Select(r => r.Category?.Id).Distinct(StringComparer.Ordinal).Count() == 1 ? rows[0].Category?.Id : null;

        var uncat = new MenuItem { Header = (commonId is null && rows.All(r => r.Category is null) ? "✓ " : "") + Tr("Uncategorized") };
        uncat.Click += (_, _) => AssignCategory(rows, null);
        submenu.Items.Add(uncat);

        if (_config.ModCategories.Count > 0) submenu.Items.Add(new Separator());

        foreach (var cat in _config.ModCategories)
        {
            var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new(5),
                Background = ModCategoryPalette.Foreground(cat.Color),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            });
            header.Children.Add(new TextBlock
            {
                Text = (commonId == cat.Id ? "✓ " : "") + cat.Name,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            });
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => AssignCategory(rows, cat.Id);
            submenu.Items.Add(item);
        }

        submenu.Items.Add(new Separator());
        var create = new MenuItem { Header = Tr("New category...") };
        create.Click += async (_, _) => await PromptNewCategoryForModsAsync(rows);
        submenu.Items.Add(create);
        return submenu;
    }

    /// <summary>
    /// Assigns <paramref name="rows"/> to <paramref name="categoryId"/> (null = uncategorized) and syncs load order when in Kanban view.
    /// </summary>
    void AssignCategory(IReadOnlyList<ModRow> rows, string? categoryId)
    {
        var cat = categoryId is null ? null : _config.ModCategories.FirstOrDefault(c => c.Id == categoryId);
        foreach (var row in rows)
        {
            if (cat is null) _config.ModCategoryMap.Remove(row.Name);
            else _config.ModCategoryMap[row.Name] = cat.Id;
            row.Category = cat;
        }

        _config.Save();
        if (IsKanbanView) SyncOrderFromKanban();
        else ShowModDetails();
    }

    /// <summary>
    /// Handles dropping <paramref name="row"/> into <paramref name="categoryId"/> at <paramref name="insertIndex"/> on the Kanban board.
    /// </summary>
    void DropModInKanban(ModRow row, string? categoryId, int insertIndex)
    {
        var cat = categoryId is null ? null : _config.ModCategories.FirstOrDefault(c => c.Id == categoryId);
        if (cat is null) _config.ModCategoryMap.Remove(row.Name);
        else _config.ModCategoryMap[row.Name] = cat.Id;
        row.Category = cat;
        _config.Save();

        SyncOrderFromKanban(row, cat?.Id, insertIndex);
    }

    /// <summary>
    /// Rebuilds <see cref="_mods"/> in left-to-right Kanban category order (enabled mods first per category, then enabled uncategorized, then
    /// disabled mods) and optionally places <paramref name="droppedRow"/> at <paramref name="insertIndex"/> within its target column's shown peers.
    /// </summary>
    void SyncOrderFromKanban(ModRow? droppedRow = null, string? targetCategoryId = null, int? insertIndex = null)
    {
        var validIds = _config.ModCategories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        string? ColumnOf(ModRow m) => m.Category is { } c && validIds.Contains(c.Id) ? c.Id : null;

        List<ModRow> ColumnPeers(string? colId, bool enabled)
        {
            var list = _mods.Where(m => m != droppedRow && m.Enabled == enabled && ColumnOf(m) == colId).ToList();
            if (droppedRow is not null && droppedRow.Enabled == enabled && colId == targetCategoryId)
            {
                int slot = ResolveShownSlot(list, insertIndex ?? list.Count);
                list.Insert(slot, droppedRow);
            }

            return list;
        }

        var ordered = new List<ModRow>(_mods.Count);
        foreach (var cat in _config.ModCategories) ordered.AddRange(ColumnPeers(cat.Id, enabled: true));
        ordered.AddRange(ColumnPeers(null, enabled: true));
        foreach (var cat in _config.ModCategories) ordered.AddRange(ColumnPeers(cat.Id, enabled: false));
        ordered.AddRange(ColumnPeers(null, enabled: false));

        var selected = ModListBox.SelectedItem as ModRow;
        RunModBatch(() =>
        {
            if (!ordered.SequenceEqual(_mods))
            {
                _mods.Clear();
                foreach (var m in ordered) _mods.Add(m);
            }

            if (selected is not null) ModListBox.SelectedItem = selected;
        });
    }

    /// <summary>
    /// Converts a visible-card drop index in a Kanban column to the underlying index among all peers (including filtered-out rows).
    /// </summary>
    static int ResolveShownSlot(List<ModRow> peers, int shownIndex)
    {
        if (shownIndex <= 0) return 0;

        int seen = 0;
        for (int i = 0; i < peers.Count; i++)
        {
            if (!peers[i].IsShown) continue;
            if (seen == shownIndex) return i;
            seen++;
        }

        return peers.Count;
    }

    /// <summary>
    /// Creates a new category with <paramref name="name"/> and <paramref name="color"/>, saves config and refreshes Kanban.
    /// </summary>
    void CreateCategory(string name, string color)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) return;

        if (_config.ModCategories.Any(c => c.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            Status(Tr("Category '{1}' already exists.", trimmed));
            return;
        }

        _config.ModCategories.Add(new ModCategory
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = trimmed,
            Color = color,
        });
        _config.Save();
        RebuildKanban();
        Status(Tr("Category '{1}' added.", trimmed));
    }

    /// <summary>
    /// Populates the starter Kenshi load-order categories with distinct colors.
    /// </summary>
    void AddStarterCategories()
    {
        foreach (var (name, color) in ModCategoryPalette.Starter)
        {
            string translated = Tr(name);
            if (_config.ModCategories.Any(c => c.Name.Equals(translated, StringComparison.OrdinalIgnoreCase))) continue;

            _config.ModCategories.Add(new ModCategory
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = translated,
                Color = color,
            });
        }

        _config.Save();
        RebuildKanban();
        Status(Tr("Starter categories added."));
    }

    /// <summary>
    /// Prompts for a new category name and assigns <paramref name="rows"/> to it with a random distinct color.
    /// </summary>
    async Task PromptNewCategoryForModsAsync(IReadOnlyList<ModRow> rows)
    {
        if (SetupHost.IsVisible) return;

        var box = new TextBox { PlaceholderText = Tr("Category name") };
        bool ok = await ChooseAsync(Tr("New category"), [Wrapped(Tr("Enter a name for the new mod category:")), box],
            [(Tr("Cancel"), false), (Tr("Create"), true)], cancel: false);
        if (!ok) return;

        string name = box.Text?.Trim() ?? "";
        if (name.Length == 0) return;

        var existing = _config.ModCategories.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = ModCategoryPalette.Create(name, _config.ModCategories);
            _config.ModCategories.Add(existing);
        }

        AssignCategory(rows, existing.Id);
        RebuildKanban();
        Status(Tr("Category '{1}' added.", existing.Name));
    }

    /// <summary>
    /// Prompts to rename <paramref name="category"/> and refreshes badges and Kanban headers.
    /// </summary>
    async Task RenameCategoryAsync(ModCategory category)
    {
        if (SetupHost.IsVisible) return;

        var box = new TextBox { Text = category.Name, PlaceholderText = Tr("Category name") };
        bool ok = await ChooseAsync(Tr("Rename category"), [box], [(Tr("Cancel"), false), (Tr("Rename"), true)], cancel: false);
        if (!ok) return;

        string next = box.Text?.Trim() ?? "";
        if (next.Length == 0 || next == category.Name) return;

        category.Name = next;
        _config.Save();
        foreach (var row in _mods.Where(m => m.Category == category)) row.NotifyCategoryChanged();
        ShowModDetails();
        RebuildKanban();
    }

    /// <summary>
    /// Sets <paramref name="category"/>'s color to <paramref name="hex"/> and refreshes rows and Kanban.
    /// </summary>
    void RecolorCategory(ModCategory category, string hex)
    {
        category.Color = hex;
        _config.Save();
        foreach (var row in _mods.Where(m => m.Category == category)) row.NotifyCategoryChanged();
        ShowModDetails();
        RebuildKanban();
    }

    /// <summary>
    /// Moves <paramref name="category"/> left or right in load order and re-syncs <see cref="_mods"/>.
    /// </summary>
    void MoveCategory(ModCategory category, int delta)
    {
        int i = _config.ModCategories.IndexOf(category);
        int next = i + delta;
        if (i < 0 || next < 0 || next >= _config.ModCategories.Count) return;

        _config.ModCategories.RemoveAt(i);
        _config.ModCategories.Insert(next, category);
        _config.Save();
        SyncOrderFromKanban();
    }

    /// <summary>
    /// Enables or disables all visible mods in <paramref name="categoryId"/>.
    /// </summary>
    void SetCategoryEnabled(string? categoryId, bool enabled)
    {
        _suppressDisabledMove = true;
        try
        {
            foreach (var row in _mods.Where(m => m.IsShown && m.Category?.Id == categoryId)) row.Enabled = enabled;
        }
        finally
        {
            _suppressDisabledMove = false;
        }

        SyncOrderFromKanban();
    }

    /// <summary>
    /// Deletes <paramref name="category"/> after confirmation when mods belong to it; its mods become uncategorized.
    /// </summary>
    async Task DeleteCategoryAsync(ModCategory category)
    {
        if (SetupHost.IsVisible) return;

        int assigned = _mods.Count(m => m.Category == category);
        if (assigned > 0)
        {
            string msg = Tr("Delete category '{1}'? Its {2} mods will move to Uncategorized.", category.Name, assigned);
            if (!await AskAsync(Tr("Delete category"), msg, Tr("Delete"), Tr("Cancel"))) return;
        }

        _config.ModCategories.Remove(category);
        var toUnassign = _config.ModCategoryMap.Where(p => p.Value == category.Id).Select(p => p.Key).ToList();
        foreach (string key in toUnassign) _config.ModCategoryMap.Remove(key);
        foreach (var row in _mods.Where(m => m.Category == category)) row.Category = null;
        _config.Save();
        ShowModDetails();
        RebuildKanban();
    }

    /// <summary>
    /// Scans all enabled mods for FCS record conflicts, asset overrides and dependency issues, updates row badges and opens the Conflicts overlay.
    /// </summary>
    async void CheckConflicts_Click(object? sender, RoutedEventArgs e)
    {
        if (SetupHost.IsVisible || !ModsReady() || _checkingConflicts) return;

        await RunConflictScanAsync(openDialog: true);
    }

    /// <summary>
    /// Executes the off-UI-thread conflict scan and optionally displays <see cref="ModConflictsView"/>.
    /// </summary>
    async Task RunConflictScanAsync(bool openDialog)
    {
        var enabled = _mods.Where(m => m.Enabled).ToList();
        if (enabled.Count < 2)
        {
            Status(Tr("Enable at least two mods to check for conflicts."));
            return;
        }

        _checkingConflicts = true;
        CheckConflictsButton.IsEnabled = false;
        SetText(CheckConflictsText, "Checking...");
        Status(Tr("Checking {1} enabled mods for conflicts...", enabled.Count));

        ModConflictReport? report;
        try
        {
            report = await _conflictCheck.RunAsync(enabled);
        }
        finally
        {
            _checkingConflicts = false;
            CheckConflictsButton.IsEnabled = true;
            SetText(CheckConflictsText, "Check conflicts");
        }

        if (report is null) return;

        _conflictReport = report;
        ApplyConflictSummaries(report);

        var filtered = report.Filtered(_config.HideExpectedPatchConflicts);
        Status(filtered.Pairs.Count == 0 && filtered.Dependencies.Count == 0
            ? Tr("No conflicts found among {1} enabled mods.", filtered.EnabledCount)
            : Tr("Found {1} record conflicts, {2} asset overrides and {3} dependency issues.",
                filtered.RecordConflictCount, filtered.AssetConflictCount, filtered.Dependencies.Count));

        if (openDialog) ShowConflictsDialog(report);
    }

    /// <summary>
    /// Applies per-mod conflict badges to all rows according to <see cref="LauncherConfig.HideExpectedPatchConflicts"/>.
    /// </summary>
    void ApplyConflictSummaries(ModConflictReport rawReport)
    {
        var filtered = rawReport.Filtered(_config.HideExpectedPatchConflicts);
        foreach (var row in _mods)
        {
            row.Conflict = row.Enabled && filtered.ByMod.TryGetValue(row.Name, out var summary) ? summary : null;
        }

        ShowModDetails();
        RebuildKanban();
    }

    /// <summary>
    /// Displays the conflict inspection overlay in <c>SetupHost</c>.
    /// </summary>
    void ShowConflictsDialog(ModConflictReport report)
    {
        void Close()
        {
            SetupHost.IsVisible = false;
            SetupHost.Child = null;
        }

        var dialog = ModConflictsView.Build(
            report,
            _config.HideExpectedPatchConflicts,
            hide =>
            {
                _config.HideExpectedPatchConflicts = hide;
                _config.Save();
                if (_conflictReport is not null) ApplyConflictSummaries(_conflictReport);
            },
            () =>
            {
                Close();
                _conflictCheck.Reset();
                _ = RunConflictScanAsync(openDialog: true);
            },
            text => _ = CopyTextToClipboardAsync(text, Tr("Conflict report copied to the clipboard.")),
            Close);

        SetupHost.Child = dialog;
        SetupHost.IsVisible = true;
        dialog.Focus();
    }

    #endregion

    #region Removing mods

    /// <summary>
    /// A right click on a mod row opens its menu (Move, Category, Remove mod) at the pointer, for the selected rows when it is one of them, else
    /// for it alone, which it then selects. Built anew each time, so it reads in the current language.
    /// </summary>
    void ModListBox_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (SetupHost.IsVisible || e.Source is not StyledElement { DataContext: ModRow row }) return;

        if (ModListBox.SelectedItems?.Contains(row) != true)
        {
            ModListBox.SelectedItems?.Clear();
            ModListBox.SelectedItem = row;
        }

        OpenModContextMenu(SelectedModRows(), ModListBox, showAtPointer: e.TryGetPosition(ModListBox, out _));
        e.Handled = true;
    }

    /// <summary>
    /// Builds and displays the context menu for <paramref name="rows"/> (Move to top/bottom, Category assignment and Remove mod).
    /// </summary>
    void OpenModContextMenu(IReadOnlyList<ModRow> rows, Control anchor, bool showAtPointer)
    {
        var menu = new MenuFlyout();

        if (!IsKanbanView && ShowsLoadOrder)
        {
            var moveTop = new MenuItem { Header = Tr("Move to top") };
            moveTop.Click += (_, _) => _modDrag.MoveSelectionToEdge(true);
            var moveBottom = new MenuItem { Header = Tr("Move to bottom") };
            moveBottom.Click += (_, _) => _modDrag.MoveSelectionToEdge(false);
            menu.Items.Add(moveTop);
            menu.Items.Add(moveBottom);
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(CategoryContextSubmenu(rows));
        menu.Items.Add(new Separator());
        menu.Items.Add(RemoveModItem(rows));
        menu.ShowAt(anchor, showAtPointer: showAtPointer);
    }

    /// <summary>
    /// The selected mod rows, in list order.
    /// </summary>
    List<ModRow> SelectedModRows()
    {
        var selected = ModListBox.SelectedItems;
        return _mods
            .Where(r => selected?.Contains(r) == true)
            .ToList();
    }

    /// <summary>
    /// The menu's Remove mod item with its key, Del, on the right; disabled, saying why, while <paramref name="rows"/> cannot be removed.
    /// </summary>
    MenuItem RemoveModItem(IReadOnlyList<ModRow> rows)
    {
        var key = new TextBlock { Text = Tr("Del"), Foreground = MarkdownView.Brush("Quiet"), Margin = new(24, 0, 0, 0) };
        DockPanel.SetDock(key, Dock.Right);
        var header = new DockPanel { Children = { key, new TextBlock { Text = Tr("Remove mod") } } };
        string? blocked = ModRemovalBlocked(rows);
        var item = new MenuItem { Header = header, IsEnabled = blocked is null };
        ToolTip.SetTip(item, blocked);
        ToolTip.SetShowOnDisabled(item, true);
        item.Click += async (_, _) => await RemoveModsAsked(rows);

        return item;
    }

    /// <summary>
    /// Why <paramref name="rows"/> cannot be removed now: the game running (it has their files open), a removal or subscription not finished,
    /// the list still loading, or a workshop mod where Steam cannot be asked to unsubscribe (<see cref="ModRemoval.CanRemove"/>); null when they
    /// can.
    /// </summary>
    string? ModRemovalBlocked(IReadOnlyList<ModRow> rows)
    {
        if (_running is { HasExited: false }) return Tr("Close the game first.");
        if (_subscribing) return Tr("Wait for Steam to answer first.");
        if (!_modsReady || _install is not { } install) return Tr("The mod list is still loading; try again in a moment.");

        string? library = SteamLibrary.Locate(install);
        var stuck = rows.FirstOrDefault(r => !ModRemoval.CanRemove(r.Mod, install, library));
        if (stuck is null) return null;

        return stuck.Mod.Source == ModSource.Workshop
            ? Tr("Meitou cannot ask Steam to unsubscribe here: unsubscribe on the mod's workshop page.")
            : Tr("This mod is not in Kenshi's mods folder.");
    }

    /// <summary>
    /// Asks whether to remove <paramref name="rows"/> (Del or the menu) and removes them if so; says in the status why they cannot be.
    /// </summary>
    async Task RemoveModsAsked(IReadOnlyList<ModRow> rows)
    {
        if (SetupHost.IsVisible || rows.Count == 0) return;

        if (ModRemovalBlocked(rows) is { } blocked)
        {
            Status(blocked);
            return;
        }

        string title = rows.Count == 1 ? Tr("Remove this mod?") : Tr("Remove {1} mods?", rows.Count);
        if (!await AskAsync(title, RemovalQuestion(rows), Tr("Remove"), Tr("Cancel"))) return;

        // The game may have started, or the list reloaded, while the question was open.
        if (ModRemovalBlocked(rows) is { } now)
        {
            Status(now);
            return;
        }

        await RemoveModsAsync(rows);
    }

    /// <summary>
    /// The removal question's text: the mods' names (the first ten), then what happens to workshop and to local mods, for those among them.
    /// </summary>
    static string RemovalQuestion(IReadOnlyList<ModRow> rows)
    {
        var lines = Shortened([.. rows.Select(r => r.Name)], shown: 10);
        lines.Add("");

        if (rows.Any(r => r.Mod.Source == ModSource.Workshop))
            lines.Add(Tr("Meitou asks Steam to unsubscribe from workshop mods; Steam then deletes their files."));
        if (rows.Any(r => r.Mod.Source != ModSource.Workshop)) lines.Add(Tr("Local mods are deleted from Kenshi's mods folder."));

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Removes <paramref name="rows"/> (<see cref="ModRemoval"/>), keeps the unsubscribed items out of the list until Steam deletes them, drops
    /// the removed mods from the load order and lists the mods again; says what was removed, and why any was not.
    /// </summary>
    async Task RemoveModsAsync(IReadOnlyList<ModRow> rows)
    {
        _subscribing = true;
        if (rows.Any(r => r.Mod.Source == ModSource.Workshop)) Status(Tr("Asking Steam to unsubscribe..."));
        var mods = rows
            .Select(r => r.Mod)
            .ToList();
        var result = await ModRemoval.RemoveAsync(mods, SteamLibrary.Locate(_install));
        _subscribing = false;

        HideUnsubscribed(result.Removed);
        DropModRows(result.Removed);
        Status(result.Removed.Count switch
        {
            0 => Tr("Could not remove"),
            1 => Tr("Removed {1}.", result.Removed[0].Name),
            _ => Tr("Removed {1} mods.", result.Removed.Count),
        });

        await ShowNotRemovedAsync(result.Problems);
    }

    /// <summary>
    /// Keeps the removed workshop items out of the list (<see cref="LauncherConfig.WorkshopUnsubscribed"/>) until Steam has deleted their folders.
    /// </summary>
    void HideUnsubscribed(IReadOnlyList<ModInfo> removed)
    {
        var ids = removed
            .Select(CoveredMods.WorkshopId)
            .OfType<ulong>()
            .Except(_config.WorkshopUnsubscribed)
            .ToList();
        if (ids.Count == 0) return;

        _config.WorkshopUnsubscribed.AddRange(ids);
        _config.Save();
    }

    /// <summary>
    /// Takes the removed mods out of the list and mods.cfg, then lists the mods again: a workshop mod a removed local one replaced shows again.
    /// Matched by file, since the list may have been read again meanwhile.
    /// </summary>
    void DropModRows(IReadOnlyList<ModInfo> removed)
    {
        if (removed.Count == 0) return;

        var files = removed
            .Select(m => m.Path)
            .ToHashSet();
        var rows = _mods
            .Where(r => files.Contains(r.Mod.Path))
            .ToList();
        _checksSuspended = true;
        try
        {
            foreach (var row in rows) _mods.Remove(row);
        }
        finally
        {
            _checksSuspended = false;
        }

        SaveMods();
        LoadMods();
    }

    #endregion

    #region Presets

    /// <summary>
    /// The load order before the last clipboard import, valid until the installation is refreshed.
    /// </summary>
    List<PresetMod>? _beforeImport;

    /// <summary>
    /// Captures hidden rows too, as saved presets do.
    /// </summary>
    List<PresetMod> CurrentMods() => [.. _mods.Select(m => new PresetMod { Name = m.Name, Enabled = m.Enabled })];

    /// <summary>
    /// Opens the Copy menu with options for copying a clean enabled mod list (for Feedback/Discord), the selected preset's enabled list, or the
    /// shareable <c>Meitou mods v1</c> format for Paste.
    /// </summary>
    void CopyMods_Click(object? sender, RoutedEventArgs e)
    {
        if (!ModsReady()) return;

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

        var copyEnabled = new MenuItem { Header = Tr("Copy enabled mod list (for feedback)") };
        copyEnabled.Click += async (_, _) => await CopyEnabledModListAsync(CurrentMods(), ActivePresetLabel());
        menu.Items.Add(copyEnabled);

        if (PresetBox.SelectedItem is ModPreset selectedPreset)
        {
            var copyPreset = new MenuItem { Header = Tr("Copy preset '{1}' (enabled mods)", selectedPreset.Name) };
            copyPreset.Click += async (_, _) => await CopyEnabledModListAsync(selectedPreset.Mods, selectedPreset.Name);
            menu.Items.Add(copyPreset);
        }

        menu.Items.Add(new Separator());

        var copyShareable = new MenuItem { Header = Tr("Copy shareable list (for Paste)") };
        copyShareable.Click += async (_, _) => await CopyTextToClipboardAsync(SharedModList.Format(CurrentMods()), Tr("Copied to the clipboard."));
        menu.Items.Add(copyShareable);

        menu.ShowAt(CopyModsButton);
    }

    /// <summary>
    /// Copies the enabled mods of <paramref name="mods"/> as a numbered list for feedback or Discord.
    /// </summary>
    async Task CopyEnabledModListAsync(IReadOnlyList<PresetMod> mods, string? presetName)
    {
        int count = mods.Count(m => m.Enabled);
        if (count == 0)
        {
            Status(Tr("There are no enabled mods to copy."));
            return;
        }

        string text = SharedModList.FormatEnabledForFeedback(mods, presetName);
        string done = string.IsNullOrWhiteSpace(presetName)
            ? Tr("Copied {1} enabled mods to the clipboard.", count)
            : Tr("Copied preset '{1}' ({2} enabled mods) to the clipboard.", presetName, count);
        await CopyTextToClipboardAsync(text, done);
    }

    /// <summary>
    /// Returns the selected preset's name when its enabled mod order matches the current enabled load order, else null.
    /// </summary>
    string? ActivePresetLabel()
    {
        if (PresetBox.SelectedItem is not ModPreset preset) return null;

        var presetEnabled = preset.Mods.Where(m => m.Enabled).Select(m => m.Name);
        var currentEnabled = _mods.Where(m => m.Enabled).Select(m => m.Name);
        return presetEnabled.SequenceEqual(currentEnabled, StringComparer.Ordinal) ? preset.Name : null;
    }

    /// <summary>
    /// Writes <paramref name="text"/> to the system clipboard and updates the status line.
    /// </summary>
    async Task CopyTextToClipboardAsync(string text, string successStatus)
    {
        if (GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        try
        {
            await clipboard.SetValueAsync(DataFormat.Text, text);
            Status(successStatus);
        }
        catch (Exception ex)
        {
            Status(Tr("Could not write the preset: {1}", ex.Message));
        }
    }

    /// <summary>
    /// Shows the resulting list before applying it through the regular preset path.
    /// </summary>
    async void PasteMods_Click(object? sender, RoutedEventArgs e)
    {
        if (!ModsReady() || GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        string? text;
        try
        {
            text = await clipboard.TryGetTextAsync();
        }
        catch (Exception ex)
        {
            Status(Tr("Could not read the mods: {1}", ex.Message));
            return;
        }

        if (SharedModList.Parse(text) is not { } incoming)
        {
            Status(Tr("No valid mod list on the clipboard."));
            return;
        }

        int load = _modsLoad;
        var order = ResolveOrder(incoming.Select(m => (m.Name, m.Enabled)), out var missing, includeDisabled: true);
        if (missing.Count == incoming.Count)
        {
            Status(NotOnDisk(missing).Trim());
            return;
        }

        if (!await ConfirmImport(order, missing)) return;
        if (load != _modsLoad || !ModsReady()) return;

        _beforeImport = CurrentMods();
        UndoImport.IsVisible = true;
        InstallOrder(order);
    }

    /// <summary>
    /// Shows the ordered switches, including disabled local extras and unavailable entries.
    /// </summary>
    Task<bool> ConfirmImport(List<(ModRow Row, bool Enabled)> order, List<string> missing)
    {
        var rows = order.Select(item => new PresetMod { Name = item.Row.Name, Enabled = item.Enabled });
        var preview = new ScrollViewer
        {
            MaxHeight = Math.Min(360, Bounds.Height * 0.45),
            Content = Wrapped(SharedModList.Lines(rows) + "\n" + NotOnDisk(missing)),
        };

        return ChooseAsync(Tr("Preview a shared mod list"), [preview], [(Tr("Cancel"), false), (Tr("Apply"), true)], cancel: false);
    }

    /// <summary>
    /// Restores the order and enabled flags from before the last import.
    /// </summary>
    void UndoImport_Click(object? sender, RoutedEventArgs e)
    {
        if (_beforeImport is not { } previous || !ModsReady()) return;

        ApplyOrder(previous.Select(m => (m.Name, m.Enabled)));
        _beforeImport = null;
        UndoImport.IsVisible = false;
    }

    /// <summary>
    /// Fills the preset box, by name, selecting <paramref name="select"/>.
    /// </summary>
    void RefreshPresets(string? select = null)
    {
        PresetBox.ItemsSource = _config.Presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        PresetBox.SelectedItem = _config.Presets.FirstOrDefault(p => p.Name == select);
    }

    /// <summary>
    /// Prompts for a preset name and saves the current mod list and load order under that name (replacing one of the same name).
    /// </summary>
    async void NewPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (SetupHost.IsVisible || !ModsReady()) return;

        var box = new TextBox { PlaceholderText = Tr("New preset name") };
        bool ok = await ChooseAsync(Tr("New preset"), [Wrapped(Tr("Enter a name for the preset:")), box],
            [(Tr("Cancel"), false), (Tr("Save"), true)], cancel: false);
        if (!ok) return;

        var name = box.Text?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Status(Tr("Type a name for the preset."));
            return;
        }

        _config.Presets.RemoveAll(p => p.Name == name);
        var preset = new ModPreset { Name = name };
        _config.Presets.Add(preset);
        SavePreset(preset);
        RefreshPresets(name);
    }

    /// <summary>
    /// Enables updating a preset when one is selected and the mod list is available.
    /// </summary>
    void PresetBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_languageReady) UpdateSaveCurrentPreset();
    }

    /// <summary>
    /// Keeps the save button in sync with preset selection and list loading.
    /// </summary>
    void UpdateSaveCurrentPreset() =>
        SaveCurrentPresetButton.IsEnabled = _install is not null && _modsReady && PresetBox.SelectedItem is ModPreset;

    /// <summary>
    /// Updates the selected preset with the current mod list and load order.
    /// </summary>
    void SaveCurrentPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (_install is not null && PresetBox.SelectedItem is ModPreset preset && ModsReady()) SavePreset(preset);
    }

    /// <summary>
    /// Stores the full load order and enabled flags in the preset.
    /// </summary>
    void SavePreset(ModPreset preset)
    {
        preset.Mods = CurrentMods();
        _config.Save();
        Status(Tr("Preset '{1}' saved.", preset.Name));
    }

    /// <summary>
    /// Applies the chosen preset's mods and order; names those not on disk.
    /// </summary>
    void ApplyPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (PresetBox.SelectedItem is not ModPreset preset || !ModsReady()) return;
        var missing = ApplyOrder(preset.Mods.Select(p => (p.Name, p.Enabled)));
        Status(Tr("Preset '{1}' applied.", preset.Name) + NotOnDisk(missing));
    }

    /// <summary>
    /// Puts the named mods first, in this order and with these flags, and the others after them, disabled; answers the enabled names not on disk.
    /// </summary>
    /// <remarks>
    /// The dependency check is held while rows move and runs once at the end, synchronously (Arrange reads the result).
    /// </remarks>
    List<string> ApplyOrder(IEnumerable<(string Name, bool Enabled)> order)
    {
        var ordered = ResolveOrder(order, out var missing);
        InstallOrder(ordered);

        return missing;
    }

    /// <summary>
    /// Resolves a local load order without changing it so the preview matches what Apply installs.
    /// </summary>
    List<(ModRow Row, bool Enabled)> ResolveOrder(IEnumerable<(string Name, bool Enabled)> order, out List<string> missing, bool includeDisabled = false)
    {
        var byName = _mods.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var ordered = new List<(ModRow, bool)>();
        missing = [];

        foreach (var (name, enabled) in order)
        {
            if (byName.Remove(name, out var row)) ordered.Add((row, enabled));
            else if (enabled || includeDisabled) missing.Add(name);
        }

        foreach (var row in _mods)
        {
            if (byName.ContainsKey(row.Name)) ordered.Add((row, false));
        }

        return ordered;
    }

    /// <summary>
    /// Applies a resolved order while dependencies and visibility are suspended, then refreshes both once.
    /// </summary>
    void InstallOrder(List<(ModRow Row, bool Enabled)> ordered)
    {
        _checksSuspended = true;
        try
        {
            _mods.Clear();
            foreach (var (row, enabled) in ordered)
            {
                row.Enabled = enabled;
                _mods.Add(row);
            }
        }
        finally
        {
            _checksSuspended = false;
        }
        UpdateModLoadOrderNumbers();
        ShowModSort();
        ApplyModFilters();
        ShowDependencyProblems();
        ShowPortPairs();
        SaveMods();
    }

    /// <summary>
    /// " Not on disk: ..." for the missing mods, empty when none are.
    /// </summary>
    static string NotOnDisk(List<string> missing) => missing.Count > 0 ? Tr(" Not on disk: {1}.", string.Join(", ", missing)) : "";

    /// <summary>
    /// Deletes the chosen preset.
    /// </summary>
    void DeletePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (PresetBox.SelectedItem is not ModPreset preset) return;
        _config.Presets.Remove(preset);
        _config.Save();
        RefreshPresets();
        Status(Tr("Preset '{1}' deleted.", preset.Name));
    }

    #endregion

    #region Play button and version menu

    /// <summary>
    /// Play's icons: a triangle to start, a bar and a triangle for the main menu.
    /// </summary>
    static readonly Avalonia.Media.Geometry StartIcon = Avalonia.Media.Geometry.Parse("M0,0 L0,18 L15,9 Z"),
        MenuIcon = Avalonia.Media.Geometry.Parse("M0,0 H4 V18 H0 Z M7,0 L7,18 L20,9 Z");

    /// <summary>
    /// Reads the installed versions again and updates Play, the footer, the code mods' checks and the preset detection.
    /// </summary>
    void RefreshInstalled()
    {
        _installedVersions = Releases.Installed();
        ShowPlay();
        ShowFooter();
        ReadPlayTerms();
        ShowDependencyProblems();
        _ = AutoDetectPresetAsync();
    }

    /// <summary>
    /// The version picked to play (config.SelectedVersion) while it is installed; null plays the latest.
    /// </summary>
    string? PickedVersion => _installedVersions.Contains(_config.SelectedVersion ?? "") ? _config.SelectedVersion : null;

    /// <summary>
    /// The version Play starts: the picked one, else the newest installed.
    /// </summary>
    string? PlayVersion => PickedVersion ?? _installedVersions.FirstOrDefault();

    /// <summary>
    /// The latest release when it is newer than every installed version and not skipped.
    /// </summary>
    Release? NewRelease => _installedVersions.Count > 0 && LatestRelease is { } latest
        && Releases.CompareVersions(latest.Version, _installedVersions[0]) > 0
        && latest.Version != _config.SkippedVersion ? latest : null;

    /// <summary>
    /// Playing the latest, with a new release: Play is the button that installs it.
    /// </summary>
    bool UpdatePending => PickedVersion is null && NewRelease is not null;

    /// <summary>
    /// "Play latest" or "Play v0.13.0" (or "Update to v0.14.1" while UpdatePending), and the arrow's menu: Latest, then each
    /// installed version. During a download Play keeps its look and shows the progress.
    /// </summary>
    void ShowPlay()
    {
        var picked = PickedVersion;
        if (_download is null) ShowPlayText();
        _versionMenu.Items.Clear();
        _versionMenu.Items.Add(VersionItem(UpdatePending ? Tr("Latest (update to {1})", Releases.Display(LatestRelease!.Version))
            : _installedVersions.FirstOrDefault() is { } newest ? Tr("Latest ({1})", Releases.Display(newest)) : Tr("Latest"), null, picked));
        foreach (var version in _installedVersions)
            _versionMenu.Items.Add(VersionItem($"v{Releases.ParseVersion(version).Number}", version, picked));

        // Its settings are the played version's.
        if (GraphicsPage.IsVisible) ShowGraphics();

        // A skipped release stays installable from here.
        if (LatestRelease is { } latest && latest.Version == _config.SkippedVersion && !_installedVersions.Contains(latest.Version))
        {
            var item = new MenuItem { Header = Tr("Install v{1} (skipped)", latest.Version) };
            item.Click += async (_, _) =>
            {
                _config.SkippedVersion = null;
                _config.Save();
                if (_download is null) await InstallAsync(latest);
            };
            _versionMenu.Items.Add(new Separator());
            _versionMenu.Items.Add(item);
        }
    }

    /// <summary>
    /// Beside Continue, Play is "Main menu" over the version it starts.
    /// </summary>
    void ShowPlayText()
    {
        var picked = PickedVersion;
        bool pending = UpdatePending, menu = ContinueButton.IsVisible && !pending;
        string played = picked is null ? Tr(Latest) : Releases.Display(picked);
        PlayButton.Classes.Set("pending", pending);
        PlayButton.Classes.Set("paper", !menu);
        PlayButton.Classes.Set("play-secondary", menu);
        PlayVersionButton.Classes.Set("pending", pending);
        PlayIcon.IsVisible = !pending;
        PlayIcon.Data = ContinueButton.IsVisible ? MenuIcon : StartIcon;
        UpdateIcon.IsVisible = pending;
        PlayText.FontSize = ContinueButton.IsVisible ? 15 : 19;

        // Two lines in the button's one-line height.
        PlayText.LineHeight = menu ? 20 : double.NaN;
        PlaySubText.IsVisible = menu;
        PlaySubText.Text = played;
        SetText(PlayText, pending ? Tr("Update to {1}", Releases.Display(LatestRelease!.Version)) : menu ? Tr("Main menu") : Tr("Play {1}", played));
        ToolTip.SetTip(PlayButton, pending ? Tr("Download and install {1}; the arrow plays an installed version", LatestRelease!.Title)
            : PlayVersion is not { } version ? null
            : menu ? Tr("Start Meitou {1} at the main menu", version)
            : Tr("Start Meitou {1}", version));
    }

    /// <summary>
    /// Skip: the new release is no longer offered, until a newer one comes out.
    /// </summary>
    void SkipVersion_Click(object? sender, RoutedEventArgs e)
    {
        if (_download is not null || NewRelease is not { } release) return;
        _config.SkippedVersion = release.Version;
        _config.Save();
        ShowFooter();
        Status(Tr("Skipped {1}: the arrow's menu can still install it.", release.Title));
    }

    /// <summary>
    /// A version menu item: the header, a nightly's tag with its build date, and the tick on the picked one.
    /// </summary>
    MenuItem VersionItem(string header, string? version, string? picked)
    {
        object content = header;

        // A nightly wears a brass tag with its build date, and a same-day second build its number: "v0.15.1  NIGHTLY 20 OCT #2".
        if (version is not null && version.Contains("-nightly.", StringComparison.Ordinal))
        {
            var parsed = Releases.ParseVersion(version);
            var date = parsed.Nightly?.ToString(" d MMM", System.Globalization.CultureInfo.InvariantCulture)
                + (parsed.Build > 1 ? $" #{parsed.Build}" : "");
            content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10,
                Children =
                {
                    new TextBlock { Text = header },
                    new TextBlock
                    {
                        Classes = { "warn" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        Text = ("nightly" + date).ToUpperInvariant(),
                    },
                },
            };
        }
        var item = new MenuItem { Header = content, ToggleType = MenuItemToggleType.Radio, GroupName = "play", IsChecked = version == picked };
        item.Click += (_, _) => PickVersion(version);
        return item;
    }

    /// <summary>
    /// Play starts this version from now on; null: the latest installed.
    /// </summary>
    void PickVersion(string? version)
    {
        _config.SelectedVersion = version;
        _config.Save();
        ShowPlay();
        ShowReleases();
        ReadPlayTerms();
        ShowDependencyProblems();
        Status(version is null ? Tr("Play starts the latest installed version.") : Tr("Play starts Meitou {1}.", version));
    }

    /// <summary>
    /// Select: the chosen installed version becomes the one Play starts (the newest: none picked).
    /// </summary>
    void SelectVersion_Click(object? sender, RoutedEventArgs e)
    {
        if (ReleaseListBox.SelectedItem is ReleaseRow { Installed: true, Release: var release }) SelectRelease(release);
    }

    /// <summary>
    /// Makes installed <paramref name="release"/> the one Play starts (the newest: none picked).
    /// </summary>
    void SelectRelease(Release release) => PickVersion(release.Version == _installedVersions.FirstOrDefault() ? null : release.Version);

    /// <summary>
    /// The newest game release with a build for this platform, honouring the pre-release setting.
    /// </summary>
    Release? LatestRelease =>
        _allReleases.FirstOrDefault(r => r.Kind == ReleaseKind.Game && (_config.IncludePrereleases || !r.Prerelease) && r.Asset is not null);

    /// <summary>
    /// With no version installed the footer offers Install latest instead of the version box and Play; with versions installed
    /// but not the latest, an update button beside the version box installs it and selects it.
    /// </summary>
    void ShowFooter()
    {
        if (_download is not null) return;
        var installed = _installedVersions;
        var latest = LatestRelease;
        bool none = installed.Count == 0;
        PlayPanel.IsVisible = !none;
        InstallLatestButton.IsVisible = none;
        SetText(InstallLatestText, Tr("Install {1}", Tr(Latest)));
        InstallLatestButton.IsEnabled = latest is not null;
        string latestTip = latest is not null
            ? Tr("Download and install {1}", latest.Title)
            : Tr("No release with a {1} build found yet", Releases.Rid);
        ToolTip.SetTip(InstallLatestButton, latestTip);

        // Playing the latest, Play itself is the update (ShowPlay); playing a picked version, this button beside it.
        UpdateButton.IsVisible = PickedVersion is not null && NewRelease is not null;
        SkipButton.IsVisible = NewRelease is not null;
        SkipText.Text = Tr("Skip v{1}", NewRelease?.Version);
        UpdateTitle.Text = Tr("New version {1}", latest?.Version);
        SetText(UpdateHint, "Click to install");
        ToolTip.SetTip(UpdateButton, Tr("Download and install {1}", latest?.Title));
        ShowPlay();
    }

    #endregion

    #region Releases and installs

    /// <summary>
    /// The font of the download figures, so they keep their width as they count.
    /// </summary>
    static readonly Avalonia.Media.FontFamily Mono = new("Cascadia Mono, Consolas, DejaVu Sans Mono, Menlo, monospace");

    /// <summary>
    /// Install shows Installed for an installed release and Cancel during a download; Uninstall and Open folder need it installed.
    /// </summary>
    void ShowVersionButtons()
    {
        var row = ReleaseListBox.SelectedItem as ReleaseRow;
        bool installed = row?.Installed == true;
        InstallButton.Content = Tr(_download is not null ? "Cancel" : installed ? "Installed" : "Install");
        InstallButton.IsEnabled = _download is not null || (row?.Release.Asset is not null && !installed);
        UninstallButton.IsEnabled = installed && _download is null;
        UninstallOlderVersionsButton.IsEnabled = !_removingOlderVersions && _download is null && _installedVersions.Count > 1;
        OpenFolderButton.IsEnabled = installed;
        SelectVersionButton.Content = Tr(row?.Played == true ? "Selected" : "Select");
        SelectVersionButton.IsEnabled = installed && row?.Played != true;
    }

    /// <summary>
    /// At startup (updateLauncher) an installed launcher also applies its own update and restarts into it, unless turned off in Settings.
    /// </summary>
    async Task RefreshReleasesAsync(bool updateLauncher = false, bool reportUpToDate = false)
    {
        Status("Checking GitHub for releases...");
        var (list, problem) = await _releases.FetchAsync();
        _allReleases = list;
        ShowReleases();
        if (BenchmarkPage.IsVisible) BenchmarkPage.Shown();
        Status(problem ?? "");
        bool checkedOk = await ShowLauncherUpdateAsync();   // after: its "Launcher … is available" line must not be cleared
        if (reportUpToDate && problem is null && checkedOk && _launcherUpdateVersion is null)
            Status("Launcher is up to date.");
        if (updateLauncher && _config.AutoUpdateLauncher && _updater.IsInstalled && LauncherUpdateButton.IsVisible)
            await UpdateLauncherAsync();
    }

    /// <summary>
    /// Shows the game releases of the chosen tab (nightlies when offered or installed), keeping the selection while it is listed.
    /// </summary>
    void ShowReleases()
    {
        var installed = Releases.Installed();
        var selected = (ReleaseListBox.SelectedItem as ReleaseRow)?.Release.Tag;
        var rows = ReleaseRows(installed);

        ReleaseListBox.ItemsSource = rows;
        ReleaseListBox.SelectedItem = rows.FirstOrDefault(r => r.Release.Tag == selected);
        NotesEmpty.IsVisible = ReleaseListBox.SelectedItem is null;
        ReleasesEmpty.IsVisible = rows.Count == 0;
        ReleasesEmpty.Text = ReleasesEmptyText();
        VersionCount.Text = Tr("{1} releases · {2} installed", rows.Count(r => !r.Release.IsLocal), installed.Count);
        ShowVersionButtons();
        ShowFooter();
    }

    /// <summary>
    /// The Versions list's rows for the chosen tab, from the game releases listed (nightlies when offered or installed). On All a local build
    /// comes first, and the newest nightly and the newest full release are tagged.
    /// </summary>
    List<ReleaseRow> ReleaseRows(List<string> installed)
    {
        var tab = _config.VersionsTab;
        HashSet<Release> latest = tab == ReleaseTab.All ? LatestTagged() : [];
        var rows = _allReleases
            .Where(r => r.Kind == ReleaseKind.Game && (_config.IncludePrereleases || !r.Prerelease || installed.Contains(r.Version)))
            .Where(r => InTab(r, tab))
            .Select(r => new ReleaseRow(r, installed.Contains(r.Version), r.Version == PlayVersion, latest.Contains(r)))
            .ToList();

        // A build made from source and copied into versions/ is not on GitHub, nor a nightly or a full release: it is listed first on All,
        // so it can be selected.
        if (tab == ReleaseTab.All)
            rows.InsertRange(0, Releases.LocalReleases(_allReleases).Select(r => new ReleaseRow(r, true, r.Version == PlayVersion, false)));

        return rows;
    }

    /// <summary>
    /// Whether <paramref name="tab"/> lists <paramref name="release"/>: Nightly the pre-releases, Stable the full releases, All both.
    /// </summary>
    static bool InTab(Release release, ReleaseTab tab) => tab switch
    {
        ReleaseTab.Nightly => release.Prerelease,
        ReleaseTab.Stable => !release.Prerelease,
        _ => true,
    };

    /// <summary>
    /// The newest game nightly and the newest full game release with a build for this platform (the list is newest first), whether listed
    /// or not: an older installed nightly listed while nightlies are not offered is not the latest.
    /// </summary>
    HashSet<Release> LatestTagged()
    {
        var builds = _allReleases.Where(r => r.Kind == ReleaseKind.Game && r.Asset is not null).ToList();
        HashSet<Release> latest = [];
        if (builds.FirstOrDefault(r => r.Prerelease) is { } nightly) latest.Add(nightly);
        if (builds.FirstOrDefault(r => !r.Prerelease) is { } stable) latest.Add(stable);

        return latest;
    }

    /// <summary>
    /// What the empty Versions list says: no releases yet, none of the tab's kind yet, or that nightlies are listed once offered.
    /// </summary>
    string ReleasesEmptyText()
    {
        if (!_allReleases.Any(r => r.Kind == ReleaseKind.Game)) return Tr("No releases listed yet. Check for releases below.");

        return _config.VersionsTab switch
        {
            ReleaseTab.Stable => Tr("No stable release yet."),
            ReleaseTab.Nightly when _config.IncludePrereleases => Tr("No nightly build yet."),
            ReleaseTab.Nightly => Tr("Tick Nightly builds beside Play to list the nightly builds."),
            _ => Tr("Only nightly builds so far: tick Nightly builds beside Play to list them."),
        };
    }

    /// <summary>
    /// A Versions tab chosen: the list shows its releases; the choice is kept in <c>launcher.json</c>.
    /// </summary>
    void ReleaseTab_Click(object? sender, RoutedEventArgs e)
    {
        _config.VersionsTab = sender == ReleaseTabNightly ? ReleaseTab.Nightly
            : sender == ReleaseTabStable ? ReleaseTab.Stable
            : ReleaseTab.All;
        _config.Save();
        ShowReleaseTabs();
        ShowReleases();
    }

    /// <summary>
    /// Checks the Versions tab the list shows, and only it (clicking the checked one would uncheck it).
    /// </summary>
    void ShowReleaseTabs()
    {
        var tab = _config.VersionsTab;
        ReleaseTabNightly.IsChecked = tab == ReleaseTab.Nightly;
        ReleaseTabStable.IsChecked = tab == ReleaseTab.Stable;
        ReleaseTabAll.IsChecked = tab == ReleaseTab.All;
    }

    /// <summary>
    /// A release's notes as a news post, for the notes pane's Markdown view.
    /// </summary>
    static NewsPost ReleaseNotesPost(Release release) =>
        new("", release.Title, null, null, null, ReleaseNotesMarkdown(release.Notes), release.PageUrl);

    /// <summary>
    /// Fetches the releases again.
    /// </summary>
    async void RefreshReleases_Click(object? sender, RoutedEventArgs e) => await RefreshReleasesAsync();

    /// <summary>
    /// A release selected: its notes and the buttons for it.
    /// </summary>
    void ReleaseListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var release = (ReleaseListBox.SelectedItem as ReleaseRow)?.Release;
        ReleaseNotes.Content = release is null ? null : MarkdownView.Render(ReleaseNotesPost(release), _newsMedia, OpenLink);
        NotesEmpty.IsVisible = release is null;
        ShowVersionButtons();
    }

    /// <summary>
    /// A release double-clicked: an installed one is selected to play, another installed (not while a download runs). A double click
    /// beside the rows does nothing.
    /// </summary>
    async void ReleaseListBox_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not ReleaseRow row) return;

        if (row.Installed)
        {
            if (!row.Played) SelectRelease(row.Release);
            return;
        }

        if (_download is null && row.Release.Asset is not null) await InstallAsync(row.Release);
    }

    /// <summary>
    /// Release notes are Markdown, shown without what is only for the release page: its "## Download" section (how to install by hand)
    /// and GitHub's "**Full Changelog**" link.
    /// </summary>
    static string ReleaseNotesMarkdown(string markdown)
    {
        var lines = new List<string>();
        bool download = false;
        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal)) download = line.Trim() == "## Download";
            if (download || line.StartsWith("**Full Changelog**", StringComparison.Ordinal)) continue;
            lines.Add(line);
        }
        return string.Join("\n", lines).Trim();
    }

    /// <summary>
    /// Install, or Cancel while a download runs.
    /// </summary>
    async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (_download is not null)
        {
            _download.Cancel();
            return;
        }
        if (ReleaseListBox.SelectedItem is ReleaseRow { Release: var release }) await InstallAsync(release);
    }

    /// <summary>
    /// The footer's Install latest, or Cancel while a download runs.
    /// </summary>
    async void InstallLatest_Click(object? sender, RoutedEventArgs e)
    {
        if (_download is not null)
        {
            _download.Cancel();
            return;
        }
        if (LatestRelease is { } release) await InstallAsync(release);
    }

    /// <summary>
    /// The download percentage in a mono font, padded to "100%", so the footer buttons keep their width while it counts.
    /// </summary>
    void ShowProgress(double p)
    {
        var percent = $"{p,4:0%}";
        InstallLatestText.Inlines = [new Run(Tr("Installing") + " "), new Run(percent) { FontFamily = Mono }];
        UpdateHint.Inlines = [new Run(Tr("Installing") + " "), new Run(percent) { FontFamily = Mono }, new Run(" · " + Tr("click to cancel"))];
        if (PlayButton.Classes.Contains("pending"))
            PlayText.Inlines = [new Run(Tr("Installing") + " "), new Run(percent) { FontFamily = Mono }];
    }

    /// <summary>
    /// "Downloading &lt;title&gt;  12.3 / 456.7 MB · 85.2 Mbps" (MB = 10^6 bytes, Mbps = 10^6 bits a second), the figures in mono and
    /// padded so the line keeps its width; "Unpacking &lt;title&gt;..." once every byte is in.
    /// </summary>
    void ShowDownloadStatus(Release release, long done, long total, double bitsPerSecond)
    {
        if (total > 0 && done >= total)
        {
            Status(Tr("Unpacking {1}...", release.Title));
            return;
        }
        var size = total > 0 ? $"{done / 1e6,6:0.0} / {total / 1e6:0.0} MB" : $"{done / 1e6:0.0} MB";
        var speed = bitsPerSecond > 0 ? $" · {bitsPerSecond / 1e6,5:0.0} Mbps" : "";
        StatusText.Inlines = [new Run(Tr("Downloading {1}", release.Title) + "  "), new Run(size + speed) { FontFamily = Mono }];
    }

    /// <summary>
    /// Downloads and installs <paramref name="release"/>, showing the progress and speed; cancelled by the download button.
    /// </summary>
    async Task InstallAsync(Release release)
    {
        if (_removingOlderVersions) return;

        using var cts = _download = new CancellationTokenSource();
        BeginInstallView(release);

        // The speed is smoothed over half-second samples, so the shown figure doesn't flicker with every 100 ms report.
        var clock = Stopwatch.StartNew();
        double sampleTime = 0, bitsPerSecond = 0;
        long sampleBytes = 0;
        try
        {
            await _installer.InstallAsync(release, new Progress<(long Done, long Total)>(p =>
            {
                double now = clock.Elapsed.TotalSeconds;
                if (now - sampleTime >= 0.5)
                {
                    double rate = (p.Done - sampleBytes) * 8 / (now - sampleTime);
                    bitsPerSecond = bitsPerSecond == 0 ? rate : 0.7 * bitsPerSecond + 0.3 * rate;
                    (sampleTime, sampleBytes) = (now, p.Done);
                }
                double fraction = p.Total > 0 ? (double)p.Done / p.Total : 0;
                DownloadProgress.Value = StatusProgress.Value = fraction;
                ShowProgress(fraction);
                ShowDownloadStatus(release, p.Done, p.Total, bitsPerSecond);
            }), cts.Token);

            // Play starts what was just installed: as the latest, or picked when older than an installed one.
            _config.SelectedVersion = release.Version == Releases.Installed().FirstOrDefault() ? null : release.Version;
            _config.Save();
            RefreshInstalled();
            ShowReleases();
            Status(Tr("{1} installed.", release.Title));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Status(Tr("Download of {1} cancelled.", release.Title));
        }
        catch (Exception ex)
            when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
                or UnauthorizedAccessException or InvalidOperationException)
        {
            Status(Tr("Install failed: {1}", ex.Message));
        }
        finally
        {
            EndInstallView();
        }
    }

    /// <summary>
    /// Shows the download of <paramref name="release"/> starting: the cancel tips, and the progress bars at zero.
    /// </summary>
    void BeginInstallView(Release release)
    {
        ShowVersionButtons();
        ShowProgress(0);
        SkipButton.IsVisible = false;
        ToolTip.SetTip(InstallLatestButton, Tr("Cancel the download of {1}", release.Title));
        ToolTip.SetTip(UpdateButton, Tr("Cancel the download of {1}", release.Title));
        if (PlayButton.Classes.Contains("pending"))
            ToolTip.SetTip(PlayButton, Tr("Cancel the download of {1}", release.Title));
        DownloadProgress.Value = StatusProgress.Value = 0;
        DownloadProgress.IsVisible = StatusProgress.IsVisible = true;
        Status(Tr("Downloading {1}...", release.Title));
    }

    /// <summary>
    /// Clears the download: the progress bars go, the buttons and footer come back.
    /// </summary>
    void EndInstallView()
    {
        _download = null;
        DownloadProgress.IsVisible = StatusProgress.IsVisible = false;
        ShowVersionButtons();
        ShowFooter();
    }

    /// <summary>
    /// Removes the selected installed version's folder (not during a download).
    /// </summary>
    void Uninstall_Click(object? sender, RoutedEventArgs e)
    {
        if (_download is not null || ReleaseListBox.SelectedItem is not ReleaseRow { Release: var release }) return;
        var dir = Releases.VersionDirectory(release.Version);
        if (!Directory.Exists(dir))
        {
            Status(Tr("{1} is not installed.", release.Title));
            return;
        }
        if (RemoveFolder(dir) is { } problem)
        {
            Status(problem);
            return;
        }

        RefreshInstalled();
        ShowReleases();
        Status(Tr("{1} uninstalled.", release.Title));
    }

    /// <summary>
    /// Why older versions cannot be removed now; null when neither a download nor a game is running.
    /// </summary>
    string? OlderVersionsBlocked()
    {
        if (_download is not null || !LauncherUpdateButton.IsEnabled) return Tr("Wait for the download to finish first.");
        if (BenchmarkPage.Running) return Tr("A benchmark is running: cancel it on the Benchmark page first.");
        if (_running is { HasExited: false } || Releases.GameRuns()) return Tr("Close the game first.");

        return null;
    }

    /// <summary>
    /// Asks before uninstalling all but the newest installed version, regardless of the release filter or selected row.
    /// </summary>
    async void UninstallOlderVersions_Click(object? sender, RoutedEventArgs e)
    {
        if (SetupHost.IsVisible || _removingOlderVersions) return;
        if (OlderVersionsBlocked() is { } blocked)
        {
            Status(blocked);
            return;
        }

        string install = LauncherConfig.InstallDirectory;
        var versions = Releases.Installed();
        if (versions.Count < 2)
        {
            RefreshInstalled();
            ShowReleases();
            return;
        }

        if (!await ConfirmOlderVersionsAsync(versions)) return;

        if (OlderVersionsBlocked() is { } now)
        {
            Status(now);
            return;
        }
        if (install != LauncherConfig.InstallDirectory || !versions.SequenceEqual(Releases.Installed()))
        {
            RefreshInstalled();
            ShowReleases();
            Status(Tr("Installed versions changed. Try again."));
            return;
        }

        await UninstallOlderVersionsAsync(versions.Skip(1).Select(Releases.VersionDirectory).ToList());
    }

    /// <summary>
    /// Shows the retained version, deletion count and reassurance above the list of older versions.
    /// </summary>
    Task<bool> ConfirmOlderVersionsAsync(IReadOnlyList<string> versions)
    {
        var note = Wrapped(Tr("• Saves and settings stay."));
        note.FontStyle = Avalonia.Media.FontStyle.Italic;
        var summary = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                Wrapped(Tr("• Keep: {1}", versions[0])),
                Wrapped(Tr("• Versions to uninstall: {1}", versions.Count - 1)),
                note,
            },
        };
        var lines = Shortened(versions.Skip(1).ToList(), shown: 10);
        return ChooseAsync(Tr("Uninstall older versions"), [summary, Wrapped(string.Join("\n", lines))],
            [(Tr("Cancel"), false), (Tr("Uninstall"), true)], cancel: false);
    }

    /// <summary>
    /// Removes only the confirmed older folders off the UI thread, then refreshes the installed versions and reports any failures.
    /// </summary>
    async Task UninstallOlderVersionsAsync(IReadOnlyList<string> folders)
    {
        _removingOlderVersions = true;
        LauncherContent.IsEnabled = false;
        DownloadProgress.IsIndeterminate = StatusProgress.IsIndeterminate = true;
        DownloadProgress.IsVisible = StatusProgress.IsVisible = true;
        Status(Tr("Uninstalling older versions..."));
        List<string> problems;
        try
        {
            problems = await Task.Run(() => folders.Select(RemoveFolder).OfType<string>().ToList());
        }
        finally
        {
            _removingOlderVersions = false;
            LauncherContent.IsEnabled = true;
            DownloadProgress.IsVisible = StatusProgress.IsVisible = false;
            DownloadProgress.IsIndeterminate = StatusProgress.IsIndeterminate = false;
            RefreshInstalled();
            if (_config.SelectedVersion is not null && PickedVersion is null)
            {
                _config.SelectedVersion = null;
                _config.Save();
            }
            ShowReleases();
        }

        Status(Tr("Uninstalled versions: {1}.", folders.Count - problems.Count));
        await ShowNotRemovedAsync(Shortened(problems, shown: 10));
    }

    /// <summary>
    /// Asks whether to remove the Intel games on Apple silicon (<see cref="Releases.IntelGames"/>), which this launcher never starts. Nothing is
    /// remembered: kept, they are asked about again at the next start.
    /// </summary>
    async Task OfferIntelRemovalAsync()
    {
        // An Intel launcher leaves the question to the ARM build its next update makes of it.
        if (Releases.OwnChannel != Releases.Channel) return;

        // One of them may still run, started before the launcher changed, and macOS would delete its files under it.
        var games = Releases.IntelGames();
        if (games.Count == 0 || Releases.GameRuns()) return;

        long bytes = await Task.Run(() => DataMove.Bytes(games));
        if (SetupHost.IsVisible) return;   // the first-start dialog, or a question opened meanwhile

        var lines = Shortened([.. games.Select(game => Path.GetFileName(game))], shown: 10);
        lines.Add("");
        lines.Add(Tr("The launcher now uses the Apple silicon builds on this Mac and no longer starts these Intel ones. Removing them frees {1}; "
            + "saves and settings stay.", DataMove.Size(bytes)));
        if (!await AskAsync(Tr("Remove the old Intel builds of Meitou?"), string.Join("\n", lines), Tr("Remove"), Tr("Keep"))) return;

        await ShowNotRemovedAsync(await Task.Run(() => games.Select(RemoveFolder).OfType<string>().ToList()));
    }

    /// <summary>
    /// Deletes a version's folder <paramref name="dir"/>; the reason when it could not, else null.
    /// </summary>
    static string? RemoveFolder(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Tr("Could not remove {1}: {2}", dir, ex.Message);
        }
    }

    /// <summary>
    /// Opens the selected version's folder; says so when it is not installed.
    /// </summary>
    async void OpenVersionFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (ReleaseListBox.SelectedItem is not ReleaseRow { Release: var release }) return;
        var dir = Releases.VersionDirectory(release.Version);
        if (!Directory.Exists(dir))
        {
            Status(Tr("{1} is not installed.", release.Title));
            return;
        }
        await FileManager.OpenFolderAsync(this, dir);
    }

    /// <summary>
    /// Opens the selected release's GitHub page.
    /// </summary>
    async void OpenReleasePage_Click(object? sender, RoutedEventArgs e)
    {
        if (ReleaseListBox.SelectedItem is ReleaseRow row)
            await this.Launcher.LaunchUriAsync(new Uri(row.Release.PageUrl));
    }

    #endregion

    #region Launcher updates

    /// <summary>
    /// Installed by its Setup or AppImage: Velopack finds, downloads and applies the update. Run from anywhere else (a build, a copied
    /// folder): the newest launcher-v* release's page. Returns false when the update check throws.
    /// </summary>
    async Task<bool> ShowLauncherUpdateAsync()
    {
        string? version;
        if (_updater.IsInstalled)
        {
            try
            {
                version = await _updater.CheckAsync();
            }
            catch (Exception ex)
            {
                LauncherAbout.Text = Tr("Version {1}. The update check failed: {2}", LauncherVersion, ex.Message);
                return false;
            }
            ShowLauncherAbout();
            LauncherUpdateButton.Tag = null;
        }
        else
        {
            var page = _allReleases.Where(r => r.Kind == ReleaseKind.Launcher && (_config.IncludePrereleases || !r.Prerelease))
                .FirstOrDefault(r => Version.TryParse(r.Version.Split('-')[0], out var v) && v > Version.Parse(LauncherVersion));
            version = page?.Version;
            LauncherUpdateButton.Tag = page?.PageUrl;
        }
        LauncherUpdateButton.IsVisible = version is not null;
        _launcherUpdateVersion = version;
        LauncherUpdateButton.Content = Tr(_updater.IsInstalled ? "Update to {1}" : "Get launcher {1}", version);
        TitleLauncherUpdateButton.IsVisible = version is not null;
        TitleLauncherUpdateText.Text = Tr(_updater.IsInstalled ? "Update launcher to {1}" : "Get launcher {1}", version);
        string updateTip = _updater.IsInstalled ? "Download the new launcher and restart into it" : "Open the launcher's release page";
        ToolTip.SetTip(TitleLauncherUpdateButton, updateTip);
        if (version is not null) Status(Tr("Launcher {1} is available.", version));
        return true;
    }

    /// <summary>
    /// Manually checks GitHub for newer game and launcher releases from Settings.
    /// </summary>
    async void CheckUpdates_Click(object? sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        try
        {
            await RefreshReleasesAsync(reportUpToDate: true);
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Saves whether the game starts as Kenshi on Steam.
    /// </summary>
    void Steam_Click(object? sender, RoutedEventArgs e)
    {
        _config.LaunchAsSteamKenshi = SteamBox.IsChecked == true;
        _config.Save();
    }

    /// <summary>
    /// Applies a launcher-only multiplier on top of the desktop DPI.
    /// </summary>
    void SetLauncherScale(int percent)
    {
        _config.LauncherScale = Math.Clamp(percent, 75, 150);
        double factor = _config.LauncherScale / 100d;
        LauncherContent.LayoutTransform = new Avalonia.Media.ScaleTransform(factor, factor);
        ScaleValue.Text = _config.LauncherScale + "%";
    }

    /// <summary>
    /// Adjusts the live preview and remembers it across launches.
    /// </summary>
    void Scale_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string tag } || !int.TryParse(tag, out int step)) return;

        SetLauncherScale(step == 0 ? 100 : _config.LauncherScale + step);
        _config.Save();
    }

    /// <summary>
    /// Restores the default even when the Settings page no longer fits.
    /// </summary>
    void ResetScale(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.D0 or Key.NumPad0) || e.KeyModifiers != KeyModifiers.Control) return;

        SetLauncherScale(100);
        _config.Save();
        e.Handled = true;
    }

    /// <summary>
    /// Saves whether the launcher updates itself at startup.
    /// </summary>
    void AutoUpdate_Click(object? sender, RoutedEventArgs e)
    {
        _config.AutoUpdateLauncher = AutoUpdateBox.IsChecked == true;
        _config.Save();
    }

    /// <summary>
    /// The launcher update button: opens the release page when the launcher cannot update itself, else updates.
    /// </summary>
    async void LauncherUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (LauncherUpdateButton.Tag is string url)
        {
            await this.Launcher.LaunchUriAsync(new Uri(url));
            return;
        }
        await UpdateLauncherAsync();
    }

    /// <summary>
    /// Downloads and applies the launcher update, showing the progress, and restarts into it; says why when it fails.
    /// </summary>
    async Task UpdateLauncherAsync()
    {
        if (_removingOlderVersions) return;

        LauncherUpdateButton.IsEnabled = TitleLauncherUpdateButton.IsEnabled = CheckUpdatesButton.IsEnabled = false;
        try
        {
            StatusProgress.Value = 0;
            StatusProgress.IsVisible = true;
            await _updater.UpdateAndRestartAsync(ShowLauncherUpdateProgress, CancellationToken.None);
        }
        catch (Exception ex)
        {
            StatusProgress.IsVisible = false;
            Status(Tr("Launcher update failed: {1}", ex.Message));
            LauncherUpdateButton.IsEnabled = TitleLauncherUpdateButton.IsEnabled = CheckUpdatesButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// The launcher update's download progress (<paramref name="p"/> percent), shown on the UI thread.
    /// </summary>
    void ShowLauncherUpdateProgress(int p)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Status(Tr("Updating the launcher: {1}%", p));
            StatusProgress.Value = p / 100.0;
        });
    }

    #endregion

    #region Play

    /// <summary>
    /// Play: installs the latest (or cancels its download) while an update is pending, else starts the game (<see cref="StartGame"/>).
    /// </summary>
    async void Play_Click(object? sender, RoutedEventArgs e)
    {
        // As the update button: install the latest, or cancel its download.
        if (PlayButton.Classes.Contains("pending"))
        {
            InstallLatest_Click(sender, e);
            return;
        }
        await StartGame(continueSave: false);
    }

    /// <summary>
    /// Starts the played version with the newest save for Continue or the server's advertised order for Join.
    /// </summary>
    async Task StartGame(bool continueSave, JoinTarget? join = null, string[]? launchMods = null)
    {
        if (_removingOlderVersions) return;

        if (_install is null)
        {
            Status("Set the Kenshi folder first (Settings).");
            return;
        }
        if (FindPlayedGame() is not (string exe, string version)) return;

        if (BenchmarkPage.Running)
        {
            Status("A benchmark is running: cancel it on the Benchmark page first.");
            return;
        }

        // A second game would share meitou.user.json and the mod list with the first; whichever closes last overwrites the other's.
        if (_running is { HasExited: false })
        {
            Status("Meitou is already running: close it before starting it again.");
            return;
        }

        SaveModSlot? save = null;
        if (continueSave)
        {
            save = await ContinueTarget(_install);
            if (save is null) return;
        }

        if (launchMods is not null && !await ConfirmCodeMods(launchMods)) return;
        if (_removingOlderVersions || _running is { HasExited: false }) return;
        if (!TryWriteLaunchMods(launchMods, out var modsPath)) return;

        if (!SaveMods()) return;
        if (_graphicsSave?.IsEnabled == true) SaveGame();

        LaunchGame(exe, version, save, join, modsPath);
    }

    /// <summary>
    /// Starts the selected build with the chosen save or server and its load order.
    /// </summary>
    void LaunchGame(string exe, string version, SaveModSlot? save, JoinTarget? join, string? modsPath)
    {
        if (_install is null) return;

        var start = GameStartInfo(exe, _install);
        var steamAppIdFiles = SteamAppIdFiles.SetUp(start, exe, _install, _config.LaunchAsSteamKenshi);
        if (!SetUpRenderer(start, steamAppIdFiles, out string? renderer)) return;
        AddArguments(start, renderer, save, join, modsPath);

        string started = Tr("Meitou {1} started.", version);
        if (save is not null) started += Tr(" Continuing '{1}'.", save.Name);
        if (join is { } target) started += Tr(" Joining {1}.", target.ConnectValue);
        Launch(start, exe, version, started, steamAppIdFiles);
        if (_running is not { HasExited: false }) return;

        if (save is not null)
        {
            _config.LastContinueUtc = DateTime.UtcNow;
            _config.Save();
        }

        if (join is { IsLobby: false } direct) ServersPage.RememberServer(direct.HostAndPort);
    }

    /// <summary>
    /// The game Play starts and its version; null, with the reason in the status, when there is none.
    /// </summary>
    (string Exe, string Version)? FindPlayedGame()
    {
#if DEBUG
        if (DebugGame.Find() is { } development) return (development, "Debug build");
#endif
        if (PlayVersion is not { } version)
        {
            Status("Install a version first (Versions).");
            return null;
        }
        if (Releases.FindGame(Releases.VersionDirectory(version)) is { } exe) return (exe, version);
        Status(Tr("Meitou {1} is not installed any more.", version));
        return null;
    }

    /// <summary>
    /// The game's start: the executable run from the data folder (its settings file shared by every version; MEITOU_DATA_DIR, inherited from
    /// <see cref="Meitou.Content.DataFolder.Use"/>, names it too), the install in KENSHI_PATH, the Metal memory budget variable removed (the
    /// launcher's setting passes it).
    /// </summary>
    static ProcessStartInfo GameStartInfo(string exe, GameInstall gameInstall)
    {
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = LauncherConfig.DataDirectory,
            UseShellExecute = false,
#if DEBUG
            RedirectStandardOutput = true,
            RedirectStandardError = true,
#endif
        };
        start.Environment[GameInstall.EnvironmentVariable] = gameInstall.Root;

        start.Environment.Remove("MEITOU_METAL_GPU_BUDGET_MB");
        return start;
    }

    /// <summary>
    /// macOS: the renderer to pass and its environment; false (a dialog says why, the app ID files removed) when it cannot start.
    /// </summary>
    bool SetUpRenderer(ProcessStartInfo start, List<string> steamAppIdFiles, out string? renderer)
    {
        renderer = null;
        if (!OperatingSystem.IsMacOS()) return true;

        var schema = PlaySchema().Schema;
        renderer = PlayRenderer(schema);
        if (renderer == MacSupport.Metal)
        {
            start.Environment.Remove("DYLD_LIBRARY_PATH");
            if (_config.MetalMemoryBudget > 0)
                start.Environment["MEITOU_METAL_GPU_BUDGET_MB"] = _config.MetalMemoryBudget.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        if (MacSupport.AddVulkanEnvironment(start.Environment)) return true;

        SteamAppIdFiles.RemoveAll(steamAppIdFiles);
        _ = ExplainMissingVulkanAsync(schema);
        return false;
    }

    /// <summary>
    /// macOS: says in a dialog that MoltenVK or the Vulkan loader is missing, and copies Homebrew's command for them when asked to.
    /// </summary>
    async Task ExplainMissingVulkanAsync(SettingsSchema? schema)
    {
        string text = MacSupport.AppleSilicon && !MacSupport.HasMetal(schema)
            ? Tr("This Meitou version has no Metal renderer and no Vulkan loader; install a newer version or MoltenVK.")
            : MacSupport.VulkanMissing;
        if (await AskAsync(Tr("Meitou needs MoltenVK"), text, Tr("Copy command"), Tr("Close")))
            await CopyTextToClipboardAsync(MacSupport.InstallVulkanCommand, Tr("Copied to the clipboard."));
    }

    /// <summary>
    /// The launch arguments, then the renderer, the save to load and the join.
    /// </summary>
    void AddArguments(ProcessStartInfo start, string? renderer, SaveModSlot? save, JoinTarget? join, string? modsPath)
    {
        foreach (var arg in SplitArguments(_config.LaunchArguments)) start.ArgumentList.Add(arg);

        if (modsPath is not null)
        {
            start.ArgumentList.Add("--mods-cfg");
            start.ArgumentList.Add(modsPath);
        }

        if (renderer is not null)
        {
            // The Launch arguments' own --renderer when they have one (PlayRenderer), which the game then reads twice.
            start.ArgumentList.Add("--renderer");
            start.ArgumentList.Add(renderer);
        }
        if (save is not null)
        {
            start.ArgumentList.Add("--load");
            start.ArgumentList.Add(save.Folder);
        }
        if (join is { } target)
        {
            start.ArgumentList.Add(JoinParser.ConnectSwitch);
            start.ArgumentList.Add(target.ConnectValue);
        }
    }

    /// <summary>
    /// Starts the game process, says so and watches its exit; the Steam App ID files are removed when it cannot start.
    /// </summary>
    void Launch(ProcessStartInfo start, string exe, string version, string started, List<string> steamAppIdFiles)
    {
        try
        {
            string log = Path.Combine(Path.GetDirectoryName(exe)!, "log.txt");
            DateTime? logBefore = GameExit.LogWriteTime(log);
            var game = Process.Start(start);
            _running = game;
            Status(started);
            if (game is null)
            {
                SteamAppIdFiles.RemoveAll(steamAppIdFiles);
                return;
            }
#if DEBUG
            DebugGame.ForwardOutput(game);
#endif
            if (GraphicsPage.IsVisible) ShowGraphics();   // the note that the game saves over changes made here
            WatchExit(game, version, exe, log, logBefore, steamAppIdFiles);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            SteamAppIdFiles.RemoveAll(steamAppIdFiles);
            Status(Tr("Could not start Meitou {1}: {2}", version, ex.Message));
        }
    }

    /// <summary>
    /// The game's window is all a player sees of it, so a crash (above all one before the window opens) is reported here.
    /// </summary>
    void WatchExit(Process game, string version, string exe, string log, DateTime? logBefore, List<string> steamAppIdFiles)
    {
        game.EnableRaisingEvents = true;
        game.Exited += (_, _) =>
        {
            int code = game.ExitCode;
            Dispatcher.UIThread.Post(() =>
            {
                // On the UI thread, as Play: a game started since then has taken these files over and removes them itself.
                if (_running == game) SteamAppIdFiles.RemoveAll(steamAppIdFiles);
                if (code != 0) ShowFailedExit(code, version, exe, GameExit.WroteLog(log, logBefore) ? log : null);
                _ = RefreshContinueAsync();

                // The game saved its settings as it closed: the page shows them, and a change made here must not write the older ones back (#3491).
                if (GraphicsPage.IsVisible) ShowGraphics();
            });
        };
    }

    /// <summary>
    /// Says that the game stopped with an error and where its <paramref name="log"/> is (null when it wrote none); a dialog says what to do when
    /// Windows lacks an update (<see cref="GameExit"/>), unless another question is open.
    /// </summary>
    void ShowFailedExit(int code, string version, string exe, string? log)
    {
        if (log is not null)
        {
            Status(Tr("Meitou {1} stopped with an error (exit code {2}); its log is {3}", version, code, log));
            return;
        }

        Status(Tr("Meitou {1} stopped with an error (exit code {2}) before it could write a log", version, code));
        if (GameExit.WindowsLacksUpdate(code, exe) && !SetupHost.IsVisible) _ = ExplainMissingUpdateAsync();
    }

    /// <summary>
    /// The dialog for a Windows without an update the game needs (<see cref="GameExit.WindowsAdvice"/>), with a button that opens Windows Update.
    /// </summary>
    async Task ExplainMissingUpdateAsync()
    {
        if (await AskAsync(Tr("Meitou could not start"), GameExit.WindowsAdvice, Tr("Open Windows Update"), Tr("Close")))
            await this.Launcher.LaunchUriAsync(new Uri("ms-settings:windowsupdate"));
    }

    /// <summary>
    /// Space-separated, with double quotes around arguments that contain spaces.
    /// </summary>
    static IEnumerable<string> SplitArguments(string text)
    {
        var current = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) yield return current.ToString();
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any) yield return current.ToString();
    }

    #endregion
}
