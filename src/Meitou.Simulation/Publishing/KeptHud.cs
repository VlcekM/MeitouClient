namespace Meitou.Simulation.Publishing;

/// <summary>
/// The HUD a server made of a character at <paramref name="Tick"/>, handed out again for a few ticks.
/// </summary>
sealed record KeptHud(long Tick, HudView View);
