using Meitou.Game.Rendering.Frame;
using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// Full screen through GLFW on the monitor <see cref="GlfwMonitors.Target"/> picks, keeping the windowed place to go back to: off Windows the
/// borderless full screen (<see cref="BorderlessFullScreen"/>), asked of the window manager; everywhere the Exclusive screen mode
/// (<see cref="ScreenModes"/>), at a video mode of its own.
/// </summary>
static class WindowManagerFullScreen
{
    /// <summary>
    /// The window's place before full screen, put back when it leaves (one window per process: the game or the viewer).
    /// </summary>
    static Vector2D<int> s_windowedPosition, s_windowedSize;
    /// <summary>
    /// The video mode size the Exclusive screen mode asked for, kept for a move to another monitor; null: the monitor's current mode.
    /// </summary>
    static Vector2D<int>? s_size;

    /// <summary>
    /// Whether the window is in the Exclusive screen mode (entered with <c>exclusive</c>), not the borderless full screen of a platform without one.
    /// </summary>
    public static bool Exclusive { get; private set; }

    /// <summary>
    /// Whether the window is full screen on a monitor, asked of GLFW: on KDE (Wayland and XWayland) a window maximized before going full screen stays
    /// maximized in it (Observed 2026-10-25), and Silk.NET's WindowState, which checks Maximized first, then says Maximized (Verified: Silk.NET 2.23
    /// GlfwWindow.CoreWindowState).
    /// </summary>
    public static unsafe bool IsOn(IWindow window) => window.Native?.Glfw is { } handle
        ? GlfwProvider.GLFW.Value.GetWindowMonitor((WindowHandle*)handle) != null
        : window.WindowState == WindowState.Fullscreen;

    /// <summary>
    /// Full screen on monitor <paramref name="monitorIndex"/>, else (with <paramref name="followWindow"/>) the window's, else the primary; through
    /// Silk.NET without a GLFW window. <paramref name="exclusive"/>: the Exclusive screen mode, at the video mode of size <paramref name="size"/>
    /// (the monitor's current one when null or when the monitor has none of that size).
    /// </summary>
    public static void Enter(IWindow window, int? monitorIndex, bool followWindow, bool exclusive = false, Vector2D<int>? size = null)
    {
        (Exclusive, s_size) = (false, exclusive ? size : null);
        var monitor = window.Monitor ?? Silk.NET.Windowing.Monitor.GetMainMonitor(window);
        var modeSize = monitor.VideoMode.Resolution ?? monitor.Bounds.Size;

        // Shown first on Wayland: GLFW ignores showing a full-screen window, and there going full screen doesn't show it either (X11 maps it
        // itself).
        if (window.Native?.Wayland is not null) window.IsVisible = true;
        // Exclusive only once GLFW's full screen is entered: Silk.NET's own stays at the monitor's mode.
        var entered = window.Native?.Glfw is { } handle ? EnterGlfw(window, handle, monitorIndex, followWindow, exclusive) : null;
        if (entered is { } enteredSize) (modeSize, Exclusive) = (enteredSize, exclusive);
        else if (window.Native?.Glfw is null) window.WindowState = WindowState.Fullscreen;
        Console.WriteLine($"window    full screen {modeSize.X} x {modeSize.Y}{(exclusive ? ", exclusive" : ", asked of the window manager")}");
    }

    /// <summary>
    /// Moves the full-screen window to monitor <paramref name="monitorIndex"/>, or to the one it is on when that is null.
    /// </summary>
    public static unsafe void MoveTo(IWindow window, int? monitorIndex)
    {
        if (window.Native?.Glfw is not { } handle) return;

        var glfw = GlfwProvider.GLFW.Value;
        var monitor = GlfwMonitors.Target(glfw, window, monitorIndex, followWindow: true);
        if (monitor == null || monitor == glfw.GetWindowMonitor((WindowHandle*)handle)) return;

        var size = Cover(glfw, handle, monitor);
        Console.WriteLine($"window    full screen {size?.X} x {size?.Y} on {glfw.GetMonitorName(monitor)}, asked of the window manager");
    }

    /// <summary>
    /// The Exclusive screen mode at the video mode of size <paramref name="size"/> (a changed Resolution setting; null: the monitor's current mode),
    /// on the monitor it is on.
    /// </summary>
    public static unsafe void ChangeMode(IWindow window, Vector2D<int>? size)
    {
        if (window.Native?.Glfw is not { } handle) return;

        var glfw = GlfwProvider.GLFW.Value;
        var monitor = glfw.GetWindowMonitor((WindowHandle*)handle);
        if (monitor == null) return;

        s_size = size;
        var covered = Cover(glfw, handle, monitor);
        Console.WriteLine($"window    full screen {covered?.X} x {covered?.Y}, exclusive");
    }

    /// <summary>
    /// Out of full screen through GLFW, back to the windowed place kept on entering (X11 and macOS honour the position; Wayland ignores it), then
    /// maximized.
    /// </summary>
    public static unsafe void Leave(IWindow window, nint handle)
    {
        (Exclusive, s_size) = (false, null);
        var glfw = GlfwProvider.GLFW.Value;
        if (s_windowedSize.X <= 0 || s_windowedSize.Y <= 0) s_windowedSize = window.Size;
        glfw.SetWindowMonitor((WindowHandle*)handle, null, s_windowedPosition.X, s_windowedPosition.Y, s_windowedSize.X, s_windowedSize.Y, 0);
        glfw.MaximizeWindow((WindowHandle*)handle);
    }

    /// <summary>
    /// Full screen on the monitor <see cref="GlfwMonitors.Target"/> picks, at the video mode asked for (<see cref="Cover"/>), keeping the windowed
    /// place to go back to. Auto-iconify off on Linux outside the Exclusive mode: GLFW otherwise minimizes a full-screen window when it loses focus
    /// (Alt+Tab), which borderless full screen on Windows never does, and the window manager keeps only the focused full-screen window on top. On
    /// in the Exclusive mode, whose minimizing gives the desktop its own mode back. Not on macOS, where GLFW raises a full-screen window above the
    /// menu bar and minimizing is what gets it out of the way.
    /// </summary>
    static unsafe Vector2D<int>? EnterGlfw(IWindow window, nint handle, int? monitorIndex, bool followWindow, bool exclusive)
    {
        var glfw = GlfwProvider.GLFW.Value;
        var monitor = GlfwMonitors.Target(glfw, window, monitorIndex, followWindow);
        if (monitor == null) return null;

        s_windowedPosition = window.Position;
        s_windowedSize = window.Size;
        if (OperatingSystem.IsLinux())
            glfw.SetWindowAttrib((WindowHandle*)handle, WindowAttributeSetter.AutoIconify, exclusive);

        return Cover(glfw, handle, monitor);
    }

    /// <summary>
    /// Makes the window full screen on <paramref name="monitor"/> at the video mode asked for (<see cref="s_size"/>), else its current one; its
    /// size, or null when GLFW has no mode for it.
    /// </summary>
    static unsafe Vector2D<int>? Cover(Glfw glfw, nint handle, Silk.NET.GLFW.Monitor* monitor)
    {
        var mode = glfw.GetVideoMode(monitor);
        if (mode == null) return null;

        var (width, height, refresh) = s_size is { } size && GlfwMonitors.FastestMode(glfw, monitor, size) is { } asked
            ? asked
            : (mode->Width, mode->Height, mode->RefreshRate);
        glfw.SetWindowMonitor((WindowHandle*)handle, monitor, 0, 0, width, height, refresh);
        return new Vector2D<int>(width, height);
    }
}
