using System.Runtime.InteropServices;

namespace Meitou.Threading;

/// <summary>
/// A point where a long loop that only computes lets a collection in. Under Wine (Proton) the runtime cannot interrupt such a thread, so every
/// collection waits until the loop ends; a yield is a call into the OS where it can stop it. Elsewhere the runtime interrupts the thread itself and
/// this does nothing.
/// </summary>
public static class SafePoint
{
    /// <summary>
    /// Whether this process runs under Wine (its <c>ntdll</c> exports <c>wine_get_version</c>); looked up once.
    /// </summary>
    public static readonly bool Wine = OperatingSystem.IsWindows() && NativeLibrary.TryLoad("ntdll.dll", out var ntdll)
        && NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _);

    /// <summary>
    /// What ends this thread's loops early; null: nothing does.
    /// </summary>
    [ThreadStatic]
    static StopSign? s_stop;

    /// <summary>
    /// On every 256th <paramref name="step"/> of a loop: yields under Wine, and ends the loop when its thread is to stop (<see cref="EndsWith"/>).
    /// </summary>
    public static void Every(int step)
    {
        if ((step & 255) != 0) return;

        if (Wine) Thread.Yield();
        if (s_stop is { Stopped: true }) throw new OperationCanceledException();
    }

    /// <summary>
    /// Has this thread's long loops end with an <see cref="OperationCanceledException"/> at their next safe point once <paramref name="stop"/> says so
    /// (null clears it).
    /// </summary>
    public static void EndsWith(StopSign? stop) => s_stop = stop;
}

/// <summary>
/// Tells long loops on other threads to end.
/// </summary>
public sealed class StopSign
{
    /// <summary>
    /// Backing flag for <see cref="Stopped"/>.
    /// </summary>
    volatile bool _stopped;

    /// <summary>
    /// Whether they are to end.
    /// </summary>
    public bool Stopped
    {
        get => _stopped;
        set => _stopped = value;
    }
}
