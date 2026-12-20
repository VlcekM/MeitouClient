using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// Dedicated server pressure at normal speed. Counts work on the loop thread including capture, excluding the frame limiter.
/// A sustained overrun limits catch-up batches and slows only background NPC work.
/// </summary>
sealed class ServerWorkload
{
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
    /// Samples a completed frame, changing cadence only after the load has settled. A new world starts at full cadence.
    /// </summary>
    public void Observe(World world, SimulationClock clock, double dt, double work)
    {
        var previous = _last;
        _last = (world.Epoch, world.Tick);
        if (previous.Epoch != world.Epoch || world.Tick < previous.Tick)
        {
            _seconds = _pending = 0;
            Set(world, clock, false);
            return;
        }

        if (clock.IsPaused || world.Tick == previous.Tick) return;

        double cost = work / (world.Tick - previous.Tick);
        _seconds += (cost - _seconds) * 0.1;
        bool busy = world.ReduceBackgroundWork;
        double budget = clock.TickSeconds * (busy ? LoadSpeedLimit.ReleaseShare : 1);
        if ((_seconds >= budget) == busy)
        {
            _pending = 0;
            return;
        }

        _pending += Math.Min(dt, ServerClockPolicy.MaxTrackedFrameSeconds);
        if (_pending < LoadSpeedLimit.SettleSeconds) return;

        Set(world, clock, !busy);
        _pending = 0;
    }

    /// <summary>
    /// At 1x, give the hub a chance to process commands and send after each tick instead of alternating one and two ticks per loop.
    /// </summary>
    static void Set(World world, SimulationClock clock, bool busy)
    {
        world.ReduceBackgroundWork = busy;
        clock.MaxTicksPerFrame = busy ? 1 : SimulationClock.DefaultMaxTicksPerFrame;
    }
}
