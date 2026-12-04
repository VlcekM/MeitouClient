using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Meitou.Content;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace Meitou.Benchmarks;

/// <summary>
/// Saved summary of a previous <c>--profile</c> run so later runs automatically print before/after deltas.
/// </summary>
sealed record ProfileSnapshot(
    string Scenario,
    int Ticks,
    int Threads,
    double MeanMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs,
    double KbPerTick,
    Dictionary<string, double> Phases,
    Dictionary<string, double> Systems,
    Dictionary<string, double> Parts);

/// <summary>
/// Fast inner-loop profiler (<c>--profile [idle|fight|paths]</c>) that runs a settled <c>stress-base</c> world for <c>N</c> ticks with
/// <see cref="TickProfile"/> enabled and prints an aligned, colorized breakdown with percentiles, parallel scaling and optional baseline deltas.
/// </summary>
static class ProfileRunner
{
    #region Run

    /// <summary>
    /// Indices of parallel tick phases (<see cref="TickProfile"/>).
    /// </summary>
    static readonly HashSet<int> ParallelPhases = [TickProfile.Think, TickProfile.Move, TickProfile.Act];

    /// <summary>
    /// Part names that belong to the parallel scaling summary rather than the serial sub-parts table.
    /// </summary>
    static readonly HashSet<string> ParallelPartNames = ["act cpu", "act slow", "move cpu", "move slow", "think cpu", "think slow"];

    /// <summary>
    /// Visual bar width in characters.
    /// </summary>
    const int BarWidth = 24;

    /// <summary>
    /// Loads the fixture, settles <paramref name="scenario"/>, runs <paramref name="ticks"/> profiled ticks and prints the report.
    /// </summary>
    public static int Run(StressScenario scenario, int ticks, int threads, string? saveFolder, bool saveBaseline)
    {
        TryEnableUtf8();

        long bootStart = Stopwatch.GetTimestamp();
        using var fixture = StressBaseFixture.Load(saveFolder);
        double bootMs = Stopwatch.GetElapsedTime(bootStart).TotalMilliseconds;

        long worldStart = Stopwatch.GetTimestamp();
        using var world = BenchProgress.Step("setup", "creating world & loading save...",
            () => fixture.CreateWorld(publishSnapshots: true, synchronousPaths: true, threads: threads));
        double reloadMs = Stopwatch.GetElapsedTime(worldStart).TotalMilliseconds;

        BenchProgress.Step("setup", $"warming up {scenario} scenario...", () => fixture.WarmUpScenario(world, scenario));

        var profile = world.Profile;
        var paths = world.Systems.OfType<MovementSystem>().First().Paths;
        profile.Enabled = true;
        profile.Clear();

        long pathsBefore = paths.Submitted;
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        int gc0Before = GC.CollectionCount(0), gc1Before = GC.CollectionCount(1), gc2Before = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        var random = new Random(1);
        int wave = 0;
        var tickMs = new double[ticks];
        int progressStep = Math.Max(1, ticks / 10);

        long runStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < ticks; i++)
        {
            if (scenario == StressScenario.PathsAndFight && i % 15 == 0)
                StressBaseFixture.EnqueueRandomPaths(world, random, wave++);

            long t0 = Stopwatch.GetTimestamp();
            world.RunTick();
            tickMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

            if ((i + 1) % progressStep == 0 || i + 1 == ticks)
            {
                double elapsedMs = Stopwatch.GetElapsedTime(runStart).TotalMilliseconds;
                BenchProgress.Update("run", string.Create(CultureInfo.InvariantCulture,
                    $"ticks {i + 1}/{ticks}  ({elapsedMs / (i + 1):F2} ms/tick)"));
            }
        }

        double totalMs = Stopwatch.GetElapsedTime(runStart).TotalMilliseconds;
        BenchProgress.ClearLine();
        long allocBytes = GC.GetTotalAllocatedBytes(precise: false) - allocBefore;
        double pauseMs = (GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds;
        int gc0 = GC.CollectionCount(0) - gc0Before;
        int gc1 = GC.CollectionCount(1) - gc1Before;
        int gc2 = GC.CollectionCount(2) - gc2Before;
        long pathsAsked = paths.Submitted - pathsBefore;
        profile.Enabled = false;

        var current = BuildSnapshot(scenario, ticks, threads, totalMs, tickMs, allocBytes, world, profile);
        var baseline = LoadBaseline(scenario);
        if (saveBaseline) SaveBaseline(current);

        PrintReport(world, profile, current, saveBaseline ? null : baseline, bootMs, reloadMs, totalMs, allocBytes,
            gc0, gc1, gc2, pauseMs, pathsAsked, saveBaseline);
        return 0;
    }

