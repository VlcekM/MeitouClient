using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// What <see cref="WorldObjects.BuildZone"/> made of one zone.
/// </summary>
sealed class ZoneObjects
{
    /// <summary>
    /// The zone laid out.
    /// </summary>
    public required ZoneCoordinate Zone { get; init; }

    /// <summary>
    /// Building parts and map features.
    /// </summary>
    public List<PlacedMesh> Items { get; } = [];

    /// <summary>
    /// Distant meshes of buildings in towns that have no baked distant town mesh (<see cref="PlacedKind.BuildingDistant"/>).
    /// </summary>
    public List<PlacedMesh> Stand { get; } = [];

    /// <summary>
    /// The indoor volumes of the zone's buildings that have an <c>interior mask</c> (docs/formats/zones.md, "Interior view").
    /// </summary>
    public List<InteriorVolume> Interiors { get; } = [];

    /// <summary>
    /// The hulls of gateway buildings: hit by the audio's indoor ray like any interior mask, but no room (<see cref="InteriorVolume.IsGateway"/>).
    /// </summary>
    public List<InteriorVolume> GateHulls { get; } = [];

    /// <summary>
    /// The volumes of the zone's destroyed buildings, floors on their destroyed collision: no room (no interior view), only the building a build
    /// ghost stands in (the original finds that by the interior trigger whatever the building's state, docs/game/buildings-production.md
    /// "Building in a building").
    /// </summary>
    public List<InteriorVolume> Ruins { get; } = [];
}

/// <summary>
/// The buildings (zone files) and map features (<c>features.dat</c>) of the whole world, ready to be laid out one zone at a time
/// (<see cref="BuildZone"/>, safe to call from worker threads) as the camera moves, and the towns that have a baked distant mesh.
/// </summary>
sealed class WorldObjects : IDisposable
{
    /// <summary>
    /// The game data the placements' records come from.
    /// </summary>
    public required GameDatabase Database { get; init; }

    /// <summary>
    /// The install the heightmap, interior collisions and records' files are read from.
    /// </summary>
    public required GameInstall Install { get; init; }

    /// <summary>
    /// The level data: the zones' buildings and their states.
    /// </summary>
    public required WorldLevelData Levels { get; init; }

    /// <summary>
    /// Which town each building belongs to.
    /// </summary>
    public required BuildingTowns Towns { get; init; }

    /// <summary>
    /// The world's map features (<c>features.dat</c>) by zone.
    /// </summary>
    public required MapFeatureFile Features { get; init; }

    /// <summary>
    /// Building layouts of <c>interiors.level</c>; the exterior ones (signs, banners) are drawn (docs/formats/zones.md, "Building layouts").
    /// </summary>
    public required BuildingLayouts Layouts { get; init; }

    /// <summary>
    /// Towns with a baked distant mesh (docs/formats/zones.md, "Distant towns").
    /// </summary>
    public required List<DistantTown> DistantTowns { get; init; }

    /// <summary>
    /// The instance ids of the towns with a baked distant mesh: their buildings get no distant stand-ins.
    /// </summary>
    readonly HashSet<string> _bakedTowns = new(StringComparer.Ordinal);

    /// <summary>
    /// The level data's buildings by zone.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, List<BuildingPlacement>> _buildingsByZone = [];

    /// <summary>
    /// Staged placements by zone (the Meitou title's staging); null in play: the zones are laid out from the level data.
    /// </summary>
    Dictionary<ZoneCoordinate, ZoneObjects>? _staged;

    /// <summary>
    /// A terrain heightmap per worker thread, for the placements' heights (null once disposed or when staged).
    /// </summary>
    ThreadLocal<TerrainHeightmap>? _heights;

    /// <summary>
    /// The interior collision meshes the buildings' indoor volumes are made from (null when staged).
    /// </summary>
    InteriorCollisions? _interiorCollisions;

    /// <summary>
    /// Totals over the zones laid out so far, for the log line: buildings, those without a record, at their state's world Y, destroyed, foliage
    /// resources and others without meshes, map features, distant stand-ins, exterior layouts, their objects and layout names not found.
    /// </summary>
    int _buildings, _missing, _fromState, _destroyed, _foliage, _empty, _features, _stand, _layouts, _layoutObjects, _layoutsNotFound;

    /// <summary>
    /// Zones that have placed buildings or features.
    /// </summary>
    public IEnumerable<ZoneCoordinate> PopulatedZones => _staged?.Keys ?? _buildingsByZone.Keys.Concat(
        Features.Zones.Select((l, i) => (l, i)).Where(t => t.l.Count > 0).Select(t => MapFeatureFile.ZoneOf(t.i))).Distinct();

