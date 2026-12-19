using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The Building / World-Object mode of the native Meitou inspector dock (<see cref="InspectorDock"/> draws the character mode): the selected
/// building's panel of the original (docs/game/ui-screens.md "Selected building"). A name, owner, and status header on parchment, the left column's
/// scrollable state and stats lines with labelled line buttons (Open to public, For sale, priorities, furnace) and scrollable action buttons
/// (Dismantle, pause, upgrade, doors, locks, switches, mod buttons) below, and the right column's scrollable condition bars and extended lines.
/// </summary>
internal sealed class BuildingInspector
{
    /// <summary>
    /// Logical heights of a line, a line carrying a button, and an action button; the gap between action buttons.
    /// </summary>
    const float LineHeight = 15.5f, ButtonLineHeight = 20f, ActionHeight = 22f, ActionGap = 4f;

    /// <summary>
    /// The logical width of the rename pencil before the Rename button's caption.
    /// </summary>
    const float PencilWidth = 16f;

    /// <summary>
    /// Logical horizontal padding on each side of a column; scrollbars sit in the right gutter so they never overlap rows, buttons or bar values.
    /// </summary>
    const float ColumnPadX = 12f;

    /// <summary>
    /// The lines of the panel being drawn that stand as rows of the left column, and the bare action buttons under them.
    /// </summary>
    readonly List<PlayerInterface.HudLine> _rows = new(12), _actions = new(8);

    /// <summary>
    /// Row pairings of <see cref="_actions"/> indices for the current frame (<c>Second == -1</c> for a full-width button).
    /// </summary>
    readonly List<(int First, int Second)> _actionRows = new(8);

