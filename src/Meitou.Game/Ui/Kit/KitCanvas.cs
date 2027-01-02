using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Data for a single multi-layer Kenshi medical/limb bar rendered by <see cref="KitCanvas.MedicalBar"/>.
/// </summary>
public readonly record struct MedicalBarSpec(
    string Label,
    string ValueText,
    float LifeFrac,
    float HealedFrac,
    float HurtFrac,
    float StunFrac,
    float SplintFrac,
    float WearCapFrac,
    bool IsRobot,
    bool IsCrushed,
    string RateText = "",
    bool RateBad = false,
    string? Tooltip = null);

/// <summary>
/// High-level Meitou UI kit canvas over <see cref="MeitouUiRenderer"/>, <see cref="UiTokens"/>, <see cref="KitMotion"/>, and <see cref="KitInput"/>.
/// Provides strongly-typed surfaces, forged buttons, stances, medical/progress bars, two-lane stat rows, portraits, sliders, and layout primitives.
/// </summary>
internal sealed class KitCanvas
{
    #region Fields

    /// <summary>
    /// Low-level GPU batch renderer.
    /// </summary>
    public MeitouUiRenderer Renderer { get; }

    /// <summary>
    /// Current resolved theme tokens.
    /// </summary>
    public UiTokens Tokens { get; set; }

    /// <summary>
    /// Animation smoother.
    /// </summary>
    public KitMotion Motion { get; }

    /// <summary>
    /// Pointer, focus, scroll, and inline-edit state.
    /// </summary>
    public KitInput Input { get; }

    /// <summary>
    /// Current logical-to-pixel UI scale factor for the active dock.
    /// </summary>
    public float Scale { get; set; } = 1f;

    /// <summary>
    /// Shared dropdown controller for deferred unclipped popup menus.
    /// </summary>
    public KitDropdown Dropdowns { get; } = new();

    /// <summary>
    /// Draws a Meitou dropdown selector button with a little downward arrow and queues its popup menu when open.
    /// </summary>
    public void Dropdown(ulong id, UiRect rect, string[] options, int selected, Action<int> onSelect, Vector4? valueColour = null,
        float fontSize = 11f, bool disabled = false, string? tooltip = null) =>
        Dropdowns.Draw(this, id, rect, options, selected, onSelect, valueColour, fontSize, disabled, tooltip);

    /// <summary>
    /// Creates a kit canvas bound to <paramref name="renderer"/>, <paramref name="tokens"/>, <paramref name="motion"/>, and <paramref name="input"/>;
    /// the input hit-tests against the renderer's clip (<see cref="KitInput.VisibleClip"/>).
    /// </summary>
    public KitCanvas(MeitouUiRenderer renderer, UiTokens tokens, KitMotion motion, KitInput input)
    {
        Renderer = renderer;
        Tokens = tokens;
        Motion = motion;
        Input = input;
        input.VisibleClip = () => renderer.CurrentClip;
    }

    #endregion

    #region Surfaces & Structural Primitives

    /// <summary>
    /// Draws a soft bottom-center vignette behind the transparent squad area between the left and right docks,
    /// fading cleanly to zero toward the horizontal screen edges.
    /// </summary>
    public void Vignette(float viewportW, float viewportH, float leftDockWidth = 428f, float rightDockWidth = 498f)
    {
        var v = Tokens.Vignette;
        var clear = v with { W = 0f };
        float centerW = MathF.Max(460f * Scale, viewportW - (leftDockWidth + rightDockWidth - 160f) * Scale);
        float centerH = 340f * Scale;
        var centerRect = new UiRect((viewportW - centerW) * 0.5f, viewportH - centerH * 0.58f, centerW, centerH);
        Renderer.RadialGradient(centerRect, v with { W = 0.60f }, clear, 0f, new Vector2(0f, centerH * 0.22f));
    }

    /// <summary>
    /// Draws a soft top-center vignette behind the biome banner, mirroring <see cref="Vignette"/> along the top edge and fading cleanly with
    /// <paramref name="alpha"/>.
    /// </summary>
    public void TopVignette(float viewportW, float alpha, float centerX = -1f, float spanW = 0f, float reachY = 0f)
    {
        float a = Math.Clamp(alpha, 0f, 1f);
        if (a <= 0.001f) return;

        var v = Tokens.Vignette;
        var clear = v with { W = 0f };
        float cx = centerX < 0f ? viewportW * 0.5f : centerX;
        float centerW = MathF.Max(MathF.Max(780f * Scale, spanW * 1.95f), viewportW * 0.62f);
        float centerH = MathF.Max(360f * Scale, reachY * 2.4f);
        var centerRect = new UiRect(cx - centerW * 0.5f, -centerH * 0.34f, centerW, centerH);
        Renderer.RadialGradient(centerRect, v with { W = 0.36f * a }, clear, 0f, new Vector2(0f, -centerH * 0.16f));
    }

    /// <summary>
    /// Draws a floating Meitou rust plate (<c>.m-plate</c>) with analytical drop shadow, tiled rust grain, vertical tint, and 1px inner rim.
    /// </summary>
    public void Plate(UiRect r, float radius = -1f, Vector2 tileOffset = default, float? rimAlpha = null, bool dropShadow = true)
    {
        float rad = (radius < 0f ? Tokens.RadiusCard : radius) * Scale;
        if (dropShadow) Renderer.Shadow(r, rad, 9f * Scale, 3f * Scale, Tokens.Shadow with { W = Tokens.Shadow.W * Tokens.PlateOpacity * 0.65f });
        Renderer.RustPlate(r, Tokens.PlateTintTop, Tokens.PlateTintBottom, rad, Tokens.RustOpacity, Tokens.PlateOpacity,
            rimAlpha ?? Tokens.PlateRim.W, tileOffset);
    }

    /// <summary>
    /// Draws a worn parchment card (<c>.m-paper</c>) using <c>paper-inner</c>, deckled 9-slice rim, dark paper border, and drop shadow.
    /// </summary>
    public void PaperCard(UiRect r, float radius = -1f, float brightness = 1f, bool dropShadow = true)
    {
        float rad = (radius < 0f ? Tokens.RadiusCard : radius) * Scale;
        if (dropShadow) Renderer.Shadow(r, rad, 8f * Scale, 2.5f * Scale, Tokens.Shadow with { W = 0.42f });

        // Thick weathered dark frame enclosing the worn deckled parchment (matching v12 .m-paper)
        var frameCol = UiTokens.Hex(0x160d0a, 1f);
        Renderer.Rect(r, frameCol, rad, UiTokens.Rgba(60, 40, 30, 0.45f), 1f * Scale);

        float inset = MathF.Max(2f, MathF.Round(3f * Scale));
        var innerR = new UiRect(r.X + inset, r.Y + inset, MathF.Max(1f, r.Width - inset * 2f), MathF.Max(1f, r.Height - inset * 2f));
        float innerRad = MathF.Max(1f, rad - inset * 0.6f);

        var atlas = Renderer.Atlas;
        if (atlas.HasAtlas && atlas.PaperInner.Valid)
        {
            var tint = new Vector4(brightness * 1.06f, brightness * 1.05f, brightness * 1.03f, 1f);
            Renderer.Sprite(atlas.PaperInner, innerR, tint, innerRad);
            if (atlas.PaperDeckled.Valid)
                Renderer.NineSlice(atlas.PaperDeckled, innerR, 12f * Scale, 7f * Scale, innerRad, tint);
        }
        else
        {
            var fill = new Vector4(Tokens.Paper.X * brightness, Tokens.Paper.Y * brightness, Tokens.Paper.Z * brightness, 1f);
            Renderer.Rect(innerR, fill, innerRad);
        }
    }

    /// <summary>
    /// Draws a recessed dark well (<c>.m-well</c>).
    /// </summary>
    public void Well(UiRect r, float radius = -1f)
    {
        float rad = (radius < 0f ? Tokens.RadiusInner : radius) * Scale;
        Renderer.Well(r, Tokens.WellFill, Tokens.WellBorder, rad);
    }

    /// <summary>
    /// Draws a 1px horizontal divider rule (<c>.m-rule</c>).
    /// </summary>
    public void Rule(float x, float y, float width, bool soft = false) =>
        Renderer.Rect(new UiRect(MathF.Round(x), MathF.Round(y), MathF.Round(width), MathF.Max(1f, MathF.Round(Scale))),
            soft ? Tokens.PlateRimSoft : Tokens.PlateRim);

    /// <summary>
    /// Draws a 2px keyboard focus ring around <paramref name="r"/> when <paramref name="id"/> has keyboard focus.
    /// </summary>
    public void FocusRingIfFocused(ulong id, UiRect r, float radius)
    {
        if (Input.FocusedId != id || id == 0) return;
        float pad = 2f * Scale;
        var outer = new UiRect(r.X - pad, r.Y - pad, r.Width + pad * 2f, r.Height + pad * 2f);
        Renderer.Rect(outer, Vector4.Zero, radius + pad, Tokens.FocusRing, 2f * Scale);
    }

    #endregion

    #region Buttons & Interactive Controls

    /// <summary>
    /// How much of its alpha the image of a disabled <see cref="ImageButton"/> keeps.
    /// </summary>
    const float DisabledImageAlpha = 0.4f;

    /// <summary>
    /// Draws a forged 9-slice button (<c>.m-btn</c>) with smooth hover brightening, 1px press sink, and active/danger styling.
    /// Returns <see langword="true"/> when clicked.
    /// </summary>
    public bool ForgedButton(ulong id, UiRect r, string label, bool selected = false, bool danger = false, bool disabled = false,
        float fontSize = 12f, bool uppercase = true, string? tooltip = null, bool silent = false)
    {
        var (clicked, _, _, drawR, textCol) = ForgedButtonFrame(id, r, selected, danger, disabled, tooltip, silent);
        DrawCenteredText(label, drawR, fontSize * Scale, textCol, uppercase ? 0.6f * Scale : 0f, uppercase);
        return clicked;
    }

    /// <summary>
    /// The one ink of a disabled control's text (a disabled button's, a choice that cannot be picked).
    /// </summary>
    public Vector4 DisabledInk => Tokens.GreyedBright with { W = 0.6f };

