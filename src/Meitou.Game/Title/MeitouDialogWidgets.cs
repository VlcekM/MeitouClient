using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Shared Meitou UI kit widgets used by <see cref="MeitouNewGameDialog"/>, <see cref="MeitouLoadDialog"/> and <see cref="MeitouDifficultyPanel"/>.
/// </summary>
internal static class MeitouDialogWidgets
{
    #region Layout & Chrome

    /// <summary>
    /// Computes the shared Meitou dialog scale (matching <see cref="MeitouLoadDialog"/> and <c>SettingsMenu</c>'s 16:9 unit density so font sizes
    /// stay identical across New Game, Load/Save, and Import), clamped down only if a narrow viewport needs extra fit.
    /// </summary>
    public static float ComputeScale(float viewportW, float viewportH, float logicalW, float logicalH)
    {
        float baseScale = MathF.Min(viewportW / (1440f * 1.2f), viewportH / (810f * 1.2f));
        float fitW = (viewportW - MathF.Max(24f, viewportW * 0.04f)) / logicalW;
        float fitH = (viewportH - MathF.Max(24f, viewportH * 0.04f)) / logicalH;
        return Math.Max(0.35f, MathF.Min(baseScale, MathF.Min(fitW, fitH)));
    }

    /// <summary>
    /// Draws a subtle dark dimmed backdrop over the entire framebuffer behind a modal dialog.
    /// </summary>
    public static void DrawBackdrop(KitCanvas canvas, float viewportW, float viewportH, float alpha = 0.60f) =>
        canvas.Renderer.Rect(new UiRect(0f, 0f, viewportW, viewportH), UiTokens.Rgba(8, 6, 5, alpha));

    /// <summary>
    /// Draws a crisp diagonal cross glyph centered inside <paramref name="r"/>.
    /// </summary>
    public static void DrawCrossGlyph(MeitouUiRenderer renderer, UiRect r, float halfArm, float thickness, Vector4 colour)
    {
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        renderer.Line(new Vector2(cx - halfArm, cy - halfArm), new Vector2(cx + halfArm, cy + halfArm), thickness, colour);
        renderer.Line(new Vector2(cx - halfArm, cy + halfArm), new Vector2(cx + halfArm, cy - halfArm), thickness, colour);
    }

    /// <summary>
    /// Draws a forged header close button (<c>×</c>); returns <see langword="true"/> when clicked.
    /// </summary>
    public static bool DrawCloseButton(KitCanvas canvas, ulong id, UiRect r, float s)
    {
        var (clicked, hovered, _, drawR, _) = canvas.ForgedButtonFrame(id, r, danger: false, tooltip: Loc.Tr("Close"));
        var col = hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        DrawCrossGlyph(canvas.Renderer, drawR, 4.5f * s, 1.6f * s, col);
        return clicked;
    }

    /// <summary>
    /// Draws a stylized warm-brass folder icon inside <paramref name="r"/>.
    /// </summary>
    public static void DrawFolderGlyph(KitCanvas canvas, UiRect r, float s, bool highlighted = false)
    {
        var col = highlighted ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight;
        var bodyFill = col with { W = highlighted ? 0.34f : 0.22f };
        float tabW = r.Width * 0.44f;
        float tabH = MathF.Max(3f * s, r.Height * 0.24f);
        var tabR = new UiRect(r.X, r.Y + 1f * s, tabW, tabH + 1f * s);
        var bodyR = new UiRect(r.X, r.Y + tabH, r.Width, MathF.Max(4f * s, r.Height - tabH - 1f * s));
        canvas.Renderer.Rect(tabR, col with { W = 0.72f }, 2f * s);
        canvas.Renderer.Rect(bodyR, bodyFill, 2f * s, col with { W = 0.80f }, 1.2f * s);
    }