    /// <summary>
    /// Renderer-only placements, with no changes to the world's records or simulation.
    /// </summary>
    public static WorldObjects Stage(GameInstall install, GameDatabase database, IEnumerable<PlacedMesh> meshes)
    {
        var levels = new WorldLevelData();
        var result = new WorldObjects
        {
            Install = install,
            Database = database,
            Levels = levels,
            Towns = new(database, levels),
            Features = new(),
            Layouts = new(database, null),
            DistantTowns = [],
            _staged = [],
        };
        foreach (var mesh in meshes)
        {
            var zone = WorldLayout.ZoneOf(mesh.Transform.M41, mesh.Transform.M43);
            if (!result._staged.TryGetValue(zone, out var group)) result._staged[zone] = group = new() { Zone = zone };
            group.Items.Add(mesh);
        }
        return result;
    }

    /// <summary>
    /// Reads the world's placement data once. The region arguments are not used: objects are laid out per zone around the camera
    /// by <see cref="BuildZone"/>.
    /// </summary>
    public static WorldObjects Load(GameInstall install, GameDatabase db, TerrainHeightmap map, double x0, double z0, double x1, double z1) =>
        Load(install, db, null);

    /// <summary>
    /// Uses the new game's placements with interiors when available. Swaps and ruins modify this scene's own copy.
    /// </summary>
    internal static WorldObjects Load(GameInstall install, GameDatabase db, WorldLevelData? levels)
    {
        var watch = Stopwatch.StartNew();
        levels ??= WorldLevelData.Load(install, includeInteriors: true);
        WorldFrame.LogIssues("world levels", levels.Problems());

        var objects = new WorldObjects
        {
            Database = db,
            Install = install,
            Levels = levels,
            Towns = new BuildingTowns(db, levels),
            Features = MapFeatureFile.Shared(install),
            Layouts = new BuildingLayouts(db, levels.Interiors),
            DistantTowns = Meitou.Data.World.DistantTowns.Find(install, db, levels),
        };

        // The factions' building swaps, once, for every consumer of the placements and of their layouts' furniture.
        int swapped = levels.ApplyBuildingSwaps(db, objects.Layouts);
        if (swapped > 0) Console.WriteLine($"world     {swapped} building(s) replaced or skipped by the factions' swaps");
        foreach (var t in objects.DistantTowns) objects._bakedTowns.Add(t.InstanceId);
        int ruins = ResidentRuins.Apply(db, levels, objects.Layouts);
        foreach (var b in levels.Buildings())
        {
            if (!objects._buildingsByZone.TryGetValue(b.Zone, out var list)) objects._buildingsByZone[b.Zone] = list = [];
            list.Add(b);
        }
        objects._interiorCollisions = new InteriorCollisions(install);
        objects._heights = new ThreadLocal<TerrainHeightmap>(() => TerrainHeightmap.Open(install), trackAllValues: true);
        int buildings = objects._buildingsByZone.Values.Sum(l => l.Count);
        int features = objects.Features.All().Count();
        int zones = objects.PopulatedZones.Count();
        Console.WriteLine($"objects   {buildings} placed buildings and {features} map features in {zones} zones, " +
            $"{objects.DistantTowns.Count} towns with a distant mesh, {objects.Layouts.Count} building layouts, " +
            $"{ruins} ruined by their residents ({watch.ElapsedMilliseconds} ms)");
        return objects;
    }

    // ---- runtime placements (buildings the player placed: docs/simulation.md "Buildings", host seam) ----

    /// <summary>
    /// Guards the runtime placements.
    /// </summary>
    readonly object _runtimeLock = new();

    /// <summary>
    /// The runtime placements by placement key.
    /// </summary>
    readonly Dictionary<string, BuildingPlacement> _runtime = new(StringComparer.Ordinal);

    /// <summary>
    /// <see cref="_runtime"/> by zone. A zone's array is replaced whole when its placements change, never written in place, so worker threads laying
    /// out zones read a stable snapshot of a zone without the lock; only the zones a change touches are regrouped.
    /// </summary>
    readonly ConcurrentDictionary<ZoneCoordinate, BuildingPlacement[]> _runtimeByZone = new();

    /// <summary>
    /// The placements of the zone <see cref="RegroupZone"/> is gathering, reused under <see cref="_runtimeLock"/>.
    /// </summary>
    readonly List<BuildingPlacement> _regroupScratch = [];

    /// <summary>
    /// Adds (or replaces, by <see cref="BuildingPlacement.Key"/>) a runtime placement or town-house override; zones laid out from now on include it.
    /// </summary>
    public void AddRuntime(BuildingPlacement placement) => PutRuntime(placement);

    /// <summary>
    /// Adds (or replaces, by <see cref="BuildingPlacement.Key"/>) a runtime placement or town-house override, returning the replaced placement (null
    /// when new).
    /// </summary>
    internal BuildingPlacement? PutRuntime(BuildingPlacement placement)
    {
        lock (_runtimeLock)
        {
            _runtime.TryGetValue(placement.Key, out var previous);
            _runtime[placement.Key] = placement;
            if (previous is not null && previous.Zone != placement.Zone) RegroupZone(previous.Zone);
            Reindex(placement.Zone, placement.Key);
            return previous;
        }
    }

