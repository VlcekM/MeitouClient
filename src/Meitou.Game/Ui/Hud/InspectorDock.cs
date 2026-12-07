using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Bottom-left native Meitou HUD Inspector dock (<c>428 x 248</c> logical units).
/// Renders Character mode (bounty/status badge, expandable Stats &amp; Vitals drawer, parchment header with optional katana ornament,
/// left state/stats with two-lane deltas and 2px XP hairlines, right Rib Cage or Clean Bars medical rows) and Building / World-Object mode.
/// Tracks its live top edge so <see cref="PlayerInterface.OwnWindowAnchor"/> keeps building windows cleanly docked above it.
/// </summary>
internal sealed class InspectorDock
{
    #region Constants & Fields

    /// <summary>
    /// Logical width of the inspector dock.
    /// </summary>
    public const float LogicalWidth = 428f;

    /// <summary>
    /// Logical height of the inspector dock when the Stats &amp; Vitals drawer is collapsed (<c>38 + 6 + 204</c>).
    /// </summary>
    public const float LogicalHeight = 248f;

    /// <summary>
    /// Logical height of the parchment header card.
    /// </summary>
    const float HeadHeight = 38f;

    /// <summary>
    /// Logical height of the rust body plate.
    /// </summary>
    const float BodyHeight = 204f;

    /// <summary>
    /// Logical width of the left stats column inside the body.
    /// </summary>
    const float LeftColumnWidth = 192f;

    /// <summary>
    /// Exact normalized (top, height) spans of the 9 transparent bar holes inside the cropped <c>272x240</c> rib-cage texture
    /// (measured directly from <c>Kenshi_HealthPanelTopSkin</c> in <c>Kenshi_UI.png</c>).
    /// </summary>
    static readonly (float Top, float Height)[] RibHoles =
    [
        (6f / 240f, 19f / 240f),
        (33f / 240f, 16f / 240f),
        (60f / 240f, 18f / 240f),
        (86f / 240f, 16f / 240f),
        (112f / 240f, 19f / 240f),
        (138f / 240f, 18f / 240f),
        (164f / 240f, 19f / 240f),
        (190f / 240f, 18f / 240f),
        (218f / 240f, 16f / 240f),
    ];

    /// <summary>
    /// Pooled list of medical/building bars reused every frame to avoid allocations.
    /// </summary>
    readonly List<PlayerInterface.MedicalRow> _medicalRows = new(12);

    /// <summary>
    /// Live top Y coordinate (framebuffer pixels) of the inspector stack, including open drawer or bounty badge.
    /// </summary>
    public float LiveTopY { get; private set; }

