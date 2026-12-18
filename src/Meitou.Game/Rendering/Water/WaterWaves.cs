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
    /// The game hours of the last <see cref="Step"/> (null: none yet, the next takes its values at once).
    /// </summary>
    double? _lastHours;

    /// <summary>
    /// The smoothed wind factor.
    /// </summary>
    float _wind;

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
    /// How much higher the sea is than the weather makes it, from <c>MEITOU_SEA_SCALE</c> (0.1 to 10, clamped; 1 when unset or not a number):
    /// a storm's sea, which the game's weather never blows. The wind waves get the wind that makes them that high (<see cref="WindWaveMaps"/>)
    /// and a higher sea grows to it away from the coast (<c>oceanScale</c> in the water's shaders); the shore waves take a share of it
    /// (<see cref="Step"/>), as a storm's sea breaks further out (scaled whole, a steep shore stood under breakers as high as the open sea). Read once at start-up.
    /// </summary>
    public static float SeaScale { get; } = ReadSeaScale();

    /// <summary>
    /// The shore waves' mean period (s).
    /// </summary>
    public static float Period => BreakerPeriod;

    /// <summary>
    /// See <see cref="SeaScale"/>.
    /// </summary>
    static float ReadSeaScale()
    {
        string? text = Environment.GetEnvironmentVariable("MEITOU_SEA_SCALE");
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (!float.TryParse(text, System.Globalization.NumberStyles.Float, invariant, out float scale) || !float.IsFinite(scale)) return 1;

        return Math.Clamp(scale, 0.1f, 10f);
    }

    /// <summary>
    /// Usable values before the first frame, which then takes its wind at once.
    /// </summary>
    public WaveSet()
    {
        Step(0, Vector2.UnitX, 0);
        _lastHours = null;
    }

    /// <summary>
    /// <see cref="Step(double, Vector2, float, float)"/> with the weather's shore waves.
    /// </summary>
    public void Step(double gameHours, Vector2 windDirection, float windSpeed) => Step(gameHours, windDirection, windSpeed, 0);

    /// <summary>
    /// Advances the breakers and the normals' time to <paramref name="gameHours"/> (a step is at most 1 game second; the wind direction is unused).
    /// The shore waves are higher by <see cref="SeaScale"/> to the power <paramref name="seaShare"/> (0 to 1).
    /// </summary>
    public void Step(double gameHours, Vector2 windDirection, float windSpeed, float seaShare)
    {
        _ = windDirection;

        double dt = _lastHours is { } last ? Math.Clamp((gameHours - last) * SecondsPerGameHour, 0, 1) : 0;
        bool first = _lastHours is null;
        _lastHours = gameHours;

        double seconds = gameHours * SecondsPerGameHour;
        NormalTime = (float)(seconds / 600 % 1e4);

        float target = WindFactor(windSpeed);
        _wind = first ? target : _wind + (target - _wind) * (float)(1 - Math.Exp(-dt / 10));

        float swell = (0.6f + 0.6f * MathF.Min(_wind, 1.5f)) * MathF.Pow(SeaScale, Math.Clamp(seaShare, 0, 1));
        Shore = new Vector4((float)(seconds % ClockWrap), 2.2f * swell, Period, 3.5f * swell);
    }
}
