using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Meitou.Content;
using Meitou.Localisation;

namespace Meitou.Launcher;

/// <summary>
/// The Mods page's dossier side pane for the selected mod: its name, source and author, its notes, its dependencies (met in sage green, missing in
/// warning red), its description (<see cref="BbCodeView"/>) and its folder inside a recessed well.
/// </summary>
static class ModDetailsView
{
    /// <summary>
    /// The pane's content for <paramref name="row"/>; <paramref name="isMet"/> says whether a dependency is enabled above it, and
    /// <paramref name="open"/> opens a clicked web link.
    /// </summary>
    public static Control Render(ModRow row, Func<string, bool> isMet, Action<string> open)
    {
        var pane = new StackPanel { Spacing = 10 };
        var header = new StackPanel { Spacing = 3 };
        header.Children.Add(Line(row.Name, 18, "PaperLight", FontWeight.SemiBold));
        header.Children.Add(Line(row.Detail, 12, "Quiet"));
        if (row.Category is { } category) header.Children.Add(CategoryBadge(category));
        if (!row.Enabled) header.Children.Add(Line(LauncherText.Translate("Not enabled: the game does not load it"), 12, "Quiet"));
        pane.Children.Add(header);

        if (row.HasConflict && row.Conflict is { } conflict) pane.Children.Add(ConflictsSection(conflict));

        if (row.HasNotes)
        {
            pane.Children.Add(new Border
            {
                Classes = { "well" }, Padding = new(10, 7),
                Child = Line(row.Notes, 12, row.HasWarning ? "BadBright" : "BrassLight"),
            });
        }

        if (row.Mod.Header is { Dependencies.Count: > 0 } headerInfo) pane.Children.Add(Dependencies(headerInfo.Dependencies, isMet));

        pane.Children.Add(Rule());
        pane.Children.Add(Description(row.Mod.Header?.Description, open));
        pane.Children.Add(Rule());
        pane.Children.Add(Folder(row.Mod.Folder));
        return pane;
    }

    /// <summary>
    /// Colored pill showing the mod's assigned category.
    /// </summary>
    static Border CategoryBadge(ModCategory category) =>
        new()
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new(0, 3, 0, 0),
            Padding = new(8, 2),
            CornerRadius = new(4),
            Background = ModCategoryPalette.Tint(category.Color, 46),
            BorderBrush = ModCategoryPalette.Rim(category.Color, 150),
            BorderThickness = new(1),
            Child = new TextBlock
            {
                Text = category.Name,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = ModCategoryPalette.Foreground(category.Color),
            },
        };

    /// <summary>
    /// Summary of the latest conflict check for this mod: what it overrides and what overrides it.
    /// </summary>
    static StackPanel ConflictsSection(ModConflictSummary conflict)
    {
        var list = new StackPanel { Spacing = 4 };
        list.Children.Add(SectionHeading(LauncherText.Translate("Conflicts")));
        var box = new StackPanel { Spacing = 4 };
        if (conflict.WinningTotal > 0)
        {
            string text = Loc.Format(LauncherText.Translate("Overrides {1} entries from: {2}"),
                conflict.WinningTotal, string.Join(", ", conflict.OverridesMods));
            box.Children.Add(Line(text, 12.5, "Good"));
        }

        if (conflict.OverriddenTotal > 0)
        {
            string text = Loc.Format(LauncherText.Translate("Overridden on {1} entries by: {2}"),
                conflict.OverriddenTotal, string.Join(", ", conflict.OverriddenByMods));
            box.Children.Add(Line(text, 12.5, "BadBright"));
        }

        foreach (var dep in conflict.DependencyIssues)
        {
            string text = dep.LoadedAfter
                ? Loc.Format(LauncherText.Translate("Loads before required mod: {1}"), dep.Dependency)
                : Loc.Format(LauncherText.Translate("Missing or disabled dependency: {1}"), dep.Dependency);
            box.Children.Add(Line(text, 12.5, "BadBright"));
        }

        list.Children.Add(new Border { Classes = { "well" }, Padding = new(10, 7), Child = box });
        return list;
    }

    /// <summary>
    /// The dependencies under a brass section heading: each met one in good sage green, each not enabled above the mod in warning red.
    /// </summary>
    static StackPanel Dependencies(IReadOnlyList<string> dependencies, Func<string, bool> isMet)
    {
        var list = new StackPanel { Spacing = 4 };
        list.Children.Add(SectionHeading(LauncherText.Translate("Needs")));
        string missing = LauncherText.Translate("not enabled above it");
        var box = new StackPanel { Spacing = 3 };
        foreach (string dependency in dependencies)
        {
            bool met = isMet(dependency);
            box.Children.Add(Line(met ? $"✓ {dependency}" : $"✗ {dependency} ({missing})", 13, met ? "Good" : "BadBright"));
        }
        list.Children.Add(new Border { Classes = { "well" }, Padding = new(10, 7), Child = box });
        return list;
    }

    /// <summary>
    /// Brass uppercase section label with an extending soft hairline rule (matching <c>MeitouPanelHelpers.DrawSectionHeader</c>).
    /// </summary>
    static DockPanel SectionHeading(string caption)
    {
        var label = new TextBlock
        {
            Classes = { "caps" }, Text = caption.ToUpperInvariant(), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0),
        };
        var rule = new Border { Classes = { "rule-soft" }, VerticalAlignment = VerticalAlignment.Center };
        var dock = new DockPanel();
        DockPanel.SetDock(label, Dock.Left);
        dock.Children.Add(label);
        dock.Children.Add(rule);
        return dock;
    }

    /// <summary>
    /// The description drawn, or a quiet note when the mod has none.
    /// </summary>
    static Control Description(string? description, Action<string> open) =>
        string.IsNullOrWhiteSpace(description)
            ? Line(LauncherText.Translate("No description"), 13, "Quiet")
            : BbCodeView.Render(description, open);

    /// <summary>
    /// The mod's folder inside a recessed well, selectable so it can be copied.
    /// </summary>
    static Border Folder(string folder) =>
        new()
        {
            Classes = { "well" }, Padding = new(10, 7),
            Child = new SelectableTextBlock
            {
                Text = folder, FontSize = 11.5, FontFamily = MarkdownView.Mono, FontWeight = FontWeight.Normal,
                TextWrapping = TextWrapping.Wrap, Foreground = MarkdownView.Brush("Quiet"),
            },
        };

    /// <summary>
    /// A thin rule between the pane's parts.
    /// </summary>
    static Border Rule() => new() { Classes = { "rule-soft" }, Margin = new Thickness(0, 2) };

    /// <summary>
    /// A wrapping line of text of <paramref name="size"/> in the brush <paramref name="brush"/>.
    /// </summary>
    static TextBlock Line(string text, double size, string brush, FontWeight weight = FontWeight.Medium) =>
        new()
        {
            Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Foreground = MarkdownView.Brush(brush),
        };
}