    /// <summary>
    /// Removes a runtime placement; returns it (null when there was none).
    /// </summary>
    public BuildingPlacement? RemoveRuntime(string instanceId)
    {
        lock (_runtimeLock)
        {
            if (!_runtime.Remove(instanceId, out var removed)) return null;
            var zone = removed.Zone;
            var current = _runtimeByZone[zone];
            if (current.Length == 1) _runtimeByZone.TryRemove(zone, out _);
            else
            {
                int index = Array.IndexOf(current, removed);
                var next = new BuildingPlacement[current.Length - 1];
                current.AsSpan(0, index).CopyTo(next);
                current.AsSpan(index + 1).CopyTo(next.AsSpan(index));
                _runtimeByZone[zone] = next;
            }

            Changed(instanceId);
            return removed;
        }
    }

    /// <summary>
    /// Apply a headless ground-item diff in order. Ground items never change floors. Publish each affected zone once.
    /// </summary>
    internal void UpdateGround(IReadOnlyList<(string Key, BuildingPlacement? Placement)> changes)
    {
        if (changes.Count == 0) return;

        lock (_runtimeLock)
        {
            var zones = new Dictionary<ZoneCoordinate, List<BuildingPlacement>>();
            foreach (var (key, placement) in changes)
            {
                if (_runtime.TryGetValue(key, out var old) && !zones.ContainsKey(old.Zone)) zones.Add(old.Zone, []);
                if (placement is null)
                {
                    _runtime.Remove(key);
                    continue;
                }

                _runtime[key] = placement;
                if (!zones.ContainsKey(placement.Zone)) zones.Add(placement.Zone, []);
            }

            foreach (var placement in _runtime.Values)
                if (zones.TryGetValue(placement.Zone, out var list)) list.Add(placement);

            foreach (var (zone, list) in zones) PublishZone(zone, list);
        }
    }

    /// <summary>
    /// Drops every runtime placement (a loaded save replaces the world); returns their zones.
    /// </summary>
    public List<ZoneCoordinate> ClearRuntime()
    {
        lock (_runtimeLock)
        {
            var zones = _runtime.Values.Select(p => p.Zone).Distinct().ToList();
            _runtime.Clear();
            _runtimeByZone.Clear();
            _placementVersion++;
            return zones;
        }
    }

    /// <summary>
    /// Whether a runtime placement with this id is still in the store.
    /// </summary>
    public bool HasRuntime(string instanceId) { lock (_runtimeLock) return _runtime.ContainsKey(instanceId); }

    /// <summary>
    /// The key prefix of a ground item's placement: its comings and goings leave the building floors alone (a pick-up inside a building must not drop
    /// the camera to the terrain).
    /// </summary>
    public const string GroundKeyPrefix = "ground:";

    /// <summary>
    /// Regroups <paramref name="zone"/> in <see cref="_runtimeByZone"/>; a change other than a ground item's (<paramref name="key"/>) also makes the
    /// placement version new, after the zone is published (a reader that sees the new version finds the new placements).
    /// </summary>
    void Reindex(ZoneCoordinate zone, string key)
    {
        RegroupZone(zone);
        Changed(key);
    }

    /// <summary>
    /// Invalidate building floors after publishing the updated placements.
    /// </summary>
    void Changed(string key)
    {
        if (!key.StartsWith(GroundKeyPrefix, StringComparison.Ordinal)) _placementVersion++;
    }

    /// <summary>
    /// Publishes <paramref name="zone"/>'s runtime placements as a new array, in <see cref="_runtime"/>'s order (as a regrouping of the whole store
    /// orders them); a zone left with none is dropped. Under <see cref="_runtimeLock"/>.
    /// </summary>
    void RegroupZone(ZoneCoordinate zone)
    {
        foreach (var placement in _runtime.Values)
            if (placement.Zone == zone) _regroupScratch.Add(placement);

        PublishZone(zone, _regroupScratch);
        _regroupScratch.Clear();
    }

    /// <summary>
    /// Replace the immutable array visible to zone workers.
    /// </summary>
    void PublishZone(ZoneCoordinate zone, List<BuildingPlacement> placements)
    {
        if (placements.Count == 0) _runtimeByZone.TryRemove(zone, out _);
        else _runtimeByZone[zone] = [.. placements];
    }

    /// <summary>
    /// The runtime placements in a zone (from the snapshot).
    /// </summary>
    IReadOnlyList<BuildingPlacement> RuntimeIn(ZoneCoordinate zone) => _runtimeByZone.TryGetValue(zone, out var list) ? list : [];

