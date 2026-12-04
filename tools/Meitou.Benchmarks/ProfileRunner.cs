using System.Diagnostics;
using System.Globalization;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace Meitou.Benchmarks;

/// <summary>
/// Fast ~3-second inner-loop profiler (<c>--profile [idle|fight|paths]</c>) that runs a settled <c>stress-base</c> world for <c>N</c> ticks with
/// <see cref="TickProfile"/> enabled and prints ms/tick, allocations/tick, phases, systems and internal parts without launching BenchmarkDotNet.
/// </summary>
static class ProfileRunner
{
    /// <summary>
    /// Loads the fixture, settles <paramref name="scenario"/>, runs <paramref name="ticks"/> profiled ticks and prints the breakdown.
    /// </summary>
    public static int Run(StressScenario scenario, int ticks, int threads, string? saveFolder)
    {
        var inv = CultureInfo.InvariantCulture;
        long bootStart = Stopwatch.GetTimestamp();
        using var fixture = StressBaseFixture.Load(saveFolder);
        double bootMs = Stopwatch.GetElapsedTime(bootStart).TotalMilliseconds;

        long worldStart = Stopwatch.GetTimestamp();
        using var world = fixture.CreateWorld(publishSnapshots: true, synchronousPaths: true, threads: threads);
        double reloadMs = Stopwatch.GetElapsedTime(worldStart).TotalMilliseconds;

        fixture.WarmUpScenario(world, scenario);
        Console.WriteLine(string.Create(inv,
            $"loaded in {bootMs:0} ms, world reload {reloadMs:0} ms | scenario={scenario}, ticks={ticks}, threads={threads}, chars={world.Snapshot.Characters.Count}"));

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

        long runStart = Stopwatch.GetTimestamp();
        double maxTickMs = 0;
        for (int i = 0; i < ticks; i++)
        {
            if (scenario == StressScenario.PathsAndFight && i % 15 == 0)
                StressBaseFixture.EnqueueRandomPaths(world, random, wave++);

            long t0 = Stopwatch.GetTimestamp();
            world.RunTick();
            double tickMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (tickMs > maxTickMs) maxTickMs = tickMs;
        }

        double totalMs = Stopwatch.GetElapsedTime(runStart).TotalMilliseconds;
        long allocBytes = GC.GetTotalAllocatedBytes(precise: false) - allocBefore;
        double pauseMs = (GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds;
        int gc0 = GC.CollectionCount(0) - gc0Before;
        int gc1 = GC.CollectionCount(1) - gc1Before;
        int gc2 = GC.CollectionCount(2) - gc2Before;
        long pathsAsked = paths.Submitted - pathsBefore;
        profile.Enabled = false;

        PrintSummary(world, profile, ticks, totalMs, maxTickMs, allocBytes, gc0, gc1, gc2, pauseMs, pathsAsked);
        return 0;
    }

    /// <summary>
    /// Prints total time, allocations, GC pauses and top phases, systems and parts per tick.
    /// </summary>
    static void PrintSummary(World world, TickProfile profile, int ticks, double totalMs, double maxTickMs,
        long allocBytes, int gc0, int gc1, int gc2, double pauseMs, long pathsAsked)
    {
        var inv = CultureInfo.InvariantCulture;
        double msPerTick = totalMs / ticks;
        double kbPerTick = allocBytes / 1024.0 / ticks;

        Console.WriteLine(string.Create(inv,
            $"total     {totalMs:0.0} ms ({msPerTick:0.00} ms/tick, max {maxTickMs:0.0} ms, {1000.0 / msPerTick:0.0} ticks/s) | paths={pathsAsked}"));
        Console.WriteLine(string.Create(inv,
            $"memory    {allocBytes / 1048576.0:0.0} MB ({kbPerTick:0.0} KB/tick) | GC gen0={gc0} gen1={gc1} gen2={gc2} pause={pauseMs:0.0} ms"));

        var phases = TickProfile.PhaseNames.Select((name, idx) => (name, profile.PhaseMs[idx]));
        var systems = world.Systems.Select((s, idx) => (s.GetType().Name, profile.SystemMs[idx]));
        var slowWorld = world.Systems.Select((s, idx) => (s.GetType().Name, profile.Ms(TickProfile.SlowWorld, idx)));

        Console.WriteLine("phases    " + FormatTop(phases, ticks, 10));
        Console.WriteLine("systems   " + FormatTop(systems, ticks, 10));
        Console.WriteLine("slowworld " + FormatTop(slowWorld, ticks, 10));
        Console.WriteLine("parts     " + FormatTop(profile.Parts, ticks, 12));
    }

    /// <summary>
    /// Formats the largest entries as <c>name ms/tick</c>.
    /// </summary>
    static string FormatTop(IEnumerable<(string Name, double Ms)> entries, int ticks, int take) =>
        string.Join(", ", entries
            .Where(e => e.Ms / ticks >= 0.01)
            .OrderByDescending(e => e.Ms)
            .Take(take)
            .Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Name} {e.Ms / ticks:0.00}")));
}
