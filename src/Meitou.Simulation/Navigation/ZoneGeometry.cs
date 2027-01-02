using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Area ids of the navmesh builder. They are Recast area ids, so where two surfaces meet in one column the larger id wins: door over water over
/// ground; <see cref="Null"/> is "not walkable" (a cutting obstacle). The original's face data are 3 (water), 4 (open door), 5 (closed door)
/// (docs/game/pathfinding.md, "Face data"); a closed door is a run-time state.
/// </summary>
public static class NavArea
{
    /// <summary>
    /// Not walkable: a cutting obstacle.
    /// </summary>
    public const byte Null = 0;
    /// <summary>
    /// Walkable ground.
    /// </summary>
    public const byte Ground = 1;

    /// <summary>
    /// Water by depth: shallow, waist-deep and deep, the wet water states 1..3 of a size-1 swimmer (<see cref="WetState"/>; docs/game/pathfinding.md
    /// "Water costs").
    /// </summary>
    public const byte Water = 2, WaterWaist = 4, WaterDeep = 5;

    /// <summary>
    /// An open door (face data 4); <see cref="NavDoors"/> closes it at run time.
    /// </summary>
    public const byte Door = 3;

    /// <summary>
    /// Whether a polygon of <paramref name="area"/> can be walked on (anything but <see cref="Null"/>).
    /// </summary>
    public static bool IsWalkable(byte area) => area != Null;

    /// <summary>
    /// Whether <paramref name="area"/> is one of the water areas.
    /// </summary>
    public static bool IsWater(byte area) => WetState(area) > 0;

    /// <summary>
    /// The water state 1..3 a water area stands for; 0 for any other.
    /// </summary>
    public static int WetState(byte area) => area switch { Water => 1, WaterWaist => 2, WaterDeep => 3, _ => 0 };

    /// <summary>
    /// The water area of water state <paramref name="state"/> (1 shallow, 2 waist-deep, 3 deep; anything else is shallow).
    /// </summary>
    public static byte OfWetState(int state) => state switch { 3 => WaterDeep, 2 => WaterWaist, _ => Water };
}

/// <summary>
/// A convex prism: a convex polygon on the XZ plane between two heights. Used for carvers (removes the mesh) and door painters.
/// </summary>
internal sealed class NavVolume(Vector2[] polygon, float yMin, float yMax)
{
    /// <summary>
    /// For a door painter: the <see cref="Meitou.Data.World.BuildingKey"/> of the building whose door it is (<see cref="NavDoors"/>).
    /// </summary>
    public string? Owner { get; set; }

    /// <summary>
    /// Convex polygon on (X, Z), counter-clockwise seen from above (+Y).
    /// </summary>
    public Vector2[] Polygon { get; } = polygon;

    /// <summary>
    /// The prism's bottom height.
    /// </summary>
    public float YMin { get; } = yMin;

    /// <summary>
    /// The prism's top height.
    /// </summary>
    public float YMax { get; } = yMax;

    /// <summary>
    /// For an interior mask carver or hull of a convex mask shape: the surface its exterior and interior meshes meet at (<see cref="NavHullCut"/>);
    /// null for a carver cut straight down from <see cref="YMin"/>.
    /// </summary>
    public NavHullCut? Cut { get; set; }
}

/// <summary>
/// Where a convex interior mask shape divides the exterior mesh from the interior one: the shape's underside, lowered by the carver drop. The
/// original builds the mask as a 3D convex volume, both the exterior's carver and the interior's inverted clip (docs/game/pathfinding.md,
/// "Carvers"), so what stands under a flared shape's underside beside its walls, a tower's door stair, is the exterior's. Over a point of the
/// shape's plan, the exterior keeps what lies below <see cref="At"/> and the interior what lies at or above it.
/// </summary>
internal sealed class NavHullCut(Vector4[] undersides, float bottom, float top, float drop)
{
    /// <summary>
    /// The shape's downward-facing planes, (unit normal outward with a negative Y, d) each.
    /// </summary>
    public Vector4[] Undersides { get; } = undersides;

    /// <summary>
    /// The height of the shape's lowest point, under which its underside does not reach.
    /// </summary>
    public float Bottom { get; } = bottom;

    /// <summary>
    /// The height of the shape's highest point, over which its underside does not reach.
    /// </summary>
    public float Top { get; } = top;

