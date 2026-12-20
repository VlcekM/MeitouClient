using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A replica's display-rate visual game clock (docs/replication.md "Responsiveness"): advances smoothly on every render frame by
/// <c>realSeconds x speed</c> (still while paused) and slews gently towards the interpolated server snapshot pair, so water, particles, wet
/// surfaces, gear sway, character IK, head turning, heat haze, sky, sun and debris never step at the server's send rate or stall on network jitter.
/// </summary>
sealed class ReplicaVisualClock
{
    #region State

    /// <summary>
    /// Drift (game seconds) beyond which <see cref="TotalHours"/> and <see cref="Tick"/> snap straight to the server instead of slewing (admin time
    /// jumps, reconnect stalls).
    /// </summary>
    const double SnapSeconds = 5;

    /// <summary>
    /// Proportional pull towards the interpolated server clock (per real second) while running.
    /// </summary>
    const double SlewRate = 2;

    /// <summary>
    /// Largest fractional speed adjustment applied while slewing (keeps the visual step strictly positive and bounded).
    /// </summary>
    const double MaxSlewShare = 0.25;

    /// <summary>
    /// Largest single-frame snap gap in game hours across which <see cref="InterpolateHours"/> lerps; wider jumps (admin time edits) take the new
    /// hour directly.
    /// </summary>
    const double MaxLerpHours = 0.5;

    /// <summary>
    /// Largest tick gap across which <see cref="InterpolateTick"/> lerps; wider jumps take the new tick directly.
    /// </summary>
    const long MaxLerpTicks = 600;

    /// <summary>
    /// Whether the clock has been initialised for a world.
    /// </summary>
    bool _started;

    /// <summary>
    /// The world epoch the clock is tracking (a change resets all three tracks).
    /// </summary>
    long _epoch;

    /// <summary>
    /// Continuous monotonic visual game seconds since the world started (never steps backwards; holds still while paused).
    /// </summary>
    public double GameSeconds { get; private set; }

    /// <summary>
    /// Continuous total game hours (<c>day x 24 + hourOfDay</c>) for the sun, moon, sky and weather schedule.
    /// </summary>
    public double TotalHours { get; private set; }

    /// <summary>
    /// Continuous fractional server tick for visual effects timed against simulation ticks (debris, falling limbs, bolt tracers, decapitation).
    /// </summary>
    public double Tick { get; private set; }

    #endregion

    #region Advance

    /// <summary>
    /// Resets the clock to the initial frame of a session or new world epoch.
    /// </summary>
    public void Reset(long epoch, WorldSnapshot previous, WorldSnapshot current, float alpha, double initialGameSeconds)
    {
        _started = true;
        _epoch = epoch;
        GameSeconds = initialGameSeconds;
        TotalHours = InterpolateHours(previous, current, alpha);
        Tick = InterpolateTick(previous, current, alpha);
    }

    /// <summary>
    /// Advances the visual clocks by <paramref name="realSeconds"/> at <paramref name="speed"/> (0 while <paramref name="paused"/>), slewing gently
    /// towards the interpolated server pair (<paramref name="previous"/> to <paramref name="current"/> at <paramref name="alpha"/>).
    /// </summary>
    public void Advance(double realSeconds, long epoch, bool paused, double speed, WorldSnapshot previous, WorldSnapshot current, float alpha,
        double fallbackGameSeconds)
    {
        if (!_started || epoch != _epoch)
        {
            Reset(epoch, previous, current, alpha, fallbackGameSeconds);
            return;
        }

        double targetHours = InterpolateHours(previous, current, alpha);
        double targetTick = InterpolateTick(previous, current, alpha);

        if (paused || speed <= 0)
        {
            // Paused: visual motion holds still, while explicit server time/tick jumps (admin edits, steps) still show.
            if (Math.Abs((targetHours - TotalHours) * GameClock.SecondsPerGameHour) > 0.05) TotalHours = targetHours;
            if (Math.Abs(targetTick - Tick) > 0.5) Tick = targetTick;
            return;
        }

        double dt = Math.Clamp(realSeconds, 0, SimulationClock.MaxFrameSeconds);
        double baseStep = dt * speed;
        double tickSeconds = current.Clock.TickSeconds > 0 ? current.Clock.TickSeconds : 1.0 / SimulationClock.TickRate;

        TotalHours = StepHours(TotalHours, targetHours, baseStep, dt);
        double tickStep = StepTick(targetTick, baseStep, dt, tickSeconds);
        GameSeconds += tickStep;
    }

    /// <summary>
    /// Advances <paramref name="hours"/> smoothly towards <paramref name="targetHours"/>, snapping only on large jumps.
    /// </summary>
    static double StepHours(double hours, double targetHours, double baseStep, double dt)
    {
        double predicted = hours + baseStep / GameClock.SecondsPerGameHour;
        double errorSeconds = (targetHours - predicted) * GameClock.SecondsPerGameHour;
        if (Math.Abs(errorSeconds) > SnapSeconds) return targetHours;

        double maxSlew = MaxSlewShare * baseStep;
        double correction = Math.Clamp(errorSeconds * SlewRate * dt, -maxSlew, maxSlew);
        return predicted + correction / GameClock.SecondsPerGameHour;
    }

    /// <summary>
    /// Advances <see cref="Tick"/> smoothly towards <paramref name="targetTick"/> and returns the smooth game-second step to apply to
    /// <see cref="GameSeconds"/> (never snapping <see cref="GameSeconds"/> on a server jump).
    /// </summary>
    double StepTick(double targetTick, double baseStep, double dt, double tickSeconds)
    {
        double predicted = Tick + baseStep / tickSeconds;
        double errorSeconds = (targetTick - predicted) * tickSeconds;
        if (Math.Abs(errorSeconds) > SnapSeconds)
        {
            Tick = targetTick;
            return baseStep;
        }

        double maxSlew = MaxSlewShare * baseStep;
        double correction = Math.Clamp(errorSeconds * SlewRate * dt, -maxSlew, maxSlew);
        double stepSeconds = baseStep + correction;
        Tick += stepSeconds / tickSeconds;
        return stepSeconds;
    }

    /// <summary>
    /// Server game hours interpolated between <paramref name="previous"/> and <paramref name="current"/> by <paramref name="alpha"/>.
    /// </summary>
    static double InterpolateHours(WorldSnapshot previous, WorldSnapshot current, float alpha)
    {
        double from = previous.Clock.GameHours, to = current.Clock.GameHours;
        if (current.Tick <= previous.Tick || Math.Abs(to - from) > MaxLerpHours) return to;

        return from + (to - from) * Math.Clamp(alpha, 0f, 1f);
    }

    /// <summary>
    /// Server tick interpolated between <paramref name="previous"/> and <paramref name="current"/> by <paramref name="alpha"/>.
    /// </summary>
    static double InterpolateTick(WorldSnapshot previous, WorldSnapshot current, float alpha)
    {
        long from = previous.Tick, to = current.Tick;
        if (to <= from || to - from > MaxLerpTicks) return to;

        return from + (to - from) * Math.Clamp(alpha, 0f, 1f);
    }

    #endregion
}
