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
    /// Logical Y offsets of the 9 rib-cage bar troughs inside the right medical column (matching v12 <c>OG_ROW_TOPS</c>).
    /// </summary>
    static readonly float[] RibRowTops = [7f, 28f, 50f, 71f, 92f, 113f, 134f, 154f, 176f];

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
        var lead = building is null ? player.Lead() : null;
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

        if (building is not null)
        {
            DrawBuildingInspector(canvas, player, building, headR, bodyR, s, drawModSections);
        }
        else if (lead is not null)
        {
            DrawCharacterExtrasAbove(canvas, player, lead, headR, s);
            DrawCharacterInspector(canvas, player, lead, headR, bodyR, s, cleanBars, katanaDecor, drawModSections);
        }

        canvas.Scale = prevScale;
    }

    #endregion

    #region Character Mode

    /// <summary>
    /// Draws the optional floating Bounty/Status badge and expandable Stats &amp; Vitals drawer above the parchment header.
    /// </summary>
    void DrawCharacterExtrasAbove(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect headR, float s)
    {
        float cursorY = headR.Y;

        float drawerOpen = canvas.Motion.Approach(KitMotion.Id(0x101u), player.InfoExpanded ? 1f : 0f, KitMotion.DrawerTau);
        if (drawerOpen > 0.02f && lead.Hud?.Extended is { } ext)
        {
            float drawerH = 114f * s * drawerOpen;
            float drawerY = cursorY - drawerH - 14f * s;
            var drawerR = new UiRect(headR.X, drawerY, headR.Width, drawerH);
            canvas.Input.RegisterHitArea(drawerR);
            canvas.Plate(drawerR, tileOffset: new Vector2(-120f, -140f));

            if (drawerOpen > 0.45f) DrawVitalsDrawerContent(canvas, player, lead, ext, drawerR, s);
            cursorY = drawerR.Y;
        }

        if (player.HudPanels.StatusPanelLine(lead) is { } statusLine)
        {
            float badgeH = 26f * s;
            var badgeR = new UiRect(headR.X, cursorY - badgeH - 6f * s, headR.Width, badgeH);
            canvas.Input.RegisterHitArea(badgeR);
            canvas.Plate(badgeR, radius: 5f, dropShadow: true);
            string text = string.IsNullOrEmpty(statusLine.Value) ? statusLine.Label : $"{statusLine.Label} {statusLine.Value}";
            canvas.KeyValueRow(new UiRect(badgeR.X + 12f * s, badgeR.Y, badgeR.Width - 24f * s, badgeR.Height),
                statusLine.Label, statusLine.Value, canvas.Tokens.BadBright, 12f, statusLine.Tooltip);
            cursorY = badgeR.Y;
        }

        LiveTopY = cursorY;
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
        string summary = string.Format(CultureInfo.InvariantCulture, "KO {0} · {1} {2}",
            (int)MathF.Round(ext.KoPoint), (int)MathF.Round(runDisplay), unitLbl);

        var headRow = new UiRect(r.X + padX, y, innerW, 15f * s);
        canvas.Renderer.DrawText(Loc.Tr("Stats & Vitals"), headRow.X, headRow.Y, 11f * s, canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);
        canvas.DrawRightText(summary, headRow, 11f * s, canvas.Tokens.GreyedBright);
        y += 19f * s;

        // 2x2 XP rate progress bars
        float colGap = 18f * s;
        float colW = (innerW - colGap) * 0.5f;
        float cellH = 22f * s;
        DrawXpCell(canvas, KitMotion.Id(0x110u, 0), new UiRect(r.X + padX, y, colW, cellH),
            Loc.Tr("Athletics XP"), $"{(int)(ext.AthleticsXp * 100)}%", ext.AthleticsXp, s);
        DrawXpCell(canvas, KitMotion.Id(0x110u, 1), new UiRect(r.X + padX + colW + colGap, y, colW, cellH),
            Loc.Tr("Strength XP"), $"{(int)(ext.StrengthXp * 100)}%", ext.StrengthXp, s);
        y += cellH + 5f * s;

        DrawXpCell(canvas, KitMotion.Id(0x110u, 2), new UiRect(r.X + padX, y, colW, cellH),
            Loc.Tr("Toughness XP"), $"{(int)MathF.Round(ext.ToughnessXp)}x", Math.Clamp(ext.ToughnessXp / 4f, 0f, 1f), s);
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
        canvas.KeyValueRow(new UiRect(r.X + padX, y, vColW, vH), Loc.Tr("KO"), $"{(int)MathF.Round(ext.KoPoint)}", fontSize: 11f);
        canvas.KeyValueRow(new UiRect(r.X + padX + vColW + 10f * s, y, vColW, vH),
            Loc.Tr("Hunger"), $"{(int)(ext.HungerRate * 100)}%", fontSize: 11f);
        canvas.KeyValueRow(new UiRect(r.X + padX + (vColW + 10f * s) * 2f, y, vColW, vH),
            Loc.Tr("Speed"), $"{(int)MathF.Round(runDisplay)} {unitLbl}", fontSize: 11f);
    }

    /// <summary>
    /// Draws a single XP rate cell with slim 5px Kenshi progress bar.
    /// </summary>
    static void DrawXpCell(KitCanvas canvas, ulong id, UiRect r, string label, string value, float frac, float s)
    {
        var topR = new UiRect(r.X, r.Y, r.Width, 14f * s);
        canvas.KeyValueRow(topR, label, value, fontSize: 11f);
        var barR = new UiRect(r.X, r.Y + 15f * s, r.Width, 5f * s);
        canvas.ProgressBar(id, barR, frac);
    }

    /// <summary>
    /// Draws the character parchment header (with optional katana ornament) and unified rust body.
    /// </summary>
    void DrawCharacterInspector(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead,
        UiRect headR, UiRect bodyR, float s, bool cleanBars, bool katanaDecor, Action<UiRect, bool>? drawModSections)
    {
        // Worn parchment header card
        canvas.PaperCard(headR);
        if (katanaDecor && canvas.Renderer.Atlas.HasAtlas && canvas.Renderer.Atlas.KatanaOrnament.Valid)
        {
            var katanaR = new UiRect(headR.X + 18f * s, headR.Y - 17f * s, 106f * s, 20f * s);
            canvas.Renderer.Sprite(canvas.Renderer.Atlas.KatanaOrnament, katanaR, Vector4.One);
        }

        var (healthText, healthCol, healthTip) = lead.Body is not null
            ? HudPanels.HealthWord(lead, player.FixDyingLabel)
            : ("", null, "");
        bool isBadHealth = healthCol == PlayerInterface.BadColour;

        float chipW = string.IsNullOrEmpty(healthText) ? 0f : canvas.Renderer.MeasureText(healthText, 12f * s) + 18f * s;
        float padX = 14f * s;
        float nameMaxW = headR.Width - padX * 2f - chipW - 8f * s;
        string name = canvas.Renderer.FitText(player.ShownName(lead, ShownPlace.Panel), nameMaxW, 16f * s);
        float nameW = canvas.Renderer.DrawText(name, headR.X + padX, headR.Y + (headR.Height - canvas.Renderer.LineHeight(16f * s)) * 0.5f,
            16f * s, canvas.Tokens.Secondary);

        string subtitle = player.ShownFactionName(lead.Faction) ?? "";
        if (!string.IsNullOrEmpty(subtitle))
        {
            float subMaxW = nameMaxW - nameW - 8f * s;
            if (subMaxW > 24f * s)
            {
                string fittedSub = canvas.Renderer.FitText(subtitle, subMaxW, 12f * s);
                canvas.Renderer.DrawText(fittedSub, headR.X + padX + nameW + 8f * s,
                    headR.Y + (headR.Height - canvas.Renderer.LineHeight(12f * s)) * 0.5f + 1f * s,
                    12f * s, canvas.Tokens.Title);
            }
        }

        if (chipW > 0f)
        {
            float chipH = 20f * s;
            var chipR = new UiRect(headR.X + headR.Width - padX - chipW, headR.Y + (headR.Height - chipH) * 0.5f, chipW, chipH);
            var chipFill = isBadHealth ? UiTokens.Rgba(20, 8, 6, 0.14f) : UiTokens.Rgba(33, 55, 26, 0.14f);
            var chipInk = isBadHealth ? canvas.Tokens.Bad : canvas.Tokens.GoodOnPaper;
            canvas.Renderer.Rect(chipR, chipFill, 5f * s);
            canvas.DrawCenteredText(healthText, chipR, 12f * s, chipInk);
            if (!string.IsNullOrEmpty(healthTip) && chipR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
                canvas.Input.HoveredTooltip = healthTip;
        }

        // Unified rust body plate
        canvas.Plate(bodyR, tileOffset: new Vector2(-280f, -270f));

        float leftW = LeftColumnWidth * s;
        var leftR = new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height);
        var rightR = new UiRect(bodyR.X + leftW, bodyR.Y, bodyR.Width - leftW, bodyR.Height);

        // Vertical column divider
        canvas.Renderer.Rect(new UiRect(bodyR.X + leftW, bodyR.Y + 1f, 1f, bodyR.Height - 2f), canvas.Tokens.PlateRim);

        DrawCharacterLeftColumn(canvas, player, lead, leftR, s, drawModSections);
        DrawCharacterMedicalColumn(canvas, player, lead, rightR, s, cleanBars);
    }

    /// <summary>
    /// Draws the 192px left column: State/Goal/Encumbrance/Skill, 1px rule, 6 two-lane stat rows with 2px XP hairlines, and bottom XP &amp; KO button.
    /// </summary>
    void DrawCharacterLeftColumn(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect r, float s,
        Action<UiRect, bool>? drawModSections)
    {
        float padX = 12f * s;
        float x = r.X + padX;
        float w = r.Width - padX * 2f;
        float y = r.Y + 7f * s;

        var stateLines = HudPanels.StateLines(lead, player.SpeedUnit);
        float kvH = 14.5f * s;
        int stateCount = Math.Min(stateLines.Length, 4);
        for (int i = 0; i < stateCount; i++)
        {
            var line = stateLines[i];
            var col = line.ValueColour == PlayerInterface.BadColour ? canvas.Tokens.BadBright
                : line.ValueColour == PlayerInterface.GoodColour ? canvas.Tokens.Good
                : canvas.Tokens.PaperLight;
            canvas.KeyValueRow(new UiRect(x, y, w, kvH), line.Label.TrimEnd(':'), line.Value, col, 11.5f, line.Tooltip);
            y += kvH;
        }

        y += 3f * s;
        canvas.Rule(x, y, w);
        y += 5f * s;

        // 6 combat/skill rows with two-lane delta alignment + 2px XP hairline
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

        float btnH = 22f * s;
        float bottomY = r.Y + r.Height - 8f * s - btnH;
        float statsAvailH = MathF.Max(16f, bottomY - y - 4f * s);
        var modLines = player.ModCharacterLines(lead);
        int statCount = stats?.Count ?? 0;
        int totalRows = statCount + modLines.Count;
        float rowH = 16.5f * s;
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
            string? deltaStr = delta > 0 ? $"(+{delta})" : delta < 0 ? $"({delta})" : null;
            float xpFrac = st.Base - MathF.Floor(st.Base);
            canvas.TwoLaneStatRow(new UiRect(x, rowY, w, rowH - 1f * s), st.Label.TrimEnd(':'), baseStr,
                deltaStr, delta > 0, hasAnyDelta, xpFrac);
            rowY += rowH;
        }

        for (int i = 0; i < modLines.Count; i++)
        {
            var ml = modLines[i];
            canvas.KeyValueRow(new UiRect(x, rowY, w, rowH - 1f * s), ml.Label, ml.Value ?? "", fontSize: 11f, tooltip: ml.Tooltip);
            rowY += rowH;
        }

        drawModSections?.Invoke(new UiRect(x, rowY, w, MathF.Max(0f, statsArea.Y + statsArea.Height - rowY)), false);
        canvas.Renderer.PopClip();

        // Bottom speed + XP & KO toggle button
        float spd = lead.Hud?.Extended is { } ext ? ConvertSpeed(ext.RunSpeed, player.SpeedUnit) : 0f;
        string unit = player.SpeedUnit == SpeedUnit.Kmh ? "km/h" : "mph";
        string arrow = player.InfoExpanded ? "v" : "^";
        string btnCaption = string.Format(CultureInfo.InvariantCulture, "{0} {1} · XP & KO {2}", (int)MathF.Round(spd), unit, arrow);

        if (canvas.ForgedButton(KitMotion.Id(0x130u), new UiRect(x, bottomY, w, btnH), btnCaption,
            selected: player.InfoExpanded, fontSize: 10.5f, tooltip: Loc.Tr("Toggle Stats & Vitals drawer")))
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
            for (int i = 0; i < _medicalRows.Count && i < RibRowTops.Length; i++)
            {
                var row = _medicalRows[i];
                float ry = r.Y + RibRowTops[i] * s;
                var trackR = new UiRect(r.X + 12f * s, ry, 182f * s, 18f * s);
                var valR = new UiRect(r.X + r.Width - 43f * s, ry, 32f * s, 18f * s);
                canvas.MedicalBar(KitMotion.Id(0x140u, i), trackR, valR, ToSpec(row), cleanStyle: false, drawText: false);
            }

            if (canvas.Renderer.Atlas.RibCage is { } ribTex)
                canvas.Renderer.Texture(ribTex, r, new Vector4(0f, 0f, 1f, 1f), Vector4.One);

            for (int i = 0; i < _medicalRows.Count && i < RibRowTops.Length; i++)
            {
                var row = _medicalRows[i];
                float ry = r.Y + RibRowTops[i] * s;
                var trackR = new UiRect(r.X + 12f * s, ry, 182f * s, 18f * s);
                var valR = new UiRect(r.X + r.Width - 43f * s, ry, 32f * s, 18f * s);
                var spec = ToSpec(row);
                canvas.MedicalBarText(trackR, valR, spec, spec.LifeFrac, cleanStyle: false);
            }
            return;
        }

        // Clean Bars mode (or >9 rows scrollable)
        float padX = 12f * s, padY = 9f * s;
        var listR = new UiRect(r.X + padX, r.Y + padY, r.Width - padX * 2f, r.Height - padY * 2f);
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

    #region Building / World-Object Mode

    /// <summary>
    /// Draws the Building / World-Object inspector mode (name/status header, left stats + action buttons, right condition/power/crop bars + toggles).
    /// </summary>
    void DrawBuildingInspector(KitCanvas canvas, PlayerInterface player, BuildingSelection.SelectedBuilding focus,
        UiRect headR, UiRect bodyR, float s, Action<UiRect, bool>? drawModSections)
    {
        var (nameLine, stateLines, statsLines, status, bad, extended) = player.BuildingSelection.BuildingLines(focus);

        // Worn parchment header (no katana ornament in Building mode)
        canvas.PaperCard(headR);
        float padX = 14f * s;
        float chipW = string.IsNullOrEmpty(status) ? 0f : canvas.Renderer.MeasureText(status, 12f * s) + 18f * s;
        string title = canvas.Renderer.FitText(nameLine.Label, headR.Width - padX * 2f - chipW - 8f * s, 16f * s);
        canvas.Renderer.DrawText(title, headR.X + padX, headR.Y + (headR.Height - canvas.Renderer.LineHeight(16f * s)) * 0.5f,
            16f * s, canvas.Tokens.Secondary);

        if (chipW > 0f)
        {
            float chipH = 20f * s;
            var chipR = new UiRect(headR.X + headR.Width - padX - chipW, headR.Y + (headR.Height - chipH) * 0.5f, chipW, chipH);
            canvas.Renderer.Rect(chipR, bad ? UiTokens.Rgba(20, 8, 6, 0.14f) : UiTokens.Rgba(33, 55, 26, 0.14f), 5f * s);
            canvas.DrawCenteredText(status, chipR, 12f * s, bad ? canvas.Tokens.Bad : canvas.Tokens.GoodOnPaper);
        }

        // Rust body
        canvas.Plate(bodyR, tileOffset: new Vector2(-280f, -270f));
        float leftW = LeftColumnWidth * s;
        canvas.Renderer.Rect(new UiRect(bodyR.X + leftW, bodyR.Y + 1f, 1f, bodyR.Height - 2f), canvas.Tokens.PlateRim);

        // Left column: info lines + actionable buttons
        float lx = bodyR.X + 12f * s;
        float lw = leftW - 24f * s;
        float ly = bodyR.Y + 8f * s;
        float kvH = 15f * s;

        var actionLines = new List<PlayerInterface.HudLine>(6);
        foreach (var line in stateLines.Concat(statsLines).Concat(player.BuildingSelection.ModButtons.Lines(focus)))
        {
            if (!string.IsNullOrEmpty(line.Action))
            {
                actionLines.Add(line);
                continue;
            }

            if (ly + kvH > bodyR.Y + bodyR.Height - 66f * s) continue;
            var col = line.ValueColour == PlayerInterface.BadColour ? canvas.Tokens.BadBright
                : line.ValueColour == PlayerInterface.GoodColour ? canvas.Tokens.Good
                : canvas.Tokens.PaperLight;
            canvas.KeyValueRow(new UiRect(lx, ly, lw, kvH), line.Label.TrimEnd(':'), line.Value, col, 11.5f, line.Tooltip);
            ly += kvH;
        }

        // Bottom 2-column action buttons (Dismantle, Upgrade, Pause, Buy, Doors, Locks, Mod actions)
        int maxBtns = Math.Min(actionLines.Count, 4);
        if (maxBtns > 0)
        {
            float btnH = 24f * s;
            float bGap = 5f * s;
            int rows = (maxBtns + 1) / 2;
            float startY = bodyR.Y + bodyR.Height - 8f * s - rows * btnH - (rows - 1) * bGap;
            canvas.Rule(lx, startY - 5f * s, lw);

            for (int i = 0; i < maxBtns; i++)
            {
                var act = actionLines[i];
                int col = i % 2, row = i / 2;
                float bw = (lw - bGap) * 0.5f;
                var btnR = new UiRect(lx + col * (bw + bGap), startY + row * (btnH + bGap), bw, btnH);
                string cap = string.IsNullOrEmpty(act.Value) ? act.Label : act.Value;
                bool danger = act.Action?.Contains("dismantle", StringComparison.OrdinalIgnoreCase) == true;
                if (canvas.ForgedButton(KitMotion.Id(0x160u, i), btnR, cap, danger: danger, fontSize: 10.5f, tooltip: act.Tooltip))
                    ExecuteBuildingAction(player, act.Action!);
            }
        }

        // Right column: condition / crop / power / mod bars + description well
        var rightR = new UiRect(bodyR.X + leftW + 12f * s, bodyR.Y + 9f * s, bodyR.Width - leftW - 24f * s, bodyR.Height - 18f * s);
        var bRows = player.BuildingSelection.BuildingRows(focus);
        float ry = rightR.Y;
        float valW = 36f * s;
        float trackW = rightR.Width - valW - 8f * s;
        for (int i = 0; i < bRows.Count && ry + 20f * s <= rightR.Y + rightR.Height - 36f * s; i++)
        {
            var row = bRows[i];
            canvas.MedicalBar(KitMotion.Id(0x170u, i), new UiRect(rightR.X, ry, trackW, 18f * s),
                new UiRect(rightR.X + trackW + 8f * s, ry, valW, 18f * s), ToSpec(row), cleanStyle: true);
            ry += 22f * s;
        }

        // Description / extended lines well
        float wellH = MathF.Max(0f, rightR.Y + rightR.Height - ry - 4f * s);
        if (wellH > 24f * s && extended.Length > 0)
        {
            var wellR = new UiRect(rightR.X, ry + 2f * s, rightR.Width, wellH);
            canvas.Well(wellR);
            float ey = wellR.Y + 6f * s;
            for (int i = 0; i < extended.Length && ey + 14f * s <= wellR.Y + wellR.Height - 4f * s; i++)
            {
                canvas.KeyValueRow(new UiRect(wellR.X + 8f * s, ey, wellR.Width - 16f * s, 14f * s),
                    extended[i].Label, extended[i].Value, fontSize: 11f, tooltip: extended[i].Tooltip);
                ey += 14.5f * s;
            }
        }

        drawModSections?.Invoke(rightR, true);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Converts a <see cref="PlayerInterface.MedicalRow"/> into a <see cref="MedicalBarSpec"/>.
    /// </summary>
    static MedicalBarSpec ToSpec(PlayerInterface.MedicalRow row)
    {
        float wearCap = Math.Clamp(1f - row.Red, 0f, 1f);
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
    /// Dispatches a building/machine action string through <see cref="BuildingSelection.BuildingAction"/>.
    /// </summary>
    static void ExecuteBuildingAction(PlayerInterface player, string action)
    {
        string trimmed = action.StartsWith("meitou:", StringComparison.Ordinal) ? action["meitou:".Length..] : action;
        player.BuildingSelection.BuildingAction(trimmed);
    }

    #endregion
}
