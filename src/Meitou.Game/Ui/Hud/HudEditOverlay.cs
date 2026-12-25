using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Modding;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Interactive In-Game HUD Edit Mode overlay.
/// Renders brass snap guides (16px margins on all 4 edges, screen center, sibling dock alignment), draggable dock frames for every
/// built-in and mod-registered dock, window-style edge/corner resizing for resizable docks, modular per-dock customization option chips
/// with hover tooltips, Show/Hide and Scale (<c>75%..150%</c>) controls (and Opacity where a dock has one), and a floating action bar that
/// moves between the top and the bottom out of a dragged or resized dock's way.
/// </summary>
internal sealed class HudEditOverlay
{
    #region Types & Fields

    /// <summary>
    /// Live dock entry registered for editing during the current frame; a <c>Resizable</c> one with <c>ResizeWidth</c> false resizes in
    /// height only, by its top and bottom edges.
    /// </summary>
    public readonly record struct EditableDock(
        string Id,
        string Label,
        UiRect Bounds,
        HudDockPlacement Placement,
        IReadOnlyList<MeitouDockOption>? Options = null,
        bool Resizable = false,
        float MinWidth = 120f,
        float MaxWidth = 1280f,
        float MinHeight = 72f,
        float MaxHeight = 420f,
        bool HasOpacity = false,
        bool ResizeWidth = true);

