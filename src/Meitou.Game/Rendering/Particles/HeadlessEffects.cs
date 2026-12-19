using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.Particles;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Particles;

/// <summary>
/// The world's effect groups in a run without a renderer (<c>--no-gpu</c>): the <see cref="EffectGroupSet"/> the particle renderer keeps, fed the same
/// weather, map placers and building effects and stepped on the same clock, without the particles' simulation and draw. Its units are what the
/// simulation's local hazards read (<see cref="Host.WorldSync.WeatherFeed"/>: the Venge lasers, the acid and gas zones). Its calls mirror
/// <see cref="ParticleRenderer"/>'s (which also preloads the groups' textures and waits for its particles' simulation): the two stay apart.
/// </summary>
sealed class HeadlessEffects : IEffectGroups
{
    #region Groups

    /// <summary>
    /// The groups: the weather's, the map's placers and the buildings' effects.
    /// </summary>
    readonly EffectGroupSet _groups;

    /// <summary>
    /// Whether only hazard effects (burning or gas with positive radius) are kept (a dedicated server's mode).
    /// </summary>
    readonly bool _hazardsOnly;

    /// <summary>
    /// Cached hazard-only effect lists keyed by the source weather's effect list, keeping reference identity for <see cref="WeatherEffectInput.SameEffects"/>.
    /// </summary>
    readonly ConditionalWeakTable<IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry>, IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry>> _hazardWeatherCache = [];

    /// <summary>
    /// Reusable list of hazard-filtered region weather inputs for <see cref="SetRegionWeathers"/>.
    /// </summary>
    readonly List<RegionWeatherInput> _filteredRegions = [];

    /// <summary>
    /// The groups whose textures the renderer would preload (unused: nothing is drawn), reused each frame.
    /// </summary>
    readonly List<EffectGroup> _preload = [];

    /// <summary>
    /// The level's building effects being read (null once taken).
    /// </summary>
    Task<List<PlacedEffect>>? _buildingEffects;

    /// <summary>
    /// The clock's seconds at the last <see cref="Update"/>; NaN before the first (it only sets the clock).
    /// </summary>
    double _lastSeconds = double.NaN;

    /// <summary>
    /// The weather areas the groups' area was last set from, and their colour at the eye (a forced weather's, <see cref="WorldFrame.FeedWeatherEffects"/>).
    /// </summary>
    WeatherAreas? _areasSeen;

    /// <summary>
    /// The colour of <see cref="_areasSeen"/> at the eye when the area was last set; -1 before.
    /// </summary>
    int _colourSeen = -1;

    /// <summary>
    /// The groups over <paramref name="library"/>.
    /// </summary>
    HeadlessEffects(ParticleLibrary library, bool hazardsOnly)
    {
        _groups = new EffectGroupSet(library, World);
        _hazardsOnly = hazardsOnly;
    }

    /// <inheritdoc/>
    public EffectWorld World { get; } = new();

    /// <inheritdoc/>
    public IReadOnlyList<EffectGroup> Groups => _groups.WeatherGroups;

    /// <inheritdoc/>
    public IReadOnlyList<EffectGroup> PlacerGroups => _groups.Placers;

    /// <inheritdoc/>
    public (int Buildings, int Groups) BuildingEffectCount => _groups.BuildingEffectCount;

    /// <summary>
    /// The level's building effects are still being read: a building's own set before they are in would be put back by them.
    /// </summary>
    internal bool BuildingEffectsPending => _buildingEffects is not null;

