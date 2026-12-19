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

    /// <param name="routeTerrain">Makes the finer height function the long-range grid is built from (<see cref="CoarseRoute"/>); null:
    /// <paramref name="terrainHeight"/>.</param>
    /// <param name="routeObstacles">Makes the building footprints the long-range grid avoids; null: none.</param>
    public NavmeshWalkability(Func<float, float, float> terrainHeight, IWalkability? fallback = null, Func<Func<float, float,
            float>>? routeTerrain = null,
        Func<IReadOnlyList<Vector2[]>>? routeObstacles = null)
    {
        _ground = terrainHeight;
        this._fallback = fallback ?? new OpenGroundWalkability(terrainHeight);
        _coarse = new Lazy<CoarseRoute>(() => new CoarseRoute(terrainHeight, routeTerrain, routeObstacles));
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

        _world = value;

        // An entry is only ever read for the world it was found on (Remembered), and it holds that world: left in, each kept every mesh of its
        // world alive, a dropped zone's too, until the table's own limits cleared it.
        _unreachable.Clear();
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
    /// As <see cref="IsWalkable(float, float, float)"/>, without the polygon within <see cref="EdgeTolerance"/>: a walker that stands only by it is
    /// at the edge of a hole in the mesh.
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
        if (!w.TryFindPolygon(at, reach, out var face, out _, f => Filtered(w, f))) return null;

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
            lowest = MathF.Min(lowest, s);
            float reach = MathF.Min(h, s);
            if (reach > nearY + StandRise || reach <= layer || near && MathF.Max(h, s) < nearY - StandDrop) continue;
            layer = reach;
            y = s;
            reachable = true;
        }

        // The edge's surface is the walker's as a layer's is (SurfaceNear): its plain snap could take a top beside the walker's floor (a stair's
        // parapet 18 above its steps, #1587) and lift it there. Past a floor's edge it is air.
        if (!reachable && near && edges && w.TryEdgeHeight(x, z, nearY, EdgeTolerance, out float beside)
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
        if (beside && MathF.Abs(t - nearY) <= StandRise && MathF.Abs(t - h) <= TerrainSnapRange) return t;

        // A walker on bare ground over a polygon sagging under it however far (a polygon is planar between its corners and spans the terrain's
        // humps): the ground (Observed: 31 under a hillside west of the Hub, zone 19.34, where the original's polygon sags 28 too).
        bool onGround = t <= nearY + StandRise && t >= nearY - StandDrop;
        return !surface && onGround && h < t ? t : s;
    }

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
    public CoarseRoute Coarse => _coarse.Value;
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
    /// checks <see cref="Remembered"/> first, tries the road network for trips over <see cref="RoadNetwork.LoadedMinTrip"/> (proving reachability
    /// from the road exit side so road trips do not pay for a second full start-to-goal search, falling back to full <see cref="Exact"/> and
    /// unreachable resolution whenever exit reachability or the initial road entry fails), and otherwise runs the ordinary navmesh search.
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to, NavAgent agent)
    {
        var w = _world;
        bool fromLoaded = w.Contains(WorldLayout.ZoneOf(from.X, from.Z));
        float dist = Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z));
        if (!fromLoaded || !w.Contains(WorldLayout.ZoneOf(to.X, to.Z)) || dist > LongRouteReach)
            return LongRoute(w, from, to, agent, fromLoaded);

        int doors = Doors.Version;
        var key = UnreachableKey(w, to, agent);
        if (Remembered(w, from, to, agent, key, doors) is { } known) return known;

        var origWorld = w;
        // Loaded trips over LoadedMinTrip (1000) try the road network first (CharMovement::setDestination 0x140661270), proving goal reachability
        // from the road exit before returning a partial road head so unreachable goals still fall through to Exact + UnreachableOrSnap without
        // paying for a full start-to-goal Exact on reachable road trips.
        if (TryRoadRoute(ref w, from, to, agent, fromLoaded: true, verifyLoadedGoal: true) is { Found: true } roadPath)
            return roadPath;

        var exact = ExactWithKeepStanding(ref w, from, to, agent);
        if (exact.Found) return exact;
        // Both ends loaded but in separate blocks of loaded zones (two groups of walkers far apart): a long route like any other through the zones
        // between, not a straight line from the nearest reachable point. Within one block the navmesh's answer stands (the terrain search is not
        // run).
        if (!Joined(w, WorldLayout.ZoneOf(from.X, from.Z), WorldLayout.ZoneOf(to.X, to.Z)))
            return LongRoute(w, from, to, agent, fromLoaded);

        if (!ReferenceEquals(w, origWorld)) key = UnreachableKey(w, to, agent);
        return UnreachableOrSnap(w, from, to, agent, key, doors, exact);
    }

    /// <summary>
    /// Resolves a failed <see cref="Exact"/> search over joined loaded zones: snaps within <see cref="NavQuery.GoalSnap"/>, returns provisional
    /// when an open frontier could still connect walker and goal, or remembers and returns <see cref="PathResult.ShutOff"/>.
    /// </summary>
    PathResult UnreachableOrSnap(NavWorld w, Vector3 from, Vector3 to, NavAgent agent, (NavRef, float, bool)? key, int doors, PathResult fallback)
    {
        var part = Toward(w, from, to, agent);
        if (!part.Found) return fallback;

        long[] ground = key is null ? [] : NavQuery.LastSearchReached();
        var nearest = part.Points[^1];
        bool arrives = Arrives(w, nearest, to);

        // Not proven unreachable while both the walker's ground and the goal's go on into zones not loaded: they may meet there.
        if (!arrives && key is { } goal && Unproven(w, goal.Item1, ground) is { Count: > 0 } open) return Provisional(part, to, open);

        // Also after a search cut short by its limit: the exact search would be cut short the same way, so the walker gets this same answer.
        if (key is { } found) Remember(found, new Unreachable(w, doors, nearest, arrives, ground, Volatile.Read(ref _tick)));

        return arrives ? part : PathResult.ShutOff;
    }

    /// <summary>
    /// The zones not loaded that both <paramref name="ground"/> (the walker's, as the failed search covered it) and the goal polygon's ground
    /// border (<see cref="NavFrontier"/>); empty when either is closed inside the loaded zones, which proves the goal unreachable. Observed (#1421
    /// save): a hilltop in 28.46 whose only way down runs through 28.47 had no path while 28.47 was not loaded, so a move order to it was dropped.
    /// Always empty when the host streams no zones in (<see cref="StreamsZones"/>); zones off the world's grid never load.
    /// </summary>
    HashSet<ZoneCoordinate> Unproven(NavWorld w, NavRef goal, long[] ground)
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

        return new PathResult([.. part.Points, to]) { Exact = part.Points.Count };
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
        if (w.TryFindPolygon(goal, NavQuery.GoalSnap, out _, out _)) return false;

        return w.TryFindGoalPolygon(goal, out _, out var snapped) && Arrives(end, snapped);
    }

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

        // The same ground: the walker's start polygon is one the failed search covered.
        if (!w.TryFindPolygon(from, NavQuery.StartSnap, out var start, out _) || Array.BinarySearch(hit.Ground, start.Key) < 0)
            return null;

        // The remembered point is the nearest to the goal asked for then. Within this goal's snap too it is the path's end; one that ended a path
        // then says nothing of where a path to another point of the polygon ends, so that is searched for.
        bool arrives = Arrives(w, hit.Nearest, to);
        if (hit.Arrived && !arrives) return null;

        var near = new NavQuery(w, Doors).FindPath(from, hit.Nearest, agent, null, out _);
        if (!near.Found) return null;

        return arrives ? FromWalker(from, near) : PathResult.ShutOff;
    }

    /// <summary>
    /// Remembers <paramref name="goal"/> as unreachable (<see cref="_unreachable"/>); at either limit everything remembered is dropped first.
    /// Not when the navmesh was replaced since the search began: nothing would read the entry, and it would hold the old world.
    /// </summary>
    void Remember((NavRef, float, bool) goal, Unreachable found)
    {
        if (!ReferenceEquals(found.World, _world)) return;

        if (_unreachable.Count >= UnreachableLimit || Interlocked.Add(ref _groundKept, found.Ground.Length) > GroundLimit)
        {
            _unreachable.Clear();
            Interlocked.Exchange(ref _groundKept, found.Ground.Length);
        }

        _unreachable[goal] = found;
    }

    /// <summary>
    /// What is remembered of a goal found unreachable: the navmesh it was found on (any other mesh, after a zone went live or unloaded, asks again),
    /// the doors' version (NavDoors.Version), the nearest reachable point, whether that point was within the goal's snap (<see cref="Arrives"/>: the
    /// path ended there),
    /// the ground the failed search covered (<see cref="NavQuery.LastSearchReached"/>) and the world tick it was found on.
    /// </summary>
    readonly record struct Unreachable(NavWorld World, int Doors, Vector3 Nearest, bool Arrived, long[] Ground, long At);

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
    }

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
    PathResult Toward(NavWorld w, Vector3 from, Vector3 to, NavAgent agent)
    {
        var path = new NavQuery(w, Doors).FindPathToward(from, to, agent);
        return path.Found ? FromWalker(from, path) : path;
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
    PathResult Exact(NavWorld w, Vector3 from, Vector3 to, NavAgent agent)
    {
        var query = new NavQuery(w, Doors);
        var path = OnGround(query.FindPath(from, to, agent, null, out var start));

        // A walker off the mesh (pushed beside a stair) can be nearest to a polygon it cannot step onto: the corner of the stair over it, whose
        // simplified height snaps to the walker's own ground. Its path then begins with a wall, so the next nearest starts are tried, the first whose
        // way the walker can step along taken (docs/game/pathfinding.md "Own builder").
        if (start.Zone < 0 || IsOnMesh(w, from) || path.Found && Steppable(from, path.Points)) return path;
        if (NextStart(query, from, to, agent, start) is { } next) return next;

        // In a hole under a raised floor (inside a hut's base, #780) every next start can be on the floor over it, out of its reach: the nearest
        // start at its own height is taken, which it walks out of the hole to (MovementSystem.EscapesToward).
        var level = OnGround(query.FindPath(from, to, agent, at => !AtHeight(w, at, from), out var levelStart));
        return levelStart.Zone >= 0 && level.Found ? level : path;

        PathResult OnGround(PathResult found) => found.Found ? FromWalker(from, found) : found;
    }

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
        for (int k = 0; k < OffMeshStarts; k++)
        {
            var other = query.FindPath(from, to, agent, at => tried.Contains(at) || failed.Contains(at.Key), out start);
            if (start.Zone < 0) break;

            tried.Add(start);
            NavQuery.AddReachedByFailed(failed);
            if (!other.Found) continue;

            var points = FromWalker(from, other);
            if (Steppable(from, points.Points)) return points;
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
    /// step onto the stair's foot and walked up its side).
    /// </summary>
    internal PathResult FromWalker(Vector3 from, PathResult found)
    {
        var points = new List<Vector3>(found.Points.Count + 1);
        if (Vector2.Distance(new(from.X, from.Z), new(found.Points[0].X, found.Points[0].Z)) > OffMeshStart)
            points.Add(from);
        foreach (var p in found.Points)
            points.Add(new Vector3(p.X, GroundHeight(p.X, p.Z, p.Y) is var y && MathF.Abs(y - p.Y) <= TerrainSnapRange ? y : p.Y, p.Z));
        return new PathResult(points);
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
    /// The road network long routes may take (<see cref="TryRoadRoute"/>); null: none, the terrain grid alone.
    /// </summary>
    public RoadNetwork? Roads { get; set; }

    /// <summary>
    /// How far (units) along a road route its chained navmesh head reaches at most before leaving the rest provisional for continuation (engine
    /// choice: avoids running navmesh searches for the whole trip upfront while still hugging curves within the loaded head).
    /// </summary>
    public const float RoadHandover = 1500;

    /// <summary>
    /// Squared X/Z distance to the final goal below which a road walker leaves the road for the final goal (<b>Verified</b>,
    /// <c>CharMovement::update</c> <c>0x14065ffa0</c>, <c>_UNK_1416fc984 = 300000.0</c>, sqrt = 547.7 units).
    /// </summary>
    internal const float RoadLeaveDistanceSq = 300000;

    /// <summary>
    /// Continues an existing road route (<paramref name="waypoints"/>, with fresh final goal <paramref name="to"/>) from <paramref name="from"/>
    /// without re-running <see cref="RoadNetwork.Route"/>, so zone-load repaths and provisional continuations keep following the committed road.
    /// When <paramref name="to"/> is loaded within <see cref="LongRouteReach"/>, checks <see cref="Remembered"/> and exit reachability first so
    /// newly loaded unreachable goals answer <see cref="PathResult.ShutOff"/> immediately without running a full start-to-goal <see cref="Exact"/>
    /// on reachable road trips.
    /// </summary>
    internal PathResult ContinueRoad(Vector3 from, Vector3 to, RoadWaypoint[] waypoints, NavAgent agent)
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

            bool exitOk = waypoints.Length >= 2 && (dist <= RoadHandover || CanReachGoalFromExit(w, waypoints, to, agent));
            if (exitOk)
            {
                var road = WalkRoadWaypoints(ref w, from, to, waypoints, agent, fromLoaded: true, verifyLoadedGoal: true);
                if (road.Found) return road;
            }

            var exact = ExactWithKeepStanding(ref w, from, to, agent);
            if (exact.Found) return exact;
            if (Joined(w, WorldLayout.ZoneOf(from.X, from.Z), WorldLayout.ZoneOf(to.X, to.Z)))
            {
                if (!ReferenceEquals(w, origWorld)) key = UnreachableKey(w, to, agent);
                return UnreachableOrSnap(w, from, to, agent, key, doors, exact);
            }
        }

        return WalkRoadWaypoints(ref w, from, to, waypoints, agent, fromLoaded, verifyLoadedGoal: false);
    }

    /// <summary>
    /// Tries the road network from <paramref name="from"/> to <paramref name="to"/> for <paramref name="agent"/> using
    /// <see cref="RoadNetwork.LoadedMinTrip"/>; returns null when roads are not taken. When <paramref name="verifyLoadedGoal"/> is true, proves
    /// goal reachability from the road exit when the goal lies beyond <see cref="RoadHandover"/> so unreachable loaded goals fall back to
    /// <see cref="FindPath"/>'s <see cref="Exact"/> and <see cref="UnreachableOrSnap"/> without running a full start-to-goal search on reachable
    /// road trips.
    /// </summary>
    PathResult? TryRoadRoute(ref NavWorld w, Vector3 from, Vector3 to, NavAgent agent, bool fromLoaded, bool verifyLoadedGoal)
    {
        if (agent.RoadPreference <= 0
            || Roads?.RouteWithWidths(new(from.X, from.Z), new(to.X, to.Z), agent.RoadPreference, RoadNetwork.LoadedMinTrip) is not { } via)
            return null;

        if (verifyLoadedGoal && Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) > RoadHandover
            && !CanReachGoalFromExit(w, via[^2].Point, to, agent))
            return null;

        var waypoints = BuildRoadWaypoints(w, from, to, via, agent, fromLoaded);
        return WalkRoadWaypoints(ref w, from, to, waypoints, agent, fromLoaded, verifyLoadedGoal);
    }

    /// <summary>
    /// Whether the final goal <paramref name="to"/> is reachable on the navmesh from the road exit point <paramref name="exit"/>; false when the
    /// exit's zone is not loaded so loaded-trip callers fall back to <see cref="Exact"/> and frontier checking.
    /// </summary>
    bool CanReachGoalFromExit(NavWorld w, Vector2 exit, Vector3 to, NavAgent agent)
    {
        if (!w.Contains(WorldLayout.ZoneOf(exit.X, exit.Y))) return false;
        float terrainY = MathF.Max(_ground(exit.X, exit.Y), WorldWater.Height);
        var exitPos = new Vector3(exit.X, GroundHeight(exit.X, exit.Y, terrainY), exit.Y);
        return new NavQuery(w, Doors).CanReach(exitPos, to, agent);
    }

    /// <summary>
    /// Overload of <see cref="CanReachGoalFromExit(NavWorld, Vector2, Vector3, NavAgent)"/> reading the exit point from
    /// <paramref name="waypoints"/> (the waypoint immediately before the final goal); false when no road waypoint precedes the final goal.
    /// </summary>
    bool CanReachGoalFromExit(NavWorld w, RoadWaypoint[] waypoints, Vector3 to, NavAgent agent) =>
        waypoints.Length >= 2 && CanReachGoalFromExit(w, new Vector2(waypoints[^2].Position.X, waypoints[^2].Position.Z), to, agent);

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
    /// Chains exact navmesh legs waypoint by waypoint along <paramref name="waypoints"/> (ending at fresh <paramref name="goal"/>) up to
    /// <see cref="RoadHandover"/> inside loaded zones (engine choice: plans legs ahead instead of retargeting every frame), leaving the rest
    /// provisional with <see cref="PathResult.RoadWaypoints"/> and <see cref="PathResult.RoadStopCursors"/> populated.
    /// </summary>
    PathResult WalkRoadWaypoints(ref NavWorld w, Vector3 from, Vector3 goal, RoadWaypoint[] waypoints, NavAgent agent, bool fromLoaded,
        bool verifyLoadedGoal)
    {
        if (waypoints.Length == 0) return PathResult.NotFound;
        if (!fromLoaded) return ProvisionalRoad(w, from, goal, waypoints, 0, null);

        var points = new List<Vector3> { from };
        var stopCursors = new List<int>();
        var cur = from;
        float along = 0;
        int next = 0;
        bool borderStop = false;
        bool skippedSinceMove = false;

        while (next < waypoints.Length)
        {
            bool final = next == waypoints.Length - 1;
            if (!final && DistSq2D(cur, goal) < RoadLeaveDistanceSq)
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
            if (!inLoaded || along + seg > RoadHandover)
            {
                if (verifyLoadedGoal && inLoaded && skippedSinceMove) return PathResult.NotFound;
                bool stepped = TryPartialRoadStep(ref w, points, cur, wp.Position, along, agent, verifyLoadedGoal);
                if (verifyLoadedGoal && (!stepped || points.Count == 1)) return PathResult.NotFound;
                borderStop = !inLoaded || !stepped;
                break;
            }

            int doors = Doors.Version;
            var goalPos = final ? goal : new Vector3(wp.Position.X, GroundHeight(wp.Position.X, wp.Position.Z, wp.Position.Y), wp.Position.Z);
            var leg = ExactWithKeepStanding(ref w, cur, goalPos, agent, allowKeepStanding: points.Count == 1);
            if (leg.Found)
            {
                var prev = cur;
                if (!final && wp.Width > 0) AppendTrimmedLeg(points, leg.Points, wp.Position, wp.Width);
                else AppendLeg(points, leg.Points);
                cur = points[^1];
                along += Vector2.Distance(new(prev.X, prev.Z), new(cur.X, cur.Z));
                stopCursors.Add(points.Count - 2);
                skippedSinceMove = false;
                next++;
                if (along >= RoadHandover) break;
                continue;
            }

            if (!final)
            {
                if (TrySkipOrRedecideNode(w, cur, goal, goalPos, wp, agent, points, stopCursors, verifyLoadedGoal, ref along, ref cur,
                        ref skippedSinceMove) is { } redecided)
                    return redecided;
                next++;
                if (along >= RoadHandover) break;
                continue;
            }

            if (ResolveFinalRoadGoal(w, cur, goalPos, agent, doors, points, waypoints, stopCursors, rememberUnreachable: !verifyLoadedGoal)
                is { } resolved)
                return resolved;
            borderStop = points.Count == 1;
            break;
        }

        // A curved road whose straight start-to-goal distance is within RoadHandover skipped the upfront exit check; if the walked road prefix
        // still stopped provisional before reaching the final goal, check exit reachability now before returning a provisional road path.
        if (verifyLoadedGoal && next < waypoints.Length && Vector2.Distance(new(from.X, from.Z), new(goal.X, goal.Z)) <= RoadHandover
            && !CanReachGoalFromExit(w, waypoints, goal, agent))
            return PathResult.NotFound;

        return FinishRoadPath(w, from, goal, waypoints, points, stopCursors, next, borderStop, verifyLoadedGoal);
    }

    /// <summary>
    /// Runs <see cref="Exact"/> from <paramref name="from"/> to <paramref name="to"/>; when it fails and <paramref name="allowKeepStanding"/> is
    /// true for a walker on a region its zone's pruning dropped (its way to a seed leads through an unloaded zone), asks <see cref="KeepStanding"/>
    /// to keep that region, refreshes <paramref name="w"/> and retries once.
    /// </summary>
    PathResult ExactWithKeepStanding(ref NavWorld w, Vector3 from, Vector3 to, NavAgent agent, bool allowKeepStanding = true)
    {
        var result = Exact(w, from, to, agent);
        if (!result.Found && allowKeepStanding && !IsWalkable(from.X, from.Z, from.Y) && KeepStanding?.Invoke(from) == true)
        {
            w = _world;
            result = Exact(w, from, to, agent);
        }
        return result;
    }

    /// <summary>
    /// Assembles the final <see cref="PathResult"/> after <see cref="WalkRoadWaypoints"/> finishes its exact prefix. When
    /// <paramref name="verifyLoadedGoal"/> is true, never returns an unwalked provisional road so loaded callers fall back to <see cref="Exact"/>
    /// and <see cref="UnreachableOrSnap"/>.
    /// </summary>
    PathResult FinishRoadPath(NavWorld w, Vector3 from, Vector3 goal, RoadWaypoint[] waypoints, List<Vector3> points, List<int> stopCursors,
        int next, bool borderStop, bool verifyLoadedGoal)
    {
        if (points.Count == 1)
            return !verifyLoadedGoal && (borderStop || !WellInside(w, from))
                ? ProvisionalRoad(w, from, goal, waypoints, next, stopCursors)
                : PathResult.NotFound;

        if (next >= waypoints.Length)
            return new PathResult(points) { Exact = int.MaxValue, RoadWaypoints = waypoints, RoadStopCursors = [.. stopCursors] };

        int exact = points.Count;
        for (int i = next; i < waypoints.Length; i++) points.Add(i == waypoints.Length - 1 ? goal : waypoints[i].Position);
        Ahead(w, points, exact);
        return new PathResult(points) { Exact = exact, RoadWaypoints = waypoints, RoadStopCursors = [.. stopCursors] };
    }

    /// <summary>
    /// Handles a failed exact leg to an intermediate road waypoint: skips the node when no path advances from <paramref name="cur"/> (no skip limit,
    /// <c>FUN_14045bbb0</c>), trims and advances when a partial path reaches inside <paramref name="wp"/>'s ROAD <c>width</c>, or walks to the
    /// partial end, drops the road there and re-decides the full road try from that spot (<c>CharMovement::update</c> <c>0x14065ffa0</c>).
    /// </summary>
    PathResult? TrySkipOrRedecideNode(NavWorld w, Vector3 cur, Vector3 goal, Vector3 goalPos, RoadWaypoint wp, NavAgent agent,
        List<Vector3> points, List<int> stopCursors, bool verifyLoadedGoal, ref float along, ref Vector3 nextCur, ref bool skippedSinceMove)
    {
        var part = Toward(w, cur, goalPos, agent);
        // Engine choice: treat <= 1 unit of X/Z progress from Toward as no-path so Havok's +0x90 == 3 (skip) vs +0x88 == 1 (redecide) split holds.
        if (!part.Found || DistSq2D(part.Points[^1], cur) <= 1)
        {
            stopCursors.Add(points.Count - 2);
            skippedSinceMove = true;
            return null;
        }

        var end = part.Points[^1];
        if (wp.Width > 0 && DistSq2D(end, wp.Position) < wp.Width * wp.Width)
        {
            AppendTrimmedLeg(points, part.Points, wp.Position, wp.Width);
            nextCur = points[^1];
            along += Vector2.Distance(new(cur.X, cur.Z), new(nextCur.X, nextCur.Z));
            stopCursors.Add(points.Count - 2);
            skippedSinceMove = false;
            return null;
        }

        if (wp.Width <= 0 && Arrives(w, end, goalPos))
        {
            AppendLeg(points, part.Points);
            nextCur = points[^1];
            along += Vector2.Distance(new(cur.X, cur.Z), new(nextCur.X, nextCur.Z));
            stopCursors.Add(points.Count - 2);
            skippedSinceMove = false;
            return null;
        }

        // On a loaded trip within LongRouteReach where a road leg stops short of its node's width circle, verify reachability to the final goal
        // before accepting a partial walk or re-decision so shut-in starts and blocked roads return ShutOff immediately.
        if (verifyLoadedGoal && (points.Count == 1 || !new NavQuery(w, Doors).CanReach(end, goal, agent)))
            return PathResult.NotFound;

        AppendLeg(points, part.Points);
        return RedecideFrom(w, points, points[^1], goal, agent, rememberUnreachable: !verifyLoadedGoal);
    }

    /// <summary>
    /// Drops the current road route at <paramref name="at"/> and re-runs the full road try (entry, exit and cost test) from <paramref name="at"/> to
    /// <paramref name="goal"/>, matching <c>CharMovement::update</c> (<c>0x14065ffa0</c>) when a road walk ends short of its node's width circle.
    /// </summary>
    PathResult RedecideFrom(NavWorld w, List<Vector3> points, Vector3 at, Vector3 goal, NavAgent agent, bool rememberUnreachable)
    {
        int exact = points.Count;
        if (DistSq2D(at, goal) >= RoadLeaveDistanceSq && agent.RoadPreference > 0
            && Roads?.RouteWithWidths(new(at.X, at.Z), new(goal.X, goal.Z), agent.RoadPreference, RoadNetwork.LoadedMinTrip) is { } via)
        {
            var fresh = BuildRoadWaypoints(w, at, goal, via, agent, fromLoaded: true);
            for (int i = 0; i < fresh.Length; i++) points.Add(i == fresh.Length - 1 ? goal : fresh[i].Position);
            Ahead(w, points, exact);
            return new PathResult(points) { Exact = exact, RoadWaypoints = fresh, RoadStopCursors = [] };
        }

        if (w.Contains(WorldLayout.ZoneOf(goal.X, goal.Z)) && Vector2.Distance(new(at.X, at.Z), new(goal.X, goal.Z)) <= LongRouteReach)
        {
            int doors = Doors.Version;
            var direct = Exact(w, at, goal, agent);
            if (direct.Found)
            {
                AppendLeg(points, direct.Points);
                return new PathResult(points);
            }

            if (ResolveFinalRoadGoal(w, at, goal, agent, doors, points, null, null, rememberUnreachable) is { } resolved)
                return resolved;
        }

        var rest = Coarse.Find(at, goal, agent.Water);
        if (rest.Count > 1) points.AddRange(rest.Skip(1));
        else points.Add(goal);
        Ahead(w, points, exact);
        return new PathResult(points) { Exact = exact };
    }

    /// <summary>
    /// Squared horizontal (X/Z) distance between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    static float DistSq2D(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// Builds a provisional road path from <paramref name="from"/> through <paramref name="waypoints"/> starting at <paramref name="start"/> (ending
    /// at fresh <paramref name="goal"/>) and requests the unloaded zones ahead.
    /// </summary>
    PathResult ProvisionalRoad(NavWorld w, Vector3 from, Vector3 goal, RoadWaypoint[] waypoints, int start, List<int>? stopCursors)
    {
        var provisional = new List<Vector3>(waypoints.Length - start + 1) { from };
        for (int i = start; i < waypoints.Length; i++) provisional.Add(i == waypoints.Length - 1 ? goal : waypoints[i].Position);
        Ahead(w, provisional, 1);
        return new PathResult(provisional)
        {
            Exact = 1,
            RoadWaypoints = waypoints,
            RoadStopCursors = stopCursors is { Count: > 0 } ? [.. stopCursors] : [],
        };
    }

    /// <summary>
    /// Steps partway along a long straight road segment or toward a loaded zone border when little exact distance was built yet; returns false when
    /// even the first <see cref="HandoverStep"/> leaves <see cref="WellInside"/> loaded zones, or (when <paramref name="verifyLoadedGoal"/> is true)
    /// when an exact step to the handover point cannot be found.
    /// </summary>
    bool TryPartialRoadStep(ref NavWorld w, List<Vector3> points, Vector3 cur, Vector3 wp, float along, NavAgent agent, bool verifyLoadedGoal)
    {
        // Engine choice: once at least half the RoadHandover budget is already planned as exact legs, stop here instead of spending another search.
        if (points.Count > 1 && along >= RoadHandover * 0.5f) return true;

        float budget = MathF.Max(HandoverStep, RoadHandover - along);
        if (StepAlong(w, cur, wp, budget) is not { } target) return false;

        float groundY = MathF.Max(_ground(target.X, target.Z), WorldWater.Height);
        var targetOnGround = new Vector3(target.X, GroundHeight(target.X, target.Z, groundY), target.Z);
        if (verifyLoadedGoal)
        {
            var exact = ExactWithKeepStanding(ref w, cur, targetOnGround, agent, allowKeepStanding: points.Count == 1);
            if (!exact.Found) return false;
            AppendLeg(points, exact.Points);
            return true;
        }

        var part = Toward(w, cur, targetOnGround, agent);
        if (!part.Found && points.Count == 1 && !IsWalkable(cur.X, cur.Z, cur.Y) && KeepStanding?.Invoke(cur) == true)
        {
            w = _world;
            part = Toward(w, cur, targetOnGround, agent);
        }
        if (part.Found) AppendLeg(points, part.Points);
        return true;
    }

    /// <summary>
    /// Resolves a loaded final road waypoint after <see cref="Exact"/> failed: leaves the final waypoint provisional when zones are not joined,
    /// accepts a <see cref="Toward"/> snap within <see cref="NavQuery.GoalSnap"/>, keeps provisional when an open frontier could still connect them,
    /// or remembers (when <paramref name="rememberUnreachable"/> is true) and returns <see cref="PathResult.ShutOff"/> when proven unreachable.
    /// Returns null to keep the exact prefix and leave the final waypoint provisional.
    /// </summary>
    PathResult? ResolveFinalRoadGoal(NavWorld w, Vector3 cur, Vector3 goalPos, NavAgent agent, int doors, List<Vector3> points,
        RoadWaypoint[]? waypoints, List<int>? stopCursors, bool rememberUnreachable)
    {
        if (!Joined(w, WorldLayout.ZoneOf(cur.X, cur.Z), WorldLayout.ZoneOf(goalPos.X, goalPos.Z)))
            return null;

        var towardFinal = Toward(w, cur, goalPos, agent);
        if (towardFinal.Found && Arrives(w, towardFinal.Points[^1], goalPos))
        {
            AppendLeg(points, towardFinal.Points);
            stopCursors?.Add(points.Count - 2);
            return new PathResult(points)
            {
                Exact = int.MaxValue,
                RoadWaypoints = waypoints,
                RoadStopCursors = stopCursors is not null ? [.. stopCursors] : null,
            };
        }

        if (!towardFinal.Found) return PathResult.NotFound;

        var key = UnreachableKey(w, goalPos, agent);
        long[] ground = key is null ? [] : NavQuery.LastSearchReached();
        if (key is { } openGoal && Unproven(w, openGoal.Item1, ground) is { Count: > 0 } open)
        {
            AppendLeg(points, towardFinal.Points);
            return Provisional(new PathResult(points), goalPos, open) with
            {
                RoadWaypoints = waypoints,
                RoadStopCursors = stopCursors is not null ? [.. stopCursors] : null,
            };
        }

        if (!rememberUnreachable) return PathResult.NotFound;
        if (key is { } found)
            Remember(found, new Unreachable(w, doors, towardFinal.Points[^1], false, ground, Volatile.Read(ref _tick)));
        return PathResult.ShutOff;
    }

    /// <summary>
    /// Farthest point along the segment from <paramref name="a"/> to <paramref name="b"/>, in <see cref="HandoverStep"/> steps up to
    /// <paramref name="budget"/> units, that still lies <see cref="WellInside"/> loaded zones; null when even the first step leaves them.
    /// </summary>
    static Vector3? StepAlong(NavWorld w, Vector3 a, Vector3 b, float budget)
    {
        float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        float cap = MathF.Min(length, budget);
        Vector3? best = null;
        for (float d = HandoverStep; d < cap + HandoverStep; d += HandoverStep)
        {
            float clamped = MathF.Min(d, cap);
            var p = Vector3.Lerp(a, b, clamped / MathF.Max(length, 1e-3f));
            if (!WellInside(w, p)) break;
            best = p;
        }
        return best;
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
        var leg = Coarse.Find(a, b, agent.Water);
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
    /// The long route: by the roads (<see cref="TryRoadRoute"/>) when the original's rule takes them, else the terrain grid with its start replaced
    /// by a navmesh path up to <see cref="LongHandover"/> inside loaded zones.
    /// </summary>
    PathResult LongRoute(NavWorld w, Vector3 from, Vector3 to, NavAgent agent, bool fromLoaded)
    {
        if (TryRoadRoute(ref w, from, to, agent, fromLoaded, verifyLoadedGoal: false) is { } roadPath && (roadPath.Found || roadPath.Unreachable))
            return roadPath;

        var route = Coarse.Find(from, to, agent.Water);
        if (route.Count == 0) return _fallback.FindPath(from, to);
        if (!fromLoaded)
        {
            Ahead(w, route, 1);
            return new PathResult(route) { Exact = 1 };
        }

        // The handover: the farthest point along the route, in steps, that lies well inside the loaded zones, and the index of the route point after
        // it.
        (int Next, Vector3 Point)? handover = null;
        float along = 0;
        for (int i = 1; i < route.Count; i++)
        {
            var a = route[i - 1];
            var b = route[i];
            float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            bool left = false;
            for (float d = HandoverStep; d < length + HandoverStep; d += HandoverStep)
            {
                var p = Vector3.Lerp(a, b, MathF.Min(d, length) / MathF.Max(length, 1e-3f));
                if (!WellInside(w, p) || along + MathF.Min(d, length) > LongHandover)
                {
                    left = true;
                    break;
                }
                handover = (i, p);
            }
            if (left) break;
            along += length;
        }
        if (handover is not var (next, point))
        {
            Ahead(w, route, 1);
            return new PathResult(route) { Exact = 1 };
        }

        // The navmesh path there, or to the reachable point nearest it (it may stand in a building, or behind a wall or a cliff the terrain grid does
        // not know); from such a point the rest of the route is looked for again.
        var target = new Vector3(point.X, GroundHeight(point.X, point.Z, point.Y), point.Z);
        var part = Toward(w, from, target, agent);
        if (!part.Found)
        {
            Ahead(w, route, 1);
            return new PathResult(route) { Exact = 1 };
        }
        var points = part.Points.ToList();
        var end = points[^1];
        bool reached = Vector2.Distance(new(end.X, end.Z), new(target.X, target.Z)) <= NavQuery.GoalSnap;
        var rest = reached ? route.Skip(next).ToList() : Coarse.Find(end, to, agent.Water).Skip(1).ToList();
        if (rest.Count == 0) rest = [.. route.Skip(next)];
        int exact = points.Count;
        points.AddRange(rest);
        Ahead(w, points, exact);
        return new PathResult(points) { Exact = exact };
    }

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
    static bool WellInside(NavWorld w, Vector3 p)
    {
        for (int dz = -1; dz <= 1; dz += 2)
            for (int dx = -1; dx <= 1; dx += 2)
                if (!w.Contains(WorldLayout.ZoneOf(p.X + dx * HandoverMargin, p.Z + dz * HandoverMargin))) return false;
        return true;
    }
}