using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Settings;

/// <summary>
/// The settings window's position, drag, minimize / restore bar and opacity.
/// </summary>
sealed class SettingsWindow(SettingsMenu menu)
{
    #region State

    /// <summary>
    /// The minimized bar's width and height, in the menu's units.
    /// </summary>
    const float MinimizedWidth = 240, MinimizedHeight = 30;

    /// <summary>
    /// Seconds between two title-bar presses to count as a double-click (re-centre when expanded, restore when minimized).
    /// </summary>
    const double DoubleClickSeconds = 0.35;

    /// <summary>
    /// The window's offset from the screen's centre, in the menu's units.
    /// </summary>
    Vector2 _offset;

    /// <summary>
    /// While the title bar is dragged, the pointer where the drag began (pixels) and the window's offset then (menu units).
    /// </summary>
    Vector2? _dragGrab;

    /// <summary>
    /// The window's offset when the current drag began, in the menu's units.
    /// </summary>
    Vector2 _dragStartOffset;

    /// <summary>
    /// The pointer's latest place during a drag, where a drag clamped at a screen edge is re-anchored (<see cref="KeepOffset"/>).
    /// </summary>
    Vector2 _lastDragAt;

    /// <summary>
    /// Stopwatch timestamp of the last title-bar press, for double-click detection.
    /// </summary>
    long _lastBarClick;

    /// <summary>
    /// The opacity slider shared by the header bar and the Interface page, made on first use.
    /// </summary>
    Slider? _opacitySlider;

    /// <summary>
    /// Whether the settings window is collapsed to its floating title bar (world unpaused and input passes around it).
    /// </summary>
    internal bool Minimized { get; private set; }

    /// <summary>
    /// How the Graphics page positions the settings window: normal, docked left, or docked right (remembered in config).
    /// </summary>
    internal GraphicsDockMode DockMode => menu.Config.GraphicsWindowDock;

    /// <summary>
    /// Whether the docked Graphics panel sits on the right edge of the screen instead of the left.
    /// </summary>
    internal bool DockRight => DockMode == GraphicsDockMode.Right;

    /// <summary>
    /// Cycles the Graphics settings window position through Normal, Left, and Right, saving the choice in config.
    /// </summary>
    internal void CycleDockMode()
    {
        var previous = DockMode;
        menu.Config.GraphicsWindowDock = previous switch
        {
            GraphicsDockMode.Normal => GraphicsDockMode.Left,
            GraphicsDockMode.Left => GraphicsDockMode.Right,
            _ => GraphicsDockMode.Normal,
        };

        if (previous == GraphicsDockMode.Normal && menu.Motion.DockProgress <= 0.01f)
            menu.Motion.DockSideProgress = 0f;

        menu.SyncHudVisibility();
    }

    /// <summary>
    /// Whether the title bar is being dragged now.
    /// </summary>
    internal bool Dragging => _dragGrab is not null;

    /// <summary>
    /// The minimized bar's bounds as the last frame drew it, pixels.
    /// </summary>
    internal UiRect MinimizedBounds { get; private set; }

    /// <summary>
    /// The window's opacity, clamped to [<see cref="UserConfig.MinSettingsOpacity"/>, 1].
    /// </summary>
    internal float Opacity => Math.Clamp(menu.Config.SettingsOpacity, UserConfig.MinSettingsOpacity, 1);

    /// <summary>
    /// The full-screen backdrop's alpha: 0.64 at full opacity, fading out to 0 at 35% opacity or when docked on Graphics so the live world shows unobstructed.
    /// </summary>
    internal float BackdropAlpha => 0.64f * Math.Clamp((Opacity - 0.35f) / 0.65f, 0, 1) * (1f - menu.Dock);

