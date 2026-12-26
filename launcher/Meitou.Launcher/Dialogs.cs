using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Meitou.Launcher;

/// <summary>
/// Questions as a floating Meitou rust plate over the dimmed window (SetupHost), placed so its primary parchment button sits under the pointer.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// The last pointer position over the window, in window coordinates; null before the pointer moved.
    /// </summary>
    Point? _pointer;

    /// <summary>
    /// Follows the pointer over the window (tunnelling, handled events too) into <see cref="_pointer"/>.
    /// </summary>
    void TrackPointer() =>
        AddHandler(PointerMovedEvent, (_, e) => _pointer = e.GetPosition(this), Avalonia.Interactivity.RoutingStrategies.Tunnel,
                handledEventsToo: true);

    /// <summary>
    /// Asks; true for <paramref name="yes"/>. No, Escape and closing the question answer false.
    /// </summary>
    Task<bool> AskAsync(string title, string text, string yes, string no) =>
        ChooseAsync(title, [Wrapped(text)], [(no, false), (yes, true)], cancel: false);

    /// <summary>
    /// A question's text: wrapped, medium weight.
    /// </summary>
    static TextBlock Wrapped(string text) =>
        new() { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontWeight = Avalonia.Media.FontWeight.Medium };

    /// <summary>
    /// The first <paramref name="shown"/> of <paramref name="lines"/> for a question's text, then how many more there are.
    /// </summary>
    static List<string> Shortened(IReadOnlyList<string> lines, int shown)
    {
        List<string> first = [.. lines.Take(shown)];
        if (lines.Count > shown) first.Add(Tr("and {1} more", lines.Count - shown));

        return first;
    }

    /// <summary>
    /// Says what could not be removed, a line each with the reason; nothing when there are no <paramref name="problems"/>.
    /// </summary>
    async Task ShowNotRemovedAsync(IReadOnlyList<string> problems)
    {
        if (problems.Count > 0)
            await ChooseAsync(Tr("Could not remove"), [Wrapped(string.Join("\n", problems))], [(Tr("OK"), true)], cancel: false);
    }

    /// <summary>
    /// Shows <paramref name="body"/> with a row of buttons, the last one the main parchment action; answers the clicked button's value, or
    /// <paramref name="cancel"/> for Escape.
    /// </summary>
    Task<T> ChooseAsync<T>(string title, IReadOnlyList<Control> body, IReadOnlyList<(string Label, T Value)> choices, T cancel)
    {
        var answer = new TaskCompletionSource<T>();
        void Close(T result)
        {
            SetupHost.IsVisible = false;
            SetupHost.Child = null;
            answer.TrySetResult(result);
        }
        var buttons = MakeButtons(choices, Close);
        var header = new Border { Classes = { "header" }, Margin = new(0, 0, 0, 12), Child = new TextBlock { Text = title } };
        var bodyStack = new StackPanel { Spacing = 8 };
        bodyStack.Children.AddRange(body);
        var bodyWell = new Border { Classes = { "warm-well" }, Padding = new(14, 12), Child = bodyStack };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        row.Children.AddRange(buttons);

        var content = new StackPanel { Children = { header, bodyWell, row } };
        var tint = new Border
        {
            Background = MarkdownView.Brush("PlateTintOverlay"), Padding = new(18, 16), Child = content,
        };
        var rust = new Border
        {
            Background = MarkdownView.Brush("PlateSurface"), CornerRadius = new(7), ClipToBounds = true, Child = tint,
        };
        var plate = new Border
        {
            Classes = { "plate" }, Width = 540, Padding = new(0), Opacity = 0, Child = rust,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        plate.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(cancel); };
        PlaceUnderPointer(plate, buttons[^1]);
        LauncherText.TranslateTree(plate, _originalUiText);
        SetupHost.Child = plate;
        SetupHost.IsVisible = true;
        buttons[0].Focus();
        return answer.Task;
    }

    /// <summary>
    /// The question's buttons in order, each closing it with its value; the last one is the primary worn-parchment action.
    /// </summary>
    static List<Button> MakeButtons<T>(IReadOnlyList<(string Label, T Value)> choices, Action<T> close)
    {
        var buttons = new List<Button>();
        for (int i = 0; i < choices.Count; i++)
        {
            var (label, value) = choices[i];
            bool main = i == choices.Count - 1;
            var button = main
                ? new Button { Classes = { "paper" }, MinHeight = 38, MinWidth = 128, FontSize = 15, Padding = new(18, 6), Content = new TextBlock { Text = label } }
                : new Button { Content = label, Margin = new(0, 0, 8, 0) };
            button.Click += (_, _) => close(value);
            buttons.Add(button);
        }
        return buttons;
    }

    /// <summary>
    /// Once laid out: move the plate so the main button is centred on the pointer, kept inside the host; then show it. Without a pointer (keyboard)
    /// it sits bottom right, over the footer.
    /// </summary>
    void PlaceUnderPointer(Border plate, Button main)
    {
        void Place(object? sender, EventArgs e)
        {
            if (plate.Bounds.Width <= 0) return;
            plate.LayoutUpdated -= Place;
            var host = SetupHost.Bounds.Size;
            var centre = main.TranslatePoint(new Point(main.Bounds.Width / 2, main.Bounds.Height / 2), plate) ?? default;
            var target = _pointer is { } p && this.TranslatePoint(p, SetupHost) is { } at ? at - centre
                : new Point(host.Width - plate.Bounds.Width - 14, host.Height - plate.Bounds.Height - 12);
            double x = Math.Clamp(target.X, 0, Math.Max(0, host.Width - plate.Bounds.Width));
            double y = Math.Clamp(target.Y, 0, Math.Max(0, host.Height - plate.Bounds.Height));
            plate.Margin = new(x, y, 0, 0);
            plate.Opacity = 1;
        }
        plate.LayoutUpdated += Place;
    }
}