    /// <summary>
    /// The level buildings the level editor cleared (docs/game/level-editor.md), by key; replaced whole on every change,
    /// like each zone's array in <see cref="_runtimeByZone"/>.
    /// </summary>
    volatile HashSet<string> _cleared = new(StringComparer.Ordinal);

    /// <summary>
    /// Takes a level-data building out of the zones laid out from now on (<paramref name="on"/> false puts it back); true when that changed anything.
    /// </summary>
    public bool SetCleared(string key, bool on)
    {
        lock (_runtimeLock)
        {
            if (_cleared.Contains(key) == on) return false;
            var next = new HashSet<string>(_cleared, StringComparer.Ordinal);
            if (on) next.Add(key);
            else next.Remove(key);
            _cleared = next;
            _placementVersion++;
            return true;
        }
    }

    /// <summary>
    /// Whether the level data laid out at load holds a building of <paramref name="key"/> in <paramref name="zone"/> (a runtime placement of that key
    /// stands in its place: the level editor moved it).
    /// </summary>
    internal bool IsFixed(ZoneCoordinate zone, string key) => _buildingsByZone.GetValueOrDefault(zone)?.Any(b => b.Key == key) == true;

    /// <summary>
    /// The level-data buildings of a zone that are not cleared.
    /// </summary>
    IEnumerable<BuildingPlacement> FixedIn(ZoneCoordinate zone)
    {
        if (TerrainEditLayer.Shared.Maps.ClearsBuildings(zone)) return [];
        var list = _buildingsByZone.GetValueOrDefault(zone);
        if (list is null) return [];
        var gone = _cleared;
        return gone.Count == 0 ? list : list.Where(b => !gone.Contains(b.Key));
    }

    /// <summary>
    /// Invalidates floor listings for zones whose <c>MapKind.Clear</c> flags changed.
    /// </summary>
    internal void InvalidateClearedZones(IReadOnlyCollection<ZoneCoordinate> zones)
    {
        if (zones.Count == 0) return;
        _placementVersion++;
        _featureFloors?.Invalidate(zones);
    }

    /// <summary>
    /// The map features of <paramref name="zone"/> changed (the level editor): their floors are listed again.
    /// </summary>
    internal void InvalidateFeatures(ZoneCoordinate zone) => _featureFloors?.Invalidate([zone]);

    /// <summary>
    /// The number behind <see cref="PlacementVersion"/>.
    /// </summary>
    volatile int _placementVersion;

    /// <summary>
    /// The building floors behind <see cref="Floors"/>, made on first use.
    /// </summary>
    BuildingFloors? _floors;

    /// <summary>
    /// The map features' collision behind <see cref="FeatureFloors"/>, made on first use.
    /// </summary>
    FeatureFloors? _featureFloors;

    /// <summary>
    /// How far each building record's floor collision reaches from its origin, unscaled, by record and whether it is the ruin
    /// (<see cref="FloorSurfaces.Reach"/>): found once per record, on the worker that first lists one.
    /// </summary>
    readonly ConcurrentDictionary<(GameRecord Record, bool Destroyed), float> _floorReach = new();

    /// <summary>
    /// Changes whenever a runtime placement other than a ground item is added or removed: what <see cref="Floors"/> listed before is stale.
    /// </summary>
    internal int PlacementVersion => _placementVersion;

    /// <summary>
    /// The building floors under the characters' feet (the footstep surface, docs/audio.md "Surface") and under the camera; used from the main
    /// thread.
    /// </summary>
    internal BuildingFloors Floors => _floors ??= new BuildingFloors(this);

    /// <summary>
    /// The map features' collision under the camera; used from the main thread.
    /// </summary>
    internal FeatureFloors FeatureFloors => _featureFloors ??= new FeatureFloors(this);

    /// <summary>
    /// The map features placed in a zone that have collision (<c>features.dat</c>, their record's <c>collision</c>), as the navmesh reads them.
    /// The surfaces themselves are made later, per feature (<see cref="FeatureFloor.Make"/>). Safe from a worker thread.
    /// </summary>
    internal FeatureFloor[] FeatureFloorsOf(ZoneCoordinate zone)
    {
        if (TerrainEditLayer.Shared.Maps.ClearsFeatures(zone)) return [];
        int index = zone.Y * WorldLayout.ZoneCount + zone.X;
        if (_interiorCollisions is not { } collisions || index >= Features.Zones.Count) return [];

        var zoneFeatures = Features.Zones[index];
        if (zoneFeatures.Count == 0) return [];
        var result = new List<FeatureFloor>(zoneFeatures.Count);
        foreach (var feature in zoneFeatures)
            if (FeatureFloorOf(feature, collisions) is { } floor) result.Add(floor);
        return [.. result];
    }