    /// <summary>
    /// How far under the underside the exterior is cut (the carver drop).
    /// </summary>
    public float Drop { get; } = drop;

    /// <summary>
    /// The height of the cut over (<paramref name="x"/>, <paramref name="z"/>): the underside there, the highest of its planes, less <see cref="Drop"/>.
    /// </summary>
    public float At(float x, float z)
    {
        float y = Bottom;
        foreach (var p in Undersides) y = MathF.Max(y, -(p.X * x + p.Z * z + p.W) / p.Y);

        return MathF.Min(y, Top) - Drop;
    }
}

/// <summary>
/// A closed convex collision shape of a walkable part, as planes (unit normal outward; a point p is inside when every <c>Dot(n, p) + d</c> is below
/// 0). Recast rasterises surfaces, not volumes, so the ground inside a solid foundation would stay as a floor under it; the builder removes the
/// walkable spans inside (docs/game/pathfinding.md, "Solids").
/// </summary>
internal sealed class NavSolid(Vector4[] planes, Vector2 min, Vector2 max)
{
    /// <summary>
    /// The bounding planes, (unit normal outward, d) each.
    /// </summary>
    public Vector4[] Planes { get; } = planes;

    /// <summary>
    /// Debug (the navmesh tool): the placement, owner and part the shape came from.
    /// </summary>
    public string? Owner { get; set; }

    /// <summary>
    /// A map feature's or foliage shape, not a building's: a feature's surface running inside it keeps its seam (<see cref="NavMeshSolid"/>).
    /// </summary>
    public bool Feature { get; set; }

    /// <summary>
    /// The shape's box on (X, Z).
    /// </summary>
    public Vector2 Min { get; } = min;

    /// <summary>
    /// The shape's box's largest X and Z.
    /// </summary>
    public Vector2 Max { get; } = max;
}

/// <summary>
/// A placed collision triangle mesh (a map feature's rock), as its triangles (three points each, outward-facing). The span of a column is inside when
/// the nearest triangle above it faces up, i.e. the span sees its back: a rock sunk into the terrain is open at the bottom, so a parity count would
/// not do; the underside of an overhang faces down and leaves the ground under it (docs/game/pathfinding.md, "Map features").
/// </summary>
internal sealed class NavMeshSolid(Vector3[] triangles, Vector2 min, Vector2 max, float walkableSlope)
{
    /// <summary>
    /// Vertical size of a band of horizontal enclosure rays. The wreck in zone 50.57 spans thousands of units in height.
    /// </summary>
    const int BandHeight = 16;

    /// <summary>
    /// Meshes below this many triangles are cheap enough to scan directly.
    /// </summary>
    const int MinBandTriangles = 64;

    /// <summary>
    /// Only the bands reached by enclosure rays, shared by every tile touching this solid. Most solids never need one.
    /// </summary>
    ConcurrentDictionary<int, Vector3[]>? _bands;

    /// <summary>
    /// The steepest of its upward faces a span can stand on, in degrees (the shape's walkable slope).
    /// </summary>
    public float WalkableSlope { get; } = walkableSlope;

    /// <summary>
    /// The triangles, three points each, outward-facing.
    /// </summary>
    public Vector3[] Triangles { get; } = triangles;

    /// <summary>
    /// Debug (the navmesh tool): what the mesh came from.
    /// </summary>
    public string? Owner { get; set; }

    /// <summary>
    /// The mesh's box on (X, Z).
    /// </summary>
    public Vector2 Min { get; } = min;

    /// <summary>
    /// The mesh's box's largest X and Z.
    /// </summary>
    public Vector2 Max { get; } = max;

    /// <summary>
    /// The triangles a horizontal ray at <paramref name="height"/> can hit, in mesh order.
    /// </summary>
    public Vector3[] AtHeight(float height)
    {
        if (Triangles.Length < 3 * MinBandTriangles) return Triangles;

        var bands = LazyInitializer.EnsureInitialized(ref _bands);
        int band = (int)MathF.Floor(height / BandHeight);

        return bands.GetOrAdd(band, static (index, solid) => solid.Slice(index), this);
    }

