using Meitou.Game.Multiplayer;

namespace Meitou.Game.Host;

/// <summary>
/// The player's user name kept out of the logs, the one place that hides it: the home folder (<c>Environment.SpecialFolder.UserProfile</c>) is
/// written with its last part as <c>&lt;username&gt;</c> (<c>C:\Users\&lt;username&gt;</c>), in either slash direction and any case, and the
/// automatic multiplayer name (<see cref="MultiplayerSettings.DefaultPlayerName"/>, <c>player-</c> and the user name) as
/// <c>player-&lt;username&gt;</c>. Players share their logs in public, by hand as well as through a report.
/// </summary>
static class UserName
{
    /// <summary>
    /// The player's home folder as paths show it and the same with <c>&lt;username&gt;</c>, each also with forward slashes; null when there is none.
    /// </summary>
    static readonly (string Home, string Hidden, string HomeSlashed, string HiddenSlashed)? HomeFolder =
        HomeOf(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>
    /// The automatic multiplayer name; null when the user name makes none (the name is then plain <c>player</c>).
    /// </summary>
    static readonly string? DefaultPlayer = PlayerOf(MultiplayerSettings.DefaultPlayerName);

    /// <summary>
    /// The automatic multiplayer name as the logs show it.
    /// </summary>
    const string HiddenPlayer = "player-<username>";

    /// <summary>
    /// The shortest text that can hold the home folder or the automatic multiplayer name; 0 when there is neither.
    /// </summary>
    public static int Shortest { get; } = (HomeFolder?.Home.Length ?? 0, DefaultPlayer?.Length ?? 0) switch
    {
        (0, var player) => player,
        (var home, 0) => home,
        (var home, var player) => Math.Min(home, player),
    };

    /// <summary>
    /// <paramref name="text"/> with the home folder and the automatic multiplayer name written with <c>&lt;username&gt;</c>; the same string when
    /// it holds neither.
    /// </summary>
    public static string Hide(string text) => Hide(text, HomeFolder, DefaultPlayer);

    /// <summary>
    /// <paramref name="text"/> with <paramref name="homeFolder"/> (from <see cref="HomeOf"/>) and <paramref name="player"/> (from
    /// <see cref="PlayerOf"/>) hidden; the same string when it holds neither.
    /// </summary>
    internal static string Hide(string text, (string Home, string Hidden, string HomeSlashed, string HiddenSlashed)? homeFolder, string? player)
    {
        if (homeFolder is var (home, hidden, homeSlashed, hiddenSlashed) && text.Length >= home.Length)
        {
            text = text.Replace(home, hidden, StringComparison.OrdinalIgnoreCase);
            text = text.Replace(homeSlashed, hiddenSlashed, StringComparison.OrdinalIgnoreCase);
        }
        return player is not null && text.Length >= player.Length ? text.Replace(player, HiddenPlayer, StringComparison.OrdinalIgnoreCase) : text;
    }

    /// <summary>
    /// <paramref name="home"/> and the same path with its last part as <c>&lt;username&gt;</c>, each also with forward slashes; null for an empty
    /// path or a root.
    /// </summary>
    internal static (string Home, string Hidden, string HomeSlashed, string HiddenSlashed)? HomeOf(string home)
    {
        string trimmed = home.TrimEnd('\\', '/');
        if (trimmed.Length == 0 || Path.GetDirectoryName(trimmed) is not { Length: > 0 } parent) return null;

        string hidden = Path.Combine(parent, "<username>");
        return (trimmed, hidden, trimmed.Replace('\\', '/'), hidden.Replace('\\', '/'));
    }

    /// <summary>
    /// <paramref name="defaultName"/> (<see cref="MultiplayerSettings.DefaultPlayerName"/>) when it holds the user name; null for plain
    /// <c>player</c>.
    /// </summary>
    internal static string? PlayerOf(string defaultName) => defaultName.StartsWith("player-", StringComparison.Ordinal) ? defaultName : null;
}
