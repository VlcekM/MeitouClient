using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Result of one frame of <see cref="KitColorPicker.Draw"/>: the resolved 24-bit RGB colour (<c>0xRRGGBB</c>), whether it changed this frame,
/// and whether the user is actively dragging the SV plane or hue bar.
/// </summary>
internal readonly record struct ColorPickerResult(int Rgb, bool Changed, bool Active);

/// <summary>
/// Reusable Meitou UI HSV colour picker element: GPU-rendered 2D Saturation-Value plane, horizontal Hue spectrum bar, current colour swatch with
/// inline <c>#RRGGBB</c> hex editor, and a row of quick Kenshi dye swatches. Preserves exact floating-point HSV while dragging so touching black or
/// white never snaps hue back to red.
/// </summary>
internal static class KitColorPicker
{
    #region State & Presets

    /// <summary>
    /// Curated dye swatches that fit Kenshi's palette while covering the spectrum.
    /// </summary>
    static readonly int[] Presets =
    [
        0x9E2B25, // Crimson
        0xB5542A, // Burnt Rust
        0xC8963E, // Ochre Gold
        0x6E7F3B, // Olive Drab
        0x36664B, // Swamp Green
        0x2E6D73, // Verdigris Teal
        0x3B5E82, // Slate Blue
        0x523B6E, // Dusty Indigo
        0x33302E, // Charcoal
        0xD4C5A9, // Bone Sand
    ];

    /// <summary>
    /// Cached HSV state per widget id so hue and saturation survive dragging through black or white.
    /// </summary>
    static readonly Dictionary<ulong, HsvState> States = new(8);

    /// <summary>
    /// Stored HSV coordinates and the last synced 24-bit RGB value for one picker widget.
    /// </summary>
    struct HsvState
    {
        /// <summary>
        /// Hue in <c>[0, 1)</c>.
        /// </summary>
        public float H;

        /// <summary>
        /// Saturation in <c>[0, 1]</c>.
        /// </summary>
        public float S;

        /// <summary>
        /// Value / brightness in <c>[0, 1]</c>.
        /// </summary>
        public float V;

        /// <summary>
        /// Last 24-bit RGB value synced with <see cref="H"/>, <see cref="S"/> and <see cref="V"/>.
        /// </summary>
        public int LastRgb;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws a user-friendly HSV colour picker inside <paramref name="r"/> for 24-bit RGB colour <paramref name="rgb"/> (<c>0xRRGGBB</c>).
    /// </summary>
    public static ColorPickerResult Draw(KitCanvas canvas, ulong id, UiRect r, int rgb, bool showPresets = true)
    {
        float s = canvas.Scale;
        int current = rgb & 0xFFFFFF;
        var state = SyncState(id, current);

        float gap = 6f * s;
        float hueH = 14f * s;
        float hexH = 24f * s;
        float presetH = showPresets ? 16f * s : 0f;
        float bottomH = hueH + gap + hexH + (showPresets ? gap + presetH : 0f);
        float svH = MathF.Max(48f * s, r.Height - bottomH - gap);

        var svR = new UiRect(r.X, r.Y, r.Width, svH);
        var hueR = new UiRect(r.X, svR.Y + svR.Height + gap, r.Width, hueH);
        var hexRowR = new UiRect(r.X, hueR.Y + hueR.Height + gap, r.Width, hexH);

        bool changed = false;
        bool svActive = DrawSvPlane(canvas, id ^ 0x11u, svR, ref state, ref changed, s);
        bool hueActive = DrawHueBar(canvas, id ^ 0x22u, hueR, ref state, ref changed, s);

        if (changed) current = HsvToRgb(state.H, state.S, state.V);

        if (DrawHexRow(canvas, id ^ 0x33u, hexRowR, ref current, s))
        {
            state = StateFromRgb(current);
            changed = true;
        }

        if (showPresets)
        {
            var presetR = new UiRect(r.X, hexRowR.Y + hexRowR.Height + gap, r.Width, presetH);
            if (DrawPresets(canvas, id ^ 0x44u, presetR, ref current, s))
            {
                state = StateFromRgb(current);
                changed = true;
            }
        }

        state.LastRgb = current;
        States[id] = state;
        return new ColorPickerResult(current, changed, svActive || hueActive);
    }

