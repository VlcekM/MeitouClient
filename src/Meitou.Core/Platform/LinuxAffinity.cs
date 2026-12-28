using System.Globalization;
using System.Runtime.InteropServices;

namespace Meitou.Platform;

/// <summary>
/// Linux thread CPU affinity planner for hybrid servers (P-cores + E-cores): reserves one physical P-core exclusively for the simulation tick thread,
/// gives simulation workers and the hub's send threads (encoding, fan-out) the remaining P-cores, and routes background threads (pathfinding,
/// navmesh building, gate labelling, the thread pool, huge-page collapse) to the E-cores. Safe no-op on non-Linux hosts or CPUs without a hybrid layout.
/// </summary>
public static partial class LinuxAffinity
{
    #region Layout

    /// <summary>
    /// Size of Linux <c>cpu_set_t</c> in bytes (1024 CPUs).
    /// </summary>
    const int CpuSetBytes = 128;

    /// <summary>
    /// Number of 64-bit words in a <see cref="CpuSetBytes"/> affinity mask.
    /// </summary>
    const int CpuSetWords = CpuSetBytes / sizeof(ulong);

    /// <summary>
    /// Active affinity plan, or null when pinning is disabled or unsupported on this host.
    /// </summary>
    static volatile CpuPlan? s_plan;

    /// <summary>
    /// Whether pinning is currently enabled (can be toggled dynamically for A/B measurements).
    /// </summary>
    static volatile bool s_enabled;

    /// <summary>
    /// Process's original allowed CPU mask read before any pinning, restored when pinning is switched off.
    /// </summary>
    static ulong[]? s_originalMask;

    /// <summary>
    /// Recommended simulation thread count when hybrid pinning is active (the number of physical P-cores, e.g. 6 on a 6P+8E CPU); null otherwise.
    /// </summary>
    public static int? RecommendedSimThreads => s_enabled ? s_plan?.PhysicalPCores : null;

    /// <summary>
    /// Logical CPUs available to the background workers under hybrid pinning, or null when their affinity is unrestricted.
    /// </summary>
    public static int? BackgroundCpuCount => s_enabled ? s_plan?.BackgroundCpus.Length : null;

    /// <summary>
    /// Whether hybrid core pinning is active on this host.
    /// </summary>
    public static bool Active => s_enabled && s_plan is not null;

    /// <summary>
    /// Detects Linux hybrid P-core / E-core topology (intersected with the container's allowed cpuset) and activates core pinning when
    /// <paramref name="enabled"/> is true and at least 2 P-cores and 1 E-core are available.
    /// </summary>
    public static void Configure(bool enabled)
    {
        if (!OperatingSystem.IsLinux()) return;

        s_originalMask ??= GetCurrentMask();
        if (!enabled)
        {
            s_enabled = false;
            return;
        }

        var plan = s_plan ??= DetectPlan(s_originalMask);
        s_enabled = plan is not null;
        if (plan is not null)
        {
            Console.WriteLine($"affinity  pinning active: tick=[{FormatCpus(plan.TickCpus)}] workers=[{FormatCpus(plan.WorkerCpus)}] "
                + $"bg=[{FormatCpus(plan.BackgroundCpus)}] ({plan.PhysicalPCores} P-cores)");
        }
    }

    /// <summary>
    /// Enables or disables pinning dynamically (for live A/B comparisons).
    /// </summary>
    public static void SetEnabled(bool enabled)
    {
        if (!OperatingSystem.IsLinux()) return;

        s_enabled = enabled && s_plan is not null;
    }

    #endregion

    #region Pinning

    /// <summary>
    /// Pins the calling thread to the dedicated tick P-core (or restores the original mask when pinning is disabled).
    /// </summary>
    public static void PinCurrentToTick()
    {
        PinCurrent(static plan => plan.TickMask);
        if (Active) WatchStrays(CurrentThreadId());
    }

    /// <summary>
    /// Pins the calling simulation worker thread (<paramref name="workerIndex"/>) to the worker P-cores (preferring one physical P-core group per
    /// worker when the count matches, else the shared worker P-core set).
    /// </summary>
    public static void PinCurrentToWorker(int workerIndex)
    {
        PinCurrent(plan => plan.WorkerCoreMasks.Length > 0
            ? plan.WorkerCoreMasks[Math.Abs(workerIndex) % plan.WorkerCoreMasks.Length]
            : plan.WorkerMask);
    }

    /// <summary>
    /// Pins the calling send thread (encoding, fan-out) to the workers' P-cores, any of them: a send runs beside the ticks, and the workers leave
    /// each core's second hardware thread free.
    /// </summary>
    public static void PinCurrentToSend() => PinCurrent(static plan => plan.WorkerMask);

    /// <summary>
    /// Pins the calling background thread (pathfinding, navmesh, gate labels, huge pages) to the E-cores.
    /// </summary>
    public static void PinCurrentToBackground() => PinCurrent(static plan => plan.BackgroundMask);