    /// <summary>
    /// Draws a forged button with a centered chevron mirrored vertically for its two directions.
    /// </summary>
    public bool ForgedChevronButton(ulong id, UiRect r, bool up, string? tooltip = null)
    {
        var (clicked, _, _, draw, colour) = ForgedButtonFrame(id, r, tooltip: tooltip);
        float x = draw.X + draw.Width * 0.5f;
        float y = draw.Y + draw.Height * 0.5f;
        float halfWidth = MathF.Min(4f * Scale, draw.Width * 0.25f);
        float halfHeight = MathF.Min(2f * Scale, draw.Height * 0.25f) * (up ? 1f : -1f);
        float stroke = MathF.Max(1f, 1.3f * Scale);
        var point = new Vector2(x, y - halfHeight);
        Renderer.Line(new(x - halfWidth, y + halfHeight), point, stroke, colour);
        Renderer.Line(point, new(x + halfWidth, y + halfHeight), stroke, colour);
        return clicked;
    }

    /// <summary>
    /// Draws the chrome and handles input for a forged 9-slice button (<c>.m-btn</c>), returning interaction state,
    /// the press-shifted interior rectangle, and the resolved foreground colour for custom button content.
    /// </summary>
    public (bool Clicked, bool Hovered, bool Pressed, UiRect DrawRect, Vector4 TextColour) ForgedButtonFrame(
        ulong id, UiRect r, bool selected = false, bool danger = false, bool disabled = false, string? tooltip = null, bool silent = false)
    {
        var (hovered, pressed, clicked, _, _) = disabled
            ? (false, false, false, false, false)
            : Input.Interact(id, r, tooltip, focusable: true, silent: silent);

        float hover = Motion.Approach(id, hovered && !disabled ? 1f : 0f, KitMotion.HoverTau);
        float sink = pressed ? 1f * Scale : 0f;
        var drawR = new UiRect(r.X, r.Y + sink, r.Width, r.Height);
        float rad = Tokens.RadiusButton * Scale;

        ForgedPlate(drawR, rad, hover, hovered, pressed || selected, danger, disabled);

        var textCol = disabled ? DisabledInk
            : danger ? Tokens.BadBright
            : selected || hovered ? Tokens.PaperLight
            : Tokens.Main;

        FocusRingIfFocused(id, drawR, rad);
        return (clicked, hovered, pressed, drawR, textCol);
    }

    /// <summary>
    /// Draws a forged button plate: the raised skin brightening with <paramref name="hover"/>, the sunken one when <paramref name="sunk"/> (pressed or
    /// selected).
    /// </summary>
    void ForgedPlate(UiRect drawR, float rad, float hover, bool hovered, bool sunk, bool danger, bool disabled)
    {
        float bright = disabled ? 0.50f : (sunk ? 0.88f : 0.76f + 0.16f * hover);
        var tint = danger
            ? new Vector4(bright * 1.05f, bright * 0.84f, bright * 0.82f, disabled ? 0.50f : 1f)
            : new Vector4(bright, bright, bright, disabled ? 0.50f : 1f);
        var rim = sunk
            ? Tokens.PaperLight with { W = 0.34f }
            : hovered
                ? Tokens.PaperLight with { W = 0.28f }
                : Tokens.Main with { W = 0.16f };

        var atlas = Renderer.Atlas;
        var skin = sunk ? atlas.ButtonPressed : atlas.ButtonRaised;
        if (atlas.HasAtlas && skin.Valid)
            Renderer.NineSlice(skin, drawR, 6f * Scale, 6f * Scale, rad, tint, rim, 1f, sunk ? 0f : 0.08f);
        else
            Renderer.Rect(drawR, Tokens.Plate with { W = disabled ? 0.50f : 0.92f }, rad, rim, 1f, 0.08f);
    }

    /// <summary>
    /// Draws a primary worn-paper button (<c>.m-paper-btn</c>) with hover brightening, 1px press sink, and legible disabled ink.
    /// </summary>
    public bool PaperButton(ulong id, UiRect r, string label, bool disabled = false, float fontSize = 12f,
        bool uppercase = true, string? tooltip = null)
    {
        var (clicked, drawR, ink) = PaperButtonFrame(id, r, disabled, tooltip);
        DrawCenteredText(label, drawR, fontSize * Scale, ink, uppercase ? 0.6f * Scale : 0f, uppercase);
        return clicked;
    }

    /// <summary>
    /// Share the paper button's interaction and worn edge with notices that print their own content on the moving face.
    /// </summary>
    internal (bool Clicked, UiRect DrawRect, Vector4 Ink) PaperButtonFrame(ulong id, UiRect r, bool disabled = false, string? tooltip = null)
    {
        var (hovered, pressed, clicked, _, _) = disabled
            ? (false, false, false, false, false)
            : Input.Interact(id, r, tooltip, focusable: true);

        float hover = Motion.Approach(id, hovered && !disabled ? 1f : 0f, KitMotion.HoverTau);
        float sink = pressed ? 1f * Scale : 0f;
        var drawR = new UiRect(r.X, r.Y + sink, r.Width, r.Height);

        PaperCard(drawR, Tokens.RadiusButton, disabled ? 0.72f : (1f + 0.10f * hover), dropShadow: true);
        var ink = disabled ? Tokens.Secondary with { W = 0.78f } : Tokens.Secondary;
        FocusRingIfFocused(id, drawR, Tokens.RadiusButton * Scale);
        return (clicked, drawR, ink);
    }

    /// <summary>
    /// Draws <paramref name="image"/> (none: nothing in its place) as a button with no plate, for an icon floating over the world: under the
    /// pointer a dark rounded backing with a light rim comes up behind it, so a white icon shows it on any ground; a press darkens it and sinks the
    /// button by 1px; a disabled one is dimmed and keeps its tooltip. Answers its left and right clicks.
    /// </summary>
    public (bool Clicked, bool RightClicked) ImageButton(ulong id, UiRect r, SampledTexture? image, bool disabled, Vector4 tint, string? tooltip)
    {
        var (hovered, pressed, clicked, _, rightClicked) = disabled
            ? (false, false, false, false, false)
            : Input.Interact(id, r, tooltip, focusable: true);
        if (disabled && Input.Hovers(r)) Input.SetTooltip(r, tooltip);
        if (rightClicked) Input.PlayClick?.Invoke();

        float hover = Motion.Approach(id, hovered ? 1f : 0f, KitMotion.HoverTau);
        bool sunk = pressed || hovered && Input.RightDown;
        var drawR = new UiRect(r.X, r.Y + (sunk ? 1f * Scale : 0f), r.Width, r.Height);
        float rad = Tokens.RadiusButton * Scale;

        var backing = Tokens.Plate with { W = sunk ? 0.88f : 0.62f * hover };
        if (backing.W > 0.01f) Renderer.Rect(drawR, backing, rad, Tokens.PaperLight with { W = sunk ? 0.60f : 0.38f * hover }, 1f);
        if (image is { } shown) Image(shown, drawR, disabled ? tint with { W = tint.W * DisabledImageAlpha } : tint);

        FocusRingIfFocused(id, drawR, rad);
        return (clicked, rightClicked);
    }

    /// <summary>
    /// Draws the whole of <paramref name="image"/> stretched to <paramref name="r"/>, its colours times <paramref name="tint"/>.
    /// </summary>
    public void Image(SampledTexture image, UiRect r, Vector4 tint) => Renderer.Texture(image, r, new Vector4(0f, 0f, 1f, 1f), tint);

    /// <summary>
    /// Draws a stance toggle row (<c>.stance-btn</c>) with a glowing 6px status pip.
    /// </summary>
    public bool StanceToggle(ulong id, UiRect r, string label, bool isOn, bool disabled = false, string? tooltip = null) =>
        DrawStanceToggle(id, r, label, isOn, stopped: false, disabled, tooltip).Clicked;

    /// <summary>
    /// <see cref="StanceToggle"/> that also answers a right click, with a third look while <paramref name="stopped"/> (and off): the pip and the rim
    /// in the bright bad tone (the JOBS toggle's every job off; Meitou's look, the original has no third state).
    /// </summary>
    public (bool Clicked, bool RightClicked) StanceToggleWithStop(ulong id, UiRect r, string label, bool isOn, bool stopped, bool disabled = false,
        string? tooltip = null) =>
        DrawStanceToggle(id, r, label, isOn, stopped && !isOn, disabled, tooltip);

    /// <summary>
    /// Where a stance toggle's label starts, in logical pixels from its left edge (after the pip).
    /// </summary>
    internal const float StanceLabelInset = 20f;

    /// <summary>
    /// A stance toggle's label size, in logical pixels.
    /// </summary>
    internal const float StanceFontSize = 12f;

    /// <summary>
    /// Draws a stance toggle (<see cref="StanceToggle"/>, <see cref="StanceToggleWithStop"/>); answers its left and right clicks.
    /// </summary>
    (bool Clicked, bool RightClicked) DrawStanceToggle(ulong id, UiRect r, string label, bool isOn, bool stopped, bool disabled, string? tooltip)
    {
        var (hovered, _, clicked, _, rightClicked) = disabled
            ? (false, false, false, false, false)
            : Input.Interact(id, r, tooltip, focusable: true);

        float hover = Motion.Approach(id, hovered && !disabled ? 1f : 0f, KitMotion.HoverTau);
        float rad = 2f * Scale;

        var fill = isOn
            ? UiTokens.Rgba(38, 31, 25, 0.68f + 0.10f * hover)
            : UiTokens.Rgba(14, 11, 9, 0.44f + 0.16f * hover);
        var border = isOn
            ? Tokens.PaperLight with { W = 0.30f }
            : stopped
                ? Tokens.BadBright with { W = 0.45f + 0.15f * hover }
                : Tokens.Main with { W = 0.11f + 0.12f * hover };
        Renderer.Rect(r, fill, rad, border, 1f);

        float pipSize = 6f * Scale;
        var pipR = new UiRect(r.X + 7f * Scale, r.Y + (r.Height - pipSize) * 0.5f, pipSize, pipSize);
        if (isOn)
        {
            var glowR = new UiRect(pipR.X - 3f * Scale, pipR.Y - 3f * Scale, pipSize + 6f * Scale, pipSize + 6f * Scale);
            Renderer.RadialGradient(glowR, UiTokens.Rgba(244, 239, 226, 0.45f), UiTokens.Rgba(244, 239, 226, 0f), glowR.Width * 0.5f);
            Renderer.Rect(pipR, UiTokens.Hex(0xf4efe2, 1f), pipSize * 0.5f);
        }
        else if (stopped)
        {
            var glowR = new UiRect(pipR.X - 3f * Scale, pipR.Y - 3f * Scale, pipSize + 6f * Scale, pipSize + 6f * Scale);
            Renderer.RadialGradient(glowR, Tokens.BadBright with { W = 0.45f }, Tokens.BadBright with { W = 0f }, glowR.Width * 0.5f);
            Renderer.Rect(pipR, Tokens.BadBright, pipSize * 0.5f);
        }
        else
        {
            Renderer.Rect(pipR, UiTokens.Rgba(12, 9, 8, 0.90f), pipSize * 0.5f, Tokens.Main with { W = 0.30f }, 1f);
        }

        float textX = r.X + StanceLabelInset * Scale;
        float fontPx = StanceFontSize * Scale;
        float textY = r.Y + (r.Height - Renderer.LineHeight(fontPx)) * 0.5f;
        var textCol = disabled ? Tokens.Greyed : (isOn || hovered ? Tokens.PaperLight : Tokens.Main);
        Renderer.DrawText(label, textX, textY, fontPx, textCol, 0.6f * Scale, uppercase: true);
        FocusRingIfFocused(id, r, rad);
        return (clicked, rightClicked);
    }

