using System.Numerics;
using Meitou.Game.Host;

namespace Meitou.Game.DevTools;

/// <summary>
/// What the debug menu's windows (<see cref="DebugItemsWindow"/>, <see cref="DebugSpawnWindow"/>, <see cref="DebugCharactersWindow"/>,
/// <see cref="DebugResearchWindow"/>, <see cref="DebugRelationsEditor"/>) share: their layouts' text widgets, their place above the squad bar and
/// the tick that applies a command while the game is paused.
/// </summary>
static class DebugWindowParts
{
    #region Layout

    /// <summary>
    /// The light ink of text on the windows' dark surface (the original's name boxes use it).
    /// </summary>
    internal const string LightInk = "0.894737 0.860072 0.811019";

    /// <summary>
    /// A line of text in the light ink, wrapped, aligned as <paramref name="align"/>.
    /// </summary>
    internal static string Label(string name, string position, string align) => $"""
        <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="{position}" name="{name}">
          <Property key="TextAlign" value="{align}"/><Property key="TextColour" value="{LightInk}"/><Property key="WordWrap" value="true"/>
        </Widget>
        """;

    /// <summary>
    /// A list's heading: its title in large light ink, centred.
    /// </summary>
    internal static string Heading(string name, string position) => $"""
        <Widget type="TextBox" skin="Kenshi_TextboxStandardText_Large" position_real="{position}" name="{name}">
          <Property key="TextAlign" value="Center"/><Property key="TextColour" value="{LightInk}"/>
        </Widget>
        """;

    #endregion

    #region Placement

    /// <summary>
    /// The room a window leaves between itself and the squad bar, and above itself, in layout pixels.
    /// </summary>
    const float Gap = 12, TopMargin = 24;

    /// <summary>
    /// A window's corner and size: <paramref name="width"/> wide (less on a small screen), <paramref name="height"/> tall or as the room above the
    /// squad bar leaves (at least <paramref name="minHeight"/>; all in layout pixels), centred across the screen with its bottom edge a gap above the
    /// bar, so the portraits stay free to drop on.
    /// </summary>
    internal static (Vector2 Origin, Vector2 Size) AboveSquadBar(PlayerInterface player, float width, float height, float minHeight)
    {
        float scale = player.UiScale;
        var squads = player.ArrangeUi().FirstOrDefault(c => c.Name == "SquadPanel");
        float floor = squads is null ? player.Height : squads.Bounds.Y;
        float shown = Math.Min(width * scale, player.Width - 24);
        float room = floor - (Gap + TopMargin) * scale;
        float tall = Math.Max(minHeight * scale, Math.Min(height * scale, room));

        var origin = new Vector2((player.Width - shown) / 2, Math.Max(TopMargin * scale, floor - Gap * scale - tall));
        return (origin, new Vector2(shown, tall));
    }

    #endregion

    #region Commands

    /// <summary>
    /// Runs one simulation tick while the game is paused, so the command a window just queued takes effect at once and the window shows it. A
    /// server's client does not pause the shared game: the server applies the command at its next tick.
    /// </summary>
    internal static void ApplyWhilePaused(ClientSession session)
    {
        if (session is WorldSession local && local.Simulation.IsPaused) local.Step(1);
    }

    #endregion
}
