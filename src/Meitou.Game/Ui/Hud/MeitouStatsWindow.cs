using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI floating Character Stats window rendered on <see cref="KitCanvas"/> in <see cref="UiMode.Meitou"/>.
/// Features a draggable parchment header, a 4-card top Attributes strip, a 4-column scrollable Skills grid with 2px XP progress hairlines,
/// effective modifier deltas and inline race XP bonus badges, and a two-pane bottom Detail bar.
/// </summary>
internal sealed class MeitouStatsWindow
{
    #region Constants & Fields

    /// <summary>
    /// Logical window width.
    /// </summary>
    const float LogicalWidth = 900f;

    /// <summary>
    /// Logical parchment header height.
    /// </summary>
    const float HeadHeight = 38f;

    /// <summary>
    /// Logical gap between parchment header and rust body plate.
    /// </summary>
    const float HeadGap = 6f;

    /// <summary>
    /// Logical rust body plate height.
    /// </summary>
    const float BodyHeight = 648f;

    /// <summary>
    /// Total logical window height (<see cref="HeadHeight"/> + <see cref="HeadGap"/> + <see cref="BodyHeight"/>).
    /// </summary>
    const float LogicalHeight = HeadHeight + HeadGap + BodyHeight;

    /// <summary>
    /// Horizontal outer padding inside the rust body plate.
    /// </summary>
    const float PadX = 14f;

    /// <summary>
    /// Vertical outer padding inside the rust body plate.
    /// </summary>
    const float PadY = 12f;

    /// <summary>
    /// Gap between adjacent attribute cards and skill columns.
    /// </summary>
    const float ColGap = 8f;

    /// <summary>
    /// Height of each top attribute card.
    /// </summary>
    const float AttrCardHeight = 68f;

    /// <summary>
    /// Height of the 4-column skills grid.
    /// </summary>
    const float SkillsHeight = 268f;

    /// <summary>
    /// Height of the bottom detail inspector well.
    /// </summary>
    const float DetailHeight = 232f;

    /// <summary>
    /// Vertical height of one skill row including its 2px XP hairline.
    /// </summary>
    const float SkillRowHeight = 21f;

    /// <summary>
    /// Vertical height of one skill category heading row.
    /// </summary>
    const float HeadingHeight = 18f;

    /// <summary>
    /// Extra top gap before subsequent category headings inside a skill column.
    /// </summary>
    const float HeadingTopGap = 4f;

    /// <summary>
    /// Width of the left summary/affects pane inside the bottom detail bar.
    /// </summary>
    const float DetailLeftWidth = 316f;

    /// <summary>
    /// The right pane's text sizes at scale 1: the headings', the Training strip's and the description's, and the gap between wrapped lines.
    /// </summary>
    const float DetailHeadingPx = 10.5f, TrainingPx = 11.5f, DescriptionPx = 12f, DescriptionLineGap = 1.5f;

    /// <summary>
    /// Opening and closing animation durations (seconds) and vertical glide distance in logical pixels.
    /// </summary>
    const float OpenDuration = 0.16f, CloseDuration = 0.10f, OpenSlidePx = 14f;

    /// <summary>
    /// User drag offset in logical units from the default centered position.
    /// </summary>
    Vector2 _dragOffset;

    /// <summary>
    /// True while dragging the parchment header.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// Pointer position when the current header drag began.
    /// </summary>
    Vector2 _dragStartMouse;

    /// <summary>
    /// Window drag offset when the current header drag began.
    /// </summary>
    Vector2 _dragStartOffset;

    /// <summary>
    /// Current open/close animation progress (<c>0</c> closed .. <c>1</c> open).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Stats window when <c>"stats"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        bool hidden = !player.UiVisible
            || player.TitleOpen
            || player.CharacterEditor.EditorOpen
            || player.DialogueWindow.ConversationShown
            || player.Build.Active
            || player.HideHudForSettings;
        if (hidden)
        {
            _dragging = false;
            _openProgress = 0f;
            return false;
        }

        bool isOpen = player.FaithfulScreens.IsOpen("stats");
        if (!isOpen) _dragging = false;

        float dt = canvas.Motion.DeltaTime;
        _openProgress = Math.Clamp(_openProgress + dt / (isOpen ? OpenDuration : -CloseDuration), 0f, 1f);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = baseScale;
        canvas.Scale = s;
        if (!isOpen) canvas.Input.BlockedByWindow = true;

