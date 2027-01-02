using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// <see cref="IWalkability"/> over the loaded zone meshes. Where a zone's mesh is not there yet (it is built on a worker thread,
/// <see cref="NavMeshService"/>) the open-ground stand-in answers, so the simulation never waits. The world is swapped as a whole (immutable
/// snapshots), so every method is safe from any thread.
/// </summary>
public sealed partial class NavmeshWalkability : IWalkability
{
    /// <summary>
    /// The terrain height function, for points the loaded zones' heightmaps do not cover.
    /// </summary>
    readonly Func<float, float, float> _ground;
    /// <summary>
    /// The stand-in that answers outside the loaded zones (open ground over the terrain by default).
    /// </summary>
    readonly IWalkability _fallback;
    /// <summary>
    /// The loaded zones' meshes; replaced whole by <see cref="SetWorld"/>, read once per call.
    /// </summary>
    volatile NavWorld _world = NavWorld.Empty;

    /// <summary>
    /// Filter bound to one immutable mesh set. Concurrent searches can finish on the old set while the next one is installed.
    /// </summary>
    sealed class InteriorFilter(NavWorld world, NavmeshWalkability owner)
    {
        /// <summary>
        /// The meshes whose zone slots the filter accepts.
        /// </summary>
        internal NavWorld World { get; } = world;

        /// <summary>
        /// One delegate for all searches on these meshes. Door state is read at the time of each query.
        /// </summary>
        internal Func<NavRef, bool> Skip { get; } = face => owner.Filtered(world, face);
    }

    /// <summary>
    /// The last mesh set queried for an interior.
    /// </summary>
    volatile InteriorFilter? _interiorFilter;

    /// <param name="routeTerrain">Makes the finer height function the long-range grid is built from (<see cref="CoarseRoute"/>); null:
    /// <paramref name="terrainHeight"/>.</param>
    /// <param name="routeObstacles">Makes the building footprints the long-range grid avoids; null: none.</param>
    public NavmeshWalkability(Func<float, float, float> terrainHeight, IWalkability? fallback = null, Func<Func<float, float,
            float>>? routeTerrain = null,
        Func<IReadOnlyList<Vector2[]>>? routeObstacles = null)
    {
        _ground = terrainHeight;
        this._fallback = fallback ?? new OpenGroundWalkability(terrainHeight);
        _coarse = new Lazy<CoarseRoute>(() => new CoarseRoute(terrainHeight, routeTerrain, routeObstacles) { Ground = RouteGround });
    }

    /// <summary>
    /// The navmesh walkability behind <paramref name="walk"/> (the simulation holds it through <see cref="NavAdapter"/>); null for a stand-in.
    /// </summary>
    internal static NavmeshWalkability? Of(IWalkability walk) => walk switch { NavmeshWalkability n => n, NavAdapter a => a.Navmesh, _ => null };

    /// <summary>
    /// The doors' run-time state; shared with every query made through this object.
    /// </summary>
    public NavDoors Doors { get; } = new();

    /// <summary>
    /// Where the buildings' doors are (<see cref="NavDoorGeometry"/>); null until a <see cref="NavSystem"/> gives it the data.
    /// </summary>
    public NavDoorGeometry? DoorGeometry { get; internal set; }

    /// <summary>
    /// The loaded zones' meshes now (a snapshot: it does not change under the caller).
    /// </summary>
    public NavWorld World => _world;

    /// <summary>
    /// Replaces the loaded meshes; only <see cref="NavMeshService"/> calls it, under its publish lock. The goals remembered as unreachable go with
    /// the old world.
    /// </summary>
    internal void SetWorld(NavWorld value)
    {
        if (ReferenceEquals(_world, value)) return;

        if (value.ZoneCount > 0) value.PlansSquares = _plansFinely;
        _world = value;
        _interiorFilter = null;

        // An entry is only ever read for the world it was found on (Remembered), and it holds that world: left in, each kept every mesh of its
        // world alive, a dropped zone's too, until the table's own limits cleared it.
        _unreachable.Clear();
        _doorShuts.Clear();
        Interlocked.Exchange(ref _groundKept, 0);
    }

    /// <summary>
    /// Keeps the pruned region a point stands on (<see cref="NavMeshService.KeepAt"/>); true when the world changed. Set by <see cref="NavSystem"/>.
    /// </summary>
    internal Func<Vector3, bool>? KeepStanding { get; set; }

    /// <summary>
    /// How far (in height) a walkable collision surface may be from the mesh for its height to be used instead, and the terrain's where no collision
    /// surface is near (engine choices). The mesh is a simplified surface: about 0.5 off on the flat, but a polygon is planar only between its
    /// corners, so over stairs, ramps and steep slopes it can be 15 off (Observed: the Hub's gate stairs and the ramp north of it). The terrain and
    /// the walkable collision (<see cref="NavSurfaces"/>) are exact.
    /// </summary>
    public const float SnapRange = 16, TerrainSnapRange = 30;

    /// <summary>
    /// How far (units) above the water's height a polygon over flooded ground still counts as the water surface (engine choice: Observed 100..104).
    /// </summary>
    public const float WaterSurfaceBand = 6;

    /// <summary>
    /// How far above a character's height a surface may be and still be the one it stands on (engine choice): above the 5-unit climb, below a storey,
    /// so a walkway or upper floor overhead is not taken for the ground.
    /// </summary>
    public const float StandRise = 12;

    /// <summary>
    /// How far below a character's height a surface may be and still be stepped onto (engine choice, as <see cref="StandRise"/>): the ground showing
    /// through a hole furniture cuts in a building's floor mesh is not (Observed: 22..28 under the Hub's Storm House floor, where walkers fell
    /// through).
    /// </summary>
    public const float StandDrop = 12;

    /// <summary>
    /// How far (units) off the mesh a walker may stand on the polygon beside it (engine choice: a path hugs corners and edges exactly, and a step can
    /// graze past them).
    /// </summary>
    public const float EdgeTolerance = 2;

    /// <summary>
    /// How far (units) round a point <see cref="NearMeshEnd"/> looks for the mesh's end (engine choice: past <see cref="EdgeTolerance"/>).
    /// </summary>
    const float MeshEndReach = 2.5f;

    /// <summary>
    /// How far (units) in height from the edge's height the polygon <see cref="OverAir"/> asks of may be (engine choice: the polygon's own height).
    /// </summary>
    const float EdgeHeightSlack = 2;

    /// <summary>
    /// This thread's list for the heights of the mesh layers at a point.
    /// </summary>
    [ThreadStatic] static List<float>? s_scratch;

    /// <summary>
    /// This thread's list for the heights round a point (<see cref="NearMeshEnd"/>), apart from <see cref="s_scratch"/>, which its caller walks.
    /// </summary>
    [ThreadStatic] static List<float>? s_around;

    /// <summary>
    /// The terrain height: the loaded zone's own heightmap samples, else the terrain function (whose grid may be coarse far from the start).
    /// </summary>
    float Ground(NavWorld w, float x, float z) => w.TryTerrain(x, z, out float h) ? h : _ground(x, z);

    /// <summary>
    /// The height a character stands at: the highest walkable surface there, each mesh polygon put on the real surface it stands for
    /// (<see cref="Snap"/>); the terrain's off the mesh. Movement uses the overload with the character's height, which picks the floor under it where
    /// floors are stacked.
    /// </summary>
    public float GroundHeight(float x, float z) => TryStand(_world, x, z, float.PositiveInfinity, out float y) ? y : Ground(_world, x, z);

    /// <summary>
    /// As <see cref="GroundHeight(float, float)"/>, for a character at height <paramref name="nearY"/>: the highest surface at most
    /// <see cref="StandRise"/> above it.
    /// </summary>
    public float GroundHeight(float x, float z, float nearY) => TryStand(_world, x, z, nearY, out float y) ? y : Ground(_world, x, z);

    /// <inheritdoc/>
    public float TerrainHeight(float x, float z) => Ground(_world, x, z);

    /// <inheritdoc/>
    public float BuildingGround(float x, float z)
    {
        // The cell of the original's grid: every other heightmap sample, which is what the route ground reads from an even sample on.
        const float cell = 2 * WorldLayout.SampleSpacing;
        var min = new Vector2(
            MathF.Floor((x + WorldLayout.HalfWorldSize) / cell) * cell - WorldLayout.HalfWorldSize,
            MathF.Floor((z + WorldLayout.HalfWorldSize) / cell) * cell - WorldLayout.HalfWorldSize);

        float ground = RouteGround is { } read ? read(min, min + new Vector2(cell))(x, z) : TerrainHeight(x, z);
        return MathF.Max(ground, TerrainHeightmap.BuildingGroundFloor);
    }

    /// <inheritdoc/>
    public bool AwaitsMesh(float x, float z) => !_world.Contains(WorldLayout.ZoneOf(x, z));

    /// <summary>
    /// How far under a character a walkable collision surface is still the floor it stands on in the water (engine choice: the 5-unit climb;
    /// Observed: the Lost Armory's floor 0.3 under its mesh).
    /// </summary>
    public const float WaterFloorReach = 5;

    /// <inheritdoc cref="IWalkability.WaterBed"/>
    public float WaterBed(float x, float z, float y)
    {
        var w = _world;
        float terrain = Ground(w, x, z);
        bool floor = w.TrySurfaceNear(x, z, y, WaterFloorReach, out float s, out bool beside) && !beside && s > terrain;
        return floor ? s : terrain;
    }

    /// <inheritdoc/>
    public bool IsWalkable(float x, float z)
    {
        var w = _world;
        if (!w.Contains(WorldLayout.ZoneOf(x, z))) return _fallback.IsWalkable(x, z);
        return w.TryGroundHeight(x, z, out _);
    }

    /// <summary>
    /// Whether there is a surface at (x, z) no more than <see cref="StandRise"/> above <paramref name="nearY"/> (a wall top beside the
    /// walker is not) nor
    /// <see cref="StandDrop"/> below it (the ground under a floor is not).
    /// </summary>
    public bool IsWalkable(float x, float z, float nearY)
    {
        var w = _world;
        if (!w.Contains(WorldLayout.ZoneOf(x, z))) return _fallback.IsWalkable(x, z);
        return TryStand(w, x, z, nearY, out _, out bool reachable) && reachable;
    }

    /// <summary>
    /// As <see cref="IsWalkable(float, float, float)"/>, without the polygon within <see cref="EdgeTolerance"/> nor a floor's edge beside a layer
    /// below it (<see cref="OnlyBeside"/>): a walker that stands only by those is at the edge of a hole in the mesh.
    /// </summary>
    public bool IsOnSurface(float x, float z, float nearY)
    {
        var w = _world;
        if (!w.Contains(WorldLayout.ZoneOf(x, z))) return _fallback.IsWalkable(x, z);
        return TryStand(w, x, z, nearY, out _, out bool reachable, edges: false) && reachable;
    }

    /// <inheritdoc/>
    public Vector3 SurfacePoint(Vector3 at, float inset)
    {
        var w = _world;
        if (!w.Contains(WorldLayout.ZoneOf(at.X, at.Z)) || IsOnSurface(at.X, at.Z, at.Y)) return at;
        if (!w.TryEdgePoint(at.X, at.Z, at.Y, EdgeTolerance, out var edge)) return at;

        // Over the polygon itself (its layer out of reach of the walker's height): no edge to come in from.
        var inward = new Vector2(edge.X - at.X, edge.Z - at.Z);
        float off = inward.Length();
        if (off < 1e-4f) return at;

        inward *= inset / off;
        return new Vector3(edge.X + inward.X, at.Y, edge.Z + inward.Y);
    }

    /// <inheritdoc/>
    public bool TryStand(float x, float z, float nearY, out float y)
    {
        var w = _world;
        if (!TryStand(w, x, z, nearY, out y, out bool reachable))
        {
            y = Ground(w, x, z);
            reachable = false;
        }
        return w.Contains(WorldLayout.ZoneOf(x, z)) ? reachable : _fallback.IsWalkable(x, z);
    }

    /// <inheritdoc/>
    public float? SeatHeight(float x, float z, float y)
    {
        var w = _world;
        if (!TryStand(w, x, z, y, out _, out bool stands) || stands) return null;
        if (WalkableSpots.HiddenHillFloor(this, new Vector3(x, y, z)) is { } floor) return floor;

        var heights = s_scratch!;
        heights.Clear();
        w.HeightsAt(x, z, heights);
        if (heights.Count == 0) return null;

        float nearest = heights[0], top = heights[0];
        foreach (float h in heights)
        {
            if (MathF.Abs(h - y) < MathF.Abs(nearest - y)) nearest = h;
            top = MathF.Max(top, h);
        }

        // Over every face of its column it keeps its height: the floors of a building the save or the world's state adds are not in the mesh yet
        // when its characters are made, and the ground under them would take it.
        return top < y ? null : Snap(w, x, z, nearest, out _);
    }

