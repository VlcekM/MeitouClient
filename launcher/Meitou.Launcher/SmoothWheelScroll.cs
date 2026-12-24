using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Meitou.Launcher;

/// <summary>
/// Smooth mouse-wheel scrolling across the launcher: each wheel notch advances a target offset and eases the hovered <see cref="ScrollViewer"/>
/// towards it frame by frame (vertically on wheel, horizontally on Shift+wheel). Automatically hands off if the user drags a scrollbar thumb.
/// </summary>
sealed class SmoothWheelScroll
{
    #region Constants and state

    /// <summary>
    /// Pixels scrolled per mouse-wheel notch.
    /// </summary>
    const double NotchPixels = 100;

    /// <summary>
    /// Exponential decay rate towards the target offset (higher is snappier).
    /// </summary>
    const double Smoothing = 16;

    /// <summary>
    /// External offset jump (e.g. scrollbar drag or programmatic scroll) above which easing yields immediately.
    /// </summary>
    const double ExternalJumpTolerance = 2.0;

    /// <summary>
    /// Window or root control whose descendant scroll viewers are smoothed.
    /// </summary>
    readonly Control _root;

    /// <summary>
    /// Currently easing scroll viewers with their target and last-written offsets.
    /// </summary>
    readonly Dictionary<ScrollViewer, EaseState> _active = [];

    /// <summary>
    /// Whether the animation frame loop is currently scheduled.
    /// </summary>
    bool _running;

    /// <summary>
    /// Timestamp of the previous animation frame.
    /// </summary>
    TimeSpan? _lastFrame;

    /// <summary>
    /// Per-viewer smooth-scroll animation state.
    /// </summary>
    sealed class EaseState(bool horizontal, double target, double lastWritten)
    {
        /// <summary>
        /// True when easing <c>Offset.X</c>; false when easing <c>Offset.Y</c>.
        /// </summary>
        public bool Horizontal { get; set; } = horizontal;

        /// <summary>
        /// Destination scroll offset in pixels.
        /// </summary>
        public double Target { get; set; } = target;

        /// <summary>
        /// Offset last written by this smoother, used to detect manual scrollbar drags.
        /// </summary>
        public double LastWritten { get; set; } = lastWritten;
    }

    #endregion

    #region Attachment and wheel handling

    /// <summary>
    /// Attaches global smooth mouse-wheel scrolling to <paramref name="root"/> (typically <see cref="MainWindow"/>).
    /// </summary>
    public static SmoothWheelScroll Attach(Control root) => new(root);

    /// <summary>
    /// Takes over mouse-wheel events under <paramref name="root"/> before individual scroll viewers snap-scroll.
    /// </summary>
    public SmoothWheelScroll(Control root)
    {
        _root = root;
        root.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Routes vertical wheel and horizontal Shift+wheel notches to the innermost scrollable <see cref="ScrollViewer"/> under the pointer.
    /// </summary>
    void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        bool horizontal = e.KeyModifiers == KeyModifiers.Shift;
        if (!horizontal && e.KeyModifiers != KeyModifiers.None) return;

        double delta = horizontal ? (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) : e.Delta.Y;
        if (delta == 0) return;

        var viewer = FindTargetViewer(e.Source as Visual, horizontal, delta);
        if (viewer is null) return;

        double max = MaxOffset(viewer, horizontal);
        double current = CurrentOffset(viewer, horizontal);
        double from = _active.TryGetValue(viewer, out var state) && state.Horizontal == horizontal
            ? state.Target
            : current;
        double target = Math.Clamp(from - delta * NotchPixels, 0, max);

        _active[viewer] = new EaseState(horizontal, target, current);
        e.Handled = true;
        StartLoop();
    }

