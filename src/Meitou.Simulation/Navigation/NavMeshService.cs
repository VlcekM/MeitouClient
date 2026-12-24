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
/// a query sees the old world or the new one, and the simulation can see a zone appear in the middle of a tick. <see cref="Request"/> queues a zone;
/// a worker takes it from the cache (keyed by the zone's building hash and the settings) or gathers, builds, prunes and caches it. Several zones
/// queued together are built one after another, each using all cores, in the order the player's characters reach them (<see cref="NavBuildQueue"/>).
/// </summary>
internal sealed class NavMeshService : IDisposable
{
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
    readonly ConcurrentDictionary<ZoneCoordinate, TaskCompletionSource<NavZoneReady>> _pending = new();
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
    /// Set by <see cref="Dispose"/>: the worker stops at its next zone.
    /// </summary>
    volatile bool _disposed;
    /// <summary>
    /// The zone the worker is on and its step (null: between zones), replaced whole at each step; read by <see cref="StepOf"/> from other threads.
    /// </summary>
    volatile NavWork? _working;

    /// <summary>
    /// A zone the worker is on and the step it is at (<see cref="_working"/>).
    /// </summary>
    sealed record NavWork(ZoneCoordinate Zone, NavBuildStep Step);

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
        _worker = new Thread(() =>
        {
            Platform.LinuxAffinity.PinCurrentToBackground();
            Work();
        }) { Name = "NavMeshBuilder", IsBackground = true, Priority = ThreadPriority.Normal };
        _worker.Start();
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
    /// A loading screen covers the game (the host sets it): a zone's tiles are built on every core but one. Uncovered, on a quarter of them: the tile
    /// builds run on the shared pool at normal priority and allocate gigabytes a zone, and on every core they starved the simulation and the render
    /// thread for 100-200 ms frames.
    /// </summary>
    public bool Covered { get; set; } = true;

