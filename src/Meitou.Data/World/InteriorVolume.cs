using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Physics;

namespace Meitou.Data.World;

/// <summary>
/// The indoor volume of a placed building (docs/formats/zones.md, "Interior view"): the collision of its <c>interior mask</c> parts placed with the
/// building's node (position, rotation, <c>scale</c>), kept as the convex footprint of the hull on the ground plane and its height range, and per
/// trigger shape its own footprint, height range and (a convex shape) face planes. A point inside a shape is indoors.
/// </summary>
/// <param name="PlacementId">The building's <see cref="BuildingKey"/> (what <see cref="PlacedMesh.PlacementId"/> carries for its parts).</param>
/// <param name="Footprint">Convex polygon of the hull in world X/Z, counter-clockwise.</param>
public sealed record InteriorVolume(string PlacementId, Vector2[] Footprint, float YMin, float YMax)
{
    /// <summary>
    /// The building's <c>interior ambience</c> (enum <c>InteriorSound</c>: 0 None, 1 Metal, 2 Stone, 3 Wicker, 4 Wood).
    /// </summary>
    public int Ambience { get; init; }

    /// <summary>
    /// The building's <c>interior integrity</c> (0..100): the <c>Building_Integrity</c> game parameter while inside.
    /// </summary>
    public float Integrity { get; init; } = 100;

    /// <summary>
    /// The building's <c>cavernous</c> flag: <c>Enter_Building_Big</c> (the big reverb) instead of <c>Enter_Building</c>.
    /// </summary>
    public bool Cavernous { get; init; }

    /// <summary>
    /// A gateway's hull: the original builds the interior object of any building with an <c>interior</c> list (<c>FUN_140551b20</c>, no gateway test)
    /// and the audio ray hits its hull, but it is no room (no roof hiding, no sight, no view).
    /// </summary>
    public bool IsGateway { get; init; }

    /// <summary>
    /// The <c>interior mask</c> parts' render meshes (record paths, <c>phs or mesh</c>), placed with <see cref="Node"/>: what the game draws into its
    /// interior depth range to cut the terrain and foliage inside (docs/render-terrain.md "Interior cut"). Not the trigger hull above.
    /// </summary>
    public IReadOnlyList<string> MaskMeshes { get; init; } = [];

    /// <summary>
    /// The heights of the trigger's hull and the <see cref="MaskMeshes"/> together: what the masks cut lies between them. The trigger alone ends
    /// under the ceiling of some buildings (the Saloon's 34 under its mask's top, the Hive Commune Hut's 107).
    /// </summary>
    public (float Min, float Max) CutHeights { get; init; } = (YMin, YMax);

    /// <summary>
    /// Whether the building has <c>interior terrain</c> set (its ground is walked on).
    /// </summary>
    public bool InteriorTerrain { get; init; }

    /// <summary>
    /// Walkable terrain with no render mask (the open-sided Metal Warehouse in the base game). Its trigger covers the aisle and walkways
    /// but the roof alone does not hide characters there from outside (#3174).
    /// </summary>
    public bool UnmaskedTerrain => InteriorTerrain && MaskMeshes.Count == 0;

    /// <summary>
    /// An <c>interior terrain</c> building with a mask mesh reaching under the terrain it stands in (the Ash Dome Ruins): its mask holds the ground
    /// the building is walked on (docs/render-interior-cut.md, "Interior terrain").
    /// </summary>
    public bool MaskHoldsGround { get; init; }

    /// <summary>
    /// A building with an interior mask whose <c>interior</c> list draws nothing, so its rooms' floors, ramps and inner walls are parts of its shell:
    /// with a mask mesh the Ash Dome, the Ash Dome Ruin and the Ancient Factory; with a mask of collision alone the Dome Ruin (the south hive's
    /// Hive Throne), the Metal Warehouse, the Cannibal Shack, the Ancient Lab Ramp and gateways (<b>Verified</b>, a scan of the install's merged
    /// records).
    /// </summary>
    public bool ShellHoldsRooms { get; init; }

    /// <summary>
    /// Bitmask of building floors (0..31) on which the building's <c>interior</c> list draws at least one render mesh: floors with a 0 bit hold
    /// their room slabs in the exterior <c>parts</c> list (such as the Ancient Lab's upper floors 1 and 2).
    /// </summary>
    public uint InteriorMeshFloors { get; init; }

    /// <summary>
    /// Whether an exterior-shell part on <paramref name="floor"/> with local bounds [<paramref name="localMin"/>, <paramref name="localMax"/>]
    /// placed by <paramref name="transform"/> holds a covered indoor room floor (either <see cref="ShellHoldsRooms"/> is true, or <c>interior</c>
    /// draws no mesh on <paramref name="floor"/> while the part's horizontal extent stays inside this volume's footprint and a higher floor or roof
    /// covers its centre, keeping exterior walls, ledges and walkable roofs outside). Non-blocking on the render thread: warms floor collision in
    /// the background.
    /// </summary>
    public bool ShellHoldsFloor(int floor, in Matrix4x4 transform, Vector3 localMin, Vector3 localMax)
    {
        if (ShellHoldsRooms) return true;
        if (floor < 0 || (InteriorMeshFloors & (1u << Math.Min(floor, 31))) != 0) return false;
        if (_floors is null) return false;

        var mid = (localMin + localMax) * 0.5f;
        var half = (localMax - localMin) * 0.49f;
        var c = Vector3.Transform(mid, transform);
        var px = Vector3.Transform(new Vector3(mid.X + half.X, mid.Y, mid.Z), transform);
        var nx = Vector3.Transform(new Vector3(mid.X - half.X, mid.Y, mid.Z), transform);
        var pz = Vector3.Transform(new Vector3(mid.X, mid.Y, mid.Z + half.Z), transform);
        var nz = Vector3.Transform(new Vector3(mid.X, mid.Y, mid.Z - half.Z), transform);
        if (!ContainsGround(c.X, c.Z) || !ContainsGround(px.X, px.Z) || !ContainsGround(nx.X, nx.Z)
            || !ContainsGround(pz.X, pz.Z) || !ContainsGround(nz.X, nz.Z))
            return false;

        if (!_floors.IsValueCreated)
        {
            if (Interlocked.Exchange(ref _warmingCover, 1) == 0)
                ThreadPool.UnsafeQueueUserWorkItem(static s => Warm((Lazy<FloorSurfaces>)s!), _floors);
            return false;
        }

        return _floors.Value.LowestAboveFloor(c.X, c.Z, c.Y + CoverClearance, floor) is not null;
    }

    /// <summary>
    /// A building whose <c>interior</c> list is empty or starts with a part that has neither a <c>phs or mesh</c> nor <c>parts</c>: the game gives
    /// it no real interior (<c>FUN_140551660</c>, <b>Verified</b>; docs/game/pathfinding.md "Interior object and class"), and a body in it meets
    /// the terrain (docs/game/ragdolls.md "Collision groups"). The Ash Dome Ruin, the Ancient Factory and the Metal Warehouse, whose floor the
    /// terrain is, the Dome Ruin, the Cannibal Shack, the Ancient Lab Ramp and gateways; not the Ash Dome.
    /// </summary>
    public bool BlankInterior { get; init; }

    /// <summary>
    /// The building's node (position, rotation, <c>scale</c>) the mask meshes are placed with.
    /// </summary>
    public Matrix4x4 Node { get; init; } = Matrix4x4.Identity;

