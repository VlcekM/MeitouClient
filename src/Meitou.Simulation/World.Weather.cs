using Meitou.Data.World;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation;

/// <summary>
/// The weather of the BIOME_GROUP region at a place: its current weather's <c>affect type</c>, the region's strength s,
/// the region's acidic ground and water, its wind speed (units/s) and its current weather's <c>wetness</c> (what rains on a farm).
/// </summary>
public readonly record struct WeatherHere(
    WeatherAffecting Affect, float Strength, float AcidicGround, float AcidicWater, float WindSpeed = 0, float Wetness = 0);

/// <summary>
/// The weather the simulation reads (docs/formats/weather.md "Effects on characters"): the host's scheduler, which runs on the game clock and the
/// world seed, and the live local effects of its particle groups. An input from outside like the commands: not hashed, read only in serial phases.
/// </summary>
public interface IWeatherSource
{
    /// <summary>
    /// The region at (<paramref name="x"/>, <paramref name="z"/>); null where there is no weather.
    /// </summary>
    WeatherHere? At(float x, float z);

    /// <summary>
    /// The live effect units that act on characters (burning, gas, dust).
    /// </summary>
    IReadOnlyList<WeatherAffectZone> Zones { get; }

    /// <summary>
    /// The weather regions' schedules as of now (<see cref="WorldSnapshot.WeatherRegions"/> publishes them once a game minute); none by default.
    /// </summary>
    IReadOnlyList<Meitou.Data.World.WeatherRegionSnapshot> Regions => [];
}

/// <summary>
/// The world's weather.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// The weather (<see cref="WeatherSystem"/>); null (the default, every test): no weather acts on anyone.
    /// </summary>
    public IWeatherSource? Weather { get; set; }

    /// <summary>
    /// The WEATHER record id forced by an admin (<see cref="DebugSetWeather"/>), or null when each region follows its own schedule.
    /// </summary>
    public string? ForcedWeatherId { get; internal set; }

    /// <summary>
    /// How often <see cref="ForcedWeatherId"/> was changed by <see cref="DebugSetWeather"/>.
    /// </summary>
    public long ForcedWeatherRevision { get; internal set; }

    /// <summary>
    /// The systems that shelter places no building covers (<see cref="IShelterSource"/>).
    /// </summary>
    internal ShelterSources Shelters { get; } = new();
}