    /// <summary>
    /// Draws the 2D Saturation-Value plane and handles click-and-drag updates.
    /// </summary>
    static bool DrawSvPlane(KitCanvas canvas, ulong id, UiRect r, ref HsvState state, ref bool changed, float s)
    {
        var (_, pressed, _, _, _) = canvas.Input.Interact(id, r, Loc.Tr("Drag to adjust saturation and brightness"), focusable: false, silent: true);
        if (pressed && r.Width > 0f && r.Height > 0f)
        {
            float ns = Math.Clamp((canvas.Input.Pointer.X - r.X) / r.Width, 0f, 1f);
            float nv = 1f - Math.Clamp((canvas.Input.Pointer.Y - r.Y) / r.Height, 0f, 1f);
            if (MathF.Abs(ns - state.S) > 0.0005f || MathF.Abs(nv - state.V) > 0.0005f)
            {
                state.S = ns;
                state.V = nv;
                changed = true;
            }
        }

        canvas.Renderer.HsvPlane(r, state.H, 3f * s, canvas.Tokens.MetalEdge, 1f);

        float cx = r.X + state.S * r.Width;
        float cy = r.Y + (1f - state.V) * r.Height;
        float ring = 6f * s;
        var outerR = new UiRect(cx - ring, cy - ring, ring * 2f, ring * 2f);
        var innerR = new UiRect(cx - ring + 1.5f * s, cy - ring + 1.5f * s, (ring - 1.5f * s) * 2f, (ring - 1.5f * s) * 2f);
        var fill = RgbToVector4(HsvToRgb(state.H, state.S, state.V));

        canvas.Renderer.Rect(outerR, Vector4.Zero, ring, UiTokens.Rgba(10, 8, 7, 0.92f), 2f * s);
        canvas.Renderer.Rect(innerR, fill, ring - 1.5f * s, UiTokens.Rgba(248, 244, 236, 0.95f), 1.5f * s);
        return pressed;
    }

    /// <summary>
    /// Draws the horizontal Hue spectrum bar and handles click-and-drag updates.
    /// </summary>
    static bool DrawHueBar(KitCanvas canvas, ulong id, UiRect r, ref HsvState state, ref bool changed, float s)
    {
        var (_, pressed, _, _, _) = canvas.Input.Interact(id, r, Loc.Tr("Drag to adjust hue"), focusable: false, silent: true);
        if (pressed && r.Width > 0f)
        {
            float nh = Math.Clamp((canvas.Input.Pointer.X - r.X) / r.Width, 0f, 0.9999f);
            if (MathF.Abs(nh - state.H) > 0.0005f)
            {
                state.H = nh;
                changed = true;
            }
        }

        canvas.Renderer.HueBar(r, 3f * s, canvas.Tokens.MetalEdge, 1f);

        float tx = r.X + state.H * r.Width;
        float tw = MathF.Max(6f, MathF.Round(7f * s));
        var thumbR = new UiRect(tx - tw * 0.5f, r.Y - 2f * s, tw, r.Height + 4f * s);
        var hueCol = RgbToVector4(HsvToRgb(state.H, 1f, 1f));
        canvas.Renderer.Rect(thumbR, hueCol, 2f * s, UiTokens.Rgba(248, 244, 236, 0.95f), 1.5f * s);
        return pressed;
    }