    /// <summary>
    /// Whether the volume is straight below or above the ground point (<paramref name="x"/>, <paramref name="z"/>): a shape's footprint contains
    /// it, whatever the height. What a ray cast down from far above hits (the game's building test for the interior ambience).
    /// </summary>
    public bool ContainsGround(float x, float z)
    {
        if (Footprint.Length < 3) return false;
        var q = new Vector2(x, z);
        if (!_edges.Holds(q, 0)) return false;
        if (_pieces.Length == 0) return true;
        foreach (var piece in _pieces)
            if (piece.Edges.Holds(q, 0)) return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="p"/> is inside a shape (a convex one by its faces, a triangle mesh by its footprint and height range), widened by
    /// <paramref name="margin"/> (a volume made by hand: its one footprint and range). A shape is tested on its own: the hull of all of them also takes in what lies between them, as the yard in
    /// an L-shaped house's corner, and a roof shape's footprint at ground level.
    /// </summary>
    public bool Contains(Vector3 p, float margin = 0)
    {
        if (p.Y < YMin - margin || p.Y > YMax + margin || Footprint.Length < 3) return false;
        var q = new Vector2(p.X, p.Z);
        if (!_edges.Holds(q, margin)) return false;
        if (_pieces.Length == 0) return true;
        foreach (var piece in _pieces)
            if (piece.Holds(q, p.Y, margin)) return true;
        return false;
    }

    /// <summary>
    /// Whether a point both volumes hold counts as inside this one rather than <paramref name="other"/>: the one that takes less room, so a hut that
    /// stands within a larger building's trigger is a place of its own (true without another). Every search for the building a point is in takes the
    /// winner of this, never the first volume that holds it. Engine choice: the original's trigger callback writes down each building whose
    /// trigger a character touches and keeps the last one of the frame (<c>PhysicsActual::TriggerCallback::onTrigger</c>, <c>FUN_1404cd6c0</c>,
    /// <b>Verified</b>), in an order the physics engine decides.
    /// </summary>
    public bool Within(InteriorVolume? other) => other is null || _room < other._room;

    /// <summary>
    /// The footprint's area times the height range (<see cref="Within"/>).
    /// </summary>
    readonly float _room = AreaOf(Footprint) * (YMax - YMin);

    /// <summary>
    /// The area of a convex outline.
    /// </summary>
    static float AreaOf(Vector2[] outline)
    {
        float twice = 0;
        for (int i = 0; i < outline.Length; i++)
        {
            var (a, b) = (outline[i] - outline[0], outline[(i + 1) % outline.Length] - outline[0]);
            twice += a.X * b.Y - a.Y * b.X;
        }

        return MathF.Abs(twice) / 2;
    }

    /// <summary>
    /// How far <paramref name="p"/> is from the volume's box (footprint box by height range): a point nearer than that to it is still outside
    /// (<see cref="Contains"/>, no margin).
    /// </summary>
    public float Distance(Vector3 p)
    {
        var e = _edges;
        float dx = MathF.Max(MathF.Max(e.Min.X - p.X, p.X - e.Max.X), 0), dz = MathF.Max(MathF.Max(e.Min.Y - p.Z, p.Z - e.Max.Y), 0);
        float dy = MathF.Max(MathF.Max(YMin - p.Y, p.Y - YMax), 0);
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>
    /// Contains's footprint, worked out once: the most asked of it (every character and furniture piece near a building, each frame) are far outside.
    /// </summary>
    readonly FootprintEdges _edges = FootprintEdges.Of(Footprint);

    /// <summary>
    /// The trigger's shapes, each with its own footprint and height range; empty for a volume made by hand.
    /// </summary>
    Piece[] _pieces = [];

    /// <summary>
    /// One shape of the trigger hull (a box, capsule or convex mesh): the convex footprint of its corners and their height range, and for a convex
    /// shape its faces' planes (<see cref="Planes"/>), which a point must be inside of all: the game's trigger is the shape itself, so a tilted
    /// building's hull does not take in the water or ground beside it that its upright footprint and height range would.
    /// </summary>
    sealed record Piece(FootprintEdges Edges, float YMin, float YMax)
    {
        /// <summary>
        /// The convex shape's face planes (outward unit normal xyz, offset w: a point p is outside when dot(n, p) - w is above 0); null for a
        /// triangle mesh, which only its footprint and height range bound.
        /// </summary>
        public Vector4[]? Planes { get; init; }

        /// <summary>
        /// Whether the ground point <paramref name="q"/> at height <paramref name="y"/> is inside, widened by <paramref name="margin"/>.
        /// </summary>
        public bool Holds(Vector2 q, float y, float margin)
        {
            if (y < YMin - margin || y > YMax + margin || !Edges.Holds(q, margin)) return false;
            if (Planes is null) return true;

            var p = new Vector3(q.X, y, q.Y);
            foreach (var plane in Planes)
                if (Vector3.Dot(new Vector3(plane.X, plane.Y, plane.Z), p) - plane.W > margin) return false;

            return true;
        }

        /// <summary>
        /// The piece of the world-space corners <paramref name="corners"/> with the convex shape's face <paramref name="planes"/> (null for none), or
        /// null when their footprint has no area.
        /// </summary>
        public static Piece? Of(IReadOnlyList<Vector3> corners, Vector4[]? planes)
        {
            var hull = ConvexHull2([.. corners.Select(c => new Vector2(c.X, c.Z))]);
            if (hull.Length < 3) return null;
            return new Piece(FootprintEdges.Of(hull), corners.Min(c => c.Y), corners.Max(c => c.Y)) { Planes = planes };
        }
    }

    /// <summary>
    /// The footprint's edges that are not degenerate (a point on each and its inward unit normal), their box, and how far past the box the footprint
    /// widened by a margin reaches, per unit of margin: the most a corner moves (1 / cos of half the turn between the normals; √2 at a right angle).
    /// </summary>
    sealed class FootprintEdges
    {
        /// <summary>
        /// Per edge, a point on it and its inward unit normal.
        /// </summary>
        public required Vector2[] Points, Normals;
        /// <summary>
        /// The footprint's box.
        /// </summary>
        public Vector2 Min, Max;
        /// <summary>
        /// How far past the box the footprint widened by a margin reaches, per unit of margin.
        /// </summary>
        public float Reach;

        /// <summary>
        /// Whether <paramref name="q"/> is inside the footprint widened by <paramref name="margin"/>: within the widened box, then to the left of every
        /// edge (counter-clockwise).
        /// </summary>
        public bool Holds(Vector2 q, float margin)
        {
            float reach = margin > 0 ? margin * Reach : 0;
            if (q.X < Min.X - reach || q.X > Max.X + reach || q.Y < Min.Y - reach || q.Y > Max.Y + reach) return false;
            for (int i = 0; i < Points.Length; i++)
                if (Vector2.Dot(Normals[i], q - Points[i]) < -margin) return false;
            return true;
        }

        /// <summary>
        /// The edges of <paramref name="footprint"/>, their box and reach.
        /// </summary>
        public static FootprintEdges Of(Vector2[] footprint)
        {
            var points = new List<Vector2>();
            var normals = new List<Vector2>();
            for (int i = 0; i < footprint.Length; i++)
            {
                var a = footprint[i];
                var e = footprint[(i + 1) % footprint.Length] - a;
                float len = e.Length();
                if (len < 1e-4f) continue;
                points.Add(a);
                normals.Add(new Vector2(-e.Y, e.X) / len);
            }
            var edges = new FootprintEdges { Points = [.. points], Normals = [.. normals] };
            // Fewer than three edges bound nothing (every point passes them), so the box may not either.
            if (points.Count < 3 || footprint.Length < 3)
                (edges.Min, edges.Max, edges.Reach) = (new(float.NegativeInfinity), new(float.PositiveInfinity), 0);
            else
            {
                (edges.Min, edges.Max) = (footprint[0], footprint[0]);
                foreach (var v in footprint) (edges.Min, edges.Max) = (Vector2.Min(edges.Min, v), Vector2.Max(edges.Max, v));
                edges.Reach = 1;
                for (int i = 0; i < normals.Count; i++)
                {
                    float turn = 1 + Vector2.Dot(normals[i], normals[(i + 1) % normals.Count]);
                    edges.Reach = Math.Max(edges.Reach, turn < 1e-6f ? float.PositiveInfinity : MathF.Sqrt(2 / turn));
                }
            }
            return edges;
        }
    }

    /// <summary>
    /// The building's floor, roof and underside surfaces, made the first time they are asked for; null for a volume made by hand.
    /// </summary>
    Lazy<FloorSurfaces>? _floors;
    /// <summary>
    /// The building's roofs and ceilings as drawn, made the first time they are asked for; null for a volume made by hand.
    /// </summary>
    Lazy<RoofCover>? _roofCover;
    /// <summary>
    /// Where lights hang along the drawn roof, made the first time it is asked for; null for a volume made by hand and for a ruin.
    /// </summary>
    Lazy<RoofLine>? _roofLine;
    /// <summary>
    /// Non-zero once <see cref="RoofLineWhenReady"/> has queued <see cref="_roofLine"/> on a background worker.
    /// </summary>
    int _warmingRoofLine;
    /// <summary>
    /// Cached surface-cull test for <see cref="SurfaceCull"/> (zero per-frame allocation).
    /// </summary>
    Func<Vector3, float, bool>? _surfaceCull;
    /// <summary>
    /// Non-zero once <see cref="CoveredWhenReady"/> has queued <see cref="_floors"/> on a background worker.
    /// </summary>
    int _warmingCover;

    /// <summary>
    /// Margin above <see cref="YMax"/> kept when hiding the surface around this volume, world units.
    /// </summary>
    const float SurfaceCullMargin = 2;

    /// <summary>
    /// Per-instance visibility test when the surface is hidden around this volume: keeps instances inside the footprint at or below
    /// <see cref="YMax"/> (plus a small margin), hiding surface objects both outside the footprint and standing on the ground above a buried room.
    /// </summary>
    public Func<Vector3, float, bool> SurfaceCull => _surfaceCull ??= KeepInsideSurfaceHide;

    /// <summary>
    /// Whether an object centred at <paramref name="centre"/> belongs inside or under this volume when the surface around it is hidden.
    /// </summary>
    bool KeepInsideSurfaceHide(Vector3 centre, float _) => centre.Y <= YMax + SurfaceCullMargin && ContainsGround(centre.X, centre.Z);

    /// <summary>
    /// How far above a point the search for something over it starts (the floor it stands on is not its cover).
    /// </summary>
    public const float CoverClearance = 5;

    /// <summary>
    /// Whether <paramref name="p"/> has the building over it: a floor, stairs or roof part of its collision straight above, from
    /// <see cref="CoverClearance"/> up (<see cref="FloorSurfaces.LowestAbove"/>). False on a walkable roof and in a roofless part, which the hull's
    /// height range still holds: Meitou's indoor lighting asks this, the floor view and the sounds ask <see cref="Contains"/> as the game does.
    /// </summary>
    public bool Covered(Vector3 p, int maxFloor = int.MaxValue) =>
        _floors?.Value.LowestAbove(p.X, p.Z, p.Y + CoverClearance, maxFloor) is not null;

    /// <summary>
    /// Whether a ray straight up from <paramref name="p"/> meets the building: a face turned down, as the game's rays go through a face from behind.
    /// </summary>
    public bool MeetsAbove(Vector3 p) => _floors?.Value.UndersideAbove(p.X, p.Z, p.Y) is not null;

    /// <summary>
    /// Whether <see cref="Covered"/> can tell: the building's floor collision is known.
    /// </summary>
    public bool KnowsCover => _floors is not null;

    /// <summary>
    /// Whether <see cref="CoveredWhenReady"/> answers for good: the building has no floor collision, or it is built.
    /// </summary>
    public bool CoverReady => _floors is null || _floors.IsValueCreated;

    /// <summary>
    /// Non-blocking <see cref="Covered"/> for render-thread culling: queues <see cref="_floors"/> on the thread pool when not yet built and returns
    /// false until ready so zone streaming never stalls a frame on collision XML parsing.
    /// </summary>
    public bool CoveredWhenReady(Vector3 p, int maxFloor = int.MaxValue)
    {
        if (_floors is null) return false;
        if (_floors.IsValueCreated) return _floors.Value.LowestAbove(p.X, p.Z, p.Y + CoverClearance, maxFloor) is not null;
        if (Interlocked.Exchange(ref _warmingCover, 1) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static s => Warm((Lazy<FloorSurfaces>)s!), _floors);
        return false;
    }

    /// <summary>
    /// Where strings of lights hang round the building, without making a frame wait: null until a background worker has read the drawn roof, and
    /// for a ruin.
    /// </summary>
    public RoofLine? RoofLineWhenReady()
    {
        if (_roofLine is null) return null;
        if (_roofLine.IsValueCreated) return _roofLine.Value;
        if (Interlocked.Exchange(ref _warmingRoofLine, 1) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static s => Warm((Lazy<RoofLine>)s!), _roofLine);
        return null;
    }

    /// <summary>
    /// Builds <paramref name="surfaces"/> on the pool. A failure is kept by the <see cref="Lazy{T}"/> for the first blocking reader, which reports
    /// it; thrown from a pool thread it would end the game.
    /// </summary>
    static void Warm<T>(Lazy<T> surfaces)
    {
        try
        {
            _ = surfaces.Value;
        }
        catch (Exception)
        {
            // Kept by the Lazy.
        }
    }

    /// <summary>
    /// The height of the ceiling over <paramref name="p"/> (from <see cref="CoverClearance"/> up), or null when nothing is over it
    /// (<see cref="FloorSurfaces.CeilingAbove"/>).
    /// </summary>
    public float? CeilingAbove(Vector3 p) => _floors?.Value.CeilingAbove(p.X, p.Z, p.Y + CoverClearance);

    /// <summary>
    /// The floor a character standing at <paramref name="feet"/> in this building is on, from the building's floor collision under it (made on
    /// first use; 0 when nothing is hit). See <see cref="FloorSurfaces.FloorAt"/>.
    /// </summary>
    public int FloorAt(Vector3 feet) => _floors?.Value.FloorAt(feet) ?? 0;

    /// <summary>
    /// The building's lowest standable floor (0 without a basement, negative with one).
    /// </summary>
    public int BottomFloor => _floors?.Value.BottomFloor ?? 0;

    /// <summary>
    /// The building's highest standable floor (at least 3).
    /// </summary>
    public int TopFloor => _floors?.Value.TopFloor ?? 3;

    /// <summary>
    /// The highest ordinary floor triangle (no stairs unless <paramref name="includeStairs"/>) of this building at (<paramref name="x"/>,
    /// <paramref name="z"/>) on floors up to <paramref name="floor"/>, or null.
    /// </summary>
    public float? HighestFloorUpTo(float x, float z, int floor, bool includeStairs = false) =>
        _floors?.Value.HighestUpTo(x, z, floor, includeStairs);

    /// <summary>
    /// What <see cref="FloorAt"/>'s ray meets of the building's floor collision: the floor and the hit's height; null when it meets none.
    /// </summary>
    public (int Floor, float Y)? SurfaceUnder(Vector3 feet) => _floors?.Value.SurfaceUnder(feet);

    /// <summary>
    /// The height of the highest floor surface at (<paramref name="x"/>, <paramref name="z"/>) on floors up to <paramref name="floor"/>, or null.
    /// </summary>
    public float? HighestFloorUpTo(float x, float z, int floor) => _floors?.Value.HighestUpTo(x, z, floor);

    /// <summary>
    /// The interior mask collision's triangles in world space (three corners each): the indoor space itself, concave where the building is.
    /// </summary>
    Vector3[] _maskCorners = [];

    /// <summary>
    /// The drawn interior mask meshes' triangles in world space (three corners each), read on first use: what cuts the terrain.
    /// </summary>
    Lazy<Vector3[]>? _drawnMask;

    /// <summary>
    /// Where a ray first meets the indoor space (the <c>interior mask</c> collision) within <paramref name="maxDistance"/>, or null: what hides the
    /// characters and items inside or behind a building seen from outside from the pointer.
    /// </summary>
    public float? MaskHit(Vector3 origin, Vector3 direction, float maxDistance)
    {
        if (_maskCorners.Length == 0 || !RayMeetsBounds(origin, direction, maxDistance)) return null;

        float? best = null;
        for (int i = 0; i + 2 < _maskCorners.Length; i += 3)
        {
            if (FloorSurfaces.RayTriangle(origin, direction, _maskCorners[i], _maskCorners[i + 1], _maskCorners[i + 2]) is { } t && t <= maxDistance
                && (best is null || t < best))
                best = t;
        }
        return best;
    }

    /// <summary>
    /// How much nearer than a point the building's collision has to be met on the ray to stand before it, world units: the roof under a bed or an
    /// item is met just past the hit on it (engine choice).
    /// </summary>
    const float StructureMargin = 1;

    /// <summary>
    /// Whether the point <paramref name="distance"/> along the ray, inside the volume, lies in the open on the building: none of its floors or roofs
    /// over it (<see cref="Covered"/>) and none of its collision on the ray before it: there the original's ray meets furniture drawn on an open
    /// roof before the building (docs/game/ui-input.md "Character picking"; #1376), so the <see cref="MaskHit"/> met on the way to it is no wall.
    /// False while the building's collision is not known.
    /// </summary>
    public bool InTheOpen(Vector3 origin, Vector3 direction, float distance) => InTheOpen(origin, direction, distance, character: false);

    /// <summary>
    /// For a character over <see cref="UnmaskedTerrain"/> the ray alone decides, even under the canopy.
    /// </summary>
    public bool InTheOpen(Vector3 origin, Vector3 direction, float distance, bool character)
    {
        var at = origin + direction * distance;
        if (_floors is null || !Contains(at)) return false;
        if (!(character && UnmaskedTerrain) && Covered(at)) return false;

        return _floors.Value.FirstHit(origin, direction, distance - StructureMargin) is null;
    }

    /// <summary>
    /// Whether the picking ray reaches the volume's box within the given distance, using the footprint bounds shared by all rays to the room.
    /// </summary>
    bool RayMeetsBounds(Vector3 origin, Vector3 direction, float maxDistance)
    {
        var min = new Vector3(_edges.Min.X, YMin, _edges.Min.Y);
        var max = new Vector3(_edges.Max.X, YMax, _edges.Max.Y);
        return FloorSurfaces.RayBox(origin, direction, min, max, maxDistance);
    }

    /// <summary>
    /// How far along the ray it leaves the volume's box (footprint box by height range); null when it misses the box or the box is behind it.
    /// </summary>
    public float? BoxExit(Vector3 origin, Vector3 direction)
    {
        if (Footprint.Length < 3) return null;

        var min = new Vector3(Footprint.Min(p => p.X), YMin, Footprint.Min(p => p.Y));
        var max = new Vector3(Footprint.Max(p => p.X), YMax, Footprint.Max(p => p.Y));
        float near = 0, far = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            if (MathF.Abs(direction[i]) < 1e-9f)
            {
                if (origin[i] < min[i] || origin[i] > max[i]) return null;

                continue;
            }

            float a = (min[i] - origin[i]) / direction[i];
            float b = (max[i] - origin[i]) / direction[i];
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            if (near > far) return null;
        }

        return far;
    }

    /// <summary>
    /// Whether the terrain met <paramref name="groundDistance"/> along the ray is cut by this building's drawn interior mask (the mask meshes, not
    /// the collision): the renderer's rule, more than 1 past the mask's nearest face (0 when the eye is inside it, an odd count of faces ahead) and
    /// before its farthest (docs/render-interior-cut.md). False without a mask mesh.
    /// </summary>
    public bool CutsGround(Vector3 origin, Vector3 direction, float groundDistance)
    {
        var corners = _drawnMask?.Value ?? [];
        float near = float.MaxValue, far = float.MinValue;
        int faces = 0;
        for (int i = 0; i + 2 < corners.Length; i += 3)
        {
            if (FloorSurfaces.RayTriangle(origin, direction, corners[i], corners[i + 1], corners[i + 2]) is not { } t) continue;

            (near, far, faces) = (MathF.Min(near, t), MathF.Max(far, t), faces + 1);
        }

        if (faces == 0) return false;
        if (faces % 2 == 1) near = 0;
        return groundDistance > near + 1 && groundDistance < far;
    }

    /// <summary>
    /// Whether the building's own collision (its floors, stairs, walls, roofs and slab undersides, <see cref="FloorSurfaces.Cuts"/>) cuts into
    /// <paramref name="prism"/> by more than <paramref name="tolerance"/>; false for a volume made by hand.
    /// </summary>
    public bool StructureCuts(FootprintPrism prism, float tolerance) => _floors?.Value.Cuts(prism, tolerance) == true;

    /// <summary>
    /// Whether the building's drawn roofs and ceilings (<see cref="RoofCover.Cuts"/>) cut into <paramref name="prism"/> by more than
    /// <paramref name="tolerance"/>; false for a volume made by hand.
    /// </summary>
    public bool RoofCuts(FootprintPrism prism, float tolerance) => _roofCover?.Value.Cuts(prism, tolerance) == true;

    /// <summary>
    /// The floor surface's upward normal under <paramref name="point"/> on floors up to <paramref name="floor"/>
    /// (<see cref="FloorSurfaces.NormalBelow"/>); null for none.
    /// </summary>
    public Vector3? FloorNormal(Vector3 point, int floor, float reach) => _floors?.Value.NormalBelow(point, floor, reach);

    /// <summary>
    /// A movement pick on this building's collision at or below the viewed floor.
    /// </summary>
    public (float Distance, Vector3 Position)? MoveHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        FloorMoveHit(origin, direction, floor, maxDistance) is { } hit ? (hit.Distance, hit.Position) : null;

    /// <summary>
    /// <see cref="MoveHit"/> with the floor of the part the destination lies on (<see cref="FloorSurfaces.FloorMoveHit"/>).
    /// </summary>
    public (float Distance, Vector3 Position, int Floor)? FloorMoveHit(Vector3 origin, Vector3 direction, int floor, float maxDistance)
    {
        if (_floors is null || !RayMeetsBounds(origin, direction, maxDistance)) return null;

        return _floors.Value.FloorMoveHit(origin, direction, floor, maxDistance);
    }

    /// <summary>
    /// How far round the room footprint the building's collision is taken to reach (a foundation's skirt, a porch, eaves), world units: an engine
    /// choice past what the Flats Lagoon houses showed (their foundations stand more than 4 units out, scratch ray probe).
    /// </summary>
    const float CollisionReach = 50;

    /// <summary>
    /// Where the ray first meets this building's collision at or below the viewed floor, when that is a face nobody stands on
    /// (<see cref="FloorSurfaces.FaceHit"/>). The footprint is not limited in height: a foundation reaches below the rooms.
    /// </summary>
    public float? FaceHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        RayMeetsCollision(origin, direction, maxDistance) ? _floors!.Value.FaceHit(origin, direction, floor, maxDistance) : null;

    /// <summary>
    /// Where the ray first meets any shown collision part of this building on floors up to <paramref name="floor"/> within
    /// <paramref name="maxDistance"/> (<see cref="FloorSurfaces.FirstHit(Vector3, Vector3, int, float)"/>): walls, floors, stairs, roofs and slab
    /// undersides. Null when none is met.
    /// </summary>
    public float? ShownHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        RayMeetsCollision(origin, direction, maxDistance) ? _floors!.Value.FirstHit(origin, direction, floor, maxDistance) : null;

    /// <summary>
    /// Whether this building has floor collision and the ray meets its footprint widened by <see cref="CollisionReach"/> within
    /// <paramref name="maxDistance"/> (unbounded in height: foundations and outer walls reach outside the interior mask).
    /// </summary>
    bool RayMeetsCollision(Vector3 origin, Vector3 direction, float maxDistance)
    {
        if (Footprint.Length < 3 || _floors is null) return false;

        var e = _edges;
        var min = new Vector3(e.Min.X - CollisionReach, float.MinValue, e.Min.Y - CollisionReach);
        var max = new Vector3(e.Max.X + CollisionReach, float.MaxValue, e.Max.Y + CollisionReach);
        return FloorSurfaces.RayBox(origin, direction, min, max, maxDistance);
    }

    /// <summary>
    /// The volume of a building placed at <paramref name="position"/> / <paramref name="rotation"/>, or null when it has no <c>interior mask</c> part
    /// with a readable collision file, or is a gateway and <paramref name="gateways"/> is false (a gateway is walked under, not entered: no room, but
    /// its hull still answers the audio ray, <see cref="IsGateway"/>). <paramref name="collision"/> loads a record's collision path (shared, cached).
    /// <paramref name="ground"/> is the terrain's height at the building, when known: what <see cref="MaskHoldsGround"/> is told by. A
    /// <paramref name="destroyed"/> building's floors are its destroyed collision's, and it has no roof cover.
    /// </summary>
    public static InteriorVolume? For(GameDatabase db, GameRecord building, string placementId, Vector3 position, Quaternion rotation,
        InteriorCollisions collision, bool gateways = false, float? ground = null, bool destroyed = false)
    {
        bool gateway = building.GetBool("is gateway");
        if (gateway && !gateways) return null;
        float scale = building.GetFloat("scale", 1);
        var node = WorldObjectLayout.InstanceTransform(position, rotation, new Vector3(scale > 0 ? scale : 1));
        var points = new List<Vector2>();
        var meshes = new List<string>();
        var corners = new List<Vector3>();
        var pieces = new List<Piece>();
        float yMin = float.MaxValue, yMax = float.MinValue;
        foreach (var r in building.GetReferences("interior mask"))
        {
            if (db.Find(r.TargetStringId) is not { Type: FcsRecordType.BuildingPart } mask) continue;
            if (mask.GetPath("phs or mesh") is { } meshPath && meshPath.Contains(".mesh", StringComparison.OrdinalIgnoreCase)) meshes.Add(meshPath);
            if (collision.Mesh(mask.GetPath("xml collision")) is not { } shape) continue;
            foreach (int i in shape.Indices) corners.Add(Vector3.Transform(shape.Vertices[i], node));
            pieces.AddRange(PiecesOf(shape, node));
            foreach (var v in shape.Vertices)
            {
                var w = Vector3.Transform(v, node);
                points.Add(new Vector2(w.X, w.Z));
                yMin = MathF.Min(yMin, w.Y);
                yMax = MathF.Max(yMax, w.Y);
            }
        }
        if (points.Count < 3) return null;
        var hull = ConvexHull2(points);
        if (hull.Length < 3) return null;

        var heights = MaskHeights(collision, meshes, node, (yMin, yMax));

        // The terrain is such a building's floor (docs/render-interior-cut.md, "Interior terrain"): a mask holding it cuts the ground walked on.
        bool interiorTerrain = building.GetBool("interior terrain");
        bool holdsGround = ground is { } level && interiorTerrain && meshes.Any(m => ReachesUnder(collision, m, node, level));

        uint interiorMeshFloors = InteriorMeshFloorsOf(db, building);
        return new InteriorVolume(placementId, hull, yMin, yMax)
        {
            Ambience = building.GetInt("interior ambience"),
            Integrity = building.GetFloat("interior integrity", 100),
            Cavernous = building.GetBool("cavernous"),
            IsGateway = gateway,
            MaskMeshes = meshes,
            CutHeights = heights,
            InteriorTerrain = interiorTerrain,
            MaskHoldsGround = holdsGround,
            BlankInterior = !HasRealInterior(db, building),
            ShellHoldsRooms = interiorMeshFloors == 0,
            InteriorMeshFloors = interiorMeshFloors,
            Node = node,
            _maskCorners = [.. corners],
            _pieces = [.. pieces],
            _floors = new Lazy<FloorSurfaces>(() => FloorSurfaces.For(db, building, placementId, position, rotation, node, collision, destroyed)),
            // A ruin's drawn rubble is no roof: its collision (the floors' structure) is what stands over a ghost.
            _roofCover = destroyed ? null : new Lazy<RoofCover>(() => RoofCover.For(db, building, placementId, position, rotation, collision)),
            _roofLine = destroyed
                ? null
                : new Lazy<RoofLine>(() => RoofLine.For(db, building, placementId, position, rotation, collision, hull, yMin)),
            _drawnMask = new Lazy<Vector3[]>(() => [.. meshes.SelectMany(m => collision.RenderTriangles(m)).Select(v => Vector3.Transform(v, node))]),
        };
    }

    /// <summary>
    /// The signature before <c>destroyed</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public static InteriorVolume? For(GameDatabase db, GameRecord building, string placementId, Vector3 position, Quaternion rotation,
        InteriorCollisions collision, bool gateways, float? ground) =>
        For(db, building, placementId, position, rotation, collision, gateways, ground, false);