    /// <summary>
    /// The floors of the buildings placed in a zone that characters can stand on, ruins included (on their destroyed collision): not those whose path
    /// mode ignores them or that are furniture (the parts the game's ground ray has no group for), with their ground materials. The floor collision
    /// itself is made later, per building (<see cref="BuildingFloor.Make"/>). Safe from a worker thread.
    /// </summary>
    internal BuildingFloor[] FloorsOf(ZoneCoordinate zone)
    {
        if (_staged is not null || _heights?.Value is not { } map || _interiorCollisions is not { } collisions) return [];
        var result = new List<BuildingFloor>();
        foreach (var placement in BuildingPlacements.Overlay(FixedIn(zone), RuntimeIn(zone)))
        {
            if (BuildingPlacements.Resolve(placement, Database, Levels,
                    map.HeightAt) is not { } resolved || resolved.Record.Type != Data.Fcs.FcsRecordType.Building) continue;
            var (b, record, position) = (placement, resolved.Record, resolved.Position);
            if (record.GetInt("path mode", 2) == 0 || record.GetBool("is exterior furniture") || record.GetBool("is interior furniture")) continue;
            float scale = record.GetFloat("scale", 1);
            var node = WorldObjectLayout.InstanceTransform(position, b.Rotation, new Vector3(scale > 0 ? scale : 1));
            result.Add(new BuildingFloor
            {
                Key = b.Key,
                Placement = b,
                Position = position,
                Reach = FloorReach(record, resolved.Destroyed, collisions) * (scale > 0 ? scale : 1) + BuildingFloors.ReachSlack,
                Interior = record.GetInt("interior material", 3),
                Exterior = record.GetInt("exterior material", 2),
                Make = () => FloorSurfaces.For(Database, record, b.Key, position, b.Rotation, node, collisions, resolved.Destroyed),
                MakeVisual = () => FloorSurfaces.ForVisual(Database, record, b.Key, position, b.Rotation, collisions, resolved.Destroyed),
            });
        }
        return [.. result];
    }

    /// <summary>
    /// One placed feature's collision for <see cref="FeatureFloors"/>, or null when its record has no readable <c>collision</c>.
    /// </summary>
    FeatureFloor? FeatureFloorOf(MapFeature feature, InteriorCollisions collisions)
    {
        if (Database.Find(feature.StringId) is not { Type: Data.Fcs.FcsRecordType.MapFeatures } record) return null;
        if (collisions.Mesh(record.GetPath("collision")) is not { } mesh) return null;

        float farthest = 0;
        foreach (var v in mesh.Vertices) farthest = MathF.Max(farthest, v.LengthSquared());
        float scale = MathF.Max(MathF.Abs(feature.Scale.X), MathF.Max(MathF.Abs(feature.Scale.Y), MathF.Abs(feature.Scale.Z)));
        var node = WorldObjectLayout.InstanceTransform(feature.Position, feature.Rotation, feature.Scale);
        return new FeatureFloor
        {
            Position = feature.Position,
            Reach = MathF.Sqrt(farthest) * scale + BuildingFloors.ReachSlack,
            Mesh = mesh,
            Node = node,
        };
    }

    /// <summary>
    /// A map feature record's collision triangles in its own space; null when it has none that reads.
    /// </summary>
    internal (Vector3[] Vertices, int[] Indices)? FeatureCollision(MapFeature feature) =>
        _interiorCollisions?.Mesh(Database.Find(feature.StringId)?.GetPath("collision") ?? "") is { } mesh ? (mesh.Vertices, mesh.Indices) : null;

    /// <summary>
    /// The unscaled reach of <paramref name="record"/>'s floor collision (<see cref="_floorReach"/>).
    /// </summary>
    float FloorReach(GameRecord record, bool destroyed, InteriorCollisions collisions) =>
        _floorReach.GetOrAdd((record, destroyed), key => FloorSurfaces.Reach(Database, key.Record, collisions, key.Destroyed));

