using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Meitou.Content;
using Meitou.Localisation;

namespace Meitou.Launcher;

/// <summary>
/// Full-featured conflict inspection overlay shown inside <c>SetupHost</c> when the player clicks <b>Check conflicts</b>.
/// </summary>
static class ModConflictsView
{
    /// <summary>
    /// Maximum record or asset conflict lines expanded per mod pair before truncating.
    /// </summary>
    const int MaxExpandedEntries = 60;

    /// <summary>
    /// Builds the conflict report plate for <paramref name="rawReport"/>.
    /// </summary>
    public static Control Build(
        ModConflictReport rawReport,
        bool hideExpectedPatches,
        Action<bool> onHidePatchesChanged,
        Action onRescan,
        Action<string> onCopyReport,
        Action onClose)
    {
        bool showDependencies = false;
        string search = "";
        bool hidePatches = hideExpectedPatches;

        var listHost = new StackPanel { Spacing = 8, Margin = new(0, 0, 10, 4) };
        var statsHost = new Grid { ColumnDefinitions = new("*,*,*,*"), ColumnSpacing = 8 };
        var conflictsTab = new Avalonia.Controls.Primitives.ToggleButton { Classes = { "tab" }, IsChecked = true };
        var depsTab = new Avalonia.Controls.Primitives.ToggleButton { Classes = { "tab" } };
        var hidePatchesBox = new CheckBox
        {
            IsChecked = hidePatches,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = LauncherText.Translate("Hide expected patch overrides"),
                FontSize = 12.5,
                FontWeight = FontWeight.Medium,
            },
        };
        ToolTip.SetTip(hidePatchesBox,
            LauncherText.Translate("Hide overrides where the later mod lists the earlier mod in its .mod header dependencies or references"));

        var searchBox = new TextBox
        {
            Width = 260,
            PlaceholderText = LauncherText.Translate("Filter by mod, record or file"),
        };

        void Refresh()
        {
            var report = rawReport.Filtered(hidePatches);
            RebuildStats(statsHost, report);
            conflictsTab.Content = Loc.Format(LauncherText.Translate("Conflicts ({1})"), report.Pairs.Count);
            depsTab.Content = Loc.Format(LauncherText.Translate("Dependencies ({1})"), report.Dependencies.Count);

            listHost.Children.Clear();
            if (showDependencies) PopulateDependencies(listHost, report, search);
            else PopulatePairs(listHost, report, search);
        }

        conflictsTab.Click += (_, _) =>
        {
            showDependencies = false;
            conflictsTab.IsChecked = true;
            depsTab.IsChecked = false;
            Refresh();
        };
        depsTab.Click += (_, _) =>
        {
            showDependencies = true;
            conflictsTab.IsChecked = false;
            depsTab.IsChecked = true;
            Refresh();
        };
        hidePatchesBox.IsCheckedChanged += (_, _) =>
        {
            hidePatches = hidePatchesBox.IsChecked == true;
            onHidePatchesChanged(hidePatches);
            Refresh();
        };
        searchBox.TextChanged += (_, _) =>
        {
            search = searchBox.Text?.Trim() ?? "";
            Refresh();
        };

        Refresh();

        var header = BuildHeader(rawReport.EnabledCount, onClose);
        DockPanel.SetDock(header, Dock.Top);

        var topDeck = BuildFilterDeck(statsHost, conflictsTab, depsTab, searchBox, hidePatchesBox);
        DockPanel.SetDock(topDeck, Dock.Top);

        var footer = BuildFooter(() => onCopyReport(FormatPlainText(rawReport.Filtered(hidePatches))), onRescan, onClose);
        DockPanel.SetDock(footer, Dock.Bottom);

        var scroller = new Border
        {
            Classes = { "well" },
            Padding = new(10, 10, 4, 10),
            Child = new ScrollViewer
            {
                Classes = { "page" },
                Content = listHost,
            },
        };

        var layout = new DockPanel();
        layout.Children.Add(header);
        layout.Children.Add(topDeck);
        layout.Children.Add(footer);
        layout.Children.Add(scroller);

