using System.Diagnostics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// Logs a zone the player's characters want (<see cref="PopulationSystem.PlayerZones"/>) that is still not loaded after <see cref="StallSeconds"/>,
/// with the step it is held at, and each player character the simulation skips meanwhile because it stands in such a zone
/// (<see cref="CharacterHot.Dormant"/>): once per zone until it loads or is no longer wanted, once per character until it wakes or leaves the zone
/// (docs/game/game-loop.md "Zone loading and collision"). It only logs.
/// </summary>
sealed class ZoneStallLog
{
    /// <summary>
    /// Seconds a wanted zone waits before its line (engine choice): over four times the slowest uncached zone build measured (13 s, on the play
    /// share of the cores, docs/game/pathfinding.md "Long routes"), so a build on fewer cores, or one behind the build in progress, passes unlogged.
    /// </summary>
    const double StallSeconds = 60;

    /// <summary>
    /// The most one look adds to a wait: a gap between looks (a scene load, a save, a hitch, a pause) is not the zone's wait.
    /// </summary>
    const double MaxLookSeconds = 1;

    /// <summary>
    /// The wanted zones not loaded yet and the seconds each has waited while the world ran or was held for its load.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, double> _waiting = [];

    /// <summary>
    /// The waiting zones whose line was written.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _stalled = [];

    /// <summary>
    /// The zones whose wait ended at this look (a scratch list).
    /// </summary>
    readonly List<ZoneCoordinate> _ended = [];

    /// <summary>
    /// The zones whose wait passed <see cref="StallSeconds"/> at this look (a scratch list).
    /// </summary>
    readonly List<ZoneCoordinate> _due = [];

    /// <summary>
    /// The player characters logged as skipped in a stalled zone.
    /// </summary>
    HashSet<CharacterId> _skipped = [];

    /// <summary>
    /// The set the next look fills, swapped with <see cref="_skipped"/>.
    /// </summary>
    HashSet<CharacterId> _spareSkipped = [];

    /// <summary>
    /// When the last look that counted was (a <see cref="Stopwatch"/> timestamp; 0: none yet).
    /// </summary>
    long _lastCounted;

    /// <summary>
    /// The world's tick at the last look that counted.
    /// </summary>
    long _lastTick = -1;

    /// <summary>
    /// The world of the last look: a new one (a load, a new game) starts every wait and mark afresh.
    /// </summary>
    World? _world;

    /// <summary>
    /// One look between ticks: the waits of the wanted zones that are not loaded counted on, a zone past <see cref="StallSeconds"/> logged with its
    /// step, and the player characters skipped in a logged zone.
    /// </summary>
    internal void Look(WorldSession local, NavSystem nav, PopulationSystem population, NavStreamer streamer, long now)
    {
        var world = local.World;
        if (!ReferenceEquals(world, _world)) Reset(world);

        double seconds = Counted(world.Tick, local.Simulation.LoadingHold, now);
        if (world.LoadedZones is not { } loaded) return;

        EndWaits(population.PlayerZones, loaded);
        CountWaits(population.PlayerZones, loaded, seconds);
        foreach (var zone in _due)
        {
            string step = StepOf(zone, nav, population, streamer);
            Console.Error.WriteLine($"zones     zone {zone.X}.{zone.Y} of the player's characters not loaded after {_waiting[zone]:0} s: {step}");
        }

        LogSkipped(world);
    }

    /// <summary>
    /// Forgets the waits, the logged zones and characters and the last look of the world before <paramref name="world"/>.
    /// </summary>
    void Reset(World world)
    {
        _world = world;
        _waiting.Clear();
        _stalled.Clear();
        _skipped.Clear();
        _lastCounted = 0;
        _lastTick = -1;
    }

    /// <summary>
    /// The seconds since the last look that count toward the waits, at most <see cref="MaxLookSeconds"/>: none while no tick runs and the world is
    /// not held for its load, as the population then takes no zone (docs/game/game-loop.md "Loading pause").
    /// </summary>
    double Counted(long tick, bool held, long now)
    {
        if (tick == _lastTick && !held) return 0;

        double seconds = _lastCounted == 0 ? 0 : Stopwatch.GetElapsedTime(_lastCounted, now).TotalSeconds;
        _lastCounted = now;
        _lastTick = tick;

        return Math.Min(seconds, MaxLookSeconds);
    }

