using Meitou.Data.Particles;
using Meitou.Data.World;
using Meitou.Game.Rendering.Sky;
using Meitou.Simulation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The weather the simulation reads (<see cref="World.Weather"/>, docs/formats/weather.md "Effects on characters"): the renderer's scheduler gives
/// each place its region's weather (<see cref="WeatherWorld.RegionAt"/>, the schedule only: a weather forced at the camera stays a view setting), and
/// the live units of its particle groups whose EFFECT has an <c>affect type</c> are the local effects. Without a weather (the viewer's
/// <c>--no-weather</c>) nothing acts.
/// </summary>
sealed class WeatherFeed(GameHost host)
{
    /// <summary>
    /// The simulation's <see cref="IWeatherSource"/>: each place's region weather from the renderer's scheduler, and the local effect zones.
    /// </summary>
    internal sealed class HostWeather(Func<WorldWeather?> weather) : IWeatherSource
    {
        /// <summary>
        /// The live effect zones collected this frame (<see cref="UpdateWeatherSource"/>).
        /// </summary>
        public readonly List<WeatherAffectZone> ZoneList = [];
        /// <inheritdoc/>
        public IReadOnlyList<WeatherAffectZone> Zones => ZoneList;
        /// <summary>
        /// A weather every point gets instead of the schedule's (the <c>--scene acid</c> harness).
        /// </summary>
        public WeatherHere? Forced;
        /// <summary>
        /// The WEATHER record forced by an admin (<see cref="DebugSetWeather"/>), or null when each region follows its own schedule.
        /// </summary>
        public WeatherDef? AdminWeather;

        /// <inheritdoc/>
        public IReadOnlyList<WeatherRegionSnapshot> Regions => weather()?.World.Snapshot() ?? [];

        /// <inheritdoc/>
        public WeatherHere? At(float x, float z)
        {
            if (Forced is { } forced) return forced;
            if (weather()?.World is not { } world) return null;
            var region = world.RegionAt(x, z);
            if (AdminWeather is { } admin)
            {
                float strength = world.ForcedStrength;
                return new WeatherHere(admin.AffectType, strength, region.Def.AcidicGround, region.Def.AcidicWater,
                    admin.WindSpeedAt(strength), admin.Wetness);
            }

            return new WeatherHere(region.Weather.AffectType, region.Strength, region.Def.AcidicGround, region.Def.AcidicWater,
                region.WindSpeed, region.Weather.Wetness);
        }
    }

    /// <summary>
    /// The weather source handed to the world, made on the first frame.
    /// </summary>
    internal HostWeather? WeatherSource;

    /// <summary>
    /// The session epoch whose weather a replica took from the server (0: none yet).
    /// </summary>
    long _replicaWeatherEpoch;

    /// <summary>
    /// The last <see cref="WorldSnapshot.WeatherRegionsRevision"/> a replica took.
    /// </summary>
    long _replicaWeatherRevision;

    /// <summary>
    /// The session epoch for which <see cref="_forcedWeatherRevision"/> was last synced (0: none yet).
    /// </summary>
    long _forcedWeatherEpoch;

    /// <summary>
    /// The last <see cref="WorldSnapshot.ForcedWeatherRevision"/> applied to <see cref="GameHost.ActiveWeather"/> (-1: none yet).
    /// </summary>
    long _forcedWeatherRevision = -1;

    /// <summary>
    /// A replica shows the weather regions of its server: each world the session shows starts from them, as a load of a save does it, then takes
    /// every change the server publishes.
    /// </summary>
    void TakeServerWeather()
    {
        if (host.Session.HasWorld || host.ActiveWeather is not { } weather) return;

        var snapshot = host.Session.CurrentSnapshot;
        bool newWorld = _replicaWeatherEpoch != host.Session.Epoch;
        if (!newWorld && _replicaWeatherRevision == snapshot.WeatherRegionsRevision) return;

        var clock = host.Session.Clock;

        // Nothing of the world shown before is kept.
        if (newWorld) weather.ForNewWorld(snapshot.WeatherRegions, (int)clock.Day, clock.HourOfDay);

        weather.World.Follow(snapshot.WeatherRegions, new WeatherTime((int)clock.Day, clock.HourOfDay));
        _replicaWeatherEpoch = host.Session.Epoch;
        _replicaWeatherRevision = snapshot.WeatherRegionsRevision;
    }

    /// <summary>
    /// Applies the world's admin weather override (<see cref="WorldSnapshot.ForcedWeatherId"/>) to the renderer's scheduler and the simulation's
    /// weather source whenever its revision changes or a new world loads with one active.
    /// </summary>
    void SyncForcedWeather()
    {
        if (host.ActiveWeather is not { } weather) return;

        long epoch = host.Session.Epoch;
        var snapshot = host.Session.CurrentSnapshot;
        long revision = snapshot.ForcedWeatherRevision;
        if (_forcedWeatherEpoch == epoch && _forcedWeatherRevision == revision) return;

        bool epochChanged = _forcedWeatherEpoch != epoch;
        _forcedWeatherEpoch = epoch;
        _forcedWeatherRevision = revision;

        string? wanted = snapshot.ForcedWeatherId;

        // A new world without an admin override keeps its launch options (--weather) or natural schedule.
        if (epochChanged && wanted is null)
        {
            if (WeatherSource is not null) WeatherSource.AdminWeather = null;
            return;
        }

        if (wanted is null)
        {
            weather.World.ForceWeather((WeatherDef?)null, snap: true);
            if (WeatherSource is not null) WeatherSource.AdminWeather = null;
            return;
        }

        var def = weather.World.Data.Weathers.FirstOrDefault(w => w.StringId == wanted);
        weather.World.ForceWeather(def, snap: true);
        if (WeatherSource is not null) WeatherSource.AdminWeather = def;
    }

    /// <summary>
    /// Once a frame, before the simulation's ticks: hands the weather to the world and collects the affecting units of the particle groups (units
    /// whose life is over do not act; an effect without an <c>effect radius</c> is left out, an engine choice: the original then takes 0.375 x the
    /// width of its particle bounds, which Meitou does not keep).
    /// </summary>
    internal void UpdateWeatherSource()
    {
        WeatherSource ??= new HostWeather(() => host.ActiveWeather);
        if (host.Session is WorldSession local) local.World.Weather = WeatherSource;
        TakeServerWeather();
        SyncForcedWeather();
        var zones = WeatherSource.ZoneList;
        zones.Clear();
        if (host.ActiveEffects is not { } effects) return;
        Collect(effects.Groups);
        Collect(effects.MapGroups);

        void Collect(IReadOnlyList<EffectGroup> groups)
        {
            foreach (var g in groups)
            {
                var e = g.Effect;
                if (e.AffectType == WeatherAffecting.None || !(e.EffectRadius > 0)) continue;
                foreach (var u in g.Units)
                    if (!u.Stopped)
                        zones.Add(new WeatherAffectZone(u.Position, e.EffectRadius, e.AffectType, e.EffectStrength));
            }
        }
    }
}
