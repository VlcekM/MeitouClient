using System.Numerics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Meitou.Simulation;

namespace Meitou.Benchmarks;

/// <summary>
/// BenchmarkDotNet configuration using <see cref="InProcessEmitToolchain"/> (required on .NET 11 where out-of-process RuntimeMoniker is not yet
/// recognized, and lets all benchmarks share the single loaded <see cref="StressBaseFixture"/> in memory). The project file disables tiered
/// compilation and tiered PGO to match MeitouClient's runtime codegen.
/// </summary>
public sealed class MeitouBenchConfig : ManualConfig
{
    /// <summary>
    /// Builds the default config: in-process emit job, memory diagnoser and mean/median/p95 columns.
    /// </summary>
    public MeitouBenchConfig()
    {
        var job = Job.Default
            .WithId("MeitouInProc")
            .WithToolchain(InProcessEmitToolchain.Instance)
            .WithWarmupCount(2)
            .WithIterationCount(5)
            .WithInvocationCount(1)
            .WithUnrollFactor(1);

        AddJob(job);
        AddColumn(StatisticColumn.Median, StatisticColumn.P95);
    }
}

/// <summary>
/// Full-tick headless simulation benchmarks on <c>stress-base-2026-11-26</c>. Each iteration reloads a fresh <see cref="World"/> from the in-memory
/// save in <see cref="IterationSetupAttribute"/> so state drift never skews repeated measurements.
/// </summary>
[Config(typeof(MeitouBenchConfig))]
[MemoryDiagnoser]
public class StressBaseTickBenchmarks
{
    /// <summary>
    /// Environment variable overriding the tick count per benchmark iteration (default 300; set 1000 for longer runs).
    /// </summary>
    public const string TicksEnvVar = "MEITOU_BENCH_TICKS";

    /// <summary>
    /// Environment variable overriding simulation worker threads (default <see cref="StressBaseFixture.DefaultThreads"/>).
    /// </summary>
    public const string ThreadsEnvVar = "MEITOU_BENCH_THREADS";

    /// <summary>
    /// Shared immutable game data, navmesh, collision and parsed save loaded once per process.
    /// </summary>
    StressBaseFixture? _fixture;

    /// <summary>
    /// Fresh world created per iteration for the idle tick benchmark.
    /// </summary>
    World? _idleWorld;

    /// <summary>
    /// Fresh world created per iteration for the fight and paths+fight benchmarks.
    /// </summary>
    World? _fightWorld;

    /// <summary>
    /// Number of simulation ticks executed per benchmark iteration.
    /// </summary>
    int _ticks = 300;

    /// <summary>
    /// Number of simulation worker threads used by each world.
    /// </summary>
    int _threads = StressBaseFixture.DefaultThreads;

    /// <summary>
    /// Loads the shared <c>stress-base</c> fixture once per BenchmarkDotNet process.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable(TicksEnvVar), out int envTicks) && envTicks > 0)
            _ticks = envTicks;
        if (int.TryParse(Environment.GetEnvironmentVariable(ThreadsEnvVar), out int envThreads) && envThreads > 0)
            _threads = envThreads;

        _fixture = StressBaseFixture.Shared();
    }

    /// <summary>
    /// Disposes per-suite worlds after all benchmarks finish (the shared fixture stays alive for sibling benchmark classes).
    /// </summary>
    [GlobalCleanup]
    public void GlobalCleanup()
    {
        _idleWorld?.Dispose();
        _fightWorld?.Dispose();
    }

    /// <summary>
    /// Reloads a fresh settled idle world before each <see cref="IdleTicks"/> iteration.
    /// </summary>
    [IterationSetup(Target = nameof(IdleTicks))]
    public void SetupIdle()
    {
        _idleWorld?.Dispose();
        _idleWorld = _fixture!.CreateWorld(publishSnapshots: true, synchronousPaths: true, threads: _threads);
        _fixture.WarmUpScenario(_idleWorld, StressScenario.Idle);
    }

    /// <summary>
    /// Reloads a fresh mid-fight world before each <see cref="FightTicks"/> or <see cref="PathsAndFightTicks"/> iteration.
    /// </summary>
    [IterationSetup(Targets = [nameof(FightTicks), nameof(PathsAndFightTicks)])]
    public void SetupFight()
    {
        _fightWorld?.Dispose();
        _fightWorld = _fixture!.CreateWorld(publishSnapshots: true, synchronousPaths: true, threads: _threads);
        _fixture.WarmUpScenario(_fightWorld, StressScenario.Fight);
    }

    /// <summary>
    /// Runs <c>N</c> steady-state base ticks (default 300, override with <see cref="TicksEnvVar"/>).
    /// </summary>
    [Benchmark]
    public long IdleTicks()
    {
        var world = _idleWorld!;
        for (int i = 0; i < _ticks; i++) world.RunTick();
        return world.Tick;
    }

    /// <summary>
    /// Runs <c>N</c> mid-fight ticks with 6 bandits engaging the base squad.
    /// </summary>
    [Benchmark]
    public long FightTicks()
    {
        var world = _fightWorld!;
        for (int i = 0; i < _ticks; i++) world.RunTick();
        return world.Tick;
    }

    /// <summary>
    /// Runs <c>N</c> mid-fight ticks while injecting deterministic random path orders every 15 ticks.
    /// </summary>
    [Benchmark]
    public long PathsAndFightTicks()
    {
        var world = _fightWorld!;
        var random = new Random(1);
        int wave = 0;
        for (int i = 0; i < _ticks; i++)
        {
            if (i % 15 == 0) StressBaseFixture.EnqueueRandomPaths(world, random, wave++);
            world.RunTick();
        }

        return world.Tick;
    }
}

