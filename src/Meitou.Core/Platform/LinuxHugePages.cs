using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Meitou.Platform;

/// <summary>
/// Background paced Linux huge-page promoter using <c>madvise(MADV_COLLAPSE)</c>: walks anonymous read-write mappings in <c>/proc/self/maps</c>
/// in 2 MiB chunks after server startup (and periodically afterwards) so the managed heap moves onto 2 MiB pages without stalling the tick thread.
/// Safe no-op on non-Linux hosts or kernels without <c>MADV_COLLAPSE</c>.
/// </summary>
public sealed partial class LinuxHugePages : IDisposable
{
    #region Native

    /// <summary>
    /// Linux <c>MADV_COLLAPSE</c> (kernel 6.1+): synchronously collapse transparent huge pages for the range.
    /// </summary>
    const int MadvCollapse = 25;

    /// <summary>
    /// Standard 2 MiB huge page size on x86_64 and arm64.
    /// </summary>
    const ulong HugePageSize = 2UL << 20;

    /// <summary>
    /// Minimum pause between 2 MiB collapse chunks so memory compaction never starves the tick thread.
    /// </summary>
    const int BasePaceMs = 10;

    /// <summary>
    /// Maximum adaptive pause after a slow collapse chunk.
    /// </summary>
    const int MaxPaceMs = 100;

    /// <summary>
    /// Linux <c>EINVAL</c> and <c>EOPNOTSUPP</c> errno values indicating kernel lack of support.
    /// </summary>
    const int ErrnoInvalid = 22, ErrnoNotSupported = 95, ErrnoNoMem = 12, ErrnoAgain = 11;

    /// <summary>
    /// Interval between periodic follow-up passes for newly grown heap mappings.
    /// </summary>
    static readonly TimeSpan RepeatInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Linux <c>madvise(addr, length, advice)</c>.
    /// </summary>
    [LibraryImport("libc", EntryPoint = "madvise", SetLastError = true)]
    private static partial int Madvise(nint addr, nuint length, int advice);

    #endregion

    #region Lifecycle

    /// <summary>
    /// Signals shutdown to the background promoter thread.
    /// </summary>
    readonly ManualResetEventSlim _stop = new(false);

    /// <summary>
    /// Background thread running the paced collapse passes.
    /// </summary>
    readonly Thread? _thread;

    /// <summary>
    /// Whether this instance has been disposed.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Starts the paced huge-page promoter on Linux; returns a no-op instance on other platforms.
    /// </summary>
    public static LinuxHugePages Start() => new();

    /// <summary>
    /// Initializes the promoter and launches its low-priority background thread on Linux.
    /// </summary>
    LinuxHugePages()
    {
        if (!OperatingSystem.IsLinux()) return;

        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Meitou.HugePages" };
        _thread.Start();
    }

    /// <summary>
    /// Stops the background thread and releases resources.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _stop.Set();
        _thread?.Join(TimeSpan.FromSeconds(2));
        _stop.Dispose();
    }

    #endregion

    #region Collapse

    /// <summary>
    /// Background loop: pins to E-cores, runs an initial collapse pass shortly after startup, then repeats periodically.
    /// </summary>
    void Run()
    {
        LinuxAffinity.PinCurrentToBackground();

        // Give the server a moment after boot before starting the paced collapse.
        if (_stop.Wait(TimeSpan.FromSeconds(2))) return;

        while (!_disposed)
        {
            if (!CollapsePass()) return;
            if (_stop.Wait(RepeatInterval)) return;
        }
    }

    /// <summary>
    /// Walks anonymous read-write mappings in <c>/proc/self/maps</c> and collapses 2 MiB-aligned chunks with adaptive pacing.
    /// Returns false if the kernel does not support <c>MADV_COLLAPSE</c> so the thread exits cleanly.
    /// </summary>
    bool CollapsePass()
    {
        var ranges = ReadAnonymousRanges();
        if (ranges.Count == 0) return true;

        long passStart = Stopwatch.GetTimestamp();
        long attemptedMb = 0, collapsedMb = 0;
        int failures = 0;

        foreach (var (start, end) in ranges)
        {
            for (ulong addr = start; addr + HugePageSize <= end; addr += HugePageSize)
            {
                if (_disposed) return false;

                long chunkStart = Stopwatch.GetTimestamp();
                int rc = Madvise((nint)addr, (nuint)HugePageSize, MadvCollapse);
                double chunkMs = Stopwatch.GetElapsedTime(chunkStart).TotalMilliseconds;
                attemptedMb += 2;

                if (rc == 0)
                {
                    collapsedMb += 2;
                    failures = 0;
                }
                else
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err is ErrnoInvalid or ErrnoNotSupported)
                    {
                        Console.WriteLine($"hugepages MADV_COLLAPSE unsupported (errno {err}); disabling");
                        return false;
                    }

                    failures++;
                    if (err is ErrnoNoMem or ErrnoAgain && _stop.Wait(MaxPaceMs)) return false;
                    if (failures >= 32) break;
                }

                int paceMs = Math.Clamp((int)Math.Ceiling(Math.Max(BasePaceMs, chunkMs * 2)), BasePaceMs, MaxPaceMs);
                if (_stop.Wait(paceMs)) return false;
            }
        }

        double elapsed = Stopwatch.GetElapsedTime(passStart).TotalSeconds;
        if (attemptedMb > 0)
            Console.WriteLine($"hugepages collapsed {collapsedMb} / {attemptedMb} MiB in {elapsed:0.1} s");

        return true;
    }

    /// <summary>
    /// Reads <c>/proc/self/maps</c> and returns 2 MiB-aligned anonymous read-write address ranges of at least one huge page.
    /// </summary>
    static List<(ulong Start, ulong End)> ReadAnonymousRanges()
    {
        var ranges = new List<(ulong, ulong)>();
        try
        {
            foreach (string line in File.ReadLines("/proc/self/maps"))
            {
                if (!TryParseAnonymousRange(line, out ulong start, out ulong end)) continue;

                ulong alignedStart = (start + HugePageSize - 1) & ~(HugePageSize - 1);
                ulong alignedEnd = end & ~(HugePageSize - 1);
                if (alignedEnd > alignedStart) ranges.Add((alignedStart, alignedEnd));
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return ranges;
    }

    /// <summary>
    /// Parses one <c>/proc/self/maps</c> line; true when it is an anonymous (or <c>[heap]</c>) private read-write mapping.
    /// </summary>
    static bool TryParseAnonymousRange(string line, out ulong start, out ulong end)
    {
        start = end = 0;
        int dash = line.IndexOf('-');
        int space = dash > 0 ? line.IndexOf(' ', dash + 1) : -1;
        if (space < 0 || space + 5 >= line.Length) return false;

        // Require rw-p permissions.
        if (line[space + 1] != 'r' || line[space + 2] != 'w' || line[space + 3] != '-' || line[space + 4] != 'p')
            return false;

        // Anonymous mappings have 5 whitespace-separated fields (no pathname) or a pathname of "[heap]".
        int field = 0;
        int pos = 0;
        while (pos < line.Length && field < 5)
        {
            while (pos < line.Length && line[pos] != ' ') pos++;
            while (pos < line.Length && line[pos] == ' ') pos++;
            field++;
        }

        if (pos < line.Length)
        {
            var path = line.AsSpan(pos).Trim();
            if (path.Length > 0 && !path.Equals("[heap]", StringComparison.Ordinal)) return false;
        }

        return ulong.TryParse(line.AsSpan(0, dash), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out start)
            && ulong.TryParse(line.AsSpan(dash + 1, space - dash - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out end);
    }

    #endregion
}
