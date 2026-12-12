using System.Diagnostics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// Streams navmesh zones around active population and long routes, caches left zones, coalesces repath commands and keeps the simulation's gate
/// region codes up to date (docs/simulation.md, docs/game/pathfinding.md "Gate codes").
/// </summary>
sealed class NavStreamer(GameHost host)
{
    #region Nav streaming

    /// <summary>
    /// Seconds between <see cref="RepathCommand"/>s at least: zones go live in runs along a long walk, and are sent together (engine choice).
    /// </summary>
    const double RepathCoalesceSeconds = 1;

    // Meitou's asset cache (engine choice): a left zone's mesh stays NavCacheSeconds, at most NavCacheZones zones, the oldest dropped first, so a
    // return within two minutes rebuilds nothing.
    /// <summary>
    /// The seconds a left zone's mesh stays.
    /// </summary>
    const double NavCacheSeconds = 120;

    /// <summary>
    /// At most this many left zones' meshes stay cached.
    /// </summary>
    const int NavCacheZones = 60;

    /// <summary>
    /// Zones whose mesh went live since the last <see cref="RepathCommand"/> (filled on the nav thread, under its own lock).
    /// </summary>
    readonly HashSet<ZoneCoordinate> _navReady = [];

    /// <summary>
    /// When the last <see cref="RepathCommand"/> was sent (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    long _lastRepath;

    /// <summary>
    /// The task dropping a batch of stale zones on the pool.
    /// </summary>
    Task _navUnload = Task.CompletedTask;

    /// <summary>
    /// The zones being dropped on the pool.
    /// </summary>
    HashSet<ZoneCoordinate> _navUnloading = [];

    /// <summary>
    /// The loaded zones and when each was last wanted (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    internal readonly Dictionary<ZoneCoordinate, long> NavZones = [];

    /// <summary>
    /// The server's navmesh pre-bake (<see cref="NavPrebaker"/>).
    /// </summary>
    readonly NavPrebaker _prebaker = new();

    /// <summary>
    /// Whether the pre-bake was started for this server.
    /// </summary>
    bool _prebakeStarted;

    /// <summary>
    /// Records a zone whose navmesh just went live (called from the nav thread).
    /// </summary>
    internal void NoteZoneReady(ZoneCoordinate zone)
    {
        lock (_navReady)
            _navReady.Add(zone);
    }

    /// <summary>
    /// Waits for the zones being dropped (a load right after must not be undone by it).
    /// </summary>
    internal void FinishNavUnload()
    {
        if (_navUnloading.Count == 0) return;

        _navUnload.Wait();
        _navUnloading = [];
        _relabelGates = true;
    }

    /// <summary>
    /// Keeps the navmesh on the zones the population has active (built on the nav thread in the order the player's characters reach them, cached),
    /// drops the ones idle too long, and has the characters whose way leads through a zone whose mesh arrived ask for their paths again (their first
    /// path may have crossed a building), at most every <see cref="RepathCoalesceSeconds"/>.
    /// </summary>
    internal void UpdateNav(bool wait = false)
    {
        if (host.Nav is null) return;
        if (host.Session is not WorldSession local)
        {
            UpdateReplicaNav(host.Nav);
            return;
        }

        if (host.Population is null) return;
        if (!wait && host.Transitions.ActiveSceneLoad is not null) return;   // scene loads stage and await their own zones without pulling the old world's back in

        host.Nav.FollowTerrain();
        UpdateGateRegions(host.Nav);
        long now = Stopwatch.GetTimestamp();

        // Dropping zones republishes the whole mesh (tens of ms): it runs on the pool, one batch at a time, and a zone being dropped is loaded again
        // once that is done.
        if (_navUnloading.Count > 0 && _navUnload.IsCompleted)
        {
            _navUnloading = [];
            _relabelGates = true;
        }
        if (wait) FinishNavUnload();

        host.Nav.Favour(local.World);
        host.Nav.Walkability.GameSpeed = local.World.PhysicsSpeed;
        var pending = LoadWantedZones(host.Nav, host.Population, now);
        ServerNavStep(host.Nav);
        DropStaleZones(host.Nav, now);
        if (wait) Task.WaitAll([.. pending]);

        SendRepath(pending, wait, now);
    }