    /// <summary>
    /// The signature before <c>ground</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public static InteriorVolume? For(GameDatabase db, GameRecord building, string placementId, Vector3 position, Quaternion rotation,
        InteriorCollisions collision, bool gateways) =>
        For(db, building, placementId, position, rotation, collision, gateways, null, false);

    /// <summary>
    /// Whether the first part of <paramref name="building"/>'s <c>interior</c> list has a <c>phs or mesh</c> or <c>parts</c>: the game's test for a
    /// real interior (<see cref="BlankInterior"/>), which its navmesh also takes the building's shapes by.
    /// </summary>
    public static bool HasRealInterior(GameDatabase db, GameRecord building)
    {
        var parts = building.GetReferences("interior");
        if (parts.Count == 0 || db.Find(parts[0].TargetStringId) is not { } first) return false;

        return first.GetPath("phs or mesh").Length > 0 || first.GetString("phs or mesh").Length > 0 || first.GetReferences("parts").Count > 0;
    }

    /// <summary>
    /// Bitmask of building floors (0..31) on which <paramref name="building"/>'s <c>interior</c> list draws at least one render mesh.
    /// </summary>
    static uint InteriorMeshFloorsOf(GameDatabase db, GameRecord building)
    {
        uint mask = 0;
        foreach (var r in building.GetReferences("interior")) CollectMeshFloors(db, r.TargetStringId, 0, ref mask);
        return mask;
    }

    /// <summary>
    /// Walks <paramref name="partId"/> and its <c>parts</c> (a few levels down), setting the floor bit of each part that names a render mesh.
    /// </summary>
    static void CollectMeshFloors(GameDatabase db, string partId, int depth, ref uint mask)
    {
        if (db.Find(partId) is not { } part) return;
        if (part.GetPath("phs or mesh").Contains(".mesh", StringComparison.OrdinalIgnoreCase))
            mask |= 1u << Math.Clamp(part.GetInt("building floor"), 0, 31);
        if (depth < 3)
            foreach (var r in part.GetReferences("parts")) CollectMeshFloors(db, r.TargetStringId, depth + 1, ref mask);
    }

    /// <summary>
    /// <paramref name="heights"/> widened by the stored bounds of the mask meshes placed with <paramref name="node"/> (<see cref="CutHeights"/>).
    /// </summary>
    static (float Min, float Max) MaskHeights(InteriorCollisions collision, List<string> meshes, Matrix4x4 node, (float Min, float Max) heights)
    {
        foreach (var path in meshes)
        {
            if (collision.RenderBounds(path) is not { } box) continue;
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vector3((c & 1) == 0 ? box.Min.X : box.Max.X, (c & 2) == 0 ? box.Min.Y : box.Max.Y, (c & 4) == 0 ? box.Min.Z : box.Max.Z);
                float y = Vector3.Transform(corner, node).Y;
                heights = (MathF.Min(heights.Min, y), MathF.Max(heights.Max, y));
            }
        }

        return heights;
    }

    /// <summary>
    /// Whether the mask mesh at <paramref name="recordPath"/>, placed with <paramref name="node"/>, reaches under the height
    /// <paramref name="level"/>: by its lowest placed vertex. False for a missing or unreadable mesh.
    /// </summary>
    static bool ReachesUnder(InteriorCollisions collision, string recordPath, Matrix4x4 node, float level)
    {
        foreach (var v in collision.RenderTriangles(recordPath))
            if (Vector3.Transform(v, node).Y < level) return true;

        return false;
    }

    /// <summary>
    /// The trigger's shapes in <paramref name="mesh"/> placed with <paramref name="node"/>, one piece each (a mesh without its shapes' starts: one
    /// piece of all of it).
    /// </summary>
    static IEnumerable<Piece> PiecesOf(CollisionMesh mesh, Matrix4x4 node)
    {
        int[] starts = mesh.ShapeStarts.Length > 0 ? mesh.ShapeStarts : [0];
        for (int s = 0; s < starts.Length; s++)
        {
            int end = s + 1 < starts.Length ? starts[s + 1] : mesh.Vertices.Length;
            var placed = mesh.Vertices[starts[s]..end].Select(v => Vector3.Transform(v, node)).ToArray();
            if (Piece.Of(placed, ConvexPlanes(mesh, starts[s], end, node)) is { } piece) yield return piece;
        }
    }

    /// <summary>
    /// The face planes of the shape whose vertices are <paramref name="start"/> to <paramref name="end"/> (exclusive), placed with
    /// <paramref name="node"/>, each turned away from the shape's centre; null when the shape is a triangle mesh (not wound outward, so not taken as
    /// convex) or has no face.
    /// </summary>
    static Vector4[]? ConvexPlanes(CollisionMesh mesh, int start, int end, Matrix4x4 node)
    {
        var planes = new List<Vector4>();
        var centre = Vector3.Zero;
        for (int v = start; v < end; v++) centre += Vector3.Transform(mesh.Vertices[v], node);
        centre /= Math.Max(1, end - start);

        for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
        {
            int i = mesh.Indices[t], j = mesh.Indices[t + 1], k = mesh.Indices[t + 2];
            if (i < start || i >= end || j < start || j >= end || k < start || k >= end) continue;
            if (!mesh.Outward[t / 3]) return null;

            var a = Vector3.Transform(mesh.Vertices[i], node);
            var n = Vector3.Cross(Vector3.Transform(mesh.Vertices[j], node) - a, Vector3.Transform(mesh.Vertices[k], node) - a);
            if (n.LengthSquared() < 1e-12f) continue;

            n = Vector3.Normalize(n);
            if (Vector3.Dot(n, centre - a) > 0) n = -n;
            planes.Add(new Vector4(n, Vector3.Dot(n, a)));
        }

        return planes.Count >= 4 ? [.. planes] : null;
    }

    /// <summary>
    /// Andrew's monotone chain: the convex hull of <paramref name="points"/>, counter-clockwise (X right, Y = world Z).
    /// </summary>
    public static Vector2[] ConvexHull2(List<Vector2> points)
    {
        var p = points.Distinct().OrderBy(v => v.X).ThenBy(v => v.Y).ToArray();
        if (p.Length < 3) return p;
        var h = new Vector2[p.Length * 2];
        int k = 0;
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        for (int i = 0; i < p.Length; i++)
        {
            while (k >= 2 && Cross(h[k - 2], h[k - 1], p[i]) <= 0) k--;
            h[k++] = p[i];
        }
        for (int i = p.Length - 2, t = k + 1; i >= 0; i--)
        {
            while (k >= t && Cross(h[k - 2], h[k - 1], p[i]) <= 0) k--;
            h[k++] = p[i];
        }
        return h[..(k - 1)];
    }
}

