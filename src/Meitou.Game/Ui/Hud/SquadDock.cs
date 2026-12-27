using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Bottom-center native Meitou Squad dock.
/// Supports Solid vs Frameless backgrounds, Tabs Top / Tabs Bottom / Stepper squad switchers, off-screen <see cref="SquadTabAlerts"/> combat pulses,
/// live <c>PortraitAtlas</c> tiles (normal sizes kept across two rows when space allows, falling back to compact 62x52 multi-row grid with wheel scroll),
/// click / Shift-click selection, double-click camera focus, a portrait dragged onto another to reorder the squad (<see cref="SquadDockDrag"/>),
/// and mod portrait overlays / squad tab badges. A right press on a tile never reaches the
/// dock: it is the portrait's hold for the context menu, as on the classic bar (<c>PlayerInterface.PortraitRightDown</c>).
/// </summary>
internal sealed class SquadDock
{
    #region Constants & Fields

    /// <summary>
    /// Minimum logical width of the squad dock when resized.
    /// </summary>
    public const float MinLogicalWidth = 140f;

    /// <summary>
    /// Maximum logical width of the squad dock.
    /// </summary>
    public const float MaxLogicalWidth = 1280f;

    /// <summary>
    /// Minimum logical height of the squad dock when resized.
    /// </summary>
    public const float MinLogicalHeight = 96f;

    /// <summary>
    /// Maximum logical height of the squad dock when resized.
    /// </summary>
    public const float MaxLogicalHeight = 420f;

    /// <summary>
    /// The portrait grid's logical width at most when the dock is not resized.
    /// </summary>
    const float AutoGridWidth = 880f;

    /// <summary>
    /// Logical gap kept between the dock in its default area and the docks beside it (<see cref="DefaultArea"/>).
    /// </summary>
    const float NeighbourGap = 8f;

    /// <summary>
    /// Duration (seconds) over which a portrait's crimson hit flash decays after taking damage.
    /// </summary>
    const float HitFlashDuration = 0.55f;

    /// <summary>
    /// Minimum single-frame drop in <see cref="BodyStatus.WorstPart"/> or <see cref="BodyStatus.Blood"/> that triggers a portrait hit flash.
    /// </summary>
    const float HitDropThreshold = 0.004f;

    /// <summary>
    /// Live screen-space bounding rectangle of the squad dock.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// Pooled per-frame shown squad names reused across width measurement and tab rendering.
    /// </summary>
    readonly List<string> _tabNames = new(8);

    /// <summary>
    /// The portrait tiles drawn last frame: each member's screen rectangle, cut to the grid when it scrolls (<see cref="MemberAt"/>).
    /// </summary>
    readonly List<(UiRect Rect, CharacterId Id)> _tiles = [];

    /// <summary>
    /// Per-member health samples and decaying crimson hit flash (0..1) keyed by <see cref="CharacterId"/>.
    /// </summary>
    readonly Dictionary<CharacterId, (float WorstPart, float Blood, float Flash)> _hitFlashes = new(16);

    /// <summary>
    /// A portrait pressed or dragged onto another to reorder the squad.
    /// </summary>
    readonly SquadDockDrag _drag = new();

    /// <summary>
    /// Stable retained-slice ID for the bottom-center squad dock.
    /// </summary>
    const ulong DockCacheId = 0xD0C3_0001UL;

