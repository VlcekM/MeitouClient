using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Shared formatting and parchment-drawing helpers for the native Meitou HUD windows (<see cref="MeitouOverviewWindow"/>,
/// <see cref="MeitouInventoryWindows"/>, and <see cref="MeitouProspectWindow"/>).
/// </summary>
internal static class MeitouPanelHelpers
{
    /// <summary>
    /// The fill of a queue row lifted by a drag (<see cref="QueueRowDrag{TOwner, TRow}"/>).
    /// </summary>
    public static readonly Vector4 LiftedRowFill = UiTokens.Rgba(52, 44, 37, 0.97f);

    /// <summary>
    /// The rim of a queue row lifted by a drag (<see cref="QueueRowDrag{TOwner, TRow}"/>).
    /// </summary>
    public static Vector4 LiftedRowRim(UiTokens tokens) => tokens.BrassLight with { W = 0.55f };

    /// <summary>
    /// Draws an uppercase brass section label with an extending soft hairline rule across <paramref name="r"/>.
    /// </summary>
    public static void DrawSectionHeader(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 11f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float w = canvas.Renderer.DrawText(caption, r.X, textY, px, canvas.Tokens.BrassLight, 0.85f * s, uppercase: true);
        float ruleX = r.X + w + 8f * s;
        float ruleW = r.X + r.Width - ruleX;
        if (ruleW > 8f * s) canvas.Rule(ruleX, r.Y + r.Height * 0.5f, ruleW, soft: true);
    }

    /// <summary>
    /// Draws a parchment-ink section heading (dark umber uppercase title with a thin ink rule) inside a <see cref="KitCanvas.PaperCard"/>.
    /// </summary>
    public static void DrawPaperSectionHeader(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 10.5f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float w = canvas.Renderer.DrawText(caption, r.X, textY, px, canvas.Tokens.Title, 0.8f * s, uppercase: true);
        float ruleX = r.X + w + 7f * s;
        float ruleW = r.X + r.Width - ruleX;
        if (ruleW > 6f * s)
            canvas.Renderer.Rect(new UiRect(ruleX, r.Y + r.Height * 0.5f, ruleW, MathF.Max(1f, MathF.Round(s))), canvas.Tokens.Secondary with { W = 0.22f });
    }

    /// <summary>
    /// Resolves a MyGUI colour string (or null) to a readable ink colour on a worn parchment surface (<see cref="KitCanvas.PaperCard"/>).
    /// </summary>
    public static Vector4 PaperInkFor(UiTokens tokens, string? colour)
    {
        if (string.IsNullOrEmpty(colour)) return tokens.Secondary;

        if (string.Equals(colour, PlayerInterface.BadColour, StringComparison.OrdinalIgnoreCase)
            || string.Equals(colour, PlayerInterface.BadBrightColour, StringComparison.OrdinalIgnoreCase))
            return tokens.Bad;

        if (string.Equals(colour, PlayerInterface.GoodColour, StringComparison.OrdinalIgnoreCase))
            return tokens.GoodOnPaper;

        if (string.Equals(colour, PlayerInterface.TitleColour, StringComparison.OrdinalIgnoreCase))
            return tokens.Title;

        if (string.Equals(colour, PlayerInterface.GreyColour, StringComparison.OrdinalIgnoreCase))
            return tokens.Secondary with { W = 0.58f };

        if (string.Equals(colour, PlayerInterface.MainColour, StringComparison.OrdinalIgnoreCase))
            return tokens.Secondary;

        var parsed = MyGuiColours.Parse(colour, tokens.Secondary);
        if (tokens.DarkPaper) return LiftDarkInk(tokens, parsed);

        float luma = parsed.X * 0.299f + parsed.Y * 0.587f + parsed.Z * 0.114f;
        return luma > 0.42f ? new Vector4(parsed.X * 0.46f, parsed.Y * 0.44f, parsed.Z * 0.36f, 1f) : parsed;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is wholly outside its clip (a row scrolled out of its view): the arranger's clip is then empty, which means
    /// nothing shows, not "unclipped".
    /// </summary>
    public static bool ClippedAway(UiControl c) => c.Clip is { } clip && (clip.Width <= 0f || clip.Height <= 0f);

    /// <summary>
    /// The one way the native painters tell a control too small to draw (half a pixel or less either way); never test its bounds' size inline.
    /// </summary>
    public static bool TooSmall(UiControl c) => c.Bounds.Width <= 0.5f || c.Bounds.Height <= 0.5f;

    /// <summary>
    /// Draws a weathered dark iron-umber recessed well (warmer and more legible than flat pitch black).
    /// </summary>
    public static void DrawWarmWell(KitCanvas canvas, UiRect r, float radius = 4f)
    {
        float rad = radius * canvas.Scale;
        canvas.Renderer.Rect(r, UiTokens.Rgba(20, 17, 14, 0.88f), rad, canvas.Tokens.PlateRimSoft, 1f);
        canvas.Renderer.Rect(new UiRect(r.X + 1f, r.Y + 1f, MathF.Max(0f, r.Width - 2f), 1f), UiTokens.Rgba(0, 0, 0, 0.42f));
    }

    /// <summary>
    /// Resolves a MyGUI colour string (or null) to a readable ink colour on a dark rust plate or well.
    /// </summary>
    public static Vector4 DarkInkFor(UiTokens tokens, string? colour)
    {
        if (string.IsNullOrEmpty(colour)) return tokens.Main;

        if (string.Equals(colour, PlayerInterface.BadColour, StringComparison.OrdinalIgnoreCase)
            || string.Equals(colour, PlayerInterface.BadBrightColour, StringComparison.OrdinalIgnoreCase))
            return tokens.BadBright;

        if (string.Equals(colour, PlayerInterface.GoodColour, StringComparison.OrdinalIgnoreCase))
            return tokens.Good;

        if (string.Equals(colour, PlayerInterface.TitleColour, StringComparison.OrdinalIgnoreCase))
            return tokens.BrassLight;

        if (string.Equals(colour, PlayerInterface.GreyColour, StringComparison.OrdinalIgnoreCase))
            return tokens.GreyedBright;

        return LiftDarkInk(tokens, MyGuiColours.Parse(colour, tokens.Main));
    }

    /// <summary>
    /// Lifts dark ink (luma below 0.35, such as Kenshi's parchment text) to <see cref="UiTokens.Main"/> so it stays readable on dark plates and
    /// wells.
    /// </summary>
    public static Vector4 LiftDarkInk(UiTokens tokens, Vector4 colour)
    {
        float luma = colour.X * 0.299f + colour.Y * 0.587f + colour.Z * 0.114f;
        return luma < 0.35f ? tokens.Main : colour;
    }

    /// <summary>
    /// Draws a HUD line's text across <paramref name="width"/> from <paramref name="x"/>: the label on the left, fitted to what the value leaves,
    /// and the value on the right, fitted to 65 % of the width.
    /// </summary>
    public static void DrawLabelValue(KitCanvas canvas, string label, string value, Vector4 labelCol, Vector4 valueCol, float x, float width, float ty,
        float px, float s)
    {
        float valW = value.Length > 0 ? canvas.Renderer.MeasureText(value, px) : 0f;
        float maxLblW = valW > 0f ? MathF.Max(10f, width - valW - 8f * s) : width;
        if (label.Length > 0) canvas.Renderer.DrawText(canvas.Renderer.FitText(label, maxLblW, px), x, ty, px, labelCol);
        if (value.Length == 0) return;

        string fittedVal = canvas.Renderer.FitText(value, width * 0.65f, px);
        float drawW = canvas.Renderer.MeasureText(fittedVal, px);
        canvas.Renderer.DrawText(fittedVal, x + width - drawW, ty, px, valueCol);
    }

    /// <summary>
    /// Strips MyGUI inline <c>#rrggbb</c> colour tags from <paramref name="text"/>, returning the plain string and the first inline hex colour if
    /// present (handling escaped <c>##</c> as a literal <c>#</c>).
    /// </summary>
    public static (string Plain, string? FirstHex) StripMyGuiTags(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('#')) return (text, null);

        var sb = new StringBuilder(text.Length);
        string? firstHex = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '#')
            {
                sb.Append(text[i]);
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == '#')
            {
                sb.Append('#');
                i++;
                continue;
            }

            if (i + 6 < text.Length && IsHex6(text.AsSpan(i + 1, 6)))
            {
                firstHex ??= text.Substring(i + 1, 6);
                i += 6;
                continue;
            }

            sb.Append('#');
        }

        return (sb.ToString(), firstHex);
    }

    /// <summary>
    /// Draws a scrollable list of <see cref="PlayerInterface.HudLine"/> rows inside a worn parchment card or dark weathered iron well.
    /// </summary>
    public static void DrawPaperHudLines(KitCanvas canvas, ulong scrollId, UiRect cardR, IReadOnlyList<PlayerInterface.HudLine> lines,
        float fontSize, float rowHeight, float s, bool onPaper = true)
    {
        float padX = 11f * s, padY = 9f * s;
        var innerR = new UiRect(cardR.X + padX, cardR.Y + padY, MathF.Max(10f, cardR.Width - padX * 2f), MathF.Max(10f, cardR.Height - padY * 2f));
        float step = rowHeight * s;
        float contentH = lines.Count * step;
        float scroll = canvas.Input.Scroll(scrollId, cardR, contentH, viewHeight: innerR.Height, barPadY: 6f * s, barHitW: 14f * s);
        float px = fontSize * s;
        float lh = canvas.Renderer.LineHeight(px);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < lines.Count; i++)
        {
            if (y + step >= innerR.Y && y <= innerR.Y + innerR.Height)
            {
                var line = lines[i];
                var (cleanLabel, labelHex) = StripMyGuiTags(line.Label);
                var (cleanValue, valueHex) = StripMyGuiTags(line.Value);
                var labelCol = onPaper ? PaperInkFor(canvas.Tokens, labelHex ?? line.LabelColour) : DarkInkFor(canvas.Tokens, labelHex ?? line.LabelColour);
                var valueCol = onPaper
                    ? PaperInkFor(canvas.Tokens, valueHex ?? line.ValueColour ?? line.LabelColour)
                    : DarkInkFor(canvas.Tokens, valueHex ?? line.ValueColour ?? line.LabelColour);
                float ty = y + (step - lh) * 0.5f;

                if (cleanLabel.StartsWith("---", StringComparison.Ordinal) && string.IsNullOrEmpty(cleanValue))
                {
                    if (onPaper) DrawPaperSectionHeader(canvas, cleanLabel.Trim('-', ' '), new UiRect(innerR.X, y, innerR.Width, step), s);
                    else DrawSectionHeader(canvas, cleanLabel.Trim('-', ' '), new UiRect(innerR.X, y, innerR.Width, step), s);
                }
                else
                {
                    DrawLabelValue(canvas, cleanLabel, cleanValue, labelCol, valueCol, innerR.X, innerR.Width, ty, px, s);
                }

                var rowR = new UiRect(innerR.X, y, innerR.Width, step);
                if (canvas.Input.PointerIn(rowR) && !string.IsNullOrEmpty(line.Tooltip))
                {
                    canvas.Input.HoveredTooltip = line.Tooltip;
                    canvas.Input.HoveredRect = rowR;
                }
            }

            y += step;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, cardR, contentH, innerR.Height, insetRight: 4f, padY: 6f);
    }

    /// <summary>
    /// Draws a building icon for <paramref name="buildingRecord"/> aspect-fitted inside <paramref name="box"/> using the shared
    /// <see cref="UiPainter"/> icon pipeline (Vulkan and Metal); returns <see langword="true"/> when the texture was ready and drawn.
    /// </summary>
    public static bool TryDrawBuildingIcon(KitCanvas canvas, PlayerInterface player, string buildingRecord, UiRect box, float radius = 0f,
        Vector4? tint = null, float grayscale = 0f)
    {
        if (string.IsNullOrEmpty(buildingRecord) || player.UiTextures is not { } textures) return false;

        string? file = player.Build.Services?.IconFile(buildingRecord);
        string? rendered = file is null ? UiPainter.RenderedBuildingIconTexture(buildingRecord) : null;
        if (textures.TryGetIconSampled(file, rendered) is not { } tex) return false;

        var fit = FitAspect(box, tex.Width, tex.Height);
        canvas.Renderer.Texture(tex.Sampled, fit, new Vector4(0f, 0f, 1f, 1f), tint ?? Vector4.One, radius: radius, flipV: tex.FlipV,
            grayscale: grayscale);
        return true;
    }

    /// <summary>
    /// Resolves a building or item icon for <paramref name="unlock"/> using the shared <see cref="UiPainter"/> icon pipeline (Vulkan and Metal),
    /// returning <see langword="null"/> until the texture is ready on the GPU.
    /// </summary>
    public static (Rendering.Gpu.SampledTexture Sampled, int Width, int Height, bool FlipV)? TryResolveUnlockIcon(PlayerInterface player,
        ResearchUnlockPreview unlock)
    {
        if (string.IsNullOrEmpty(unlock.RecordId) || player.UiTextures is not { } textures) return null;

        if (unlock.Field == "enable buildings")
        {
            string? bFile = player.Build.Services?.IconFile(unlock.RecordId);
            string? bRendered = bFile is null ? UiPainter.RenderedBuildingIconTexture(unlock.RecordId) : null;
            return textures.TryGetIconSampled(bFile, bRendered);
        }

        string mat = unlock.MaterialId ?? "";
        if (player.ItemCells.ItemIcons?.Choose(unlock.RecordId, mat) is not { } choice) return null;

        string? file = choice.Source == ItemIconSource.File ? choice.File : null;
        string? rendered = choice.Source == ItemIconSource.Render ? UiPainter.RenderedIconTexture(unlock.RecordId, mat, choice.Colour) : null;
        return textures.TryGetIconSampled(file, rendered);
    }

    /// <summary>
    /// Draws a building or item icon for <paramref name="unlock"/> aspect-fitted inside <paramref name="box"/> using the shared
    /// <see cref="UiPainter"/> icon pipeline (Vulkan and Metal); returns <see langword="true"/> if the icon texture is ready and drawn.
    /// </summary>
    public static bool TryDrawUnlockIcon(KitCanvas canvas, PlayerInterface player, ResearchUnlockPreview unlock, UiRect box, float radius = 0f,
        Vector4? tint = null, float grayscale = 0f)
    {
        if (TryResolveUnlockIcon(player, unlock) is not { } tex) return false;

        var fit = FitAspect(box, tex.Width, tex.Height);
        canvas.Renderer.Texture(tex.Sampled, fit, new Vector4(0f, 0f, 1f, 1f), tint ?? Vector4.One, radius: radius, flipV: tex.FlipV,
            grayscale: grayscale);
        return true;
    }

    /// <summary>
    /// Draws an item icon for <paramref name="itemRecord"/> inside a recessed slot <paramref name="box"/> using the shared icon pipeline (Vulkan
    /// and Metal); returns <see langword="true"/> when the texture was ready and drawn.
    /// </summary>
    public static bool TryDrawItemIcon(KitCanvas canvas, PlayerInterface player, string itemRecord, UiRect box, float radius = 2f)
    {
        if (string.IsNullOrEmpty(itemRecord) || player.UiTextures is null) return false;

        canvas.Well(box, radius);
        float inset = MathF.Min(2f, box.Width * 0.1f);
        var inner = new UiRect(box.X + inset, box.Y + inset, MathF.Max(1f, box.Width - inset * 2f), MathF.Max(1f, box.Height - inset * 2f));
        return TryDrawItemIcon(canvas, player, itemRecord, "", "", inner, radius);
    }

    /// <summary>
    /// Draws the icon of item <paramref name="record"/> with its material and dye aspect-fitted inside <paramref name="box"/>, through the
    /// inventory's texture cache (Vulkan and Metal); returns <see langword="true"/> when the texture was ready and drawn.
    /// </summary>
    public static bool TryDrawItemIcon(KitCanvas canvas, PlayerInterface player, string record, string material, string colour,
        UiRect box, float radius = 0f)
    {
        if (ItemIconTexture(player, record, material, colour) is not { } texture) return false;

        var fit = FitAspect(box, texture.Width, texture.Height);
        canvas.Renderer.Texture(texture.Sampled, fit, new Vector4(0f, 0f, 1f, 1f), Vector4.One, radius: radius, flipV: texture.FlipV);
        return true;
    }

    /// <summary>
    /// Draws the drawn part of item <paramref name="record"/>'s icon (its empty margin cut off) at <paramref name="box"/>'s full height; one wider
    /// than the box (a long weapon) keeps only its right end, where a weapon's head lies in its inventory picture. Returns <see langword="true"/>
    /// when the texture was ready and drawn.
    /// </summary>
    public static bool TryDrawItemIconHead(KitCanvas canvas, PlayerInterface player, string record, string material, string colour, UiRect box)
    {
        if (ItemIconTexture(player, record, material, colour) is not { } texture) return false;

        var uv = texture.Content;
        float width = texture.Width * (uv.Z - uv.X);
        float height = texture.Height * (uv.W - uv.Y);
        if (width * box.Height > height * box.Width)
            uv.X = uv.Z - (uv.Z - uv.X) * (box.Width * height) / (box.Height * width);
        else
            box = FitAspect(box, (int)MathF.Ceiling(width), (int)MathF.Ceiling(height));

        canvas.Renderer.Texture(texture.Sampled, box, uv, Vector4.One, flipV: texture.FlipV);
        return true;
    }

    /// <summary>
    /// The inventory's texture for an item's icon with its material and dye, once it is loaded or rendered, with its drawn part (a rendered
    /// icon is taken whole).
    /// </summary>
    static (SampledTexture Sampled, int Width, int Height, bool FlipV, Vector4 Content)? ItemIconTexture(PlayerInterface player, string record,
        string material, string colour)
    {
        if (player.UiTextures is not { } textures || player.ItemCells.ItemIcons?.Choose(record, material, colour) is not { } choice)
            return null;

        string? file = choice.Source == ItemIconSource.File ? choice.File : null;
        string? rendered = choice.Source == ItemIconSource.Render ? UiPainter.RenderedIconTexture(record, material, choice.Colour) : null;
        if (textures.TryGetIconSampled(file, rendered) is not { } texture) return null;

        var content = file is null ? new Vector4(0f, 0f, 1f, 1f) : textures.IconContent(file);
        return (texture.Sampled, texture.Width, texture.Height, texture.FlipV, content);
    }

    /// <summary>
    /// Fits a texture of size <paramref name="texW"/> x <paramref name="texH"/> proportionally centered inside <paramref name="box"/>.
    /// </summary>
    public static UiRect FitAspect(UiRect box, int texW, int texH)
    {
        if (texW <= 0 || texH <= 0 || box.Width <= 0f || box.Height <= 0f) return box;

        float scale = MathF.Min(box.Width / texW, box.Height / texH);
        float w = texW * scale;
        float h = texH * scale;
        return new UiRect(box.X + (box.Width - w) * 0.5f, box.Y + (box.Height - h) * 0.5f, w, h);
    }

    /// <summary>
    /// How many of a list a search matched, at the left of <paramref name="r"/> and vertically centred: brass, or red for none.
    /// </summary>
    public static void DrawMatchCount(KitCanvas canvas, UiRect r, int count, float s)
    {
        string text = count == 0
            ? Loc.Tr("No matches")
            : count == 1 ? Loc.Tr("1 match") : Loc.Tr("{1,num} matches", count);
        float px = 11.5f * s;
        float y = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var ink = count > 0 ? canvas.Tokens.BrassLight : canvas.Tokens.BadBright;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(text, r.Width, px), r.X, y, px, ink);
    }

    /// <summary>
    /// Draws a live search input well with magnifying glass glyph, full caret/selection editing, and a clear <c>x</c> button; returns the live
    /// query text.
    /// </summary>
    public static string DrawSearchBox(KitCanvas canvas, ulong id, ulong clearId, UiRect r, string currentQuery, string placeholder, float s,
        bool showSearchIcon = true)
    {
        var t = canvas.Tokens;
        if (canvas.Input.CommittedEditId == id) currentQuery = canvas.Input.CommittedEditText;
        bool editing = canvas.Input.EditingId == id;
        string query = editing ? canvas.Input.EditBuffer : currentQuery;

        DrawWarmWell(canvas, r, 4f);
        if (editing)
            canvas.Renderer.Rect(r, Vector4.Zero, 4f * s, t.BrassLight with { W = 0.65f }, 1.2f * s);

        if (showSearchIcon)
        {
            // Magnifying glass glyph on left.
            float iconCx = r.X + 14f * s;
            float iconCy = r.Y + r.Height * 0.47f;
            float rad = 4.3f * s;
            var glassCol = editing ? t.PaperLight : t.GreyedBright;
            canvas.Renderer.Rect(new UiRect(iconCx - rad, iconCy - rad, rad * 2f, rad * 2f), Vector4.Zero, rad, glassCol, 1.4f * s);
            canvas.Renderer.Line(new Vector2(iconCx + rad * 0.7f, iconCy + rad * 0.7f),
                new Vector2(iconCx + rad * 1.45f, iconCy + rad * 1.45f), 1.5f * s, glassCol);
        }

        // Clear X button on right when query is non-empty.
        float clearSize = 21f * s;
        var clearR = new UiRect(r.X + r.Width - clearSize - 4f * s, r.Y + (r.Height - clearSize) * 0.5f, clearSize, clearSize);
        bool hasText = query.Length > 0;
        if (hasText)
        {
            var (cHov, _, cClick, _, _) = canvas.Input.Interact(clearId, clearR, null, focusable: false);
            canvas.Renderer.Rect(clearR, cHov ? t.BadBright with { W = 0.25f } : UiTokens.Rgba(30, 24, 21, 0.85f),
                3f * s, cHov ? t.BadBright with { W = 0.7f } : t.PlateRimSoft, 1f * s);
            canvas.DrawCenteredText("x", clearR, 10.5f * s, cHov ? t.PaperLight : t.Main);
            if (cClick)
            {
                if (editing) canvas.Input.CancelEdit();
                return "";
            }
        }

        float leftInset = showSearchIcon ? 26f * s : 8f * s;
        var fieldR = new UiRect(r.X + leftInset, r.Y, MathF.Max(16f, r.Width - (leftInset + 4f * s) - (hasText ? clearSize + 6f * s : 0f)), r.Height);
        return DrawSearchText(canvas, id, fieldR, currentQuery, placeholder, s, hoverRadius: 3f);
    }

    /// <summary>
    /// The one way to draw and edit a search field's text: the caret placed by a click, selection by drag and double click, the selection and caret
    /// drawn, and <paramref name="placeholder"/> while it is empty; never write it out in a window. Fills <paramref name="fieldR"/> and leaves the
    /// frame, the icon and the clear button to the caller; returns the live query text.
    /// </summary>
    public static string DrawSearchText(KitCanvas canvas, ulong id, UiRect fieldR, string currentQuery, string placeholder, float s, float hoverRadius)
    {
        var t = canvas.Tokens;
        bool editing = canvas.Input.EditingId == id;
        string query = editing ? canvas.Input.EditBuffer : currentQuery;

        float px = 12.5f * s;
        float lh = canvas.Renderer.LineHeight(px);
        float textX = fieldR.X + 2f * s;
        float textY = fieldR.Y + (fieldR.Height - lh) * 0.5f;

        var (hov, _, _, dbl, _) = canvas.Input.Interact(id, fieldR, null, focusable: true, silent: true);
        if (editing)
        {
            canvas.Input.SetEditRect(fieldR);
            if (dbl)
            {
                canvas.Input.SelectEditWord(canvas.Renderer.HitCharIndex(query, px, canvas.Input.Pointer.X - textX));
            }
            else if (canvas.Input.LeftJustPressed && fieldR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
            {
                int idx = canvas.Renderer.HitCharIndex(query, px, canvas.Input.Pointer.X - textX);
                canvas.Input.PlaceEditCaret(idx, canvas.Input.ShiftHeld, startDrag: true);
            }
            else if (canvas.Input.EditDragging && canvas.Input.LeftDown)
            {
                int idx = canvas.Renderer.HitCharIndex(query, px, canvas.Input.Pointer.X - textX);
                canvas.Input.PlaceEditCaret(idx, extend: true);
            }
        }
        else if (canvas.Input.LeftJustPressed && !canvas.Input.BlockedByWindow && fieldR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
        {
            canvas.Input.BeginEdit(id, currentQuery, fieldR);
            int idx = canvas.Renderer.HitCharIndex(currentQuery, px, canvas.Input.Pointer.X - textX);
            if (dbl) canvas.Input.SelectEditWord(idx);
            else canvas.Input.PlaceEditCaret(idx, extend: false, startDrag: true);
            editing = true;
            query = canvas.Input.EditBuffer;
        }

        if (hov && !editing) canvas.Renderer.Rect(fieldR, t.Main with { W = 0.05f }, hoverRadius * s);

        canvas.Renderer.PushClip(fieldR);
        if (editing)
        {
            if (canvas.Input.EditSelectionLength > 0)
            {
                float s0 = canvas.Renderer.MeasureText(query[..canvas.Input.EditSelectionStart], px);
                float s1 = canvas.Renderer.MeasureText(query[..(canvas.Input.EditSelectionStart + canvas.Input.EditSelectionLength)], px);
                canvas.Renderer.Rect(new UiRect(textX + s0, textY, MathF.Max(1f, s1 - s0), lh), t.Brass with { W = 0.58f }, 2f * s);
            }

            canvas.Renderer.DrawText(query, textX, textY, px, t.PaperLight);
            if (((int)(canvas.Motion.Time * 2f) & 1) == 0)
            {
                float caretX = textX + canvas.Renderer.MeasureText(query[..canvas.Input.EditCaret], px);
                canvas.Renderer.Rect(new UiRect(caretX, textY, 1.5f * s, lh), t.PaperLight);
            }
        }
        else if (query.Length > 0)
        {
            string fitted = canvas.Renderer.FitText(query, fieldR.Width - 4f * s, px);
            canvas.Renderer.DrawText(fitted, textX, textY, px, t.PaperLight);
        }
        else
        {
            string hint = canvas.Renderer.FitText(placeholder, fieldR.Width - 4f * s, px);
            canvas.Renderer.DrawText(hint, textX, textY, px, t.GreyedBright);
        }

        canvas.Renderer.PopClip();
        return query;
    }

    /// <summary>
    /// Draws a compact non-blocking Meitou rust-plate tooltip pill offset cleanly below-right of <paramref name="pointer"/>, clamped inside
    /// <paramref name="bounds"/> (flipping left or above near the edges).
    /// </summary>
    public static void DrawCursorHintPill(KitCanvas canvas, string text, Vector2 pointer, UiRect bounds, float s, bool highlight = false)
    {
        var t = canvas.Tokens;
        float px = 10.5f * s;
        float pw = canvas.Renderer.MeasureText(text, px) + 18f * s;
        float ph = 22f * s;
        float margin = 10f * s;
        float x = pointer.X + 18f * s;
        if (x + pw > bounds.X + bounds.Width - margin) x = pointer.X - pw - 14f * s;
        x = Math.Clamp(x, bounds.X + margin, MathF.Max(bounds.X + margin, bounds.X + bounds.Width - pw - margin));
        float y = pointer.Y + 20f * s;
        if (y + ph > bounds.Y + bounds.Height - margin) y = pointer.Y - ph - 12f * s;
        y = Math.Clamp(y, bounds.Y + margin, MathF.Max(bounds.Y + margin, bounds.Y + bounds.Height - ph - margin));
        var pillR = new UiRect(MathF.Round(x), MathF.Round(y), MathF.Round(pw), MathF.Round(ph));

        canvas.Plate(pillR, 5f, dropShadow: true);
        var rim = highlight ? t.BrassLight with { W = 0.72f } : t.PlateRim with { W = 0.50f };
        canvas.Renderer.Rect(pillR, Vector4.Zero, 5f * s, rim, 1f * s);
        canvas.DrawCenteredText(text, pillR, px, highlight ? t.PaperLight : t.Main);
    }

    /// <summary>
    /// Advances an active native Meitou window header drag before its bounds are resolved, so this frame's pointer drives the clamp with no frame
    /// of lag; the drag ends when the left button is released.
    /// </summary>
    internal static void AdvanceHeaderDrag(KitCanvas canvas, float scale, ref bool dragging, ref Vector2 dragOffset,
        Vector2 dragStartMouse, Vector2 dragStartOffset)
    {
        if (!dragging) return;

        if (canvas.Input.LeftDown)
            dragOffset = dragStartOffset + (canvas.Input.Pointer - dragStartMouse) / MathF.Max(scale, 0.1f);
        else
            dragging = false;
    }

    /// <summary>
    /// Starts a native Meitou window header drag when the left button is pressed inside <paramref name="dragArea"/>.
    /// </summary>
    internal static void BeginHeaderDrag(KitCanvas canvas, ulong id, UiRect dragArea, ref bool dragging,
        Vector2 dragOffset, ref Vector2 dragStartMouse, ref Vector2 dragStartOffset)
    {
        var (_, pressed, _, _, _) = canvas.Input.Interact(id, dragArea, silent: true);
        if (pressed && !dragging)
        {
            dragging = true;
            dragStartMouse = canvas.Input.Pointer;
            dragStartOffset = dragOffset;
        }
    }

    /// <summary>
    /// A draggable native Meitou window's top-left, rounded, from its drag offset: kept within <paramref name="minX"/>..<paramref name="maxX"/> and
    /// <paramref name="minY"/>..<paramref name="maxY"/>, with <paramref name="dragOffset"/> clamped to match and an active drag re-anchored on a
    /// clamped axis (<see cref="ReanchorDrag"/>), so dragging past a screen edge builds up no dead travel to pull back (#2677).
    /// </summary>
    internal static (float X, float Y) ClampDraggedPosition(
        float defaultX, float defaultY, float minX, float maxX, float minY, float maxY, float scale,
        Vector2 pointer, bool dragging, ref Vector2 dragOffset, ref Vector2 dragStartMouse, ref Vector2 dragStartOffset)
    {
        var raw = new Vector2(defaultX + dragOffset.X * scale, defaultY + dragOffset.Y * scale);
        var placed = new Vector2(Math.Clamp(raw.X, minX, maxX), Math.Clamp(raw.Y, minY, maxY));
        if (scale > 0.001f)
        {
            float offsetX = placed.X != raw.X ? (placed.X - defaultX) / scale : dragOffset.X;
            float offsetY = placed.Y != raw.Y ? (placed.Y - defaultY) / scale : dragOffset.Y;
            dragOffset = new(offsetX, offsetY);
            if (dragging) ReanchorDrag(raw, placed, pointer, dragOffset, ref dragStartMouse, ref dragStartOffset);
        }

        return (MathF.Round(placed.X), MathF.Round(placed.Y));
    }

    /// <summary>
    /// A drag whose position was clamped at a screen edge (<paramref name="placed"/> differs from the unclamped <paramref name="raw"/>) starts over
    /// on each clamped axis: its start pointer becomes <paramref name="pointer"/> and its start value <paramref name="value"/> (the clamped offset
    /// or position), so pulling the pointer back moves the window at once (#2677). Unclamped axes keep their start.
    /// </summary>
    internal static void ReanchorDrag(Vector2 raw, Vector2 placed, Vector2 pointer, Vector2 value, ref Vector2 startPointer, ref Vector2 startValue)
    {
        bool clampedX = placed.X != raw.X;
        bool clampedY = placed.Y != raw.Y;
        startPointer = new(clampedX ? pointer.X : startPointer.X, clampedY ? pointer.Y : startPointer.Y);
        startValue = new(clampedX ? value.X : startValue.X, clampedY ? value.Y : startValue.Y);
    }

    /// <summary>
    /// Formats a whole integer using invariant culture.
    /// </summary>
    public static string Whole(int v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether <paramref name="span"/> consists of 6 hexadecimal ASCII characters.
    /// </summary>
    static bool IsHex6(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
        }

        return true;
    }
}
