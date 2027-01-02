using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Threading;
using Meitou.Localisation;
using Meitou.Settings;

namespace Meitou.Launcher;

/// <summary>
/// The Graphics page: the settings the version Play starts describes in its settings-schema.json, written to the game's meitou.user.json
/// (GameSettings). Nothing about the settings is known here: renamed or new ones come with the release.
/// </summary>
public sealed partial class MainWindow
{
    #region Page

    /// <summary>
    /// The width of a row's gutter (the feature chevron's column), in pixels.
    /// </summary>
    const double GutterWidth = 18;

    /// <summary>
    /// The width of a row's control column, and of a drop-down in it, in pixels.
    /// </summary>
    const double ControlWidth = 264, DropDownWidth = 190;

    /// <summary>
    /// The game's settings file as last loaded (<see cref="ShowGraphics"/> loads it again).
    /// </summary>
    GameSettings _game = GameSettings.Load();

    /// <summary>
    /// The game process Play started, null before; the page is locked while it has not exited.
    /// </summary>
    Process? _running;

    /// <summary>
    /// The schema version of the shown page, written with the settings.
    /// </summary>
    int _schemaVersion;

    /// <summary>
    /// The renderer Play would start the game with (<c>vulkan</c> or <c>metal</c>), which decides the settings of one renderer that are shown.
    /// </summary>
    string _graphicsRenderer = MacSupport.Vulkan;

    /// <summary>
    /// The Graphics tab shown (a section's name).
    /// </summary>
    string _graphicsTab = "";

    /// <summary>
    /// Current search query in the Graphics page's pinned search box.
    /// </summary>
    string _graphicsSearch = "";

    /// <summary>
    /// Active schema rendered on the Graphics page, used when switching tabs or filtering without rebuilding the pinned top deck.
    /// </summary>
    SettingsSchema? _graphicsSchema;

    /// <summary>
    /// Pinned tab strip border, hidden while searching across all tabs.
    /// </summary>
    Border? _graphicsTabsBar;

    /// <summary>
    /// Compact banner shown in place of the tab strip while searching across all tabs.
    /// </summary>
    Border? _graphicsSearchBar;

    /// <summary>
    /// Result count label inside <see cref="_graphicsSearchBar"/>.
    /// </summary>
    TextBlock? _graphicsSearchStatus;

    /// <summary>
    /// Updates every section tab's modified-dot indicator whenever a setting changes.
    /// </summary>
    readonly List<Action> _tabMarks = [];

    /// <summary>
    /// Every setting the schema describes, by key (the look row counts and saves through them).
    /// </summary>
    Dictionary<string, SettingDescription> _settingByKey = [];

    /// <summary>
    /// Whether the active visual style is Faithful (hiding Meitou-only effects and showing only base-game settings).
    /// </summary>
    bool _faithfulMode;

    /// <summary>
    /// Setting keys hidden while <see cref="_faithfulMode"/> is true (Meitou-only switches, capped-off features and their dependent sliders).
    /// </summary>
    readonly HashSet<string> _faithfulHidden = new(StringComparer.Ordinal);

    /// <summary>
    /// Upper option cap per choice key while <see cref="_faithfulMode"/> is true (e.g. Sun shadows capped at 1 = Faithful cascades).
    /// </summary>
    readonly Dictionary<string, int> _faithfulCaps = new(StringComparer.Ordinal);

    /// <summary>
    /// The features the player opened (by title), kept while the page is shown again.
    /// </summary>
    readonly HashSet<string> _openGroups = [];

    /// <summary>
    /// The shown tab's rows: what marks each one changed, and what puts each control back to the saved value (after a feature's Reset).
    /// </summary>
    readonly List<Action> _rowMarks = [], _rowShows = [];

    /// <summary>
    /// The shown tab's features: each opens (true) or shuts one.
    /// </summary>
    readonly List<Action<bool>> _folds = [];

    /// <summary>
    /// A feature header's key to the settings folded under it: its row is marked, and resets, for them too.
    /// </summary>
    readonly Dictionary<string, List<SettingDescription>> _featureMembers = [];

    /// <summary>
    /// Where the version Play starts keeps its <c>settings-schema.json</c> (beside its executable, which may lack it); null with none installed.
    /// </summary>
    string? PlaySchemaPath() => PlayVersion is { } version && Releases.FindGame(Releases.VersionDirectory(version)) is { } exe
        ? Path.Combine(Path.GetDirectoryName(exe)!, SettingsSchema.FileName)
        : null;

    /// <summary>
    /// The schema of the version Play starts, and why there is none.
    /// </summary>
    (SettingsSchema? Schema, string? Problem) PlaySchema()
    {
        if (PlayVersion is not { } version)
            return (null, "Install a version first (Versions): its settings are shown here.");
        if (PlaySchemaPath() is not { } path)
            return (null, $"Meitou {version} is not installed any more.");
        if (SettingsSchema.Read(path) is { } schema) return (schema, null);
        return (null, File.Exists(path)
            ? $"Meitou {version} describes its settings in a newer way than this launcher reads: update the launcher (Settings)."
            : $"Meitou {version} is older than the Graphics page: change its settings in the game's Tab panel, or play a newer version.");
    }

    /// <summary>
    /// The Graphics page made again from the settings file and the schema of the version Play starts (a pending save written first).
    /// </summary>
    void ShowGraphics()
    {
        if (_graphicsSave?.IsEnabled == true) SaveGame();
        _game = GameSettings.Load();
        GraphicsTopHost.Children.Clear();
        GraphicsPanel.Children.Clear();
        _tabMarks.Clear();
        _graphicsSchema = null;
        _graphicsTabsBar = null;
        _graphicsSearchBar = null;
        _graphicsSearchStatus = null;
        GraphicsCollapse.IsVisible = GraphicsExpand.IsVisible = false;
        ResetGraphicsButtonState(visible: false, enabled: false);
        ShowSettingsFile();

        var (schema, missing) = PlaySchema();
        if (schema is null)
        {
            GraphicsPanel.Children.Add(new TextBlock
            {
                Classes = { "empty" }, Text = missing, Margin = new(16, 48),
            });
            LauncherText.TranslateTree(GraphicsTopHost, _originalUiText);
            LauncherText.TranslateTree(GraphicsPanel, _originalUiText);
            return;
        }

        _graphicsSchema = schema;
        _schemaVersion = schema.SettingsVersion;
        _graphicsRenderer = PlayRenderer(schema);
        string? locked = Locked(schema);
        ShowGraphicsNotes(locked);
        BuildGraphicsDeck(schema, locked);
        ResetGraphicsButtonState(visible: true, enabled: locked is null || OlderLayout(schema));
        LauncherText.TranslateTree(GraphicsTopHost, _originalUiText);
        LauncherText.TranslateTree(GraphicsPanel, _originalUiText);
    }

    /// <summary>
    /// Resets the header Reset graphics button's two-click state and visibility.
    /// </summary>
    void ResetGraphicsButtonState(bool visible, bool enabled)
    {
        GraphicsResetButton.Tag = null;
        GraphicsResetButton.Content = Tr("Reset graphics");
        GraphicsResetButton.IsVisible = visible;
        GraphicsResetButton.IsEnabled = enabled;
    }

    /// <summary>
    /// Header Reset graphics button: two clicks reset every graphics setting back to defaults.
    /// </summary>
    void OnResetGraphics(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (GraphicsResetButton.Tag is null)
        {
            GraphicsResetButton.Tag = true;
            GraphicsResetButton.Content = Tr("Click again");
            return;
        }

        _game.ResetGraphics(_presets?.Key, _looks?.FaithfulKey, _looks?.PresetKey);

        // The default preset is saved, not left out: a game with neither graphics nor a preset saved takes the hardware's at its next start
        // (Program.ChooseFirstPreset), which is Detect's job here, not Reset's.
        if (_presets is { Default.Length: > 0 } presets) _game.Set(presets.Key, presets.Default);

        SaveGame();
        ShowGraphics();
    }

    /// <summary>
    /// The renderer Play starts <paramref name="schema"/>'s release with, whose settings the page shows.
    /// </summary>
    string PlayRenderer(SettingsSchema? schema) => MacSupport.Renderer(SplitArguments(_config.LaunchArguments), schema);

    /// <summary>
    /// The settings file's name over the page (its path in the tooltip), and a note while the game has not written it yet.
    /// </summary>
    void ShowSettingsFile()
    {
        bool found = _game.Version is not null;
        GraphicsFileText.Text = found ? GameSettings.FileName : Tr("No {1} found", GameSettings.FileName);
        ToolTip.SetTip(GraphicsFileText, GameSettings.FilePath);
        if (!found)
        {
            GraphicsTopHost.Children.Add(new Border
            {
                Classes = { "warm-well" },
                Padding = new(10, 6),
                Child = new TextBlock
                {
                    Classes = { "desc" },
                    Text = $"No {GameSettings.FileName} in {LauncherConfig.DataDirectory} yet: the game writes it when it first saves its settings "
                        + "(started with Play), and a change here creates it. Until then the game uses its defaults.",
                },
            });
        }
    }

    /// <summary>
    /// The warnings over the settings: why they are <paramref name="locked"/>, the game running, launch arguments that override them.
    /// </summary>
    void ShowGraphicsNotes(string? locked)
    {
        var notes = new List<string>();
        if (locked is not null) notes.Add(locked);
        if (_running is { HasExited: false })
            notes.Add("The game is running: it saves its settings when it closes, over changes made here.");
        if (SplitArguments(_config.LaunchArguments).Contains("--low-end"))
            notes.Add("The launch arguments have --low-end: the game ignores the graphics sliders while it is set.");
        if (SplitArguments(_config.LaunchArguments).Contains("--benchmark-baseline"))
            notes.Add("The launch arguments have --benchmark-baseline: the game ignores the graphics sliders while it is set.");
        if (notes.Count == 0) return;

        var stack = new StackPanel { Spacing = 3 };
        foreach (var note in notes)
        {
            stack.Children.Add(new TextBlock
            {
                Classes = { "warn" }, Text = note, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            });
        }

        GraphicsTopHost.Children.Add(new Border
        {
            Classes = { "warm-well" },
            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#66c4a062")),
            Padding = new(8, 4),
            Child = stack,
        });
    }

