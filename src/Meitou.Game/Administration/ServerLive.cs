using System.Diagnostics;
using Meitou.Game.Host;
using Meitou.Game.Multiplayer;
using Meitou.Simulation;
using Meitou.Simulation.Cadence;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication.Hub;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// The server's figures right now, for the dashboard's live stats: the characters simulated, the world's size, the tick, the network and the
/// process. The frame thread samples twice a second, between ticks, while a browser asks; a request reads the last sample and touches nothing live.
/// </summary>
sealed class ServerLive(GameHost host, HubStats stats, ServerWorkload workload)
{
    /// <summary>
    /// The characters: alive now, and as of the last tick those it simulates (alive in it and not dormant, each stepping as often as its
    /// tier), those that took a turn in it, the dormant (in a zone that is not loaded, so not updated), those it left out
    /// (<see cref="OfflineProtection"/>: their players are away or still joining) and the far cadence's tiers (near: every tick; dormant characters
    /// are excluded) with the ticks between two steps of a middle and of a far one. Before the first tick all but the alive are zero;
    /// while the cadence is off (neither period above 1) its tiers are.
    /// </summary>
    sealed record Characters(int Alive, int Simulated, int Stepped, int Dormant, int Held, int Near, int Middle, int Far, int MiddleTicks,
        int FarTicks, Dictionary<int, int> ExtraTiers);

    /// <summary>
    /// The world's size: the zones the population keeps active, the towns whose residents are in the world, the squads, the buildings the
    /// players built and the items on the ground.
    /// </summary>
    sealed record Extent(int Zones, int Towns, int Squads, int Buildings, int Items);

    /// <summary>
    /// The tick profile of the hub's current window as the page lists it: the ticks, the ms a tick, and the ms a tick by phase and by system
    /// (the <see cref="ListedSystems"/> biggest), biggest first.
    /// </summary>
    sealed record Breakdown(int Ticks, double Ms, TickShare[] Phases, TickShare[] Systems);

    /// <summary>
    /// Current clock and workload settings alongside the live measurements and the last completed chart timestamp.
    /// </summary>
    sealed record Tick(double? Ms, double? PerSecond, double Speed, bool Paused, int? Threads, Breakdown? Window,
        long? At, double? SendsPerSecond, bool Slowshift, bool ReducedBackground, double TargetRate, double? BudgetMs, double? EffectiveSpeed);

    /// <summary>
    /// Connected clients, seated clients past rule acceptance, socket bytes per second (total, mean and busiest client), running means in
    /// milliseconds for capture, encoding, fan-out and pump, and cumulative skipped sends, abandoned sends and dropped frames.
    /// </summary>
    sealed record Network(int Players, int Seated, double BytesPerSecond, double PerPlayer, double Busiest, double CaptureMs, double EncodeMs,
        double FanOutMs, double PumpMs, long Skipped, long Abandoned, long Dropped);

    /// <summary>
    /// The process: the seconds since it started, the cores its threads kept busy over the last seconds of the machine's, the bytes of its
    /// working set and of the managed heap, the bytes allocated a second and the share of the time the GC paused it over the last seconds
    /// (null before two readings), and the collections of generation 0, 1 and 2 since it started.
    /// </summary>
    sealed record Machine(long Uptime, double? Cores, int Processors, long WorkingSet, long Heap, double? AllocatedPerSecond, double? GcPause,
        int[] Collections);

    /// <summary>
    /// One sample, timestamped in Unix seconds and monotonic milliseconds for rates between distinct samples.
    /// World-specific gauges are absent during loading. Hub counters continue across worlds.
    /// </summary>
    sealed record Sample(long At, long SampledMs, Characters? Characters, Extent? World, Tick Tick, Network Network, Machine Process,
        ServerWorkload.Reading? Workload, HubActivity.Reading Counters, WorldActivitySampler.Reading? Activity);

    /// <summary>
    /// The counters a rate is taken between: when they were read (<see cref="Stopwatch.GetTimestamp"/>), the ticks the clock ran, the
    /// process's CPU time, the bytes allocated and the time the GC paused the process.
    /// </summary>
    readonly record struct Reading(long At, TimeSpan Cpu, long Allocated, TimeSpan Paused);

    /// <summary>
    /// What changed a second between two readings: the ticks, the CPU seconds (the cores busy), the bytes allocated and the seconds the GC
    /// paused the process (its share of the time).
    /// </summary>
    readonly record struct Rates(double Cores, double Allocated, double Paused);

