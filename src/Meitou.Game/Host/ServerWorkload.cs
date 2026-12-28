using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// Dedicated host clock policy. The chosen frequency is per game second at every speed.
/// </summary>
enum SlowshiftMode
{
    /// <summary>
    /// Switch between 30 and 15 Hz with sustained changes in load.
    /// </summary>
    Auto,

    /// <summary>
    /// Keep the normal 30 Hz clock.
    /// </summary>
    Off,

    /// <summary>
    /// Keep the reduced 15 Hz clock.
    /// </summary>
    Always,
}

/// <summary>
/// Dedicated server pressure at the clock's speed. Counts work on the loop thread including capture, excluding the frame limiter.
/// At 2x twice the steps fall due, so a step has half the time: a server that holds 1x at 30 Hz may only hold 2x at 15. A sustained overrun
/// limits catch-up batches and either shifts the world to 15 Hz or slows only background NPC work.
/// </summary>
sealed class ServerWorkload(bool slowshift = true)
{
    /// <summary>
    /// Both thresholds are relative to normal cadence, even while the server is running at half rate.
    /// </summary>
    const double Budget = 1 / SimulationClock.TickRate;

    /// <summary>
    /// Normal recovery threshold in seconds per step.
    /// </summary>
    const double Release = Budget * LoadSpeedLimit.ReleaseShare;

    /// <summary>
    /// The ticks an overloaded loop may be late by and still make up (0.1 s of game time at full cadence).
    /// </summary>
    const int Backlog = 3;

    /// <summary>
    /// The world observed last frame and its tick after the frame.
    /// </summary>
    (long Epoch, long Tick) _last;

    /// <summary>
    /// Smoothed seconds of work per completed tick, times the clock's speed (1x and under count as 1x).
    /// </summary>
    double _seconds;

    /// <summary>
    /// Unpaused seconds over budget or below the recovery threshold.
    /// </summary>
    double _pending;

    /// <summary>
    /// After a recovery, require a further drop in reduced work if full cadence cannot hold for one settling interval.
    /// </summary>
    double _release = Release;

    /// <summary>
    /// Consecutive unpaused time within budget since trying full cadence again.
    /// </summary>
    double _stable;

    /// <summary>
    /// Control-only frames between steps still cost work and count toward the settling interval.
    /// </summary>
    (double Time, double Work) _between;

    /// <summary>
    /// The two sides of the cadence comparison in milliseconds per step at the current speed, and unpaused time towards the next switch.
    /// </summary>
    internal readonly record struct Reading(double WorkMs, double ThresholdMs, double PendingSeconds, double SettleSeconds,
        bool Reduced, bool SlowshiftEnabled, bool FixedCadence);

    /// <summary>
    /// Reads the controller between frames. Hide a previous world's reading and any held value while paused or before the first measured step.
    /// </summary>
    internal Reading? Read(World? world, SimulationClock clock)
    {
        if (world is null || world.Epoch != _last.Epoch || world.Tick < _last.Tick || clock.IsPaused || _seconds == 0) return null;

        bool busy = Busy(world, clock);
        double scale = 1000 / Pace(clock);

        bool fixedCadence = world.Settings.Server?.FixedSlowshift == true;
        double threshold = fixedCadence ? clock.TickSeconds : Threshold(busy);

        return new Reading(_seconds * scale, threshold * scale, _pending, LoadSpeedLimit.SettleSeconds, busy, slowshift, fixedCadence);
    }

    /// <summary>
    /// Samples a completed frame, changing cadence only after the load has settled. A new world starts at its configured cadence.
    /// </summary>
    public void Observe(World world, SimulationClock clock, double dt, double work, ServerLoopProfile? profile = null)
    {
        var previous = _last;
        _last = (world.Epoch, world.Tick);
        if (previous.Epoch != world.Epoch || world.Tick < previous.Tick)
        {
            profile?.Reset();
            _between = default;
            _seconds = _pending = _stable = 0;
            _release = Release;
            Set(world, clock, world.Settings.Server?.FixedSlowshift == true);
            return;
        }

        if (clock.IsPaused)
        {
            profile?.BreakInterval();
            _between = default;
            return;
        }

        _between.Time += Math.Min(dt, ServerClockPolicy.MaxTrackedFrameSeconds);
        _between.Work += work;
        if (world.Tick == previous.Tick) return;

        long steps = world.Tick - previous.Tick;
        double cost = _between.Work / steps;
        profile?.Record(steps, cost, System.Diagnostics.Stopwatch.GetTimestamp());

        double elapsed = _between.Time;
        _between = default;
        Track(world, clock, cost, elapsed);
    }

    /// <summary>
    /// Compare smoothed work per simulation step against the original budget in both modes.
    /// </summary>
    void Track(World world, SimulationClock clock, double cost, double elapsed)
    {
        _seconds += (cost * Pace(clock) - _seconds) * 0.1;
        if (world.Settings.Server?.FixedSlowshift == true) return;

        bool busy = Busy(world, clock);
        double threshold = Threshold(busy);
        if (busy ? _seconds >= threshold : _seconds <= threshold)
        {
            if (!busy && _release < Release)
            {
                _stable += elapsed;
                if (_stable >= LoadSpeedLimit.SettleSeconds) _release = Release;
            }

            _pending = 0;
            return;
        }

        _stable = 0;
        _pending += elapsed;
        if (_pending < LoadSpeedLimit.SettleSeconds) return;

        // Reduced work alone can cross the release threshold even when demand is unchanged.
        if (busy) _release = _seconds * LoadSpeedLimit.ReleaseShare;

        Set(world, clock, !busy);
        _pending = 0;
    }

    /// <summary>
    /// Whether the dedicated server is currently over its per-tick work budget or in reduced-cadence overload mode.
    /// </summary>
    internal bool IsOverloaded(World world, SimulationClock clock) =>
        world.Settings.Server?.FixedSlowshift == true ? _seconds > clock.TickSeconds : Busy(world, clock) || _seconds > Budget;

    /// <summary>
    /// Both forms of reduced work use the recovery threshold.
    /// </summary>
    static bool Busy(World world, SimulationClock clock) => world.ReduceBackgroundWork || clock.Slowshift;

    /// <summary>
    /// The current mark, including the tighter recovery requirement after an unsuccessful return to normal cadence.
    /// </summary>
    double Threshold(bool busy) => busy ? _release : Budget;

    /// <summary>
    /// How many times faster than at 1x the steps of <paramref name="clock"/> fall due.
    /// </summary>
    static double Pace(SimulationClock clock) => Math.Max(1, clock.Speed);

    /// <summary>
    /// At 1x, give the hub a chance to process commands and send after each tick instead of alternating one and two ticks per loop. The second tick
    /// waits for the next frame (<see cref="Backlog"/>), which then starts without a sleep.
    /// </summary>
    void Set(World world, SimulationClock clock, bool busy)
    {
        bool shift = busy && slowshift;
        if (clock.Slowshift != shift)
        {
            clock.Slowshift = shift;
            Console.WriteLine($"slowshift target {1 / clock.TickSeconds:0} ticks per game second, work {_seconds / Pace(clock) * 1000:0.00} ms per tick");
        }

        // Halving both the world rate and the background turn rate would leave routine AI at a quarter of its normal cadence.
        world.SetTickSeconds(shift ? (float)clock.TickSeconds : world.Settings.TickSeconds);
        world.ReduceBackgroundWork = busy && !shift;
        clock.MaxTicksPerFrame = busy ? 1 : SimulationClock.DefaultMaxTicksPerFrame;
        clock.MaxBacklog = busy ? Backlog : 0;
    }
}
