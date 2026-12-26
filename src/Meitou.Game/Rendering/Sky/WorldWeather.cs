using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// Hooks the weather scheduler (<see cref="WeatherWorld"/>, docs/formats/weather.md) to the frame: the host sets the game day, speed and paused flag,
/// <see cref="Update"/>
/// feeds the scheduler the camera, the game time and this frame's three frame times, and <see cref="Apply"/> maps the resulting <see
/// cref="WeatherState"/> onto the sky (colour multiplier, cloud density and drift, fog). The state of the last frame is <see cref="State"/>, for the
/// renderers that read it later (wetness, dust, particles). Every timer runs on the frame clock the caller holds still for a picture: a held frame
/// has dt 0 and the first frame is a teleport, so a still shows the settled state.
/// </summary>
public sealed class WorldWeather
{
    /// <summary>
    /// The state of one world's weather: the scheduler and everything the frames keep about it. <see cref="ForNewWorld"/> replaces it whole when a
    /// save loads or a new game starts, so nothing of the world before carries over (a field added here starts over with it).
    /// </summary>
    sealed class WeatherWorldState(WeatherWorld world)
    {
        /// <summary>
        /// The weather scheduler: regions, their weathers and the current state.
        /// </summary>
        public readonly WeatherWorld World = world;

        /// <summary>
        /// The real time since the last update (at most 0.25 s a frame; 0 for a held frame).
        /// </summary>
        public readonly Stopwatch Clock = new();

        /// <summary>
        /// The game time of the last update (null: none yet; a jump of over an hour or backwards is a teleport).
        /// </summary>
        public WeatherTime? Last;

        /// <summary>
        /// The game day (the viewer's <c>--day</c> and its day keys, the game's clock).
        /// </summary>
        public int Day;

        /// <summary>
        /// The frame times of the last update.
        /// </summary>
        public FrameTimes Times;

        /// <summary>
        /// The camera's centre at the last update.
        /// </summary>
        public Vector3? Centre;

        /// <summary>
        /// Whether the camera of the last update was placed by its eye (<see cref="WorldCamera.PreciseEye"/>).
        /// </summary>
        public bool FreeCamera;

        /// <summary>
        /// The camera's eye at the last update given a camera.
        /// </summary>
        public Vector3? Eye;

        /// <summary>
        /// The region serial last logged (-1: log the next one).
        /// </summary>
        public int LastSerial = -1;

        /// <summary>
        /// The region index last logged (-1: none).
        /// </summary>
        public int LastRegion = -1;

        /// <summary>
        /// The forced weather last logged.
        /// </summary>
        public string LastForced = "";

        /// <summary>
        /// Cached cell area per region colour, built lazily from <see cref="WeatherWorld.Areas"/>; dropped when the area patches change.
        /// </summary>
        public readonly Dictionary<int, Meitou.Data.Particles.RegionArea> RegionAreas = [];

        /// <summary>
        /// Reused per-frame distances to the regions near the camera for <see cref="NearbyRegionInputs"/>.
        /// </summary>
        public readonly Dictionary<WeatherRegion, float> NearbyDistances = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The inputs <see cref="NearbyRegionInputs"/> returns, made in the same buffers each frame.
        /// </summary>
        public readonly List<Meitou.Data.Particles.RegionWeatherInput> NearbyInputs = [];
    }

    /// <summary>
    /// The weather of the world in play (<see cref="ForNewWorld"/>).
    /// </summary>
    WeatherWorldState _worldState;

    /// <summary>
    /// The weather the options force everywhere (<c>--weather</c>; null: the scheduler), forced again on each <see cref="ForNewWorld"/>.
    /// </summary>
    string? _forcedWeather;

    /// <summary>
    /// A fixed location to sample instead of the camera's centre when the camera boom crosses a region boundary.
    /// </summary>
    internal Vector3? SamplePosition { get; init; }

    /// <summary>
    /// The zone the camera of the last update is in (as <c>--zone</c> names it), null before the first.
    /// </summary>
    public ZoneCoordinate? CameraZone => _worldState.Centre is { } e ? WorldLayout.ZoneOf(e.X, e.Z) : null;

    /// <summary>
    /// Finds the weather effects' records (null: no particles).
    /// </summary>
    readonly Data.GameDatabase? _database;

