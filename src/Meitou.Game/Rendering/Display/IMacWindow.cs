namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The game's window on macOS (<c>Mac.MacWindow</c>), as a loop that is also compiled where there is no macOS code drives it. How it behaves and why:
/// docs/metal-backend.md "The window on macOS".
/// </summary>
interface IMacWindow
{
    /// <summary>
    /// Whether the window is in its full-screen Space.
    /// </summary>
    bool FullScreen { get; }

    /// <summary>
    /// The full-screen state the player has chosen, which the setting saves.
    /// </summary>
    bool FullScreenChosen { get; }

    /// <summary>
    /// The window is not the one in front, so AppKit does not pace its presents.
    /// </summary>
    bool InBackground { get; }

    /// <summary>
    /// The refresh rate of the window's screen (Hz), 0 when not known.
    /// </summary>
    double RefreshRate { get; }

    /// <summary>
    /// The fraction (0..1) of the load running, for the Dock icon; null when none is.
    /// </summary>
    Func<double?>? LoadProgress { get; set; }

    /// <summary>
    /// Puts the window on screen, in front or <paramref name="behind"/> the others, in a window or <paramref name="fullScreen"/>.
    /// </summary>
    void Show(bool behind, bool fullScreen);

    /// <summary>
    /// Enters or leaves the full-screen Space.
    /// </summary>
    void SetFullScreen(bool on);

    /// <summary>
    /// Handles the window's events; <paramref name="during"/> names what held the thread since the last call.
    /// </summary>
    void HandleEvents(string during);

    /// <summary>
    /// A round of a wait on the main thread: the events handled when due.
    /// </summary>
    void KeepAlive();

    /// <summary>
    /// A round of a wait on the main thread: the events handled when due, attributing an overdue gap to <paramref name="during"/>.
    /// </summary>
    void KeepAlive(string during);
}
