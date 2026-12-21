namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Limits replication under load using actual simulation ticks per real second. One hub frame can cover zero, one or several ticks.
/// </summary>
internal sealed class SendCadence
{
    /// <summary>
    /// Below this tick rate two sends every three ticks approach ten updates per second.
    /// </summary>
    const int Threshold = 15;

    /// <summary>
    /// The start of the current measurement in the sender's monotonic seconds and simulation ticks.
    /// </summary>
    (double Time, long Tick)? _start;

    /// <summary>
    /// Whether the last complete sample calls for a reduced cadence.
    /// </summary>
    bool _reduced;

    /// <summary>
    /// Discards idle time when the world stops, the last client leaves or another world loads.
    /// </summary>
    internal void Reset()
    {
        _start = null;
        _reduced = false;
    }

    /// <summary>
    /// Samples before the send decision, including ticks that will not be sent. A frame already covering multiple ticks needs no extra skip.
    /// </summary>
    internal bool Allows(long tick, long? previous, double now, int sendRate)
    {
        if (previous is null || tick < previous) Reset();

        var start = _start ??= (now, tick);
        double elapsed = now - start.Time;
        if (elapsed >= 1)
        {
            double rate = (tick - start.Tick) / elapsed;
            _reduced = rate < Threshold && rate * 2 < sendRate * 3.0;
            _start = (now, tick);
        }

        return !_reduced || tick % 3 != 0 || tick - previous != 1;
    }
}
