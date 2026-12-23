using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// Decorative frames from MenuLights.svg. The upper half holds the title strand and the lower half fits the wider HUD docks.
/// </summary>
static class ChristmasLights
{
    /// <summary>
    /// Shared texture key and embedded resource.
    /// </summary>
    internal const string Texture = "Christmas.MenuLights.png";

    /// <summary>
    /// The 356 by 74 menu strand including its corner drops, exported at triple density.
    /// </summary>
    internal const string TitleCrop = "0 0 1068 222";

    /// <summary>
    /// Both overlays follow local preferences, including before joining a world or when a server has different decorations.
    /// </summary>
    internal static bool Ready(PlayerInterface player)
    {
        int parts = player.Session.ChristmasMask?.Invoke() ?? 0;

        return (parts & ChristmasState.UiLights) != 0 && player.UiTextures?.EnsureEmbeddedImage(Texture, Texture, srgb: false) == true;
    }

    /// <summary>
    /// Draws outside the dock cache without registering an input area.
    /// </summary>
    internal static void DrawDock(PlayerInterface player, KitCanvas canvas, UiRect bounds, float scale)
    {
        if (bounds.Width <= 0 || !Ready(player)) return;
        if (player.UiTextures?.TryGetTextureSampled(Texture) is not { } image) return;

        canvas.Renderer.Texture(image.Sampled, Frame(bounds, scale), new Vector4(0, .5f, 1, 1), Vector4.One);
    }

    /// <summary>
    /// Aligns the cord to the top rim with room for the hanging ends and their glow.
    /// </summary>
    internal static UiRect Frame(UiRect bounds, float scale)
    {
        float pad = 28 * scale;

        return new(bounds.X - pad, bounds.Y - 24 * scale, bounds.Width + 2 * pad, 74 * scale);
    }
}