    /// <summary>
    /// Each weather's effect list, made once from its records (the launch's weathers: <see cref="ForNewWorld"/> keeps
    /// <see cref="WeatherWorld.Data"/>).
    /// </summary>
    readonly Dictionary<WeatherDef, IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry>> _effectLists = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Each weather's camera-centric effect list, made once from its records.
    /// </summary>
    readonly Dictionary<WeatherDef, IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry>> _cameraEffectLists =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Each weather's spatial (region-placed) effect list, made once from its records.
    /// </summary>
    readonly Dictionary<WeatherDef, IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry>> _spatialEffectLists =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Hooks <paramref name="world"/>'s scheduler; <paramref name="database"/> supplies the effects' records.
    /// </summary>
    public WorldWeather(WeatherWorld world, Data.GameDatabase? database = null) =>
        (_worldState, this._database) = (new WeatherWorldState(world), database);

    /// <summary>
    /// The weather scheduler's random seed (the default of <c>meitou-tools weather</c>, so the two agree).
    /// </summary>
    const int WeatherSeed = 1;

    /// <summary>
    /// The world's weather as the options ask for it (the renderer's and a <c>--no-gpu</c> run's): the scheduler, created on day 0 and replaying
    /// the schedule up to <c>--day</c>, or the one weather <c>--weather</c> forces everywhere (an unknown name throws).
    /// </summary>
    internal static WorldWeather Create(Data.GameDatabase database, Content.GameInstall install, Frame.WorldOptions o)
    {
        var world = WeatherWorld.Create(database, install, WeatherSeed, WeatherTime.At(0));
        var weather = new WorldWeather(world, database) { Day = o.Day ?? 0, _forcedWeather = o.AutoWeather ? null : o.Weather };
        if (!o.AutoWeather && !world.ForceWeather(o.Weather))
        {
            throw new ArgumentException($"no weather named '{o.Weather}'; "
                + $"known: {string.Join(", ", SkyWeather.Names(database).Distinct().Take(12))} ...");
        }

        Console.WriteLine($"weather   {(o.AutoWeather ? $"scheduler, seed {WeatherSeed}, from day {o.Day ?? 0}" : $"forced {o.Weather}")}");
        return weather;
    }

    /// <summary>
    /// One frame of the scheduler at the centre of <paramref name="camera"/> and the game's <paramref name="hour"/>, the sun's height read from
    /// <paramref name="clock"/> (the renderer's frame and a <c>--no-gpu</c> run's). Taking or leaving the free camera moves the centre between the
    /// point looked at and the eye: no journey, so the weather there fades in, unless the eye jumped too (photo mode left far from the player's people).
    /// </summary>
    public WeatherState Update(Frame.WorldCamera camera, float hour, SkyClock clock, bool held)
    {
        bool free = camera.PreciseEye is not null;
        var eye = camera.Eye;
        if (free != _worldState.FreeCamera && _worldState.Eye is { } last
            && Vector2.DistanceSquared(new(eye.X, eye.Z), new(last.X, last.Z)) <= WeatherWorld.TeleportDistanceSquared)
        {
            World.CarryCamera(camera.Centre);
        }

        (_worldState.FreeCamera, _worldState.Eye) = (free, eye);
        return Update(camera.Centre, hour, clock, held);
    }

    /// <summary>
    /// The same at <paramref name="centre"/>, for a caller with no camera.
    /// </summary>
    public WeatherState Update(Vector3 centre, float hour, SkyClock clock, bool held) => Update(centre, hour, clock.SunDirection(hour).Y, held);

    /// <summary>
    /// The weather scheduler: regions, their weathers and the current state.
    /// </summary>
    public WeatherWorld World => _worldState.World;

    /// <summary>
    /// The state of the last <see cref="Update"/>.
    /// </summary>
    public WeatherState State => World.Current;

    /// <summary>
    /// The frame times of the last update (the sky's cloud drift steps by <see cref="FrameTimes.Game"/>).
    /// </summary>
    public FrameTimes Times => _worldState.Times;

    /// <summary>
    /// The game day (the viewer's <c>--day</c> and its day keys, the game's clock).
    /// </summary>
    public int Day { get => _worldState.Day; set => _worldState.Day = value; }

    /// <summary>
    /// The game speed (1 in the viewer) and whether the game is paused (never in the viewer).
    /// </summary>
    public float GameSpeed { get; set; } = 1;

