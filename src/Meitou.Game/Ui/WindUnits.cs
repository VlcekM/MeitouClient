using Meitou.Game.Host;

namespace Meitou.Game.Ui;

/// <summary>
/// Wind speeds in the family of the run speed's unit (<see cref="SpeedUnit"/>): the original shows mph in the prospecting window and a wind
/// generator's panel (docs/game/ui-screens.md "Prospecting", docs/game/buildings-production.md "Wind generators"); Meitou follows the Speed
/// units setting, showing km/h when it is km/h.
/// </summary>
static class WindUnits
{
    /// <summary>
    /// A prospecting report's wind speed, rounded to one decimal.
    /// </summary>
    internal static string Prospect(float unitsPerSecond, SpeedUnit unit)
    {
        double speed = Math.Round(SpeedUnits.Of(unitsPerSecond, unit), 1);
        return unit == SpeedUnit.Kmh ? Loc.Tr("{1,num} km/h", speed) : Loc.Tr("{1,num} mph", speed);
    }

    /// <summary>
    /// A building's wind speed, fixed to one decimal.
    /// </summary>
    internal static string Building(float unitsPerSecond, SpeedUnit unit)
    {
        float speed = SpeedUnits.Of(unitsPerSecond, unit);
        return unit == SpeedUnit.Kmh ? Loc.Tr("{1,num=fix,p=1} km/h", speed) : Loc.Tr("{1,num=fix,p=1} mph", speed);
    }

    /// <summary>
    /// A wind generator's operating wind speed range for its tooltip, fixed to two decimals.
    /// </summary>
    internal static string Range(float minUnitsPerSecond, float maxUnitsPerSecond, SpeedUnit unit)
    {
        float min = SpeedUnits.Of(minUnitsPerSecond, unit), max = SpeedUnits.Of(maxUnitsPerSecond, unit);
        return unit == SpeedUnit.Kmh
            ? Loc.Tr("Operating wind speed is between {1,num=fix,p=2} km/h and {2,num=fix,p=2} km/h.", min, max)
            : Loc.Tr("Operating wind speed is between {1,num=fix,p=2} mph and {2,num=fix,p=2} mph.", min, max);
    }
}
