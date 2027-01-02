using System.Runtime.InteropServices;
using Silk.NET.Windowing;

namespace Meitou.Game.Host;

/// <summary>
/// Keeps the Windows input method from taking gameplay keys. The input context belongs to Windows and is only detached from this window.
/// </summary>
sealed partial class WindowIme(nint hwnd) : IDisposable
{
    /// <summary>
    /// The context to put back when a field takes focus or the window closes.
    /// </summary>
    nint _saved;

    /// <summary>
    /// The last requested state, tracked separately because the window may have had no context to save.
    /// </summary>
    bool _enabled = true;

    /// <summary>
    /// The game window's input method, absent on other platforms and in headless runs.
    /// </summary>
    internal static WindowIme? ForWindow(IWindow? window) =>
        OperatingSystem.IsWindows() && window?.Native?.Win32 is { } native && native.Hwnd != 0 ? new(native.Hwnd) : null;

    /// <summary>
    /// Changes the association only when entering or leaving text input. Cancel unfinished text before detaching so it cannot reach the next field.
    /// </summary>
    internal void SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;

        if (enabled)
        {
            if (_saved != 0) ImmAssociateContext(hwnd, _saved);
            _saved = 0;
            return;
        }

        nint context = ImmGetContext(hwnd);
        if (context != 0)
        {
            const uint niCompositionStr = 0x0015, cpsCancel = 0x0004;
            ImmNotifyIME(context, niCompositionStr, cpsCancel, 0);
            ImmReleaseContext(hwnd, context);
        }

        _saved = ImmAssociateContext(hwnd, 0);
    }

    /// <summary>
    /// Restores the original association before the display destroys the window, including on an early exit during loading.
    /// </summary>
    public void Dispose() => SetEnabled(true);

    /// <summary>
    /// Borrows the window's current input context.
    /// </summary>
    [LibraryImport("imm32.dll")]
    private static partial nint ImmGetContext(nint hwnd);

    /// <summary>
    /// Releases the reference borrowed by ImmGetContext.
    /// </summary>
    [LibraryImport("imm32.dll")]
    private static partial int ImmReleaseContext(nint hwnd, nint context);

    /// <summary>
    /// Sends a composition request to the input method.
    /// </summary>
    [LibraryImport("imm32.dll")]
    private static partial int ImmNotifyIME(nint context, uint action, uint index, uint value);

    /// <summary>
    /// Associates the supplied context (zero for none) and returns the previous one.
    /// </summary>
    [LibraryImport("imm32.dll")]
    private static partial nint ImmAssociateContext(nint hwnd, nint context);
}