    /// <summary>
    /// Draws a crisp diagonal pencil glyph centered inside <paramref name="r"/> for inline rename buttons.
    /// </summary>
    public static void DrawPencilGlyph(KitCanvas canvas, UiRect r, float s, Vector4 colour)
    {
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float span = MathF.Min(r.Width, r.Height) * 0.28f;
        var tip = new Vector2(cx - span, cy + span);
        var butt = new Vector2(cx + span, cy - span);
        var dir = Vector2.Normalize(butt - tip);
        var shaftStart = tip + dir * (3.2f * s);
        var eraserStart = butt - dir * (2.6f * s);

        canvas.Renderer.Line(shaftStart, eraserStart, 2.4f * s, colour);
        canvas.Renderer.Line(eraserStart + dir * (0.8f * s), butt, 2.4f * s, colour with { W = colour.W * 0.72f });
        var perp = new Vector2(-dir.Y, dir.X) * (1.35f * s);
        canvas.Renderer.Triangle(tip, shaftStart + perp, shaftStart - perp, colour);
    }

    /// <summary>
    /// Draws a compact inline pencil button (the rename pencil behind a name) with <paramref name="tooltip"/>; returns <see langword="true"/> when
    /// clicked.
    /// </summary>
    public static bool DrawPencilButton(KitCanvas canvas, ulong id, UiRect r, float s, string tooltip)
    {
        var t = canvas.Tokens;
        var (hov, _, clicked, _, _) = canvas.Input.Interact(id, r, tooltip, focusable: false);
        if (hov) canvas.Renderer.Rect(r, t.Brass with { W = 0.28f }, 4f * s, t.BrassLight with { W = 0.55f }, 1f * s);

        DrawPencilGlyph(canvas, r, s, hov ? t.PaperLight : t.GreyedBright);
        return clicked;
    }

    /// <summary>
    /// Draws an information glyph (a ringed <c>i</c>) centred inside <paramref name="r"/>.
    /// </summary>
    public static void DrawInfoGlyph(KitCanvas canvas, UiRect r, float s, Vector4 colour)
    {
        float rad = MathF.Min(r.Width, r.Height) * 0.5f - 0.5f * s;
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float stroke = MathF.Max(1.4f * s, rad * 0.28f);
        canvas.Renderer.Rect(new UiRect(cx - rad, cy - rad, rad * 2f, rad * 2f), Vector4.Zero, rad, colour, 1.2f * s);

        canvas.Renderer.Rect(new UiRect(cx - stroke * 0.5f, cy - rad * 0.58f, stroke, stroke), colour, stroke * 0.5f);
        canvas.Renderer.Rect(new UiRect(cx - stroke * 0.5f, cy - rad * 0.16f, stroke, rad * 0.76f), colour, stroke * 0.3f);
    }

    /// <summary>
    /// Draws the unified expanding vertical scrollbar inside the right edge of <paramref name="r"/> when <paramref name="contentH"/> exceeds
    /// <paramref name="viewHeight"/> (or <paramref name="r"/>'s height when negative).
    /// </summary>
    public static void DrawScrollbar(KitCanvas canvas, ulong scrollId, UiRect r, float contentH, float viewHeight = -1f) =>
        canvas.Scrollbar(scrollId, r, contentH, viewHeight, insetRight: 3f, padY: 4f);

    #endregion

    #region Header and Rows

    /// <summary>
    /// Draws a dialog's dark header bar <paramref name="headerH"/> tall over the top of <paramref name="winR"/>: <paramref name="title"/> in capitals
    /// from <paramref name="pad"/> and the close button at the right. Returns whether the close button was clicked.
    /// </summary>
    public static bool DrawDialogHeader(KitCanvas canvas, ulong closeId, string title, UiRect winR, float headerH, float pad, float s)
    {
        var t = canvas.Tokens;
        float headH = headerH * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.55f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 18f * s;
        float titleY = winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        canvas.Renderer.DrawText(title, winR.X + pad * s, titleY, titlePx, t.PaperLight, 1.0f * s, uppercase: true);

        float closeSz = 26f * s;
        var closeR = new UiRect(winR.X + winR.Width - pad * s - closeSz, winR.Y + (headH - closeSz) * 0.5f, closeSz, closeSz);
        return DrawCloseButton(canvas, closeId, closeR, s);
    }