    /// <summary>
    /// Pins the calling thread to the CPUs <paramref name="cpus"/> takes from the plan, or restores the original mask when pinning is disabled.
    /// </summary>
    static void PinCurrent(Func<CpuPlan, ulong[]> cpus)
    {
        if (!OperatingSystem.IsLinux()) return;

        if (s_enabled && s_plan is { } plan) SetCurrentMask(cpus(plan));
        else if (s_originalMask is { } orig) SetCurrentMask(orig);
    }

    #endregion

    #region Strays

    /// <summary>
    /// Milliseconds between two looks for strays.
    /// </summary>
    const int StrayCheckMs = 1000;

    /// <summary>
    /// 1 once the stray watch runs.
    /// </summary>
    static int s_watching;

    /// <summary>
    /// Starts the thread that keeps the tick thread's P-core free: a Linux thread starts with the CPUs of the one that started it, so the thread
    /// pool's, the network's and the runtime's threads begun by the tick thread (<paramref name="tickThread"/>) would share its core.
    /// </summary>
    static void WatchStrays(int tickThread)
    {
        if (tickThread <= 0 || Interlocked.Exchange(ref s_watching, 1) != 0) return;

        new Thread(() => MoveStrays(tickThread)) { IsBackground = true, Name = "meitou-affinity" }.Start();
    }

    /// <summary>
    /// Moves threads other than <paramref name="tickThread"/> found on the tick CPUs in two looks in a row to the E-cores. Not at the first look: a
    /// thread just started may be about to pin itself.
    /// </summary>
    static void MoveStrays(int tickThread)
    {
        PinCurrentToBackground();
        var seen = new HashSet<int>();
        var now = new HashSet<int>();

        while (true)
        {
            Thread.Sleep(StrayCheckMs);
            if (!s_enabled || s_plan is not { } plan) continue;

            now.Clear();
            foreach (int thread in ThreadIds())
            {
                if (thread == tickThread || !HasMask(thread, plan.TickMask)) continue;

                if (seen.Contains(thread)) SchedSetAffinity(thread, CpuSetBytes, plan.BackgroundMask);
                else now.Add(thread);
            }

            (seen, now) = (now, seen);
        }
    }