    /// <summary>
    /// The milliseconds between samples.
    /// </summary>
    const int EveryMs = 500;

    /// <summary>
    /// How long after a browser's last request the sampling goes on (ms): a closed panel costs the frame thread nothing.
    /// </summary>
    const long WatchedMs = 5000;

    /// <summary>
    /// How old the last sample may be for a request to get it (ms); an older one is from before the panel was closed.
    /// </summary>
    const long FreshMs = 3 * EveryMs;

    /// <summary>
    /// The readings kept: a rate is taken from the oldest, so over the last five seconds once that many are in.
    /// </summary>
    const int RateReadings = 5000 / EveryMs;

    /// <summary>
    /// The systems the tick's breakdown lists, the biggest.
    /// </summary>
    const int ListedSystems = 8;

    /// <summary>
    /// When the process started (UTC).
    /// </summary>
    readonly DateTime _started = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    /// <summary>
    /// The last readings, oldest first; the frame thread's.
    /// </summary>
    readonly Queue<Reading> _readings = new();

    /// <summary>
    /// Per-server scratch for measuring the activity behind a given population.
    /// </summary>
    readonly WorldActivitySampler _activity = new();

    /// <summary>
    /// The last sample published by the frame thread; null before the first.
    /// </summary>
    volatile Sample? _sample;

    /// <summary>
    /// When a browser last asked (<see cref="Environment.TickCount64"/>): written by the requests, read by the frame thread.
    /// </summary>
    long _askedAt = long.MinValue / 2;

    /// <summary>
    /// When the last sample was taken (<see cref="Environment.TickCount64"/>): written by the frame thread, read by the requests.
    /// </summary>
    long _sampledAt = long.MinValue / 2;

    /// <summary>
    /// Takes a sample when one is due and a browser asked lately; call on the frame thread, between ticks.
    /// </summary>
    internal void Update()
    {
        long now = Environment.TickCount64;
        long since = now - _sampledAt;
        if (now - Volatile.Read(ref _askedAt) > WatchedMs || since < EveryMs) return;

        // Nobody watched for a while: a rate from the old readings would be one over that whole time.
        if (since > 2 * EveryMs) _readings.Clear();

        _sample = Take(now);
        Volatile.Write(ref _sampledAt, now);
    }

    /// <summary>
    /// Serves the last sample without touching the live world, and keeps the sampling going; no content while there is no recent one (the
    /// first request after the panel opens starts the sampling).
    /// </summary>
    internal IResult Stats()
    {
        long now = Environment.TickCount64;
        Volatile.Write(ref _askedAt, now);

        bool fresh = now - Volatile.Read(ref _sampledAt) <= FreshMs;
        return fresh && _sample is { } sample ? Results.Json(sample) : Results.NoContent();
    }