    /// <summary>
    /// Keeps triangles whose height interval overlaps the band, allowing one unit on either side for rounding at the boundary.
    /// </summary>
    Vector3[] Slice(int band)
    {
        float bottom = band * BandHeight;
        float lo = bottom - 1;
        float hi = bottom + BandHeight + 1;
        var slice = new List<Vector3>();
        for (int i = 0; i < Triangles.Length; i += 3)
        {
            var a = Triangles[i];
            var b = Triangles[i + 1];
            var c = Triangles[i + 2];
            if (a.Y < lo && b.Y < lo && c.Y < lo) continue;
            if (a.Y > hi && b.Y > hi && c.Y > hi) continue;

            slice.Add(a);
            slice.Add(b);
            slice.Add(c);
        }

        return [.. slice];
    }
}

/// <summary>
/// Counters of what a gather found, for logs and the debug tool.
/// </summary>
internal sealed class GatherStats
{
    /// <summary>
    /// Placed buildings, their parts with collision and the shapes taken; foliage instances, shapes, meshes and cutters; collision files that
    /// were missing.
    /// </summary>
    public int Buildings, PartsWithCollision, Shapes, FoliageInstances, FoliageShapes, FoliageMeshes, FoliageCutters, MissingFiles;
    /// <summary>
    /// Triangles added by kind: walkable, cutting, terrain and water.
    /// </summary>
    public int WalkableTriangles, CuttingTriangles, TerrainTriangles, WaterTriangles;
    /// <summary>
    /// Carvers, door painters, door seeds, seeds dropped, wall seeds, solids and map features added.
    /// </summary>
    public int Carvers, Painters, DoorSeeds, SeedsDropped, WallSeeds, Solids, MapFeatures;
}

/// <summary>
/// Everything the navmesh builder needs for one zone (docs/game/pathfinding.md, "What our builder needs"): triangles in world space (Y up,
/// counter-clockwise seen from outside, so Recast's normal test works) with a per-triangle area, carvers, door painters and seed points.
/// </summary>
internal sealed class ZoneGeometry
{
    /// <summary>
    /// A geometry with its own triangle storage.
    /// </summary>
    public ZoneGeometry() : this(null)
    {
    }

    /// <summary>
    /// A worker may lend the three large lists until it finishes building the zone.
    /// </summary>
    internal ZoneGeometry(ZoneTriangleBuffer? buffer)
    {
        Vertices = buffer?.Vertices ?? [];
        Indices = buffer?.Indices ?? [];
        Areas = buffer?.Areas ?? [];
    }

    /// <summary>
    /// The zone the geometry was gathered for.
    /// </summary>
    public required ZoneCoordinate Zone { get; init; }

    /// <summary>
    /// World box of the zone (X and Z); triangles reach <see cref="Margin"/> beyond it.
    /// </summary>
    public Vector2 ZoneMin { get; init; }

    /// <summary>
    /// The largest X and Z of the zone's world box.
    /// </summary>
    public Vector2 ZoneMax { get; init; }

    /// <summary>
    /// How far (units) the triangles reach beyond the zone's box.
    /// </summary>
    public float Margin { get; init; }

    /// <summary>
    /// The lowest vertex height added so far (<see cref="AddVertex"/>); <see cref="float.MaxValue"/> before the first.
    /// </summary>
    public float MinY { get; set; } = float.MaxValue;

    /// <summary>
    /// The highest vertex height added so far (<see cref="AddVertex"/>); <see cref="float.MinValue"/> before the first.
    /// </summary>
    public float MaxY { get; set; } = float.MinValue;

    /// <summary>
    /// x, y, z per vertex.
    /// </summary>
    public List<float> Vertices { get; }

    /// <summary>
    /// Three vertex indices per triangle.
    /// </summary>
    public List<int> Indices { get; }

    /// <summary>
    /// One <see cref="NavArea"/> per triangle.
    /// </summary>
    public List<byte> Areas { get; }

    /// <summary>
    /// Volumes that remove the walkable mesh inside them (interior hulls, foliage cutters, convex obstacles).
    /// </summary>
    public List<NavVolume> Carvers { get; } = [];

    /// <summary>
    /// Closed convex shapes of walkable parts: the walkable spans inside them are removed.
    /// </summary>
    public List<NavSolid> Solids { get; } = [];

