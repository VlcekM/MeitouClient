using System.Globalization;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The game's screen modes, the Display page's Full screen row (Alt+Enter switches between the window and the chosen full screen).
/// </summary>
enum ScreenMode
{
    /// <summary>
    /// A bordered window: maximized, or as large as the Resolution setting.
    /// </summary>
    Window,

    /// <summary>
    /// Borderless full screen at the monitor's own mode (<see cref="BorderlessFullScreen"/>): switching away is instant.
    /// </summary>
    Borderless,

    /// <summary>
    /// Full screen at the Resolution setting's video mode (<see cref="WindowManagerFullScreen"/>), the original's Full screen option: the monitor
    /// changes its mode, and the driver may take it for the game.
    /// </summary>
    Exclusive,
}

/// <summary>
/// Switches the game window between its screen modes (<see cref="ScreenMode"/>), as the original's Full screen and Borderless options
/// (docs/formats/settings.md), and sizes the window by the Resolution setting.
/// </summary>
static class ScreenModes
{
    /// <summary>
    /// The window's screen mode now.
    /// </summary>
    public static ScreenMode Current(IWindow window)
    {
        if (!BorderlessFullScreen.IsOn(window)) return ScreenMode.Window;

        return WindowManagerFullScreen.Exclusive ? ScreenMode.Exclusive : ScreenMode.Borderless;
    }

    /// <summary>
    /// Whether the platform can change the monitor's video mode for the game: not on Wayland, where the compositor ignores the mode a client asks for.
    /// </summary>
    public static bool HasExclusive(IWindow window) => window.Native?.Wayland is null;

    /// <summary>
    /// Puts the window into <paramref name="mode"/> on monitor <paramref name="monitorIndex"/> (1-based, else with <paramref name="followWindow"/> the
    /// window's, else the primary), at <paramref name="resolution"/> (null: the monitor's own mode, or a maximized window).
    /// </summary>
    public static void Apply(IWindow window, ScreenMode mode, int? monitorIndex, bool followWindow, Vector2D<int>? resolution)
    {
        if (mode == ScreenMode.Exclusive && !HasExclusive(window)) mode = ScreenMode.Borderless;

        var now = Current(window);
        if (now == mode && mode == ScreenMode.Borderless) return;
        if (now == mode && mode == ScreenMode.Exclusive)
        {
            WindowManagerFullScreen.ChangeMode(window, resolution);
            return;
        }

        Leave(window, now, mode);
        Enter(window, mode, monitorIndex, followWindow, resolution);
    }

    /// <summary>
    /// The Resolution setting's size from its saved text (<c>1920x1080</c>), or null for Automatic or text that is not a size.
    /// </summary>
    public static Vector2D<int>? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;

        var parts = text.Split('x');
        if (parts.Length != 2) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)) return null;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)) return null;

        return width > 0 && height > 0 ? new Vector2D<int>(width, height) : null;
    }

    /// <summary>
    /// The Resolution setting's saved text for a size (<see cref="Parse"/> reads it back).
    /// </summary>
    public static string Format(int width, int height) =>
        string.Join('x', width.ToString(CultureInfo.InvariantCulture), height.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Leaves the mode the window is in for <paramref name="next"/>: full screen back to a bordered window (a borderless window keeps no border into
    /// the Exclusive mode, whose windowed place GLFW keeps), the window as it is.
    /// </summary>
    static void Leave(IWindow window, ScreenMode now, ScreenMode next)
    {
        if (now == ScreenMode.Window) return;

        // Borderless on Windows straight into Exclusive: the border back without maximizing, so GLFW's full screen starts from a plain window.
        if (now == ScreenMode.Borderless && next == ScreenMode.Exclusive && !WindowManagerFullScreen.IsOn(window))
        {
            window.WindowBorder = WindowBorder.Resizable;
            return;
        }

        BorderlessFullScreen.Leave(window);
    }

    /// <summary>
    /// Enters <paramref name="mode"/> from a bordered window.
    /// </summary>
    static void Enter(IWindow window, ScreenMode mode, int? monitorIndex, bool followWindow, Vector2D<int>? resolution)
    {
        switch (mode)
        {
            case ScreenMode.Borderless:
                BorderlessFullScreen.Enter(window, monitorIndex, followWindow);
                break;
            case ScreenMode.Exclusive:
                WindowManagerFullScreen.Enter(window, monitorIndex, followWindow, exclusive: true, resolution);
                break;
            default:
                SizeWindow(window, monitorIndex, resolution);
                break;
        }
    }

    /// <summary>
    /// The bordered window at <paramref name="resolution"/> in the middle of the monitor's work area (no larger than it), or maximized without one.
    /// </summary>
    public static void SizeWindow(IWindow window, int? monitorIndex, Vector2D<int>? resolution)
    {
        if (resolution is not { } size)
        {
            window.WindowState = WindowState.Maximized;
            return;
        }

        // Only when it is not: setting it restores the window, which shows one still hidden.
        if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
        if (GlfwMonitors.WorkArea(window, monitorIndex) is not { } area)
        {
            window.Size = size;
            return;
        }

        size = Vector2D.Min(size, area.Size);
        window.Size = size;

        // Wayland places windows itself.
        if (window.Native?.Wayland is null) window.Position = area.Origin + (area.Size - size) / 2;
        Console.WriteLine($"window    {size.X} x {size.Y}");
    }
}