    /// <summary>
    /// The kernel ids of the process's threads.
    /// </summary>
    static List<int> ThreadIds()
    {
        var ids = new List<int>();

        try
        {
            foreach (string path in Directory.EnumerateDirectories("/proc/self/task"))
            {
                if (int.TryParse(Path.GetFileName(path.AsSpan()), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) ids.Add(id);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return ids;
    }

    /// <summary>
    /// The calling thread's kernel id, from <c>/proc/thread-self</c> (a link to <c>&lt;pid&gt;/task/&lt;tid&gt;</c>); 0 when it cannot be read.
    /// </summary>
    static int CurrentThreadId()
    {
        string? link = new FileInfo("/proc/thread-self").LinkTarget;
        return int.TryParse(Path.GetFileName(link), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? id : 0;
    }

    /// <summary>
    /// Whether <paramref name="thread"/> may run on exactly the CPUs of <paramref name="mask"/>; false when it is gone.
    /// </summary>
    static bool HasMask(int thread, ulong[] mask)
    {
        var current = new ulong[CpuSetWords];
        return SchedGetAffinity(thread, CpuSetBytes, current) >= 0 && current.AsSpan().SequenceEqual(mask);
    }

    #endregion

    #region Topology

    /// <summary>
    /// Detected hybrid CPU partition plan.
    /// </summary>
    sealed record CpuPlan(
        int PhysicalPCores,
        int[] TickCpus,
        int[] WorkerCpus,
        int[] BackgroundCpus,
        ulong[] TickMask,
        ulong[] WorkerMask,
        ulong[][] WorkerCoreMasks,
        ulong[] BackgroundMask);

    /// <summary>
    /// Reads Linux sysfs hybrid topology (<c>cpu_core</c> / <c>cpu_atom</c>) filtered by <paramref name="allowedMask"/> and partitions it into tick,
    /// worker and background sets; returns null on non-hybrid or insufficient-core hosts.
    /// </summary>
    static CpuPlan? DetectPlan(ulong[]? allowedMask)
    {
        if (allowedMask is null) return null;

        var pCpus = FilterAllowed(ReadCpuList("/sys/devices/cpu_core/cpus"), allowedMask);
        var eCpus = FilterAllowed(ReadCpuList("/sys/devices/cpu_atom/cpus"), allowedMask);
        if (pCpus.Count < 2 || eCpus.Count == 0) return null;

        // Group P-core logical CPUs by physical core using thread_siblings_list so the tick thread's P-core is never shared with its SMT sibling.
        var groups = GroupByPhysicalCore(pCpus);
        if (groups.Count < 2) return null;

        var tickCpus = groups[0];
        var workerCpus = new List<int>();
        var workerMasks = new ulong[groups.Count - 1][];
        for (int g = 1; g < groups.Count; g++)
        {
            workerCpus.AddRange(groups[g]);
            workerMasks[g - 1] = BuildMask(groups[g]);
        }

        return new CpuPlan(
            PhysicalPCores: groups.Count,
            TickCpus: [.. tickCpus],
            WorkerCpus: [.. workerCpus],
            BackgroundCpus: [.. eCpus],
            TickMask: BuildMask(tickCpus),
            WorkerMask: BuildMask(workerCpus),
            WorkerCoreMasks: workerMasks,
            BackgroundMask: BuildMask(eCpus));
    }

    /// <summary>
    /// Groups <paramref name="cpus"/> by physical core using <c>/sys/devices/system/cpu/cpuN/topology/thread_siblings_list</c>.
    /// </summary>
    static List<int[]> GroupByPhysicalCore(List<int> cpus)
    {
        var allowed = new HashSet<int>(cpus);
        var seen = new HashSet<int>();
        var groups = new List<int[]>();
        foreach (int cpu in cpus)
        {
            if (!seen.Add(cpu)) continue;

            var siblings = ReadCpuList($"/sys/devices/system/cpu/cpu{cpu}/topology/thread_siblings_list");
            var group = new List<int> { cpu };
            foreach (int sib in siblings)
            {
                if (sib != cpu && allowed.Contains(sib) && seen.Add(sib)) group.Add(sib);
            }

            group.Sort();
            groups.Add([.. group]);
        }

        return groups;
    }

    /// <summary>
    /// Parses a Linux sysfs CPU range list such as <c>"0-11"</c> or <c>"0,2,4-7"</c>.
    /// </summary>
    static List<int> ReadCpuList(string path)
    {
        var result = new List<int>();
        try
        {
            if (!File.Exists(path)) return result;

            string text = File.ReadAllText(path).Trim();
            if (text.Length == 0) return result;

            foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int dash = part.IndexOf('-');
                if (dash < 0)
                {
                    if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int single) && single >= 0)
                        result.Add(single);
                    continue;
                }

                if (int.TryParse(part.AsSpan(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out int start)
                    && int.TryParse(part.AsSpan(dash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int end)
                    && start >= 0 && end >= start)
                {
                    for (int c = start; c <= end; c++) result.Add(c);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        result.Sort();
        return result;
    }

    /// <summary>
    /// Filters <paramref name="cpus"/> to those set in <paramref name="allowedMask"/>.
    /// </summary>
    static List<int> FilterAllowed(List<int> cpus, ulong[] allowedMask)
    {
        var kept = new List<int>(cpus.Count);
        foreach (int c in cpus)
        {
            int word = c >> 6;
            if ((uint)word < (uint)allowedMask.Length && (allowedMask[word] & (1UL << (c & 63))) != 0) kept.Add(c);
        }

        return kept;
    }

    /// <summary>
    /// Encodes <paramref name="cpus"/> into a <see cref="CpuSetWords"/>-word Linux <c>cpu_set_t</c> bitmask.
    /// </summary>
    static ulong[] BuildMask(IReadOnlyList<int> cpus)
    {
        var mask = new ulong[CpuSetWords];
        for (int i = 0; i < cpus.Count; i++)
        {
            int c = cpus[i];
            int word = c >> 6;
            if ((uint)word < (uint)mask.Length) mask[word] |= 1UL << (c & 63);
        }

        return mask;
    }

    /// <summary>
    /// Formats a sorted CPU list compactly (e.g. <c>0-1</c>, <c>2-11</c>).
    /// </summary>
    static string FormatCpus(int[] cpus)
    {
        if (cpus.Length == 0) return "";
        if (cpus.Length == 1) return cpus[0].ToString(CultureInfo.InvariantCulture);

        bool contiguous = true;
        for (int i = 1; i < cpus.Length; i++)
        {
            if (cpus[i] != cpus[i - 1] + 1)
            {
                contiguous = false;
                break;
            }
        }

        return contiguous
            ? $"{cpus[0]}-{cpus[^1]}"
            : string.Join(',', cpus);
    }

    #endregion

    #region Native

    /// <summary>
    /// Linux <c>sched_getaffinity(pid, cpusetsize, mask)</c>.
    /// </summary>
    [LibraryImport("libc", EntryPoint = "sched_getaffinity", SetLastError = true)]
    private static partial int SchedGetAffinity(int pid, nuint cpusetsize, [Out] ulong[] mask);

    /// <summary>
    /// Linux <c>sched_setaffinity(pid, cpusetsize, mask)</c>.
    /// </summary>
    [LibraryImport("libc", EntryPoint = "sched_setaffinity", SetLastError = true)]
    private static partial int SchedSetAffinity(int pid, nuint cpusetsize, [In] ulong[] mask);

    /// <summary>
    /// Reads the calling thread's current affinity mask, or null on failure.
    /// </summary>
    static ulong[]? GetCurrentMask()
    {
        var mask = new ulong[CpuSetWords];
        return SchedGetAffinity(0, CpuSetBytes, mask) == 0 ? mask : null;
    }

    /// <summary>
    /// Applies <paramref name="mask"/> to the calling thread.
    /// </summary>
    static void SetCurrentMask(ulong[] mask) => SchedSetAffinity(0, CpuSetBytes, mask);

    #endregion
}