    /// <summary>
    /// Placed triangle meshes of map features, walkable foliage and open walkable buildings: the walkable spans inside them are removed
    /// (<see cref="NavMeshSolid"/>).
    /// </summary>
    public List<NavMeshSolid> MeshSolids { get; } = [];

    /// <summary>
    /// Door hulls: walkable cells inside become <see cref="NavArea.Door"/>.
    /// </summary>
    public List<NavVolume> Painters { get; } = [];

    /// <summary>
    /// Exterior doors' markers at the height of the door shape's centre, until every surface is gathered (then, dropped, they become
    /// <see cref="Seeds"/>).
    /// </summary>
    public List<Vector3> DoorMarkers { get; } = [];

    /// <summary>
    /// The first doors of the gates placed in the zone (placement key, door record, door frame, node), until every surface is gathered (then they
    /// become <see cref="GateSides"/>).
    /// </summary>
    public List<(string Building, Meitou.Data.GameRecord Door, Meitou.Data.World.DoorFrame Frame, Matrix4x4 Node)> GateDoors { get; } = [];

    /// <summary>
    /// The side points of the zone's gates (<see cref="GateSide"/>), made from <see cref="GateDoors"/>.
    /// </summary>
    public List<GateSide> GateSides { get; } = [];

    /// <summary>
    /// The first doors of the zone's other buildings with an interior (placement key, door record, door frame, node), until every surface is
    /// gathered (then their outer markers become <see cref="CodePoints"/>).
    /// </summary>
    public List<(string Building, Meitou.Data.GameRecord Door, Meitou.Data.World.DoorFrame Frame, Matrix4x4 Node)> CodeDoors { get; } = [];

    /// <summary>
    /// Where the zone's buildings with an interior read their own gate code (<see cref="BuildingCodePoint"/>): the outer markers of
    /// <see cref="CodeDoors"/>, and the positions of those without a door.
    /// </summary>
    public List<BuildingCodePoint> CodePoints { get; } = [];

    /// <summary>
    /// Seed points: regions of the mesh near one stay, the rest is pruned (docs/game/pathfinding.md, Generator "Seeds" and `regionPruningSettings`).
    /// </summary>
    public List<Vector3> Seeds { get; } = [];

    /// <summary>
    /// How many of the first <see cref="Seeds"/> stand on a gathered surface (the exterior door markers, dropped as the original drops them): the
    /// pruner matches them within the original's seed distance in height too, not the slack an authored height needs.
    /// </summary>
    public int SurfaceSeeds { get; set; }

    /// <summary>
    /// For an interior mesh: its building's first shopkeeper or general node, else (no door either) the original's ray seed on its floor, the seed
    /// when <see cref="Seeds"/> (the inner door markers) find nothing (docs/game/pathfinding.md, "Interior seeds").
    /// </summary>
    public List<Vector3> NodeSeeds { get; } = [];

    /// <summary>
    /// For an interior mesh: the convex hull of the building interior mask; the mesh is clipped to it (or to the union of
    /// <see cref="InteriorPieces"/> when the mask has more than one trigger shape).
    /// </summary>
    public NavVolume? InteriorHull { get; init; }

    /// <summary>
    /// For an interior mesh whose mask has more than one trigger shape: each shape's plan polygon, so the mesh is clipped to their union instead
    /// of their merged convex hull. Empty for a single-shape mask (clipped by <see cref="InteriorHull"/>'s carvers).
    /// </summary>
    public IReadOnlyList<Vector2[]> InteriorPieces { get; init; } = [];

    /// <summary>
    /// The cut of each of <see cref="InteriorPieces"/>, null for a shape that is not convex (clipped in plan only).
    /// </summary>
    public IReadOnlyList<NavHullCut?> InteriorPieceCuts { get; init; } = [];

    /// <summary>
    /// For an interior mesh: the <see cref="Meitou.Data.World.BuildingKey"/> of the building it belongs to.
    /// </summary>
    public string? InteriorOf { get; init; }

    /// <summary>
    /// For an interior mesh: which way each of the building's own doors leads, by the id its painters carry.
    /// </summary>
    public Dictionary<string, DoorSide> DoorSides { get; } = [];

    /// <summary>
    /// For an interior clipped at a zone border: no seed keeps nothing (instead of the largest region); the part is kept from the neighbour's border
    /// (<see cref="ZoneKeptClosure"/>).
    /// </summary>
    public bool ClippedAtBorder { get; init; }

