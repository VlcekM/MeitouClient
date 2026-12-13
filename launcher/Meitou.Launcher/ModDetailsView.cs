using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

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
        if (!row.Enabled) header.Children.Add(Line(LauncherText.Translate("Not enabled: the game does not load it"), 12, "Quiet"));
        pane.Children.Add(header);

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
