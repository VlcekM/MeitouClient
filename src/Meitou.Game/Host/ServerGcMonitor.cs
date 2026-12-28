using System.Diagnostics;

namespace Meitou.Game.Host;

/// <summary>
/// Dedicated-server background GC safety net: watches the managed heap size against the process's GC memory limit and starts a non-blocking
/// background Gen2 collection around 75% of the limit before .NET forces a stop-the-world compacting collection at 90%.
/// </summary>
sealed class ServerGcMonitor
{
    /// <summary>
    /// Seconds between heap-size checks so polling costs virtually nothing per frame.
    /// </summary>
    const double CheckIntervalSeconds = 5;

    /// <summary>
    /// Minimum seconds between induced background Gen2 collections (also reset when a Gen2 collection runs on its own).
    /// </summary>
    const double CooldownSeconds = 60;

    /// <summary>
    /// Fraction of <see cref="GCMemoryInfo.TotalAvailableMemoryBytes"/> at which a background Gen2 collection is triggered.
    /// </summary>
    const double HeapLimitFraction = 0.75;

    /// <summary>
    /// Fraction of <see cref="GCMemoryInfo.HighMemoryLoadThresholdBytes"/> at which a background Gen2 collection is triggered.
    /// </summary>
    const double HighLoadFraction = 0.85;

    /// <summary>
    /// Stopwatch ticks between checks.
    /// </summary>
    static readonly long CheckIntervalTicks = (long)(CheckIntervalSeconds * Stopwatch.Frequency);

    /// <summary>
    /// Stopwatch ticks of cooldown after any Gen2 collection.
    /// </summary>
    static readonly long CooldownTicks = (long)(CooldownSeconds * Stopwatch.Frequency);

    /// <summary>
    /// Last timestamp <see cref="Observe"/> sampled <see cref="GC.GetGCMemoryInfo()"/>.
    /// </summary>
    long _lastCheck = Stopwatch.GetTimestamp();

    /// <summary>
    /// Last timestamp a Gen2 collection was induced or observed.
    /// </summary>
    long _lastGen2 = Stopwatch.GetTimestamp();

    /// <summary>
    /// Last observed <see cref="GC.CollectionCount(int)"/> for Gen2.
    /// </summary>
    int _gen2Count = GC.CollectionCount(2);

    /// <summary>
    /// Samples the managed heap every <see cref="CheckIntervalSeconds"/> seconds and starts a non-blocking background Gen2 collection when the heap
    /// reaches ~75% of the limit and the cooldown has elapsed.
    /// </summary>
    internal void Observe()
    {
        long now = Stopwatch.GetTimestamp();
        if (now - _lastCheck < CheckIntervalTicks) return;

        _lastCheck = now;
        int gen2 = GC.CollectionCount(2);
        if (gen2 != _gen2Count)
        {
            _gen2Count = gen2;
            _lastGen2 = now;
            return;
        }

        if (now - _lastGen2 < CooldownTicks) return;

        var info = GC.GetGCMemoryInfo();
        long threshold = TriggerThreshold(info);
        if (threshold <= 0 || info.HeapSizeBytes < threshold) return;

        _lastGen2 = now;
        Console.WriteLine(FormattableString.Invariant($"gc        requesting background collection at {info.HeapSizeBytes} bytes, threshold {threshold}"));
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
        _gen2Count = GC.CollectionCount(2);
    }

    /// <summary>
    /// Heap byte threshold at which a background Gen2 sweep starts (0 when no memory limit is reported).
    /// </summary>
    static long TriggerThreshold(GCMemoryInfo info)
    {
        long fromTotal = info.TotalAvailableMemoryBytes > 0 ? (long)(info.TotalAvailableMemoryBytes * HeapLimitFraction) : 0;
        long fromHigh = info.HighMemoryLoadThresholdBytes > 0 ? (long)(info.HighMemoryLoadThresholdBytes * HighLoadFraction) : 0;
        if (fromTotal > 0 && fromHigh > 0) return Math.Min(fromTotal, fromHigh);

        return Math.Max(fromTotal, fromHigh);
    }
}
