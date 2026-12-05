namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The fade in of what streams in (Meitou's <c>fadein</c> switch, docs/render-objects.md "Fade in"): objects, plants and grass show over half a
/// second instead of at once, their traced shadows with them. The renderers hold the length (0 offscreen); this is the switch over it.
/// </summary>
public static class StreamFade
{
    /// <summary>
    /// Whether what streams in fades in (Faithful: off, the game shows it at once).
    /// </summary>
    public static bool Active { get; set; } = true;
}