    /// <summary>
    /// A replica's navmesh: the zones round the camera's target and the seat's characters, for the picks and the formation preview (the server's world
    /// has its own mesh for the characters' paths). Left zones are dropped as in a single player's game.
    /// </summary>
    void UpdateReplicaNav(NavSystem nav)
    {
        nav.FollowTerrain();
        long now = Stopwatch.GetTimestamp();
        var wanted = new HashSet<ZoneCoordinate>();
        ZoneActivation.AddZonesAround(host.Camera.Target, 0, wanted);
        foreach (var c in host.Session.CurrentSnapshot.Characters.Where(c => c.IsPlayer).Take(ReplicaNavCharacters))
            ZoneActivation.AddZonesAround(c.Position, 0, wanted);

        foreach (var z in wanted)
        {
            if (_navUnloading.Contains(z)) continue;
            if (!NavZones.ContainsKey(z)) _ = nav.LoadZone(z);

            NavZones[z] = now;
        }

        if (_navUnloading.Count > 0 && _navUnload.IsCompleted) _navUnloading = [];

        DropStaleZones(nav, now);
    }

    /// <summary>
    /// At most this many of the seat's characters keep their zones loaded on a replica.
    /// </summary>
    const int ReplicaNavCharacters = 12;

    /// <summary>
    /// Starts loading the population's zones and those the walkers' long routes lead into (NavmeshWalkability.RouteZones), and marks them wanted now.
    /// </summary>
    List<Task<NavZoneReady>> LoadWantedZones(NavSystem nav, PopulationSystem population, long now)
    {
        var pending = new List<Task<NavZoneReady>>();
        foreach (var z in population.ActiveZones.Concat(nav.Walkability.RouteZones(TimeSpan.FromSeconds(30))))
        {
            if (_navUnloading.Contains(z)) continue;
            if (!NavZones.ContainsKey(z)) pending.Add(nav.LoadZone(z));

            NavZones[z] = now;
        }

        return pending;
    }

    /// <summary>
    /// Drops the zones unwanted for <see cref="NavCacheSeconds"/>, and the oldest left ones past <see cref="NavCacheZones"/>, once no other batch
    /// is being dropped; none on a server (<see cref="Server"/>: a zone loaded stays, as the cache's limits are for one player's game). A zone wanted this frame is never dropped, however many are wanted (#1646: Fast zone hopping with squads in several places
    /// asks for more than the cache holds, and dropping wanted zones left them unloaded, their characters dormant).
    /// </summary>
    void DropStaleZones(NavSystem nav, long now)
    {
        if (Server is not null) return;   // a server's zones stay loaded: pinned, whatever set is wanted

        var stale = NavZones.Where(e => Stopwatch.GetElapsedTime(e.Value, now).TotalSeconds > NavCacheSeconds).Select(e => e.Key).ToList();
        var cached = NavZones.Where(e => e.Value != now && !stale.Contains(e.Key)).OrderBy(e => e.Value).ToList();
        int overCache = cached.Count - NavCacheZones;
        if (overCache > 0) stale.AddRange(cached.Take(overCache).Select(e => e.Key));

        if (stale.Count == 0 || _navUnloading.Count > 0) return;

        foreach (var z in stale)
            NavZones.Remove(z);
        _navUnloading = [.. stale];
        _navUnload = Task.Run(() => nav.UnloadZones(stale));
    }

    /// <summary>
    /// The server's settings (<see cref="ServerScaling"/>); null in a single player's game, whose navmesh cache limits above apply.
    /// </summary>
    ServerScaling? Server => (host.Session as WorldSession)?.World.Settings.Server;