    /// <summary>
    /// The game is paused: the game timers stand (never in the viewer).
    /// </summary>
    public bool Paused { get; set; }

    /// <summary>
    /// Overrides the cloud drift (<c>--cloud-wind</c>); null follows the weather's wind.
    /// </summary>
    public Vector2? CloudWindOverride { get; set; }

    /// <summary>
    /// Writes the weather change lines to the console.
    /// </summary>
    public bool Log { get; set; } = true;


    /// <summary>
    /// One frame: the scheduler at the camera's <paramref name="centre"/> (<see cref="WorldCamera.Centre"/>), the game day and <paramref
    /// name="hour"/> of day. <paramref name="held"/> holds every timer still (a screenshot); real time is measured here otherwise (at most 0.25 s a
    /// frame).
    /// </summary>
    public WeatherState Update(Vector3 centre, double hour, float sunHeight, bool held)
    {
        var worldState = _worldState;
        centre = SamplePosition ?? centre;
        worldState.Centre = centre;
        if (World.UseAreas(TerrainEditLayer.Shared.Maps.Area)) worldState.RegionAreas.Clear();

        float real = held || !worldState.Clock.IsRunning ? 0 : (float)Math.Min(worldState.Clock.Elapsed.TotalSeconds, 0.25);
        worldState.Clock.Restart();
        var times = FrameTimes.FromClock(real, GameSpeed, Paused);
        worldState.Times = times;
        var now = new WeatherTime(Day, hour);
        // The schedule runs from the world's creation (day 0, 00:00; the seasons count from there, as `meitou-tools weather --days 0 ..` prints them)
        // in game minutes, so a start at --day 50 or a jump forward (the step keys, the time slider) passes through every change before it; a jump of
        // more than an hour then snaps everything.
        double from = worldState.Last?.Minutes ?? 0;

        // A replica's clock steps back a few game minutes when its server stalled: the weather stands until the clock is past it again. Snapping
        // there dropped every fade at once (ground dust takes up to 17 minutes to go).
        if (worldState.Last is { } last && now.Minutes < from && from - now.Minutes < WeatherRegion.ClockCorrectionMinutes) now = last;

        for (double m = Math.Floor(from) + 1; m <= now.Minutes; m++)
        {
            var t = WeatherTime.FromHours(m / 60);
            foreach (var region in World.Regions) region.Update(t);
        }
        // The clock moved back (the viewer's time slider or its camera keys set the hour, not the day): nothing to replay, the sky and fog snap as
        // for a long jump.
        if (now.Minutes - from > 60 || (worldState.Last is not null && now.Minutes < from))
        {
            World.Snap();
            times = default;
        }
        worldState.Last = now;
        var state = World.Update(centre, now, times, sunHeight);
        LogChange(state);
        return state;
    }

    /// <summary>
    /// Starts the weather of a new world (a save loaded, a new game) at the game <paramref name="day"/> and <paramref name="hour"/>: a scheduler made
    /// afresh from day 0, as a launch makes it (the same weathers, area map and seed; the options' forced weather forced again), and nothing else of
    /// the world before; then <see cref="Restore"/> with the save's <paramref name="regions"/> (none for a new game or a save without weather).
    /// </summary>
    internal void ForNewWorld(IReadOnlyList<WeatherRegionSnapshot> regions, int day, double hour)
    {
        var previousWorldScheduler = _worldState.World;
        var newWorldScheduler = new WeatherWorld(
            previousWorldScheduler.Data, previousWorldScheduler.Areas.Base, previousWorldScheduler.Seed, WeatherTime.At(0));
        if (_forcedWeather is not null) newWorldScheduler.ForceWeather(_forcedWeather);
        _worldState = new WeatherWorldState(newWorldScheduler);
        Restore(regions, day, hour);
    }