    /// <summary>
    /// Captures the run's per-tick summary and maps for printing and optional baseline comparison.
    /// </summary>
    static ProfileSnapshot BuildSnapshot(StressScenario scenario, int ticks, int threads, double totalMs, double[] tickMs,
        long allocBytes, World world, TickProfile profile)
    {
        Array.Sort(tickMs);
        var phases = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int p = 0; p < TickProfile.PhaseNames.Length; p++) phases[TickProfile.PhaseNames[p]] = profile.PhaseMs[p] / ticks;

        var systems = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int k = 0; k < world.Systems.Count; k++) systems[ShortSystemName(world.Systems[k])] = profile.SystemMs[k] / ticks;

        var parts = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (name, ms) in profile.Parts) parts[name] = ms / ticks;

        return new ProfileSnapshot(
            scenario.ToString(),
            ticks,
            threads,
            totalMs / ticks,
            Percentile(tickMs, 0.50),
            Percentile(tickMs, 0.95),
            Percentile(tickMs, 0.99),
            tickMs[^1],
            allocBytes / 1024.0 / ticks,
            phases,
            systems,
            parts);
    }

    #endregion

    #region Formatting

    /// <summary>
    /// Prints the full human-readable terminal report.
    /// </summary>
    static void PrintReport(World world, TickProfile profile, ProfileSnapshot cur, ProfileSnapshot? baseline,
        double bootMs, double reloadMs, double totalMs, long allocBytes, int gc0, int gc1, int gc2, double pauseMs,
        long pathsAsked, bool savedBaseline)
    {
        var inv = CultureInfo.InvariantCulture;
        double tickSum = Math.Max(cur.Phases.Values.Sum(), 0.001);
        double parallelMs = ParallelPhases.Sum(p => profile.PhaseMs[p] / cur.Ticks);
        double serialMs = Math.Max(0, tickSum - parallelMs);

        PrintHeader(cur, world.Snapshot.Characters.Count, pathsAsked, bootMs, reloadMs, baseline, savedBaseline);
        PrintSummaryBlock(cur, baseline, totalMs, allocBytes, gc0, gc1, gc2, pauseMs, serialMs, parallelMs, tickSum);
        PrintPhases(profile, cur, baseline, tickSum);
        PrintTopSystems(world, profile, cur, baseline, tickSum);
        PrintSerialParts(cur, baseline, tickSum);
        PrintParallelScaling(cur);
        Console.WriteLine();
    }

    /// <summary>
    /// Prints the title banner and load metadata.
    /// </summary>
    static void PrintHeader(ProfileSnapshot cur, int chars, long pathsAsked, double bootMs, double reloadMs,
        ProfileSnapshot? baseline, bool savedBaseline)
    {
        var inv = CultureInfo.InvariantCulture;
        string rule = new('=', 88);
        Console.WriteLine();
        WriteLineColored(rule, ConsoleColor.DarkGray);
        WriteColored("  stress-base CPU Profile", ConsoleColor.Cyan);
        WriteLineColored(string.Create(inv,
            $"   {cur.Scenario}  |  {cur.Ticks} ticks  |  {cur.Threads} threads  |  {chars} chars  |  {pathsAsked} paths"),
            ConsoleColor.White);

        string note = savedBaseline
            ? "baseline saved"
            : baseline is not null
                ? string.Create(inv, $"comparing vs saved {cur.Scenario} baseline ({baseline.MeanMs:0.00} ms/tick)  |  --save-baseline to update")
                : "pass --save-baseline to save this run for before/after diffs";
        WriteLineColored(string.Create(inv, $"  load {bootMs / 1000.0:F1} s (reload {reloadMs / 1000.0:F1} s)  |  {note}"),
            ConsoleColor.DarkGray);
        WriteLineColored(rule, ConsoleColor.DarkGray);
    }

    /// <summary>
    /// Prints overall throughput, percentiles, memory/GC and serial vs parallel split.
    /// </summary>
    static void PrintSummaryBlock(ProfileSnapshot cur, ProfileSnapshot? baseline, double totalMs, long allocBytes,
        int gc0, int gc1, int gc2, double pauseMs, double serialMs, double parallelMs, double tickSum)
    {
        var inv = CultureInfo.InvariantCulture;
        PrintSectionTitle("SUMMARY");

        Console.Write("    Tick time     ");
        WriteColored(string.Create(inv, $"{cur.MeanMs,6:0.00} ms/tick"), ConsoleColor.Yellow);
        Console.Write(string.Create(inv, $"  ({1000.0 / Math.Max(cur.MeanMs, 0.001),5:0.0} ticks/s)"));
        if (baseline is not null) WriteDelta(cur.MeanMs, baseline.MeanMs, "ms");

        Console.WriteLine();
        WriteLineColored(string.Create(inv,
            $"    Percentiles   p50 {cur.P50Ms:F2} ms   p95 {cur.P95Ms:F2} ms   p99 {cur.P99Ms:F2} ms   max {cur.MaxMs:F1} ms   (total {totalMs / 1000.0:F2} s)"),
            ConsoleColor.Gray);

        Console.Write("    Memory / GC   ");
        WriteColored(string.Create(inv, $"{cur.KbPerTick,6:F1} KB/tick"), ConsoleColor.Magenta);
        Console.Write(string.Create(inv, $"  ({allocBytes / 1048576.0:F1} MB)   gen0={gc0} gen1={gc1} gen2={gc2} pause={pauseMs:F1} ms"));
        if (baseline is not null) WriteDelta(cur.KbPerTick, baseline.KbPerTick, "KB");

        Console.WriteLine();
        Console.Write("    Serial split  ");
        WriteColored(string.Create(inv, $"{100.0 * serialMs / tickSum:F1}% serial ({serialMs:F2} ms)"), ConsoleColor.Red);
        Console.Write("   vs   ");
        WriteLineColored(string.Create(inv, $"{100.0 * parallelMs / tickSum:F1}% parallel ({parallelMs:F2} ms)"), ConsoleColor.Cyan);
    }

    /// <summary>
    /// Prints each tick phase ordered by cost with a share bar and optional baseline delta.
    /// </summary>
    static void PrintPhases(TickProfile profile, ProfileSnapshot cur, ProfileSnapshot? baseline, double tickSum)
    {
        var inv = CultureInfo.InvariantCulture;
        PrintSectionTitle("TICK PHASES  (ms/tick)");

        var ordered = Enumerable.Range(0, TickProfile.PhaseNames.Length)
            .Select(p => (Index: p, Name: TickProfile.PhaseNames[p], Ms: profile.PhaseMs[p] / cur.Ticks))
            .Where(x => x.Ms >= 0.01)
            .OrderByDescending(x => x.Ms)
            .ToList();
        double maxMs = Math.Max(ordered.FirstOrDefault().Ms, 0.01);

        foreach (var (idx, name, ms) in ordered)
        {
            bool isPar = ParallelPhases.Contains(idx);
            double pct = 100.0 * ms / tickSum;
            Console.Write($"    {name,-14}");
            WriteColored(isPar ? "[par]   " : "[serial]", isPar ? ConsoleColor.Cyan : ConsoleColor.Red);
            Console.Write(string.Create(inv, $"  {ms,6:F2} ms  {pct,5:F1}%  "));
            WriteBar(ms / maxMs, isPar ? ConsoleColor.Cyan : ConsoleColor.Red);
            if (baseline is not null && baseline.Phases.TryGetValue(name, out double baseMs)) WriteDelta(ms, baseMs, "ms");

            Console.WriteLine();
        }
    }

    /// <summary>
    /// Prints the top 10 systems with their dominant phase and optional baseline delta.
    /// </summary>
    static void PrintTopSystems(World world, TickProfile profile, ProfileSnapshot cur, ProfileSnapshot? baseline, double tickSum)
    {
        var inv = CultureInfo.InvariantCulture;
        PrintSectionTitle("TOP SYSTEMS  (ms/tick, with dominant phase)");

        var ordered = Enumerable.Range(0, world.Systems.Count)
            .Select(k => (Index: k, Name: ShortSystemName(world.Systems[k]), Ms: profile.SystemMs[k] / cur.Ticks))
            .Where(x => x.Ms >= 0.01)
            .OrderByDescending(x => x.Ms)
            .Take(10)
            .ToList();
        double maxMs = Math.Max(ordered.FirstOrDefault().Ms, 0.01);

        foreach (var (idx, name, ms) in ordered)
        {
            var (domPhase, domMs) = DominantPhase(profile, idx, cur.Ticks);
            double pct = 100.0 * ms / tickSum;
            Console.Write(string.Create(inv, $"    {name,-16}{ms,6:F2} ms  {pct,5:F1}%  "));
            WriteBar(ms / maxMs, ConsoleColor.Yellow);
            WriteColored(string.Create(inv, $"  ({domPhase} {domMs:F2})"), ConsoleColor.DarkGray);
            if (baseline is not null && baseline.Systems.TryGetValue(name, out double baseMs)) WriteDelta(ms, baseMs, "ms");

            Console.WriteLine();
        }
    }

    /// <summary>
    /// Prints internal serial sub-parts (<c>publish views</c>, <c>decision look</c>, <c>decisions</c>, ragdoll parts, etc.).
    /// </summary>
    static void PrintSerialParts(ProfileSnapshot cur, ProfileSnapshot? baseline, double tickSum)
    {
        var inv = CultureInfo.InvariantCulture;
        var ordered = cur.Parts
            .Where(kv => !ParallelPartNames.Contains(kv.Key) && kv.Value >= 0.01)
            .OrderByDescending(kv => kv.Value)
            .Take(10)
            .ToList();
        if (ordered.Count == 0) return;

        PrintSectionTitle("HOT SUB-PARTS  (inside serial phases)");
        double maxMs = Math.Max(ordered[0].Value, 0.01);

        foreach (var (name, ms) in ordered)
        {
            double pct = 100.0 * ms / tickSum;
            Console.Write(string.Create(inv, $"    {name,-20}{ms,6:F2} ms  {pct,5:F1}%  "));
            WriteBar(ms / maxMs, ConsoleColor.Magenta);
            if (baseline is not null && baseline.Parts.TryGetValue(name, out double baseMs)) WriteDelta(ms, baseMs, "ms");

            Console.WriteLine();
        }
    }

    /// <summary>
    /// Prints parallel worker efficiency (wall time vs summed worker CPU vs slowest single job) for <c>act</c>, <c>move</c> and <c>think</c>.
    /// </summary>
    static void PrintParallelScaling(ProfileSnapshot cur)
    {
        var inv = CultureInfo.InvariantCulture;
        PrintSectionTitle("PARALLEL SCALING  (wall vs worker CPU sum vs slowest single job)");

        foreach (string phase in new[] { "act", "move", "think" })
        {
            double wall = cur.Phases.GetValueOrDefault(phase);
            double cpu = cur.Parts.GetValueOrDefault(phase + " cpu");
            double slow = cur.Parts.GetValueOrDefault(phase + " slow");
            if (wall < 0.01 && cpu < 0.01) continue;

            double speedup = wall > 0.001 ? cpu / wall : 0;
            bool bottlenecked = wall > 0.2 && slow / wall >= 0.85;
            Console.Write(string.Create(inv,
                $"    {phase,-8}wall {wall,5:0.00} ms  |  cpu {cpu,5:0.00} ms ({speedup:0.0}x)  |  slowest job {slow,5:0.00} ms"));
            if (bottlenecked) WriteColored("  <- 1 job holding up barrier", ConsoleColor.DarkYellow);

            Console.WriteLine();
        }
    }

    /// <summary>
    /// Finds the tick phase in which system <paramref name="systemIndex"/> spent the most time.
    /// </summary>
    static (string Name, double Ms) DominantPhase(TickProfile profile, int systemIndex, int ticks)
    {
        int bestPhase = 0;
        double bestMs = -1;
        for (int p = 0; p < TickProfile.PhaseNames.Length; p++)
        {
            double ms = profile.Ms(p, systemIndex) / ticks;
            if (ms > bestMs) (bestPhase, bestMs) = (p, ms);
        }

        return (TickProfile.PhaseNames[bestPhase], Math.Max(0, bestMs));
    }

    /// <summary>
    /// Prints a section title with a subtle divider.
    /// </summary>
    static void PrintSectionTitle(string title)
    {
        Console.WriteLine();
        WriteLineColored($"  {title}", ConsoleColor.Cyan);
    }

    /// <summary>
    /// Draws a fixed-width horizontal bar proportional to <paramref name="fraction"/> (0..1).
    /// </summary>
    static void WriteBar(double fraction, ConsoleColor color)
    {
        int filled = Math.Clamp((int)Math.Round(fraction * BarWidth), 0, BarWidth);
        char fillChar = Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage ? '█' : '#';
        char emptyChar = Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage ? '░' : '-';
        if (filled > 0) WriteColored(new string(fillChar, filled), color);
        if (filled < BarWidth) WriteColored(new string(emptyChar, BarWidth - filled), ConsoleColor.DarkGray);
    }

    /// <summary>
    /// Prints a signed before/after delta (green for faster/lower, red for slower/higher).
    /// </summary>
    static void WriteDelta(double current, double baseline, string unit)
    {
        if (baseline <= 0.001) return;

        double diff = current - baseline;
        double pct = 100.0 * diff / baseline;
        if (Math.Abs(pct) < 1.0 && Math.Abs(diff) < 0.02)
        {
            WriteColored("   (~same)", ConsoleColor.DarkGray);
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        string sign = diff > 0 ? "+" : "";
        var color = diff < 0 ? ConsoleColor.Green : ConsoleColor.Red;
        WriteColored(string.Create(inv, $"   {sign}{diff:0.00} {unit} ({sign}{pct:0.0}%)"), color);
    }

    /// <summary>
    /// Writes <paramref name="text"/> in <paramref name="color"/> when writing to an interactive console.
    /// </summary>
    static void WriteColored(string text, ConsoleColor color)
    {
        if (Console.IsOutputRedirected)
        {
            Console.Write(text);
            return;
        }

        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ResetColor();
    }

    /// <summary>
    /// Writes a line in <paramref name="color"/> when writing to an interactive console.
    /// </summary>
    static void WriteLineColored(string text, ConsoleColor color)
    {
        WriteColored(text, color);
        Console.WriteLine();
    }

    /// <summary>
    /// Strips the trailing <c>System</c> suffix from a simulation system type name for compact tables.
    /// </summary>
    static string ShortSystemName(object system)
    {
        string name = system.GetType().Name;
        return name.EndsWith("System", StringComparison.Ordinal) && name.Length > 6 ? name[..^6] : name;
    }

    /// <summary>
    /// Computes the <paramref name="q"/> percentile of a pre-sorted array.
    /// </summary>
    static double Percentile(double[] sorted, double q) =>
        sorted[Math.Clamp((int)Math.Round(q * (sorted.Length - 1)), 0, sorted.Length - 1)];

    /// <summary>
    /// Enables UTF-8 console output so Unicode bar characters render cleanly in Windows Terminal and PowerShell.
    /// </summary>
    static void TryEnableUtf8()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }
    }

    #endregion

    #region Baseline persistence

    /// <summary>
    /// Path where the saved baseline for <paramref name="scenario"/> lives under the Meitou data folder.
    /// </summary>
    static string BaselinePath(StressScenario scenario) =>
        DataFolder.Folder("bench-saves", $"profile-baseline-{scenario.ToString().ToLowerInvariant()}.json");

    /// <summary>
    /// Loads the saved baseline for <paramref name="scenario"/> if present; null otherwise.
    /// </summary>
    static ProfileSnapshot? LoadBaseline(StressScenario scenario)
    {
        string path = BaselinePath(scenario);
        if (!File.Exists(path)) return null;

        try
        {
            return JsonSerializer.Deserialize<ProfileSnapshot>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes <paramref name="snapshot"/> as the baseline for its scenario.
    /// </summary>
    static void SaveBaseline(ProfileSnapshot snapshot)
    {
        var scenario = Enum.Parse<StressScenario>(snapshot.Scenario);
        string path = BaselinePath(scenario);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
    }

    #endregion
}
