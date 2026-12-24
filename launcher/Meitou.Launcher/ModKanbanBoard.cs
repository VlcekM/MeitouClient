using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Meitou.Localisation;

namespace Meitou.Launcher;

/// <summary>
/// Callbacks connecting <see cref="ModKanbanBoard"/> to <see cref="MainWindow"/>'s mod list and config.
/// </summary>
sealed class ModKanbanActions
{
    /// <summary>
    /// Selects a mod row so the Details side pane updates.
    /// </summary>
    public required Action<ModRow> Select { get; init; }

    /// <summary>
    /// Opens the right-click context menu for <paramref name="row"/> at <paramref name="anchor"/>.
    /// </summary>
    public required Action<ModRow, Control> ContextMenu { get; init; }

    /// <summary>
    /// Moves <paramref name="row"/> into category <paramref name="categoryId"/> (null = uncategorized) at <paramref name="insertIndex"/> among
    /// its same enabled-state peers.
    /// </summary>
    public required Action<ModRow, string?, int> DropMod { get; init; }

    /// <summary>
    /// Creates a new category with the given name and hex color.
    /// </summary>
    public required Action<string, string> CreateCategory { get; init; }

    /// <summary>
    /// Populates the starter Kenshi categories.
    /// </summary>
    public required Action AddStarterCategories { get; init; }

    /// <summary>
    /// Prompts to rename <paramref name="category"/>.
    /// </summary>
    public required Action<ModCategory> RenameCategory { get; init; }

    /// <summary>
    /// Sets <paramref name="category"/>'s color to <paramref name="hex"/>.
    /// </summary>
    public required Action<ModCategory, string> RecolorCategory { get; init; }

    /// <summary>
    /// Moves <paramref name="category"/> left (<c>-1</c>) or right (<c>+1</c>) in load order.
    /// </summary>
    public required Action<ModCategory, int> MoveCategory { get; init; }

    /// <summary>
    /// Enables or disables all visible mods in <paramref name="categoryId"/>.
    /// </summary>
    public required Action<string?, bool> SetCategoryEnabled { get; init; }

    /// <summary>
    /// Deletes <paramref name="category"/> (its mods become uncategorized).
    /// </summary>
    public required Action<ModCategory> DeleteCategory { get; init; }
}

/// <summary>
/// Kanban board for the Mods page: color-coded category columns ordered left-to-right by load order, with drag-and-drop between and within
/// columns, auto-scrolling and inline category creation.
/// </summary>
sealed class ModKanbanBoard : Panel
{
    #region Constants and state

    /// <summary>
    /// Column width in pixels.
    /// </summary>
    const double ColumnWidth = 286;

    /// <summary>
    /// Pointer movement in pixels before a card press begins dragging.
    /// </summary>
    const double DragThreshold = 5;

    /// <summary>
    /// Edge auto-scroll zone in pixels (horizontal board and vertical columns).
    /// </summary>
    const double AutoScrollZone = 56;

    /// <summary>
    /// Max auto-scroll speed in pixels per second.
    /// </summary>
    const double MaxScrollSpeed = 820;

    /// <summary>
    /// Callbacks back into the Mods page.
    /// </summary>
    readonly ModKanbanActions _actions;

    /// <summary>
    /// Horizontal scroller holding all category columns.
    /// </summary>
    readonly ScrollViewer _boardScroll;

    /// <summary>
    /// Horizontal stack of columns inside <see cref="_boardScroll"/>.
    /// </summary>
    readonly StackPanel _columnsHost;

    /// <summary>
    /// Non-hit-testable overlay holding the floating drag ghost and drop line.
    /// </summary>
    readonly Canvas _overlay;

    /// <summary>
    /// Crisp brass horizontal insertion indicator positioned over the hovered column.
    /// </summary>
    readonly Border _dropLine;

    /// <summary>
    /// Floating translucent preview of the dragged mod card.
    /// </summary>
    readonly Border _ghost;

    /// <summary>
    /// Text inside <see cref="_ghost"/>.
    /// </summary>
    readonly TextBlock _ghostText;

    /// <summary>
    /// Live column metadata for drag hit-testing and auto-scrolling.
    /// </summary>
    readonly List<ColumnSlot> _slots = [];

    /// <summary>
    /// Currently selected mod row (highlighted in brass).
    /// </summary>
    ModRow? _selected;

