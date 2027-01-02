using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Settings;
using Meitou.Simulation;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Input, hit-testing, focus traversal, scroll, drag, and inline text-editing state for <see cref="KitCanvas"/>.
/// Operates on stable <see cref="ulong"/> widget IDs with zero per-frame dictionary allocations.
/// </summary>
internal sealed class KitInput
{
    #region Fields

    /// <summary>
    /// Double-click window in seconds.
    /// </summary>
    const float DoubleClickSeconds = 0.35f;

    /// <summary>
    /// Interactive dock/panel rectangles recorded during the previous draw pass for instant pointer hit-testing.
    /// </summary>
    readonly List<UiRect> _hitRects = new(16);

    /// <summary>
    /// Interactive dock and panel rectangles registered this frame (for non-overlapping tooltip placement).
    /// </summary>
    public IReadOnlyList<UiRect> HitRects => _hitRects;

    /// <summary>
    /// Floating overlay panel rectangles drawn above <c>FaithfulScreens</c> and <see cref="UiOverlayLayer.Popup"/> overlays.
    /// </summary>
    readonly List<UiRect> _overlayHitRects = new(4);

    /// <summary>
    /// Smoothly displayed scroll offsets keyed by stable <see cref="ulong"/> scroll-well ID.
    /// </summary>
    readonly Dictionary<ulong, float> _scrollOffsets = new(16);

    /// <summary>
    /// Target scroll offsets keyed by stable <see cref="ulong"/> scroll-well ID (eased toward by <see cref="Scroll"/>).
    /// </summary>
    readonly Dictionary<ulong, float> _scrollTargets = new(16);

    /// <summary>
    /// Scroll-well ID whose scrollbar thumb is currently being dragged (0 when none).
    /// </summary>
    ulong _scrollDragId;

    /// <summary>
    /// Scroll-well ID whose scrollbar hit zone is currently hovered (0 when none).
    /// </summary>
    ulong _scrollHoverId;

    /// <summary>
    /// Distance in pixels from the dragged thumb's top edge to the pointer grab point.
    /// </summary>
    float _scrollDragGrabOffset;

    /// <summary>
    /// Frame delta time in seconds derived from <see cref="BeginFrame"/> timestamps for smooth scrolling.
    /// </summary>
    float _deltaTime = 1f / 60f;

    /// <summary>
    /// Whether scroll views jump to their targets instead of easing (the No animations setting, <see cref="KitMotion.Instant"/>).
    /// </summary>
    bool _instant;

    /// <summary>
    /// Focusable widget IDs collected in draw order for Tab / Shift+Tab navigation.
    /// </summary>
    readonly List<ulong> _focusOrder = new(64);

    /// <summary>
    /// Last clicked widget ID and timestamp (for double-click detection).
    /// </summary>
    ulong _lastClickId;

    /// <summary>
    /// Timestamp (seconds) of the last click.
    /// </summary>
    float _lastClickTime = -10f;

    /// <summary>
    /// Active click sound callback (invoked on button click when wired to <see cref="InterfaceSounds"/>).
    /// </summary>
    public Action? PlayClick { get; set; }

    /// <summary>
    /// Current mouse position in framebuffer pixels.
    /// </summary>
    public Vector2 Pointer { get; private set; }

    /// <summary>
    /// Whether the left mouse button is currently held down on a kit widget.
    /// </summary>
    public bool LeftDown { get; private set; }

    /// <summary>
    /// Whether the right mouse button is currently held down on a kit widget.
    /// </summary>
    public bool RightDown { get; private set; }

    /// <summary>
    /// Whether the middle mouse button is currently held down on a kit widget.
    /// </summary>
    public bool MiddleDown { get; private set; }

    /// <summary>
    /// Whether the fourth mouse button is currently held down on a kit widget.
    /// </summary>
    public bool Button4Down { get; private set; }

    /// <summary>
    /// Whether the fifth mouse button is currently held down on a kit widget.
    /// </summary>
    public bool Button5Down { get; private set; }

    /// <summary>
    /// Whether Shift was held on the latest pointer event.
    /// </summary>
    public bool ShiftHeld { get; private set; }

    /// <summary>
    /// Whether Ctrl was held on the latest pointer event.
    /// </summary>
    public bool CtrlHeld { get; private set; }

    /// <summary>
    /// Widget ID currently under the pointer (0 if none).
    /// </summary>
    public ulong HoveredId { get; private set; }

    /// <summary>
    /// Widget ID currently pressed / captured (0 if none).
    /// </summary>
    public ulong ActiveId { get; private set; }

