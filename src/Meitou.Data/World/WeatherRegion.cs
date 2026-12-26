using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// A region's weather fog: whether it is on (0..1 while fading), its colour and its distance.
/// </summary>
public readonly record struct RegionFog(float Enabled, Vector3 Colour, float Distance);

/// <summary>
/// A region's wind change in progress: from (speed, heading) at <see cref="StartMinute"/> to the targets over <see cref="DurationMinutes"/>
/// (docs/formats/weather.md "Wind"). The heading is an angle in the ground plane, direction = (cos h, sin h) in (x, z); the angle is lerped linearly,
/// so a change across ±π goes the long way round as the game's does (<b>Verified</b>: <c>FUN_1409dc0e0</c> lerps with <c>FUN_1409b1cd0</c>; a save
/// caught mid-change agrees).
/// </summary>
public readonly record struct WindInterpolation(double StartMinute, double DurationMinutes, float Speed0, float Heading0, float Speed1, float Heading1)
{
    /// <summary>
    /// The speed and the unit direction at <paramref name="minute"/>: both lerped over the change (clamped to its ends; a change of no duration is at
    /// its targets).
    /// </summary>
    public (float Speed, Vector2 Direction) At(double minute)
    {
        float u = DurationMinutes <= 0 ? 1 : (float)Math.Clamp((minute - StartMinute) / DurationMinutes, 0, 1);
        float speed = Speed0 + (Speed1 - Speed0) * u;
        float heading = Heading0 + (Heading1 - Heading0) * u;
        return (speed, new Vector2(MathF.Cos(heading), MathF.Sin(heading)));
    }
}

/// <summary>
/// Everything a region needs to continue from a saved game (the random source is not part of it: a restored region draws from a fresh seeded
/// sequence).
/// </summary>
public sealed record WeatherRegionSnapshot(string RegionId, string SeasonId, int SeasonIndex, int SeasonEndDay, string WeatherId, int WeatherEntryIndex,
    double WeatherStartMinute, double WeatherEndMinute, float Strength, WindInterpolation Wind, double NextWindUpdateMinute, RegionFog FogFrom,
    double FogFadeMinutes);

/// <summary>
/// One weather region's schedule (docs/formats/weather.md "Seasons", "Choosing a weather", "Wind", "Fog"): the season calendar, the chain of weathers
/// by weight and duration, the strength, the wind and the fog fade. It runs on its own seeded random source, whatever the camera does.
/// </summary>
public sealed class WeatherRegion
{
    #region Schedule

    /// <summary>
    /// The share of a weather's duration over which its fog fades in from the previous weather's.
    /// </summary>
    public const double FogFadeShare = 0.025;
    /// <summary>
    /// The wind change after an update is interpolated over this share of the wind update time.
    /// </summary>
    public const double WindInterpolationShare = 0.05;

    /// <summary>
    /// The clock steps back by less than this many game minutes only where it corrects itself (a server that stalled, docs/replication.md "Visual
    /// clock"): the weather goes on through it; a longer step back is a jump.
    /// </summary>
    public const double ClockCorrectionMinutes = 10;

    /// <summary>
    /// The server's schedule of this region as last taken (<see cref="Follow"/>); null where the region runs its own.
    /// </summary>
    WeatherRegionSnapshot? _followed;
    /// <summary>
    /// The region's random source: seeded from the world's seed and the region's index, reseeded on <see cref="Restore"/>.
    /// </summary>
    Random _random;
    /// <summary>
    /// The region's seed: the world's seed varied by the region's index.
    /// </summary>
    readonly int _seed;
    /// <summary>
    /// The wind change in progress (<see cref="Wind"/>).
    /// </summary>
    WindInterpolation _wind;
    /// <summary>
    /// The fog the current weather's fades in from.
    /// </summary>
    RegionFog _fogFrom;
    /// <summary>
    /// Game minutes the fog fade takes: <see cref="FogFadeShare"/> of the weather's duration, 0 for the first weather.
    /// </summary>
    double _fogFadeMinutes;