    /// <summary>
    /// The groups of the scripts and materials of the base game and the enabled mods, on <paramref name="ground"/>, with the map's placers and the
    /// level's building effects (read on a worker), as the renderer's are made (<c>WorldGpuBuilder.CreateParticles</c>). When
    /// <paramref name="hazardsOnly"/> is true, only burning and gas effects with a positive radius are kept.
    /// </summary>
    internal static HeadlessEffects Create(GameInstall install, AssetLocator assets, WorldScene scene, Func<float, float, float> ground,
        WorldWeather? weather, bool hazardsOnly = false)
    {
        BackgroundWork.Run(EffectGroups.PrimeJit);
        var effects = new HeadlessEffects(ParticleLibrary.Load(assets.Configured, assets.Materials), hazardsOnly);
        effects.World.GroundHeight = ground;
        effects.World.FreezeGroundHeight = () => ground;
        effects.World.Area = RegionArea.At(weather?.World.Areas ?? WeatherAreas.Load(install), scene.Focus.X, scene.Focus.Z);
        if (scene.Database is not { } db) return effects;

        var placers = MapEffectPlacers.Find(db, MapFeatureFile.Open(install));
        if (hazardsOnly) placers.RemoveAll(static p => !IsHazard(p.Effect));
        effects._groups.SetPlacers(placers);
        if (!hazardsOnly && scene.Heightmap is { } map)
            effects._buildingEffects = WorldGpuBuilder.ReadBuildingEffects(db, WorldGpuBuilder.LaidLevels(db, install), map);
        Console.WriteLine($"effects   {placers.Count} map placers in {effects.PlacerGroups.Count} groups, without a renderer (--no-gpu)");
        return effects;
    }

    /// <inheritdoc/>
    public void SetWeather(WeatherEffectInput weather) => _groups.Weather.Want(_hazardsOnly ? FilterWeather(weather) : weather, Now());

    /// <inheritdoc/>
    public void SetRegionWeathers(IReadOnlyList<RegionWeatherInput> regions)
    {
        if (!_hazardsOnly)
        {
            _groups.SetRegionWeathers(regions, Now());
            return;
        }

        _filteredRegions.Clear();
        for (int i = 0; i < regions.Count; i++)
        {
            var r = regions[i];
            _filteredRegions.Add(r with { Input = FilterWeather(r.Input) });
        }

        _groups.SetRegionWeathers(_filteredRegions, Now());
    }

    /// <inheritdoc/>
    public void SetBuildingEffects(string key, IReadOnlyList<PlacedEffect> effects)
    {
        if (_hazardsOnly)
        {
            var hazards = FilterBuildingEffects(effects);
            if (hazards.Count == 0)
            {
                _groups.RemoveBuildingEffects(key);
                return;
            }

            effects = hazards;
        }

        _groups.SetBuildingEffects(key, effects);
    }

    /// <inheritdoc/>
    public void RemoveBuildingEffects(string key) => _groups.RemoveBuildingEffects(key);

    /// <inheritdoc/>
    public void RemovePlacementEffects(string placementId) => _groups.RemovePlacementEffects(placementId);

    /// <summary>
    /// Whether <paramref name="e"/> is a local hazard effect (burning or gas with a positive radius).
    /// </summary>
    static bool IsHazard(EffectRecord e) => e.AffectType is WeatherAffecting.Burning or WeatherAffecting.Gas && e.EffectRadius > 0;

    /// <summary>
    /// Whether the EFFECT record <paramref name="effect"/> is a local hazard effect (burning or gas with a positive radius).
    /// </summary>
    static bool IsHazard(GameRecord effect) =>
        (WeatherAffecting)effect.GetInt("affect type") is WeatherAffecting.Burning or WeatherAffecting.Gas && effect.GetFloat("effect radius") > 0;

    /// <summary>
    /// Returns <paramref name="weather"/> with its <see cref="WeatherEffectInput.Effects"/> reduced to hazards only.
    /// </summary>
    WeatherEffectInput FilterWeather(WeatherEffectInput weather)
    {
        if (weather.Effects.Count == 0) return weather;

        var filtered = _hazardWeatherCache.GetValue(weather.Effects, FilterEntries);
        if (ReferenceEquals(filtered, weather.Effects)) return weather;

        return new WeatherEffectInput
        {
            Effects = filtered,
            Strength = weather.Strength,
            Wind = weather.Wind,
            WindDirection = weather.WindDirection,
            WindPush = weather.WindPush,
            Version = weather.Version,
            Region = weather.Region,
        };
    }