    /// <summary>
    /// Draws a list row's text: <paramref name="name"/> over the smaller <paramref name="meta"/> line (none when empty), brighter when selected, both
    /// greyed when <paramref name="dimmed"/> (a player who left, say).
    /// </summary>
    public static void DrawTwoLineRow(KitCanvas canvas, string name, string meta, UiRect rowR, bool selected, float s, bool dimmed = false)
    {
        var t = canvas.Tokens;
        float textX = rowR.X + 9f * s;
        float textW = rowR.Width - 16f * s;
        float namePx = 12f * s;
        float metaPx = 10.5f * s;
        var nameColour = dimmed ? t.GreyedBright : selected ? t.PaperLight : t.Main;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(name, textW, namePx), textX, rowR.Y + 5f * s, namePx, nameColour);
        if (meta.Length == 0) return;

        var metaColour = dimmed ? t.GreyedBright with { W = 0.6f } : selected ? t.BrassLight : t.GreyedBright;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(meta, textW, metaPx), textX, rowR.Y + 23f * s, metaPx, metaColour);
    }

    #endregion

    #region Selectable Lists

    /// <summary>
    /// Draws a scrolling list of <paramref name="count"/> selectable rows inside the well <paramref name="listR"/>: each row's fill and rim show its
    /// selection and hover, <paramref name="drawRow"/> draws its content (row index, rectangle, selected). Returns the row clicked and the row
    /// double-clicked (-1 for none).
    /// </summary>
    public static (int Clicked, int DoubleClicked) DrawRowList(KitCanvas canvas, ulong scrollId, uint rowScope, UiRect listR, int count,
        float rowH, Func<int, bool> isSelected, Action<int, UiRect, bool> drawRow, float s)
    {
        float rowGap = 2f * s;
        float padIn = 5f * s;
        float contentH = padIn * 2f + count * (rowH + rowGap) - rowGap;
        float scroll = canvas.Input.Scroll(scrollId, listR, contentH, rowH, barPadY: 4f * s, barHitW: 14f * s);
        float innerW = listR.Width - padIn * 2f - (contentH > listR.Height + 1f ? 8f * s : 0f);

        int clicked = -1, doubleClicked = -1;
        canvas.Renderer.PushClip(listR);
        for (int idx = 0; idx < count; idx++)
        {
            float ry = listR.Y + padIn + idx * (rowH + rowGap) - scroll;
            if (ry + rowH < listR.Y || ry > listR.Y + listR.Height) continue;

            var rowR = new UiRect(listR.X + padIn, ry, innerW, rowH);
            bool selected = isSelected(idx);
            var (hovered, _, click, doubleClick, _) = canvas.Input.Interact(KitMotion.Id(rowScope, idx), rowR, null, focusable: true);
            DrawRowFrame(canvas, rowR, selected, hovered, s);
            drawRow(idx, rowR, selected);

            if (click) clicked = idx;
            if (doubleClick) doubleClicked = idx;
        }

        canvas.Renderer.PopClip();
        DrawScrollbar(canvas, scrollId, listR, contentH);
        return (clicked, doubleClicked);
    }

    /// <summary>
    /// A list row's fill and rim: brighter when selected, lighter when hovered.
    /// </summary>
    static void DrawRowFrame(KitCanvas canvas, UiRect rowR, bool selected, bool hovered, float s)
    {
        var t = canvas.Tokens;
        var fill = selected
            ? UiTokens.Rgba(64, 50, 38, 0.88f)
            : hovered
                ? UiTokens.Rgba(44, 35, 28, 0.65f)
                : UiTokens.Rgba(20, 16, 13, 0.48f);
        var rim = selected
            ? t.BrassLight with { W = 0.65f }
            : hovered
                ? t.Main with { W = 0.22f }
                : t.PlateRimSoft;
        canvas.Renderer.Rect(rowR, fill, 4f * s, rim, 1f * s);
    }

    #endregion

    #region Text Inputs

    /// <summary>
    /// Draws a live search input well with magnifying glass glyph, caret, drag selection, and clear (<c>×</c>) button.
    /// Returns the updated query text.
    /// </summary>
    public static string DrawSearchBox(KitCanvas canvas, ulong boxId, ulong clearId, UiRect r, string query, string placeholder, float s)
    {
        var t = canvas.Tokens;
        bool editing = canvas.Input.EditingId == boxId;
        string shown = editing ? canvas.Input.EditBuffer : query;

        canvas.Well(r, 5f);
        if (editing) canvas.Renderer.Rect(r, Vector4.Zero, 5f * s, t.BrassLight with { W = 0.70f }, 1.2f * s);

        // Magnifying glass glyph on left.
        float iconCx = r.X + 13f * s;
        float iconCy = r.Y + r.Height * 0.46f;
        float rad = 4.2f * s;
        var glassCol = editing ? t.PaperLight : t.GreyedBright;
        canvas.Renderer.Rect(new UiRect(iconCx - rad, iconCy - rad, rad * 2f, rad * 2f), Vector4.Zero, rad, glassCol, 1.4f * s);
        canvas.Renderer.Line(new Vector2(iconCx + rad * 0.7f, iconCy + rad * 0.7f),
            new Vector2(iconCx + rad * 1.45f, iconCy + rad * 1.45f), 1.5f * s, glassCol);

        float clearSize = MathF.Min(20f * s, r.Height - 6f * s);
        var clearR = new UiRect(r.X + r.Width - clearSize - 4f * s, r.Y + (r.Height - clearSize) * 0.5f, clearSize, clearSize);
        bool hasText = shown.Length > 0;
        if (hasText)
        {
            var (cHov, _, cClick, _, _) = canvas.Input.Interact(clearId, clearR, null, focusable: false);
            canvas.Renderer.Rect(clearR, cHov ? t.BadBright with { W = 0.25f } : UiTokens.Rgba(30, 24, 21, 0.85f),
                4f * s, cHov ? t.BadBright with { W = 0.70f } : t.PlateRimSoft, 1f * s);
            DrawCrossGlyph(canvas.Renderer, clearR, 3.6f * s, 1.4f * s, cHov ? t.PaperLight : t.Main);
            if (cClick)
            {
                if (editing) canvas.Input.CancelEdit();
                return "";
            }
        }

        var fieldR = new UiRect(r.X + 25f * s, r.Y, r.Width - 29f * s - (hasText ? clearSize + 6f * s : 0f), r.Height);
        return DrawInlineFieldBody(canvas, boxId, fieldR, shown, placeholder, 12.5f, s);
    }

    /// <summary>
    /// Draws a standalone single-line text input box (e.g. for folder naming or delete confirmation), returning the live buffer value; a
    /// <paramref name="masked"/> one (a password) shows a star for each character.
    /// </summary>
    public static string DrawTextInput(KitCanvas canvas, ulong boxId, UiRect r, string value, string placeholder, float s, float fontSize = 13f,
        bool masked = false)
    {
        var t = canvas.Tokens;
        bool editing = canvas.Input.EditingId == boxId;
        string shown = editing ? canvas.Input.EditBuffer : value;

        canvas.Well(r, 5f);
        if (editing) canvas.Renderer.Rect(r, Vector4.Zero, 5f * s, t.BrassLight with { W = 0.78f }, 1.4f * s);

        var fieldR = new UiRect(r.X + 8f * s, r.Y, MathF.Max(10f, r.Width - 16f * s), r.Height);
        return DrawInlineFieldBody(canvas, boxId, fieldR, shown, placeholder, fontSize, s, masked);
    }

    /// <summary>
    /// Renders text, selection highlight, caret, and pointer hit-testing for an inline <see cref="KitInput"/> text field; a <paramref name="masked"/>
    /// one draws and measures a star per character.
    /// </summary>
    static string DrawInlineFieldBody(KitCanvas canvas, ulong boxId, UiRect fieldR, string shown, string placeholder, float fontSize, float s,
        bool masked = false)
    {
        var t = canvas.Tokens;
        bool editing = canvas.Input.EditingId == boxId;
        float px = fontSize * s;
        float lh = canvas.Renderer.LineHeight(px);
        float textX = fieldR.X + 2f * s;
        float textY = fieldR.Y + (fieldR.Height - lh) * 0.5f;

        string Display(string text) => masked ? new string('*', text.Length) : text;

        var (hov, _, _, dbl, _) = canvas.Input.Interact(boxId, fieldR, null, focusable: true, silent: true);
        if (editing)
        {
            canvas.Input.SetEditRect(fieldR);
            if (dbl)
            {
                canvas.Input.SelectEditWord(canvas.Renderer.HitCharIndex(Display(shown), px, canvas.Input.Pointer.X - textX));
            }
            else if (canvas.Input.LeftJustPressed && fieldR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
            {
                int idx = canvas.Renderer.HitCharIndex(Display(shown), px, canvas.Input.Pointer.X - textX);
                canvas.Input.PlaceEditCaret(idx, canvas.Input.ShiftHeld, startDrag: true);
            }
            else if (canvas.Input.EditDragging && canvas.Input.LeftDown)
            {
                int idx = canvas.Renderer.HitCharIndex(Display(shown), px, canvas.Input.Pointer.X - textX);
                canvas.Input.PlaceEditCaret(idx, extend: true);
            }
        }
        else if (canvas.Input.LeftJustPressed && !canvas.Input.BlockedByWindow && fieldR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
        {
            canvas.Input.BeginEdit(boxId, shown, fieldR);
            int idx = canvas.Renderer.HitCharIndex(Display(shown), px, canvas.Input.Pointer.X - textX);
            if (dbl) canvas.Input.SelectEditWord(idx);
            else canvas.Input.PlaceEditCaret(idx, extend: false, startDrag: true);
            editing = true;
            shown = canvas.Input.EditBuffer;
        }

        if (hov && !editing) canvas.Renderer.Rect(fieldR, t.Main with { W = 0.05f }, 4f * s);

        canvas.Renderer.PushClip(fieldR);
        if (editing)
        {
            if (canvas.Input.EditSelectionLength > 0)
            {
                float s0 = canvas.Renderer.MeasureText(Display(shown)[..canvas.Input.EditSelectionStart], px);
                float s1 = canvas.Renderer.MeasureText(Display(shown)[..(canvas.Input.EditSelectionStart + canvas.Input.EditSelectionLength)], px);
                canvas.Renderer.Rect(new UiRect(textX + s0, textY, MathF.Max(1f, s1 - s0), lh), t.Brass with { W = 0.55f }, 2f * s);
            }

            if (shown.Length > 0)
                canvas.Renderer.DrawText(Display(shown), textX, textY, px, t.PaperLight);
            else
                canvas.Renderer.DrawText(placeholder, textX, textY, px, t.GreyedBright with { W = 0.55f });

            if (((int)(canvas.Motion.Time * 2f) & 1) == 0)
            {
                float caretX = textX + canvas.Renderer.MeasureText(Display(shown)[..canvas.Input.EditCaret], px);
                canvas.Renderer.Rect(new UiRect(caretX, textY, 1.5f * s, lh), t.PaperLight);
            }
        }
        else if (shown.Length > 0)
        {
            canvas.Renderer.DrawText(Display(shown), textX, textY, px, t.PaperLight);
        }
        else
        {
            canvas.Renderer.DrawText(placeholder, textX, textY, px, t.GreyedBright with { W = 0.60f });
        }

        canvas.Renderer.PopClip();
        return editing ? canvas.Input.EditBuffer : shown;
    }

    #endregion

    #region Checkbox Visual

    /// <summary>
    /// Draws a checkbox visual (using the game's <c>TickBoxSkin</c> when loaded, else a crisp recessed box with brass check mark) without
    /// registering its own hit target (for checkboxes embedded inside clickable rows).
    /// </summary>
    public static void DrawCheckboxVisual(KitCanvas canvas, UiRect r, bool isChecked, bool hovered, float s, bool disabled = false)
    {
        var atlas = canvas.Renderer.Atlas;
        var region = isChecked ? atlas.TickOn : atlas.TickOff;
        float bright = disabled ? 0.45f : (hovered ? 1.15f : 1f);
        float alpha = disabled ? 0.50f : 1f;
        if (atlas.HasAtlas && region.Valid)
        {
            canvas.Renderer.Sprite(region, r, new Vector4(bright, bright, bright, alpha));
            return;
        }

        var t = canvas.Tokens;
        var border = disabled ? t.Greyed : (isChecked ? t.BrassLight : (hovered ? t.PaperLight : t.Main with { W = 0.40f }));
        canvas.Renderer.Rect(r, t.WellFill, 3f * s, border, 1.2f * s);
        if (isChecked)
        {
            float pad = 4f * s;
            canvas.Renderer.Rect(new UiRect(r.X + pad, r.Y + pad, MathF.Max(2f, r.Width - pad * 2f), MathF.Max(2f, r.Height - pad * 2f)),
                disabled ? t.Greyed : t.BrassLight, 1.5f * s);
        }
    }

    #endregion
}