    /// <summary>
    /// Widget ID that completed a left click this frame (cleared after frame).
    /// </summary>
    public ulong ClickedId { get; private set; }

    /// <summary>
    /// Widget ID that completed a double-click this frame (cleared after frame).
    /// </summary>
    public ulong DoubleClickedId { get; private set; }

    /// <summary>
    /// Widget ID that completed a right click this frame (cleared after frame).
    /// </summary>
    public ulong RightClickedId { get; private set; }

    /// <summary>
    /// Pending wheel scroll steps for the current frame.
    /// </summary>
    public float PendingWheel { get; private set; }

    /// <summary>
    /// Whether a mouse click occurred inside a kit hit rect this frame.
    /// </summary>
    public bool PointerOverKit { get; private set; }

    /// <summary>
    /// Tooltip text requested by the currently hovered widget (null if none). Every write ends an item tooltip set before it
    /// (<see cref="SetItemTooltip"/>): the widget that wrote last owns the tooltip.
    /// </summary>
    public string? HoveredTooltip
    {
        get => _hoveredTooltip;
        set
        {
            _hoveredTooltip = value;
            _hoveredItem = null;
            _hoveredItemIcon = false;
        }
    }

    /// <summary>
    /// Screen rectangle of the currently hovered widget (for tooltip placement).
    /// </summary>
    public UiRect HoveredRect { get; set; }

    /// <summary>
    /// <see cref="HoveredTooltip"/>'s text.
    /// </summary>
    string? _hoveredTooltip;

    /// <summary>
    /// The item whose full tooltip the hovered widget asked for (<see cref="SetItemTooltip"/>); null if none, or once any widget painted later, or
    /// a surface covering it, wrote <see cref="HoveredTooltip"/>.
    /// </summary>
    InventoryItemView? _hoveredItem;

    /// <summary>
    /// Whether the hovered item's tooltip should show the item's icon (<see cref="SetItemTooltip"/>).
    /// </summary>
    bool _hoveredItemIcon;

    /// <summary>
    /// Currently keyboard-focused widget ID (0 if none).
    /// </summary>
    public ulong FocusedId { get; set; }

    /// <summary>
    /// Active clipboard reader callback (for Ctrl+V inside inline text fields).
    /// </summary>
    public Func<string?>? ClipboardRead { get; set; }

    /// <summary>
    /// Active clipboard writer callback (for Ctrl+C / Ctrl+X inside inline text fields).
    /// </summary>
    public Action<string>? ClipboardWrite { get; set; }

    /// <summary>
    /// Shared single-line text field state (caret, selection, Ctrl+A/C/X/V, Shift+Arrows, Home/End, Backspace/Delete) for the active inline editor.
    /// </summary>
    readonly TextField _editField = new(60);

    /// <summary>
    /// Screen rectangle of the active inline edit box (clicks outside commit and unfocus the editor).
    /// </summary>
    UiRect _editRect;

    /// <summary>
    /// True while dragging the mouse across the active inline edit box to select text.
    /// </summary>
    public bool EditDragging { get; private set; }

    /// <summary>
    /// True when the latest left press happened this frame (for placing or extending text selection inside an active edit box).
    /// </summary>
    public bool LeftJustPressed => _leftJustPressed;

    /// <summary>
    /// True when the latest left release happened this frame.
    /// </summary>
    public bool LeftJustReleased => _leftJustReleased;

    /// <summary>
    /// True when the latest right press happened this frame.
    /// </summary>
    public bool RightJustPressed => _rightJustPressed;

    /// <summary>
    /// True when the latest right release happened this frame.
    /// </summary>
    public bool RightJustReleased => _rightJustReleased;

    /// <summary>
    /// True when the latest middle press happened this frame.
    /// </summary>
    public bool MiddleJustPressed => _middleJustPressed;

    /// <summary>
    /// True when the latest fourth button press happened this frame.
    /// </summary>
    public bool Button4JustPressed => _button4JustPressed;

    /// <summary>
    /// True when the latest fifth button press happened this frame.
    /// </summary>
    public bool Button5JustPressed => _button5JustPressed;

    /// <summary>
    /// Widget ID currently being inline-edited (0 if none).
    /// </summary>
    public ulong EditingId { get; private set; }

    /// <summary>
    /// Current editable text buffer while <see cref="EditingId"/> is non-zero.
    /// </summary>
    public string EditBuffer => _editField.Text;

    /// <summary>
    /// Caret index in <see cref="EditBuffer"/>.
    /// </summary>
    public int EditCaret => _editField.Caret;