    /// <summary>
    /// Draws a Kenshi <c>TickBoxSkin</c> checkbox (<c>.k-tick</c>).
    /// </summary>
    public bool TickBox(ulong id, UiRect r, bool isChecked, string? tooltip = null)
    {
        var (hovered, _, clicked, _, _) = Input.Interact(id, r, tooltip, focusable: true);
        var atlas = Renderer.Atlas;
        var region = isChecked ? atlas.TickOn : atlas.TickOff;
        float bright = hovered ? 1.12f : 1f;
        if (atlas.HasAtlas && region.Valid)
        {
            Renderer.Sprite(region, r, new Vector4(bright, bright, bright, 1f));
        }
        else
        {
            Renderer.Rect(r, Tokens.WellFill, 3f * Scale, Tokens.Main with { W = 0.35f }, 1f);
            if (isChecked)
            {
                float pad = 4f * Scale;
                Renderer.Rect(new UiRect(r.X + pad, r.Y + pad, r.Width - pad * 2f, r.Height - pad * 2f), Tokens.PaperLight, 2f * Scale);
            }
        }

        FocusRingIfFocused(id, r, 3f * Scale);
        return clicked;
    }

    /// <summary>
    /// Draws a horizontal stepper pill (<c>◂ label ▸</c>) with its label in capitals; returns <c>-1</c>, <c>0</c>, or <c>+1</c>.
    /// </summary>
    public int StepperPill(ulong id, UiRect r, string label, bool canPrev = true, bool canNext = true, string? tooltip = null) =>
        StepperPill(id, r, label, canPrev, canNext, tooltip, uppercase: true);

    /// <summary>
    /// Draws a horizontal stepper pill (<c>◂ label ▸</c>), its label in capitals when <paramref name="uppercase"/>; returns <c>-1</c>, <c>0</c>, or
    /// <c>+1</c>.
    /// </summary>
    public int StepperPill(ulong id, UiRect r, string label, bool canPrev, bool canNext, string? tooltip, bool uppercase)
    {
        Plate(r, Tokens.RadiusCard, dropShadow: true);
        float btnW = MathF.Min(22f * Scale, r.Height - 4f * Scale);
        var prevR = new UiRect(r.X + 4f * Scale, r.Y + (r.Height - btnW) * 0.5f, btnW, btnW);
        var nextR = new UiRect(r.X + r.Width - btnW - 4f * Scale, r.Y + (r.Height - btnW) * 0.5f, btnW, btnW);
        var midR = new UiRect(prevR.X + prevR.Width + 3f * Scale, r.Y + 3f * Scale,
            MathF.Max(10f, nextR.X - (prevR.X + prevR.Width) - 6f * Scale), r.Height - 6f * Scale);

        int delta = 0;
        if (ForgedButton(id ^ 0x11UL, prevR, "<", disabled: !canPrev, fontSize: 11f, uppercase: false)) delta = -1;
        PaperCard(midR, 3f, dropShadow: false);
        DrawCenteredText(label, midR, 11f * Scale, Tokens.Secondary, 0.5f * Scale, uppercase);
        if (ForgedButton(id ^ 0x22UL, nextR, ">", disabled: !canNext, fontSize: 11f, uppercase: false)) delta = 1;

        if (!string.IsNullOrEmpty(tooltip) && Input.Hovers(r)) Input.SetTooltip(r, tooltip);
        return delta;
    }

    /// <summary>
    /// Draws a segmented choice row; returns the newly selected index (or <paramref name="selected"/> if unchanged).
    /// </summary>
    public int SegmentedSwitch(ulong id, UiRect r, ReadOnlySpan<string> options, int selected) => SegmentedSwitch(id, r, options, selected, null);

    /// <summary>
    /// Draws a segmented choice row whose options <paramref name="disabled"/> names (by index; null: none) are greyed and take no click; returns
    /// the newly selected index (or <paramref name="selected"/> if unchanged).
    /// </summary>
    public int SegmentedSwitch(ulong id, UiRect r, ReadOnlySpan<string> options, int selected, Func<int, bool>? disabled)
    {
        if (options.Length == 0) return selected;

        float gap = 4f * Scale;
        float itemW = (r.Width - gap * (options.Length - 1)) / options.Length;
        int result = selected;
        for (int i = 0; i < options.Length; i++)
        {
            var btnR = new UiRect(r.X + i * (itemW + gap), r.Y, itemW, r.Height);
            bool off = disabled?.Invoke(i) == true;
            if (ForgedButton(id ^ ((ulong)i * 0x9E3779B9UL), btnR, options[i], selected: i == selected, disabled: off, fontSize: 11f))
                result = i;
        }

        return result;
    }

    /// <summary>
    /// Draws the unified Meitou vertical scrollbar along the right edge of <paramref name="wellR"/>, smoothly expanding in width and brightness
    /// when hovered or dragged via <see cref="KitInput.Scroll"/>.
    /// </summary>
    public void Scrollbar(ulong id, UiRect wellR, float contentHeight, float viewHeight = -1f, float insetRight = 3f, float padY = 4f)
    {
        float vh = viewHeight > 0f ? viewHeight : wellR.Height;
        if (contentHeight <= vh + 1f) return;

        var (hovered, dragging, scroll) = Input.ScrollbarState(id);
        float pad = padY * Scale;
        float trackH = MathF.Max(16f * Scale, wellR.Height - pad * 2f);
        float rightEdge = wellR.X + wellR.Width - insetRight * Scale;
        float trackY = wellR.Y + pad;

        float maxScroll = MathF.Max(1f, contentHeight - vh);
        float thumbH = Math.Clamp(trackH * (vh / contentHeight), MathF.Min(trackH, 20f * Scale), trackH);
        float thumbY = trackY + Math.Clamp(scroll / maxScroll, 0f, 1f) * (trackH - thumbH);

        DrawSlimScrollbar(id, rightEdge, trackY, trackH, thumbY, thumbH, hovered, dragging, alignRight: true);
    }

    /// <summary>
    /// Draws the slim expanding vertical scrollbar track and thumb at <paramref name="anchorX"/> (right edge when <paramref name="alignRight"/> is
    /// true, horizontal centre otherwise), animating width and brightness from <paramref name="hovered"/> and <paramref name="dragging"/>.
    /// </summary>
    public void DrawSlimScrollbar(ulong id, float anchorX, float trackY, float trackH, float thumbY, float thumbH, bool hovered, bool dragging,
        bool alignRight = false, bool onLightPaper = false)
    {
        float expandTarget = dragging ? 1f : hovered ? 0.55f : 0f;
        float expand = Motion.Approach(id ^ 0x5CB0UL, expandTarget, KitMotion.HoverTau);
        float dragGlow = Motion.Approach(id ^ 0x5CB1UL, dragging ? 1f : 0f, KitMotion.HoverTau);

        float trackW = (3.5f + 4.5f * expand) * Scale;
        float trackX = alignRight ? anchorX - trackW : anchorX - trackW * 0.5f;

        var trackCol = onLightPaper
            ? Tokens.Secondary with { W = 0.22f + 0.16f * expand }
            : Tokens.Main with { W = 0.08f + 0.12f * expand };
        var restThumb = onLightPaper ? Tokens.Secondary with { W = 0.62f } : Tokens.PlateRim with { W = 0.52f };
        var hoverThumb = onLightPaper ? Tokens.Secondary with { W = 0.82f } : Tokens.PaperLight with { W = 0.84f };
        var dragThumb = onLightPaper ? Tokens.PaperEdge with { W = 0.94f } : Tokens.BrassLight with { W = 0.96f };
        var thumbCol = Vector4.Lerp(Vector4.Lerp(restThumb, hoverThumb, expand), dragThumb, dragGlow);

        float rad = trackW * 0.5f;
        Renderer.Rect(new UiRect(trackX, trackY, trackW, trackH), trackCol, rad);
        Renderer.Rect(new UiRect(trackX, thumbY, trackW, thumbH), thumbCol, rad);
    }

    /// <summary>
    /// Draws a user-friendly HSV colour picker (<see cref="KitColorPicker"/>) inside <paramref name="r"/> for 24-bit RGB colour
    /// <paramref name="rgb"/> (<c>0xRRGGBB</c>).
    /// </summary>
    public ColorPickerResult ColorPicker(ulong id, UiRect r, int rgb, bool showPresets = true) =>
        KitColorPicker.Draw(this, id, r, rgb, showPresets);

    /// <summary>
    /// Draws one clickable table column header in <paramref name="r"/> at layout scale <paramref name="s"/>: brass with a direction mark
    /// (<c>^</c> ascending, <c>v</c> descending) when it is the <paramref name="active"/> sort column, else <paramref name="restInk"/> (grey by
    /// default) that lightens on hover. Returns whether it was clicked; the caller flips or moves its sort.
    /// </summary>
    public bool SortHeader(ulong id, UiRect r, string label, bool active, bool ascending, float s, bool rightAlign = false,
        Vector4? restInk = null)
    {
        var (hov, _, click, _, _) = Input.Interact(id, r, null, focusable: false);
        string shown = active ? label + (ascending ? " ^" : " v") : label;
        float px = 11f * s;
        var ink = active ? Tokens.BrassLight : hov ? Tokens.PaperLight : restInk ?? Tokens.GreyedBright;

        if (rightAlign)
        {
            DrawRightText(shown, new UiRect(r.X, r.Y, MathF.Max(10f, r.Width - 6f * s), r.Height), px, ink, 0.4f * s, uppercase: true);
            return click;
        }

        float ty = r.Y + (r.Height - Renderer.LineHeight(px)) * 0.5f;
        Renderer.DrawText(shown, r.X + 4f * s, ty, px, ink, 0.4f * s, uppercase: true);
        return click;
    }

    #endregion

    #region Sliders

    /// <summary>
    /// Draws a draggable horizontal slider (<c>min..max</c>) in the Meitou slider look (<see cref="SliderLook"/>); returns the updated value.
    /// </summary>
    public float ForgedSlider(ulong id, UiRect r, float value, float min, float max, string? tooltip = null) =>
        Slide(id, r, value, min, max, null, tooltip).Value;