/// <summary>
/// The floor collision of a building in the interior view, in world space, to tell which floor a character stands on (docs/formats/zones.md "Interior
/// view"): the shapes of its ordinary parts (collision groups 9..12, floor 0..3) and its stairs (15..18), the groups the game's downward ray tests.
/// </summary>
public sealed partial class FloorSurfaces
{
    /// <summary>
    /// The normal's minimum vertical fraction for a face within 40 degrees of horizontal.
    /// </summary>
    static readonly float FloorNormalY = StrictMathF.Cos(40 * MathF.PI / 180);

    /// <summary>
    /// The normal's minimum vertical fraction for a stairs face within 60 degrees of horizontal: the navmesh's building slope limit
    /// (<c>ZoneGeometryGatherer.BuildingSlopeDegrees</c>), which keeps stairs steeper than 40 degrees walkable (the Metal Wallhouse's, about 47, #2089).
    /// </summary>
    static readonly float StairsNormalY = StrictMathF.Cos(60 * MathF.PI / 180);

    /// <summary>
    /// One part's triangles (three corners each) with its floor, whether it is stairs, its height range, its X/Z box and its triangles binned by X/Z
    /// (<see cref="TriangleGrid"/>).
    /// </summary>
    sealed record Surface(int Floor, bool Stairs, Vector3[] Corners, float YMin, float YMax, Vector2 Min, Vector2 Max)
    {
        /// <summary>
        /// The part's triangles binned by X/Z.
        /// </summary>
        public TriangleGrid Grid { get; } = new(Corners, Min, Max);
    }