        var tint = new Border { Background = MarkdownView.Brush("PlateTintOverlay"), Padding = new(18, 16), Child = layout };
        var rust = new Border { Background = MarkdownView.Brush("PlateSurface"), CornerRadius = new(7), ClipToBounds = true, Child = tint };
        var plate = new Border
        {
            Classes = { "plate" },
            MaxWidth = 980,
            MaxHeight = 760,
            Width = 940,
            Height = 700,
            Padding = new(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = rust,
        };
        plate.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            onClose();
            e.Handled = true;
        };

        return plate;
    }

    /// <summary>
    /// Builds the modal header with title, enabled count and close button.
    /// </summary>
    static Border BuildHeader(int enabledCount, Action onClose)
    {
        var closeBtn = new Button { Classes = { "chrome", "close" } };
        closeBtn.Content = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"),
            StrokeThickness = 1.8,
        };
        ToolTip.SetTip(closeBtn, LauncherText.Translate("Close"));
        closeBtn.Click += (_, _) => onClose();
        DockPanel.SetDock(closeBtn, Dock.Right);

        var aside = new TextBlock
        {
            Classes = { "aside" },
            Text = Loc.Format(LauncherText.Translate("{1} enabled mods scanned"), enabledCount),
            Margin = new(0, 0, 10, 0),
        };
        DockPanel.SetDock(aside, Dock.Right);

        var dock = new DockPanel();
        dock.Children.Add(closeBtn);
        dock.Children.Add(aside);
        dock.Children.Add(new TextBlock { Text = LauncherText.Translate("Mod conflicts") });

        return new Border { Classes = { "header" }, Margin = new(0, 0, 0, 10), Child = dock };
    }

    /// <summary>
    /// Builds the stats row and filter controls above the conflict list.
    /// </summary>
    static Border BuildFilterDeck(Grid statsHost, Control conflictsTab, Control depsTab, TextBox searchBox, CheckBox hidePatchesBox)
    {
        var tabTrack = new Border
        {
            Classes = { "tab-track" },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                Children = { conflictsTab, depsTab },
            },
        };
        DockPanel.SetDock(tabTrack, Dock.Left);

        var rightControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { hidePatchesBox, searchBox },
        };
        DockPanel.SetDock(rightControls, Dock.Right);

        var filterBar = new DockPanel();
        filterBar.Children.Add(rightControls);
        filterBar.Children.Add(tabTrack);

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(statsHost);
        stack.Children.Add(filterBar);

        return new Border { Classes = { "warm-well" }, Padding = new(12, 10), Margin = new(0, 0, 0, 10), Child = stack };
    }

    /// <summary>
    /// Refreshes the 4 summary stat chips.
    /// </summary>
    static void RebuildStats(Grid grid, ModConflictReport report)
    {
        grid.Children.Clear();
        int affected = report.ByMod.Values.Count(m => m.Status != ModConflictStatus.None || m.DependencyIssues.Count > 0);
        AddStatChip(grid, 0, LauncherText.Translate("Affected mods"), affected.ToString(), affected > 0 ? "BrassLight" : "Good");
        AddStatChip(grid, 1, LauncherText.Translate("Record conflicts"), report.RecordConflictCount.ToString(), report.RecordConflictCount > 0 ? "BadBright" : "Good");
        AddStatChip(grid, 2, LauncherText.Translate("Asset overrides"), report.AssetConflictCount.ToString(), report.AssetConflictCount > 0 ? "BrassLight" : "Good");
        AddStatChip(grid, 3, LauncherText.Translate("Dependency issues"), report.Dependencies.Count.ToString(), report.Dependencies.Count > 0 ? "BadBright" : "Good");
    }

    /// <summary>
    /// Adds one stat chip to <paramref name="grid"/>.
    /// </summary>
    static void AddStatChip(Grid grid, int col, string label, string value, string brushKey)
    {
        var chip = new Border
        {
            Classes = { "well" },
            Padding = new(12, 8),
            Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = label, Classes = { "desc" } },
                    new TextBlock { Text = value, FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = MarkdownView.Brush(brushKey) },
                },
            },
        };
        Grid.SetColumn(chip, col);
        grid.Children.Add(chip);
    }

    /// <summary>
    /// Populates the expandable mod-pair conflict cards.
    /// </summary>
    static void PopulatePairs(StackPanel host, ModConflictReport report, string search)
    {
        var pairs = report.Pairs.Where(p => MatchesSearch(p, search)).ToList();
        if (pairs.Count == 0)
        {
            string message = report.Pairs.Count == 0
                ? Loc.Format(LauncherText.Translate("No conflicts found among {1} enabled mods."), report.EnabledCount)
                : LauncherText.Translate("No conflicts match the filter.");
            host.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = MarkdownView.Brush(report.Pairs.Count == 0 ? "Good" : "Quiet"),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new(16, 48),
            });
            return;
        }

        for (int i = 0; i < pairs.Count; i++) host.Children.Add(BuildPairCard(pairs[i], expanded: i == 0 && pairs.Count <= 8));
    }

    /// <summary>
    /// Builds one expandable conflict card for a pair of mods.
    /// </summary>
    static Border BuildPairCard(ModPairConflict pair, bool expanded)
    {
        var chevron = new TextBlock
        {
            Text = expanded ? "▾" : "▸",
            FontSize = 14,
            Foreground = MarkdownView.Brush("BrassLight"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(0, 0, 8, 0),
        };

        var titleWrap = new WrapPanel { ItemSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        titleWrap.Children.Add(new TextBlock
        {
            Text = pair.EarlierMod,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#e0745f")),
        });
        titleWrap.Children.Add(new TextBlock
        {
            Text = LauncherText.Translate("overridden by"),
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Foreground = MarkdownView.Brush("Quiet"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleWrap.Children.Add(new TextBlock
        {
            Text = pair.LaterMod,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = MarkdownView.Brush("Good"),
        });

        if (pair.IsExpectedPatch)
        {
            titleWrap.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#29afa68b")),
                BorderBrush = MarkdownView.Brush("PlateRimSoft"),
                BorderThickness = new(1),
                CornerRadius = new(3),
                Padding = new(5, 1),
                Child = new TextBlock
                {
                    Text = LauncherText.Translate("Patch"),
                    FontSize = 10.5,
                    Foreground = MarkdownView.Brush("Quiet"),
                },
            });
        }

        var countParts = new List<string>();
        if (pair.Records.Count > 0) countParts.Add(Loc.Format(LauncherText.Translate("{1} records"), pair.Records.Count));
        if (pair.Assets.Count > 0) countParts.Add(Loc.Format(LauncherText.Translate("{1} files"), pair.Assets.Count));

        var countsText = new TextBlock
        {
            Text = string.Join(" · ", countParts),
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Foreground = MarkdownView.Brush("BrassLight"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(10, 0, 0, 0),
        };
        DockPanel.SetDock(countsText, Dock.Right);
        DockPanel.SetDock(chevron, Dock.Left);

        var headerDock = new DockPanel();
        headerDock.Children.Add(chevron);
        headerDock.Children.Add(countsText);
        headerDock.Children.Add(titleWrap);

        var headerBtn = new Border
        {
            Background = Brushes.Transparent,
            Padding = new(10, 8),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = headerDock,
        };

        var detailsHost = new Border
        {
            Classes = { "well" },
            Margin = new(8, 0, 8, 8),
            Padding = new(10, 8),
            IsVisible = expanded,
        };
        if (expanded) detailsHost.Child = BuildPairDetails(pair);

        headerBtn.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(headerBtn).Properties.IsLeftButtonPressed) return;

            bool open = !detailsHost.IsVisible;
            if (open && detailsHost.Child is null) detailsHost.Child = BuildPairDetails(pair);
            detailsHost.IsVisible = open;
            chevron.Text = open ? "▾" : "▸";
            e.Handled = true;
        };

        return new Border
        {
            Classes = { "warm-well" },
            Child = new StackPanel { Children = { headerBtn, detailsHost } },
        };
    }

    /// <summary>
    /// Builds the expanded record- and asset-level details inside a mod-pair card.
    /// </summary>
    static StackPanel BuildPairDetails(ModPairConflict pair)
    {
        var stack = new StackPanel { Spacing = 6 };

        if (pair.Records.Count > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = LauncherText.Translate("Conflicting records").ToUpperInvariant(),
                Classes = { "caps" },
            });
            foreach (var rec in pair.Records.Take(MaxExpandedEntries))
            {
                var line = new StackPanel { Spacing = 1, Margin = new(0, 0, 0, 4) };
                var titleRow = new WrapPanel { ItemSpacing = 6 };
                titleRow.Children.Add(new TextBlock
                {
                    Text = "[" + ModConflictCheck.RecordTypeName(rec.RecordType) + "]",
                    FontSize = 11.5,
                    FontFamily = MarkdownView.Mono,
                    Foreground = MarkdownView.Brush("BrassLight"),
                });
                titleRow.Children.Add(new TextBlock
                {
                    Text = rec.RecordName,
                    FontSize = 12.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = MarkdownView.Brush("PaperLight"),
                });
                titleRow.Children.Add(new TextBlock
                {
                    Text = "(" + rec.StringId + ")",
                    FontSize = 11,
                    FontFamily = MarkdownView.Mono,
                    Foreground = MarkdownView.Brush("Quiet"),
                });
                line.Children.Add(titleRow);

                const int maxFields = 10;
                string fields = string.Join(", ", rec.Fields.Take(maxFields));
                if (rec.Fields.Count > maxFields) fields = Loc.Format(LauncherText.Translate("{1} and {2} more"), fields, rec.Fields.Count - maxFields);
                line.Children.Add(new TextBlock
                {
                    Text = fields,
                    FontSize = 11.5,
                    FontWeight = FontWeight.Medium,
                    Foreground = MarkdownView.Brush("Quiet"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new(8, 0, 0, 0),
                });
                stack.Children.Add(line);
            }

            if (pair.Records.Count > MaxExpandedEntries)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = Loc.Format(LauncherText.Translate("and {1} more"), pair.Records.Count - MaxExpandedEntries),
                    Classes = { "desc" },
                });
            }
        }

        if (pair.Assets.Count > 0)
        {
            if (pair.Records.Count > 0) stack.Children.Add(new Border { Classes = { "rule-soft" }, Margin = new(0, 4) });
            stack.Children.Add(new TextBlock
            {
                Text = LauncherText.Translate("Overridden asset files").ToUpperInvariant(),
                Classes = { "caps" },
            });
            foreach (var asset in pair.Assets.Take(MaxExpandedEntries))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = asset.RelativePath,
                    FontSize = 11.5,
                    FontFamily = MarkdownView.Mono,
                    Foreground = MarkdownView.Brush("Main"),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            if (pair.Assets.Count > MaxExpandedEntries)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = Loc.Format(LauncherText.Translate("and {1} more"), pair.Assets.Count - MaxExpandedEntries),
                    Classes = { "desc" },
                });
            }
        }

        return stack;
    }

    /// <summary>
    /// Populates the Dependencies tab of the conflict dialog.
    /// </summary>
    static void PopulateDependencies(StackPanel host, ModConflictReport report, string search)
    {
        var deps = report.Dependencies
            .Where(d => search.Length == 0
                || d.Mod.Contains(search, StringComparison.OrdinalIgnoreCase)
                || d.Dependency.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (deps.Count == 0)
        {
            string message = report.Dependencies.Count == 0
                ? LauncherText.Translate("All header dependencies are met in load order.")
                : LauncherText.Translate("No dependency issues match the filter.");
            host.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = MarkdownView.Brush(report.Dependencies.Count == 0 ? "Good" : "Quiet"),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new(16, 48),
            });
            return;
        }

        foreach (var dep in deps)
        {
            string reason = dep.LoadedAfter
                ? LauncherText.Translate("Loads after the mod that requires it")
                : LauncherText.Translate("Missing or disabled");
            var row = new Border
            {
                Classes = { "warm-well" },
                Padding = new(12, 8),
                Child = new DockPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = reason,
                            FontSize = 12,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = MarkdownView.Brush("BadBright"),
                            VerticalAlignment = VerticalAlignment.Center,
                            [DockPanel.DockProperty] = Dock.Right,
                        },
                        new StackPanel
                        {
                            Spacing = 2,
                            Children =
                            {
                                new TextBlock { Text = dep.Mod, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = MarkdownView.Brush("PaperLight") },
                                new TextBlock { Text = Loc.Format(LauncherText.Translate("Requires {1}"), dep.Dependency), Classes = { "desc" } },
                            },
                        },
                    },
                },
            };
            host.Children.Add(row);
        }
    }

    /// <summary>
    /// Builds the dialog footer with Copy report, Re-scan and Close buttons.
    /// </summary>
    static DockPanel BuildFooter(Action onCopy, Action onRescan, Action onClose)
    {
        var copyBtn = new Button { Content = LauncherText.Translate("Copy report") };
        copyBtn.Click += (_, _) => onCopy();

        var rescanBtn = new Button { Content = LauncherText.Translate("Re-scan") };
        rescanBtn.Click += (_, _) => onRescan();

        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { rescanBtn, copyBtn },
        };
        DockPanel.SetDock(left, Dock.Left);

        var closeBtn = new Button
        {
            Classes = { "paper" },
            MinHeight = 38,
            MinWidth = 128,
            FontSize = 15,
            Padding = new(18, 6),
            Content = new TextBlock { Text = LauncherText.Translate("Close") },
        };
        closeBtn.Click += (_, _) => onClose();
        DockPanel.SetDock(closeBtn, Dock.Right);

        var dock = new DockPanel { Margin = new(0, 12, 0, 0) };
        dock.Children.Add(left);
        dock.Children.Add(closeBtn);
        return dock;
    }

    /// <summary>
    /// Whether <paramref name="pair"/> matches <paramref name="search"/> across mod names, record names, ids or asset paths.
    /// </summary>
    static bool MatchesSearch(ModPairConflict pair, string search)
    {
        if (search.Length == 0) return true;
        if (pair.EarlierMod.Contains(search, StringComparison.OrdinalIgnoreCase)
            || pair.LaterMod.Contains(search, StringComparison.OrdinalIgnoreCase))
            return true;

        return pair.Records.Any(r => r.RecordName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.StringId.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.Fields.Any(f => f.Contains(search, StringComparison.OrdinalIgnoreCase)))
            || pair.Assets.Any(a => a.RelativePath.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Formats <paramref name="report"/> as concise plain text suitable for pasting in Discord or bug reports.
    /// </summary>
    static string FormatPlainText(ModConflictReport report)
    {
        var sb = new StringBuilder();
        sb.Append(Loc.Format(LauncherText.Translate("Mod conflicts ({1} enabled mods)"), report.EnabledCount)).Append('\n');
        sb.Append(Loc.Format(LauncherText.Translate("{1} record conflicts, {2} asset overrides, {3} dependency issues"),
            report.RecordConflictCount, report.AssetConflictCount, report.Dependencies.Count)).Append('\n');

        foreach (var pair in report.Pairs)
        {
            sb.Append('\n').Append("- ").Append(pair.EarlierMod).Append(" -> ").Append(pair.LaterMod)
                .Append(" (").Append(Loc.Format(LauncherText.Translate("{1} records"), pair.Records.Count))
                .Append(", ").Append(Loc.Format(LauncherText.Translate("{1} files"), pair.Assets.Count)).Append(')');
            if (pair.IsExpectedPatch) sb.Append(" [").Append(LauncherText.Translate("Patch")).Append(']');
            sb.Append('\n');
        }

        if (report.Dependencies.Count > 0)
        {
            sb.Append('\n').Append(LauncherText.Translate("Dependency issues")).Append(":\n");
            foreach (var dep in report.Dependencies)
            {
                string reason = dep.LoadedAfter
                    ? LauncherText.Translate("Loads after the mod that requires it")
                    : LauncherText.Translate("Missing or disabled");
                sb.Append("- ").Append(dep.Mod).Append(": ").Append(Loc.Format(LauncherText.Translate("Requires {1}"), dep.Dependency))
                    .Append(" (").Append(reason).Append(")\n");
            }
        }

        return sb.ToString().TrimEnd();
    }
}