    /// <summary>
    /// Next random color previewed in the "+ New category" card.
    /// </summary>
    string _nextColor = ModCategoryPalette.Colors[0];

    /// <summary>
    /// Card candidate awaiting <see cref="DragThreshold"/> before starting a drag.
    /// </summary>
    ModRow? _pendingRow;

    /// <summary>
    /// Origin pointer position for <see cref="_pendingRow"/>.
    /// </summary>
    Point _pendingOrigin;

    /// <summary>
    /// Actively dragged mod row, or null.
    /// </summary>
    ModRow? _dragged;

    /// <summary>
    /// Latest pointer coordinates relative to this board during drag.
    /// </summary>
    Point _pointer;

    /// <summary>
    /// Currently highlighted target column slot during drag.
    /// </summary>
    ColumnSlot? _hoveredSlot;

    /// <summary>
    /// Computed drop insertion index within <see cref="_hoveredSlot"/>.
    /// </summary>
    int _dropIndex = -1;

    /// <summary>
    /// Whether the auto-scroll animation loop is running.
    /// </summary>
    bool _scrolling;

    /// <summary>
    /// Previous frame timestamp for smooth auto-scroll.
    /// </summary>
    TimeSpan? _lastFrame;

    /// <summary>
    /// One rendered column on the board.
    /// </summary>
    sealed record ColumnSlot(
        string? CategoryId,
        Border Frame,
        ScrollViewer Scroller,
        List<(ModRow Row, Border Card)> EnabledCards,
        List<(ModRow Row, Border Card)> DisabledCards);

    #endregion

    #region Construction and Rebuild

