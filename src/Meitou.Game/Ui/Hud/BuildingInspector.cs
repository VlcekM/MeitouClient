using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The Building / World-Object mode of the native Meitou inspector dock (<see cref="InspectorDock"/> draws the character mode): the selected
/// building's panel of the original (docs/game/ui-screens.md "Selected building"). A name and status header on parchment, the left column's state and stats
/// lines with the line buttons (Open to public, For sale, doors, locks) and the code mods' buttons (one across each row, after the lines, scrolled
/// with them), the game's own action buttons (Dismantle, pause, upgrade) below, the right column's condition bars and extended lines.
/// </summary>
internal sealed class BuildingInspector
{
    /// <summary>
    /// The most action buttons the left column holds (two a row).
    /// </summary>
    const int MaxActionButtons = 6;

    /// <summary>
    /// Logical heights of a line, a line carrying a button, and an action button; the gap between action buttons.
    /// </summary>
    const float LineHeight = 15f, ButtonLineHeight = 18f, ActionHeight = 24f, ActionGap = 5f;

    /// <summary>
    /// The lines of the panel being drawn that stand as rows of the left column, and the action buttons of the grid under them.
    /// </summary>
    readonly List<PlayerInterface.HudLine> _rows = new(12), _actions = new(MaxActionButtons);