        var lead = player.Selected().FirstOrDefault();
        float slideY = (1f - ease) * OpenSlidePx * s;
        var (winR, headR, bodyR) = ResolveBounds(viewportW, viewportH, s, slideY);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);

        if (DrawHeader(canvas, player, lead, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        canvas.Plate(bodyR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-180f, -120f));

        float innerX = bodyR.X + PadX * s;
        float innerW = bodyR.Width - PadX * 2f * s;
        float y = bodyR.Y + PadY * s;

        DrawSectionHeader(canvas, Loc.Tr("Attributes"), new UiRect(innerX, y, innerW, 16f * s), s);
        y += 18f * s;

        DrawAttributesStrip(canvas, player, lead, new UiRect(innerX, y, innerW, AttrCardHeight * s), s);
        y += AttrCardHeight * s + 8f * s;

        DrawSectionHeader(canvas, Loc.Tr("Skills"), new UiRect(innerX, y, innerW, 16f * s), s);
        y += 18f * s;

        DrawSkillsGrid(canvas, player, lead, new UiRect(innerX, y, innerW, SkillsHeight * s), s);
        y += SkillsHeight * s + 6f * s;

        canvas.Rule(innerX, y, innerW, soft: true);
        y += 6f * s;

        float detailH = MathF.Max(DetailHeight * s, bodyR.Y + bodyR.Height - PadY * s - y);
        DrawDetailBar(canvas, player, lead, new UiRect(innerX, y, innerW, detailH), s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Header

    /// <summary>
    /// Computes the clamped screen-space window, header and body rectangles, seated above the bottom HUD by default.
    /// </summary>
    (UiRect Win, UiRect Head, UiRect Body) ResolveBounds(float viewportW, float viewportH, float s, float slideY)
    {
        float w = LogicalWidth * s;
        float h = LogicalHeight * s;
        float headH = HeadHeight * s;
        float gap = HeadGap * s;
        float margin = 8f * s;

        float defaultX = (viewportW - w) * 0.5f;
        float defaultY = MathF.Max(margin, (viewportH - h - 220f * s) * 0.5f);
        float maxX = MathF.Max(margin, viewportW - w - margin);
        float maxY = MathF.Max(margin, viewportH - headH - margin);

        float x = MathF.Round(Math.Clamp(defaultX + _dragOffset.X * s, margin, maxX));
        float y = MathF.Round(Math.Clamp(defaultY + _dragOffset.Y * s, margin, maxY) + slideY);

        var winR = new UiRect(x, y, w, h);
        var headR = new UiRect(x, y, w, headH);
        var bodyR = new UiRect(x, y + headH + gap, w, h - headH - gap);
        return (winR, headR, bodyR);
    }

    /// <summary>
    /// Draws the draggable parchment header card with character name, race/faction subtitle and close button.
    /// Returns <see langword="true"/> if the close button was clicked.
    /// </summary>
    bool DrawHeader(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, UiRect headR, float s)
    {
        canvas.PaperCard(headR);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 7f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(0x6100u), closeR, "x", fontSize: 12f, uppercase: false))
        {
            player.FaithfulScreens.Close("stats");
            _dragging = false;
            return true;
        }

        HandleHeaderDrag(canvas, new UiRect(headR.X, headR.Y, closeR.X - headR.X - 6f * s, headR.Height), s);

        float padX = 14f * s;
        string title = lead is not null ? player.ShownName(lead, ShownPlace.Panel) : Loc.Tr("Stats");
        float availW = closeR.X - headR.X - padX - 10f * s;
        float titlePx = 17f * s;
        string fittedTitle = canvas.Renderer.FitText(title, availW, titlePx);
        canvas.Renderer.DrawText(fittedTitle, headR.X + padX,
            headR.Y + (headR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f, titlePx, canvas.Tokens.Secondary);

        return false;
    }

    /// <summary>
    /// Updates header drag state when the user grabs the parchment title bar.
    /// </summary>
    void HandleHeaderDrag(KitCanvas canvas, UiRect dragArea, float s)
    {
        var (_, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x6101u), dragArea, silent: true);
        if (pressed && !_dragging)
        {
            _dragging = true;
            _dragStartMouse = canvas.Input.Pointer;
            _dragStartOffset = _dragOffset;
        }

        if (!_dragging) return;

        if (canvas.Input.LeftDown)
            _dragOffset = _dragStartOffset + (canvas.Input.Pointer - _dragStartMouse) / MathF.Max(s, 0.1f);
        else
            _dragging = false;
    }

    #endregion

    #region Attributes Strip

    /// <summary>
    /// Draws the top 4-card Attributes strip (Strength, Toughness, Dexterity, Perception).
    /// </summary>
    static void DrawAttributesStrip(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, UiRect r, float s)
    {
        var attrs = StatsWindow.StatPanels[0];
        float gap = ColGap * s;
        float cardW = (r.Width - gap * (attrs.Length - 1)) / attrs.Length;

        for (int i = 0; i < attrs.Length; i++)
        {
            var cardR = new UiRect(r.X + i * (cardW + gap), r.Y, cardW, r.Height);
            DrawAttributeCard(canvas, player, lead, attrs[i], i, cardR, s);
        }
    }

    /// <summary>
    /// Draws one recessed Attribute card with uppercase label, optional race XP badge, large base level, effective modifier delta,
    /// percentage readout and bottom XP progress bar.
    /// </summary>
    static void DrawAttributeCard(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, StatsEnumerated stat, int index,
        UiRect cardR, float s)
    {
        string statKey = ((int)stat).ToString(CultureInfo.InvariantCulture);
        ulong id = KitMotion.Id(0x6150u, index);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(id, cardR);
        if (hovered || clicked) player.StatsWindow.SelectedStat = statKey;

        bool selected = player.StatsWindow.SelectedStat == statKey;
        float hoverT = canvas.Motion.Approach(id, hovered || selected ? 1f : 0f, KitMotion.HoverTau);

        canvas.Well(cardR);
        if (hoverT > 0.01f)
        {
            var tint = UiTokens.Rgba(196, 174, 140, (selected ? 0.11f : 0.07f) * hoverT);
            var rim = selected ? canvas.Tokens.BrassLight with { W = 0.55f } : canvas.Tokens.PaperLight with { W = 0.25f * hoverT };
            canvas.Renderer.Rect(cardR, tint, canvas.Tokens.RadiusInner * s, rim, 1f);
        }

        var (baseVal, baseInt, delta, xpFrac, raceMult) = ReadStat(lead, stat);
        float padX = 11f * s;
        float innerX = cardR.X + padX;
        float innerW = cardR.Width - padX * 2f;

        // Top row: attribute name + optional race XP bonus chip
        float topY = cardR.Y + 7f * s;
        float lblPx = 11f * s;
        float bonusW = DrawRaceBonusChip(canvas, innerX + innerW, topY, raceMult, s, alignRight: true);
        float maxLblW = MathF.Max(20f, innerW - bonusW - (bonusW > 0f ? 6f * s : 0f));
        string fittedLbl = canvas.Renderer.FitText(StatsWindow.StatLabel(stat), maxLblW, lblPx, 0.7f * s, uppercase: true);
        var lblCol = selected || hovered ? canvas.Tokens.BrassLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(fittedLbl, innerX, topY, lblPx, lblCol, 0.7f * s);

        // Middle row: large base level + delta on left, next-level % on right
        float numY = cardR.Y + 23f * s;
        float numPx = 22f * s;
        string baseText = baseInt.ToString(CultureInfo.InvariantCulture);
        float numW = canvas.Renderer.DrawText(baseText, innerX, numY, numPx, canvas.Tokens.PaperLight);

        if (delta != 0)
        {
            string deltaText = FormatDelta(delta);
            float dPx = 13f * s;
            float dY = numY + (canvas.Renderer.LineHeight(numPx) - canvas.Renderer.LineHeight(dPx)) * 0.65f;
            canvas.Renderer.DrawText(deltaText, innerX + numW + 6f * s, dY, dPx, delta > 0 ? canvas.Tokens.Good : canvas.Tokens.BadBright);
        }

        string pctText = ((int)(xpFrac * 100f)).ToString(CultureInfo.InvariantCulture) + "%";
        float pctPx = 11f * s;
        float pctW = canvas.Renderer.MeasureText(pctText, pctPx);
        float pctY = numY + canvas.Renderer.LineHeight(numPx) - canvas.Renderer.LineHeight(pctPx) - 2f * s;
        canvas.Renderer.DrawText(pctText, innerX + innerW - pctW, pctY, pctPx, canvas.Tokens.GreyedBright);

        // Bottom 3px XP progress hairline
        float barH = 3f * s;
        var trackR = new UiRect(innerX, cardR.Y + cardR.Height - 9f * s, innerW, barH);
        DrawXpHairline(canvas, trackR, xpFrac, selected || hovered, s);
    }

    #endregion

    #region Skills Grid

    /// <summary>
    /// Draws the 4 equal-width scrollable recessed Skills column wells.
    /// </summary>
    static void DrawSkillsGrid(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, UiRect r, float s)
    {
        float gap = ColGap * s;
        float colW = (r.Width - gap * 3f) / 4f;

        for (int col = 1; col <= 4; col++)
        {
            var colR = new UiRect(r.X + (col - 1) * (colW + gap), r.Y, colW, r.Height);
            DrawSkillColumn(canvas, player, lead, col, colR, s);
        }
    }

    /// <summary>
    /// Draws one recessed skill column with category headings, interactive stat rows, mod skills and optional scrollbar thumb.
    /// </summary>
    static void DrawSkillColumn(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, int column, UiRect colR, float s)
    {
        canvas.Well(colR);

        float padX = 8f * s;
        float padY = 6f * s;
        var innerR = new UiRect(colR.X + padX, colR.Y + padY, colR.Width - padX * 2f, colR.Height - padY * 2f);

        var stats = StatsWindow.StatPanels[column];
        var headings = StatsWindow.StatHeadings[column];
        var modEntries = ModSkills.Listed(ModSkills.All, (SkillColumn)column).ToList();

        bool hasAnyDelta = ColumnHasDelta(lead, stats);
        float contentH = MeasureColumnHeight(stats.Length, headings.Length, modEntries, s);
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x6200u, column), colR, contentH);

        canvas.Renderer.PushClip(innerR);

        float y = innerR.Y - scroll;
        bool drewHeading = false;

        for (int i = 0; i < stats.Length; i++)
        {
            for (int h = 0; h < headings.Length; h++)
            {
                if (headings[h].Before != i) continue;
                if (drewHeading) y += HeadingTopGap * s;
                DrawCategoryHeading(canvas, Loc.Tr(headings[h].Caption), new UiRect(innerR.X, y, innerR.Width, HeadingHeight * s), s);
                y += HeadingHeight * s;
                drewHeading = true;
            }

            var rowR = new UiRect(innerR.X, y, innerR.Width, SkillRowHeight * s);
            DrawVanillaSkillRow(canvas, player, lead, stats[i], column, i, rowR, innerR, hasAnyDelta, s);
            y += SkillRowHeight * s;
        }

        for (int i = 0; i < modEntries.Count; i++)
        {
            var (modIndex, heading) = modEntries[i];
            if (heading is not null)
            {
                if (drewHeading) y += HeadingTopGap * s;
                DrawCategoryHeading(canvas, Loc.Tr(heading), new UiRect(innerR.X, y, innerR.Width, HeadingHeight * s), s);
                y += HeadingHeight * s;
                drewHeading = true;
            }

            var rowR = new UiRect(innerR.X, y, innerR.Width, SkillRowHeight * s);
            DrawModSkillRow(canvas, player, lead, modIndex, column, rowR, innerR, hasAnyDelta, s);
            y += SkillRowHeight * s;
        }

        canvas.Renderer.PopClip();

        if (contentH > innerR.Height + 1f)
            DrawScrollThumb(canvas, colR, innerR.Height, contentH, scroll, s);
    }

    /// <summary>
    /// Draws a top-level section label (such as <c>ATTRIBUTES</c> or <c>SKILLS</c>) with an extending soft hairline rule.
    /// </summary>
    static void DrawSectionHeader(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 11f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float w = canvas.Renderer.DrawText(caption, r.X, textY, px, canvas.Tokens.BrassLight, 0.9f * s, uppercase: true);
        float ruleX = r.X + w + 8f * s;
        float ruleW = r.X + r.Width - ruleX;
        if (ruleW > 8f * s) canvas.Rule(ruleX, r.Y + r.Height * 0.5f, ruleW, soft: true);
    }

    /// <summary>
    /// Draws a category heading (uppercase brass label with a subtle extending hairline rule).
    /// </summary>
    static void DrawCategoryHeading(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 10.5f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float w = canvas.Renderer.DrawText(caption, r.X + 2f * s, textY, px, canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);
        float ruleX = r.X + w + 8f * s;
        float ruleW = r.X + r.Width - ruleX - 2f * s;
        if (ruleW > 8f * s)
            canvas.Rule(ruleX, r.Y + r.Height * 0.5f, ruleW, soft: true);
    }

    /// <summary>
    /// Draws one vanilla skill row with hover/select highlight, race XP bonus indicator, base level, aligned delta lane and 2px XP hairline.
    /// </summary>
    static void DrawVanillaSkillRow(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, StatsEnumerated stat, int column, int index,
        UiRect rowR, UiRect clipR, bool reserveDeltaLane, float s)
    {
        if (rowR.Y + rowR.Height < clipR.Y || rowR.Y > clipR.Y + clipR.Height) return;

        string statKey = ((int)stat).ToString(CultureInfo.InvariantCulture);
        ulong id = KitMotion.Id(0x6300u + (uint)column * 64u, index);
        var (baseVal, baseInt, delta, xpFrac, raceMult) = ReadStat(lead, stat);
        DrawSkillRowCore(canvas, player, id, statKey, StatsWindow.StatLabel(stat), baseInt, delta, xpFrac, raceMult,
            rowR, clipR, reserveDeltaLane, s);
    }

    /// <summary>
    /// Draws one code-mod skill row using the same layout and 2px XP hairline as vanilla skills.
    /// </summary>
    static void DrawModSkillRow(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, int modIndex, int column,
        UiRect rowR, UiRect clipR, bool reserveDeltaLane, float s)
    {
        if (rowR.Y + rowR.Height < clipR.Y || rowR.Y > clipR.Y + clipR.Height) return;

        string statKey = StatsWindow.ModSkillPrefix + modIndex.ToString(CultureInfo.InvariantCulture);
        ulong id = KitMotion.Id(0x6600u + (uint)column * 64u, modIndex);
        float val = lead?.ModSkills.ElementAtOrDefault(modIndex) ?? 0f;
        int whole = (int)MathF.Floor(val);
        float xpFrac = float.IsFinite(val) ? Math.Clamp(val - MathF.Floor(val), 0f, 1f) : 0f;
        DrawSkillRowCore(canvas, player, id, statKey, Loc.Tr(ModSkills.All[modIndex].Label), whole, 0, xpFrac, 1f,
            rowR, clipR, reserveDeltaLane, s);
    }

    /// <summary>
    /// Shared renderer for one skill row inside a column well.
    /// </summary>
    static void DrawSkillRowCore(KitCanvas canvas, PlayerInterface player, ulong id, string statKey, string label, int baseInt, int delta,
        float xpFrac, float raceMult, UiRect rowR, UiRect clipR, bool reserveDeltaLane, float s)
    {
        var hitR = rowR.Intersect(clipR);
        var (hovered, _, clicked, _, _) = hitR.Width > 0 && hitR.Height > 0
            ? canvas.Input.Interact(id, hitR)
            : (false, false, false, false, false);
        if (hovered || clicked) player.StatsWindow.SelectedStat = statKey;

        bool selected = player.StatsWindow.SelectedStat == statKey;
        if (selected || hovered)
        {
            var bg = UiTokens.Rgba(196, 174, 140, selected ? 0.14f : 0.08f);
            var rim = selected ? canvas.Tokens.BrassLight with { W = 0.36f } : (Vector4?)null;
            canvas.Renderer.Rect(rowR, bg, 3f * s, rim, selected ? 1f : 0f);
        }

        float padL = 5f * s;
        float padR = 4f * s;
        float barH = 2f * s;
        float textH = rowR.Height - barH - 1f * s;
        float rightEdge = rowR.X + rowR.Width - padR;

        float deltaLaneW = reserveDeltaLane ? 24f * s : 0f;
        float valPx = 12.5f * s;
        string baseText = baseInt.ToString(CultureInfo.InvariantCulture);
        float baseW = canvas.Renderer.MeasureText(baseText, valPx);
        float valRight = rightEdge - deltaLaneW;
        float valY = rowR.Y + (textH - canvas.Renderer.LineHeight(valPx)) * 0.5f;
        canvas.Renderer.DrawText(baseText, valRight - baseW, valY, valPx, canvas.Tokens.PaperLight);

        if (delta != 0)
        {
            string deltaText = FormatDelta(delta);
            float dPx = 11.5f * s;
            float dW = canvas.Renderer.MeasureText(deltaText, dPx);
            float dY = rowR.Y + (textH - canvas.Renderer.LineHeight(dPx)) * 0.5f;
            canvas.Renderer.DrawText(deltaText, rightEdge - dW, dY, dPx, delta > 0 ? canvas.Tokens.Good : canvas.Tokens.BadBright);
        }

        // Optional inline race XP bonus indicator to the left of the base number
        float bonusRight = valRight - MathF.Max(baseW, 18f * s) - 5f * s;
        float bonusW = 0f;
        if (StatsWindow.FormatRaceBonus(raceMult) is { } bonusText)
        {
            float bPx = 11.5f * s;
            bonusW = canvas.Renderer.MeasureText(bonusText, bPx);
            float bY = rowR.Y + (textH - canvas.Renderer.LineHeight(bPx)) * 0.5f;
            var bCol = (raceMult > 1f ? canvas.Tokens.Good : canvas.Tokens.BadBright) with { W = 0.85f };
            canvas.Renderer.DrawText(bonusText, bonusRight - bonusW, bY, bPx, bCol);
            bonusW += 6f * s;
        }

        float lblPx = 12f * s;
        float lblY = rowR.Y + (textH - canvas.Renderer.LineHeight(lblPx)) * 0.5f;
        float maxLblW = MathF.Max(16f, bonusRight - bonusW - (rowR.X + padL) - 4f * s);
        string fittedLbl = canvas.Renderer.FitText(label, maxLblW, lblPx);
        var lblCol = selected || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(fittedLbl, rowR.X + padL, lblY, lblPx, lblCol);

        var trackR = new UiRect(rowR.X + padL, rowR.Y + rowR.Height - barH, rowR.Width - padL - padR, barH);
        DrawXpHairline(canvas, trackR, xpFrac, selected || hovered, s);
    }

    #endregion

    #region Detail Bar

    /// <summary>
    /// Draws the bottom two-pane Stat Detail well: left (title, next-level progress bar, Stats Affected), right (Training, Description).
    /// </summary>
    static void DrawDetailBar(KitCanvas canvas, PlayerInterface player, CharacterSnapshot? lead, UiRect detailR, float s)
    {
        canvas.Well(detailR);

        if (!TryResolveSelectedStat(player, lead, out var selected))
        {
            canvas.DrawCenteredText(Loc.Tr("Hover a stat to inspect its effects and training"), detailR, 12.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float leftW = DetailLeftWidth * s;
        var leftR = new UiRect(detailR.X, detailR.Y, leftW, detailR.Height);
        var rightR = new UiRect(detailR.X + leftW + 1f, detailR.Y, detailR.Width - leftW - 1f, detailR.Height);

        canvas.Renderer.Rect(new UiRect(detailR.X + leftW, detailR.Y + 8f * s, 1f, detailR.Height - 16f * s), canvas.Tokens.PlateRimSoft);

        DrawDetailLeftPane(canvas, player, selected, leftR, s);
        DrawDetailRightPane(canvas, player, selected, rightR, s);
    }

    /// <summary>
    /// Draws the left detail pane: stat title + level/delta, Next Level bar with race XP badge, and scrollable Stats Affected readouts.
    /// </summary>
    static void DrawDetailLeftPane(KitCanvas canvas, PlayerInterface player, in SelectedStatInfo info, UiRect r, float s)
    {
        float padX = 12f * s;
        float padY = 8f * s;
        float x = r.X + padX;
        float w = r.Width - padX * 2f;
        float y = r.Y + padY;

        // Stat title and current level/delta
        float titlePx = 15f * s;
        string levelText = info.BaseInt.ToString(CultureInfo.InvariantCulture);
        float levelW = canvas.Renderer.MeasureText(levelText, 14f * s);
        string? deltaText = info.Delta != 0 ? FormatDelta(info.Delta) : null;
        float deltaW = deltaText is not null ? canvas.Renderer.MeasureText(deltaText, 12f * s) + 5f * s : 0f;
        string fittedTitle = canvas.Renderer.FitText(info.Title, MathF.Max(20f, w - levelW - deltaW - 8f * s), titlePx);
        canvas.Renderer.DrawText(fittedTitle, x, y, titlePx, canvas.Tokens.PaperLight);

        float valY = y + (canvas.Renderer.LineHeight(titlePx) - canvas.Renderer.LineHeight(14f * s)) * 0.5f;
        canvas.Renderer.DrawText(levelText, x + w - deltaW - levelW, valY, 14f * s, canvas.Tokens.PaperLight);
        if (deltaText is not null)
        {
            float dY = y + (canvas.Renderer.LineHeight(titlePx) - canvas.Renderer.LineHeight(12f * s)) * 0.5f;
            canvas.Renderer.DrawText(deltaText, x + w - deltaW + 5f * s, dY, 12f * s,
                info.Delta > 0 ? canvas.Tokens.Good : canvas.Tokens.BadBright);
        }

        y += canvas.Renderer.LineHeight(titlePx) + 4f * s;

        // Next level label, race XP chip, percentage and progress bar
        float metaPx = 11f * s;
        float metaH = canvas.Renderer.LineHeight(metaPx);
        canvas.Renderer.DrawText(player.StatsWindow.StatHelp.TextAt(220), x, y, metaPx, canvas.Tokens.GreyedBright);

        string pctText = ((int)(info.XpFrac * 100f)).ToString(CultureInfo.InvariantCulture) + "%";
        float pctW = canvas.Renderer.MeasureText(pctText, metaPx);
        canvas.Renderer.DrawText(pctText, x + w - pctW, y, metaPx, canvas.Tokens.PaperLight);
        DrawRaceBonusChip(canvas, x + w - pctW - 6f * s, y - 1f * s, info.RaceMultiplier, s, alignRight: true);

        y += metaH + 3f * s;
        canvas.ProgressBar(KitMotion.Id(0x6400u), new UiRect(x, y, w, 6f * s), info.XpFrac, smooth: false);
        y += 10f * s;

        // Stats Affected section
        if (info.Help.Affected.Count == 0) return;

        float headPx = 10.5f * s;
        string affectedHeading = player.StatsWindow.StatHelp.TextAt(681).TrimEnd(':');
        canvas.Renderer.DrawText(affectedHeading, x, y, headPx, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
        y += canvas.Renderer.LineHeight(headPx) + 3f * s;

        float availH = MathF.Max(0f, r.Y + r.Height - padY - y);
        if (availH < 10f * s) return;

        var listR = new UiRect(x, y, w, availH);
        float rowH = 15.5f * s;
        float contentH = info.Help.Affected.Count * rowH;
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x6410u), listR, contentH);

        canvas.Renderer.PushClip(listR);
        float rowY = listR.Y - scroll;
        for (int i = 0; i < info.Help.Affected.Count; i++)
        {
            string affectedLabel = info.Help.Affected[i];
            var readout = info.Readouts.FirstOrDefault(rd => Loc.Tr(rd.Label) == affectedLabel);
            var ink = readout.Main ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
            string cleanLabel = affectedLabel.TrimEnd(':');
            canvas.KeyValueRow(new UiRect(x, rowY, w, rowH), cleanLabel, readout.Value ?? "", ink, 11.5f);
            rowY += rowH;
        }

        canvas.Renderer.PopClip();
        if (contentH > listR.Height + 1f)
            DrawScrollThumb(canvas, new UiRect(r.X, listR.Y, r.Width, listR.Height), listR.Height, contentH, scroll, s);
    }

    /// <summary>
    /// Draws the right detail pane: the Training strip and the word-wrapped Description body, scrolled together so a long Training list cannot
    /// push the description out of the pane.
    /// </summary>
    static void DrawDetailRightPane(KitCanvas canvas, PlayerInterface player, in SelectedStatInfo info, UiRect r, float s)
    {
        float padX = 12f * s;
        float padY = 8f * s;
        var paneR = new UiRect(r.X + padX, r.Y + padY, r.Width - padX * 2f, MathF.Max(0f, r.Height - padY * 2f));
        if (paneR.Height < 10f * s) return;

        string training = string.Join(", ", info.Help.Training);
        string description = player.StatsWindow.FormatDescriptionBody(info.Help, info.RaceMultiplier);
        var lines = canvas.Renderer.WrapText(description, paneR.Width, DescriptionPx * s);
        float descriptionH = DetailHeadingHeight(canvas, s) + lines.Count * DescriptionStep(canvas, s);
        float contentH = TrainingHeight(canvas, info, training, paneR.Width, s) + descriptionH;
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x6420u), paneR, contentH);

        canvas.Renderer.PushClip(paneR);
        float y = DrawTraining(canvas, player, info, training, paneR.X, paneR.Y - scroll, paneR.Width, s);
        DrawDescription(canvas, player, lines, paneR, y, s);
        canvas.Renderer.PopClip();

        if (contentH > paneR.Height + 1f)
            DrawScrollThumb(canvas, new UiRect(r.X, paneR.Y, r.Width, paneR.Height), paneR.Height, contentH, scroll, s);
    }

    /// <summary>
    /// A right-pane heading's height with the gap under it.
    /// </summary>
    static float DetailHeadingHeight(KitCanvas canvas, float s) => canvas.Renderer.LineHeight(DetailHeadingPx * s) + 2f * s;

    /// <summary>
    /// The step from one wrapped description line to the next.
    /// </summary>
    static float DescriptionStep(KitCanvas canvas, float s) => canvas.Renderer.LineHeight(DescriptionPx * s) + DescriptionLineGap * s;

    /// <summary>
    /// The Training strip's height in a pane <paramref name="width"/> wide (<see cref="DrawTraining"/>): its heading, the wrapped list and the rule
    /// under it; 0 without training ways.
    /// </summary>
    static float TrainingHeight(KitCanvas canvas, in SelectedStatInfo info, string training, float width, float s)
    {
        if (info.Help.Training.Count == 0) return 0f;

        float step = canvas.Renderer.LineHeight(TrainingPx * s) + 1f * s;
        return DetailHeadingHeight(canvas, s) + canvas.Renderer.WrapText(training, width, TrainingPx * s).Count * step + 9f * s;
    }

    /// <summary>
    /// Draws the Training heading, the wrapped list and a rule from <paramref name="y"/>; returns the top of what follows.
    /// </summary>
    static float DrawTraining(KitCanvas canvas, PlayerInterface player, in SelectedStatInfo info, string training, float x, float y, float w, float s)
    {
        if (info.Help.Training.Count == 0) return y;

        string trainingHeading = player.StatsWindow.StatHelp.TextAt(684).TrimEnd(':');
        canvas.Renderer.DrawText(trainingHeading, x, y, DetailHeadingPx * s, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
        y += DetailHeadingHeight(canvas, s);

        y += canvas.Renderer.DrawWrappedText(training, x, y, w, TrainingPx * s, canvas.Tokens.PaperLight, 1f * s) + 4f * s;
        canvas.Rule(x, y, w, soft: true);
        return y + 5f * s;
    }

    /// <summary>
    /// Draws the Description heading and the description's wrapped <paramref name="lines"/> from <paramref name="y"/>, only the lines within
    /// <paramref name="paneR"/>.
    /// </summary>
    static void DrawDescription(KitCanvas canvas, PlayerInterface player, IReadOnlyList<string> lines, UiRect paneR, float y, float s)
    {
        string descHeading = player.StatsWindow.StatHelp.TextAt(440).TrimEnd(':');
        canvas.Renderer.DrawText(descHeading, paneR.X, y, DetailHeadingPx * s, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
        y += DetailHeadingHeight(canvas, s);

        float step = DescriptionStep(canvas, s);
        for (int i = 0; i < lines.Count; i++)
        {
            if (y + step >= paneR.Y && y <= paneR.Y + paneR.Height && lines[i].Length > 0)
                canvas.Renderer.DrawText(lines[i], paneR.X, y, DescriptionPx * s, canvas.Tokens.Main);
            y += step;
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Resolved data for the stat currently displayed in the bottom detail bar.
    /// </summary>
    readonly record struct SelectedStatInfo(
        string Title,
        StatHelpCatalog.Help Help,
        IReadOnlyList<StatReadout> Readouts,
        int BaseInt,
        int Delta,
        float XpFrac,
        float RaceMultiplier);

    /// <summary>
    /// Resolves <see cref="StatsWindow.SelectedStat"/> into a <see cref="SelectedStatInfo"/>; returns <see langword="false"/> when none is selected.
    /// </summary>
    static bool TryResolveSelectedStat(PlayerInterface player, CharacterSnapshot? lead, out SelectedStatInfo info)
    {
        var stats = player.StatsWindow;
        if (stats.SelectedModSkill() is { } modIndex)
        {
            var skill = ModSkills.All[modIndex];
            var help = new StatHelpCatalog.Help(skill.Description, skill.Affects, skill.Training, "");
            float val = lead?.ModSkills.ElementAtOrDefault(modIndex) ?? 0f;
            float xp = float.IsFinite(val) ? Math.Clamp(val - MathF.Floor(val), 0f, 1f) : 0f;
            info = new(Loc.Tr(skill.Label), help, [], (int)MathF.Floor(val), 0, xp, 1f);
            return true;
        }

        if (!int.TryParse(stats.SelectedStat, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            || id <= 0 || id >= StatsInfo.Count)
        {
            info = default;
            return false;
        }

        var stat = (StatsEnumerated)id;
        var (_, baseInt, delta, xpFrac, raceMult) = ReadStat(lead, stat);
        var readouts = lead?.Hud?.StatReadouts?.GetValueOrDefault(stat) ?? [];
        info = new(StatsWindow.StatLabel(stat), stats.StatHelp.For(stat), readouts, baseInt, delta, xpFrac, raceMult);
        return true;
    }

    /// <summary>
    /// Reads a vanilla stat's base level, effective modifier delta, fractional XP progress and race XP multiplier from <paramref name="lead"/>.
    /// </summary>
    internal static (float BaseVal, int BaseInt, int Delta, float XpFrac, float RaceMult) ReadStat(CharacterSnapshot? lead, StatsEnumerated stat)
    {
        int id = (int)stat;
        float baseVal = lead?.AllSkills.ElementAtOrDefault(id) ?? 0f;
        int baseInt = float.IsFinite(baseVal) ? (int)MathF.Floor(baseVal) : 0;
        float xpFrac = float.IsFinite(baseVal) ? Math.Clamp(baseVal - MathF.Floor(baseVal), 0f, 1f) : 0f;

        int delta = 0;
        if (lead?.Hud?.EffectiveSkills is { Count: > 0 } effList && id < effList.Count)
        {
            float effVal = effList[id];
            if (float.IsFinite(effVal) && MathF.Abs(effVal - baseVal) >= 0.001f)
                delta = (int)MathF.Floor(effVal) - baseInt;
        }

        float raceMult = lead?.SkillXpMultipliers.ElementAtOrDefault(id) ?? 1f;
        return (baseVal, baseInt, delta, xpFrac, raceMult);
    }

    /// <summary>
    /// Returns whether any vanilla stat in <paramref name="stats"/> currently has a non-zero effective modifier delta.
    /// </summary>
    static bool ColumnHasDelta(CharacterSnapshot? lead, StatsEnumerated[] stats)
    {
        for (int i = 0; i < stats.Length; i++)
        {
            if (ReadStat(lead, stats[i]).Delta != 0) return true;
        }

        return false;
    }

    /// <summary>
    /// Computes the total vertical height of a skill column's headings and rows.
    /// </summary>
    static float MeasureColumnHeight(int vanillaCount, int vanillaHeadings, List<(int Index, string? Heading)> modEntries, float s)
    {
        int headings = vanillaHeadings + modEntries.Count(e => e.Heading is not null);
        int rows = vanillaCount + modEntries.Count;
        float extraGaps = Math.Max(0, headings - 1) * HeadingTopGap * s;
        return headings * HeadingHeight * s + extraGaps + rows * SkillRowHeight * s;
    }

    /// <summary>
    /// Formats a signed effective modifier delta (<c>+N</c> or <c>-N</c>).
    /// </summary>
    static string FormatDelta(int delta) => delta > 0
        ? "+" + delta.ToString(CultureInfo.InvariantCulture)
        : delta.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Draws a compact race XP bonus pill (<c>+20%</c> / <c>-20%</c>) when <paramref name="multiplier"/> differs from 1; returns its pixel width.
    /// </summary>
    static float DrawRaceBonusChip(KitCanvas canvas, float anchorX, float y, float multiplier, float s, bool alignRight)
    {
        if (StatsWindow.FormatRaceBonus(multiplier) is not { } text) return 0f;

        float px = 11.5f * s;
        float textW = canvas.Renderer.MeasureText(text, px);
        float textH = canvas.Renderer.LineHeight(px);
        float chipW = textW + 8f * s;
        float chipH = textH + 2f * s;
        float chipX = alignRight ? anchorX - chipW : anchorX;

        bool positive = multiplier > 1f;
        var accent = positive ? canvas.Tokens.Good : canvas.Tokens.BadBright;
        var chipR = new UiRect(chipX, y, chipW, chipH);
        canvas.Renderer.Rect(chipR, accent with { W = 0.14f }, 3f * s, accent with { W = 0.35f }, 1f);
        canvas.Renderer.DrawText(text, chipX + 4f * s, y + 1f * s, px, accent);
        return chipW;
    }

    /// <summary>
    /// Draws the slim XP progress hairline at <paramref name="trackR"/>.
    /// </summary>
    static void DrawXpHairline(KitCanvas canvas, UiRect trackR, float xpFrac, bool highlighted, float s)
    {
        canvas.Renderer.Rect(trackR, UiTokens.Rgba(8, 6, 5, 0.80f), 1f * s);
        float clamped = Math.Clamp(xpFrac, 0f, 1f);
        if (clamped <= 0.005f) return;

        var fillCol = highlighted ? canvas.Tokens.BrassLight with { W = 0.85f } : canvas.Tokens.Main with { W = 0.52f };
        canvas.Renderer.Rect(new UiRect(trackR.X, trackR.Y, trackR.Width * clamped, trackR.Height), fillCol, 1f * s);
    }

    /// <summary>
    /// Draws a subtle 3px vertical scrollbar thumb along the right inner edge of a scrollable well.
    /// </summary>
    static void DrawScrollThumb(KitCanvas canvas, UiRect wellR, float viewH, float contentH, float scroll, float s)
    {
        float maxScroll = MathF.Max(1f, contentH - viewH);
        float trackH = MathF.Max(16f * s, viewH - 4f * s);
        float thumbH = Math.Clamp(trackH * (viewH / contentH), 18f * s, trackH);
        float thumbY = wellR.Y + 4f * s + (scroll / maxScroll) * (trackH - thumbH);
        var thumbR = new UiRect(wellR.X + wellR.Width - 5f * s, thumbY, 3f * s, thumbH);
        canvas.Renderer.Rect(thumbR, canvas.Tokens.Main with { W = 0.35f }, 1.5f * s);
    }

    #endregion
}