    /// <summary>
    /// The sound emitters of the level's buildings (docs/audio.md "Point emitters"): those whose record has <c>sounds</c>, that are not destroyed and
    /// whose state does not say
    /// <c>is complete</c> is false (a state without the key counts as complete), and those of the furniture in the state's interior and exterior
    /// layouts (ovens, stoves), then the map features' (<see cref="BuildingEmitters.ForFeature"/>). Positioned as <see cref="Lay"/> places the
    /// building and its layout objects. Safe from a worker thread.
    /// </summary>
    public List<PlacedEmitter> Emitters()
    {
        var result = new List<PlacedEmitter>();
        using var map = TerrainHeightmap.Open(Install);
        foreach (var b in Levels.Buildings())
        {
            if (b.Position == Vector3.Zero || Database.Find(b.BuildingId) is not { } record) continue;
            var state = b.StateIn(Levels);
            if (state is not null && state.GetBool("destroyed")) continue;
            bool incomplete = state is not null && state.Bools.TryGetValue("is complete", out bool complete) && !complete;
            bool sounds = !incomplete && record.GetReferences("sounds").Count > 0;
            var layouts = new List<(GameRecord Layout, bool Exterior)>(2);
            foreach (bool exterior in (ReadOnlySpan<bool>)[true, false])
                if (b.LayoutName(state, exterior) is { Length: > 0 } layoutName && Layouts.Find(record, layoutName, exterior) is { } layout)
                    layouts.Add((layout, exterior));
            if (!sounds && layouts.Count == 0) continue;
            float y = b.WorldY ?? map.HeightAt(b.Position.X, b.Position.Z) + b.Position.Y;
            var position = new Vector3(b.Position.X, y, b.Position.Z);
            string key = b.Key;
            if (sounds && BuildingEmitters.For(Database, record, key, position, b.Rotation) is { } emitter) result.Add(emitter);
            foreach (var (layout, exterior) in layouts)
            {
                // Keyed as the town's contents name the object (Lay's piece id), so its machine finds its emitter.
                int index = 0;
                foreach (var item in Layouts.Items(layout, b))
                {
                    string piece = exterior ? $"{key}/exterior/{index}" : $"{key}/{index}";
                    index++;
                    if (item.Building.GetReferences("sounds").Count == 0) continue;
                    var (at, rotation) = BuildingLayouts.Place(position, b.Rotation, item);
                    if (BuildingEmitters.For(Database, item.Building, piece, at, rotation) is { } furniture) result.Add(furniture);
                }
            }
        }

        // The map features' emitters: every sounds entry, hidden features too (FUN_14039c070 checks neither).
        foreach (var (zone, feature) in Features.All())
            if (Database.Find(feature.StringId) is { Type: Data.Fcs.FcsRecordType.MapFeatures } record && record.GetReferences("sounds").Count > 0)
                result.AddRange(BuildingEmitters.ForFeature(Database, record, $"feature {zone} {feature.Position}", feature));
        return result;
    }

    /// <summary>
    /// The level's objects with <c>bird attractor</c> references (docs/game/birds.md): the buildings of the zone files that are not flagged
    /// incomplete by their state, the furniture of their layouts, and the map features. Positioned as <see cref="Lay"/> places them. Safe from a
    /// worker thread.
    /// </summary>
    public List<(string Key, GameRecord Record, Vector3 Position)> BirdAttractorSources()
    {
        var result = new List<(string, GameRecord, Vector3)>();
        using var map = TerrainHeightmap.Open(Install);
        foreach (var b in Levels.Buildings())
        {
            if (b.Position == Vector3.Zero || Database.Find(b.BuildingId) is not { } record) continue;
            var state = b.StateIn(Levels);
            if (state is not null && state.Bools.TryGetValue("is complete", out bool complete) && !complete) continue;
            float y = b.WorldY ?? map.HeightAt(b.Position.X, b.Position.Z) + b.Position.Y;
            var position = new Vector3(b.Position.X, y, b.Position.Z);
            if (record.GetReferences("bird attractor").Count > 0) result.Add((b.Key, record, position));
            foreach (bool exterior in (ReadOnlySpan<bool>)[true, false])
                if (state?.GetString(exterior ? "exterior layout name" : "interior layout name") is { Length: > 0 } name && Layouts.Find(record, name,
                        exterior) is { } layout)
                    foreach (var item in Layouts.Items(layout, b))
                        if (item.Building.GetReferences("bird attractor").Count > 0)
                            result.Add(($"{b.Key}/{item.InstanceId}", item.Building, BuildingLayouts.Place(position, b.Rotation, item).Position));
        }
        foreach (var (zone, feature) in Features.All())
            if (Database.Find(feature.StringId) is { Type: Data.Fcs.FcsRecordType.MapFeatures } record
                && record.GetReferences("bird attractor").Count > 0)
                result.Add(($"feature {zone} {feature.Position}", record, feature.Position));
        return result;
    }

    /// <summary>
    /// Lays out one zone's buildings and map features as the game builds them (docs/formats/zones.md).
    /// </summary>
    public ZoneObjects BuildZone(ZoneCoordinate zone)
    {
        if (_staged is not null) return _staged.GetValueOrDefault(zone) ?? new() { Zone = zone };
        return Lay(zone, BuildingPlacements.Overlay(FixedIn(zone), RuntimeIn(zone)),
            withFeatures: !TerrainEditLayer.Shared.Maps.ClearsFeatures(zone));
    }

    /// <summary>
    /// Lays out one runtime placement alone (a building the player placed), for a zone that is already laid out (worker threads).
    /// </summary>
    public ZoneObjects BuildRuntime(BuildingPlacement placement) => Lay(placement.Zone, [placement], withFeatures: false);