    /// <summary>
    /// The floor parts.
    /// </summary>
    readonly List<Surface> _surfaces = [];
    /// <summary>
    /// The <c>is unwalkable roof</c> parts: no floor, only cover (<see cref="LowestAbove"/>).
    /// </summary>
    readonly List<Surface> _roofs = [];
    /// <summary>
    /// The solids' flat undersides left out of the floors: a slab's bottom, what a ceiling ghost hangs from (<see cref="CeilingAbove"/>).
    /// </summary>
    readonly List<Surface> _undersides = [];

    /// <summary>
    /// How far above the feet the downward ray starts (game: 10 units above the character).
    /// </summary>
    public const float RayStart = 10;

    /// <summary>
    /// The share of a stairs shape's height from the top within which a hit counts as the floor above (game: the top 30 %).
    /// </summary>
    public const float StairsTop = 0.3f;

    /// <summary>
    /// Stand-in floor value meaning "every floor is shown" (held-open buildings, editor bar).
    /// </summary>
    public const int AllFloors = int.MaxValue;

    /// <summary>
    /// The building's lowest standable floor (0 without a basement, negative with one).
    /// </summary>
    public int BottomFloor { get; private set; }

    /// <summary>
    /// The building's highest standable floor (at least 3).
    /// </summary>
    public int TopFloor { get; private set; } = 3;

