using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Host;

/// <summary>
/// What the code both loops share asks of the renderer that draws the run: its window's display choices and the settings only it has. Each loop
/// implements it for its renderer (<see cref="GameLoop"/> for Vulkan, <c>MetalGameLoop</c> for Metal), so shared code never asks which one runs.
/// </summary>
interface IGameRenderer
{
    /// <summary>
    /// Whether frames wait for the display.
    /// </summary>
    bool VSync { get; set; }

    /// <summary>
    /// Whether the window is in full screen now.
    /// </summary>
    bool FullScreen { get; }

    /// <summary>
    /// The full screen last chosen, which the settings save: on macOS the window may still be on its way to it.
    /// </summary>
    bool FullScreenChosen { get; }

    /// <summary>
    /// Switches full screen on or off; null where the menu picks a screen mode instead (<see cref="SettingsMenu.ScreenModeRows"/>).
    /// </summary>
    Action<bool>? SetFullScreen { get; }

    /// <summary>
    /// The Display page's values only this renderer has, each kept in the config under a key of its own.
    /// </summary>
    IEnumerable<Slider> DisplaySliders();

    /// <summary>
    /// Whether the setting saved under <paramref name="key"/> acts on this renderer and device: the menu has no row for one that does not.
    /// </summary>
    bool Has(string key);

    /// <summary>
    /// Connects <paramref name="menu"/> to what only this renderer knows of the display (its upscaler's state, the monitors, HDR).
    /// </summary>
    void ConnectSettings(SettingsMenu menu);

    /// <summary>
    /// The settings are as the run starts with them: turns off again what the device, or a diagnostic option of this renderer, rules out.
    /// </summary>
    void SettingsApplied();
}