    /// <summary>
    /// Builds the Kanban board host with horizontal scroll, overlay canvas and pointer handlers.
    /// </summary>
    public ModKanbanBoard(ModKanbanActions actions)
    {
        _actions = actions;
        _columnsHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new(2, 2, 12, 8),
        };
        _boardScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _columnsHost,
        };

        _dropLine = new Border
        {
            Height = 3,
            CornerRadius = new(1.5),
            Background = new SolidColorBrush(Color.Parse("#d6b26e")),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, Color = Color.Parse("#b3c4a062") }),
            IsVisible = false,
            IsHitTestVisible = false,
        };
        _ghostText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = MarkdownView.Brush("PaperLight"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = ColumnWidth - 36,
        };
        _ghost = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#e633271d")),
            BorderBrush = new SolidColorBrush(Color.Parse("#ccc4a062")),
            BorderThickness = new(1),
            CornerRadius = new(5),
            Padding = new(10, 7),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 16, Color = Color.Parse("#b3000000") }),
            Child = _ghostText,
            IsVisible = false,
            IsHitTestVisible = false,
        };
        _overlay = new Canvas
        {
            IsHitTestVisible = false,
            Children = { _dropLine, _ghost },
        };

        Children.Add(_boardScroll);
        Children.Add(_overlay);

        AddHandler(PointerMovedEvent, Board_PointerMoved, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, Board_PointerReleased, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => CancelDrag(), Avalonia.Interactivity.RoutingStrategies.Bubble | Avalonia.Interactivity.RoutingStrategies.Direct, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, Board_Wheel, Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    /// <summary>
    /// Updates the highlighted selected card without rebuilding every column.
    /// </summary>
    public void SetSelected(ModRow? row)
    {
        _selected = row;
        foreach (var slot in _slots)
        {
            foreach (var (r, card) in slot.EnabledCards) StyleCardSelection(card, r == row);
            foreach (var (r, card) in slot.DisabledCards) StyleCardSelection(card, r == row);
        }
    }

    /// <summary>
    /// Rebuilds all columns and cards from the current categories and visible mod rows while preserving horizontal and per-column vertical
    /// scroll offsets.
    /// </summary>
    public void Rebuild(IReadOnlyList<ModCategory> categories, IReadOnlyList<ModRow> allMods, bool hideDisabled, ModRow? selected)
    {
        CancelDrag();
        _selected = selected;

        double boardX = _boardScroll.Offset.X;
        var columnScrolls = _slots.ToDictionary(s => s.CategoryId ?? "", s => s.Scroller.Offset.Y, StringComparer.Ordinal);

        _slots.Clear();
        _columnsHost.Children.Clear();

        var validCategoryIds = categories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var shown = allMods.Where(m => m.IsShown).ToList();

        var uncategorized = shown.Where(m => m.Category is null || !validCategoryIds.Contains(m.Category.Id)).ToList();
        _columnsHost.Children.Add(BuildColumn(null, LauncherText.Translate("Uncategorized"), "#7d7466", uncategorized, hideDisabled, -1, categories.Count, columnScrolls));

        for (int i = 0; i < categories.Count; i++)
        {
            var cat = categories[i];
            var mods = shown.Where(m => m.Category?.Id == cat.Id).ToList();
            _columnsHost.Children.Add(BuildColumn(cat, cat.Name, cat.Color, mods, hideDisabled, i, categories.Count, columnScrolls));
        }

        _nextColor = ModCategoryPalette.PickRandom(categories.Select(c => c.Color));
        _columnsHost.Children.Add(BuildNewCategoryColumn(categories));

        _boardScroll.Offset = _boardScroll.Offset.WithX(boardX);
    }

    #endregion

    #region Column and card rendering

    /// <summary>
    /// Builds one Kanban column (either Uncategorized when <paramref name="category"/> is null, or a user category).
    /// </summary>
    Border BuildColumn(ModCategory? category, string title, string colorHex, List<ModRow> rows, bool hideDisabled, int index, int totalCategories,
        Dictionary<string, double> savedScrolls)
    {
        var enabledRows = rows.Where(r => r.Enabled).ToList();
        var disabledRows = hideDisabled ? [] : rows.Where(r => !r.Enabled).ToList();

        var topAccent = new Border
        {
            Height = 3,
            CornerRadius = new(4, 4, 0, 0),
            Background = ModCategoryPalette.Foreground(colorHex),
        };
        DockPanel.SetDock(topAccent, Dock.Top);

        var header = BuildColumnHeader(category, title, colorHex, enabledRows.Count, rows.Count, index, totalCategories);
        DockPanel.SetDock(header, Dock.Top);

        var cardsStack = new StackPanel { Spacing = 5, Margin = new(7, 7, 11, 10) };
        var enabledCards = new List<(ModRow, Border)>(enabledRows.Count);
        var disabledCards = new List<(ModRow, Border)>(disabledRows.Count);

        foreach (var row in enabledRows)
        {
            var card = BuildCard(row);
            enabledCards.Add((row, card));
            cardsStack.Children.Add(card);
        }

        if (enabledRows.Count == 0 && disabledRows.Count == 0)
        {
            cardsStack.Children.Add(new TextBlock
            {
                Text = LauncherText.Translate("Drop mods here"),
                Classes = { "desc" },
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new(8, 22),
                Opacity = 0.72,
            });
        }

        if (disabledRows.Count > 0)
        {
            cardsStack.Children.Add(BuildDisabledDivider(disabledRows.Count));
            foreach (var row in disabledRows)
            {
                var card = BuildCard(row);
                disabledCards.Add((row, card));
                cardsStack.Children.Add(card);
            }
        }

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = cardsStack,
        };
        if (savedScrolls.TryGetValue(category?.Id ?? "", out double y) && y > 0) scroller.Offset = scroller.Offset.WithY(y);

        var dock = new DockPanel();
        dock.Children.Add(topAccent);
        dock.Children.Add(header);
        dock.Children.Add(scroller);

        var frame = new Border
        {
            Classes = { "well" },
            Width = ColumnWidth,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderBrush = category is null ? MarkdownView.Brush("WellBorder") : ModCategoryPalette.Rim(colorHex, 90),
            Child = dock,
        };

        _slots.Add(new ColumnSlot(category?.Id, frame, scroller, enabledCards, disabledCards));
        return frame;
    }

    /// <summary>
    /// Builds the tinted header of a Kanban column: color dot, name, counts, reorder arrows and menu.
    /// </summary>
    Border BuildColumnHeader(ModCategory? category, string title, string colorHex, int enabledCount, int totalCount, int index, int totalCategories)
    {
        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(actionsPanel, Dock.Right);

        if (category is not null)
        {
            var leftBtn = ColumnIconButton("M8,1 L2,6 L8,11 Z", LauncherText.Translate("Move category left"), index > 0,
                () => _actions.MoveCategory(category, -1));
            var rightBtn = ColumnIconButton("M2,1 L8,6 L2,11 Z", LauncherText.Translate("Move category right"), index < totalCategories - 1,
                () => _actions.MoveCategory(category, 1));
            var menuBtn = ColumnIconButton("M1,5 H3.5 V7.5 H1 Z M5.25,5 H7.75 V7.5 H5.25 Z M9.5,5 H12 V7.5 H9.5 Z",
                LauncherText.Translate("Category options"), true, null);
            menuBtn.Click += (_, _) => OpenCategoryMenu(category, menuBtn);

            actionsPanel.Children.Add(leftBtn);
            actionsPanel.Children.Add(rightBtn);
            actionsPanel.Children.Add(menuBtn);
        }

        var leftGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var dot = new Border
        {
            Width = 11,
            Height = 11,
            CornerRadius = new(6),
            Background = ModCategoryPalette.Foreground(colorHex),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (category is not null)
        {
            dot.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(dot, LauncherText.Translate("Click to randomize category color"));
            dot.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(dot).Properties.IsLeftButtonPressed) return;
                _actions.RecolorCategory(category, ModCategoryPalette.PickRandom([], category.Color));
                e.Handled = true;
            };
        }

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = MarkdownView.Brush("PaperLight"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = category is null ? 190 : 126,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(titleText, title);

        var countChip = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#99080605")),
            BorderBrush = MarkdownView.Brush("PlateRimSoft"),
            BorderThickness = new(1),
            CornerRadius = new(3),
            Padding = new(5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = enabledCount + "/" + totalCount,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = MarkdownView.Brush("Quiet"),
            },
        };

        leftGroup.Children.Add(dot);
        leftGroup.Children.Add(titleText);
        leftGroup.Children.Add(countChip);

        var dock = new DockPanel();
        dock.Children.Add(actionsPanel);
        dock.Children.Add(leftGroup);

        return new Border
        {
            Background = category is null ? new SolidColorBrush(Color.Parse("#80161210")) : ModCategoryPalette.Tint(colorHex, 30),
            BorderBrush = MarkdownView.Brush("PlateRimSoft"),
            BorderThickness = new(0, 0, 0, 1),
            Padding = new(10, 7, 6, 7),
            Child = dock,
        };
    }

    /// <summary>
    /// Compact icon button in a column header.
    /// </summary>
    static Button ColumnIconButton(string pathData, string tooltip, bool enabled, Action? onClick)
    {
        var button = new Button
        {
            Classes = { "icon" },
            MinWidth = 22,
            MinHeight = 22,
            Padding = new(4, 3),
            IsEnabled = enabled,
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Width = 10,
                Height = 10,
                Stretch = Stretch.Uniform,
            },
        };
        ToolTip.SetTip(button, tooltip);
        if (onClick is not null) button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>
    /// Opens the category options flyout (rename, randomize color, palette picker, enable/disable all, delete).
    /// </summary>
    void OpenCategoryMenu(ModCategory category, Control anchor)
    {
        var menu = new MenuFlyout();

        var rename = new MenuItem { Header = LauncherText.Translate("Rename category") };
        rename.Click += (_, _) => _actions.RenameCategory(category);
        menu.Items.Add(rename);

        var randomColor = new MenuItem { Header = LauncherText.Translate("Randomize color") };
        randomColor.Click += (_, _) => _actions.RecolorCategory(category, ModCategoryPalette.PickRandom([], category.Color));
        menu.Items.Add(randomColor);

        var pickColor = new MenuItem { Header = LauncherText.Translate("Pick color") };
        foreach (string hex in ModCategoryPalette.Colors)
        {
            var swatch = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            swatch.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new(7),
                Background = ModCategoryPalette.Foreground(hex),
                BorderBrush = hex.Equals(category.Color, StringComparison.OrdinalIgnoreCase)
                    ? MarkdownView.Brush("PaperLight")
                    : MarkdownView.Brush("PlateRimSoft"),
                BorderThickness = new(1),
            });
            swatch.Children.Add(new TextBlock { Text = hex.ToUpperInvariant(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem { Header = swatch };
            item.Click += (_, _) => _actions.RecolorCategory(category, hex);
            pickColor.Items.Add(item);
        }
        menu.Items.Add(pickColor);

        menu.Items.Add(new Separator());

        var enableAll = new MenuItem { Header = LauncherText.Translate("Enable all in category") };
        enableAll.Click += (_, _) => _actions.SetCategoryEnabled(category.Id, true);
        menu.Items.Add(enableAll);

        var disableAll = new MenuItem { Header = LauncherText.Translate("Disable all in category") };
        disableAll.Click += (_, _) => _actions.SetCategoryEnabled(category.Id, false);
        menu.Items.Add(disableAll);

        menu.Items.Add(new Separator());

        var delete = new MenuItem { Header = LauncherText.Translate("Delete category") };
        delete.Click += (_, _) => _actions.DeleteCategory(category);
        menu.Items.Add(delete);

        menu.ShowAt(anchor);
    }

    /// <summary>
    /// Subtle horizontal separator placed between enabled mods and disabled mods inside a column.
    /// </summary>
    static DockPanel BuildDisabledDivider(int count)
    {
        var label = new TextBlock
        {
            Text = Loc.Format(LauncherText.Translate("Disabled ({1})"), count),
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = MarkdownView.Brush("Quiet"),
            Margin = new(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(label, Dock.Left);
        var rule = new Border { Classes = { "rule-soft" }, VerticalAlignment = VerticalAlignment.Center };
        var dock = new DockPanel { Margin = new(0, 6, 0, 2) };
        dock.Children.Add(label);
        dock.Children.Add(rule);
        return dock;
    }

    /// <summary>
    /// Builds one draggable mod card inside a Kanban column (no vertical left bar; selection uses background fill and rim).
    /// </summary>
    Border BuildCard(ModRow row)
    {
        var check = new CheckBox
        {
            IsChecked = row.Enabled,
            MinHeight = 20,
            Padding = new(0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(0, 0, 6, 0),
        };
        check.IsCheckedChanged += (_, _) =>
        {
            bool next = check.IsChecked == true;
            if (row.Enabled != next) row.Enabled = next;
        };
        DockPanel.SetDock(check, Dock.Left);

        var topDock = new DockPanel();
        topDock.Children.Add(check);

        if (row.HasLoadOrder)
        {
            var orderBadge = new TextBlock
            {
                Text = row.LoadOrderText,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = MarkdownView.Brush("BrassLight"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(6, 0, 0, 0),
            };
            DockPanel.SetDock(orderBadge, Dock.Right);
            topDock.Children.Add(orderBadge);
        }

        var nameText = new TextBlock
        {
            Text = row.Name,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = row.Enabled ? MarkdownView.Brush("PaperLight") : MarkdownView.Brush("Quiet"),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        topDock.Children.Add(nameText);

        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(topDock);

        var badges = BuildCardMetaRow(row);
        if (badges is not null) body.Children.Add(badges);

        var card = new Border
        {
            CornerRadius = new(4),
            BorderThickness = new(1),
            Padding = new(8, 6),
            Opacity = row.Enabled ? 1.0 : 0.62,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = body,
        };
        StyleCardSelection(card, row == _selected);

        card.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(card);
            if (point.Properties.IsRightButtonPressed)
            {
                _actions.Select(row);
                _actions.ContextMenu(row, card);
                e.Handled = true;
                return;
            }

            if (!point.Properties.IsLeftButtonPressed || IsInsideControl(e.Source as Visual)) return;

            _actions.Select(row);
            _pendingRow = row;
            _pendingOrigin = e.GetPosition(this);
        };

        return card;
    }

    /// <summary>
    /// Compact metadata row on a Kanban card: conflict badge, code/plugin/warning pills and author.
    /// </summary>
    static WrapPanel? BuildCardMetaRow(ModRow row)
    {
        var wrap = new WrapPanel { ItemSpacing = 5, LineSpacing = 3 };

        if (row.HasConflict)
        {
            var pill = new Border
            {
                Background = row.ConflictBackground,
                BorderBrush = row.ConflictBorder,
                BorderThickness = new(1),
                CornerRadius = new(3),
                Padding = new(5, 1),
                Child = new TextBlock
                {
                    Text = row.ConflictBadge,
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = row.ConflictForeground,
                },
            };
            if (row.ConflictTip is { } tip) ToolTip.SetTip(pill, tip);
            wrap.Children.Add(pill);
        }

        if (row.HasWarning || row.Blanks.Count > 0)
        {
            var warnPill = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#30c8523d")),
                BorderBrush = new SolidColorBrush(Color.Parse("#99c8523d")),
                BorderThickness = new(1),
                CornerRadius = new(3),
                Padding = new(5, 1),
                Child = new TextBlock
                {
                    Text = LauncherText.Translate("Warning"),
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#e0745f")),
                },
            };
            ToolTip.SetTip(warnPill, row.Notes);
            wrap.Children.Add(warnPill);
        }

        if (row.HasCodeNote)
        {
            wrap.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#2693c9bf")),
                BorderBrush = new SolidColorBrush(Color.Parse("#7393c9bf")),
                BorderThickness = new(1),
                CornerRadius = new(3),
                Padding = new(5, 1),
                Child = new TextBlock
                {
                    Text = LauncherText.Translate("Code"),
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#93c9bf")),
                },
            });
        }
        else if (row.HasIncompatiblePlugin)
        {
            wrap.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#26e59d84")),
                BorderBrush = new SolidColorBrush(Color.Parse("#73e59d84")),
                BorderThickness = new(1),
                CornerRadius = new(3),
                Padding = new(5, 1),
                Child = new TextBlock
                {
                    Text = "RE_Kenshi",
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#e59d84")),
                },
            });
        }

        if (row.Mod.Header is { Author.Length: > 0 } h)
        {
            wrap.Children.Add(new TextBlock
            {
                Text = h.Author,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = MarkdownView.Brush("Quiet"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 140,
            });
        }

        return wrap.Children.Count > 0 ? wrap : null;
    }

    /// <summary>
    /// Applies selected or default surface fill and rim to a Kanban card.
    /// </summary>
    static void StyleCardSelection(Border card, bool selected)
    {
        card.Background = new SolidColorBrush(Color.Parse(selected ? "#e0403226" : "#8c171310"));
        card.BorderBrush = new SolidColorBrush(Color.Parse(selected ? "#b8c4a062" : "#1fafa68b"));
    }

    /// <summary>
    /// Rightmost "+ New category" panel with inline name entry, random color preview and optional starter categories button.
    /// </summary>
    Border BuildNewCategoryColumn(IReadOnlyList<ModCategory> categories)
    {
        var colorDot = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new(7),
            Background = ModCategoryPalette.Foreground(_nextColor),
            BorderBrush = MarkdownView.Brush("PlateRim"),
            BorderThickness = new(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(colorDot, LauncherText.Translate("Click to pick another random color"));
        colorDot.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(colorDot).Properties.IsLeftButtonPressed) return;
            _nextColor = ModCategoryPalette.PickRandom(categories.Select(c => c.Color), _nextColor);
            colorDot.Background = ModCategoryPalette.Foreground(_nextColor);
            e.Handled = true;
        };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(colorDot);
        titleRow.Children.Add(new TextBlock
        {
            Text = LauncherText.Translate("New category"),
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = MarkdownView.Brush("PaperLight"),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var nameBox = new TextBox { PlaceholderText = LauncherText.Translate("Category name") };
        void Submit()
        {
            string name = nameBox.Text?.Trim() ?? "";
            if (name.Length == 0) return;

            _actions.CreateCategory(name, _nextColor);
        }

        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Submit();
            e.Handled = true;
        };

        var addBtn = new Button
        {
            Content = LauncherText.Translate("Add category"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        addBtn.Click += (_, _) => Submit();

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(titleRow);
        stack.Children.Add(nameBox);
        stack.Children.Add(addBtn);

        if (categories.Count == 0)
        {
            stack.Children.Add(new Border { Classes = { "rule-soft" }, Margin = new(0, 4) });
            stack.Children.Add(new TextBlock
            {
                Text = LauncherText.Translate("Or start with common Kenshi load-order categories, each with its own color:"),
                Classes = { "desc" },
                TextWrapping = TextWrapping.Wrap,
            });
            var starterBtn = new Button
            {
                Content = LauncherText.Translate("Add starter categories"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            starterBtn.Click += (_, _) => _actions.AddStarterCategories();
            stack.Children.Add(starterBtn);
        }

        return new Border
        {
            Classes = { "warm-well" },
            Width = 248,
            Padding = new(12),
            VerticalAlignment = VerticalAlignment.Top,
            Child = stack,
        };
    }

    #endregion

    #region Drag-and-drop and scrolling

    /// <summary>
    /// Shift+wheel scrolls the Kanban board horizontally.
    /// </summary>
    void Board_Wheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Shift || e.Delta.Y == 0) return;

        double max = Math.Max(0, _boardScroll.Extent.Width - _boardScroll.Viewport.Width);
        _boardScroll.Offset = _boardScroll.Offset.WithX(Math.Clamp(_boardScroll.Offset.X - e.Delta.Y * 110, 0, max));
        e.Handled = true;
    }

    /// <summary>
    /// Promotes a pending card press into an active drag, moves the floating ghost and updates the drop indicator.
    /// </summary>
    void Board_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null)
        {
            if (_pendingRow is null) return;
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _pendingRow = null;
                return;
            }

            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _pendingOrigin.X) < DragThreshold && Math.Abs(pos.Y - _pendingOrigin.Y) < DragThreshold) return;

            StartDrag(_pendingRow, e);
            _pendingRow = null;
        }

        _pointer = e.GetPosition(this);
        PositionGhost();
        UpdateDropTarget();
        EnsureAutoScroll();
    }

    /// <summary>
    /// Drops the dragged mod into the hovered column and slot.
    /// </summary>
    void Board_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pendingRow = null;
        if (_dragged is null) return;

        var dragged = _dragged;
        var slot = _hoveredSlot;
        int index = _dropIndex;
        e.Pointer.Capture(null);
        CancelDrag();

        if (slot is not null && index >= 0) _actions.DropMod(dragged, slot.CategoryId, index);
    }

    /// <summary>
    /// Starts dragging <paramref name="row"/> across the board.
    /// </summary>
    void StartDrag(ModRow row, PointerEventArgs e)
    {
        _dragged = row;
        _pointer = e.GetPosition(this);
        _ghostText.Text = row.HasLoadOrder ? row.LoadOrderText + "  " + row.Name : row.Name;
        _ghost.IsVisible = true;
        e.Pointer.Capture(this);
        PositionGhost();
        UpdateDropTarget();
        EnsureAutoScroll();
    }

    /// <summary>
    /// Cancels any active drag and hides visual indicators.
    /// </summary>
    void CancelDrag()
    {
        _pendingRow = null;
        _dragged = null;
        _dropIndex = -1;
        _scrolling = false;
        _ghost.IsVisible = false;
        _dropLine.IsVisible = false;
        if (_hoveredSlot is not null)
        {
            _hoveredSlot.Frame.BorderThickness = new(1);
            _hoveredSlot = null;
        }
    }

    /// <summary>
    /// Places the floating drag ghost slightly offset from the cursor.
    /// </summary>
    void PositionGhost()
    {
        Canvas.SetLeft(_ghost, Math.Clamp(_pointer.X + 12, 4, Math.Max(4, Bounds.Width - 180)));
        Canvas.SetTop(_ghost, Math.Clamp(_pointer.Y - 14, 4, Math.Max(4, Bounds.Height - 40)));
    }

    /// <summary>
    /// Finds which column sits under the cursor and calculates the exact card insertion slot and brass drop bar position.
    /// </summary>
    void UpdateDropTarget()
    {
        if (_dragged is null) return;

        var hit = FindHoveredSlot(_pointer.X);
        if (_hoveredSlot != hit)
        {
            if (_hoveredSlot is not null) _hoveredSlot.Frame.BorderThickness = new(1);
            _hoveredSlot = hit;
            if (_hoveredSlot is not null) _hoveredSlot.Frame.BorderThickness = new(2);
        }

        if (hit is null)
        {
            _dropIndex = -1;
            _dropLine.IsVisible = false;
            return;
        }

        var cards = _dragged.Enabled ? hit.EnabledCards : hit.DisabledCards;
        int insertIndex = cards.Count;
        double lineY = 0;

        if (hit.Scroller.TranslatePoint(new Point(0, 0), this) is not { } scrollerOrigin)
        {
            _dropLine.IsVisible = false;
            return;
        }

        double minY = scrollerOrigin.Y + 4;
        double maxY = scrollerOrigin.Y + Math.Max(8, hit.Scroller.Bounds.Height - 6);
        lineY = minY;

        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i].Card;
            if (card.TranslatePoint(new Point(0, 0), this) is not { } top) continue;

            double bottom = top.Y + card.Bounds.Height;
            double mid = (top.Y + bottom) * 0.5;
            if (_pointer.Y < mid)
            {
                insertIndex = i;
                lineY = top.Y - 2.5;
                break;
            }

            lineY = bottom + 2.5;
        }

        _dropIndex = insertIndex;
        if (hit.Frame.TranslatePoint(new Point(0, 0), this) is { } frameOrigin)
        {
            Canvas.SetLeft(_dropLine, frameOrigin.X + 8);
            Canvas.SetTop(_dropLine, Math.Clamp(lineY, minY, maxY));
            _dropLine.Width = Math.Max(40, hit.Frame.Bounds.Width - 20);
            _dropLine.IsVisible = true;
        }
    }

    /// <summary>
    /// Returns the column whose horizontal span contains <paramref name="x"/> (or nearest column when dragging near an edge).
    /// </summary>
    ColumnSlot? FindHoveredSlot(double x)
    {
        ColumnSlot? nearest = null;
        double bestDistance = double.MaxValue;
        foreach (var slot in _slots)
        {
            if (slot.Frame.TranslatePoint(new Point(0, 0), this) is not { } origin) continue;

            double left = origin.X;
            double right = left + slot.Frame.Bounds.Width;
            if (x >= left && x <= right) return slot;

            double dist = x < left ? left - x : x - right;
            if (dist < bestDistance)
            {
                bestDistance = dist;
                nearest = slot;
            }
        }

        return bestDistance < 60 ? nearest : null;
    }

    /// <summary>
    /// Starts the horizontal/vertical drag auto-scroll loop when near any scroll edge.
    /// </summary>
    void EnsureAutoScroll()
    {
        if (_scrolling || _dragged is null) return;
        if (HorizontalScrollVelocity() == 0 && VerticalScrollVelocity() == 0) return;

        _scrolling = true;
        _lastFrame = null;
        RequestFrame();
    }

    /// <summary>
    /// Requests the next animation frame from the top-level window.
    /// </summary>
    void RequestFrame()
    {
        if (TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(AutoScrollFrame);
        else _scrolling = false;
    }

    /// <summary>
    /// Advances horizontal board scrolling and hovered column vertical scrolling while dragging near edges.
    /// </summary>
    void AutoScrollFrame(TimeSpan now)
    {
        if (_dragged is null)
        {
            _scrolling = false;
            return;
        }

        double vx = HorizontalScrollVelocity();
        double vy = VerticalScrollVelocity();
        if (vx == 0 && vy == 0)
        {
            _scrolling = false;
            return;
        }

        double dt = _lastFrame is { } last ? Math.Min(0.05, (now - last).TotalSeconds) : 1 / 60.0;
        _lastFrame = now;

        if (vx != 0)
        {
            double maxX = Math.Max(0, _boardScroll.Extent.Width - _boardScroll.Viewport.Width);
            _boardScroll.Offset = _boardScroll.Offset.WithX(Math.Clamp(_boardScroll.Offset.X + vx * dt, 0, maxX));
        }

        if (vy != 0 && _hoveredSlot is { } slot)
        {
            double maxY = Math.Max(0, slot.Scroller.Extent.Height - slot.Scroller.Viewport.Height);
            slot.Scroller.Offset = slot.Scroller.Offset.WithY(Math.Clamp(slot.Scroller.Offset.Y + vy * dt, 0, maxY));
        }

        UpdateDropTarget();
        RequestFrame();
    }

    /// <summary>
    /// Horizontal auto-scroll velocity when the dragged card nears the left or right border of the board.
    /// </summary>
    double HorizontalScrollVelocity()
    {
        if (Bounds.Width <= 0) return 0;
        if (_pointer.X < AutoScrollZone) return -MaxScrollSpeed * Math.Clamp((AutoScrollZone - _pointer.X) / AutoScrollZone, 0, 1);

        double right = Bounds.Width - _pointer.X;
        if (right < AutoScrollZone) return MaxScrollSpeed * Math.Clamp((AutoScrollZone - right) / AutoScrollZone, 0, 1);

        return 0;
    }

    /// <summary>
    /// Vertical auto-scroll velocity inside the currently hovered column.
    /// </summary>
    double VerticalScrollVelocity()
    {
        if (_hoveredSlot is not { } slot) return 0;
        if (slot.Scroller.TranslatePoint(new Point(0, 0), this) is not { } top) return 0;

        double y = _pointer.Y - top.Y;
        double h = slot.Scroller.Bounds.Height;
        if (h <= 0) return 0;

        if (y < AutoScrollZone) return -MaxScrollSpeed * Math.Clamp((AutoScrollZone - y) / AutoScrollZone, 0, 1);
        if (h - y < AutoScrollZone) return MaxScrollSpeed * Math.Clamp((AutoScrollZone - (h - y)) / AutoScrollZone, 0, 1);

        return 0;
    }

    /// <summary>
    /// Whether <paramref name="source"/> is inside an interactive child control (checkbox or button) that handles its own click.
    /// </summary>
    static bool IsInsideControl(Visual? source)
    {
        for (var v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is CheckBox or Button or TextBox) return true;
        }

        return false;
    }

    #endregion
}