    /// <summary>
    /// The save's <paramref name="regions"/> without those whose weather starts more than a minute after the save's clock (game
    /// <paramref name="day"/> and <paramref name="hour"/>). No save can hold one: a weather starts at the minute it is rolled
    /// (<c>WeatherRegion.StartWeather</c>), so start &lt;= now; saves written before <see cref="ForNewWorld"/> did, with a weather carried over
    /// from the world played before (a new game kept the last world's weather, up to that world's day). <see cref="ForNewWorld"/> replays a
    /// dropped region as one the save lacks. Whole minutes, as the save's clock and the starts are ((hour + minute / 60) x 60 can land a hair
    /// under the minute it means), and one of slack: the frames step the schedule by the clock's hour cast to float, which can round a few
    /// milliseconds ahead, past a minute's turn.
    /// </summary>
    internal static List<WeatherRegionSnapshot> FilterFutureStartTimes(IReadOnlyList<WeatherRegionSnapshot> regions, int day, double hour)
    {
        double latestStartMinute = Math.Round(new WeatherTime(day, hour).Minutes) + 1;
        return regions
            .Where(region => region.WeatherStartMinute <= latestStartMinute)
            .ToList();
    }

    /// <summary>
    /// Continues the regions of a save (docs/formats/save.md "BIOMES") at the game <paramref name="day"/> and <paramref name="hour"/>: the schedules
    /// first run up to that time (so a region the save lacks has its own weather there), then the saved ones take over and the sky snaps to them. The
    /// next frame does not replay.
    /// </summary>
    public void Restore(IReadOnlyList<WeatherRegionSnapshot> regions, int day, double hour)
    {
        Day = day;
        var now = new WeatherTime(day, hour);
        double from = _worldState.Last?.Minutes ?? 0;

        // A region the save holds is set from its snapshot below, which replaces everything the replay would have made of it (docs/engine.md
        // "Loading"): only the others replay, minute by minute from day 0 (a second at day 330 for the 71 regions).
        var saved = regions
            .Select(r => r.RegionId)
            .ToHashSet(StringComparer.Ordinal);
        var replayed = World.Regions
            .Where(r => !saved.Contains(r.Def.StringId))
            .ToList();
        for (double m = Math.Floor(from) + 1; replayed.Count > 0 && m <= now.Minutes; m++)
        {
            var t = WeatherTime.FromHours(m / 60);
            foreach (var region in replayed) region.Update(t);
        }
        World.Restore(regions, now);
        _worldState.Last = now;
    }

    /// <summary>
    /// The weather region the camera is in (the scheduler's, else by its last centre).
    /// </summary>
    WeatherRegion? Here => World.CameraRegion ?? (_worldState.Centre is { } e ? World.RegionAt(e.X, e.Z) : null);

    /// <summary>
    /// The Tab panel's weather list: the weathers of the camera region's season, in its order (empty before the first frame).
    /// </summary>
    public IReadOnlyList<string> Choices() => Here is { } r ? [.. r.Season.Season.Weathers.Select(w => w.Weather.Name)] : [];

    /// <summary>
    /// The list's current entry (-1: a forced weather or no region).
    /// </summary>
    public int Current() => World.ForcedWeather is null && Here is { } r ? r.WeatherEntryIndex : -1;

    /// <summary>
    /// The list's button: the region and its weather.
    /// </summary>
    public string ChoiceLabel() => World.ForcedWeather is { } f ? $"Weather: {f.Name} (forced)"
        : Here is { } r ? $"Weather: {r.Weather.Name}"
        : "Weather";

    /// <summary>
    /// The Tab panel's weather list: the camera region starts the season's weather <paramref name="entry"/> now (a forced weather is released first),
    /// and the sky, fog and ramps snap to it. Returns the line the panel shows.
    /// </summary>
    public string Choose(int entry)
    {
        World.ForceWeather((WeatherDef?)null, snap: true);
        if (Here is not { } region) return "No weather region at the camera yet.";
        string before = region.Weather.Name;
        region.Pick(World.Time, entry);
        World.Snap();
        Console.WriteLine($"weather   chose {region.Def.Name}: {before} -> {region.Weather.Name}");
        string minutes = FormatMinutes(region.WeatherEndMinute - World.Time.Minutes);
        return $"{region.Def.Name}: {before} -> {region.Weather.Name}, strength {region.Strength:0.00}, for {minutes}.";
    }

    /// <summary>
    /// Maps the state onto the sky renderer's weather inputs.
    /// </summary>
    public void Apply(SkyRenderer sky)
    {
        var s = State;
        sky.SkyColourMultiplierInput = s.SkyColourMultiplier;
        sky.CloudDensityInput = s.CloudDensity;
        sky.CloudWind = CloudWindOverride ?? s.CloudDrift;
        sky.FogInput = (s.FogEnabled, s.FogColour, s.FogDistance);
    }