    /// <summary>
    /// Debug (the navmesh tool): when set, every part's triangle range is recorded in <see cref="PartRanges"/>.
    /// </summary>
    public bool TrackParts { get; init; }

    /// <summary>
    /// Debug: per part with collision, its owner and part names, collision path and the triangles [First, Last) it emitted.
    /// </summary>
    public List<(string Owner, string Part, string Path, int First, int Last)> PartRanges { get; } = [];

    /// <summary>
    /// For the interior of a destroyed building: its ground floor is kept besides what its seed reaches
    /// (<see cref="SeedPruner.DestroyedFloorBand"/>), and it is joined to the exterior along its hull (docs/game/pathfinding.md,
    /// "Destroyed interiors").
    /// </summary>
    public bool InteriorDestroyed { get; init; }

    /// <summary>
    /// For the interior of a destroyed building with a <c>destroyed boundary</c>: that wall ring's cross-section, the outline of the ruin's floor
    /// (its ruined walls have no collision); only polygons inside it are kept (docs/game/pathfinding.md, "Destroyed interiors").
    /// </summary>
    public List<(Vector2 A, Vector2 B)>? DestroyedOutline { get; init; }

    /// <summary>
    /// For the interior of an intact building without doors (an open doorway, e.g. the Hive Commune Hut), or of a ruin: joined to the exterior
    /// wherever their edges meet on the hull's line (docs/game/pathfinding.md, "Door joins").
    /// </summary>
    public bool InteriorDoorless { get; init; }

    /// <summary>
    /// For a zone's exterior mesh: its heightmap samples (safe from the tile threads); walkable spans deep under the terrain are removed.
    /// </summary>
    public HeightWindow? Ground { get; init; }

    /// <summary>
    /// The range of triangles (in triangle numbers) that came from buildings; for the seed rays.
    /// </summary>
    public int BuildingFirstTriangle, BuildingLastTriangle;

    /// <summary>
    /// The triangle ranges of the exterior's floor-0 and floor-1 building parts (groups 9 and 10), what the seed ray rule tests; in an interior, its
    /// floor-0 parts (group 9), what the origin ray seed tests.
    /// </summary>
    public List<(int First, int Last)> FloorRanges { get; } = [];

    /// <summary>
    /// The triangle ranges of the exterior's floor-0 building parts (group 9), what a gate door's inner marker is dropped onto.
    /// </summary>
    public List<(int First, int Last)> Floor0Ranges { get; } = [];

    /// <summary>
    /// The triangle ranges of what the original's ground seed ray meets besides the terrain (FUN_1403d8ac0, mask 0x84244): floor-0 building parts
    /// (group 9) and furniture on floor 0 (19), foliage collision (6 and 14) and map features (14).
    /// </summary>
    public List<(int First, int Last)> GroundCoverRanges { get; } = [];

    /// <summary>
    /// Hash of the zone's buildings (placement, rotation, record), the cache key of the built mesh (<see cref="ZoneGeometryGatherer.BuildingHash"/>);
    /// 0 for an interior mesh.
    /// </summary>
    public uint BuildingHash { get; set; }

    /// <summary>
    /// What the gather found, for logs and the debug tool.
    /// </summary>
    public GatherStats Stats { get; } = new();

    /// <summary>
    /// The number of triangles added.
    /// </summary>
    public int TriangleCount => Indices.Count / 3;

    /// <summary>
    /// Adds a vertex and widens <see cref="MinY"/> / <see cref="MaxY"/> to it; its index.
    /// </summary>
    public int AddVertex(Vector3 p)
    {
        int i = Vertices.Count / 3;
        Vertices.Add(p.X);
        Vertices.Add(p.Y);
        Vertices.Add(p.Z);
        if (p.Y < MinY) MinY = p.Y;

        if (p.Y > MaxY) MaxY = p.Y;

        return i;
    }

    /// <summary>
    /// Adds a triangle of vertices <paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/> with its area.
    /// </summary>
    public void AddTriangle(int a, int b, int c, byte area)
    {
        Indices.Add(a);
        Indices.Add(b);
        Indices.Add(c);
        Areas.Add(area);
    }
}