    /// <summary>
    /// The opacity slider (25% to 100%, in 5% steps, default 100%).
    /// </summary>
    internal Slider OpacitySlider => _opacitySlider ??= new("Settings window opacity", UserConfig.MinSettingsOpacity, 1,
        () => Opacity, SetOpacity, "0.00", Text: v => $"{v * 100:0}%", Faithful: 1, Scale: 100, Step: 0.05f);

    /// <summary>
    /// Sets the window's opacity, rounded to 5% and clamped, into <see cref="UserConfig.SettingsOpacity"/>.
    /// </summary>
    internal void SetOpacity(float value) =>
        menu.Config.SettingsOpacity = Math.Clamp(MathF.Round(value * 20) / 20, UserConfig.MinSettingsOpacity, 1);

    /// <summary>
    /// Returns the window to the centre of the screen.
    /// </summary>
    internal void ResetPosition() => _offset = Vector2.Zero;

    /// <summary>
    /// Collapses the window to its floating title bar (unpausing the world) or restores it (re-pausing).
    /// </summary>
    internal void SetMinimized(bool value)
    {
        if (Minimized == value) return;

        Minimized = value;
        _dragGrab = null;
        menu.ActiveChoice = null;
        menu.Rebinding = null;
        menu.ResetPending = false;
        menu.PendingAction = null;
        menu.PresetNaming.Open = false;
        menu.Search.Focused = false;
        menu.ModsPage.FilterFocused = false;
        menu.EditingNumber = null;
        menu.TextEdit.Cancel();
        menu.Focus = -1;

        if (menu.MenuOpen) menu.Player.SetSettingsOpen(!value);
        menu.SyncHudVisibility();
    }

    #endregion

    #region Layout and drag

    /// <summary>
    /// Places the full window (and the minimized bar) within a <paramref name="width"/> × <paramref name="height"/> screen at
    /// <paramref name="scale"/>, clamped so the window stays on screen, and applies the opening slide <paramref name="slideOffset"/>.
    /// </summary>
    internal UiRect Place(int width, int height, float scale, float slideOffset)
    {
        float w = MathF.Round(menu.WindowWidth * scale), h = MathF.Round(menu.WindowHeight * scale);
        float centerX = (width - w) / 2, centerY = (height - h) / 2;
        float rawX = centerX + _offset.X * scale, rawY = centerY + _offset.Y * scale;
        float freeX = Math.Clamp(rawX, 0, Math.Max(0, width - w));
        float freeY = Math.Clamp(rawY, 0, Math.Max(0, height - h));

        float dock = menu.Dock;
        if (!Minimized && dock <= 0.001f && scale > 0)
            KeepOffset(new(rawX, rawY), new(freeX, freeY), new(centerX, centerY), scale);

        float dockMargin = MathF.Round(12 * scale);
        float leftDockX = Math.Clamp(dockMargin, 0, Math.Max(0, width - w));
        float rightDockX = Math.Clamp(width - w - dockMargin, 0, Math.Max(0, width - w));
        float dockX = leftDockX + (rightDockX - leftDockX) * menu.DockSide;
        float dockY = Math.Clamp(dockMargin, 0, Math.Max(0, height - h));
        float x = freeX + (dockX - freeX) * dock;
        float y = freeY + (dockY - freeY) * dock;

        float barW = MathF.Round(MinimizedWidth * scale), barH = MathF.Round(MinimizedHeight * scale);
        float rawBarX = centerX + _offset.X * scale, rawBarY = centerY + _offset.Y * scale;
        float barX = Math.Clamp(rawBarX, 0, Math.Max(0, width - barW));
        float barY = Math.Clamp(rawBarY, 0, Math.Max(0, height - barH));

        if (Minimized && scale > 0) KeepOffset(new(rawBarX, rawBarY), new(barX, barY), new(centerX, centerY), scale);

        MinimizedBounds = new(MathF.Round(barX), MathF.Round(barY), barW, barH);

        return new(MathF.Round(x), MathF.Round(y) + slideOffset, w, h);
    }

