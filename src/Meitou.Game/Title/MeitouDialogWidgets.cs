using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Shared Meitou UI kit widgets and option explanations used by <see cref="MeitouNewGameDialog"/> and <see cref="MeitouLoadDialog"/>.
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
    /// <paramref name="r"/>.
    /// </summary>
    public static void DrawScrollbar(KitCanvas canvas, ulong scrollId, UiRect r, float contentH) =>
        canvas.Scrollbar(scrollId, r, contentH, insetRight: 3f, padY: 4f);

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

    #region Advanced Difficulty Settings Panel

    /// <summary>
    /// Returns whether <paramref name="settings"/> differs from the vanilla defaults.
    /// </summary>
    public static bool HasCustomDifficulty(NewGameSettings settings)
    {
        for (int i = 0; i < NewGameSettings.Options.Length; i++)
            if (MathF.Abs(settings[i] - 1f) > 0.001f) return true;

        for (int i = 0; i < NewGameSettings.Ticks.Length; i++)
            if (settings.Ticked(i) != NewGameSettings.Ticks[i].Default) return true;

        return false;
    }

    /// <summary>
    /// Detailed explanation shown in the Meitou New Game and Import dialogs for slider or tick index <paramref name="index"/>
    /// (<c>0..6</c> sliders, <c>7</c> Bandits loot the player, <c>8</c> Easy prospecting).
    /// </summary>
    public static (string Title, string Body) DifficultyHelp(PlayerInterface player, int index)
    {
        int sliders = NewGameSettings.Options.Length;
        if (index >= 0 && index < sliders)
        {
            var opt = NewGameSettings.Options[index];
            string catalog = player.AdvancedOptions.AdvancedHelpCatalog.TextAt(opt.HelpLine);
            string body = !string.IsNullOrWhiteSpace(catalog) ? catalog : SliderFallbackHelp(index);
            return (Loc.Tr(opt.Label), body);
        }

        if (index == sliders)
        {
            return (Loc.Tr("Bandits loot the player"),
                Loc.Tr("When enabled, hostile and bandit NPCs can loot your downed living characters: they steal food from inventory and backpacks and, if unarmed, take one weapon from hip or back. They never steal Cats (money) or strip armour from living player characters. When disabled, NPCs leave downed living player characters untouched. Dead characters and police confiscation of stolen goods are unaffected."));
        }

        if (index == sliders + 1)
        {
            return (Loc.Tr("Easy prospecting"),
                Loc.Tr("Legacy option from original Kenshi kept for save compatibility. It has no gameplay effect in either original Kenshi (1.0.68) or Meitou."));
        }

        return (Loc.Tr("World & difficulty settings"),
            Loc.Tr("Hover any setting above to see a detailed explanation of what it changes in the world."));
    }

    /// <summary>
    /// Concise 1-line summary badge shown inline under each difficulty checkbox so players immediately see what it does.
    /// </summary>
    public static string TickShortSummary(int tickIndex) => tickIndex switch
    {
        0 => Loc.Tr("Steals food and weapons; never Cats or living armour"),
        1 => Loc.Tr("Legacy option with no gameplay effect"),
        _ => "",
    };

    /// <summary>
    /// Fallback explanations for the 7 difficulty sliders when the game's gettext template lacks a line.
    /// </summary>
    static string SliderFallbackHelp(int index) => index switch
    {
        0 => Loc.Tr("Multiplies how long characters take to get hungry. Higher values mean slower hunger drain."),
        1 => Loc.Tr("Multiplies bleeding rate and wound degeneration. Does not change starvation speed."),
        2 => Loc.Tr("Multiplies all combat damage dealt across the world and scales combat XP accordingly."),
        3 => Loc.Tr("Multiplies the speed of crafting and production machines."),
        4 => Loc.Tr("Multiplies the speed at which research technologies complete."),
        5 => Loc.Tr("Multiplies the construction speed of buildings and furniture."),
        6 => Loc.Tr("Multiplies the number of wildlife and bandit nests spawned in each region."),
        _ => "",
    };

    /// <summary>
    /// Draws the shared always-visible Advanced / World Difficulty Settings block inside <paramref name="r"/>:
    /// a header with Reset Defaults button, a clean two-column grid of the 7 sliders, both checkboxes with inline summary hints,
    /// and a recessed detailed explanation box underneath.
    /// </summary>
    public static void DrawDifficultyPanel(
        KitCanvas canvas,
        PlayerInterface player,
        UiRect r,
        ulong idPrefix,
        ref int hoveredOption,
        bool twoColumnSliders,
        float s)
    {
        var t = canvas.Tokens;
        var adv = player.AdvancedOptions;
        var settings = adv.NewGameOptions;
        int sliderCount = NewGameSettings.Options.Length;

        // Section header + Reset defaults button.
        float headH = 22f * s;
        float headingPx = 11.5f * s;
        canvas.Renderer.DrawText(Loc.Tr("Advanced settings"), r.X, r.Y + (headH - canvas.Renderer.LineHeight(headingPx)) * 0.5f,
            headingPx, t.BrassLight, 0.8f * s, uppercase: true);

        bool custom = HasCustomDifficulty(settings);
        float resetW = 110f * s;
        var resetR = new UiRect(r.X + r.Width - resetW, r.Y, resetW, headH);
        if (canvas.ForgedButton(idPrefix ^ 0x100UL, resetR, Loc.Tr("Reset defaults"), disabled: !custom, fontSize: 10.5f, uppercase: true))
            adv.NewGameOptions = new NewGameSettings();

        float curY = r.Y + headH + 5f * s;
        canvas.Rule(r.X, curY, r.Width, soft: true);
        curY += 6f * s;

        // Sliders grid (2 columns in New Game wide view, or 1 compact column in narrower Import modal).
        float rowH = 27f * s;
        float rowGap = 3f * s;
        float colGap = 12f * s;
        int leftRows = twoColumnSliders ? 4 : sliderCount;
        float colW = twoColumnSliders ? (r.Width - colGap) * 0.5f : r.Width;

        for (int i = 0; i < sliderCount; i++)
        {
            var opt = NewGameSettings.Options[i];
            int col = twoColumnSliders && i >= leftRows ? 1 : 0;
            int row = twoColumnSliders && i >= leftRows ? i - leftRows : i;
            float x = r.X + col * (colW + colGap);
            float y = curY + row * (rowH + rowGap);
            var rowR = new UiRect(x, y, colW, rowH);

            if (canvas.Input.Hovers(rowR)) hoveredOption = i;

            DrawSliderRow(canvas, adv, i, opt, rowR, idPrefix ^ ((ulong)(i + 1) * 0x1000UL), hoveredOption == i, s);
        }

        curY += leftRows * (rowH + rowGap) + 4f * s;

        // Two checkboxes side by side (Bandits loot the player + Easy prospecting) with inline summary tags.
        float tickH = 38f * s;
        float tickColW = (r.Width - colGap) * 0.5f;
        for (int i = 0; i < NewGameSettings.Ticks.Length; i++)
        {
            var tick = NewGameSettings.Ticks[i];
            var tickR = new UiRect(r.X + i * (tickColW + colGap), curY, tickColW, tickH);
            int optIdx = sliderCount + i;
            bool isHovered = canvas.Input.Hovers(tickR);
            if (isHovered) hoveredOption = optIdx;

            bool isChecked = adv.NewGameOptions.Ticked(i);
            var cardFill = isHovered || hoveredOption == optIdx
                ? UiTokens.Rgba(44, 35, 29, 0.72f)
                : UiTokens.Rgba(16, 12, 10, 0.52f);
            var cardRim = hoveredOption == optIdx ? t.BrassLight with { W = 0.45f } : t.PlateRimSoft;
            canvas.Renderer.Rect(tickR, cardFill, 4f * s, cardRim, 1f * s);

            float boxSz = 17f * s;
            var boxR = new UiRect(tickR.X + 8f * s, tickR.Y + (tickR.Height - boxSz) * 0.5f, boxSz, boxSz);
            ulong rowId = idPrefix ^ ((ulong)(i + 1) * 0x7000UL);
            var (_, _, clicked, _, _) = canvas.Input.Interact(rowId, tickR, null, focusable: true);
            DrawCheckboxVisual(canvas, boxR, isChecked, isHovered, s);
            if (clicked)
            {
                adv.NewGameOptions = adv.NewGameOptions.SetTick(i, !isChecked);
                hoveredOption = optIdx;
            }

            float textX = boxR.X + boxSz + 8f * s;
            float textW = MathF.Max(20f, tickR.X + tickR.Width - textX - 8f * s);
            float titlePx = 11.5f * s;
            float subPx = 10f * s;
            string fittedTitle = canvas.Renderer.FitText(Loc.Tr(tick.Label), textW, titlePx);
            string fittedSub = canvas.Renderer.FitText(TickShortSummary(i), textW, subPx);
            canvas.Renderer.DrawText(fittedTitle, textX, tickR.Y + 4f * s, titlePx, isChecked ? t.PaperLight : t.Main);
            canvas.Renderer.DrawText(fittedSub, textX, tickR.Y + 20f * s, subPx, t.GreyedBright);
        }

        curY += tickH + 6f * s;

        // Detailed Help Explanation Box filling the remaining height of the difficulty section.
        float helpH = MathF.Max(58f * s, r.Y + r.Height - curY);
        var helpR = new UiRect(r.X, curY, r.Width, helpH);
        DrawHelpBox(canvas, player, helpR, idPrefix ^ 0x9999UL, hoveredOption, s);
    }

    /// <summary>
    /// Draws a single difficulty slider row: the label, then the Meitou slider control (<see cref="KitCanvas.SteppedSlider"/>) in steps of 0.05,
    /// notched at the default 1x, its value lit when changed from that.
    /// </summary>
    static void DrawSliderRow(KitCanvas canvas, AdvancedOptions adv, int index, NewGameSettings.Option opt, UiRect r, ulong id, bool focused, float s)
    {
        var t = canvas.Tokens;
        if (focused) canvas.Renderer.Rect(r, UiTokens.Rgba(40, 32, 26, 0.36f), 4f * s);

        float labelW = MathF.Min(r.Width * 0.44f, 172f * s);
        float lblPx = 12f * s;
        string fitted = canvas.Renderer.FitText(Loc.Tr(opt.Label), labelW - 6f * s, lblPx);
        canvas.Renderer.DrawText(fitted, r.X + 4f * s, r.Y + (r.Height - canvas.Renderer.LineHeight(lblPx)) * 0.5f,
            lblPx, focused ? t.PaperLight : t.Main);

        float val = adv.NewGameOptions[index];
        bool modified = MathF.Abs(val - 1f) > 0.001f;
        var controlR = new UiRect(r.X + labelW, r.Y, r.Width - labelW - 2f * s, r.Height);
        float next = canvas.SteppedSlider(id, controlR, val, opt.Min, opt.Max, 0.05f, FormatMultiplier, mid: 1f,
            valueInk: modified ? t.BrassLight : t.PaperLight, valueWidth: 46f);
        if (MathF.Abs(next - val) > 0.001f)
            adv.NewGameOptions = adv.NewGameOptions.Set(index, next);
    }

    /// <summary>
    /// A difficulty multiplier as its value box shows it (<c>1.25x</c>).
    /// </summary>
    static string FormatMultiplier(float value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "x";

    /// <summary>
    /// Draws a scrollable recessed help explanation box with a warm brass left accent rule.
    /// </summary>
    static void DrawHelpBox(KitCanvas canvas, PlayerInterface player, UiRect r, ulong scrollId, int hoveredOption, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);
        canvas.Renderer.Rect(new UiRect(r.X + 1f * s, r.Y + 4f * s, 2.5f * s, MathF.Max(4f, r.Height - 8f * s)),
            t.BrassLight with { W = 0.72f }, 1.2f * s);

        var (title, body) = DifficultyHelp(player, hoveredOption);
        float padX = 11f * s, padY = 7f * s;
        float titlePx = 11.5f * s;
        float bodyPx = 11.5f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        canvas.Renderer.DrawText(title, r.X + padX, r.Y + padY, titlePx, t.BrassLight, 0.4f * s, uppercase: true);

        var bodyR = new UiRect(r.X + padX, r.Y + padY + titleH + 3f * s, MathF.Max(20f, r.Width - padX - 10f * s),
            MathF.Max(16f, r.Height - padY * 2f - titleH - 3f * s));
        var lines = canvas.Renderer.WrapText(body, bodyR.Width - 8f * s, bodyPx);
        float lineStep = canvas.Renderer.LineHeight(bodyPx) + 1.5f * s;
        float contentH = lines.Count * lineStep;
        float scroll = canvas.Input.Scroll(scrollId, bodyR, contentH, 22f * s, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(bodyR);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = bodyR.Y + i * lineStep - scroll;
            if (ly + lineStep < bodyR.Y || ly > bodyR.Y + bodyR.Height) continue;
            canvas.Renderer.DrawText(lines[i], bodyR.X, ly, bodyPx, t.Main);
        }

        canvas.Renderer.PopClip();
        DrawScrollbar(canvas, scrollId, bodyR, contentH);
    }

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
