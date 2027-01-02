using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// Dedicated host clock policy. The chosen frequency is per game second at every speed.
/// </summary>
enum SlowshiftMode
{
    /// <summary>
    /// Switch between 30, 15 and 10 Hz with sustained changes in load.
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
/// Simulation pressure at the current speed. Dedicated servers include capture and exclude the frame limiter.
/// At 2x twice the steps fall due, so a step has half the time: a server that holds 1x at 30 Hz may only hold 2x at 15. A sustained overrun
/// limits catch-up batches and either shifts the world to 15 then 10 Hz or slows only background NPC work.
/// </summary>
sealed class ServerWorkload(bool slowshift = true)
{
    /// <summary>
    /// Seconds per normal tick at 1x. The second downshift has twice this budget.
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
    /// The step being tried. At 15 Hz a reversal must start a fresh settling interval.
    /// </summary>
    int _pendingStep;

    /// <summary>
    /// Recovery marks for returning to 30 and 15 Hz. A failed recovery tightens only its own mark.
    /// </summary>
    readonly double[] _release = [Release, 2 * Release];

    /// <summary>
    /// Consecutive unpaused time within budget since trying a faster cadence.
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
        bool Reduced, bool SlowshiftEnabled, bool FixedCadence, double NextRate);

    /// <summary>
    /// Reads the controller between frames. Hide a previous world's reading and any held value while paused or before the first measured step.
    /// </summary>
    internal Reading? Read(World? world, SimulationClock clock)
    {
        if (world is null || world.Epoch != _last.Epoch || world.Tick < _last.Tick || clock.IsPaused || _seconds == 0) return null;

        double scale = 1000 / Pace(clock);
        bool fixedCadence = world.Settings.Server?.FixedSlowshift == true;
        int step = Step(world, clock);
        var (next, threshold) = fixedCadence ? (step, clock.TickSeconds) : Next(step);
        double rate = slowshift ? SimulationClock.TickRate / next : SimulationClock.TickRate;

        return new Reading(_seconds * scale, threshold * scale, _pending, LoadSpeedLimit.SettleSeconds, step > 1, slowshift, fixedCadence, rate);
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
            _release[0] = Release;
            _release[1] = 2 * Release;
            Set(world, clock, world.Settings.Server?.FixedSlowshift == true ? 2 : 1);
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
    /// Each change needs a full interval beyond the same threshold. At 15 Hz either adjacent rate can be next.
    /// </summary>
    void Track(World world, SimulationClock clock, double cost, double elapsed)
    {
        _seconds += (cost * Pace(clock) - _seconds) * 0.1;
        if (world.Settings.Server?.FixedSlowshift == true) return;

        int step = Step(world, clock);
        var (next, threshold) = Next(step);
        bool recovering = next < step;
        bool crossing = recovering ? _seconds < threshold : _seconds > threshold;

        if (step <= _release.Length) TrackRecovery(step, elapsed);
        if (!crossing || next != _pendingStep) _pending = 0;
        if (!crossing) return;

        _pendingStep = next;
        _pending += elapsed;
        if (_pending < LoadSpeedLimit.SettleSeconds) return;

        // Reduced work alone can cross the release threshold even when demand is unchanged.
        if (recovering) _release[next - 1] = _seconds * LoadSpeedLimit.ReleaseShare;

        Set(world, clock, next);
        _pending = _stable = 0;
    }

    /// <summary>
    /// Restore the usual recovery mark once the faster rate has held for a full interval.
    /// </summary>
    void TrackRecovery(int step, double elapsed)
    {
        _stable = _seconds <= step * Budget ? _stable + elapsed : 0;
        if (_stable >= LoadSpeedLimit.SettleSeconds) _release[step - 1] = step * Release;
    }

    /// <summary>
    /// Whether the dedicated server is currently over its per-tick work budget or in reduced-cadence overload mode.
    /// </summary>
    internal bool IsOverloaded(World world, SimulationClock clock) =>
        world.Settings.Server?.FixedSlowshift == true ? _seconds > clock.TickSeconds : Step(world, clock) > 1 || _seconds > Budget;

    /// <summary>
    /// With Slowshift disabled the first reduction affects background work alone.
    /// </summary>
    static int Step(World world, SimulationClock clock) => world.ReduceBackgroundWork ? 2 : clock.ClockStep;

    /// <summary>
    /// The adjacent step and its threshold, shared by the controller and the live dashboard.
    /// </summary>
    (int Step, double Threshold) Next(int step)
    {
        if (step == 1) return (2, Budget);
        if (slowshift && step == 2 && _seconds > 2 * Budget) return (3, 2 * Budget);

        return (step - 1, _release[step - 2]);
    }

    /// <summary>
    /// How many times faster than at 1x the steps of <paramref name="clock"/> fall due.
    /// </summary>
    static double Pace(SimulationClock clock) => Math.Max(1, clock.Speed);

    /// <summary>
    /// At 1x, give the hub a chance to process commands and send after each tick instead of alternating one and two ticks per loop. The second tick
    /// waits for the next frame (<see cref="Backlog"/>), which then starts without a sleep.
    /// </summary>
    void Set(World world, SimulationClock clock, int step)
    {
        bool busy = step > 1;
        int clockStep = slowshift ? step : 1;
        if (clock.ClockStep != clockStep)
        {
            clock.ClockStep = clockStep;
            Console.WriteLine($"slowshift target {1 / clock.TickSeconds:0} ticks per game second, work {_seconds / Pace(clock) * 1000:0.00} ms per tick");
        }

        // Do not slow routine AI a second time when the whole world is already stepping less often.
        world.SetTickSeconds(clock.Slowshift ? (float)clock.TickSeconds : world.Settings.TickSeconds);
        world.ReduceBackgroundWork = busy && !slowshift;
        clock.MaxTicksPerFrame = busy ? 1 : SimulationClock.DefaultMaxTicksPerFrame;
        clock.MaxBacklog = busy ? Backlog : 0;
    }
}