    /// <summary>
    /// As the other overload, without telling whether a layer was within reach.
    /// </summary>
    bool TryStand(NavWorld w, float x, float z, float nearY, out float y) => TryStand(w, x, z, nearY, out y, out _);

    /// <inheritdoc/>
    public string? InteriorNear(Vector3 at, float reach)
    {
        var w = _world;
        var filter = _interiorFilter;
        if (filter?.World != w) _interiorFilter = filter = new InteriorFilter(w, this);

        if (!w.TryFindPolygon(at, reach, out var face, filter.Skip)) return null;

        var m = w.Mesh(face.Zone);
        return m.BuildingOf is { } of && of[face.Polygon] is var b and >= 0 ? m.BuildingIds![b] : null;
    }

    /// <summary>
    /// Whether the original's door and water filter leaves a face out of a closest-point query: water (face data 3) and a closed door (5).
    /// </summary>
    bool Filtered(NavWorld w, NavRef face)
    {
        var m = w.Mesh(face.Zone);
        byte area = m.Areas[face.Polygon];
        if (NavArea.IsWater(area)) return true;
        return area == NavArea.Door && m.DoorOf is { } of && of[face.Polygon] is var d and >= 0 && Doors.IsClosed(m.DoorIds![d]);
    }

    /// <summary>
    /// <see cref="IWalkability.FloorNear"/>, kept for the loaded world it was found on: the AI asks it of the same spots at every think, and a spot
    /// with no floor near tries every point of the search.
    /// </summary>
    public Vector3? FloorNear(float x, float z, float y, float slack)
    {
        var cache = _floors;
        if (!ReferenceEquals(cache.World, _world)) _floors = cache = new FloorCache(_world);
        if (cache.Found.TryGetValue((x, z, y, slack), out var known)) return known;
        // Counted apart: ConcurrentDictionary.Count takes every lock, and misses come all at once after a swap, from every partition.
        if (Interlocked.Increment(ref cache.Added) > FloorCacheLimit)
        {
            cache.Found.Clear();
            Interlocked.Exchange(ref cache.Added, 0);
        }
        return cache.Found[(x, z, y, slack)] = IWalkability.ScanFloor(this, x, z, y, slack);
    }

    /// <summary>
    /// How many <see cref="FloorNear"/> answers are kept at most (engine choice: well above a town's spots).
    /// </summary>
    const int FloorCacheLimit = 16384;

    /// <summary>
    /// The <see cref="FloorNear"/> answers found on one loaded world.
    /// </summary>
    sealed class FloorCache(NavWorld world)
    {
        /// <summary>
        /// The world the answers were found on; another world starts a new cache.
        /// </summary>
        public readonly NavWorld World = world;
        /// <summary>
        /// The answers by spot, height and slack (null: no floor near).
        /// </summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(float X, float Z, float Y, float Slack), Vector3?> Found = new();
        /// <summary>
        /// Answers added since <see cref="Found"/> was last cleared (a spot asked twice at once counts twice: the limit is loose).
        /// </summary>
        public int Added;
    }

    /// <summary>
    /// The answers for the current world; replaced when the world changes.
    /// </summary>
    volatile FloorCache _floors = new(NavWorld.Empty);

    /// <summary>
    /// The real surface of the highest mesh layer at (x, z) within <see cref="StandRise"/> above <paramref name="nearY"/> and <see cref="StandDrop"/>
    /// below it (by the mesh's height or the real one: on steep stairs the mesh is up to 20 off, and judged by the real height alone the walker's own
    /// layer could fall out of reach and drop it to a floor far below, Observed at Fallen Tower); with none there, the one of a polygon within
    /// <see cref="EdgeTolerance"/> (a walker grazing the edge of a hole in a floor; not when <paramref name="edges"/> is false); else the lowest.
    /// A polygon within <see cref="EdgeTolerance"/> does not count where the point is over air (<see cref="OverAir"/>). <paramref name="reachable"/>:
    /// a layer was within reach. False off the mesh.
    /// </summary>
    bool TryStand(NavWorld w, float x, float z, float nearY, out float y, out bool reachable, bool edges = true)
    {
        var heights = s_scratch ??= [];
        heights.Clear();
        bool offMesh = false;
        w.HeightsAt(x, z, heights);
        if (heights.Count == 0 && edges && float.IsFinite(nearY) && w.TryEdgeHeight(x, z, nearY, EdgeTolerance, out float edgeHeight))
        {
            heights.Add(edgeHeight);
            offMesh = true;
        }

        y = float.MinValue;
        reachable = false;
        if (heights.Count == 0) return false;
        bool near = float.IsFinite(nearY);
        float lowest = float.MaxValue, layer = float.MinValue;
        foreach (float h in heights)
        {
            // Off the mesh past a floor's edge it is air (#1595: a roof terrace's).
            if (offMesh && OverAir(w, x, z, h, nearY)) continue;

            float s = near ? SurfaceNear(w, x, z, h, nearY) : Snap(w, x, z, h, out _);
            if (!edges && OnlyBeside(w, x, z, h, s, nearY)) continue;

            lowest = MathF.Min(lowest, s);
            float reach = MathF.Min(h, s);
            if (reach > nearY + StandRise || reach <= layer || near && MathF.Max(h, s) < nearY - StandDrop) continue;
            layer = reach;
            y = s;
            reachable = true;
        }

        // The edge's surface is the walker's as a layer's is (SurfaceNear): its plain snap could take a top beside the walker's floor (a stair's
        // parapet 18 above its steps, #1587) and lift it there. Past a floor's edge it is air.
        // Off the mesh the loop already tested this exact edge, including the air and reach checks.
        if (!offMesh && !reachable && near && edges && w.TryEdgeHeight(x, z, nearY, EdgeTolerance, out float beside)
            && !OverAir(w, x, z, beside, nearY))
        {
            float s = SurfaceNear(w, x, z, beside, nearY);
            if (MathF.Min(beside, s) <= nearY + StandRise && MathF.Max(beside, s) >= nearY - StandDrop)
                (y, reachable) = (s, true);
        }

        if (reachable) return true;
        if (lowest == float.MaxValue) return false;

        y = lowest;
        return true;
    }

    /// <summary>
    /// Whether a mesh layer at height <paramref name="h"/>, itself out of reach of a character at <paramref name="nearY"/>, has its surface at
    /// <paramref name="s"/> only from a floor's edge beside the spot (<see cref="NavSurfaces.EdgeReach"/>), with neither walkable collision nor the
    /// terrain at that height under it: a stair 15 below the opening in a floor, whose rim is beside it, is not what one over the opening stands on
    /// (#4420).
    /// </summary>
    bool OnlyBeside(NavWorld w, float x, float z, float h, float s, float nearY)
    {
        if (h <= nearY + StandRise && h >= nearY - StandDrop) return false;

        return !w.HasSurfaceUnder(x, z, s, EdgeHeightSlack) && MathF.Abs(Ground(w, x, z) - s) > EdgeHeightSlack;
    }

    /// <summary>
    /// Whether (x, z), off the mesh beside an interior's polygon whose edge is at height <paramref name="h"/>, is over air for a character at
    /// <paramref name="nearY"/>: past the edge of the walkable collision (a surface's edge within <see cref="NavSurfaces.EdgeReach"/>, none under the
    /// point within <see cref="SnapRange"/> of the edge nor within <see cref="StandRise"/> of the character), at the mesh's end (<see cref="NearMeshEnd"/>,
    /// not in a gap a path crosses, <see cref="NavWorld.InGap"/>), with neither the terrain within <see cref="StandDrop"/> of either height nor the
    /// water's surface (docs/game/pathfinding.md, "Interior overhang"). Interiors only: there every part of the building is walkable collision, where an
    /// exterior's mesh also walks the tops of solids and rocks that are not. The character's height is asked too: a stair polygon spanning several
    /// treads lies farther than <see cref="SnapRange"/> from each (Observed: `26.13:748-`'s stair), and a path from a floor down to the ground beyond
    /// its door crosses 12.7 below the floor's edge (`46.16:5402-`).
    /// </summary>
    bool OverAir(NavWorld w, float x, float z, float h, float nearY)
    {
        float t = Ground(w, x, z);
        bool walker = float.IsFinite(nearY);
        if (MathF.Abs(t - h) <= StandDrop || walker && MathF.Abs(t - nearY) <= StandDrop) return false;
        if (t < WorldWater.Height && h < WorldWater.Height + WaterSurfaceBand) return false;
        if (!w.TrySurfaceNear(x, z, h, SnapRange, out _, out bool beside) || !beside) return false;
        if (w.HasSurfaceUnder(x, z, h, SnapRange) || walker && w.HasSurfaceUnder(x, z, nearY, StandRise)) return false;
        if (!w.IsInteriorNear(x, z, h, EdgeTolerance, EdgeHeightSlack)) return false;
        if (w.InGap(x, z, h, EdgeTolerance, StandRise) || walker && w.InGap(x, z, nearY, EdgeTolerance, StandRise)) return false;

        return NearMeshEnd(w, x, z, h);
    }

    /// <summary>
    /// Whether the mesh layer at height <paramref name="h"/> ends within <see cref="MeshEndReach"/> of (x, z): one of eight points round it has no
    /// polygon within <see cref="StandRise"/> of that height. A hole cut in a floor has the floor round it.
    /// </summary>
    static bool NearMeshEnd(NavWorld w, float x, float z, float h)
    {
        var around = s_around ??= [];
        for (int k = 0; k < 8; k++)
        {
            float angle = k * MathF.PI / 4;
            around.Clear();
            w.HeightsAt(x + MeshEndReach * StrictMathF.Cos(angle), z + MeshEndReach * StrictMathF.Sin(angle), around);
            if (!around.Exists(a => MathF.Abs(a - h) <= StandRise)) return true;
        }

        return false;
    }

    /// <summary>
    /// The real surface a mesh height <paramref name="h"/> stands for (<see cref="Snap"/>) to a walker at <paramref name="nearY"/>.
    /// </summary>
    float SurfaceNear(NavWorld w, float x, float z, float h, float nearY)
    {
        float s = Snap(w, x, z, h, out bool beside);
        if (MathF.Abs(s - nearY) <= StandRise) return s;
        float t = Ground(w, x, z);

        // Where the mesh is too far off for its surface to be found (a ramp the polygon cuts under), the surface at the walker's own height, when
        // that is nearer the mesh than what was found (Observed: the terrain 30 below, inside the ramp, at the Great Fortress) or, at or over the
        // mesh, within the terrain snap's reach of it: a polygon spanning a flat top and its slope sags up to ~25 under the top and lies nearer a face
        // inside the rock (Observed: the rock by the Hub's gate, where the original's polygon is flat on the top). Not a floor under the mesh: a
        // stair ramp's polygon 29 over the floor of a large storage box it passes over, whose floor has no polygon there, stood a walk's goal on
        // that floor and its path ended on the ramp (#2912).
        bool surface = w.TrySurfaceNear(x, z, nearY, StandRise, out float own);
        if (surface && (MathF.Abs(own - h) < MathF.Abs(s - h) || own >= h && own - h < TerrainSnapRange)) return own;

        // A walker on the ground along the foot of a raised top whose edge the snap took (nothing is over the spot): the ground, when the mesh is
        // within the terrain snap's reach of it (Observed: a top at 560 over ground at 537 west of Black Desert City, a polygon at 550 by its foot,
        // stopping walkers there).
        if (beside && MathF.Abs(t - nearY) <= StandRise && MathF.Abs(t - h) <= TerrainSnapRange && !HiddenGround(w, x, z, h, t)) return t;

        // A walker on bare ground over a polygon sagging under it however far (a polygon is planar between its corners and spans the terrain's
        // humps): the ground (Observed: 31 under a hillside west of the Hub, zone 19.34, where the original's polygon sags 28 too).
        bool onGround = t <= nearY + StandRise && t >= nearY - StandDrop;
        return !surface && onGround && h < t && !HiddenGround(w, x, z, h, t) ? t : s;
    }

    /// <summary>
    /// Whether the terrain at height <paramref name="t"/> is a hill hidden inside a building: more than <see cref="StandRise"/> over an interior's
    /// polygon at height <paramref name="h"/>. An interior's mesh holds no terrain, so such a polygon is a floor and never ground that sags. Nobody
    /// stands on that hill (Observed: Bark's bar, floor at 174, terrain up to 222 in the room, where drifters walked through the air, #4187).
    /// </summary>
    static bool HiddenGround(NavWorld w, float x, float z, float h, float t) =>
        t - h > StandRise && w.IsInteriorNear(x, z, h, EdgeTolerance, EdgeHeightSlack);