    /// <summary>
    /// Lays placements out into a zone's objects, with the zone's map features when <paramref name="withFeatures"/>; on a worker thread.
    /// </summary>
    ZoneObjects Lay(ZoneCoordinate zone, IEnumerable<BuildingPlacement> placements, bool withFeatures)
    {
        var result = new ZoneObjects { Zone = zone };
        var map = _heights!.Value!;
        foreach (var b in placements) LayPlacement(result, b, map);
        if (!withFeatures) return result;
        int featureIndex = zone.Y * WorldLayout.ZoneCount + zone.X;
        var list = featureIndex < Features.Zones.Count ? Features.Zones[featureIndex] : [];
        for (int i = 0; i < list.Count; i++)
            if (WorldObjectLayout.Feature(Database, list[i], $"feature {zone} {i}") is { } placed)
            {
                result.Items.Add(placed);
                Interlocked.Increment(ref _features);
            }
        return result;
    }

    /// <summary>
    /// Lays one placement into <paramref name="result"/>: a loose item (its one mesh), or a building with its parts, interior, layouts and stand-in.
    /// </summary>
    void LayPlacement(ZoneObjects result, BuildingPlacement b, TerrainHeightmap map)
    {
        if (b.Position == Vector3.Zero) return;
        if (Database.Find(b.BuildingId) is not { } record)
        {
            Interlocked.Increment(ref _missing);
            return;
        }

        if (record.Type != Data.Fcs.FcsRecordType.Building)
        {
            LayLooseItem(result, b, record, map);
            return;
        }

        // Y: the placement's absolute height when it has one (the building ground + instance Y, or a state's "world Y pos"), else terrain
        // height + the instance's Y (zones.md).
        float y = b.WorldY ?? map.HeightAt(b.Position.X, b.Position.Z) + b.Position.Y;
        if (b.WorldY is not null) Interlocked.Increment(ref _fromState);
        var state = b.StateIn(Levels);
        bool isDestroyed = b.DestroyedOverride ?? state?.GetBool("destroyed") ?? false;
        if (isDestroyed) Interlocked.Increment(ref _destroyed);
        var town = b.Standalone ? null : Towns.TownOf(state, b.Position);
        GameRecord? townMaterial;
        lock (Towns) townMaterial = Towns.MaterialOf(town);
        var position = new Vector3(b.Position.X, y, b.Position.Z);

        // A standalone placement is laid out at a fixed place (its X and Z seed the choice among part variants) and moved to its own afterwards.
        var layAt = b.Standalone ? new Vector3(1, y, 0) : position;
        int firstItem = result.Items.Count;
        var buildingState = new BuildingState(isDestroyed, townMaterial) { WithInterior = !isDestroyed, Identity = b.Key };
        var parts = WorldObjectLayout.Building(Database, record, b.InstanceId, layAt, b.Rotation, buildingState);

        // A destroyed building gets no interior view (game: the per-frame interior driver skips it), only a ruin's volume.
        float ground = map.HeightAt(b.Position.X, b.Position.Z);
        var interior = InteriorVolume.For(Database, record, b.Key, position, b.Rotation, _interiorCollisions!,
            gateways: !isDestroyed, ground: ground, destroyed: isDestroyed);
        if (interior is not null) (isDestroyed ? result.Ruins : interior.IsGateway ? result.GateHulls : result.Interiors).Add(interior);

        // Resource buildings ("is foliage", no parts) are drawn by the foliage system as a FOLIAGE_MESH naming them as "building type".
        if (parts.Count == 0 && record.GetBool("is foliage")) Interlocked.Increment(ref _foliage);
        else if (parts.Count == 0) Interlocked.Increment(ref _empty);

        // Collision only (a destroyed building's upper-floor part with no destroyed mesh).
        parts.RemoveAll(m => m.RenderHidden);
        if (!isDestroyed) ArenaGallery.Attach(Database, b, parts);

        // Where it stands for the floor view (WorldObjectRenderer.StandsAbove, ClosedAround), all its parts alike; its effects carry the same.
        var standing = StandingView.Of(b, state, position);
        if (standing.Held)
            for (int k = 0; k < parts.Count; k++) parts[k] = standing.Stamp(parts[k]);

        var (bottomFloor, topFloor) = WorldObjectLayout.FloorRange(record, parts);
        result.Items.AddRange(parts);
        Interlocked.Increment(ref _buildings);
        LayLayouts(result, b, record, layAt, state, townMaterial, isDestroyed, bottomFloor, topFloor);
        if (b.Standalone)
        {
            MoveLaidItems(result, firstItem, Matrix4x4.CreateTranslation(position - layAt));
            return;
        }

        // Towns without a baked distant mesh: the building's own distant mesh stands in for it far away (what the game's
        // "generate distant towns" would batch).
        if (!isDestroyed && (town is null || !_bakedTowns.Contains(town.InstanceId)) &&
            WorldObjectLayout.DistantMesh(record, b.Key, position, b.Rotation) is { } distant)
        {
            result.Stand.Add(distant);
            Interlocked.Increment(ref _stand);
        }
    }

