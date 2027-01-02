using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Title;

namespace Meitou.Game.Ui;

/// <summary>
/// Sizes the feedback form (<see cref="FeedbackPanel"/>) to its texts in every language, measured on the arranged form as the painter draws it (Meitou's
/// choice, as <see cref="MessageBoxFit"/>): a one-line label or button caption wider than its box widens the window by that overflow over the box's
/// share of the client; a wrapped text taller than its box widens it by the share of lines that do not fit. Once the window is as wide as the viewport
/// allows, a wrapped text grows its height instead (the rows are fractions of the window, so every row grows). The size only grows, over a few frames,
/// until every text fits; it is kept for the viewport and interface scale it was found at, and opening the form starts again from the layout's size.
/// </summary>
sealed class FeedbackFormFit(PlayerInterface player)
{
    /// <summary>
    /// The form's texts that wrap over several lines in their box.
    /// </summary>
    static readonly string[] Wrapped = ["lbIntro", "lbLogs", "ContactNote", "ModsNote", "StatusText"];

    /// <summary>
    /// The form's buttons, whose captions stay on one line.
    /// </summary>
    static readonly string[] Buttons = ["SendButton", "CancelButton"];

    /// <summary>
    /// The room left round the window, as the screen host keeps a window fitted to the viewport.
    /// </summary>
    const float ViewportMargin = 24;

    /// <summary>
    /// The viewport and interface scale the size was found at (another one measures again from the layout's size).
    /// </summary>
    (int Width, int Height, float Scale) _viewport;

    /// <summary>
    /// The grown window's size in pixels; zero while the layout's size fits.
    /// </summary>
    Vector2 _size;

    /// <summary>
    /// Forgets the size found: the form is measured from the layout's size again.
    /// </summary>
    internal void Reset() => _size = Vector2.Zero;

    /// <summary>
    /// Makes the form's window the size found for it, when it was grown at this viewport.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        if (_size == Vector2.Zero || _viewport != Viewport) return;

        b.Positions["Root"] = new((player.Width - _size.X) * 0.5f, (player.Height - _size.Y) * 0.5f, _size.X, _size.Y);
    }

    /// <summary>
    /// Measures the arranged form: when a text overflows its box, the window grows (at most to the viewport less its margin).
    /// </summary>
    internal void Measure(List<UiControl> controls)
    {
        if (!player.CanMeasureUiText) return;
        if (controls.FirstOrDefault(c => c.Name == "Root") is not { } root) return;

        var bounds = root.Bounds;
        float maxWidth = MathF.Max(bounds.Width, player.Width - ViewportMargin);
        float maxHeight = MathF.Max(bounds.Height, player.Height - ViewportMargin);
        float width = MathF.Min(maxWidth, bounds.Width + WidthOverflow(controls, MessageBoxFit.ClientWidth(controls, root)));
        float height = bounds.Height;
        if (width >= maxWidth) height = MathF.Min(maxHeight, height + HeightOverflow(controls, bounds.Height));
        if (width <= bounds.Width && height <= bounds.Height) return;

        _viewport = Viewport;
        _size = new(MathF.Ceiling(width), MathF.Ceiling(height));
    }

    /// <summary>
    /// The current viewport and interface scale.
    /// </summary>
    (int Width, int Height, float Scale) Viewport => (player.Width, player.Height, player.InterfaceScale);

    /// <summary>
    /// How much wider the client must be for the widest overflow to fit (0: all fit): a one-line text's by its width, a wrapped text's by its
    /// height over its box's.
    /// </summary>
    float WidthOverflow(List<UiControl> controls, float clientWidth)
    {
        float growth = 0;

        foreach (var control in controls.Where(c => c.Bounds.Width > 0 && c.Bounds.Height > 0 && c.Caption.Length > 0))
        {
            if (Wrapped.Contains(control.Name))
            {
                float lines = player.UiTextHeight(control, player.StandardPixels) / control.Bounds.Height;
                if (lines > 1) growth = MathF.Max(growth, (lines - 1) * clientWidth);
                continue;
            }

            if (!IsOneLine(control) || player.UiTextWidths(control, player.StandardPixels) is not { } measured) continue;
            if (measured.Text <= measured.Region) continue;

            growth = MathF.Max(growth, (measured.Text - measured.Region) * clientWidth / control.Bounds.Width);
        }

        return growth;
    }

    /// <summary>
    /// Whether <paramref name="control"/> is one of the form's one-line texts: a label (<c>lb</c> and the widget it names) or a button's caption.
    /// </summary>
    static bool IsOneLine(UiControl control) =>
        Buttons.Contains(control.Name) || control.Name.StartsWith("lb", StringComparison.Ordinal) && !Wrapped.Contains(control.Name);

    /// <summary>
    /// How much taller the window must be for the tallest wrapped text to fit its box (0: all fit), its rows growing with the window.
    /// </summary>
    float HeightOverflow(List<UiControl> controls, float windowHeight)
    {
        float growth = 0;

        foreach (var control in controls.Where(c => Wrapped.Contains(c.Name) && c.Bounds.Height > 0 && c.Caption.Length > 0))
        {
            float text = player.UiTextHeight(control, player.StandardPixels);
            if (text > control.Bounds.Height) growth = MathF.Max(growth, (text - control.Bounds.Height) * windowHeight / control.Bounds.Height);
        }

        return growth;
    }
}