    /// <summary>
    /// Draws the Meitou slider control across <paramref name="r"/>: <c>&lt;</c>/<c>&gt;</c> steppers around the slider (notched at
    /// <paramref name="mid"/>, the default, when given) and the recessed value box at the right showing the value through <paramref name="format"/>.
    /// Returns the value moved by a step or a drag, snapped to <paramref name="step"/> and kept in <c>min..max</c>; an untouched value comes back
    /// as it was.
    /// </summary>
    internal float SteppedSlider(ulong id, UiRect r, float value, float min, float max, float step, Func<float, string> format,
        float? mid = null, Vector4? valueInk = null, float valueWidth = SliderLook.ValueWidth)
    {
        var (lessR, trackR, moreR, valueR) = SteppedSliderLayout(r, valueWidth);
        float next = value;
        if (ForgedButton(id ^ 0x11UL, lessR, "<", disabled: value <= min, fontSize: 10.5f, uppercase: false)) next -= step;
        if (ForgedButton(id ^ 0x33UL, moreR, ">", disabled: value >= max, fontSize: 10.5f, uppercase: false)) next += step;

        var (moved, active) = Slide(id ^ 0x22UL, trackR, next, min, max, mid, null);
        float result = moved == value ? value : Math.Clamp(SnapToStep(moved, step), min, max);

        SliderValueBox(valueR, format(result), active ? Tokens.PaperLight : valueInk ?? Tokens.Main);
        return result;
    }

    /// <summary>
    /// Draws a slider's groove centred in <paramref name="r"/>, filled up to <paramref name="fraction"/>, with a notch at <paramref name="notch"/>
    /// (a fraction of the track) when given.
    /// </summary>
    internal void SliderGroove(UiRect r, float fraction, float? notch = null)
    {
        float h = MathF.Min(r.Height, SliderLook.GrooveHeight * Scale);
        var grooveR = new UiRect(r.X, r.Y + (r.Height - h) * 0.5f, r.Width, h);
        Renderer.Rect(grooveR, SliderLook.GrooveFill, SliderLook.GrooveRadius * Scale, Tokens.PlateRim, 1f);
        var shadowR = new UiRect(grooveR.X + 1f, grooveR.Y + 1f, MathF.Max(0f, grooveR.Width - 2f), SliderLook.GrooveShadowHeight * Scale);
        Renderer.Rect(shadowR, SliderLook.GrooveShadow);

        if (fraction > 0.005f) SliderFill(grooveR, fraction);
        if (notch is { } n) SliderNotch(grooveR, n);
    }

    /// <summary>
    /// Draws a slider's knob at <paramref name="fraction"/> of the track <paramref name="r"/>, centred on its value and kept inside the track.
    /// </summary>
    internal void SliderKnob(UiRect r, float fraction, bool active)
    {
        float w = SliderLook.KnobWidth * Scale;
        float h = MathF.Min(r.Height, SliderLook.KnobHeight * Scale);
        float x = SliderLook.KnobX(r.X, r.Width, fraction, w);
        SliderKnobAt(new UiRect(x, r.Y + (r.Height - h) * 0.5f, w, h), active);
    }

    /// <summary>
    /// Draws a slider knob filling <paramref name="knobR"/>: the raised button skin, brighter with a light rim when <paramref name="active"/>
    /// (hovered or dragged), and a recessed grip line down its middle.
    /// </summary>
    internal void SliderKnobAt(UiRect knobR, bool active)
    {
        float bright = active ? SliderLook.KnobActive : SliderLook.KnobRest;
        var rim = active ? Tokens.BrassLight : Tokens.Main with { W = 0.35f };
        var atlas = Renderer.Atlas;
        float slice = SliderLook.KnobSlice * Scale;
        if (atlas.HasAtlas && atlas.ButtonRaised.Valid)
            Renderer.NineSlice(atlas.ButtonRaised, knobR, slice, slice, 2f * Scale, new Vector4(bright, bright, bright, 1f), rim, 1f, 0.14f);
        else
            Renderer.Rect(knobR, active ? Tokens.PaperLight : Tokens.BrassLight, 2f * Scale, rim, 1f);

        float inset = SliderLook.GripInset * Scale;
        var gripR = new UiRect(knobR.X + knobR.Width * 0.5f - 0.5f, knobR.Y + inset, 1f, MathF.Max(0f, knobR.Height - inset * 2f));
        Renderer.Rect(gripR, SliderLook.Grip);
    }

    /// <summary>
    /// Draws a slider's recessed value box with <paramref name="text"/> centred in <paramref name="ink"/>.
    /// </summary>
    internal void SliderValueBox(UiRect r, string text, Vector4 ink)
    {
        Renderer.Rect(r, SliderLook.ValueFill, 3f * Scale, Tokens.PlateRimSoft, 1f);
        DrawCenteredText(text, r, 12f * Scale, ink);
    }

    /// <summary>
    /// Draws a slider stepper's face (<c>&lt;</c> or <c>&gt;</c>) for a control whose input is handled elsewhere (a MyGUI slider's ends).
    /// </summary>
    internal void SliderStepperFace(UiRect r, string label, bool hovered)
    {
        ForgedPlate(r, Tokens.RadiusButton * Scale, hovered ? 1f : 0f, hovered, sunk: false, danger: false, disabled: false);
        DrawCenteredText(label, r, 10.5f * Scale, hovered ? Tokens.PaperLight : Tokens.Main);
    }

    /// <summary>
    /// Handles a slider's drag across <paramref name="r"/> and draws its groove and knob; returns the dragged value and whether the slider is
    /// hovered or dragged.
    /// </summary>
    (float Value, bool Active) Slide(ulong id, UiRect r, float value, float min, float max, float? mid, string? tooltip)
    {
        var (hovered, pressed, _, _, _) = Input.Interact(id, r, tooltip, focusable: true, silent: true);
        if (pressed && r.Width > 0f && max > min)
            value = min + Math.Clamp((Input.Pointer.X - r.X) / r.Width, 0f, 1f) * (max - min);

        float fraction = SliderLook.Fraction(value, min, max);
        float? notch = mid is { } m && m > min && m < max ? SliderLook.Fraction(m, min, max) : null;
        SliderGroove(r, fraction, notch);
        SliderKnob(r, fraction, hovered || pressed);
        return (value, hovered || pressed);
    }

    /// <summary>
    /// Splits a stepped slider's row into its left stepper, track, right stepper and value box (<paramref name="valueWidth"/> units wide).
    /// </summary>
    (UiRect Less, UiRect Track, UiRect More, UiRect Value) SteppedSliderLayout(UiRect r, float valueWidth)
    {
        float size = MathF.Min(r.Height, SliderLook.StepperSize * Scale);
        float gap = SliderLook.Gap * Scale;
        float y = r.Y + (r.Height - size) * 0.5f;
        var valueR = new UiRect(r.X + r.Width - valueWidth * Scale, y, valueWidth * Scale, size);
        var moreR = new UiRect(valueR.X - gap - size, y, size, size);
        var lessR = new UiRect(r.X, y, size, size);

        float trackX = lessR.X + size + gap;
        var trackR = new UiRect(trackX, r.Y, MathF.Max(1f, moreR.X - gap - trackX), r.Height);
        return (lessR, trackR, moreR, valueR);
    }

    /// <summary>
    /// <paramref name="value"/> rounded to a whole number of <paramref name="step"/>s (unchanged without a step).
    /// </summary>
    static float SnapToStep(float value, float step)
    {
        if (step <= 0f) return value;

        // Multiplying by the steps per unit (20 for 0.05) rounds cleaner than dividing by the step.
        float perUnit = 1f / step;
        return MathF.Round(value * perUnit) / perUnit;
    }

    /// <summary>
    /// Fills a slider's groove from its left end up to <paramref name="fraction"/>.
    /// </summary>
    void SliderFill(UiRect grooveR, float fraction)
    {
        float w = MathF.Max(0f, (grooveR.Width - 4f) * Math.Clamp(fraction, 0f, 1f));
        var fillR = new UiRect(grooveR.X + 2f, grooveR.Y + 2f, w, MathF.Max(2f, grooveR.Height - 4f));
        Renderer.Rect(fillR, SliderLook.Fill, 1.5f * Scale);
    }

    /// <summary>
    /// Draws the notch across a slider's groove at <paramref name="fraction"/> marking the default value.
    /// </summary>
    void SliderNotch(UiRect grooveR, float fraction)
    {
        float x = MathF.Round(grooveR.X + fraction * grooveR.Width);
        var notchR = new UiRect(x - 0.5f, grooveR.Y - 2f * Scale, MathF.Max(1.2f, 1.5f * Scale), grooveR.Height + 4f * Scale);
        Renderer.Rect(notchR, Tokens.PlateRim with { W = SliderLook.NotchAlpha });
    }

    #endregion

    #region Data Visualization (Bars, Stat Rows, Portraits, Editable)

    /// <summary>
    /// The dark track under the medical bars and <see cref="ColourBar"/>.
    /// </summary>
    static readonly Vector4 BarTrack = UiTokens.Rgba(14, 11, 10, 0.85f);

    /// <summary>
    /// Draws a Kenshi progress meter (<c>prog-empty</c> / <c>prog-filled</c>) at <paramref name="fraction"/> (<c>0..1</c>).
    /// </summary>
    public void ProgressBar(ulong id, UiRect r, float fraction, bool smooth = true)
    {
        float f = smooth ? Motion.Bar(id, Math.Clamp(fraction, 0f, 1f)) : Math.Clamp(fraction, 0f, 1f);
        float rad = Tokens.RadiusBar * Scale;
        var atlas = Renderer.Atlas;

        if (atlas.HasAtlas && atlas.ProgressEmpty.Valid)
            Renderer.Sprite(atlas.ProgressEmpty, r, Vector4.One, rad, Tokens.Main with { W = 0.16f }, 1f);
        else
            Renderer.Rect(r, Tokens.WellFill, rad, Tokens.Main with { W = 0.16f }, 1f);

        if (f > 0.002f)
        {
            var fillR = new UiRect(r.X + 1f, r.Y + 1f, MathF.Max(0f, (r.Width - 2f) * f), MathF.Max(0f, r.Height - 2f));
            if (atlas.HasAtlas && atlas.ProgressFilled.Valid)
            {
                var b = atlas.ProgressFilled.BoundsUv;
                var uv = new Vector4(b.X, b.Y, b.X + (b.Z - b.X) * f, b.W);
                Renderer.Texture(atlas.Atlas, fillR, uv, Vector4.One, MathF.Max(0f, rad - 1f));
            }
            else
            {
                Renderer.Rect(fillR, Tokens.Good, MathF.Max(0f, rad - 1f));
            }
        }
    }

