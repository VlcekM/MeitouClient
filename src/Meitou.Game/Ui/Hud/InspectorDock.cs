using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Bottom-left native Meitou HUD Inspector dock (<c>428 x 248</c> logical units, taller when its placement sets a
/// <see cref="HudDockPlacement.Height"/>: the body plate takes the extra height, so more stat, mod and medical rows show without scrolling).
/// Renders Character mode (bounty/status badge, expandable Stats &amp; Vitals drawer, parchment header with optional katana ornament,
/// left state/stats with two-lane deltas and XP hairlines, right Rib Cage or Clean Bars medical rows)
/// and, while a building is selected, its panel instead (<see cref="BuildingInspector"/>).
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
    /// Tallest logical height HUD Edit Mode lets the player drag the dock to.
    /// </summary>
    public const float MaxLogicalHeight = 1000f;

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
    internal const float LeftColumnWidth = 192f;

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
    /// The Building / World-Object mode, drawn instead of the character's while a building is selected.
    /// </summary>
    readonly BuildingInspector _building = new();

    /// <summary>
    /// Cached formatted speed text for <see cref="DrawAdvancedStatsButton"/>.
    /// </summary>
    ((int Rounded, SpeedUnit Unit) Key, string Text) _speedCache;

    /// <summary>
    /// Pre-formatted non-negative integers (<c>0..999</c>) so per-frame stat rows avoid <see cref="int.ToString"/> allocations.
    /// </summary>
    static readonly string[] IntStrings = CreateIntStrings(1000);

    /// <summary>
    /// Pre-formatted positive modifier deltas (<c>+1..+299</c>) so stat rows avoid interpolated string allocations.
    /// </summary>
    static readonly string[] PlusDeltaStrings = CreateDeltaStrings("+", 300);

    /// <summary>
    /// Pre-formatted negative modifier deltas (<c>-1..-299</c>) so stat rows avoid interpolated string allocations.
    /// </summary>
    static readonly string[] MinusDeltaStrings = CreateDeltaStrings("-", 300);

    /// <summary>
    /// Cached formatted tooltip entry paired with its optional header text.
    /// </summary>
    sealed record TooltipCacheEntry(string? Text, string Formatted);

    /// <summary>
    /// Weak-keyed cache mapping immutable snapshot/line tooltip row lists to their formatted multiline strings.
    /// </summary>
    static readonly ConditionalWeakTable<IReadOnlyList<(string Key, string Value)>, TooltipCacheEntry> TooltipCache = new();

    /// <summary>
    /// Reusable tooltip builder used on cache misses in <see cref="FormatTooltip"/>.
    /// </summary>
    [ThreadStatic]
    static StringBuilder? s_tooltipBuilder;

    /// <summary>
    /// Builds the pre-formatted <c>0..count-1</c> string lookup table.
    /// </summary>
    static string[] CreateIntStrings(int count)
    {
        var arr = new string[count];
        for (int i = 0; i < count; i++) arr[i] = i.ToString(CultureInfo.InvariantCulture);
        return arr;
    }

    /// <summary>
    /// Builds the pre-formatted signed delta lookup table (<c>prefix + 1..count-1</c>).
    /// </summary>
    static string[] CreateDeltaStrings(string prefix, int count)
    {
        var arr = new string[count];
        arr[0] = "";
        for (int i = 1; i < count; i++) arr[i] = prefix + i.ToString(CultureInfo.InvariantCulture);
        return arr;
    }

    /// <summary>
    /// Formats an integer value using cached strings for small non-negative values.
    /// </summary>
    static string FormatStatInt(int value) =>
        (uint)value < (uint)IntStrings.Length ? IntStrings[value] : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats a stat delta string (<c>+N</c> / <c>-N</c>) using cached strings for common deltas.
    /// </summary>
    static string? FormatDelta(int delta) => delta > 0
        ? (delta < PlusDeltaStrings.Length ? PlusDeltaStrings[delta] : "+" + delta.ToString(CultureInfo.InvariantCulture))
        : delta < 0
            ? (-delta < MinusDeltaStrings.Length ? MinusDeltaStrings[-delta] : delta.ToString(CultureInfo.InvariantCulture))
            : null;

    /// <summary>
    /// Live top Y coordinate (framebuffer pixels) of the inspector stack, including open drawer or bounty badge.
    /// </summary>
    public float LiveTopY { get; private set; }

    /// <summary>
    /// Live screen-space bounding rectangle of the main inspector plate (header + body).
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// Last animated drawer openness (<c>0..1</c>) and cached <see cref="LiveTopY"/> for retained dock replay.
    /// </summary>
    float _lastDrawerOpen, _cachedLiveTopY;

    /// <summary>
    /// The character the bars show (<see cref="ShowSubject"/>): its id, whether its selected-only figures (<see cref="CharacterSnapshot.Hud"/>)
    /// are there yet, and the world, as a load can give the same id again.
    /// </summary>
    KitMotion.ShownSubject<(CharacterId Lead, bool Hud, bool Current, long World)> _shownLead;

    /// <summary>
    /// The building the bars show (<see cref="ShowSubject"/>): its instance and the world.
    /// </summary>
    KitMotion.ShownSubject<(string Instance, long World)> _shownBuilding;

    /// <summary>
    /// The skill the drawer's skill cell shows (null: none in use), so its bar takes a newly shown skill's progress at once.
    /// </summary>
    KitMotion.ShownSubject<StatsEnumerated?> _shownSkill;

    /// <summary>
    /// Stable retained-slice ID for the left inspector dock.
    /// </summary>
    const ulong DockCacheId = 0xD0C1_0001UL;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the left inspector dock for either the focused building or the lead character; <paramref name="colourBars"/> draws the character's
    /// medical bars in the flat Colour look instead of the paper textures.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH,
        float baseScale, bool cleanBars, bool katanaDecor, bool statHairlines = true, Action<UiRect, bool>? drawModSections = null,
        bool cacheAllowed = false, ulong themeHash = 0, bool colourBars = false, bool effectiveStats = true)
    {
        if (!placement.Visible)
        {
            HideSubjects();
            return;
        }

        var building = player.BuildingSelection.BuildingFocus();
        var lead = building is null ? player.Lead() : null;
        if (building is null && lead is null)
        {
            HideSubjects();
            LastBounds = default;
            LiveTopY = viewportH;
            return;
        }

        bool fresh = ShowSubject(player, building, lead);
        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        float logicalH = ResolvedHeight(placement, viewportH, baseScale);
        var bounds = placement.ResolveRect(viewportW, viewportH, LogicalWidth, logicalH, baseScale);
        LastBounds = bounds;
        LiveTopY = bounds.Y;
        canvas.Input.RegisterHitArea(bounds);

        var ptr = canvas.Input.Pointer;
        var hoverGuard = new UiRect(bounds.X - 4f, bounds.Y - 40f * s, bounds.Width + 8f, bounds.Height + 44f * s);
        bool canCache = cacheAllowed && building is null && lead is not null && !player.InfoExpanded && _lastDrawerOpen <= 0.02f
            && drawModSections is null && !hoverGuard.Contains(ptr.X, ptr.Y);
        bool recording = false;
        if (canCache && lead is not null)
        {
            ulong hash = (uint)HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(player.Session.CurrentSnapshot),
                lead.Id,
                (cleanBars, katanaDecor, statHairlines, colourBars, effectiveStats, lead.RunSpeed, player.SpeedUnit),
                bounds, s, themeHash);
            if (canvas.Renderer.TryReplayOrBeginDock(DockCacheId, hash))
            {
                LiveTopY = _cachedLiveTopY > 0f ? _cachedLiveTopY : bounds.Y;
                canvas.Scale = prevScale;
                return;
            }

            recording = true;
        }

        float headH = HeadHeight * s;
        float gap = 6f * s;
        var headR = new UiRect(bounds.X, bounds.Y, bounds.Width, headH);
        var bodyR = new UiRect(bounds.X, bounds.Y + headH + gap, bounds.Width, (BodyHeight + logicalH - LogicalHeight) * s);

        using (canvas.Motion.SnapBars(fresh))
        {
            if (building is not null) _building.Draw(canvas, player, building, headR, bodyR, s, drawModSections);
            else DrawCharacter(canvas, player, lead!, headR, bodyR, s, viewportH, cleanBars, colourBars, katanaDecor, statHairlines,
                effectiveStats, drawModSections);
        }

        if (recording)
        {
            _cachedLiveTopY = LiveTopY;
            canvas.Renderer.EndDock();
        }

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// The dock's logical height at <paramref name="placement"/> in a viewport <paramref name="viewportH"/> tall at base HUD scale
    /// <paramref name="baseScale"/>: its custom <see cref="HudDockPlacement.Height"/> held to <see cref="LogicalHeight"/>..<see cref="MaxLogicalHeight"/>
    /// and to the viewport less <see cref="HudDockPlacement.ViewportMargin"/> (as HUD Edit Mode's resize is), so a height saved on a taller screen or at a smaller
    /// scale still fits; else <see cref="LogicalHeight"/>.
    /// </summary>
    public static float ResolvedHeight(HudDockPlacement placement, float viewportH, float baseScale)
    {
        if (placement.Height is not { } h) return LogicalHeight;

        float dockScale = MathF.Max(0.1f, baseScale * placement.Scale);
        float fits = (viewportH - HudDockPlacement.ViewportMargin * baseScale) / dockScale;
        return Math.Clamp(h, LogicalHeight, MathF.Max(LogicalHeight, MathF.Min(MaxLogicalHeight, fits)));
    }

    #endregion

    #region Character Mode

    /// <summary>
    /// Notes the dock's subject this frame, the building, else the lead character; true when it is newly shown, so its bars start at its own
    /// figures (<see cref="KitMotion.SnapBars"/>). A replica shows a newly picked character's panels as they last came, so its figures count as newly
    /// shown again when the server's come (#4227). Called before the cached replay, so a replayed frame still counts as showing it.
    /// </summary>
    bool ShowSubject(PlayerInterface player, BuildingSelection.SelectedBuilding? building, CharacterSnapshot? lead)
    {
        long world = player.Session.Epoch;
        if (building is not null)
        {
            _shownLead.Hide();
            return _shownBuilding.Show((building.Instance, world));
        }

        _shownBuilding.Hide();
        return _shownLead.Show((lead!.Id, lead.Hud is not null, player.Session.PanelsAreCurrent(lead.Id), world));
    }

    /// <summary>
    /// Notes that the dock shows neither a character nor a building this frame.
    /// </summary>
    void HideSubjects()
    {
        _shownLead.Hide();
        _shownBuilding.Hide();
    }

    /// <summary>
    /// Draws the lead character's header, body and Stats &amp; Vitals drawer.
    /// </summary>
    void DrawCharacter(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect headR, UiRect bodyR, float s, float viewportH,
        bool cleanBars, bool colourBars, bool katanaDecor, bool statHairlines, bool effectiveStats, Action<UiRect, bool>? drawModSections)
    {
        float fullDrawerH = 114f * s;
        bool dropDown = headR.Y < fullDrawerH + 20f * s && (viewportH - (bodyR.Y + bodyR.Height)) > headR.Y;

        DrawCharacterExtras(canvas, player, lead, headR, bodyR, s, dropDown);
        DrawCharacterInspector(canvas, player, lead, headR, bodyR, s, cleanBars, colourBars, katanaDecor, statHairlines, effectiveStats, dropDown,
            drawModSections);
    }

    /// <summary>
    /// Draws the optional floating Bounty/Status badge and expandable Stats &amp; Vitals drawer,
    /// opening upward above the parchment header or dropping downward below the body when near the top edge.
    /// </summary>
    void DrawCharacterExtras(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect headR, UiRect bodyR, float s, bool dropDown)
    {
        float topCursorY = headR.Y;
        float bottomCursorY = bodyR.Y + bodyR.Height;

        float drawerOpen = canvas.Motion.Approach(KitMotion.Id(0x101u), player.InfoExpanded ? 1f : 0f, KitMotion.DrawerTau);
        _lastDrawerOpen = drawerOpen;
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
                statusLine.Label, statusLine.Value, canvas.Tokens.BadBright, 12f, BadgeTooltip(player, lead, statusLine), statusLine.StrikeValue);
            if (!badgeBelow) topCursorY = badgeR.Y;
        }

        LiveTopY = topCursorY;
    }

    /// <summary>
    /// The badge's tooltip: the classic bounty panel's rows (each faction's bounty and crimes, or the status and slave rows) or a code mod's own status
    /// tooltip, else the line's own.
    /// </summary>
    static string? BadgeTooltip(PlayerInterface player, CharacterSnapshot lead, PlayerInterface.HudLine statusLine)
    {
        var rows = player.TooltipRuntime.BountyPanelRows(lead);
        string? text = statusLine.Tooltip ?? (rows is null ? player.ModOwnStatus(lead)?.Tooltip : null);

        return FormatTooltip(text, rows);
    }

    /// <summary>
    /// Shows the faction's visible players alongside the drawer title, with the full list on hover.
    /// </summary>
    static void DrawPlayers(KitCanvas canvas, PlayerInterface player, int faction, UiRect row, float titleW, float s)
    {
        var (names, count, _) = player.StealthView.FactionPlayers(faction);
        if (count == 0) return;

        float available = row.Width - titleW - 12f * s;
        if (available <= 0f) return;

        string text = count == 1 ? Loc.Tr("Player: {1}", names) : Loc.Tr("Players: {1}", names);
        float px = 12f * s;
        string shown = canvas.Renderer.FitText(text, available, px);
        float width = canvas.Renderer.MeasureText(shown, px);
        var bounds = new UiRect(row.X + row.Width - width, row.Y, width, row.Height);
        canvas.Renderer.DrawText(shown, bounds.X, bounds.Y, px, canvas.Tokens.PaperLight);

        if (shown != text) canvas.Input.Interact(KitMotion.Id(0x13D1u), bounds, text);
    }

    /// <summary>
    /// Draws the expandable <c>Stats &amp; Vitals</c> (<c>xp-popout</c>) content: 4 XP rate bars + 3-column vitals strip.
    /// </summary>
    void DrawVitalsDrawerContent(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, ExtendedStats ext, UiRect r, float s)
    {
        float padX = 14f * s;
        float y = r.Y + 9f * s;
        float innerW = r.Width - padX * 2f;

        var headRow = new UiRect(r.X + padX, y, innerW, 15f * s);
        float titleW = canvas.Renderer.DrawText(Loc.Tr("Stats & Vitals"), headRow.X, headRow.Y, 12f * s, canvas.Tokens.BrassLight,
            0.8f * s, uppercase: true);
        if (lead.IsPlayer) DrawPlayers(canvas, player, lead.Faction, headRow, titleW, s);

        y += 19f * s;

        var extLines = HudPanels.ExtendedLines(lead, player.SpeedUnit);
        string? ExtTip(int idx) => idx < extLines.Length ? FormatTooltip(extLines[idx].Tooltip, extLines[idx].TooltipRows) : null;

        // 2x2 XP rate progress bars
        float colGap = 18f * s;
        float colW = (innerW - colGap) * 0.5f;
        float cellH = 22f * s;
        DrawXpCell(canvas, KitMotion.Id(0x110u, 0), new UiRect(r.X + padX, y, colW, cellH),
            Loc.TrIn("inspector", "Athletics XP"), $"{(int)(ext.AthleticsXp * 100)}%", ext.AthleticsXp, s, ExtTip(0));
        DrawXpCell(canvas, KitMotion.Id(0x110u, 1), new UiRect(r.X + padX + colW + colGap, y, colW, cellH),
            Loc.Tr("Strength XP"), $"{(int)(ext.StrengthXp * 100)}%", ext.StrengthXp, s, ExtTip(1));
        y += cellH + 5f * s;

        DrawXpCell(canvas, KitMotion.Id(0x110u, 2), new UiRect(r.X + padX, y, colW, cellH),
            Loc.TrIn("inspector", "Toughness XP"), $"{(int)MathF.Round(ext.ToughnessXp)}x", Math.Clamp(ext.ToughnessXp / 4f, 0f, 1f), s, ExtTip(2));
        DrawSkillXpCell(canvas, player, lead, new UiRect(r.X + padX + colW + colGap, y, colW, cellH), s);
        y += cellH + 7f * s;

        // 3-column vitals strip
        float runDisplay = SpeedUnits.Of(ShownSpeed(lead, ext), player.SpeedUnit);
        string unitLbl = SpeedUnits.Label(player.SpeedUnit);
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
    /// Draws the current skill's cell: its level, the bar filled by the trained level's progress (as the stat rows' hairlines) and the left column's
    /// Skill line tooltip. A character that stops at a waypoint uses no skill for a moment, which empties the cell; running on, the bar shows the
    /// progress it had at once instead of filling up from nothing.
    /// </summary>
    void DrawSkillXpCell(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect r, float s)
    {
        ulong id = KitMotion.Id(0x110u, 3);
        using var snap = canvas.Motion.SnapBars(_shownSkill.Show(lead.Hud?.Skill?.Stat));
        if (lead.Hud?.Skill is not { } skill)
        {
            DrawXpCell(canvas, id, r, Loc.Tr("Combat XP"), "-", 0f, s);
            return;
        }

        var line = HudPanels.SkillLine(skill, player.SpeedUnit);
        float progress = MeitouStatsWindow.ReadStat(lead, skill.Stat).XpFrac;

        // The Faithful line's value is the sim's level rounded as the original does; this cell sits above the trained level's progress bar
        // and the tooltip's Total (truncated), so a stat's level shows truncated as the stat rows do (23.6 reads 23, not 24). Swimming's value is
        // a speed, which the left column shows: here its trained level. The accuracy error is in degrees, not a level.
        float level = skill.Terms?.Total ?? skill.Swim?.Skill ?? skill.Value;
        // Sneaking's value is changed by armour, injuries and load: the line's text carries the change ("2 (-1)"), or the number beside the trained
        // level's bar would read as that level.
        string value = skill.Accuracy is not null || skill.Base is not null ? line.Value : ((int)level).ToString(CultureInfo.InvariantCulture);
        DrawXpCell(canvas, id, r, HudPanels.WithoutColon(line.Label), value, progress, s, FormatTooltip(line.Tooltip, line.TooltipRows),
            ResolveLineColour(line.ValueColour, canvas.Tokens));
    }

    /// <summary>
    /// Draws a single XP rate cell with slim 5px Kenshi progress bar.
    /// </summary>
    static void DrawXpCell(KitCanvas canvas, ulong id, UiRect r, string label, string value, float frac, float s, string? tooltip = null,
        Vector4? valueColour = null)
    {
        var topR = new UiRect(r.X, r.Y, r.Width, 14f * s);
        canvas.KeyValueRow(topR, label, value, valueColour, fontSize: 12f, tooltip: tooltip);
        var barR = new UiRect(r.X, r.Y + 15f * s, r.Width, 5f * s);
        canvas.ProgressBar(id, barR, frac);
    }

    /// <summary>
    /// Draws the character parchment header (with optional katana ornament) and unified rust body.
    /// </summary>
    void DrawCharacterInspector(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead,
        UiRect headR, UiRect bodyR, float s, bool cleanBars, bool colourBars, bool katanaDecor, bool statHairlines, bool effectiveStats,
        bool dropDown, Action<UiRect, bool>? drawModSections)
    {
        var (healthText, healthCol, healthTip) = lead.Body is not null
            ? HudPanels.HealthWord(lead, player.FixDyingLabel)
            : ("", null, "");
        bool isBadHealth = healthCol == PlayerInterface.BadColour;

        string? faction = player.ShownFactionName(lead.Faction);
        var link = DrawHeaderCard(canvas, headR, s, player.ShownName(lead, ShownPlace.Panel), faction,
            healthText, isBadHealth, healthTip, katanaDecor);
        if (link.Width > 0 && lead.Faction >= 0) DrawFactionLink(canvas, player, lead.Faction, faction, link, s);

        // Unified rust body plate
        canvas.Plate(bodyR, tileOffset: new Vector2(-280f, -270f));

        float leftW = LeftColumnWidth * s;
        var leftR = new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height);
        var rightR = new UiRect(bodyR.X + leftW, bodyR.Y, bodyR.Width - leftW, bodyR.Height);

        // Vertical column divider
        canvas.Renderer.Rect(new UiRect(bodyR.X + leftW, bodyR.Y + 1f, 1f, bodyR.Height - 2f), canvas.Tokens.PlateRim);

        DrawCharacterLeftColumn(canvas, player, lead, leftR, s, statHairlines, effectiveStats, dropDown, drawModSections);
        DrawCharacterMedicalColumn(canvas, player, lead, rightR, s, cleanBars, colourBars);
    }

    /// <summary>
    /// Draws the 192px left column: State/Goal/Encumbrance/Skill, soft divider rule, 6 two-lane stat rows with optional XP hairlines,
    /// and the bottom speed / Advanced stats toggle button.
    /// </summary>
    void DrawCharacterLeftColumn(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect r, float s,
        bool statHairlines, bool effectiveStats, bool dropDown, Action<UiRect, bool>? drawModSections)
    {
        float padX = 12f * s;
        float x = r.X + padX;
        float w = r.Width - padX * 2f;

        var stateLines = HudPanels.StateLines(lead, player.SpeedUnit);
        int stateCount = Math.Min(stateLines.Length, 4);
        bool compactState = stateCount >= 4;
        float y = r.Y + (compactState ? 5f : 6f) * s;
        float kvH = (compactState ? 14f : 15f) * s;
        float stateFont = compactState ? 12f : 12.5f;
        for (int i = 0; i < stateCount; i++)
        {
            var line = stateLines[i];
            var col = ResolveLineColour(line.ValueColour, canvas.Tokens);
            var rowR = new UiRect(x, y, w, kvH);
            if (line.Fill is { } fill) DrawReloadProgressBar(canvas, rowR, fill, s);

            canvas.KeyValueRow(rowR, HudPanels.WithoutColon(line.Label), line.Value, col, stateFont,
                FormatTooltip(line.Tooltip, line.TooltipRows));
            y += kvH;
        }

        y += (compactState ? 3f : 4f) * s;
        canvas.Rule(x, y, w, soft: true);
        y += (compactState ? 4f : 6f) * s;

        var stats = lead.Hud?.Stats;
        float deltaLane = StatDeltaLane(canvas, lead, stats, effectiveStats);

        float btnH = 22f * s;
        float btnTopMargin = 5f * s;
        float bottomY = r.Y + r.Height - 6f * s - btnH;
        float statsAvailH = MathF.Max(16f, bottomY - y - btnTopMargin);
        var modLines = player.ModCharacterLines(lead);
        int statCount = stats?.Count ?? 0;
        int totalRows = statCount + modLines.Count;

        float rowDrawH = (statHairlines ? 14f : 15f) * s;
        float minGap = (statHairlines ? 3.5f : 2f) * s;
        float maxGap = (statHairlines ? 5.5f : 3.5f) * s;
        float rowGap = totalRows > 1 && totalRows <= 6
            ? Math.Clamp((statsAvailH - totalRows * rowDrawH) / (totalRows - 1), minGap, maxGap)
            : minGap;
        float rowStep = rowDrawH + rowGap;
        float contentH = totalRows > 0 ? totalRows * rowDrawH + (totalRows - 1) * rowGap : 0f;

        var statsArea = new UiRect(x, y, w, statsAvailH);
        var statsScrollArea = statsArea with { Width = statsArea.Width + padX };
        ulong statsScrollId = KitMotion.Id(0x120u);
        float scroll = canvas.Input.Scroll(statsScrollId, statsScrollArea, contentH, barPadY: 2f * s, barHitW: padX);
        canvas.Renderer.PushClip(statsArea);

        float rowY = y - scroll;
        for (int i = 0; i < statCount; i++)
        {
            var st = stats![i];
            var (valueStr, delta, xpFrac) = StatRow(lead, st, effectiveStats);
            string? deltaStr = FormatDelta(delta);
            canvas.TwoLaneStatRow(new UiRect(x, rowY, w, rowDrawH), HudPanels.WithoutColon(Loc.Tr(st.Label)), valueStr,
                deltaStr, delta > 0, deltaLane, xpFrac, FormatTooltip(null, st.Tip), statHairlines, colourValue: effectiveStats);
            rowY += rowStep;
        }

        for (int i = 0; i < modLines.Count; i++)
        {
            var ml = modLines[i];
            canvas.KeyValueRow(new UiRect(x, rowY, w, rowDrawH), ml.Label, ml.Value ?? "", fontSize: 12f, tooltip: ml.Tooltip);
            rowY += rowStep;
        }

        drawModSections?.Invoke(new UiRect(x, rowY, w, MathF.Max(0f, statsArea.Y + statsArea.Height - rowY)), false);
        canvas.Renderer.PopClip();
        canvas.Scrollbar(statsScrollId, statsScrollArea, contentH, insetRight: 3f, padY: 2f);

        DrawAdvancedStatsButton(canvas, player, lead, new UiRect(x, bottomY, w, btnH), s, dropDown);
    }

    /// <summary>
    /// The change lane all the rows of <paramref name="stats"/> align to: the widest change's (<see cref="KitCanvas.DeltaLane"/>), 0 while none has
    /// one.
    /// </summary>
    static float StatDeltaLane(KitCanvas canvas, CharacterSnapshot lead, IReadOnlyList<HudStatLine>? stats, bool effectiveStats)
    {
        float lane = 0f;
        for (int i = 0; i < (stats?.Count ?? 0); i++)
            lane = MathF.Max(lane, canvas.DeltaLane(FormatDelta(StatRow(lead, stats![i], effectiveStats).Delta), canvas.Scale));

        return lane;
    }

    /// <summary>
    /// Draws a recessed progress bar behind the <c>State</c> row while reloading a crossbow or turret (<see cref="PlayerInterface.HudLine.Fill"/>).
    /// </summary>
    static void DrawReloadProgressBar(KitCanvas canvas, UiRect rowR, float fill, float s)
    {
        float f = Math.Clamp(fill, 0f, 1f);
        var trackR = new UiRect(rowR.X - 2f * s, rowR.Y + 1f * s, rowR.Width + 4f * s, MathF.Max(6f, rowR.Height - 2f * s));
        canvas.Renderer.Rect(trackR, UiTokens.Rgba(12, 10, 9, 0.85f), 2.5f * s, canvas.Tokens.PlateRimSoft, 1f);
        if (f > 0.005f)
        {
            var fillR = new UiRect(trackR.X + 1f, trackR.Y + 1f, MathF.Max(0f, (trackR.Width - 2f) * f), MathF.Max(2f, trackR.Height - 2f));
            canvas.Renderer.Rect(fillR, canvas.Tokens.Brass with { W = 0.55f }, 2f * s);
            canvas.Renderer.Rect(new UiRect(fillR.X + fillR.Width - 1.5f * s, fillR.Y, 1.5f * s, fillR.Height),
                canvas.Tokens.BrassLight with { W = 0.90f });
        }
    }

    /// <summary>
    /// A stat row's left number, change and XP fraction: by default, for a line with a stat the trained level and its change to the effective value,
    /// read as the stats window reads them (<see cref="MeitouStatsWindow.ReadStat"/>), so the two show the same numbers; when
    /// <paramref name="effectiveStats"/> is true, the effective value and its change from the unhurt value (matching original Kenshi and
    /// <see cref="HudPanels.StatsLines"/>); a line without a stat its unhurt (or effective) value and change; a word line its word alone.
    /// </summary>
    static (string Value, int Delta, float XpFrac) StatRow(CharacterSnapshot lead, HudStatLine line, bool effectiveStats)
    {
        if (line.Text is { } word) return (word, 0, 0f);
        if (effectiveStats)
        {
            int value = (int)line.Value;
            int delta = value - (int)line.Base;
            float xp = line.Stat is { } effStat ? MeitouStatsWindow.ReadStat(lead, effStat).XpFrac : line.Base - MathF.Floor(line.Base);
            return (FormatStatInt(value), delta, xp);
        }

        if (line.Stat is not { } stat)
            return (FormatStatInt((int)line.Base), (int)line.Value - (int)line.Base, line.Base - MathF.Floor(line.Base));

        var (_, baseInt, statDelta, xpFrac, _) = MeitouStatsWindow.ReadStat(lead, stat);
        return (FormatStatInt(baseInt), statDelta, xpFrac);
    }

    /// <summary>
    /// Draws the bottom speed / Advanced stats toggle button with a left-aligned speed readout,
    /// centered "Advanced stats" label, and the right-aligned vanilla expand icon.
    /// </summary>
    void DrawAdvancedStatsButton(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect btnR, float s, bool dropDown)
    {
        var (clicked, hovered, pressed, drawR, textCol) = canvas.ForgedButtonFrame(
            KitMotion.Id(0x130u), btnR, selected: player.InfoExpanded, tooltip: Loc.Tr("Toggle Stats & Vitals drawer"));

        float spd = lead.Hud?.Extended is { } ext ? SpeedUnits.Of(ShownSpeed(lead, ext), player.SpeedUnit) : 0f;
        int roundedSpd = (int)MathF.Round(spd);
        var speedKey = (roundedSpd, player.SpeedUnit);
        if (_speedCache.Text is null || _speedCache.Key != speedKey)
        {
            string unit = SpeedUnits.Label(player.SpeedUnit);
            _speedCache = (speedKey, string.Format(CultureInfo.InvariantCulture, "{0} {1}", roundedSpd, unit));
        }
        string speedText = _speedCache.Text;

        float fontPx = 10.5f * s;
        float marginX = 7f * s;
        float textY = drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(fontPx)) * 0.5f;

        float speedX = drawR.X + marginX;
        float speedW = canvas.Renderer.MeasureText(speedText, fontPx);
        canvas.Renderer.DrawText(speedText, speedX, textY, fontPx, textCol);

        float iconH = 15f * s;
        float iconW = iconH * (37f / 36f);
        float iconX = drawR.X + drawR.Width - marginX - iconW;
        float iconY = drawR.Y + (drawR.Height - iconH) * 0.5f;
        var iconR = new UiRect(iconX, iconY, iconW, iconH);

        bool pointDown = dropDown ? !player.InfoExpanded : player.InfoExpanded;
        var atlas = canvas.Renderer.Atlas;
        var iconRegion = pointDown
            ? (pressed ? atlas.ExpandDownPressed : hovered ? atlas.ExpandDownHover : atlas.ExpandDownNormal)
            : (pressed ? atlas.ExpandUpPressed : hovered ? atlas.ExpandUpHover : atlas.ExpandUpNormal);

        if (atlas.HasAtlas && iconRegion.Valid)
            canvas.Renderer.Sprite(iconRegion, iconR, Vector4.One);
        else
            canvas.DrawCenteredText(pointDown ? "v" : "^", iconR, fontPx, textCol);

        float labelAreaX = speedX + speedW + 6f * s;
        float labelAreaW = MathF.Max(10f, iconX - 4f * s - labelAreaX);
        string label = canvas.Renderer.FitText(Loc.Tr("Advanced stats"), labelAreaW, fontPx);
        float labelW = canvas.Renderer.MeasureText(label, fontPx);
        float labelX = labelAreaX + (labelAreaW - labelW) * 0.5f;
        canvas.Renderer.DrawText(label, labelX, textY, fontPx, textCol);

        if (clicked) player.ToggleInfoPanel();
    }

    /// <summary>
    /// Draws the 236px right medical column in either Rib Cage or Clean Bars style, wheel-scrollable when >9 rows, its bars in the paper or
    /// (<paramref name="colourBars"/>) the Colour look.
    /// </summary>
    void DrawCharacterMedicalColumn(KitCanvas canvas, PlayerInterface player, CharacterSnapshot lead, UiRect r, float s, bool cleanBars,
        bool colourBars)
    {
        _medicalRows.Clear();
        if (lead.Body is { } body) player.HudPanels.AddCharacterRows(_medicalRows, lead, body);
        if (_medicalRows.Count == 0) return;

        bool useRibCage = !cleanBars && _medicalRows.Count <= 9 && canvas.Renderer.Atlas.RibCage is not null;

        if (useRibCage)
        {
            var ribHoles = canvas.Renderer.Atlas.RibHoles ?? RibHoles;
            float ribPadLeft = 6f * s, ribPadRight = 14f * s, ribPadY = 5f * s;
            float ribValW = 34f * s;
            // The rib cage keeps its drawn height in a taller dock: stretched, its bars and bones would no longer match.
            float ribH = MathF.Min(r.Height, BodyHeight * s) - ribPadY * 2f;
            var ribR = new UiRect(r.X + ribPadLeft, r.Y + ribPadY, r.Width - ribPadLeft - ribPadRight - ribValW - 4f * s, ribH);
            float ribTrackX = ribR.X + ribR.Width * (16f / 285f);
            float ribTrackW = ribR.Width * (258f / 285f);
            float ribValX = ribR.X + ribR.Width + 4f * s;

            for (int i = 0; i < _medicalRows.Count && i < ribHoles.Length; i++)
            {
                var row = _medicalRows[i];
                var (topF, hF) = ribHoles[i];
                float ry = ribR.Y + topF * ribR.Height - 1f;
                float rh = hF * ribR.Height + 2f;
                var trackR = new UiRect(ribTrackX, ry, ribTrackW, rh);
                var valR = new UiRect(ribValX, ry, ribValW, rh);
                canvas.MedicalBar(KitMotion.Id(0x140u, i), trackR, valR, ToSpec(row), cleanStyle: false, drawText: false,
                    colour: colourBars, hungerRow: row.Hunger);
            }

            if (canvas.Renderer.Atlas.RibCage is { } ribTex)
                canvas.Renderer.Texture(ribTex, ribR, new Vector4(0f, 0f, 1f, 1f), Vector4.One);

            for (int i = 0; i < _medicalRows.Count && i < ribHoles.Length; i++)
            {
                var row = _medicalRows[i];
                var (topF, hF) = ribHoles[i];
                float ry = ribR.Y + topF * ribR.Height;
                float rh = hF * ribR.Height;
                var trackR = new UiRect(ribTrackX, ry, ribTrackW, rh);
                var valR = new UiRect(ribValX, ry, ribValW, rh);
                var spec = ToSpec(row);
                canvas.MedicalBarText(trackR, valR, spec, spec.LifeFrac, cleanStyle: false, colour: colourBars);
            }
            return;
        }

        // Clean Bars mode (or >9 rows scrollable)
        float padLeft = 12f * s, padRight = 14f * s, padY = 9f * s;
        var listR = new UiRect(r.X + padLeft, r.Y + padY, r.Width - padLeft - padRight, r.Height - padY * 2f);
        var medScrollArea = listR with { Width = listR.Width + padRight };
        float rowH = 17f * s;
        // Up to 9 rows spread over the default body's height; a taller dock shows more rows at the same spacing instead of spreading them further.
        float spreadH = MathF.Min(listR.Height, BodyHeight * s - padY * 2f);
        float gap = _medicalRows.Count <= 9 ? (spreadH - _medicalRows.Count * rowH) / Math.Max(1, _medicalRows.Count - 1) : 3f * s;
        float contentH = _medicalRows.Count * (rowH + MathF.Max(gap, 3f * s));
        ulong medScrollId = KitMotion.Id(0x145u);
        float scroll = canvas.Input.Scroll(medScrollId, medScrollArea, contentH, barPadY: 2f * s, barHitW: padRight);

        canvas.Renderer.PushClip(listR);
        float curY = listR.Y - scroll;
        float valW = 34f * s;
        float trackW = listR.Width - valW - 8f * s;
        for (int i = 0; i < _medicalRows.Count; i++)
        {
            var row = _medicalRows[i];
            var trackR = new UiRect(listR.X, curY, trackW, rowH);
            var valR = new UiRect(listR.X + trackW + 8f * s, curY, valW, rowH);
            canvas.MedicalBar(KitMotion.Id(0x140u, i), trackR, valR, ToSpec(row), cleanStyle: true, colour: colourBars, hungerRow: row.Hunger);
            curY += rowH + MathF.Max(gap, 3f * s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(medScrollId, medScrollArea, contentH, insetRight: 3f, padY: 2f);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Draws the inspector parchment header card (optional katana ornament, name, owner/faction subtitle, and right-aligned status text with tooltip),
    /// shared between character mode and building mode.
    /// </summary>
    internal static UiRect DrawHeaderCard(KitCanvas canvas, UiRect headR, float s, string titleText, string? subtitle,
        string statusText, bool statusBad, string? statusTooltip, bool katanaDecor = false)
    {
        canvas.PaperCard(headR);
        if (katanaDecor && canvas.Renderer.Atlas.Katana is { } katanaTex)
        {
            float kh = 18f * s;
            float kw = kh * canvas.Renderer.Atlas.KatanaAspect;
            var katanaR = new UiRect(headR.X + 18f * s, headR.Y - kh + 2f * s, kw, kh);
            canvas.Renderer.Texture(katanaTex, katanaR, new Vector4(0f, 0f, 1f, 1f), Vector4.One);
        }

        // On the paper the name, the subtitle (muted) and the status take the paper's ink; the status the danger ink only when bad.
        float namePx = 15f * s, subPx = 12f * s, statusPx = 13f * s;
        var ink = canvas.Tokens.Secondary;
        float statusW = string.IsNullOrEmpty(statusText) ? 0f : canvas.Renderer.MeasureText(statusText, statusPx);
        float padX = 14f * s;
        float nameMaxW = headR.Width - padX * 2f - statusW - 10f * s;
        string name = canvas.Renderer.FitText(titleText, nameMaxW, namePx);
        float nameY = headR.Y + (headR.Height - canvas.Renderer.LineHeight(namePx)) * 0.5f;
        float nameW = canvas.Renderer.DrawText(name, headR.X + padX, nameY, namePx, ink);

        UiRect subtitleBounds = default;
        if (!string.IsNullOrEmpty(subtitle))
        {
            float subMaxW = nameMaxW - nameW - 8f * s;
            if (subMaxW > 24f * s)
            {
                string fittedSub = canvas.Renderer.FitText(subtitle, subMaxW, subPx);
                float subY = headR.Y + (headR.Height - canvas.Renderer.LineHeight(subPx)) * 0.5f + 1f * s;
                float subX = headR.X + padX + nameW + 8f * s;
                float subW = canvas.Renderer.DrawText(fittedSub, subX, subY, subPx, ink with { W = 0.72f });
                subtitleBounds = new UiRect(subX, subY, subW, canvas.Renderer.LineHeight(subPx));
            }
        }

        if (statusW > 0f)
        {
            var statusR = new UiRect(headR.X + headR.Width - padX - statusW, headR.Y, statusW, headR.Height);
            canvas.DrawRightText(statusText, statusR, statusPx, statusBad ? canvas.Tokens.Bad : ink);
            if (!canvas.Input.BlockedByWindow && !string.IsNullOrEmpty(statusTooltip)
                && statusR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
            {
                canvas.Input.HoveredTooltip = statusTooltip;
                canvas.Input.HoveredRect = statusR;
            }
        }

        return subtitleBounds;
    }

    /// <summary>
    /// Underlines the displayed faction in parchment ink and opens its relation row.
    /// </summary>
    static void DrawFactionLink(KitCanvas canvas, PlayerInterface player, int faction, string? name, UiRect link, float s)
    {
        var hit = canvas.Input.Interact(KitMotion.Id(0x13D0u, faction), link, name);
        var ink = canvas.Tokens.Secondary with { W = hit.Hovered ? 1f : 0.72f };
        canvas.Renderer.Rect(new UiRect(link.X, link.Y + link.Height - s, link.Width, MathF.Max(1f, s)), ink);

        if (!hit.Clicked) return;

        player.FactionWindow.InspectorTarget = faction;
        CommandDock.OpenOverviewTab(player, FactionWindow.FactionTab);
    }

    /// <summary>
    /// Maps a <see cref="PlayerInterface.HudLine"/> colour string onto theme tokens, preserving custom hex colours such as richness gradients.
    /// </summary>
    internal static Vector4 ResolveLineColour(string? colour, UiTokens tokens)
    {
        if (string.IsNullOrEmpty(colour) || colour == PlayerInterface.MainColour) return tokens.PaperLight;
        if (colour == PlayerInterface.BadColour || colour == PlayerInterface.BadBrightColour) return tokens.BadBright;
        if (colour == PlayerInterface.GoodColour) return tokens.Good;
        if (colour == PlayerInterface.TitleColour) return tokens.BrassLight;
        return UiTokens.ParseHex(colour, tokens.PaperLight);
    }

    /// <summary>
    /// Converts a <see cref="PlayerInterface.MedicalRow"/> into a <see cref="MedicalBarSpec"/>, its value without the colour tags the kit draws as
    /// text. The stunned cap fills the bar past the red, on a row whose red is above 0.001 (Hunger while below 1, a character mod meter with a red).
    /// A row with a red at or below 0.001 (Blood, a building's row, a building mod's bar, a mod object's Condition bar) gets none, except a body
    /// part, which always does: a part stunned to or past its maximum (a negative red) shows the stunned skin across the whole bar, as the
    /// original's Grey layer (docs/game/ui-screens.md), not an empty track.
    /// </summary>
    internal static MedicalBarSpec ToSpec(PlayerInterface.MedicalRow row)
    {
        float wearCap = row.BodyPart || row.Red > 0.001f ? Math.Clamp(1f - row.Red, 0f, 1f) : 0f;
        string rate = row.Arrows.Trim();
        bool badRate = rate.Contains('<') || rate.Contains('!');
        return new MedicalBarSpec(
            Label: row.Robot ? $"{row.Name} [R]" : row.Name,
            ValueText: MeitouControlPainter.StripTags(row.Value),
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
    /// The speed shown for <paramref name="lead"/> in world units per second: the top run speed (<see cref="ExtendedStats.RunSpeed"/>), capped by the
    /// active Walk or Jog movement mode (<see cref="SpeedMode.Cap"/>) for player and selected characters.
    /// </summary>
    static float ShownSpeed(CharacterSnapshot lead, ExtendedStats ext)
    {
        if (!lead.IsPlayer && !lead.Selected) return ext.RunSpeed;

        float walkSpeed = CharacterAssembly.WalkSpeed(lead.DrawnLook()?.Race);
        return MathF.Min(ext.RunSpeed, SpeedMode.Cap(lead.RunSpeed, walkSpeed));
    }

    /// <summary>
    /// Formats a plain tooltip or structured key-value tooltip rows into a newline/tab string for <see cref="TooltipRuntime"/>.
    /// </summary>
    internal static string? FormatTooltip(string? text, IReadOnlyList<(string Key, string Value)>? rows)
    {
        if (rows is { Count: > 0 })
        {
            if (TooltipCache.TryGetValue(rows, out var cached) && cached.Text == text) return cached.Formatted;

            var sb = s_tooltipBuilder ??= new StringBuilder();
            sb.Clear();
            if (!string.IsNullOrEmpty(text)) sb.Append(text).Append('\n');
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(rows[i].Key);
                if (!string.IsNullOrEmpty(rows[i].Value)) sb.Append('\t').Append(rows[i].Value);
            }

            string formatted = sb.ToString();
            sb.Clear();
            TooltipCache.AddOrUpdate(rows, new TooltipCacheEntry(text, formatted));
            return formatted;
        }

        return string.IsNullOrEmpty(text) ? null : text;
    }

    #endregion
}