    /// <summary>
    /// The surfaces of a building placed with <paramref name="node"/> (position, rotation, scale; part collision is in building space): its parts
    /// with their <c>interior</c> list, leaving out doors, <c>passable</c> parts, <c>is unwalkable roof</c> parts, a <c>path mode</c> IGNORE
    /// building's parts and furniture (the groups the ray does not test). Parts without a mesh are not laid out, so their collision is missing
    /// (engine limit). A <paramref name="destroyed"/> building (a ruin) is laid out as the navmesh lays it out: its parts' <c>destroyed collision</c>
    /// where they have one, no <c>interior</c> list.
    /// </summary>
    public static FloorSurfaces For(GameDatabase db, GameRecord building, string placementId, Vector3 position, Quaternion rotation, Matrix4x4 node,
        InteriorCollisions collision, bool destroyed = false)
    {
        var result = new FloorSurfaces();
        foreach (var (placed, mesh) in FloorParts(db, building, placementId, position, rotation, collision, destroyed))
            result.AddPart(placed, mesh, node);
        return result;
    }

    /// <summary>
    /// The upward-facing render-mesh triangles of <paramref name="building"/>'s standable floor and stairs parts (same placement filter as
    /// <see cref="For"/>, excluding roofs and passable parts): Kenshi's building collision slabs often sit 0.1–0.5 units above the drawn floor
    /// planks, so procedural foot IK refines a collision floor hit onto the rendered surface when one lies just underneath it.
    /// </summary>
    public static FloorSurfaces ForVisual(GameDatabase db, GameRecord building, string placementId, Vector3 position, Quaternion rotation,
        InteriorCollisions collision, bool destroyed = false)
    {
        var result = new FloorSurfaces();
        if (!WorldObjectLayout.HasStandableFloors(building)) return result;

        var state = new BuildingState(destroyed) { WithInterior = !destroyed };
        foreach (var p in WorldObjectLayout.Building(db, building, placementId, position, rotation, state))
        {
            var part = p.Source;
            if (p.Owner != building || part.GetBool("passable") || part.GetBool("is unwalkable roof")) continue;

            var tris = collision.RenderTriangles(p.MeshPath);
            if (tris.Length < 3) continue;

            result.AddVisualTriangles(tris, p.Transform, p.Floor, part.GetBool("is stairs"));
        }

        return result;
    }

    /// <summary>
    /// The surfaces of a map feature's collision (<c>features.dat</c>: a rock, a cliff block; collision group 14) placed with <paramref name="node"/>:
    /// one floor-0 part, its convex shapes' flat undersides left out as a building part's are.
    /// </summary>
    public static FloorSurfaces ForFeature(CollisionMesh mesh, Matrix4x4 node)
    {
        var result = new FloorSurfaces();
        result.AddMesh(mesh, node, 0, stairs: false, roof: false);
        return result;
    }

    /// <summary>
    /// How far (units, unscaled) the collision of <paramref name="building"/>'s floor parts reaches from its origin: the farthest vertex of the
    /// parts <see cref="For"/> reads, in building space; 0 without any. A placement's floors lie within this times its scale of its position.
    /// </summary>
    public static float Reach(GameDatabase db, GameRecord building, InteriorCollisions collision, bool destroyed = false)
    {
        float farthest = 0;
        foreach (var (_, mesh) in FloorParts(db, building, building.StringId, Vector3.Zero, Quaternion.Identity, collision, destroyed))
            foreach (var v in mesh.Vertices) farthest = MathF.Max(farthest, v.LengthSquared());
        return MathF.Sqrt(farthest);
    }

