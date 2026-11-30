using Meitou.Game.Host;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The game window's screen mode by the settings (<see cref="UserConfig.FullScreen"/>, <see cref="UserConfig.ExclusiveFullScreen"/>,
/// <see cref="UserConfig.Resolution"/>): Alt+Enter, the Display page's Full screen and Resolution rows, and the start-up mode, on the monitor
/// <paramref name="monitor"/> names (1-based; null automatic).
/// </summary>
sealed class GameScreen(IWindow window, VulkanDisplay display, UserConfig config, Func<int?> monitor)
{
    /// <summary>
    /// The Resolution row's sizes and the monitor they were read for: GLFW asks the system for every mode, and the rows are built every frame.
    /// </summary>
    IReadOnlyList<(int Width, int Height)>? _sizes;
    /// <summary>
    /// The monitor setting <see cref="_sizes"/> were read for.
    /// </summary>
    int? _sizesMonitor;

    /// <summary>
    /// The full screen the settings choose: exclusive or borderless.
    /// </summary>
    public ScreenMode ChosenFullScreen => config.ExclusiveFullScreen ? ScreenMode.Exclusive : ScreenMode.Borderless;

    /// <summary>
    /// The Resolution setting's size; null: Automatic.
    /// </summary>
    public Vector2D<int>? Resolution => ScreenModes.Parse(config.Resolution);

    /// <summary>
    /// The Display page's hooks for the Full screen and Resolution rows.
    /// </summary>
    public SettingsMenu.ScreenModeHooks Hooks => new(ModeNames, () => (int)ScreenModes.Current(window), Choose, Sizes, ResolutionChanged);

    /// <summary>
    /// Switches between the chosen full screen and the window (Alt+Enter).
    /// </summary>
    public void Toggle()
    {
        var mode = BorderlessFullScreen.IsOn(window) ? ScreenMode.Window : ChosenFullScreen;
        Apply(mode, monitor(), followWindow: true);
    }

    /// <summary>
    /// Puts the window into <paramref name="mode"/> at the Resolution setting's size, letting the driver take the monitor only in the Exclusive mode.
    /// </summary>
    public void Apply(ScreenMode mode, int? monitorIndex, bool followWindow)
    {
        ScreenModes.Apply(window, mode, monitorIndex, followWindow, Resolution);
        display.ExclusiveAllowed = ScreenModes.Current(window) == ScreenMode.Exclusive;
    }

    /// <summary>
    /// The Full screen row's choices: Window, Borderless and, where the platform can change the monitor's mode, Exclusive.
    /// </summary>
    IReadOnlyList<string> ModeNames() => ScreenModes.HasExclusive(window) ? ["Window", "Borderless", "Exclusive"] : ["Window", "Borderless"];

    /// <summary>
    /// The Full screen row's choice (a <see cref="ScreenMode"/>): saved, and the window put into it.
    /// </summary>
    void Choose(int index)
    {
        var mode = (ScreenMode)index;
        config.FullScreen = mode != ScreenMode.Window;
        if (mode != ScreenMode.Window) config.ExclusiveFullScreen = mode == ScreenMode.Exclusive;

        Apply(mode, monitor(), followWindow: true);
    }

    /// <summary>
    /// The video mode sizes of the monitor full screen goes to, read again when the Monitor setting changes.
    /// </summary>
    IReadOnlyList<(int Width, int Height)> Sizes()
    {
        var chosen = monitor();
        if (_sizes is null || _sizesMonitor != chosen) (_sizes, _sizesMonitor) = (GlfwMonitors.VideoModeSizes(window, chosen), chosen);

        return _sizes;
    }

    /// <summary>
    /// A changed Resolution setting: the window or the Exclusive full screen takes the new size; borderless keeps the monitor's own.
    /// </summary>
    void ResolutionChanged() => Apply(ScreenModes.Current(window), monitor(), followWindow: true);
}
