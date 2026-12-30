using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Simulation.Perception;

/// <summary>
/// The simulation's rooms and lamps of the town buildings and the player's (<see cref="SightMap"/>): the building's indoor volume from its
/// <c>interior mask</c> collision and its lights with those of its layouts, both from the level data the renderer builds its own from. Called on
/// the simulation thread when a town registers or the player's buildings change; the collision files are cached.
/// </summary>
sealed class BuildingSight(GameInstall install, GameDatabase db, WorldLevelData levels, BuildingLayouts layouts) : ISightSource
{
    /// <summary>
    /// The <c>interior mask</c> collision files read so far.
    /// </summary>
    readonly InteriorCollisions _collisions = new(install);
    /// <summary>
    /// The placed buildings' group-9 surfaces a ground ray meets (<see cref="Ground"/>; null until first asked for).
    /// </summary>
    GroundShapes? _ground;
    /// <summary>
    /// The placed buildings' surfaces the weather's shelter ray meets (<see cref="RoofAt"/>), read once each from <see cref="_collisions"/>
    /// (null until first asked for).
    /// </summary>
    GroundShapes? _roofs;
    /// <summary>
    /// The rooms and lights worked out ahead (<see cref="Prepare"/>), by building key, until <see cref="Lights"/> takes them.
    /// </summary>
    readonly ConcurrentDictionary<string, Prepared> _prepared = new(StringComparer.Ordinal);

    /// <summary>
    /// The room and lights of a building as it was laid out when they were worked out.
    /// </summary>
    sealed record Prepared(ResolvedBuilding Of, InteriorVolume? Room, IReadOnlyList<WorldLight> Lights);

    /// <summary>
    /// The placed buildings' group-9 surfaces a ground ray meets, read once each from <see cref="_collisions"/>.
    /// </summary>
    GroundShapes Ground => _ground ??= new GroundShapes(db, _collisions);

    /// <inheritdoc/>
    public void Prepare(TownBuilding building)
    {
        if (building.Resolved is not { } r) return;

        var room = RoomOf(building.Key, r);
        var lights = LightsOf(r);

        // A room reads its floors when first asked for one, which adding its lamps does (SightMap.LampFloor).
        foreach (var light in lights)
            if (light is { Interior: true, FloorAnchor: { } at }) room?.FloorAt(at);

        _prepared[building.Key] = new Prepared(r, room, lights);
    }

    /// <inheritdoc/>
    public InteriorVolume? Room(TownBuilding building)
    {
        if (building.Resolved is not { } r) return null;

        return _prepared.TryGetValue(building.Key, out var made) && Same(made.Of, r) ? made.Room : RoomOf(building.Key, r);
    }

    /// <inheritdoc/>
    public IReadOnlyList<WorldLight> Lights(TownBuilding building)
    {
        if (building.Resolved is not { } r) return [];

        return _prepared.TryRemove(building.Key, out var made) && Same(made.Of, r) ? made.Lights : LightsOf(r);
    }

    /// <summary>
    /// The indoor volume of the building <paramref name="key"/> laid out as <paramref name="r"/>.
    /// </summary>
    InteriorVolume? RoomOf(string key, ResolvedBuilding r) => InteriorVolume.For(db, r.Record, key, r.Position, r.Placement.Rotation, _collisions);

    /// <summary>
    /// The lights of the building laid out as <paramref name="r"/>.
    /// </summary>
    List<WorldLight> LightsOf(ResolvedBuilding r) => WorldLights.ForBuilding(db, levels, r, layouts);

    /// <summary>
    /// Whether both are the same layout of a building: one laid out afresh meanwhile (a town override's residents) has another placement.
    /// </summary>
    static bool Same(ResolvedBuilding a, ResolvedBuilding b) => ReferenceEquals(a.Placement, b.Placement) && ReferenceEquals(a.Record, b.Record)
        && a.Position == b.Position && a.Destroyed == b.Destroyed;

