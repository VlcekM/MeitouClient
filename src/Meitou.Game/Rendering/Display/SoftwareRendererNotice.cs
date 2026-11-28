using Meitou.Game.Rendering.Gpu.Core;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The in-game warning that the game draws on a software renderer (docs/renderer-native.md "Which GPU"), shown after every load and new game.
/// </summary>
static class SoftwareRendererNotice
{
    /// <summary>
    /// The software renderer's name while the game draws on one; null on a GPU.
    /// </summary>
    static string? s_device;

    /// <summary>
    /// Notes the device the display drew on (<see cref="VulkanDisplay"/>, once it is made).
    /// </summary>
    internal static void Report(VulkanDevice device) => s_device = device.IsSoftware ? device.DeviceName : null;

    /// <summary>
    /// The warning to show the player; null when the game draws on a GPU.
    /// </summary>
    internal static string? Text => s_device is { } name ? For(name) : null;

    /// <summary>
    /// The warning for a software renderer by name.
    /// </summary>
    internal static string For(string name) => Loc.Tr("Meitou is drawing on your CPU ({1}), not your graphics card, so it runs very slowly. Install or "
        + "update the graphics card's driver, or choose the card under Settings, Display, Graphics card.", name);
}
