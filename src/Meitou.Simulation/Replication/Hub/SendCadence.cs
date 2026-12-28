namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Limits replication under load using elapsed tick progress and the dedicated loop's cost before the frame limiter.
/// One hub frame can cover zero, one or several ticks.
/// </summary>
internal sealed class SendCadence
{
    /// <summary>
    /// Two sends every three ticks approach ten updates per second at this simulation rate.
    /// </summary>
    const int Threshold = 15;

    /// <summary>
    /// Seconds available for one step at the target rate.
    /// </summary>
    const double Budget = 1.0 / Threshold;

    /// <summary>
    /// Reserve at most a tenth of the deadline for jitter. Cheap captures need less headroom.
    /// </summary>
    const double Margin = Budget * 0.1;

    /// <summary>
    /// Require three full samples with spare time before putting skipped sends back.
    /// </summary>
    const int RecoverySamples = 3;

    /// <summary>
    /// The start of the current measurement in the sender's monotonic seconds and simulation ticks.
    /// </summary>
    (double Time, long Tick)? _start;

    /// <summary>
    /// Seconds of loop work in the sample, including frames without a step. Zero for callers without host measurements.
    /// </summary>
    double _work;

    /// <summary>
    /// Successful captures and their tick-thread time in seconds, including deferred publication.
    /// </summary>
    (int Count, double Seconds) _captures;

    /// <summary>
    /// Distinct ticks skipped by this controller in the sample. Control-only frames can revisit the same tick.
    /// </summary>
    (int Count, long Tick) _skips;

    /// <summary>
    /// Consecutive samples in which full-rate sending would fit comfortably.
    /// </summary>
    int _stable;

    /// <summary>
    /// Whether to skip a send every third tick.
    /// </summary>
    bool _reduced;

    /// <summary>
    /// Discards idle time when the world stops, the last client leaves or another world loads.
    /// </summary>
    internal void Reset()
    {
        _start = null;
        _reduced = false;
        _stable = 0;
        ClearCosts();
    }

    /// <summary>
    /// Counts work on the dedicated loop thread before sleeping. Stopped worlds have no active measurement.
    /// </summary>
    internal void ObserveLoopWork(double seconds)
    {
        if (_start is not null) _work += seconds;
    }

    /// <summary>
    /// Measures what skipping a send can save. Worker encode and fan-out overlap the next tick.
    /// </summary>
    internal void ObserveCapture(double seconds)
    {
        if (_start is null) return;

        _captures.Count++;
        _captures.Seconds += seconds;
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
            Decide(tick - start.Tick, elapsed, sendRate);
            _start = (now, tick);
            ClearCosts();
        }

        if (!_reduced || tick % 3 != 0 || tick - previous != 1) return true;

        if (_skips.Count == 0 || _skips.Tick != tick) _skips = (_skips.Count + 1, tick);

        return false;
    }

    /// <summary>
    /// Without dedicated frame timings keep the tick-rate rule. With timings, charge skipped sends at their measured cost before
    /// considering recovery, so reaching 15 TPS by skipping sends does not immediately undo the saving.
    /// </summary>
    void Decide(long ticks, double elapsed, int sendRate)
    {
        double rate = ticks / elapsed;
        bool reducesRate = rate * 2 < sendRate * 3.0;
        if (ticks <= 0 || !reducesRate || _work == 0)
        {
            _stable = 0;
            _reduced = reducesRate && rate < Threshold;
            return;
        }

        double capture = _captures.Count == 0 ? 0 : _captures.Seconds / _captures.Count;
        double full = (_work + capture * _skips.Count) / ticks;
        double headroom = Math.Min(Margin, capture / 3);
        if (full + headroom >= Budget)
        {
            _stable = 0;
            _reduced = true;
            return;
        }

        if (!_reduced) return;

        _stable = full + headroom <= Budget - Margin ? _stable + 1 : 0;
        if (_stable >= RecoverySamples) _reduced = false;
    }

    /// <summary>
    /// Starts another measurement without discarding the decision.
    /// </summary>
    void ClearCosts()
    {
        _work = 0;
        _captures = default;
        _skips = default;
    }
}