    /// <summary>
    /// <see cref="Settings"/> with a quarter of the cores while not <see cref="Covered"/> and the settings leave the thread count to the build.
    /// </summary>
    NavBuildSettings BuildSettings
    {
        get
        {
            if (Covered || Settings.Threads > 0) return Settings;

            return Settings with { Threads = Math.Max(1, Environment.ProcessorCount / 4) };
        }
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
    /// Raised on the worker thread after a zone's mesh was published.
    /// </summary>
    public event Action<NavZoneReady>? ZoneReady;

    /// <summary>
    /// Queues a zone (once); the task completes when its mesh is published.
    /// </summary>
    public Task<NavZoneReady> Request(ZoneCoordinate zone)
    {
        if (Walkability.World.Find(zone) is { } loaded)
            return Task.FromResult(new NavZoneReady(zone, NavMeshOrigin.Cache, 0, loaded.PolygonCount));

        var tcs = new TaskCompletionSource<NavZoneReady>(TaskCreationOptions.RunContinuationsAsynchronously);
        var existing = _pending.GetOrAdd(zone, tcs);
        if (ReferenceEquals(existing, tcs)) _queue.Add(zone);

        return existing.Task;
    }

    /// <summary>
    /// Where a zone not live yet is on its way (callable from any thread): the worker's step when it is on the zone, else queued while pending.
    /// </summary>
    public NavBuildStep StepOf(ZoneCoordinate zone)
    {
        if (_working is { } work && work.Zone == zone) return work.Step;

        return _pending.ContainsKey(zone) ? NavBuildStep.Queued : NavBuildStep.None;
    }

    /// <summary>
    /// Ranks the queued zones by where <paramref name="world"/>'s player characters stand and walk (<see cref="NavBuildQueue.Favour"/>).
    /// </summary>
    public void Favour(World world, float gameSpeed) => _queue.Favour(world, gameSpeed);

    /// <summary>
    /// The zones those characters reach soon (<see cref="NavBuildQueue.Soon"/>).
    /// </summary>
    public IReadOnlyCollection<ZoneCoordinate> ReachedSoon => _queue.Soon;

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

        var tcs = new TaskCompletionSource<NavZoneReady>(TaskCreationOptions.RunContinuationsAsynchronously);
        var existing = _pending.GetOrAdd(zone, tcs);
        if (ReferenceEquals(existing, tcs)) _queue.Add(zone);

        return existing.Task;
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

            var test = (bool[])kept.Clone();
            if (!SeedPruner.ExtendAcross(mesh, test, [at], Settings)) return false;

            var standing = WithStanding(zone, at);
            var trial = _solver.Fork();
            var changed = trial.Update(_full, standing, [zone]);
            if (!ZoneKeptClosure.ReachesUnloadedBorder(_full, _live, trial.Keep, changed)) return false;

            (_standing.TryGetValue(zone, out var points) ? points : _standing[zone] = []).Add(at);
            _solver = trial;
            Walkability.SetWorld(Publish(Walkability.World, changed));
            return true;
        }
    }

    /// <summary>
    /// A copy of <see cref="_standing"/> with <paramref name="at"/> added to <paramref name="zone"/>, for testing whether it reaches an unloaded
    /// border before committing it.
    /// </summary>
    Dictionary<ZoneCoordinate, List<Vector3>> WithStanding(ZoneCoordinate zone, Vector3 at)
    {
        var copy = new Dictionary<ZoneCoordinate, List<Vector3>>(_standing);
        copy[zone] = _standing.TryGetValue(zone, out var points) ? [.. points, at] : [at];
        return copy;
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
        var cancelled = new List<TaskCompletionSource<NavZoneReady>>();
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
    /// The worker loop: for each queued zone still pending, the cached mesh (not for a <see cref="RebuildFresh"/>) or a gathered and built one
    /// (saved to the cache), published under
    /// <see cref="_publishLock"/> with its neighbours' kept regions resolved again; queued again when a <see cref="Rebuild"/> came while it
    /// was built.
    /// </summary>
    void Work()
    {
        using var gatherer = new ZoneGeometryGatherer(_install, _db, _levels, _collisions, _runtime);
        uint settingsHash = NavMeshCache.SettingsHash(Settings) * 16777619 ^ NavMeshCache.ContentHash(_install, _db, _levels);
        try
        {
            while (_queue.Take(NavTilePool.Clear) is { } zone)
            {
                if (_disposed) break;

                // Unloaded while it waited, or published by an earlier entry.
                if (!_pending.TryGetValue(zone, out var started)) continue;

                ProcessZone(gatherer, settingsHash, zone, started);
                _working = null;
            }
        }
        finally
        {
            NavTilePool.Clear();
        }
    }

    /// <summary>
    /// Notes the step the worker has reached on <paramref name="zone"/> (<see cref="StepOf"/>).
    /// </summary>
    void Enter(ZoneCoordinate zone, NavBuildStep step) => _working = new NavWork(zone, step);

    /// <summary>
    /// Loads <paramref name="zone"/> from cache or builds and caches it, publishes it under <see cref="_publishLock"/>, completes
    /// <paramref name="started"/> and queues a follow-up rebuild if its buildings changed mid-build.
    /// </summary>
    void ProcessZone(ZoneGeometryGatherer gatherer, uint settingsHash, ZoneCoordinate zone, TaskCompletionSource<NavZoneReady> started)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            int rebuildVersion = _rebuilds.GetValueOrDefault(zone);
            var (mesh, origin) = LoadOrBuild(gatherer, settingsHash, zone);

            Enter(zone, NavBuildStep.Publishing);
            mesh.Terrain = gatherer.ZoneHeights(zone);
            int polygons;
            lock (_publishLock)
            {
                // Unloaded (or replaced by a newer request) while it was built: discard so a stale world's mesh never completes the newer load.
                if (!_pending.TryRemove(new KeyValuePair<ZoneCoordinate, TaskCompletionSource<NavZoneReady>>(zone, started))) return;

                // A new mesh is published even when its kept set equals the old one's (Publish skips an unchanged set).
                _full[zone] = mesh;
                _live.Remove(zone);

                // Neighbours whose kept regions changed with this zone (grown from its border, or no longer kept toward it) are published again.
                var world = Publish(Walkability.World, _solver.Update(_full, _standing, [zone]));
                polygons = world.Find(zone)!.PolygonCount;
                Walkability.SetWorld(world);
            }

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
            if (_pending.TryRemove(new KeyValuePair<ZoneCoordinate, TaskCompletionSource<NavZoneReady>>(zone, started)))
                started.TrySetException(e);
        }
    }

    /// <summary>
    /// The zone's mesh from the cache (not for a <see cref="RebuildFresh"/>), else gathered, built and saved to the cache, with where it came from;
    /// each step noted for <see cref="StepOf"/>.
    /// </summary>
    (ZoneNavMesh Mesh, NavMeshOrigin Origin) LoadOrBuild(ZoneGeometryGatherer gatherer, uint settingsHash, ZoneCoordinate zone)
    {
        Enter(zone, NavBuildStep.Reading);
        uint hash = gatherer.BuildingHash(zone);
        bool fresh = _fresh.TryRemove(zone, out _);
        var cached = fresh ? null : Cache.TryLoad(zone.X, zone.Y, hash, settingsHash);
        if (cached is not null) return (cached, NavMeshOrigin.Cache);

        Enter(zone, NavBuildStep.Gathering);
        var geometry = gatherer.Gather(zone, buildingHash: hash);

        Enter(zone, NavBuildStep.Building);
        var mesh = BuildMesh(gatherer, geometry, zone);

        Enter(zone, NavBuildStep.Saving);
        try
        {
            Cache.Save(mesh, hash, settingsHash);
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
        if (_tileStates.Capacity == 0 || !_rebuilds.ContainsKey(zone))
            return NavMeshPipeline.BuildZone(gatherer, geometry, BuildSettings, out _);

        var reuse = new NavTileReuse { Previous = _tileStates.Get(zone) };
        var mesh = NavMeshPipeline.BuildZone(gatherer, geometry, BuildSettings, out _, reuse);
        if (reuse.Result is { } state) _tileStates.Put(zone, state);

        return mesh;
    }

    /// <summary>
    /// Stops the worker (waiting up to 30 s for its zone) and cancels the zones still pending.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _queue.Close();
        _worker.Join(TimeSpan.FromSeconds(30));
        foreach (var tcs in _pending.Values)
            tcs.TrySetCanceled();
    }
}