    /// <param name="def">The region's record.</param>
    /// <param name="index">The region's position in the data (it varies the seed).</param>
    /// <param name="seed">The world's seed; the region's own sequence is derived from it and <paramref name="index"/>.</param>
    /// <param name="start">The game time the region is created at: its first season starts, and its first weather is chosen.</param>
    public WeatherRegion(RegionDef def, int index, int seed, WeatherTime start)
    {
        Def = def;
        Index = index;
        this._seed = unchecked(seed * 1000003 + index * 7919 + 17);
        _random = new Random(this._seed);
        SeasonIndex = 0;
        SeasonEndDay = start.Day + Season.Days;
        StartWeather(start, first: true);
        SyncWind(start.Minutes);
    }

    /// <summary>
    /// The region's record.
    /// </summary>
    public RegionDef Def { get; }
    /// <summary>
    /// The region's position in <see cref="WeatherData.Regions"/>.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// The position of the current season in <see cref="RegionDef.Seasons"/>.
    /// </summary>
    public int SeasonIndex { get; private set; }
    /// <summary>
    /// The current season.
    /// </summary>
    public RegionSeason Season => Def.Seasons[SeasonIndex];
    /// <summary>
    /// The day count at which the next season starts.
    /// </summary>
    public int SeasonEndDay { get; private set; }

    /// <summary>
    /// The position of the current weather in the season's <see cref="SeasonDef.Weathers"/>.
    /// </summary>
    public int WeatherEntryIndex { get; private set; }
    /// <summary>
    /// The current weather's entry in the season.
    /// </summary>
    public SeasonWeather Entry => Season.Season.Weathers[WeatherEntryIndex];
    /// <summary>
    /// The current weather.
    /// </summary>
    public WeatherDef Weather => Entry.Weather;
    /// <summary>
    /// Game minutes (since day 0) at which the current weather started and at which it ends.
    /// </summary>
    public double WeatherStartMinute { get; private set; }
    /// <summary>
    /// See <see cref="WeatherStartMinute"/>.
    /// </summary>
    public double WeatherEndMinute { get; private set; }
    /// <summary>
    /// The weather strength s (0..1): scales wind speed, rain, dust and heat haze.
    /// </summary>
    public float Strength { get; private set; }
    /// <summary>
    /// Counts the weathers started so far; a change means the camera's sky should start its transition.
    /// </summary>
    public int Serial { get; private set; }

    /// <summary>
    /// The wind speed at the last update (units/s).
    /// </summary>
    public float WindSpeed { get; private set; }
    /// <summary>
    /// The wind's unit direction in the ground plane (x, z).
    /// </summary>
    public Vector2 WindDirection { get; private set; } = Vector2.UnitX;
    /// <summary>
    /// The wind change in progress.
    /// </summary>
    public WindInterpolation Wind => _wind;
    /// <summary>
    /// The game minute of the next wind update.
    /// </summary>
    public double NextWindUpdateMinute { get; private set; }

    /// <summary>
    /// Advances the schedule to <paramref name="now"/>: a new season when the day count reaches the season's end, a new weather when the current one
    /// has run out, a wind update when it is due. A region that follows a server's (<see cref="Follow"/>) waits for the server's choices.
    /// </summary>
    public void Update(WeatherTime now)
    {
        double t = now.Minutes;
        if (_followed is not null)
        {
            SyncWind(t);
            return;
        }

        if (now.Day >= SeasonEndDay)
        {
            var fog = FogAt(t);   // before the season (and with it the entry index) changes
            SeasonIndex = (SeasonIndex + 1) % Def.Seasons.Count;
            SeasonEndDay = now.Day + Season.Days;
            StartWeather(now, first: false, fog);
        }
        else if (t >= WeatherEndMinute)
            StartWeather(now, first: false, FogAt(t));
        else if (t >= NextWindUpdateMinute)
        {
            TurnWind(t, Weather, Strength, Weather.WindUpdateLimit / 360f);
            NextWindUpdateMinute = t + Weather.WindUpdateMinutes;
        }
        SyncWind(t);
    }