    /// <summary>
    /// The particle effect groups' input from the state: the camera region's effect list (EFFECT, count, respawn; the same list object while the
    /// weather stays, so the groups are kept), the weather strength s and the wind velocity. Empty without a database.
    /// </summary>
    public Meitou.Data.Particles.WeatherEffectInput EffectInput()
    {
        var s = State;
        if (_database is null) return Data.Particles.WeatherEffectInput.None;
        // TODO(effects): the game gives each group the weather's effect strength (WeatherDef.EffectStrength); the groups take the strength s, as the
        // forced adapter did.
        return new Meitou.Data.Particles.WeatherEffectInput
        {
            Effects = EffectsOf(s.Weather, s.Effects), Strength = s.Strength, Wind = s.WindDirection * s.WindSpeed,
            WindDirection = s.WindDirection, WindPush = WindPushing(Here), Region = s.RegionName,
        };
    }

    /// <summary>
    /// The camera-centric effect input (camera, rain, global, global-point, lightning) for the current state, or all effects when a weather is
    /// forced.
    /// </summary>
    public Meitou.Data.Particles.WeatherEffectInput CameraEffectInput()
    {
        if (World.ForcedWeather is not null) return EffectInput();
        var s = State;
        if (_database is null) return Data.Particles.WeatherEffectInput.None;
        if (!_cameraEffectLists.TryGetValue(s.Weather, out var list))
            _cameraEffectLists[s.Weather] = list = [.. EffectsOf(s.Weather, s.Effects).Where(e => e.Effect.IsCameraCentric)];
        return new Meitou.Data.Particles.WeatherEffectInput
        {
            Effects = list, Strength = s.Strength, Wind = s.WindDirection * s.WindSpeed,
            WindDirection = s.WindDirection, WindPush = WindPushing(Here), Region = s.RegionName,
        };
    }

    /// <summary>
    /// Spatial (point and wandering) weather inputs for every region with a cell within <paramref name="maxDistance"/> of
    /// <paramref name="centre"/>. Empty when a weather is forced or without a database.
    /// </summary>
    public IReadOnlyList<Meitou.Data.Particles.RegionWeatherInput> NearbyRegionInputs(Vector3 centre, float maxDistance = 12000)
    {
        var (nearbyDistances, nearbyInputs) = (_worldState.NearbyDistances, _worldState.NearbyInputs);
        nearbyInputs.Clear();
        if (World.ForcedWeather is not null || _database is null) return nearbyInputs;

        nearbyDistances.Clear();
        if (World.CameraRegion is { } camRegion) nearbyDistances[camRegion] = 0;

        var areas = World.Areas;
        var (camCx, camCz) = WeatherAreas.CellOf(centre.X, centre.Z);
        int span = (int)MathF.Ceiling(maxDistance / WeatherAreas.CellSize) + 1;
        float maxD2 = maxDistance * maxDistance;
        for (int cz = camCz - span; cz <= camCz + span; cz++)
        {
            for (int cx = camCx - span; cx <= camCx + span; cx++)
            {
                if (!WeatherAreas.InMap(cx, cz)) continue;
                float d2 = WeatherAreas.DistanceSquaredToCell(cx, cz, centre.X, centre.Z);
                if (d2 > maxD2) continue;
                var region = World.RegionOf(areas.RegionOf(World.Data, cx, cz));
                if (!nearbyDistances.TryGetValue(region, out float prev) || d2 < prev) nearbyDistances[region] = d2;
            }
        }

        foreach (var (region, d2) in nearbyDistances)
        {
            var spatial = SpatialEffectsOf(region.Weather);
            var area = AreaFor(region.Def.Index);
            var input = new Meitou.Data.Particles.WeatherEffectInput
            {
                Effects = spatial,
                Strength = region.Strength,
                Wind = region.WindDirection * region.WindSpeed,
                WindDirection = region.WindDirection,
                WindPush = WindPushing(region),
                Region = region.Def.Name,
            };
            nearbyInputs.Add(new Meitou.Data.Particles.RegionWeatherInput(region.Def.StringId, region.Index, area, input, d2));
        }
        return nearbyInputs;
    }