    /// <summary>
    /// Draws a meter filled with <paramref name="fill"/> to <paramref name="fraction"/> (<c>0..1</c>, not a number: empty) in the look of the clean
    /// medical bars' Colour fills, on a track of <paramref name="back"/> (null: theirs); <paramref name="radius"/> in logical units (negative: theirs).
    /// </summary>
    public void ColourBar(ulong id, UiRect r, float fraction, Vector4 fill, Vector4? back = null, float radius = -1f)
    {
        float rad = (radius < 0f ? Tokens.RadiusBar : radius) * Scale;
        Renderer.Rect(r, back ?? BarTrack, rad, Tokens.MetalEdge, 1f);

        float shown = Motion.Bar(id, float.IsNaN(fraction) ? 0f : Math.Clamp(fraction, 0f, 1f));
        if (shown > 0.002f) DrawFlatFill(BarInside(r, 1f), shown, fill, edgeInset: 0f, MathF.Max(0f, rad - 1f));
    }

    /// <summary>
    /// The part of bar <paramref name="r"/> its fills take, <paramref name="inset"/> px inside its track.
    /// </summary>
    static UiRect BarInside(UiRect r, float inset) =>
        new(r.X + inset, r.Y + inset, MathF.Max(0f, r.Width - inset * 2f), MathF.Max(0f, r.Height - inset * 2f));

    /// <summary>
    /// Draws a multi-layer Kenshi medical/limb bar (Clean Bars or Rib Cage trough) with right-anchored stun/wear cap,
    /// smoothed damage trail, rate chevrons, and auto dark/light label contrast. With <paramref name="colour"/> the layers are flat token fills
    /// (the inspector's <c>Bar colours: Colour</c>) instead of the game's paper bar textures; <paramref name="hungerRow"/> draws the row's middle
    /// layer, the Hunger below its penalty line, in <see cref="UiTokens.BarColourHunger"/> there.
    /// </summary>
    public void MedicalBar(ulong id, UiRect trackR, UiRect valueR, in MedicalBarSpec spec, bool cleanStyle, bool drawText = true,
        bool colour = false, bool hungerRow = false)
    {
        float rad = cleanStyle ? Tokens.RadiusBar * Scale : 0f;
        Renderer.Rect(trackR, BarTrack, rad, cleanStyle ? Tokens.MetalEdge : null, cleanStyle ? 1f : 0f);

        var (life, trail) = Motion.BarWithTrail(id, spec.LifeFrac);
        var innerR = BarInside(trackR, cleanStyle ? 1f : 0f);

        // The Rib Cage track reaches 1px above its hole, under the cage, so the Colour fills' top edge sits 1px lower there.
        float edgeInset = cleanStyle ? 0f : 1f;
        Span<MedicalBarFill> layers = stackalloc MedicalBarFill[MedicalBarLayers.Max];
        int count = MedicalBarLayers.Plan(spec, life, layers);
        for (int i = 0; i < count; i++)
        {
            if (colour) DrawColourBarLayer(innerR, layers[i], spec.IsRobot, trail, hungerRow, edgeInset);
            else DrawPaperBarLayer(innerR, layers[i], spec.IsRobot, trail);
        }

        if (drawText) MedicalBarText(trackR, valueR, spec, life, cleanStyle, colour);
    }

    /// <summary>
    /// Draws one layer in the paper look: the game's bar texture (its token colour while the atlas lacks it).
    /// </summary>
    void DrawPaperBarLayer(UiRect innerR, MedicalBarFill fill, bool robot, float trail)
    {
        var atlas = Renderer.Atlas;
        switch (fill.Layer)
        {
            case MedicalBarLayer.Hurt:
                DrawBarLayer(innerR, fill.Frac, atlas.BarHurt, Tokens.BarHurt);
                break;
            case MedicalBarLayer.Trail:
                DrawDamageTrail(innerR, fill.Frac, trail);
                break;
            case MedicalBarLayer.Stunned:
                DrawBarLayer(innerR, fill.Frac, atlas.BarStunned, Tokens.BarStunned);
                break;
            case MedicalBarLayer.Healed:
                DrawBarLayer(innerR, fill.Frac, atlas.BarHealed, Tokens.BarHealed);
                break;
            case MedicalBarLayer.Splint:
                DrawBarLayer(innerR, fill.Frac, atlas.BarSplint, Tokens.BarHealed);
                break;
            case MedicalBarLayer.Life:
                DrawBarLayer(innerR, fill.Frac, robot ? atlas.BarRobot : atlas.BarLife, robot ? Tokens.BarRobot : Tokens.BarLife);
                break;
            case MedicalBarLayer.WearCap:
                DrawWearCap(innerR, fill.Frac, false);
                break;
            case MedicalBarLayer.Crushed:
                DrawCrushedOverlay(innerR);
                break;
        }
    }

    /// <summary>
    /// Draws one layer in the Colour look: flat paper tokens (the Hunger row's middle layer <see cref="UiTokens.BarColourHunger"/>), the life
    /// fill green, or blue for a robotic part, with a lighter top edge <paramref name="edgeInset"/> below the bar's top; the crushed X pattern
    /// keeps the game's texture, so a stump still reads apart from a cut.
    /// </summary>
    void DrawColourBarLayer(UiRect innerR, MedicalBarFill fill, bool robot, float trail, bool hungerRow, float edgeInset)
    {
        switch (fill.Layer)
        {
            case MedicalBarLayer.Hurt:
                Renderer.Rect(FillRect(innerR, fill.Frac), Tokens.BarHurt);
                break;
            case MedicalBarLayer.Trail:
                DrawDamageTrail(innerR, fill.Frac, trail);
                break;
            case MedicalBarLayer.Stunned:
                Renderer.Rect(FillRect(innerR, fill.Frac), Tokens.BarStunned);
                break;
            case MedicalBarLayer.Healed:
                DrawFlatFill(innerR, fill.Frac, hungerRow ? Tokens.BarColourHunger : Tokens.BarHealed, edgeInset);
                break;
            case MedicalBarLayer.Splint:
                Renderer.Rect(FillRect(innerR, fill.Frac), Tokens.BarHealed);
                break;
            case MedicalBarLayer.Life:
                DrawFlatFill(innerR, fill.Frac, robot ? Tokens.BarColourRobot : Tokens.BarColourLife, edgeInset);
                break;
            case MedicalBarLayer.WearCap:
                DrawWearCap(innerR, fill.Frac, true);
                break;
            case MedicalBarLayer.Crushed:
                DrawCrushedOverlay(innerR);
                break;
        }
    }

    /// <summary>
    /// Draws the crushed skin's X pattern over the whole bar, or dark diagonal crosses while the atlas lacks it.
    /// </summary>
    void DrawCrushedOverlay(UiRect innerR)
    {
        var region = Renderer.Atlas.BarCrushed;
        if (Renderer.Atlas.HasAtlas && region.Valid)
        {
            Renderer.Sprite(region, innerR, Vector4.One);
            return;
        }

        // One cross per bar height, as the skin's pattern (300 x 26 with 12 crosses).
        var ink = UiTokens.Rgba(54, 54, 54, 1f);
        int crosses = Math.Max(1, (int)MathF.Round(innerR.Width / MathF.Max(1f, innerR.Height)));
        float cell = innerR.Width / crosses;
        for (int i = 0; i < crosses; i++)
        {
            var cellR = new UiRect(innerR.X + cell * i, innerR.Y, cell, innerR.Height);
            DrawCross(cellR, MathF.Max(1f, Scale * 1.5f), ink);
        }
    }

    /// <summary>
    /// Draws a diagonal X spanning <paramref name="r"/>.
    /// </summary>
    void DrawCross(UiRect r, float thickness, Vector4 colour)
    {
        var a = new Vector2(r.X, r.Y);
        var b = new Vector2(r.X + r.Width, r.Y + r.Height);
        Renderer.Line(a, b, thickness, colour);
        Renderer.Line(new Vector2(a.X, b.Y), new Vector2(b.X, a.Y), thickness, colour);
    }

    /// <summary>
    /// A brief bright crimson-amber flash over the part of the bar the life just lost.
    /// </summary>
    void DrawDamageTrail(UiRect innerR, float life, float trail)
    {
        if (trail <= life + 0.005f) return;

        var flashR = new UiRect(innerR.X + innerR.Width * life, innerR.Y, innerR.Width * (trail - life), innerR.Height);
        Renderer.Rect(flashR, Tokens.BadBright with { W = 0.68f });
    }

    /// <summary>
    /// Draws the right-anchored wear / stun cap and its dark seam: the stunned texture, or its flat token in the Colour look.
    /// </summary>
    void DrawWearCap(UiRect innerR, float wearCapFrac, bool colour)
    {
        if (wearCapFrac <= 0.002f) return;

        float capW = innerR.Width * Math.Clamp(wearCapFrac, 0f, 1f);
        var capR = new UiRect(innerR.X + innerR.Width - capW, innerR.Y, capW, innerR.Height);
        var atlas = Renderer.Atlas;
        if (!colour && atlas.HasAtlas && atlas.BarStunned.Valid)
            Renderer.Sprite(atlas.BarStunned, capR, new Vector4(1f, 1f, 1f, 0.92f));
        else
            Renderer.Rect(capR, Tokens.BarStunned with { W = 0.92f });

        Renderer.Rect(new UiRect(capR.X, innerR.Y, 1f, innerR.Height), UiTokens.Rgba(10, 8, 7, 0.85f));
    }

    /// <summary>
    /// Draws a flat fill of <paramref name="fill"/> over <paramref name="frac"/> of the bar with a slightly lighter edge <paramref name="edgeInset"/>
    /// below its top, between its corners of <paramref name="radius"/> px.
    /// </summary>
    void DrawFlatFill(UiRect innerR, float frac, Vector4 fill, float edgeInset, float radius = 0f)
    {
        var fillR = FillRect(innerR, frac);
        Renderer.Rect(fillR, fill, radius);

        float edgeH = MathF.Min(MathF.Max(0f, fillR.Height - edgeInset), MathF.Max(1f, MathF.Round(Scale)));
        var edge = Vector4.Lerp(fill, Vector4.One, 0.28f) with { W = fill.W };
        Renderer.Rect(new UiRect(fillR.X + radius, fillR.Y + edgeInset, fillR.Width - radius * 2f, edgeH), edge);
    }

