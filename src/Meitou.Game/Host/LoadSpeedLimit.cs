using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// Keeps a loaded server off the speeds that would not run anyway (docs/replication.md "Replica session"; engine choice). A world whose tick
/// takes T ms runs at most 1000 / T ticks a second at any speed, so a speed adds nothing over the speed button below it once that one fills the
/// time by itself (T x the lower speed reaches the current tick duration): the frames only get longer and the players' updates rarer. The clock
/// then runs at the lower button, and so on down to 1x, and goes back up once the tick time is under <see cref="ReleaseShare"/> of that mark. A
/// speed just asked for is stepped down at once; after that a change counts once it has held for <see cref="SettleSeconds"/>, so a save's
/// hitch does not move the clock.
/// </summary>
sealed class LoadSpeedLimit
{
    /// <summary>
    /// Unpaused real seconds the speed that fits the load must differ from the clock's before the clock follows it.
    /// </summary>
    public const double SettleSeconds = 3;

    /// <summary>
    /// The share of the mark the load must fall under before a held clock goes back up, so it does not swing round the mark.
    /// </summary>
    internal const double ReleaseShare = 0.8;

    /// <summary>
    /// The speed the clock was asked for while it is held lower (0: not held).
    /// </summary>
    double _asked;

    /// <summary>
    /// The speed the clock is held at while <see cref="_asked"/> is set.
    /// </summary>
    double _held;

    /// <summary>
    /// Seconds the speed that fits the load has differed from the clock's; <see cref="SettleSeconds"/> from the start for a speed just asked
    /// for, which has nothing to wait out.
    /// </summary>
    double _pending = SettleSeconds;

    /// <summary>
    /// The cadence at the last vote evaluation. A change gives the existing request a new budget immediately.
    /// </summary>
    bool _slowshift;

    /// <summary>
    /// Whether the clock is held under the speed it was asked for.
    /// </summary>
    public bool Holds => _asked > 0;

    /// <summary>
    /// The clock was set from outside (a vote, a pause, the operator): what it runs at now is what was asked, and is weighed at once.
    /// </summary>
    public void Forget() => (_asked, _held, _pending) = (0, 0, SettleSeconds);

    /// <summary>
    /// Sets <paramref name="clock"/> to the fastest speed, up to the one asked, that the smoothed <paramref name="tickMs"/> (0: not measured)
    /// still gains from: at once for a speed just asked for, else once that speed has differed from the clock's for <see cref="SettleSeconds"/>
    /// of the frames' <paramref name="dt"/>.
    /// </summary>
    public void Apply(SimulationClock clock, double tickMs, double dt)
    {
        if (clock.IsPaused) return;

        // Set from outside without a word: the speed it has is the one asked.
        if (_asked > 0 && clock.Speed != _held) Forget();

        double asked = _asked > 0 ? _asked : clock.Speed;
        if (_slowshift != clock.Slowshift)
        {
            _slowshift = clock.Slowshift;
            Forget();
            clock.SetSpeed(asked);
        }

        double fits = Fitting(clock, asked, tickMs);
        if (fits == clock.Speed)
        {
            _pending = 0;
            return;
        }

        _pending += Math.Min(dt, ServerClockPolicy.MaxTrackedFrameSeconds);
        if (_pending < SettleSeconds) return;

        clock.SetSpeed(fits);
        (_asked, _held, _pending) = fits < asked ? (asked, fits, 0) : (0, 0, 0);
    }

    /// <summary>
    /// The fastest of <paramref name="asked"/> and the speed buttons below it that a tick of <paramref name="tickMs"/> gains from: one step down
    /// for as long as the button below fills the time by itself.
    /// </summary>
    double Fitting(SimulationClock clock, double asked, double tickMs)
    {
        // At 15 Hz a 2x vote can still gain time over 1x until a step takes 66.7 ms.
        double budget = 1000 * clock.TickSeconds;
        double speed = asked;

        while (LowerStep(clock, speed) is { } lower)
        {
            // Held at the lower button already (or under it): back up only once clearly under the mark.
            double mark = _asked > 0 && _held <= lower ? budget * ReleaseShare : budget;
            if (tickMs * lower < mark) break;

            speed = lower;
        }

        return speed;
    }

    /// <summary>
    /// The fastest speed button below <paramref name="speed"/>; null at 1x and under.
    /// </summary>
    static double? LowerStep(SimulationClock clock, double speed)
    {
        double? lower = null;
        foreach (double step in clock.Speeds)
        {
            if (step < speed && !(step <= lower)) lower = step;
        }

        return lower;
    }
}