    /// <summary>
    /// Sets <see cref="WindSpeed"/> and <see cref="WindDirection"/> to the wind at <paramref name="minute"/>.
    /// </summary>
    void SyncWind(double minute) => (WindSpeed, WindDirection) = _wind.At(minute);

    /// <summary>
    /// The region's weather fog at a game time: the previous weather's fog fades into the current weather's over the first 2.5 % of its duration.
    /// </summary>
    public RegionFog FogAt(double minute)
    {
        var w = Weather;
        float targetEnabled = w.FogEnabled ? 1 : 0;
        float targetDistance = w.FogDistanceAt(WindSpeed);
        float k = _fogFadeMinutes <= 0 ? 1 : (float)Math.Clamp((minute - WeatherStartMinute) / _fogFadeMinutes, 0, 1);
        // A time before the weather began only comes from a clock moved back (the viewer's time slider, its camera keys' time of day): the fade is
        // over, as it would be after it; holding k at 0 there showed the previous weather's fog (a dust storm's, say) for as long as the clock stayed
        // before the start. A weather just taken from a server may begin a moment after the shown clock: its fade has yet to start.
        if (k >= 1 || minute < WeatherStartMinute - ClockCorrectionMinutes) return new RegionFog(targetEnabled, w.FogColour, targetDistance);
        var from = _fogFrom;
        float enabled = from.Enabled + (targetEnabled - from.Enabled) * k;
        // Observed: a side that is off lends its colour and distance to the other, so only the on/off weight fades (an "off" record's distance is not
        // meant to be seen).
        if (from.Enabled <= 0) return new RegionFog(enabled, w.FogColour, targetDistance);
        if (targetEnabled <= 0) return new RegionFog(enabled, from.Colour, from.Distance);
        return new RegionFog(enabled, Vector3.Lerp(from.Colour, w.FogColour, k), from.Distance + (targetDistance - from.Distance) * k);
    }

    #endregion

    #region Choosing

    /// <summary>
    /// The viewer's weather list (not the game's): starts the season's weather <paramref name="entry"/> (an index into
    /// <see cref="SeasonDef.Weathers"/>) now, with a new duration and strength, fading the fog in as after any change.
    /// </summary>
    public void Pick(WeatherTime now, int entry)
    {
        StartWeather(now, first: false, FogAt(now.Minutes), pick: Math.Clamp(entry, 0, Season.Season.Weathers.Count - 1));
        SyncWind(now.Minutes);
    }

    /// <summary>
    /// Starts a weather now: <paramref name="pick"/> or one chosen by weight, a rolled duration (cut at the end of a time window) and strength; the
    /// first weather gets a random steady wind and its own fog at once, a later one retargets the wind and fades the fog from
    /// <paramref name="previousFog"/>.
    /// </summary>
    void StartWeather(WeatherTime now, bool first, RegionFog previousFog = default, int pick = -1)
    {
        double t = now.Minutes;
        var season = Season.Season;

        int entry = pick >= 0 ? pick : Choose(season, now);
        var chosen = season.Weathers[entry];
        int minutes = RollMinutes(chosen.MinMinutes, chosen.MaxMinutes);
        double end = t + minutes;
        if (chosen.Weather.HasTimeWindow)
        {
            // Cut at today's end time (Verified, FUN_1409dcf60: also when already past). Choose skips past-cutoff weathers whenever another
            // eligible weather exists; if none does (or a manual pick forced one), ending at the next whole hour avoids re-rolling every update
            // while still never running Venge's beams through the night (#374).
            double cut = now.Day * WeatherTime.MinutesPerDay + chosen.Weather.EndTime * 60.0;
            if (cut <= t) cut = (Math.Floor(t / 60) + 1) * 60;
            end = Math.Min(end, cut);
        }
        float s = RollStrength(season);

        WeatherEntryIndex = entry;
        WeatherStartMinute = t;
        WeatherEndMinute = end;
        Strength = s;
        Serial++;

        if (first)
        {
            float speed = chosen.Weather.WindSpeedAt(s);
            var dir = new Vector2(_random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1);
            dir = dir.LengthSquared() < 1e-8f ? Vector2.UnitX : Vector2.Normalize(dir);
            float heading = MathF.Atan2(dir.Y, dir.X);
            _wind = new WindInterpolation(t, 0, speed, heading, speed, heading);
            _fogFrom = new RegionFog(chosen.Weather.FogEnabled ? 1 : 0, chosen.Weather.FogColour, chosen.Weather.FogDistanceMax);
            _fogFadeMinutes = 0;
        }
        else
        {
            TurnWind(t, chosen.Weather, s, 1);
            _fogFrom = previousFog;
            _fogFadeMinutes = FogFadeShare * (end - t);
        }
        NextWindUpdateMinute = t + chosen.Weather.WindUpdateMinutes;
    }

