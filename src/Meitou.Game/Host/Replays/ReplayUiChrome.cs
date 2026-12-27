using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Host.Replays;

/// <summary>
/// Shared UI chrome builder for replay overlays (<see cref="ReplayBar"/> and <see cref="ReplaysDialog"/>): scales logical coordinates, emits themed
/// Meitou / Faithful surfaces, flat fills, and text controls, and flushes them through the active HUD composer or settings painter.
/// </summary>
sealed class ReplayUiChrome
{
    #region State

    /// <summary>
    /// Controls queued for the current frame.
    /// </summary>
    readonly List<UiControl> _controls = [];

    /// <summary>
    /// Shared settings-window surfaces (Meitou rust/paper or Faithful skins).
    /// </summary>
    readonly SettingsMenuArt _art = new();

    /// <summary>
    /// Control name prefix for emitted surfaces and labels (e.g. <c>replay</c> or <c>replays</c>).
    /// </summary>
    readonly string _prefix;

    /// <summary>
    /// Current UI scale factor.
    /// </summary>
    public float Scale { get; private set; } = 1f;

    /// <summary>
    /// Whether Meitou UI art mode is active for the current frame.
    /// </summary>
    public bool Meitou { get; private set; }

    /// <summary>
    /// Ink used for text on paper primary buttons in Meitou UI.
    /// </summary>
    public Vector4 OnPaperInk { get; private set; }

    /// <summary>
    /// Direct access to the queued controls list (for shared helpers such as <see cref="SliderControls"/>).
    /// </summary>
    public List<UiControl> Controls => _controls;

    /// <summary>
    /// Creates a chrome helper emitting controls prefixed with <paramref name="prefix"/>.
    /// </summary>
    public ReplayUiChrome(string prefix) => _prefix = prefix;

    #endregion

    #region Frame lifecycle

    /// <summary>
    /// Prepares scaling, UI mode, and shared textures for a frame; returns false when UI textures are not ready.
    /// </summary>
    public bool Begin(GameHost host, int width, int height)
    {
        if (host.Player.UiTextures is not { } textures) return false;

        Meitou = host.Player.UiMode == UiMode.Meitou;
        OnPaperInk = PaperInk.On(host.Player);
        _art.Ensure(textures, Meitou, host.Player.UiAtlas);
        Scale = Math.Max(0.6f, Math.Min(height / 900f, width / 1280f));
        _controls.Clear();
        return true;
    }

    /// <summary>
    /// Flushes queued controls through the active HUD composer or settings painter; returns true when at least one control was drawn.
    /// </summary>
    public bool Flush(GameHost host, DebugOverlay o, int width, int height, Vector2 pointer, DebugOverlay.OverlayPass? pass)
    {
        if (_controls.Count == 0) return false;

        if (host.Player.NativeMeitouHud)
        {
            pass?.Flush();
            host.Player.HudComposer!.DrawControlSlice(host.Player, o.Target, width, height, _controls, pointer, null, 0f,
                beginFrame: true, resetEditBoxes: true);
        }
        else
        {
            host.Player.SettingsPainter?.Draw(_controls, width, height, pointer, null, pass: pass);
        }

        return true;
    }

    #endregion

    #region Primitives

    /// <summary>
    /// Scales a rectangle from logical 900p units into rounded pixel coordinates.
    /// </summary>
    public UiRect R(float x, float y, float w, float h) =>
        new(MathF.Round(x * Scale), MathF.Round(y * Scale), MathF.Round(w * Scale), MathF.Round(h * Scale));

    /// <summary>
    /// Emits a themed surface matching the active UI mode.
    /// </summary>
    public void Surface(UiRect at, string kind, bool selected = false, bool hover = false)
    {
        bool window = kind == "window";
        if (Meitou)
        {
            string texture = kind switch
            {
                "window" => "window",
                "primary" => hover ? "paper-hover" : "paper",
                _ => selected ? "button-selected" : hover ? "button-hover" : "button",
            };
            float margin = window ? 16 * Scale : 0;
            var properties = new Dictionary<string, string>
            {
                ["ImageTexture"] = SettingsMenuArt.SurfacePrefix + texture,
                ["ImageBorder"] = window ? SettingsMenuArt.WindowBorder.ToString(CultureInfo.InvariantCulture) : "12",
                ["ImageBorderScale"] = (window ? Scale / SettingsMenuArt.WindowDensity : Scale).ToString(CultureInfo.InvariantCulture),
            };
            var area = new UiRect(at.X - margin, at.Y - margin, at.Width + margin * 2, at.Height + margin * 2);
            _controls.Add(new($"{_prefix}-surface", "ImageBox", area, "", "", "", true, properties, Vector4.Zero, Pickable: false));
        }
        else
        {
            string skin = window ? "Kenshi_GenericWindowSkin"
                : kind == "primary" ? "Kenshi_GenericTextBoxSkin"
                : "Kenshi_Button1Skin";
            string state = selected ? "pushed" : hover ? "highlighted" : "normal";
            _controls.Add(new($"{_prefix}-surface", "Panel", at, "", "", skin, true, new Dictionary<string, string> { ["State"] = state },
                window ? new(0.12f, 0.11f, 0.09f, 1) : Vector4.Zero, Pickable: false));
        }
    }

    /// <summary>
    /// Emits a flat colored rectangle.
    /// </summary>
    public void Fill(UiRect at, Vector4 colour) => ControlShapes.Fill(_controls, at, colour);

    /// <summary>
    /// Emits a 1px border rim around <paramref name="r"/>.
    /// </summary>
    public void Rim(UiRect r, Vector4 colour)
    {
        float line = MathF.Max(1, MathF.Round(Scale));
        Fill(r with { Height = line }, colour);
        Fill(r with { Y = r.Y + r.Height - line, Height = line }, colour);
        Fill(r with { Width = line }, colour);
        Fill(r with { X = r.X + r.Width - line, Width = line }, colour);
    }

    /// <summary>
    /// Emits a text label.
    /// </summary>
    public void Text(string caption, UiRect at, float size, Vector4 colour, string align = "Left VCenter", bool translate = true)
    {
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = align,
            ["FontName"] = "Kenshi_StandardFont",
            ["FontPixels"] = ((int)MathF.Round(size * Scale)).ToString(CultureInfo.InvariantCulture),
        };
        _controls.Add(new($"{_prefix}-text", "TextBox", at, translate ? Loc.Tr(caption) : caption, "", "", true, properties, Vector4.Zero, colour,
            Pickable: false, TextScale: size * Scale / 16));
    }

    /// <summary>
    /// Draws a themed button visual (surface + label) without recording a hit target.
    /// </summary>
    public void DrawButton(string label, UiRect at, Vector2 pointer, bool down, bool primary = false, bool selected = false, bool translate = true)
    {
        bool hovered = at.Contains(pointer.X, pointer.Y);
        bool pressed = hovered && down;
        var drawn = at with { Y = at.Y + (pressed ? Scale : 0) };
        Surface(drawn, primary ? "primary" : "button", selected || pressed, hovered && !selected);

        var ink = primary && Meitou ? OnPaperInk
            : hovered || selected ? SettingsCanvas.LightInk
            : SettingsCanvas.MainInk;
        Text(label, new(drawn.X + 6 * Scale, drawn.Y, drawn.Width - 12 * Scale, drawn.Height), primary ? 14 : 13, ink, "Center", translate);
    }

    #endregion
}
