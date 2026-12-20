using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// Dedicated server pressure at normal speed. Counts work on the loop thread including capture, excluding the frame limiter.
/// A sustained overrun limits catch-up batches and either shifts the world to 15 Hz or slows only background NPC work.
/// </summary>
sealed class ServerWorkload(bool slowshift = true)
{
    /// <summary>
    /// Both thresholds are relative to normal cadence, even while the server is running at half rate.
    /// </summary>
    const double Budget = 1 / SimulationClock.TickRate;

    /// <summary>
    /// The world observed last frame and its tick after the frame.
    /// </summary>
    (long Epoch, long Tick) _last;

    /// <summary>
    /// Smoothed seconds of work per completed tick.
    /// </summary>
    double _seconds;

    /// <summary>
    /// Unpaused seconds over budget or below the recovery threshold.
    /// </summary>
    double _pending;

    /// <summary>
    /// Control-only frames between steps still cost work and count toward the settling interval.
    /// </summary>
    (double Time, double Work) _between;

    /// <summary>
    /// Samples a completed frame, changing cadence only after the load has settled. A new world starts at full cadence.
    /// </summary>
    public void Observe(World world, SimulationClock clock, double dt, double work)
    {
        var previous = _last;
        _last = (world.Epoch, world.Tick);
        if (previous.Epoch != world.Epoch || world.Tick < previous.Tick)
        {
            _between = default;
            _seconds = _pending = 0;
            Set(world, clock, false);
            return;
        }

        if (clock.IsPaused)
        {
            _between = default;
            return;
        }

        _between.Time += Math.Min(dt, ServerClockPolicy.MaxTrackedFrameSeconds);
        _between.Work += work;
        if (world.Tick == previous.Tick) return;

        double cost = _between.Work / (world.Tick - previous.Tick);
        double elapsed = _between.Time;
        _between = default;
        Track(world, clock, cost, elapsed);
    }

    /// <summary>
    /// Compare smoothed work per simulation step against the original budget in both modes.
    /// </summary>
    void Track(World world, SimulationClock clock, double cost, double elapsed)
    {
        _seconds += (cost - _seconds) * 0.1;
        bool busy = world.ReduceBackgroundWork || clock.Slowshift;
        double budget = Budget * (busy ? LoadSpeedLimit.ReleaseShare : 1);
        if (busy ? _seconds >= budget : _seconds <= budget)
        {
            _pending = 0;
            return;
        }

        _pending += elapsed;
        if (_pending < LoadSpeedLimit.SettleSeconds) return;

        Set(world, clock, !busy);
        _pending = 0;
    }

    /// <summary>
    /// At 1x, give the hub a chance to process commands and send after each tick instead of alternating one and two ticks per loop.
    /// </summary>
    void Set(World world, SimulationClock clock, bool busy)
    {
        bool shift = busy && slowshift;
        if (clock.Slowshift != shift)
        {
            clock.Slowshift = shift;
            Console.WriteLine($"slowshift target {1 / clock.TickSeconds:0} ticks per game second, work {_seconds * 1000:0.00} ms per tick");
        }

        // Halving both the world rate and the background turn rate would leave routine AI at a quarter of its normal cadence.
        world.SetTickSeconds(shift ? (float)clock.TickSeconds : world.Settings.TickSeconds);
        world.ReduceBackgroundWork = busy && !shift;
        clock.MaxTicksPerFrame = busy ? 1 : SimulationClock.DefaultMaxTicksPerFrame;
    }
}