    /// <summary>
    /// Filters a weather's effect entries to hazards only, returning the input list unchanged if all entries qualify or an empty array if none do.
    /// </summary>
    static IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry> FilterEntries(IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry> entries)
    {
        int count = 0;
        for (int i = 0; i < entries.Count; i++)
            if (IsHazard(entries[i].Effect)) count++;

        if (count == 0) return [];
        if (count == entries.Count) return entries;

        var result = new Meitou.Data.Particles.WeatherEffectEntry[count];
        int k = 0;
        for (int i = 0; i < entries.Count; i++)
            if (IsHazard(entries[i].Effect)) result[k++] = entries[i];

        return result;
    }

    /// <summary>
    /// Filters a building's placed effects to hazards only.
    /// </summary>
    static IReadOnlyList<PlacedEffect> FilterBuildingEffects(IReadOnlyList<PlacedEffect> effects)
    {
        int count = 0;
        for (int i = 0; i < effects.Count; i++)
            if (IsHazard(effects[i].Effect)) count++;

        if (count == 0) return [];
        if (count == effects.Count) return effects;

        var result = new PlacedEffect[count];
        int k = 0;
        for (int i = 0; i < effects.Count; i++)
            if (IsHazard(effects[i].Effect)) result[k++] = effects[i];

        return result;
    }

    /// <summary>
    /// The time in seconds on the high-resolution clock (the weather groups' rebuild timing, as the renderer's).
    /// </summary>
    static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    #endregion

    #region Frame

    /// <summary>
    /// One frame at <paramref name="seconds"/> of the game's effect clock: the level's building effects once read, the weather's inputs at the eye
    /// (none in flight, <paramref name="heightOverGround"/> at the platoons' gate), then the groups advanced and stepped, as the renderer's frame does.
    /// </summary>
    internal void Update(double seconds, Vector3 eye, Vector3 forward, float heightOverGround, WorldWeather? weather)
    {
        TakeBuildingEffects();
        FeedWeather(weather, eye, heightOverGround);

        var view = new EffectCamera(eye, forward);
        _groups.ApplyBurstMoves();
        _groups.Advance(view, Now(), _preload);
        float dt = double.IsNaN(_lastSeconds) ? 0 : (float)Math.Clamp(seconds - _lastSeconds, 0, 0.25);
        _lastSeconds = seconds;
        if (_groups.WeatherGroups.Count == 0 && _groups.Placers.Count == 0) return;

        _groups.Step(dt, view);
    }

    /// <summary>
    /// The weather's effects at the eye; in flight they stop, as the renderer's do (<see cref="SkyRenderer.WeatherFogScale"/>).
    /// </summary>
    void FeedWeather(WorldWeather? weather, Vector3 eye, float heightOverGround)
    {
        if (weather is null) return;

        if (SkyRenderer.WeatherFogScaleAt(heightOverGround) == 0)
        {
            WorldFrame.StopWeatherEffects(this);
            return;
        }

        var inputs = WorldFrame.WeatherEffectInputs(weather, eye);
        WorldFrame.FeedWeatherEffects(this, weather, eye, inputs, ref _areasSeen, ref _colourSeen);
    }

    /// <summary>
    /// The level's building effects, taken once their read finishes.
    /// </summary>
    void TakeBuildingEffects()
    {
        if (_buildingEffects is not { IsCompleted: true } read) return;

        _buildingEffects = null;
        if (!read.IsCompletedSuccessfully)
        {
            Console.WriteLine($"building effects not read: {read.Exception?.InnerException?.Message}");
            return;
        }

        WorldFrame.AddBuildingEffects(this, read.Result);
    }

    #endregion
}