    /// <summary>
    /// Draws the panel of <paramref name="focus"/> over the header card <paramref name="headR"/> and the body plate <paramref name="bodyR"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus, UiRect headR, UiRect bodyR, float s,
        Action<UiRect, bool>? drawModSections)
    {
        var (nameLine, stateLines, statsLines, status, bad, extended) = player.BuildingSelection.BuildingLines(focus);
        DrawHeader(canvas, nameLine.Label, status, bad, headR, s);

        canvas.Plate(bodyR, tileOffset: new Vector2(-280f, -270f));
        float leftW = InspectorDock.LeftColumnWidth * s;
        canvas.Renderer.Rect(new UiRect(bodyR.X + leftW, bodyR.Y + 1f, 1f, bodyR.Height - 2f), canvas.Tokens.PlateRim);

        SortLines(stateLines.Concat(statsLines).Concat(player.BuildingSelection.ModButtons.Lines(focus)), _rows, _actions);
        var leftR = new UiRect(bodyR.X + 12f * s, bodyR.Y + 8f * s, leftW - 24f * s, bodyR.Height - 16f * s);
        float gridTop = DrawActionGrid(canvas, player, leftR, s);
        DrawRows(canvas, player, new UiRect(leftR.X, leftR.Y, leftR.Width, gridTop - leftR.Y), s);

        var rightR = new UiRect(bodyR.X + leftW + 12f * s, bodyR.Y + 9f * s, bodyR.Width - leftW - 24f * s, bodyR.Height - 18f * s);
        float barsEnd = DrawConditionBars(canvas, player, focus, rightR, s);
        DrawExtendedLines(canvas, extended, rightR, barsEnd, s);
        drawModSections?.Invoke(rightR, true);
    }

    /// <summary>
    /// The header: the building's name on the parchment and its status word at the right, in ink (bad in the bad colour), as the character header.
    /// </summary>
    static void DrawHeader(KitCanvas canvas, string name, string status, bool bad, UiRect headR, float s)
    {
        canvas.PaperCard(headR);

        float padX = 14f * s;
        string shownStatus = Loc.Tr(status);
        float statusW = string.IsNullOrEmpty(shownStatus) ? 0f : canvas.Renderer.MeasureText(shownStatus, 13f * s);
        string title = canvas.Renderer.FitText(Loc.Tr(name), headR.Width - padX * 2f - statusW - 10f * s, 16f * s);
        canvas.Renderer.DrawText(title, headR.X + padX, headR.Y + (headR.Height - canvas.Renderer.LineHeight(16f * s)) * 0.5f,
            16f * s, canvas.Tokens.Secondary);

        if (statusW <= 0f) return;

        var statusR = new UiRect(headR.X + headR.Width - padX - statusW, headR.Y, statusW, headR.Height);
        canvas.DrawRightText(shownStatus, statusR, 13f * s, bad ? canvas.Tokens.Bad : canvas.Tokens.Title);
    }

    /// <summary>
    /// Splits the panel's lines into <paramref name="rows"/> and <paramref name="actions"/>: a game's button line without a label is an action
    /// button, any other line a row (with its button at the right when it has an action). A code mod's button is a row of its own, so any number of
    /// them, with captions of any length, stack and scroll with the lines rather than crowding the two-column grid
    /// (<see cref="BuildingModButtons.LineAction"/>).
    /// </summary>
    internal static void SortLines(IEnumerable<PlayerInterface.HudLine> lines, List<PlayerInterface.HudLine> rows,
        List<PlayerInterface.HudLine> actions)
    {
        rows.Clear();
        actions.Clear();
        foreach (var line in lines)
        {
            if (!string.IsNullOrEmpty(line.Action) && line.Label.Length == 0 && !IsModButton(line)) actions.Add(line);
            else rows.Add(line);
        }
    }

    /// <summary>
    /// Whether <paramref name="line"/> is a code mod's button (<see cref="BuildingModButtons.Lines"/>).
    /// </summary>
    static bool IsModButton(PlayerInterface.HudLine line) => line.Action == BuildingModButtons.LineAction;

    /// <summary>
    /// Draws the action buttons in a grid of two columns bottom up from the lower edge of <paramref name="leftR"/>; returns the grid's top edge.
    /// </summary>
    float DrawActionGrid(KitCanvas canvas, PlayerInterface player, UiRect leftR, float s)
    {
        int count = Math.Min(_actions.Count, MaxActionButtons);
        if (count == 0) return leftR.Y + leftR.Height;

        int rows = (count + 1) / 2;
        float buttonH = ActionHeight * s, gap = ActionGap * s;
        float top = leftR.Y + leftR.Height - rows * buttonH - (rows - 1) * gap;
        canvas.Rule(leftR.X, top - gap, leftR.Width);

        float buttonW = (leftR.Width - gap) * 0.5f;
        for (int i = 0; i < count; i++)
        {
            var line = _actions[i];
            var rect = new UiRect(leftR.X + i % 2 * (buttonW + gap), top + i / 2 * (buttonH + gap), buttonW, buttonH);
            bool danger = line.Action!.Contains("dismantle", StringComparison.OrdinalIgnoreCase);
            ulong id = KitMotion.Id(0x160u, i);
            bool clicked = canvas.ForgedButton(id, rect, Loc.Tr(line.Value), selected: line.Switched == true, danger: danger, fontSize: 11.5f,
                tooltip: InspectorDock.FormatTooltip(line.Tooltip, line.TooltipRows));
            Press(canvas, player, line, id, clicked);
        }

        return top - gap - 4f * s;
    }

    /// <summary>
    /// Draws the state and stats rows from the top of <paramref name="area"/>, clipped to it and scrolled with the wheel once they overflow.
    /// </summary>
    void DrawRows(KitCanvas canvas, PlayerInterface player, UiRect area, float s)
    {
        float contentH = _rows.Sum(line => RowHeight(line) * s);
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x167u), area, contentH);

        canvas.Renderer.PushClip(area);
        float y = area.Y - scroll;
        for (int i = 0; i < _rows.Count; i++)
        {
            float h = RowHeight(_rows[i]) * s;
            DrawRow(canvas, player, _rows[i], new UiRect(area.X, y, area.Width, h), i);
            y += h;
        }

        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// The logical height of a row: taller when it carries a button, an action button's height and gap for a mod's button.
    /// </summary>
    internal static float RowHeight(PlayerInterface.HudLine line) =>
        IsModButton(line) ? ActionHeight + ActionGap
        : line.Action is null ? LineHeight
        : ButtonLineHeight;

    /// <summary>
    /// One row: the label with the value at the right, or, for a line with an action, the label with the button (its share of the row
    /// <see cref="PlayerInterface.HudLine.ButtonWidth"/>) at the right.
    /// </summary>
    static void DrawRow(KitCanvas canvas, PlayerInterface player, PlayerInterface.HudLine line, UiRect row, int index)
    {
        if (IsModButton(line))
        {
            DrawModButton(canvas, player, line, row, index);
            return;
        }

        string label = Loc.Tr(line.Label).TrimEnd(':');
        if (line.Action is null)
        {
            var colour = line.ValueColour == PlayerInterface.BadColour ? canvas.Tokens.BadBright
                : line.ValueColour == PlayerInterface.GoodColour ? canvas.Tokens.Good
                : canvas.Tokens.PaperLight;
            canvas.KeyValueRow(row, label, Loc.Tr(line.Value), colour, 12.5f, InspectorDock.FormatTooltip(line.Tooltip, line.TooltipRows));
            return;
        }

        string? tip = InspectorDock.FormatTooltip(line.Tooltip, line.TooltipRows);
        float buttonW = row.Width * Math.Clamp(line.ButtonWidth, 0.2f, 0.7f);
        var button = new UiRect(row.X + row.Width - buttonW, row.Y, buttonW, row.Height);
        canvas.KeyValueRow(row with { Width = row.Width - buttonW }, label, "", fontSize: 12.5f, tooltip: tip);
        ulong id = KitMotion.Id(0x168u, index);
        bool clicked = canvas.ForgedButton(id, button, Loc.Tr(line.Value), selected: line.Switched == true, fontSize: 11f, uppercase: false,
            tooltip: tip);
        Press(canvas, player, line, id, clicked);
    }

    /// <summary>
    /// A mod's button row: the button across the row, as tall as an action button, under a gap.
    /// </summary>
    static void DrawModButton(KitCanvas canvas, PlayerInterface player, PlayerInterface.HudLine line, UiRect row, int index)
    {
        float gap = row.Height * ActionGap / (ActionHeight + ActionGap);
        var button = new UiRect(row.X, row.Y + gap, row.Width, row.Height - gap);
        ulong id = KitMotion.Id(0x168u, index);
        float scale = canvas.Scale;
        string caption = canvas.Renderer.FitText(Loc.Tr(line.Value), button.Width - 12f * scale, 11.5f * scale, 0.6f * scale,
            uppercase: true);
        bool clicked = canvas.ForgedButton(id, button, caption, fontSize: 11.5f,
            tooltip: InspectorDock.FormatTooltip(line.Tooltip, line.TooltipRows));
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
    /// Draws the condition, crop, power and mod bars down the right column; returns the first free Y below them.
    /// </summary>
    static float DrawConditionBars(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus, UiRect rightR, float s)
    {
        var bars = player.BuildingSelection.BuildingRows(focus);
        float valueW = 36f * s;
        float trackW = rightR.Width - valueW - 8f * s;
        float y = rightR.Y;
        for (int i = 0; i < bars.Count && y + 20f * s <= rightR.Y + rightR.Height - 36f * s; i++)
        {
            canvas.MedicalBar(KitMotion.Id(0x170u, i), new UiRect(rightR.X, y, trackW, 18f * s),
                new UiRect(rightR.X + trackW + 8f * s, y, valueW, 18f * s), InspectorDock.ToSpec(bars[i]), cleanStyle: true);
            y += 22f * s;
        }

        return y;
    }

    /// <summary>
    /// Draws the extended lines (production, power, efficiency) in a well under the bars, as many as it holds.
    /// </summary>
    static void DrawExtendedLines(KitCanvas canvas, PlayerInterface.HudLine[] extended, UiRect rightR, float barsEnd, float s)
    {
        float wellH = MathF.Max(0f, rightR.Y + rightR.Height - barsEnd - 4f * s);
        if (wellH <= 24f * s || extended.Length == 0) return;

        var wellR = new UiRect(rightR.X, barsEnd + 2f * s, rightR.Width, wellH);
        canvas.Well(wellR);

        float y = wellR.Y + 6f * s;
        for (int i = 0; i < extended.Length && y + 14f * s <= wellR.Y + wellR.Height - 4f * s; i++)
        {
            canvas.KeyValueRow(new UiRect(wellR.X + 8f * s, y, wellR.Width - 16f * s, 14f * s), Loc.Tr(extended[i].Label).TrimEnd(':'),
                Loc.Tr(extended[i].Value), fontSize: 11.5f,
                tooltip: InspectorDock.FormatTooltip(extended[i].Tooltip, extended[i].TooltipRows));
            y += 14.5f * s;
        }
    }
}
