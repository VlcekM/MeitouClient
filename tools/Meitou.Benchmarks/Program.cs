using BenchmarkDotNet.Running;

namespace Meitou.Benchmarks;

/// <summary>
/// Entry point for the headless <c>stress-base</c> CPU benchmark harness: supports both BenchmarkDotNet statistical runs and a quick
/// <c>--profile</c> breakdown mode.
/// </summary>
static class Program
{
    /// <summary>
    /// Usage text printed for <c>-h</c> / <c>--help</c>.
    /// </summary>
    const string Usage = """
        meitou-benchmarks - headless CPU benchmarks on stress-base-2026-11-26

        Fast inner-loop breakdown (no BenchmarkDotNet overhead, ~2s after load):
          dotnet run -c Release --project tools/Meitou.Benchmarks -- --profile [idle|fight|paths] [--ticks 300] [--threads 6] [--save-baseline] [--save <dir>]

        BenchmarkDotNet statistical runs (default):
          dotnet run -c Release --project tools/Meitou.Benchmarks -- --filter *StressBaseHotspotBenchmarks*
          dotnet run -c Release --project tools/Meitou.Benchmarks -- --filter *FightTicks* --ticks 1000
          dotnet run -c Release --project tools/Meitou.Benchmarks -- --list flat

        Environment overrides (forwarded into BenchmarkDotNet child processes):
          MEITOU_BENCH_TICKS    ticks per full-sim iteration (default 300)
          MEITOU_BENCH_THREADS  simulation worker threads (default half logical cores, clamped 1..8)
          MEITOU_BENCH_SAVE     custom save folder path (default assets/benchmark/stress-base-2026-11-26.zip)
        """;

    /// <summary>
    /// Dispatches <c>--profile</c>, <c>--help</c>, or forwards arguments to BenchmarkDotNet.
    /// </summary>
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "-h" or "--help")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args.Length > 0 && args[0] == "--profile") return RunProfile(args[1..]);

        string[] bdnArgs = ExtractEnvOverrides(args);
        try
        {
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(bdnArgs);
        }
        finally
        {
            StressBaseFixture.DisposeShared();
        }

        return 0;
    }

    /// <summary>
    /// Parses <c>--profile</c> flags and runs <see cref="ProfileRunner.Run"/>.
    /// </summary>
    static int RunProfile(string[] args)
    {
        var scenario = StressScenario.Fight;
        int ticks = 300;
        int threads = StressBaseFixture.DefaultThreads;
        string? saveFolder = null;
        bool saveBaseline = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "idle":
                    scenario = StressScenario.Idle;
                    break;
                case "fight":
                    scenario = StressScenario.Fight;
                    break;
                case "paths":
                    scenario = StressScenario.PathsAndFight;
                    break;
                case "--ticks" when i + 1 < args.Length:
                    ticks = int.Parse(args[++i]);
                    break;
                case "--threads" when i + 1 < args.Length:
                    threads = int.Parse(args[++i]);
                    break;
                case "--save" when i + 1 < args.Length:
                    saveFolder = args[++i];
                    break;
                case "--save-baseline":
                    saveBaseline = true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown --profile option: {args[i]}");
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }

        return ProfileRunner.Run(scenario, ticks, threads, saveFolder, saveBaseline);
    }

    /// <summary>
    /// Pulls <c>--ticks</c>, <c>--threads</c> and <c>--save</c> out of <paramref name="args"/> into environment variables inherited by BenchmarkDotNet
    /// child processes, returning the remaining BenchmarkDotNet arguments.
    /// </summary>
    static string[] ExtractEnvOverrides(string[] args)
    {
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ticks" when i + 1 < args.Length:
                    Environment.SetEnvironmentVariable(StressBaseTickBenchmarks.TicksEnvVar, args[++i]);
                    break;
                case "--threads" when i + 1 < args.Length:
                    Environment.SetEnvironmentVariable(StressBaseTickBenchmarks.ThreadsEnvVar, args[++i]);
                    break;
                case "--save" when i + 1 < args.Length:
                    Environment.SetEnvironmentVariable(StressBaseFixture.SaveEnvVar, args[++i]);
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }

        return [.. rest];
    }
}
