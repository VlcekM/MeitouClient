using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI Build Mode interface rendered on <see cref="KitCanvas"/> in <see cref="UiMode.Meitou"/>:
/// a minimalist bottom-left grid building/furniture selector with search (no scope checkboxes), a compact building details plate immediately
/// to its right (with tiny material item icons and variant stepper), a compact bottom-right actions plate (Floor, Precision toggle, parchment
/// Confirm, Undo, Close), and world-projected 3D X/Y/Z translation gizmo and floating delete X buttons for queued ghosts and already-placed
/// player furniture.
/// </summary>
internal sealed class MeitouBuildWindow
{
    #region Constants & Fields

    /// <summary>
    /// Outer screen margin in logical pixels.
    /// </summary>
    const float Margin = 14f;

    /// <summary>
    /// Gap between adjacent bottom plates in logical pixels.
    /// </summary>
    const float PlateGap = 8f;

    /// <summary>
    /// Logical size of the bottom-left Building Selector plate.
    /// </summary>
    const float SelectorWidth = 532f, SelectorHeight = 304f;

    /// <summary>
    /// Logical width of the compact Building Details plate placed immediately right of the selector.
    /// </summary>
    const float DetailsWidth = 296f;

    /// <summary>
    /// Logical size of the compact bottom-right Actions plate.
    /// </summary>
    const float ActionsWidth = 348f, ActionsHeight = 304f;

    /// <summary>
    /// Number of icon tile columns in the bottom-left building/furniture grid view.
    /// </summary>
    const int GridColumns = 5;

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdSearchBox = KitMotion.Id(0x7100u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x7101u);
    static readonly ulong IdCatScroll = KitMotion.Id(0x7102u);
    static readonly ulong IdGridScroll = KitMotion.Id(0x7103u);
    static readonly ulong IdDescScroll = KitMotion.Id(0x7104u);
    static readonly ulong IdVariantPrev = KitMotion.Id(0x7105u);
    static readonly ulong IdVariantNext = KitMotion.Id(0x7106u);
    static readonly ulong IdFloorDown = KitMotion.Id(0x7107u);
    static readonly ulong IdFloorUp = KitMotion.Id(0x7108u);
    static readonly ulong IdFloorLabel = KitMotion.Id(0x7109u);
    static readonly ulong IdPrecision = KitMotion.Id(0x710Au);
    static readonly ulong IdConfirm = KitMotion.Id(0x710Bu);
    static readonly ulong IdUndo = KitMotion.Id(0x710Cu);
    static readonly ulong IdRedo = KitMotion.Id(0x7110u);
    static readonly ulong IdClose = KitMotion.Id(0x710Du);
    static readonly ulong IdGizmoToggle = KitMotion.Id(0x710Eu);
    static readonly ulong IdGridToggle = KitMotion.Id(0x710Fu);
    static readonly ulong IdViewList = KitMotion.Id(0x7111u);
    static readonly ulong IdViewGrid = KitMotion.Id(0x7112u);
    static readonly ulong IdGizmoRotate = KitMotion.Id(0x7113u);
    static readonly ulong IdRoadsToggle = KitMotion.Id(0x7114u);
    static readonly ulong IdLimitsToggle = KitMotion.Id(0x7115u);
    static readonly ulong IdAxisGlobal = KitMotion.Id(0x7116u);
    static readonly ulong IdAxisLocal = KitMotion.Id(0x7117u);

    /// <summary>
    /// Modern sleek gizmo axis colours (normal, hovered/active, and subtle drop shadow).
    /// </summary>
    static readonly Vector4 AxisXCol = UiTokens.Hex(0xe5534b);
    static readonly Vector4 AxisXHot = UiTokens.Hex(0xff7b72);
    static readonly Vector4 AxisYCol = UiTokens.Hex(0x46c963);
    static readonly Vector4 AxisYHot = UiTokens.Hex(0x78e88f);
    static readonly Vector4 AxisZCol = UiTokens.Hex(0x3f8ef2);
    static readonly Vector4 AxisZHot = UiTokens.Hex(0x79b8ff);
    static readonly Vector4 GizmoShadow = UiTokens.Rgba(0, 0, 0, 0.34f);

    /// <summary>
    /// Projected screen-space gizmo axis segments recorded during the last draw for exact pointer hit testing.
    /// </summary>
    readonly (GizmoAxis Axis, Vector2 Start, Vector2 End)[] _gizmoAxes = new (GizmoAxis, Vector2, Vector2)[3];

    /// <summary>
    /// Projected screen-space center pivot of the active gizmo (hit target for <see cref="GizmoAxis.XZ"/> horizontal dragging).
    /// </summary>
    Vector2 _gizmoOrigin;

    /// <summary>
    /// Number of segments the projected <see cref="GizmoAxis.Yaw"/> rotation ring is drawn and hit-tested with.
    /// </summary>
    const int RingSegments = 48;

    /// <summary>
    /// Projected screen-space points of the rotation rings (0: Pitch X, 1: Yaw Y, 2: Roll Z), recorded during the last draw (closed loops).
    /// </summary>
    readonly Vector2[][] _gizmoRings = [new Vector2[RingSegments], new Vector2[RingSegments], new Vector2[RingSegments]];

    /// <summary>
    /// Whether each entry of <see cref="_gizmoRings"/> holds a fully projected ring this frame.
    /// </summary>
    readonly bool[] _gizmoRingVisible = new bool[3];

    /// <summary>
    /// Whether the gizmo is currently showing the Level Editor's 3-axis Rotate rings (true) or the Move arrows + Yaw ring (false).
    /// </summary>
    bool _gizmoShowingRotate;

    /// <summary>
    /// One translation arrow of the gizmo.
    /// </summary>
    /// <param name="Axis">The axis it drags along.</param>
    /// <param name="Dir">Its world direction (flipped toward the camera).</param>
    /// <param name="Label">Its letter.</param>
    /// <param name="BaseCol">Its colour.</param>
    /// <param name="HotCol">Its colour while hovered or dragged.</param>
    readonly record struct AxisSpec(GizmoAxis Axis, Vector3 Dir, string Label, Vector4 BaseCol, Vector4 HotCol);

    /// <summary>
    /// This frame's translation arrows, in X, Y, Z order.
    /// </summary>
    readonly AxisSpec[] _gizmoSpecs = new AxisSpec[3];

    /// <summary>
    /// The world point the gizmo's handles stand on this frame.
    /// </summary>
    Vector3 _gizmoOrigin3;

    /// <summary>
    /// The world length of the gizmo's arrows this frame.
    /// </summary>
    float _gizmoWorldLen;

    /// <summary>
    /// Camera-facing axis signs (+1 or -1) so gizmo arrows perform a 180° flip to stay reachable from any orbit angle.
    /// </summary>
    float _gizmoSignX = 1f, _gizmoSignY = 1f, _gizmoSignZ = 1f;

    /// <summary>
    /// Whether <see cref="_gizmoAxes"/> holds a valid projected gizmo this frame.
    /// </summary>
    bool _gizmoVisible;

    /// <summary>
    /// Screen-space hit radius for clicking a gizmo arrow shaft or tip (updated with current scale).
    /// </summary>
    float _gizmoHitRadius = 11f;

    /// <summary>
    /// Screen-space hit radius for clicking the center white dot to move along X and Z only.
    /// </summary>
    float _gizmoCenterHitRadius = 12f;

    /// <summary>
    /// Live screen-space bounds of the three Build Mode plates (consumed by <see cref="HudEditOverlay"/> in Build layout edit mode).
    /// </summary>
    public UiRect LastSelectorBounds { get; private set; }
    public UiRect LastDetailsBounds { get; private set; }
    public UiRect LastActionsBounds { get; private set; }

    /// <summary>
    /// Active player interface reference retained for gizmo pointer callbacks.
    /// </summary>
    PlayerInterface? _player;

    /// <summary>
    /// True while the user is editing the search box so typing syncs live into <see cref="BuildMode.SetNativeSearchQuery"/>.
    /// </summary>
    bool _wasEditingSearch;

    /// <summary>
    /// True when the bottom-left building selector shows the dense single-file vertical list (with material icons under each name); false for the
    /// multi-column icon grid.
    /// </summary>
    bool _listView = true;

    /// <summary>
    /// Last selected building cached so the Building Details plate slides smoothly down with the rest of the bar when leaving build mode.
    /// </summary>
    BuildingBuildData? _lastBuilding;

    /// <summary>
    /// Last queue count cached so the Confirm button badge stays stable while sliding out on exit.
    /// </summary>
    int _lastQueueCount;

    /// <summary>
    /// Progress (<c>0..1</c>) of the Building Details plate horizontal glide when a building is chosen or cleared inside build mode.
    /// </summary>
    float _detailsProgress;

    /// <summary>
    /// Duration (seconds) and horizontal glide distance (logical px) for the Building Details plate reveal.
    /// </summary>
    const float DetailsDuration = 0.14f, DetailsSlidePx = 14f;

    #endregion

    #region Entry Point & Gizmo Input

    /// <summary>
    /// Whether the gizmo is currently dragging an axis (used by <see cref="HudComposer"/> to keep pointer capture).
    /// </summary>
    public bool CapturesGizmo => _player is { Build.Active: true, Build.Gizmo.Dragging: true };

    /// <summary>
    /// Whether the pointer is currently hovering one of the 3D gizmo axes.
    /// </summary>
    public bool PointerOverGizmo => _player is { Build.Active: true } p && _gizmoVisible && p.Build.Gizmo.HoveredAxis != GizmoAxis.None;

    /// <summary>
    /// Attempts to begin an X/Y/Z axis drag when the left mouse button is pressed over a projected gizmo arrow.
    /// </summary>
    public bool TryStartGizmoDrag(Vector2 mouse)
    {
        if (_player is not { Build.Active: true } player || !_gizmoVisible) return false;
        var axis = HitTestGizmo(mouse);
        if (axis == GizmoAxis.None) return false;
        return player.Build.Gizmo.BeginAxisDrag(player.Build, axis, mouse);
    }

    /// <summary>
    /// Ends an active X/Y/Z axis drag on left mouse release; returns true when consumed.
    /// </summary>
    public bool TryEndGizmoDrag()
    {
        if (_player is not { Build.Active: true, Build.Gizmo.Dragging: true } player) return false;
        player.Build.Gizmo.EndDrag(player.Build, cancel: false);
        return true;
    }

    /// <summary>
    /// Cancels an active X/Y/Z axis drag on Escape without closing build mode; returns true when consumed.
    /// </summary>
    public bool TryCancelGizmoDrag()
    {
        if (_player is not { Build.Active: true, Build.Gizmo.Dragging: true } player) return false;
        player.Build.Gizmo.EndDrag(player.Build, cancel: true);
        return true;
    }

