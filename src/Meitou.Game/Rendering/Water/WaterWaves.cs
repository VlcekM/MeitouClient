using System.Numerics;

namespace Meitou.Game.Rendering.Water;

/// <summary>
/// The Meitou water's clock-driven parameters besides the open waves (<see cref="WindWaveMaps"/>; <see cref="WaterRenderer"/>, docs/render-water.md
/// "Meitou water"): the shore's breakers and the normal maps' scrolling. Visual only: the game's water stays a flat plane at Y = 100.
/// Everything runs on the game clock, so it stands still while paused and speeds up with the game speed. The shore waves follow the game clock
/// frame by frame and their size follows the wind over about ten seconds, so a change of weather never makes them jump.
/// Units are the world's (1 unit = 1 dm); seconds are game seconds at speed 1 (1 game hour = 109.09 s, docs/game/game-loop.md).
/// </summary>
public sealed class WaveSet
{
    /// <summary>
    /// Real seconds per game hour at game speed 1 (docs/game/game-loop.md "Day length").
    /// </summary>
    public const double SecondsPerGameHour = 1200.0 / 11.0;

    /// <summary>
    /// The shore waves: one every <see cref="BreakerPeriod"/> seconds on average, in sets of seven (the
    /// shader's waveCount, docs/render-water.md "Shore waves").
    /// </summary>
    public const float BreakerPeriod = 8;

    /// <summary>
    /// The largest <see cref="SeaScale"/>.
    /// </summary>
    internal const float MaxSeaScale = 10;

    /// <summary>
    /// See <see cref="SeaScale"/>.
    /// </summary>
    static float s_seaScale = 1;

    /// <summary>
    /// The game hours of the last <see cref="Step"/> (null: none yet, the next takes its values at once).
    /// </summary>
    double? _lastHours;

    /// <summary>
    /// The smoothed wind factor.
    /// </summary>
    float _wind;

    /// <summary>
    /// The shore waves' share of their size that a <see cref="SeaScale"/> under 1 leaves, eased to it as the wind is (1 at a scale of 1 or more).
    /// </summary>
    float _calm = 1;

    /// <summary>
    /// The shore waves' clock wraps here: 4096 sets of seven waves, so a wave's number (mod 4096, the shader's per-wave noise) and its set do not
    /// jump.
    /// </summary>
    public static double ClockWrap => 4096.0 * 7 * Period;

    /// <summary>
    /// x the shore waves' clock (game seconds, below <see cref="ClockWrap"/>), y the run-up height, z the mean wave period (s), w the waves' height
    /// (units).
    /// </summary>
    public Vector4 Shore;

    /// <summary>
    /// The game-clock time for the normal maps' scrolling, in the unit the Faithful water's time has (seconds / 600).
    /// </summary>
    public float NormalTime;

    /// <summary>
    /// The wind factor: 0 calm, 1 at 60 units per second (a stiff breeze), at most 1.5.
    /// </summary>
    public static float WindFactor(float windSpeed) => Math.Clamp(windSpeed / 60f, 0f, 1.5f);

    /// <summary>
    /// How much higher the sea is than the weather makes it (the Graphics > Water setting <c>WorldFrame.WaveScaleSlider</c>, 0 to 10, clamped;
    /// 1 by default): 0 still water, below 1 a calmer sea, above it a storm's, which the game's weather never blows. The wind waves get the wind
    /// that makes them that high (<see cref="WindWaveMaps"/>) and a higher sea grows to it away from the coast (<c>seaScales</c> in the water's
    /// shaders); the shore waves are sized by the sea as it stands at the coast (<see cref="Step(double, Vector2, float, float)"/>), and
    /// below 1 their calm-day size too (<see cref="_calm"/>). Read every frame: the sea eases over to a new value.
    /// </summary>
    public static float SeaScale
    {
        get => s_seaScale;
        internal set => s_seaScale = float.IsFinite(value) ? Math.Clamp(value, 0f, MaxSeaScale) : 1;
    }

    /// <summary>
    /// The shore waves' mean period (s).
    /// </summary>
    public static float Period => BreakerPeriod;

    /// <summary>
    /// Usable values before the first frame, which then takes its wind at once.
    /// </summary>
    public WaveSet()
    {
        Step(0, Vector2.UnitX, 0);
        _lastHours = null;
    }

    /// <summary>
    /// The open sea's significant height at the wind's cap (units; <see cref="WindWaveMaps.MaxSeaWind"/>): a sea that high makes the shore
    /// waves as high as the strongest wind does.
    /// </summary>
    const float CapSeaHeight = 30;

    /// <summary>
    /// Advances the breakers and the normals' time to <paramref name="gameHours"/> (a step is at most 1 game second; the wind direction is
    /// unused), the shore waves as high as the wind makes them.
    /// </summary>
    public void Step(double gameHours, Vector2 windDirection, float windSpeed)
    {
        _ = windDirection;

        double dt = Advance(gameHours, out bool first);
        float target = WindFactor(windSpeed);
        float ease = (float)(1 - Math.Exp(-dt / 10));
        _wind = first ? target : _wind + (target - _wind) * ease;
        float calm = MathF.Min(SeaScale, 1);
        _calm = first ? calm : _calm + (calm - _calm) * ease;
        SetShore((0.6f + 0.6f * MathF.Min(_wind, 1.5f)) * _calm);
    }

    /// <summary>
    /// <see cref="Step(double, Vector2, float)"/> with the shore waves sized by the open sea: <paramref name="seaHeight"/> is its
    /// significant height as it stands at the coast (units), so the breakers are that sea's and grow and calm with it; 0 or less, the
    /// wind sizes them.
    /// </summary>
    public void Step(double gameHours, Vector2 windDirection, float windSpeed, float seaHeight)
    {
        Step(gameHours, windDirection, windSpeed);
        if (seaHeight > 0) SetShore(0.6f * _calm + 0.9f * seaHeight / CapSeaHeight);
    }

    /// <summary>
    /// Moves the clock to <paramref name="gameHours"/>: the game seconds since the last step (1 at most).
    /// </summary>
    double Advance(double gameHours, out bool first)
    {
        double dt = _lastHours is { } last ? Math.Clamp((gameHours - last) * SecondsPerGameHour, 0, 1) : 0;
        first = _lastHours is null;
        _lastHours = gameHours;
        NormalTime = (float)(gameHours * SecondsPerGameHour / 600 % 1e4);

        return dt;
    }

    /// <summary>
    /// <see cref="Shore"/> at the clock's time for shore waves of the factor <paramref name="swell"/> (0.6 a calm day's, 1.5 the wind cap's).
    /// </summary>
    void SetShore(float swell)
    {
        double seconds = (_lastHours ?? 0) * SecondsPerGameHour;
        Shore = new Vector4((float)(seconds % ClockWrap), 2.2f * swell, Period, 3.5f * swell);
    }
}