    /// <summary>
    /// A loose item (GroundItemSync): its one mesh, at its absolute height, in its weapon model's material where it names one.
    /// </summary>
    void LayLooseItem(ZoneObjects result, BuildingPlacement b, GameRecord record, TerrainHeightmap map)
    {
        var at = new Vector3(b.Position.X, b.WorldY ?? map.HeightAt(b.Position.X, b.Position.Z) + b.Position.Y, b.Position.Z);
        var model = b.ItemMaterial is { Length: > 0 } modelId && Database.Find(modelId) is { Type: Data.Fcs.FcsRecordType.MaterialSpecsWeapon } spec
            ? spec
            : null;
        if (WorldObjectLayout.Item(record, b.InstanceId, at, b.Rotation, b.ItemMesh, b.ItemScale, model) is { } item)
            result.Items.Add(item);
    }

    /// <summary>
    /// Moves the items laid from <paramref name="firstItem"/> on by <paramref name="moved"/> (a standalone placement to its own place).
    /// </summary>
    static void MoveLaidItems(ZoneObjects result, int firstItem, Matrix4x4 moved)
    {
        for (int k = firstItem; k < result.Items.Count; k++)
            result.Items[k] = result.Items[k] with { Transform = result.Items[k].Transform * moved };
    }

    /// <summary>
    /// Lays a building's state layouts into <paramref name="result"/>: the exterior ones (signs, banners) and the interior ones (furniture), placed
    /// relative to the building.
    /// </summary>
    void LayLayouts(ZoneObjects result, BuildingPlacement b, GameRecord record, Vector3 position, GameRecord? state, GameRecord? townMaterial,
        bool isDestroyed, int bottomFloor, int topFloor)
    {
        // The state's exterior layout (signs and banners) and interior layout (furniture), placed relative to the building, each object on
        // its layout floor. An interior layout's object shows only in the interior view unless its state is flagged outside (game: the closed
        // interior hides its contained objects but those; "is exterior furniture" plays no part). Skipped for a ruin, which holds no
        // furniture (docs/game/buildings-production.md "Ruined by residents"); the interior one also for a bought town house, whose furniture
        // the purchase destroyed (BuildingPlacement.WithoutInterior).
        foreach (bool exterior in (ReadOnlySpan<bool>)[true, false])
        {
            if (isDestroyed || !exterior && b.WithoutInterior) continue;
            if (b.LayoutName(state, exterior) is not { Length: > 0 } layoutName) continue;
            if (Layouts.Find(record, layoutName, exterior) is not { } layout)
            {
                Interlocked.Increment(ref _layoutsNotFound);
                continue;
            }

            Interlocked.Increment(ref _layouts);
            int index = 0;
            foreach (var item in Layouts.Items(layout, b))
            {
                // The town's contents name each layout object by its order in the layout (TownBuildingContents), so its container or piece is
                // outlined by that id too.
                string pieceId = exterior ? $"{b.Key}/exterior/{index}" : $"{b.Key}/{index}";
                index++;
                var (at, rotation) = BuildingLayouts.Place(position, b.Rotation, item);
                var placed = WorldObjectLayout.Building(Database, item.Building, $"{b.InstanceId}/{item.InstanceId}", at, rotation,
                    new BuildingState(false, townMaterial) { Identity = $"{b.Key}/{item.InstanceId}" });
                bool insideOnly = !exterior && !item.Outside;
                int itemFloor = Math.Clamp(item.Floor, bottomFloor, topFloor);
                foreach (var p in placed)
                    result.Items.Add(p with
                    {
                        Floor = itemFloor,
                        IsBottomFloor = itemFloor == bottomFloor,
                        Interior = insideOnly,
                        ParentPlacementId = b.Key,
                        PieceId = pieceId,
                    });
                if (placed.Count > 0) Interlocked.Increment(ref _layoutObjects);
            }
        }
    }

    /// <summary>
    /// A line for the log: what has been laid out so far.
    /// </summary>
    public string Describe() =>
        $"{_buildings} buildings ({_fromState} at their state's world Y, {_destroyed} destroyed, {_missing} without a record, " +
        $"{_foliage} foliage resources and {_empty} others without meshes), " +
        $"{_layouts} exterior layouts ({_layoutObjects} objects, {_layoutsNotFound} layout names not found), {_features} map features, " +
        $"{_stand} distant stand-ins";

    /// <summary>
    /// Frees the worker threads' heightmaps.
    /// </summary>
    public void Dispose()
    {
        if (_heights is null) return;
        foreach (var h in _heights.Values) h.Dispose();
        _heights.Dispose();
        _heights = null;
    }
}