    /// <summary>
    /// The building's own parts that have floor collision, each once, with its collision in building space (the parts <see cref="For"/> describes).
    /// </summary>
    static IEnumerable<(PlacedMesh Placed, CollisionMesh Mesh)> FloorParts(GameDatabase db, GameRecord building, string placementId,
        Vector3 position, Quaternion rotation, InteriorCollisions collision, bool destroyed)
    {
        // IGNORE: no floor groups
        if (!WorldObjectLayout.HasStandableFloors(building))
            yield break;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var state = new BuildingState(destroyed) { WithInterior = !destroyed };
        foreach (var p in WorldObjectLayout.Building(db, building, placementId, position, rotation, state))
        {
            var part = p.Source;
            if (p.Owner != building || part.GetBool("passable") || !seen.Add(part.StringId)) continue;
            if (collision.Mesh(p.CollisionPath(destroyed)) is { } mesh) yield return (p, mesh);
        }
    }

    /// <summary>
    /// Adds a part's collision, placed with <paramref name="node"/>: its floor (or unwalkable roof) triangles and its flat undersides.
    /// </summary>
    void AddPart(PlacedMesh placed, CollisionMesh mesh, Matrix4x4 node)
    {
        var part = placed.Source;
        bool roof = part.GetBool("is unwalkable roof");

        // An unwalkable roof is no standable floor: it does not widen the building's floor range.
        if (!roof)
        {
            BottomFloor = Math.Min(BottomFloor, placed.Floor);
            TopFloor = Math.Max(TopFloor, placed.Floor);
        }

        AddMesh(mesh, node, placed.Floor, part.GetBool("is stairs"), roof);
    }

    /// <summary>
    /// Reusable corner staging lists for <see cref="AddMesh"/> and <see cref="AddVisualTriangles"/>.
    /// </summary>
    sealed class FloorScratch
    {
        /// <summary>
        /// Retained walkable triangle corners.
        /// </summary>
        public readonly List<Vector3> Kept = [];

        /// <summary>
        /// Flat underside triangle corners.
        /// </summary>
        public readonly List<Vector3> Under = [];
    }

    /// <summary>
    /// Bounded shared pool of <see cref="FloorScratch"/> instances reused by <see cref="AddMesh"/> and <see cref="AddVisualTriangles"/>.
    /// </summary>
    static readonly FloorScratch?[] FloorScratchPool = new FloorScratch?[Math.Max(Environment.ProcessorCount * 2, 16)];

    /// <summary>
    /// Rents a reusable <see cref="FloorScratch"/> instance from <see cref="FloorScratchPool"/>.
    /// </summary>
    static FloorScratch RentFloorScratch()
    {
        var slots = FloorScratchPool;
        int start = Environment.CurrentManagedThreadId % slots.Length;
        for (int i = 0; i < slots.Length; i++)
        {
            int idx = (start + i) % slots.Length;
            if (slots[idx] is not null && Interlocked.Exchange(ref slots[idx], null) is { } scratch) return scratch;
        }
        return new FloorScratch();
    }

    /// <summary>
    /// Returns <paramref name="scratch"/> to <see cref="FloorScratchPool"/> if a free slot is available.
    /// </summary>
    static void ReturnFloorScratch(FloorScratch scratch)
    {
        var slots = FloorScratchPool;
        int start = Environment.CurrentManagedThreadId % slots.Length;
        for (int i = 0; i < slots.Length; i++)
        {
            int idx = (start + i) % slots.Length;
            if (slots[idx] is null && Interlocked.CompareExchange(ref slots[idx], scratch, null) is null) return;
        }
    }

    /// <summary>
    /// Adds a collision mesh placed with <paramref name="node"/> as one part on <paramref name="floor"/>: its floor (or unwalkable roof) triangles
    /// and its flat undersides.
    /// </summary>
    void AddMesh(CollisionMesh mesh, Matrix4x4 node, int floor, bool stairs, bool roof)
    {
        // A solid's flat underside (outward and facing down: a slab's or steps' bottom) is no floor; a wall hit dropped onto it put the goal
        // under the building.
        var scratch = RentFloorScratch();
        var kept = scratch.Kept;
        var under = scratch.Under;
        kept.Clear();
        under.Clear();
        try
        {
            kept.EnsureCapacity(Math.Min(mesh.Indices.Length, 4096));
            bool mirrored = node.GetDeterminant() < 0;
            for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
            {
                var a = Vector3.Transform(mesh.Vertices[mesh.Indices[t]], node);
                var b = Vector3.Transform(mesh.Vertices[mesh.Indices[t + 1]], node);
                var c = Vector3.Transform(mesh.Vertices[mesh.Indices[t + 2]], node);

                // Mirroring turns the winding round: put back, the front stays the outside (engine choice: the original's handling was not read; one
                // map feature of the base game is mirrored).
                if (mirrored) (b, c) = (c, b);

                var normal = Vector3.Cross(b - a, c - a);
                bool underside = !roof && mesh.Outward[t / 3] && normal.Y < 0 && -normal.Y >= normal.Length() * NormalYLimit(stairs);
                var list = underside ? under : kept;
                list.Add(a);
                list.Add(b);
                list.Add(c);
            }

            if (Of(floor, stairs, kept) is { } surface) (roof ? _roofs : _surfaces).Add(surface);
            if (Of(floor, false, under) is { } bottom) _undersides.Add(bottom);
        }
        finally
        {
            kept.Clear();
            under.Clear();
            ReturnFloorScratch(scratch);
        }
    }

