namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The <c>grasslight</c> switch (Meitou): the traced sun reads a grass card whose sprite is a binary mask (<see cref="Frame.AlphaBinary"/>) as the
/// share of the ray's footprint it covers, so a ray through thin grass keeps some light (TracedSunShaders <c>grassBlocks</c>; docs/render-shadows.md
/// "Grass coverage"). Off: every card cuts all or nothing at its sprite's threshold.
/// </summary>
public static class GrassTransmission
{
    /// <summary>
    /// Whether the switch is on.
    /// </summary>
    public static bool Enabled { get; set; } = true;
}
