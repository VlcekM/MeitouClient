using System.Diagnostics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// Streams navmesh zones around active population and long routes, caches left zones (a server keeps them up to its zone budget,
/// <see cref="ServerNavBudget"/>), coalesces repath commands, logs the player's zones that stay unloaded (<see cref="ZoneStallLog"/>) and keeps
/// the simulation's gate region codes up to date (docs/simulation.md, docs/game/pathfinding.md "Gate codes").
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
    /// The server's zone budget; null in a single player's game and before the server's first <see cref="ServerNavStep"/>.
    /// </summary>
    ServerNavBudget? _budget;

    /// <summary>
    /// Logs the player's zones that stay unloaded and the characters frozen in them (<see cref="ZoneStallLog"/>).
    /// </summary>
    readonly ZoneStallLog _stalls = new();

    /// <summary>
    /// When the server last looked at its zone budget (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    long _lastBudgetLook;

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

        host.Nav.Walkability.GameSpeed = local.World.PhysicsSpeed;
        host.Nav.Favour(local.World);
        List<Task<NavZoneReady>>? pending = wait ? [] : null;
        LoadWantedZones(host.Nav, host.Population, now, pending);
        ServerNavStep(host.Nav);
        DropStaleZones(host.Nav, now);
        if (pending is { Count: > 0 }) Task.WaitAll([.. pending]);

        SendRepath(pending, now);
        _stalls.Look(local, host.Nav, host.Population, this, now);
    }

    /// <summary>
    /// Whether a zone's mesh is being dropped, so it is not asked for until that is done (<see cref="StartUnload"/>).
    /// </summary>
    internal bool Dropping(ZoneCoordinate zone) => _navUnloading.Contains(zone);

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
    /// Starts loading the population's zones, those a nest waits for (<see cref="PopulationSystem.LayoutZones"/>), those the walkers' long routes
    /// lead into (NavmeshWalkability.RouteZones) and those the player's characters reach soon (<see cref="NavSystem.ReachedSoon"/>), and marks them
    /// wanted now.
    /// </summary>
    void LoadWantedZones(NavSystem nav, PopulationSystem population, long now, List<Task<NavZoneReady>>? pending)
    {
        Want(population.ActiveZones, NavDemand.Active);
        Want(population.LayoutZones, NavDemand.Layout);
        Want(nav.Walkability.RouteZones(TimeSpan.FromSeconds(30)), NavDemand.Route);
        Want(nav.ReachedSoon, NavDemand.Ahead);

        void Want(IEnumerable<ZoneCoordinate> zones, NavDemand demand)
        {
            foreach (var zone in zones)
            {
                if (_navUnloading.Contains(zone)) continue;
                if (!NavZones.ContainsKey(zone))
                {
                    var load = nav.StreamZone(zone, demand);
                    pending?.Add(load);
                }

                NavZones[zone] = now;
            }
        }
    }

    /// <summary>
    /// Drops the zones unwanted for <see cref="NavCacheSeconds"/>, and the oldest left ones past <see cref="NavCacheZones"/>, once no other batch
    /// is being dropped; on a server those its zone budget picks instead (<see cref="DropOverBudget"/>: the cache's limits are for one player's
    /// game). A zone wanted this frame is never dropped, however many are wanted (#1646: Fast zone hopping with squads in several places
    /// asks for more than the cache holds, and dropping wanted zones left them unloaded, their characters dormant).
    /// </summary>
    void DropStaleZones(NavSystem nav, long now)
    {
        if (Server is not null)
        {
            DropOverBudget(nav, now);
            return;
        }

        var stale = NavZones.Where(e => Stopwatch.GetElapsedTime(e.Value, now).TotalSeconds > NavCacheSeconds).Select(e => e.Key).ToList();
        var cached = NavZones.Where(e => e.Value != now && !stale.Contains(e.Key)).OrderBy(e => e.Value).ToList();
        int overCache = cached.Count - NavCacheZones;
        if (overCache > 0) stale.AddRange(cached.Take(overCache).Select(e => e.Key));

        if (stale.Count == 0 || _navUnloading.Count > 0) return;

        StartUnload(stale, () => nav.UnloadZones(stale));
    }

    /// <summary>
    /// Takes <paramref name="zones"/> off <see cref="NavZones"/> and runs <paramref name="unload"/>, which drops them, on the pool. Until that
    /// is done they are in <see cref="_navUnloading"/> and not asked for: a load asked for meanwhile would find the mesh still there, and the drop
    /// would then take it away for good.
    /// </summary>
    void StartUnload(List<ZoneCoordinate> zones, Action unload)
    {
        foreach (var z in zones)
            NavZones.Remove(z);

        _navUnloading = [.. zones];
        _navUnload = Task.Run(unload);
    }

    /// <summary>
    /// A server's drop (docs/simulation.md "Navmesh on a server"): every <see cref="ServerNavBudget.CheckSeconds"/>, once no other batch is
    /// being dropped, the zones its budget picks (<see cref="ServerNavBudget.Stale"/>) are dropped in one batch. Only zones unwanted for
    /// <see cref="ServerNavBudget.UnwantedSeconds"/> are picked, so one the population has active or a route leads into
    /// (<see cref="LoadWantedZones"/>, run before this) never is, however far past the budget the wanted ones are (#1646).
    /// </summary>
    void DropOverBudget(NavSystem nav, long now)
    {
        if (_budget is not { Unlimited: false } budget || _navUnloading.Count > 0) return;
        if (Stopwatch.GetElapsedTime(_lastBudgetLook, now).TotalSeconds < ServerNavBudget.CheckSeconds) return;

        _lastBudgetLook = now;
        TrackLoadedZones(nav, now);
        var stale = budget.Stale(NavZones, now);
        if (stale.Count == 0) return;

        double longest = Stopwatch.GetElapsedTime(NavZones[stale[0]], now).TotalMinutes;
        double shortest = Stopwatch.GetElapsedTime(NavZones[stale[^1]], now).TotalMinutes;
        Console.WriteLine($"navmesh   dropping {stale.Count} of {NavZones.Count} zone(s), unwanted for {shortest:0} to {longest:0} min " +
            $"(budget {budget.Zones})");
        StartUnload(stale, () => DropTimed(nav, stale));
    }

    /// <summary>
    /// Enters the loaded zones nobody entered in <see cref="NavZones"/> (the pre-bake's, which no character wanted yet) as last wanted
    /// <paramref name="now"/>, so the budget counts every loaded zone and such a zone ages from when it was first seen here.
    /// </summary>
    void TrackLoadedZones(NavSystem nav, long now)
    {
        foreach (var zone in nav.Walkability.World.Zones)
            NavZones.TryAdd(zone, now);
    }

    /// <summary>
    /// Drops <paramref name="zones"/> and logs how long the one republish took (on the pool).
    /// </summary>
    static void DropTimed(NavSystem nav, List<ZoneCoordinate> zones)
    {
        var watch = Stopwatch.StartNew();
        nav.UnloadZones(zones);
        Console.WriteLine($"navmesh   dropped {zones.Count} zone(s) in {watch.ElapsedMilliseconds} ms, {nav.Walkability.World.ZoneCount} loaded");
    }

    /// <summary>
    /// The server's settings (<see cref="ServerScaling"/>); null in a single player's game, whose navmesh cache limits above apply.
    /// </summary>
    ServerScaling? Server => (host.Session as WorldSession)?.World.Settings.Server;

    /// <summary>
    /// On a server: the first time, works out the zone budget, has the builder keep rebuilt zones' tiles
    /// (<see cref="ServerScaling.NavTileReuseZones"/>) and starts the pre-bake; then keeps the pre-bake going up to the budget's low-water mark.
    /// Its zones are not entered in <see cref="NavZones"/> as they are asked for: a wanted one is asked for again by
    /// <see cref="LoadWantedZones"/> (harmless: the builder has one task a zone) and so is waited for like any other, and the loaded ones are
    /// entered at the budget's next look (<see cref="TrackLoadedZones"/>).
    /// </summary>
    void ServerNavStep(NavSystem nav)
    {
        if (Server is not { } server) return;

        _budget ??= ServerNavBudget.For(server);
        if (!_prebakeStarted)
        {
            _prebakeStarted = true;
            nav.TileReuseZones = server.NavTileReuseZones;
            _prebaker.Start(nav, server);
        }

        _prebaker.Step(nav, _budget.LowWater);
    }

    /// <summary>
    /// Sends the zones gone live as one <see cref="RepathCommand"/>, at most every <see cref="RepathCoalesceSeconds"/> unless waited for.
    /// </summary>
    void SendRepath(List<Task<NavZoneReady>>? pending, long now)
    {
        HashSet<ZoneCoordinate> zones;
        lock (_navReady)
        {
            // The event follows the task's completion, so zones waited for are added here.
            if (pending is not null)
            {
                foreach (var task in pending)
                    _navReady.Add(task.Result.Zone);
            }

            bool coalescing = pending is null && Stopwatch.GetElapsedTime(_lastRepath, now).TotalSeconds < RepathCoalesceSeconds;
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
    Task<(NavGateRegions Regions, double WaitSeconds)>? _gateLabelling;

    /// <summary>
    /// On a server, the seconds between the starts of two gate labellings at least (engine choice): a labelling floods the loaded meshes and
    /// searches again for the connection tests the navmesh changes reached (<see cref="GateConnectionMemo"/>) on a pool thread, and hundreds
    /// of zones are loaded there (docs/simulation.md "Server scaling").
    /// </summary>
    const double ServerRelabelSeconds = 10;

    /// <summary>
    /// When the last gate labelling started (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    long _lastLabelling;

    /// <summary>
    /// How long the last gate labelling took up to the frame that took its result, excluding deliberate breaks (seconds).
    /// </summary>
    double _labellingSeconds;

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
            _labellingSeconds = Stopwatch.GetElapsedTime(_lastLabelling).TotalSeconds;
            if (done.Status == TaskStatus.RanToCompletion)
            {
                _gateRegions = done.Result.Regions;
                _labellingSeconds -= done.Result.WaitSeconds;
                _gateRegionsFor = 0;
            }
            else
            {
                Console.Error.WriteLine($"nav       gate codes failed: {done.Exception?.GetBaseException().Message}");
            }

            _gateLabelling = null;
        }

        if (_relabelGates && _gateLabelling is null && RelabelDue(navSystem))
        {
            _relabelGates = false;
            _lastLabelling = Stopwatch.GetTimestamp();
            bool refresh = Server is not null && _gateRegions is not null;
            _gateLabelling = Task.Run(() => LabelGates(navSystem, refresh));
        }

        if (_gateRegions is { } regions && _gateRegionsFor != host.Session.Epoch)
        {
            _gateRegionsFor = host.Session.Epoch;
            host.Session.Enqueue(new GateRegionsCommand(regions) { Tick = host.Session.CommandTick });
        }
    }

    /// <summary>
    /// The first labels are needed immediately. Count a refresh's breaks against the gap before the next pass.
    /// </summary>
    static (NavGateRegions Regions, double WaitSeconds) LabelGates(NavSystem nav, bool refresh)
    {
        Platform.LinuxAffinity.PinCurrentToBackground();
        var pacer = refresh ? new GateSearchPacer(nav.BackgroundBudget) : null;
        var regions = nav.LabelGates(pacer);

        return (regions, pacer?.WaitSeconds ?? 0);
    }

    /// <summary>
    /// Whether a gate labelling may start now: at least twice the last labelling's duration after it started (and at least
    /// <see cref="ServerRelabelSeconds"/> on a server), so fast single-player passes stay immediate while slow passes never thrash back-to-back as
    /// zones stream in.
    /// </summary>
    bool RelabelDue(NavSystem nav)
    {
        double usual = Math.Max(Server is null ? 0 : ServerRelabelSeconds, 2 * _labellingSeconds);
        return Stopwatch.GetElapsedTime(_lastLabelling).TotalSeconds >= nav.BackgroundBudget.RelabelInterval(usual, _gateRegions is not null);
    }

    #endregion
}
