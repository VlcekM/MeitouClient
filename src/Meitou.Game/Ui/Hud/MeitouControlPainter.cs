using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Renders arranged <see cref="UiControl"/> lists directly onto <see cref="MeitouUiRenderer"/> (<see cref="KitCanvas"/>), replacing
/// <see cref="UiPainter.Draw"/> in <see cref="UiMode.Meitou"/> for world-space overlays, tooltips, cursor readouts, drag ghosts, low-VRAM
/// warnings, title/credits, standalone overlays (Settings, Photo Mode, Loading Screen), and legacy mod UI.
/// </summary>
internal sealed class MeitouControlPainter
{
    #region Types & Constants

    /// <summary>
    /// Cached geometry of one edit box drawn this frame, for click-to-caret placement (<see cref="EditCaretAt"/>).
    /// </summary>
    readonly record struct EditBoxRecord(UiRect Box, float TextX, float TextY, float PixelSize, string Text, bool Focused);

    /// <summary>
    /// Cache key for wrapped caption layout: text, quantized wrap width, quantized pixel size, and font atlas generation.
    /// </summary>
    readonly record struct TextLayoutKey(string Caption, int WrapPx, int FontPx, int FontGeneration);

    /// <summary>
    /// Cached wrapped lines, pre-measured line widths, and line height for one caption.
    /// </summary>
    sealed class CachedTextLayout(string[] lines, float[] widths, float lineHeight, int usedFrame)
    {
        /// <summary>
        /// Wrapped visual lines (preserving inline <c>#RRGGBB</c> colour tags).
        /// </summary>
        public string[] Lines { get; } = lines;

        /// <summary>
        /// Pre-measured pixel widths of each line (with tags stripped).
        /// </summary>
        public float[] Widths { get; } = widths;

        /// <summary>
        /// Line height in pixels for this layout.
        /// </summary>
        public float LineHeight { get; } = lineHeight;

        /// <summary>
        /// Frame counter when this entry was last accessed.
        /// </summary>
        public int UsedFrame { get; set; } = usedFrame;
    }

    /// <summary>
    /// Maximum frames an unused text layout stays cached, and maximum cached entries before eviction.
    /// </summary>
    const int TextCacheLife = 120, MaxTextCacheEntries = 1024;

    /// <summary>
    /// Selection highlight colour for focused <c>EditBox</c> controls.
    /// </summary>
    static readonly Vector4 SelectionColour = new(0.25f, 0.40f, 0.45f, 0.80f);

    /// <summary>
    /// Standard MyGUI font names that use Kenshi's rubber-stamp display font (<see cref="MeitouUiRenderer.DrawBannerText"/>).
    /// </summary>
    static bool IsBannerFont(string fontName) =>
        fontName is "Meitou_TitleFont" or "Kenshi_TitleFont" or "Kenshi_BigText" or "Kenshi_PausedFont";

    #endregion

    #region Fields

    /// <summary>
    /// Edit boxes painted in the most recent pass (cleared per top-level frame when <c>resetEditBoxes</c> is true).
    /// </summary>
    readonly List<EditBoxRecord> _editBoxes = [];

    /// <summary>
    /// Reference to the renderer used to record <see cref="_editBoxes"/> so <see cref="EditCaretAt"/> can hit-test characters.
    /// </summary>
    MeitouUiRenderer? _lastRenderer;

    /// <summary>
    /// Cached MyGUI TrueType font specs keyed by font resource name.
    /// </summary>
    readonly Dictionary<string, MyGuiTrueTypeFont?> _fontSpecs = new(StringComparer.Ordinal);

    /// <summary>
    /// Cached wrapped-text layouts across frames so static captions avoid re-wrapping and re-measuring text each frame.
    /// </summary>
    readonly Dictionary<TextLayoutKey, CachedTextLayout> _textCache = [];

    /// <summary>
    /// Monotonic frame counter used to expire stale <see cref="_textCache"/> entries.
    /// </summary>
    int _frame;

    #endregion

    #region Entry Points

    /// <summary>
    /// Clears recorded edit box hit geometry at the start of a new frame and periodically evicts stale text layouts.
    /// </summary>
    public void BeginFrame()
    {
        _editBoxes.Clear();
        StepTextCache();
    }