    /// <summary>
    /// Builds the pinned Look/Quality/Search deck and section tabs in <c>GraphicsTopHost</c>, then fills <c>GraphicsPanel</c> inside the
    /// recessed scroll well.
    /// </summary>
    void BuildGraphicsDeck(SettingsSchema schema, string? locked)
    {
        bool unlocked = locked is null;
        GraphicsPanel.IsEnabled = unlocked;
        _presets = schema.Presets is { Names.Count: > 0, Key.Length: > 0 } p ? p : null;
        _presetBox = null;
        ReadSettings(schema);

        var bar = LookBar(unlocked);
        GraphicsTopHost.Children.Add(bar);
        AddPinnedSectionTabs(schema);
        RefreshGraphicsContent();
    }

    /// <summary>
    /// Pinned underlined section tabs with modified-look indicator dots, plus a compact search-results bar swapped in while searching.
    /// </summary>
    void AddPinnedSectionTabs(SettingsSchema schema)
    {
        var sections = schema.Sections.Where(section => section.Settings.Any(Shown)).ToList();
        if (sections.Count == 0) return;

        var active = sections.FirstOrDefault(x => x.Name == _graphicsTab) ?? sections[0];
        _graphicsTab = active.Name;

        var tabs = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var each in sections)
        {
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new(3),
                Background = MarkdownView.Brush("BrassLight"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(5, 1, 0, 0),
                IsVisible = false,
            };
            void UpdateDot() => dot.IsVisible = each.Settings.Any(s => Shown(s) && Changed(s));
            _tabMarks.Add(UpdateDot);
            UpdateDot();

            var labelStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new TextBlock { Text = Tr(ShortName(each.Name)), VerticalAlignment = VerticalAlignment.Center }, dot },
            };
            var tab = new ToggleButton { Classes = { "underline-tab" }, Content = labelStack, IsChecked = each == active };
            tab.Click += (_, _) =>
            {
                _graphicsTab = each.Name;
                foreach (var other in tabs.Children.OfType<ToggleButton>()) other.IsChecked = other == tab;
                RefreshGraphicsContent();
            };
            tabs.Children.Add(tab);
        }

        _graphicsTabsBar = new Border { Classes = { "tab-rule" }, Child = tabs };
        GraphicsTopHost.Children.Add(_graphicsTabsBar);

        _graphicsSearchStatus = new TextBlock { Classes = { "desc" }, VerticalAlignment = VerticalAlignment.Center };
        var clearLink = new Button { Classes = { "link" }, Content = Tr("Clear"), VerticalAlignment = VerticalAlignment.Center };
        clearLink.Click += (_, _) =>
        {
            _graphicsSearch = "";
            ShowGraphics();
        };
        DockPanel.SetDock(clearLink, Dock.Right);
        var searchDock = new DockPanel { Children = { clearLink, _graphicsSearchStatus } };
        _graphicsSearchBar = new Border
        {
            Classes = { "tab-rule" },
            Padding = new(4, 2, 4, 6),
            IsVisible = false,
            Child = searchDock,
        };
        GraphicsTopHost.Children.Add(_graphicsSearchBar);
    }

    /// <summary>
    /// Renders either the active section tab or global search results into <c>GraphicsPanel</c> and resets scroll to top.
    /// </summary>
    void RefreshGraphicsContent()
    {
        if (_graphicsSchema is not { } schema) return;

        string query = _graphicsSearch.Trim();
        bool searching = query.Length > 0;
        if (_graphicsTabsBar is not null) _graphicsTabsBar.IsVisible = !searching;
        if (_graphicsSearchBar is not null) _graphicsSearchBar.IsVisible = searching;

        if (searching) FillSearchResults(GraphicsPanel, schema, query);
        else
        {
            var sections = schema.Sections.Where(section => section.Settings.Any(Shown)).ToList();
            var active = sections.FirstOrDefault(x => x.Name == _graphicsTab) ?? sections.FirstOrDefault();
            if (active is not null) FillSection(GraphicsPanel, active);
        }

        GraphicsScroll.Offset = default;
    }

    /// <summary>
    /// Searches all shown settings across every section and renders matching cards grouped under compact section headers.
    /// </summary>
    void FillSearchResults(StackPanel content, SettingsSchema schema, string query)
    {
        content.Children.Clear();
        _rowMarks.Clear();
        _rowShows.Clear();
        _featureMembers.Clear();
        _folds.Clear();

        int matchedCount = 0;
        foreach (var section in schema.Sections)
        {
            var visible = section.Settings.Where(Shown).ToList();
            if (visible.Count == 0) continue;

            var groups = section.Groups ?? [];
            bool sectionMatches = MatchesQuery(section.Name, query);
            var matchedCards = new List<Control>();
            var doneGroups = new HashSet<SettingsGroup>();

            foreach (var g in groups.Where(g => g.Header is not null))
            {
                var candidates = g.Members.Select(key => visible.FirstOrDefault(x => x.Key == key));
                _featureMembers[g.Header!] = [.. candidates.OfType<SettingDescription>()];
            }

            foreach (var s in visible)
            {
                var group = groups.FirstOrDefault(g => g.Header == s.Key || g.Members.Contains(s.Key));
                bool promoted = group is { Header: { } h } && !visible.Any(x => x.Key == h);
                if (group is null || promoted)
                {
                    if (!sectionMatches && !MatchesSetting(s, query)) continue;
                    matchedCards.Add(Card(new DockPanel { Children = { Gutter(null), SettingRow(s) } }, feature: false));
                    matchedCount++;
                }
                else if (doneGroups.Add(group))
                {
                    var header = visible.FirstOrDefault(x => x.Key == group.Header);
                    var members = group.Members.Select(key => visible.FirstOrDefault(x => x.Key == key)).OfType<SettingDescription>().ToList();
                    bool groupHit = sectionMatches
                        || MatchesQuery(group.Title, query)
                        || MatchesQuery(group.Description, query)
                        || header is not null && MatchesSetting(header, query)
                        || members.Any(m => MatchesSetting(m, query));
                    if (!groupHit) continue;

                    matchedCards.Add(GroupRows(group, section, forceOpen: true));
                    matchedCount += (header is not null ? 1 : 0) + members.Count;
                }
            }

            if (matchedCards.Count == 0) continue;

            content.Children.Add(Section(section.Name));
            foreach (var card in matchedCards) content.Children.Add(card);
        }

        if (_graphicsSearchStatus is not null)
        {
            _graphicsSearchStatus.Text = matchedCount == 0
                ? Tr("No setting matches the search.")
                : Tr("Showing {1} matching settings across all tabs", matchedCount);
        }

        if (matchedCount == 0)
        {
            content.Children.Add(new TextBlock
            {
                Classes = { "empty" },
                Text = Tr("No setting matches the search."),
                Margin = new(16, 48),
            });
        }

        GraphicsCollapse.IsVisible = GraphicsExpand.IsVisible = _folds.Count > 0;
        LauncherText.TranslateTree(content, _originalUiText);
    }

    /// <summary>
    /// Whether <paramref name="s"/> matches <paramref name="query"/> in its English or translated name or description.
    /// </summary>
    static bool MatchesSetting(SettingDescription s, string query) =>
        MatchesQuery(s.Name, query) || MatchesQuery(s.Description, query);

    /// <summary>
    /// Case-insensitive match against <paramref name="text"/> or its translation.
    /// </summary>
    static bool MatchesQuery(string text, string query) =>
        text.Length > 0
        && (text.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Tr(text).Contains(query, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A section's name on its tab, as the game shortens it: "Water &amp; reflections" is "Water".
    /// </summary>
    static string ShortName(string name) => name.Split(" & ")[0];

    /// <summary>
    /// The settings and the looks <paramref name="schema"/> describes, and the Faithful-mode visibility/cap tables derived from <c>looks</c>.
    /// </summary>
    void ReadSettings(SettingsSchema schema)
    {
        _settingByKey = schema.Sections.SelectMany(x => x.Settings).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First());
        _looks = schema.Looks is { Presets.Count: > 0, FaithfulKey.Length: > 0, PresetKey.Length: > 0 } l ? l : null;
        _faithfulMode = _looks is { } look && IsFaithful(look);
        BuildFaithfulFilters(schema);
    }

    /// <summary>
    /// Computes which settings are Meitou-only (<see cref="_faithfulHidden"/>) and which choices are capped (<see cref="_faithfulCaps"/>) when
    /// Faithful mode is active, derived directly from the schema's <c>looks.faithful</c>, <c>looks.faithfulCaps</c> and feature groups.
    /// </summary>
    void BuildFaithfulFilters(SettingsSchema schema)
    {
        _faithfulHidden.Clear();
        _faithfulCaps.Clear();
        if (_looks is not { } l) return;

        // 1. Meitou visual switches (turned off by Faithful) and choices capped at their minimum (Off).
        foreach (var s in _settingByKey.Values)
        {
            if (s.Kind == SettingKind.Toggle && l.Faithful.TryGetValue(s.Key, out float fv) && fv < 0.5f)
                _faithfulHidden.Add(s.Key);

            if (l.FaithfulCaps.TryGetValue(s.Key, out float cap))
            {
                if (cap <= s.Min) _faithfulHidden.Add(s.Key);
                else _faithfulCaps[s.Key] = (int)MathF.Round(cap);
            }
        }

        // 2. Group-level cascade: hide members of capped-off choices, Meitou-only feature groups and headerless Meitou-only groups.
        foreach (var section in schema.Sections)
        {
            foreach (var g in section.Groups ?? [])
            {
                if (g.Header is { } header && l.FaithfulCaps.TryGetValue(header, out float cap) && _settingByKey.TryGetValue(header, out var hs) && cap <= hs.Min)
                {
                    foreach (string member in g.Members) _faithfulHidden.Add(member);
                    continue;
                }

                if (g.Header is { } h && _faithfulHidden.Contains(h))
                {
                    // Mixed groups (Water, Foliage ranges, Draw distances) keep their non-look base-game members; pure Meitou feature groups hide all members.
                    bool hasBaseMembers = g.Members.Any(m => IsBaseMemberOfHiddenHeader(m, l));
                    foreach (string member in g.Members)
                    {
                        if (!hasBaseMembers || !IsBaseMemberOfHiddenHeader(member, l)) _faithfulHidden.Add(member);
                    }
                    continue;
                }

                if (g.Header is null)
                {
                    var memberToggles = g.Members
                        .Select(m => _settingByKey.GetValueOrDefault(m))
                        .OfType<SettingDescription>()
                        .Where(m => m.Kind == SettingKind.Toggle)
                        .ToList();
                    if (memberToggles.Count > 0 && memberToggles.All(t => _faithfulHidden.Contains(t.Key)))
                    {
                        foreach (string member in g.Members) _faithfulHidden.Add(member);
                    }
                }
            }
        }

        // 3. Individual sliders marked "(Meitou" or depending on a hidden toggle / above-cap choice.
        foreach (var s in _settingByKey.Values)
        {
            if (!s.Graphics || _faithfulHidden.Contains(s.Key)) continue;

            if (s.Kind == SettingKind.Slider && IsMeitouOnlySliderKey(s.Key))
                _faithfulHidden.Add(s.Key);
            else if (s.ShownWhen is { } when && IsImpossibleInFaithful(when))
                _faithfulHidden.Add(s.Key);
        }
    }

    /// <summary>
    /// Whether member <paramref name="key"/> of a hidden Meitou header group is a base-game/performance setting (kept in Faithful as a standalone row).
    /// </summary>
    bool IsBaseMemberOfHiddenHeader(string key, SettingsLooks l)
    {
        if (_faithfulHidden.Contains(key) || l.Faithful.ContainsKey(key)) return false;
        if (!_settingByKey.TryGetValue(key, out var s)) return false;
        if (s.ShownWhen is { } when && IsImpossibleInFaithful(when)) return false;
        if (s.Kind == SettingKind.Slider && IsMeitouOnlySliderKey(key)) return false;
        // Size-split foliage ranges ("Medium foliage range", "Small foliage range") only apply when Meitou Foliage ranges is enabled.
        if (key is "Medium foliage range" or "Small foliage range") return false;
        // Quality slider of a pure Meitou feature (Light shafts quality, Near tree fade distance).
        if (key.StartsWith("Light shafts", StringComparison.Ordinal) || key.StartsWith("Near tree fade", StringComparison.Ordinal)) return false;

        return true;
    }

    /// <summary>
    /// Whether a slider key is explicitly a Meitou-only slider (excluding Far impostors, which is a performance switch kept in both modes).
    /// </summary>
    static bool IsMeitouOnlySliderKey(string key) =>
        key.Contains("Meitou", StringComparison.Ordinal)
        && !key.StartsWith("Impostor ", StringComparison.Ordinal)
        && !key.StartsWith("Large impostor ", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="when"/> can never hold in Faithful mode (requires a hidden Meitou toggle to be on, or a capped choice above its cap).
    /// </summary>
    bool IsImpossibleInFaithful(SettingCondition when)
    {
        if (!when.Not && _faithfulHidden.Contains(when.Key) && when.Value >= 0.5f) return true;
        if (_faithfulCaps.TryGetValue(when.Key, out int cap))
        {
            if (!when.Not && when.Value > cap) return true;
            // SunTraced() encodes "not 0, not 1, not 2" (value == 3): if every allowed value 0..cap is excluded, it can never hold.
            if (when.Not && AllFaithfulValuesExcluded(when, when.Key, cap)) return true;
        }

        return when.And is { } and && IsImpossibleInFaithful(and);
    }

    /// <summary>
    /// True when a chain of <c>Not</c> conditions on <paramref name="key"/> excludes every integer value <c>0..cap</c>.
    /// </summary>
    static bool AllFaithfulValuesExcluded(SettingCondition root, string key, int cap)
    {
        var excluded = new HashSet<int>();
        for (var c = root; c is not null; c = c.And)
        {
            if (c.Key == key && c.Not) excluded.Add((int)MathF.Round(c.Value));
        }

        for (int v = 0; v <= cap; v++)
        {
            if (!excluded.Contains(v)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the settings file is readable and from an older layout than <paramref name="schema"/>.
    /// </summary>
    bool OlderLayout(SettingsSchema schema) => _game.Problem is null && _game.Version is { } w && w < schema.SettingsVersion;

    /// <summary>
    /// Why the file may not be changed for this schema (null: it may).
    /// </summary>
    string? Locked(SettingsSchema schema) =>
        _game.Problem is { } problem ? problem + " Start the game once to write it again; nothing is changed here until then."
        // The keys of another layout may be gone or mean something else; the game converts the file to its own when it next starts.
        : _game.Version is { } v && v > schema.SettingsVersion
            ? $"The settings were saved by a newer Meitou than v{PlayVersion}: play that version, or change them in the game."
        : _game.Version is { } w && w < schema.SettingsVersion
            ? $"The settings are from an older Meitou: start v{PlayVersion} once to update them, then change them here."
        : null;

    /// <summary>
    /// Whether a setting gets a row: every toggle, and a slider with a range, of the active renderer and allowed in the active visual mode
    /// (Faithful hides Meitou-only visual effects; Meitou shows all).
    /// </summary>
    bool Shown(SettingDescription s) => (s.Kind == SettingKind.Toggle || s.Kind == SettingKind.Slider && s.Max > s.Min)
        && (s.Renderer is not { } renderer || renderer == _graphicsRenderer)
        && (!_faithfulMode || !_faithfulHidden.Contains(s.Key));

    /// <summary>
    /// Fills the content with one tab's rows: its plain settings, then its feature groups (headers that fold their settings), with their marks and
    /// resets. When Faithful mode hides a group's Meitou header, any remaining base-game members promote cleanly to standalone rows.
    /// </summary>
    void FillSection(StackPanel content, SettingsSection section)
    {
        content.Children.Clear();
        _rowMarks.Clear();
        _rowShows.Clear();
        _featureMembers.Clear();
        _folds.Clear();
        var groups = section.Groups ?? [];
        foreach (var g in groups.Where(g => g.Header is not null))
        {
            var candidates = g.Members.Select(key => section.Settings.FirstOrDefault(x => x.Key == key));
            _featureMembers[g.Header!] = [.. candidates.OfType<SettingDescription>().Where(Shown)];
        }

        var done = new HashSet<SettingsGroup>();
        foreach (var s in section.Settings.Where(Shown))
        {
            var group = groups.FirstOrDefault(g => g.Header == s.Key || g.Members.Contains(s.Key));
            bool promoted = group is { Header: { } h } && !section.Settings.Any(x => x.Key == h && Shown(x));
            if (group is null || promoted)
                content.Children.Add(Card(new DockPanel { Children = { Gutter(null), SettingRow(s) } }, feature: false));
            else if (done.Add(group)) content.Children.Add(GroupRows(group, section));
        }
        GraphicsCollapse.IsVisible = GraphicsExpand.IsVisible = _folds.Count > 0;
        LauncherText.TranslateTree(content, _originalUiText);
    }

    /// <summary>
    /// Collapse all, clicked.
    /// </summary>
    void OnCollapseGraphics(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => FoldAll(false);

    /// <summary>
    /// Expand all, clicked.
    /// </summary>
    void OnExpandGraphics(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => FoldAll(true);

    /// <summary>
    /// Opens or shuts every feature of the shown tab (Collapse all, Expand all).
    /// </summary>
    void FoldAll(bool open)
    {
        foreach (var fold in _folds) fold(open);
    }

    /// <summary>
    /// A row's card, warmer for a <paramref name="feature"/> that folds settings; shown only while its row is.
    /// </summary>
    static Border Card(DockPanel row, bool feature)
    {
        var card = new Border { Classes = { "setting-card" }, Child = row };
        card.Classes.Set("feature", feature);
        if (row.Children[^1] is Border setting) card[!IsVisibleProperty] = setting[!IsVisibleProperty];
        return card;
    }

    /// <summary>
    /// A setting's row by its kind: a switch or toggle, a two-label check, a choice, a modes row or a slider; shown only while its condition holds.
    /// </summary>
    Border SettingRow(SettingDescription s)
    {
        var row = s.Kind == SettingKind.Toggle ? s.Graphics ? SwitchRow(s) : ToggleRow(s)
            : s.Labels is { Length: 2 } ? CheckRow(s, s.Labels[0], s.Labels[1], v => WriteCheck(s, v))
            : s.Labels is { Length: > 0 } ? ChoiceRow(s)
            : s.Modes is { Count: > 0 } ? ModesRow(s)
            : SliderRow(s);
        if (s.ShownWhen is { } when) ShowWhen(row, when);
        return row;
    }

    /// <summary>
    /// Writes a two-label setting's checked value (0 or 1) above its minimum: into the graphics block or at the top level.
    /// </summary>
    void WriteCheck(SettingDescription s, float v)
    {
        if (s.Graphics) _game.SetGraphics(s.Key, s.Min + v);
        else _game.Set(s.Key, s.Min + v);
    }

    /// <summary>
    /// Shows the row only while the setting it follows is at its value (<see cref="SettingDescription.ShownWhen"/>); checked again after each change.
    /// </summary>
    void ShowWhen(Control row, SettingCondition when)
    {
        void Check() => row.IsVisible = when.Holds(ValueOf);
        _rowMarks.Add(Check);
        Check();
    }

    /// <summary>
    /// A setting's current value by key; null when the page has no such setting.
    /// </summary>
    float? ValueOf(string key) => _settingByKey.TryGetValue(key, out var other) ? CurrentValue(other) : null;

    /// <summary>
    /// The column left of a row: a feature's fold arrow (a chevron, turned down while open), else empty.
    /// </summary>
    static Border Gutter(Avalonia.Controls.Shapes.Path? chevron)
    {
        var gutter = new Border { Width = GutterWidth, Background = Avalonia.Media.Brushes.Transparent, Child = chevron };
        DockPanel.SetDock(gutter, Dock.Left);
        return gutter;
    }

    /// <summary>
    /// A feature, as the game's menu shows it: one row (its switch, or its title) with a fold arrow, and its settings in a band under it while open,
    /// named without the feature's name they repeat ("Light shafts strength" is "Strength"). The arrow or the name opens it.
    /// </summary>
    Border GroupRows(SettingsGroup group, SettingsSection section, bool forceOpen = false)
    {
        var header = section.Settings.FirstOrDefault(x => x.Key == group.Header && Shown(x));
        string name = header?.Name ?? group.Title;
        var members = group.Members.Select(key => section.Settings.FirstOrDefault(x => x.Key == key)).OfType<SettingDescription>().Where(Shown)
            .Select(m => m with { Name = WithinGroup(m.Name, name) }).ToList();
        var headerRow = header is not null ? SettingRow(header) : Frame(group.Title, group.Description, members, new Panel());
        if (members.Count == 0) return Card(new DockPanel { Children = { Gutter(null), headerRow } }, feature: false);

        bool open = forceOpen || _openGroups.Contains(group.Title);
        var chevron = Chevron(open);
        var under = new Border { Classes = { "features" }, IsVisible = open };
        var rows = new StackPanel();
        rows.Children.AddRange(members.Select(SettingRow));
        under.Child = rows;
        void Fold(bool nowOpen)
        {
            under.IsVisible = nowOpen;
            chevron.RenderTransform = new Avalonia.Media.RotateTransform(nowOpen ? 90 : 0);
            if (nowOpen) _openGroups.Add(group.Title);
            else _openGroups.Remove(group.Title);
        }

        _folds.Add(Fold);
        var gutter = Gutter(chevron);

        // The row's name and description (left of its control) open it too.
        var targets = new List<Control> { gutter };
        if (headerRow.Child is Grid { Children: [StackPanel text, ..] })
        {
            text.Background = Avalonia.Media.Brushes.Transparent;
            targets.Add(text);
        }
        foreach (var target in targets)
        {
            target.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(target, Tr("{1}: {2} settings", Tr(name), members.Count));
            target.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(target).Properties.IsLeftButtonPressed)
                {
                    Fold(!under.IsVisible);
                    e.Handled = true;
                }
            };
        }
        DockPanel.SetDock(under, Dock.Bottom);
        return Card(new DockPanel { Children = { under, gutter, headerRow } }, feature: true);
    }

    /// <summary>
    /// The fold arrow of a feature: pointing right when shut, down when open.
    /// </summary>
    static Avalonia.Controls.Shapes.Path Chevron(bool open)
    {
        var brass = Avalonia.Application.Current?.FindResource("BrassLight") as Avalonia.Media.IBrush;
        return new Avalonia.Controls.Shapes.Path
        {
            Data = Avalonia.Media.Geometry.Parse("M 1,1 L 5,5 L 1,9"), Stroke = brass, StrokeThickness = 1.8, Width = 7, Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new Avalonia.Media.RotateTransform(open ? 90 : 0),
        };
    }

    /// <summary>
    /// <paramref name="label"/> without the group's name in front ("Shadows quality" in Shadows: "Quality"); as it is otherwise.
    /// </summary>
    static string WithinGroup(string label, string group) =>
        label.Length > group.Length + 1 && label.StartsWith(group + " ", StringComparison.OrdinalIgnoreCase)
            ? char.ToUpperInvariant(label[group.Length + 1]) + label[(group.Length + 2)..] : label;

    /// <summary>
    /// A section heading in capitals.
    /// </summary>
    TextBlock Section(string text) => new() { Classes = { "caps" }, Text = Tr(text).ToUpperInvariant(), Margin = new(2, 8, 0, 2) };

    /// <summary>
    /// A row: the name and description on the left, the control in a column <paramref name="width"/> pixels wide on the right.
    /// </summary>
    static Border Row(string name, string description, Control control, int width)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"*,{width}") };
        grid.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Classes = { "name" }, Text = name }, new TextBlock { Classes = { "desc" }, Text = description } },
        });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        return new Border { Classes = { "row" }, Child = grid };
    }

    #endregion

    #region Looks

    /// <summary>
    /// The schema's look (the named sets of look settings), null when it has none.
    /// </summary>
    SettingsLooks? _looks;

    /// <summary>
    /// Pinned compact single-row bar over the tabs: Visual style (Look) + live modified pill + Revert + Manage menu on the left, Quality +
    /// Detect + Search settings on the right.
    /// </summary>
    Border LookBar(bool unlocked)
    {
        var rightCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (_presets is not null)
        {
            var quality = QualityPicker(_presets);
            quality.IsEnabled = unlocked;
            rightCluster.Children.Add(quality);
            rightCluster.Children.Add(new Border { Classes = { "vrule" }, Height = 18, Margin = new(3, 0) });
        }

        rightCluster.Children.Add(GraphicsSearchBox());
        DockPanel.SetDock(rightCluster, Dock.Right);

        var main = new DockPanel();
        main.Children.Add(rightCluster);

        var panel = new StackPanel { Children = { main } };
        if (_looks is not null) AddLook(main, _looks, unlocked);
        else main.Children.Add(new Panel());

        if (_detected is { } line)
            panel.Children.Add(new TextBlock { Classes = { "desc" }, Text = line, Margin = new(0, 3, 0, 0) });

        return new Border { Classes = { "warm-well" }, Padding = new(8, 5), Child = panel };
    }

    /// <summary>
    /// Compact search box that filters settings across all Graphics tabs in real time; Escape clears it.
    /// </summary>
    TextBox GraphicsSearchBox()
    {
        var box = new TextBox
        {
            Width = 184,
            MinHeight = 26,
            Padding = new(8, 2),
            FontSize = 12.5,
            Text = _graphicsSearch,
            PlaceholderText = Tr("Search settings"),
        };
        ToolTip.SetTip(box, Tr("Search settings across every Graphics tab"));
        box.TextChanged += (_, _) =>
        {
            _graphicsSearch = box.Text ?? "";
            RefreshGraphicsContent();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || string.IsNullOrEmpty(box.Text)) return;
            box.Text = "";
            e.Handled = true;
        };
        return box;
    }

    /// <summary>
    /// Single-row visual mode switcher: segmented [ Faithful | Meitou ] toggle, per-mode Preset dropdown, live modified pill + Revert button,
    /// and a Manage menu for saving, sharing, importing and deleting presets for the active mode.
    /// </summary>
    void AddLook(DockPanel main, SettingsLooks l, bool unlocked)
    {
        bool faithful = _faithfulMode;
        var all = AllLooks(l);
        var sidePresets = all.Where(x => x.Faithful == faithful).ToList();
        var active = SavedLook(l, all, faithful);
        string folder = Path.Combine(LauncherConfig.DataDirectory, l.Folder);

        int CountChanges() => _settingByKey.Values.Count(s => Shown(s) && Changed(s));

        var modeSwitch = BuildVisualModeToggle(l, all, faithful);
        var presetLabel = BarLabel("Preset");
        var picker = LookPicker(l, sidePresets, active);

        var modifiedText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Foreground = MarkdownView.Brush("BrassLight"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var modifiedPill = new Border
        {
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#29c4a062")),
            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#73c4a062")),
            BorderThickness = new(1),
            CornerRadius = new(3),
            Padding = new(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = modifiedText,
        };
        ToolTip.SetTip(modifiedPill, Tr("Visual settings tweaked from this style. Changes are already saved to meitou.user.json."));

        var revertBtn = new Button
        {
            Content = Tr("Revert"),
            MinHeight = 26,
            Padding = new(8, 2),
            FontSize = 12,
        };
        ToolTip.SetTip(revertBtn, Tr("Restore all visual settings to the selected style"));
        revertBtn.Click += (_, _) => ApplyLook(l, active);

        var manageBtn = new Button
        {
            MinHeight = 26,
            Padding = new(9, 2),
            FontSize = 12,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new TextBlock { Text = Tr("Manage"), VerticalAlignment = VerticalAlignment.Center },
                    new Avalonia.Controls.Shapes.Path
                    {
                        Classes = { "glyph" },
                        Data = Avalonia.Media.Geometry.Parse("M0,0 H8 L4,5 Z"),
                        Width = 7,
                        Height = 4.5,
                        Stretch = Avalonia.Media.Stretch.Uniform,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
        ToolTip.SetTip(manageBtn, Tr("Save custom visual styles, copy or import share codes, or delete saved styles"));
        manageBtn.Click += (_, _) => OpenLookMenu(manageBtn, l, all, active, CountChanges(), folder);

        void UpdateLookState()
        {
            int changes = CountChanges();
            modifiedPill.IsVisible = changes > 0;
            revertBtn.IsVisible = changes > 0;
            if (changes > 0) modifiedText.Text = Tr("{1} modified", changes);
        }

        _tabMarks.Add(UpdateLookState);
        UpdateLookState();

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = unlocked,
            Margin = new(0, 0, 8, 0),
            Children = { modeSwitch, presetLabel, picker, modifiedPill, revertBtn, manageBtn },
        };
        main.Children.Add(row);
    }

    /// <summary>
    /// Segmented [ Faithful | Meitou ] mode toggle: Faithful shows only base-game settings and Faithful presets; Meitou shows all settings and
    /// Meitou presets.
    /// </summary>
    Border BuildVisualModeToggle(SettingsLooks l, List<LookChoice> all, bool faithful)
    {
        var faithfulBtn = new ToggleButton
        {
            Classes = { "tab" },
            Content = Tr("Faithful"),
            IsChecked = faithful,
            MinWidth = 68,
            MinHeight = 24,
            Height = 24,
            Padding = new(10, 0),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(faithfulBtn, Tr("Base-game Kenshi look: shows only original game settings and Faithful presets"));

        var meitouBtn = new ToggleButton
        {
            Classes = { "tab" },
            Content = Tr("Meitou"),
            IsChecked = !faithful,
            MinWidth = 66,
            MinHeight = 24,
            Height = 24,
            Padding = new(10, 0),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(meitouBtn, Tr("Enhanced Meitou look: shows all settings, effects and Meitou presets"));

        faithfulBtn.Click += (_, _) =>
        {
            if (faithful)
            {
                faithfulBtn.IsChecked = true;
                return;
            }
            ApplyLook(l, SavedLook(l, all, faithful: true));
        };
        meitouBtn.Click += (_, _) =>
        {
            if (!faithful)
            {
                meitouBtn.IsChecked = true;
                return;
            }
            ApplyLook(l, SavedLook(l, all, faithful: false));
        };

        return new Border
        {
            Classes = { "tab-track" },
            Padding = new(2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                Children = { faithfulBtn, meitouBtn },
            },
        };
    }

    /// <summary>
    /// Opens the plain-English Manage flyout for visual styles (save, save as, revert, copy/import share code, delete).
    /// </summary>
    void OpenLookMenu(Control anchor, SettingsLooks l, List<LookChoice> all, LookChoice active, int changes, string folder)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

        if (active.Source == "mine" && changes > 0)
        {
            var save = new MenuItem { Header = Tr("Save changes to '{1}'", active.Look.Name) };
            save.Click += (_, _) => SaveLook(l, active.Look.Name, folder);
            menu.Items.Add(save);
        }

        var saveAs = new MenuItem { Header = Tr("Save as new visual style...") };
        saveAs.Click += async (_, _) => await PromptSaveLookAsAsync(l, all, folder);
        menu.Items.Add(saveAs);

        if (changes > 0)
        {
            var revert = new MenuItem { Header = Tr("Revert changes to '{1}'", PickerName(active)) };
            revert.Click += (_, _) => ApplyLook(l, active);
            menu.Items.Add(revert);
        }

        menu.Items.Add(new Separator());

        var share = new MenuItem { Header = Tr("Copy share code") };
        share.Click += async (_, _) =>
        {
            if (GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            await clipboard.SetValueAsync(DataFormat.Text, LookPresetFile.ShareCode(ShareData(l, active, changes)));
            Status(Tr("{1}'s code is on the clipboard: paste it on Discord, or with Paste.", active.Look.Name));
        };
        menu.Items.Add(share);

        var paste = new MenuItem { Header = Tr("Import share code from clipboard") };
        paste.Click += (_, _) => PasteLook(l, all, folder);
        menu.Items.Add(paste);

        if (active.Source == "mine")
        {
            menu.Items.Add(new Separator());
            var delete = new MenuItem { Header = Tr("Delete '{1}'", active.Look.Name) };
            delete.Click += async (_, _) => await ConfirmDeleteLookAsync(l, all, active);
            menu.Items.Add(delete);
        }

        menu.ShowAt(anchor);
    }

    /// <summary>
    /// Prompts for a name and saves the current visual tweaks as a new reusable visual style preset.
    /// </summary>
    async Task PromptSaveLookAsAsync(SettingsLooks l, List<LookChoice> all, string folder)
    {
        if (SetupHost.IsVisible) return;

        string suggested = LookPresetFile.FreeName("My look", all.Select(x => x.Look.Name));
        var box = new TextBox { Text = suggested, MaxLength = LookPresetFile.MaxNameLength, PlaceholderText = Tr("Preset name") };
        bool ok = await ChooseAsync(Tr("Save visual style"), [Wrapped(Tr("Save your current visual settings as a reusable style:")), box],
            [(Tr("Cancel"), false), (Tr("Save"), true)], cancel: false);
        if (!ok) return;

        string chosen = (box.Text ?? "").Trim();
        if (chosen.Length == 0) return;

        bool taken = AllLooks(l).Any(x => x.Source != "mine" && x.Look.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase));
        if (taken) chosen = LookPresetFile.FreeName(chosen, AllLooks(l).Select(x => x.Look.Name));
        SaveLook(l, chosen, folder);
    }

    /// <summary>
    /// Confirms and deletes the player's saved visual style file, returning to its side's built-in style.
    /// </summary>
    async Task ConfirmDeleteLookAsync(SettingsLooks l, List<LookChoice> all, LookChoice active)
    {
        if (SetupHost.IsVisible) return;
        if (!await AskAsync(Tr("Delete visual style"), Tr("Delete saved visual style '{1}'?", active.Look.Name), Tr("Delete"), Tr("Cancel")))
            return;

        try
        {
            if (active.File is { } file) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not delete the preset: {1}", e.Message));
            return;
        }

        ApplyLook(l, BuiltInLook(all, active.Faithful));
        Status(active.Faithful
            ? Tr("{1} deleted; the look is Faithful.", active.Look.Name)
            : Tr("{1} deleted; the look is Meitou.", active.Look.Name));
    }

    /// <summary>
    /// A label of the bar.
    /// </summary>
    static TextBlock BarLabel(string text) =>
        new() { Classes = { "desc" }, Text = Tr(text), FontSize = 12.5, FontWeight = Avalonia.Media.FontWeight.SemiBold, Foreground = MarkdownView.Brush("PaperLight"), VerticalAlignment = VerticalAlignment.Center, Background = Avalonia.Media.Brushes.Transparent };

    /// <summary>
    /// Preset picker for the active visual mode (Faithful or Meitou): built-in Default, plus custom and mod presets belonging to that mode.
    /// </summary>
    ComboBox LookPicker(SettingsLooks l, List<LookChoice> sidePresets, LookChoice active)
    {
        var names = sidePresets.Select(PickerName).ToList();
        var box = new ComboBox
        {
            MinWidth = 128,
            MaxWidth = 172,
            MinHeight = 26,
            Padding = new(10, 2, 4, 2),
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = names,
            SelectedIndex = sidePresets.IndexOf(active),
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0 && sidePresets[box.SelectedIndex] != active)
                ApplyLook(l, sidePresets[box.SelectedIndex]);
        };
        return box;
    }

    /// <summary>
    /// A preset's label inside the active mode's picker: "Default" for the built-in entry, else its name.
    /// </summary>
    string PickerName(LookChoice look) => look.Source == "built in" ? Tr("Default") : look.Look.Name;

    /// <summary>
    /// Paste: the preset code on the clipboard saved as the player's own (under a free name) and applied, with its side.
    /// </summary>
    async void PasteLook(SettingsLooks l, List<LookChoice> all, string folder)
    {
        string? code = GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
        if (LookPresetFile.FromShareCode(code) is not { } pasted)
        {
            Status("The clipboard holds no preset code (MT1:...). Copy one with Share first.");
            return;
        }
        var saved = pasted with { Name = LookPresetFile.FreeName(pasted.Name, all.Select(x => x.Look.Name)) };
        string file;
        try
        {
            file = LookPresetFile.Save(folder, saved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not write the preset: {1}", e.Message));
            return;
        }
        ApplyLook(l, new LookChoice(new SettingsLook { Name = saved.Name, Values = saved.Values }, file, "mine", saved.Faithful));
        Status(Tr("{1} pasted and loaded (made on Meitou {2}).", saved.Name, saved.Made));
    }

    /// <summary>
    /// What a look's share code holds: the look as it is now (its name, the look values a preset saved now holds, its side), the version it was
    /// made on (this release's when it has changes) and, for a preset on disk, the mods' values its file holds (the launcher shows none of them,
    /// and passes them on).
    /// </summary>
    LookPresetData ShareData(SettingsLooks l, LookChoice look, int changes)
    {
        string made = changes > 0 ? l.Made : MadeOf(look);
        var data = new LookPresetData(look.Look.Name, made, CurrentValues(l, look.Faithful)) { Faithful = look.Faithful };

        return data with { Mods = LookChoices.ModsOf(look) };
    }

    /// <summary>
    /// The Meitou version a look was made on: its file's, else this release's.
    /// </summary>
    string MadeOf(LookChoice look) =>
        look.File is { } file && File.Exists(file) && LookPresetFile.Read(File.ReadAllText(file)) is { } read ? read.Made : _looks?.Made ?? "";

    /// <summary>
    /// Makes a look the active one and writes its values: Faithful's or Meitou's with the preset's own over them. The settings that are not the
    /// look's (<see cref="SettingsLooks.Keys"/>) are written only where the side changes. Plain Faithful keeps a Meitou preset to go back to and
    /// leaves the mods' settings alone, as the game does.
    /// </summary>
    void ApplyLook(SettingsLooks l, LookChoice look)
    {
        var before = ActiveLook(l);
        bool sideChanges = before.Faithful != look.Faithful;
        _game.Set(l.FaithfulKey, look.Faithful);
        SavePresetName(l, look);
        if (!IsPlainFaithful(look)) LookChoices.ApplyMods(_game, before, look);
        foreach (var (key, value) in LookValues(l, look))
        {
            if (sideChanges || l.Keys.Contains(key) || l.FaithfulCaps.ContainsKey(key)) _game.SetGraphics(key, value);
        }
        if (look.Faithful) CapChoices(l, look.Look.Values);

        // The tier stays: its values start from the look's side, as the game sets them again (LookPresets.SwitchLook).
        if (_presets is { } p && CurrentPreset(p) is var tier) WritePreset(p, tier, tier);
        ApplyLookChoices();
        SaveGame();
        Dispatcher.UIThread.Post(ShowGraphics);
    }

    /// <summary>
    /// Saves the preset's name as the look's choice: none for Meitou's own; plain Faithful keeps a Meitou preset's and drops a Faithful one's.
    /// </summary>
    void SavePresetName(SettingsLooks l, LookChoice look)
    {
        if (look.Source != "built in")
        {
            _game.Set(l.PresetKey, look.Look.Name);
            return;
        }

        string? saved = _game.GetString(l.PresetKey);
        bool savedFaithful = AllLooks(l).Any(x => x.Faithful && x.Source != "built in" && x.Look.Name == saved);
        if (!look.Faithful || savedFaithful) _game.Remove(l.PresetKey);
    }

    /// <summary>
    /// Faithful's technique choices (<see cref="SettingsLooks.FaithfulCaps"/>): each lowered to its cap, one already below kept, one the preset
    /// sets (<paramref name="set"/>) as it sets it. The game reads a saved choice over the switches it stands for, so a choice left above (the
    /// indirect light on) would undo the look.
    /// </summary>
    void CapChoices(SettingsLooks l, Dictionary<string, float> set)
    {
        foreach (var (key, cap) in l.CappedChoices(Current).Where(c => !set.ContainsKey(c.Key))) _game.SetGraphics(key, cap);
    }

    /// <summary>
    /// The technique choice <paramref name="key"/> when it stands for a look switch, else null.
    /// </summary>
    SettingsLookChoice? LookChoiceOf(string key) => _looks?.Choices.FirstOrDefault(c => c.Key == key);

    /// <summary>
    /// Whether the active look has <paramref name="choice"/>'s switch on: as its preset holds the choice itself, else the switch, else its side's.
    /// </summary>
    bool LookHas(SettingsLooks l, SettingsLookChoice choice)
    {
        var look = ActiveLook(l);
        if (look.Look.Values.TryGetValue(choice.Key, out float place) && MathF.Round(place) >= choice.Off) return MathF.Round(place) > choice.Off;

        return look.Look.Values.TryGetValue(choice.Switch, out float own) ? own >= 0.5f : !look.Faithful;
    }

    /// <summary>
    /// Whether <paramref name="choice"/>'s switch is on now; as the look has it where the choice does not say or the quality preset holds it off.
    /// </summary>
    bool ChoiceOn(SettingsLooks l, SettingsLookChoice choice)
    {
        float place = MathF.Round(Current(choice.Key)) - choice.Off;
        return place > 0 || (place < 0 || HeldOff(l, choice)) && LookHas(l, choice);
    }

    /// <summary>
    /// Whether the quality preset holds <paramref name="choice"/>'s switch off (Potato and Low), under the Meitou look.
    /// </summary>
    bool HeldOff(SettingsLooks l, SettingsLookChoice choice) =>
        _presets is { } p && !IsFaithful(l) && p.Values.FirstOrDefault(v => v.Name == CurrentPreset(p)) is { } preset
        && preset.Meitou.TryGetValue(choice.Key, out float held) && held <= choice.Off;

    /// <summary>
    /// Puts the technique choices of the Meitou look's switches on the side the look has them, one already there kept: off, or the technique a fresh
    /// game starts with.
    /// </summary>
    void ApplyLookChoices()
    {
        if (_looks is not { } l || IsFaithful(l)) return;

        foreach (var choice in l.Choices.Where(c => ChoiceOn(l, c) != LookHas(l, c)))
        {
            if (LookValue(choice.Key) is { } value) _game.SetGraphics(choice.Key, value);
        }
    }

    /// <summary>
    /// A setting's value now by its key (0 for a key the page does not have).
    /// </summary>
    float Current(string key) => _settingByKey.TryGetValue(key, out var s) ? CurrentValue(s) : 0;

    /// <summary>
    /// Saves the look settings as the player's preset <paramref name="name"/>, of the side on (<see cref="CurrentValues"/>, as the game saves
    /// it), and makes it the active look.
    /// </summary>
    void SaveLook(SettingsLooks l, string name, string folder)
    {
        bool faithful = IsFaithful(l);
        try
        {
            // The mods' values of the look saved from go with it (saved over itself, its file's are kept).
            var data = new LookPresetData(name, l.Made, CurrentValues(l, faithful)) { Mods = LookChoices.ModsOf(ActiveLook(l)), Faithful = faithful };
            LookPresetFile.Save(folder, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not write the preset: {1}", e.Message));
            return;
        }
        _game.Set(l.FaithfulKey, faithful);
        _game.Set(l.PresetKey, name);
        SaveGame();
        Status(Tr("{1} saved.", name));
        Dispatcher.UIThread.Post(ShowGraphics);
    }

    /// <summary>
    /// The look values a preset saved now holds: those that differ from Meitou's and, on Faithful, from the game's with the technique choices
    /// above Faithful's caps (which the launcher writes over the switches they stand for), as the game saves them; not the switches the quality
    /// preset holds off.
    /// </summary>
    Dictionary<string, float> CurrentValues(SettingsLooks l, bool faithful)
    {
        var values = new Dictionary<string, float>();
        foreach (var key in l.Keys)
        {
            if (!_settingByKey.TryGetValue(key, out var s) || !l.Meitou.TryGetValue(key, out float meitou)) continue;
            if (HeldByPreset(s)) continue;

            float value = CurrentValue(s);
            bool toggle = s.Kind == SettingKind.Toggle;
            float tolerance = toggle ? 0.5f : MathF.Max(s.Step, 1e-4f) / 2;
            bool fromGame = faithful && l.Faithful.TryGetValue(key, out float game) && MathF.Abs(value - game) > tolerance;
            if (MathF.Abs(value - meitou) > tolerance || fromGame) values[key] = toggle ? value >= 0.5f ? 1 : 0 : MathF.Round(value, 3);
        }

        foreach (var choice in l.Choices)
        {
            bool on = ChoiceOn(l, choice);
            if (!on || faithful) values[choice.Switch] = on ? 1 : 0;
        }
        if (!faithful) return values;

        var raised = l.FaithfulCaps.Where(c => MathF.Round(Current(c.Key)) > c.Value).Select(c => c.Key);
        foreach (var key in raised) values[key] = MathF.Round(Current(key));
        return values;
    }

    /// <summary>
    /// Whether the look is Faithful: saved, else when every switch Faithful turns off and Meitou turns on (not the tier's, not bloom) is saved off,
    /// as the game reads it.
    /// </summary>
    bool IsFaithful(SettingsLooks l) => _game.GetBool(l.FaithfulKey)
        ?? l.Faithful.Keys
            .Where(key => key.StartsWith("Meitou: ", StringComparison.Ordinal) && l.Meitou.TryGetValue(key, out float meitou) && meitou >= 0.5f)
            .All(key => _game.GetGraphics(key) is { } v && v < 0.5f);

    /// <summary>
    /// Whether a look is the plain Faithful one (built in), which leaves the mods' settings alone.
    /// </summary>
    static bool IsPlainFaithful(LookChoice look) => look.Faithful && look.Source == "built in";

    /// <summary>
    /// A look's values: its side's (Faithful's or Meitou's), with the preset's own over them.
    /// </summary>
    static Dictionary<string, float> LookValues(SettingsLooks l, LookChoice look)
    {
        var values = new Dictionary<string, float>(look.Faithful ? l.Faithful : l.Meitou);
        foreach (var (key, value) in look.Look.Values) values[key] = value;
        return values;
    }

    /// <summary>
    /// The value the current look gives a setting (Reset goes back to it); null when the look does not set it.
    /// </summary>
    float? LookValue(string key)
    {
        if (_looks is not { } l) return null;
        var look = ActiveLook(l);
        if (look.Look.Values.TryGetValue(key, out float own)) return own;
        if (LookChoiceOf(key) is { } choice)
            return LookHas(l, choice) && _settingByKey.TryGetValue(key, out var s) ? s.Shown : choice.Off;

        return (look.Faithful ? l.Faithful : l.Meitou).TryGetValue(key, out float side) ? side : null;
    }

    /// <summary>
    /// The looks the row offers (<see cref="LookChoices.All"/>): Faithful, the schema's, the player's, then the enabled mods'.
    /// </summary>
    List<LookChoice> AllLooks(SettingsLooks l) =>
        LookChoices.All(l, LauncherConfig.DataDirectory, _mods.Where(m => m.Enabled).Select(m => (m.Mod.Name, m.Mod.Folder)));

    /// <summary>
    /// The active look among those offered: the saved preset's when it is of the side on, else that side's built-in one.
    /// </summary>
    LookChoice ActiveLook(SettingsLooks l) => SavedLook(l, AllLooks(l), IsFaithful(l));

    /// <summary>
    /// The saved preset when it is of <paramref name="faithful"/>'s side, else that side's built-in look.
    /// </summary>
    LookChoice SavedLook(SettingsLooks l, List<LookChoice> all, bool faithful)
    {
        string? name = _game.GetString(l.PresetKey);
        return all.FirstOrDefault(x => x.Faithful == faithful && x.Source != "built in" && x.Look.Name == name) ?? BuiltInLook(all, faithful);
    }

    /// <summary>
    /// The built-in look of the Faithful or the Meitou side.
    /// </summary>
    static LookChoice BuiltInLook(List<LookChoice> all, bool faithful) => all.First(x => x.Source == "built in" && x.Faithful == faithful);

    #endregion

    #region Presets and detection

    /// <summary>
    /// The schema's quality presets, null when it has none.
    /// </summary>
    SettingsPresets? _presets;

    /// <summary>
    /// The preset row's combo box, null while the page has none.
    /// </summary>
    ComboBox? _presetBox;

    /// <summary>
    /// The last hardware detection's result line, null before one.
    /// </summary>
    string? _detected;

    /// <summary>
    /// A hardware detection is running.
    /// </summary>
    bool _detecting;

    /// <summary>
    /// The preset the settings are at: the one the game saved or one chosen here, Custom with graphics saved but no preset, else the default.
    /// </summary>
    string CurrentPreset(SettingsPresets p) =>
        _game.GetString(p.Key) is { } saved && p.Names.Contains(saved) ? saved : _game.HasGraphics ? p.Custom : p.Default;

    /// <summary>
    /// The quality preset's list and Detect; choosing one writes its values, so the rows under it show them at once.
    /// </summary>
    StackPanel QualityPicker(SettingsPresets p)
    {
        var names = p.Names.Select(name => Tr(name)).ToList();
        var box = new ComboBox
        {
            Width = 118,
            MinHeight = 26,
            Padding = new(10, 2, 4, 2),
            FontSize = 12.5,
            ItemsSource = names,
            SelectedIndex = p.Names.IndexOf(CurrentPreset(p)),
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.Tag is not null || box.SelectedIndex < 0) return;
            ChoosePreset(p, p.Names[box.SelectedIndex]);
            SaveGame();
            Dispatcher.UIThread.Post(ShowGraphics);
        };
        _presetBox = box;

        var detect = new Button
        {
            Content = _detecting ? "Detecting" : "Detect",
            IsEnabled = !_detecting,
            IsVisible = p.Detect is { Length: > 0 },
            MinHeight = 26,
            Padding = new(9, 2),
            FontSize = 12.5,
        };
        ToolTip.SetTip(detect, "Choose the preset for this computer's graphics card, memory and processor.");
        detect.Click += async (_, _) => await DetectPresetAsync();

        var label = BarLabel("Quality");
        ToolTip.SetTip(label, Tr(p.Description));
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, box, detect } };
    }

    /// <summary>
    /// Makes <paramref name="name"/> the preset and writes its values.
    /// </summary>
    void ChoosePreset(SettingsPresets p, string name)
    {
        string before = CurrentPreset(p);
        _game.Set(p.Key, name);
        WritePreset(p, name, before);
        ApplyLookChoices();
    }

    /// <summary>
    /// Writes the values preset <paramref name="name"/> has under the look on, over preset <paramref name="before"/>'s; nothing for Custom or an
    /// older release's schema, whose game applies the preset at its next start.
    /// </summary>
    void WritePreset(SettingsPresets p, string name, string before)
    {
        if (p.Values.FirstOrDefault(v => v.Name == name) is not { } preset) return;

        bool faithful = _looks is { } l && IsFaithful(l);
        foreach (var (key, value) in faithful ? preset.Faithful : preset.Meitou) _game.SetGraphics(key, value);
        ReturnSliders(p, preset, before, faithful);

        // After the sliders are back: High's render scale goes by the anti-aliasing.
        foreach (var follow in preset.When.Where(w => w.When.Holds(ValueOf))) _game.SetGraphics(follow.Key, follow.Value);
        if (!faithful) ReturnSwitches(p, preset, before);
    }

    /// <summary>
    /// The sliders only preset <paramref name="before"/> sets (Potato's render scale, say) back to their start value, as the game gives them back;
    /// one moved since is kept.
    /// </summary>
    void ReturnSliders(SettingsPresets p, SettingsPreset preset, string before, bool faithful)
    {
        if (p.Values.FirstOrDefault(v => v.Name == before) is not { } left || left == preset) return;

        var now = faithful ? preset.Faithful : preset.Meitou;
        foreach (var (key, held) in faithful ? left.Faithful : left.Meitou)
        {
            if (now.ContainsKey(key) || preset.When.Any(w => w.Key == key)) continue;
            if (!_settingByKey.TryGetValue(key, out var s) || s.Kind == SettingKind.Toggle) continue;
            if (ValueOf(key) is { } value && MathF.Abs(value - held) <= s.Step / 2) _game.SetGraphics(key, s.Shown);
        }
    }

    /// <summary>
    /// The switches only another preset sets (Potato and Low hold effects off) back on: a look's as the look has it, any other when
    /// <paramref name="before"/> is the preset that turned it off.
    /// </summary>
    void ReturnSwitches(SettingsPresets p, SettingsPreset preset, string before)
    {
        foreach (var other in p.Values)
        {
            foreach (var key in other.Meitou.Keys.Where(key => !preset.Meitou.ContainsKey(key)))
            {
                if (!_settingByKey.TryGetValue(key, out var s) || s.Kind != SettingKind.Toggle) continue;

                if (_looks?.Keys.Contains(key) == true) _game.SetGraphics(key, LookValue(key));
                else if (other.Name == before) _game.SetGraphics(key, s.Shown);
            }
        }
    }

    /// <summary>
    /// Runs the game's hardware probe (<see cref="SettingsPresets.Detect"/>) and saves the preset it picks, with DLSS or FSR 4 frame generation on
    /// where the card runs it (<see cref="TurnOnFrameGeneration"/>); false when it could not (no version that
    /// detects, the settings locked or the game running, a failed probe), with the reason in <see cref="_detected"/>.
    /// </summary>
    async Task<bool> DetectPresetAsync()
    {
        if (_detecting) return false;
        if (_graphicsSave?.IsEnabled == true) SaveGame();
        var (schema, _) = PlaySchema();
        if (schema?.Presets is not { Detect: { Length: > 0 } flag } p || PlayVersion is not { } version
                || Releases.FindGame(Releases.VersionDirectory(version)) is not { } exe)
            return false;
        _game = GameSettings.Load();
        string? locked = Locked(schema) ?? (_running is { HasExited: false } ? "The game is running: close it before detecting the preset." : null);
        if (locked is not null)
        {
            Status(locked);
            return false;
        }
        _detecting = true;
        if (GraphicsPage.IsVisible) ShowGraphics();
        string file = Path.Combine(Path.GetTempPath(), $"meitou-hardware-{Environment.ProcessId}.json");
        bool done = false;
        try
        {
            await RunProbeAsync(exe, flag, file);
            var (preset, summary, dlssFrameGeneration, fsr4FrameGeneration) = await GameProbe.ReadPresetAsync(file);
            if (preset is null || !p.Names.Contains(preset))
                throw new InvalidDataException("the game reported no preset");
            // Read again: the file may have changed while the probe ran.
            _game = GameSettings.Load();
            _schemaVersion = schema.SettingsVersion;
            ReadSettings(schema);
            ChoosePreset(p, preset);
            if (dlssFrameGeneration) TurnOnFrameGeneration(1f);   // DLSS (the game's FrameGenerationVendor)
            else if (fsr4FrameGeneration) TurnOnFrameGeneration(2f);   // FSR 4
            SaveGame();
            _detected = Tr("Detected: {1}", summary);
            Status(_detected);
            done = true;
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or InvalidDataException
                or TimeoutException or System.ComponentModel.Win32Exception)
        {
            _detected = Tr("Could not detect the hardware: {1}", e.Message);
            Status(_detected);
        }
        finally
        {
            _detecting = false;
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            if (GraphicsPage.IsVisible) ShowGraphics();
        }
        return done;
    }

    /// <summary>
    /// Turns frame generation on for <paramref name="vendor"/> (1 DLSS, 2 FSR 4), unless frame generation was ever saved: on or off, that choice is
    /// kept.
    /// </summary>
    void TurnOnFrameGeneration(float vendor)
    {
        const string key = "frameGeneration";
        if (_game.GetBool(key) is not null) return;

        _game.Set(key, true);
        _game.Set("frameGenerationVendor", vendor);
    }

    /// <summary>
    /// Runs the game's probe with the detect flag and the report path, and waits up to a minute for it to finish.
    /// </summary>
    static Task RunProbeAsync(string exe, string flag, string file)
    {
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = LauncherConfig.DataDirectory, UseShellExecute = false, CreateNoWindow = true, ArgumentList = { flag, file },
        };
        return GameProbe.RunAsync(start, TimeSpan.FromSeconds(60));
    }

    /// <summary>
    /// Once (<see cref="LauncherConfig.PresetDetected"/>): picks the preset for the hardware when a version that can detect it is installed and the
    /// game has no graphics settings saved yet; a player who has some keeps them.
    /// </summary>
    async Task AutoDetectPresetAsync()
    {
        if (_config.PresetDetected || _detecting || PlaySchema().Schema?.Presets is not { Detect.Length: > 0 } p)
            return;
        var saved = GameSettings.Load();
        if (saved.Problem is null && !saved.HasGraphics && saved.GetString(p.Key) is null && !await DetectPresetAsync())
            return;
        _config.PresetDetected = true;
        _config.Save();
    }

    /// <summary>
    /// A setting a preset sets was changed here: the saved preset becomes Custom, so the game keeps the change.
    /// </summary>
    void PresetBroken(string key)
    {
        if (_presets is not { } p || !p.Keys.Contains(key) || _game.GetString(p.Key) == p.Custom) return;
        _game.Set(p.Key, p.Custom);
        if (_presetBox is { } box)
        {
            box.Tag = true;
            box.SelectedIndex = p.Names.IndexOf(p.Custom);
            box.Tag = null;
        }
    }

    #endregion

    #region Setting rows

    /// <summary>
    /// A setting's value: saved, else the game's start value (a top-level one: the schema's default).
    /// </summary>
    float CurrentValue(SettingDescription s) =>
        (s.Graphics ? _game.GetGraphics(s.Key)
            : s.Kind == SettingKind.Toggle ? _game.GetBool(s.Key) is { } on ? on ? 1 : 0 : null
            : _game.GetNumber(s.Key))
        ?? (s.Graphics ? s.Shown : s.Default ?? s.Shown);

    /// <summary>
    /// Whether a look setting differs from the look's value (a technique choice: whether it turns the look's switch the other way); a quality or
    /// display setting is never marked (the Quality list reads Custom), nor one the quality preset holds off (<see cref="HeldByPreset"/>).
    /// </summary>
    bool Changed(SettingDescription s)
    {
        if (!s.Graphics || _looks is not { } l) return false;
        if (LookChoiceOf(s.Key) is { } choice) return ChoiceOn(l, choice) != LookHas(l, choice);

        return l.Keys.Contains(s.Key) && LookValue(s.Key) is { } look && Differs(s, look) && !HeldByPreset(s);
    }

    /// <summary>
    /// Whether the setting's value is another than <paramref name="value"/>, by more than its control can show.
    /// </summary>
    bool Differs(SettingDescription s, float value) =>
        MathF.Abs(CurrentValue(s) - value) > (s.Kind == SettingKind.Toggle ? 0.5f : MathF.Max(s.Step, 1e-4f) / 2);

    /// <summary>
    /// Whether the quality preset set the look's switch where it is (Potato and Low hold the costly ones off), as the game leaves it out of the look's
    /// changes.
    /// </summary>
    bool HeldByPreset(SettingDescription s) =>
        _presets is { } p && _looks is { } l && !IsFaithful(l)
        && p.Values.FirstOrDefault(v => v.Name == CurrentPreset(p)) is { } preset
        && preset.Meitou.TryGetValue(s.Key, out float held) && !Differs(s, held);

    /// <summary>
    /// Puts a look setting back to the look's value.
    /// </summary>
    void ResetSetting(SettingDescription s)
    {
        _game.SetGraphics(s.Key, LookValue(s.Key));
        PresetBroken(s.Key);
    }

    /// <summary>
    /// After a value changed: every row of the tab and every section tab's modified dot marked again.
    /// </summary>
    void RefreshMarks()
    {
        foreach (var mark in _rowMarks) mark();
        foreach (var tabMark in _tabMarks) tabMark();
    }

    /// <summary>
    /// A row, the same for every control: its name, and while one of <paramref name="settings"/> (a look setting) differs from the look
    /// (<see cref="Changed"/>) the name in brass with a Reset link beside it that puts them all back, as in the game's menu.
    /// </summary>
    Border Frame(string text, string description, IReadOnlyList<SettingDescription> settings, Control control, string? impact = null)
    {
        var name = new TextBlock { Classes = { "name" }, Text = text };
        var reset = new TextBlock
        {
            Classes = { "reset" }, Text = Tr("Reset"), Margin = new(10, 0, 0, 2), VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(reset, Tr("Back to the look's value"));
        void Mark()
        {
            bool changed = settings.Any(Changed);
            name.Classes.Set("changed", changed);
            reset.IsVisible = changed;
        }
        reset.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(reset).Properties.IsLeftButtonPressed) return;
            foreach (var s in settings.Where(Changed).ToList()) ResetSetting(s);
            SaveGame();
            foreach (var show in _rowShows) show();
            RefreshMarks();
            e.Handled = true;
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"*,Auto,{ControlWidth}") };
        grid.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Children = { name, reset } },
                new TextBlock { Classes = { "desc" }, Text = description },
            },
        });
        if (ImpactText(impact) is { } impactText)
        {
            Grid.SetColumn(impactText, 1);
            grid.Children.Add(impactText);
        }
        Grid.SetColumn(control, 2);
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        _rowMarks.Add(Mark);
        Mark();
        return new Border { Classes = { "row" }, Child = grid };
    }

    /// <summary>
    /// A setting's performance impact as a compact color-coded pill (High in terracotta-red, Medium in amber-brass, Low in sage green, None in
    /// muted slate); null when not ranked.
    /// </summary>
    static Border? ImpactText(string? impact)
    {
        if (impact is not { Length: > 0 }) return null;

        (string fg, string bg, string rim) = impact switch
        {
            _ when impact.StartsWith("High", StringComparison.Ordinal) => ("#e58874", "#33c8523d", "#99c8523d"),
            _ when impact.StartsWith("Medium", StringComparison.Ordinal) => ("#d4b172", "#29c4a062", "#80c4a062"),
            _ when impact.StartsWith("Low", StringComparison.Ordinal) => ("#a8b774", "#24a8b774", "#66a8b774"),
            _ => ("#968d7d", "#1fafa68b", "#40afa68b"),
        };

        return new Border
        {
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(bg)),
            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(rim)),
            BorderThickness = new(1),
            CornerRadius = new(3),
            Padding = new(5, 1),
            Margin = new(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Tr(impact),
                FontSize = 10.5,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(fg)),
            },
        };
    }

    /// <summary>
    /// A setting's row (<see cref="Frame"/>); a feature's header stands for the settings under it too. <paramref name="show"/> puts the control back
    /// after a Reset.
    /// </summary>
    Border SettingFrame(SettingDescription s, Control control, Action show)
    {
        _rowShows.Add(show);
        return Frame(s.Name, s.Description, [s, .. _featureMembers.GetValueOrDefault(s.Key) ?? []], control, s.Impact);
    }

    /// <summary>
    /// A drop-down over a setting's values (<paramref name="options"/>, the first one at <paramref name="first"/>), capped in Faithful mode
    /// when <see cref="_faithfulCaps"/> restricts the choice (e.g. Sun shadows offers only Off and Faithful cascades).
    /// </summary>
    Border DropDownRow(SettingDescription s, IReadOnlyList<string> options, float first, Action<float> write)
    {
        var allowed = _faithfulMode && _faithfulCaps.TryGetValue(s.Key, out int cap)
            ? options.Take(Math.Clamp(cap - (int)MathF.Round(first) + 1, 1, options.Count)).ToList()
            : options;
        var box = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Width = DropDownWidth,
            MinHeight = 25,
            Padding = new(10, 2, 4, 2),
            FontSize = 12.5,
            ItemsSource = allowed.Select(text => Tr(text)).ToList(),
        };
        bool loading = false;
        void Show()
        {
            loading = true;
            box.SelectedIndex = Math.Clamp((int)MathF.Round(CurrentValue(s) - first), 0, allowed.Count - 1);
            loading = false;
        }
        Show();
        var row = SettingFrame(s, box, Show);
        box.SelectionChanged += (_, _) =>
        {
            if (loading || box.SelectedIndex < 0) return;
            write(first + box.SelectedIndex);
            PresetBroken(s.Key);
            SaveGame();
            RefreshMarks();
        };
        return row;
    }

    /// <summary>
    /// An on / off setting, as the game shows it: two halves, the active one lit. A Faithful / Meitou effect reads Faithful | Meitou ("Faithful (off)
    /// | Meitou (on)" where the game's side is off), what each side does in its tooltip; an optional effect or a plain setting reads Off | On.
    /// <paramref name="write"/> takes 1 for on (Meitou), 0 for off.
    /// </summary>
    Border CheckRow(SettingDescription s, string off, string on, Action<float> write)
    {
        bool effect = s.Graphics && off.StartsWith("Faithful", StringComparison.Ordinal) || on.StartsWith("Meitou", StringComparison.Ordinal);
        bool offSide = off == "Off";
        string left = !effect ? off : offSide ? "Faithful (off)" : "Faithful", right = !effect ? on : offSide ? "Meitou (on)" : "Meitou";
        var halves = new[]
        {
            new ToggleButton { Content = Tr(left), Classes = { "half" } },
            new ToggleButton { Content = Tr(right), Classes = { "half" } },
        };
        foreach (var half in halves) half.MinWidth = effect && offSide ? 106 : 82;
        if (effect)
        {
            ToolTip.SetTip(halves[0], Tr(off));
            ToolTip.SetTip(halves[1], Tr(on));
        }
        bool loading = false;
        void Show()
        {
            loading = true;
            bool lit = CurrentValue(s) - (s.Kind == SettingKind.Toggle ? 0 : s.Min) >= 0.5f;
            halves[0].IsChecked = !lit;
            halves[1].IsChecked = lit;
            loading = false;
        }
        Show();
        for (int i = 0; i < 2; i++)
        {
            int side = i;
            halves[i].Click += (_, _) =>
            {
                if (loading) return;
                write(side);
                PresetBroken(s.Key);
                SaveGame();
                Show();
                RefreshMarks();
            };
        }
        var pair = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 4,
            Children = { halves[0], halves[1] },
        };
        return SettingFrame(s, pair, Show);
    }

    /// <summary>
    /// A top-level on / off setting (full screen, VSync).
    /// </summary>
    Border ToggleRow(SettingDescription s) => CheckRow(s, s.Off, s.On, v => _game.Set(s.Key, v >= 0.5f));

    /// <summary>
    /// A Tab panel switch: Faithful (off, saved 0) or Meitou (on, saved 1).
    /// </summary>
    Border SwitchRow(SettingDescription s) => CheckRow(s, s.Off, s.On, v => _game.SetGraphics(s.Key, v));

    /// <summary>
    /// A setting with named values (anti-aliasing, texture quality, water reflection), in the slider's order from its left end.
    /// </summary>
        Border ChoiceRow(SettingDescription s) => DropDownRow(s, s.Labels!, s.Min, v =>
    {
        if (s.Graphics) _game.SetGraphics(s.Key, v);
        else _game.Set(s.Key, v);
    });

    /// <summary>
    /// A slider with named values (<see cref="SettingDescription.Modes"/>, render scale's quality modes): a drop-down of them and Custom, as the
    /// game's menu shows it; the slider under it shows the value, locked but while Custom is chosen (or the value is none of the modes).
    /// </summary>
    Border ModesRow(SettingDescription s)
    {
        var modes = s.Modes!;
        List<string> Names() => [.. modes.Select(m => Tr(m.NameFor(ValueOf))), Tr("Custom")];
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Right, Width = DropDownWidth, MinHeight = 25, Padding = new(10, 2, 4, 2), FontSize = 12.5, ItemsSource = Names() };
        var custom = SliderRow(s with { Name = "Custom value", Description = "", Impact = null });
        custom.Margin = new(GutterWidth, 0, 0, 0);
        bool loading = false, customChosen = false;
        int Index() => customChosen ? modes.Count : modes.FindIndex(m => m.Matches(CurrentValue(s), s.Step)) is var i and >= 0 ? i : modes.Count;
        void Show()
        {
            loading = true;
            box.ItemsSource = Names();   // a mode's name can follow another setting (render scale's 100 %: DLAA under DLSS)
            box.SelectedIndex = Index();
            custom.IsEnabled = box.SelectedIndex == modes.Count;
            loading = false;
        }
        Show();
        _rowMarks.Add(Show);   // the names again after any change (render scale's 100 % follows the anti-aliasing)
        var row = SettingFrame(s, box, Show);
        box.SelectionChanged += (_, _) =>
        {
            if (loading || box.SelectedIndex < 0) return;
            customChosen = box.SelectedIndex == modes.Count;
            if (!customChosen) WriteSetting(s, modes[box.SelectedIndex].Value);
            PresetBroken(s.Key);
            SaveGame();
            foreach (var show in _rowShows) show();
            RefreshMarks();
        };
        return new Border { Child = new StackPanel { Children = { row, custom } } };
    }

    /// <summary>
    /// Writes a setting's value: into <c>graphics</c> for a graphics setting, else as a top-level key.
    /// </summary>
    void WriteSetting(SettingDescription s, float value)
    {
        if (s.Graphics) _game.SetGraphics(s.Key, value);
        else _game.Set(s.Key, value);
    }

    /// <summary>
    /// A continuous setting: a slider and its value, which can be typed (Enter or leaving the box; Esc puts it back).
    /// </summary>
    Border SliderRow(SettingDescription s)
    {
        var scale = new SliderScale(s);

        // The range itself is not mirrored: Min..Max either way.
        var slider = new Slider
        {
            Minimum = scale.Log ? MathF.Log(s.Min) : s.Min, Maximum = scale.Log ? MathF.Log(s.Max) : s.Max, Margin = new(0, 0, 10, 0),
        };
        var text = new TextBox { Width = 78, MinHeight = 25, Padding = new(7, 2), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
        bool loading = false;
        void Show()
        {
            loading = true;
            float v = CurrentValue(s);
            slider.Value = scale.ToSlider(Math.Clamp(v, s.Min, s.Max));
            text.Text = s.Text(v, static t => Tr(t));
            loading = false;
        }
        Show();
        var dock = new DockPanel();
        DockPanel.SetDock(text, Dock.Right);
        dock.Children.Add(text);
        dock.Children.Add(slider);
        var row = SettingFrame(s, dock, Show);
        void Write(float v)
        {
            if (s.Graphics) _game.SetGraphics(s.Key, v);
            else _game.Set(s.Key, v);
            PresetBroken(s.Key);
            RefreshMarks();
        }
        slider.ValueChanged += (_, e) =>
        {
            if (loading) return;
            float v = scale.FromSlider(e.NewValue);
            text.Text = s.Text(v, static t => Tr(t));
            Write(v);
            SaveGameSoon();
        };
        WireTypedValue(s, scale, text, Show, Write);
        return row;
    }

    /// <summary>
    /// The slider row's value box: a value typed into it is written on Enter or when it loses focus; Esc puts the row back.
    /// </summary>
    void WireTypedValue(SettingDescription s, SliderScale scale, TextBox text, Action show, Action<float> write)
    {
        // A value typed as the row shows it: the suffix may stay, the off text is the left end, a comma counts as a decimal point.
        float? Parse(string input)
        {
            if (s.OffBelow is not null
                    && (input.Equals(s.OffText, StringComparison.OrdinalIgnoreCase)
                        || input.Equals(Tr(s.OffText), StringComparison.OrdinalIgnoreCase)))
            {
                return s.Min;
            }
            foreach (string rawSuffix in new[] { Tr(s.Suffix), s.Suffix })
            {
                string suffix = rawSuffix.Trim();
                if (suffix.Length > 0 && input.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    input = input[..^suffix.Length].Trim();
                    break;
                }
            }
            bool parsed = float.TryParse(input.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float n);
            return parsed && float.IsFinite(n) ? scale.Snap(n / s.Scale) : null;
        }
        void Commit()
        {
            // Anything unreadable, or the shown text left as it was, puts the row back.
            if (Parse((text.Text ?? "").Trim()) is { } v && MathF.Abs(v - CurrentValue(s)) > scale.Step / 2)
            {
                write(v);
                SaveGame();
            }
            show();
        }
        text.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                show();
                e.Handled = true;
            }
        };
        text.LostFocus += (_, _) => Commit();
    }

    #endregion

    #region Saving

    /// <summary>
    /// The timer that writes the settings 300 ms after the last change; null before the first.
    /// </summary>
    DispatcherTimer? _graphicsSave;

    /// <summary>
    /// Dragging a slider writes the file once it rests, not on every step.
    /// </summary>
    void SaveGameSoon()
    {
        _graphicsSave ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => SaveGame());
        _graphicsSave.Stop();
        _graphicsSave.Start();
    }

    /// <summary>
    /// Writes the settings file now (a pending timed save stopped), saying so in the status line.
    /// </summary>
    void SaveGame()
    {
        _graphicsSave?.Stop();
        try
        {
            if (_game.Save(_schemaVersion)) Status("Graphics settings saved; the game reads them when it starts.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not write {1}: {2}", GameSettings.FileName, e.Message));
        }
    }

    #endregion
}