    /// <summary>
    /// Active resize handle edges for window-like resizing.
    /// </summary>
    [Flags]
    enum ResizeEdge
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
    }

    /// <summary>
    /// Built-in preset names cycled by the Preset button.
    /// </summary>
    static readonly string[] Presets = ["Default", "Compact", "Ultrawide Centered"];

    /// <summary>
    /// Whether HUD Edit Mode is currently open.
    /// </summary>
    public bool Active { get; private set; }

    /// <summary>
    /// Whether HUD Edit Mode is currently previewing and editing Build Mode plates instead of regular Play Mode docks.
    /// </summary>
    public bool EditBuildMode { get; set; }

    /// <summary>
    /// Whether magnetic snapping to margins, screen center, and sibling docks is enabled.
    /// </summary>
    public bool SnapEnabled { get; set; } = true;

    /// <summary>
    /// Whether the control bar sits at the screen's bottom, where it moved out of a dragged or resized dock's way (<see cref="PlaceControlBar"/>).
    /// </summary>
    bool _barAtBottom;

    /// <summary>
    /// Snapshot of the layout before editing started (restored on Cancel).
    /// </summary>
    HudLayoutConfig? _backup;

    /// <summary>
    /// Dock currently being dragged (null if none).
    /// </summary>
    string? _draggingDockId;

    /// <summary>
    /// Pointer position at drag start.
    /// </summary>
    Vector2 _dragStartMouse;

    /// <summary>
    /// Screen-space top-left position of the dock at drag start.
    /// </summary>
    Vector2 _dragStartScreen;

    /// <summary>
    /// Dock currently being resized (null if none).
    /// </summary>
    string? _resizingDockId;

    /// <summary>
    /// Active resize edge/corner flags.
    /// </summary>
    ResizeEdge _resizeEdge;

    /// <summary>
    /// Pointer position at resize start.
    /// </summary>
    Vector2 _resizeStartMouse;

    /// <summary>
    /// Screen-space rectangle of the dock at resize start.
    /// </summary>
    UiRect _resizeStartRect;

    /// <summary>
    /// Currently selected dock ID in edit mode.
    /// </summary>
    string? _selectedDockId;

    /// <summary>
    /// Active snapped X guide line coordinate (null when not snapped horizontally).
    /// </summary>
    float? _activeSnapX;

    /// <summary>
    /// Active snapped Y guide line coordinate (null when not snapped vertically).
    /// </summary>
    float? _activeSnapY;

    /// <summary>
    /// Reusable filtered list of visible dock options (zero per-frame allocation).
    /// </summary>
    readonly List<MeitouDockOption> _visibleOptions = new(8);

    /// <summary>
    /// Callback invoked when the user clicks Save.
    /// </summary>
    Action? _onSave;

    /// <summary>
    /// Callback invoked when the user clicks Cancel or presses Escape.
    /// </summary>
    Action? _onCancel;

    #endregion

    #region Lifecycle

    /// <summary>
    /// Enters HUD Edit Mode, backing up <paramref name="layout"/> for cancellation.
    /// </summary>
    public void Open(HudLayoutConfig layout, Action onSave, Action onCancel, bool initialBuildMode = false)
    {
        _backup = layout.Clone();
        _onSave = onSave;
        _onCancel = onCancel;
        _draggingDockId = null;
        _resizingDockId = null;
        _resizeEdge = ResizeEdge.None;
        _barAtBottom = false;
        EditBuildMode = initialBuildMode;
        _selectedDockId = initialBuildMode ? HudLayoutConfig.BuildSelectorId : HudLayoutConfig.LeftInspectorId;
        Active = true;
    }

    /// <summary>
    /// Closes HUD Edit Mode without saving, restoring the backup into <paramref name="layout"/>.
    /// </summary>
    public void Cancel(HudLayoutConfig layout)
    {
        if (!Active) return;
        if (_backup is not null)
        {
            layout.Preset = _backup.Preset;
            layout.Docks.Clear();
            foreach (var (k, v) in _backup.Docks) layout.Docks[k] = v.Clone();
        }

        Active = false;
        _draggingDockId = null;
        _resizingDockId = null;
        _resizeEdge = ResizeEdge.None;
        _onCancel?.Invoke();
    }

    /// <summary>
    /// Commits changes and exits HUD Edit Mode.
    /// </summary>
    public void Save()
    {
        if (!Active) return;
        Active = false;
        _draggingDockId = null;
        _resizingDockId = null;
        _resizeEdge = ResizeEdge.None;
        _backup = null;
        _onSave?.Invoke();
    }

    #endregion

    #region Drawing & Interaction

    /// <summary>
    /// How near (logical px) the pointer comes to the control bar before it moves to the other edge (<see cref="PlaceControlBar"/>).
    /// </summary>
    const float BarDodgeMargin = 24f;

    /// <summary>
    /// A header pill row's height and the second (opacity) row's offset below the first, in logical px.
    /// </summary>
    const float PillRowHeight = 26f, PillSecondRowOffset = 22f;

    /// <summary>
    /// The logical width of a percentage stepper (<c>-</c>, readout, <c>+</c>) with its trailing gap (<see cref="DrawPercentStepper"/>).
    /// </summary>
    const float StepperWidth = 80f;

    /// <summary>
    /// Draws the interactive HUD Edit Mode overlay, guides, dock frames, modular dock option bars, control bar, and live tooltip.
    /// </summary>
    public void Draw(KitCanvas canvas, HudLayoutConfig layout, IReadOnlyList<EditableDock> docks,
        float viewportW, float viewportH, float baseScale)
    {
        if (!Active) return;

        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;
        _activeSnapX = null;
        _activeSnapY = null;

        // Subtle dim wash over the world
        canvas.Renderer.Rect(new UiRect(0, 0, viewportW, viewportH), UiTokens.Rgba(6, 5, 4, 0.34f));

        // Brass snap guides (16px margins on all 4 edges, screen center, flush horizon)
        if (SnapEnabled) DrawSnapGuides(canvas, docks, viewportW, viewportH, baseScale);

        var barR = PlaceControlBar(canvas, viewportW, viewportH, baseScale);
        DrawDockHandles(canvas, docks, barR, viewportW, viewportH, baseScale);

        // Bright active snap lines while dragging or resizing
        DrawActiveSnapLines(canvas, viewportW, viewportH);

        // Floating control bar
        DrawControlBar(canvas, layout, barR, baseScale);

        // Live crisp tooltip on top of everything in edit mode
        if (canvas.Input.HoveredTooltip is { Length: > 0 } tip)
            DrawEditTooltip(canvas, tip, canvas.Input.Pointer, viewportW, viewportH, baseScale);

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// The control bar's rectangle this frame. It holds still at the top or the bottom to be clicked, and moves to the other edge only when the
    /// pointer nears it dragging or resizing a dock, out of that dock's way.
    /// </summary>
    UiRect PlaceControlBar(KitCanvas canvas, float viewportW, float viewportH, float s)
    {
        var barR = ComputeControlBarRect(viewportW, viewportH, s, _barAtBottom);
        bool editingDock = _draggingDockId is not null || _resizingDockId is not null;
        if (!editingDock) return barR;

        float margin = BarDodgeMargin * s;
        var near = new UiRect(barR.X - margin, barR.Y - margin, barR.Width + margin * 2f, barR.Height + margin * 2f);
        if (!near.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)) return barR;

        _barAtBottom = !_barAtBottom;
        return ComputeControlBarRect(viewportW, viewportH, s, _barAtBottom);
    }

    /// <summary>
    /// Draws 16px margin guides on all 4 edges, vertical center guide, and flush horizon guide aligned to left inspector.
    /// </summary>
    static void DrawSnapGuides(KitCanvas canvas, IReadOnlyList<EditableDock> docks, float viewportW, float viewportH, float s)
    {
        var guideCol = canvas.Tokens.BrassLight with { W = 0.28f };
        float m = 16f * s;
        canvas.Renderer.Rect(new UiRect(m, 0, 1f, viewportH), guideCol);
        canvas.Renderer.Rect(new UiRect(viewportW - m, 0, 1f, viewportH), guideCol);
        canvas.Renderer.Rect(new UiRect(0, m, viewportW, 1f), guideCol);
        canvas.Renderer.Rect(new UiRect(0, viewportH - m, viewportW, 1f), guideCol);
        canvas.Renderer.Rect(new UiRect(viewportW * 0.5f, 0, 1f, viewportH), canvas.Tokens.BrassLight with { W = 0.20f });

        for (int i = 0; i < docks.Count; i++)
        {
            if (docks[i].Id == HudLayoutConfig.LeftInspectorId && docks[i].Bounds.Height > 0)
            {
                canvas.Renderer.Rect(new UiRect(0, docks[i].Bounds.Y, viewportW, 1f), canvas.Tokens.BrassLight with { W = 0.24f });
                break;
            }
        }
    }

    /// <summary>
    /// Highlights active snapped horizontal/vertical axes while a dock is being dragged or resized.
    /// </summary>
    void DrawActiveSnapLines(KitCanvas canvas, float viewportW, float viewportH)
    {
        var activeCol = UiTokens.Hex(0xe8d5a8, 0.72f);
        if (_activeSnapX is { } sx) canvas.Renderer.Rect(new UiRect(sx, 0, 1.5f, viewportH), activeCol);
        if (_activeSnapY is { } sy) canvas.Renderer.Rect(new UiRect(0, sy, viewportW, 1.5f), activeCol);
    }

    /// <summary>
    /// Draws every dock's handle, the non-selected docks first and the selected one on top so its options bar stays unobstructed. The control bar
    /// at <paramref name="barR"/> is painted over them and takes the pointer ahead of them: while the pointer is on it, no dock sees it.
    /// </summary>
    void DrawDockHandles(KitCanvas canvas, IReadOnlyList<EditableDock> docks, UiRect barR, float viewportW, float viewportH, float baseScale)
    {
        bool prevBlocked = canvas.Input.BlockedByWindow;
        if (canvas.Input.Hovers(barR)) canvas.Input.BlockedByWindow = true;

        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < docks.Count; i++)
            {
                bool isSel = _selectedDockId == docks[i].Id;
                if ((pass == 0 && isSel) || (pass == 1 && !isSel)) continue;
                DrawDockHandle(canvas, docks, docks[i], barR, viewportW, viewportH, baseScale, i);
            }
        }

        canvas.Input.BlockedByWindow = prevBlocked;
    }

    /// <summary>
    /// Draws one dock's frame, resize handles, drag logic, header pill, and modular customization option bar.
    /// </summary>
    void DrawDockHandle(KitCanvas canvas, IReadOnlyList<EditableDock> allDocks, EditableDock dock, UiRect barR,
        float viewportW, float viewportH, float baseScale, int idx)
    {
        var r = dock.Bounds.Width > 0 && dock.Bounds.Height > 0
            ? dock.Bounds
            : dock.Placement.ResolveRect(viewportW, viewportH, 200f, 60f, baseScale);

        canvas.Input.RegisterHitArea(r);
        bool selected = _selectedDockId == dock.Id;
        var rim = selected ? UiTokens.Hex(0xe8d5a8, 0.96f) : canvas.Tokens.BrassLight with { W = 0.72f };
        var fill = dock.Placement.Visible ? UiTokens.Rgba(24, 19, 15, 0.22f) : UiTokens.Rgba(60, 18, 14, 0.32f);
        canvas.Renderer.Rect(r, fill, 6f * baseScale, rim, selected ? 2f * baseScale : 1.5f * baseScale);

        // Window-style resize handles (evaluated before body drag so edge/corner grabs take priority)
        bool resizeHandled = dock.Resizable && HandleResize(canvas, allDocks, dock, r, viewportW, viewportH, baseScale, idx);

        // Body drag
        ulong dragId = KitMotion.Id(0x610u, idx);
        var (_, pressed, _, _, _) = resizeHandled ? default : canvas.Input.Interact(dragId, r, silent: true);
        if (pressed && _draggingDockId is null && _resizingDockId is null)
            StartDrag(dock.Id, canvas.Input.Pointer, r);

        if (_draggingDockId == dock.Id)
            UpdateDrag(canvas, allDocks, dock, r, viewportW, viewportH, baseScale);

        // Header pill + per-dock modular customization options strip
        DrawDockToolbarAndOptions(canvas, dock, r, barR, viewportW, viewportH, baseScale, idx);
    }

    /// <summary>
    /// Begins dragging <paramref name="dockId"/> from its current screen-space rectangle <paramref name="r"/>.
    /// </summary>
    void StartDrag(string dockId, Vector2 pointer, UiRect r)
    {
        _draggingDockId = dockId;
        _selectedDockId = dockId;
        _dragStartMouse = pointer;
        _dragStartScreen = new Vector2(r.X, r.Y);
    }

    /// <summary>
    /// Updates dock screen position while dragging, snapping to all 4 margins, screen center, and sibling dock edges,
    /// then re-anchoring to the nearest viewport corner/edge so top-right and every other corner snap reliably.
    /// </summary>
    void UpdateDrag(KitCanvas canvas, IReadOnlyList<EditableDock> allDocks, EditableDock dock, UiRect r,
        float viewportW, float viewportH, float baseScale)
    {
        if (!canvas.Input.LeftDown)
        {
            _draggingDockId = null;
            return;
        }

        float rawNx = _dragStartScreen.X + (canvas.Input.Pointer.X - _dragStartMouse.X);
        float rawNy = _dragStartScreen.Y + (canvas.Input.Pointer.Y - _dragStartMouse.Y);

        float nx = Math.Clamp(rawNx, 0f, MathF.Max(0f, viewportW - r.Width));
        float ny = Math.Clamp(rawNy, 0f, MathF.Max(0f, viewportH - r.Height));
        var placed = new Vector2(nx, ny);
        MeitouPanelHelpers.ReanchorDrag(new(rawNx, rawNy), placed, canvas.Input.Pointer, placed, ref _dragStartMouse, ref _dragStartScreen);

        if (SnapEnabled)
        {
            float m = 16f * baseScale;
            float gutter = 12f * baseScale;
            float thresh = 14f * baseScale;

            // Horizontal snap: screen edges, margins, screen center, sibling dock edges and adjacent gutters
            float bestDx = thresh;
            float snappedX = nx;
            float? guideX = null;

            TrySnap(0f, 0f, nx, ref bestDx, ref snappedX, ref guideX);
            TrySnap(m, m, nx, ref bestDx, ref snappedX, ref guideX);
            TrySnap(viewportW - m - r.Width, viewportW - m, nx, ref bestDx, ref snappedX, ref guideX);
            TrySnap(viewportW - r.Width, viewportW, nx, ref bestDx, ref snappedX, ref guideX);
            TrySnap((viewportW - r.Width) * 0.5f, viewportW * 0.5f, nx, ref bestDx, ref snappedX, ref guideX);

            // Vertical snap: screen edges, margins, sibling dock edges and adjacent gutters
            float bestDy = thresh;
            float snappedY = ny;
            float? guideY = null;

            TrySnap(0f, 0f, ny, ref bestDy, ref snappedY, ref guideY);
            TrySnap(m, m, ny, ref bestDy, ref snappedY, ref guideY);
            TrySnap(viewportH - m - r.Height, viewportH - m, ny, ref bestDy, ref snappedY, ref guideY);
            TrySnap(viewportH - r.Height, viewportH, ny, ref bestDy, ref snappedY, ref guideY);

            for (int i = 0; i < allDocks.Count; i++)
            {
                var other = allDocks[i];
                if (other.Id == dock.Id || other.Bounds.Width <= 0 || other.Bounds.Height <= 0) continue;
                var ob = other.Bounds;
                TrySnap(ob.X, ob.X, nx, ref bestDx, ref snappedX, ref guideX);
                TrySnap(ob.X + ob.Width - r.Width, ob.X + ob.Width, nx, ref bestDx, ref snappedX, ref guideX);
                TrySnap(ob.X - r.Width, ob.X, nx, ref bestDx, ref snappedX, ref guideX);
                TrySnap(ob.X - gutter - r.Width, ob.X - gutter, nx, ref bestDx, ref snappedX, ref guideX);
                TrySnap(ob.X + ob.Width, ob.X + ob.Width, nx, ref bestDx, ref snappedX, ref guideX);
                TrySnap(ob.X + ob.Width + gutter, ob.X + ob.Width + gutter, nx, ref bestDx, ref snappedX, ref guideX);

                TrySnap(ob.Y, ob.Y, ny, ref bestDy, ref snappedY, ref guideY);
                TrySnap(ob.Y + ob.Height - r.Height, ob.Y + ob.Height, ny, ref bestDy, ref snappedY, ref guideY);
                TrySnap(ob.Y - r.Height, ob.Y, ny, ref bestDy, ref snappedY, ref guideY);
                TrySnap(ob.Y - gutter - r.Height, ob.Y - gutter, ny, ref bestDy, ref snappedY, ref guideY);
                TrySnap(ob.Y + ob.Height, ob.Y + ob.Height, ny, ref bestDy, ref snappedY, ref guideY);
                TrySnap(ob.Y + ob.Height + gutter, ob.Y + ob.Height + gutter, ny, ref bestDy, ref snappedY, ref guideY);
            }

            nx = snappedX;
            ny = snappedY;
            _activeSnapX = guideX;
            _activeSnapY = guideY;
        }

        ApplyScreenPositionWithReanchor(dock.Placement, nx, ny, r.Width, r.Height, viewportW, viewportH, baseScale);
    }

    /// <summary>
    /// Draws window-style edge/corner resize grips for a resizable dock and updates <see cref="HudDockPlacement.Width"/> /
    /// <see cref="HudDockPlacement.Height"/> while dragging.
    /// </summary>
    bool HandleResize(KitCanvas canvas, IReadOnlyList<EditableDock> allDocks, EditableDock dock, UiRect r,
        float viewportW, float viewportH, float s, int idx)
    {
        float grab = 8f * s;
        float corner = 14f * s;
        string tip = dock.ResizeWidth ? Loc.Tr("Drag edge or corner to resize.") : Loc.Tr("Drag the top or bottom edge to resize.");

        var handles = new (ResizeEdge Edge, UiRect Rect, int SubId)[]
        {
            (ResizeEdge.Left | ResizeEdge.Top, new(r.X - grab * 0.5f, r.Y - grab * 0.5f, corner, corner), 1),
            (ResizeEdge.Right | ResizeEdge.Top, new(r.X + r.Width - corner + grab * 0.5f, r.Y - grab * 0.5f, corner, corner), 2),
            (ResizeEdge.Left | ResizeEdge.Bottom, new(r.X - grab * 0.5f, r.Y + r.Height - corner + grab * 0.5f, corner, corner), 3),
            (ResizeEdge.Right | ResizeEdge.Bottom, new(r.X + r.Width - corner + grab * 0.5f, r.Y + r.Height - corner + grab * 0.5f, corner, corner), 4),
            (ResizeEdge.Left, new(r.X - grab * 0.5f, r.Y + corner * 0.6f, grab, MathF.Max(8f, r.Height - corner * 1.2f)), 5),
            (ResizeEdge.Right, new(r.X + r.Width - grab * 0.5f, r.Y + corner * 0.6f, grab, MathF.Max(8f, r.Height - corner * 1.2f)), 6),
            (ResizeEdge.Top, new(r.X + corner * 0.6f, r.Y - grab * 0.5f, MathF.Max(8f, r.Width - corner * 1.2f), grab), 7),
            (ResizeEdge.Bottom, new(r.X + corner * 0.6f, r.Y + r.Height - grab * 0.5f, MathF.Max(8f, r.Width - corner * 1.2f), grab), 8),
        };

        bool hoveredAny = false;
        for (int i = 0; i < handles.Length; i++)
        {
            var (edge, hr, subId) = handles[i];
            if (!dock.ResizeWidth && (edge & (ResizeEdge.Left | ResizeEdge.Right)) != 0) continue;

            canvas.Input.RegisterHitArea(hr);
            var (hov, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x660u, idx, subId), hr, tip, silent: true);
            if (hov) hoveredAny = true;

            if (pressed && _resizingDockId is null && _draggingDockId is null)
            {
                _resizingDockId = dock.Id;
                _resizeEdge = edge;
                _selectedDockId = dock.Id;
                _resizeStartMouse = canvas.Input.Pointer;
                _resizeStartRect = r;
            }
        }

        // Visual brass resize grips on the top/bottom edges, and on left/right edges and corners when the width resizes too
        bool active = _resizingDockId == dock.Id;
        var gripCol = active || hoveredAny ? UiTokens.Hex(0xe8d5a8, 0.95f) : canvas.Tokens.BrassLight with { W = 0.72f };
        float tickH = MathF.Min(26f * s, r.Height * 0.45f);
        float tickW = MathF.Min(26f * s, r.Width * 0.35f);
        float thick = 3f * s;
        canvas.Renderer.Rect(new UiRect(r.X + (r.Width - tickW) * 0.5f, r.Y - 1f * s, tickW, thick), gripCol, 1.5f * s);
        canvas.Renderer.Rect(new UiRect(r.X + (r.Width - tickW) * 0.5f, r.Y + r.Height - thick + 1f * s, tickW, thick), gripCol, 1.5f * s);
        if (dock.ResizeWidth) DrawSideGrips(canvas, r, gripCol, tickH, thick, s);

        if (_resizingDockId == dock.Id)
            UpdateResize(canvas, allDocks, dock, viewportW, viewportH, s);

        return hoveredAny || active;
    }

    /// <summary>
    /// Draws a width-resizable dock's left and right grips and its corner dots.
    /// </summary>
    static void DrawSideGrips(KitCanvas canvas, UiRect r, Vector4 gripCol, float tickH, float thick, float s)
    {
        canvas.Renderer.Rect(new UiRect(r.X - 1f * s, r.Y + (r.Height - tickH) * 0.5f, thick, tickH), gripCol, 1.5f * s);
        canvas.Renderer.Rect(new UiRect(r.X + r.Width - thick + 1f * s, r.Y + (r.Height - tickH) * 0.5f, thick, tickH), gripCol, 1.5f * s);

        // Corner accent dots
        float dot = 5f * s;
        canvas.Renderer.Rect(new UiRect(r.X - 1f * s, r.Y - 1f * s, dot, dot), gripCol, 1.5f * s);
        canvas.Renderer.Rect(new UiRect(r.X + r.Width - dot + 1f * s, r.Y - 1f * s, dot, dot), gripCol, 1.5f * s);
        canvas.Renderer.Rect(new UiRect(r.X - 1f * s, r.Y + r.Height - dot + 1f * s, dot, dot), gripCol, 1.5f * s);
        canvas.Renderer.Rect(new UiRect(r.X + r.Width - dot + 1f * s, r.Y + r.Height - dot + 1f * s, dot, dot), gripCol, 1.5f * s);
    }

    /// <summary>
    /// Applies live pointer delta to a resizing dock's logical Width/Height while keeping opposite edges pinned in place
    /// and snapping dragged edges and corners to screen edges, margins, center, and sibling dock edges/gutters.
    /// </summary>
    void UpdateResize(KitCanvas canvas, IReadOnlyList<EditableDock> allDocks, EditableDock dock, float viewportW, float viewportH, float baseScale)
    {
        if (!canvas.Input.LeftDown)
        {
            _resizingDockId = null;
            _resizeEdge = ResizeEdge.None;
            return;
        }

        var delta = canvas.Input.Pointer - _resizeStartMouse;
        float dockScale = MathF.Max(0.1f, baseScale * dock.Placement.Scale);
        float minPxW = dock.MinWidth * dockScale;
        float maxPxW = MathF.Min(viewportW - 16f * baseScale, dock.MaxWidth * dockScale);
        float minPxH = dock.MinHeight * dockScale;
        float maxPxH = MathF.Min(viewportH - HudDockPlacement.ViewportMargin * baseScale, dock.MaxHeight * dockScale);

        float left = _resizeStartRect.X;
        float right = _resizeStartRect.X + _resizeStartRect.Width;
        float top = _resizeStartRect.Y;
        float bottom = _resizeStartRect.Y + _resizeStartRect.Height;
        float m = 16f * baseScale;
        float gutter = 12f * baseScale;
        float thresh = 14f * baseScale;

        if ((_resizeEdge & ResizeEdge.Left) != 0)
        {
            float minLeft = MathF.Max(0f, right - maxPxW);
            float maxLeft = right - minPxW;
            left = Math.Clamp(left + delta.X, minLeft, maxLeft);
            if (SnapEnabled)
                left = SnapResizeAxis(allDocks, dock.Id, left, minLeft, maxLeft, viewportW, m, gutter, thresh, horizontal: true, out _activeSnapX);
        }

        if ((_resizeEdge & ResizeEdge.Right) != 0)
        {
            float minRight = left + minPxW;
            float maxRight = MathF.Min(viewportW, left + maxPxW);
            right = Math.Clamp(right + delta.X, minRight, maxRight);
            if (SnapEnabled)
                right = SnapResizeAxis(allDocks, dock.Id, right, minRight, maxRight, viewportW, m, gutter, thresh, horizontal: true, out _activeSnapX);
        }

        if ((_resizeEdge & ResizeEdge.Top) != 0)
        {
            float minTop = MathF.Max(0f, bottom - maxPxH);
            float maxTop = bottom - minPxH;
            top = Math.Clamp(top + delta.Y, minTop, maxTop);
            if (SnapEnabled)
                top = SnapResizeAxis(allDocks, dock.Id, top, minTop, maxTop, viewportH, m, gutter, thresh, horizontal: false, out _activeSnapY);
        }

        if ((_resizeEdge & ResizeEdge.Bottom) != 0)
        {
            float minBottom = top + minPxH;
            float maxBottom = MathF.Min(viewportH, top + maxPxH);
            bottom = Math.Clamp(bottom + delta.Y, minBottom, maxBottom);
            if (SnapEnabled)
                bottom = SnapResizeAxis(allDocks, dock.Id, bottom, minBottom, maxBottom, viewportH, m, gutter, thresh, horizontal: false, out _activeSnapY);
        }

        float newW = right - left;
        float newH = bottom - top;
        if ((_resizeEdge & (ResizeEdge.Left | ResizeEdge.Right)) != 0)
            dock.Placement.Width = MathF.Round(newW / dockScale);
        if ((_resizeEdge & (ResizeEdge.Top | ResizeEdge.Bottom)) != 0)
            dock.Placement.Height = MathF.Round(newH / dockScale);

        SetOffsetsForCurrentAnchor(dock.Placement, left, top, newW, newH, viewportW, viewportH, baseScale);
        dock.Placement.Normalize();
    }

    /// <summary>
    /// Snaps a dragged resize edge coordinate against viewport edges/margins, center (horizontal), and sibling dock edges and gutters.
    /// </summary>
    static float SnapResizeAxis(IReadOnlyList<EditableDock> allDocks, string selfId, float value, float minVal, float maxVal,
        float span, float margin, float gutter, float thresh, bool horizontal, out float? guide)
    {
        float bestDist = thresh;
        float snapped = value;
        float? bestGuide = null;

        void Consider(float candidate)
        {
            if (candidate < minVal || candidate > maxVal) return;
            TrySnap(candidate, candidate, value, ref bestDist, ref snapped, ref bestGuide);
        }

        Consider(0f);
        Consider(margin);
        Consider(span - margin);
        Consider(span);
        if (horizontal) Consider(span * 0.5f);

        for (int i = 0; i < allDocks.Count; i++)
        {
            var other = allDocks[i];
            if (other.Id == selfId || other.Bounds.Width <= 0 || other.Bounds.Height <= 0) continue;
            var ob = other.Bounds;
            float start = horizontal ? ob.X : ob.Y;
            float end = horizontal ? ob.X + ob.Width : ob.Y + ob.Height;
            Consider(start);
            Consider(start - gutter);
            Consider(end);
            Consider(end + gutter);
        }

        guide = bestGuide;
        return snapped;
    }

    /// <summary>
    /// Draws the dock's header pill (Label, On/Off, Scale -/+, and an Opacity -/+ row where the dock has one) and its modular per-dock customization
    /// options strip right next to it, flipping cleanly below the dock when near the top of the screen or the control bar and clamping horizontally
    /// inside the viewport.
    /// </summary>
    void DrawDockToolbarAndOptions(KitCanvas canvas, EditableDock dock, UiRect r, UiRect barR,
        float viewportW, float viewportH, float s, int idx)
    {
        CollectVisibleOptions(dock);

        float pillH = (dock.HasOpacity ? PillRowHeight + PillSecondRowOffset : PillRowHeight) * s;
        float pillW = MathF.Max(204f * s, MathF.Min(r.Width, 256f * s));
        float optGap = 4f * s;
        float optPad = 5f * s;
        float optRowH = 22f * s;
        float optMaxW = MathF.Min(viewportW - 16f * s, MathF.Max(pillW, 440f * s));
        var (optBarW, optBarH) = MeasureOptionsStrip(canvas, optMaxW, optPad, optGap, optRowH, s);

        // Keep the stack off the control bar: below it while it is at the top, above it while it is at the bottom
        float stackGap = 4f * s;
        float totalStackH = pillH + (optBarH > 0f ? stackGap + optBarH : 0f);
        float anchorX = Math.Clamp(r.X, 8f * s, MathF.Max(8f * s, viewportW - pillW - 8f * s));
        bool overlapsBar = anchorX < barR.X + barR.Width + 8f * s && anchorX + MathF.Max(pillW, optBarW) > barR.X - 8f * s;
        float minTopY = overlapsBar && !_barAtBottom ? barR.Y + barR.Height + 6f * s : 8f * s;
        float maxBottomY = overlapsBar && _barAtBottom ? barR.Y - 6f * s : viewportH - 6f * s;
        bool placeBelow = r.Y - totalStackH - 6f * s < minTopY && (r.Y + r.Height + totalStackH + 6f * s) <= maxBottomY;

        float pillY = placeBelow
            ? r.Y + r.Height + 5f * s
            : MathF.Max(minTopY, r.Y - pillH - 5f * s);
        var pillR = new UiRect(anchorX, pillY, pillW, pillH);

        DrawHeaderPill(canvas, dock, r, pillR, s, idx);

        if (_visibleOptions.Count == 0) return;

        float optX = Math.Clamp(r.X, 8f * s, MathF.Max(8f * s, viewportW - optBarW - 8f * s));
        float optY = placeBelow
            ? pillR.Y + pillR.Height + stackGap
            : MathF.Max(minTopY, pillR.Y - optBarH - stackGap);
        var optBarR = new UiRect(optX, optY, optBarW, optBarH);
        DrawOptionsStrip(canvas, dock, optBarR, optPad, optGap, optRowH, s, idx);
    }

    /// <summary>
    /// Fills <see cref="_visibleOptions"/> with the options of <paramref name="dock"/> that show now.
    /// </summary>
    void CollectVisibleOptions(EditableDock dock)
    {
        _visibleOptions.Clear();
        if (dock.Options is not { Count: > 0 } opts) return;

        for (int i = 0; i < opts.Count; i++)
        {
            if (opts[i].IsVisible is null || opts[i].IsVisible!()) _visibleOptions.Add(opts[i]);
        }
    }

    /// <summary>
    /// The size of the options strip for <see cref="_visibleOptions"/> (zero when there are none): its chips wrapped into 1 or more compact rows no
    /// wider than <paramref name="maxW"/>.
    /// </summary>
    (float Width, float Height) MeasureOptionsStrip(KitCanvas canvas, float maxW, float pad, float gap, float rowH, float s)
    {
        if (_visibleOptions.Count == 0) return (0f, 0f);

        float rowW = 0f;
        float maxRowW = 0f;
        int rows = 1;
        for (int i = 0; i < _visibleOptions.Count; i++)
        {
            float cw = MeasureOptionChipWidth(canvas, _visibleOptions[i].GetDisplay(), s);
            if (rowW > 0f && rowW + gap + cw > maxW - pad * 2f)
            {
                maxRowW = MathF.Max(maxRowW, rowW);
                rowW = cw;
                rows++;
            }
            else
            {
                rowW = rowW > 0f ? rowW + gap + cw : cw;
            }
        }

        maxRowW = MathF.Max(maxRowW, rowW);
        float width = MathF.Min(maxW, maxRowW + pad * 2f);
        float height = pad * 2f + rows * rowH + Math.Max(0, rows - 1) * gap;
        return (width, height);
    }

    /// <summary>
    /// Draws a dock's header pill with drag handle label, On/Off toggle, and Scale -/+ controls, and under them the Opacity row where the dock has
    /// one.
    /// </summary>
    void DrawHeaderPill(KitCanvas canvas, EditableDock dock, UiRect dockR, UiRect pillR, float s, int idx)
    {
        canvas.Input.RegisterHitArea(pillR);
        canvas.Plate(pillR, 4f, dropShadow: true);

        float rowH = PillRowHeight * s;
        float fontPx = 11.5f * s;
        float labelY = pillR.Y + (rowH - canvas.Renderer.LineHeight(fontPx)) * 0.5f;
        string lbl = canvas.Renderer.FitText(dock.Label, pillR.Width - 118f * s, fontPx);
        canvas.Renderer.DrawText(lbl, pillR.X + 8f * s, labelY, fontPx, canvas.Tokens.PaperLight);

        float btnH = 20f * s;
        float by = pillR.Y + (rowH - btnH) * 0.5f;
        float rx = pillR.X + pillR.Width - 5f * s;

        // Scale -/+
        dock.Placement.Scale = DrawPercentStepper(canvas, dock, dock.Placement.Scale, HudDockPlacement.MinScale, HudDockPlacement.MaxScale,
            rx, by, btnH, s, idx, 1, Loc.Tr("Decrease element scale."), Loc.Tr("Increase element scale."));

        // Show / Hide toggle
        var visR = new UiRect(rx - StepperWidth * s - 34f * s, by, 34f * s, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x620u, idx, 3), visR, dock.Placement.Visible ? Loc.Tr("On") : Loc.Tr("Off"),
            selected: dock.Placement.Visible, fontSize: 10.5f, tooltip: Loc.Tr("Show or hide this HUD element.")))
        {
            _selectedDockId = dock.Id;
            dock.Placement.Visible = !dock.Placement.Visible;
        }

        if (dock.HasOpacity) DrawOpacityRow(canvas, dock, pillR, rx, s, idx);

        // Draggable label portion of the header pill
        var pillDragR = new UiRect(pillR.X, pillR.Y, MathF.Max(20f, visR.X - pillR.X - 4f * s), pillR.Height);
        var (_, pillPressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x615u, idx), pillDragR, silent: true);
        if (pillPressed && _draggingDockId is null && _resizingDockId is null)
            StartDrag(dock.Id, canvas.Input.Pointer, dockR);
    }

    /// <summary>
    /// Draws the header pill's second row: the <c>Opacity</c> caption and its -/+ stepper under the scale one, ending at <paramref name="right"/>.
    /// </summary>
    void DrawOpacityRow(KitCanvas canvas, EditableDock dock, UiRect pillR, float right, float s, int idx)
    {
        float rowH = PillRowHeight * s;
        float rowY = pillR.Y + PillSecondRowOffset * s;
        float fontPx = 10.5f * s;
        float captionY = rowY + (rowH - canvas.Renderer.LineHeight(fontPx)) * 0.5f;
        string caption = canvas.Renderer.FitText(Loc.Tr("Opacity"), right - StepperWidth * s - pillR.X - 8f * s, fontPx);
        canvas.Renderer.DrawText(caption, pillR.X + 8f * s, captionY, fontPx, canvas.Tokens.GreyedBright);

        float btnH = 20f * s;
        float by = rowY + (rowH - btnH) * 0.5f;
        dock.Placement.Opacity = DrawPercentStepper(canvas, dock, dock.Placement.Opacity, HudDockPlacement.MinOpacity, HudDockPlacement.MaxOpacity,
            right, by, btnH, s, idx, 4, Loc.Tr("Decrease element opacity."), Loc.Tr("Increase element opacity."));
    }

    /// <summary>
    /// Draws a <c>-</c>, percentage readout, <c>+</c> stepper ending at <paramref name="right"/> (<see cref="StepperWidth"/> with its gap) and
    /// returns <paramref name="value"/> stepped by 5% within <paramref name="min"/>..<paramref name="max"/> when one is clicked, which also selects
    /// the dock. The <c>+</c> button takes the sub-ID <paramref name="subId"/>, the <c>-</c> the next.
    /// </summary>
    float DrawPercentStepper(KitCanvas canvas, EditableDock dock, float value, float min, float max, float right, float y, float h, float s,
        int idx, int subId, string lessTip, string moreTip)
    {
        int step = 0;
        var plusR = new UiRect(right - 19f * s, y, 19f * s, h);
        if (canvas.ForgedButton(KitMotion.Id(0x620u, idx, subId), plusR, "+", fontSize: 11f, uppercase: false, tooltip: moreTip))
            step = 1;

        string pct = string.Format(CultureInfo.InvariantCulture, "{0}%", (int)MathF.Round(value * 100f));
        canvas.DrawCenteredText(pct, new UiRect(right - 55f * s, y, 34f * s, h), 10.5f * s, canvas.Tokens.BrassLight);

        var minusR = new UiRect(right - 76f * s, y, 19f * s, h);
        if (canvas.ForgedButton(KitMotion.Id(0x620u, idx, subId + 1), minusR, "-", fontSize: 11f, uppercase: false, tooltip: lessTip))
            step = -1;

        if (step == 0) return value;

        _selectedDockId = dock.Id;
        return Math.Clamp(MathF.Round((value + step * 0.05f) * 20f) / 20f, min, max);
    }

    /// <summary>
    /// Draws a dock's modular customization option buttons inside <paramref name="barR"/>, each with its own tooltip.
    /// </summary>
    void DrawOptionsStrip(KitCanvas canvas, EditableDock dock, UiRect barR, float pad, float gap, float rowH, float s, int dockIdx)
    {
        canvas.Input.RegisterHitArea(barR);
        canvas.Plate(barR, 4f, dropShadow: true);

        float cx = barR.X + pad;
        float cy = barR.Y + pad;
        float rightLimit = barR.X + barR.Width - pad + 1f;

        for (int i = 0; i < _visibleOptions.Count; i++)
        {
            var opt = _visibleOptions[i];
            string display = opt.GetDisplay();
            float cw = MathF.Min(barR.Width - pad * 2f, MeasureOptionChipWidth(canvas, display, s));
            if (cx > barR.X + pad + 1f && cx + cw > rightLimit)
            {
                cx = barR.X + pad;
                cy += rowH + gap;
            }

            var chipR = new UiRect(cx, cy, cw, rowH);
            bool active = opt.IsActive?.Invoke() ?? false;
            if (canvas.ForgedButton(KitMotion.Id(0x680u, dockIdx, i), chipR, display,
                selected: active, fontSize: 10.5f, uppercase: false, tooltip: opt.Tooltip))
            {
                _selectedDockId = dock.Id;
                opt.OnClick();
            }

            cx += cw + gap;
        }
    }

    /// <summary>
    /// Draws the floating HUD Edit Mode control bar (<c>Game</c>/<c>Build</c> mode toggle, <c>Snap</c>, <c>Preset</c>, <c>Reset all</c>,
    /// <c>Cancel</c>, paper <c>Save</c>).
    /// </summary>
    void DrawControlBar(KitCanvas canvas, HudLayoutConfig layout, UiRect barR, float s)
    {
        canvas.Input.RegisterHitArea(barR);
        canvas.Plate(barR);

        float pad = 8f * s, gap = 6f * s;
        float btnH = barR.Height - pad * 2f;
        float x = barR.X + pad;
        float y = barR.Y + pad;

        // Normal / Build mode toggle so both regular HUD docks and Build Mode plates can be positioned & scaled.
        float modeBtnW = 64f * s;
        if (canvas.ForgedButton(KitMotion.Id(0x640u, 10), new UiRect(x, y, modeBtnW, btnH), Loc.Tr("Normal"),
            selected: !EditBuildMode, fontSize: 11f))
        {
            if (EditBuildMode)
            {
                EditBuildMode = false;
                _selectedDockId = HudLayoutConfig.LeftInspectorId;
                _draggingDockId = null;
                _resizingDockId = null;
            }
        }
        x += modeBtnW + 2f * s;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 11), new UiRect(x, y, modeBtnW, btnH), Loc.Tr("Build"),
            selected: EditBuildMode, fontSize: 11f))
        {
            if (!EditBuildMode)
            {
                EditBuildMode = true;
                _selectedDockId = HudLayoutConfig.BuildSelectorId;
                _draggingDockId = null;
                _resizingDockId = null;
            }
        }
        x += modeBtnW + gap + 4f * s;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 0), new UiRect(x, y, 78f * s, btnH),
            SnapEnabled ? Loc.Tr("Snap: On") : Loc.Tr("Snap: Off"), selected: SnapEnabled, fontSize: 11f))
        {
            SnapEnabled = !SnapEnabled;
        }
        x += 78f * s + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 1), new UiRect(x, y, 140f * s, btnH), Loc.Tr(layout.Preset), fontSize: 11f))
        {
            int cur = Array.FindIndex(Presets, p => p.Equals(layout.Preset, StringComparison.OrdinalIgnoreCase));
            string next = Presets[(cur + 1) % Presets.Length];
            layout.ApplyBuiltInPreset(next);
        }
        x += 140f * s + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 2), new UiRect(x, y, 90f * s, btnH), Loc.Tr("Reset all"), danger: true, fontSize: 11f))
            layout.ApplyBuiltInPreset("Default");
        x += 90f * s + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 3), new UiRect(x, y, 82f * s, btnH), Loc.Tr("Cancel"), fontSize: 11f))
            Cancel(layout);
        x += 82f * s + gap;

        if (canvas.PaperButton(KitMotion.Id(0x640u, 4), new UiRect(x, y, barR.X + barR.Width - pad - x, btnH), Loc.Tr("Save"), fontSize: 11.5f))
            Save();
    }

    /// <summary>
    /// Draws a crisp floating tooltip above the edit overlay for any hovered option chip, handle, or button.
    /// </summary>
    static void DrawEditTooltip(KitCanvas canvas, string text, Vector2 pointer, float viewportW, float viewportH, float s)
    {
        float fontPx = 12f * s;
        float padX = 10f * s, padY = 6f * s;
        float lineH = canvas.Renderer.LineHeight(fontPx);
        string[] lines = text.Split('\n');
        float maxW = 0f;
        for (int i = 0; i < lines.Length; i++)
            maxW = MathF.Max(maxW, canvas.Renderer.MeasureText(lines[i], fontPx));

        float w = maxW + padX * 2f;
        float h = lines.Length * lineH + Math.Max(0, lines.Length - 1) * 2f * s + padY * 2f;
        float x = pointer.X + 14f * s;
        float y = pointer.Y + 18f * s;
        if (x + w > viewportW - 8f * s) x = MathF.Max(8f * s, pointer.X - w - 10f * s);
        if (y + h > viewportH - 8f * s) y = MathF.Max(8f * s, pointer.Y - h - 10f * s);

        var tipR = new UiRect(MathF.Round(x), MathF.Round(y), MathF.Round(w), MathF.Round(h));
        canvas.Plate(tipR, 4f, rimAlpha: 0.42f, dropShadow: true);
        float ly = tipR.Y + padY;
        for (int i = 0; i < lines.Length; i++)
        {
            canvas.Renderer.DrawText(lines[i], tipR.X + padX, ly, fontPx, canvas.Tokens.PaperLight);
            ly += lineH + 2f * s;
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Computes the floating control bar rectangle, centred at the top or at the <paramref name="bottom"/>.
    /// </summary>
    static UiRect ComputeControlBarRect(float viewportW, float viewportH, float s, bool bottom)
    {
        float barW = 660f * s;
        float barH = 40f * s;
        float y = bottom ? viewportH - 14f * s - barH : 14f * s;
        return new UiRect((viewportW - barW) * 0.5f, y, barW, barH);
    }

    /// <summary>
    /// Measures the width of one modular option chip button.
    /// </summary>
    static float MeasureOptionChipWidth(KitCanvas canvas, string display, float s) =>
        MathF.Max(54f * s, canvas.Renderer.MeasureText(display, 10.5f * s) + 18f * s);

    /// <summary>
    /// Updates the best snap candidate when <paramref name="candidate"/> is closer to <paramref name="current"/> than <paramref name="bestDist"/>.
    /// </summary>
    static void TrySnap(float candidate, float guidePos, float current, ref float bestDist, ref float snapped, ref float? guide)
    {
        float d = MathF.Abs(current - candidate);
        if (d < bestDist)
        {
            bestDist = d;
            snapped = candidate;
            guide = guidePos;
        }
    }

    /// <summary>
    /// Chooses the nearest viewport corner/edge anchor for <paramref name="x"/>, <paramref name="y"/> and writes matching offsets.
    /// </summary>
    static void ApplyScreenPositionWithReanchor(HudDockPlacement placement, float x, float y, float w, float h,
        float viewportW, float viewportH, float baseScale)
    {
        float m = 16f * baseScale;
        float distLeft = MathF.Abs(x - m);
        float distCenter = MathF.Abs((x + w * 0.5f) - viewportW * 0.5f);
        float distRight = MathF.Abs((x + w) - (viewportW - m));
        bool isTop = (y + h * 0.5f) < viewportH * 0.5f;

        if (distLeft <= distCenter && distLeft <= distRight)
            placement.Anchor = isTop ? HudAnchor.TopLeft : HudAnchor.BottomLeft;
        else if (distRight <= distCenter)
            placement.Anchor = isTop ? HudAnchor.TopRight : HudAnchor.BottomRight;
        else
            placement.Anchor = isTop ? HudAnchor.TopCenter : HudAnchor.BottomCenter;

        SetOffsetsForCurrentAnchor(placement, x, y, w, h, viewportW, viewportH, baseScale);
        placement.Normalize();
    }

    /// <summary>
    /// Computes logical offsets relative to <paramref name="placement"/>'s current <see cref="HudDockPlacement.Anchor"/>
    /// so <see cref="HudDockPlacement.ResolveRect"/> reproduces (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    static void SetOffsetsForCurrentAnchor(HudDockPlacement placement, float x, float y, float w, float h,
        float viewportW, float viewportH, float baseScale)
    {
        float inv = 1f / MathF.Max(baseScale, 0.1f);
        float ox = placement.Anchor switch
        {
            HudAnchor.TopCenter or HudAnchor.BottomCenter => (x - (viewportW - w) * 0.5f) * inv,
            HudAnchor.TopRight or HudAnchor.BottomRight or HudAnchor.RightBottom => (x - (viewportW - w)) * inv,
            _ => x * inv,
        };

        float oy = placement.Anchor switch
        {
            HudAnchor.BottomLeft or HudAnchor.BottomCenter or HudAnchor.BottomRight or HudAnchor.RightBottom => (y - (viewportH - h)) * inv,
            _ => y * inv,
        };

        placement.OffsetX = MathF.Round(ox);
        placement.OffsetY = MathF.Round(oy);
    }

    #endregion
}
