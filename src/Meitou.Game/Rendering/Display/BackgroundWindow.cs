using System.Runtime.InteropServices;
using Silk.NET.GLFW;
using Silk.NET.Windowing;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// Shows a GLFW window without taking the focus (<c>--background</c>, not on macOS, whose window has its own: <see cref="IMacWindow.Show"/>): GLFW
/// focuses a window it shows unless its FocusOnShow attribute is off; on Windows the window then also goes to the bottom of the Z order, behind
/// the others, as Windows shows a new window on top.
/// </summary>
static unsafe partial class BackgroundWindow
{
    /// <summary>
    /// <c>HWND_BOTTOM</c>: the bottom of the Z order.
    /// </summary>
    static readonly nint HwndBottom = 1;

    /// <summary>
    /// <c>SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE</c>: only the Z order changes.
    /// </summary>
    const uint ZOrderOnly = 0x1 | 0x2 | 0x10;

    /// <summary>
    /// user32 <c>SetWindowPos</c>; 0 on failure.
    /// </summary>
    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// Shows <paramref name="window"/> without focusing it, behind the other windows where the platform lets the game place it.
    /// </summary>
    public static void Show(IWindow window)
    {
        if (window.Native?.Glfw is { } handle)
            GlfwProvider.GLFW.Value.SetWindowAttrib((WindowHandle*)handle, WindowAttributeSetter.FocusOnShow, false);

        window.IsVisible = true;
        if (OperatingSystem.IsWindows() && window.Native?.Win32 is { } native) SetWindowPos(native.Hwnd, HwndBottom, 0, 0, 0, 0, ZOrderOnly);
    }
}
