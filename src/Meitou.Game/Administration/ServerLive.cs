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
/// process. The frame thread samples once a second, between ticks, while a browser asks; a request reads the last sample and touches nothing live.
/// </summary>
sealed class ServerLive(GameHost host, HubStats stats)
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
    /// The tick profile of the hub's last log window as the page lists it: the ticks, the ms a tick, and the ms a tick by phase and by system
    /// (the <see cref="ListedSystems"/> biggest), biggest first.
    /// </summary>
    sealed record Breakdown(int Ticks, double Ms, TickShare[] Phases, TickShare[] Systems);

    /// <summary>
    /// The tick: its running average in ms, the ticks a second over the last seconds (null before two readings), the clock's speed and whether
    /// it is paused, the worker threads (null with no world) and the last log window's profile (null when no tick ran in it).
    /// </summary>
    sealed record Tick(double Ms, double? PerSecond, double Speed, bool Paused, int? Threads, Breakdown? Window);

    /// <summary>
    /// The hub: the clients connected, the bytes a second the sockets took (all clients, their average and the busiest one's), the running
    /// averages in ms of a send's capture, encode and fan-out and of the pump, and since the hub started the sends skipped for a busy fan-out, the
    /// sends abandoned and the frames dropped.
    /// </summary>
    sealed record Network(int Players, double BytesPerSecond, double PerPlayer, double Busiest, double CaptureMs, double EncodeMs,
        double FanOutMs, double PumpMs, long Skipped, long Abandoned, long Dropped);

    /// <summary>
    /// The process: the seconds since it started, the cores its threads kept busy over the last seconds of the machine's, the bytes of its
    /// working set and of the managed heap, the bytes allocated a second and the share of the time the GC paused it over the last seconds
    /// (null before two readings), and the collections of generation 0, 1 and 2 since it started.
    /// </summary>
    sealed record Machine(long Uptime, double? Cores, int Processors, long WorkingSet, long Heap, double? AllocatedPerSecond, double? GcPause,
        int[] Collections);

    /// <summary>
    /// One sample: when (Unix seconds) and the figures. The characters and the world's size are null while no world is loaded.
    /// </summary>
    sealed record Sample(long At, Characters? Characters, Extent? World, Tick Tick, Network Network, Machine Process);

    /// <summary>
    /// The counters a rate is taken between: when they were read (<see cref="Stopwatch.GetTimestamp"/>), the ticks the clock ran, the
    /// process's CPU time, the bytes allocated and the time the GC paused the process.
    /// </summary>
    readonly record struct Reading(long At, long Ticks, TimeSpan Cpu, long Allocated, TimeSpan Paused);

    /// <summary>
    /// What changed a second between two readings: the ticks, the CPU seconds (the cores busy), the bytes allocated and the seconds the GC
    /// paused the process (its share of the time).
    /// </summary>
    readonly record struct Rates(double Ticks, double Cores, double Allocated, double Paused);

    /// <summary>
    /// The milliseconds between samples.
    /// </summary>
    const long EveryMs = 1000;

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
    const int RateReadings = 5;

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
    /// The hub's log window <see cref="_breakdown"/> was made from; the frame thread's.
    /// </summary>
    TickWindow? _window;

    /// <summary>
    /// The page's list of <see cref="_window"/>, made once per window.
    /// </summary>
    Breakdown? _breakdown;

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

        _sample = Take();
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
    Sample Take()
    {
        var rates = RatesTo(Read());
        var world = RconCommands.Scope(host)?.World;
        var characters = world is null ? null : CharactersOf(world);
        var extent = world is null ? null : ExtentOf(world);

        return new Sample(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), characters, extent, TickOf(world, rates), NetworkOf(), MachineOf(rates));
    }

    /// <summary>
    /// The counters the rates are taken between, as of now.
    /// </summary>
    Reading Read() => new(Stopwatch.GetTimestamp(), host.Session.Simulation.TotalTicks, Environment.CpuUsage.TotalTime,
        GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration());

    /// <summary>
    /// The rates between the oldest reading kept and <paramref name="now"/>, which is kept for the next; null with no earlier reading, and
    /// after a load set the clock's ticks back (the readings then start over).
    /// </summary>
    Rates? RatesTo(Reading now)
    {
        Rates? rates = null;
        if (_readings.TryPeek(out var then) && now.Ticks < then.Ticks) _readings.Clear();

        if (_readings.TryPeek(out then))
        {
            double seconds = Stopwatch.GetElapsedTime(then.At, now.At).TotalSeconds;
            rates = new Rates((now.Ticks - then.Ticks) / seconds, (now.Cpu - then.Cpu).TotalSeconds / seconds,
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
        var (middleTicks, farTicks) = world.TierPeriods;
        var tiers = world.TierCounts;
        var extra = new Dictionary<int, int>();
        if (world.ReduceBackgroundWork)
        {
            extra[CadenceZones.WalkingTicks] = tiers[(int)CadenceTier.Walking];
            extra[CadenceZones.VisibleTicks] = tiers[(int)CadenceTier.Visible];
            extra[CadenceZones.IdleTicks] = tiers[(int)CadenceTier.IdleTown];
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
    /// The tick's figures; <paramref name="world"/> gives the threads. The log window is left out with no world: through a load the hub
    /// still holds the one from before it.
    /// </summary>
    Tick TickOf(World? world, Rates? rates)
    {
        var clock = host.Session.Simulation;
        var window = world is null ? null : BreakdownOf(host.ServerHub?.Ticks);
        return new Tick(Math.Round(host.Session.TickMs, 2), Rounded(rates?.Ticks, 1), clock.Speed, clock.IsPaused, world?.Settings.Threads, window);
    }

    /// <summary>
    /// The page's list of the hub's log <paramref name="window"/>, made when the hub has a new one.
    /// </summary>
    Breakdown? BreakdownOf(TickWindow? window)
    {
        if (ReferenceEquals(window, _window)) return _breakdown;

        _window = window;
        _breakdown = window is null
            ? null
            : new Breakdown(window.Ticks, Math.Round(window.TickMs, 2), Listed(window.Phases), Listed(window.Systems.Take(ListedSystems)));
        return _breakdown;
    }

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
        return new Network(stats.Clients, Math.Round(stats.BytesPerSecond), Math.Round(perPlayer), Math.Round(busiest),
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