    /// <summary>
    /// The left <paramref name="frac"/> (clamped to <c>0..1</c>) of a bar's inner rectangle.
    /// </summary>
    static UiRect FillRect(UiRect innerR, float frac) =>
        new(innerR.X, innerR.Y, innerR.Width * Math.Clamp(frac, 0f, 1f), innerR.Height);

    /// <summary>
    /// Draws the label, rate chevron, and tabular value for a medical bar (called after the rib-cage overlay in Rib Cage mode).
    /// Splits the ink at the bright-fill edge (life, bandaged, or splint) so dark ink sits on bright fill and light ink sits on dark track;
    /// in the Colour look (<paramref name="colour"/>) the ink on the fill is whichever of the dark and light inks contrasts more with its green.
    /// The label and the rate are cut at the bar's ends, as the Faithful panel's are: the Blood row's run of <c>&lt;</c> can be 100 long.
    /// </summary>
    public void MedicalBarText(UiRect trackR, UiRect valueR, in MedicalBarSpec spec, float life, bool cleanStyle, bool colour = false)
    {
        float innerX = trackR.X + (cleanStyle ? 1f : 0f);
        float innerW = MathF.Max(0f, trackR.Width - (cleanStyle ? 2f : 0f));

        float brightFrac = spec.IsRobot ? 0f : Math.Clamp(MathF.Max(life, MathF.Max(spec.HealedFrac, spec.SplintFrac)), 0f, 1f);
        float brightEndX = innerX + innerW * brightFrac;
        var fillInk = colour ? PaperInk.Contrasting(Tokens.BarColourLife, Tokens.Secondary, Tokens.PaperLight) : Tokens.Secondary;

        float fontPx = 12.5f * Scale;
        string displayLabel = cleanStyle && !string.IsNullOrEmpty(spec.RateText)
            ? $"{spec.Label} {spec.RateText}"
            : spec.Label;

        float textW = Renderer.MeasureText(displayLabel, fontPx);
        float textH = Renderer.LineHeight(fontPx);

        // A text longer than the bar starts at its left end, so the name stays and the end of the rate is cut.
        float tx = MathF.Max(trackR.X + (trackR.Width - textW) * 0.5f, innerX + 4f * Scale);
        float ty = MathF.Round(trackR.Y + (trackR.Height - textH) * 0.5f - 1f * Scale);

        // Cut at the bar's ends only: a rib cage hole can be lower than the text's line, and a robot's shadow lies a pixel under it.
        var lineR = new UiRect(innerX, ty, innerW, textH + 1f);
        Renderer.PushClip(lineR);
        if (spec.IsRobot) Renderer.DrawText(displayLabel, tx + 1f, ty + 1f, fontPx, UiTokens.Rgba(10, 8, 7, 0.85f), shadow: true);

        DrawSplitInkText(displayLabel, tx, ty, fontPx, textW, lineR, brightEndX, fillInk);
        if (!cleanStyle && !string.IsNullOrEmpty(spec.RateText))
        {
            float ratePx = 11f * Scale;
            float rateW = Renderer.MeasureText(spec.RateText, ratePx);
            float rx = innerX + innerW - rateW - 4f * Scale;
            float ry = MathF.Round(trackR.Y + (trackR.Height - Renderer.LineHeight(ratePx)) * 0.5f - 0.5f * Scale);
            DrawSplitInkText(spec.RateText, rx, ry, ratePx, rateW, lineR, brightEndX, fillInk);
        }

        Renderer.PopClip();

        if (valueR.Width > 0 && !string.IsNullOrEmpty(spec.ValueText))
            DrawRightText(spec.ValueText, valueR, fontPx, Tokens.PaperLight);

        if (!string.IsNullOrEmpty(spec.Tooltip) && Input.PointerIn(trackR))
        {
            Input.HoveredTooltip = spec.Tooltip;
            Input.HoveredRect = trackR;
        }
    }

    /// <summary>
    /// Draws one line of bar text of width <paramref name="width"/>, <paramref name="fillInk"/> left of <paramref name="brightEndX"/> (the bright
    /// fill's edge) and light ink right of it; <paramref name="lineR"/> is the part of the bar the text shows in.
    /// </summary>
    void DrawSplitInkText(string text, float x, float y, float px, float width, UiRect lineR, float brightEndX, Vector4 fillInk)
    {
        float right = lineR.X + lineR.Width;
        if (brightEndX <= MathF.Max(x, lineR.X))
        {
            Renderer.DrawText(text, x, y, px, Tokens.PaperLight);
        }
        else if (brightEndX >= MathF.Min(x + width, right))
        {
            Renderer.DrawText(text, x, y, px, fillInk);
        }
        else
        {
            Renderer.PushClip(lineR with { Width = brightEndX - lineR.X });
            Renderer.DrawText(text, x, y, px, fillInk);
            Renderer.PopClip();

            Renderer.PushClip(lineR with { X = brightEndX, Width = right - brightEndX });
            Renderer.DrawText(text, x, y, px, Tokens.PaperLight);
            Renderer.PopClip();
        }
    }

    /// <summary>
    /// Draws a key-value row with left label and right-aligned value.
    /// </summary>
    public void KeyValueRow(UiRect r, string label, string value, Vector4? valueColour = null, float fontSize = 12f, string? tooltip = null) =>
        KeyValueRow(r, label, value, valueColour, fontSize, tooltip, false);

    /// <summary>
    /// Draws a key/value row with an optional strike through the fitted value.
    /// </summary>
    public void KeyValueRow(UiRect r, string label, string value, Vector4? valueColour, float fontSize, string? tooltip, bool strikeValue)
    {
        float px = fontSize * Scale;
        float ty = r.Y + (r.Height - Renderer.LineHeight(px)) * 0.5f;
        string fittedVal = Renderer.FitText(value, r.Width, px);
        float valW = Renderer.MeasureText(fittedVal, px);
        string fittedLbl = Renderer.FitText(label, r.Width - valW - 8f * Scale, px);

        // A label cut down to the ellipsis alone says nothing: a long value takes the whole row.
        if (fittedLbl != "...") Renderer.DrawText(fittedLbl, r.X, ty, px, Tokens.Main);
        float valueX = r.X + r.Width - valW;
        var ink = valueColour ?? Tokens.PaperLight;
        Renderer.DrawText(fittedVal, valueX, ty, px, ink);
        if (strikeValue && valW > 0) Renderer.Rect(UiPainter.StrikeThrough(valueX, ty, valW, Renderer.LineHeight(px)), ink);

        if (!string.IsNullOrEmpty(tooltip) && Input.PointerIn(r))
        {
            Input.HoveredTooltip = tooltip;
            Input.HoveredRect = r;
        }
    }

    /// <summary>
    /// A stat row's change text size, before the scale.
    /// </summary>
    public const float DeltaPx = 11.5f;

    /// <summary>
    /// The width the change <paramref name="deltaText"/> takes at the right of a stat row at scale <paramref name="s"/>, the gap before it included:
    /// room for two digits, and more for a longer one. None without a change. Rows listed together share the widest, so their values line up.
    /// </summary>
    public float DeltaLane(string? deltaText, float s) =>
        string.IsNullOrEmpty(deltaText) ? 0f : MathF.Max(24f * s, Renderer.MeasureText(deltaText, DeltaPx * s) + 6f * s);

    /// <summary>
    /// Draws a two-lane stat row (uppercase label, right-aligned base value, optional aligned <c>(+N)/(-N)</c> delta lane
    /// <paramref name="deltaLaneW"/> pixels wide (<see cref="DeltaLane"/>), and an optional subtle fractional XP progress hairline underneath).
    /// </summary>
    public void TwoLaneStatRow(UiRect r, string label, string baseValue, string? deltaText, bool deltaGood, float deltaLaneW,
        float xpFraction, string? tooltip = null, bool showHairline = true, bool colourValue = false)
    {
        float lblPx = 11f * Scale;
        float valPx = 12.5f * Scale;
        float barH = showHairline ? MathF.Max(1f, MathF.Round(1.25f * Scale)) : 0f;
        float barGap = showHairline ? 1.25f * Scale : 0f;
        float textH = r.Height - barH - barGap;

        float ty = r.Y + (textH - Renderer.LineHeight(valPx)) * 0.5f;
        float lTy = r.Y + (textH - Renderer.LineHeight(lblPx)) * 0.5f;

        float baseW = Renderer.MeasureText(baseValue, valPx);
        float maxLblW = MathF.Max(10f, r.Width - baseW - deltaLaneW - 6f * Scale);
        string fittedLbl = Renderer.FitText(label, maxLblW, lblPx, 0.5f * Scale, uppercase: true);

        bool hovered = Input.PointerIn(r);
        var valueColour = colourValue && !string.IsNullOrEmpty(deltaText) ? (deltaGood ? Tokens.Good : Tokens.BadBright) : Tokens.PaperLight;
        Renderer.DrawText(fittedLbl, r.X, lTy, lblPx, hovered ? Tokens.PaperLight : UiTokens.Hex(0xa89f8a), 0.5f * Scale);
        Renderer.DrawText(baseValue, r.X + r.Width - deltaLaneW - baseW, ty, valPx, valueColour);

        if (!string.IsNullOrEmpty(deltaText))
        {
            float dPx = DeltaPx * Scale;
            float dW = Renderer.MeasureText(deltaText, dPx);
            Renderer.DrawText(deltaText, r.X + r.Width - dW, r.Y + (textH - Renderer.LineHeight(dPx)) * 0.5f, dPx,
                deltaGood ? Tokens.Good : Tokens.BadBright);
        }

        if (showHairline)
        {
            float rad = barH >= 3f ? 1f : 0f;
            var trackR = new UiRect(MathF.Round(r.X), MathF.Round(r.Y + r.Height - barH), MathF.Round(r.Width), barH);
            Renderer.Rect(trackR, UiTokens.Rgba(8, 6, 5, 0.38f), rad);
            float clampedXp = Math.Clamp(xpFraction, 0f, 1f);
            if (clampedXp > 0.005f)
            {
                var fillCol = hovered ? Tokens.BrassLight with { W = 0.78f } : Tokens.Main with { W = 0.40f };
                Renderer.Rect(new UiRect(trackR.X, trackR.Y, trackR.Width * clampedXp, barH), fillCol, rad);
            }
        }

        if (!string.IsNullOrEmpty(tooltip) && hovered)
        {
            Input.HoveredTooltip = tooltip;
            Input.HoveredRect = r;
        }
    }

