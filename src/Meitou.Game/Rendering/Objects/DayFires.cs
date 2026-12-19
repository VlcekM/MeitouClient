using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The <c>dayfires</c> switch (Meitou, on): an open fire (<see cref="WorldLight.OpenFire"/>) gives its light at any hour, as its flame burns at any
/// hour; the game lights it only at night, like every outdoor lamp (docs/render-lights.md "What is drawn"). Drawing only: the stealth sight keeps
/// its own rule.
/// </summary>
public static class DayFires
{
    /// <summary>
    /// Whether the switch is on.
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether <paramref name="light"/> shines whatever the hour.
    /// </summary>
    public static bool Keeps(WorldLight light) => Enabled && light.OpenFire;
}