    /// <summary>
    /// Paints <paramref name="controls"/> onto <paramref name="canvas"/> using <paramref name="textures"/> for texture/image resolution.
    /// </summary>
    public void Draw(KitCanvas canvas, MyGuiResources resources, UiTextureStore? textures, IReadOnlyList<UiControl> controls,
        int width, int height, Vector2 mouse, string? activeAction, float interfaceScale, float minimumTextPixels,
        bool resetEditBoxes = false)
    {
        if (resetEditBoxes)
        {
            _editBoxes.Clear();
            StepTextCache();
        }

        _lastRenderer = canvas.Renderer;
        if (controls.Count == 0) return;

        float uiScale = MathF.Max(0.5f, height / 1080f * interfaceScale);
        var full = new UiRect(0f, 0f, width, height);

        for (int i = 0; i < controls.Count; i++)
        {
            PaintControl(canvas, resources, textures, controls[i], full, height, mouse, activeAction, uiScale, minimumTextPixels);
        }
    }

    /// <summary>
    /// Returns the character index under screen point <paramref name="p"/> for an edit box painted by this painter, or null if none matches.
    /// </summary>
    public int? EditCaretAt(Vector2 p, UiRect? within = null, bool preferFocused = false)
    {
        if (_lastRenderer is not { } renderer || _editBoxes.Count == 0) return null;

        if (preferFocused)
        {
            for (int i = _editBoxes.Count - 1; i >= 0; i--)
            {
                if (_editBoxes[i].Focused) return CaretIndexIn(renderer, _editBoxes[i], p);
            }
        }

        for (int i = _editBoxes.Count - 1; i >= 0; i--)
        {
            if (_editBoxes[i].Box.Contains(p.X, p.Y)) return CaretIndexIn(renderer, _editBoxes[i], p);
        }

        if (within is { } area)
        {
            for (int i = _editBoxes.Count - 1; i >= 0; i--)
            {
                var hit = _editBoxes[i].Box.Intersect(area);
                if (hit.Width > 0f && hit.Height > 0f) return CaretIndexIn(renderer, _editBoxes[i], p);
            }
        }

        return null;
    }

    #endregion

    #region Control Dispatch

