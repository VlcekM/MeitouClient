using System.Diagnostics;

namespace Meitou.Simulation.Replication;

/// <summary>
/// One connection's last ten seconds and the current second. The owning thread only formats the buckets when a gap occurs.
/// </summary>
sealed class LagHistory<T> where T : struct
{
    /// <summary>
    /// Gaps shorter than this rarely stand out against normal send pacing.
    /// </summary>
    public const int ThresholdMs = 500;

    /// <summary>
    /// Each slot carries its own second so a long silence cannot bring old samples back into the report.
    /// </summary>
    readonly (long Second, T Data)[] _slots = new (long, T)[11];

    /// <summary>
    /// Time of the last detailed report, to bound the output on chronically slow connections.
    /// </summary>
    long _lastReport;

    /// <summary>
    /// Whether a report has already been written for the current uninterrupted gap.
    /// </summary>
    bool _reported;

    /// <summary>
    /// Returns the bucket containing this sample.
    /// </summary>
    public ref T Sample(long now)
    {
        long second = now / Stopwatch.Frequency;
        ref var slot = ref _slots[second % _slots.Length];
        if (slot.Second != second) slot = (second, default);

        return ref slot.Data;
    }

    /// <summary>
    /// Clears the history across pauses and changes of world.
    /// </summary>
    public void Reset()
    {
        Array.Clear(_slots);
        _reported = false;
        _lastReport = 0;
    }

    /// <summary>
    /// Logs the first observation past the threshold and the final duration on recovery, including gaps first seen at recovery.
    /// </summary>
    public void Observe(long now, string side, int seat, int epoch, long tick, double gap, bool recovered)
    {
        if (_reported)
        {
            if (!recovered) return;

            _reported = false;
            Write("resumed", Sample(now).ToString());
            return;
        }

        if (gap < ThresholdMs || (_lastReport != 0 && Stopwatch.GetElapsedTime(_lastReport, now).TotalSeconds < 10)) return;

        _lastReport = now;
        _reported = !recovered;
        Write(recovered ? "gap" : "stall", History(now));

        void Write(string state, string? detail)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"{DateTime.UtcNow:O} netlag {side} {state} seat={seat} epoch={epoch} tick={tick} gapMs={gap:F0} {detail}"));
        }
    }

    /// <summary>
    /// Formats populated seconds oldest first. Missing seconds had no samples.
    /// </summary>
    string History(long now)
    {
        var rows = new List<string>(_slots.Length);
        long second = now / Stopwatch.Frequency;
        for (long age = _slots.Length - 1; age >= 0; age--)
        {
            if (second <= age) continue;

            ref var slot = ref _slots[(second - age) % _slots.Length];
            if (slot.Second == second - age) rows.Add($"-{age}s {slot.Data}");
        }

        return string.Join(" | ", rows);
    }
}