    /// <summary>
    /// The index of the season's next weather: a weighted pick among the weathers with weight above 0 that are not out of their time window (the
    /// controller's whole hour in [start, end]); a single candidate is taken as is, none gives the season's last weather. A weather whose today's
    /// <c>end time</c> cutoff is already past ends on the very next update in the original (<c>FUN_1409dcf60</c>), so any other eligible weather
    /// wins at once; only when none exists do past-cutoff weathers remain in the pool.
    /// </summary>
    int Choose(SeasonDef season, WeatherTime now)
    {
        int hour = now.WholeHour;
        double t = now.Minutes;
        var candidates = new List<int>(season.Weathers.Count);
        long sum = CollectCandidates(season, now, hour, t, skipPastEnd: true, candidates);
        if (candidates.Count == 0) sum = CollectCandidates(season, now, hour, t, skipPastEnd: false, candidates);
        if (candidates.Count == 0) return season.Weathers.Count - 1;
        if (candidates.Count == 1) return candidates[0];
        double r = _random.NextDouble() * sum;
        long running = 0;
        foreach (int i in candidates)
        {
            running += season.Weathers[i].Weight;
            if (running > r) return i;
        }
        return candidates[^1];
    }

    /// <summary>
    /// Appends the indices of positive-weight in-window weathers in <paramref name="season"/> to <paramref name="candidates"/> and returns their
    /// combined weight.
    /// </summary>
    static long CollectCandidates(SeasonDef season, WeatherTime now, int hour, double t, bool skipPastEnd, List<int> candidates)
    {
        long sum = 0;
        for (int i = 0; i < season.Weathers.Count; i++)
        {
            var w = season.Weathers[i];
            if (w.Weight <= 0 || !w.Weather.IsInWindow(hour)) continue;
            if (skipPastEnd && PastEndTime(w.Weather, now, t)) continue;
            candidates.Add(i);
            sum += w.Weight;
        }
        return sum;
    }

    /// <summary>
    /// Whether <paramref name="w"/> has a time window whose today's end time is already at or before <paramref name="t"/>.
    /// </summary>
    static bool PastEndTime(WeatherDef w, WeatherTime now, double t) =>
        w.HasTimeWindow && now.Day * WeatherTime.MinutesPerDay + w.EndTime * 60.0 <= t;

    /// <summary>
    /// A whole number of minutes in [min, max], both inclusive: <c>min + trunc(r · (max − min + 1))</c>.
    /// </summary>
    int RollMinutes(int min, int max)
    {
        max = Math.Max(min, max);
        return Math.Clamp(min + (int)(_random.NextDouble() * (max - min + 1)), min, max);
    }

    /// <summary>
    /// <c>clamp(random[limit min, limit max] × random[multiplier min, multiplier max], 0, 1)</c>.
    /// </summary>
    float RollStrength(SeasonDef season)
    {
        float limit = season.StrengthLimitMin + (season.StrengthLimitMax - season.StrengthLimitMin) * _random.NextSingle();
        float mult = Def.StrengthMultiplierMin + (Def.StrengthMultiplierMax - Def.StrengthMultiplierMin) * _random.NextSingle();
        return Math.Clamp(limit * mult, 0, 1);
    }

    #endregion

    #region Wind

