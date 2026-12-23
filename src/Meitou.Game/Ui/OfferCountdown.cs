using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui;

/// <summary>
/// Server-clock countdown shared by offer banners and the Clan tab.
/// </summary>
internal static class OfferCountdown
{
    /// <summary>
    /// Invitations and diplomatic and property offers truncate their lifetimes to whole ticks.
    /// </summary>
    internal static float Remaining(PlayerInterface player, long expires, float lifeSeconds)
    {
        long ticks = Math.Max(1L, (long)(lifeSeconds / player.Session.Simulation.TickSeconds));

        return Fraction(expires, player.Session.CurrentSnapshot.Tick, ticks);
    }

    /// <summary>
    /// Fraction of an offer's lifetime left at the displayed tick.
    /// </summary>
    internal static float Fraction(long expires, long tick, long ticks) => Math.Clamp((expires - tick) / (float)ticks, 0, 1);

    /// <summary>
    /// The shrinking strip along an offer's lower edge.
    /// </summary>
    internal static void Draw(KitCanvas canvas, UiRect bounds, float remaining)
    {
        if (remaining <= 0) return;

        var bar = new UiRect(bounds.X, bounds.Y + bounds.Height - 2, bounds.Width * remaining, 2);
        canvas.Renderer.Rect(bar, canvas.Tokens.BrassLight);
    }
}