    /// <summary>
    /// Draws a live squad portrait tile with hover lift, selection scale/bar, combat/hurt crimson glow, hit flash, the original's being-eaten
    /// overlay, floating status icons (cross, zzz), and pulsing under-attack name. Returns interaction results for selection, camera focus, and
    /// context menu.
    /// </summary>
    public (bool Clicked, bool DoubleClicked, bool RightClicked) PortraitTile(
        ulong id, UiRect tileR, float frameH, SampledTexture? portraitTex, Vector4 portraitUv, bool flipV,
        string name, bool selected, bool solidDock, bool isHurt, bool isCombat, bool isDowned,
        string portraitEdgeMode = "fade", string? tooltip = null, bool isIdle = false, bool isUnderAttack = false, float hitFlash = 0f,
        bool isUnconscious = false, bool needsHealing = false, bool isEaten = false) =>
        PortraitTile(id, tileR, frameH, portraitTex, portraitUv, flipV,
            name, selected, solidDock, isHurt, isCombat, isDowned,
            portraitEdgeMode, tooltip, isIdle, isUnderAttack, hitFlash,
            isUnconscious, needsHealing, isEaten, isPrison: false, isSlave: false);

    /// <summary>
    /// Draws a squad portrait tile with its optional <c>FrontOverlay</c> (being eaten, imprisoned or enslaved, in the original's priority order).
    /// </summary>
    public (bool Clicked, bool DoubleClicked, bool RightClicked) PortraitTile(
        ulong id, UiRect tileR, float frameH, SampledTexture? portraitTex, Vector4 portraitUv, bool flipV,
        string name, bool selected, bool solidDock, bool isHurt, bool isCombat, bool isDowned,
        string portraitEdgeMode, string? tooltip, bool isIdle, bool isUnderAttack, float hitFlash,
        bool isUnconscious, bool needsHealing, bool isEaten, bool isPrison, bool isSlave)
    {
        var (hovered, _, clicked, dbl, right) = Input.Interact(id, tileR, tooltip, focusable: true);
        float hoverT = Motion.Approach(id, hovered ? 1f : 0f, KitMotion.HoverTau);
        float lift = hoverT * (solidDock ? -1f : -3f) * Scale;

        var frameR = new UiRect(tileR.X, tileR.Y + lift, tileR.Width, frameH);
        float rad = Tokens.RadiusPortrait * Scale;
        bool isOverflow = portraitEdgeMode.Equals("overflow", StringComparison.OrdinalIgnoreCase);
        bool isClip = portraitEdgeMode.Equals("clip", StringComparison.OrdinalIgnoreCase);
        bool alert = isHurt || isCombat || isUnderAttack;
        float alertPulse = Motion.Pulse(isHurt ? 2.8f : 2.2f);
        float clampedFlash = Math.Clamp(hitFlash, 0f, 1f);

        Vector4? rimCol = !solidDock
            ? null
            : clampedFlash > 0.1f
                ? UiTokens.Rgba(255, 76, 62, 0.78f + 0.22f * clampedFlash)
                : isHurt
                    ? UiTokens.Rgba(235, 62, 48, 0.72f + 0.28f * alertPulse)
                    : isCombat || isUnderAttack
                        ? UiTokens.Rgba(239, 90, 66, 0.72f + 0.28f * alertPulse)
                        : selected
                            ? UiTokens.Hex(0xe8d5a8, 0.96f)
                            : isIdle
                                ? UiTokens.Hex(0xe8a838, 0.92f)
                                : hovered
                                    ? Tokens.PaperLight with { W = 0.45f }
                                    : Tokens.Main with { W = 0.20f };
        float rimWidth = selected || isHurt || clampedFlash > 0.1f ? 2.2f * Scale : isIdle && !alert ? 1.8f * Scale : 1f;

        var atlas = Renderer.Atlas;
        if (solidDock)
        {
            var bgRegion = isHurt && atlas.PortraitBgHurt.Valid ? atlas.PortraitBgHurt : atlas.PortraitBgNormal;
            if (atlas.HasAtlas && bgRegion.Valid)
                Renderer.Sprite(bgRegion, frameR, Vector4.One, rad, isOverflow ? rimCol : null, isOverflow ? rimWidth : 0f);
            else
                Renderer.RadialGradient(frameR, UiTokens.Rgba(68, 58, 48, 0.94f), UiTokens.Rgba(38, 32, 26, 0.96f), rad);

            if (alert || clampedFlash > 0.01f)
            {
                float alpha = MathF.Max(clampedFlash * 0.65f, isHurt ? 0.34f + 0.26f * alertPulse : 0.22f + 0.20f * alertPulse);
                Renderer.RadialGradient(frameR, UiTokens.Rgba(225, 38, 32, alpha), UiTokens.Rgba(225, 38, 32, 0f), rad);
            }
            else if (isIdle)
            {
                Renderer.RadialGradient(frameR, UiTokens.Rgba(245, 178, 48, 0.36f), UiTokens.Rgba(245, 178, 48, 0f), rad);
            }
        }
        else if (alert || clampedFlash > 0.01f)
        {
            // Expand the crimson halo slightly beyond frameR so it clearly outlines the portrait silhouette over bright terrain
            float padX = frameR.Width * 0.18f;
            float padY = frameR.Height * 0.16f;
            var glowR = new UiRect(frameR.X - padX, frameR.Y - padY, frameR.Width + padX * 2f, frameR.Height + padY * 2f);
            float baseAlpha = isHurt ? 0.50f + 0.24f * alertPulse : 0.38f + 0.24f * alertPulse;
            float alpha = MathF.Min(0.80f, MathF.Max(baseAlpha, 0.44f + 0.34f * clampedFlash));
            var glowCol = isHurt || clampedFlash > 0.15f
                ? UiTokens.Rgba(228, 36, 30, alpha)
                : UiTokens.Rgba(239, 68, 46, alpha);
            Renderer.RadialGradient(glowR, glowCol, glowCol with { W = 0f });
        }
        else if (isIdle)
        {
            // Expand the amber halo beyond frameR (as the alert halo does) so idle portraits stand out cleanly in frameless mode
            float padX = frameR.Width * 0.18f;
            float padY = frameR.Height * 0.16f;
            var glowR = new UiRect(frameR.X - padX, frameR.Y - padY, frameR.Width + padX * 2f, frameR.Height + padY * 2f);
            var glowCol = UiTokens.Rgba(245, 178, 48, selected ? 0.58f : 0.72f);
            Renderer.RadialGradient(glowR, glowCol, glowCol with { W = 0f });
        }
        else if (selected)
        {
            Renderer.RadialGradient(frameR, UiTokens.Rgba(232, 213, 168, 0.30f), UiTokens.Rgba(232, 213, 168, 0f));
        }

        if (portraitTex is { } tex)
        {
            var drawR = frameR;
            var uv = portraitUv;
            if (isOverflow)
            {
                // Camera is pulled back 1.28x in overflow mode; expand the quad 1.28x so face scale matches while hats/shoulders overflow freely
                float extraW = frameR.Width * 0.28f;
                float extraH = frameR.Height * 0.28f;
                drawR = new UiRect(frameR.X - extraW * 0.5f, frameR.Y - extraH * 0.5f, frameR.Width + extraW, frameR.Height + extraH);
                if (solidDock)
                {
                    float trimPx = extraH * 0.5f;
                    float trimFrac = trimPx / drawR.Height;
                    drawR = drawR with { Height = drawR.Height - trimPx };
                    if (flipV) uv = uv with { Y = uv.Y + (uv.W - uv.Y) * trimFrac };
                    else uv = uv with { W = uv.W - (uv.W - uv.Y) * trimFrac };
                }
            }
            else if (selected && !solidDock)
            {
                float boostW = frameR.Width * 0.04f;
                float boostH = frameR.Height * 0.04f;
                drawR = new UiRect(frameR.X - boostW * 0.5f, frameR.Y - boostH * 0.5f, frameR.Width + boostW, frameR.Height + boostH);
            }

            float bottomFade = isClip ? 0f : isOverflow ? (solidDock ? 0f : 0.28f) : (solidDock ? 0.10f : 0.28f);
            float sideFade = isClip || isOverflow ? 0f : (solidDock ? 0.09f : 0.16f);
            float topFade = isClip || isOverflow ? 0f : (solidDock ? 0.05f : 0.08f);

            var baseTint = isDowned ? new Vector4(0.42f, 0.40f, 0.40f, 0.55f) : Vector4.One;
            var tint = clampedFlash > 0.01f
                ? Vector4.Lerp(baseTint, new Vector4(1.0f, 0.45f, 0.40f, baseTint.W), clampedFlash * 0.72f)
                : baseTint;
            Renderer.Texture(tex, drawR, uv, tint, solidDock && !isOverflow ? rad : 0f, flipV,
                solidDock && !isOverflow ? rimCol : null,
                solidDock && !isOverflow ? rimWidth : 0f,
                bottomFade: bottomFade, sideFade: sideFade, topFade: topFade);
        }
        else if (solidDock)
        {
            Renderer.Rect(frameR, UiTokens.Rgba(44, 38, 32, 0.90f), rad, rimCol, rimWidth);
        }

        DrawPortraitFrontOverlay(frameR, isEaten, isPrison, isSlave);

        // Compact floating status icons in the top-right corner of the portrait (zzz, red cross)
        DrawPortraitStatusIcons(frameR, isUnconscious, needsHealing);

        // Clear selection or frameless idle indicator bar beneath portrait
        if (selected || (isIdle && !solidDock && !alert && clampedFlash <= 0.01f))
        {
            float barW = solidDock ? frameR.Width - 6f * Scale : frameR.Width * 0.68f;
            float barH = 2.5f * Scale;
            float barX = frameR.X + (frameR.Width - barW) * 0.5f;
            float barY = frameR.Y + frameR.Height - (solidDock ? barH : 1f * Scale);
            var barCol = selected ? UiTokens.Hex(0xe8d5a8, 0.94f) : UiTokens.Hex(0xf2b035, 0.95f);
            Renderer.Rect(new UiRect(barX, barY, barW, barH), barCol, 1.25f * Scale);
        }

        // Caption below portrait; pulses with warm red when under attack or freshly hit
        float capY = frameR.Y + frameR.Height + 3f * Scale;
        float fontPx = tileR.Width >= 90f * Scale ? 13f * Scale : 12f * Scale;
        string fitted = Renderer.FitText(name, MathF.Max(12f, tileR.Width), fontPx);
        float textW = Renderer.MeasureText(fitted, fontPx);
        float startX = tileR.X + (tileR.Width - textW) * 0.5f;

        var baseNameCol = selected ? UiTokens.Hex(0xfff5e0) : isIdle && !solidDock ? UiTokens.Hex(0xffc95c) : UiTokens.Hex(0xf2cf85);
        Vector4 nameCol;
        if (alert || clampedFlash > 0.01f)
        {
            float redMix = MathF.Max(clampedFlash, 0.30f + 0.58f * alertPulse);
            nameCol = Vector4.Lerp(baseNameCol, UiTokens.Hex(0xff5242), redMix);
        }
        else
        {
            nameCol = baseNameCol;
        }

        Renderer.DrawText(fitted, startX, capY, fontPx, nameCol);
        FocusRingIfFocused(id, frameR, rad);
        return (clicked, dbl, right);
    }

