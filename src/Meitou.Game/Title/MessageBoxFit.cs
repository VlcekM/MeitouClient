using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Title;

/// <summary>
/// Widens the message box until every button's caption fits its text region (Meitou's choice: a translated caption such as French
/// "MENU PRINCIPAL" was cut to "MENU PRI..."; the layout's box holds only short English ones). Measured on the arranged buttons, so a box that
/// overflows shows at its layout size for one frame, then at the width found; a box whose captions fit keeps the layout's size. A large box
/// (<see cref="FrontendScreens.Confirmation.Large"/>) is the layout's size times <see cref="LargeGrowth"/> instead, so its longer text fits.
/// </summary>
sealed class MessageBoxFit(PlayerInterface player)
{
    /// <summary>
    /// The message box's buttons.
    /// </summary>
    static readonly string[] Buttons = ["ButtonA", "ButtonB", "ButtonC"];

    /// <summary>
    /// How many times the layout's width and height a large box is.
    /// </summary>
    const float LargeGrowth = 2f;

    /// <summary>
    /// The box the size was found for; null for none.
    /// </summary>
    FrontendScreens.Confirmation? _for;

    /// <summary>
    /// The viewport and interface scale the size was found at (another one measures again).
    /// </summary>
    (int Width, int Height, float Scale) _viewport;

    /// <summary>
    /// The widened box's size in pixels.
    /// </summary>
    Vector2 _size;

    /// <summary>
    /// Makes <paramref name="box"/>'s window the width found for it, when it was widened at this viewport.
    /// </summary>
    internal void Bind(UiBindings b, FrontendScreens.Confirmation? box)
    {
        if (box is null || !ReferenceEquals(box, _for) || _viewport != Viewport) return;

        b.Positions["Root"] = new(0, 0, _size.X, _size.Y);
    }

    /// <summary>
    /// Measures the arranged box: when a button's caption is wider than its text region, the window grows by that overflow over the button's
    /// share of the window's client (the buttons are fractions of it), at most to the viewport's width.
    /// </summary>
    internal void Measure(List<UiControl> controls, FrontendScreens.Confirmation? box)
    {
        if (box is null || !player.CanMeasureUiText) return;
        if (controls.FirstOrDefault(c => c.Name == "Root") is not { } root) return;

        if (box.Large)
        {
            MeasureLarge(root, box);
            return;
        }

        float growth = Overflow(controls, ClientWidth(controls, root));
        if (growth <= 0) return;

        _for = box;
        _viewport = Viewport;
        _size = new(MathF.Min(player.Width, MathF.Ceiling(root.Bounds.Width + growth)), root.Bounds.Height);
    }

    /// <summary>
    /// Sizes a large box once per viewport: the arranged layout size times <see cref="LargeGrowth"/>, at most the viewport.
    /// </summary>
    void MeasureLarge(UiControl root, FrontendScreens.Confirmation box)
    {
        if (ReferenceEquals(box, _for) && _viewport == Viewport) return;

        _for = box;
        _viewport = Viewport;
        float width = MathF.Min(player.Width, MathF.Ceiling(root.Bounds.Width * LargeGrowth));
        float height = MathF.Min(player.Height, MathF.Ceiling(root.Bounds.Height * LargeGrowth));
        _size = new(width, height);
    }

    /// <summary>
    /// The current viewport and interface scale.
    /// </summary>
    (int Width, int Height, float Scale) Viewport => (player.Width, player.Height, player.InterfaceScale);

    /// <summary>
    /// The width the window's client has (its template's Client part), else the window's own; the feedback form's fit asks it too
    /// (<see cref="Meitou.Game.Ui.FeedbackFormFit"/>).
    /// </summary>
    internal static float ClientWidth(List<UiControl> controls, UiControl root)
    {
        var client = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("TemplateOwner") == root.Name
            && c.Properties.GetValueOrDefault("TemplatePart") == "Client");
        return client?.Bounds.Width ?? root.Bounds.Width;
    }

    /// <summary>
    /// How much wider the client must be for the widest overflowing caption to fit (0: all fit), as the painter measures it.
    /// </summary>
    float Overflow(List<UiControl> controls, float clientWidth)
    {
        float growth = 0;

        foreach (var button in controls.Where(c => Buttons.Contains(c.Name) && c.Bounds.Width > 0))
        {
            if (player.UiTextWidths(button, player.StandardPixels) is not { } measured) continue;
            if (measured.Text <= measured.Region) continue;

            growth = Math.Max(growth, (measured.Text - measured.Region) * clientWidth / button.Bounds.Width);
        }

        return growth;
    }
}