    /// <summary>
    /// On a server: the first time, has the builder keep rebuilt zones' tiles (<see cref="ServerScaling.NavTileReuseZones"/>) and starts the
    /// pre-bake; then keeps the pre-bake going. Its zones are not entered in <see cref="NavZones"/>: a wanted one is asked for again by
    /// <see cref="LoadWantedZones"/> (harmless: the builder has one task a zone) and so is waited for like any other.
    /// </summary>
    void ServerNavStep(NavSystem nav)
    {
        if (Server is not { } server) return;

        if (!_prebakeStarted)
        {
            _prebakeStarted = true;
            nav.TileReuseZones = server.NavTileReuseZones;
            _prebaker.Start(nav, server);
        }

        _prebaker.Step(nav);
    }

    /// <summary>
    /// Sends the zones gone live as one <see cref="RepathCommand"/>, at most every <see cref="RepathCoalesceSeconds"/> unless waited for.
    /// </summary>
    void SendRepath(List<Task<NavZoneReady>> pending, bool wait, long now)
    {
        HashSet<ZoneCoordinate> zones;
        lock (_navReady)
        {
            // The event follows the task's completion, so zones waited for are added here.
            if (wait)
            {
                foreach (var task in pending)
                    _navReady.Add(task.Result.Zone);
            }

            bool coalescing = !wait && Stopwatch.GetElapsedTime(_lastRepath, now).TotalSeconds < RepathCoalesceSeconds;
            if (_navReady.Count == 0 || coalescing) return;

            zones = [.. _navReady];
            _navReady.Clear();
        }

        _lastRepath = now;
        _relabelGates = true;
        host.Session.Enqueue(new RepathCommand { Tick = host.Session.CommandTick, Zones = zones });
    }

    #endregion

    #region Gate codes

    /// <summary>
    /// The navmesh changed since the gate codes were made (a zone went live or was dropped).
    /// </summary>
    bool _relabelGates;

    /// <summary>
    /// The labelling running on the pool; null when none.
    /// </summary>
    Task<NavGateRegions>? _gateLabelling;

    /// <summary>
    /// On a server, the seconds between the starts of two gate labellings at least (engine choice): a labelling floods every loaded mesh, about
    /// 2 ms a loaded zone on a pool thread, and the whole continent is loaded there (docs/simulation.md "Server scaling").
    /// </summary>
    const double ServerRelabelSeconds = 10;

    /// <summary>
    /// When the last gate labelling started (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    long _lastLabelling;

    /// <summary>
    /// The last gate codes made; null before the first.
    /// </summary>
    NavGateRegions? _gateRegions;

    /// <summary>
    /// The epoch of the world <see cref="_gateRegions"/> was last handed to: a new world is handed them again.
    /// </summary>
    long _gateRegionsFor;

    /// <summary>
    /// Keeps the simulation's gate codes (docs/game/pathfinding.md "Gate codes") up to date: labels the loaded meshes on the pool after they changed,
    /// one labelling at a time, and hands each result to the world (again to a new world) as a <see cref="GateRegionsCommand"/>.
    /// </summary>
    void UpdateGateRegions(NavSystem navSystem)
    {
        if (_gateLabelling is { IsCompleted: true } done)
        {
            if (done.Status == TaskStatus.RanToCompletion)
            {
                _gateRegions = done.Result;
                _gateRegionsFor = 0;
            }
            else
            {
                Console.Error.WriteLine($"nav       gate codes failed: {done.Exception?.GetBaseException().Message}");
            }

            _gateLabelling = null;
        }

        if (_relabelGates && _gateLabelling is null && RelabelDue())
        {
            _relabelGates = false;
            _lastLabelling = Stopwatch.GetTimestamp();
            _gateLabelling = Task.Run(navSystem.LabelGates);
        }

        if (_gateRegions is { } regions && _gateRegionsFor != host.Session.Epoch)
        {
            _gateRegionsFor = host.Session.Epoch;
            host.Session.Enqueue(new GateRegionsCommand(regions) { Tick = host.Session.CommandTick });
        }
    }

    /// <summary>
    /// Whether a gate labelling may start now: always in a single player's game, on a server <see cref="ServerRelabelSeconds"/> after the last.
    /// </summary>
    bool RelabelDue() => Server is null || Stopwatch.GetElapsedTime(_lastLabelling).TotalSeconds >= ServerRelabelSeconds;

    #endregion
}