    /// <summary>
    /// Start index of the active text selection in <see cref="EditBuffer"/>.
    /// </summary>
    public int EditSelectionStart => _editField.SelectionStart;

    /// <summary>
    /// Length of the active text selection in <see cref="EditBuffer"/> (0 when none).
    /// </summary>
    public int EditSelectionLength => _editField.SelectionLength;

    /// <summary>
    /// Widget ID whose inline edit was committed this frame (0 if none).
    /// </summary>
    public ulong CommittedEditId { get; private set; }

    /// <summary>
    /// Committed text from the latest inline edit.
    /// </summary>
    public string CommittedEditText { get; private set; } = "";

    /// <summary>
    /// Pointer position where the active drag started.
    /// </summary>
    public Vector2 DragOrigin { get; private set; }

    /// <summary>
    /// True while a widget is capturing pointer drag, scrollbar drag, or inline text editing.
    /// </summary>
    public bool CapturesPointer => HoldsPointer || EditingId != 0;

    /// <summary>
    /// True while a widget's press or scrollbar drag holds the pointer; a text box with the focus alone does not (a press beside it is the world's).
    /// </summary>
    internal bool HoldsPointer => ActiveId != 0 || _scrollDragId != 0;

    /// <summary>
    /// True while an inline editable label has keyboard focus.
    /// </summary>
    public bool CapturesKeyboard => EditingId != 0;

    /// <summary>
    /// True if a button or interactive element is currently hovered.
    /// </summary>
    public bool PointerOverInteractive => HoveredId != 0;

    /// <summary>
    /// True when the latest left press happened inside a kit widget this frame.
    /// </summary>
    bool _leftJustPressed;

    /// <summary>
    /// True when the latest left release happened this frame.
    /// </summary>
    bool _leftJustReleased;

    /// <summary>
    /// True when the latest right press happened inside a kit widget this frame.
    /// </summary>
    bool _rightJustPressed;

    /// <summary>
    /// True when the latest right release happened this frame.
    /// </summary>
    bool _rightJustReleased;

    /// <summary>
    /// True when the latest middle press happened inside a kit widget this frame.
    /// </summary>
    bool _middleJustPressed;

    bool _button4JustPressed;

    bool _button5JustPressed;

    /// <summary>
    /// Current animation clock passed in from <see cref="KitMotion.Time"/> (-1 before the first frame).
    /// </summary>
    float _time = -1f;

    /// <summary>
    /// Whether pointer is blocked by an overlaying floating window (e.g. <c>FaithfulScreens</c>).
    /// </summary>
    public bool BlockedByWindow { get; set; }

    /// <summary>
    /// The clip widgets are drawn under right now, in pointer pixels (<see cref="KitCanvas"/> binds the renderer's); null or answering null for
    /// the whole screen. <see cref="PointerIn"/> tests against it.
    /// </summary>
    public Func<UiRect?>? VisibleClip { get; set; }

    #endregion

    #region Frame Lifecycle

    /// <summary>
    /// Begins a new frame of hit-testing and focus collection; with <paramref name="instant"/> scroll views jump to their targets.
    /// </summary>
    public void BeginFrame(Vector2 pointer, float time, bool blockedByWindow, bool instant = false)
    {
        Pointer = pointer;
        _deltaTime = _time < 0f ? 1f / 60f : Math.Clamp(time - _time, 0f, 0.1f);
        _time = time;
        _instant = instant;
        BlockedByWindow = blockedByWindow;
        _hitRects.Clear();
        _overlayHitRects.Clear();
        _focusOrder.Clear();
        HoveredId = 0;
        HoveredTooltip = null;
        HoveredRect = default;
        PointerOverKit = false;
        _scrollHoverId = 0;
        _topSurface = PointerSurface.None;
    }

    /// <summary>
    /// Ends the current frame and clears one-shot click/wheel/commit events.
    /// </summary>
    public void EndFrame()
    {
        // A release ends the press even when its widget was not drawn this frame (a dragged Squads-tab portrait is skipped while it follows
        // the pointer, a moved member's tile changes id): left held, its id kept CapturesPointer on and the camera stopped turning.
        if (_leftJustReleased && !LeftDown) ActiveId = 0;

        _leftJustPressed = false;
        _leftJustReleased = false;
        _rightJustPressed = false;
        _rightJustReleased = false;
        _middleJustPressed = false;
        _button4JustPressed = false;
        _button5JustPressed = false;
        ClickedId = 0;
        DoubleClickedId = 0;
        RightClickedId = 0;
        CommittedEditId = 0;
        PendingWheel = 0f;
        KeepFrameOwner();
    }

