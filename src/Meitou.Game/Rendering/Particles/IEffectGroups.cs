using Meitou.Data.Particles;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Particles;

/// <summary>
/// The world's effect groups as the host feeds them (the weather's, the map's placers, the buildings' effects) and the simulation's hazards read
/// them (<see cref="Host.WorldSync.WeatherFeed"/>): the particle renderer's, or a run's without one (<see cref="HeadlessEffects"/>,
/// <c>--no-gpu</c>).
/// </summary>
interface IEffectGroups
{
    /// <summary>
    /// The world the effects stand in: the ground, the area and the density.
    /// </summary>
    EffectWorld World { get; }

    /// <summary>
    /// The weather's groups (the camera's and the nearby regions').
    /// </summary>
    IReadOnlyList<EffectGroup> Groups { get; }

    /// <summary>
    /// Map feature groups eligible to supply local weather damage.
    /// </summary>
    IReadOnlyList<EffectGroup> MapGroups { get; }

    /// <summary>
    /// The map's placers, the bursts and the buildings' effects.
    /// </summary>
    IReadOnlyList<EffectGroup> PlacerGroups { get; }

    /// <summary>
    /// The weather's effect list, strength and wind, every frame (<see cref="WeatherGroups"/> rebuilds the groups when it changed).
    /// </summary>
    void SetWeather(WeatherEffectInput weather);

    /// <summary>
    /// The nearby regions' spatial weather inputs.
    /// </summary>
    void SetRegionWeathers(IReadOnlyList<RegionWeatherInput> regions);

    /// <summary>
    /// A building's effects under <paramref name="key"/>, replacing those it had.
    /// </summary>
    void SetBuildingEffects(string key, IReadOnlyList<PlacedEffect> effects);

    /// <summary>
    /// Drops the building effects of <paramref name="key"/>.
    /// </summary>
    void RemoveBuildingEffects(string key);

    /// <summary>
    /// Drops the building effects of the placement <paramref name="placementId"/> and of its layout objects.
    /// </summary>
    void RemovePlacementEffects(string placementId);

    /// <summary>
    /// The buildings with effects, and their groups.
    /// </summary>
    (int Buildings, int Groups) BuildingEffectCount { get; }
}