    /// <summary>
    /// Cached full effect list for <paramref name="weather"/>.
    /// </summary>
    IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry> EffectsOf(WeatherDef weather, IReadOnlyList<WeatherEffectEntry> raw)
    {
        if (!_effectLists.TryGetValue(weather, out var list))
        {
            var entries = new List<Meitou.Data.Particles.WeatherEffectEntry>();
            foreach (var e in raw)
                if (_database!.Find(e.Effect.StringId) is { } record)
                    entries.Add(new(Data.Particles.EffectRecord.From(record, _database), e.MaxCount, (int)e.RespawnMin, (int)e.RespawnMax));
            _effectLists[weather] = list = entries;
        }
        return list;
    }

    /// <summary>
    /// Cached spatial effect list for <paramref name="weather"/>.
    /// </summary>
    IReadOnlyList<Meitou.Data.Particles.WeatherEffectEntry> SpatialEffectsOf(WeatherDef weather)
    {
        if (!_spatialEffectLists.TryGetValue(weather, out var list))
            _spatialEffectLists[weather] = list = [.. EffectsOf(weather, weather.Effects).Where(e => e.Effect.IsSpatial)];
        return list;
    }

    /// <summary>
    /// Cached cell area for a region's <paramref name="colour"/>.
    /// </summary>
    Meitou.Data.Particles.RegionArea AreaFor(int colour)
    {
        if (_worldState.RegionAreas.TryGetValue(colour, out var area)) return area;
        var areas = World.Areas;
        var rects = new List<(float, float, float, float)>();
        for (int j = 0; j < WeatherAreas.Cells; j++)
            for (int i = 0; i < WeatherAreas.Cells; i++)
                if (areas.ColourOf(i, j) == colour) rects.Add(WeatherAreas.CellRect(i, j));
        return _worldState.RegionAreas[colour] = new Meitou.Data.Particles.RegionArea(rects);
    }

    /// <summary>
    /// Logs a change of weather (with <see cref="Log"/>): the forced one by name, else the camera region's when its weather changes.
    /// </summary>
    void LogChange(WeatherState s)
    {
        if (!Log) return;
        var worldState = _worldState;
        if (World.ForcedWeather is { } forced)
        {
            if (worldState.LastForced != forced.Name) Console.WriteLine($"weather   forced {forced.Name}, strength {s.Strength:0.00}");
            worldState.LastForced = forced.Name;
            worldState.LastSerial = -1;
            return;
        }
        worldState.LastForced = "";
        if (World.CameraRegion is not { } region || region.Serial == worldState.LastSerial && worldState.LastRegion == region.Index) return;
        worldState.LastSerial = region.Serial;
        worldState.LastRegion = region.Index;
        Console.WriteLine($"weather   {Describe()}");
    }

    /// <summary>
    /// The line for the log and the statistics: region, season, weather, strength, wind and the time left.
    /// </summary>
    public string Describe()
    {
        var s = State;
        var inv = CultureInfo.InvariantCulture;
        string where;
        if (World.CameraRegion is { } region)
        {
            double left = Math.Max(region.WeatherEndMinute - World.Time.Minutes, 0);
            where = $"{region.Def.Name} ({region.Season.Season.Name}), {s.Weather.Name}, ends in {FormatMinutes(left)}";
        }
        else where = $"forced {s.Weather.Name}";
        float heading = MathF.Atan2(s.WindDirection.Y, s.WindDirection.X) * 180 / MathF.PI;
        return string.Create(inv,
            $"{where}; strength {s.Strength:0.00}, wind {s.WindSpeed:0} u/s heading {heading:0} deg, day {Day}");
    }

    /// <summary>
    /// Whether <paramref name="region"/> is still interpolating a wind change, so the weather pushes the wind onto its effects this frame.
    /// A forced weather holds one wind and does not push.
    /// </summary>
    bool WindPushing(WeatherRegion? region)
    {
        if (region is null || World.ForcedWeather is not null) return false;

        var wind = region.Wind;
        return wind.DurationMinutes > 0 && World.Time.Minutes < wind.StartMinute + wind.DurationMinutes;
    }

    /// <summary>
    /// Game minutes as <c>1 d 3 h</c>, <c>3 h 20 min</c> or <c>45 min</c>.
    /// </summary>
    public static string FormatMinutes(double minutes)
    {
        if (minutes >= 1_000_000 - 1) return "never";
        int m = (int)Math.Round(minutes);
        return m >= 1440 ? $"{m / 1440} d {m % 1440 / 60} h" : m >= 60 ? $"{m / 60} h {m % 60} min" : $"{m} min";
    }
}