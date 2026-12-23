using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Content;

namespace Meitou.Data.World;

/// <summary>
/// Clears plants rooted under level buildings after placement so the layout cache and the random sequence stay independent of buildings.
/// </summary>
sealed class FoliageFloors
{
    /// <summary>
    /// One index shared by the layout workers for a loaded world.
    /// </summary>
    static readonly ConditionalWeakTable<WorldLevelData, Lazy<FoliageFloors>> Worlds = new();

    /// <summary>
    /// Candidate floors per zone, including buildings extending across a zone edge. Only a plant within reach builds the collision triangles.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, List<Floor>> _zones = [];

    /// <summary>
    /// A floor's horizontal search disc and its exact surfaces.
    /// </summary>
    sealed record Floor(Vector2 Centre, float RadiusSquared, Lazy<FloorSurfaces> Surfaces);

    /// <summary>
    /// Opens the index on first use while the caller has the terrain open.
    /// </summary>
    public static FoliageFloors For(GameInstall install, GameDatabase db, WorldLevelData levels, TerrainHeightmap map) =>
        Worlds.GetValue(levels, world => new Lazy<FoliageFloors>(() => new FoliageFloors(install, db, world, map))).Value;

    /// <summary>
    /// Index the intact footprint even for a ruined house so rebuilding it never leaves a tree in the room.
    /// </summary>
    FoliageFloors(GameInstall install, GameDatabase db, WorldLevelData levels, TerrainHeightmap map)
    {
        var collisions = new InteriorCollisions(install);
        var reaches = new Dictionary<GameRecord, float>();
        Func<double, double, float> ground = map.BuildingGroundAt;

        foreach (var b in levels.Buildings())
        {
            if (b.Contained || BuildingPlacements.Resolve(b, db, levels, ground) is not { } placed) continue;

            var record = placed.Record;
            if (record.GetReferences("interior mask").Count == 0 || !WorldObjectLayout.HasStandableFloors(record)) continue;

            if (!reaches.TryGetValue(record, out float reach))
                reaches[record] = reach = FloorSurfaces.Reach(db, record, collisions);

            if (reach <= 0) continue;

            float scale = record.GetFloat("scale", 1);
            if (scale <= 0) scale = 1;

            var node = WorldObjectLayout.InstanceTransform(placed.Position, b.Rotation, new Vector3(scale));
            var surfaces = new Lazy<FloorSurfaces>(() => FloorSurfaces.For(db, record, b.Key, placed.Position, b.Rotation, node, collisions));
            Add(new Vector2(placed.Position.X, placed.Position.Z), reach * scale, surfaces);
        }
    }

    /// <summary>
    /// Lists the floor in each zone its bounds touch.
    /// </summary>
    void Add(Vector2 centre, float radius, Lazy<FloorSurfaces> surfaces)
    {
        var first = WorldLayout.ZoneOf(centre.X - radius, centre.Y - radius);
        var last = WorldLayout.ZoneOf(centre.X + radius, centre.Y + radius);
        var floor = new Floor(centre, radius * radius, surfaces);

        for (int y = first.Y; y <= last.Y; y++)
        for (int x = first.X; x <= last.X; x++)
        {
            var zone = new ZoneCoordinate(x, y);
            if (!_zones.TryGetValue(zone, out var floors)) _zones[zone] = floors = [];

            floors.Add(floor);
        }
    }

    /// <summary>
    /// Zones without floors can read the grouped cache directly.
    /// </summary>
    public bool Reaches(ZoneCoordinate zone) => _zones.ContainsKey(zone);

    /// <summary>
    /// Remove whole plants where a floor or entrance stair covers the root. Leave resource nodes and non-plant meshes alone.
    /// </summary>
    public void ClearPlants(FoliageZone zone)
    {
        if (!_zones.TryGetValue(zone.Zone, out var floors)) return;

        zone.Instances.RemoveAll(instance =>
        {
            if (instance.Mesh.BuildingType is not null || !instance.Mesh.IsPlant) return false;

            var p = new Vector2(instance.Position.X, instance.Position.Z);
            foreach (var floor in floors)
            {
                if (Vector2.DistanceSquared(p, floor.Centre) > floor.RadiusSquared) continue;
                if (floor.Surfaces.Value.HighestUpTo(p.X, p.Y, int.MaxValue, includeStairs: true) is not null) return true;
            }

            return false;
        });
    }
}