    /// <summary>
    /// Draws the original's <c>FrontOverlay</c> (<c>Eaten</c>, else <c>Prison</c>, else <c>Slave</c>) over the portrait, unfaded, as the squad bar's
    /// front image (docs/game/ui-screens.md "Portrait cells").
    /// </summary>
    void DrawPortraitFrontOverlay(UiRect frameR, bool isEaten, bool isPrison, bool isSlave)
    {
        var atlas = Renderer.Atlas;
        if (!atlas.HasAtlas) return;

        var region = PortraitFrontOverlay(atlas.PortraitEaten, atlas.PortraitPrison, atlas.PortraitSlave, isEaten, isPrison, isSlave);
        if (!region.Valid) return;

        Renderer.Sprite(region, frameR, Vector4.One);
    }

    /// <summary>
    /// Picks the <c>Kenshi_PortraitImage</c> <c>FrontOverlay</c> region in the original's priority order (<c>Eaten</c>, else <c>Prison</c>, else
    /// <c>Slave</c>).
    /// </summary>
    internal static MeitouAtlas.AtlasRegion PortraitFrontOverlay(MeitouAtlas.AtlasRegion eaten, MeitouAtlas.AtlasRegion prison,
        MeitouAtlas.AtlasRegion slave, bool isEaten, bool isPrison, bool isSlave) =>
        isEaten ? eaten : isPrison ? prison : isSlave ? slave : default;

    /// <summary>
    /// Draws a single compact floating status icon in the top-right corner of a portrait without a background box: a small white healing cross
    /// when healing is required (overriding sleep), otherwise gently bobbing <c>zZz</c> when unconscious, comatose, or resting.
    /// </summary>
    void DrawPortraitStatusIcons(UiRect frameR, bool isUnconscious, bool needsHealing)
    {
        if (!needsHealing && !isUnconscious) return;

        float inset = 2f * Scale;
        if (needsHealing)
        {
            float crossSize = (frameR.Width < 70f * Scale ? 14f : 17f) * Scale;
            float cx = frameR.X + frameR.Width - crossSize - inset;
            DrawCrossIcon(new UiRect(cx, frameR.Y + inset, crossSize, crossSize));
            return;
        }

        float sleepSize = (frameR.Width < 70f * Scale ? 19f : 22f) * Scale;
        float sx = frameR.X + frameR.Width - sleepSize - inset - 2f * Scale;
        DrawSleepIcon(new UiRect(sx, frameR.Y + inset, sleepSize + 2f * Scale, sleepSize));
    }

    /// <summary>
    /// Draws gently bobbing stepped <c>zZz</c> letters with a subtle dark drop shadow for unconscious, comatose, or resting characters.
    /// </summary>
    void DrawSleepIcon(UiRect r)
    {
        float bob = (Motion.Pulse(0.85f) - 0.5f) * 1.4f * Scale;
        var shadow = UiTokens.Rgba(10, 10, 14, 0.85f);
        var col = UiTokens.Hex(0xe6eefc);
        float sh = MathF.Max(0.8f, 1.0f * Scale);
        float s1 = r.Height * 0.46f;
        float s2 = r.Height * 0.56f;
        float s3 = r.Height * 0.68f;

        float x1 = r.X + r.Width * 0.04f;
        float y1 = r.Y + r.Height * 0.42f + bob * 0.5f;
        float x2 = r.X + r.Width * 0.32f;
        float y2 = r.Y + r.Height * 0.22f - bob * 0.3f;
        float x3 = r.X + r.Width * 0.56f;
        float y3 = r.Y + r.Height * 0.02f + bob;

        Renderer.DrawText("z", x1 + sh, y1 + sh, s1, shadow);
        Renderer.DrawText("z", x1, y1, s1, col with { W = 0.80f });
        Renderer.DrawText("z", x2 + sh, y2 + sh, s2, shadow);
        Renderer.DrawText("z", x2, y2, s2, col with { W = 0.92f });
        Renderer.DrawText("Z", x3 + sh, y3 + sh, s3, shadow);
        Renderer.DrawText("Z", x3, y3, s3, col);
    }

    /// <summary>
    /// Draws a small floating pixel-snapped white medical cross with a 1px dark shadow for injured or bleeding characters that need healing.
    /// </summary>
    void DrawCrossIcon(UiRect r)
    {
        // Same integer unit for arm thickness and each arm's length (3*u x u) at integer pixels so all 4 arms are strictly equal.
        int u = Math.Max(2, (int)MathF.Round(r.Width * 0.27f));
        int len = u * 3;
        float ox = MathF.Round(r.X + (r.Width - len) * 0.5f);
        float oy = MathF.Round(r.Y + (r.Height - len) * 0.5f);
        int sh = Math.Max(1, (int)MathF.Round(Scale));

        DrawCrossShape(ox + sh, oy + sh, u, len, UiTokens.Rgba(10, 8, 7, 0.85f));
        DrawCrossShape(ox, oy, u, len, UiTokens.Hex(0xf8f4ec));
    }

    /// <summary>
    /// Draws a pixel-exact symmetric cross of size <paramref name="len"/>x<paramref name="len"/> with arm thickness <paramref name="u"/>.
    /// </summary>
    void DrawCrossShape(float ox, float oy, int u, int len, Vector4 colour)
    {
        Renderer.Rect(new UiRect(ox, oy + u, len, u), colour);
        Renderer.Rect(new UiRect(ox + u, oy, u, len), colour);
    }

    /// <summary>
    /// Draws an inline-editable text label (click to edit, Enter commits, Esc cancels).
    /// Returns the committed text if newly edited, else null.
    /// </summary>
    public string? EditableLabel(ulong id, UiRect r, string currentText, bool canEdit, float fontSize = 14f, Vector4? colour = null)
    {
        bool editing = Input.EditingId == id;
        if (editing)
        {
            Input.SetEditRect(r);
            Well(r, 3f);
            string shown = Input.EditBuffer;
            float px = fontSize * Scale;
            float lh = Renderer.LineHeight(px);
            float tx = r.X + 4f * Scale;
            float ty = r.Y + (r.Height - lh) * 0.5f;

            var (_, _, _, dbl, _) = Input.Interact(id, r, null, focusable: true, silent: true);
            if (dbl)
                Input.SelectEditWord(Renderer.HitCharIndex(shown, px, Input.Pointer.X - tx));
            else if (Input.LeftJustPressed && Input.PointerIn(r))
                Input.PlaceEditCaret(Renderer.HitCharIndex(shown, px, Input.Pointer.X - tx), Input.ShiftHeld, startDrag: true);
            else if (Input.EditDragging && Input.LeftDown)
                Input.PlaceEditCaret(Renderer.HitCharIndex(shown, px, Input.Pointer.X - tx), extend: true);

            if (Input.EditSelectionLength > 0)
            {
                float s0 = Renderer.MeasureText(shown[..Input.EditSelectionStart], px);
                float s1 = Renderer.MeasureText(shown[..(Input.EditSelectionStart + Input.EditSelectionLength)], px);
                Renderer.Rect(new UiRect(tx + s0, ty, MathF.Max(1f, s1 - s0), lh), Tokens.Brass with { W = 0.55f }, 2f * Scale);
            }

            Renderer.DrawText(shown, tx, ty, px, Tokens.PaperLight);
            if (((int)(Motion.Time * 2f) & 1) == 0)
            {
                float caretX = tx + Renderer.MeasureText(shown[..Input.EditCaret], px);
                Renderer.Rect(new UiRect(caretX, ty, 1.5f * Scale, lh), Tokens.PaperLight);
            }

            return null;
        }

        if (Input.CommittedEditId == id) return Input.CommittedEditText;

        var (hovered, _, clicked, _, _) = canEdit
            ? Input.Interact(id, r, null, focusable: true)
            : (false, false, false, false, false);

        if (hovered && canEdit) Renderer.Rect(r, Tokens.Main with { W = 0.10f }, 3f * Scale);
        float fPx = fontSize * Scale;
        float textY = r.Y + (r.Height - Renderer.LineHeight(fPx)) * 0.5f;
        string fitted = Renderer.FitText(currentText, r.Width - 2f * Scale, fPx);
        Renderer.DrawText(fitted, r.X, textY, fPx, colour ?? Tokens.PaperLight);

        if (clicked && canEdit) Input.BeginEdit(id, currentText, r);
        return null;
    }

    #endregion

    #region Text Helpers

    /// <summary>
    /// Draws text centered horizontally and vertically inside <paramref name="r"/>.
    /// </summary>
    public void DrawCenteredText(string text, UiRect r, float pixelSize, Vector4 colour, float letterSpacing = 0f, bool uppercase = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        float w = Renderer.MeasureText(text, pixelSize, letterSpacing, uppercase);
        float h = Renderer.LineHeight(pixelSize);
        Renderer.DrawText(text, r.X + (r.Width - w) * 0.5f, r.Y + (r.Height - h) * 0.5f, pixelSize, colour, letterSpacing, uppercase);
    }

    /// <summary>
    /// Draws text right-aligned and vertically centered inside <paramref name="r"/>.
    /// </summary>
    public void DrawRightText(string text, UiRect r, float pixelSize, Vector4 colour, float letterSpacing = 0f, bool uppercase = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        float w = Renderer.MeasureText(text, pixelSize, letterSpacing, uppercase);
        float h = Renderer.LineHeight(pixelSize);
        Renderer.DrawText(text, r.X + r.Width - w, r.Y + (r.Height - h) * 0.5f, pixelSize, colour, letterSpacing, uppercase);
    }

    /// <summary>
    /// Draws one medical bar fill layer cropped to <paramref name="frac"/> of <paramref name="innerR"/>'s width.
    /// </summary>
    void DrawBarLayer(UiRect innerR, float frac, MeitouAtlas.AtlasRegion region, Vector4 fallback)
    {
        float f = Math.Clamp(frac, 0f, 1f);
        var fillR = FillRect(innerR, f);
        if (Renderer.Atlas.HasAtlas && region.Valid)
        {
            var b = region.BoundsUv;
            Renderer.Texture(Renderer.Atlas.Atlas, fillR, new Vector4(b.X, b.Y, b.X + (b.Z - b.X) * f, b.W), Vector4.One);
        }
        else
        {
            Renderer.Rect(fillR, fallback);
        }
    }

    #endregion
}