    /// <summary>
    /// Sends the wind to a new speed and heading, <paramref name="share"/> of the way: all of it for a new weather (Verified (decompiled),
    /// FUN_1409dcf60: the new weather's own speed and any heading), <c>wind update limit / 360</c> for the updates while a weather lasts
    /// (FUN_1409dc0e0). The heading turns by a random angle in ±π · share from the current one, read back unsigned (0..π) as the game does; both are
    /// interpolated over <c>round(0.05 × wind update time)</c> minutes.
    /// </summary>
    void TurnWind(double t, WeatherDef w, float strength, float share)
    {
        var (speed, direction) = _wind.At(t);
        float heading = MathF.Acos(Math.Clamp(direction.X, -1f, 1f));
        float targetSpeed = speed + (w.WindSpeedAt(strength) - speed) * share;
        float targetHeading = WrapPi(heading + (_random.NextSingle() * 2 - 1) * MathF.PI * share);
        double duration = Math.Round(WindInterpolationShare * w.WindUpdateMinutes, MidpointRounding.AwayFromZero);
        _wind = new WindInterpolation(t, duration, speed, heading, targetSpeed, targetHeading);
    }

    /// <summary>
    /// An angle wrapped into [−π, π].
    /// </summary>
    public static float WrapPi(float angle) => MathF.IEEERemainder(angle, MathF.Tau);

    #endregion

    #region Saving

    /// <summary>
    /// What the region needs to continue from a save.
    /// </summary>
    public WeatherRegionSnapshot Snapshot() => new(Def.StringId, Season.Season.StringId, SeasonIndex, SeasonEndDay, Weather.StringId, WeatherEntryIndex,
        WeatherStartMinute, WeatherEndMinute, Strength, _wind, NextWindUpdateMinute, _fogFrom, _fogFadeMinutes);

    /// <summary>
    /// Continues from a snapshot of this region. The season and the weather are found by their StringIds (so a mod that reorders a list does not
    /// shift them), else by the saved index, clamped into the current lists.
    /// </summary>
    public void Restore(WeatherRegionSnapshot s, WeatherTime now)
    {
        Take(s, now);
        _random = new Random(unchecked(_seed + SeasonEndDay * 31 + (int)WeatherStartMinute));
        Serial++;
    }

    /// <summary>
    /// Takes the server's schedule of this region and leaves every later choice to the server: its random source is not sent, so a client's own rolls
    /// would part from it at the first change. The sky, fog and ramps fade into a new weather as after any change.
    /// </summary>
    public void Follow(WeatherRegionSnapshot s, WeatherTime now)
    {
        if (s == _followed) return;

        bool newWeather = s.WeatherId != Weather.StringId || s.WeatherStartMinute != WeatherStartMinute;
        Take(s, now);
        _followed = s;
        if (newWeather) Serial++;
    }

    /// <summary>
    /// Sets the season, weather, wind and fog fade to those of <paramref name="s"/>.
    /// </summary>
    void Take(WeatherRegionSnapshot s, WeatherTime now)
    {
        int season = s.SeasonId.Length == 0 ? -1 : Def.Seasons.ToList().FindIndex(x => x.Season.StringId == s.SeasonId);
        SeasonIndex = season >= 0 ? season : Math.Clamp(s.SeasonIndex, 0, Def.Seasons.Count - 1);
        SeasonEndDay = s.SeasonEndDay;
        var weathers = Season.Season.Weathers;
        int weather = s.WeatherId.Length == 0 ? -1 : weathers.ToList().FindIndex(x => x.Weather.StringId == s.WeatherId);
        WeatherEntryIndex = weather >= 0 ? weather : Math.Clamp(s.WeatherEntryIndex, 0, weathers.Count - 1);
        WeatherStartMinute = s.WeatherStartMinute;
        WeatherEndMinute = s.WeatherEndMinute;
        Strength = s.Strength;
        _wind = s.Wind;
        NextWindUpdateMinute = s.NextWindUpdateMinute;
        _fogFrom = s.FogFrom;
        _fogFadeMinutes = s.FogFadeMinutes;
        SyncWind(now.Minutes);
    }

    #endregion

    public override string ToString() => $"{Def.Name}: {Season.Season.Name} (until day {SeasonEndDay}), {Weather.Name} s={Strength:0.00}";
}