    /// <summary>
    /// Portrait tile dimensions and spacing chosen for the current squad size and dock space.
    /// </summary>
    readonly record struct TileMetrics(float TileW, float FrameH, float CapH, float TileH, float TileGap, bool Compact);

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the squad dock at <paramref name="placement"/>; in its default area it fits between and is centred on the free span left by
    /// <paramref name="neighbours"/> (<see cref="DefaultArea"/>).
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH,
        float baseScale, bool solidDock, string tabMode, string alignMode, string vAlignMode, string portraitEdgeMode,
        SampledTexture? portraitAtlas, int atlasW, int atlasH,
        Action<CharacterSnapshot, UiRect>? drawPortraitOverlay = null, Action<SquadView, UiRect>? drawTabBadge = null,
        bool cacheAllowed = false, ulong themeHash = 0, ReadOnlySpan<UiRect> neighbours = default, bool showStatusIcons = false,
        bool fitTwoRowNormal = true)
    {
        if (!placement.Visible)
        {
            _tiles.Clear();
            _drag.Cancel();
            return;
        }

        var squads = player.SquadWindows.SquadTabSquads();
        var members = player.PortraitBar.SquadBarMembers();
        if (squads.Count == 0 && members.Count == 0)
        {
            _tiles.Clear();
            _drag.Cancel();
            LastBounds = default;
            return;
        }

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        float padX = solidDock ? 10f : 2f;
        float padTop = solidDock ? 8f : 2f;
        float padBot = solidDock ? 6f : 2f;

        bool stepper = tabMode.Equals("stepper", StringComparison.OrdinalIgnoreCase);
        bool tabsBottom = tabMode.Equals("bottom", StringComparison.OrdinalIgnoreCase);
        bool showTabs = squads.Count > 1 && !stepper;
        float tabsH = showTabs ? 28f : 0f;
        float tabsGap = showTabs && !solidDock ? 5f : 0f;
        float stepperW = stepper && squads.Count > 1 ? 148f : 0f;
        float stepperGap = stepperW > 0 ? 10f : 0f;

        float tabsRequiredW = 0f;
        if (showTabs)
        {
            _tabNames.Clear();
            for (int i = 0; i < squads.Count; i++) _tabNames.Add(player.ShownName(squads[i]));
            tabsRequiredW = MeasureTabsLogicalWidth(canvas, squads, _tabNames);
        }

        bool hasCustomW = placement.Width is { };
        bool hasCustomH = placement.Height is { };
        var area = DefaultArea(placement, neighbours, viewportW, viewportH, baseScale);
        float rawAvailW = hasCustomW
            ? Math.Clamp(placement.Width!.Value, MinLogicalWidth, MaxLogicalWidth) - stepperW - stepperGap - padX * 2f
            : area is var (areaLeft, areaRight)
                ? MathF.Min(AutoGridWidth, (areaRight - areaLeft) / s - stepperW - stepperGap - padX * 2f)
                : AutoGridWidth;
        float rawAvailH = hasCustomH
            ? Math.Clamp(placement.Height!.Value, MinLogicalHeight, MaxLogicalHeight) - tabsH - tabsGap - padTop - padBot
            : 0f;

        var tiles = ResolveTileMetrics(members.Count, solidDock, fitTwoRowNormal, rawAvailW, hasCustomH, rawAvailH);
        float tileW = tiles.TileW;
        float frameH = tiles.FrameH;
        float tileH = tiles.TileH;
        float tileGap = tiles.TileGap;

        float availWidth = MathF.Max(tileW, rawAvailW);
        int maxCols = Math.Max(1, (int)((availWidth + tileGap) / (tileW + tileGap)));
        int cols = hasCustomW
            ? Math.Clamp(members.Count, 1, maxCols)
            : Math.Clamp(members.Count, 1, tiles.Compact ? Math.Min(11, maxCols) : maxCols);
        int totalRows = (members.Count + cols - 1) / cols;

        float customPlateH = hasCustomH
            ? MathF.Max(tileH + padTop + padBot, Math.Clamp(placement.Height!.Value, MinLogicalHeight, MaxLogicalHeight) - tabsH - tabsGap)
            : 0f;
        int maxVisibleRows = hasCustomH
            ? Math.Max(1, (int)((customPlateH - padTop - padBot + tileGap) / (tileH + tileGap)))
            : 2;
        int visibleRows = Math.Min(totalRows, maxVisibleRows);

        float autoGridW = cols * tileW + Math.Max(0, cols - 1) * tileGap;
        float autoGridH = visibleRows * tileH + Math.Max(0, visibleRows - 1) * tileGap;

        float autoPlateW = MathF.Max(autoGridW + padX * 2f, MathF.Min(MaxLogicalWidth, tabsRequiredW));
        float plateW = hasCustomW ? MathF.Max(tileW + padX * 2f, availWidth + padX * 2f) : autoPlateW;
        float plateH = hasCustomH ? customPlateH : autoGridH + padTop + padBot;
        float gridW = plateW - padX * 2f;
        float gridH = plateH - padTop - padBot;

        float logicalW = MathF.Min(MaxLogicalWidth, plateW + stepperW + stepperGap);
        float logicalH = plateH + tabsH + tabsGap;

        var bounds = placement.ResolveRect(viewportW, viewportH, logicalW, logicalH, baseScale);
        if (area is var (left, right)) bounds = bounds with { X = MathF.Round((left + right - bounds.Width) * 0.5f) };
        LastBounds = bounds;
        canvas.Input.RegisterHitArea(bounds);
        DrawOtherSelectorsNote(canvas, player, bounds, s);

        var cam = player.Session.Camera.Current;
        bool anyAlertAnim = UpdateMemberAlerts(members, cam.Eye, cam.Target, canvas.Motion.DeltaTime, canvas.Motion.Instant, showStatusIcons);

        var ptr = canvas.Input.Pointer;
        ulong squadScrollId = KitMotion.Id(0x210u);
        bool canCache = cacheAllowed && drawPortraitOverlay is null && drawTabBadge is null && !_drag.Active && !anyAlertAnim
            && !bounds.Contains(ptr.X, ptr.Y) && player.SquadTabAlerts.AlertingTabs().Count == 0;
        bool recording = false;
        if (canCache)
        {
            var selected = player.Selected();
            int selHash = selected.Count;
            for (int si = 0; si < selected.Count; si++) selHash = HashCode.Combine(selHash, selected[si].Id);
            int h1 = HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(player.Session.CurrentSnapshot),
                player.Lead()?.Id ?? CharacterId.None,
                selHash,
                squads.Count, members.Count,
                solidDock, tabMode, portraitEdgeMode);
            int h2 = HashCode.Combine(alignMode, vAlignMode, portraitAtlas.HasValue, atlasW, atlasH,
                canvas.Input.ScrollOffset(squadScrollId), player.PortraitBar.PortraitSize,
                HashCode.Combine(player.PortraitBar.HighlightIdlePortraits, showStatusIcons, fitTwoRowNormal));
            ulong hash = (uint)HashCode.Combine(h1, h2, bounds, s, themeHash);
            if (canvas.Renderer.TryReplayOrBeginDock(DockCacheId, hash))
            {
                canvas.Scale = prevScale;
                return;
            }

            recording = true;
        }

        _tiles.Clear();
        if (solidDock)
            canvas.Plate(bounds, tileOffset: new Vector2(-140f, -320f));

        float plateX = bounds.X + (stepperW > 0 ? (stepperW + stepperGap) * s : 0f);
        float plateY = showTabs && !tabsBottom ? bounds.Y + (tabsH + tabsGap) * s : bounds.Y;
        var plateR = new UiRect(plateX, plateY, plateW * s, plateH * s);

        if (showTabs)
        {
            float ty = tabsBottom ? plateR.Y + plateR.Height + tabsGap * s : bounds.Y;
            var tabsR = new UiRect(bounds.X, ty, bounds.Width, tabsH * s);
            DrawSquadTabs(canvas, player, squads, _tabNames, tabsR, solidDock, tabsBottom, alignMode, s, drawTabBadge);
        }
        else if (stepperW > 0)
        {
            var stepR = new UiRect(bounds.X, bounds.Y + bounds.Height - 42f * s, stepperW * s, 28f * s);
            DrawSquadStepper(canvas, player, squads, stepR, s);
        }

        // Portrait grid (wheel-scrollable when > visibleRows, aligned horizontally and vertically)
        var gridR = new UiRect(plateR.X + padX * s, plateR.Y + padTop * s, gridW * s, gridH * s);
        float contentH = (totalRows * tileH + Math.Max(0, totalRows - 1) * tileGap) * s;
        float scroll = canvas.Input.Scroll(squadScrollId, gridR, contentH, (tileH + tileGap) * s, barPadY: 3f * s, barHitW: 12f * s);

        if (totalRows > visibleRows) canvas.Renderer.PushClip(gridR);

        bool alignLeft = alignMode.Equals("left", StringComparison.OrdinalIgnoreCase);
        bool alignRight = alignMode.Equals("right", StringComparison.OrdinalIgnoreCase);
        float vOffsetY = totalRows > visibleRows
            ? 0f
            : vAlignMode.Equals("top", StringComparison.OrdinalIgnoreCase)
                ? 0f
                : vAlignMode.Equals("bottom", StringComparison.OrdinalIgnoreCase)
                    ? MathF.Max(0f, gridR.Height - contentH)
                    : MathF.Max(0f, (gridR.Height - contentH) * 0.5f);

        int cellSize = player.PortraitBar.PortraitSize;
        var cells = player.PortraitBar.MemberCellsById();
        _drag.Track(canvas.Input);
        for (int i = 0; i < members.Count; i++)
        {
            int col = i % cols;
            int row = i / cols;
            int rowCount = Math.Min(cols, members.Count - row * cols);
            float rowW = (rowCount * tileW + Math.Max(0, rowCount - 1) * tileGap) * s;
            float rowOffsetX = alignLeft
                ? 0f
                : alignRight
                    ? MathF.Max(0f, gridR.Width - rowW)
                    : MathF.Max(0f, (gridR.Width - rowW) * 0.5f);
            float tx = gridR.X + rowOffsetX + col * (tileW + tileGap) * s;
            float ty = gridR.Y + vOffsetY + row * (tileH + tileGap) * s - scroll;
            var tileR = new UiRect(tx, ty, tileW * s, tileH * s);
            if (totalRows > visibleRows && (ty + tileR.Height < gridR.Y || ty > gridR.Y + gridR.Height)) continue;

            var m = members[i];
            Vector4 uv = default;
            SampledTexture? tex = null;
            if (portraitAtlas is { } atlas && atlasW > 0 && atlasH > 0 && cells.TryGetValue(m.Id, out int cell))
            {
                int px = cell % CharacterRenderer.PortraitColumns * CharacterRenderer.PortraitCell;
                int py = cell / CharacterRenderer.PortraitColumns * CharacterRenderer.PortraitCell;
                uv = new Vector4(px / (float)atlasW, py / (float)atlasH, (px + cellSize) / (float)atlasW, (py + cellSize) / (float)atlasH);
                tex = atlas;
            }

            bool isDowned = m.Body is { Dead: true } or { Unconscious: true } or { Coma: true } || !m.CarriedBy.IsNone || m.InBed;
            bool isUnconscious = m.Body is { Dead: false, Unconscious: true } or { Dead: false, Coma: true } || (m.Body is not { Dead: true } && m.InBed);
            bool needsHealing = m.Body is { Dead: false } body && (body.NeedsAid || body.Bleeding > 0.001f);
            bool isHurt = PortraitBar.InDangerAway(m, cam.Eye, cam.Target);
            bool isCombat = m.CombatMode;
            bool isUnderAttack = isHurt || isCombat || (!isDowned && m.Threatened);
            bool isIdle = player.PortraitBar.HighlightIdlePortraits && !isUnderAttack && PortraitBar.IsIdle(m);
            float hitFlash = _hitFlashes.TryGetValue(m.Id, out var flashState) ? flashState.Flash : 0f;

            string shownName = player.ShownName(m, ShownPlace.Squad);
            bool inGrid = totalRows <= visibleRows || canvas.Input.PointerIn(gridR);
            string? portraitTip = inGrid && canvas.Input.Hovers(tileR) ? PortraitTip(player, m, shownName, i) : null;

            // The dragged member's tile stays in its place, faded, while a copy follows the pointer
            ulong tileId = KitMotion.Id(0x220u, i);
            bool dragged = _drag.Drags(m.Id);
            if (dragged) canvas.Renderer.PushOpacity(0.35f);
            var (clicked, dbl, _) = canvas.PortraitTile(
                tileId, tileR, frameH * s, tex, uv, flipV: true,
                shownName, m.Selected, solidDock, isHurt, isCombat, isDowned, portraitEdgeMode, portraitTip, isIdle,
                isUnderAttack, hitFlash, showStatusIcons && isUnconscious, showStatusIcons && needsHealing,
                m.Body is { BeingEaten: true }, m.Prison is not null, m.Shackled);
            if (dragged) canvas.Renderer.PopOpacity();

            var frameR = new UiRect(tileR.X, tileR.Y, tileR.Width, frameH * s);
            var hitR = totalRows > visibleRows ? tileR.Intersect(gridR) : tileR;
            drawPortraitOverlay?.Invoke(m, frameR);
            _drag.DrawDropMark(canvas, m.Id, hitR, frameR);
            _tiles.Add((hitR, m.Id));

            if (canvas.Input.LeftJustPressed && canvas.Input.ActiveId == tileId) _drag.Press(m.Id, canvas.Input.Pointer);
            _drag.Picture(m.Id, tex, uv);

            if (clicked || dbl) PressPortrait(canvas.Input, player, m, dbl);
        }

        if (totalRows > visibleRows)
        {
            canvas.Renderer.PopClip();
            canvas.Scrollbar(squadScrollId, plateR with { Y = gridR.Y, Height = gridR.Height }, contentH, gridR.Height, insetRight: 3f, padY: 3f);
        }

        if (recording) canvas.Renderer.EndDock();

        EndDrag(canvas, player, new Vector2(tileW, frameH) * s);
        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Chooses portrait tile metrics for <paramref name="memberCount"/>. When <paramref name="fitTwoRowNormal"/> is enabled and the squad exceeds
    /// 9 members, keeps the normal <c>74x68</c> (<c>74x64</c> solid) tile size if all members fit within two rows of the available grid space
    /// instead of shrinking to compact <c>62x52</c> tiles.
    /// </summary>
    static TileMetrics ResolveTileMetrics(int memberCount, bool solidDock, bool fitTwoRowNormal, float rawAvailW, bool hasCustomH, float rawAvailH)
    {
        if (memberCount <= 3)
            return new(112f, 104f, 18f, 122f, solidDock ? 10f : 14f, Compact: false);

        if (memberCount <= 5)
            return new(94f, 86f, 18f, 104f, solidDock ? 9f : 12f, Compact: false);

        float normalW = 74f;
        float normalFrameH = solidDock ? 64f : 68f;
        float normalCapH = 16f;
        float normalTileH = normalFrameH + normalCapH;
        float normalGap = solidDock ? 7f : 10f;

        bool useNormal = memberCount <= 9
            || (fitTwoRowNormal && FitsInTwoRows(memberCount, normalW, normalTileH, normalGap, rawAvailW, hasCustomH, rawAvailH));
        if (useNormal)
            return new(normalW, normalFrameH, normalCapH, normalTileH, normalGap, Compact: false);

        return new(62f, 52f, 16f, 68f, 6f, Compact: true);
    }

    /// <summary>
    /// Returns whether <paramref name="memberCount"/> tiles fit within two rows inside <paramref name="rawAvailW"/> and (when custom-sized)
    /// <paramref name="rawAvailH"/>.
    /// </summary>
    static bool FitsInTwoRows(int memberCount, float tileW, float tileH, float tileGap, float rawAvailW, bool hasCustomH, float rawAvailH)
    {
        float availW = MathF.Max(tileW, rawAvailW);
        int maxCols = Math.Max(1, (int)((availW + tileGap) / (tileW + tileGap)));
        int rows = (memberCount + maxCols - 1) / maxCols;
        if (rows > 2) return false;

        if (!hasCustomH) return true;

        float neededH = rows * tileH + Math.Max(0, rows - 1) * tileGap;
        return rawAvailH >= neededH;
    }

    /// <summary>
    /// The portrait's selection hotkey and the shortcut for opening a living member's inventory.
    /// </summary>
    static string PortraitTip(PlayerInterface player, CharacterSnapshot member, string name, int index)
    {
        string title = index < 10
            ? HudHotkeyTips.Format(player.Session.Bindings, name, InputAction.SelectMember1 + index)!
            : TooltipRuntime.TitleTag + name;

        if (member.Body is { Dead: true }) return title;

        return string.Concat(title, "\n", TooltipRuntime.MainTag, InventoryWindows.PortraitHint);
    }

    /// <summary>
    /// Ctrl-click keeps the selection intact. Ordinary clicks select, Shift toggles and a double click focuses the camera.
    /// </summary>
    static void PressPortrait(KitInput input, PlayerInterface player, CharacterSnapshot member, bool doubleClick)
    {
        if (input.CtrlHeld && member.Body is not { Dead: true }) player.InventoryWindows.OpenPortraitInventory(member);
        else if (doubleClick) player.FocusMember(member.Id, false);
        else player.Select([member.Id], input.ShiftHeld, toggle: true);   // Shift toggles, as the squad bar's (FUN_140413cd0)
    }

    /// <summary>
    /// Updates each squad member's hit-flash timer from health drops and returns whether any member has an active alert pulse or hit flash
    /// (which prevents replaying a static cached dock slice).
    /// </summary>
    bool UpdateMemberAlerts(IReadOnlyList<CharacterSnapshot> members, Vector3 camEye, Vector3 camTarget, float dt, bool instant,
        bool showStatusIcons)
    {
        bool anyActive = false;
        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            float flash = UpdateHitFlash(m, dt, instant);
            bool isDowned = m.Body is { Dead: true } or { Unconscious: true } or { Coma: true } || !m.CarriedBy.IsNone || m.InBed;
            bool isUnconscious = m.Body is { Dead: false, Unconscious: true } or { Dead: false, Coma: true } || (m.Body is not { Dead: true } && m.InBed);
            bool needsHealing = m.Body is { Dead: false } body && (body.NeedsAid || body.Bleeding > 0.001f);
            bool isUnderAttack = m.CombatMode || PortraitBar.InDangerAway(m, camEye, camTarget) || (!isDowned && m.Threatened);
            if (isUnderAttack || flash > 0f || (showStatusIcons && isUnconscious && !needsHealing && !instant)) anyActive = true;
        }

        return anyActive;
    }

    /// <summary>
    /// Samples <paramref name="m"/>'s body health to trigger or decay its crimson portrait hit flash.
    /// </summary>
    float UpdateHitFlash(CharacterSnapshot m, float dt, bool instant)
    {
        if (m.Body is not { } body) return 0f;

        if (!_hitFlashes.TryGetValue(m.Id, out var prev))
        {
            _hitFlashes[m.Id] = (body.WorstPart, body.Blood, 0f);
            return 0f;
        }

        bool worstDropped = !float.IsNaN(body.WorstPart) && !float.IsNaN(prev.WorstPart)
            && prev.WorstPart - body.WorstPart > HitDropThreshold;
        bool bloodDropped = prev.Blood - body.Blood > HitDropThreshold;
        float flash = worstDropped || bloodDropped
            ? 1f
            : instant
                ? 0f
                : MathF.Max(0f, prev.Flash - dt / HitFlashDuration);
        _hitFlashes[m.Id] = (body.WorstPart, body.Blood, flash);
        return flash;
    }

    /// <summary>
    /// While the button is held draws the dragged portrait at the pointer (<paramref name="frame"/> sized); once let go drops it on the portrait
    /// under the pointer (<see cref="SquadDockDrag.Release"/>).
    /// </summary>
    void EndDrag(KitCanvas canvas, PlayerInterface player, Vector2 frame)
    {
        if (!_drag.Active) return;

        if (canvas.Input.LeftDown)
        {
            _drag.DrawGhost(canvas, frame);
            return;
        }

        var target = canvas.Input.BlockedByWindow ? null : MemberAt(canvas.Input.Pointer);
        _drag.Release(player, target, canvas.Input.ShiftHeld);
    }

    /// <summary>
    /// The note on a dark pill just above the dock naming the faction's other players who also select the viewer's selected characters
    /// (<see cref="OtherSelectors.SquadBarNote"/>); nothing when none does. Outside the dock's cached slice, so it follows the snapshot every frame.
    /// </summary>
    static void DrawOtherSelectorsNote(KitCanvas canvas, PlayerInterface player, UiRect bounds, float s)
    {
        if (OtherSelectors.SquadBarNote(player) is not { } note) return;

        float size = 12.5f * s;
        float width = canvas.Renderer.MeasureText(note, size) + 16f * s;
        float height = canvas.Renderer.LineHeight(size) + 6f * s;
        var pill = new UiRect(MathF.Round(bounds.X + (bounds.Width - width) * 0.5f), MathF.Round(bounds.Y - height - 4f * s), width, height);
        canvas.Renderer.Rect(pill, UiTokens.Rgba(10, 8, 7, 0.62f), height * 0.5f);
        canvas.DrawCenteredText(note, pill, size, OtherSelectors.HudColour);
    }

    /// <summary>
    /// The member whose portrait tile was drawn under screen point <paramref name="p"/> last frame; null over none (an item let go there is given
    /// to that member, as over a classic squad bar portrait, <see cref="PortraitBar.SquadBarMemberAt"/>).
    /// </summary>
    public CharacterId? MemberAt(Vector2 p)
    {
        foreach (var (rect, id) in _tiles)
            if (rect.Contains(p.X, p.Y)) return id;

        return null;
    }

    /// <summary>
    /// Forgets last frame's portrait tiles: called at the start of every HUD frame, so a frame that does not draw the dock (the HUD hidden) leaves
    /// none for <see cref="MemberAt"/>, and a portrait drag ends unmade.
    /// </summary>
    public void ForgetTiles()
    {
        _tiles.Clear();
        _drag.Cancel();
    }

    /// <summary>
    /// The free span (screen X, left and right) of a dock left in its default area (bottom-centre, not moved sideways, not resized) between the
    /// <paramref name="neighbours"/> that reach its bottom edge, a <see cref="NeighbourGap"/> from each; null for a dock placed elsewhere. The
    /// inspector and command docks differ in width, so centring on the screen instead put the portraits under the wider one (#2413).
    /// </summary>
    static (float Left, float Right)? DefaultArea(HudDockPlacement placement, ReadOnlySpan<UiRect> neighbours, float viewportW, float viewportH,
        float baseScale)
    {
        bool moved = placement.Anchor != HudAnchor.BottomCenter || placement.OffsetX != 0f || placement.Width is not null;
        if (moved) return null;

        float bottom = viewportH + placement.OffsetY * baseScale - 1f;
        float gap = NeighbourGap * baseScale;
        float left = 0f;
        float right = viewportW;
        foreach (var r in neighbours)
        {
            if (r.Width <= 0f || bottom < r.Y || bottom > r.Y + r.Height) continue;

            if (r.X + r.Width * 0.5f < viewportW * 0.5f)
                left = MathF.Max(left, r.X + r.Width + gap);
            else
                right = MathF.Min(right, r.X - gap);
        }

        return right > left ? (left, right) : null;
    }

    #endregion

    #region Squad Switchers

    /// <summary>
    /// Draws the horizontal squad tab strip (top or bottom) with <see cref="SquadTabAlerts"/> off-screen combat pulses.
    /// </summary>
    static void DrawSquadTabs(KitCanvas canvas, PlayerInterface player, List<SquadView> squads, List<string> tabNames, UiRect r,
        bool solidDock, bool tabsBottom, string alignMode, float s, Action<SquadView, UiRect>? drawTabBadge)
    {
        if (solidDock)
        {
            canvas.Renderer.Rect(r, UiTokens.Rgba(10, 8, 7, 0.44f));
            float ruleY = tabsBottom ? r.Y : r.Y + r.Height - 1f;
            canvas.Rule(r.X, ruleY, r.Width);
        }
        else
        {
            canvas.Renderer.Rect(r, UiTokens.Rgba(12, 10, 8, 0.78f), 6f * s, canvas.Tokens.Main with { W = 0.16f }, 1f);
        }

        var alerts = player.SquadTabAlerts.AlertingTabs();
        int activeSquad = player.Session.CurrentSnapshot.ActiveSquad;
        float fontPx = 11f * s;
        float gap = 3f * s;
        float padX = 6f * s;
        float availW = MathF.Max(20f * s, r.Width - padX * 2f);
        float totalW = 0f;
        float rawSum = 0f;

        Span<float> tabWidths = squads.Count <= 32 ? stackalloc float[squads.Count] : new float[squads.Count];
        for (int i = 0; i < squads.Count; i++)
        {
            string lbl = $"{tabNames[i]} {squads[i].Members.Count}";
            tabWidths[i] = MathF.Max(46f * s, canvas.Renderer.MeasureText(lbl, fontPx, 0.5f * s, uppercase: true) + 20f * s);
            rawSum += tabWidths[i];
            totalW += tabWidths[i] + (i > 0 ? gap : 0f);
        }

        // Proportionally shrink tabs when constrained by a narrow custom width or many squads
        if (totalW > availW && rawSum > 0f)
        {
            float gapsTotal = gap * Math.Max(0, squads.Count - 1);
            float ratio = MathF.Max(0.25f, (availW - gapsTotal) / rawSum);
            totalW = 0f;
            for (int i = 0; i < squads.Count; i++)
            {
                tabWidths[i] = MathF.Max(24f * s, tabWidths[i] * ratio);
                totalW += tabWidths[i] + (i > 0 ? gap : 0f);
            }
        }

        float curX = alignMode.Equals("left", StringComparison.OrdinalIgnoreCase)
            ? r.X + padX
            : alignMode.Equals("right", StringComparison.OrdinalIgnoreCase)
                ? r.X + MathF.Max(padX, r.Width - totalW - padX)
                : r.X + MathF.Max(padX, (r.Width - totalW) * 0.5f);
        float tabH = 22f * s;
        float tabY = r.Y + (r.Height - tabH) * 0.5f;

        canvas.Renderer.PushClip(r);
        for (int i = 0; i < squads.Count; i++)
        {
            var sq = squads[i];
            var tabR = new UiRect(curX, tabY, tabWidths[i], tabH);
            curX += tabWidths[i] + gap;

            bool isActive = sq.Id == activeSquad;
            bool hasAlert = false;
            for (int a = 0; a < alerts.Count; a++)
            {
                if (alerts[a].Squad == sq.Id)
                {
                    hasAlert = true;
                    break;
                }
            }

            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x230u, i), tabR, focusable: true);
            if (isActive)
            {
                canvas.PaperCard(tabR, 3f, dropShadow: false);
            }
            else if (hasAlert)
            {
                float pulse = 0.25f + 0.45f * canvas.Motion.Pulse(1.8f);
                canvas.Renderer.Rect(tabR, canvas.Tokens.BadBright with { W = pulse }, 3f * s, canvas.Tokens.BadBright with { W = 0.85f }, 1f);
            }
            else if (hovered)
            {
                canvas.Renderer.Rect(tabR, canvas.Tokens.Main with { W = 0.14f }, 3f * s);
            }

            string cap = string.Format(CultureInfo.InvariantCulture, "{0} {1}", tabNames[i], sq.Members.Count);
            string fittedCap = canvas.Renderer.FitText(cap, MathF.Max(12f, tabR.Width - 10f * s), fontPx, 0.5f * s, uppercase: true);
            var col = isActive ? canvas.Tokens.Secondary : hovered ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright;
            canvas.DrawCenteredText(fittedCap, tabR, fontPx, col, 0.5f * s, uppercase: true);
            drawTabBadge?.Invoke(sq, tabR);

            if (clicked && !isActive)
                player.Say(new ActiveSquadCommand(sq.Id) { Tick = player.Session.CommandTick });
        }

        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Measures the logical (1x scale) width needed to display all squad tabs comfortably without overflow.
    /// </summary>
    static float MeasureTabsLogicalWidth(KitCanvas canvas, List<SquadView> squads, List<string> tabNames)
    {
        float total = 12f;
        for (int i = 0; i < squads.Count; i++)
        {
            string lbl = $"{tabNames[i]} {squads[i].Members.Count}";
            float tw = MathF.Max(46f, canvas.Renderer.MeasureText(lbl, 11f, 0.5f, uppercase: true) + 20f);
            total += tw + (i > 0 ? 3f : 0f);
        }

        return total;
    }

    /// <summary>
    /// Draws the compact squad stepper switcher.
    /// </summary>
    static void DrawSquadStepper(KitCanvas canvas, PlayerInterface player, List<SquadView> squads, UiRect r, float s)
    {
        int activeSquad = player.Session.CurrentSnapshot.ActiveSquad;
        int idx = 0;
        for (int i = 0; i < squads.Count; i++)
        {
            if (squads[i].Id == activeSquad)
            {
                idx = i;
                break;
            }
        }

        var cur = squads[idx];
        string lbl = string.Format(CultureInfo.InvariantCulture, "{0} ({1})", player.ShownName(cur), cur.Members.Count);
        string? tip = HudHotkeyTips.For(canvas, r, player, Loc.Tr("Cycle squads"), InputAction.ChangeSquad);
        int delta = canvas.StepperPill(KitMotion.Id(0x240u), r, lbl, canPrev: squads.Count > 1, canNext: squads.Count > 1, tooltip: tip);
        if (delta != 0)
        {
            int next = (idx + delta + squads.Count) % squads.Count;
            player.Say(new ActiveSquadCommand(squads[next].Id) { Tick = player.Session.CommandTick });
        }
    }

    #endregion
}