    /// <summary>
    /// Whether <paramref name="button"/> is currently held down on a kit widget.
    /// </summary>
    public bool ButtonDown(MouseButton button) => button switch
    {
        MouseButton.Left => LeftDown,
        MouseButton.Right => RightDown,
        MouseButton.Middle => MiddleDown,
        MouseButton.Button4 => Button4Down,
        MouseButton.Button5 => Button5Down,
        _ => false
    };

    /// <summary>
    /// Whether <paramref name="button"/> went down inside a kit widget this frame.
    /// </summary>
    public bool ButtonJustPressed(MouseButton button) => button switch
    {
        MouseButton.Left => _leftJustPressed,
        MouseButton.Right => _rightJustPressed,
        MouseButton.Middle => _middleJustPressed,
        MouseButton.Button4 => _button4JustPressed,
        MouseButton.Button5 => _button5JustPressed,
        _ => false
    };

    /// <summary>
    /// Registers an interactive dock or panel bounding box so <see cref="Contains"/> detects pointer hits.
    /// </summary>
    public void RegisterHitArea(UiRect rect) => AddHitArea(rect, PointerSurface.Dock);

    /// <summary>
    /// Registers an interactive floating panel bounding box drawn above <c>FaithfulScreens</c> and popup overlays.
    /// </summary>
    public void RegisterOverlayHitArea(UiRect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        _overlayHitRects.Add(rect);
        AddHitArea(rect, PointerSurface.Window);
    }

