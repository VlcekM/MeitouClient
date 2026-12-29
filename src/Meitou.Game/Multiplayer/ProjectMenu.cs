namespace Meitou.Game.Multiplayer;

/// <summary>
/// Shared formatting helpers forwarded to <see cref="TitlesWindow"/> for callers outside the titles dialog.
/// </summary>
static class ProjectMenu
{
    /// <summary>
    /// Formats a server Unix timestamp as a local date and time.
    /// </summary>
    internal static string Deadline(long seconds) => TitlesWindow.Deadline(seconds);

    /// <summary>
    /// Returns the localized display name for a chat badge id.
    /// </summary>
    internal static string Name(int badge) => TitlesWindow.Name(badge);
}
