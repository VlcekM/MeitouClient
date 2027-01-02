using System.Numerics;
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
    /// <see cref="BuiltOver"/>, made when a building first asks.
    /// </summary>
    readonly Lazy<BuiltOverRocks> _builtOver;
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
    /// The game install the long-range grid's terrain is read from.
    /// </summary>
    readonly GameInstall _install;
    /// <summary>
    /// The simulation's terrain height, which the long-range grid falls back to off its window.
    /// </summary>
    readonly Func<float, float, float> _terrainHeight;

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
        this._install = install;
        this._terrainHeight = terrainHeight;
        _placementHeight = (x, z) => terrainHeight((float)x, (float)z);
        _footprints = new(() => new BuildingFootprints(install, db, levels));
        _builtOver = new(() => new BuiltOverRocks(install, db, levels, _footprints.Value));

        // The long-range grid reads every second heightmap sample (36 units) when it is first needed: the simulation's own grid is coarse far from
        // the start.
        Walkability = new NavmeshWalkability(
            terrainHeight,
            routeTerrain: ReadRouteTerrain,
            routeObstacles: () =>
                [.. _footprints.Value.Obstacles(levels.Buildings(), levels, _placementHeight),
                .. _footprints.Value.FeatureObstacles(_placementHeight)])
        {
            RouteGround = ReadRouteGround,
        };
        _routeGround = new RouteGround(() => TerrainHeightmap.PathOf(_install), () => Runtime.Terrain.Current, _terrainHeight)
        {
            Recovered = () => Walkability.Coarse.ForgetGround(),
        };
        _terrainSeen = TerrainEditLayer.Shared.Current;
        _mapsSeen = TerrainEditLayer.Shared.Maps;
        Runtime.Terrain.Publish(_terrainSeen);
        Runtime.Terrain.PublishMaps(_mapsSeen);
        _service = new NavMeshService(install, db, levels, Walkability, settings, cache, Runtime);
        Walkability.KeepStanding = _service.KeepAt;
        Walkability.DoorGeometry = new NavDoorGeometry(install, db);
    }

    /// <summary>
    /// Optional work allowed by the dedicated loop's last measurement.
    /// </summary>
    internal NavBackgroundBudget BackgroundBudget => _service.BackgroundBudget;

    /// <summary>
    /// The heightmap as the finely planned part of a route reads it.
    /// </summary>
    readonly RouteGround _routeGround;

    /// <summary>
    /// The walkability to hand to the simulation: the loaded zones' navmesh, the open-ground stand-in elsewhere and the long-range grid.
    /// </summary>
    public NavmeshWalkability Walkability { get; }

    /// <summary>
    /// Enables a dedicated server's gradual rebuilds before its first zone request.
    /// </summary>
    internal void EnableBackgroundRebuild() => _service.EnableBackgroundRebuild();

    /// <summary>
    /// How many zones keep their tiles for the next rebuild (<see cref="NavMeshService.TileReuseZones"/>; 0: none, the default): a server turns it on
    /// so that a change to the buildings builds only the tiles it reaches.
    /// </summary>
    public int TileReuseZones
    {
        get => _service.TileReuseZones;
        set => _service.TileReuseZones = value;
    }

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
    /// Requests a zone on behalf of the streamer's first caller, for server build accounting.
    /// </summary>
    internal Task<NavZoneReady> StreamZone(ZoneCoordinate zone, NavDemand demand) => _service.Request(zone, demand);

    /// <summary>
    /// Where a zone whose mesh is not live is on its way (<see cref="NavMeshService.StepOf"/>).
    /// </summary>
    internal NavBuildStep BuildStep(ZoneCoordinate zone) => _service.StepOf(zone);

    /// <summary>
    /// Whether players are waiting for missing meshes under them or at the edges of their paths.
    /// </summary>
    internal bool PlayersWaiting => _service.PlayersWaiting;

    /// <summary>
    /// Ranks missing meshes under player characters in <paramref name="world"/> first, then rebuilds of live meshes under them, then zones along
    /// their paths, then the rest by distance (<see cref="NavBuildQueue"/>). Call between ticks, with <see cref="NavmeshWalkability.GameSpeed"/>
    /// set.
    /// </summary>
    public void Favour(World world) => _service.Favour(world, Walkability.GameSpeed);

    /// <summary>
    /// The zones the player's characters reach soon along the paths they follow (<see cref="NavBuildQueue.Soon"/>), for the host to load, as of the
    /// last <see cref="Favour"/>.
    /// </summary>
    public IReadOnlyCollection<ZoneCoordinate> ReachedSoon => _service.ReachedSoon;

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
    /// The zones a server builds or loads ahead of need (<see cref="NavPrebakeZones"/>): reads the whole heightmap, so call it off the simulation
    /// thread. Empty for <see cref="NavPrebakeSet.None"/>.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> PrebakeZones(NavPrebakeSet set, int townRadius)
    {
        if (set == NavPrebakeSet.None) return [];

        var layer = new TerrainEditLayer();
        layer.Publish(Runtime.Terrain.Current);
        using var map = TerrainHeightmap.Open(TerrainHeightmap.PathOf(_install), layer);
        var land = NavPrebakeZones.LandZones(map);
        var townZones = _levels.Towns().Select(t => WorldLayout.ZoneOf(t.Position.X, t.Position.Z))
            .Concat(_levels.TownZones().Values.SelectMany(zones => zones));
        return NavPrebakeZones.Select(set, land, townZones, townRadius);
    }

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

    #endregion

    #region Terrain patches

    /// <summary>
    /// Heightmap samples past a changed patch whose zones are built again: the gather's margin (72 units) and the sample past it.
    /// </summary>
    const int TerrainReach = 6;

    /// <summary>
    /// Serialises <see cref="FollowTerrain"/>.
    /// </summary>
    readonly object _terrainGate = new();
    /// <summary>
    /// The game's terrain patches <see cref="FollowTerrain"/> last took up.
    /// </summary>
    TerrainPatches _terrainSeen;

    /// <summary>
    /// The game's map patches <see cref="FollowTerrain"/> last took up (docs/game/map-patches.md).
    /// </summary>
    GroundMaps _mapsSeen;

    /// <summary>
    /// Serialises the long-range grid's terrain reads and updates.
    /// </summary>
    readonly object _routeTerrainGate = new();
    /// <summary>
    /// The terrain patches the long-range grid stands on; null until its terrain is read (<see cref="ReadRouteTerrain"/>).
    /// </summary>
    TerrainPatches? _routePatches;

    /// <summary>
    /// Takes up the game's terrain patches now in force (<see cref="TerrainEditLayer.Shared"/>, docs/game/terrain-patches.md): the zones loaded under a
    /// changed patch are built again on the new ground, and the long-range grid there is worked out again in the background. Cheap when nothing
    /// changed; the host calls it every frame and before a load asks for its zones.
    /// </summary>
    public void FollowTerrain()
    {
        var layer = TerrainEditLayer.Shared;
        lock (_terrainGate)
        {
            if (ReferenceEquals(_terrainSeen, layer.Current) && ReferenceEquals(_mapsSeen, layer.Maps)) return;
        }

        var zones = new HashSet<ZoneCoordinate>();
        if (!TakeSharedTerrain(zones, out bool terrainChanged)) return;

        foreach (var zone in zones) RebuildZone(zone);
        if (terrainChanged) _ = Task.Run(UpdateRouteTerrain);
    }

    /// <summary>
    /// The zones whose gather reads a sample of <paramref name="rectangles"/> (heightmap samples, ends excluded).
    /// </summary>
    static IEnumerable<ZoneCoordinate> ZonesUnder(IEnumerable<(int Column0, int Row0, int Column1, int Row1)> rectangles)
    {
        var zones = new HashSet<ZoneCoordinate>();
        foreach (var (column0, row0, column1, row1) in rectangles)
        {
            int x0 = ZoneOfSample(column0 - TerrainReach - 1), x1 = ZoneOfSample(column1 - 1 + TerrainReach);
            int z0 = ZoneOfSample(row0 - TerrainReach - 1), z1 = ZoneOfSample(row1 - 1 + TerrainReach);
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++) zones.Add(new ZoneCoordinate(x, z));
            }
        }

        return zones;
    }

    /// <summary>
    /// The zone column or row of heightmap column or row <paramref name="sample"/>, clamped into the grid.
    /// </summary>
    static int ZoneOfSample(int sample) => Math.Clamp(sample / WorldLayout.SamplesPerZone, 0, WorldLayout.ZoneCount - 1);

    /// <summary>
    /// The long-range grid's terrain: the heightmap downsampled by 2 under the navmesh's terrain patches, read once, falling back to the simulation's
    /// terrain height off its window.
    /// </summary>
    Func<float, float, float> ReadRouteTerrain()
    {
        var layer = new TerrainEditLayer();
        lock (_routeTerrainGate)
        {
            _routePatches = Runtime.Terrain.Current;
            layer.Publish(_routePatches);
        }

        using var map = TerrainHeightmap.Open(TerrainHeightmap.PathOf(_install), layer);
        var raw = map.Downsample(2, out int size);
        var grid = new HeightWindow(0, 0, 2, size, size, raw);
        return (x, z) => grid.TryHeightAt(x, z, out float h) ? h : _terrainHeight(x, z);
    }

    /// <summary>
    /// The terrain between two corners (world X/Z) as <see cref="ReadRouteTerrain"/> has it, for the finely planned part of a route; the simulation's
    /// terrain height when the file cannot be read.
    /// </summary>
    Func<float, float, float> ReadRouteGround(Vector2 min, Vector2 max) => _routeGround.Read(min, max);

    /// <summary>
    /// Works the long-range grid out again where the navmesh's terrain patches changed since it last stood on them; nothing before its terrain is
    /// read, which reads them then.
    /// </summary>
    void UpdateRouteTerrain()
    {
        lock (_routeTerrainGate)
        {
            if (_routePatches is null) return;
        }

        // Waits for a build under way, outside the gate the build's terrain read takes.
        var coarse = Walkability.Coarse;
        coarse.Warm();
        lock (_routeTerrainGate)
        {
            if (_routePatches is not { } seen) return;

            var current = Runtime.Terrain.Current;
            var changed = current.ChangedSince(seen);
            if (changed.Count == 0) return;

            var layer = new TerrainEditLayer();
            layer.Publish(current);
            using var map = TerrainHeightmap.Open(TerrainHeightmap.PathOf(_install), layer);
            foreach (var rectangle in changed) UpdateRouteCells(coarse, map, rectangle);

            _routePatches = current;
        }
    }

    /// <summary>
    /// Works <paramref name="coarse"/>'s cells over heightmap <paramref name="rectangle"/> out again from <paramref name="map"/>.
    /// </summary>
    void UpdateRouteCells(CoarseRoute coarse, TerrainHeightmap map, (int Column0, int Row0, int Column1, int Row1) rectangle)
    {
        int reach = 2 * CoarseRoute.Cell / WorldLayout.SampleSpacing + 2;
        int column0 = Math.Max(0, (rectangle.Column0 - reach) & ~1), row0 = Math.Max(0, (rectangle.Row0 - reach) & ~1);
        int column1 = Math.Min(map.Size - 1, rectangle.Column1 + reach), row1 = Math.Min(map.Size - 1, rectangle.Row1 + reach);
        var window = map.ReadWindow(column0, row0, (column1 - column0) / 2 + 1, (row1 - row0) / 2 + 1, 2);

        var (minX, minZ) = WorldLayout.FromSample(rectangle.Column0, rectangle.Row0);
        var (maxX, maxZ) = WorldLayout.FromSample(rectangle.Column1, rectangle.Row1);
        coarse.TerrainChanged(new((float)minX, (float)minZ), new((float)maxX, (float)maxZ),
            (x, z) => window.TryHeightAt(x, z, out float h) ? h : _terrainHeight(x, z));
    }

    #endregion

    #region Runtime buildings

    /// <summary>
    /// Runs the player-route updates one at a time.
    /// </summary>
    readonly object _playerRouteGate = new();
    /// <summary>
    /// <see cref="LevelTownRange"/>'s value once read.
    /// </summary>
    float? _levelTownRange;

    /// <summary>
    /// The buildings the player placed, which every zone build sees (<see cref="AddRuntimeBuilding"/>).
    /// </summary>
    public NavRuntimeBuildings Runtime { get; } = new();

    /// <summary>
    /// The largest <c>no-foliage range</c> of the level's towns, read once (<see cref="PlayerFoliageTowns.LevelRange"/>).
    /// </summary>
    float LevelTownRange => _levelTownRange ??= FoliageWorld.ReadTowns(_db, _levels).Select(t => t.Range).DefaultIfEmpty(0).Max();

    /// <summary>
    /// A building the player placed (or finished) takes part in the navmesh from the next build of the zones it reaches; the zones loaded now are
    /// built again, and <see cref="ZoneReady"/> fires for each when it goes live. Unchanged placements are a no-op.
    /// </summary>
    public void AddRuntimeBuilding(BuildingPlacement placement)
    {
        if (!Runtime.TryAdd(placement, out var old)) return;

        var zones = NavRuntimeBuildings.ZonesReached(placement.Position);
        if (old is not null && old.Position != placement.Position)
            zones = zones.Union(NavRuntimeBuildings.ZonesReached(old.Position));

        foreach (var zone in zones)
            RebuildZone(zone);

        UpdatePlayerRoute();
    }

    /// <summary>
    /// Several buildings at once (<see cref="AddRuntimeBuilding"/>), with one rebuild of each loaded zone they reach; the task completes when all of
    /// those are live again (a tool's load that wants the save's buildings in before its first tick).
    /// </summary>
    public Task AddRuntimeBuildings(IReadOnlyCollection<BuildingPlacement> placements)
    {
        var zones = Runtime.Update([], placements, out bool changed);
        if (!changed) return Task.CompletedTask;

        var rebuilds = zones
            .Where(zone => Walkability.World.Find(zone) is not null)
            .Select(zone => (Task)_service.Rebuild(zone))
            .ToList();

        UpdatePlayerRoute();
        return Task.WhenAll(rebuilds);
    }

    /// <summary>
    /// Removes <paramref name="remove"/> and adds or updates <paramref name="add"/> in one snapshot swap, rebuilding each loaded zone affected once
    /// and updating the long-range route obstacles once. Unchanged placements are skipped.
    /// </summary>
    public void UpdateRuntimeBuildings(IReadOnlyCollection<string> remove, IReadOnlyCollection<BuildingPlacement> add)
    {
        if (remove.Count == 0 && add.Count == 0) return;

        var zones = Runtime.Update(remove, add, out bool changed);
        if (!changed) return;

        foreach (var zone in zones)
            RebuildZone(zone);

        UpdatePlayerRoute();
    }

    /// <summary>
    /// Captures the current runtime buildings, player foliage towns and shapes so a failed scene load can restore them.
    /// </summary>
    public NavRuntimeSnapshot CaptureRuntime() =>
        new(Runtime.All(), [.. Runtime.FoliageTowns.Towns], Runtime.Shapes.All());

    /// <summary>
    /// The zones whose mesh would change if the runtime buildings, player foliage towns, shapes and terrain patches were replaced by the given ones,
    /// without mutating <see cref="Runtime"/>.
    /// </summary>
    public HashSet<ZoneCoordinate> ChangedRuntimeZones(
        IReadOnlyCollection<BuildingPlacement> buildings,
        IReadOnlyList<FoliageTown> towns,
        IReadOnlyCollection<NavRuntimeShape> shapes,
        TerrainPatches terrain)
    {
        GroundMaps maps;
        lock (_terrainGate)
            maps = _mapsSeen;
        return ChangedRuntimeZones(buildings, towns, shapes, terrain, maps);
    }

    /// <summary>
    /// The zones whose mesh would change if the runtime buildings, player foliage towns, shapes, terrain patches and map patches were replaced by the
    /// given ones, without mutating <see cref="Runtime"/>.
    /// </summary>
    public HashSet<ZoneCoordinate> ChangedRuntimeZones(
        IReadOnlyCollection<BuildingPlacement> buildings,
        IReadOnlyList<FoliageTown> towns,
        IReadOnlyCollection<NavRuntimeShape> shapes,
        TerrainPatches terrain,
        GroundMaps maps)
    {
        var zones = Runtime.DiffZones(buildings);
        var changedTowns = PlayerFoliageTowns.Difference(Runtime.FoliageTowns.Towns, towns);
        if (changedTowns.Count > 0)
        {
            var probe = new PlayerFoliageTowns(towns, LevelTownRange);
            foreach (var town in changedTowns) zones.UnionWith(probe.ZonesOf(town));
        }

        zones.UnionWith(Runtime.Shapes.DiffZones(shapes));
        TerrainPatches seen;
        GroundMaps mapsSeen;
        lock (_terrainGate)
            (seen, mapsSeen) = (_terrainSeen, _mapsSeen);
        if (!ReferenceEquals(seen, terrain)) zones.UnionWith(ZonesUnder(terrain.ChangedSince(seen)));
        if (!ReferenceEquals(mapsSeen, maps))
        {
            zones.UnionWith(FoliageMapReach.ChangedSince(maps, mapsSeen));
            AddClearZones(zones, maps.Clear, mapsSeen.Clear);
        }

        return zones;
    }

    /// <summary>
    /// Adds every zone whose 3 x 3 neighbour ring touches a rectangle where <paramref name="now"/> differs from <paramref name="seen"/>.
    /// </summary>
    internal static void AddClearZones(HashSet<ZoneCoordinate> zones, MapPatches now, MapPatches seen)
    {
        if (ReferenceEquals(now, seen)) return;
        foreach (var r in now.ChangedSince(seen))
        {
            int x0 = Math.Max(0, r.Column0 - 1), x1 = Math.Min(WorldLayout.ZoneCount - 1, r.Column1);
            int z0 = Math.Max(0, r.Row0 - 1), z1 = Math.Min(WorldLayout.ZoneCount - 1, r.Row1);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++) zones.Add(new ZoneCoordinate(x, z));
        }
    }

    /// <summary>
    /// Atomically replaces the runtime buildings, player foliage towns, shapes and terrain patches (taking <see cref="TerrainEditLayer.Shared"/>),
    /// rebuilding each affected loaded zone at most once when <paramref name="rebuildLoaded"/> is true.
    /// </summary>
    public void ReplaceRuntime(
        IReadOnlyCollection<BuildingPlacement> buildings,
        IReadOnlyList<FoliageTown> towns,
        IReadOnlyCollection<NavRuntimeShape> shapes,
        bool rebuildLoaded = true)
    {
        var zones = Runtime.ReplaceAll(buildings, out bool buildingsChanged);
        var changedTowns = PlayerFoliageTowns.Difference(Runtime.FoliageTowns.Towns, towns);
        if (changedTowns.Count > 0)
        {
            var after = new PlayerFoliageTowns(towns, LevelTownRange);
            Runtime.SetFoliageTowns(after);
            foreach (var town in changedTowns) zones.UnionWith(after.ZonesOf(town));
        }

        zones.UnionWith(Runtime.Shapes.ReplaceAll(shapes));
        TakeSharedTerrain(zones, out bool terrainChanged);

        if (rebuildLoaded)
        {
            foreach (var zone in zones) RebuildZone(zone);
        }

        if (buildingsChanged) UpdatePlayerRoute();
        if (terrainChanged) _ = Task.Run(UpdateRouteTerrain);
    }

    /// <summary>
    /// Takes up <see cref="TerrainEditLayer.Shared"/>'s terrain and map patches into <see cref="NavRuntimeBuildings.Terrain"/> and adds the zones
    /// under changed terrain patches and those changed map patches reach (<see cref="FoliageMapReach"/>) to <paramref name="zones"/>; returns whether
    /// either changed, <paramref name="terrainChanged"/> whether the terrain patches did.
    /// </summary>
    bool TakeSharedTerrain(HashSet<ZoneCoordinate> zones, out bool terrainChanged)
    {
        var current = TerrainEditLayer.Shared.Current;
        var maps = TerrainEditLayer.Shared.Maps;
        TerrainPatches seen;
        GroundMaps mapsSeen;
        lock (_terrainGate)
        {
            (seen, mapsSeen) = (_terrainSeen, _mapsSeen);
            terrainChanged = !ReferenceEquals(seen, current);
            if (!terrainChanged && ReferenceEquals(mapsSeen, maps)) return false;

            (_terrainSeen, _mapsSeen) = (current, maps);
            Runtime.Terrain.Publish(current);
            Runtime.Terrain.PublishMaps(maps);
        }

        zones.UnionWith(ZonesUnder(current.ChangedSince(seen)));
        zones.UnionWith(FoliageMapReach.ChangedSince(maps, mapsSeen));
        if (!ReferenceEquals(maps.Clear, mapsSeen.Clear))
        {
            AddClearZones(zones, maps.Clear, mapsSeen.Clear);
            UpdatePlayerRoute();
        }
        return true;
    }

    /// <summary>
    /// Finds the rocks buildings stand in, which the host hands back with the player's towns (<see cref="SetPlayerTowns"/>).
    /// </summary>
    internal BuiltOverRocks BuiltOver => _builtOver.Value;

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
    /// The map features of <paramref name="zone"/> changed (the level editor): it and the zones round it, which a feature reaches into, are built
    /// again.
    /// </summary>
    public void FeaturesChanged(ZoneCoordinate zone)
    {
        for (int x = zone.X - 1; x <= zone.X + 1; x++)
            for (int y = zone.Y - 1; y <= zone.Y + 1; y++)
                if (new ZoneCoordinate(x, y) is { IsInsideGrid: true } near) RebuildZone(near);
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
    /// Gives the long-range grid the player's buildings and their gates now, on the pool (their footprints may need reading). Runs one at a time,
    /// each from the overlay as it is then, so the last one leaves the newest set.
    /// </summary>
    void UpdatePlayerRoute()
    {
        Task.Run(() =>
        {
            lock (_playerRouteGate)
            {
                var placed = Runtime.All();
                var footprints = _footprints.Value;
                var obstacles = footprints.Obstacles(placed, _levels, _placementHeight);
                Walkability.Coarse.SetPlayerObstacles(obstacles, footprints.Gateways(placed, _levels, _placementHeight));
            }
        });
    }

    #endregion

    #region Gates

    /// <summary>
    /// One gate labelling at a time.
    /// </summary>
    readonly object _labelGate = new();

    /// <summary>
    /// The connection tests of the labellings so far, taken again where the zones they read did not change (under <see cref="_labelGate"/>).
    /// </summary>
    readonly GateConnectionMemo _connections = new();

    /// <summary>
    /// A labelling that takes this many seconds or more is logged, with how many of its connection tests it had to search for.
    /// </summary>
    const double SlowLabellingSeconds = 1;

    /// <summary>
    /// The footprint radius the gate-code pass's connection tests keep clear: RACE <c>17-gamedata.quack</c>'s (Greenlander, the default race)
    /// <c>pathfind footprint radius</c>, as <c>FUN_1402ef4a0</c> reads it.
    /// </summary>
    float GateFootprint => _db.Find(CharacterGenerator.DefaultRaceId)?.GetFloat("pathfind footprint radius", GateCodeFlood.DefaultFootprint)
        ?? GateCodeFlood.DefaultFootprint;

    /// <summary>
    /// The gate codes of the meshes loaded now (<see cref="NavGateRegions"/>: the gate-code pass over the gates their zones hold). Slow (floods over
    /// the loaded navmesh, and a path search for each connection test a navmesh change reached since the last labelling,
    /// <see cref="GateConnectionMemo"/>): call it off the simulation thread. One labelling at a time.
    /// </summary>
    public NavGateRegions LabelGates() => LabelGates(null);

    /// <summary>
    /// A refresh with an optional server budget for its connection searches.
    /// </summary>
    internal NavGateRegions LabelGates(GateSearchPacer? pacer)
    {
        lock (_labelGate)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var regions = NavGateRegions.Label(Walkability.World, GateFootprint, _connections, pacer);
            if (watch.Elapsed.TotalSeconds >= SlowLabellingSeconds) LogSlowLabelling(regions, watch.Elapsed.TotalSeconds);

            return regions;
        }
    }

    /// <summary>
    /// Logs a labelling that took <paramref name="seconds"/>.
    /// </summary>
    void LogSlowLabelling(NavGateRegions regions, double seconds)
    {
        Console.WriteLine($"navmesh   gate labelling took {seconds:0.0} s: {regions.Gates.Count} gate(s), {_connections.Searched} of " +
            $"{_connections.Asked} connection tests searched with A* ({_connections.Capped} hit the limit), " +
            $"{_connections.PocketAnswers} answered by pockets");
    }

    #endregion

    /// <summary>
    /// Stops the zone builder.
    /// </summary>
    public void Dispose()
    {
        _service.Dispose();
        _routeGround.Dispose();
        if (_builtOver.IsValueCreated) _builtOver.Value.Dispose();
    }
}