    /// <inheritdoc/>
    public bool EnforcesCeiling(TownBuilding building) => EnforcesCeiling(building.BuildingId);

    /// <inheritdoc/>
    public bool EnforcesCeiling(string record) => db.Find(record)?.GetBool("enforce ceiling") == true;

    /// <inheritdoc/>
    public bool IsCavernous(string record) => db.Find(record)?.GetBool("cavernous") == true;

    /// <inheritdoc/>
    public InteriorVolume? SiteRoom(Construction.BuildSite site) =>
        db.Find(site.Record) is { } record ? InteriorVolume.For(db, record, site.Id, site.Position, site.Rotation, _collisions) : null;

    /// <inheritdoc/>
    public GroundHit? TopAt(TownBuilding building, bool destroyed, Vector2 at, float from = float.PositiveInfinity) => building.Resolved is { } r
        ? Ground.Hit(r.Record, building.Key, r.Position, r.Placement.Rotation, destroyed, at, from)
        : null;

    /// <inheritdoc/>
    public GroundHit? TopAt(string record, string id, Vector3 position, Quaternion rotation, bool destroyed, Vector2 at,
        float from = float.PositiveInfinity) =>
        db.Find(record) is { } building ? Ground.Hit(building, id, position, rotation, destroyed, at, from) : null;

    /// <inheritdoc/>
    public GroundHit? RoofAt(string record, string id, Vector3 position, Quaternion rotation, bool destroyed, Vector2 at) =>
        db.Find(record) is { } building
            ? (_roofs ??= new GroundShapes(db, _collisions) { Roofs = true }).Hit(building, id, position, rotation, destroyed, at)
            : null;

    /// <inheritdoc/>
    public (Vector2 Min, Vector2 Max)? TopBox(TownBuilding building, bool destroyed) => building.Resolved is { } r
        ? Ground.Box(r.Record, building.Key, r.Position, r.Placement.Rotation, destroyed)
        : null;

    /// <inheritdoc/>
    public (Vector2 Min, Vector2 Max)? TopBox(string record, string id, Vector3 position, Quaternion rotation, bool destroyed) =>
        db.Find(record) is { } building ? Ground.Box(building, id, position, rotation, destroyed) : null;

    /// <inheritdoc/>
    public float BoundsRadius(TownBuilding building, bool destroyed) => building.Resolved is { } r
        ? BuildingShape.BoundsRadius(db, r.Record, building.Key, r.Position, r.Placement.Rotation, destroyed, _collisions)
        : 0;

    /// <inheritdoc/>
    public (Vector3 Min, Vector3 Max)? OwnBox(GameRecord building) => BuildingShape.OwnBox(db, building, _collisions);

    /// <inheritdoc/>
    public bool HangsFromCeiling(string record) => db.Find(record)?.GetBool("ceiling placement") == true;

    /// <inheritdoc/>
    public bool IsLightBuilding(string record)
    {
        if (db.Find(record)?.GetReferences("functionality") is not [var link, ..]) return false;

        return db.Find(link.TargetStringId)?.GetInt("function", -1) == WorldLights.LightFunction;
    }

    /// <summary>
    /// A completed player building's lamps, placed as the renderer lights them (<c>GameHost.UpdateLamps</c>: its own lights, no interior layouts).
    /// </summary>
    public IReadOnlyList<WorldLight> SiteLights(Construction.BuildSite site)
    {
        if (db.Find(site.Record) is not { } record) return [];

        var placed = new List<PlacedLight>();
        WorldObjectLayout.Building(db, record, site.Id, site.Position, site.Rotation, new BuildingState { Identity = site.Id }, placed);
        bool indoors = WorldLights.IsIndoors(record, site.Parent is not null && !site.Outside);
        return [.. placed.Select(p => WorldLights.FromPlaced(p, interior: false, indoors: indoors))];
    }
}
