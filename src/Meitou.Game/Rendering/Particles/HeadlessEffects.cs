using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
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
    HeadlessEffects(ParticleLibrary library) => _groups = new EffectGroupSet(library, World);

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
    /// level's building effects (read on a worker), as the renderer's are made (<c>WorldGpuBuilder.CreateParticles</c>).
    /// </summary>
    internal static HeadlessEffects Create(GameInstall install, AssetLocator assets, WorldScene scene, Func<float, float, float> ground,
        WorldWeather? weather)
    {
        BackgroundWork.Run(EffectGroups.PrimeJit);
        var effects = new HeadlessEffects(ParticleLibrary.Load(assets.Configured, assets.Materials));
        effects.World.GroundHeight = ground;
        effects.World.FreezeGroundHeight = () => ground;
        effects.World.Area = RegionArea.At(weather?.World.Areas ?? WeatherAreas.Load(install), scene.Focus.X, scene.Focus.Z);
        if (scene.Database is not { } db) return effects;

        var placers = MapEffectPlacers.Find(db, MapFeatureFile.Open(install));
        effects._groups.SetPlacers(placers);
        if (scene.Heightmap is { } map) effects._buildingEffects = WorldGpuBuilder.ReadBuildingEffects(db, WorldGpuBuilder.LaidLevels(db, install), map);
        Console.WriteLine($"effects   {placers.Count} map placers in {effects.PlacerGroups.Count} groups, without a renderer (--no-gpu)");
        return effects;
    }

    /// <inheritdoc/>
    public void SetWeather(WeatherEffectInput weather) => _groups.Weather.Want(weather, Now());

    /// <inheritdoc/>
    public void SetRegionWeathers(IReadOnlyList<RegionWeatherInput> regions) => _groups.SetRegionWeathers(regions, Now());

    /// <inheritdoc/>
    public void SetBuildingEffects(string key, IReadOnlyList<PlacedEffect> effects) => _groups.SetBuildingEffects(key, effects);

    /// <inheritdoc/>
    public void RemoveBuildingEffects(string key) => _groups.RemoveBuildingEffects(key);

    /// <inheritdoc/>
    public void RemovePlacementEffects(string placementId) => _groups.RemovePlacementEffects(placementId);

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