    /// <summary>
    /// Ends the waits of the zones loaded or no longer wanted, so a later stall of one is logged again.
    /// </summary>
    void EndWaits(IReadOnlyCollection<ZoneCoordinate> wanted, IReadOnlyCollection<ZoneCoordinate> loaded)
    {
        if (_waiting.Count == 0) return;

        _ended.Clear();
        foreach (var zone in _waiting.Keys)
        {
            if (loaded.Contains(zone) || !wanted.Contains(zone)) _ended.Add(zone);
        }

        foreach (var zone in _ended)
        {
            _waiting.Remove(zone);
            _stalled.Remove(zone);
        }
    }

    /// <summary>
    /// Adds <paramref name="seconds"/> to the wait of each wanted zone of the grid that is not loaded, and lists in <see cref="_due"/> those whose
    /// wait has just passed <see cref="StallSeconds"/>.
    /// </summary>
    void CountWaits(IReadOnlyCollection<ZoneCoordinate> wanted, IReadOnlyCollection<ZoneCoordinate> loaded, double seconds)
    {
        _due.Clear();
        foreach (var zone in wanted)
        {
            if (!zone.IsInsideGrid || loaded.Contains(zone)) continue;

            double waited = _waiting.GetValueOrDefault(zone) + seconds;
            _waiting[zone] = waited;
            if (waited >= StallSeconds && _stalled.Add(zone)) _due.Add(zone);
        }
    }

    /// <summary>
    /// Where a waiting zone is held: the step of its navmesh and of its collision, which it needs both of to load (docs/game/game-loop.md "Zone
    /// loading and collision").
    /// </summary>
    static string StepOf(ZoneCoordinate zone, NavSystem nav, PopulationSystem population, NavStreamer streamer) =>
        $"navmesh {NavStep(zone, nav, streamer)}, collision {CollisionStep(zone, population)}";

    /// <summary>
    /// The navmesh's step: live, not asked for while its old mesh is dropped, the builder's step, or not pending although asked for (a build that
    /// failed is not asked for again while the zone is wanted).
    /// </summary>
    static string NavStep(ZoneCoordinate zone, NavSystem nav, NavStreamer streamer)
    {
        if (nav.Walkability.World.Contains(zone)) return "live";
        if (streamer.Dropping(zone)) return "not asked for until its old mesh is dropped";

        var step = nav.BuildStep(zone);
        if (step != NavBuildStep.None) return step.ToString().ToLowerInvariant();

        return streamer.NavZones.ContainsKey(zone) ? "not pending (its build failed or was cancelled)" : "not asked for";
    }

    /// <summary>
    /// The collision's step: read, or the gathers still running (<see cref="RagdollGeometry.ZoneReadPending"/>); none waited for without a geometry.
    /// </summary>
    static string CollisionStep(ZoneCoordinate zone, PopulationSystem population)
    {
        if (population.Buildings is null) return "not waited for";
        if (population.Buildings is not RagdollGeometry geometry) return "not known";

        string pending = geometry.ZoneReadPending(zone);
        return pending.Length == 0 ? "read" : "gathering " + pending;
    }

    /// <summary>
    /// Logs each player character the simulation skips (<see cref="CharacterHot.Dormant"/>, set by <c>World.MarkDormant</c>) in a logged zone, once
    /// until it wakes, leaves the zone or the zone's wait ends.
    /// </summary>
    void LogSkipped(World world)
    {
        _spareSkipped.Clear();
        var table = world.Characters;
        for (int i = 0; i < table.HighWater && _stalled.Count > 0; i++)
        {
            ref readonly var n = ref table.Previous[i];
            if (!n.Alive || !n.Dormant || table.Cold(i) is not { IsPlayer: true } cold) continue;

            var zone = WorldLayout.ZoneOf(n.Position.X, n.Position.Z);
            if (!_stalled.Contains(zone)) continue;

            var id = table.IdOf(i);
            _spareSkipped.Add(id);
            if (!_skipped.Contains(id))
                Console.Error.WriteLine($"zones     {cold.Name} skipped by the simulation: zone {zone.X}.{zone.Y}, where it stands, is not loaded");
        }

        (_skipped, _spareSkipped) = (_spareSkipped, _skipped);
    }
}