    /// <summary>
    /// Starts dragging the window when <paramref name="at"/> lands on its title bar (or minimized bar); a double-click re-centres an expanded
    /// window or restores a minimized one.
    /// </summary>
    internal bool BeginDrag(Vector2 at)
    {
        if (menu.GraphicsDocked) return false;

        var bar = Minimized ? MinimizedBounds : menu.Canvas.R(0, 0, menu.WindowWidth, SettingsMenu.HeaderHeight);
        if (!bar.Contains(at.X, at.Y)) return false;

        long now = Stopwatch.GetTimestamp();
        bool doubleClick = _lastBarClick != 0 && Stopwatch.GetElapsedTime(_lastBarClick, now).TotalSeconds <= DoubleClickSeconds;
        _lastBarClick = doubleClick ? 0 : now;

        if (doubleClick)
        {
            if (Minimized) SetMinimized(false);
            else ResetPosition();
            return true;
        }

        _dragGrab = at;
        _lastDragAt = at;
        _dragStartOffset = _offset;
        return true;
    }

    /// <summary>
    /// Moves the window with the dragged pointer.
    /// </summary>
    internal void DragMove(Vector2 at)
    {
        if (_dragGrab is not { } grab || menu.Scale <= 0) return;

        _lastDragAt = at;
        _offset = _dragStartOffset + (at - grab) / menu.Scale;
    }

    /// <summary>
    /// Ends an active window drag; true when one was running.
    /// </summary>
    internal bool EndDrag()
    {
        bool had = _dragGrab is not null;
        _dragGrab = null;
        return had;
    }

