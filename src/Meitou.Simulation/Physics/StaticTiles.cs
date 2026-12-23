using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Physics;

/// <summary>
/// The static ground and building tiles of a Bepu scene, made around the moving bodies and dropped when no body needed them for a while: a tile's
/// ground is a mesh of the environment's heights, its buildings one mesh of the environment's collision triangles. The ragdolls' scene and the
/// mods' scenes each keep their own (their scenes step on different clocks).
/// </summary>
public sealed class StaticTiles(BepuPhysics.Simulation simulation, BufferPool pool)
{
    /// <summary>
    /// Creates a tile set that shares <paramref name="buildingStatics"/> with its scene's contact filter so indoor bodies (group 4) can tell
    /// building statics from terrain and exterior map features.
    /// </summary>
    internal StaticTiles(BepuPhysics.Simulation simulation, BufferPool pool, HashSet<int> buildingStatics) : this(simulation, pool) =>
        _buildingStatics = buildingStatics;
    /// <summary>
    /// Tile edge and ground cell spacing in world units. A tile's ground is a mesh of <see cref="Cell"/>-unit cells (the heightmap's samples are 18
    /// units apart: finer cells only tessellate the same bilinear patches). Engine choice: the Bepu mesh build is nearly all of a tile's cost,
    /// 0.45 ms at 2-unit cells (512 triangles), and a zone's downed characters arriving together asked for 80-100 tiles in one tick.
    /// </summary>
    public const float TileSize = RagdollSystem.TileSize, Cell = 4;
    /// <summary>
    /// Ticks a tile outlives its last use: a tile no moving body has needed for this many ticks is removed (engine choice: a minute, so a camera
    /// flight back to a zone finds the tiles its bodies used; a tile is a few KB).
    /// </summary>
    public const int TileLife = 1800;
    /// <summary>
    /// A tile's building mesh counts this many tile units of the budget: a town tile's is 2 ms against a ground mesh's 0.12 (**Observed**, headless
    /// flight probe).
    /// </summary>
    public const int BuildingUnits = 4;

    /// <summary>
    /// Whether a tile's building mesh also holds all foliage collision (<see cref="IRagdollEnvironment.Foliage"/>: non-walkable rocks, trees and
    /// cutter posts), for a mod's own bodies; the ragdolls' tiles leave group-6 foliage out and take group-14 walkable foliage alongside map features
    /// in <see cref="Tile.Features"/> (docs/game/ragdolls.md "Collision groups").
    /// </summary>
    public bool IncludeFoliage { get; init; }

    /// <summary>
    /// A static tile: its ground mesh, its building mesh and when it was last used.
    /// </summary>
    sealed class Tile
    {
        /// <summary>
        /// The tile's ground static, its building static, and its map-feature static (group 14).
        /// </summary>
        public StaticHandle Ground, Buildings, Features;
        /// <summary>
        /// The shapes of the ground, of the buildings, and of the map features.
        /// </summary>
        public TypedIndex GroundShape, BuildingShape, FeatureShape;
        /// <summary>
        /// Whether the tile has a building mesh, a map-feature mesh, and whether its buildings/features are still to be asked for.
        /// </summary>
        public bool HasBuildings, HasFeatures, BuildingsPending;
        /// <summary>
        /// The environment's <see cref="IRagdollEnvironment.Generation"/> the buildings were asked at.
        /// </summary>
        public int Generation;
        /// <summary>
        /// The environment's <see cref="IRagdollEnvironment.GroundGeneration"/> the ground was built at.
        /// </summary>
        public int GroundGeneration;
        /// <summary>
        /// The tick the tile was last used at.
        /// </summary>
        public long Used;
    }

    /// <summary>
    /// The tiles by tile coordinates.
    /// </summary>
    readonly Dictionary<(int X, int Z), Tile> _tiles = [];
    /// <summary>
    /// The building statics of the tiles (a ray's hit on one is a building's floor, not the terrain or a map feature).
    /// </summary>
    readonly HashSet<int> _buildingStatics = [];
    /// <summary>
    /// A scratch list of a tile's map-feature triangles.
    /// </summary>
    readonly List<Vector3> _gatheredFeatures = [];
    /// <summary>
    /// A scratch list of the tiles a sweep removes.
    /// </summary>
    readonly List<(int X, int Z)> _stale = [];
    /// <summary>
    /// A scratch list of a tile's building triangles.
    /// </summary>
    readonly List<Vector3> _gathered = [];

    /// <summary>
    /// The number of tiles.
    /// </summary>
    public int Count => _tiles.Count;

    /// <summary>
    /// Whether <paramref name="handle"/> is a tile's building mesh (false: its ground, or no tile's).
    /// </summary>
    public bool IsBuilding(StaticHandle handle) => _buildingStatics.Contains(handle.Value);