    /// <summary>
    /// Paints one <see cref="UiControl"/> (line, memory warning, tooltip plate, background, image, skin, and caption) onto
    /// <paramref name="canvas"/>.
    /// </summary>
    void PaintControl(KitCanvas canvas, MyGuiResources resources, UiTextureStore? textures, UiControl c, UiRect full, int viewportH,
        Vector2 mouse, string? active, float uiScale, float minimumTextPixels)
    {
        var b = c.Bounds;
        if (b.Width <= 0f || b.Height <= 0f) return;

        var clip = (c.Clip ?? full).Intersect(full);
        var vis = b.Intersect(clip);
        if (vis.Width <= 0f || vis.Height <= 0f) return;

        bool pushedClip = c.Clip is not null;
        if (pushedClip) canvas.Renderer.PushClip(clip);

        try
        {
            if (c.Properties.GetValueOrDefault(UiPainter.CaptionOnlyProperty) == "true")
            {
                PaintCaption(canvas, resources, c, b, viewportH, uiScale, minimumTextPixels, mouse, active);
                return;
            }

            if (c.Type == UiPainter.LineType)
            {
                PaintLine(canvas, c);
                return;
            }

            // Low-VRAM warning: upgrade raw Kenshi_GenericTextBoxSkin to a crisp Meitou danger plate.
            if (c.Name == "MemoryWarning")
            {
                canvas.Plate(b, 6f * uiScale);
                canvas.Renderer.Rect(b, UiTokens.Rgba(44, 14, 12, 0.55f), 6f * uiScale, canvas.Tokens.Bad with { W = 0.85f }, 1.5f);
                return;
            }

            // Floating tooltips, build readouts, and pointer-chance boxes: render on a native GPU SDF rust plate.
            if (IsTooltipPlate(c))
            {
                float alpha = ReadAlpha(c.Properties);
                if (alpha < 0.999f) canvas.Renderer.PushOpacity(alpha);
                canvas.Plate(b, 8f * uiScale);
                if (alpha < 0.999f) canvas.Renderer.PopOpacity();
                if (!string.IsNullOrEmpty(c.Caption))
                    PaintCaption(canvas, resources, c, b, viewportH, uiScale, minimumTextPixels, mouse, active);
                return;
            }

            string widgetState = c.Properties.GetValueOrDefault("State") ?? DefaultWidgetState(c, b, mouse, active);
            PaintBackground(canvas, c, b, mouse, active);
            PaintImage(canvas, resources, textures, c, b);
            PaintSkin(canvas, resources, textures, c, b, widgetState, uiScale);

            if (c.Type == "Button" && c.Enabled && c.Action == active && c.ActiveColour is { } accent)
            {
                var bar = new UiRect(b.X + 4f, b.Y + b.Height - 4f, MathF.Max(0f, b.Width - 8f), 2f);
                canvas.Renderer.Rect(bar, accent);
            }

            PaintCaption(canvas, resources, c, b, viewportH, uiScale, minimumTextPixels, mouse, active);
        }
        finally
        {
            if (pushedClip) canvas.Renderer.PopClip();
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a tooltip / readout background panel emitted by <see cref="TooltipRuntime"/>.
    /// </summary>
    static bool IsTooltipPlate(UiControl c) =>
        c.Name.StartsWith("Tooltip", StringComparison.Ordinal)
        && c.Type == "Widget"
        && (c.Skin is "Kenshi_TooltipSkin" or "Kenshi_GenericTextBoxSkin" or "" && c.Background.W <= 0.01f
            || c.Properties.GetValueOrDefault("MeitouPlate") == "true");

    /// <summary>
    /// Resolves a control's default visual state when no explicit <c>State</c> property is set.
    /// </summary>
    static string DefaultWidgetState(UiControl c, UiRect b, Vector2 mouse, string? active)
    {
        if (!c.Enabled) return "disabled";
        if (active == c.Action && active is not null) return "pushed";
        return b.Contains(mouse.X, mouse.Y) && c.Action.Length > 0 ? "highlighted" : "normal";
    }

    #endregion

    #region Geometry, Images & Skins

    /// <summary>
    /// Draws a straight line control (<see cref="UiPainter.LineType"/>).
    /// </summary>
    static void PaintLine(KitCanvas canvas, UiControl c)
    {
        var from = UiRect.Parse(c.Properties.GetValueOrDefault(UiPainter.LineFrom) + " 0 0");
        var to = UiRect.Parse(c.Properties.GetValueOrDefault(UiPainter.LineTo) + " 0 0");
        float.TryParse(c.Properties.GetValueOrDefault(UiPainter.LineWidth), NumberStyles.Float, CultureInfo.InvariantCulture, out float thick);
        var colour = c.Background with { W = c.Background.W * ReadAlpha(c.Properties) };
        if (colour.W <= 0.001f) return;

        canvas.Renderer.Line(new Vector2(from.X, from.Y), new Vector2(to.X, to.Y), MathF.Max(1f, thick), colour);
    }

    /// <summary>
    /// Draws a control's solid background fill (with hover/active/disabled modulation and <c>Alpha</c>).
    /// </summary>
    static void PaintBackground(KitCanvas canvas, UiControl c, UiRect b, Vector2 mouse, string? active)
    {
        if (c.Background.W <= 0f) return;

        Vector4 colour = c.Type == "Button" && c.Action == active
            ? c.ActiveColour ?? new Vector4(0.25f, 0.50f, 0.40f, c.Background.W)
            : c.Type == "Button" && b.Contains(mouse.X, mouse.Y)
                ? c.HoverColour ?? c.Background
                : c.Background;

        if (!c.Enabled) colour = c.DisabledColour ?? colour * new Vector4(0.6f, 0.6f, 0.6f, 1f);
        colour.W *= ReadAlpha(c.Properties);
        if (colour.W <= 0.001f) return;

        canvas.Renderer.Rect(b, colour);
    }

    /// <summary>
    /// Draws an <c>ImageBox</c> control (stretched, nine-sliced via <c>ImageBorder</c>, or rotated via <c>ImageAngle</c>): the part of its texture
    /// <c>ImageRect</c> or <c>ImageUv</c> names, else the whole of it; a stretched one with its corners rounded by <paramref name="radius"/>.
    /// </summary>
    internal static void PaintImage(KitCanvas canvas, MyGuiResources resources, UiTextureStore? textures, UiControl c, UiRect b, float radius = 0f)
    {
        if (c.Type != "ImageBox" || textures is null) return;
        if (MyGuiImages.Resolve(resources, c.Properties) is not { } image) return;
        if (textures.TryGetTextureSampled(image.Texture) is not { Width: > 0, Height: > 0 } loaded) return;

        float texW = loaded.Width;
        float texH = loaded.Height;
        UiRect source = image.Source.Width > 0f && image.Source.Height > 0f
            ? image.Source
            : UvSource(c, texW, texH);

        bool flip = c.Properties.GetValueOrDefault("ImageFlipV") == "true";
        var tint = ParseColour(c.Properties.GetValueOrDefault("Colour"), Vector4.One) * new Vector4(1f, 1f, 1f, ReadAlpha(c.Properties));
        if (tint.W <= 0.001f) return;

        var inv = CultureInfo.InvariantCulture;
        bool rotated = float.TryParse(c.Properties.GetValueOrDefault("ImageAngle"), NumberStyles.Float, inv, out float angle) && angle != 0f;
        float border = 0f;
        bool bordered = !flip && !rotated
            && float.TryParse(c.Properties.GetValueOrDefault("ImageBorder"), NumberStyles.Float, inv, out border) && border > 0f;

        var uv = new Vector4(source.X / texW, source.Y / texH, (source.X + source.Width) / texW, (source.Y + source.Height) / texH);

        if (rotated)
        {
            canvas.Renderer.RotatedTexture(loaded.Sampled, b, uv, angle, tint, flipV: flip);
        }
        else if (bordered)
        {
            DrawBorderedTexture(canvas.Renderer, loaded.Sampled, texW, texH, source, b, border, c.Properties, tint);
        }
        else
        {
            canvas.Renderer.Texture(loaded.Sampled, b, uv, tint, radius, flipV: flip);
        }
    }

    /// <summary>
    /// Draws a 9-sliced texture using <c>ImageBorder</c> and optional <c>ImageBorderScale</c>.
    /// </summary>
    static void DrawBorderedTexture(MeitouUiRenderer renderer, SampledTexture sampled, float texW, float texH, UiRect source, UiRect b,
        float border, IReadOnlyDictionary<string, string> props, Vector4 tint)
    {
        float borderScale = float.TryParse(props.GetValueOrDefault("ImageBorderScale"), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? MathF.Max(0f, parsed)
            : 1f;
        float bx = MathF.Min(border, source.Width * 0.5f);
        float by = MathF.Min(border, source.Height * 0.5f);
        float dx = MathF.Min(bx * borderScale, b.Width * 0.5f);
        float dy = MathF.Min(by * borderScale, b.Height * 0.5f);

        Span<float> xs = [b.X, b.X + dx, b.X + b.Width - dx, b.X + b.Width];
        Span<float> ys = [b.Y, b.Y + dy, b.Y + b.Height - dy, b.Y + b.Height];
        Span<float> us = [source.X, source.X + bx, source.X + source.Width - bx, source.X + source.Width];
        Span<float> vs = [source.Y, source.Y + by, source.Y + source.Height - by, source.Y + source.Height];

        for (int row = 0; row < 3; row++)
        {
            float dstH = ys[row + 1] - ys[row];
            if (dstH <= 0.01f) continue;

            for (int col = 0; col < 3; col++)
            {
                float dstW = xs[col + 1] - xs[col];
                if (dstW <= 0.01f) continue;

                var dst = new UiRect(xs[col], ys[row], dstW, dstH);
                var uv = new Vector4(us[col] / texW, vs[row] / texH, us[col + 1] / texW, vs[row + 1] / texH);
                renderer.Texture(sampled, dst, uv, tint);
            }
        }
    }

    /// <summary>
    /// Draws a MyGUI skin's image parts (for unskinned mod controls, speech bubbles, overhead task bars, and Faithful-skin controls).
    /// </summary>
    static void PaintSkin(KitCanvas canvas, MyGuiResources resources, UiTextureStore? textures, UiControl c, UiRect b, string widgetState, float uiScale)
    {
        if (string.IsNullOrEmpty(c.Skin) || textures is null) return;
        if (!resources.Skins.TryGetValue(c.Skin, out var skin)) return;
        if (textures.TryGetTextureSampled(skin.Texture) is not { Width: > 0, Height: > 0 } atlas) return;

        bool on = c.Properties.GetValueOrDefault("Checked") == "true";
        string state = on && skin.Parts.Any(p => p.States.ContainsKey(widgetState + "_checked"))
            ? widgetState + "_checked"
            : widgetState;
        var tint = ParseColour(c.Properties.GetValueOrDefault("Colour"), Vector4.One) * new Vector4(1f, 1f, 1f, ReadAlpha(c.Properties));
        if (tint.W <= 0.001f) return;

        float texW = atlas.Width;
        float texH = atlas.Height;

        for (int i = 0; i < skin.Parts.Count; i++)
        {
            var part = skin.Parts[i];
            if (part.Type is "SimpleText" or "EditText") continue;

            if (!part.States.TryGetValue(state, out var source)
                && !(on && part.States.TryGetValue("pushed", out source))
                && !part.States.TryGetValue("normal", out source))
            {
                continue;
            }

            if (source.Width <= 0f || source.Height <= 0f) continue;

            var piece = MyGuiScale.Coord(part.Offset, uiScale);
            var dest = part.Type == "MainSkin"
                ? b
                : piece.AlignTo(b, MyGuiScale.Size(skin.Width, uiScale), MyGuiScale.Size(skin.Height, uiScale), part.Align);
            if (dest.Width <= 0f || dest.Height <= 0f) continue;

            if (part.Type == "TileRect")
            {
                DrawTiledPart(canvas.Renderer, atlas.Sampled, texW, texH, part, c, state, source, dest, uiScale, tint);
            }
            else
            {
                var uv = new Vector4(source.X / texW, source.Y / texH, (source.X + source.Width) / texW, (source.Y + source.Height) / texH);
                canvas.Renderer.Texture(atlas.Sampled, dest, uv, tint);
            }
        }
    }

    /// <summary>
    /// Draws a MyGUI <c>TileRect</c> skin part (tiled horizontally and/or vertically).
    /// </summary>
    static void DrawTiledPart(MeitouUiRenderer renderer, SampledTexture sampled, float texW, float texH, MyGuiSkinPart part,
        UiControl c, string state, UiRect source, UiRect dest, float uiScale, Vector4 tint)
    {
        var props = part.StateProperties?.GetValueOrDefault(state) ?? part.StateProperties?.GetValueOrDefault("normal");
        string? tileSize = c.Properties.GetValueOrDefault("TileSize") ?? props?.GetValueOrDefault("TileSize");
        float tileW = source.Width * uiScale;
        float tileH = source.Height * uiScale;
        if (tileSize is not null)
        {
            var parsed = UiRect.Parse(tileSize + " 0 0");
            if (parsed.X > 0f) tileW = parsed.X * uiScale;
            if (parsed.Y > 0f) tileH = parsed.Y * uiScale;
        }

        if (props?.GetValueOrDefault("TileH") != "true") tileW = dest.Width;
        if (props?.GetValueOrDefault("TileV") != "true") tileH = dest.Height;
        tileW = MathF.Max(1f, tileW);
        tileH = MathF.Max(1f, tileH);

        float u0 = source.X / texW;
        float v0 = source.Y / texH;
        float uSpan = source.Width / texW;
        float vSpan = source.Height / texH;

        for (float y = dest.Y; y < dest.Y + dest.Height; y += tileH)
        {
            float h = MathF.Min(tileH, dest.Y + dest.Height - y);
            float v1 = v0 + vSpan * (h / tileH);

            for (float x = dest.X; x < dest.X + dest.Width; x += tileW)
            {
                float w = MathF.Min(tileW, dest.X + dest.Width - x);
                float u1 = u0 + uSpan * (w / tileW);
                renderer.Texture(sampled, new UiRect(x, y, w, h), new Vector4(u0, v0, u1, v1), tint);
            }
        }
    }

    #endregion

    #region Caption & Inline Colour Rendering

    /// <summary>
    /// Draws a control's caption (aligned, single-line or wrapped, supporting inline <c>#RRGGBB</c> colour tags, shadows, and focused edit
    /// box selection/caret).
    /// </summary>
    void PaintCaption(KitCanvas canvas, MyGuiResources resources, UiControl c, UiRect b, int viewportH, float uiScale,
        float minimumTextPixels, Vector2 mouse, string? active)
    {
        bool focused = c.Properties.GetValueOrDefault("Focused") == "true";
        bool isEdit = c.Type == "EditBox" && c.Properties.GetValueOrDefault("SkipCaption") != "true"
            || c.Properties.GetValueOrDefault("EditCaption") == "true";
        if (string.IsNullOrEmpty(c.Caption) && !(isEdit && focused)) return;

        string fontName = c.Properties.GetValueOrDefault("FontName") ?? UiPainter.TemplateFont(resources, c.Skin) ?? "Kenshi_StandardFont_Medium";
        float px = ComputePixelSize(resources, c, fontName, viewportH, uiScale, minimumTextPixels);
        Vector4 baseColour = ResolveTextColour(canvas, resources, c, b, mouse, active);
        if (baseColour.W <= 0.001f) return;

        UiRect content = UiTextLayout.ContentRect(resources, c, uiScale);
        if (content.Width <= 1f || content.Height <= 1f) content = b;

        if (IsBannerFont(fontName))
        {
            string plain = StripTags(c.Caption);
            canvas.Renderer.DrawBannerText(plain, content, px, baseColour, letterSpacing: 1f * uiScale, shadow: true);
            return;
        }

        string align = c.Properties.GetValueOrDefault("TextAlign") ?? "Left VCenter";
        bool wrap = c.Properties.GetValueOrDefault("WordWrap") == "true";
        bool shadow = c.Properties.GetValueOrDefault("TextShadow") == "true";
        bool tooltipRemap = c.Name.StartsWith("Tooltip", StringComparison.Ordinal);

        var layout = GetOrBuildTextLayout(canvas.Renderer, c.Caption, wrap ? content.Width : 0f, px);
        float lineH = layout.LineHeight;
        float totalH = MathF.Max(lineH, layout.Lines.Length * lineH);
        float startY = align.Contains("Bottom", StringComparison.OrdinalIgnoreCase)
            ? content.Y + content.Height - totalH
            : align.Contains("Top", StringComparison.OrdinalIgnoreCase)
                ? content.Y
                : content.Y + (content.Height - totalH) * 0.5f;

        if (isEdit)
        {
            string plain = StripTags(c.Caption);
            float editW = layout.Widths.Length > 0 ? layout.Widths[0] : 0f;
            float editX = AlignLineX(editW, content, align);
            _editBoxes.Add(new EditBoxRecord(content, editX, startY, px, plain, focused));
            if (focused) DrawEditSelectionAndCaret(canvas.Renderer, c, plain, editX, startY, px, lineH, baseColour);
        }

        Vector4 currentColour = baseColour;
        for (int i = 0; i < layout.Lines.Length; i++)
        {
            float y = startY + i * lineH;
            if (y + lineH < content.Y - 2f || y > content.Y + content.Height + 2f) continue;

            float x = AlignLineX(layout.Widths[i], content, align);
            currentColour = DrawColouredLine(canvas.Renderer, layout.Lines[i], x, y, px, currentColour, baseColour.W, shadow, tooltipRemap);
        }
    }

    /// <summary>
    /// Draws selection highlight and blinking caret for a focused <c>EditBox</c>.
    /// </summary>
    static void DrawEditSelectionAndCaret(MeitouUiRenderer renderer, UiControl c, string plain, float textX, float textY,
        float px, float lineH, Vector4 caretColour)
    {
        int selStart = ReadInt(c.Properties, "SelectionStart");
        int selLen = ReadInt(c.Properties, "SelectionLength");
        int caret = Math.Clamp(ReadInt(c.Properties, "CaretIndex", plain.Length), 0, plain.Length);

        if (selLen > 0)
        {
            int a = Math.Clamp(selStart, 0, plain.Length);
            int b = Math.Clamp(selStart + selLen, 0, plain.Length);
            float x0 = textX + renderer.MeasureText(plain[..a], px);
            float x1 = textX + renderer.MeasureText(plain[..b], px);
            if (x1 > x0) renderer.Rect(new UiRect(x0, textY, x1 - x0, lineH), SelectionColour);
        }

        if ((Environment.TickCount64 / 500L) % 2L == 0L)
        {
            float cx = textX + renderer.MeasureText(plain[..caret], px);
            renderer.Rect(new UiRect(cx, textY + 1f, 1.5f, MathF.Max(4f, lineH - 2f)), caretColour);
        }
    }

    /// <summary>
    /// Draws a single line of text with inline MyGUI <c>#RRGGBB</c> colour switches, returning the active colour at end of line.
    /// </summary>
    static Vector4 DrawColouredLine(MeitouUiRenderer renderer, string line, float x, float y, float px, Vector4 colour,
        float alpha, bool shadow, bool tooltipRemap)
    {
        float cursorX = x;
        int pos = 0;

        while (pos < line.Length)
        {
            int hash = line.IndexOf('#', pos);
            if (hash < 0 || hash + 7 > line.Length || !TryParseHexRgb(line.AsSpan(hash + 1, 6), out var nextRgb))
            {
                string tail = line[pos..];
                DrawSpan(renderer, tail, cursorX, y, px, colour, shadow);
                break;
            }

            if (hash > pos)
            {
                string segment = line[pos..hash];
                DrawSpan(renderer, segment, cursorX, y, px, colour, shadow);
                cursorX += renderer.MeasureText(segment, px);
            }

            if (tooltipRemap) nextRgb = RemapTooltipPlateRgb(nextRgb);
            colour = new Vector4(nextRgb.X, nextRgb.Y, nextRgb.Z, alpha);
            pos = hash + 7;
        }

        return colour;
    }

    /// <summary>
    /// Draws a single plain text span with optional 1px drop shadow.
    /// </summary>
    static void DrawSpan(MeitouUiRenderer renderer, string text, float x, float y, float px, Vector4 colour, bool shadow)
    {
        if (text.Length == 0) return;
        if (shadow) renderer.DrawText(text, x + 1f, y + 1f, px, new Vector4(0f, 0f, 0f, colour.W * 0.75f));
        renderer.DrawText(text, x, y, px, colour);
    }

    /// <summary>
    /// Splits <paramref name="caption"/> into visual lines (wrapping by measured width when <paramref name="wrapWidth"/> &gt; 0 while
    /// preserving inline <c>#RRGGBB</c> tags).
    /// </summary>
    static List<string> BuildLines(MeitouUiRenderer renderer, string caption, float wrapWidth, float px)
    {
        var result = new List<string>();
        string normalized = caption.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] paragraphs = normalized.Split('\n');

        for (int p = 0; p < paragraphs.Length; p++)
        {
            string para = paragraphs[p];
            if (wrapWidth <= 1f || renderer.MeasureText(StripTags(para), px) <= wrapWidth)
            {
                result.Add(para);
                continue;
            }

            string[] words = para.Split(' ');
            string current = "";
            for (int w = 0; w < words.Length; w++)
            {
                string candidate = current.Length == 0 ? words[w] : current + " " + words[w];
                if (current.Length > 0 && renderer.MeasureText(StripTags(candidate), px) > wrapWidth)
                {
                    result.Add(current);
                    current = words[w];
                }
                else
                {
                    current = candidate;
                }
            }

            result.Add(current);
        }

        return result;
    }

    /// <summary>
    /// Returns a cached wrapped-text layout for <paramref name="caption"/>, computing and storing it on a miss.
    /// </summary>
    CachedTextLayout GetOrBuildTextLayout(MeitouUiRenderer renderer, string caption, float wrapWidth, float px)
    {
        var key = new TextLayoutKey(caption, (int)MathF.Round(wrapWidth), (int)MathF.Round(px * 4f), UiFont.Changes);
        if (_textCache.TryGetValue(key, out var cached))
        {
            cached.UsedFrame = _frame;
            return cached;
        }

        var lines = BuildLines(renderer, caption, wrapWidth, px);
        var lineArr = lines.ToArray();
        var widths = new float[lineArr.Length];
        for (int i = 0; i < lineArr.Length; i++)
            widths[i] = renderer.MeasureText(StripTags(lineArr[i]), px);

        var entry = new CachedTextLayout(lineArr, widths, renderer.LineHeight(px), _frame);
        if (_textCache.Count >= MaxTextCacheEntries) EvictStaleTextLayouts(force: true);
        _textCache[key] = entry;
        return entry;
    }

    /// <summary>
    /// Advances the frame counter and periodically prunes unused text layouts.
    /// </summary>
    void StepTextCache()
    {
        if (++_frame % TextCacheLife == 0 && _textCache.Count > 0) EvictStaleTextLayouts(force: false);
    }

    /// <summary>
    /// Removes entries from <see cref="_textCache"/> that have not been used recently (or clears all when <paramref name="force"/> is set).
    /// </summary>
    void EvictStaleTextLayouts(bool force)
    {
        int cutoff = _frame - TextCacheLife;
        var stale = new List<TextLayoutKey>();
        foreach (var (k, v) in _textCache)
        {
            if (v.UsedFrame < cutoff) stale.Add(k);
        }

        if (stale.Count > 0)
        {
            for (int i = 0; i < stale.Count; i++) _textCache.Remove(stale[i]);
        }
        else if (force)
        {
            _textCache.Clear();
        }
    }

    /// <summary>
    /// Computes the horizontal starting coordinate for one line of width <paramref name="lineWidth"/> according to <paramref name="align"/>.
    /// </summary>
    static float AlignLineX(float lineWidth, UiRect content, string align)
    {
        if (align.Contains("Right", StringComparison.OrdinalIgnoreCase))
            return content.X + content.Width - lineWidth;
        if (align.Contains("HCenter", StringComparison.OrdinalIgnoreCase) || align.Equals("Center", StringComparison.OrdinalIgnoreCase))
            return content.X + (content.Width - lineWidth) * 0.5f;
        return content.X;
    }

    /// <summary>
    /// Computes the target font pixel size for a <see cref="UiControl"/>.
    /// </summary>
    float ComputePixelSize(MyGuiResources resources, UiControl c, string fontName, int viewportH, float uiScale, float minimumTextPixels)
    {
        if (int.TryParse(c.Properties.GetValueOrDefault("FontPixels"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitPx)
            && explicitPx > 0)
        {
            return explicitPx;
        }

        float basePx = 15f;
        if (!_fontSpecs.TryGetValue(fontName, out var spec))
        {
            spec = resources.Resources.TryGetValue(fontName, out var resource) ? MyGuiTrueTypeFont.Read(resource) : null;
            _fontSpecs[fontName] = spec;
        }

        if (spec is { Size: > 0f })
        {
            float res = spec.Resolution > 0f ? spec.Resolution : 50f;
            basePx = spec.Size * res / 72f;
        }

        float scale = c.TextScale is { } ts and > 0.01f ? ts : Math.Clamp(viewportH / 1080f, 0.5f, 1.5f) * (uiScale / MathF.Max(0.01f, viewportH / 1080f));
        float minPx = float.TryParse(c.Properties.GetValueOrDefault(UiPainter.MinimumTextProperty), NumberStyles.Float,
            CultureInfo.InvariantCulture, out float overrideMin)
            ? overrideMin
            : minimumTextPixels;

        return Math.Clamp(basePx * scale, MathF.Max(8f, minPx), 96f);
    }

    /// <summary>
    /// Resolves the caption colour for a control via <see cref="MyGuiColours.Text"/> and <c>Alpha</c>.
    /// </summary>
    static Vector4 ResolveTextColour(KitCanvas canvas, MyGuiResources resources, UiControl c, UiRect b, Vector2 mouse, string? active)
    {
        float alpha = ReadAlpha(c.Properties);
        string widgetState = c.Properties.GetValueOrDefault("State") ?? DefaultWidgetState(c, b, mouse, active);
        string textState = c.Properties.GetValueOrDefault("Checked") == "true" ? widgetState + "_checked" : widgetState;
        var fallback = c.Enabled ? canvas.Tokens.Main : canvas.Tokens.GreyedBright;
        var col = MyGuiColours.Text(resources, c, textState, fallback);
        return col with { W = col.W * alpha };
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Maps a point <paramref name="p"/> to a character index inside <paramref name="edit"/>.
    /// </summary>
    static int CaretIndexIn(MeitouUiRenderer renderer, EditBoxRecord edit, Vector2 p) =>
        renderer.HitCharIndex(edit.Text, edit.PixelSize, p.X - edit.TextX);

    /// <summary>
    /// Reads the optional <c>ImageUv</c> crop property, or returns the full texture rectangle.
    /// </summary>
    static UiRect UvSource(UiControl c, float texW, float texH) =>
        c.Properties.TryGetValue("ImageUv", out string? uv) && UiRect.Parse(uv) is { Width: > 0f, Height: > 0f } r
            ? new(r.X * texW, r.Y * texH, r.Width * texW, r.Height * texH)
            : new(0f, 0f, texW, texH);

    /// <summary>
    /// Reads the optional <c>Alpha</c> property (default 1).
    /// </summary>
    static float ReadAlpha(IReadOnlyDictionary<string, string> props) =>
        float.TryParse(props.GetValueOrDefault("Alpha"), NumberStyles.Float, CultureInfo.InvariantCulture, out float a)
            ? Math.Clamp(a, 0f, 1f)
            : 1f;

    /// <summary>
    /// Reads an integer property with fallback <paramref name="fallback"/>.
    /// </summary>
    static int ReadInt(IReadOnlyDictionary<string, string> props, string key, int fallback = 0) =>
        int.TryParse(props.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    /// <summary>
    /// Parses a MyGUI colour string (<c>"r g b"</c>, <c>"r g b a"</c>, or <c>"#RRGGBB"</c>).
    /// </summary>
    static Vector4 ParseColour(string? raw, Vector4 fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string s = raw.Trim();
        if (s.StartsWith('#') && s.Length >= 7 && TryParseHexRgb(s.AsSpan(1, 6), out var rgb))
            return new Vector4(rgb.X, rgb.Y, rgb.Z, 1f);

        string[] parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var inv = CultureInfo.InvariantCulture;
        if (parts.Length >= 3
            && float.TryParse(parts[0], NumberStyles.Float, inv, out float r)
            && float.TryParse(parts[1], NumberStyles.Float, inv, out float g)
            && float.TryParse(parts[2], NumberStyles.Float, inv, out float b))
        {
            float a = parts.Length >= 4 && float.TryParse(parts[3], NumberStyles.Float, inv, out float pa) ? pa : 1f;
            return new Vector4(r, g, b, a);
        }

        return fallback;
    }

    /// <summary>
    /// Parses a 6-digit hex RGB triplet into normalized <c>(r, g, b)</c>.
    /// </summary>
    static bool TryParseHexRgb(ReadOnlySpan<char> hex, out Vector3 rgb)
    {
        rgb = default;
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
            return false;

        rgb = new Vector3(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
        return true;
    }

    /// <summary>
    /// Strips all inline <c>#RRGGBB</c> colour tags from <paramref name="text"/>.
    /// </summary>
    internal static string StripTags(string text)
    {
        if (!text.Contains('#')) return text;

        var sb = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '#' && i + 7 <= text.Length && TryParseHexRgb(text.AsSpan(i + 1, 6), out _))
            {
                i += 6;
                continue;
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Remaps very dark tooltip ink colours onto Meitou's readable plate ink when drawn over a dark rust tooltip plate.
    /// </summary>
    static Vector3 RemapTooltipPlateRgb(Vector3 rgb)
    {
        float luma = rgb.X * 0.299f + rgb.Y * 0.587f + rgb.Z * 0.114f;
        return luma < 0.22f ? new Vector3(0.686f, 0.651f, 0.545f) : rgb;
    }

    #endregion
}