    /// <summary>
    /// Draws the panel of <paramref name="focus"/> over the header card <paramref name="headR"/> and the body plate <paramref name="bodyR"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus, UiRect headR, UiRect bodyR, float s,
        Action<UiRect, bool>? drawModSections)
    {
        var (nameLine, stateLines, statsLines, status, bad, extended) = player.BuildingSelection.BuildingLines(focus);
        var modButtons = player.BuildingSelection.ModButtons.Lines(focus);
        DrawHeader(canvas, player, focus, nameLine, status, bad, headR, s);

        canvas.Plate(bodyR, tileOffset: new Vector2(-280f, -270f));
        float leftW = InspectorDock.LeftColumnWidth * s;
        canvas.Renderer.Rect(new UiRect(bodyR.X + leftW, bodyR.Y + 1f, 1f, bodyR.Height - 2f), canvas.Tokens.PlateRim);

        _rows.Clear();
        _actions.Clear();
        SortLines(stateLines);
        SortLines(statsLines);
        SortLines(modButtons);

        float padX = ColumnPadX * s;
        var leftR = new UiRect(bodyR.X + padX, bodyR.Y + 8f * s, leftW - padX * 2f, bodyR.Height - 16f * s);
        DrawLeftColumn(canvas, player, leftR, s);

        var rightR = new UiRect(bodyR.X + leftW + padX, bodyR.Y + 9f * s, bodyR.Width - leftW - padX * 2f, bodyR.Height - 18f * s);
        DrawRightColumn(canvas, player, focus, extended, rightR, s, drawModSections);
    }

    /// <summary>
    /// The header: the building's name and owner faction on parchment and its status word at the right (with its status tooltip), as the
    /// character header.
    /// </summary>
    static void DrawHeader(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus,
        PlayerInterface.HudLine nameLine, string status, bool bad, UiRect headR, float s)
    {
        string shownStatus = string.IsNullOrEmpty(status) ? "" : Loc.Tr(status);
        string? subtitle = string.IsNullOrEmpty(nameLine.Value) ? null : Loc.Tr(nameLine.Value);
        string? rawTip = string.IsNullOrEmpty(shownStatus)
            ? null
            : TooltipRuntime.BuildingStatusTip(status, player.BuildingSelection.PanelMachine(focus));
        InspectorDock.DrawHeaderCard(canvas, headR, s, Loc.Tr(nameLine.Label), subtitle, shownStatus, bad,
            rawTip is null ? null : Loc.Tr(rawTip));
    }

    /// <summary>
    /// Appends <paramref name="lines"/> into <see cref="_rows"/> (plain lines and labelled buttons) or <see cref="_actions"/> (bare buttons).
    /// </summary>
    void SortLines(PlayerInterface.HudLine[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!string.IsNullOrEmpty(line.Action) && line.Label.Length == 0) _actions.Add(line);
            else _rows.Add(line);
        }
    }

    /// <summary>
    /// Splits <paramref name="leftR"/> between the scrollable state/stats rows and the scrollable action button grid beneath them.
    /// </summary>
    void DrawLeftColumn(KitCanvas canvas, PlayerInterface player, UiRect leftR, float s)
    {
        float rowsContentH = 0f;
        for (int i = 0; i < _rows.Count; i++) rowsContentH += RowHeight(_rows[i]) * s;

        float buttonH = ActionHeight * s, gap = ActionGap * s;
        float halfW = (leftR.Width - gap) * 0.5f;
        LayoutActionRows(canvas, halfW, s);
        float actionsContentH = _actionRows.Count > 0 ? _actionRows.Count * buttonH + (_actionRows.Count - 1) * gap : 0f;

        bool hasDivider = _rows.Count > 0 && _actionRows.Count > 0;
        var (rowsH, actionsH) = SplitColumnHeights(leftR.Height - (hasDivider ? 7f * s : 0f), rowsContentH, actionsContentH,
            LineHeight * 2f * s, buttonH);

        float y = leftR.Y;
        if (_rows.Count > 0 && rowsH > 0f)
        {
            DrawRows(canvas, player, new UiRect(leftR.X, y, leftR.Width, rowsH), rowsContentH, s);
            y += rowsH;
        }

        if (hasDivider)
        {
            y += 3f * s;
            canvas.Rule(leftR.X, y, leftR.Width);
            y += 4f * s;
        }

        if (_actionRows.Count > 0 && actionsH > 0f)
            DrawActionGrid(canvas, player, new UiRect(leftR.X, y, leftR.Width, actionsH), actionsContentH, halfW, buttonH, gap, s);
    }

    /// <summary>
    /// Computes the vertical split between the upper rows area and lower action buttons area inside <paramref name="usableH"/>.
    /// </summary>
    static (float RowsH, float ActionsH) SplitColumnHeights(float usableH, float rowsContentH, float actionsContentH, float minRowsH,
        float minActionH)
    {
        usableH = MathF.Max(0f, usableH);
        if (actionsContentH <= 0f) return (usableH, 0f);
        if (rowsContentH <= 0f) return (0f, usableH);
        if (rowsContentH + actionsContentH <= usableH) return (rowsContentH, actionsContentH);

        float maxActions = MathF.Max(usableH * 0.56f, usableH - rowsContentH);
        float actionsH = MathF.Min(actionsContentH, MathF.Max(minActionH, maxActions));
        float rowsH = MathF.Max(MathF.Min(rowsContentH, minRowsH), usableH - actionsH);
        return (rowsH, MathF.Max(0f, usableH - rowsH));
    }

    /// <summary>
    /// Packs <see cref="_actions"/> into <see cref="_actionRows"/> in one pass, pairing two consecutive buttons only when both captions fit in
    /// <paramref name="halfW"/> without truncation.
    /// </summary>
    void LayoutActionRows(KitCanvas canvas, float halfW, float s)
    {
        _actionRows.Clear();
        int i = 0;
        while (i < _actions.Count)
        {
            if (i + 1 < _actions.Count && FitsHalfWidth(canvas, _actions[i], halfW, s) && FitsHalfWidth(canvas, _actions[i + 1], halfW, s))
            {
                _actionRows.Add((i, i + 1));
                i += 2;
            }
            else
            {
                _actionRows.Add((i, -1));
                i++;
            }
        }
    }

    /// <summary>
    /// Draws the bare action buttons inside <paramref name="area"/> from <see cref="_actionRows"/>, scrolling with the wheel when they overflow.
    /// </summary>
    void DrawActionGrid(KitCanvas canvas, PlayerInterface player, UiRect area, float contentH, float halfW, float buttonH, float gap, float s)
    {
        ulong scrollId = KitMotion.Id(0x165u);
        var scrollArea = ScrollRect(area, s);
        float scroll = canvas.Input.Scroll(scrollId, scrollArea, contentH, barPadY: 2f * s, barHitW: ColumnPadX * s);
        bool inArea = BeginClip(canvas, area);

        float y = area.Y - scroll;
        for (int r = 0; r < _actionRows.Count; r++)
        {
            if (y + buttonH >= area.Y && y <= area.Y + area.Height)
            {
                var (first, second) = _actionRows[r];
                if (second >= 0)
                {
                    DrawActionButton(canvas, player, _actions[first], first, new UiRect(area.X, y, halfW, buttonH), s, inArea);
                    DrawActionButton(canvas, player, _actions[second], second, new UiRect(area.X + halfW + gap, y, halfW, buttonH), s, inArea);
                }
                else
                {
                    DrawActionButton(canvas, player, _actions[first], first, new UiRect(area.X, y, area.Width, buttonH), s, inArea);
                }
            }

            y += buttonH + gap;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, scrollArea, contentH, insetRight: 3f, padY: 2f);
    }

    /// <summary>
    /// Draws one bare action button or power/battery switch inside <paramref name="rect"/> with text fitted cleanly to its bounds.
    /// </summary>
    static void DrawActionButton(KitCanvas canvas, PlayerInterface player, PlayerInterface.HudLine line, int index, UiRect rect, float s,
        bool inArea)
    {
        ulong id = KitMotion.Id(0x160u, index);
        string? tip = inArea ? FormatTooltip(line) : null;
        string text = Loc.Tr(line.Value);

        if (line.Switched is { } isOn)
        {
            string caption = canvas.Renderer.FitText(text, MathF.Max(10f, rect.Width - 24f * s), 12f * s, 0.6f * s, uppercase: true);
            bool clicked = canvas.StanceToggle(id, rect, caption, isOn, tooltip: tip);
            Press(canvas, player, line, id, clicked);
            return;
        }

        string fitted = canvas.Renderer.FitText(text, MathF.Max(10f, rect.Width - 10f * s - GlyphWidth(line, s)), 11f * s);
        bool pressed = line.Action == BuildingSelection.RenameAction
            ? PencilButton(canvas, id, rect, fitted, tip, s)
            : canvas.ForgedButton(id, rect, fitted, danger: IsDangerAction(line), fontSize: 11f, uppercase: false, tooltip: tip);
        Press(canvas, player, line, id, pressed);
    }

    /// <summary>
    /// The width a glyph takes before <paramref name="line"/>'s caption: the rename pencil's on the Rename button, else none.
    /// </summary>
    static float GlyphWidth(PlayerInterface.HudLine line, float s) => line.Action == BuildingSelection.RenameAction ? PencilWidth * s : 0f;

    /// <summary>
    /// Draws a forged button with the save menu's rename pencil before its <paramref name="caption"/>, both centred; returns whether it was clicked.
    /// </summary>
    static bool PencilButton(KitCanvas canvas, ulong id, UiRect rect, string caption, string? tip, float s)
    {
        var (clicked, _, _, drawR, ink) = canvas.ForgedButtonFrame(id, rect, tooltip: tip);
        float px = 11f * s;
        float penSz = PencilWidth * s;
        float left = drawR.X + (drawR.Width - penSz - canvas.Renderer.MeasureText(caption, px)) * 0.5f;

        MeitouDialogWidgets.DrawPencilGlyph(canvas, new UiRect(left, drawR.Y + (drawR.Height - penSz) * 0.5f, penSz, penSz), s, ink);
        canvas.Renderer.DrawText(caption, left + penSz, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px, ink);
        return clicked;
    }

    /// <summary>
    /// Whether <paramref name="line"/>'s localized caption fits inside a half-width button cell without truncation.
    /// </summary>
    static bool FitsHalfWidth(KitCanvas canvas, PlayerInterface.HudLine line, float halfW, float s)
    {
        string text = Loc.Tr(line.Value);
        if (line.Switched is not null)
            return canvas.Renderer.MeasureText(text, 12f * s, 0.6f * s, uppercase: true) <= halfW - 24f * s;

        return canvas.Renderer.MeasureText(text, 11f * s) <= halfW - 10f * s - GlyphWidth(line, s);
    }

    /// <summary>
    /// Draws the state and stats rows from the top of <paramref name="area"/>, clipped to it and scrolled with the wheel once they overflow.
    /// </summary>
    void DrawRows(KitCanvas canvas, PlayerInterface player, UiRect area, float contentH, float s)
    {
        ulong scrollId = KitMotion.Id(0x167u);
        var scrollArea = ScrollRect(area, s);
        float scroll = canvas.Input.Scroll(scrollId, scrollArea, contentH, barPadY: 2f * s, barHitW: ColumnPadX * s);
        bool inArea = BeginClip(canvas, area);

        float y = area.Y - scroll;
        for (int i = 0; i < _rows.Count; i++)
        {
            float h = RowHeight(_rows[i]) * s;
            if (y + h >= area.Y && y <= area.Y + area.Height)
                DrawRow(canvas, player, _rows[i], new UiRect(area.X, y, area.Width, h), i, s, inArea);
            y += h;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, scrollArea, contentH, insetRight: 3f, padY: 2f);
    }

    /// <summary>
    /// The logical height of a row: taller when it carries a button.
    /// </summary>
    static float RowHeight(PlayerInterface.HudLine line) => line.Action is null ? LineHeight : ButtonLineHeight;

    /// <summary>
    /// One row: the label with the value at the right, or, for a line with an action, the label with the fitted button at the right.
    /// </summary>
    static void DrawRow(KitCanvas canvas, PlayerInterface player, PlayerInterface.HudLine line, UiRect row, int index, float s, bool inArea)
    {
        string label = HudPanels.WithoutColon(Loc.Tr(line.Label));
        string? tip = inArea ? FormatTooltip(line) : null;
        if (line.Action is null)
        {
            canvas.KeyValueRow(row, label, Loc.Tr(line.Value), InspectorDock.ResolveLineColour(line.ValueColour, canvas.Tokens), 12f, tip);
            return;
        }

        float share = Math.Clamp(line.ButtonWidth, 0.36f, 0.65f);
        float buttonW = MathF.Min(row.Width * 0.65f, MathF.Max(54f * s, row.Width * share));
        float padV = 1f * s;
        var button = new UiRect(row.X + row.Width - buttonW, row.Y + padV, buttonW, MathF.Max(1f, row.Height - padV * 2f));
        canvas.KeyValueRow(row with { Width = MathF.Max(10f, row.Width - buttonW - 6f * s) }, label, "", fontSize: 12f, tooltip: tip);
        ulong id = KitMotion.Id(0x168u, index);
        if (line.DropdownOptions is { Length: > 0 } options)
        {
            var valCol = InspectorDock.ResolveLineColour(line.ValueColour, canvas.Tokens);
            canvas.Dropdown(id, button, options, line.DropdownSelected, picked =>
            {
                const string prefix = "meitou:";
                string action = line.Action!.StartsWith(prefix, StringComparison.Ordinal) ? line.Action[prefix.Length..] : line.Action;
                player.ExecuteUiAction(action, picked.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }, valCol, fontSize: 11f, tooltip: tip);
            return;
        }

        string caption = canvas.Renderer.FitText(Loc.Tr(line.Value), MathF.Max(10f, button.Width - 8f * s), 11f * s);
        bool clicked = canvas.ForgedButton(id, button, caption, selected: line.Switched == true, danger: IsDangerAction(line),
            fontSize: 11f, uppercase: false, tooltip: tip);
        Press(canvas, player, line, id, clicked);
    }

    /// <summary>
    /// Runs the action of the button <paramref name="id"/> as the original's HUD does (<see cref="PlayerInterface.ExecuteUiAction"/>, which the
    /// mod buttons need for their argument too). A storage's priority button goes one level down on a right click or Shift+click, as in the
    /// Faithful UI (<see cref="BuildingSelection.PriorityRightClick"/>).
    /// </summary>
    static void Press(KitCanvas canvas, PlayerInterface player, PlayerInterface.HudLine line, ulong id, bool clicked)
    {
        bool lower = canvas.Input.RightClickedId == id || clicked && canvas.Input.ShiftHeld;
        if (lower && player.BuildingSelection.PriorityRightClick(line.Action!)) return;
        if (!clicked) return;

        const string prefix = "meitou:";
        string action = line.Action!.StartsWith(prefix, StringComparison.Ordinal) ? line.Action[prefix.Length..] : line.Action;
        player.ExecuteUiAction(action, line.Argument ?? "");
    }

    /// <summary>
    /// Draws the right column: scrollable condition, door, crop, power, material, and mod bars, optional extended stats well below them,
    /// and mod building inspector sections.
    /// </summary>
    static void DrawRightColumn(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus,
        PlayerInterface.HudLine[] extended, UiRect rightR, float s, Action<UiRect, bool>? drawModSections)
    {
        float wellH = 0f, wellGap = 0f;
        if (extended.Length > 0)
        {
            wellGap = 6f * s;
            wellH = MathF.Min(extended.Length * 15f * s + 12f * s, rightR.Height * 0.42f);
        }

        var barsArea = new UiRect(rightR.X, rightR.Y, rightR.Width, MathF.Max(0f, rightR.Height - wellH - wellGap));
        DrawBars(canvas, player, player.BuildingSelection.BuildingRows(focus), barsArea, s);

        if (extended.Length > 0 && wellH > 20f * s)
            DrawExtendedLines(canvas, extended, new UiRect(rightR.X, barsArea.Y + barsArea.Height + wellGap, rightR.Width, wellH), s);

        drawModSections?.Invoke(rightR, true);
    }

    /// <summary>
    /// Draws <paramref name="bars"/> inside <paramref name="area"/>, clipped and wheel-scrollable when they overflow.
    /// </summary>
    static void DrawBars(KitCanvas canvas, PlayerInterface player, List<PlayerInterface.MedicalRow> bars, UiRect area, float s)
    {
        float rowH = 18f * s, rowGap = 4f * s;
        float contentH = bars.Count > 0 ? bars.Count * rowH + (bars.Count - 1) * rowGap : 0f;
        ulong scrollId = KitMotion.Id(0x175u);
        var scrollArea = ScrollRect(area, s);
        float scroll = canvas.Input.Scroll(scrollId, scrollArea, contentH, barPadY: 2f * s, barHitW: ColumnPadX * s);
        bool inArea = BeginClip(canvas, area);

        float y = area.Y - scroll;
        float valueW = 42f * s;
        float trackW = MathF.Max(20f, area.Width - valueW - 8f * s);
        for (int i = 0; i < bars.Count; i++)
        {
            if (y + rowH >= area.Y && y <= area.Y + area.Height)
            {
                var spec = InspectorDock.ToSpec(bars[i]);
                if (!inArea) spec = spec with { Tooltip = null };

                var track = new UiRect(area.X, y, trackW, rowH);
                if (bars[i].ModBar is { } k && player.BuildingSelection.ModButtons.Bar(k) is { } mod)
                    track = ModBarControls(canvas, player, k, mod, track, i);

                var value = new UiRect(area.X + trackW + 8f * s, y, valueW, rowH);
                // Keyed by the row's name too: completion, a door or a mod changes which row sits at an index (BuildingSelection.BuildingRows).
                canvas.MedicalBar(KitMotion.Id(0x170u, i, bars[i].Name.GetHashCode(StringComparison.Ordinal)), track, value, spec, cleanStyle: true);
            }

            y += rowH + rowGap;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, scrollArea, contentH, insetRight: 3f, padY: 2f);
    }

    /// <summary>
    /// Extends a column scroll area into its right padding gutter so the scrollbar draws and hit-tests beside the content rather than over it.
    /// </summary>
    static UiRect ScrollRect(UiRect area, float s) => area with { Width = area.Width + ColumnPadX * s };

    /// <summary>
    /// A mod's bar's controls (<see cref="UiBuildingRow.Press"/>, <see cref="UiBuildingRow.Step"/>): square - and + buttons at the track's
    /// right end and the rest of the track a click target. Returns the track left for the bar.
    /// </summary>
    static UiRect ModBarControls(KitCanvas canvas, PlayerInterface player, int k, UiBuildingRow mod, UiRect track, int i)
    {
        if (mod.Step is not null)
        {
            float side = track.Height;
            track = track with { Width = Math.Max(0, track.Width - 2 * (side + 2)) };
            var minus = new UiRect(track.X + track.Width + 2, track.Y, side, side);
            var plus = minus with { X = minus.X + side + 2 };
            if (canvas.PaperButton(KitMotion.Id(0x171u, i), minus, "-", uppercase: false)) PressBar(player, k, -1);
            if (canvas.PaperButton(KitMotion.Id(0x172u, i), plus, "+", uppercase: false)) PressBar(player, k, 1);
        }

        if (mod.Press is not null && canvas.Input.Interact(KitMotion.Id(0x173u, i), track, mod.Tooltip).Clicked) PressBar(player, k, 0);

        return track;
    }

    /// <summary>
    /// Runs a mod's bar's click (<paramref name="step"/> 0) or its - or + button through the interface action, as the classic panel does.
    /// </summary>
    static void PressBar(PlayerInterface player, int k, int step) =>
        player.ExecuteUiAction(BuildingModButtons.BarAction, BuildingModButtons.BarArgument(k, step));

    /// <summary>
    /// Draws the extended lines (such as turret workers and efficiency) in a scrollable well under the bars.
    /// </summary>
    static void DrawExtendedLines(KitCanvas canvas, PlayerInterface.HudLine[] extended, UiRect wellR, float s)
    {
        canvas.Well(wellR);
        var inner = new UiRect(wellR.X + 8f * s, wellR.Y + 5f * s, wellR.Width - 16f * s, wellR.Height - 10f * s);
        float rowH = 15f * s;
        float contentH = extended.Length * rowH;
        ulong scrollId = KitMotion.Id(0x178u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: inner.Height, barPadY: 4f * s, barHitW: 12f * s);
        bool inWell = BeginClip(canvas, inner);

        float y = inner.Y - scroll;
        for (int i = 0; i < extended.Length; i++)
        {
            if (y + rowH >= inner.Y && y <= inner.Y + inner.Height)
            {
                var line = extended[i];
                canvas.KeyValueRow(new UiRect(inner.X, y, inner.Width, rowH), HudPanels.WithoutColon(Loc.Tr(line.Label)),
                    Loc.Tr(line.Value), InspectorDock.ResolveLineColour(line.ValueColour, canvas.Tokens), 11.5f,
                    inWell ? FormatTooltip(line) : null);
            }

            y += rowH;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, inner.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Begins a clipped scroll region (the kit keeps its widgets from taking the pointer outside it, <see cref="KitInput.PointerIn"/>); whether
    /// the pointer hovers it, so tooltips are built only then. The caller pops the clip.
    /// </summary>
    static bool BeginClip(KitCanvas canvas, UiRect area)
    {
        bool inArea = canvas.Input.Hovers(area);
        canvas.Renderer.PushClip(area);
        return inArea;
    }

    /// <summary>
    /// Formats and localises a building <see cref="PlayerInterface.HudLine"/> tooltip and its structured rows.
    /// </summary>
    static string? FormatTooltip(PlayerInterface.HudLine line) =>
        InspectorDock.FormatTooltip(string.IsNullOrEmpty(line.Tooltip) ? null : Loc.Tr(line.Tooltip), line.TooltipRows);

    /// <summary>
    /// Whether a building button should use danger styling (dismantle, or any line coloured bad/bad-bright such as Locked, Private, or Forbidden).
    /// </summary>
    static bool IsDangerAction(PlayerInterface.HudLine line) =>
        line.Action!.Contains("dismantle", StringComparison.OrdinalIgnoreCase)
        || line.ValueColour == PlayerInterface.BadBrightColour
        || line.ValueColour == PlayerInterface.BadColour;
}
