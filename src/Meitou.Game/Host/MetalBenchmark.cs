#if MEITOU_METAL
// Metal exists on macOS only; the file is compiled only there (the csproj's MEITOU_METAL constant).
#pragma warning disable CA1416
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Host;

/// <summary>
/// What the launcher benchmark (<c>--benchmark</c>, docs/bench.md "Launcher benchmark") sets on the Metal loop so a Mac's result does not depend
/// on its display: the game runs in a full-screen Space (a window is held to the display's refresh rate whatever vsync says), and the scene and the
/// interface are drawn at 1920x1080 pixels whatever the screen's size, Retina or not, with no upscaler.
/// </summary>
static class MetalBenchmark
{
    /// <summary>
    /// Makes the Disabled upscaler draw the scene and the interface at <see cref="WorldOptions.BenchmarkBaselineSize"/>, stretched to the screen
    /// with its aspect ratio kept, and the game start in its full-screen Space.
    /// </summary>
    internal static void UseFixedResolution(MetalUpscaling upscaling, UserConfig config)
    {
        upscaling.FixedSize = WorldOptions.BenchmarkBaselineSize;
        upscaling.Update();
        config.MetalUiAtScreenResolution = false;
        config.FullScreen = true;
    }
}
#endif