    /// <summary>
    /// Draws the native Meitou Build Mode UI and world gizmo with slide/fade progress <paramref name="visibility"/> (<c>0..1</c>); returns true
    /// when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, HudLayoutConfig layout, float viewportW, float viewportH, float baseScale,
        float visibility = 1f, float slidePx = 56f, bool editPreview = false)
    {
        _player = player;
        _gizmoVisible = false;

        bool hardHidden = HudComposer.HardHidden(player);
        if (hardHidden || (!editPreview && visibility <= 0.001f))
        {
            if (_wasEditingSearch && canvas.Input.EditingId == IdSearchBox) canvas.Input.CancelEdit();
            _wasEditingSearch = false;
            _lastBuilding = null;
            _lastQueueCount = 0;
            _detailsProgress = 0f;
            return false;
        }

        bool interactive = player.Build.Active && !editPreview;
        if (editPreview) visibility = 1f;
        if (!interactive && _wasEditingSearch && canvas.Input.EditingId == IdSearchBox)
        {
            canvas.Input.CancelEdit();
            _wasEditingSearch = false;
        }

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = baseScale;
        canvas.Scale = s;
        _gizmoHitRadius = 12f * s;
        _gizmoCenterHitRadius = 12f * s;
        if (!interactive) canvas.Input.BlockedByWindow = true;

        if (interactive)
        {
            SyncLiveSearch(canvas, player);
            _lastQueueCount = player.Build.BuildQueue.Count;
        }

        // Track selected building and smooth reveal of the Building Details plate.
        var activeBuilding = interactive ? player.Build.CurrentBuilding() : null;
        if (activeBuilding is not null) _lastBuilding = activeBuilding;
        var previewBuilding = editPreview
            ? activeBuilding ?? _lastBuilding ?? player.Build.BuildGroups().FirstOrDefault()?.Members.FirstOrDefault()
            : null;
        bool wantsDetails = editPreview ? previewBuilding is not null : (interactive ? activeBuilding is not null : _lastBuilding is not null);
        _detailsProgress = editPreview
            ? 1f
            : canvas.Motion.Advance(_detailsProgress, wantsDetails ? DetailsDuration : -DetailsDuration * 0.75f);
        if (!wantsDetails && _detailsProgress <= 0.001f) _lastBuilding = null;

        // Resolve plate rectangles from HudLayoutConfig so HUD Edit Mode can reposition & scale each Build Mode plate.
        float totalNeeded = (SelectorWidth + DetailsWidth + ActionsWidth + PlateGap * 2f + Margin * 2f) * s;
        float fit = totalNeeded > viewportW ? MathF.Max(0.65f, viewportW / totalNeeded) : 1f;
        float ps = s * fit;

        var selPlace = layout.GetOrCreate(HudLayoutConfig.BuildSelectorId);
        var detPlace = layout.GetOrCreate(HudLayoutConfig.BuildDetailsId);
        var actPlace = layout.GetOrCreate(HudLayoutConfig.BuildActionsId);

        var selectorR = selPlace.ResolveRect(viewportW, viewportH, SelectorWidth, SelectorHeight, ps);
        var detailsR = detPlace.ResolveRect(viewportW, viewportH, DetailsWidth, SelectorHeight, ps);
        var actionsR = actPlace.ResolveRect(viewportW, viewportH, ActionsWidth, ActionsHeight, ps);
        LastSelectorBounds = selectorR;
        LastDetailsBounds = detailsR;
        LastActionsBounds = actionsR;

        // Snap grid overlay, floating delete X buttons, gizmo, and placement drag-rotate cue draw first.
        if (interactive)
        {
            canvas.Scale = ps;
            bool pointerOverPlates = canvas.Input.BlockedByWindow
                || (selPlace.Visible && selectorR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
                || (detPlace.Visible && activeBuilding is not null && detailsR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
                || (actPlace.Visible && actionsR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y));
            canvas.Renderer.PushOpacity(visibility);
            var target = SelectedTarget(player.Build);
            if (player.Build.Gizmo.IsGridSnap) DrawWorldGridOverlay(canvas, player, viewportW, viewportH, ps, target);
            PlaceWorldGizmo(player, viewportW, viewportH, ps, target);
            DrawWorldFloatingDeletes(canvas, player, viewportW, viewportH, ps, pointerOverPlates);
            DrawWorldGizmo(canvas, player, viewportW, viewportH, ps, pointerOverPlates);
            DrawPlacementRotateGuide(canvas, player, viewportW, viewportH, ps, pointerOverPlates);
            canvas.Renderer.PopOpacity();
        }

        // Slide the bottom build plates smoothly up from below the bottom edge (and back down on exit).
        float slideY = editPreview ? 0f : (1f - visibility) * slidePx * ps;
        canvas.Renderer.PushOffset(new Vector2(0f, slideY));
        canvas.Renderer.PushOpacity(visibility);

        // Soft bottom vignette behind the corner plates.
        canvas.Scale = ps;
        canvas.Vignette(viewportW, viewportH, SelectorWidth + DetailsWidth, ActionsWidth);

        // Bottom-left Building Selector (search + categories + 5-col icon grid).
        if (selPlace.Visible || editPreview)
        {
            canvas.Scale = ps * selPlace.Scale;
            DrawSelectorPlate(canvas, player, selectorR, ps * selPlace.Scale, interactive);
        }

        // Building Details plate (with soft horizontal glide on first selection).
        var shownBuilding = editPreview ? previewBuilding : _lastBuilding;
        if ((detPlace.Visible || editPreview) && shownBuilding is not null && _detailsProgress > 0.001f)
        {
            float dEase = 1f - MathF.Pow(1f - _detailsProgress, 3f);
            float dSlideX = editPreview ? 0f : -(1f - dEase) * DetailsSlidePx * ps;
            canvas.Scale = ps * detPlace.Scale;
            canvas.Renderer.PushOffset(new Vector2(dSlideX, 0f));
            canvas.Renderer.PushOpacity(dEase);
            DrawDetailsPlate(canvas, player, shownBuilding, detailsR, ps * detPlace.Scale, interactive);
            canvas.Renderer.PopOpacity();
            canvas.Renderer.PopOffset();
        }

        // Bottom-right compact Actions plate + floating error banner when placement is blocked.
        if (actPlace.Visible || editPreview)
        {
            canvas.Scale = ps * actPlace.Scale;
            DrawActionsPlate(canvas, player, actionsR, ps * actPlace.Scale, interactive);
            if (interactive && player.Build.BuildMessage is { Length: > 0 } msg)
                DrawErrorBanner(canvas, msg, actionsR, ps * actPlace.Scale);
            else if (interactive && player.Build.DecayWarning is { Length: > 0 } warn)
                DrawWarningBanner(canvas, warn, actionsR, ps * actPlace.Scale);
        }

        canvas.Renderer.PopOpacity();
        canvas.Renderer.PopOffset();

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Bottom-Left Grid Selector

    /// <summary>
    /// Keeps <see cref="BuildMode.SetNativeSearchQuery"/> live-synced while the user types in the search box.
    /// </summary>
    void SyncLiveSearch(KitCanvas canvas, PlayerInterface player)
    {
        bool editing = canvas.Input.EditingId == IdSearchBox;
        if (editing)
        {
            player.Build.SetNativeSearchQuery(canvas.Input.EditBuffer);
        }
        else if (canvas.Input.CommittedEditId == IdSearchBox)
        {
            player.Build.SetNativeSearchQuery(canvas.Input.CommittedEditText);
        }

        _wasEditingSearch = editing;
    }

    /// <summary>
    /// Draws the bottom-left Building Selector plate: compact search bar with List/Grid view toggle icons, dense scrollable Categories rail, and
    /// either the single-file Building/Furniture list (with inline material icons) or the 5-column icon grid.
    /// </summary>
    void DrawSelectorPlate(KitCanvas canvas, PlayerInterface player, UiRect r, float s, bool interactive)
    {
        if (interactive) canvas.Input.RegisterHitArea(r);
        canvas.Plate(r, canvas.Tokens.RadiusCard, tileOffset: new Vector2(-40f, -60f));

        float pad = 8f * s;
        float searchH = 26f * s;
        float viewBtnSize = searchH;
        float viewGap = 4f * s;
        float searchW = r.Width - pad * 2f - viewBtnSize * 2f - viewGap * 2f;
        var searchR = new UiRect(r.X + pad, r.Y + pad, searchW, searchH);
        DrawSearchBar(canvas, player, searchR, s);

        var listBtnR = new UiRect(searchR.X + searchR.Width + viewGap, r.Y + pad, viewBtnSize, viewBtnSize);
        var gridBtnR = new UiRect(listBtnR.X + viewBtnSize + viewGap, r.Y + pad, viewBtnSize, viewBtnSize);
        if (DrawViewModeButton(canvas, IdViewList, listBtnR, listIcon: true, selected: _listView, Loc.Tr("List view"), s))
            _listView = true;
        if (DrawViewModeButton(canvas, IdViewGrid, gridBtnR, listIcon: false, selected: !_listView, Loc.Tr("Grid view"), s))
            _listView = false;

        float divY = searchR.Y + searchR.Height + 5f * s;
        canvas.Rule(r.X + pad, divY, r.Width - pad * 2f, soft: true);

        float bodyY = divY + 5f * s;
        float bodyH = r.Y + r.Height - bodyY - pad;
        float catW = 122f * s;
        float colGap = 6f * s;

        var catR = new UiRect(r.X + pad, bodyY, catW, bodyH);
        var itemsR = new UiRect(catR.X + catR.Width + colGap, bodyY, r.Width - pad * 2f - catW - colGap, bodyH);

        DrawCategoriesRail(canvas, player, catR, s);
        if (_listView) DrawBuildingList(canvas, player, itemsR, s);
        else DrawBuildingGrid(canvas, player, itemsR, s);
    }

    /// <summary>
    /// Draws a compact forged icon button switching between the dense vertical list view and the icon grid view.
    /// </summary>
    static bool DrawViewModeButton(KitCanvas canvas, ulong id, UiRect r, bool listIcon, bool selected, string tooltip, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(id, r, selected: selected, danger: false, disabled: false,
            tooltip: tooltip);
        var col = selected ? t.BrassLight : hovered ? t.PaperLight : textCol;

        float cx = drawR.X + drawR.Width * 0.5f;
        float cy = drawR.Y + drawR.Height * 0.5f;
        if (listIcon)
        {
            float left = cx - 6f * s;
            float dot = 2.4f * s;
            float barX = left + dot + 2.2f * s;
            float barW = 7.6f * s;
            float barH = 2.0f * s;
            for (int row = -1; row <= 1; row++)
            {
                float y = cy + row * 4.2f * s;
                canvas.Renderer.Rect(new UiRect(left, y - dot * 0.5f, dot, dot), col, 0.7f * s);
                canvas.Renderer.Rect(new UiRect(barX, y - barH * 0.5f, barW, barH), col, 0.7f * s);
            }
        }
        else
        {
            float sq = 4.6f * s;
            float g = 2.4f * s;
            float x0 = cx - sq - g * 0.5f;
            float y0 = cy - sq - g * 0.5f;
            for (int ry = 0; ry < 2; ry++)
            {
                for (int rx = 0; rx < 2; rx++)
                {
                    canvas.Renderer.Rect(new UiRect(x0 + rx * (sq + g), y0 + ry * (sq + g), sq, sq), col, 1.0f * s);
                }
            }
        }

        return clicked;
    }

    /// <summary>
    /// Draws the clean full-width search input well with magnifying glass glyph and clear X button (no scope checkboxes).
    /// </summary>
    void DrawSearchBar(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        bool editing = canvas.Input.EditingId == IdSearchBox;
        string query = editing ? canvas.Input.EditBuffer : player.Build.Search.Filter.Query;

        canvas.Well(r, 5f);
        if (editing)
            canvas.Renderer.Rect(r, Vector4.Zero, 5f * s, t.BrassLight with { W = 0.65f }, 1.2f * s);

        // Magnifying glass glyph on left.
        float iconCx = r.X + 14f * s;
        float iconCy = r.Y + r.Height * 0.47f;
        float rad = 4.5f * s;
        var glassCol = editing ? t.PaperLight : t.GreyedBright;
        canvas.Renderer.Rect(new UiRect(iconCx - rad, iconCy - rad, rad * 2f, rad * 2f), Vector4.Zero, rad, glassCol, 1.4f * s);
        canvas.Renderer.Line(new Vector2(iconCx + rad * 0.7f, iconCy + rad * 0.7f),
            new Vector2(iconCx + rad * 1.45f, iconCy + rad * 1.45f), 1.5f * s, glassCol);

        // Clear X button on right when query is non-empty.
        float clearSize = 21f * s;
        var clearR = new UiRect(r.X + r.Width - clearSize - 4f * s, r.Y + (r.Height - clearSize) * 0.5f, clearSize, clearSize);
        bool hasText = query.Length > 0;
        if (hasText)
        {
            var (cHov, _, cClick, _, _) = canvas.Input.Interact(IdSearchClear, clearR, null, focusable: false);
            canvas.Renderer.Rect(clearR, cHov ? t.BadBright with { W = 0.25f } : UiTokens.Rgba(30, 24, 21, 0.85f),
                4f * s, cHov ? t.BadBright with { W = 0.7f } : t.PlateRimSoft, 1f * s);
            DrawCrossGlyph(canvas.Renderer, clearR, 3.8f * s, 1.5f * s, cHov ? t.PaperLight : t.Main);
            if (cClick)
            {
                if (editing) canvas.Input.CancelEdit();
                player.Build.SetNativeSearchQuery("");
                return;
            }
        }

        var fieldR = new UiRect(r.X + 26f * s, r.Y, r.Width - 30f * s - (hasText ? clearSize + 6f * s : 0f), r.Height);
        MeitouPanelHelpers.DrawSearchText(canvas, IdSearchBox, fieldR, player.Build.Search.Filter.Query, Loc.Tr("Search buildings"), s, hoverRadius: 4f);
    }

    /// <summary>
    /// Draws the scrollable left Categories rail inside a recessed well.
    /// </summary>
    void DrawCategoriesRail(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        var categories = player.Build.BuildCategories();
        string? current = player.Build.CurrentCategory();
        float pad = 3f * s;
        float rowH = 20f * s;
        float contentH = categories.Count * rowH + pad * 2f;
        float scroll = canvas.Input.Scroll(IdCatScroll, r, contentH, stepPx: rowH * 2.5f, barPadY: 4f * s, barHitW: 14f * s);

        var clipR = new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
        canvas.Renderer.PushClip(clipR);

        float scrollTrackW = contentH > r.Height + 1f ? 9f * s : 0f;
        float rowW = r.Width - pad * 2f - scrollTrackW;
        float px = 11.5f * s;
        float lh = canvas.Renderer.LineHeight(px);

        for (int i = 0; i < categories.Count; i++)
        {
            float ry = r.Y + pad + i * rowH - scroll;
            if (ry + rowH < r.Y || ry > r.Y + r.Height) continue;

            string cat = categories[i];
            bool selected = string.Equals(cat, current, StringComparison.Ordinal);
            var rowR = new UiRect(r.X + pad, ry, rowW, rowH - 1.5f * s);
            var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7200u, i), rowR, null, focusable: false);

            if (selected)
            {
                canvas.Renderer.GradientRect(rowR, t.Brass with { W = 0.42f }, t.Brass with { W = 0.16f }, 3.5f * s);
                canvas.Renderer.Rect(rowR, Vector4.Zero, 3.5f * s, t.BrassLight with { W = 0.45f }, 1f * s);
            }
            else if (hov)
            {
                canvas.Renderer.Rect(rowR, t.Main with { W = 0.10f }, 3.5f * s);
            }

            string shown = player.Build.ShownCategory(cat);
            string fitted = canvas.Renderer.FitText(shown, rowW - 12f * s, px);
            canvas.Renderer.DrawText(fitted, rowR.X + 8f * s, rowR.Y + (rowR.Height - lh) * 0.5f, px,
                selected || hov ? t.PaperLight : t.Main);

            if (clicked) player.Build.SelectCategory(cat);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(IdCatScroll, r, contentH, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws the dense single-file vertical Building/Furniture list inside a recessed well: building icon on the left, title (and optional variant
    /// badge) on the right, and compact material icons with quantities directly below the title.
    /// </summary>
    void DrawBuildingList(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        var groups = player.Build.BuildGroups();
        if (groups.Count == 0)
        {
            string empty = player.Build.CurrentCategory() is null ? Loc.Tr("Categories") : Loc.Tr("Nothing");
            canvas.DrawCenteredText(empty, r, 12f * s, t.GreyedBright);
            return;
        }

        int selectedIdx = player.Build.CurrentGroupIndex;
        float pad = 4f * s;
        float gap = 3f * s;
        float rowH = 38f * s;
        float contentH = pad * 2f + groups.Count * rowH + Math.Max(0, groups.Count - 1) * gap;
        float scroll = canvas.Input.Scroll(IdGridScroll, r, contentH, stepPx: rowH * 2f, barPadY: 4f * s, barHitW: 14f * s);

        var clipR = new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
        canvas.Renderer.PushClip(clipR);

        float scrollReserve = contentH > r.Height + 1f ? 9f * s : 0f;
        float rowW = r.Width - pad * 2f - scrollReserve;
        float titlePx = 12f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float qtyPx = 10f * s;
        float qtyH = canvas.Renderer.LineHeight(qtyPx);
        float badgePx = 9f * s;
        float iconSize = 30f * s;

        for (int i = 0; i < groups.Count; i++)
        {
            float ry = r.Y + pad + i * (rowH + gap) - scroll;
            if (ry + rowH < r.Y || ry > r.Y + r.Height) continue;

            var group = groups[i];
            bool selected = i == selectedIdx;
            var rowR = new UiRect(r.X + pad, ry, rowW, rowH);
            string shownName = BuildMode.ShownGroup(group);
            var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7300u, i), rowR, shownName, focusable: false);

            if (selected)
            {
                canvas.Renderer.GradientRect(rowR, t.Brass with { W = 0.36f }, t.Brass with { W = 0.14f }, 4f * s);
                canvas.Renderer.Rect(rowR, Vector4.Zero, 4f * s, t.BrassLight with { W = 0.65f }, 1.2f * s);
            }
            else if (hov)
            {
                canvas.Renderer.GradientRect(rowR, UiTokens.Rgba(44, 36, 30, 0.90f), UiTokens.Rgba(20, 16, 14, 0.90f), 4f * s);
                canvas.Renderer.Rect(rowR, Vector4.Zero, 4f * s, t.Main with { W = 0.35f }, 1f * s);
            }
            else
            {
                canvas.Renderer.Rect(rowR, UiTokens.Rgba(22, 18, 15, 0.72f), 4f * s, t.PlateRimSoft, 0.8f * s);
            }

            // Building icon on the left.
            var previewMember = selected && player.Build.CurrentBuilding() is { } cur ? cur : group.Default;
            var iconR = new UiRect(rowR.X + 5f * s, rowR.Y + (rowR.Height - iconSize) * 0.5f, iconSize, iconSize);
            DrawBuildingIcon(canvas, player, previewMember, iconR, s);

            // Right column: title on top, inline material icons + quantities underneath.
            float textX = iconR.X + iconR.Width + 8f * s;
            float textRight = rowR.X + rowR.Width - 6f * s;
            float badgeReserve = 0f;
            if (group.Members.Count > 1)
            {
                string badge = "x" + group.Members.Count.ToString(CultureInfo.InvariantCulture);
                float bw = MathF.Max(19f * s, canvas.Renderer.MeasureText(badge, badgePx) + 7f * s);
                float bh = 13.5f * s;
                var badgeR = new UiRect(textRight - bw, rowR.Y + 4f * s, bw, bh);
                canvas.Renderer.Rect(badgeR, UiTokens.Rgba(16, 13, 11, 0.90f), 3f * s, t.BrassLight with { W = 0.45f }, 0.9f * s);
                canvas.DrawCenteredText(badge, badgeR, badgePx, t.BrassLight);
                badgeReserve = bw + 6f * s;
            }

            float titleMaxW = MathF.Max(20f * s, textRight - textX - badgeReserve);
            string fitted = canvas.Renderer.FitText(shownName, titleMaxW, titlePx);
            float titleY = rowR.Y + 4f * s;
            canvas.Renderer.DrawText(fitted, textX, titleY, titlePx, selected || hov ? t.PaperLight : t.Main);

            // Inline material icons + counts directly below the title.
            float matIconMaxW = 19f * s;
            float matIconMaxH = 14f * s;
            float matY = MathF.Max(titleY + titleH + 1f * s, rowR.Y + rowR.Height - matIconMaxH - 3f * s);
            if (previewMember.Materials.Count == 0)
            {
                canvas.Renderer.DrawText(Loc.Tr("Nothing"), textX, matY + (matIconMaxH - qtyH) * 0.5f, qtyPx, t.GreyedBright);
            }
            else
            {
                float mx = textX;
                var qtyCol = selected || hov ? t.PaperLight : t.GreyedBright;
                foreach (var mat in previewMember.Materials)
                {
                    string qty = "x" + mat.Required.ToString("0.##", CultureInfo.InvariantCulture);
                    float qw = canvas.Renderer.MeasureText(qty, qtyPx);
                    if (mx + matIconMaxW + 3f * s + qw > textRight + 1f) break;

                    var matIconR = new UiRect(mx, matY, matIconMaxW, matIconMaxH);
                    DrawTinyMaterialIcon(canvas, player, mat.Item, matIconR);
                    mx += matIconMaxW + 3f * s;
                    canvas.Renderer.DrawText(qty, mx, matY + (matIconMaxH - qtyH) * 0.5f, qtyPx, qtyCol);
                    mx += qw + 9f * s;
                }
            }

            if (clicked) player.Build.SelectGroup(i);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(IdGridScroll, r, contentH, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws the dense 5-column scrollable Building/Furniture icon tile grid inside a recessed well.
    /// </summary>
    void DrawBuildingGrid(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        var groups = player.Build.BuildGroups();
        if (groups.Count == 0)
        {
            string empty = player.Build.CurrentCategory() is null ? Loc.Tr("Categories") : Loc.Tr("Nothing");
            canvas.DrawCenteredText(empty, r, 12f * s, t.GreyedBright);
            return;
        }

        int selectedIdx = player.Build.CurrentGroupIndex;
        float pad = 4f * s;
        float gap = 4f * s;
        float scrollReserve = 9f * s;
        float tileW = (r.Width - pad * 2f - scrollReserve - gap * (GridColumns - 1)) / GridColumns;
        float tileH = tileW + 6f * s;

        int rows = (groups.Count + GridColumns - 1) / GridColumns;
        float contentH = pad * 2f + rows * tileH + Math.Max(0, rows - 1) * gap;
        float scroll = canvas.Input.Scroll(IdGridScroll, r, contentH, stepPx: tileH * 0.9f, barPadY: 4f * s, barHitW: 14f * s);

        var clipR = new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
        canvas.Renderer.PushClip(clipR);

        float labelPx = 10f * s;
        float labelH = canvas.Renderer.LineHeight(labelPx);
        float badgePx = 8.5f * s;

        for (int i = 0; i < groups.Count; i++)
        {
            int col = i % GridColumns;
            int row = i / GridColumns;
            float tx = r.X + pad + col * (tileW + gap);
            float ty = r.Y + pad + row * (tileH + gap) - scroll;
            if (ty + tileH < r.Y || ty > r.Y + r.Height) continue;

            var group = groups[i];
            bool selected = i == selectedIdx;
            var tileR = new UiRect(tx, ty, tileW, tileH);
            string shownName = BuildMode.ShownGroup(group);
            var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7300u, i), tileR,
                shownName, focusable: false);

            var bgTop = selected ? t.Brass with { W = 0.36f } : hov ? UiTokens.Rgba(44, 36, 30, 0.92f) : UiTokens.Rgba(26, 21, 18, 0.88f);
            var bgBot = selected ? t.Brass with { W = 0.14f } : UiTokens.Rgba(14, 11, 10, 0.92f);
            var rim = selected ? t.BrassLight : hov ? t.Main with { W = 0.42f } : t.PlateRimSoft;
            canvas.Renderer.GradientRect(tileR, bgTop, bgBot, 4f * s);
            canvas.Renderer.Rect(tileR, Vector4.Zero, 4f * s, rim, (selected ? 1.3f : 0.9f) * s);

            // Building/furniture icon centered in the upper square of the tile.
            float iconSize = MathF.Min(tileW - 10f * s, tileH - labelH - 9f * s);
            var iconR = new UiRect(tx + (tileW - iconSize) * 0.5f, ty + 4f * s, iconSize, iconSize);
            var previewMember = selected && player.Build.CurrentBuilding() is { } cur ? cur : group.Default;
            DrawBuildingIcon(canvas, player, previewMember, iconR, s);

            // Variant count pill in top-right when group has multiple variants.
            if (group.Members.Count > 1)
            {
                string badge = "x" + group.Members.Count.ToString(CultureInfo.InvariantCulture);
                float bw = MathF.Max(17f * s, canvas.Renderer.MeasureText(badge, badgePx) + 6f * s);
                float bh = 13f * s;
                var badgeR = new UiRect(tileR.X + tileR.Width - bw - 2.5f * s, tileR.Y + 2.5f * s, bw, bh);
                canvas.Renderer.Rect(badgeR, UiTokens.Rgba(16, 13, 11, 0.90f), 3f * s, t.BrassLight with { W = 0.45f }, 0.9f * s);
                canvas.DrawCenteredText(badge, badgeR, badgePx, t.BrassLight);
            }

            // Fitted 1-line label along tile bottom.
            string fitted = canvas.Renderer.FitText(shownName, tileW - 6f * s, labelPx);
            var lblR = new UiRect(tx + 3f * s, tileR.Y + tileR.Height - labelH - 3f * s, tileW - 6f * s, labelH);
            canvas.DrawCenteredText(fitted, lblR, labelPx, selected || hov ? t.PaperLight : t.Main);

            if (clicked) player.Build.SelectGroup(i);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(IdGridScroll, r, contentH, insetRight: 3f, padY: 4f);
    }

    #endregion

    #region Building Details Plate (Right of Selector)

    /// <summary>
    /// Draws the compact Building Details plate immediately right of the selector: selected building name, variant stepper, material costs
    /// paired with tiny item icons, estimated build time, and wrapped description.
    /// </summary>
    void DrawDetailsPlate(KitCanvas canvas, PlayerInterface player, BuildingBuildData building, UiRect r, float s, bool interactive)
    {
        var t = canvas.Tokens;
        if (interactive) canvas.Input.RegisterHitArea(r);
        canvas.Plate(r, canvas.Tokens.RadiusCard, tileOffset: new Vector2(-210f, -60f));

        float pad = 9f * s;
        float innerW = r.Width - pad * 2f;
        float y = r.Y + pad;

        // Header: building name + optional variant stepper (< 2 / 3 >).
        var group = player.Build.CurrentGroup();
        bool hasVariants = group is { Members.Count: > 1 };
        float stepperW = hasVariants ? 84f * s : 0f;
        float titlePx = 15f * s;
        float headH = 22f * s;
        string shownName = ShownText.Record(building.Id, building.Name);
        float titleWidth = innerW - stepperW - (hasVariants ? 6f * s : 0f);
        string fittedTitle = canvas.Renderer.FitText(shownName, titleWidth, titlePx);
        var titleRect = new UiRect(r.X + pad, y, titleWidth, headH);
        if (fittedTitle != shownName && canvas.Input.Hovers(titleRect)) canvas.Input.SetTooltip(titleRect, shownName);

        canvas.Renderer.DrawText(fittedTitle, r.X + pad, y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f, titlePx, t.PaperLight);

        if (hasVariants && group is not null)
        {
            int idx = Math.Max(0, group.Members.ToList().IndexOf(building)) + 1;
            DrawVariantStepper(canvas, player, new UiRect(r.X + r.Width - pad - stepperW, y, stepperW, headH), idx, group.Members.Count, s);
        }

        y += headH + 6f * s;
        canvas.Rule(r.X + pad, y, innerW, soft: true);
        y += 6f * s;

        // Recessed Materials & Stats well (with borderless aspect-preserved material item icons).
        float matRowH = 26f * s;
        int matCount = Math.Max(1, building.Materials.Count);
        float timeRowH = 20f * s;
        bool hasStorageRow = building.HasInventory && (building.StorageCapacity > 0 || building.StorageWidth > 0 && building.StorageHeight > 0);
        bool hasDecayRow = Building.SiteExpiry.ShowsBuildWarning(player, building);
        float statsPad = 6f * s;
        float extraRows = 1f + (hasStorageRow ? 1f : 0f) + (hasDecayRow ? 1f : 0f);
        float statsH = statsPad * 2f + matCount * matRowH + timeRowH * extraRows + 4f * s;
        float maxStatsH = (r.Y + r.Height - y - pad) * 0.62f;
        statsH = MathF.Min(statsH, maxStatsH);

        var statsR = new UiRect(r.X + pad, y, innerW, statsH);
        DrawMaterialsAndStats(canvas, player, building, statsR, s);
        y = statsR.Y + statsR.Height + 6f * s;

        // Recessed scrollable Description well.
        float descH = r.Y + r.Height - y - pad;
        if (descH >= 32f * s && player.Build.Services is { } host)
        {
            var descR = new UiRect(r.X + pad, y, innerW, descH);
            DrawDescriptionWell(canvas, host.Description(building.Id), descR, s);
        }
    }

    /// <summary>
    /// Draws the compact <c>&lt; N / M &gt;</c> variant stepper inside the details header.
    /// </summary>
    static void DrawVariantStepper(KitCanvas canvas, PlayerInterface player, UiRect r, int current, int total, float s)
    {
        float btnW = 22f * s;
        var prevR = new UiRect(r.X, r.Y + 1f * s, btnW, r.Height - 2f * s);
        var nextR = new UiRect(r.X + r.Width - btnW, r.Y + 1f * s, btnW, r.Height - 2f * s);
        var midR = new UiRect(prevR.X + prevR.Width + 2f * s, r.Y, r.Width - btnW * 2f - 4f * s, r.Height);

        if (canvas.ForgedButton(IdVariantPrev, prevR, "<", fontSize: 11f)) player.Build.StepVariant(-1);
        canvas.DrawCenteredText($"{current} / {total}", midR, 11.5f * s, canvas.Tokens.BrassLight);
        if (canvas.ForgedButton(IdVariantNext, nextR, ">", fontSize: 11f)) player.Build.StepVariant(1);
    }

    /// <summary>
    /// Draws each material requirement with its borderless aspect-preserved item icon alongside estimated build time.
    /// </summary>
    static void DrawMaterialsAndStats(KitCanvas canvas, PlayerInterface player, BuildingBuildData building, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        float pad = 6f * s;
        float rowH = 26f * s;
        float iconMaxW = 36f * s;
        float iconMaxH = 22f * s;
        float px = 11.5f * s;
        float lh = canvas.Renderer.LineHeight(px);
        float y = r.Y + pad;

        canvas.Renderer.PushClip(new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f));

        if (building.Materials.Count == 0)
        {
            canvas.Renderer.DrawText(Loc.Tr("Materials cost:"), r.X + pad, y + (rowH - lh) * 0.5f, px, t.GreyedBright);
            canvas.DrawRightText(Loc.Tr("Nothing"), new UiRect(r.X + pad, y, r.Width - pad * 2f, rowH), px, t.Main);
            y += rowH;
        }
        else
        {
            var host = player.Build.Services;
            foreach (var mat in building.Materials)
            {
                var iconBox = new UiRect(r.X + pad, y + (rowH - iconMaxH) * 0.5f, iconMaxW, iconMaxH);
                DrawTinyMaterialIcon(canvas, player, mat.Item, iconBox);

                string qty = "x" + mat.Required.ToString("0.##", CultureInfo.InvariantCulture);
                float qtyW = canvas.Renderer.MeasureText(qty, px) + 8f * s;
                string itemName = host is not null ? host.ShownName(mat.Item) : mat.Item;
                float nameMaxW = MathF.Max(20f * s, r.Width - pad * 2f - iconMaxW - 8f * s - qtyW);
                string fittedName = canvas.Renderer.FitText(itemName, nameMaxW, px);

                canvas.Renderer.DrawText(fittedName, iconBox.X + iconBox.Width + 8f * s, y + (rowH - lh) * 0.5f, px, t.Main);
                canvas.DrawRightText(qty, new UiRect(r.X + pad, y, r.Width - pad * 2f, rowH), px, t.PaperLight);
                y += rowH;
            }
        }

        // Subtle divider before estimated build time.
        canvas.Rule(r.X + pad, y + 1f * s, r.Width - pad * 2f, soft: true);
        y += 4f * s;

        int hours = BuildMenu.EstimatedHours(building);
        string hrsText = Loc.Plural("{1,num} hr", "{1,num} hrs", hours, hours);
        float timeH = 20f * s;
        canvas.Renderer.DrawText(Loc.Tr("Estimated build time:"), r.X + pad, y + (timeH - lh) * 0.5f, 11.5f * s, t.GreyedBright);
        canvas.DrawRightText(hrsText, new UiRect(r.X + pad, y, r.Width - pad * 2f, timeH), 11.5f * s, t.PaperLight);

        if (building.HasInventory && (building.StorageCapacity > 0 || building.StorageWidth > 0 && building.StorageHeight > 0))
        {
            y += timeH;
            string label = building.StorageCapacity > 0 ? Loc.Tr("Max capacity:") : Loc.Tr("Storage size:");
            string value = building.StorageCapacity > 0
                ? building.StorageCapacity.ToString(CultureInfo.InvariantCulture)
                : Loc.Tr("{1,num} x {2,num}", building.StorageWidth, building.StorageHeight);
            canvas.Renderer.DrawText(label, r.X + pad, y + (timeH - lh) * 0.5f, 11.5f * s, t.GreyedBright);
            canvas.DrawRightText(value, new UiRect(r.X + pad, y, r.Width - pad * 2f, timeH), 11.5f * s, t.PaperLight);
        }

        if (Building.SiteExpiry.ShowsBuildWarning(player, building))
        {
            y += timeH;
            var decayR = new UiRect(r.X + pad, y, r.Width - pad * 2f, timeH);
            if (canvas.Input.Hovers(decayR)) canvas.Input.SetTooltip(decayR, Building.SiteExpiry.BuildTooltip());

            var amber = UiTokens.Hex(0xe8b04b);
            canvas.Renderer.DrawText(Loc.Tr("Decay:"), decayR.X, decayR.Y + (timeH - lh) * 0.5f, 11.5f * s, amber);
            canvas.DrawRightText(Loc.Tr("{1,num} game hrs", Building.SiteExpiry.DecayHours), decayR, 11.5f * s, amber);
        }

        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Draws the scrollable wrapped description text of the selected building.
    /// </summary>
    static void DrawDescriptionWell(KitCanvas canvas, string description, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        if (string.IsNullOrWhiteSpace(description)) return;

        float pad = 8f * s;
        float px = 11.5f * s;
        float lineH = canvas.Renderer.LineHeight(px) + 1.5f * s;
        var lines = canvas.Renderer.WrapText(description, r.Width - pad * 2f - 8f * s, px);
        float contentH = lines.Count * lineH + pad * 2f;
        float scroll = canvas.Input.Scroll(IdDescScroll, r, contentH, stepPx: lineH * 2f, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f));
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = r.Y + pad + i * lineH - scroll;
            if (ly + lineH < r.Y || ly > r.Y + r.Height) continue;
            canvas.Renderer.DrawText(lines[i], r.X + pad, ly, px, t.Main);
        }
        canvas.Renderer.PopClip();
        canvas.Scrollbar(IdDescScroll, r, contentH, insetRight: 3f, padY: 5f);
    }

    #endregion

    #region Bottom-Right Actions Plate

    /// <summary>
    /// Draws the compact bottom-right Actions plate: Floor stepper, Precision toggle, parchment Confirm button, Undo, Close, and 1-line hint.
    /// </summary>
    void DrawActionsPlate(KitCanvas canvas, PlayerInterface player, UiRect r, float s, bool interactive)
    {
        var t = canvas.Tokens;
        if (interactive) canvas.Input.RegisterHitArea(r);
        canvas.Plate(r, t.RadiusCard, tileOffset: new Vector2(-120f, -220f));

        float pad = 11f * s;
        float innerW = r.Width - pad * 2f;
        float x = r.X + pad;
        float y = r.Y + pad;

        // Row 1: Floor stepper (left) + Gizmo toggle (right; in Level Editor Buildings mode, split into Move and Rotate mode buttons).
        float rowH = 29f * s;
        var gizmo = player.Build.Gizmo;
        var row = new UiRect(x, y, innerW, rowH);
        if (player.LevelEditorPanel.LevelBuild) DrawLevelGizmoRow(canvas, player, row, s);
        else DrawGizmoRow(canvas, player, row, s);

        y += rowH + 6f * s;

        // Row 2: Global / Local gizmo axis selector.
        float optGap = 6f * s;
        float halfW = (innerW - optGap) * 0.5f;
        if (DrawAxisToggle(canvas, IdAxisGlobal, new UiRect(x, y, halfW, rowH), local: false, selected: !gizmo.LocalAxis, s))
            gizmo.LocalAxis = false;
        if (DrawAxisToggle(canvas, IdAxisLocal, new UiRect(x + halfW + optGap, y, halfW, rowH), local: true, selected: gizmo.LocalAxis, s))
            gizmo.LocalAxis = true;

        y += rowH + 6f * s;

        // Row 3: Precision and Grid Snap toggles.
        bool precOn = gizmo.IsPrecision(player.SlowModifier);
        if (DrawPrecisionToggle(canvas, new UiRect(x, y, halfW, rowH), precOn, s))
            gizmo.PrecisionToggled = !gizmo.PrecisionToggled;

        if (DrawGridToggle(canvas, new UiRect(x + halfW + optGap, y, halfW, rowH), gizmo.Grid, s))
        {
            gizmo.Grid = gizmo.Grid switch
            {
                GridMode.Off => GridMode.Global,
                GridMode.Global => GridMode.Local,
                _ => GridMode.Off,
            };
        }

        y += rowH + 6f * s;

        // Row 4: World Roads and Town Limits overlay toggles.
        bool roadsOn = player.ShowWorldRoads || player.Build.ShowRoads;
        if (DrawRoadsToggle(canvas, new UiRect(x, y, halfW, rowH), roadsOn, s))
            ToggleBuildRoads(player, roadsOn);

        bool limitsOn = player.ShowTownLimits;
        if (DrawLimitsToggle(canvas, new UiRect(x + halfW + optGap, y, halfW, rowH), limitsOn, s))
            ToggleTownLimits(player, limitsOn);

        y += rowH + 7f * s;

        // Row 5: Single worn-parchment primary CONFIRM button with queued count badge.
        float cfmH = 38f * s;
        var cfmR = new UiRect(x, y, innerW, cfmH);
        int queueCount = interactive ? player.Build.BuildQueue.Count : _lastQueueCount;
        bool canConfirm = queueCount > 0 || player.LevelEditorPanel.LevelBuild;
        string confirmLabel = queueCount > 0
            ? $"{Loc.Tr("Confirm")}  ({queueCount.ToString(CultureInfo.InvariantCulture)})"
            : Loc.Tr("Confirm");
        if (canvas.PaperButton(IdConfirm, cfmR, confirmLabel, disabled: !canConfirm, fontSize: 14.5f, uppercase: true))
            player.Build.BuildConfirm();

        y += cfmH + 7f * s;

        // Row 6: Forged UNDO (Ctrl+Z), REDO (Ctrl+Y), and CLOSE buttons.
        float secH = 30f * s;
        float secGap = 6f * s;
        float closeW = 78f * s;
        float histW = (innerW - closeW - secGap * 2f) * 0.5f;
        bool canUndo = player.Build.CanUndo;
        bool canRedo = player.Build.CanRedo;
        if (DrawShortcutButton(canvas, IdUndo, new UiRect(x, y, histW, secH), Loc.Tr("Undo"), Binding.EditChord("Z"), !canUndo,
            Loc.Tr("Undo (Ctrl+Z)"), s))
        {
            player.Build.BuildUndo();
        }
        if (DrawShortcutButton(canvas, IdRedo, new UiRect(x + histW + secGap, y, histW, secH), Loc.Tr("Redo"), Binding.EditChord("Y"),
            !canRedo, Loc.Tr("Redo (Ctrl+Y)"), s))
        {
            player.Build.BuildRedo();
        }

        if (canvas.ForgedButton(IdClose, new UiRect(x + (histW + secGap) * 2f, y, closeW, secH), Loc.Tr("Close"), fontSize: 11.5f, uppercase: true))
            player.Build.SetBuildMode(false);

        y += secH + 8f * s;
        canvas.Rule(x, y, innerW, soft: true);

        // Row 5: Compact 2-line controls & shortcuts hint (click-drag rotation, keyboard nudges, and Ctrl+Z / Ctrl+Y).
        float hintTop = y + 4f * s;
        float hintLineH = MathF.Max(14f * s, (r.Y + r.Height - hintTop - 5f * s) * 0.5f);
        float hintPx = 10f * s;
        bool gizmoPrompt = gizmo.GizmoMode && !gizmo.HasSelection;
        string rawLine1 = !gizmoPrompt ? Loc.Tr("Drag to rotate  |  < > Rotate  |  RMB Clear")
            : player.LevelEditorPanel.LevelBuild ? Loc.Tr("Click a placed building to move or rotate")
            : Loc.Tr("Click a placed item to move");
        string rawLine2 = Loc.Tr("+ - Height  |  [ ] Slope  |  Ctrl+Z / Ctrl+Y");
        canvas.DrawCenteredText(canvas.Renderer.FitText(rawLine1, innerW, hintPx), new UiRect(x, hintTop, innerW, hintLineH), hintPx,
            gizmoPrompt ? t.BrassLight : t.GreyedBright);
        canvas.DrawCenteredText(canvas.Renderer.FitText(rawLine2, innerW, hintPx), new UiRect(x, hintTop + hintLineH, innerW, hintLineH),
            hintPx, t.GreyedBright);
    }

    /// <summary>
    /// Draws a forged action button paired with an inline keyboard shortcut key chip (such as <c>Ctrl+Z</c> or <c>Ctrl+Y</c>).
    /// </summary>
    static bool DrawShortcutButton(KitCanvas canvas, ulong id, UiRect r, string label, string keyChip, bool disabled, string tooltip, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(id, r, selected: false, danger: false, disabled: disabled,
            tooltip: tooltip);

        float chipPx = 8f * s;
        float chipW = MathF.Max(34f * s, canvas.Renderer.MeasureText(keyChip, chipPx) + 8f * s);
        float chipH = 15f * s;
        var chipR = new UiRect(drawR.X + drawR.Width - chipW - 5f * s, drawR.Y + (drawR.Height - chipH) * 0.5f, chipW, chipH);
        var chipRim = disabled ? t.PlateRimSoft : hovered ? t.BrassLight with { W = 0.55f } : t.PlateRimSoft;
        var chipInk = disabled ? t.GreyedBright with { W = 0.50f } : hovered ? t.BrassLight : t.GreyedBright;
        canvas.Renderer.Rect(chipR, t.WellFill, 3f * s, chipRim, 0.9f * s);
        canvas.DrawCenteredText(keyChip, chipR, chipPx, chipInk);

        float lblX = drawR.X + 7f * s;
        float lblW = MathF.Max(10f, chipR.X - lblX - 4f * s);
        float px = 11f * s;
        string fitted = canvas.Renderer.FitText(label, lblW, px, uppercase: true);
        canvas.Renderer.DrawText(fitted, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            disabled ? textCol : hovered ? t.PaperLight : textCol, letterSpacing: 0.4f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws the Floor stepper matching <see cref="CommandDock"/> (arrows plus left/right click on the readout).
    /// </summary>
    static void DrawFloorStepper(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        int floor = player.Floor?.Get() ?? 0;
        var (minFloor, maxFloor) = player.Floor?.Bounds() ?? (0, 0);
        bool atMin = floor <= minFloor;
        bool atMax = floor >= maxFloor;

        float btnW = 24f * s;
        var dnR = new UiRect(r.X + 3f * s, r.Y + 3f * s, btnW, r.Height - 6f * s);
        var upR = new UiRect(r.X + r.Width - btnW - 3f * s, r.Y + 3f * s, btnW, r.Height - 6f * s);
        var midR = new UiRect(dnR.X + dnR.Width + 2f * s, r.Y, upR.X - (dnR.X + dnR.Width) - 4f * s, r.Height);

        if (canvas.ForgedButton(IdFloorDown, dnR, "-", disabled: atMin, fontSize: 12f, silent: true))
            CommandDock.StepFloor(player, floor, minFloor, maxFloor, -1);
        if (canvas.ForgedButton(IdFloorUp, upR, "+", disabled: atMax, fontSize: 12f, silent: true))
            CommandDock.StepFloor(player, floor, minFloor, maxFloor, 1);

        var (hov, _, clicked, _, rClicked) = canvas.Input.Interact(IdFloorLabel, midR, null, focusable: false, silent: true);
        CommandDock.DrawFloorLabel(canvas, midR, floor, 12f * s, 4f * s, s, hov ? t.PaperLight : t.Main);
        if (clicked) CommandDock.StepFloor(player, floor, minFloor, maxFloor, 1);
        else if (rClicked) CommandDock.StepFloor(player, floor, minFloor, maxFloor, -1);
    }

    /// <summary>
    /// The actions plate's first row in build mode: the floor stepper and the Gizmo toggle.
    /// </summary>
    static void DrawGizmoRow(KitCanvas canvas, PlayerInterface player, UiRect row, float s)
    {
        var gizmo = player.Build.Gizmo;
        bool gizmoOn = gizmo.GizmoMode || gizmo.HasSelection;
        float floorW = 132f * s;
        DrawFloorStepper(canvas, player, new UiRect(row.X, row.Y, floorW, row.Height), s);

        var gizmoBtnR = new UiRect(row.X + floorW + 8f * s, row.Y, row.Width - floorW - 8f * s, row.Height);
        if (DrawGizmoToggle(canvas, gizmoBtnR, gizmoOn, s)) gizmo.SetGizmoMode(player.Build, !gizmoOn);
    }

    /// <summary>
    /// The actions plate's first row in the level editor's BUILDINGS tool: the floor stepper and the gizmo toggle split into Move and Rotate.
    /// </summary>
    static void DrawLevelGizmoRow(KitCanvas canvas, PlayerInterface player, UiRect row, float s)
    {
        var gizmo = player.Build.Gizmo;
        bool gizmoOn = gizmo.GizmoMode || gizmo.HasSelection;
        float floorW = 110f * s;
        float gap = 6f * s;
        DrawFloorStepper(canvas, player, new UiRect(row.X, row.Y, floorW, row.Height), s);

        float modeW = (row.Width - floorW - gap * 2f) * 0.5f;
        bool moveOn = gizmoOn && !gizmo.RotateMode;
        bool rotOn = gizmoOn && gizmo.RotateMode;
        var moveR = new UiRect(row.X + floorW + gap, row.Y, modeW, row.Height);
        if (DrawGizmoToggle(canvas, moveR, moveOn, s, Loc.Tr("Move"), Loc.Tr("Click a placed building to move or rotate")))
            gizmo.SetGizmoMode(player.Build, !moveOn, rotate: false);

        var rotateR = new UiRect(row.X + floorW + gap * 2f + modeW, row.Y, modeW, row.Height);
        if (DrawRotateToggle(canvas, rotateR, rotOn, s)) gizmo.SetGizmoMode(player.Build, !rotOn, rotate: true);
    }

    /// <summary>
    /// Draws the Gizmo mode indicator &amp; toggle button with a miniature 3-axis RGB gizmo icon.
    /// </summary>
    static bool DrawGizmoToggle(KitCanvas canvas, UiRect r, bool active, float s, string? label = null, string? tooltip = null)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdGizmoToggle, r, selected: active, danger: false, disabled: false,
            tooltip: tooltip ?? Loc.Tr("Click a placed item to move"));

        // Miniature 3-axis RGB gizmo glyph on the left.
        var o = new Vector2(drawR.X + 15f * s, drawR.Y + drawR.Height * 0.56f);
        float arm = 6.5f * s;
        canvas.Renderer.Line(o, new Vector2(o.X, o.Y - arm), 1.8f * s, active ? AxisYHot : AxisYCol);
        canvas.Renderer.Line(o, new Vector2(o.X + arm * 0.9f, o.Y + arm * 0.45f), 1.8f * s, active ? AxisXHot : AxisXCol);
        canvas.Renderer.Line(o, new Vector2(o.X - arm * 0.9f, o.Y + arm * 0.45f), 1.8f * s, active ? AxisZHot : AxisZCol);
        canvas.Renderer.Rect(new UiRect(o.X - 1.8f * s, o.Y - 1.8f * s, 3.6f * s, 3.6f * s), t.PaperLight, 1.8f * s);

        // Status indicator dot on the right.
        float dotR = 3.2f * s;
        float dotX = drawR.X + drawR.Width - 11f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? t.BrassLight : t.GreyedBright with { W = 0.35f }, dotR);

        float lblX = drawR.X + 28f * s;
        float px = 11f * s;
        string lbl = canvas.Renderer.FitText(label ?? Loc.Tr("Gizmo"), dotX - dotR - lblX - 4f * s, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.5f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws the Level Editor's 3-axis Rotate gizmo toggle button with a miniature ring glyph.
    /// </summary>
    static bool DrawRotateToggle(KitCanvas canvas, UiRect r, bool active, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdGizmoRotate, r, selected: active, danger: false, disabled: false,
            tooltip: Loc.Tr("Click a placed building to move or rotate"));

        float ringR = 5.5f * s;
        var c = new Vector2(drawR.X + 15f * s, drawR.Y + drawR.Height * 0.5f);
        canvas.Renderer.Rect(new UiRect(c.X - ringR, c.Y - ringR, ringR * 2f, ringR * 2f), Vector4.Zero, ringR,
            active ? t.BrassLight : AxisYCol, 1.6f * s);
        canvas.Renderer.Rect(new UiRect(c.X - ringR * 0.55f, c.Y - ringR, ringR * 1.1f, ringR * 2f), Vector4.Zero, ringR,
            active ? AxisXHot : AxisXCol with { W = 0.85f }, 1.1f * s);

        float dotR = 3.2f * s;
        float dotX = drawR.X + drawR.Width - 11f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? t.BrassLight : t.GreyedBright with { W = 0.35f }, dotR);

        float lblX = drawR.X + 27f * s;
        float px = 10.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr("Rotate"), dotX - dotR - lblX - 4f * s, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.4f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws one half of the Global / Local gizmo axis selector with a miniature upright (Global) or tilted (Local) 3-axis RGB triad.
    /// </summary>
    static bool DrawAxisToggle(KitCanvas canvas, ulong id, UiRect r, bool local, bool selected, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(id, r, selected: selected, danger: false, disabled: false,
            tooltip: Loc.Tr("Gizmo axis"));

        var o = new Vector2(drawR.X + 14f * s, drawR.Y + drawR.Height * 0.56f);
        float arm = 6.2f * s;
        Vector2 ux = local ? new(0.68f, 0.72f) : new(0.90f, 0.45f);
        Vector2 uy = local ? new(0.42f, -0.90f) : new(0f, -1f);
        Vector2 uz = local ? new(-0.96f, 0.24f) : new(-0.90f, 0.45f);
        canvas.Renderer.Line(o, o + uy * arm, 1.7f * s, selected ? AxisYHot : AxisYCol);
        canvas.Renderer.Line(o, o + ux * arm, 1.7f * s, selected ? AxisXHot : AxisXCol);
        canvas.Renderer.Line(o, o + uz * arm, 1.7f * s, selected ? AxisZHot : AxisZCol);
        canvas.Renderer.Rect(new UiRect(o.X - 1.6f * s, o.Y - 1.6f * s, 3.2f * s, 3.2f * s), t.PaperLight, 1.6f * s);

        float dotR = 2.8f * s;
        float dotX = drawR.X + drawR.Width - 10f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            selected ? t.BrassLight : t.GreyedBright with { W = 0.35f }, dotR);

        float lblX = drawR.X + 26f * s;
        float lblW = MathF.Max(10f, dotX - dotR - lblX - 4f * s);
        float px = 10.5f * s;
        string lbl = canvas.Renderer.FitText(local ? Loc.Tr("Local") : Loc.Tr("Global"), lblW, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            selected || hovered ? t.PaperLight : textCol, letterSpacing: 0.4f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws the Precision mode toggle button (slows movement smoothly without snapping; also active while Shift is held).
    /// </summary>
    static bool DrawPrecisionToggle(KitCanvas canvas, UiRect r, bool active, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdPrecision, r, selected: active, danger: false, disabled: false,
            tooltip: null);

        float dotR = 2.8f * s;
        float dotX = drawR.X + 9f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? t.BrassLight : t.GreyedBright with { W = 0.40f }, dotR);

        // SHIFT key chip on right.
        float chipW = 32f * s, chipH = 15f * s;
        var chipR = new UiRect(drawR.X + drawR.Width - chipW - 5f * s, drawR.Y + (drawR.Height - chipH) * 0.5f, chipW, chipH);
        canvas.Renderer.Rect(chipR, t.WellFill, 3f * s, active ? t.BrassLight with { W = 0.45f } : t.PlateRimSoft, 0.9f * s);
        canvas.DrawCenteredText("SHIFT", chipR, 8f * s, active ? t.BrassLight : t.GreyedBright);

        float lblX = dotX + dotR + 5f * s;
        float lblW = MathF.Max(10f, chipR.X - lblX - 4f * s);
        float px = 10.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr("Precision"), lblW, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.3f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws the Grid Snap toggle button (snaps placement, drag-rotation, and gizmo movement directly onto the visible world grid overlay).
    /// </summary>
    static bool DrawGridToggle(KitCanvas canvas, UiRect r, GridMode mode, float s)
    {
        bool active = mode != GridMode.Off;
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdGridToggle, r, selected: active, danger: false, disabled: false,
            tooltip: Loc.Tr("Grid Snap"));

        // Tiny 2x2 grid glyph on the left.
        float gx = drawR.X + 8f * s;
        float gy = drawR.Y + (drawR.Height - 11f * s) * 0.5f;
        float gs = 11f * s;
        var gCol = active ? t.Good : t.GreyedBright;
        canvas.Renderer.Rect(new UiRect(gx, gy, gs, gs), Vector4.Zero, 1.5f * s, gCol, 1.1f * s);
        canvas.Renderer.Line(new Vector2(gx + gs * 0.5f, gy + 1f), new Vector2(gx + gs * 0.5f, gy + gs - 1f), 1f * s, gCol);
        canvas.Renderer.Line(new Vector2(gx + 1f, gy + gs * 0.5f), new Vector2(gx + gs - 1f, gy + gs * 0.5f), 1f * s, gCol);

        float dotR = 2.8f * s;
        float dotX = drawR.X + drawR.Width - 10f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? t.Good : t.GreyedBright with { W = 0.40f }, dotR);

        float lblX = gx + gs + 6f * s;
        float lblW = MathF.Max(10f, dotX - dotR - lblX - 4f * s);
        float px = 10.5f * s;
        string label = mode switch
        {
            GridMode.Global => Loc.Tr("Global"),
            GridMode.Local => Loc.Tr("Local"),
            _ => Loc.Tr("Off"),
        };
        string lbl = canvas.Renderer.FitText(label, lblW, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.3f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Toggles the build mode Roads button: turning on enables <see cref="BuildMode.ShowRoads"/> only while in build mode; turning off clears both
    /// it and <see cref="PlayerInterface.ShowWorldRoads"/> if set.
    /// </summary>
    static void ToggleBuildRoads(PlayerInterface player, bool roadsOn)
    {
        if (!roadsOn)
        {
            player.Build.ShowRoads = true;
            return;
        }

        player.Build.ShowRoads = false;
        if (!player.ShowWorldRoads) return;

        player.ShowWorldRoads = false;
        if (player.HudComposer?.Config is { } cfg)
        {
            cfg.ShowWorldRoads = false;
            cfg.Save();
        }
    }

    /// <summary>
    /// Draws the build mode Roads overlay toggle button.
    /// </summary>
    static bool DrawRoadsToggle(KitCanvas canvas, UiRect r, bool active, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdRoadsToggle, r, selected: active, danger: false, disabled: false,
            tooltip: Loc.Tr("Show world roads"));

        // Tiny perspective road glyph on the left.
        float gx = drawR.X + 7f * s;
        float gy = drawR.Y + (drawR.Height - 11f * s) * 0.5f;
        float gs = 11f * s;
        var rCol = active ? WorldMap.RoadColour : t.GreyedBright;
        canvas.Renderer.Line(new Vector2(gx + 3f * s, gy), new Vector2(gx, gy + gs), 1.2f * s, rCol);
        canvas.Renderer.Line(new Vector2(gx + gs - 3f * s, gy), new Vector2(gx + gs, gy + gs), 1.2f * s, rCol);
        canvas.Renderer.Line(new Vector2(gx + gs * 0.5f, gy + 1.5f * s), new Vector2(gx + gs * 0.5f, gy + 4.5f * s), 1f * s, rCol);
        canvas.Renderer.Line(new Vector2(gx + gs * 0.5f, gy + 7f * s), new Vector2(gx + gs * 0.5f, gy + 10f * s), 1f * s, rCol);

        float dotR = 2.8f * s;
        float dotX = drawR.X + drawR.Width - 9f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? WorldMap.RoadColour : t.GreyedBright with { W = 0.40f }, dotR);

        float lblX = gx + gs + 5f * s;
        float lblW = MathF.Max(10f, dotX - dotR - lblX - 4f * s);
        float px = 10.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr("Roads"), lblW, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.3f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Toggles <see cref="PlayerInterface.ShowTownLimits"/> and persists the change to <see cref="UserConfig.ShowTownLimits"/>.
    /// </summary>
    static void ToggleTownLimits(PlayerInterface player, bool limitsOn)
    {
        bool next = !limitsOn;
        player.ShowTownLimits = next;
        if (player.HudComposer?.Config is { } cfg)
        {
            cfg.ShowTownLimits = next;
            cfg.Save();
        }
    }

    /// <summary>
    /// Draws the build mode Town limits overlay toggle button.
    /// </summary>
    static bool DrawLimitsToggle(KitCanvas canvas, UiRect r, bool active, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdLimitsToggle, r, selected: active, danger: false, disabled: false,
            tooltip: Loc.Tr("Show town limits"));

        // Small white ring glyph matching the ground circle overlay.
        float gx = drawR.X + 7f * s;
        float gs = 11f * s;
        float gy = drawR.Y + (drawR.Height - gs) * 0.5f;
        var ringCol = active ? Vector4.One : t.GreyedBright;
        canvas.Renderer.Rect(new UiRect(gx, gy, gs, gs), new Vector4(0f, 0f, 0f, 0f), gs * 0.5f, ringCol, 1.3f * s);

        float dotR = 2.8f * s;
        float dotX = drawR.X + drawR.Width - 9f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? Vector4.One : t.GreyedBright with { W = 0.40f }, dotR);

        float lblX = gx + gs + 5f * s;
        float lblW = MathF.Max(10f, dotX - dotR - lblX - 4f * s);
        float px = 10.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr("Limits"), lblW, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.3f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws a compact crimson-accented placement failure banner floating right above the actions plate.
    /// </summary>
    static void DrawErrorBanner(KitCanvas canvas, string message, UiRect actionsR, float s)
    {
        var t = canvas.Tokens;
        float px = 12f * s;
        float h = 28f * s;
        var r = new UiRect(actionsR.X, actionsR.Y - h - 8f * s, actionsR.Width, h);
        canvas.Plate(r, 6f, dropShadow: true);
        canvas.Renderer.Rect(r, t.BadBright with { W = 0.14f }, 6f * s, t.BadBright with { W = 0.72f }, 1.2f * s);
        string fitted = canvas.Renderer.FitText(message, r.Width - 16f * s, px);
        canvas.DrawCenteredText(fitted, r, px, UiTokens.Hex(0xf2907e));
    }

    /// <summary>
    /// Draws a compact amber decay warning banner floating right above the actions plate when placing standalone furniture or camp items.
    /// </summary>
    static void DrawWarningBanner(KitCanvas canvas, string message, UiRect actionsR, float s)
    {
        float px = 11.5f * s;
        float h = 28f * s;
        var r = new UiRect(actionsR.X, actionsR.Y - h - 8f * s, actionsR.Width, h);
        var amber = UiTokens.Hex(0xe8b04b);
        canvas.Plate(r, 6f, dropShadow: true);
        canvas.Renderer.Rect(r, amber with { W = 0.14f }, 6f * s, amber with { W = 0.72f }, 1.2f * s);
        string fitted = canvas.Renderer.FitText(message, r.Width - 16f * s, px);
        if (fitted != message && canvas.Input.Hovers(r)) canvas.Input.SetTooltip(r, message);

        canvas.DrawCenteredText(fitted, r, px, UiTokens.Hex(0xf5cf7d));
    }

    #endregion

    #region World Gizmo, Grid Overlay & Floating Delete X

    /// <summary>
    /// Shared projection inputs for the selected item's grid and handles.
    /// </summary>
    readonly record struct GizmoTarget(Vector3 Position, Quaternion Rotation, Vector3 BoundsSize, BuildGrid Grid);

    /// <summary>
    /// Resolve the supporting building once per draw.
    /// </summary>
    static GizmoTarget? SelectedTarget(BuildMode build)
    {
        if (build.Gizmo.TargetInfo(build) is not { } info) return null;

        var grid = build.Gizmo.TargetGrid(build, info.Parent, info.Position, info.Floor);
        return new GizmoTarget(info.Position, info.Rotation, info.BoundsSize, grid);
    }

    /// <summary>
    /// Draws a world-space snap grid overlay around the active cursor ghost or selected gizmo target whenever Grid Snap is enabled, matching the
    /// exact cell step (<see cref="BuildGizmo.GridStepFor"/>) used by placement and gizmo snapping.
    /// </summary>
    static void DrawWorldGridOverlay(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s, GizmoTarget? selected)
    {
        var build = player.Build;
        BuildGrid grid;
        float fineStep;
        Vector3 anchor;
        Vector3 bounds;
        if (selected is { } target)
        {
            anchor = target.Position;
            bounds = target.BoundsSize;
            grid = target.Grid;
            fineStep = build.Gizmo.GridStepFor(anchor, build.Gizmo.IsPrecision(player.SlowModifier));
        }
        else if (build.Ghost is { } ghost)
        {
            anchor = ghost.Position;
            grid = build.Gizmo.GridFor(ghost.On);
            fineStep = build.GhostGridStep;
            if (fineStep <= 0f) return;
            bounds = build.BoundsSizeOf(ghost.Building);
        }
        else
        {
            return;
        }

        if (player.Project(anchor) is not { } anchor2) return;
        if (anchor2.X < -200f || anchor2.X > viewportW + 200f || anchor2.Y < -200f || anchor2.Y > viewportH + 200f) return;

        float majorStep = fineStep >= 4.5f ? fineStep * 5f : fineStep * 10f;

        float extent = Math.Clamp(MathF.Max(bounds.X, bounds.Z) * 1.15f, fineStep * 8f, fineStep * 16f);
        int halfCells = Math.Clamp((int)MathF.Ceiling(extent / fineStep), 6, 16);
        float radius = halfCells * fineStep;

        var local = grid.Coordinates(anchor);
        float baseX = BuildGrid.SnapAxis(local.X, fineStep);
        float baseZ = BuildGrid.SnapAxis(local.Z, fineStep);
        float y = anchor.Y + 0.04f;

        var t = canvas.Tokens;
        for (int i = -halfCells; i <= halfCells; i++)
        {
            float offset = i * fineStep;
            float radial = 1f - MathF.Abs(offset) / (radius + fineStep);
            float alphaScale = Math.Clamp(radial * 1.25f, 0.08f, 1f);
            float gx = baseX + offset;
            float gz = baseZ + offset;

            bool majorX = MathF.Abs(BuildGrid.SnapAxis(gx, majorStep) - gx) < fineStep * 0.1f;
            bool majorZ = MathF.Abs(BuildGrid.SnapAxis(gz, majorStep) - gz) < fineStep * 0.1f;

            // Line parallel to Z at X = gx.
            DrawProjectedGridLine(canvas, player,
                grid.Point(gx, y, baseZ - radius), grid.Point(gx, y, baseZ + radius),
                (majorX ? 1.5f : 1.0f) * s,
                (majorX ? t.BrassLight : t.Main) with { W = (majorX ? 0.42f : 0.18f) * alphaScale });

            // Line parallel to X at Z = gz.
            DrawProjectedGridLine(canvas, player,
                grid.Point(baseX - radius, y, gz), grid.Point(baseX + radius, y, gz),
                (majorZ ? 1.5f : 1.0f) * s,
                (majorZ ? t.BrassLight : t.Main) with { W = (majorZ ? 0.42f : 0.18f) * alphaScale });
        }

        // Highlighted snapped crosshair through the active anchor point.
        float cross = MathF.Min(radius, fineStep * 3f);
        DrawProjectedGridLine(canvas, player, grid.Point(local.X - cross, y, local.Z), grid.Point(local.X + cross, y, local.Z),
            2.0f * s, t.Good with { W = 0.78f });
        DrawProjectedGridLine(canvas, player, grid.Point(local.X, y, local.Z - cross), grid.Point(local.X, y, local.Z + cross),
            2.0f * s, t.Good with { W = 0.78f });

        // Compact floating grid-scale readout showing the exact active snap increment.
        string scaleTag = BuildGizmo.FormatGridStep(fineStep);
        string label = $"{Loc.Tr("Grid Snap")}  |  {scaleTag}";
        float px = 10f * s;
        float pw = canvas.Renderer.MeasureText(label, px) + 16f * s;
        float ph = 20f * s;
        if (player.Project(grid.Point(baseX + radius * 0.8f, y, baseZ + radius * 0.8f)) is { } corner2)
        {
            var tagR = new UiRect(Math.Clamp(corner2.X, 12f, viewportW - pw - 12f),
                Math.Clamp(corner2.Y, 12f, viewportH - ph - 12f), pw, ph);
            canvas.Plate(tagR, 4f, dropShadow: false);
            canvas.Renderer.Rect(tagR, Vector4.Zero, 4f * s, t.Good with { W = 0.55f }, 1f * s);
            canvas.DrawCenteredText(label, tagR, px, t.Good);
        }
    }

    /// <summary>
    /// Projects and draws one world-space grid line segment.
    /// </summary>
    static void DrawProjectedGridLine(KitCanvas canvas, PlayerInterface player, Vector3 a3, Vector3 b3, float thickness, Vector4 colour)
    {
        if (player.Project(a3) is not { } a2 || player.Project(b3) is not { } b2) return;
        canvas.Renderer.Line(a2, b2, thickness, colour);
    }

    /// <summary>
    /// Draws floating delete X buttons next to every queued ghost and next to the selected/hovered already-placed player furniture piece.
    /// </summary>
    void DrawWorldFloatingDeletes(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s, bool pointerOverPlates)
    {
        var build = player.Build;
        var gizmo = build.Gizmo;
        gizmo.HoverDeleteRect = null;
        if (gizmo.Dragging) return;

        var camRight = CameraRight(player);
        float btnH = 22f * s;
        string removeLabel = Loc.Tr("Remove");
        string removeTip = Loc.Tr("Remove queued building");
        string deleteLabel = Loc.Tr("Delete");
        string deleteTip = player.LevelEditorPanel.LevelBuild ? Loc.Tr("Delete placed building") : Loc.Tr("Delete placed furniture");

        // Queued ghosts: each gets its own floating X button so any individual ghost can be removed directly.
        for (int i = 0; i < build.BuildQueue.Count; i++)
        {
            var q = build.BuildQueue[i];
            var anchor = gizmo.DeleteAnchor(q.Position, build.BoundsSizeOf(q.Building), camRight);
            if (DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x7400u, i), anchor, btnH, removeLabel, removeTip,
                viewportW, viewportH, s, pointerOverPlates, selected: i == gizmo.SelectedQueuedIndex, out _))
            {
                gizmo.DeleteQueued(build, i);
                return;
            }
        }

        // Selected already-placed player building or furniture piece gets a floating X button.
        if (gizmo.SelectedSiteId is { } selId && gizmo.FindSite(selId) is { } selSite && build.DataOf(selSite.Record) is { } selData)
        {
            var anchor = gizmo.DeleteAnchor(selSite.Position, build.BoundsSizeOf(selData), camRight);
            if (DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x74F0u), anchor, btnH, deleteLabel, deleteTip,
                viewportW, viewportH, s, pointerOverPlates, selected: true, out _))
            {
                gizmo.DeleteFurniture(build, selId);
                return;
            }
        }
        else if (gizmo.SelectedLevelKey is { } selKey && gizmo.FindLevelPlacement(selKey) is { } selLevel
            && build.DataOf(selLevel.BuildingId) is { } selLevelData)
        {
            var anchor = gizmo.DeleteAnchor(gizmo.WorldPositionOf(selLevel), build.BoundsSizeOf(selLevelData), camRight);
            if (DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x74F0u), anchor, btnH, deleteLabel, deleteTip,
                viewportW, viewportH, s, pointerOverPlates, selected: true, out _))
            {
                gizmo.DeleteLevelBuilding(selKey);
                return;
            }
        }

        // Hovered movable building or furniture piece also shows a floating X button for quick deletion.
        if (gizmo.HoveredSiteId is { } hovId && hovId != gizmo.SelectedSiteId
            && gizmo.FindSite(hovId) is { } hovSite && build.DataOf(hovSite.Record) is { } hovData)
        {
            var anchor = gizmo.DeleteAnchor(hovSite.Position, build.BoundsSizeOf(hovData), camRight);
            bool clicked = DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x74F1u), anchor, btnH, deleteLabel, deleteTip,
                viewportW, viewportH, s, pointerOverPlates, selected: false, out var deleteRect);
            if (!pointerOverPlates) gizmo.HoverDeleteRect = deleteRect;
            if (clicked) gizmo.DeleteFurniture(build, hovId);
        }
        else if (gizmo.HoveredLevelKey is { } hovKey && hovKey != gizmo.SelectedLevelKey
            && gizmo.FindLevelPlacement(hovKey) is { } hovLevel && build.DataOf(hovLevel.BuildingId) is { } hovLevelData)
        {
            var anchor = gizmo.DeleteAnchor(gizmo.WorldPositionOf(hovLevel), build.BoundsSizeOf(hovLevelData), camRight);
            bool clicked = DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x74F1u), anchor, btnH, deleteLabel, deleteTip,
                viewportW, viewportH, s, pointerOverPlates, selected: false, out var deleteRect);
            if (!pointerOverPlates) gizmo.HoverDeleteRect = deleteRect;
            if (clicked) gizmo.DeleteLevelBuilding(hovKey);
        }
    }

    /// <summary>
    /// Projects one world anchor to screen space and draws an interactive floating X pill with action text and tooltip, the
    /// <paramref name="selected"/> target's kept beside the gizmo's move handles (<see cref="ClearOfMoveHandles"/>); returns true on click.
    /// </summary>
    bool DrawDeleteButtonAt(KitCanvas canvas, PlayerInterface player, ulong id, Vector3 worldAnchor, float height,
        string label, string tooltip, float viewportW, float viewportH, float s, bool pointerOverPlates, bool selected,
        out UiRect? drawnRect)
    {
        drawnRect = null;
        if (player.Project(worldAnchor) is not { } screen) return false;

        float px = 10.5f * s;
        float textW = canvas.Renderer.MeasureText(label, px);
        float iconBox = height;
        float width = iconBox + textW + 9f * s;
        if (screen.X < -width || screen.X > viewportW + width || screen.Y < -height || screen.Y > viewportH + height) return false;

        var rect = new UiRect(screen.X - width * 0.5f, screen.Y - height * 0.5f, width, height);
        if (selected) rect = ClearOfMoveHandles(rect, 3f * s);
        drawnRect = rect;
        canvas.Input.RegisterHitArea(rect);

        var t = canvas.Tokens;
        var (hov, _, clicked, _, _) = pointerOverPlates
            ? (false, false, false, false, false)
            : canvas.Input.Interact(id, rect, tooltip, focusable: false);

        var fill = hov ? UiTokens.Hex(0x361814, 0.96f) : t.Plate with { W = 0.92f };
        var border = hov ? t.BadBright : t.PlateRim with { W = 0.48f };
        var cross = hov ? UiTokens.Hex(0xf2907e) : t.BadBright with { W = 0.92f };
        var textCol = hov ? UiTokens.Hex(0xffc9bf) : t.PaperLight;

        canvas.Renderer.Shadow(rect, 5f * s, 4f * s, 2f * s, t.Shadow with { W = 0.42f });
        canvas.Renderer.Rect(rect, fill, 5f * s, border, 1.2f * s);
        DrawCrossGlyph(canvas.Renderer, new UiRect(rect.X + 2f * s, rect.Y, iconBox - 2f * s, height), 4f * s, 1.7f * s, cross);
        canvas.DrawCenteredText(label, new UiRect(rect.X + iconBox - 2f * s, rect.Y, textW + 8f * s, height), px, textCol);
        return clicked;
    }

    /// <summary>
    /// <paramref name="rect"/> moved right until it is <paramref name="gap"/> pixels clear of the grab areas of the gizmo's centre handle and arrows:
    /// the handles keep their size on screen at any camera distance, while the button's world anchor closes in on them as the camera moves away.
    /// </summary>
    UiRect ClearOfMoveHandles(UiRect rect, float gap)
    {
        if (!_gizmoVisible || _gizmoShowingRotate) return rect;

        float reach = MathF.Max(_gizmoHitRadius, _gizmoCenterHitRadius) + gap;
        float top = rect.Y - reach, bottom = rect.Y + rect.Height + reach;
        float x = rect.X;
        // Each move right can only meet arrows not met before, so one round per arrow settles it.
        for (int round = 0; round < _gizmoAxes.Length; round++)
        {
            float before = x;
            foreach (var (_, start, end) in _gizmoAxes)
            {
                // The part of the arrow level with the button.
                float y0 = start.Y, y1 = end.Y;
                if (MathF.Max(y0, y1) < top || MathF.Min(y0, y1) > bottom) continue;

                float rise = y1 - y0;
                float a = MathF.Abs(rise) < 1e-3f ? 0f : Math.Clamp((top - y0) / rise, 0f, 1f);
                float b = MathF.Abs(rise) < 1e-3f ? 1f : Math.Clamp((bottom - y0) / rise, 0f, 1f);
                float xa = float.Lerp(start.X, end.X, a), xb = float.Lerp(start.X, end.X, b);
                float left = MathF.Min(xa, xb) - reach, right = MathF.Max(xa, xb) + reach;
                if (x < right && x + rect.Width > left) x = right;
            }

            if (x == before) break;
        }

        return new UiRect(x, rect.Y, rect.Width, rect.Height);
    }

    /// <summary>
    /// Projects the 3D gizmo of the currently selected target for this frame (<see cref="_gizmoVisible"/> says whether it shows): the X/Y/Z arrows,
    /// centre handle and yaw ring, or in the level editor's Rotate mode the pitch, yaw and roll rings. Runs before the floating delete buttons are
    /// drawn, which stand beside its handles.
    /// </summary>
    void PlaceWorldGizmo(PlayerInterface player, float viewportW, float viewportH, float s, GizmoTarget? selected)
    {
        var gizmo = player.Build.Gizmo;
        if (selected is not { } info)
        {
            gizmo.HoveredAxis = GizmoAxis.None;
            return;
        }

        var origin3 = BuildGizmo.HandleOrigin(info.Position, info.BoundsSize);
        if (player.Project(origin3) is not { } origin2) return;
        if (origin2.X < -140f || origin2.X > viewportW + 140f || origin2.Y < -140f || origin2.Y > viewportH + 140f) return;

        var frame = gizmo.ActiveFrame(info.Rotation);
        var (axisX, axisY, axisZ) = gizmo.TranslationAxes(info.Grid, frame);
        if (!gizmo.Dragging) FaceCamera(player, origin3, axisX, axisY, axisZ);
        float dist = MathF.Max(15f, Vector3.Distance(player.Eye, origin3));
        float worldLen = Math.Clamp(dist * 0.16f, 7f, 140f);
        _gizmoShowingRotate = gizmo.RotateMode && player.LevelEditorPanel.LevelBuild;

        _gizmoSpecs[0] = new(GizmoAxis.X, axisX * _gizmoSignX, "X", AxisXCol, AxisXHot);
        _gizmoSpecs[1] = new(GizmoAxis.Y, axisY * _gizmoSignY, "Y", AxisYCol, AxisYHot);
        _gizmoSpecs[2] = new(GizmoAxis.Z, axisZ * _gizmoSignZ, "Z", AxisZCol, AxisZHot);
        _gizmoOrigin3 = origin3;
        _gizmoWorldLen = worldLen;
        ProjectHandles(player, origin2, origin3, worldLen, _gizmoSpecs, frame, s);
    }

    /// <summary>
    /// Draws the gizmo <see cref="PlaceWorldGizmo"/> projected this frame and finds the handle under the pointer.
    /// </summary>
    void DrawWorldGizmo(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s, bool pointerOverPlates)
    {
        if (!_gizmoVisible) return;

        var gizmo = player.Build.Gizmo;
        var origin2 = _gizmoOrigin;
        gizmo.HoveredAxis = !pointerOverPlates && !gizmo.Dragging ? HitTestGizmo(canvas.Input.Pointer) : gizmo.ActiveAxis;

        bool centerHot = false;
        if (_gizmoShowingRotate) DrawRotateHandles(canvas, gizmo, origin2, s);
        else centerHot = DrawMoveHandles(canvas, player, gizmo, origin2, _gizmoOrigin3, _gizmoWorldLen, _gizmoSpecs, s);

        if (gizmo.Dragging) DrawDragReadout(canvas, player, gizmo, origin2, s);
        else if (!pointerOverPlates && string.IsNullOrEmpty(canvas.Input.HoveredTooltip))
            DrawHandleHint(canvas, gizmo, centerHot, viewportW, viewportH, s);
    }

    /// <summary>
    /// The 180° camera-facing axis flip (with a small deadzone; frozen while dragging) so the arrows always point toward the camera side.
    /// </summary>
    void FaceCamera(PlayerInterface player, Vector3 origin3, Vector3 axisX, Vector3 axisY, Vector3 axisZ)
    {
        var toCam = Vector3.Normalize(player.Eye - origin3);
        float x = Vector3.Dot(toCam, axisX);
        float y = Vector3.Dot(toCam, axisY);
        float z = Vector3.Dot(toCam, axisZ);
        if (MathF.Abs(x) > 0.08f) _gizmoSignX = x >= 0f ? 1f : -1f;
        if (MathF.Abs(z) > 0.08f) _gizmoSignZ = z >= 0f ? 1f : -1f;
        if (MathF.Abs(y) > 0.18f) _gizmoSignY = y >= 0f ? 1f : -1f;
    }

    /// <summary>
    /// Projects this frame's handles for drawing and hit testing: the three arrows and the yaw ring, or in Rotate mode the three rings.
    /// </summary>
    void ProjectHandles(PlayerInterface player, Vector2 origin2, Vector3 origin3, float worldLen, ReadOnlySpan<AxisSpec> specs, Quaternion frame,
        float s)
    {
        _gizmoOrigin = origin2;
        _gizmoVisible = true;
        if (_gizmoShowingRotate)
        {
            float ringR = worldLen * 0.85f;
            _gizmoRingVisible[0] = ProjectAxisRing(player, origin3, ringR, GizmoAxis.Pitch, frame, 0);
            _gizmoRingVisible[1] = ProjectAxisRing(player, origin3, ringR, GizmoAxis.Yaw, frame, 1);
            _gizmoRingVisible[2] = ProjectAxisRing(player, origin3, ringR, GizmoAxis.Roll, frame, 2);
            return;
        }

        for (int i = 0; i < 3; i++)
        {
            var tip = player.Project(origin3 + specs[i].Dir * worldLen) ?? origin2;
            var delta = tip - origin2;
            float len = delta.Length();
            if (len > 1f) tip = origin2 + delta * (Math.Clamp(len, 52f * s, 96f * s) / len);
            _gizmoAxes[i] = (specs[i].Axis, origin2, tip);
        }

        _gizmoRingVisible[0] = false;
        _gizmoRingVisible[1] = ProjectAxisRing(player, origin3, worldLen * 0.8f, GizmoAxis.Yaw, frame, 1);
        _gizmoRingVisible[2] = false;
    }

    /// <summary>
    /// Projects the ring of <paramref name="axis"/> into <see cref="_gizmoRings"/>[<paramref name="ringIndex"/>] (<see cref="ProjectRing"/>).
    /// </summary>
    bool ProjectAxisRing(PlayerInterface player, Vector3 origin3, float radius, GizmoAxis axis, Quaternion frame, int ringIndex)
    {
        var (_, u, v) = BuildGizmo.RotationBasis(axis, frame);
        return ProjectRing(player, origin3, radius, u, v, _gizmoRings[ringIndex]);
    }

    /// <summary>
    /// Rotate mode's handles: the pitch (X), yaw (Y) and roll (Z) rings in the axis colours and a dot on the pivot.
    /// </summary>
    void DrawRotateHandles(KitCanvas canvas, BuildGizmo gizmo, Vector2 origin2, float s)
    {
        DrawRotationRing(canvas, gizmo, GizmoAxis.Pitch, 0, origin2, AxisXCol, AxisXHot, "X", s);
        DrawRotationRing(canvas, gizmo, GizmoAxis.Yaw, 1, origin2, AxisYCol, AxisYHot, "Y", s);
        DrawRotationRing(canvas, gizmo, GizmoAxis.Roll, 2, origin2, AxisZCol, AxisZHot, "Z", s);

        float dotR = 4.2f * s;
        canvas.Renderer.Rect(new UiRect(origin2.X - dotR, origin2.Y - dotR, dotR * 2f, dotR * 2f),
            canvas.Tokens.PaperLight with { W = 0.85f }, dotR);
    }

    /// <summary>
    /// Move mode's handles: the brass yaw ring, the guide lines of a translation drag, the three arrows and the centre handle. Returns whether the
    /// centre handle is hot.
    /// </summary>
    bool DrawMoveHandles(KitCanvas canvas, PlayerInterface player, BuildGizmo gizmo, Vector2 origin2, Vector3 origin3, float worldLen,
        ReadOnlySpan<AxisSpec> specs, float s)
    {
        DrawRotationRing(canvas, gizmo, GizmoAxis.Yaw, 1, origin2, canvas.Tokens.BrassLight, canvas.Tokens.BrassLight, null, s);
        if (gizmo.Dragging && !BuildGizmo.IsRotationAxis(gizmo.ActiveAxis)) DrawDragGuides(canvas, player, gizmo, origin3, worldLen, specs, s);
        DrawAxisArrows(canvas, gizmo, specs, s);
        return DrawCenterHandle(canvas, gizmo, origin2, s);
    }

    /// <summary>
    /// Subtle guide lines along the actively dragged axis (or the X and Z axes during a centre-dot plane drag).
    /// </summary>
    static void DrawDragGuides(KitCanvas canvas, PlayerInterface player, BuildGizmo gizmo, Vector3 origin3, float worldLen,
        ReadOnlySpan<AxisSpec> specs, float s)
    {
        if (gizmo.ActiveAxis == GizmoAxis.XZ)
        {
            DrawProjectedGridLine(canvas, player, origin3 - specs[0].Dir * (worldLen * 2.2f), origin3 + specs[0].Dir * (worldLen * 2.2f),
                1.3f * s, AxisXHot with { W = 0.40f });
            DrawProjectedGridLine(canvas, player, origin3 - specs[2].Dir * (worldLen * 2.2f), origin3 + specs[2].Dir * (worldLen * 2.2f),
                1.3f * s, AxisZHot with { W = 0.40f });
            return;
        }

        int activeIdx = gizmo.ActiveAxis switch { GizmoAxis.X => 0, GizmoAxis.Y => 1, _ => 2 };
        var activeDir = specs[activeIdx].Dir;
        var guideCol = specs[activeIdx].HotCol with { W = 0.45f };
        DrawProjectedGridLine(canvas, player, origin3 - activeDir * (worldLen * 2.4f), origin3 + activeDir * (worldLen * 2.4f), 1.4f * s, guideCol);
    }

    /// <summary>
    /// Modern sleek shafts, slender tapered cones, and clean floating axis labels (no thick cartoon borders).
    /// </summary>
    void DrawAxisArrows(KitCanvas canvas, BuildGizmo gizmo, ReadOnlySpan<AxisSpec> specs, float s)
    {
        float headLen = 15f * s;
        float headHalfW = 4.6f * s;
        float lblPx = 11f * s;
        var shadowOff = new Vector2(1.0f * s, 1.4f * s);
        for (int i = 0; i < 3; i++)
        {
            var (axis, a, b) = _gizmoAxes[i];
            bool hot = gizmo.ActiveAxis == axis
                || (gizmo.ActiveAxis == GizmoAxis.XZ && axis is GizmoAxis.X or GizmoAxis.Z)
                || (!gizmo.Dragging && gizmo.HoveredAxis == axis);
            bool dimmed = gizmo.Dragging && !hot;
            var col = (hot ? specs[i].HotCol : specs[i].BaseCol) with { W = dimmed ? 0.28f : 0.96f };

            var d = b - a;
            float len = d.Length();
            if (len < 8f) continue;

            var u = d / len;
            var n = new Vector2(-u.Y, u.X);
            float hl = hot ? headLen * 1.12f : headLen;
            float hw = hot ? headHalfW * 1.15f : headHalfW;
            var shaftStart = a + u * (8.5f * s);
            var shaftEnd = b - u * (hl * 0.85f);
            var tipPt = b + u * (2.0f * s);

            // Soft low-alpha offset drop shadow for clean readability over bright or dark terrain.
            var shCol = GizmoShadow with { W = dimmed ? 0.12f : 0.34f };
            canvas.Renderer.Line(shaftStart + shadowOff, shaftEnd + shadowOff, (hot ? 4.2f : 3.0f) * s, shCol);
            canvas.Renderer.Triangle(tipPt + shadowOff, b - u * hl + n * hw + shadowOff, b - u * hl - n * hw + shadowOff, shCol);

            // Crisp modern shaft and sleek arrowhead cone.
            canvas.Renderer.Line(shaftStart, shaftEnd, (hot ? 4.0f : 2.8f) * s, col);
            canvas.Renderer.Triangle(tipPt, b - u * hl + n * hw, b - u * hl - n * hw, col);

            // Clean floating axis letter beyond the cone tip.
            var lblCenter = b + u * (14f * s);
            var lblRect = new UiRect(lblCenter.X - 10f * s, lblCenter.Y - 9f * s, 20f * s, 18f * s);
            canvas.DrawCenteredText(specs[i].Label, new UiRect(lblRect.X + 1f * s, lblRect.Y + 1f * s, lblRect.Width, lblRect.Height),
                lblPx, shCol);
            canvas.DrawCenteredText(specs[i].Label, lblRect, lblPx, hot ? canvas.Tokens.PaperLight : col);
        }
    }

    /// <summary>
    /// Modern centre white dot handle for X/Z horizontal plane translation; returns whether it is hot (dragged or hovered).
    /// </summary>
    static bool DrawCenterHandle(KitCanvas canvas, BuildGizmo gizmo, Vector2 origin2, float s)
    {
        bool centerHot = gizmo.ActiveAxis == GizmoAxis.XZ || (!gizmo.Dragging && gizmo.HoveredAxis == GizmoAxis.XZ);
        float haloR = (centerHot ? 10.5f : 8.5f) * s;
        float dotR = (centerHot ? 6.0f : 4.8f) * s;
        var shadowOff = new Vector2(1.0f * s, 1.4f * s);
        canvas.Renderer.Rect(new UiRect(origin2.X - haloR, origin2.Y - haloR, haloR * 2f, haloR * 2f),
            UiTokens.Rgba(255, 255, 255, centerHot ? 0.24f : 0.10f), haloR,
            new Vector4(1f, 1f, 1f, centerHot ? 0.90f : 0.45f), (centerHot ? 1.5f : 1.0f) * s);
        canvas.Renderer.Rect(new UiRect(origin2.X - dotR + shadowOff.X * 0.5f, origin2.Y - dotR + shadowOff.Y * 0.5f, dotR * 2f, dotR * 2f),
            GizmoShadow, dotR);
        canvas.Renderer.Rect(new UiRect(origin2.X - dotR, origin2.Y - dotR, dotR * 2f, dotR * 2f),
            centerHot ? Vector4.One : canvas.Tokens.PaperLight, dotR);
        return centerHot;
    }

    /// <summary>
    /// The live drag delta and active modifiers in a pill above the gizmo while dragging.
    /// </summary>
    void DrawDragReadout(KitCanvas canvas, PlayerInterface player, BuildGizmo gizmo, Vector2 origin2, float s)
    {
        string deltaStr = DragDeltaText(gizmo);
        if (gizmo.LocalAxis) deltaStr += "  |  " + Loc.Tr("Local");
        if (gizmo.IsPrecision(player.SlowModifier)) deltaStr += "  |  " + Loc.Tr("Precision");
        if (gizmo.IsGridSnap) deltaStr += "  |  " + Loc.Tr("Grid Snap");
        if (gizmo.MoveLimitReached) deltaStr += "  |  " + Loc.Tr("Max range");

        float pPx = 11f * s;
        float pw = canvas.Renderer.MeasureText(deltaStr, pPx) + 20f * s;
        float ph = 24f * s;
        var pillR = new UiRect(origin2.X - pw * 0.5f, origin2.Y - 64f * s, pw, ph);
        canvas.Plate(pillR, 5f);
        var pillRim = gizmo.MoveLimitReached ? canvas.Tokens.BadBright with { W = 0.72f } : canvas.Tokens.BrassLight with { W = 0.60f };
        canvas.Renderer.Rect(pillR, Vector4.Zero, 5f * s, pillRim, 1.1f * s);
        canvas.DrawCenteredText(deltaStr, pillR, pPx, canvas.Tokens.PaperLight);
    }

    /// <summary>
    /// The current drag's delta: the turn in degrees (with its axis letter in Rotate mode), the plane move or the move along the dragged axis.
    /// </summary>
    string DragDeltaText(BuildGizmo gizmo)
    {
        if (BuildGizmo.IsRotationAxis(gizmo.ActiveAxis))
        {
            int deg = (int)MathF.Round(gizmo.DragAngleRadians * 180f / MathF.PI);
            string prefix = gizmo.ActiveAxis switch
            {
                GizmoAxis.Pitch => "X  ",
                GizmoAxis.Roll => "Z  ",
                _ => _gizmoShowingRotate ? "Y  " : "",
            };
            return string.Format(CultureInfo.InvariantCulture, "{0}{1}{2}°", prefix, deg >= 0 ? "+" : "-", Math.Abs(deg));
        }

        if (gizmo.ActiveAxis == GizmoAxis.XZ)
        {
            float dx = gizmo.DragDeltaVector.X * 0.1f;
            float dz = gizmo.DragDeltaVector.Z * 0.1f;
            return $"XZ  {(dx >= 0f ? "+" : "-")}{MathF.Abs(dx).ToString("0.00", CultureInfo.InvariantCulture)} m, "
                + $"{(dz >= 0f ? "+" : "-")}{MathF.Abs(dz).ToString("0.00", CultureInfo.InvariantCulture)} m";
        }

        string axisName = gizmo.ActiveAxis switch { GizmoAxis.X => "X", GizmoAxis.Y => "Y", _ => "Z" };
        float meters = gizmo.DragDeltaUnits * 0.1f;
        string sign = meters >= 0f ? "+" : "-";
        return MathF.Abs(meters) < 1f && gizmo.IsGridSnap
            ? $"{axisName}  {sign}{(MathF.Abs(meters) * 100f).ToString("0", CultureInfo.InvariantCulture)} cm"
            : $"{axisName}  {sign}{MathF.Abs(meters).ToString("0.00", CultureInfo.InvariantCulture)} m";
    }

    /// <summary>
    /// The cursor hint of the hovered handle: the centre handle's plane move, or a ring's turn.
    /// </summary>
    static void DrawHandleHint(KitCanvas canvas, BuildGizmo gizmo, bool centerHot, float viewportW, float viewportH, float s)
    {
        string? tip = centerHot ? Loc.Tr("Drag to move (X/Z)")
            : gizmo.HoveredAxis == GizmoAxis.Pitch ? Loc.Tr("Drag to pitch (X)")
            : gizmo.HoveredAxis == GizmoAxis.Roll ? Loc.Tr("Drag to roll (Z)")
            : gizmo.HoveredAxis == GizmoAxis.Yaw ? Loc.Tr("Drag to rotate")
            : null;
        if (tip is not null) DrawCursorHintPill(canvas, tip, canvas.Input.Pointer, viewportW, viewportH, s, highlight: false);
    }

    /// <summary>
    /// Projects one rotation ring of world radius <paramref name="radius"/> round <paramref name="origin3"/> on the plane spanned by
    /// <paramref name="basisU"/> and <paramref name="basisV"/> into <paramref name="dst"/>; false when any point falls behind the camera.
    /// </summary>
    static bool ProjectRing(PlayerInterface player, Vector3 origin3, float radius, Vector3 basisU, Vector3 basisV, Vector2[] dst)
    {
        for (int k = 0; k < RingSegments; k++)
        {
            float a = k * MathF.Tau / RingSegments;
            var worldPt = origin3 + (basisU * MathF.Sin(a) + basisV * MathF.Cos(a)) * radius;
            if (player.Project(worldPt) is not { } p) return false;
            dst[k] = p;
        }

        return true;
    }

    /// <summary>
    /// Draws one projected rotation ring (brighter when hovered or dragged, faint while another handle drags), an optional axis letter badge,
    /// and while it drags a spoke from the pivot to the cursor.
    /// </summary>
    void DrawRotationRing(KitCanvas canvas, BuildGizmo gizmo, GizmoAxis axis, int ringIndex, Vector2 origin2, Vector4 baseCol, Vector4 hotCol,
        string? label, float s)
    {
        if (!_gizmoRingVisible[ringIndex]) return;

        var ring = _gizmoRings[ringIndex];
        bool hot = gizmo.ActiveAxis == axis || (!gizmo.Dragging && gizmo.HoveredAxis == axis);
        bool dimmed = gizmo.Dragging && !hot;
        var col = (hot ? hotCol : baseCol) with { W = dimmed ? 0.20f : hot ? 0.96f : 0.68f };
        var shCol = GizmoShadow with { W = dimmed ? 0.10f : 0.30f };
        float width = (hot ? 3.5f : 2.3f) * s;
        var shadowOff = new Vector2(1.0f * s, 1.4f * s);

        int farthestIdx = 0;
        float farthestDistSq = -1f;
        for (int k = 0; k < RingSegments; k++)
        {
            var a = ring[k];
            var b = ring[(k + 1) % RingSegments];
            canvas.Renderer.Line(a + shadowOff, b + shadowOff, width, shCol);
            canvas.Renderer.Line(a, b, width, col);
            float dSq = Vector2.DistanceSquared(a, origin2);
            if (dSq > farthestDistSq) (farthestDistSq, farthestIdx) = (dSq, k);
        }

        if (label is not null && farthestDistSq > 64f)
        {
            var pt = ring[farthestIdx];
            var dir = Vector2.Normalize(pt - origin2);
            var lblCenter = pt + dir * (11f * s);
            float lblPx = 10.5f * s;
            var lblRect = new UiRect(lblCenter.X - 9f * s, lblCenter.Y - 8f * s, 18f * s, 16f * s);
            canvas.DrawCenteredText(label, new UiRect(lblRect.X + 1f * s, lblRect.Y + 1f * s, lblRect.Width, lblRect.Height), lblPx, shCol);
            canvas.DrawCenteredText(label, lblRect, lblPx, hot ? canvas.Tokens.PaperLight : col);
        }

        if (gizmo.ActiveAxis == axis)
            canvas.Renderer.Line(origin2, canvas.Input.Pointer, 1.6f * s, hotCol with { W = 0.65f });
    }

    /// <summary>
    /// Draws a subtle placement tooltip near the cursor explaining click-and-drag rotation (or right-click pick-up when hovering a queued building),
    /// plus a live brass direction ray and angle badge while actively drag-rotating a building.
    /// </summary>
    static void DrawPlacementRotateGuide(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s, bool pointerOverPlates)
    {
        var build = player.Build;
        var ptr = canvas.Input.Pointer;

        // When no building is actively held, show a pick-up tooltip when hovering any queued ghost (if not over a gizmo handle or plate).
        if (!pointerOverPlates && !build.Gizmo.Dragging && build.CurrentBuilding() is null && build.Gizmo.HoveredAxis == GizmoAxis.None
            && string.IsNullOrEmpty(canvas.Input.HoveredTooltip)
            && player.Ray(ptr) is { } hoverRay && build.FindQueuedUnderRay(hoverRay) >= 0)
        {
            DrawCursorHintPill(canvas, Loc.Tr("Right-click to pick up"), ptr, viewportW, viewportH, s, highlight: false);
            return;
        }

        if (!build.CanDragRotate || build.Ghost is not { } ghost) return;

        var t = canvas.Tokens;
        if (build.PlaceDragRotated && build.PlaceDragAnchor is { } anchor)
        {
            if (player.Project(anchor) is { } pivot2)
            {
                canvas.Renderer.Line(pivot2, ptr, 2f * s, t.BrassLight with { W = 0.78f });
                float ringR = 7f * s;
                canvas.Renderer.Rect(new UiRect(pivot2.X - ringR, pivot2.Y - ringR, ringR * 2f, ringR * 2f),
                    GizmoShadow, ringR, t.BrassLight, 1.5f * s);
            }

            int deg = (int)MathF.Round(build.GhostYawDegrees) % 360;
            string dragLabel = Loc.Tr("Release to place  |  {1}°", deg);
            DrawCursorHintPill(canvas, dragLabel, ptr, viewportW, viewportH, s, highlight: true);
            return;
        }

        if (pointerOverPlates || build.PlaceDragging || ghost.Failure != PlacementFailure.None) return;
        if (!string.IsNullOrEmpty(canvas.Input.HoveredTooltip)) return;

        DrawCursorHintPill(canvas, Loc.Tr("Click to place  |  Drag to rotate"), ptr, viewportW, viewportH, s, highlight: false);
    }

    /// <summary>
    /// Draws a compact non-blocking floating tooltip pill offset cleanly below-right of <paramref name="pointer"/>.
    /// </summary>
    static void DrawCursorHintPill(KitCanvas canvas, string text, Vector2 pointer, float viewportW, float viewportH, float s, bool highlight) =>
        MeitouPanelHelpers.DrawCursorHintPill(canvas, text, pointer, new(0f, 0f, viewportW, viewportH), s, highlight);

    /// <summary>
    /// Returns the projected gizmo handle closest to <paramref name="mouse"/> (Move mode: center white XZ handle, 3 axis arrows, then Yaw ring;
    /// Rotate mode: closest of the Pitch, Yaw and Roll rings), or <see cref="GizmoAxis.None"/>.
    /// </summary>
    GizmoAxis HitTestGizmo(Vector2 mouse)
    {
        if (!_gizmoVisible) return GizmoAxis.None;
        if (_gizmoShowingRotate) return HitTestRings(mouse);

        if (Vector2.Distance(mouse, _gizmoOrigin) <= _gizmoCenterHitRadius) return GizmoAxis.XZ;

        GizmoAxis best = GizmoAxis.None;
        float bestDist = _gizmoHitRadius;
        for (int i = 0; i < 3; i++)
        {
            float d = DistanceToSegment(mouse, _gizmoAxes[i].Start, _gizmoAxes[i].End);
            if (d < bestDist)
            {
                bestDist = d;
                best = _gizmoAxes[i].Axis;
            }
        }

        if (best != GizmoAxis.None || !_gizmoRingVisible[1]) return best;
        return RingDistance(mouse, 1) < _gizmoHitRadius ? GizmoAxis.Yaw : GizmoAxis.None;
    }

    /// <summary>
    /// Rotate mode's hit test: the pitch, yaw or roll ring nearest <paramref name="mouse"/> within the hit radius, or <see cref="GizmoAxis.None"/>.
    /// </summary>
    GizmoAxis HitTestRings(Vector2 mouse)
    {
        ReadOnlySpan<GizmoAxis> ringAxes = [GizmoAxis.Pitch, GizmoAxis.Yaw, GizmoAxis.Roll];
        GizmoAxis best = GizmoAxis.None;
        float bestDist = _gizmoHitRadius;
        for (int r = 0; r < 3; r++)
        {
            if (!_gizmoRingVisible[r]) continue;

            float d = RingDistance(mouse, r);
            if (d < bestDist) (bestDist, best) = (d, ringAxes[r]);
        }

        return best;
    }

    /// <summary>
    /// The screen distance from <paramref name="mouse"/> to the projected ring <see cref="_gizmoRings"/>[<paramref name="ringIndex"/>].
    /// </summary>
    float RingDistance(Vector2 mouse, int ringIndex)
    {
        var ring = _gizmoRings[ringIndex];
        float nearest = float.MaxValue;
        for (int k = 0; k < RingSegments; k++) nearest = MathF.Min(nearest, DistanceToSegment(mouse, ring[k], ring[(k + 1) % RingSegments]));
        return nearest;
    }

    #endregion

    #region Icon & Drawing Helpers

    /// <summary>
    /// Draws a building or furniture icon inside <paramref name="r"/> using <see cref="MeitouPanelHelpers.TryDrawBuildingIcon"/>.
    /// </summary>
    static void DrawBuildingIcon(KitCanvas canvas, PlayerInterface player, BuildingBuildData building, UiRect r, float s)
    {
        if (player.Build.Services is null || player.UiTextures is null) return;
        if (MeitouPanelHelpers.TryDrawBuildingIcon(canvas, player, building.Id, r, radius: 4f * s)) return;

        // Subtle recessed placeholder while async decode or offscreen render finishes.
        canvas.Renderer.Rect(r, canvas.Tokens.WellFill, 4f * s, canvas.Tokens.PlateRimSoft, 0.8f * s);
    }

    /// <summary>
    /// Draws a borderless aspect-preserved item icon for a construction material (e.g. Building Materials, Iron Plates, Fabrics) centered inside
    /// <paramref name="r"/>.
    /// </summary>
    static void DrawTinyMaterialIcon(KitCanvas canvas, PlayerInterface player, string itemId, UiRect r)
    {
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, itemId, "", "", r);
    }

    /// <summary>
    /// Fits a texture of size <paramref name="texW"/> × <paramref name="texH"/> proportionally centered inside <paramref name="box"/>.
    /// </summary>
    static UiRect FitAspect(UiRect box, int texW, int texH)
    {
        if (texW <= 0 || texH <= 0 || box.Width <= 0f || box.Height <= 0f) return box;

        float scale = MathF.Min(box.Width / texW, box.Height / texH);
        float w = texW * scale;
        float h = texH * scale;
        return new UiRect(box.X + (box.Width - w) * 0.5f, box.Y + (box.Height - h) * 0.5f, w, h);
    }

    /// <summary>
    /// Draws a crisp diagonal X cross centered inside <paramref name="r"/>.
    /// </summary>
    static void DrawCrossGlyph(MeitouUiRenderer renderer, UiRect r, float halfArm, float thickness, Vector4 colour)
    {
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        renderer.Line(new Vector2(cx - halfArm, cy - halfArm), new Vector2(cx + halfArm, cy + halfArm), thickness, colour);
        renderer.Line(new Vector2(cx + halfArm, cy - halfArm), new Vector2(cx - halfArm, cy + halfArm), thickness, colour);
    }

    /// <summary>
    /// Computes the camera's world-space right vector from <see cref="PlayerInterface.ViewProjection"/> for consistent floating-button offsets.
    /// </summary>
    static Vector3 CameraRight(PlayerInterface player)
    {
        var m = player.ViewProjection;
        var right = new Vector3(m.M11, m.M21, m.M31);
        float lenSq = right.LengthSquared();
        return lenSq > 1e-6f ? right / MathF.Sqrt(lenSq) : Vector3.UnitX;
    }

    /// <summary>
    /// Distance in pixels from point <paramref name="p"/> to line segment <paramref name="a"/>-<paramref name="b"/>.
    /// </summary>
    static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 1e-4f) return Vector2.Distance(p, a);
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }

    #endregion
}