    /// <summary>
    /// The figures as of now. The world's are left out while none is loaded (or a load covers it), as the hub's frame is.
    /// </summary>
    Sample Take(long now)
    {
        var rates = RatesTo(Read());
        var world = RconCommands.Scope(host)?.World;
        var characters = world is null ? null : CharactersOf(world);
        var extent = world is null ? null : ExtentOf(world);

        var reading = workload.Read(world, host.Session.Simulation);
        var counters = stats.Activity.Capture(stats, world);

        return new Sample(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), now, characters, extent, TickOf(world), NetworkOf(), MachineOf(rates),
            reading, counters, world is null ? null : _activity.Capture(world));
    }

    /// <summary>
    /// The counters the rates are taken between, as of now.
    /// </summary>
    Reading Read() => new(Stopwatch.GetTimestamp(), Environment.CpuUsage.TotalTime,
        GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration());

    /// <summary>
    /// The rates between the oldest reading kept and <paramref name="now"/>, which is kept for the next. Null with no earlier reading.
    /// </summary>
    Rates? RatesTo(Reading now)
    {
        Rates? rates = null;
        if (_readings.TryPeek(out var then))
        {
            double seconds = Stopwatch.GetElapsedTime(then.At, now.At).TotalSeconds;
            rates = new Rates((now.Cpu - then.Cpu).TotalSeconds / seconds,
                (now.Allocated - then.Allocated) / seconds, (now.Paused - then.Paused).TotalSeconds / seconds);
        }

        if (_readings.Count == RateReadings) _readings.Dequeue();

        _readings.Enqueue(now);
        return rates;
    }

    /// <summary>
    /// The world's characters: the alive as of now, the rest as the last tick counted them (its schedule, its cadence and its offline
    /// protection), so they agree with each other.
    /// </summary>
    static Characters CharactersOf(World world)
    {
        var (stepped, simulated, dormant) = world.LastTickCounts;
        int middleTicks = world.TierPeriod(CadenceTier.Middle);
        int farTicks = world.TierPeriod(CadenceTier.Far);
        var tiers = world.TierCounts;
        var extra = new Dictionary<int, int>();

        for (var tier = CadenceTier.Walking; tier <= CadenceTier.IdleTown; tier++)
        {
            int count = tiers[(int)tier];
            if (count > 0) extra[world.TierPeriod(tier)] = count;
        }

        return new Characters(world.Characters.Count, simulated, stepped, dormant, world.Offline.Suspended, tiers[(int)CadenceTier.Near],
            tiers[(int)CadenceTier.Middle], tiers[(int)CadenceTier.Far], middleTicks, farTicks, extra);
    }

    /// <summary>
    /// The world's size. Of the active zones, which are the population's own set, only the count is read, between ticks.
    /// </summary>
    static Extent ExtentOf(World world)
    {
        var population = world.SystemOf<PopulationSystem>();
        int towns = population?.Data.Sites.Count(site => population.StatusOf(site.Index) == SiteStatus.Loaded) ?? 0;
        return new Extent(world.ActiveZones?.Count ?? 0, towns, world.Squads.Count, world.Buildings.Count, world.GroundItems.Count);
    }

    /// <summary>
    /// Live tick figures for the loaded world. The page uses the completed timestamp to fetch new chart history.
    /// </summary>
    Tick TickOf(World? world)
    {
        var clock = host.Session.Simulation;
        var hub = host.ServerHub;
        var report = world is null ? null : hub?.LiveReport(world, EveryMs);

        var window = BreakdownOf(report?.Profile);
        double? rate = report is null ? null : (window?.Ticks ?? 0) / report.Seconds;

        return new Tick(window?.Ms, Rounded(rate, 1), clock.Speed, clock.IsPaused, world?.Settings.Threads, window,
            hub?.LastReport?.At, Rounded(report?.SendsPerSecond, 2), clock.Slowshift, world?.ReduceBackgroundWork == true,
            1 / clock.TickSeconds,
            Rounded(report?.BudgetMs, 2), Rounded(report?.EffectiveSpeed, 3));
    }

    /// <summary>
    /// The phase and system averages shown in the live panel.
    /// </summary>
    static Breakdown? BreakdownOf(TickWindow? window) => window is null
        ? null
        : new Breakdown(window.Ticks, Math.Round(window.TickMs, 2), Listed(window.Phases), Listed(window.Systems.Take(ListedSystems)));

    /// <summary>
    /// The entries with their ms rounded to what the page shows.
    /// </summary>
    static TickShare[] Listed(IEnumerable<TickShare> shares) => [.. shares.Select(static share => share with { Ms = Math.Round(share.Ms, 2) })];

    /// <summary>
    /// The hub's figures: its running averages and counts, none of the maxima its log line takes (reading those would start them over).
    /// </summary>
    Network NetworkOf()
    {
        var (perPlayer, busiest) = stats.ClientRates();
        return new Network(stats.Clients, stats.Seated, Math.Round(stats.BytesPerSecond), Math.Round(perPlayer), Math.Round(busiest),
            Math.Round(stats.Capture.Mean, 2), Math.Round(stats.Encode.Mean, 2), Math.Round(stats.FanOutWall.Mean, 2),
            Math.Round(stats.Pump.Mean, 2), stats.SkippedBusy, stats.Abandoned, stats.FramesDropped);
    }

    /// <summary>
    /// The process's figures.
    /// </summary>
    Machine MachineOf(Rates? rates)
    {
        long uptime = (long)(DateTime.UtcNow - _started).TotalSeconds;
        int[] collections = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        return new Machine(uptime, Rounded(rates?.Cores, 2), Environment.ProcessorCount, Environment.WorkingSet, GC.GetTotalMemory(false),
            Rounded(rates?.Allocated, 0), Rounded(rates?.Paused, 4), collections);
    }

    /// <summary>
    /// A rate rounded to <paramref name="digits"/> decimals; null stays null.
    /// </summary>
    static double? Rounded(double? value, int digits) => value is { } rate ? Math.Round(rate, digits) : null;
}
