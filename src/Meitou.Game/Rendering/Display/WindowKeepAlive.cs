namespace Meitou.Game.Rendering.Display;

/// <summary>
/// Keeps the window answering while the main thread waits. A loop that holds the main thread until something is done (a streamer settling, a
/// worker's result polled) calls <see cref="Tick"/> every round; a host whose window has to be served from that thread gives the handler
/// (<see cref="Use"/>). macOS needs it: AppKit delivers a window's events only on the main thread, and shows an app that takes none for about two
/// seconds as not responding (docs/metal-backend.md "The window on macOS"). Without a handler (other systems, headless Vulkan) a tick does nothing.
/// </summary>
static class WindowKeepAlive
{
    /// <summary>
    /// The host's handler; null when the window needs none.
    /// </summary>
    static Action? s_beat;

    /// <summary>
    /// Sets the handler <see cref="Tick"/> calls (null: none). It is called on the main thread, often: it paces itself.
    /// </summary>
    internal static void Use(Action? beat) => s_beat = beat;

    /// <summary>
    /// One round of a wait on the main thread: the window's events are handled when the host asked for it.
    /// </summary>
    internal static void Tick() => s_beat?.Invoke();
}
