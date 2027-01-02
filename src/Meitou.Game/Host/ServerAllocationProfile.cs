using System.Diagnostics;

namespace Meitou.Game.Host;

/// <summary>
/// Process-wide managed allocations, sampled independently of the tick thread so a slow join or save capture still contributes to the peak.
/// </summary>
sealed class ServerAllocationProfile : IDisposable
{
    /// <summary>
    /// Cumulative byte count paired with a monotonic timestamp.
    /// </summary>
    readonly record struct Sample(long At, long Bytes);

    /// <summary>
    /// A reporting window and the largest rolling one-second allocation in it, in decimal MB. A short first window may have no peak yet.
    /// </summary>
    internal readonly record struct Window(double Seconds, double AllocatedMB, double? PeakMBps, double MaxGapMs);

    /// <summary>
    /// Target timer period. Actual intervals can be longer, particularly during a blocking collection.
    /// </summary>
    const int PeriodMs = 100;

    /// <summary>
    /// Serializes timer samples and frame-thread window boundaries.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Samples inside the last second, oldest first.
    /// </summary>
    readonly Queue<Sample> _recent = new(16);

    /// <summary>
    /// Last sample at or before the rolling boundary, or the initial reading during the first second.
    /// </summary>
    Sample _before;

    /// <summary>
    /// Most recent sample, for measuring the sampling gap.
    /// </summary>
    Sample _latest;

    /// <summary>
    /// Beginning of the current hub window.
    /// </summary>
    Sample _start;

    /// <summary>
    /// Largest one-second reading ending in this window.
    /// </summary>
    double? _peak;

    /// <summary>
    /// Largest interval between readings ending in this window, in stopwatch ticks.
    /// </summary>
    long _gap;

    /// <summary>
    /// Active from the first world sample through shutdown.
    /// </summary>
    readonly Timer _timer;

    /// <summary>
    /// Start after the initial load.
    /// </summary>
    internal ServerAllocationProfile()
    {
        Reset();
        _timer = new Timer(Observe, null, PeriodMs, PeriodMs);
    }

    /// <summary>
    /// Discard the previous world's measurements.
    /// </summary>
    internal void Reset()
    {
        lock (_gate)
        {
            _recent.Clear();
            _before = _latest = Read();
            BeginWindow();
        }
    }

    /// <summary>
    /// Include the frame's final allocations and keep the rolling history across adjacent reports.
    /// </summary>
    internal Window Finish()
    {
        lock (_gate)
        {
            Record();
            var elapsed = Stopwatch.GetElapsedTime(_start.At, _latest.At);
            var window = new Window(elapsed.TotalSeconds, (_latest.Bytes - _start.Bytes) / 1e6, _peak, _gap * 1000.0 / Stopwatch.Frequency);
            BeginWindow();
            return window;
        }
    }

    /// <summary>
    /// Stop sampling when the dedicated server stops.
    /// </summary>
    public void Dispose() => _timer.Dispose();

    /// <summary>
    /// Start the next totals at the exact sample ending the previous window.
    /// </summary>
    void BeginWindow()
    {
        _start = _latest;
        _peak = null;
        _gap = 0;
    }

    /// <summary>
    /// Timer callback, independent of simulation progress.
    /// </summary>
    void Observe(object? state)
    {
        lock (_gate) Record();
    }

    /// <summary>
    /// Interpolate between the readings bracketing the start of the second, so timer jitter does not change the duration compared.
    /// </summary>
    void Record()
    {
        var now = Read();
        if (now.At <= _latest.At) return;

        _gap = Math.Max(_gap, now.At - _latest.At);
        _latest = now;
        _recent.Enqueue(now);

        long boundary = now.At - Stopwatch.Frequency;
        if (_before.At > boundary) return;

        while (_recent.Peek().At <= boundary) _before = _recent.Dequeue();

        var after = _recent.Peek();
        double fraction = (double)(boundary - _before.At) / (after.At - _before.At);
        double bytes = now.Bytes - _before.Bytes - fraction * (after.Bytes - _before.Bytes);
        _peak = Math.Max(_peak ?? 0, bytes / 1e6);
    }

    /// <summary>
    /// Use the runtime's inexpensive process counter, which includes allocations on background and worker threads.
    /// </summary>
    static Sample Read() => new(Stopwatch.GetTimestamp(), GC.GetTotalAllocatedBytes());
}
