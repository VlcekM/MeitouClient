using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The navigation of a running game in one object, for the simulation host: the <see cref="Walkability"/> to hand to the simulation (replacing the
/// open-ground stand-in), the <see cref="Doors"/> table, and the zone load/unload calls that feed the background builder.
/// <para>Thread-safety: <see cref="Walkability"/> (<c>IsWalkable</c>, <c>GroundHeight</c>, <c>FindPath</c>) and <see cref="Doors"/> may be used from
/// any thread at any time; a zone's mesh appears in a path query when its build finishes (never half), until then the stand-in answers for that zone.
/// <see cref="LoadZone"/>, <see cref="LoadRing"/> and <see cref="UnloadZone"/> may be called from any thread and return at once.</para>
/// </summary>
public sealed class NavSystem : IDisposable
{
    #region Zones

    /// <summary>
    /// The background zone builder that feeds <see cref="Walkability"/>.
    /// </summary>
    readonly NavMeshService _service;

    /// <summary>
    /// Footprints for the long-range grid's obstacles, the level data's and the player's (one record cache for both).
    /// </summary>
    readonly Lazy<BuildingFootprints> _footprints;
    /// <summary>
    /// The level data the gates' records and the long-range grid's obstacles come from.
    /// </summary>
    readonly WorldLevelData _levels;
    /// <summary>
    /// The game data the gates' BUILDING records are looked up in.
    /// </summary>
    readonly GameDatabase _db;
    /// <summary>
    /// The terrain height for a placement that has no height of its own.
    /// </summary>
    readonly Func<double, double, float> _placementHeight;

    /// <summary>
    /// The navigation of a game over <paramref name="levels"/>: the walkability with the long-range grid built from <paramref name="terrainHeight"/>
    /// and the level data's footprints, and the zone builder (<paramref name="settings"/> null: the defaults, <paramref name="cache"/> null: the
    /// default cache folder).
    /// </summary>
    public NavSystem(
        GameInstall install,
        GameDatabase db,
        WorldLevelData levels,
        Func<float, float, float> terrainHeight,
        NavBuildSettings? settings = null,
        NavMeshCache? cache = null)
    {
        this._levels = levels;
        this._db = db;
        _placementHeight = (x, z) => terrainHeight((float)x, (float)z);
        _footprints = new(() => new BuildingFootprints(install, db, levels));

        // The long-range grid reads every second heightmap sample (36 units) when it is first needed: the simulation's own grid is coarse far from
        // the start.
        Walkability = new NavmeshWalkability(
            terrainHeight,
            routeTerrain: () => ReadRouteTerrain(install, terrainHeight),
            routeObstacles: () =>
                [.. _footprints.Value.Obstacles(levels.Buildings(), levels, _placementHeight),
                .. _footprints.Value.FeatureObstacles(_placementHeight)]);
        _service = new NavMeshService(install, db, levels, Walkability, settings, cache, Runtime);
        Walkability.KeepStanding = _service.KeepAt;
        Walkability.DoorGeometry = new NavDoorGeometry(install, db);
    }

    /// <summary>
    /// The walkability to hand to the simulation: the loaded zones' navmesh, the open-ground stand-in elsewhere and the long-range grid.
    /// </summary>
    public NavmeshWalkability Walkability { get; }

    /// <summary>
    /// A loading screen covers the game: zone builds take every core (<see cref="NavMeshService.Covered"/>).
    /// </summary>
    public bool Covered
    {
        get => _service.Covered;
        set => _service.Covered = value;
    }

    /// <summary>
    /// Open or close a door by its building's instance id: <c>Doors.Close(id)</c>. No rebuild; the next query sees it.
    /// </summary>
    public NavDoors Doors => Walkability.Doors;

    /// <summary>
    /// Raised on the builder thread when a zone's mesh went live.
    /// </summary>
    public event Action<NavZoneReady>? ZoneReady
    {
        add => _service.ZoneReady += value;
        remove => _service.ZoneReady -= value;
    }

    /// <summary>
    /// Asks for a zone's mesh (from the cache, else built); the task completes when it is live. Asking twice is harmless.
    /// </summary>
    public Task<NavZoneReady> LoadZone(ZoneCoordinate zone) => _service.Request(zone);

    /// <summary>
    /// Has the builder serve the asked-for zones in the order <paramref name="world"/>'s player characters reach them: those their paths enter,
    /// nearest along the path first, then the others by distance (<see cref="NavBuildQueue"/>). Call between ticks.
    /// </summary>
    public void Favour(World world) => _service.Favour(world);

    /// <summary>
    /// Asks for a zone and its neighbours within <paramref name="radius"/> (1 = the 3 × 3 ring around the player), nearest first.
    /// </summary>
    public void LoadRing(ZoneCoordinate centre, int radius = 1)
    {
        var zones = new List<ZoneCoordinate>();
        for (int dz = -radius; dz <= radius; dz++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                var z = new ZoneCoordinate(centre.X + dx, centre.Y + dz);
                if (z.IsInsideGrid) zones.Add(z);
            }
        }

        foreach (var z in zones.OrderBy(z => Math.Abs(z.X - centre.X) + Math.Abs(z.Y - centre.Y)))
            _ = _service.Request(z);
    }

    /// <summary>
    /// Drops a zone's mesh (its cache file stays). Paths already handed out stay valid as lists of points.
    /// </summary>
    public void UnloadZone(ZoneCoordinate zone) => _service.Unload(zone);

    /// <summary>
    /// Drops several zones' meshes with one republish of the world (callable off the main thread).
    /// </summary>
    public void UnloadZones(IReadOnlyCollection<ZoneCoordinate> zones) => _service.Unload(zones);

    /// <summary>
    /// Builds a zone again if its mesh is loaded or currently queued/building (a zone that is neither is built with the current buildings when it is
    /// asked for).
    /// </summary>
    public void RebuildZone(ZoneCoordinate zone) => _ = _service.Rebuild(zone);

    /// <summary>
    /// Builds a loaded (or pending) zone again from scratch, bypassing its cache file; the task completes when the new mesh is live and is cancelled
    /// for a zone that is neither.
    /// </summary>
    public Task<NavZoneReady> RebuildZoneFresh(ZoneCoordinate zone) => _service.RebuildFresh(zone);

    /// <summary>
    /// The long-range grid's terrain: the heightmap downsampled by 2, read once, falling back to <paramref name="terrainHeight"/> off its window.
    /// </summary>
    static Func<float, float, float> ReadRouteTerrain(GameInstall install, Func<float, float, float> terrainHeight)
    {
        using var map = TerrainHeightmap.Open(install);
        var raw = map.Downsample(2, out int size);
        var grid = new HeightWindow(0, 0, 2, size, size, raw);
        return (x, z) => grid.TryHeightAt(x, z, out float h) ? h : terrainHeight(x, z);
    }

    #endregion

    #region Runtime buildings

    /// <summary>
    /// The buildings the player placed, which every zone build sees (<see cref="AddRuntimeBuilding"/>).
    /// </summary>
    public NavRuntimeBuildings Runtime { get; } = new();

    /// <summary>
    /// Runs the player-route updates one at a time.
    /// </summary>
    readonly object _playerRouteGate = new();

    /// <summary>
    /// A building the player placed (or finished) takes part in the navmesh from the next build of the zones it reaches; the zones loaded now are
    /// built again, and <see cref="ZoneReady"/> fires for each when it goes live.
    /// </summary>
    public void AddRuntimeBuilding(BuildingPlacement placement)
    {
        Runtime.Add(placement);
        foreach (var zone in NavRuntimeBuildings.ZonesReached(placement.Position))
            RebuildZone(zone);

        UpdatePlayerRoute();
    }

    /// <summary>
    /// Several buildings at once (<see cref="AddRuntimeBuilding"/>), with one rebuild of each loaded zone they reach; the task completes when all of
    /// those are live again (a tool's load that wants the save's buildings in before its first tick).
    /// </summary>
    public Task AddRuntimeBuildings(IReadOnlyCollection<BuildingPlacement> placements)
    {
        foreach (var placement in placements) Runtime.Add(placement);
        var rebuilds = placements
            .SelectMany(p => NavRuntimeBuildings.ZonesReached(p.Position))
            .Distinct()
            .Where(zone => Walkability.World.Find(zone) is not null)
            .Select(zone => (Task)_service.Rebuild(zone))
            .ToList();

        UpdatePlayerRoute();
        return Task.WhenAll(rebuilds);
    }

    /// <summary>
    /// <see cref="LevelTownRange"/>'s value once read.
    /// </summary>
    float? _levelTownRange;

    /// <summary>
    /// The largest <c>no-foliage range</c> of the level's towns, read once (<see cref="PlayerFoliageTowns.LevelRange"/>).
    /// </summary>
    float LevelTownRange => _levelTownRange ??= FoliageWorld.ReadTowns(_db, _levels).Select(t => t.Range).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The player's towns now (founded, moved or gone ones differ from the last call): they keep <c>avoid towns</c> foliage away from the next
    /// build of the zones they reach, which are built again when loaded, as the original's live town list does at its next foliage placement.
    /// Call before the buildings of the same change are added.
    /// </summary>
    public void SetPlayerTowns(IReadOnlyList<FoliageTown> towns)
    {
        var before = Runtime.FoliageTowns;
        var changed = PlayerFoliageTowns.Difference(before.Towns, towns);
        if (changed.Count == 0) return;

        var after = new PlayerFoliageTowns(towns, LevelTownRange);
        Runtime.SetFoliageTowns(after);
        foreach (var zone in changed.SelectMany(after.ZonesOf).Distinct())
            RebuildZone(zone);
    }

    /// <summary>
    /// The level data's buildings changed near <paramref name="position"/> (the level editor placed or cleared one): the zones it reaches are built
    /// again from the level data as it is now.
    /// </summary>
    public void LevelChanged(System.Numerics.Vector3 position)
    {
        foreach (var zone in NavRuntimeBuildings.ZonesReached(position))
            RebuildZone(zone);
    }

    /// <summary>
    /// The building is gone (dismantled, cancelled, a world replaced): the zones it shaped are built again without it.
    /// </summary>
    public void RemoveRuntimeBuilding(string instanceId)
    {
        if (Runtime.Remove(instanceId) is not { } removed) return;

        foreach (var zone in NavRuntimeBuildings.ZonesReached(removed.Position))
            RebuildZone(zone);

        UpdatePlayerRoute();
    }

    /// <summary>
    /// A shape that is no game building (a parked carrier's open floor, <see cref="NavRuntimeShape"/>) takes part in the navmesh, replacing the one of its
    /// key: the zones it reaches (and those the replaced one reached) are built again. The long-range grid does not see it.
    /// </summary>
    public void AddRuntimeShape(NavRuntimeShape shape)
    {
        var old = Runtime.Shapes.Add(shape);
        var zones = NavRuntimeBuildings.ZonesReached(shape.Position);
        if (old is not null) zones = zones.Union(NavRuntimeBuildings.ZonesReached(old.Position));

        foreach (var zone in zones.ToList())
            RebuildZone(zone);
    }

    /// <summary>
    /// The shape of <paramref name="key"/> is gone: the zones it shaped are built again without it.
    /// </summary>
    public void RemoveRuntimeShape(string key)
    {
        if (Runtime.Shapes.Remove(key) is not { } removed) return;

        foreach (var zone in NavRuntimeBuildings.ZonesReached(removed.Position))
            RebuildZone(zone);
    }

    /// <summary>
    /// Gives the long-range grid the player's buildings now, on the pool (their footprints may need reading). Runs one at a time, each from the
    /// overlay as it is then, so the last one leaves the newest set.
    /// </summary>
    void UpdatePlayerRoute()
    {
        Task.Run(() =>
        {
            lock (_playerRouteGate)
                Walkability.Coarse.SetPlayerObstacles(_footprints.Value.Obstacles(Runtime.All(), _levels, _placementHeight));
        });
    }

    #endregion

    #region Gates

    /// <summary>
    /// One gate labelling at a time.
    /// </summary>
    readonly object _labelGate = new();

    /// <summary>
    /// The footprint radius the gate-code pass's connection tests keep clear: RACE <c>17-gamedata.quack</c>'s (Greenlander, the default race)
    /// <c>pathfind footprint radius</c>, as <c>FUN_1402ef4a0</c> reads it.
    /// </summary>
    float GateFootprint => _db.Find(CharacterGenerator.DefaultRaceId)?.GetFloat("pathfind footprint radius", GateCodeFlood.DefaultFootprint)
        ?? GateCodeFlood.DefaultFootprint;

    /// <summary>
    /// The gate codes of the meshes loaded now (<see cref="NavGateRegions"/>: the gate-code pass over the gates their zones hold). Slow (floods over
    /// the loaded navmesh): call it off the simulation thread. One labelling at a time.
    /// </summary>
    public NavGateRegions LabelGates()
    {
        lock (_labelGate)
        {
            return NavGateRegions.Label(Walkability.World, GateFootprint);
        }
    }

    #endregion

    /// <summary>
    /// Stops the zone builder.
    /// </summary>
    public void Dispose() => _service.Dispose();
}