    /// <summary>
    /// Live screen-space bounding rectangle of the main inspector plate (header + body).
    /// </summary>
    public UiRect LastBounds { get; private set; }

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the left inspector dock for either the focused building or the lead character.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH,
        float baseScale, bool cleanBars, bool katanaDecor, Action<UiRect, bool>? drawModSections = null)
    {
        if (!placement.Visible) return;

        var building = player.BuildingSelection.BuildingFocus();
        var lead = player.Lead();
        if (building is null && lead is null)
        {
            LastBounds = default;
            LiveTopY = viewportH;
            return;
        }

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        var bounds = placement.ResolveRect(viewportW, viewportH, LogicalWidth, LogicalHeight, baseScale);
        LastBounds = bounds;
        LiveTopY = bounds.Y;
        canvas.Input.RegisterHitArea(bounds);

        float headH = HeadHeight * s;
        float gap = 6f * s;
        var headR = new UiRect(bounds.X, bounds.Y, bounds.Width, headH);
        var bodyR = new UiRect(bounds.X, bounds.Y + headH + gap, bounds.Width, BodyHeight * s);

        float fullDrawerH = 114f * s;
        bool dropDown = headR.Y < fullDrawerH + 20f * s && (viewportH - (bodyR.Y + bodyR.Height)) > headR.Y;

        if (building is not null)
            DrawBuildingInspector(canvas, player, building, headR, bodyR, s, drawModSections);
        else
        {
            DrawCharacterExtras(canvas, player, lead!, headR, bodyR, s, dropDown);
            DrawCharacterInspector(canvas, player, lead!, headR, bodyR, s, cleanBars, katanaDecor, dropDown, drawModSections);
        }

        canvas.Scale = prevScale;
    }

    #endregion

    #region Building Mode

    /// <summary>
    /// Draws the shared building panel data and actions, including code-mod buttons and condition rows, without requiring a selected character.
    /// </summary>
    void DrawBuildingInspector(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus,
        UiRect head, UiRect body, float s, Action<UiRect, bool>? drawModSections)
    {
        var (name, state, stats, status, bad, extended) = player.BuildingSelection.BuildingLines(focus);
        canvas.PaperCard(head);
        canvas.Plate(body);
        var title = new UiRect(head.X + 14f * s, head.Y, head.Width - 28f * s, head.Height);
        DrawBuildingTitle(canvas, name, title, s);

        float leftWidth = 240f * s;
        var linesArea = new UiRect(body.X + 12f * s, body.Y + 7f * s, leftWidth - 24f * s, body.Height - 14f * s);
        PlayerInterface.HudLine[] lines = [.. state, .. stats, .. extended, .. player.BuildingSelection.ModButtons.Lines(focus)];
        DrawBuildingLines(canvas, player, lines, linesArea, s, drawModSections);
        canvas.Renderer.Rect(new UiRect(body.X + leftWidth, body.Y + 1f, 1f, body.Height - 2f), canvas.Tokens.PlateRim);

        var barsArea = new UiRect(body.X + leftWidth + 10f * s, body.Y + 7f * s,
            body.Width - leftWidth - 22f * s, body.Height - 14f * s);
        DrawBuildingBars(canvas, player.BuildingSelection.BuildingRows(focus), status, bad, barsArea, s);
    }

    /// <summary>
    /// Fits the building and owner names on parchment using the same dark inks as the character header.
    /// </summary>
    static void DrawBuildingTitle(KitCanvas canvas, PlayerInterface.HudLine name, UiRect title, float s)
    {
        float size = 14f * s;
        string owner = canvas.Renderer.FitText(name.Value, title.Width * 0.5f, size);
        float ownerWidth = canvas.Renderer.MeasureText(owner, size);
        string building = canvas.Renderer.FitText(name.Label, MathF.Max(0, title.Width - ownerWidth - 8f * s), size);
        float y = title.Y + (title.Height - canvas.Renderer.LineHeight(size)) * 0.5f;
        canvas.Renderer.DrawText(building, title.X, y, size, canvas.Tokens.Secondary);
        canvas.DrawRightText(owner, title, 14f, canvas.Tokens.Title);
    }

    /// <summary>
    /// Keeps all building controls reachable when their combined state, work and mod rows exceed the inspector's height.
    /// </summary>
    static void DrawBuildingLines(KitCanvas canvas, PlayerInterface player, IReadOnlyList<PlayerInterface.HudLine> lines,
        UiRect view, float s, Action<UiRect, bool>? drawModSections)
    {
        float rowHeight = 24f * s;
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x150u), view, lines.Count * rowHeight);
        canvas.Renderer.PushClip(view);
        float y = view.Y - scroll;
        for (int i = 0; i < lines.Count; i++, y += rowHeight)
        {
            var row = new UiRect(view.X, y, view.Width, rowHeight - 3f * s);
            if (row.Y + row.Height <= view.Y || row.Y >= view.Y + view.Height) continue;
            DrawBuildingLine(canvas, player, lines[i], row, view, KitMotion.Id(0x151u, i));
        }

        drawModSections?.Invoke(new UiRect(view.X, y, view.Width, MathF.Max(0, view.Y + view.Height - y)), true);
        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Renders a shared HUD row as text, progress or an actionable value; actions use the same dispatcher as the fallback HUD.
    /// </summary>
    static void DrawBuildingLine(KitCanvas canvas, PlayerInterface player, PlayerInterface.HudLine line, UiRect row, UiRect view, ulong id)
    {
        string label = Loc.Tr(line.Label), value = Loc.Tr(line.Value);
        string? tooltip = FormatTooltip(line.Tooltip, line.TooltipRows);
        var colour = line.ValueColour == PlayerInterface.GoodColour ? canvas.Tokens.Good
            : line.ValueColour == PlayerInterface.BadColour || line.ValueColour == PlayerInterface.BadBrightColour
                ? canvas.Tokens.BadBright : canvas.Tokens.PaperLight;
        if (line.Action is { } action)
        {
            float width = row.Width * (label.Length == 0 ? 1f : Math.Clamp(line.ButtonWidth, 0.1f, 1f));
            var button = new UiRect(row.X + row.Width - width, row.Y, width, row.Height);
            var caption = row with { Width = MathF.Max(0, row.Width - width - 5f * canvas.Scale) };
            canvas.KeyValueRow(caption, label, "", fontSize: 12f, tooltip: tooltip);
            bool clipped = button.Y < view.Y || button.Y + button.Height > view.Y + view.Height;
            if (canvas.ForgedButton(id, button, value, selected: line.Switched == true,
                danger: line.ValueColour == PlayerInterface.BadBrightColour, disabled: clipped, fontSize: 11.5f,
                uppercase: false, tooltip: tooltip))
                player.ExecuteUiAction(action.StartsWith("meitou:", StringComparison.Ordinal) ? action[7..] : action, line.Argument ?? "");
            return;
        }

        if (line.Fill is { } fill)
        {
            canvas.ProgressBar(id, row, fill);
            canvas.DrawCenteredText(value, row, 12f * canvas.Scale, canvas.Tokens.Secondary);
            if (row.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
            {
                canvas.Input.HoveredTooltip = tooltip;
                canvas.Input.HoveredRect = row;
            }
            return;
        }

        canvas.KeyValueRow(row, label, value, colour, 12f, tooltip);
    }

    /// <summary>
    /// Shows the building's status and condition meters, including mod-supplied rows, in a scrollable right column.
    /// </summary>
    static void DrawBuildingBars(KitCanvas canvas, IReadOnlyList<PlayerInterface.MedicalRow> rows,
        string status, bool bad, UiRect view, float s)
    {
        canvas.Renderer.PushClip(view);
        canvas.KeyValueRow(view with { Height = 20f * s }, "", status, bad ? canvas.Tokens.BadBright : canvas.Tokens.PaperLight);
        canvas.Renderer.PopClip();
        view = view with { Y = view.Y + 25f * s, Height = view.Height - 25f * s };
        float pitch = 25f * s;
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x152u), view, rows.Count * pitch);
        canvas.Renderer.PushClip(view);
        for (int i = 0; i < rows.Count; i++)
        {
            float y = view.Y + i * pitch - scroll;
            var track = new UiRect(view.X, y, view.Width - 38f * s, 20f * s);
            var value = new UiRect(track.X + track.Width + 4f * s, y, 34f * s, track.Height);
            canvas.MedicalBar(KitMotion.Id(0x153u, i), track, value, ToSpec(rows[i]), cleanStyle: true);
        }

        canvas.Renderer.PopClip();
    }

    #endregion

    #region Character Mode

    /// <summary>
    /// Draws the optional floating Bounty/Status badge and expandable Stats &amp; Vitals drawer,
    /// opening upward above the parchment header or dropping downward below the body when near the top edge.
    /// </summary>
    void DrawCharacterExtras(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect headR, UiRect bodyR, float s, bool dropDown)
    {
        float topCursorY = headR.Y;
        float bottomCursorY = bodyR.Y + bodyR.Height;

        float drawerOpen = canvas.Motion.Approach(KitMotion.Id(0x101u), player.InfoExpanded ? 1f : 0f, KitMotion.DrawerTau);
        if (drawerOpen > 0.02f && lead.Hud?.Extended is { } ext)
        {
            float drawerH = 114f * s * drawerOpen;
            float drawerY = dropDown ? bottomCursorY + 6f * s : topCursorY - drawerH - 14f * s;
            var drawerR = new UiRect(headR.X, drawerY, headR.Width, drawerH);
            canvas.Input.RegisterHitArea(drawerR);
            canvas.Plate(drawerR, tileOffset: new Vector2(-120f, -140f));

            if (drawerOpen > 0.45f) DrawVitalsDrawerContent(canvas, player, lead, ext, drawerR, s);
            if (dropDown) bottomCursorY = drawerR.Y + drawerR.Height;
            else topCursorY = drawerR.Y;
        }

        if (player.HudPanels.StatusPanelLine(lead) is { } statusLine)
        {
            float badgeH = 26f * s;
            bool badgeBelow = dropDown && topCursorY < badgeH + 10f * s;
            float badgeY = badgeBelow ? bottomCursorY + 6f * s : topCursorY - badgeH - 6f * s;
            var badgeR = new UiRect(headR.X, badgeY, headR.Width, badgeH);
            canvas.Input.RegisterHitArea(badgeR);
            canvas.Plate(badgeR, radius: 5f, dropShadow: true);
            canvas.KeyValueRow(new UiRect(badgeR.X + 12f * s, badgeR.Y, badgeR.Width - 24f * s, badgeR.Height),
                statusLine.Label, statusLine.Value, canvas.Tokens.BadBright, 12f, statusLine.Tooltip);
            if (!badgeBelow) topCursorY = badgeR.Y;
        }

        LiveTopY = topCursorY;
    }

    /// <summary>
    /// Draws the expandable <c>Stats &amp; Vitals</c> (<c>xp-popout</c>) content: 4 XP rate bars + 3-column vitals strip.
    /// </summary>
    void DrawVitalsDrawerContent(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, ExtendedStats ext, UiRect r, float s)
    {
        float padX = 14f * s;
        float y = r.Y + 9f * s;
        float innerW = r.Width - padX * 2f;

        float runDisplay = ConvertSpeed(ext.RunSpeed, player.SpeedUnit);
        string unitLbl = player.SpeedUnit == SpeedUnit.Kmh ? "km/h" : "mph";
        string summary = string.Format(CultureInfo.InvariantCulture, "KO {0}  {1} {2}",
            (int)MathF.Round(ext.KoPoint), (int)MathF.Round(runDisplay), unitLbl);

        var headRow = new UiRect(r.X + padX, y, innerW, 15f * s);
        canvas.Renderer.DrawText(Loc.Tr("Stats & Vitals"), headRow.X, headRow.Y, 12f * s, canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);
        canvas.DrawRightText(summary, headRow, 12f * s, canvas.Tokens.GreyedBright);
        y += 19f * s;

        var extLines = HudPanels.ExtendedLines(lead, player.SpeedUnit);
        string? ExtTip(int idx) => idx < extLines.Length ? FormatTooltip(extLines[idx].Tooltip, extLines[idx].TooltipRows) : null;

        // 2x2 XP rate progress bars
        float colGap = 18f * s;
        float colW = (innerW - colGap) * 0.5f;
        float cellH = 22f * s;
        DrawXpCell(canvas, KitMotion.Id(0x110u, 0), new UiRect(r.X + padX, y, colW, cellH),
            Loc.Tr("Athletics XP"), $"{(int)(ext.AthleticsXp * 100)}%", ext.AthleticsXp, s, ExtTip(0));
        DrawXpCell(canvas, KitMotion.Id(0x110u, 1), new UiRect(r.X + padX + colW + colGap, y, colW, cellH),
            Loc.Tr("Strength XP"), $"{(int)(ext.StrengthXp * 100)}%", ext.StrengthXp, s, ExtTip(1));
        y += cellH + 5f * s;

        DrawXpCell(canvas, KitMotion.Id(0x110u, 2), new UiRect(r.X + padX, y, colW, cellH),
            Loc.Tr("Toughness XP"), $"{(int)MathF.Round(ext.ToughnessXp)}x", Math.Clamp(ext.ToughnessXp / 4f, 0f, 1f), s, ExtTip(2));
        float skillXp = lead.Hud?.Skill is { } curSkill ? Math.Clamp(curSkill.Value - MathF.Floor(curSkill.Value), 0f, 1f) : 0f;
        string skillName = lead.Hud?.Skill is { } sk ? (sk.Label ?? sk.Stat.ToString()) : Loc.Tr("Combat XP");
        string skillVal = lead.Hud?.Skill is { } sk2 ? $"{(int)sk2.Value}" : "-";
        DrawXpCell(canvas, KitMotion.Id(0x110u, 3), new UiRect(r.X + padX + colW + colGap, y, colW, cellH),
            skillName, skillVal, skillXp, s);
        y += cellH + 7f * s;

        // 3-column vitals strip
        canvas.Rule(r.X + padX, y, innerW, soft: true);
        y += 5f * s;
        float vColW = (innerW - 20f * s) / 3f;
        float vH = 16f * s;
        canvas.KeyValueRow(new UiRect(r.X + padX, y, vColW, vH), Loc.Tr("KO"), $"{(int)MathF.Round(ext.KoPoint)}", fontSize: 12f, tooltip: ExtTip(3));
        canvas.KeyValueRow(new UiRect(r.X + padX + vColW + 10f * s, y, vColW, vH),
            Loc.Tr("Hunger"), $"{(int)(ext.HungerRate * 100)}%", fontSize: 12f, tooltip: ExtTip(5));
        canvas.KeyValueRow(new UiRect(r.X + padX + (vColW + 10f * s) * 2f, y, vColW, vH),
            Loc.Tr("Speed"), $"{(int)MathF.Round(runDisplay)} {unitLbl}", fontSize: 12f, tooltip: ExtTip(4));
    }

    /// <summary>
    /// Draws a single XP rate cell with slim 5px Kenshi progress bar.
    /// </summary>
    static void DrawXpCell(KitCanvas canvas, ulong id, UiRect r, string label, string value, float frac, float s, string? tooltip = null)
    {
        var topR = new UiRect(r.X, r.Y, r.Width, 14f * s);
        canvas.KeyValueRow(topR, label, value, fontSize: 12f, tooltip: tooltip);
        var barR = new UiRect(r.X, r.Y + 15f * s, r.Width, 5f * s);
        canvas.ProgressBar(id, barR, frac);
    }

    /// <summary>
    /// Draws the character parchment header (with optional katana ornament) and unified rust body.
    /// </summary>
    void DrawCharacterInspector(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead,
        UiRect headR, UiRect bodyR, float s, bool cleanBars, bool katanaDecor, bool dropDown, Action<UiRect, bool>? drawModSections)
    {
        // Worn parchment header card + pure unsquished katana seated on the top-left
        canvas.PaperCard(headR);
        if (katanaDecor && canvas.Renderer.Atlas.Katana is { } katanaTex)
        {
            float kh = 18f * s;
            float kw = kh * canvas.Renderer.Atlas.KatanaAspect;
            var katanaR = new UiRect(headR.X + 18f * s, headR.Y - kh + 2f * s, kw, kh);
            canvas.Renderer.Texture(katanaTex, katanaR, new Vector4(0f, 0f, 1f, 1f), Vector4.One);
        }

        var (healthText, healthCol, healthTip) = lead.Body is not null
            ? HudPanels.HealthWord(lead, player.FixDyingLabel)
            : ("", null, "");
        bool isBadHealth = healthCol == PlayerInterface.BadColour;

        float statusW = string.IsNullOrEmpty(healthText) ? 0f : canvas.Renderer.MeasureText(healthText, 13f * s);
        float padX = 14f * s;
        float nameMaxW = headR.Width - padX * 2f - statusW - 10f * s;
        string name = canvas.Renderer.FitText(player.ShownName(lead, ShownPlace.Panel), nameMaxW, 16f * s);
        float nameW = canvas.Renderer.DrawText(name, headR.X + padX, headR.Y + (headR.Height - canvas.Renderer.LineHeight(16f * s)) * 0.5f,
            16f * s, canvas.Tokens.Secondary);

        string subtitle = player.ShownFactionName(lead.Faction) ?? "";
        if (!string.IsNullOrEmpty(subtitle))
        {
            float subMaxW = nameMaxW - nameW - 8f * s;
            if (subMaxW > 24f * s)
            {
                string fittedSub = canvas.Renderer.FitText(subtitle, subMaxW, 13f * s);
                canvas.Renderer.DrawText(fittedSub, headR.X + padX + nameW + 8f * s,
                    headR.Y + (headR.Height - canvas.Renderer.LineHeight(13f * s)) * 0.5f + 1f * s,
                    13f * s, canvas.Tokens.Title);
            }
        }

        // Plain weathered ink status label directly on parchment (no modern pill box)
        if (statusW > 0f)
        {
            var statusR = new UiRect(headR.X + headR.Width - padX - statusW, headR.Y, statusW, headR.Height);
            var statusInk = isBadHealth ? canvas.Tokens.Bad : canvas.Tokens.Title;
            canvas.DrawRightText(healthText, statusR, 13f * s, statusInk);
            if (!string.IsNullOrEmpty(healthTip) && statusR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
                canvas.Input.HoveredTooltip = healthTip;
        }

        // Unified rust body plate
        canvas.Plate(bodyR, tileOffset: new Vector2(-280f, -270f));

        float leftW = LeftColumnWidth * s;
        var leftR = new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height);
        var rightR = new UiRect(bodyR.X + leftW, bodyR.Y, bodyR.Width - leftW, bodyR.Height);

        // Vertical column divider
        canvas.Renderer.Rect(new UiRect(bodyR.X + leftW, bodyR.Y + 1f, 1f, bodyR.Height - 2f), canvas.Tokens.PlateRim);

        DrawCharacterLeftColumn(canvas, player, lead, leftR, s, dropDown, drawModSections);
        DrawCharacterMedicalColumn(canvas, player, lead, rightR, s, cleanBars);
    }

    /// <summary>
    /// Draws the 192px left column: State/Goal/Encumbrance/Skill, 1px rule, 6 two-lane stat rows with 2px XP hairlines, and bottom XP &amp; KO button.
    /// </summary>
    void DrawCharacterLeftColumn(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect r, float s,
        bool dropDown, Action<UiRect, bool>? drawModSections)
    {
        float padX = 12f * s;
        float x = r.X + padX;
        float w = r.Width - padX * 2f;
        float y = r.Y + 7f * s;

        var stateLines = HudPanels.StateLines(lead, player.SpeedUnit);
        float kvH = 15.5f * s;
        int stateCount = Math.Min(stateLines.Length, 4);
        for (int i = 0; i < stateCount; i++)
        {
            var line = stateLines[i];
            var col = line.ValueColour == PlayerInterface.BadColour ? canvas.Tokens.BadBright
                : line.ValueColour == PlayerInterface.GoodColour ? canvas.Tokens.Good
                : canvas.Tokens.PaperLight;
            canvas.KeyValueRow(new UiRect(x, y, w, kvH), line.Label.TrimEnd(':'), line.Value, col, 12.5f,
                FormatTooltip(line.Tooltip, line.TooltipRows));
            y += kvH;
        }

        y += 2f * s;
        canvas.Rule(x, y, w);
        y += 4f * s;

        // 6 combat/skill rows with two-lane delta alignment (+N / -N, no parens) + 2px XP hairline
        var stats = lead.Hud?.Stats;
        bool hasAnyDelta = false;
        if (stats is not null)
        {
            for (int i = 0; i < stats.Count; i++)
            {
                if (stats[i].Text is null && (int)stats[i].Value != (int)stats[i].Base)
                {
                    hasAnyDelta = true;
                    break;
                }
            }
        }

        float btnH = 23f * s;
        float bottomY = r.Y + r.Height - 7f * s - btnH;
        float statsAvailH = MathF.Max(16f, bottomY - y - 3f * s);
        var modLines = player.ModCharacterLines(lead);
        int statCount = stats?.Count ?? 0;
        int totalRows = statCount + modLines.Count;
        float rowH = 17f * s;
        float contentH = totalRows * rowH;

        var statsArea = new UiRect(x, y, w, statsAvailH);
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x120u), statsArea, contentH);
        canvas.Renderer.PushClip(statsArea);

        float rowY = y - scroll;
        for (int i = 0; i < statCount; i++)
        {
            var st = stats![i];
            string baseStr = st.Text ?? ((int)st.Base).ToString(CultureInfo.InvariantCulture);
            int delta = st.Text is null ? (int)st.Value - (int)st.Base : 0;
            string? deltaStr = delta > 0 ? $"+{delta}" : delta < 0 ? $"{delta}" : null;
            float xpFrac = st.Base - MathF.Floor(st.Base);
            canvas.TwoLaneStatRow(new UiRect(x, rowY, w, rowH - 1f * s), st.Label.TrimEnd(':'), baseStr,
                deltaStr, delta > 0, hasAnyDelta, xpFrac, FormatTooltip(null, st.Tip));
            rowY += rowH;
        }

        for (int i = 0; i < modLines.Count; i++)
        {
            var ml = modLines[i];
            canvas.KeyValueRow(new UiRect(x, rowY, w, rowH - 1f * s), ml.Label, ml.Value ?? "", fontSize: 12f, tooltip: ml.Tooltip);
            rowY += rowH;
        }

        drawModSections?.Invoke(new UiRect(x, rowY, w, MathF.Max(0f, statsArea.Y + statsArea.Height - rowY)), false);
        canvas.Renderer.PopClip();

        // Bottom speed + XP & KO toggle button
        float spd = lead.Hud?.Extended is { } ext ? ConvertSpeed(ext.RunSpeed, player.SpeedUnit) : 0f;
        string unit = player.SpeedUnit == SpeedUnit.Kmh ? "km/h" : "mph";
        string arrow = dropDown
            ? (player.InfoExpanded ? "^" : "v")
            : (player.InfoExpanded ? "v" : "^");
        string btnCaption = string.Format(CultureInfo.InvariantCulture, "{0} {1}  XP & KO {2}", (int)MathF.Round(spd), unit, arrow);

        if (canvas.ForgedButton(KitMotion.Id(0x130u), new UiRect(x, bottomY, w, btnH), btnCaption,
            selected: player.InfoExpanded, fontSize: 11.5f, tooltip: Loc.Tr("Toggle Stats & Vitals drawer")))
        {
            player.ToggleInfoPanel();
        }
    }

    /// <summary>
    /// Draws the 236px right medical column in either Rib Cage or Clean Bars style, wheel-scrollable when >9 rows.
    /// </summary>
    void DrawCharacterMedicalColumn(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect r, float s, bool cleanBars)
    {
        _medicalRows.Clear();
        if (lead.Body is { } body) player.HudPanels.AddCharacterRows(_medicalRows, lead, body);
        if (_medicalRows.Count == 0) return;

        bool useRibCage = !cleanBars && _medicalRows.Count <= 9 && canvas.Renderer.Atlas.RibCage is not null;

        if (useRibCage)
        {
            float ribPadLeft = 6f * s, ribPadRight = 14f * s, ribPadY = 5f * s;
            float ribValW = 34f * s;
            var ribR = new UiRect(r.X + ribPadLeft, r.Y + ribPadY, r.Width - ribPadLeft - ribPadRight - ribValW - 4f * s, r.Height - ribPadY * 2f);
            float ribTrackX = ribR.X + ribR.Width * (16f / 285f);
            float ribTrackW = ribR.Width * (258f / 285f);
            float ribValX = ribR.X + ribR.Width + 4f * s;

            for (int i = 0; i < _medicalRows.Count && i < RibHoles.Length; i++)
            {
                var row = _medicalRows[i];
                var (topF, hF) = RibHoles[i];
                float ry = ribR.Y + topF * ribR.Height - 1f;
                float rh = hF * ribR.Height + 2f;
                var trackR = new UiRect(ribTrackX, ry, ribTrackW, rh);
                var valR = new UiRect(ribValX, ry, ribValW, rh);
                canvas.MedicalBar(KitMotion.Id(0x140u, i), trackR, valR, ToSpec(row), cleanStyle: false, drawText: false);
            }

            if (canvas.Renderer.Atlas.RibCage is { } ribTex)
                canvas.Renderer.Texture(ribTex, ribR, new Vector4(0f, 0f, 1f, 1f), Vector4.One);

            for (int i = 0; i < _medicalRows.Count && i < RibHoles.Length; i++)
            {
                var row = _medicalRows[i];
                var (topF, hF) = RibHoles[i];
                float ry = ribR.Y + topF * ribR.Height;
                float rh = hF * ribR.Height;
                var trackR = new UiRect(ribTrackX, ry, ribTrackW, rh);
                var valR = new UiRect(ribValX, ry, ribValW, rh);
                var spec = ToSpec(row);
                canvas.MedicalBarText(trackR, valR, spec, spec.LifeFrac, cleanStyle: false);
            }
            return;
        }

        // Clean Bars mode (or >9 rows scrollable)
        float padLeft = 12f * s, padRight = 14f * s, padY = 9f * s;
        var listR = new UiRect(r.X + padLeft, r.Y + padY, r.Width - padLeft - padRight, r.Height - padY * 2f);
        float rowH = 17f * s;
        float gap = _medicalRows.Count <= 9 ? (listR.Height - _medicalRows.Count * rowH) / Math.Max(1, _medicalRows.Count - 1) : 3f * s;
        float contentH = _medicalRows.Count * (rowH + MathF.Max(gap, 3f * s));
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x145u), listR, contentH);

        canvas.Renderer.PushClip(listR);
        float curY = listR.Y - scroll;
        float valW = 34f * s;
        float trackW = listR.Width - valW - 8f * s;
        for (int i = 0; i < _medicalRows.Count; i++)
        {
            var row = _medicalRows[i];
            var trackR = new UiRect(listR.X, curY, trackW, rowH);
            var valR = new UiRect(listR.X + trackW + 8f * s, curY, valW, rowH);
            canvas.MedicalBar(KitMotion.Id(0x140u, i), trackR, valR, ToSpec(row), cleanStyle: true);
            curY += rowH + MathF.Max(gap, 3f * s);
        }

        canvas.Renderer.PopClip();
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Converts a <see cref="PlayerInterface.MedicalRow"/> into a <see cref="MedicalBarSpec"/>.
    /// </summary>
    static MedicalBarSpec ToSpec(PlayerInterface.MedicalRow row)
    {
        float wearCap = row.Red > 0.001f ? Math.Clamp(1f - row.Red, 0f, 1f) : 0f;
        string rate = row.Arrows.Trim();
        bool badRate = rate.Contains('<') || rate.Contains('!');
        return new MedicalBarSpec(
            Label: row.Robot ? $"{row.Name} [R]" : row.Name,
            ValueText: row.Value,
            LifeFrac: Math.Clamp(row.Green, 0f, 1f),
            HealedFrac: Math.Clamp(row.Yellow, 0f, 1f),
            HurtFrac: Math.Clamp(row.Red, 0f, 1f),
            StunFrac: 0f,
            SplintFrac: Math.Clamp(row.White, 0f, 1f),
            WearCapFrac: wearCap,
            IsRobot: row.Robot,
            IsCrushed: row.Crushed,
            RateText: rate,
            RateBad: badRate,
            Tooltip: row.Tooltip);
    }

    /// <summary>
    /// Converts simulation run speed to player-chosen units (<c>mph</c> or <c>km/h</c>).
    /// </summary>
    static float ConvertSpeed(float raw, SpeedUnit unit) => raw * (unit == SpeedUnit.Kmh ? 0.36f : 0.22369362f);

    /// <summary>
    /// Formats a plain tooltip or structured key-value tooltip rows into a newline/tab string for <see cref="TooltipRuntime"/>.
    /// </summary>
    static string? FormatTooltip(string? text, IReadOnlyList<(string Key, string Value)>? rows)
    {
        if (rows is { Count: > 0 })
        {
            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(text)) sb.Append(text).Append('\n');
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(rows[i].Key);
                if (!string.IsNullOrEmpty(rows[i].Value)) sb.Append('\t').Append(rows[i].Value);
            }

            return sb.ToString();
        }

        return string.IsNullOrEmpty(text) ? null : text;
    }

    #endregion
}
