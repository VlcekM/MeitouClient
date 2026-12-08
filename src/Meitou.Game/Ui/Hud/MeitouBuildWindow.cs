using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Building;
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
    const float Margin = 16f;

    /// <summary>
    /// Gap between adjacent bottom plates in logical pixels.
    /// </summary>
    const float PlateGap = 10f;

    /// <summary>
    /// Logical size of the bottom-left Building Selector plate.
    /// </summary>
    const float SelectorWidth = 548f, SelectorHeight = 308f;

    /// <summary>
    /// Logical width of the compact Building Details plate placed immediately right of the selector.
    /// </summary>
    const float DetailsWidth = 316f;

    /// <summary>
    /// Logical size of the compact bottom-right Actions plate.
    /// </summary>
    const float ActionsWidth = 316f, ActionsHeight = 184f;

    /// <summary>
    /// Number of icon tile columns in the bottom-left building/furniture grid.
    /// </summary>
    const int GridColumns = 4;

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
    static readonly ulong IdClose = KitMotion.Id(0x710Du);

    /// <summary>
    /// Gizmo axis colours (normal and highlighted).
    /// </summary>
    static readonly Vector4 AxisXCol = UiTokens.Hex(0xd94b3b);
    static readonly Vector4 AxisXHot = UiTokens.Hex(0xff6b59);
    static readonly Vector4 AxisYCol = UiTokens.Hex(0x63c95d);
    static readonly Vector4 AxisYHot = UiTokens.Hex(0x88f282);
    static readonly Vector4 AxisZCol = UiTokens.Hex(0x4f92e0);
    static readonly Vector4 AxisZHot = UiTokens.Hex(0x7cb7ff);
    static readonly Vector4 GizmoCasing = UiTokens.Rgba(11, 9, 8, 0.78f);

    /// <summary>
    /// Projected screen-space gizmo axis segments recorded during the last draw for exact pointer hit testing.
    /// </summary>
    readonly (GizmoAxis Axis, Vector2 Start, Vector2 End)[] _gizmoAxes = new (GizmoAxis, Vector2, Vector2)[3];

    /// <summary>
    /// Whether <see cref="_gizmoAxes"/> holds a valid projected gizmo this frame.
    /// </summary>
    bool _gizmoVisible;

    /// <summary>
    /// Screen-space hit radius for clicking a gizmo arrow shaft or tip (updated with current scale).
    /// </summary>
    float _gizmoHitRadius = 11f;

    /// <summary>
    /// Active player interface reference retained for gizmo pointer callbacks.
    /// </summary>
    PlayerInterface? _player;

    /// <summary>
    /// True while the user is editing the search box so typing syncs live into <see cref="BuildMode.SetNativeSearchQuery"/>.
    /// </summary>
    bool _wasEditingSearch;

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
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale,
        float visibility = 1f, float slidePx = 56f)
    {
        _player = player;
        _gizmoVisible = false;

        bool hardHidden = !player.UiVisible
            || player.TitleOpen
            || player.CharacterEditor.EditorOpen
            || player.DialogueWindow.ConversationShown
            || player.HideHudForSettings;
        if (hardHidden || visibility <= 0.001f)
        {
            if (_wasEditingSearch && canvas.Input.EditingId == IdSearchBox) canvas.Input.CancelEdit();
            _wasEditingSearch = false;
            _lastBuilding = null;
            _lastQueueCount = 0;
            _detailsProgress = 0f;
            return false;
        }

        bool interactive = player.Build.Active;
        if (!interactive && _wasEditingSearch && canvas.Input.EditingId == IdSearchBox)
        {
            canvas.Input.CancelEdit();
            _wasEditingSearch = false;
        }

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = baseScale;
        canvas.Scale = s;
        _gizmoHitRadius = 11f * s;
        if (!interactive) canvas.Input.BlockedByWindow = true;

        if (interactive)
        {
            SyncLiveSearch(canvas, player);
            _lastQueueCount = player.Build.BuildQueue.Count;
        }

        // Track selected building and smooth reveal of the Building Details plate.
        var activeBuilding = interactive ? player.Build.CurrentBuilding() : null;
        if (activeBuilding is not null) _lastBuilding = activeBuilding;
        float dt = canvas.Motion.DeltaTime;
        bool wantsDetails = interactive ? activeBuilding is not null : _lastBuilding is not null;
        _detailsProgress = Math.Clamp(_detailsProgress + dt / (wantsDetails ? DetailsDuration : -DetailsDuration * 0.75f), 0f, 1f);
        if (!wantsDetails && _detailsProgress <= 0.001f) _lastBuilding = null;

        // Compute bottom-bar plate rectangles (scaled cleanly to fit narrow viewports too).
        float totalNeeded = (SelectorWidth + DetailsWidth + ActionsWidth + PlateGap * 2f + Margin * 2f) * s;
        float fit = totalNeeded > viewportW ? MathF.Max(0.65f, viewportW / totalNeeded) : 1f;
        float ps = s * fit;
        canvas.Scale = ps;

        float margin = Margin * ps;
        float gap = PlateGap * ps;
        float selW = SelectorWidth * ps;
        float selH = SelectorHeight * ps;
        float detW = DetailsWidth * ps;
        float actW = ActionsWidth * ps;
        float actH = ActionsHeight * ps;

        var selectorR = new UiRect(margin, viewportH - margin - selH, selW, selH);
        var detailsR = new UiRect(selectorR.X + selectorR.Width + gap, viewportH - margin - selH, detW, selH);
        var actionsR = new UiRect(viewportW - margin - actW, viewportH - margin - actH, actW, actH);

        // World-space gizmo & floating delete X buttons draw first (interactive only while build mode is active).
        if (interactive)
        {
            bool pointerOverPlates = selectorR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)
                || (activeBuilding is not null && detailsR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
                || actionsR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
            canvas.Renderer.PushOpacity(visibility);
            DrawWorldFloatingDeletes(canvas, player, viewportW, viewportH, ps, pointerOverPlates);
            DrawWorldGizmo(canvas, player, viewportW, viewportH, ps, pointerOverPlates);
            canvas.Renderer.PopOpacity();
        }

        // Slide the bottom build plates smoothly up from below the bottom edge (and back down on exit).
        float slideY = (1f - visibility) * slidePx * ps;
        canvas.Renderer.PushOffset(new Vector2(0f, slideY));
        canvas.Renderer.PushOpacity(visibility);

        // Soft bottom vignette behind the corner plates.
        canvas.Vignette(viewportW, viewportH, SelectorWidth + DetailsWidth, ActionsWidth);

        // Bottom-left Building Selector (search + categories + 4-col icon grid).
        DrawSelectorPlate(canvas, player, selectorR, ps, interactive);

        // Building Details plate immediately right of selector (with soft horizontal glide on first selection).
        if (_lastBuilding is { } shownBuilding && _detailsProgress > 0.001f)
        {
            float dEase = 1f - MathF.Pow(1f - _detailsProgress, 3f);
            float dSlideX = -(1f - dEase) * DetailsSlidePx * ps;
            canvas.Renderer.PushOffset(new Vector2(dSlideX, 0f));
            canvas.Renderer.PushOpacity(dEase);
            DrawDetailsPlate(canvas, player, shownBuilding, detailsR, ps, interactive);
            canvas.Renderer.PopOpacity();
            canvas.Renderer.PopOffset();
        }

        // Bottom-right compact Actions plate + floating error banner when placement is blocked.
        DrawActionsPlate(canvas, player, actionsR, ps, interactive);
        if (interactive && player.Build.BuildMessage is { Length: > 0 } msg)
            DrawErrorBanner(canvas, msg, actionsR, ps);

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
    /// Draws the bottom-left Building Selector plate: full-width search bar, scrollable Categories rail, and 4-column Building/Furniture icon grid.
    /// </summary>
    void DrawSelectorPlate(KitCanvas canvas, PlayerInterface player, UiRect r, float s, bool interactive)
    {
        if (interactive) canvas.Input.RegisterOverlayHitArea(r);
        canvas.Plate(r, canvas.Tokens.RadiusCard, tileOffset: new Vector2(-40f, -60f));

        float pad = 11f * s;
        float searchH = 29f * s;
        var searchR = new UiRect(r.X + pad, r.Y + pad, r.Width - pad * 2f, searchH);
        DrawSearchBar(canvas, player, searchR, s);

        float divY = searchR.Y + searchR.Height + 8f * s;
        canvas.Rule(r.X + pad, divY, r.Width - pad * 2f, soft: true);

        float bodyY = divY + 8f * s;
        float bodyH = r.Y + r.Height - bodyY - pad;
        float catW = 132f * s;
        float colGap = 8f * s;

        var catR = new UiRect(r.X + pad, bodyY, catW, bodyH);
        var gridR = new UiRect(catR.X + catR.Width + colGap, bodyY, r.Width - pad * 2f - catW - colGap, bodyH);

        DrawCategoriesRail(canvas, player, catR, s);
        DrawBuildingGrid(canvas, player, gridR, s);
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

        // Interactive text field area.
        var fieldR = new UiRect(r.X + 26f * s, r.Y, r.Width - 30f * s - (hasText ? clearSize + 6f * s : 0f), r.Height);
        var (hov, _, clicked, _, _) = canvas.Input.Interact(IdSearchBox, fieldR, null, focusable: true);
        if (clicked && !editing) canvas.Input.BeginEdit(IdSearchBox, player.Build.Search.Filter.Query);
        if (hov && !editing) canvas.Renderer.Rect(fieldR, t.Main with { W = 0.05f }, 4f * s);

        float px = 12.5f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.PushClip(fieldR);
        if (editing)
        {
            float w = canvas.Renderer.DrawText(query, fieldR.X + 2f * s, textY, px, t.PaperLight);
            if (((int)(canvas.Motion.Time * 2f) & 1) == 0)
                canvas.Renderer.Rect(new UiRect(fieldR.X + 2f * s + w + 1f * s, textY, 1.5f * s, canvas.Renderer.LineHeight(px)), t.PaperLight);
        }
        else if (hasText)
        {
            string fitted = canvas.Renderer.FitText(query, fieldR.Width - 4f * s, px);
            canvas.Renderer.DrawText(fitted, fieldR.X + 2f * s, textY, px, t.PaperLight);
        }
        else
        {
            string hint = canvas.Renderer.FitText(Loc.Tr("Search buildings"), fieldR.Width - 4f * s, px);
            canvas.Renderer.DrawText(hint, fieldR.X + 2f * s, textY, px, t.GreyedBright);
        }
        canvas.Renderer.PopClip();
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
        float pad = 4f * s;
        float rowH = 24f * s;
        float contentH = categories.Count * rowH + pad * 2f;
        float scroll = canvas.Input.Scroll(IdCatScroll, r, contentH, stepPx: rowH * 2f);

        var clipR = new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
        canvas.Renderer.PushClip(clipR);

        float scrollTrackW = contentH > r.Height ? 6f * s : 0f;
        float rowW = r.Width - pad * 2f - scrollTrackW;
        float px = 12f * s;
        float lh = canvas.Renderer.LineHeight(px);

        for (int i = 0; i < categories.Count; i++)
        {
            float ry = r.Y + pad + i * rowH - scroll;
            if (ry + rowH < r.Y || ry > r.Y + r.Height) continue;

            string cat = categories[i];
            bool selected = string.Equals(cat, current, StringComparison.Ordinal);
            var rowR = new UiRect(r.X + pad, ry, rowW, rowH - 2f * s);
            var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7200u, i), rowR, null, focusable: false);

            if (selected)
            {
                canvas.Renderer.GradientRect(rowR, t.Brass with { W = 0.42f }, t.Brass with { W = 0.16f }, 4f * s);
                canvas.Renderer.Rect(rowR, Vector4.Zero, 4f * s, t.BrassLight with { W = 0.45f }, 1f * s);
                canvas.Renderer.Rect(new UiRect(rowR.X, rowR.Y + 3f * s, 2.5f * s, rowR.Height - 6f * s), t.BrassLight, 1.2f * s);
            }
            else if (hov)
            {
                canvas.Renderer.Rect(rowR, t.Main with { W = 0.10f }, 4f * s);
            }

            string shown = player.Build.ShownCategory(cat);
            string fitted = canvas.Renderer.FitText(shown, rowW - 14f * s, px);
            canvas.Renderer.DrawText(fitted, rowR.X + 9f * s, rowR.Y + (rowR.Height - lh) * 0.5f, px,
                selected || hov ? t.PaperLight : t.Main);

            if (clicked) player.Build.SelectCategory(cat);
        }

        canvas.Renderer.PopClip();
        DrawScrollbar(canvas, r, scroll, contentH, s);
    }

    /// <summary>
    /// Draws the 4-column scrollable Building/Furniture icon tile grid inside a recessed well.
    /// </summary>
    void DrawBuildingGrid(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        var groups = player.Build.BuildGroups();
        if (groups.Count == 0)
        {
            string empty = player.Build.CurrentCategory() is null ? Loc.Tr("Categories") : Loc.Tr("Nothing");
            canvas.DrawCenteredText(empty, r, 12.5f * s, t.GreyedBright);
            return;
        }

        int selectedIdx = player.Build.CurrentGroupIndex;
        float pad = 6f * s;
        float gap = 6f * s;
        float scrollReserve = 8f * s;
        float tileW = (r.Width - pad * 2f - scrollReserve - gap * (GridColumns - 1)) / GridColumns;
        float tileH = tileW + 10f * s;

        int rows = (groups.Count + GridColumns - 1) / GridColumns;
        float contentH = pad * 2f + rows * tileH + Math.Max(0, rows - 1) * gap;
        float scroll = canvas.Input.Scroll(IdGridScroll, r, contentH, stepPx: tileH * 0.85f);

        var clipR = new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
        canvas.Renderer.PushClip(clipR);

        float labelPx = 10.5f * s;
        float labelH = canvas.Renderer.LineHeight(labelPx);
        float badgePx = 9f * s;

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
            canvas.Renderer.GradientRect(tileR, bgTop, bgBot, 5f * s);
            canvas.Renderer.Rect(tileR, Vector4.Zero, 5f * s, rim, (selected ? 1.4f : 1f) * s);

            // Building/furniture icon centered in the upper square of the tile.
            float iconSize = MathF.Min(tileW - 14f * s, tileH - labelH - 12f * s);
            var iconR = new UiRect(tx + (tileW - iconSize) * 0.5f, ty + 5f * s, iconSize, iconSize);
            var previewMember = selected && player.Build.CurrentBuilding() is { } cur ? cur : group.Default;
            DrawBuildingIcon(canvas, player, previewMember, iconR, s);

            // Variant count pill in top-right when group has multiple variants.
            if (group.Members.Count > 1)
            {
                string badge = "x" + group.Members.Count.ToString(CultureInfo.InvariantCulture);
                float bw = MathF.Max(19f * s, canvas.Renderer.MeasureText(badge, badgePx) + 7f * s);
                float bh = 14f * s;
                var badgeR = new UiRect(tileR.X + tileR.Width - bw - 3f * s, tileR.Y + 3f * s, bw, bh);
                canvas.Renderer.Rect(badgeR, UiTokens.Rgba(16, 13, 11, 0.90f), 3f * s, t.BrassLight with { W = 0.45f }, 0.9f * s);
                canvas.DrawCenteredText(badge, badgeR, badgePx, t.BrassLight);
            }

            // Fitted 1-line label along tile bottom.
            string fitted = canvas.Renderer.FitText(shownName, tileW - 8f * s, labelPx);
            var lblR = new UiRect(tx + 4f * s, tileR.Y + tileR.Height - labelH - 4f * s, tileW - 8f * s, labelH);
            canvas.DrawCenteredText(fitted, lblR, labelPx, selected || hov ? t.PaperLight : t.Main);

            if (clicked) player.Build.SelectGroup(i);
        }

        canvas.Renderer.PopClip();
        DrawScrollbar(canvas, r, scroll, contentH, s);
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
        if (interactive) canvas.Input.RegisterOverlayHitArea(r);
        canvas.Plate(r, canvas.Tokens.RadiusCard, tileOffset: new Vector2(-210f, -60f));

        float pad = 12f * s;
        float innerW = r.Width - pad * 2f;
        float y = r.Y + pad;

        // Header: building name + optional variant stepper (< 2 / 3 >).
        var group = player.Build.CurrentGroup();
        bool hasVariants = group is { Members.Count: > 1 };
        float stepperW = hasVariants ? 88f * s : 0f;
        float titlePx = 16f * s;
        float headH = 24f * s;
        string shownName = ShownText.Record(building.Id, building.Name);
        string fittedTitle = canvas.Renderer.FitText(shownName, innerW - stepperW - (hasVariants ? 6f * s : 0f), titlePx);
        canvas.Renderer.DrawText(fittedTitle, r.X + pad, y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f, titlePx, t.PaperLight);

        if (hasVariants && group is not null)
        {
            int idx = Math.Max(0, group.Members.ToList().IndexOf(building)) + 1;
            DrawVariantStepper(canvas, player, new UiRect(r.X + r.Width - pad - stepperW, y, stepperW, headH), idx, group.Members.Count, s);
        }

        y += headH + 8f * s;
        canvas.Rule(r.X + pad, y, innerW, soft: true);
        y += 8f * s;

        // Recessed Materials & Stats well (with tiny 20x20 material item icons).
        float matRowH = 24f * s;
        int matCount = Math.Max(1, building.Materials.Count);
        float timeRowH = 22f * s;
        float statsPad = 8f * s;
        float statsH = statsPad * 2f + matCount * matRowH + timeRowH + 4f * s;
        float maxStatsH = (r.Y + r.Height - y - pad) * 0.56f;
        statsH = MathF.Min(statsH, maxStatsH);

        var statsR = new UiRect(r.X + pad, y, innerW, statsH);
        DrawMaterialsAndStats(canvas, player, building, statsR, s);
        y = statsR.Y + statsR.Height + 8f * s;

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
    /// Draws each material requirement with its tiny 20x20 item icon alongside estimated build time.
    /// </summary>
    static void DrawMaterialsAndStats(KitCanvas canvas, PlayerInterface player, BuildingBuildData building, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        float pad = 8f * s;
        float rowH = 24f * s;
        float iconSize = 20f * s;
        float px = 12f * s;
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
                var iconR = new UiRect(r.X + pad, y + (rowH - iconSize) * 0.5f, iconSize, iconSize);
                DrawTinyMaterialIcon(canvas, player, mat.Item, iconR, s);

                string qty = "x" + mat.Required.ToString("0.##", CultureInfo.InvariantCulture);
                float qtyW = canvas.Renderer.MeasureText(qty, px) + 8f * s;
                string itemName = host is not null ? host.ShownName(mat.Item) : mat.Item;
                float nameMaxW = MathF.Max(20f * s, r.Width - pad * 2f - iconSize - 8f * s - qtyW);
                string fittedName = canvas.Renderer.FitText(itemName, nameMaxW, px);

                canvas.Renderer.DrawText(fittedName, iconR.X + iconR.Width + 7f * s, y + (rowH - lh) * 0.5f, px, t.Main);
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
        var lines = canvas.Renderer.WrapText(description, r.Width - pad * 2f - 6f * s, px);
        float contentH = lines.Count * lineH + pad * 2f;
        float scroll = canvas.Input.Scroll(IdDescScroll, r, contentH, stepPx: lineH * 2f);

        canvas.Renderer.PushClip(new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f));
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = r.Y + pad + i * lineH - scroll;
            if (ly + lineH < r.Y || ly > r.Y + r.Height) continue;
            canvas.Renderer.DrawText(lines[i], r.X + pad, ly, px, t.Main);
        }
        canvas.Renderer.PopClip();
        DrawScrollbar(canvas, r, scroll, contentH, s);
    }

    #endregion

    #region Bottom-Right Actions Plate

    /// <summary>
    /// Draws the compact bottom-right Actions plate: Floor stepper, Precision toggle, parchment Confirm button, Undo, Close, and 1-line hint.
    /// </summary>
    void DrawActionsPlate(KitCanvas canvas, PlayerInterface player, UiRect r, float s, bool interactive)
    {
        var t = canvas.Tokens;
        if (interactive) canvas.Input.RegisterOverlayHitArea(r);
        canvas.Plate(r, t.RadiusCard, tileOffset: new Vector2(-120f, -220f));

        float pad = 11f * s;
        float innerW = r.Width - pad * 2f;
        float x = r.X + pad;
        float y = r.Y + pad;

        // Row 1: Floor stepper (left) + Precision toggle (right).
        float row1H = 29f * s;
        float floorW = 128f * s;
        DrawFloorStepper(canvas, player, new UiRect(x, y, floorW, row1H), s);

        float precX = x + floorW + 8f * s;
        var precR = new UiRect(precX, y, innerW - floorW - 8f * s, row1H);
        bool precOn = player.Build.Gizmo.IsPrecision(player.SlowModifier);
        if (DrawPrecisionToggle(canvas, precR, precOn, s))
            player.Build.Gizmo.PrecisionToggled = !player.Build.Gizmo.PrecisionToggled;

        y += row1H + 8f * s;

        // Row 2: Single worn-parchment primary CONFIRM button with queued count badge.
        float cfmH = 40f * s;
        var cfmR = new UiRect(x, y, innerW, cfmH);
        int queueCount = interactive ? player.Build.BuildQueue.Count : _lastQueueCount;
        bool canConfirm = queueCount > 0 || player.LevelEditorPanel.LevelBuild;
        string confirmLabel = queueCount > 0
            ? $"{Loc.Tr("Confirm")}  ({queueCount.ToString(CultureInfo.InvariantCulture)})"
            : Loc.Tr("Confirm");
        if (canvas.PaperButton(IdConfirm, cfmR, confirmLabel, disabled: !canConfirm, fontSize: 14.5f, uppercase: true))
            player.Build.BuildConfirm();

        y += cfmH + 8f * s;

        // Row 3: Forged UNDO + CLOSE buttons.
        float secH = 31f * s;
        float halfW = (innerW - 8f * s) * 0.5f;
        bool canUndo = queueCount > 0 || player.Build.WallLine is not null;
        if (canvas.ForgedButton(IdUndo, new UiRect(x, y, halfW, secH), Loc.Tr("Undo"), disabled: !canUndo, fontSize: 12f, uppercase: true))
            player.Build.BuildUndo();
        if (canvas.ForgedButton(IdClose, new UiRect(x + halfW + 8f * s, y, halfW, secH), Loc.Tr("Close"), fontSize: 12f, uppercase: true))
            player.Build.SetBuildMode(false);

        y += secH + 9f * s;
        canvas.Rule(x, y, innerW, soft: true);

        // Row 4: Compact 1-line controls hint.
        var hintR = new UiRect(x, y + 3f * s, innerW, r.Y + r.Height - y - 5f * s);
        string hint = canvas.Renderer.FitText(Loc.Tr("< > Rotate  |  + - Height  |  [ ] Slope  |  RMB Clear"), innerW, 10f * s);
        canvas.DrawCenteredText(hint, hintR, 10f * s, t.GreyedBright);
    }

    /// <summary>
    /// Draws the Floor stepper matching <see cref="CommandDock"/> (arrows plus left/right click on the readout).
    /// </summary>
    static void DrawFloorStepper(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);

        float btnW = 24f * s;
        var dnR = new UiRect(r.X + 3f * s, r.Y + 3f * s, btnW, r.Height - 6f * s);
        var upR = new UiRect(r.X + r.Width - btnW - 3f * s, r.Y + 3f * s, btnW, r.Height - 6f * s);
        var midR = new UiRect(dnR.X + dnR.Width + 2f * s, r.Y, upR.X - (dnR.X + dnR.Width) - 4f * s, r.Height);

        if (canvas.ForgedButton(IdFloorDown, dnR, "-", fontSize: 12f)) player.Floor?.Step(-1);
        if (canvas.ForgedButton(IdFloorUp, upR, "+", fontSize: 12f)) player.Floor?.Step(1);

        var (hov, _, clicked, _, rClicked) = canvas.Input.Interact(IdFloorLabel, midR, null, focusable: false);
        int floor = player.Floor?.Get() ?? 0;
        canvas.DrawCenteredText(Loc.Tr("Floor {1}", floor), midR, 12f * s, hov ? t.PaperLight : t.Main);
        if (clicked) player.Floor?.Step(1);
        else if (rClicked) player.Floor?.Step(-1);
    }

    /// <summary>
    /// Draws the Precision mode toggle button (lights up in brass when toggled on or Shift is held).
    /// </summary>
    static bool DrawPrecisionToggle(KitCanvas canvas, UiRect r, bool active, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(IdPrecision, r, selected: active, danger: false, disabled: false,
            tooltip: null);

        float dotR = 3f * s;
        float dotX = drawR.X + 10f * s;
        float dotY = drawR.Y + drawR.Height * 0.5f;
        canvas.Renderer.Rect(new UiRect(dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f),
            active ? t.BrassLight : t.GreyedBright with { W = 0.45f }, dotR);

        // SHIFT key chip on right.
        float chipW = 34f * s, chipH = 16f * s;
        var chipR = new UiRect(drawR.X + drawR.Width - chipW - 6f * s, drawR.Y + (drawR.Height - chipH) * 0.5f, chipW, chipH);
        canvas.Renderer.Rect(chipR, t.WellFill, 3f * s, active ? t.BrassLight with { W = 0.45f } : t.PlateRimSoft, 0.9f * s);
        canvas.DrawCenteredText("SHIFT", chipR, 8.5f * s, active ? t.BrassLight : t.GreyedBright);

        float lblX = dotX + dotR + 6f * s;
        float lblW = MathF.Max(10f, chipR.X - lblX - 4f * s);
        float px = 11f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr("Precision"), lblW, px, uppercase: true);
        canvas.Renderer.DrawText(lbl, lblX, drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            active || hovered ? t.PaperLight : textCol, letterSpacing: 0.4f * s, uppercase: true);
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

    #endregion

    #region World Gizmo & Floating Delete X

    /// <summary>
    /// Draws floating delete X buttons next to every queued ghost and next to the selected/hovered already-placed player furniture piece.
    /// </summary>
    static void DrawWorldFloatingDeletes(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s, bool pointerOverPlates)
    {
        var build = player.Build;
        var gizmo = build.Gizmo;
        if (gizmo.Dragging) return;

        var camRight = CameraRight(player);
        float btnSize = 24f * s;

        // Queued ghosts: each gets its own floating X button so any individual ghost can be deleted directly.
        for (int i = 0; i < build.BuildQueue.Count; i++)
        {
            var q = build.BuildQueue[i];
            var anchor = gizmo.DeleteAnchor(q.Position, build.BoundsSizeOf(q.Building), camRight);
            if (DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x7400u, i), anchor, btnSize, viewportW, viewportH, s, pointerOverPlates))
            {
                gizmo.DeleteQueued(build, i);
                return;
            }
        }

        // Selected already-placed player furniture piece gets a floating X button.
        if (gizmo.SelectedSiteId is { } selId && gizmo.FindSite(selId) is { } selSite && build.DataOf(selSite.Record) is { } selData)
        {
            var anchor = gizmo.DeleteAnchor(selSite.Position, build.BoundsSizeOf(selData), camRight);
            if (DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x74F0u), anchor, btnSize, viewportW, viewportH, s, pointerOverPlates))
            {
                gizmo.DeleteFurniture(build, selId);
                return;
            }
        }

        // Hovered movable furniture piece also shows a floating X button for quick deletion.
        if (gizmo.HoveredSiteId is { } hovId && hovId != gizmo.SelectedSiteId
            && gizmo.FindSite(hovId) is { } hovSite && build.DataOf(hovSite.Record) is { } hovData)
        {
            var anchor = gizmo.DeleteAnchor(hovSite.Position, build.BoundsSizeOf(hovData), camRight);
            if (DrawDeleteButtonAt(canvas, player, KitMotion.Id(0x74F1u), anchor, btnSize, viewportW, viewportH, s, pointerOverPlates))
                gizmo.DeleteFurniture(build, hovId);
        }
    }

    /// <summary>
    /// Projects one world anchor to screen space and draws an interactive floating X button; returns true on click.
    /// </summary>
    static bool DrawDeleteButtonAt(KitCanvas canvas, PlayerInterface player, ulong id, Vector3 worldAnchor, float size,
        float viewportW, float viewportH, float s, bool pointerOverPlates)
    {
        if (player.Project(worldAnchor) is not { } screen) return false;
        if (screen.X < -size || screen.X > viewportW + size || screen.Y < -size || screen.Y > viewportH + size) return false;

        var rect = new UiRect(screen.X - size * 0.5f, screen.Y - size * 0.5f, size, size);
        canvas.Input.RegisterOverlayHitArea(rect);

        var t = canvas.Tokens;
        var (hov, _, clicked, _, _) = pointerOverPlates
            ? (false, false, false, false, false)
            : canvas.Input.Interact(id, rect, null, focusable: false);

        var fill = hov ? UiTokens.Hex(0x361814, 0.96f) : t.Plate with { W = 0.94f };
        var border = hov ? t.BadBright : t.PlateRim with { W = 0.50f };
        var cross = hov ? UiTokens.Hex(0xf2907e) : t.PaperLight;

        canvas.Renderer.Shadow(rect, 5f * s, 5f * s, 2f * s, t.Shadow with { W = 0.45f });
        canvas.Renderer.Rect(rect, fill, 5f * s, border, 1.3f * s);
        DrawCrossGlyph(canvas.Renderer, rect, 4.5f * s, 1.8f * s, cross);
        return clicked;
    }

    /// <summary>
    /// Projects and draws the 3D X/Y/Z arrow translation gizmo on the currently selected queued ghost or placed furniture piece.
    /// </summary>
    void DrawWorldGizmo(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s, bool pointerOverPlates)
    {
        var build = player.Build;
        var gizmo = build.Gizmo;
        if (gizmo.TargetInfo(build) is not { } info)
        {
            gizmo.HoveredAxis = GizmoAxis.None;
            return;
        }

        // Lift gizmo origin slightly into the visual center of the item.
        var origin3 = info.Position + new Vector3(0f, MathF.Max(3f, info.BoundsSize.Y * 0.35f), 0f);
        if (player.Project(origin3) is not { } origin2) return;
        if (origin2.X < -120f || origin2.X > viewportW + 120f || origin2.Y < -120f || origin2.Y > viewportH + 120f) return;

        float dist = MathF.Max(15f, Vector3.Distance(player.Eye, origin3));
        float worldLen = Math.Clamp(dist * 0.14f, 6f, 65f);

        ReadOnlySpan<(GizmoAxis Axis, Vector3 Dir, string Label, Vector4 BaseCol, Vector4 HotCol)> specs =
        [
            (GizmoAxis.X, Vector3.UnitX, "X", AxisXCol, AxisXHot),
            (GizmoAxis.Y, Vector3.UnitY, "Y", AxisYCol, AxisYHot),
            (GizmoAxis.Z, Vector3.UnitZ, "Z", AxisZCol, AxisZHot),
        ];

        for (int i = 0; i < 3; i++)
        {
            var tip = player.Project(origin3 + specs[i].Dir * worldLen) ?? origin2;
            // Clamp very long/short projected arrows into a comfortable interactive screen length.
            var delta = tip - origin2;
            float len = delta.Length();
            if (len > 1f) tip = origin2 + delta * (Math.Clamp(len, 38f * s, 82f * s) / len);
            _gizmoAxes[i] = (specs[i].Axis, origin2, tip);
        }

        _gizmoVisible = true;
        gizmo.HoveredAxis = !pointerOverPlates && !gizmo.Dragging ? HitTestGizmo(canvas.Input.Pointer) : gizmo.ActiveAxis;

        // Draw dark casing first so the 3 coloured arrows read crisply over desert sand and stone.
        for (int i = 0; i < 3; i++)
            canvas.Renderer.Line(_gizmoAxes[i].Start, _gizmoAxes[i].End, 5.5f * s, GizmoCasing);

        // Draw each arrow shaft, filled arrowhead triangle, and X/Y/Z label.
        float headLen = 12f * s;
        float headHalfW = 5.5f * s;
        float lblPx = 11f * s;
        for (int i = 0; i < 3; i++)
        {
            var (axis, a, b) = _gizmoAxes[i];
            bool hot = gizmo.ActiveAxis == axis || (!gizmo.Dragging && gizmo.HoveredAxis == axis);
            var col = hot ? specs[i].HotCol : specs[i].BaseCol;
            var d = b - a;
            float len = d.Length();
            if (len < 6f) continue;

            var u = d / len;
            var n = new Vector2(-u.Y, u.X);
            var shaftEnd = b - u * (headLen * 0.75f);

            canvas.Renderer.Line(a, shaftEnd, (hot ? 3.5f : 2.8f) * s, col);
            canvas.Renderer.Triangle(b + u * (2f * s), b - u * headLen + n * headHalfW, b - u * headLen - n * headHalfW, col);

            var lblPos = b + u * (11f * s);
            float lw = canvas.Renderer.MeasureText(specs[i].Label, lblPx);
            float lh = canvas.Renderer.LineHeight(lblPx);
            canvas.Renderer.DrawText(specs[i].Label, lblPos.X - lw * 0.5f + 1f, lblPos.Y - lh * 0.5f + 1f, lblPx, GizmoCasing);
            canvas.Renderer.DrawText(specs[i].Label, lblPos.X - lw * 0.5f, lblPos.Y - lh * 0.5f, lblPx, col);
        }

        // Center pivot handle.
        float pivotR = 5.5f * s;
        canvas.Renderer.Rect(new UiRect(origin2.X - pivotR, origin2.Y - pivotR, pivotR * 2f, pivotR * 2f),
            canvas.Tokens.PaperLight, pivotR, GizmoCasing, 1.8f * s);

        // Precision readout pill beside gizmo while precision dragging.
        if (gizmo.Dragging && gizmo.IsPrecision(player.SlowModifier))
        {
            string pillText = Loc.Tr("Precision") + "  0.1m";
            float pPx = 10.5f * s;
            float pw = canvas.Renderer.MeasureText(pillText, pPx) + 18f * s;
            float ph = 22f * s;
            var pillR = new UiRect(origin2.X - pw - 16f * s, origin2.Y - 46f * s, pw, ph);
            canvas.Plate(pillR, 5f);
            canvas.Renderer.Rect(pillR, Vector4.Zero, 5f * s, canvas.Tokens.BrassLight with { W = 0.55f }, 1f * s);
            canvas.DrawCenteredText(pillText, pillR, pPx, canvas.Tokens.PaperLight);
        }
    }

    /// <summary>
    /// Returns the projected gizmo axis closest to <paramref name="mouse"/> within <see cref="_gizmoHitRadius"/>, or <see cref="GizmoAxis.None"/>.
    /// </summary>
    GizmoAxis HitTestGizmo(Vector2 mouse)
    {
        if (!_gizmoVisible) return GizmoAxis.None;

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

        return best;
    }

    #endregion

    #region Icon & Drawing Helpers

    /// <summary>
    /// Draws a building or furniture icon inside <paramref name="r"/> using <see cref="UiPainter.TryGetIconSampled"/>.
    /// </summary>
    static void DrawBuildingIcon(KitCanvas canvas, PlayerInterface player, BuildingBuildData building, UiRect r, float s)
    {
        if (player.Build.Services is not { } host || player.UiPainter is not { } painter) return;

        string? file = host.IconFile(building.Id);
        string? rendered = file is null ? UiPainter.RenderedBuildingIconTexture(building.Id) : null;
        if (painter.TryGetIconSampled(file, rendered) is { } tex)
        {
            canvas.Renderer.Texture(tex.Sampled, r, new Vector4(0f, 0f, 1f, 1f), Vector4.One, radius: 4f * s, flipV: tex.FlipV);
        }
        else
        {
            // Subtle recessed placeholder while async decode or offscreen render finishes.
            canvas.Renderer.Rect(r, canvas.Tokens.WellFill, 4f * s, canvas.Tokens.PlateRimSoft, 0.8f * s);
        }
    }

    /// <summary>
    /// Draws a tiny item icon for a construction material (e.g. Building Materials, Iron Plates, Fabrics) inside <paramref name="r"/>.
    /// </summary>
    static void DrawTinyMaterialIcon(KitCanvas canvas, PlayerInterface player, string itemId, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Renderer.Rect(r, UiTokens.Rgba(16, 13, 11, 0.92f), 3f * s, t.PlateRimSoft, 0.9f * s);
        if (player.UiPainter is not { } painter || player.ItemCells.ItemIcons?.Choose(itemId, "") is not { } choice) return;

        string? file = choice.Source == ItemIconSource.File ? choice.File : null;
        string? rendered = choice.Source == ItemIconSource.Render ? UiPainter.RenderedIconTexture(itemId, "", choice.Colour) : null;
        if (painter.TryGetIconSampled(file, rendered) is { } tex)
        {
            var inset = new UiRect(r.X + 1f * s, r.Y + 1f * s, r.Width - 2f * s, r.Height - 2f * s);
            canvas.Renderer.Texture(tex.Sampled, inset, new Vector4(0f, 0f, 1f, 1f), Vector4.One, radius: 2f * s, flipV: tex.FlipV);
        }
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
    /// Draws a slim scrollbar thumb along the right edge of a scrollable well when <paramref name="contentH"/> exceeds the well height.
    /// </summary>
    static void DrawScrollbar(KitCanvas canvas, UiRect r, float scroll, float contentH, float s)
    {
        if (contentH <= r.Height + 1f) return;

        float trackPad = 5f * s;
        float trackH = r.Height - trackPad * 2f;
        float trackW = 3f * s;
        float trackX = r.X + r.Width - trackW - 3f * s;
        float thumbH = MathF.Max(18f * s, trackH * (r.Height / contentH));
        float maxScroll = MathF.Max(1f, contentH - r.Height);
        float thumbY = r.Y + trackPad + (trackH - thumbH) * (scroll / maxScroll);

        canvas.Renderer.Rect(new UiRect(trackX, r.Y + trackPad, trackW, trackH), canvas.Tokens.Main with { W = 0.08f }, trackW * 0.5f);
        canvas.Renderer.Rect(new UiRect(trackX, thumbY, trackW, thumbH), canvas.Tokens.PlateRim with { W = 0.45f }, trackW * 0.5f);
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
