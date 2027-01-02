using System.Diagnostics;
using Meitou.Game.Rendering.Bench;

namespace Meitou.Game.Host;

/// <summary>
/// Tick-weighted frame costs for a dedicated server. The limiter only contributes to the elapsed gap, never to work.
/// </summary>
sealed class ServerLoopProfile : IDisposable
{
    /// <summary>
    /// Milliseconds per step including the intervening control-only frames.
    /// </summary>
    readonly List<double> _work = new(320);

    /// <summary>
    /// Completion-to-completion intervals. A catch-up batch cannot hide a stall by spreading it over several steps.
    /// </summary>
    readonly List<double> _gaps = new(320);

    /// <summary>
    /// Completion time of the last batch, retained between adjacent windows.
    /// </summary>
    long? _completed;

    /// <summary>
    /// The last hub window consumed, compared by identity even across loads.
    /// </summary>
    ServerHubHost.Report? _last;

    /// <summary>
    /// Process-wide allocation totals and rolling peaks.
    /// </summary>
    readonly ServerAllocationProfile _allocations = new();

    /// <summary>
    /// Process-wide GC pause time at the start of this window.
    /// </summary>
    TimeSpan _paused;

    /// <summary>
    /// Last completed blocking collection reported.
    /// </summary>
    long _blocking;

    /// <summary>
    /// Last completed background collection reported.
    /// </summary>
    long _background;

    /// <summary>
    /// Start a new series on world replacement or rewind.
    /// </summary>
    internal void Reset()
    {
        BreakInterval();
        _allocations.Reset();
        Clear();
    }

    /// <summary>
    /// Release the allocation sampler at the end of the run.
    /// </summary>
    public void Dispose() => _allocations.Dispose();

    /// <summary>
    /// Time spent paused or loading does not count towards the next step's gap.
    /// </summary>
    internal void BreakInterval() => _completed = null;

    /// <summary>
    /// Account for every completed step, even when the clock asks for several steps per frame.
    /// </summary>
    internal void Record(long steps, double secondsPerStep, long now)
    {
        if (_completed is { } previous) _gaps.Add(Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds);

        _completed = now;
        for (long i = 0; i < steps; i++) _work.Add(secondsPerStep * 1000);
    }

    /// <summary>
    /// The hub closes its window during the frame. Include that frame's remaining work before logging.
    /// </summary>
    internal void Report(ServerHubHost.Report? window)
    {
        if (window is null || ReferenceEquals(window, _last)) return;

        _last = window;
        var allocation = _allocations.Finish();
        if (BenchStats.Summarize(_work) is { } work)
        {
            var gap = BenchStats.Summarize(_gaps);
            double paused = (GC.GetTotalPauseDuration() - _paused).TotalMilliseconds;
            string peak = allocation.PeakMBps?.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) ?? "n/a";
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"loopprof  steps={work.N} workMeanMs={work.Mean:F2} workP95Ms={work.P95:F2} workP99Ms={work.P99:F2} workMaxMs={work.Max:F2} " +
                $"gapP99Ms={gap?.P99 ?? 0:F2} gapMaxMs={gap?.Max ?? 0:F2} pausedMs={paused:F2} allocatedMB={allocation.AllocatedMB:F2} " +
                $"allocationSeconds={allocation.Seconds:F6} peakAllocatedMBps={peak} allocationGapMs={allocation.MaxGapMs:F2} at={window.At}"));
        }

        LogCollection(GCKind.FullBlocking, ref _blocking);
        LogCollection(GCKind.Background, ref _background);
        Clear();
    }

    /// <summary>
    /// Report the latest completed full collection of either kind, including fragmentation after the collection.
    /// </summary>
    static void LogCollection(GCKind kind, ref long last)
    {
        var info = GC.GetGCMemoryInfo(kind);
        if (info.Index <= last) return;

        last = info.Index;
        double pause = 0;
        foreach (var duration in info.PauseDurations) pause += duration.TotalMilliseconds;

        Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"gcprof    index={info.Index} generation={info.Generation} concurrent={info.Concurrent} compacted={info.Compacted} " +
            $"pauseMs={pause:F2} heapMB={info.HeapSizeBytes / 1e6:F2} fragmentedMB={info.FragmentedBytes / 1e6:F2} " +
            $"limitMB={info.TotalAvailableMemoryBytes / 1e6:F2}"));
    }

    /// <summary>
    /// Start new interval counters without losing the capacity of the sample lists.
    /// </summary>
    void Clear()
    {
        _work.Clear();
        _gaps.Clear();
        _paused = GC.GetTotalPauseDuration();
    }
}