    /// <summary>
    /// Makes sure the tiles round <paramref name="centre"/> within <paramref name="reach"/> exist (ground from <paramref name="environment"/>),
    /// marked used at <paramref name="tick"/>, within <paramref name="budget"/> tile units (a ground mesh 1, a building mesh
    /// <see cref="BuildingUnits"/>; spent as it goes): a tile the budget does not reach stays missing or without its buildings until a later call, so
    /// a zone's tiles arriving together cost a few ticks, not one.
    /// </summary>
    public void Cover(Vector3 centre, float reach, IRagdollEnvironment environment, long tick, ref int budget)
    {
        var (x0, x1, z0, z1) = Span(centre, reach);
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                if (CoverTile(x, z, centre.Y, environment, ref budget) is { } tile) tile.Used = tick;
            }
        }
    }

    /// <summary>
    /// The tile at (<paramref name="x"/>, <paramref name="z"/>), made, or made again on a changed ground, or its buildings asked again on changed
    /// collision, as far as <paramref name="budget"/> reaches; null when it is missing and the budget does not reach it.
    /// </summary>
    Tile? CoverTile(int x, int z, float nearY, IRagdollEnvironment environment, ref int budget)
    {
        if (_tiles.TryGetValue((x, z), out var tile) && tile.GroundGeneration != environment.GroundGeneration && budget > 0)
        {
            // The ground changed under it (a terrain patch): made again, the old tile standing until the budget reaches it.
            RemoveTile(tile);
            _tiles.Remove((x, z));
            tile = null;
        }

        if (tile is null)
        {
            if (budget <= 0) return null;

            budget--;
            return _tiles[(x, z)] = MakeTile(x, z, nearY, environment, ref budget);
        }

        // Collision that changed since the tile's buildings were built (a building placed or ruined): asked again, the old mesh standing until the
        // new one is ready.
        if (tile.Generation != environment.Generation) (tile.Generation, tile.BuildingsPending) = (environment.Generation, true);
        if (tile.BuildingsPending && budget > 0 && AddBuildings(tile, new Vector3(x * TileSize, 0, z * TileSize), environment))
            budget -= BuildingUnits;

        return tile;
    }

    /// <summary>
    /// As <see cref="Cover(Vector3, float, IRagdollEnvironment, long, ref int)"/> without a budget (the warm-up, tests).
    /// </summary>
    public void Cover(Vector3 centre, float reach, IRagdollEnvironment environment, long tick)
    {
        int budget = int.MaxValue;
        Cover(centre, reach, environment, tick, ref budget);
    }

    /// <summary>
    /// Whether every tile round <paramref name="centre"/> within <paramref name="reach"/> exists with its buildings known (not
    /// <see cref="Tile.BuildingsPending"/>): a body that starts on a tile whose floors are not there yet falls through them to the ground below
    /// (Observed: a knocked-out character on a town gate's walkway, the zone's collision still being read).
    /// </summary>
    public bool Covered(Vector3 centre, float reach)
    {
        var (x0, x1, z0, z1) = Span(centre, reach);
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
                if (!_tiles.TryGetValue((x, z), out var tile) || tile.BuildingsPending) return false;
        }

        return true;
    }

    /// <summary>
    /// Removes the tiles not used for a while.
    /// </summary>
    public void Sweep(long tick)
    {
        _stale.Clear();
        foreach (var (key, tile) in _tiles) if (tick - tile.Used > TileLife) _stale.Add(key);
        _stale.Sort();
        foreach (var key in _stale)
        {
            RemoveTile(_tiles[key]);
            _tiles.Remove(key);
        }
    }

    /// <summary>
    /// The tile coordinates round <paramref name="centre"/> within <paramref name="reach"/>.
    /// </summary>
    static (int X0, int X1, int Z0, int Z1) Span(Vector3 centre, float reach) =>
        ((int)MathF.Floor((centre.X - reach) / TileSize), (int)MathF.Floor((centre.X + reach) / TileSize),
            (int)MathF.Floor((centre.Z - reach) / TileSize), (int)MathF.Floor((centre.Z + reach) / TileSize));

    /// <summary>
    /// Makes a tile: its ground mesh from the environment's heights, and its buildings when the budget allows.
    /// </summary>
    Tile MakeTile(int tx, int tz, float nearY, IRagdollEnvironment environment, ref int budget)
    {
        var origin = new Vector3(tx * TileSize, 0, tz * TileSize);
        var tile = new Tile { Generation = environment.Generation, GroundGeneration = environment.GroundGeneration };
        tile.GroundShape = simulation.Shapes.Add(new Mesh(GroundTriangles(origin, nearY, environment), Vector3.One, pool));
        tile.Ground = simulation.Statics.Add(new StaticDescription(origin, Quaternion.Identity, tile.GroundShape));

        // Its buildings when the budget allows, else on a later cover (the tile asks again while BuildingsPending).
        tile.BuildingsPending = true;
        if (budget > 0 && AddBuildings(tile, origin, environment)) budget -= BuildingUnits;
        return tile;
    }

    /// <summary>
    /// A tile's ground triangles from the environment's heights, in the tile's own space.
    /// </summary>
    Buffer<Triangle> GroundTriangles(Vector3 origin, float nearY, IRagdollEnvironment environment)
    {
        const int n = (int)(TileSize / Cell);
        var heights = new float[(n + 1) * (n + 1)];
        for (int i = 0; i <= n; i++)
        {
            for (int k = 0; k <= n; k++)
                heights[i * (n + 1) + k] = environment.GroundHeight(origin.X + i * Cell, origin.Z + k * Cell, nearY);
        }

        pool.Take<Triangle>(n * n * 2, out var triangles);
        int t = 0;
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < n; k++)
            {
                Vector3 P(int a, int b) => new(a * Cell, heights[a * (n + 1) + b], b * Cell);

                // Wound so the face looks up (Bepu's triangles collide on one side).
                triangles[t++] = new Triangle(P(i, k), P(i + 1, k), P(i, k + 1));
                triangles[t++] = new Triangle(P(i + 1, k), P(i + 1, k + 1), P(i, k + 1));
            }
        }

        return triangles;
    }

    /// <summary>
    /// The buildings' triangles of a tile (and the foliage's, <see cref="IncludeFoliage"/>), once they are all known (until then the tile has ground
    /// only and asks again); true when a mesh was built (the budget's charge).
    /// </summary>
    bool AddBuildings(Tile tile, Vector3 origin, IRagdollEnvironment environment)
    {
        _gathered.Clear();
        _gatheredFeatures.Clear();
        var far = origin + new Vector3(TileSize, 0, TileSize);
        tile.BuildingsPending = !environment.Buildings(origin, far, _gathered);
        if (!environment.Features(origin, far, _gatheredFeatures)) tile.BuildingsPending = true;
        if (!IncludeFoliage && !environment.WalkableFoliage(origin, far, _gatheredFeatures)) tile.BuildingsPending = true;
        if (IncludeFoliage && !environment.Foliage(origin, far, _gathered)) tile.BuildingsPending = true;
        if (tile.BuildingsPending) return false;

        bool changed = false;
        if (_gathered.Count < 3)
        {
            if (tile.HasBuildings)
            {
                RemoveBuildings(tile);
                changed = true;
            }
        }
        else
        {
            if (tile.HasBuildings) RemoveBuildings(tile);
            tile.BuildingShape = simulation.Shapes.Add(new Mesh(DoubleSided(_gathered, origin), Vector3.One, pool));
            tile.Buildings = simulation.Statics.Add(new StaticDescription(origin, Quaternion.Identity, tile.BuildingShape));
            _buildingStatics.Add(tile.Buildings.Value);
            tile.HasBuildings = true;
            changed = true;
        }

        if (_gatheredFeatures.Count < 3)
        {
            if (tile.HasFeatures)
            {
                RemoveFeatures(tile);
                changed = true;
            }
        }
        else
        {
            if (tile.HasFeatures) RemoveFeatures(tile);
            tile.FeatureShape = simulation.Shapes.Add(new Mesh(DoubleSided(_gatheredFeatures, origin), Vector3.One, pool));
            tile.Features = simulation.Statics.Add(new StaticDescription(origin, Quaternion.Identity, tile.FeatureShape));
            tile.HasFeatures = true;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Builds a double-sided Bepu triangle buffer in tile-local space from world-space triangles (the files' windings are not trusted, and a body
    /// may meet a wall or floor from either side).
    /// </summary>
    Buffer<Triangle> DoubleSided(List<Vector3> source, Vector3 origin)
    {
        int count = source.Count / 3;
        pool.Take<Triangle>(count * 2, out var mesh);
        for (int i = 0; i < count; i++)
        {
            Vector3 a = source[3 * i] - origin, b = source[3 * i + 1] - origin, c = source[3 * i + 2] - origin;
            mesh[2 * i] = new Triangle(a, b, c);
            mesh[2 * i + 1] = new Triangle(a, c, b);
        }

        return mesh;
    }

    /// <summary>
    /// Removes a tile's building mesh.
    /// </summary>
    void RemoveBuildings(Tile tile)
    {
        _buildingStatics.Remove(tile.Buildings.Value);
        simulation.Statics.Remove(tile.Buildings);
        simulation.Shapes.RemoveAndDispose(tile.BuildingShape, pool);
        tile.HasBuildings = false;
    }

    /// <summary>
    /// Removes a tile's map-feature mesh.
    /// </summary>
    void RemoveFeatures(Tile tile)
    {
        simulation.Statics.Remove(tile.Features);
        simulation.Shapes.RemoveAndDispose(tile.FeatureShape, pool);
        tile.HasFeatures = false;
    }

    /// <summary>
    /// Removes a tile's ground, building, and map-feature meshes.
    /// </summary>
    void RemoveTile(Tile tile)
    {
        simulation.Statics.Remove(tile.Ground);
        simulation.Shapes.RemoveAndDispose(tile.GroundShape, pool);
        if (tile.HasBuildings) RemoveBuildings(tile);
        if (tile.HasFeatures) RemoveFeatures(tile);
    }
}
