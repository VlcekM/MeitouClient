using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Where a zone's mesh came from.
/// </summary>
public enum NavMeshOrigin
{
    /// <summary>
    /// Read from the <see cref="NavMeshCache"/> (also a zone that was already loaded when it was asked for).
    /// </summary>
    Cache,
    /// <summary>
    /// Gathered and built by the worker (then saved to the cache).
    /// </summary>
    Built
}

/// <summary>
/// What a worker reports for one finished zone.
/// </summary>
public sealed record NavZoneReady(ZoneCoordinate Zone, NavMeshOrigin Origin, double Milliseconds, int Polygons);

/// <summary>
/// Where a zone's mesh is on its way to going live (<see cref="NavMeshService.StepOf"/>), for the log of a zone that stays unloaded.
/// </summary>
internal enum NavBuildStep
{
    /// <summary>
    /// Not pending: never asked for, dropped, or its build failed (a failed zone is not asked for again while wanted).
    /// </summary>
    None,
    /// <summary>
    /// Waiting for the worker (<see cref="NavBuildQueue"/>).
    /// </summary>
    Queued,
    /// <summary>
    /// The worker hashes its buildings and reads its cache file.
    /// </summary>
    Reading,
    /// <summary>
    /// The worker gathers its terrain, buildings and features (no cache file, or a stale one).
    /// </summary>
    Gathering,
    /// <summary>
    /// The worker builds its tiles.
    /// </summary>
    Building,
    /// <summary>
    /// The worker saves the built mesh to the cache.
    /// </summary>
    Saving,
    /// <summary>
    /// The worker reads its terrain heights and waits for the publish lock to make it live.
    /// </summary>
    Publishing
}