/// <summary>
/// Fast isolated micro-benchmarks targeting the top serial CPU bottlenecks observed in <c>stress-base</c>: <c>Decisions.Look</c>,
/// <c>World.Publish</c>, and <c>NavQuery</c> pathfinding over real base coordinates.
/// </summary>
[Config(typeof(MeitouBenchConfig))]
[MemoryDiagnoser]
public class StressBaseHotspotBenchmarks
{
    /// <summary>
    /// Number of full-base <c>Decisions.Look</c> sweeps per <see cref="DecisionLook"/> invocation.
    /// </summary>
    const int DecisionCalls = 30;

    /// <summary>
    /// Number of repeated calls per <see cref="PublishSnapshot"/> invocation (kept above BDN's 100 ms iteration threshold).
    /// </summary>
    const int PublishCalls = 150;

    /// <summary>
    /// Number of real <c>(From, To)</c> navmesh queries run per <see cref="NavMeshPathBatch"/> invocation.
    /// </summary>
    const int PathQueryCount = 200;

    /// <summary>
    /// Shared immutable fixture.
    /// </summary>
    StressBaseFixture? _fixture;

    /// <summary>
    /// Settled mid-fight world reused across read-mostly micro-benchmarks.
    /// </summary>
    World? _world;

    /// <summary>
    /// Deterministic path queries sampled from player character positions in <c>stress-base</c>.
    /// </summary>
    (Vector3 From, Vector3 To)[] _queries = [];

    /// <summary>
    /// Loads the fixture, settles a mid-fight world once and samples 200 path queries.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        int threads = int.TryParse(Environment.GetEnvironmentVariable(StressBaseTickBenchmarks.ThreadsEnvVar), out int t) && t > 0
            ? t : StressBaseFixture.DefaultThreads;
        _fixture = StressBaseFixture.Shared();
        _world = _fixture.CreateWorld(publishSnapshots: true, synchronousPaths: true, threads: threads);
        _fixture.WarmUpScenario(_world, StressScenario.Fight);
        _queries = StressBaseFixture.SamplePathQueries(_world, PathQueryCount);
    }

    /// <summary>
    /// Disposes the benchmark world.
    /// </summary>
    [GlobalCleanup]
    public void GlobalCleanup() => _world?.Dispose();

    /// <summary>
    /// Isolates <c>Decisions.Look</c> (the <c>decision look</c> hotspot in <c>schedule</c>) with all active characters marked for replanning so the
    /// full decision-source scan is exercised on every call.
    /// </summary>
    [Benchmark(OperationsPerInvoke = DecisionCalls)]
    public bool DecisionLook()
    {
        var world = _world!;
        var table = world.Characters;
        bool any = false;
        for (int n = 0; n < DecisionCalls; n++)
        {
            for (int i = 0; i < table.HighWater; i++)
            {
                if (table.Previous[i].Alive && table.Cold(i) is { } cold) cold.Replan = true;
            }

            world.Decisions.Look(world);
            any |= world.Decisions.AnyRow;
        }

        return any;
    }

    /// <summary>
    /// Isolates <c>World.Publish</c> (<c>publish characters</c> + <c>publish views</c>) over <see cref="PublishCalls"/> calls on the settled
    /// mid-fight base.
    /// </summary>
    [Benchmark(OperationsPerInvoke = PublishCalls)]
    public int PublishSnapshot()
    {
        var world = _world!;
        int count = 0;
        for (int i = 0; i < PublishCalls; i++)
        {
            world.Publish(prof: null, farShared: true, views: true);
            count += world.Snapshot.Characters.Count;
        }

        return count;
    }

    /// <summary>
    /// Isolates synchronous <c>NavAdapter.FindPath</c> (<c>NavQuery</c> A* corridor search) over 200 real <c>stress-base</c> queries.
    /// </summary>
    [Benchmark(OperationsPerInvoke = PathQueryCount)]
    public int NavMeshPathBatch()
    {
        var walk = _fixture!.Walkability;
        int waypoints = 0;
        foreach (var (from, to) in _queries)
        {
            var result = walk.FindPath(from, to);
            waypoints += result.Points.Count;
        }

        return waypoints;
    }
}