    /// <summary>
    /// Draws the live colour swatch and inline <c>#RRGGBB</c> hex input field.
    /// </summary>
    static bool DrawHexRow(KitCanvas canvas, ulong id, UiRect r, ref int rgb, float s)
    {
        float swatchW = 30f * s;
        float gap = 6f * s;
        var swatchR = new UiRect(r.X, r.Y, swatchW, r.Height);
        canvas.Renderer.Rect(swatchR, RgbToVector4(rgb), 3f * s, canvas.Tokens.PlateRim, 1f);

        var boxR = new UiRect(swatchR.X + swatchW + gap, r.Y, MathF.Max(20f, r.Width - swatchW - gap), r.Height);
        canvas.Renderer.Rect(boxR, UiTokens.Rgba(14, 11, 10, 0.88f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        var editR = new UiRect(boxR.X + 6f * s, boxR.Y + 1f * s, MathF.Max(10f, boxR.Width - 12f * s), MathF.Max(10f, boxR.Height - 2f * s));
        string hexText = $"#{rgb:X6}";
        if (canvas.EditableLabel(id, editR, hexText, canEdit: true, fontSize: 12f, colour: canvas.Tokens.Main) is { } typed
            && TryParseHex(typed, out int parsed) && parsed != rgb)
        {
            rgb = parsed;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Draws the row of quick preset dye swatches.
    /// </summary>
    static bool DrawPresets(KitCanvas canvas, ulong id, UiRect r, ref int rgb, float s)
    {
        float gap = 4f * s;
        int count = Presets.Length;
        float cellW = (r.Width - gap * (count - 1)) / count;
        if (cellW < 4f) return false;

        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            int swatch = Presets[i];
            var cellR = new UiRect(r.X + i * (cellW + gap), r.Y, cellW, r.Height);
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(id + (ulong)(i + 1), cellR, $"#{swatch:X6}");
            bool selected = swatch == rgb;
            var rim = selected ? canvas.Tokens.PaperLight : hovered ? canvas.Tokens.PaperLight with { W = 0.70f } : canvas.Tokens.MetalEdge;
            float borderW = selected ? 1.5f * s : 1f;
            canvas.Renderer.Rect(cellR, RgbToVector4(swatch), 2.5f * s, rim, borderW);

            if (clicked && swatch != rgb)
            {
                rgb = swatch;
                changed = true;
            }
        }

        return changed;
    }

    #endregion

    #region Colour Math

    /// <summary>
    /// Converts a 24-bit <c>0xRRGGBB</c> colour to an opaque RGBA <see cref="Vector4"/>.
    /// </summary>
    public static Vector4 RgbToVector4(int rgb) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

    /// <summary>
    /// Converts HSV (<c>h</c> in <c>[0, 1)</c>, <c>s</c> and <c>v</c> in <c>[0, 1]</c>) to packed 24-bit <c>0xRRGGBB</c>.
    /// </summary>
    public static int HsvToRgb(float h, float s, float v)
    {
        h = (h - MathF.Floor(h)) * 6f;
        s = Math.Clamp(s, 0f, 1f);
        v = Math.Clamp(v, 0f, 1f);

        int sector = (int)MathF.Floor(h);
        float f = h - sector;
        float p = v * (1f - s);
        float q = v * (1f - s * f);
        float t = v * (1f - s * (1f - f));

        var (r, g, b) = (sector % 6) switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };

        int ri = Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
        int gi = Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
        int bi = Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
        return (ri << 16) | (gi << 8) | bi;
    }

    /// <summary>
    /// Parses a 6-digit hex colour string (with optional leading <c>#</c> and surrounding whitespace).
    /// </summary>
    public static bool TryParseHex(string text, out int rgb)
    {
        rgb = 0;
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.Length > 0 && span[0] == '#') span = span[1..];
        if (span.Length != 6) return false;

        return int.TryParse(span, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
    }

    /// <summary>
    /// Returns the stored HSV state for <paramref name="id"/>, resyncing from <paramref name="rgb"/> if the external value changed.
    /// </summary>
    static HsvState SyncState(ulong id, int rgb)
    {
        if (States.TryGetValue(id, out var existing) && existing.LastRgb == rgb) return existing;
        return StateFromRgb(rgb);
    }

    /// <summary>
    /// Converts 24-bit <c>0xRRGGBB</c> into an <see cref="HsvState"/>.
    /// </summary>
    static HsvState StateFromRgb(int rgb)
    {
        float r = ((rgb >> 16) & 0xFF) / 255f;
        float g = ((rgb >> 8) & 0xFF) / 255f;
        float b = (rgb & 0xFF) / 255f;

        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;

        float h = 0f;
        if (delta > 0.00001f)
        {
            if (max == r) h = ((g - b) / delta) % 6f;
            else if (max == g) h = (b - r) / delta + 2f;
            else h = (r - g) / delta + 4f;
            h /= 6f;
            if (h < 0f) h += 1f;
        }

        float s = max > 0.00001f ? delta / max : 0f;
        return new HsvState { H = h, S = s, V = max, LastRgb = rgb };
    }

    #endregion
}
