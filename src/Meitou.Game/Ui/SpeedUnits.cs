using Meitou.Game.Host;

namespace Meitou.Game.Ui;

/// <summary>
/// Speeds in the family of the run speed's unit (<see cref="SpeedUnit"/>): a world unit per second is 0.36 km/h (a world unit is 0.1 m) or the
/// original's 0.22369362 mph. Used by the run speed, weapon ranges and bolt velocities (with <see cref="WeaponUnits"/>) and wind speeds.
/// </summary>
static class SpeedUnits
{
    /// <summary>
    /// Kilometres per hour per world unit per second (a world unit is 0.1 m).
    /// </summary>
    internal const float KmhPerUnit = 0.36f;

    /// <summary>
    /// Miles per hour per world unit per second (the original's 0.22369362).
    /// </summary>
    internal const float MphPerUnit = 0.22369362f;

    /// <summary>
    /// Kilometres per hour (km/h) or miles per hour (mph) per world unit per second.
    /// </summary>
    internal static float Factor(SpeedUnit unit) => unit == SpeedUnit.Kmh ? KmhPerUnit : MphPerUnit;

    /// <summary>
    /// A speed of <paramref name="unitsPerSecond"/> world units per second in km/h (km/h setting) or mph.
    /// </summary>
    internal static float Of(float unitsPerSecond, SpeedUnit unit) => unitsPerSecond * Factor(unit);

    /// <summary>
    /// The unit's label (<c>km/h</c> or <c>mph</c>).
    /// </summary>
    internal static string Label(SpeedUnit unit) => unit == SpeedUnit.Kmh ? "km/h" : "mph";
}