/// <summary>
/// Builds zone meshes off the simulation thread and publishes them to a <see cref="NavmeshWalkability"/> (docs/simulation.md: path queries and
/// navmesh building run on their own threads). A finished mesh goes live at once, whenever that is: the walkability's world is swapped atomically, so
/// a query sees the old world or the new one, and the simulation can see a zone appear in the middle of a tick. <see cref="Request(ZoneCoordinate)"/>
/// queues a zone and a worker loads it or gathers, builds, prunes and caches it. A server can load a missing mesh under a player alongside
/// the current build (<see cref="NavBuildQueue"/>).
/// </summary>
internal sealed class NavMeshService : IDisposable
{
    /// <summary>
    /// Records why the worker was scheduled on the existing completion source.
    /// </summary>
    sealed class ZoneLoad(NavDemand demand) : TaskCompletionSource<NavZoneReady>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        /// <summary>
        /// The first request for this load.
        /// </summary>
        internal NavDemand Demand { get; } = demand;
    }

    /// <summary>
    /// The game install the gatherer reads the terrain and collision files from.
    /// </summary>
    readonly GameInstall _install;
    /// <summary>
    /// The game data the gatherer reads the records from.
    /// </summary>
    readonly GameDatabase _db;
    /// <summary>
    /// The level data whose placed buildings the zones are gathered with.
    /// </summary>
    readonly WorldLevelData _levels;
    /// <summary>
    /// The collision files read so far, shared by every gather.
    /// </summary>
    readonly CollisionCache _collisions;
    /// <summary>
    /// The player's buildings to gather with the level data's; null: none.
    /// </summary>
    readonly NavRuntimeBuildings? _runtime;

    /// <summary>
    /// Bumped by Rebuild: a zone whose build started before the bump is queued again after it publishes (its gather may have missed the change).
    /// </summary>
    readonly ConcurrentDictionary<ZoneCoordinate, int> _rebuilds = new();
    /// <summary>
    /// The zones <see cref="RebuildFresh"/> marked: the worker's next build of each skips the cache (and saves over it).
    /// </summary>
    readonly ConcurrentDictionary<ZoneCoordinate, byte> _fresh = new();
    /// <summary>
    /// The zones waiting for the worker; a zone is added once while it is pending.
    /// </summary>
    readonly NavBuildQueue _queue = new();
    /// <summary>
    /// The task of each requested zone until it is published, unloaded or fails; a zone not in it is not wanted any more.
    /// </summary>
    readonly ConcurrentDictionary<ZoneCoordinate, ZoneLoad> _pending = new();

    /// <summary>
    /// Disk cache outcomes and build sources, reported only on a server.
    /// </summary>
    readonly NavLoadLog _loads = new();
    /// <summary>
    /// What the builds of the zones rebuilt lately kept of their tiles, so the next build of one builds only the tiles that changed
    /// (<see cref="TileReuseZones"/>).
    /// </summary>
    readonly NavTileStates _tileStates = new();
    /// <summary>
    /// The worker thread that loads and builds the queued zones (<see cref="Work"/>), at normal priority (not below: see NavBuildScheduler).
    /// </summary>
    readonly Thread _worker;

    /// <summary>
    /// A server's second worker for missing zones under players, started by the first server ranking.
    /// </summary>
    Thread? _occupiedWorker;

    /// <summary>
    /// The shared stamp for the builder, settings and game data, computed once off the simulation thread.
    /// </summary>
    readonly Lazy<uint> _cacheStamp;

    /// <summary>
    /// Dedicated servers can use compatible older files until this worker replaces them.
    /// </summary>
    NavCacheRefresh? _refresh;

    /// <summary>
    /// Guards <see cref="_full"/>, <see cref="_live"/> and <see cref="_standing"/> and the publishing of the walkability's world.
    /// </summary>
    readonly object _publishLock = new();

    /// <summary>
    /// The loaded zones' meshes with their pruned polygons, for resolving the kept regions (worker thread, KeepAt and Unload, under publishLock).
    /// </summary>
    readonly Dictionary<ZoneCoordinate, ZoneNavMesh> _full = [];

    /// <summary>
    /// The kept sets the loaded world was published with, and the points whose regions KeepAt keeps.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, bool[]> _live = [];
    /// <summary>
    /// The kept sets of the loaded zones, worked out again for the zones a change reaches (<see cref="ZoneKeptSolver"/>). Under
    /// <see cref="_publishLock"/>.
    /// </summary>
    ZoneKeptSolver _solver;
    /// <summary>
    /// The points by zone whose regions <see cref="KeepAt"/> was asked to keep, resolved again with every publish.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, List<Vector3>> _standing = [];

    /// <summary>
    /// Starts the worker that builds the zones of <paramref name="levels"/> into <paramref name="walkability"/>; <paramref name="settings"/> null:
    /// the defaults, <paramref name="cache"/> null: the default cache folder.
    /// </summary>
    public NavMeshService(
        GameInstall install,
        GameDatabase db,
        WorldLevelData levels,
        NavmeshWalkability walkability,
        NavBuildSettings? settings = null,
        NavMeshCache? cache = null,
        NavRuntimeBuildings? runtime = null)
    {
        this._install = install;
        this._db = db;
        this._levels = levels;
        this._runtime = runtime;
        Walkability = walkability;
        Settings = settings ?? new NavBuildSettings();
        Cache = cache ?? new NavMeshCache();
        _solver = new ZoneKeptSolver(Settings);
        _collisions = CollisionCache.For(install);
        _cacheStamp = new Lazy<uint>(() => NavMeshCache.Stamp(Settings, NavMeshCache.ContentHash(install, db, levels)));
        _worker = StartWorker(occupiedOnly: false);
    }

    /// <summary>
    /// The walkability the finished zones are published to.
    /// </summary>
    public NavmeshWalkability Walkability { get; }

    /// <summary>
    /// The build settings the zones are built and cached with (thread count aside, <see cref="BuildSettings"/>).
    /// </summary>
    public NavBuildSettings Settings { get; }

    /// <summary>
    /// A loading screen covers the game (the host sets it). In play, limit tile builds on the dedicated scheduler: using all cores starved the
    /// simulation and the render thread for 100-200 ms frames.
    /// </summary>
    public bool Covered { get; set; } = true;

    /// <summary>
    /// Current server loop pressure for speculative jobs and automatic build parallelism.
    /// </summary>
    internal NavBackgroundBudget BackgroundBudget { get; } = new();

    /// <summary>
    /// An automatic background build runs serially under pressure. Recheck before tile work in case a player arrived during gathering.
    /// </summary>
    bool SerialBuild(ZoneCoordinate zone) => BackgroundBudget.Limited && !Covered && Settings.Threads == 0 && !_queue.PlayerDemand(zone);

    /// <summary>
    /// In play a build gets a quarter of the CPUs. A missing player mesh on a server can use a third, leaving room for the second build and
    /// simulation. Under hybrid pinning only increase the share if the background CPUs have room for it.
    /// </summary>
    NavBuildSettings BuildSettings(ZoneCoordinate zone)
    {
        if (Covered || Settings.Threads > 0) return Settings;
        if (SerialBuild(zone)) return Settings with { Threads = 1 };

        int cores = Environment.ProcessorCount;
        int threads = Math.Max(1, cores / 4);
        var live = Walkability.World;
        if (_queue.MissingPlayerMesh(zone, live))
        {
            int boost = cores / 3;
            if (Platform.LinuxAffinity.BackgroundCpuCount is { } available)
                boost = Math.Min(boost, _queue.HasOtherRequests ? available / 2 : available - 1);

            threads = Math.Max(threads, boost);
        }
        else if (live.Contains(zone)) threads = BackgroundBudget.RebuildThreads(threads);

        return Settings with { Threads = threads };
    }

    /// <summary>
    /// How many zones keep their tiles for the next rebuild (0: none, every rebuild builds every tile). A zone's tiles are kept once it is rebuilt
    /// (a change to the buildings round it), not when it is first built.
    /// </summary>
    public int TileReuseZones
    {
        get => _tileStates.Capacity;
        set => _tileStates.Capacity = value;
    }

    /// <summary>
    /// The cache the worker loads zones from and saves built ones to.
    /// </summary>
    public NavMeshCache Cache { get; }

    /// <summary>
    /// Raised on the publishing worker after a zone goes live. On a server the two workers can report different zones concurrently.
    /// </summary>
    public event Action<NavZoneReady>? ZoneReady;

    /// <summary>
    /// Allows a stale shared stamp on initial loads. The refresh itself starts after the host has set up the world and ranked its zones.
    /// </summary>
    public void EnableBackgroundRebuild() => _refresh ??= new NavCacheRefresh(this, _queue, _cacheStamp);

    /// <summary>
    /// Queues a zone (once); the task completes when its mesh is published.
    /// </summary>
    public Task<NavZoneReady> Request(ZoneCoordinate zone) => Request(zone, NavDemand.Direct);

    /// <summary>
    /// Queues a zone on behalf of the specified demand source.
    /// </summary>
    internal Task<NavZoneReady> Request(ZoneCoordinate zone, NavDemand demand)
    {
        if (Walkability.World.Find(zone) is { } loaded)
            return Task.FromResult(new NavZoneReady(zone, NavMeshOrigin.Cache, 0, loaded.PolygonCount));

        return Enqueue(zone, demand);
    }

    /// <summary>
    /// Shares a single pending task across requests for the same zone, including a reload after a cache refresh.
    /// </summary>
    Task<NavZoneReady> Enqueue(ZoneCoordinate zone, NavDemand demand)
    {
        if (_pending.TryGetValue(zone, out var pending)) return pending.Task;

        var tcs = new ZoneLoad(demand);
        var existing = _pending.GetOrAdd(zone, tcs);
        if (ReferenceEquals(existing, tcs)) _queue.Add(zone);

        return existing.Task;
    }

    /// <summary>
    /// Where a zone not live yet is on its way (callable from any thread): the worker's step when it is on the zone, else queued while pending.
    /// </summary>
    public NavBuildStep StepOf(ZoneCoordinate zone)
    {
        var step = _queue.StepOf(zone);
        if (step != NavBuildStep.None) return step;

        return _pending.ContainsKey(zone) ? NavBuildStep.Queued : NavBuildStep.None;
    }

    /// <summary>
    /// Ranks the queued zones by where <paramref name="world"/>'s player characters stand and walk (<see cref="NavBuildQueue.Favour"/>).
    /// </summary>
    public void Favour(World world, float gameSpeed)
    {
        _queue.Favour(world, gameSpeed);
        if (world.Settings.Server is null) return;

        _occupiedWorker ??= StartWorker(occupiedOnly: true);
        _refresh?.Start();
        _loads.Report();
    }

    /// <summary>
    /// The zones those characters reach soon (<see cref="NavBuildQueue.Soon"/>).
    /// </summary>
    public IReadOnlyCollection<ZoneCoordinate> ReachedSoon => _queue.Soon;

    /// <summary>
    /// Whether a player is waiting for a queued or active zone load before they can move.
    /// </summary>
    public bool PlayersWaiting => _queue.PlayersWaiting(Walkability.World);

    /// <summary>
    /// Builds a zone again although its mesh is loaded (the buildings round it changed, <see cref="NavRuntimeBuildings"/>): the new mesh replaces the
    /// old one when it is published, which is when the task completes. A zone not loaded is not built (it is built with the overlay when it is asked
    /// for).
    /// </summary>
    public Task<NavZoneReady> Rebuild(ZoneCoordinate zone)
    {
        _rebuilds.AddOrUpdate(zone, 1, (_, n) => n + 1);

        // A queued or running build sees the bump and builds again after it publishes.
        if (Walkability.World.Find(zone) is null)
        {
            return _pending.TryGetValue(zone, out var queued)
                ? queued.Task
                : Task.FromCanceled<NavZoneReady>(new CancellationToken(true));
        }

        return Enqueue(zone, NavDemand.Rebuild);
    }

    /// <summary>
    /// <see cref="Rebuild"/> that gathers and builds the zone from scratch, not from its cache file (the debug menu's "Rebuild navmesh zone"); the
    /// task is cancelled when the zone is neither loaded nor pending.
    /// </summary>
    public Task<NavZoneReady> RebuildFresh(ZoneCoordinate zone)
    {
        if (Walkability.World.Find(zone) is null && !_pending.ContainsKey(zone))
            return Task.FromCanceled<NavZoneReady>(new CancellationToken(true));

        _fresh[zone] = 0;
        return Rebuild(zone);
    }

    /// <summary>
    /// Keeps the region of a loaded zone's pruned polygons that <paramref name="at"/> stands on, and what it reaches across the loaded borders, and
    /// publishes it: a walker on ground its zone's own seeds do not reach, whose way to a seed leads through a zone that is not loaded (a save loaded
    /// in the middle of a zone, docs/game/pathfinding.md "Zone borders"). A closed island that reaches no unloaded border (a roof parapet, wall top or
    /// rock) stays pruned so the walker snaps back onto the connected mesh instead of being trapped on it (#1891). Not cached: the cache holds the
    /// zone's own pruning. True when the kept set grew.
    /// </summary>
    public bool KeepAt(Vector3 at)
    {
        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        lock (_publishLock)
        {
            if (!_full.TryGetValue(zone, out var mesh) || !_live.TryGetValue(zone, out var kept) || Walkability.World.Find(zone) is null)
                return false;

            var grown = (bool[])kept.Clone();
            if (!SeedPruner.ExtendAcross(mesh, grown, [at], Settings)) return false;

            var trial = _solver.Fork();
            var changed = trial.Extend(_full, zone, grown);
            if (!ZoneKeptClosure.ReachesUnloadedBorder(_full, _live, trial.Keep, changed)) return false;

            (_standing.TryGetValue(zone, out var points) ? points : _standing[zone] = []).Add(at);
            _solver = trial;
            Walkability.SetWorld(Publish(Walkability.World, changed));
            return true;
        }
    }

    /// <summary>
    /// Returns <paramref name="world"/> with every zone of <paramref name="changed"/> whose kept set (<see cref="_solver"/>) differs from the one
    /// it was published with, or which it lacks, published again (<see cref="NavWorld.With"/> relinks its borders). Under <see cref="_publishLock"/>.
    /// </summary>
    NavWorld Publish(NavWorld world, HashSet<ZoneCoordinate> changed)
    {
        // In the order the zones were loaded: the order of the relinks sets the order of the links of a polygon at a zone corner.
        foreach (var zone in _full.Keys.Where(changed.Contains))
        {
            var keep = _solver.Keep[zone];
            if (_live.TryGetValue(zone, out var before) && before.AsSpan().SequenceEqual(keep) && world.Find(zone) is not null)
                continue;

            _live[zone] = keep;
            world = world.With(_full[zone].WithKept(keep).WithoutPruned());
        }

        return world;
    }

    /// <summary>
    /// Drops a zone's mesh from the loaded world (the cache file stays). A queued build of it is skipped and a running one is cached but not
    /// published; their task is cancelled.
    /// </summary>
    public void Unload(ZoneCoordinate zone) => Unload([zone]);

    /// <summary>
    /// Drops several zones at once: the world is published again once (the combined mesh is rebuilt on each publish, tens of milliseconds), not
    /// per zone, and its slots and links are renumbered once (<see cref="NavWorld.Without(IReadOnlyCollection{ZoneCoordinate})"/>).
    /// </summary>
    public void Unload(IReadOnlyCollection<ZoneCoordinate> zones)
    {
        var cancelled = new List<ZoneLoad>();
        lock (_publishLock)
        {
            var world = Walkability.World.Without(zones);
            bool published = false;
            foreach (var zone in zones)
            {
                published |= _full.Remove(zone);
                _live.Remove(zone);
                _standing.Remove(zone);
                _fresh.TryRemove(zone, out _);
                _tileStates.Remove(zone);
                if (_pending.TryRemove(zone, out var tcs)) cancelled.Add(tcs);
            }

            // Its neighbours' border regions toward it are kept again (a zone never published changed nothing).
            if (published) world = Publish(world, _solver.Update(_full, _standing, zones));

            Walkability.SetWorld(world);
        }

        foreach (var tcs in cancelled)
            tcs.TrySetCanceled();
    }

    /// <summary>
    /// Starts a background worker at normal priority like the tile threads (<see cref="NavBuildScheduler"/>).
    /// </summary>
    Thread StartWorker(bool occupiedOnly)
    {
        var worker = new Thread(() => Work(occupiedOnly))
        {
            Name = occupiedOnly ? "NavMeshOccupied" : "NavMeshBuilder",
            IsBackground = true
        };
        worker.Start();

        return worker;
    }

    /// <summary>
    /// A worker's private terrain window and gather state, with the shared collision cache and live building overlay.
    /// </summary>
    internal ZoneGeometryGatherer CreateGatherer() => new(_install, _db, _levels, _collisions, _runtime);

    /// <summary>
    /// After an atomic cache replacement, reload through the usual publish and repath flow only if the zone is still live.
    /// Holding the publish lock through enqueue lets an unload cancel the reload too.
    /// </summary>
    internal void ReloadIfLive(ZoneCoordinate zone)
    {
        lock (_publishLock)
        {
            if (_full.ContainsKey(zone)) _ = Enqueue(zone, NavDemand.Direct);
        }
    }

    /// <summary>
    /// Each worker owns its gatherer. A zone stays claimed through the cache write and publication even if unloaded and requested again.
    /// </summary>
    void Work(bool occupiedOnly)
    {
        Platform.LinuxAffinity.PinCurrentToBackground();
        using var gatherer = CreateGatherer();
        uint stamp = _cacheStamp.Value;
        while (_queue.Take(Walkability, occupiedOnly) is { } zone)
        {
            try
            {
                if (_pending.TryGetValue(zone, out var started)) ProcessZone(gatherer, stamp, zone, started);
            }
            finally
            {
                _queue.Finish(zone);
            }
        }
    }

    /// <summary>
    /// Loads <paramref name="zone"/> from cache or builds and caches it, publishes it under <see cref="_publishLock"/>, completes
    /// <paramref name="started"/> and queues a follow-up rebuild if its buildings changed mid-build.
    /// </summary>
    void ProcessZone(ZoneGeometryGatherer gatherer, uint stamp, ZoneCoordinate zone, ZoneLoad started)
    {
        var watch = Stopwatch.StartNew();

        try
        {
            int rebuildVersion = _rebuilds.GetValueOrDefault(zone);
            var (mesh, origin) = LoadOrBuild(gatherer, stamp, zone, started.Demand);

            if (PublishZone(gatherer, zone, started, mesh) is not { } polygons) return;

            var ready = new NavZoneReady(zone, origin, watch.Elapsed.TotalMilliseconds, polygons);
            started.TrySetResult(ready);
            ZoneReady?.Invoke(ready);

            // The buildings changed while this one was built: it may have missed it.
            if (_rebuilds.GetValueOrDefault(zone) != rebuildVersion) _ = Rebuild(zone);
        }
        catch (Exception e)
        {
            // Logged: the zone stays without a mesh, so its characters stand frozen (#1493 had nothing in its log).
            Console.Error.WriteLine($"nav       zone {zone.X}.{zone.Y} failed to build: {e.GetBaseException()}");
            if (_pending.TryRemove(new KeyValuePair<ZoneCoordinate, ZoneLoad>(zone, started)))
                started.TrySetException(e);
        }
    }

    /// <summary>
    /// Publishes one finished zone under the shared lock. Returns its polygon count, or null if the request was cancelled during the build.
    /// </summary>
    int? PublishZone(ZoneGeometryGatherer gatherer, ZoneCoordinate zone, ZoneLoad started, ZoneNavMesh mesh)
    {
        _queue.Enter(zone, NavBuildStep.Publishing);
        mesh.Terrain = gatherer.ZoneHeights(zone);

        lock (_publishLock)
        {
            // Unloaded (or replaced by a newer request) while it was built: discard so a stale world's mesh never completes the newer load.
            if (!_pending.TryGetValue(zone, out var current) || current != started) return null;

            // A new mesh is published even when its kept set equals the old one's (Publish skips an unchanged set).
            _full[zone] = mesh;
            _live.Remove(zone);

            // Neighbours whose kept regions changed with this zone (grown from its border, or no longer kept toward it) are published again.
            var world = Publish(Walkability.World, _solver.Update(_full, _standing, [zone]));
            int polygons = world.Find(zone)!.PolygonCount;
            Walkability.SetWorld(world);

            // Until the swap, another request must join this build, and a publication failure must still be able to fault its task.
            _pending.TryRemove(zone, out _);

            return polygons;
        }
    }

    /// <summary>
    /// The zone's mesh from the cache (not for a <see cref="RebuildFresh"/>), else gathered, built and saved to the cache, with where it came from;
    /// each step noted for <see cref="StepOf"/>.
    /// </summary>
    (ZoneNavMesh Mesh, NavMeshOrigin Origin) LoadOrBuild(ZoneGeometryGatherer gatherer, uint stamp, ZoneCoordinate zone, NavDemand demand)
    {
        uint hash = gatherer.BuildingHash(zone);
        bool fresh = _fresh.TryRemove(zone, out _);
        bool allowStale = _refresh is not null && !Walkability.World.Contains(zone);
        var result = NavCacheResult.Forced;
        var cached = fresh ? null : Cache.TryLoad(zone.X, zone.Y, hash, stamp, allowStale, out result);
        _loads.Record(demand, result);
        if (cached is not null) return (cached, NavMeshOrigin.Cache);

        _queue.Enter(zone, NavBuildStep.Gathering);
        var geometry = gatherer.Gather(zone, buildingHash: hash, serialFoliage: SerialBuild(zone));

        _queue.Enter(zone, NavBuildStep.Building);
        var mesh = BuildMesh(gatherer, geometry, zone);

        _queue.Enter(zone, NavBuildStep.Saving);
        try
        {
            Cache.Save(mesh, hash, stamp);
        }
        catch (IOException)
        {
            // A read-only or full disk only costs the next build.
        }

        return (mesh, NavMeshOrigin.Built);
    }

    /// <summary>
    /// The zone's mesh from its geometry, pruned by the zone's own seeds only, so the cached mesh does not depend on which neighbours were loaded
    /// (<see cref="ZoneKeptClosure"/> joins them). A zone that was rebuilt takes the tiles whose inputs did not change from its last build
    /// (<see cref="NavTileReuse"/>) and keeps its tiles for the next.
    /// </summary>
    ZoneNavMesh BuildMesh(ZoneGeometryGatherer gatherer, ZoneGeometry geometry, ZoneCoordinate zone)
    {
        var settings = BuildSettings(zone);
        if (_tileStates.Capacity == 0 || !_rebuilds.ContainsKey(zone))
            return NavMeshPipeline.BuildZone(gatherer, geometry, settings, out _);

        var reuse = new NavTileReuse { Previous = _tileStates.Get(zone) };
        var mesh = NavMeshPipeline.BuildZone(gatherer, geometry, settings, out _, reuse);
        if (reuse.Result is { } state) _tileStates.Put(zone, state);

        return mesh;
    }

    /// <summary>
    /// Stops the workers (waiting up to 30 s in total) and cancels the zones still pending.
    /// </summary>
    public void Dispose()
    {
        _queue.Close();
        _refresh?.Stop();
        var timeout = TimeSpan.FromSeconds(30);
        long start = Stopwatch.GetTimestamp();
        _worker.Join(timeout);

        var remaining = timeout - Stopwatch.GetElapsedTime(start);
        if (remaining > TimeSpan.Zero) _occupiedWorker?.Join(remaining);
        _refresh?.Join(timeout - Stopwatch.GetElapsedTime(start));
        if (_occupiedWorker is not null) _loads.Report(flush: true);

        foreach (var tcs in _pending.Values)
            tcs.TrySetCanceled();
    }
}