    /// <summary>
    /// Adds a hit area of <paramref name="surface"/>'s kind; registered before its contents are drawn, it covers what was painted before it.
    /// </summary>
    void AddHitArea(UiRect rect, PointerSurface surface)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        _hitRects.Add(rect);
        if (!BlockedByWindow && rect.Contains(Pointer.X, Pointer.Y)) PointerOverKit = true;
        Cover(rect, surface);
    }

    /// <summary>
    /// Returns whether <paramref name="p"/> falls inside any registered HUD dock or native panel.
    /// </summary>
    public bool Contains(Vector2 p) => ContainsAny(_hitRects, p);

    /// <summary>
    /// Returns whether <paramref name="p"/> falls inside any floating native panel drawn above <c>FaithfulScreens</c> and popup overlays.
    /// </summary>
    public bool ContainsOverlay(Vector2 p) => ContainsAny(_overlayHitRects, p);

    /// <summary>
    /// Returns whether <paramref name="p"/> falls inside any rectangle in <paramref name="rects"/>.
    /// </summary>
    static bool ContainsAny(List<UiRect> rects, Vector2 p)
    {
        for (int i = 0; i < rects.Count; i++)
            if (rects[i].Contains(p.X, p.Y)) return true;

        return false;
    }

    #endregion

    #region Pointer Owner

    /// <summary>
    /// The surface painted last under the pointer so far this frame.
    /// </summary>
    PointerSurface _topSurface;

    /// <summary>
    /// The surface painted last under the pointer in the last finished frame. It covers everything painted before it there, so only its own
    /// tooltip shows (<see cref="TooltipRuntime"/>).
    /// </summary>
    public PointerSurface TopSurface { get; private set; }

    /// <summary>
    /// <see cref="HoveredTooltip"/> as the last finished frame ended: null when nothing set one, or a surface painted later covered its widget.
    /// </summary>
    public string? FrameTooltip { get; private set; }

    /// <summary>
    /// <see cref="HoveredRect"/> as the last finished frame ended: the widget <see cref="FrameTooltip"/> belongs to.
    /// </summary>
    public UiRect FrameTooltipRect { get; private set; }

    /// <summary>
    /// The item whose full tooltip shows in place of <see cref="FrameTooltip"/> as the last finished frame ended (<see cref="SetItemTooltip"/>);
    /// null when the widget showing <see cref="FrameTooltip"/> named no item.
    /// </summary>
    public InventoryItemView? FrameItem { get; private set; }

    /// <summary>
    /// Whether <see cref="FrameItem"/>'s tooltip should include the item's icon.
    /// </summary>
    public bool FrameItemIcon { get; private set; }

    /// <summary>
    /// The one way to record a surface painted at <paramref name="rect"/> in paint order: over the pointer it becomes the top surface, and the
    /// hover tooltip of whatever was painted before it there no longer shows. Hit areas call it when registered; faithful controls painted in
    /// between call <see cref="CoverWith(UiControl)"/>.
    /// </summary>
    public void Cover(UiRect rect, PointerSurface surface)
    {
        if (!rect.Contains(Pointer.X, Pointer.Y)) return;

        _topSurface = surface;
        HoveredTooltip = null;
        HoveredRect = default;
    }

    /// <summary>
    /// Records faithful control <paramref name="c"/> painted now: it covers what was painted before it when it is under the pointer and takes it,
    /// or shows a tooltip there (<see cref="FaithfulCovers"/>).
    /// </summary>
    public void CoverWith(UiControl c)
    {
        if (FaithfulCovers(c)) Cover(c.Bounds, PointerSurface.Faithful);
    }

    /// <summary>
    /// Records faithful <paramref name="controls"/> painted now (<see cref="CoverWith(UiControl)"/>); one control that covers is enough.
    /// </summary>
    public void CoverWith(IReadOnlyList<UiControl> controls)
    {
        for (int i = 0; i < controls.Count; i++)
        {
            if (!FaithfulCovers(controls[i])) continue;

            Cover(controls[i].Bounds, PointerSurface.Faithful);
            return;
        }
    }

    /// <summary>
    /// Whether faithful control <paramref name="c"/> owns the pointer once painted: it takes it (<see cref="MyGuiPresentation.Hits"/>), or it is a
    /// tooltip carrier under it, which <see cref="TooltipRuntime"/> shows though the hit test skips it.
    /// </summary>
    bool FaithfulCovers(UiControl c) =>
        MyGuiPresentation.Hits(c, Pointer.X, Pointer.Y) || TooltipRuntime.CarriesTooltip(c) && MyGuiPresentation.Under(c, Pointer.X, Pointer.Y);

    /// <summary>
    /// Keeps the finished frame's top surface and tooltip for the next frame's arrangement, which places the tooltip before anything is drawn.
    /// </summary>
    void KeepFrameOwner()
    {
        TopSurface = _topSurface;
        FrameTooltip = HoveredTooltip;
        FrameTooltipRect = HoveredRect;
        FrameItem = _hoveredItem;
        FrameItemIcon = _hoveredItemIcon;
    }

    #endregion

    #region External Event Feed

    /// <summary>
    /// Feeds a mouse press event; returns <see langword="true"/> if consumed by the native HUD/kit.
    /// </summary>
    public bool OnMouseDown(MouseButton button, Vector2 p, bool shift, bool ctrl, bool forceConsume = false)
    {
        Pointer = p;
        ShiftHeld = shift;
        CtrlHeld = ctrl;

        if (EditingId != 0 && !(_editRect.Width > 0f && _editRect.Contains(p.X, p.Y)))
        {
            CommitEdit();
            EditDragging = false;
        }
        if (!forceConsume && !Contains(p)) return false;

        if (button == MouseButton.Left)
        {
            LeftDown = true;
            _leftJustPressed = true;
            DragOrigin = p;
            return true;
        }

        if (button == MouseButton.Right)
        {
            RightDown = true;
            _rightJustPressed = true;
            return true;
        }

        if (button == MouseButton.Middle)
        {
            MiddleDown = true;
            _middleJustPressed = true;
            DragOrigin = p;
            return true;
        }

        if (button == MouseButton.Button4)
        {
            Button4Down = true;
            _button4JustPressed = true;
            DragOrigin = p;
            return true;
        }

        if (button == MouseButton.Button5)
        {
            Button5Down = true;
            _button5JustPressed = true;
            DragOrigin = p;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Feeds a mouse move event.
    /// </summary>
    public void OnMouseMove(Vector2 p) => Pointer = p;

    /// <summary>
    /// Feeds a mouse release event; returns <see langword="true"/> if a captured widget consumed it.
    /// </summary>
    public bool OnMouseUp(MouseButton button, Vector2 p, bool shift)
    {
        Pointer = p;
        ShiftHeld = shift;

        if (button == MouseButton.Left && LeftDown)
        {
            LeftDown = false;
            EditDragging = false;
            _leftJustReleased = true;
            bool consumed = ActiveId != 0 || _scrollDragId != 0 || Contains(p);
            if (_scrollDragId != 0)
            {
                if (ActiveId == _scrollDragId) ActiveId = 0;
                _scrollDragId = 0;
            }

            return consumed;
        }

        if (button == MouseButton.Right && RightDown)
        {
            RightDown = false;
            _rightJustReleased = true;
            return Contains(p);
        }

        if (button == MouseButton.Middle && MiddleDown)
        {
            MiddleDown = false;
            return true;
        }

        if (button == MouseButton.Button4 && Button4Down)
        {
            Button4Down = false;
            return Contains(p);
        }

        if (button == MouseButton.Button5 && Button5Down)
        {
            Button5Down = false;
            return Contains(p);
        }

        return false;
    }

    /// <summary>
    /// Feeds a wheel scroll event; returns <see langword="true"/> if <paramref name="p"/> is over a kit area.
    /// </summary>
    public bool OnWheel(Vector2 p, float steps)
    {
        Pointer = p;
        if (!Contains(p)) return false;
        PendingWheel += steps;
        return true;
    }

    /// <summary>
    /// Consumes and returns pending wheel steps when <see cref="Pointer"/> lies inside <paramref name="rect"/> and input is not blocked.
    /// </summary>
    public float ConsumeWheel(UiRect rect)
    {
        if (BlockedByWindow || MathF.Abs(PendingWheel) <= 0.001f || !PointerIn(rect)) return 0f;
        float w = PendingWheel;
        PendingWheel = 0f;
        return w;
    }

    /// <summary>
    /// Feeds a keyboard event for inline editing or Tab focus traversal.
    /// </summary>
    public bool OnKey(Key key, bool ctrl, bool shift)
    {
        if (EditingId != 0)
        {
            if (key == Key.Enter)
            {
                CommitEdit();
                return true;
            }

            if (key == Key.Escape)
            {
                CancelEdit();
                return true;
            }

            _editField.OnKey(key, shift, ctrl, ClipboardRead, ClipboardWrite);
            return true;
        }

        if (key == Key.Tab && FocusedId != 0 && _focusOrder.Count > 0)
        {
            FocusNext(shift);
            return true;
        }

        if ((key == Key.Enter || key == Key.Space) && FocusedId != 0)
        {
            ClickedId = FocusedId;
            PlayClick?.Invoke();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Feeds typed characters into an active inline <see cref="EditingId"/>.
    /// </summary>
    public bool OnText(char ch)
    {
        if (EditingId == 0) return false;
        if (!char.IsControl(ch)) _editField.Insert(ch.ToString());
        return true;
    }

    #endregion

    #region Widget Helpers

    /// <summary>
    /// The one way to test whether the pointer hovers <paramref name="rect"/> without a blocking window or active scrollbar drag, where the rect is
    /// visible (<see cref="PointerIn"/>).
    /// </summary>
    public bool Hovers(UiRect rect) => !BlockedByWindow && _scrollDragId == 0 && PointerIn(rect);

    /// <summary>
    /// The one way to test whether the pointer is over <paramref name="rect"/> where it is drawn: inside the rect and inside the clip it is drawn
    /// under (<see cref="VisibleClip"/>), so a row scrolled out of a clipped list takes no hover, click, wheel or drop. Windows and scrollbar drags
    /// are left to <see cref="Hovers"/>; a drag's drop target tests with this.
    /// </summary>
    public bool PointerIn(UiRect rect) => rect.Contains(Pointer.X, Pointer.Y) && PointerInClip();

    /// <summary>
    /// Whether the pointer lies inside <see cref="VisibleClip"/>; true without a clip.
    /// </summary>
    bool PointerInClip() => VisibleClip?.Invoke() is not { } clip || clip.Contains(Pointer.X, Pointer.Y);

    /// <summary>
    /// Records a hovered tooltip and its anchoring widget rectangle.
    /// </summary>
    public void SetTooltip(UiRect rect, string? tooltip)
    {
        if (string.IsNullOrEmpty(tooltip)) return;
        HoveredRect = rect;
        HoveredTooltip = tooltip;
    }

    /// <summary>
    /// The one way for a native widget to show an item's full tooltip, the one its inventory cell shows: while the pointer hovers
    /// <paramref name="rect"/>, <paramref name="item"/>'s tooltip, with <paramref name="text"/> as its plain tooltip text (<see cref="FrameItem"/>);
    /// nothing for a widget naming no item. With <paramref name="showIcon"/>, the tooltip also shows the item's icon above its name.
    /// </summary>
    public void SetItemTooltip(UiRect rect, string text, InventoryItemView? item, bool showIcon = false)
    {
        if (item is null || text.Length == 0 || !Hovers(rect)) return;

        SetTooltip(rect, text);
        _hoveredItem = item;
        _hoveredItemIcon = showIcon;
    }

    /// <summary>
    /// Evaluates hover, press, click, double-click, and right-click state for a widget at <paramref name="rect"/>.
    /// Set <paramref name="silent"/> to suppress the default click sound (e.g. for drag handles or widgets with their own sound).
    /// </summary>
    public (bool Hovered, bool Pressed, bool Clicked, bool DoubleClicked, bool RightClicked) Interact(
        ulong id, UiRect rect, string? tooltip = null, bool focusable = false, bool silent = false)
    {
        if (focusable) _focusOrder.Add(id);

        bool hovered = Hovers(rect);
        if (hovered)
        {
            HoveredId = id;
            HoveredRect = rect;
            if (!string.IsNullOrEmpty(tooltip)) HoveredTooltip = tooltip;
        }

        if (hovered && _leftJustPressed) ActiveId = id;

        bool pressed = ActiveId == id && LeftDown;
        bool clicked = ClickedId == id;
        bool dbl = DoubleClickedId == id;
        bool rightClicked = hovered && _rightJustPressed;

        if (ActiveId == id && _leftJustReleased)
        {
            ActiveId = 0;
            if (hovered)
            {
                clicked = true;
                ClickedId = id;
                if (!silent) PlayClick?.Invoke();

                if (_lastClickId == id && (_time - _lastClickTime) <= DoubleClickSeconds)
                {
                    dbl = true;
                    DoubleClickedId = id;
                    _lastClickId = 0;
                }
                else
                {
                    _lastClickId = id;
                    _lastClickTime = _time;
                }
            }
        }

        if (rightClicked) RightClickedId = id;
        return (hovered, pressed, clicked, dbl, rightClicked);
    }

    /// <summary>
    /// Updates and returns the smoothly eased scroll offset for a scroll well at <paramref name="rect"/>, handling mouse-wheel input and
    /// direct scrollbar-thumb dragging along the right edge of the well.
    /// </summary>
    public float Scroll(ulong id, UiRect rect, float contentHeight, float stepPx = 24f, float viewHeight = -1f, float barPadY = 4f,
        float barHitW = 14f)
    {
        float vh = viewHeight > 0f ? viewHeight : rect.Height;
        float maxScroll = MathF.Max(0f, contentHeight - vh);
        _scrollOffsets.TryGetValue(id, out float current);
        if (!_scrollTargets.TryGetValue(id, out float target)) target = current;

        target = Math.Clamp(target, 0f, maxScroll);
        current = Math.Clamp(current, 0f, maxScroll);

        if (maxScroll > 1f)
        {
            float trackTop = rect.Y + barPadY;
            float trackH = MathF.Max(16f, rect.Height - barPadY * 2f);
            float thumbH = Math.Clamp(trackH * (vh / contentHeight), MathF.Min(trackH, 20f), trackH);
            float room = MathF.Max(1f, trackH - thumbH);
            float hitW = MathF.Min(barHitW, rect.Width * 0.25f);
            var barZone = new UiRect(rect.X + rect.Width - hitW, rect.Y, hitW, rect.Height);
            bool overBar = !BlockedByWindow && PointerIn(barZone);

            if (overBar && (_scrollDragId == 0 || _scrollDragId == id)) _scrollHoverId = id;

            if (_scrollDragId == 0 && overBar && _leftJustPressed)
            {
                float thumbY = trackTop + (current / maxScroll) * room;
                _scrollDragId = id;
                ActiveId = id;
                _scrollDragGrabOffset = Pointer.Y >= thumbY && Pointer.Y <= thumbY + thumbH
                    ? Pointer.Y - thumbY
                    : thumbH * 0.5f;
            }

            if (_scrollDragId == id)
            {
                if (!LeftDown)
                {
                    _scrollDragId = 0;
                    if (ActiveId == id) ActiveId = 0;
                }
                else
                {
                    float dragged = Math.Clamp((Pointer.Y - _scrollDragGrabOffset - trackTop) / room * maxScroll, 0f, maxScroll);
                    target = current = dragged;
                }
            }
            else if (!BlockedByWindow && PendingWheel != 0f && PointerIn(rect))
            {
                target = Math.Clamp(target - PendingWheel * stepPx, 0f, maxScroll);
                PendingWheel = 0f;
            }
        }
        else if (_scrollDragId == id)
        {
            _scrollDragId = 0;
            if (ActiveId == id) ActiveId = 0;
        }

        if (_scrollDragId != id) current = Math.Clamp(EaseScroll(current, target, _deltaTime, _instant), 0f, maxScroll);

        _scrollTargets[id] = target;
        _scrollOffsets[id] = current;
        return current;
    }

    /// <summary>
    /// A shown scroll offset eased <paramref name="dt"/> seconds toward <paramref name="target"/>, landing on it within 0.15 px, or at once when
    /// <paramref name="instant"/>.
    /// </summary>
    internal static float EaseScroll(float current, float target, float dt, bool instant)
    {
        current += (target - current) * KitMotion.Smoothing(dt, 0.05f, instant);
        return MathF.Abs(target - current) < 0.15f ? target : current;
    }

    /// <summary>
    /// Returns the hover, drag, and current scroll offset state of scrollbar <paramref name="id"/> for unified rendering in <see cref="KitCanvas"/>.
    /// </summary>
    public (bool Hovered, bool Dragging, float Offset) ScrollbarState(ulong id)
    {
        _scrollOffsets.TryGetValue(id, out float offset);
        return (_scrollHoverId == id, _scrollDragId == id, offset);
    }

    /// <summary>
    /// Returns the current smoothed scroll offset for <paramref name="id"/>, or 0 when never scrolled.
    /// </summary>
    public float ScrollOffset(ulong id) => _scrollOffsets.GetValueOrDefault(id);

    /// <summary>
    /// True when any scroll container is still easing toward its target offset.
    /// </summary>
    public bool HasAnimatingScroll()
    {
        foreach (KeyValuePair<ulong, float> entry in _scrollOffsets)
        {
            if (_scrollTargets.TryGetValue(entry.Key, out float target) && MathF.Abs(target - entry.Value) >= 0.15f)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Sets both the current and target scroll offsets of <paramref name="id"/> immediately (used to snap logs to their newest entry).
    /// </summary>
    public void SetScroll(ulong id, float offset)
    {
        float clamped = MathF.Max(0f, offset);
        _scrollOffsets[id] = clamped;
        _scrollTargets[id] = clamped;
    }

    /// <summary>
    /// Moves both the current and target scroll offsets of <paramref name="id"/> by <paramref name="delta"/>, not above 0, keeping any easing
    /// between them (used to hold a log's lines in view when its oldest ones are dropped).
    /// </summary>
    public void MoveScroll(ulong id, float delta)
    {
        float current = _scrollOffsets.GetValueOrDefault(id);
        float target = _scrollTargets.GetValueOrDefault(id, current);

        _scrollOffsets[id] = MathF.Max(0f, current + delta);
        _scrollTargets[id] = MathF.Max(0f, target + delta);
    }

    /// <summary>
    /// Begins inline text editing for <paramref name="id"/> initialized to <paramref name="initial"/>.
    /// </summary>
    public void BeginEdit(ulong id, string initial, UiRect rect = default)
    {
        EditingId = id;
        _editField.Set(initial ?? "");
        _editRect = rect;
        EditDragging = false;
    }

    /// <summary>
    /// Updates the screen bounds of the active inline edit box so clicks outside commit editing cleanly.
    /// </summary>
    public void SetEditRect(UiRect rect) => _editRect = rect;

    /// <summary>
    /// Places the caret at <paramref name="index"/> (extending the selection when <paramref name="extend"/> is true) and optionally begins drag
    /// selection.
    /// </summary>
    public void PlaceEditCaret(int index, bool extend, bool startDrag = false)
    {
        _editField.Place(index, extend);
        if (startDrag) EditDragging = true;
    }

    /// <summary>
    /// Selects the word around <paramref name="index"/> on double-click.
    /// </summary>
    public void SelectEditWord(int index)
    {
        _editField.SelectWord(index);
        EditDragging = false;
    }

    /// <summary>
    /// Commits the active inline edit.
    /// </summary>
    public void CommitEdit()
    {
        if (EditingId == 0) return;
        CommittedEditId = EditingId;
        CommittedEditText = _editField.Text.Trim();
        EditingId = 0;
        EditDragging = false;
        _editRect = default;
    }

    /// <summary>
    /// Cancels the active inline edit without committing.
    /// </summary>
    public void CancelEdit()
    {
        EditingId = 0;
        _editField.Set("");
        EditDragging = false;
        _editRect = default;
    }

    /// <summary>
    /// Moves keyboard focus forward or backward through registered focusable widgets.
    /// </summary>
    public void FocusNext(bool backwards)
    {
        if (_focusOrder.Count == 0) return;
        int idx = _focusOrder.IndexOf(FocusedId);
        if (idx < 0) FocusedId = backwards ? _focusOrder[^1] : _focusOrder[0];
        else FocusedId = _focusOrder[(idx + (backwards ? -1 : 1) + _focusOrder.Count) % _focusOrder.Count];
    }

    #endregion
}
