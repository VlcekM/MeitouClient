using System.Globalization;
using Meitou.Game.Host;

namespace Meitou.Game.Ui;

/// <summary>
/// Weapon ranges (a crossbow's tooltip, a turret's gun lines) in the family of the run speed's unit (<see cref="SpeedUnit"/>): metres beside km/h,
/// yards beside mph. The original shows metres whatever the unit (docs/game/ui-screens.md "Crossbow").
/// </summary>
static class RangeUnits
{
    /// <summary>
    /// Metres per world unit: the original's range rows multiply by 0.1 for metres, as km/h is units per second x 0.36.
    /// </summary>
    const float MetresPerUnit = 0.1f;

    /// <summary>
    /// Yards per world unit (a yard is 0.9144 m).
    /// </summary>
    const float YardsPerUnit = MetresPerUnit / 0.9144f;

    /// <summary>
    /// A range of <paramref name="units"/> world units in metres (km/h) or yards (mph).
    /// </summary>
    internal static float Of(float units, SpeedUnit unit) => units * (unit == SpeedUnit.Kmh ? MetresPerUnit : YardsPerUnit);

    /// <summary>
    /// A whole range in the crossbow tooltip's form: the original's <c>Nm</c> (its literal suffix), or <c>Nyd</c>.
    /// </summary>
    internal static string Compact(int value, SpeedUnit unit) =>
        unit == SpeedUnit.Kmh ? value.ToString(CultureInfo.InvariantCulture) + "m" : Loc.Tr("{1}yd", value);

    /// <summary>
    /// A whole range in the turret window's form: <c>N m</c> or <c>N yd</c>.
    /// </summary>
    internal static string Spaced(int value, SpeedUnit unit) => unit == SpeedUnit.Kmh ? Loc.Tr("{1,num} m", value) : Loc.Tr("{1,num} yd", value);
}