    /// <summary>
    /// Keeps the offset (from the centred place <paramref name="center"/>) where the window or the minimized bar was placed, at
    /// <paramref name="placed"/> rather than the unclamped <paramref name="raw"/>, and re-anchors a running drag on each clamped axis
    /// (<see cref="Ui.Hud.MeitouPanelHelpers.ReanchorDrag"/>), so pulling back from a screen edge moves the window at once (#2677).
    /// </summary>
    void KeepOffset(Vector2 raw, Vector2 placed, Vector2 center, float scale)
    {
        _offset = new((placed.X - center.X) / scale, (placed.Y - center.Y) / scale);
        if (_dragGrab is not { } grab) return;

        Ui.Hud.MeitouPanelHelpers.ReanchorDrag(raw, placed, _lastDragAt, _offset, ref grab, ref _dragStartOffset);
        _dragGrab = grab;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Logical X and width of the header search box, smoothly narrowing while the panel is docked on Graphics and leaving space for the
    /// Graphics position toggle button.
    /// </summary>
    internal (float X, float Width) SearchBoxSlot()
    {
        float dock = menu.Dock;
        float searchW = 220 - 84 * dock;
        float dockSlot = menu.OnGraphicsPage || dock > 0.01f ? 28 : 0;
        float rightEdge = menu.WindowWidth - 64 - dockSlot - 6;
        return (rightEdge - searchW, searchW);
    }

    /// <summary>
    /// The compact opacity slider, Graphics position toggle (on Graphics) and minimize button in the full window's header bar.
    /// </summary>
    internal void DrawHeaderControls()
    {
        DrawHeaderOpacity();
        if (menu.OnGraphicsPage || menu.Dock > 0.01f) DrawDockModeButton();
        DrawMinimizeButton();
    }

    /// <summary>
    /// The compact opacity slider in the header bar (between the title and the search box).
    /// </summary>
    void DrawHeaderOpacity()
    {
        var canvas = menu.Canvas;
        var slider = OpacitySlider;
        float dock = menu.Dock;
        var (searchX, _) = SearchBoxSlot();

        float pctW = 32;
        float pctX = searchX - 8 - pctW;
        float trackW = 72 - 18 * dock;
        float trackX = pctX - 4 - trackW;
        float labelW = 48;
        float labelX = trackX - 6 - labelW;

        canvas.Text("Opacity", canvas.R(labelX, 7, labelW, 22), 12.5f, SettingsCanvas.MutedInk, "Right VCenter");

        var hit = canvas.R(trackX - 4, 7, trackW + 8, 22);
        bool hovered = hit.Contains(menu.Pointer.X, menu.Pointer.Y);
        var track = canvas.R(trackX, 14.5f, trackW, 7f);
        SliderControls.Groove(menu.Controls, track, slider.Fraction, locked: false, menu.Scale);
        SliderControls.Knob(menu.Controls, track, slider.Fraction, locked: false, hovered, canvas.Meitou, menu.Scale, compact: true);

        string percent = ((int)MathF.Round(Opacity * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        canvas.Text(percent, canvas.R(pctX, 7, pctW, 22), 12.5f, SettingsCanvas.MainInk, "Right VCenter", translate: false);

        menu.Hits.Add(new(hit, () => { }, slider, track, "Opacity"));
    }

    /// <summary>
    /// The three-state Graphics position toggle in the header bar, cycling through Normal, Dock left, and Dock right.
    /// </summary>
    void DrawDockModeButton()
    {
        var canvas = menu.Canvas;
        float s = menu.Scale;
        int start = menu.Controls.Count;
        var at = canvas.R(menu.WindowWidth - 92, 6, 24, 24);
        bool interactive = menu.OnGraphicsPage;
        bool hovered = interactive && at.Contains(menu.Pointer.X, menu.Pointer.Y);

        canvas.Surface(at, "button", hovered && menu.PointerDown, hovered);

        float boxW = MathF.Round(12 * s), boxH = MathF.Round(9 * s);
        float border = MathF.Max(1, MathF.Round(1.2f * s));
        var box = new UiRect(MathF.Round(at.X + (at.Width - boxW) / 2), MathF.Round(at.Y + (at.Height - boxH) / 2), boxW, boxH);
        var ink = hovered ? SettingsCanvas.LightInk : SettingsCanvas.MainInk;
        var fill = hovered ? SettingsCanvas.Brass : ink;

        canvas.Rect(box with { Height = border }, ink);
        canvas.Rect(box with { Y = box.Y + box.Height - border, Height = border }, ink);
        canvas.Rect(box with { Width = border }, ink);
        canvas.Rect(box with { X = box.X + box.Width - border, Width = border }, ink);

        // Filled shape shows the next state clicking will switch to: left bar, right bar, or centred normal window.
        float innerH = MathF.Max(1, box.Height - border * 2);
        if (DockMode == GraphicsDockMode.Right)
        {
            float padX = MathF.Max(2, MathF.Round(2.5f * s));
            float padY = MathF.Max(1.5f, MathF.Round(2f * s));
            canvas.Rect(new(box.X + padX, box.Y + padY, MathF.Max(2, box.Width - padX * 2), MathF.Max(2, box.Height - padY * 2)), fill);
        }
        else
        {
            float barW = MathF.Max(2, MathF.Round(4 * s));
            float barX = DockMode == GraphicsDockMode.Normal ? box.X + border : box.X + box.Width - border - barW;
            canvas.Rect(new(barX, box.Y + border, barW, innerH), fill);
        }

        if (!interactive) menu.Motion.Opacity(start, menu.Dock);

        if (interactive)
        {
            string label = DockMode switch
            {
                GraphicsDockMode.Normal => "Dock left",
                GraphicsDockMode.Left => "Dock right",
                _ => "Restore",
            };
            menu.Hits.Add(new(at, CycleDockMode, Label: label));
        }
    }

    /// <summary>
    /// The minimize button in the header bar, left of the close button.
    /// </summary>
    void DrawMinimizeButton()
    {
        var canvas = menu.Canvas;
        var at = canvas.R(menu.WindowWidth - 64, 6, 24, 24);
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y);

        canvas.Surface(at, "button", hovered && menu.PointerDown, hovered);

        float lineW = MathF.Round(10 * menu.Scale), lineH = MathF.Max(2, MathF.Round(2 * menu.Scale));
        var line = new UiRect(MathF.Round(at.X + (at.Width - lineW) / 2), MathF.Round(at.Y + at.Height * 0.62f), lineW, lineH);
        canvas.Rect(line, hovered ? SettingsCanvas.LightInk : SettingsCanvas.MainInk);

        menu.Hits.Add(new(at, () => SetMinimized(true), Label: "Minimise"));
    }

    /// <summary>
    /// The floating bar shown while minimized: title, restore button and close button.
    /// </summary>
    internal void DrawMinimized()
    {
        var canvas = menu.Canvas;
        var bar = MinimizedBounds;
        float s = menu.Scale;
        bool barHovered = bar.Contains(menu.Pointer.X, menu.Pointer.Y);

        canvas.Surface(bar, "window");

        if (!canvas.Meitou)
        {
            menu.Controls.Add(new("settings-header", "Panel",
                new(bar.X + 4 * s, bar.Y + 2 * s, bar.Width - 8 * s, bar.Height - 4 * s),
                "", "", "Kenshi_GenericWindowHeaderSkin", true, new Dictionary<string, string>(), Vector4.Zero, Pickable: false));
        }

        if (barHovered)
        {
            float border = MathF.Max(1, MathF.Round(s));
            var edge = SettingsCanvas.Brass with { W = 0.6f };
            canvas.Rect(bar with { Height = border }, edge);
            canvas.Rect(bar with { Y = bar.Y + bar.Height - border, Height = border }, edge);
            canvas.Rect(bar with { Width = border }, edge);
            canvas.Rect(bar with { X = bar.X + bar.Width - border, Width = border }, edge);
        }

        canvas.Text("Settings", new(bar.X + 12 * s, bar.Y + 2 * s, bar.Width - 72 * s, bar.Height - 4 * s), 15.5f, SettingsCanvas.LightInk);

        var restore = new UiRect(MathF.Round(bar.X + bar.Width - 56 * s), MathF.Round(bar.Y + 3 * s), MathF.Round(24 * s), MathF.Round(24 * s));
        DrawRestoreButton(restore);

        var close = new UiRect(MathF.Round(bar.X + bar.Width - 28 * s), MathF.Round(bar.Y + 3 * s), MathF.Round(24 * s), MathF.Round(24 * s));
        menu.Controls.Add(new("settings-close", "Button", close, "", "settings:close", "Kenshi_CloseButtonSkin", true,
            new Dictionary<string, string>(), Vector4.Zero));
        menu.Hits.Add(new(close, () => menu.Visible = false, Label: "Close"));
    }

    /// <summary>
    /// The restore button on the minimized bar: a small window-outline glyph.
    /// </summary>
    void DrawRestoreButton(UiRect at)
    {
        var canvas = menu.Canvas;
        float s = menu.Scale;
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y);

        canvas.Surface(at, "button", hovered && menu.PointerDown, hovered);

        float boxW = MathF.Round(12 * s), boxH = MathF.Round(10 * s);
        float border = MathF.Max(1, MathF.Round(1.5f * s));
        var box = new UiRect(MathF.Round(at.X + (at.Width - boxW) / 2), MathF.Round(at.Y + (at.Height - boxH) / 2), boxW, boxH);
        var ink = hovered ? SettingsCanvas.LightInk : SettingsCanvas.MainInk;

        canvas.Rect(box with { Height = MathF.Max(2, MathF.Round(2.5f * s)) }, ink);
        canvas.Rect(box with { Y = box.Y + box.Height - border, Height = border }, ink);
        canvas.Rect(box with { Width = border }, ink);
        canvas.Rect(box with { X = box.X + box.Width - border, Width = border }, ink);

        menu.Hits.Add(new(at, () => SetMinimized(false), Label: "Restore"));
    }

    #endregion
}