    /// <summary>
    /// The real surface a mesh height <paramref name="h"/> stands for: the walkable collision surface nearest it within <see cref="SnapRange"/>
    /// unless the terrain is nearer; else the terrain within <see cref="TerrainSnapRange"/>; else the mesh's own height. <paramref name="beside"/>:
    /// the surface taken is only beside the spot (its edge within <see cref="NavSurfaces.EdgeReach"/>).
    /// </summary>
    float Snap(NavWorld w, float x, float z, float h, out bool beside)
    {
        beside = false;
        float t = Ground(w, x, z);
        // Over ground under the water a polygon near the water's height is the water surface (the builder's water area): kept, not put on the seabed
        // or a sunken floor, so all of the water is at one height.
        bool waterSurface = t < WorldWater.Height && h < WorldWater.Height + WaterSurfaceBand;
        if (waterSurface) return h;
        float terrain = MathF.Abs(t - h);
        if (w.TrySurfaceNear(x, z, h, MathF.Min(SnapRange, terrain), out float s, out beside)) return s;
        return terrain <= TerrainSnapRange ? t : h;
    }

    /// <summary>
    /// A path for <see cref="NavAgent.Human"/>.
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to) => FindPath(from, to, NavAgent.Human);

    /// <summary>
    /// The long-range router over the terrain, for goals in zones whose navmesh is not loaded (its grid is built on first use).
    /// </summary>
    public CoarseRoute Coarse
    {
        get
        {
            var coarse = _coarse.Value;
            if (coarse.Fine != PlansFinely) coarse.Fine = PlansFinely;
            return coarse;
        }
    }

    /// <summary>
    /// Whether long routes are planned over the terrain between the long-range grid's points as well (<see cref="CoarseRoute.Fine"/>), long searches
    /// by map square first, and a search that runs out of steps is tried again.
    /// </summary>
    public bool PlansFinely
    {
        get => _plansFinely;
        set
        {
            if (_plansFinely == value) return;

            _plansFinely = value;
            if (_world.ZoneCount > 0) _world.PlansSquares = value;

            // Found the other way.
            _unreachable.Clear();
            _doorShuts.Clear();
            Interlocked.Exchange(ref _groundKept, 0);
        }
    }

    volatile bool _plansFinely;
    /// <summary>
    /// Makes <see cref="Coarse"/> on first use, from the terrain and the route factories the constructor was given.
    /// </summary>
    readonly Lazy<CoarseRoute> _coarse;

    /// <summary>
    /// Spacing (units) of the points along a long route tried as the end of its navmesh part (engine choice).
    /// </summary>
    public const float HandoverStep = 150;
    /// <summary>
    /// How far (units) the end of the navmesh part keeps from a zone that is not loaded (engine choice).
    /// </summary>
    public const float HandoverMargin = 120;
    /// <summary>
    /// Straight-line distance (units) past which a trip takes a long route (<see cref="LongRoute"/>) even when both ends lie on loaded zones (engine
    /// choice: about two zones). On a server, which keeps hundreds of zones loaded, one <see cref="NavQuery"/> search across many zones runs to
    /// <see cref="NavQuery.MaxIterations"/> and drops the order as unreachable.
    /// </summary>
    public const float LongRouteReach = 8000;
    /// <summary>
    /// How far (units) along a non-road long route its navmesh part reaches at most (engine choice, as <see cref="Lookahead"/> and
    /// <see cref="Movement.MovementSystem.SpliceReach"/>): with all zones ahead already loaded, an unbounded handover asks <see cref="NavQuery"/>
    /// for the whole trip at once and runs to <see cref="NavQuery.MaxIterations"/>.
    /// </summary>
    public const float LongHandover = Lookahead;

    /// <summary>
    /// A path for a given agent (footprint radius, water cost, closed doors, road preference). Within loaded zones and <see cref="LongRouteReach"/>,
    /// checks <see cref="Remembered"/> first, tries the road network for trips over <see cref="RoadNetwork.LoadedMinTrip"/> (3D), proving
    /// reachability from the road exit side so road trips do not pay for a second full start-to-goal search, and otherwise runs the ordinary navmesh
    /// search.
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to, NavAgent agent) => FindPath(from, to, agent, precomputedRoad: null);

    /// <summary>
    /// As <see cref="FindPath(Vector3, Vector3, NavAgent)"/>, optionally reusing a thread-local road route already found during
    /// <see cref="ClientCorridor.Validate"/> so the road network is searched only once.
    /// </summary>
    internal PathResult FindPath(Vector3 from, Vector3 to, NavAgent agent, List<(Vector2 Point, float Width)>? precomputedRoad)
    {
        if (!Places.Valid(from) || !Places.Valid(to)) return PathResult.NotFound;

        var w = _world;
        bool fromLoaded = w.Contains(WorldLayout.ZoneOf(from.X, from.Z));
        float dist = Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z));
        if (!fromLoaded || !w.Contains(WorldLayout.ZoneOf(to.X, to.Z)) || dist > LongRouteReach)
            return LongRoute(w, from, to, agent, fromLoaded, precomputedRoad);

        int doors = Doors.Version;
        var key = UnreachableKey(w, to, agent);
        if (Remembered(w, from, to, agent, key, doors) is { } known) return known;

        var origWorld = w;
        // Loaded trips over LoadedMinTrip (1000, 3D) try the road network first (CharMovement::setDestination 0x140661270), proving goal
        // reachability from the road exit before returning a partial road head so unreachable goals still return ShutOff without paying for a full
        // start-to-goal Exact on reachable road trips.
        if (TryRoadRoute(ref w, from, to, agent, fromLoaded: true, verifyLoadedGoal: true, doors, precomputedRoad) is { } roadPath
            && (roadPath.Found || roadPath.Unreachable))
            return roadPath;

        var query = new NavQuery(w, Doors);
        var exact = ExactWithKeepStanding(ref w, ref query, from, to, agent);
        if (exact.Found) return exact;

        // Both ends loaded but in separate blocks of loaded zones (two groups of walkers far apart): a long route like any other through the zones
        // between, not a straight line from the nearest reachable point. Within one block the navmesh's answer stands (the terrain search is not
        // run).
        if (!Joined(w, WorldLayout.ZoneOf(from.X, from.Z), WorldLayout.ZoneOf(to.X, to.Z)))
            return LongRoute(w, from, to, agent, fromLoaded, precomputedRoad: null);

        if (!ReferenceEquals(w, origWorld)) key = UnreachableKey(w, to, agent);
        return UnreachableOrSnap(query, from, to, agent, key, doors, exact);
    }

    /// <summary>
    /// Resolves a failed <see cref="Exact"/> search over joined loaded zones: snaps within <see cref="NavQuery.GoalSnap"/>, returns provisional
    /// when an open frontier could still connect walker and goal (also for a walker standing at the nearest point already, which else gets
    /// <paramref name="fallback"/>), or remembers and returns <see cref="PathResult.ShutOff"/>. When <paramref name="prefix"/> is supplied (a road
    /// walk failing on its final loaded leg), appends snapped/provisional legs onto <paramref name="prefix"/> and preserves the road metadata while
    /// remembering both arrivals and <see cref="PathResult.ShutOff"/> identically.
    /// </summary>
    PathResult UnreachableOrSnap(NavQuery query, Vector3 from, Vector3 to, NavAgent agent, (NavRef, float, bool)? key, int doors, PathResult fallback,
        List<Vector3>? prefix = null, RoadWaypoint[]? roadWaypoints = null, int roadStartIndex = 0, List<int>? roadStopCursors = null,
        RoadExitProof exitProof = default)
    {
        var w = query.World;
        bool cut = NavQuery.LastSearchHitLimit;
        var part = Toward(query, from, to, agent);

        // No way toward the goal for a walker that stands at the nearest point already (NavQuery.FindPathToward). The ground its search covered
        // may still go on into zones not loaded, as that of one still on its way there, also where the search ended at its limit.
        bool stands = !part.Found;
        if (stands && !query.HasStart(from)) return fallback;
        if (stands) part = new PathResult([from]);

        NavKeyRange[] ground = key is null ? [] : NavQuery.LastSearchReachedRanges();
        var nearest = part.Points[^1];
        bool arrives = Arrives(w, nearest, to);

        // Not proven unreachable while both the walker's ground and the goal's go on into zones not loaded: they may meet there.
        if (!arrives && key is { } goal && Unproven(w, goal.Item1, ground) is { Count: > 0 } open)
        {
            if (prefix is null) return Provisional(part, to, open);
            AppendLeg(prefix, part.Points);
            return Provisional(new PathResult(prefix), to, open) with
            {
                RoadWaypoints = roadWaypoints,
                RoadStartIndex = roadStartIndex,
                RoadStopCursors = roadStopCursors is not null ? [.. roadStopCursors] : null,
                RoadExitChecked = exitProof,
            };
        }

        if (stands) return fallback;

        // Also after a search cut short by its limit: the exact search would be cut short the same way, so the walker gets this same answer.
        int tries = _plansFinely && cut && !arrives && key is { } cutShort ? 1 + (_unreachable.TryGetValue(cutShort, out var before) && ReferenceEquals(before.World, w) && before.Doors == doors
            && Fresh(before.At) ? before.Tries : 0) : 0;
        if (key is { } found)
            Remember(found, new Unreachable(w, doors, nearest, arrives, ground, Volatile.Read(ref _tick)) { MetDoor = NavQuery.LastSearchMetDoor, Tries = tries });

        if (!arrives) return tries is > 0 and < SearchTries ? PathResult.ShutOff with { GoesOn = true } : PathResult.ShutOff;
        if (prefix is null) return part;

        AppendLeg(prefix, part.Points);
        roadStopCursors?.Add(prefix.Count - 2);
        return new PathResult(prefix)
        {
            Exact = int.MaxValue,
            RoadWaypoints = roadWaypoints,
            RoadStartIndex = roadStartIndex,
            RoadStopCursors = roadStopCursors is not null ? [.. roadStopCursors] : null,
            RoadExitChecked = exitProof,
        };
    }

    /// <summary>
    /// The zones not loaded that both <paramref name="ground"/> (the walker's, as the failed search covered it) and the goal polygon's ground
    /// border (<see cref="NavFrontier"/>); empty when either is closed inside the loaded zones, which proves the goal unreachable. Observed (#1421
    /// save): a hilltop in 28.46 whose only way down runs through 28.47 had no path while 28.47 was not loaded, so a move order to it was dropped.
    /// Always empty when the host streams no zones in (<see cref="StreamsZones"/>); zones off the world's grid never load.
    /// </summary>
    HashSet<ZoneCoordinate> Unproven(NavWorld w, NavRef goal, NavKeyRange[] ground)
    {
        if (!StreamsZones) return [];

        var fromGoal = NavFrontier.OfGoal(w, goal);
        fromGoal.RemoveWhere(z => !z.IsInsideGrid);
        if (fromGoal.Count == 0) return fromGoal;

        var fromWalker = NavFrontier.OfGround(w, ground);
        fromWalker.RemoveWhere(z => !z.IsInsideGrid);
        if (fromWalker.Count == 0) return fromWalker;

        fromGoal.UnionWith(fromWalker);
        return fromGoal;
    }

    /// <summary>
    /// The path to the nearest point reached, then on to the goal provisionally, with the <paramref name="open"/> zones asked for
    /// (<see cref="RouteZones"/>): every walker asks again once they are live.
    /// </summary>
    PathResult Provisional(PathResult part, Vector3 to, HashSet<ZoneCoordinate> open)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var zone in open) _routeZones[zone] = now;

        return new PathResult([.. part.Points, to]) { Exact = part.Points.Count, IsDeadEnd = true };
    }

    /// <summary>
    /// Whether a path ending at <paramref name="end"/> has arrived at <paramref name="goal"/>: within <see cref="NavQuery.GoalSnap"/> of it on the
    /// X/Z plane and on the same floor (<see cref="NavQuery.GoalFloorSlack"/>). A point on the stairs or ground below an upper-floor or roof goal
    /// behind a locked door has not arrived.
    /// </summary>
    static bool Arrives(Vector3 end, Vector3 goal) =>
        Vector2.Distance(new(end.X, end.Z), new(goal.X, goal.Z)) <= NavQuery.GoalSnap
        && MathF.Abs(end.Y - goal.Y) <= NavQuery.GoalFloorSlack;

    /// <summary>
    /// Whether a path ending at <paramref name="end"/> has arrived at <paramref name="goal"/> (<see cref="Arrives(Vector3, Vector3)"/>), or, for
    /// a goal off the mesh (no polygon within <see cref="NavQuery.GoalSnap"/>), at the mesh's point the goal snaps to
    /// (<see cref="NavWorld.TryFindGoalPolygon"/>): a goal on a rock is reached at the rock's foot. Observed (#1421 save, 28.46, path-check): the
    /// snap's polygon there joins its neighbour by an edge 2 units long, too narrow to pass, so the exact search failed and its nearest point, 19
    /// short of the snapped point and 90 from the goal, ended no path.
    /// </summary>
    static bool Arrives(NavWorld w, Vector3 end, Vector3 goal)
    {
        if (Arrives(end, goal)) return true;
        if (w.TryFindPolygon(goal, NavQuery.GoalSnap, out _)) return false;

        return w.TryFindGoalPolygon(goal, out _, out var snapped) && Arrives(end, snapped);
    }

    /// <summary>
    /// Whether only a shut door keeps a goal out of reach from a given ground component, for the goals asked for lately (<see cref="NearestTo"/>).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<(NavRef, float, bool), (NavWorld World, int Doors, NavKeyRange[] Ground, bool Only, long At)> _doorShuts = new();

    /// <summary>
    /// The remembered unreachable entry for <paramref name="goal"/> when <paramref name="from"/> stands on the same failed search's ground and no
    /// arrival was reached; null otherwise.
    /// </summary>
    Unreachable? KnownShut(NavWorld w, Vector3 from, (NavRef, float, bool) goal, int doors) =>
        _unreachable.TryGetValue(goal, out var hit) && ReferenceEquals(hit.World, w) && hit.Doors == doors && Fresh(hit.At) && !hit.Arrived
            && w.TryFindPolygon(from, NavQuery.StartSnap, out var start, out _) && NavKeyRange.Contains(hit.Ground, start.Key) ? hit : null;

    /// <summary>
    /// The route to a goal just found unreachable (shut in, or a way in too narrow for the radius; <see cref="_unreachable"/>), for a walker whose
    /// start polygon the failed search covered: it stands on the same ground, which does not reach the goal either, so it walks to the nearest point
    /// found then instead of running the exact and the nearest-point searches, each of which explores all the ground it can reach; from there the
    /// route goes on provisionally unless that point is within the goal's snap. Null for any other walker. Reaching that nearest point is no proof
    /// of the same ground: where a ledge the radius could not leave touched the open mesh, fighters on the goal's own side were sent back to the
    /// ledge's corner, 200 from their target (#1025). Only while no door was locked or unlocked since: through a door opened since, a walker
    /// outside reached the corner of a locked house nearest the goal that one shut in it had found, and stood there.
    /// </summary>
    PathResult? Remembered(NavWorld w, Vector3 from, Vector3 to, NavAgent agent, (NavRef, float, bool)? key, int doors)
    {
        if (key is not { } known || !_unreachable.TryGetValue(known, out var hit)) return null;

        if (!ReferenceEquals(hit.World, w) || hit.Doors != doors || !Fresh(hit.At)) return null;

        // Cut short by its limit: the next try goes on with what this one learned.
        if (hit.Tries is > 0 and < SearchTries) return null;

        // The same ground: the walker's start polygon is one the failed search covered.
        if (!w.TryFindPolygon(from, NavQuery.StartSnap, out var start) || !NavKeyRange.Contains(hit.Ground, start.Key))
            return null;

        // The remembered point is the nearest to the goal asked for then. Within this goal's snap too it is the path's end; one that ended a path
        // then says nothing of where a path to another point of the polygon ends, so that is searched for. An unreachable goal needs no search.
        bool arrives = Arrives(w, hit.Nearest, to);
        if (hit.Arrived && !arrives) return null;
        if (!arrives) return PathResult.ShutOff;

        var near = new NavQuery(w, Doors).FindPath(from, hit.Nearest, agent, null, out _);
        return near.Found ? FromWalker(from, near) : null;
    }

    /// <summary>
    /// Remembers <paramref name="goal"/> as unreachable (<see cref="_unreachable"/>); at either limit everything remembered is dropped first.
    /// Not when the navmesh was replaced since the search began: nothing would read the entry, and it would hold the old world.
    /// </summary>
    void Remember((NavRef, float, bool) goal, Unreachable found)
    {
        if (!ReferenceEquals(found.World, _world)) return;

        long weight = (long)found.Ground.Length * 2;
        if (_unreachable.Count >= UnreachableLimit || Interlocked.Add(ref _groundKept, weight) > GroundLimit)
        {
            _unreachable.Clear();
            _doorShuts.Clear();
            Interlocked.Exchange(ref _groundKept, weight);
        }

        _unreachable[goal] = found;
    }

    /// <summary>
    /// What is remembered of a goal found unreachable: the navmesh it was found on (any other mesh, after a zone went live or unloaded, asks again),
    /// the doors' version (NavDoors.Version), the nearest reachable point, whether that point was within the goal's snap (<see cref="Arrives"/>: the
    /// path ended there),
    /// the ground the failed search covered (<see cref="NavQuery.LastSearchReachedRanges"/>) and the world tick it was found on.
    /// </summary>
    readonly record struct Unreachable(NavWorld World, int Doors, Vector3 Nearest, bool Arrived, NavKeyRange[] Ground, long At)
    {
        /// <summary>
        /// Whether a shut door may have been in the search's way.
        /// </summary>
        public bool MetDoor { get; init; }

        /// <summary>
        /// How many searches in a row were cut short by their limit; 0: the last one was not.
        /// </summary>
        public int Tries { get; init; }
    }

    /// <summary>
    /// How many searches cut short by their limit it takes before a goal counts as unreachable: each goes on with the ways the ones before worked out.
    /// </summary>
    const int SearchTries = 3;
    /// <summary>
    /// How long (game seconds: world ticks, so the same from run to run) a goal found unreachable is remembered (engine choice; a door locked or
    /// unlocked meanwhile drops it at once).
    /// </summary>
    public const double UnreachableSeconds = 10;
    /// <summary>
    /// The world tick now running (<see cref="TickStarts"/>); read by the path threads.
    /// </summary>
    long _tick;
    /// <summary>
    /// A world tick's length in game seconds (<see cref="TickStarts"/>).
    /// </summary>
    float _tickSeconds;
    /// <summary>
    /// How many unreachable goals are remembered at most; reaching it clears them all.
    /// </summary>
    const int UnreachableLimit = 4096;
    /// <summary>
    /// How many polygon keys the remembered goals' grounds hold together at most (8 bytes each); reaching it clears them all.
    /// </summary>
    const long GroundLimit = 2_000_000;

    /// <summary>
    /// Goals found unreachable over the loaded zones, by goal polygon and the agent's radius and door rule (<see cref="Unreachable"/>). Each was
    /// 300-600 ms of searching, asked again and again by a town's residents walking to a goal they cannot reach (Observed, zone 14.23: a cabinet in
    /// a building, docs/game/pathfinding.md).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<(NavRef Goal, float Radius, bool DoorsClosed), Unreachable> _unreachable = new();
    /// <summary>
    /// The polygon keys added to <see cref="_unreachable"/>'s grounds since it was last cleared (<see cref="GroundLimit"/>).
    /// </summary>
    long _groundKept;

    /// <inheritdoc/>
    public void TickStarts(long tick, float tickSeconds)
    {
        _tickSeconds = tickSeconds;
        Volatile.Write(ref _tick, tick);
    }

    /// <summary>
    /// Whether what was remembered on world tick <paramref name="at"/> is younger than <see cref="UnreachableSeconds"/>. A tick before it (another
    /// world was swapped in, a loaded save's) is not.
    /// </summary>
    bool Fresh(long at)
    {
        long ticks = Volatile.Read(ref _tick) - at;
        return ticks >= 0 && ticks * (double)_tickSeconds < UnreachableSeconds;
    }

    /// <summary>
    /// The key of the goal polygon of <paramref name="to"/> (<see cref="NavWorld.TryFindGoalPolygon"/>, as the search takes it) for
    /// <paramref name="agent"/>; null when no polygon is within <see cref="NavQuery.GoalSnap"/> of it.
    /// </summary>
    static (NavRef, float, bool)? UnreachableKey(NavWorld w, Vector3 to, NavAgent agent) =>
        w.TryFindGoalPolygon(to, out var goal, out _) ? (goal, agent.Radius, agent.DoorsClosed) : null;

    /// <summary>
    /// How far (units) along the provisional part of a route the zones are asked for (<see cref="RouteZones"/>) at 1x, so the walker finds rocks,
    /// walls and cliffs the terrain grid does not know before it gets there (engine choice: about a zone), times <see cref="GameSpeed"/>.
    /// </summary>
    public const float Lookahead = 4000;

    /// <summary>
    /// The game speed the host runs at (1, 2, 5; set between ticks): the zones along a route are asked for <see cref="Lookahead"/> times it ahead,
    /// the same real time of walking at every speed. At 5x one zone of lead was asked for only as the zone before went live, and a fast walker
    /// reached it still building (#824).
    /// </summary>
    public float GameSpeed { get; set; } = 1;

    /// <summary>
    /// Whether the host streams in the zones routes ask for (<see cref="RouteZones"/>). False (a world made of the zones given, as in tests and
    /// tools): the loaded zones are all there is, so a goal they do not reach is unreachable however its ground meets their borders.
    /// </summary>
    public bool StreamsZones { get; set; }

    /// <summary>
    /// When each zone without a mesh was last passed by a provisional route (a <see cref="System.Diagnostics.Stopwatch"/> timestamp),
    /// for <see cref="RouteZones"/>.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<ZoneCoordinate, long> _routeZones = new();

    /// <summary>
    /// The zones without a mesh that a provisional route passed through within <see cref="Lookahead"/> of its navmesh part, in the last
    /// <paramref name="maxAge"/>: the host loads them, and every walker asks for its path again when they are live.
    /// </summary>
    public IEnumerable<ZoneCoordinate> RouteZones(TimeSpan maxAge)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (zone, at) in _routeZones)
            if (System.Diagnostics.Stopwatch.GetElapsedTime(at, now) <= maxAge) yield return zone;
            else
                _routeZones.TryRemove(zone, out _);

        foreach (var zone in _groupZones) yield return zone;
    }

    /// <summary>
    /// The zones <see cref="RouteZones"/> asks for besides: those the player's groups test their way through ahead of them.
    /// </summary>
    internal ZoneCoordinate[] GroupZones { set => _groupZones = value; }

    /// <summary>
    /// <see cref="GroupZones"/>, written by the simulation and read by the host.
    /// </summary>
    volatile ZoneCoordinate[] _groupZones = [];

    /// <summary>
    /// Records in <see cref="_routeZones"/> the unloaded zones the route's points from <paramref name="exact"/> on pass through, every
    /// <see cref="HandoverStep"/> units for <see cref="Lookahead"/> times <see cref="GameSpeed"/> units.
    /// </summary>
    void Ahead(NavWorld w, List<Vector3> points, int exact)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float left = Lookahead * Math.Max(GameSpeed, 1);
        for (int i = Math.Max(exact, 1); i < points.Count && left > 0; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            for (float d = 0; d <= MathF.Min(length, left); d += HandoverStep)
            {
                var p = Vector3.Lerp(a, b, d / MathF.Max(length, 1e-3f));
                var zone = WorldLayout.ZoneOf(p.X, p.Z);
                if (!w.Contains(zone)) _routeZones[zone] = now;
            }
            left -= length;
        }
    }

    /// <summary>
    /// The navmesh path to <paramref name="to"/>, or to the reachable point nearest it (<see cref="NavQuery.FindPathToward"/>), on the real ground.
    /// </summary>
    PathResult Toward(NavQuery query, Vector3 from, Vector3 to, NavAgent agent)
    {
        var path = query.FindPathToward(from, to, agent);
        if (path.Found) path = FromWalker(from, path);

        agent.Guide?.Walked(this, query.World, to, path);
        return path;
    }

    /// <summary>
    /// This thread's set of polygon keys a failed search reached (<see cref="Exact"/>).
    /// </summary>
    [ThreadStatic] static HashSet<long>? s_failedRegions;

    /// <summary>
    /// The navmesh path from <paramref name="from"/> to <paramref name="to"/> on the real ground; for a walker off the mesh whose path begins with a
    /// step it cannot take, up to <see cref="OffMeshStarts"/> other start polygons are tried, skipping the regions failed searches reached, then the
    /// nearest start at the walker's own height.
    /// </summary>
    PathResult Exact(NavWorld w, Vector3 from, Vector3 to, NavAgent agent) => Exact(new NavQuery(w, Doors), from, to, agent);

    /// <summary>
    /// As <see cref="Exact(NavWorld, Vector3, Vector3, NavAgent)"/>, reusing <paramref name="query"/> and optionally refusing closed-door polygons as
    /// the start (<paramref name="skipClosedDoorStart"/>: used when searching from a <see cref="Toward"/> endpoint sitting on a closed door's edge so
    /// <see cref="NavQuery"/> never treats that closed door as the walker's own start door).
    /// </summary>
    internal PathResult Exact(NavQuery query, Vector3 from, Vector3 to, NavAgent agent, bool skipClosedDoorStart = false)
    {
        Func<NavRef, bool>? skip = skipClosedDoorStart ? query.ClosedStart : null;
        var path = query.FindPath(from, to, agent, skip, out var start);
        if (path.Found) path = FromWalker(from, path);

        // A walker off the mesh (pushed beside a stair) can be nearest to a polygon it cannot step onto: the corner of the stair over it, whose
        // simplified height snaps to the walker's own ground. Its path then begins with a wall, so the next nearest starts are tried, the first whose
        // way the walker can step along taken (docs/game/pathfinding.md "Own builder").
        if (skipClosedDoorStart || start.Zone < 0 || IsOnMesh(query.World, from) || path.Found && CanSetOut(from, path.Points)) return path;
        if (NextStart(query, from, to, agent, start) is { } next) return next;

        // In a hole under a raised floor (inside a hut's base, #780) every next start can be on the floor over it, out of its reach: the nearest
        // start at its own height is taken, which it walks out of the hole to (MovementSystem.EscapesToward).
        return LevelStart(query, from, to, agent) ?? path;
    }

    /// <summary>
    /// Only an off-mesh walker that exhausted its alternatives needs a height predicate capturing its own position.
    /// </summary>
    PathResult? LevelStart(NavQuery query, Vector3 from, Vector3 to, NavAgent agent)
    {
        var level = query.FindPath(from, to, agent, at => !AtHeight(query.World, at, from), out var levelStart);
        if (levelStart.Zone < 0 || !level.Found) return null;

        // One far off is no way out of a hole: it can lie at the walker's height behind a whole mountain.
        var points = FromWalker(from, level);
        return StartsFar(points.Points) ? null : points;
    }

    /// <summary>
    /// Whether an off-mesh walker at <paramref name="from"/> can set out on the path: along surfaces it can step on (<see cref="Steppable"/>), or over
    /// the bare terrain to a start far off (<see cref="StartsFar"/>).
    /// </summary>
    bool CanSetOut(Vector3 from, IReadOnlyList<Vector3> points) => StartsFar(points) || Steppable(from, points);

    /// <summary>
    /// Whether an off-mesh walker's path (<see cref="FromWalker"/>) first leads over more than <see cref="NavQuery.StrandedNearReach"/> without mesh:
    /// it follows the terrain there at any slope (<see cref="MovementSystem"/>, leaving a stranding).
    /// </summary>
    static bool StartsFar(IReadOnlyList<Vector3> points) => points.Count > 1
        && Vector2.Distance(new(points[0].X, points[0].Z), new(points[1].X, points[1].Z)) > NavQuery.StrandedNearReach;

    /// <summary>
    /// The path from the first of up to <see cref="OffMeshStarts"/> next-nearest start polygons after <paramref name="start"/> whose way the walker can
    /// step along; null when none is.
    /// </summary>
    PathResult? NextStart(NavQuery query, Vector3 from, Vector3 to, NavAgent agent, NavRef start)
    {
        var tried = new HashSet<NavRef> { start };

        // The polygons a failed search reached are one region with its start: a search from any of them fails too, so they are not tried.
        var failed = s_failedRegions ??= [];
        failed.Clear();
        NavQuery.AddReachedByFailed(failed);
        Func<NavRef, bool> skip = at => tried.Contains(at) || failed.Contains(at.Key);
        for (int k = 0; k < OffMeshStarts; k++)
        {
            var other = query.FindPath(from, to, agent, skip, out start);
            if (start.Zone < 0) break;

            tried.Add(start);
            NavQuery.AddReachedByFailed(failed);
            if (!other.Found) continue;

            var points = FromWalker(from, other);
            if (CanSetOut(from, points.Points)) return points;
        }

        return null;
    }

    /// <summary>
    /// Whether the point of <paramref name="polygon"/> nearest <paramref name="p"/> is within the stand limits of its height.
    /// </summary>
    static bool AtHeight(NavWorld w, NavRef polygon, Vector3 p)
    {
        float y = NavWorld.ClosestPoint(w.Mesh(polygon.Zone), polygon.Polygon, p).Y;
        return y - p.Y <= StandRise && p.Y - y <= StandDrop;
    }

    /// <summary>
    /// A navmesh path for movement: its points put on the real ground (they are on the simplified surface), and the walker's own position first when
    /// the path starts elsewhere. Movement takes the first point for where the walker stands; for one off the mesh the path starts at the nearest
    /// point of the mesh, which it walks to first (Observed: zone 22.10, a walker on the terrain beside the Old Storm House's door stair dropped the
    /// step onto the stair's foot and walked up its side). Takes ownership of the fresh query result before it reaches any cache or walker.
    /// </summary>
    internal PathResult FromWalker(Vector3 from, PathResult found)
    {
        var points = found.Points as List<Vector3> ?? [.. found.Points];
        bool offMesh = Vector2.Distance(new(from.X, from.Z), new(points[0].X, points[0].Z)) > OffMeshStart;
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            float y = GroundHeight(p.X, p.Z, p.Y);
            if (MathF.Abs(y - p.Y) <= TerrainSnapRange) points[i] = new Vector3(p.X, y, p.Z);
        }

        if (offMesh) points.Insert(0, from);

        return ReferenceEquals(points, found.Points) ? found : new PathResult(points);
    }

    /// <summary>
    /// How far (units) the start of a navmesh path may be from the walker before the walker's own position is put first (<see cref="FromWalker"/>).
    /// </summary>
    public const float OffMeshStart = 0.5f;

    /// <summary>
    /// How many other start polygons a walker off the mesh tries when the nearest one's path begins with a step it cannot take (engine choice).
    /// </summary>
    public const int OffMeshStarts = 4;
    /// <summary>
    /// How far (units) along its path a walker off the mesh must be able to step for the path to count (engine choice: past a stair's corner).
    /// </summary>
    public const float SteppableReach = 10;

    /// <summary>
    /// Whether a mesh layer lies under <paramref name="p"/> (X/Z) within the stand limits of its height. A layer only beyond them is not its
    /// own: a walker on the ground under a ramp's slope 12.4 above (save "butt", -56098,1079,-12942) started its paths on the slope and walked
    /// into the ramp for good.
    /// </summary>
    internal static bool IsOnMesh(NavWorld w, Vector3 p)
    {
        var heights = s_scratch ??= [];
        heights.Clear();
        w.HeightsAt(p.X, p.Z, heights);
        foreach (float h in heights)
            if (h - p.Y <= StandRise && p.Y - h <= StandDrop) return true;

        return false;
    }

    /// <summary>
    /// Whether a walker at <paramref name="from"/> can stand at every unit of the first <see cref="SteppableReach"/> units of the path, its height
    /// carried on as movement does.
    /// </summary>
    bool Steppable(Vector3 from, IReadOnlyList<Vector3> points)
    {
        var at = from;
        float y = from.Y, walked = 0;
        foreach (var next in points)
        {
            var leg = new Vector2(next.X - at.X, next.Z - at.Z);
            float length = leg.Length();
            if (length < 1e-3f) continue;
            for (float d = MathF.Min(1, length); d <= length && walked + d <= SteppableReach; d += 1)
            {
                var p = new Vector2(at.X, at.Z) + leg * (d / length);
                if (!TryStand(p.X, p.Y, y, out y)) return false;
            }
            walked += length;
            if (walked >= SteppableReach) return true;
            at = next with { Y = y };
        }
        return true;
    }

    /// <summary>
    /// <see cref="CoarseRoute.Ground"/> of the long-range grid.
    /// </summary>
    internal Func<Vector2, Vector2, Func<float, float, float>>? RouteGround { get; init; }

    /// <summary>
    /// Whether a player's move order to a place that cannot be reached walks to the nearest place that can (<see cref="NearestTo"/>); false: it is
    /// dropped, as in the original (docs/game/pathfinding.md "Unreachable goals").
    /// </summary>
    public bool StopsNear { get; set; }

    /// <summary>
    /// The way to the place nearest <paramref name="to"/> that can be reached; <see cref="PathResult.ShutOff"/> for a walker that stands there
    /// already, or where only a shut door is in the way (the lock system's to deal with).
    /// </summary>
    internal PathResult NearestTo(Vector3 from, Vector3 to, NavAgent agent)
    {
        var w = _world;
        var query = new NavQuery(w, Doors);
        if (UnreachableKey(w, to, agent) is { } key && KnownShut(w, from, key, Doors.Version) is { } known)
        {
            // The search that found the goal out of reach knows the nearest place, and whether a shut door was in its way.
            if (Construction.ConstructionSystem.DistanceXzSquared(known.Nearest, from) <= NavQuery.GoalSnap * NavQuery.GoalSnap) return PathResult.ShutOff;
            if (known.MetDoor)
            {
                if (!_doorShuts.TryGetValue(key, out var shut) || !ReferenceEquals(shut.World, w) || shut.Doors != known.Doors
                    || !ReferenceEquals(shut.Ground, known.Ground) || !Fresh(shut.At))
                {
                    _doorShuts[key] = shut = (w, known.Doors, known.Ground, new NavQuery(w).TryCanReach(from, to, agent) == true,
                        Volatile.Read(ref _tick));
                }

                if (shut.Only) return PathResult.ShutOff;
            }

            var way = query.FindPath(from, known.Nearest, agent, null, out _);
            if (way.Found) return FromWalker(from, way);
        }

        var part = query.FindPathToward(from, to, agent);
        if (!part.Found || Construction.ConstructionSystem.DistanceXzSquared(part.Points[^1], from) <= NavQuery.GoalSnap * NavQuery.GoalSnap)
            return PathResult.ShutOff;
        if (new NavQuery(w).TryCanReach(from, to, agent) == true) return PathResult.ShutOff;

        return FromWalker(from, part);
    }

    /// <summary>
    /// The road network long routes may take (<see cref="TryRoadRoute"/>); null: none, the terrain grid alone.
    /// </summary>
    public RoadNetwork? Roads { get; set; }

    /// <summary>
    /// How far (units) along a road route its chained navmesh head reaches at most before leaving the rest provisional for continuation (engine
    /// choice: avoids running navmesh searches for the whole trip upfront while still hugging curves within the loaded head).
    /// </summary>
    public const float RoadHandover = 1500;

    /// <summary>
    /// <see cref="RoadHandover"/>, or what the search's guide asks for.
    /// </summary>
    static float RoadStretch(NavAgent agent) => agent.Guide?.RoadStretch ?? RoadHandover;

    /// <summary>
    /// Squared X/Z distance to the final goal below which a road walker leaves the road for the final goal (<b>Verified</b>,
    /// <c>CharMovement::update</c> <c>0x14065ffa0</c>, <c>_UNK_1416fc984 = 300000.0</c>, sqrt = 547.7 units).
    /// </summary>
    internal const float RoadLeaveDistanceSq = 300000;

    /// <summary>
    /// Continues an existing road route (<paramref name="waypoints"/> from <paramref name="startIndex"/>, with fresh final goal
    /// <paramref name="to"/>) from <paramref name="from"/> without re-running <see cref="RoadNetwork.Route"/>, so zone-load repaths and provisional
    /// continuations keep following the committed road. When <paramref name="to"/> is loaded within <see cref="LongRouteReach"/>, checks
    /// <see cref="Remembered"/> and cached/exit reachability first so newly loaded unreachable goals answer <see cref="PathResult.ShutOff"/> without
    /// repeating exit verification on an unchanged world or abandoning a reachable road.
    /// </summary>
    internal PathResult ContinueRoad(Vector3 from, Vector3 to, RoadWaypoint[] waypoints, int startIndex, RoadExitProof exitChecked, NavAgent agent)
    {
        var w = _world;
        bool fromLoaded = w.Contains(WorldLayout.ZoneOf(from.X, from.Z));
        float dist = Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z));
        bool verifyLoaded = fromLoaded && w.Contains(WorldLayout.ZoneOf(to.X, to.Z)) && dist <= LongRouteReach;
        if (verifyLoaded)
        {
            var origWorld = w;
            int doors = Doors.Version;
            var key = UnreachableKey(w, to, agent);
            if (Remembered(w, from, to, agent, key, doors) is { } known) return known;

            bool hasRoadAhead = startIndex < waypoints.Length - 1;
            bool cachedProof = exitChecked.WorldStamp == w.Stamp && exitChecked.DoorsVersion == doors;
            var proof = cachedProof ? exitChecked : default;
            bool exitOk = hasRoadAhead && (cachedProof || dist <= RoadHandover
                || VerifyExitOrGoal(w, new(waypoints[^2].Position.X, waypoints[^2].Position.Z), from, to, agent, doors, out proof));
            if (exitOk)
            {
                var road = WalkRoadWaypoints(ref w, from, to, waypoints, startIndex, agent, fromLoaded: true, verifyLoadedGoal: true, doors, proof);
                if (road.Found || road.Unreachable) return road;
            }

            var query = new NavQuery(w, Doors);
            var exact = ExactWithKeepStanding(ref w, ref query, from, to, agent);
            if (exact.Found) return exact;

            if (Joined(w, WorldLayout.ZoneOf(from.X, from.Z), WorldLayout.ZoneOf(to.X, to.Z)))
            {
                if (!ReferenceEquals(w, origWorld)) key = UnreachableKey(w, to, agent);
                return UnreachableOrSnap(query, from, to, agent, key, doors, exact);
            }
        }

        var continued = WalkRoadWaypoints(ref w, from, to, waypoints, startIndex, agent, fromLoaded, verifyLoadedGoal: false, Doors.Version, default);
        return continued.Found || continued.Unreachable ? continued : LongRoute(w, from, to, agent, fromLoaded, precomputedRoad: null);
    }

    /// <summary>
    /// Tries the road network from <paramref name="from"/> to <paramref name="to"/> for <paramref name="agent"/> when 3D distance exceeds
    /// <see cref="RoadNetwork.LoadedMinTrip"/> (<c>CharMovement::setDestination</c> <c>0x140661270</c>); returns null when roads are not taken.
    /// When <paramref name="verifyLoadedGoal"/> is true, proves goal reachability from the road exit when the goal lies beyond
    /// <see cref="RoadHandover"/> without abandoning a reachable road when the exit sits off the mesh or in an unloaded zone.
    /// </summary>
    PathResult? TryRoadRoute(ref NavWorld w, Vector3 from, Vector3 to, NavAgent agent, bool fromLoaded, bool verifyLoadedGoal, int doors,
        List<(Vector2 Point, float Width)>? precomputedRoad)
    {
        if (agent.RoadPreference <= 0) return null;

        List<(Vector2 Point, float Width)>? via = precomputedRoad;
        if (via is null)
        {
            if (Vector3.DistanceSquared(from, to) <= RoadNetwork.LoadedMinTrip * RoadNetwork.LoadedMinTrip) return null;
            via = Roads?.RouteWithWidths(new(from.X, from.Z), new(to.X, to.Z), agent.RoadPreference, 0);
            if (via is null) return null;
        }

        RoadExitProof proof = default;
        if (verifyLoadedGoal && Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) > RoadHandover
            && !VerifyExitOrGoal(w, via[^2].Point, from, to, agent, doors, out proof))
            return null;

        var waypoints = BuildRoadWaypoints(w, from, to, via, agent, fromLoaded);
        return WalkRoadWaypoints(ref w, from, to, waypoints, 0, agent, fromLoaded, verifyLoadedGoal, doors, proof);
    }

    /// <summary>
    /// Verifies that the final loaded goal <paramref name="to"/> is reachable from the road exit <paramref name="exit"/> (proving reachability
    /// cheaply from the exit side). When <paramref name="exit"/> lies off the mesh or in an unloaded zone, checks from <paramref name="from"/>
    /// instead so a reachable road is never abandoned; records <paramref name="proof"/> so continuations on the same world/doors skip re-checking.
    /// </summary>
    bool VerifyExitOrGoal(NavWorld w, Vector2 exit, Vector3 from, Vector3 to, NavAgent agent, int doors, out RoadExitProof proof)
    {
        proof = default;
        var query = new NavQuery(w, Doors);
        bool? fromExit = null;
        if (w.Contains(WorldLayout.ZoneOf(exit.X, exit.Y)))
        {
            float terrainY = MathF.Max(_ground(exit.X, exit.Y), WorldWater.Height);
            var exitPos = new Vector3(exit.X, GroundHeight(exit.X, exit.Y, terrainY), exit.Y);
            fromExit = query.TryCanReach(exitPos, to, agent);
        }

        bool reachable = fromExit ?? (query.TryCanReach(from, to, agent) == true);
        if (reachable) proof = new RoadExitProof(w.Stamp, doors);
        return reachable;
    }

    /// <summary>
    /// Builds the ordered road waypoints (excluding <paramref name="from"/>, ending at <paramref name="to"/>) from <paramref name="via"/>,
    /// preserving each road point's ROAD <c>width</c>, replacing stretches blocked by player buildings with terrain-grid detours around the wall
    /// (<see cref="RoadPoint"/>) and using terrain-grid access legs only when an access leg leaves loaded zones, exceeds
    /// <see cref="LongRouteReach"/>, or crosses player buildings.
    /// </summary>
    RoadWaypoint[] BuildRoadWaypoints(NavWorld w, Vector3 from, Vector3 to, List<(Vector2 Point, float Width)> via, NavAgent agent, bool fromLoaded)
    {
        var route = new List<RoadWaypoint>(via.Count + 4) { new(from, 0) };
        var entry = At(via[0].Point);
        AddAccessLeg(w, route, from, entry, via[0].Width, agent, fromLoaded);

        int kept = 0;
        for (int i = 1; i < via.Count - 1; i++) kept = RoadPoint(route, kept, At(via[i].Point), via[i].Width, agent);

        AddAccessLeg(w, route, route[^1].Position, to, 0, agent, fromLoaded);
        return [.. route.Skip(1)];

        Vector3 At(Vector2 p) => new(p.X, MathF.Max(_ground(p.X, p.Y), WorldWater.Height), p.Y);
    }

    /// <summary>
    /// Adds an entry or exit access leg from <paramref name="a"/> to <paramref name="b"/> (whose road arrival width is
    /// <paramref name="endWidth"/>): directly as one waypoint when both ends sit on loaded zones within <see cref="LongRouteReach"/> with no player
    /// building between them (so the navmesh walks through town streets and doors without running a coarse terrain search), otherwise via
    /// <see cref="Leg"/> on the terrain grid.
    /// </summary>
    void AddAccessLeg(NavWorld w, List<RoadWaypoint> route, Vector3 a, Vector3 b, float endWidth, NavAgent agent, bool fromLoaded)
    {
        float dist = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        bool localNav = fromLoaded && dist <= LongRouteReach
            && w.Contains(WorldLayout.ZoneOf(a.X, a.Z))
            && w.Contains(WorldLayout.ZoneOf(b.X, b.Z))
            && !Coarse.CrossesPlayerBuildings(a, b);
        if (localNav) route.Add(new(b, endWidth));
        else Leg(route, a, b, endWidth, agent);
    }

    /// <summary>
    /// Chains exact navmesh legs waypoint by waypoint along <paramref name="waypoints"/> from <paramref name="startIndex"/> (ending at fresh
    /// <paramref name="goal"/>) up to <see cref="RoadStretch"/> inside loaded zones (engine choice: plans legs ahead instead of retargeting every
    /// frame), leaving the rest provisional with <see cref="PathResult.RoadWaypoints"/>, <see cref="PathResult.RoadStartIndex"/> and
    /// <see cref="PathResult.RoadStopCursors"/> populated.
    /// </summary>
    PathResult WalkRoadWaypoints(ref NavWorld w, Vector3 from, Vector3 goal, RoadWaypoint[] waypoints, int startIndex, NavAgent agent,
        bool fromLoaded, bool verifyLoadedGoal, int doors, RoadExitProof exitProof)
    {
        if (startIndex >= waypoints.Length) return PathResult.NotFound;
        if (!fromLoaded) return FinishProvisionalRoad(w, [from], goal, waypoints, startIndex, startIndex, null, exitProof);

        var query = new NavQuery(w, Doors);
        var points = new List<Vector3> { from };
        var stopCursors = new List<int>();
        var cur = from;
        float along = 0, stretch = RoadStretch(agent);
        int next = startIndex;
        bool borderStop = false;
        bool skippedSinceMove = false;

        while (next < waypoints.Length)
        {
            bool final = next == waypoints.Length - 1;
            if (!final && Construction.ConstructionSystem.DistanceXzSquared(cur, goal) < RoadLeaveDistanceSq)
            {
                while (next < waypoints.Length - 1) { stopCursors.Add(points.Count - 2); next++; }
                continue;
            }

            var wp = final ? new RoadWaypoint(goal, 0) : waypoints[next];
            float seg = Vector2.Distance(new(cur.X, cur.Z), new(wp.Position.X, wp.Position.Z));
            if (!final && wp.Width > 0 && seg < wp.Width)
            {
                stopCursors.Add(points.Count - 2);
                next++;
                continue;
            }

            bool inLoaded = final ? w.Contains(WorldLayout.ZoneOf(wp.Position.X, wp.Position.Z)) : WellInside(w, wp.Position);
            if (!inLoaded || along + seg > stretch)
            {
                if (verifyLoadedGoal && inLoaded && skippedSinceMove && query.TryCanReach(cur, goal, agent) != true)
                    return PathResult.NotFound;

                bool stepped = TryPartialRoadStep(ref w, ref query, points, cur, wp.Position, along, agent, verifyLoadedGoal, goal, out bool shutOff);
                if (shutOff) return PathResult.NotFound;
                borderStop = !inLoaded || !stepped;
                break;
            }

            var goalPos = final ? goal : new Vector3(wp.Position.X, GroundHeight(wp.Position.X, wp.Position.Z, wp.Position.Y), wp.Position.Z);
            if (!final && !w.TryFindGoalPolygon(goalPos, out _, out _))
            {
                // Road node lies off the navmesh (e.g. inside a boulder or cliff): skip immediately as Havok returns nopath (+0x90 == 3) instead of
                // flooding all reachable ground with a Toward search.
                stopCursors.Add(points.Count - 2);
                skippedSinceMove = true;
                next++;
                continue;
            }

            var leg = ExactWithKeepStanding(ref w, ref query, cur, goalPos, agent, allowKeepStanding: points.Count == 1);
            if (leg.Found)
            {
                // The way to the next point of the road goes a long way round, so the road itself is shut here, by a cliff say.
                if (agent.Guide is { } guide && LengthOf(leg.Points) > seg * RoadShutTimes + RoadShutMore && guide.LeavesRoad()) return PathResult.NotFound;

                var prev = cur;
                if (!final && wp.Width > 0) AppendTrimmedLeg(points, leg.Points, wp.Position, wp.Width);
                else AppendLeg(points, leg.Points);
                cur = points[^1];
                along += Vector2.Distance(new(prev.X, prev.Z), new(cur.X, cur.Z));
                stopCursors.Add(points.Count - 2);
                skippedSinceMove = false;
                next++;
                if (along >= stretch) break;
                continue;
            }

            if (!final)
            {
                if (TrySkipOrRedecideNode(w, query, cur, goal, goalPos, wp, agent, points, stopCursors, verifyLoadedGoal, doors, exitProof,
                        ref along, ref cur, ref skippedSinceMove) is { } redecided)
                    return redecided;
                next++;
                if (along >= stretch) break;
                continue;
            }

            if (Joined(w, WorldLayout.ZoneOf(cur.X, cur.Z), WorldLayout.ZoneOf(goalPos.X, goalPos.Z)))
            {
                var key = UnreachableKey(w, goalPos, agent);
                return UnreachableOrSnap(query, cur, goalPos, agent, key, doors, PathResult.NotFound, points, waypoints, startIndex, stopCursors,
                    exitProof);
            }
            borderStop = points.Count == 1;
            break;
        }

        // A curved road whose straight start-to-goal distance is within RoadHandover skipped the upfront exit check; if the walked road prefix
        // still stopped provisional before reaching the final goal, verify reachability now before returning a provisional road path.
        if (verifyLoadedGoal && next < waypoints.Length && exitProof.WorldStamp == 0
            && Vector2.Distance(new(from.X, from.Z), new(goal.X, goal.Z)) <= RoadHandover
            && (waypoints.Length < 2
                || !VerifyExitOrGoal(w, new(waypoints[^2].Position.X, waypoints[^2].Position.Z), from, goal, agent, doors, out exitProof)))
            return PathResult.NotFound;

        if (points.Count == 1)
            return !verifyLoadedGoal && (borderStop || !WellInside(w, from))
                ? FinishProvisionalRoad(w, points, goal, waypoints, startIndex, next, stopCursors, exitProof)
                : PathResult.NotFound;

        if (next >= waypoints.Length)
        {
            return new PathResult(points)
            {
                Exact = int.MaxValue,
                RoadWaypoints = waypoints,
                RoadStartIndex = startIndex,
                RoadStopCursors = [.. stopCursors],
                RoadExitChecked = exitProof,
            };
        }

        return FinishProvisionalRoad(w, points, goal, waypoints, startIndex, next, stopCursors, exitProof);
    }

    /// <summary>
    /// Asks <see cref="KeepStanding"/> to keep a pruned region under <paramref name="from"/> and refreshes <paramref name="w"/> (and
    /// <paramref name="query"/> when provided) if a region was kept.
    /// </summary>
    bool TryKeepStanding(ref NavWorld w, Vector3 from)
    {
        if (IsWalkable(from.X, from.Z, from.Y) || KeepStanding?.Invoke(from) != true) return false;
        w = _world;
        return true;
    }

    /// <summary>
    /// Runs <see cref="Exact"/> from <paramref name="from"/> to <paramref name="to"/>, retrying once after <see cref="TryKeepStanding"/> when
    /// allowed.
    /// </summary>
    PathResult ExactWithKeepStanding(ref NavWorld w, ref NavQuery query, Vector3 from, Vector3 to, NavAgent agent, bool allowKeepStanding = true)
    {
        var result = Exact(query, from, to, agent);
        if (!result.Found && allowKeepStanding && TryKeepStanding(ref w, from))
        {
            query = new NavQuery(w, Doors);
            result = Exact(query, from, to, agent);
        }
        return result;
    }

    /// <summary>
    /// Appends a bounded provisional road tail (covering <see cref="Lookahead"/> × <see cref="GameSpeed"/> ahead, plus <paramref name="goal"/> as
    /// the terminal sentinel so movement never mistakes a truncated provisional tail for arrival) onto <paramref name="points"/>, requests unloaded
    /// zones along it (<see cref="Ahead"/>), and returns the provisional <see cref="PathResult"/>.
    /// </summary>
    PathResult FinishProvisionalRoad(NavWorld w, List<Vector3> points, Vector3 goal, RoadWaypoint[] waypoints, int startIndex, int next,
        List<int>? stopCursors, RoadExitProof exitProof)
    {
        int exact = points.Count;
        float budget = Lookahead * Math.Max(GameSpeed, 1);
        var prev = points[^1];
        float added = 0;
        int lastIdx = waypoints.Length - 1;
        bool reachedGoal = false;

        for (int i = next; i < waypoints.Length; i++)
        {
            var p = i == lastIdx ? goal : waypoints[i].Position;
            points.Add(p);
            if (i == lastIdx) { reachedGoal = true; break; }
            added += Vector2.Distance(new(prev.X, prev.Z), new(p.X, p.Z));
            prev = p;
            if (added >= budget) break;
        }
        if (!reachedGoal) points.Add(goal);

        Ahead(w, points, exact);
        return new PathResult(points)
        {
            Exact = exact,
            RoadWaypoints = waypoints,
            RoadStartIndex = startIndex,
            RoadStopCursors = stopCursors is { Count: > 0 } ? [.. stopCursors] : [],
            RoadExitChecked = exitProof,
        };
    }

    /// <summary>
    /// Handles a failed exact leg to an intermediate road waypoint: skips the node when no path advances from <paramref name="cur"/> (no skip limit,
    /// <c>FUN_14045bbb0</c>), trims and advances when a partial path reaches inside <paramref name="wp"/>'s ROAD <c>width</c>, or walks to the
    /// partial end, drops the road there and re-decides the full road try from that spot (<c>CharMovement::update</c> <c>0x14065ffa0</c>).
    /// </summary>
    PathResult? TrySkipOrRedecideNode(NavWorld w, NavQuery query, Vector3 cur, Vector3 goal, Vector3 goalPos, RoadWaypoint wp, NavAgent agent,
        List<Vector3> points, List<int> stopCursors, bool verifyLoadedGoal, int doors, RoadExitProof exitProof, ref float along, ref Vector3 nextCur,
        ref bool skippedSinceMove)
    {
        var part = Toward(query, cur, goalPos, agent);
        // Engine choice: treat <= 1 unit of X/Z progress from Toward as no-path so Havok's +0x90 == 3 (skip) vs +0x88 == 1 (redecide) split holds.
        if (!part.Found || Construction.ConstructionSystem.DistanceXzSquared(part.Points[^1], cur) <= 1)
        {
            stopCursors.Add(points.Count - 2);
            skippedSinceMove = true;
            return null;
        }

        var end = part.Points[^1];
        if (wp.Width > 0 && Construction.ConstructionSystem.DistanceXzSquared(end, wp.Position) < wp.Width * wp.Width)
        {
            AppendTrimmedLeg(points, part.Points, wp.Position, wp.Width);
            nextCur = points[^1];
            along += Vector2.Distance(new(cur.X, cur.Z), new(nextCur.X, nextCur.Z));
            stopCursors.Add(points.Count - 2);
            skippedSinceMove = false;
            return null;
        }

        // Engine choice: player-building terrain-grid detour points carry Width == 0; accept arrival within GoalSnap.
        if (wp.Width <= 0 && Arrives(w, end, goalPos))
        {
            AppendLeg(points, part.Points);
            nextCur = points[^1];
            along += Vector2.Distance(new(cur.X, cur.Z), new(nextCur.X, nextCur.Z));
            stopCursors.Add(points.Count - 2);
            skippedSinceMove = false;
            return null;
        }

        return RedecideFrom(w, query, points, cur, part.Points, goal, agent, verifyLoadedGoal, doors, exitProof);
    }

    /// <summary>
    /// Drops the current road route at the end of <paramref name="partialLeg"/> and re-runs the full road try (entry, exit and cost test) from that
    /// spot to <paramref name="goal"/>, matching <c>CharMovement::update</c> (<c>0x14065ffa0</c>) when a road walk ends short of its node's width
    /// circle. Verifies reachability from <paramref name="cur"/> (never from a <see cref="Toward"/> endpoint sitting on a closed door edge) and runs
    /// at most one navmesh search per branch.
    /// </summary>
    PathResult RedecideFrom(NavWorld w, NavQuery query, List<Vector3> points, Vector3 cur, IReadOnlyList<Vector3> partialLeg, Vector3 goal,
        NavAgent agent, bool verifyLoadedGoal, int doors, RoadExitProof exitProof)
    {
        var at = partialLeg[^1];
        if (Construction.ConstructionSystem.DistanceXzSquared(at, goal) >= RoadLeaveDistanceSq && agent.RoadPreference > 0
            && Vector3.DistanceSquared(at, goal) > RoadNetwork.LoadedMinTrip * RoadNetwork.LoadedMinTrip
            && Roads?.RouteWithWidths(new(at.X, at.Z), new(goal.X, goal.Z), agent.RoadPreference, 0) is { } via)
        {
            if (verifyLoadedGoal && query.TryCanReach(cur, goal, agent) != true)
                return PathResult.NotFound;

            AppendLeg(points, partialLeg);
            var fresh = BuildRoadWaypoints(w, points[^1], goal, via, agent, fromLoaded: true);
            return FinishProvisionalRoad(w, points, goal, fresh, 0, 0, null, exitProof);
        }

        if (w.Contains(WorldLayout.ZoneOf(goal.X, goal.Z)) && Vector2.Distance(new(at.X, at.Z), new(goal.X, goal.Z)) <= LongRouteReach)
        {
            // Refuse closed-door start polygons when searching from a Toward endpoint sitting on a closed door's edge so StartDoorAt never lets it
            // step through the closed door.
            var direct = Exact(query, at, goal, agent, skipClosedDoorStart: true);
            if (direct.Found)
            {
                AppendLeg(points, partialLeg);
                AppendLeg(points, direct.Points);
                return new PathResult(points);
            }

            if (Joined(w, WorldLayout.ZoneOf(cur.X, cur.Z), WorldLayout.ZoneOf(goal.X, goal.Z)))
            {
                var key = UnreachableKey(w, goal, agent);
                return UnreachableOrSnap(query, cur, goal, agent, key, doors, PathResult.NotFound, points);
            }
        }

        AppendLeg(points, partialLeg);
        int exact = points.Count;
        var rest = Rough(points[^1], goal, agent);
        if (rest.Count > 1) points.AddRange(rest.Skip(1));
        else points.Add(goal);
        Ahead(w, points, exact);
        return new PathResult(points) { Exact = exact };
    }

    /// <summary>
    /// Steps partway along a long straight road segment or toward a loaded zone border when little exact distance was built yet; returns false when
    /// even the first <see cref="HandoverStep"/> leaves <see cref="WellInside"/> loaded zones. On a loaded goal check where no exact legs were built
    /// yet and the step fails, verifies whether <paramref name="goal"/> is unreachable (<paramref name="shutOff"/>) without abandoning a reachable
    /// road whose straight-line midpoint merely hit an obstacle. <paramref name="shutOff"/> too when the walker is cut off from the road ahead.
    /// </summary>
    bool TryPartialRoadStep(ref NavWorld w, ref NavQuery query, List<Vector3> points, Vector3 cur, Vector3 wp, float along, NavAgent agent,
        bool verifyLoadedGoal, Vector3 goal, out bool shutOff)
    {
        shutOff = false;
        float stretch = RoadStretch(agent);

        // Engine choice: once at least half the budget (RoadStretch) is already planned as exact legs, stop here instead of spending another search.
        if (points.Count > 1 && along >= stretch * 0.5f) return true;

        float budget = MathF.Max(HandoverStep, stretch - along);
        float used = 0;
        if (StepAlongSegment(w, cur, wp, budget, ref used) is not { } target) return false;

        float groundY = MathF.Max(_ground(target.X, target.Z), WorldWater.Height);
        var targetOnGround = new Vector3(target.X, GroundHeight(target.X, target.Z, groundY), target.Z);
        if (verifyLoadedGoal)
        {
            var exact = ExactWithKeepStanding(ref w, ref query, cur, targetOnGround, agent, allowKeepStanding: points.Count == 1);
            if (exact.Found)
            {
                AppendLeg(points, exact.Points);
                return true;
            }
            if (points.Count > 1) return true;
            if (query.TryCanReach(cur, goal, agent) != true)
            {
                shutOff = true;
                return false;
            }
            // Goal is reachable; targetOnGround merely hit an obstacle on the straight line, so walk toward it and keep the road route.
        }

        var part = Toward(query, cur, targetOnGround, agent);
        if (!part.Found && points.Count == 1 && TryKeepStanding(ref w, cur))
        {
            query = new NavQuery(w, Doors);
            part = Toward(query, cur, targetOnGround, agent);
        }

        // Cut off from the road ahead (a plateau whose way down lies elsewhere): the point nearest it is a dead end, and the next one asked for from
        // there another, so the walker went to and fro between the two. The terrain route takes over, round the ground out of reach.
        if (part.Found && !Near(part.Points[^1], targetOnGround) && NavQuery.LastSearchExhaustive)
        {
            shutOff = points.Count == 1;
            return !shutOff;
        }

        if (part.Found) AppendLeg(points, part.Points);
        return true;
    }

    /// <summary>
    /// Farthest point along the segment from <paramref name="a"/> to <paramref name="b"/> of <see cref="AddSteps"/>; null when it has none.
    /// </summary>
    static Vector3? StepAlongSegment(NavWorld w, Vector3 a, Vector3 b, float budget, ref float along)
    {
        var steps = new List<Vector3>();
        AddSteps(w, a, b, budget, ref along, steps);
        return steps.Count == 0 ? null : steps[^1];
    }

    /// <summary>
    /// Adds the points along the segment from <paramref name="a"/> to <paramref name="b"/>, in <see cref="HandoverStep"/> steps, while
    /// <paramref name="along"/> stays within <paramref name="budget"/> and each lies <see cref="WellInside"/> loaded zones; false when they stopped
    /// early, else <paramref name="along"/> is advanced by the segment's length.
    /// </summary>
    static bool AddSteps(NavWorld w, Vector3 a, Vector3 b, float budget, ref float along, List<Vector3> steps)
    {
        float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        for (float d = HandoverStep; d < length + HandoverStep; d += HandoverStep)
        {
            float step = MathF.Min(d, length);
            var p = Vector3.Lerp(a, b, step / MathF.Max(length, 1e-3f));
            if (!WellInside(w, p) || along + step > budget) return false;

            steps.Add(p);
        }

        along += length;
        return true;
    }

    /// <summary>
    /// Appends <paramref name="leg"/> onto <paramref name="points"/>, skipping leading or consecutive duplicate positions.
    /// </summary>
    static void AppendLeg(List<Vector3> points, IReadOnlyList<Vector3> leg)
    {
        for (int i = 0; i < leg.Count; i++)
        {
            var p = leg[i];
            if (Vector3.DistanceSquared(points[^1], p) > 1e-4f) points.Add(p);
        }
    }

    /// <summary>
    /// Appends <paramref name="leg"/> onto <paramref name="points"/>, stopping at the first point within <paramref name="radius"/> (X/Z) of
    /// <paramref name="waypoint"/> so an intermediate road leg hands off smoothly to the next road node without entering a wall or boulder on the
    /// node itself.
    /// </summary>
    void AppendTrimmedLeg(List<Vector3> points, IReadOnlyList<Vector3> leg, Vector3 waypoint, float radius)
    {
        float r2 = radius * radius;
        var wp = new Vector2(waypoint.X, waypoint.Z);
        for (int i = 0; i < leg.Count; i++)
        {
            var p = leg[i];
            if (i > 0)
            {
                var prev = leg[i - 1];
                var b = new Vector2(p.X, p.Z) - wp;
                if (b.LengthSquared() <= r2)
                {
                    // Intersect segment prev -> p with the circle of radius around wp when prev lies outside it.
                    var a = new Vector2(prev.X, prev.Z) - wp;
                    if (a.LengthSquared() > r2)
                    {
                        var ab = b - a;
                        float len2 = ab.LengthSquared();
                        if (len2 > 1e-4f)
                        {
                            float dot = Vector2.Dot(a, ab);
                            float disc = dot * dot - len2 * (a.LengthSquared() - r2);
                            if (disc >= 0)
                            {
                                float t = Math.Clamp((-dot - MathF.Sqrt(disc)) / len2, 0, 1);
                                var hit = Vector3.Lerp(prev, p, t);
                                float y = GroundHeight(hit.X, hit.Z, hit.Y);
                                if (MathF.Abs(y - hit.Y) <= TerrainSnapRange) hit = hit with { Y = y };
                                if (Vector3.DistanceSquared(points[^1], hit) > 1e-4f) points.Add(hit);
                            }
                        }
                    }
                    return;
                }
            }
            if (Vector3.DistanceSquared(points[^1], p) > 1e-4f) points.Add(p);
        }
    }

    /// <summary>
    /// Adds a road point (with its ROAD <c>width</c>) to a road route and returns the index of the route's last point that a later blocked stretch
    /// keeps. A road the player walled across (the walls of a town built over it) is no way through: the stretch from the last kept point up to the
    /// point past the wall becomes one terrain-grid leg, which goes round by the gate, and the road walked up to the wall is dropped with it, so a
    /// walker in the town does not follow the road to the wall first and turn back there (engine choice; the original walks its roads on the navmesh,
    /// which has the walls; docs/game/pathfinding.md "Roads").
    /// </summary>
    int RoadPoint(List<RoadWaypoint> route, int kept, Vector3 point, float width, NavAgent agent)
    {
        if (!Coarse.CrossesPlayerBuildings(route[^1].Position, point))
        {
            route.Add(new(point, width));
            return route.Count - 2;
        }

        // Blocked stretches in a row (the town's own houses on the road, then its wall) make one leg from before the first: a leg ending at a
        // road point inside the town would walk there first.
        var start = route[kept].Position;
        route.RemoveRange(kept + 1, route.Count - kept - 1);
        Leg(route, start, point, width, agent);
        return kept;
    }

    /// <summary>
    /// Adds the terrain grid's leg from <paramref name="a"/> to <paramref name="b"/> to the route (its first point is the route's last), with width
    /// 0 on intermediate detour points and <paramref name="endWidth"/> on <paramref name="b"/>, or <paramref name="b"/> alone when the grid has
    /// none.
    /// </summary>
    void Leg(List<RoadWaypoint> route, Vector3 a, Vector3 b, float endWidth, NavAgent agent)
    {
        var leg = Rough(a, b, agent);
        if (leg.Count > 1)
        {
            for (int i = 1; i < leg.Count; i++) route.Add(new(leg[i], i == leg.Count - 1 ? endWidth : 0));
        }
        else
        {
            route.Add(new(b, endWidth));
        }
    }

    /// <summary>
    /// The route over the terrain grid for <paramref name="agent"/>, by its guide when it has one.
    /// </summary>
    List<Vector3> Rough(Vector3 from, Vector3 to, NavAgent agent, Func<Vector3, bool>? shut = null) =>
        agent.Guide is { } guide ? guide.Rough(this, from, to, agent.Water, shut) : Coarse.Find(from, to, agent.Water, shut);

    /// <summary>
    /// The long route: by the roads (<see cref="TryRoadRoute"/>) when the original's rule takes them, else the terrain grid with its start replaced
    /// by a navmesh path up to <see cref="LongHandover"/> inside loaded zones.
    /// </summary>
    PathResult LongRoute(NavWorld w, Vector3 from, Vector3 to, NavAgent agent, bool fromLoaded,
        List<(Vector2 Point, float Width)>? precomputedRoad = null)
    {
        if (TryRoadRoute(ref w, from, to, agent, fromLoaded, verifyLoadedGoal: false, Doors.Version, precomputedRoad) is { } roadPath
            && (roadPath.Found || roadPath.Unreachable))
            return roadPath;

        var route = Rough(from, to, agent);
        if (route.Count == 0) return _fallback.FindPath(from, to);
        if (!fromLoaded) return Unrefined(w, route);
        if (_plansFinely && Known(w, from, to, agent, route) is { } known) return known;

        var stops = Stops(w, route);
        if (stops.Count == 0) return Unrefined(w, route);

        // The navmesh path to the last stop. One out of reach (behind a cliff or a wall the terrain grid does not know) is no place to walk toward:
        // the reachable point nearest it is a dead end, which the next part of the route turned the walker back from.
        var query = new NavQuery(w, Doors);
        var part = Toward(query, from, stops[^1].Point, agent);
        if (part.Found && Near(part.Points[^1], stops[^1].Point)) return HandedOver(w, part.Points, route, stops[^1].Next);

        // Also with no part: a walker already at the reachable point nearest the stop would otherwise push on at the cliff before it.
        if (NavQuery.LastSearchExhaustive)
        {
            var ground = NavQuery.LastSearchReachedRanges();
            if (ShutInByDoor(w, ground, from, stops[^1].Point, agent)) return PathResult.ShutOff;
            if (RoundShutGround(query, ground, from, to, agent) is { } round) return round;
        }

        if (!part.Found) return Unrefined(w, route);

        // Nothing along the route is known to be reached: to the nearest point, and from there the rest of the route is looked for again.
        var rest = Rough(part.Points[^1], to, agent);
        return rest.Count > 1 ? HandedOver(w, part.Points, rest, 1) : HandedOver(w, part.Points, route, stops[^1].Next);
    }

    /// <summary>
    /// The way on the navmesh all along to a goal far off, where the ground between is loaded: the terrain grid of <paramref name="route"/> knows no
    /// cliffs and no walls, and would lead up to the same ones again. Null when there is none, or when the terrain route is shorter by ground that is
    /// not loaded.
    /// </summary>
    PathResult? Known(NavWorld w, Vector3 from, Vector3 to, NavAgent agent, List<Vector3> route)
    {
        var goal = WorldLayout.ZoneOf(to.X, to.Z);
        if (!w.Contains(goal) || !Joined(w, WorldLayout.ZoneOf(from.X, from.Z), goal)) return null;

        var exact = Exact(w, from, to, agent);
        if (!exact.Found) return null;

        return LengthOf(exact.Points) <= LengthOf(route) || route.TrueForAll(p => w.Contains(WorldLayout.ZoneOf(p.X, p.Z))) ? exact : null;
    }

    /// <summary>
    /// How much longer than straight (times, and units on top) the way between two points of a road has to be before the road counts as shut there.
    /// </summary>
    const float RoadShutTimes = 3, RoadShutMore = 1500;

    static float LengthOf(IReadOnlyList<Vector3> points)
    {
        float length = 0;
        for (int i = 1; i < points.Count; i++) length += Vector3.Distance(points[i - 1], points[i]);

        return length;
    }

    /// <summary>
    /// The terrain route <paramref name="route"/> alone, all of it provisional.
    /// </summary>
    PathResult Unrefined(NavWorld w, List<Vector3> route)
    {
        Ahead(w, route, 1);
        return new PathResult(route) { Exact = 1 };
    }

    /// <summary>
    /// The navmesh path <paramref name="head"/>, then <paramref name="route"/> from its point <paramref name="next"/> on provisionally.
    /// </summary>
    internal PathResult HandedOver(NavWorld w, IReadOnlyList<Vector3> head, List<Vector3> route, int next)
    {
        List<Vector3> points = [.. head, .. route.Skip(next)];
        Ahead(w, points, head.Count);
        return new PathResult(points) { Exact = head.Count };
    }

    /// <summary>
    /// The points along <paramref name="route"/> its navmesh part may end at: every <see cref="HandoverStep"/> up to <see cref="LongHandover"/>
    /// while well inside the loaded zones, on the ground, each with the index of the route point after it.
    /// </summary>
    internal List<(int Next, Vector3 Point)> Stops(NavWorld w, List<Vector3> route)
    {
        var stops = new List<(int Next, Vector3 Point)>();
        var steps = new List<Vector3>();
        float along = 0;
        bool goesOn = true;
        for (int i = 1; i < route.Count && goesOn; i++)
        {
            steps.Clear();
            goesOn = AddSteps(w, route[i - 1], route[i], LongHandover, ref along, steps);
            foreach (var p in steps) stops.Add((i, new Vector3(p.X, GroundHeight(p.X, p.Z, p.Y), p.Z)));
        }

        return stops;
    }

    /// <summary>
    /// Whether a door shut for paths is all that keeps a walker at <paramref name="from"/> from <paramref name="stop"/>: <paramref name="ground"/>,
    /// all it can reach, goes on into no zone not loaded, and with every door open it gets there. As for a goal on loaded ground nothing walks
    /// then (docs/game/pathfinding.md "Unreachable goals"); such a walker went to and fro between the points nearest the way on.
    /// </summary>
    static bool ShutInByDoor(NavWorld w, NavKeyRange[] ground, Vector3 from, Vector3 stop, NavAgent agent)
    {
        if (NavFrontier.BordersUnloadedZone(w, ground)) return false;

        return new NavQuery(w).TryCanReach(from, stop, agent) == true;
    }

    /// <summary>
    /// The long route when the walker at <paramref name="from"/> can only reach <paramref name="ground"/>: over the terrain grid again, round the
    /// loaded ground out of its reach, with its navmesh part to the farthest stop within it. The terrain route alone when it leaves the loaded zones
    /// before its first stop; null when no stop is within reach.
    /// </summary>
    PathResult? RoundShutGround(NavQuery query, NavKeyRange[] ground, Vector3 from, Vector3 to, NavAgent agent)
    {
        var w = query.World;
        var route = Rough(from, to, agent,
            p => w.Contains(WorldLayout.ZoneOf(p.X, p.Z)) && !Reached(w, ground, p, CoarseRoute.Cell / 2));

        // A route that leaves the loaded ground at once, from a walker at its edge, has no stop to test: it is taken as it is.
        var stops = Stops(w, route);
        if (stops.Count == 0) return route.Count > 1 ? Unrefined(w, route) : null;

        for (int i = stops.Count - 1; i >= 0; i--)
        {
            if (!Reached(w, ground, stops[i].Point, NavQuery.GoalSnap)) continue;

            var head = Exact(query, from, stops[i].Point, agent);
            if (head.Found) return HandedOver(w, head.Points, route, stops[i].Next);
        }

        return null;
    }

    /// <summary>
    /// Whether the mesh within <paramref name="reach"/> of <paramref name="p"/> is on <paramref name="ground"/>, the polygons a search reached.
    /// </summary>
    static bool Reached(NavWorld w, NavKeyRange[] ground, Vector3 p, float reach) =>
        w.TryFindPolygon(p, reach, out var polygon) && NavKeyRange.Contains(ground, polygon.Key);

    /// <summary>
    /// Whether <paramref name="end"/> lies within <see cref="NavQuery.GoalSnap"/> of <paramref name="target"/> (X/Z).
    /// </summary>
    static bool Near(Vector3 end, Vector3 target) =>
        Vector2.Distance(new(end.X, end.Z), new(target.X, target.Z)) <= NavQuery.GoalSnap;

    /// <summary>
    /// Whether a way between two places is one search over the loaded map, not a long route.
    /// </summary>
    internal bool InOneSearch(Vector3 from, Vector3 to) =>
        _world.Contains(WorldLayout.ZoneOf(from.X, from.Z)) && _world.Contains(WorldLayout.ZoneOf(to.X, to.Z))
        && Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) <= LongRouteReach
        && Joined(_world, WorldLayout.ZoneOf(from.X, from.Z), WorldLayout.ZoneOf(to.X, to.Z));

    /// <summary>
    /// Whether loaded zones lead from <paramref name="a"/> to <paramref name="b"/> side by side (both loaded).
    /// </summary>
    static bool Joined(NavWorld w, ZoneCoordinate a, ZoneCoordinate b)
    {
        var seen = new HashSet<ZoneCoordinate> { a };
        var queue = new Queue<ZoneCoordinate>([a]);
        while (queue.TryDequeue(out var z))
        {
            if (z == b) return true;
            foreach (var next in (ReadOnlySpan<ZoneCoordinate>)[new(z.X - 1, z.Y), new(z.X + 1, z.Y), new(z.X, z.Y - 1), new(z.X, z.Y + 1)])
                if (w.Contains(next) && seen.Add(next)) queue.Enqueue(next);
        }
        return false;
    }

    /// <summary>
    /// Whether the point and everything within <see cref="HandoverMargin"/> of it lies on loaded zones.
    /// </summary>
    internal static bool WellInside(NavWorld w, Vector3 p)
    {
        for (int dz = -1; dz <= 1; dz += 2)
            for (int dx = -1; dx <= 1; dx += 2)
                if (!w.Contains(WorldLayout.ZoneOf(p.X + dx * HandoverMargin, p.Z + dz * HandoverMargin))) return false;
        return true;
    }
}