    /// <summary>
    /// Adds the upward-facing walkable triangles of a part's render mesh transformed by <paramref name="transform"/>.
    /// </summary>
    void AddVisualTriangles(Vector3[] tris, Matrix4x4 transform, int floor, bool stairs)
    {
        float minNy = NormalYLimit(stairs);
        bool mirrored = transform.GetDeterminant() < 0;
        var scratch = RentFloorScratch();
        var kept = scratch.Kept;
        kept.Clear();
        try
        {
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                var a = Vector3.Transform(tris[t], transform);
                var b = Vector3.Transform(tris[t + 1], transform);
                var c = Vector3.Transform(tris[t + 2], transform);
                if (mirrored) (b, c) = (c, b);

                var normal = Vector3.Cross(b - a, c - a);
                float len = normal.Length();
                if (len <= 1e-6f || normal.Y < len * minNy) continue;

                kept.Add(a);
                kept.Add(b);
                kept.Add(c);
            }

            if (Of(floor, stairs, kept) is { } surface) _surfaces.Add(surface);
        }
        finally
        {
            kept.Clear();
            ReturnFloorScratch(scratch);
        }
    }

    /// <summary>
    /// The minimum vertical fraction of a floor face's normal: <see cref="StairsNormalY"/> on stairs, else <see cref="FloorNormalY"/>.
    /// </summary>
    static float NormalYLimit(bool stairs) => stairs ? StairsNormalY : FloorNormalY;

    /// <summary>
    /// The surface of <paramref name="kept"/>'s triangles (three corners each) with its height range and X/Z box; null when there are none.
    /// </summary>
    static Surface? Of(int floor, bool stairs, List<Vector3> kept)
    {
        if (kept.Count == 0) return null;
        var corners = kept.ToArray();
        var min3 = corners[0];
        var max3 = corners[0];
        for (int i = 1; i < corners.Length; i++)
        {
            min3 = Vector3.Min(min3, corners[i]);
            max3 = Vector3.Max(max3, corners[i]);
        }
        return new Surface(floor, stairs, corners, min3.Y, max3.Y, new Vector2(min3.X, min3.Z), new Vector2(max3.X, max3.Z));
    }

    /// <summary>
    /// The floor under <paramref name="feet"/>: a ray from <see cref="RayStart"/> above straight down, the highest hit on a face turned up (it goes
    /// through a slab's underside, <see cref="FacesUp"/>). An ordinary part gives its floor; stairs give the floor above theirs when the hit is in
    /// their top <see cref="StairsTop"/>, else their own (game: hits on stairs lower down give nothing and the character keeps its floor; here,
    /// without a kept floor, their own). Nothing hit: 0.
    /// </summary>
    public int FloorAt(Vector3 feet) => SurfaceUnder(feet)?.Floor ?? 0;

    /// <summary>
    /// What <see cref="FloorAt"/>'s ray meets: the floor it gives and the height of the hit; null when it meets no floor part.
    /// </summary>
    public (int Floor, float Y)? SurfaceUnder(Vector3 feet)
    {
        float top = feet.Y + RayStart, best = float.NegativeInfinity;
        int floor = 0;
        var q = new Vector2(feet.X, feet.Z);
        foreach (var s in _surfaces)
        {
            if (q.X < s.Min.X || q.Y < s.Min.Y || q.X > s.Max.X || q.Y > s.Max.Y || s.YMin > top) continue;
            foreach (int i in s.Grid.At(q))
            {
                var a = s.Corners[i];
                var b = s.Corners[i + 1];
                var c = s.Corners[i + 2];
                if (!FacesUp(a, b, c) || HeightAt(a, b, c, q) is not { } y || y > top || y <= best) continue;

                best = y;
                floor = !s.Stairs ? s.Floor : StairsFloor(s, y);
            }
        }

        return best > float.NegativeInfinity ? (floor, best) : null;
    }

    /// <summary>
    /// The floor a hit at height <paramref name="y"/> on the stairs <paramref name="s"/> gives: the floor above in the top
    /// <see cref="StairsTop"/> of their rise, else their own, within the building's floors.
    /// </summary>
    int StairsFloor(Surface s, float y)
    {
        bool top = s.YMax - s.YMin > 1e-3f && (s.YMax - y) <= StairsTop * (s.YMax - s.YMin);
        return Math.Clamp(s.Floor + (top ? 1 : 0), BottomFloor, TopFloor);
    }

    /// <summary>
    /// Whether a triangle of the parts (ordinary, stairs, unwalkable roof or a slab's underside: every part with its walls) cuts into
    /// <paramref name="prism"/> by more than <paramref name="tolerance"/> (<see cref="FootprintPrism.Cuts"/>).
    /// </summary>
    public bool Cuts(FootprintPrism prism, float tolerance)
    {
        foreach (var s in _surfaces.Concat(_roofs).Concat(_undersides))
        {
            if (!prism.Reaches(s.Min, s.Max, s.YMin, s.YMax)) continue;

            for (int i = 0; i + 2 < s.Corners.Length; i += 3)
                if (prism.Cuts(s.Corners[i], s.Corners[i + 1], s.Corners[i + 2], tolerance)) return true;
        }

        return false;
    }

    /// <summary>
    /// The height of triangle (a, b, c) above <paramref name="q"/> (X/Z), or null when q is outside it or the triangle is vertical.
    /// </summary>
    static float? HeightAt(Vector3 a, Vector3 b, Vector3 c, Vector2 q)
    {
        float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
        if (MathF.Abs(d) < 1e-6f) return null;
        float u = ((b.Z - c.Z) * (q.X - c.X) + (c.X - b.X) * (q.Y - c.Z)) / d;
        float v = ((c.Z - a.Z) * (q.X - c.X) + (a.X - c.X) * (q.Y - c.Z)) / d;
        float w = 1 - u - v;
        const float e = -1e-4f;
        if (u < e || v < e || w < e) return null;
        return u * a.Y + v * b.Y + w * c.Y;
    }
}

/// <summary>
/// A collision file's shapes triangulated in Kenshi's Y-up building space: vertices and three indices per triangle. <paramref name="Outward"/> per
/// triangle: wound outward (a box, capsule or convex hull, <see cref="CollisionTriangulator"/>); a triangle mesh's keeps the file's winding and
/// is false.
/// </summary>
public sealed record CollisionMesh(Vector3[] Vertices, int[] Indices, bool[] Outward)
{
    /// <summary>
    /// Per shape of the file, in file order, the index of its first vertex in <see cref="Vertices"/>.
    /// </summary>
    public int[] ShapeStarts { get; init; } = [];
}

/// <summary>
/// The collision files that building parts name (the <c>interior mask</c> hulls, the floor parts) and their render meshes' triangles (what
/// <see cref="RoofCover"/> reads), read once each; safe from several threads.
/// </summary>
public sealed class InteriorCollisions(GameInstall install)
{
    /// <summary>
    /// The collision files read, by record path (null for a missing or unreadable one).
    /// </summary>
    readonly ConcurrentDictionary<string, CollisionMesh?> _files = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The render meshes' triangle corners in their own space, by record path (empty for a missing or unreadable one).
    /// </summary>
    readonly ConcurrentDictionary<string, Vector3[]> _renderMeshes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The triangle corners of a part's render mesh in its own space (<see cref="Ogre.OgreMesh.TriangleCorners"/>); empty when the path is empty or
    /// the file is missing or unreadable.
    /// </summary>
    public Vector3[] RenderTriangles(string recordPath) =>
        string.IsNullOrWhiteSpace(recordPath) ? [] : _renderMeshes.GetOrAdd(recordPath, LoadRender);

    /// <summary>
    /// Reads a render mesh's triangles; empty when it does not resolve or read.
    /// </summary>
    Vector3[] LoadRender(string recordPath)
    {
        if (CollisionPaths.Resolve(install, recordPath) is not { } path) return [];

        try
        {
            using var mesh = Ogre.OgreMeshReader.ReadFile(path, pool: true);
            return mesh.TriangleCorners();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Ogre.OgreFormatException)
        {
            return [];
        }
    }

    /// <summary>
    /// The render meshes' stored bounds boxes in their own space, by record path (null for a missing or unreadable one).
    /// </summary>
    readonly ConcurrentDictionary<string, (Vector3 Min, Vector3 Max)?> _renderBounds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The bounds box a part's render mesh stores, in its own space; null when the path is empty or the file is missing or unreadable.
    /// </summary>
    public (Vector3 Min, Vector3 Max)? RenderBounds(string recordPath) =>
        string.IsNullOrWhiteSpace(recordPath) ? null : _renderBounds.GetOrAdd(recordPath, LoadBounds);

    /// <summary>
    /// Reads a render mesh's stored bounds; null when it does not resolve or read.
    /// </summary>
    (Vector3 Min, Vector3 Max)? LoadBounds(string recordPath)
    {
        if (CollisionPaths.Resolve(install, recordPath) is not { } path) return null;

        return Ogre.OgreMeshReader.TryReadBounds(path, out var b) && b.Max.X >= b.Min.X ? (b.Min, b.Max) : null;
    }

    /// <summary>
    /// Every triangulated vertex of the file's shapes, or null when the path is empty or the file is missing or unreadable.
    /// </summary>
    public Vector3[]? Vertices(string recordPath) => Mesh(recordPath)?.Vertices;

    /// <summary>
    /// The file's triangles, or null when the path is empty or the file is missing, unreadable or has no triangles.
    /// </summary>
    public CollisionMesh? Mesh(string recordPath) =>
        string.IsNullOrWhiteSpace(recordPath) ? null : _files.GetOrAdd(recordPath, Load);

    /// <summary>
    /// Every triangulated vertex of the file's shapes in world axes, with each triangle's outward flag (true for all but triangle meshes); null when
    /// the path does not resolve, the file does not read or it has no triangles.
    /// </summary>
    CollisionMesh? Load(string recordPath)
    {
        if (CollisionPaths.ResolveCollision(install, recordPath) is not { } path) return null;
        CollisionFile file;
        try { file = CollisionFile.ReadFile(path); }
        catch (Exception e) when (e is InvalidDataException or IOException or System.Xml.XmlException or FormatException) { return null; }
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var outward = new List<bool>();
        var starts = new List<int>();
        foreach (var s in file.Shapes)
        {
            var v = new List<Vector3>();
            var i = new List<int>();
            int added = CollisionTriangulator.Triangulate(s, v, i);
            int offset = vertices.Count;
            if (v.Count > 0) starts.Add(offset);
            vertices.AddRange(v.Select(CollisionTriangulator.ToWorldAxes));
            indices.AddRange(i.Select(x => x + offset));
            outward.AddRange(Enumerable.Repeat(s.Kind != CollisionShapeKind.TriangleMesh, added));
        }
        return vertices.Count == 0 ? null : new CollisionMesh([.. vertices], [.. indices], [.. outward]) { ShapeStarts = [.. starts] };
    }
}