    /// <summary>
    /// Finds the innermost <see cref="ScrollViewer"/> above <paramref name="source"/> that can scroll along the requested axis and direction
    /// (falling back to the innermost scrollable viewer along that axis so edge notches do not jump-scroll).
    /// </summary>
    ScrollViewer? FindTargetViewer(Visual? source, bool horizontal, double delta)
    {
        ScrollViewer? fallback = null;
        for (var v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is not ScrollViewer viewer) continue;
            if (!AxisEnabled(viewer, horizontal)) continue;

            double max = MaxOffset(viewer, horizontal);
            if (max <= 0.5) continue;

            fallback ??= viewer;
            double pos = _active.TryGetValue(viewer, out var s) && s.Horizontal == horizontal ? s.Target : CurrentOffset(viewer, horizontal);
            bool canMove = delta > 0 ? pos > 0.5 : pos < max - 0.5;
            if (canMove) return viewer;
        }

        return fallback;
    }

    /// <summary>
    /// Whether <paramref name="viewer"/> allows scrolling on the requested axis.
    /// </summary>
    static bool AxisEnabled(ScrollViewer viewer, bool horizontal) =>
        (horizontal ? viewer.HorizontalScrollBarVisibility : viewer.VerticalScrollBarVisibility) != ScrollBarVisibility.Disabled;

    /// <summary>
    /// Maximum scroll offset of <paramref name="viewer"/> on the requested axis.
    /// </summary>
    static double MaxOffset(ScrollViewer viewer, bool horizontal) =>
        horizontal
            ? Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width)
            : Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);

    /// <summary>
    /// Current scroll offset of <paramref name="viewer"/> on the requested axis.
    /// </summary>
    static double CurrentOffset(ScrollViewer viewer, bool horizontal) => horizontal ? viewer.Offset.X : viewer.Offset.Y;

    #endregion

    #region Animation loop

    /// <summary>
    /// Starts requesting animation frames while at least one viewer is easing.
    /// </summary>
    void StartLoop()
    {
        if (_running) return;

        _running = true;
        _lastFrame = null;
        RequestFrame();
    }

    /// <summary>
    /// Schedules the next frame on the top-level window.
    /// </summary>
    void RequestFrame()
    {
        if (TopLevel.GetTopLevel(_root) is { } top) top.RequestAnimationFrame(OnFrame);
        else
        {
            _active.Clear();
            _running = false;
        }
    }

    /// <summary>
    /// Advances every active smooth-scroll animation by one frame and retires any that have landed, detached or been overridden by a drag.
    /// </summary>
    void OnFrame(TimeSpan now)
    {
        if (_active.Count == 0)
        {
            _running = false;
            return;
        }

        double seconds = _lastFrame is { } last ? Math.Min(0.05, (now - last).TotalSeconds) : 1 / 60.0;
        _lastFrame = now;
        double alpha = 1 - Math.Exp(-Smoothing * seconds);

        List<ScrollViewer>? finished = null;
        foreach (var (viewer, state) in _active)
        {
            if (TopLevel.GetTopLevel(viewer) is null || !viewer.IsEffectivelyVisible)
            {
                (finished ??= []).Add(viewer);
                continue;
            }

            double current = CurrentOffset(viewer, state.Horizontal);
            if (Math.Abs(current - state.LastWritten) > ExternalJumpTolerance)
            {
                // Scrollbar thumb drag or programmatic jump took control: stop fighting it.
                (finished ??= []).Add(viewer);
                continue;
            }

            double max = MaxOffset(viewer, state.Horizontal);
            state.Target = Math.Clamp(state.Target, 0, max);

            double next;
            if (Math.Abs(state.Target - current) < 0.5)
            {
                next = state.Target;
                (finished ??= []).Add(viewer);
            }
            else
            {
                next = current + (state.Target - current) * alpha;
            }

            viewer.Offset = state.Horizontal ? viewer.Offset.WithX(next) : viewer.Offset.WithY(next);
            state.LastWritten = CurrentOffset(viewer, state.Horizontal);
        }

        if (finished is not null)
        {
            foreach (var v in finished) _active.Remove(v);
        }

        if (_active.Count > 0) RequestFrame();
        else _running = false;
    }

    #endregion
}
