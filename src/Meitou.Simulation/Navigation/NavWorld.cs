using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A polygon of a loaded zone: the zone's slot in the <see cref="NavWorld"/> and the polygon's index.
/// </summary>
public readonly record struct NavRef(int Zone, int Polygon)
{
    /// <summary>
    /// The polygon's key, unique in the world: the zone slot in the high 32 bits, the polygon index in the low.
    /// </summary>
    public long Key => ((long)Zone << 32) | (uint)Polygon;
}

/// <summary>
/// A link across a zone border: the edge of a polygon and the polygon of the neighbouring zone behind it.
/// </summary>
public readonly record struct NavLink(int Edge, NavRef To);

/// <summary>
/// An immutable set of loaded zone meshes with the links across zone borders. A new snapshot is made when a zone is added or removed, so readers on
/// other threads never see a half-linked world.
/// </summary>
public sealed class NavWorld
{
    /// <summary>
    /// The empty world.
    /// </summary>
    public static readonly NavWorld Empty = new([], [], []);

    /// <summary>
    /// The meshes by slot.
    /// </summary>
    readonly ZoneNavMesh[] _meshes;
    /// <summary>
    /// The slot of each loaded zone.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, int> _slots;
    /// <summary>
    /// The border links by the key of the polygon they leave from.
    /// </summary>
    readonly Dictionary<long, NavLink[]> _links;

    /// <summary>
    /// A world of <paramref name="meshes"/> with their slots and links, made by <see cref="Empty"/> and the add and remove snapshots.
    /// </summary>
    NavWorld(ZoneNavMesh[] meshes, Dictionary<ZoneCoordinate, int> slots, Dictionary<long, NavLink[]> links)
    {
        this._meshes = meshes;
        this._slots = slots;
        this._links = links;
    }

    /// <summary>
    /// The number of loaded zones (slots).
    /// </summary>
    public int ZoneCount => _meshes.Length;

    /// <summary>
    /// The mesh in slot <paramref name="slot"/>.
    /// </summary>
    public ZoneNavMesh Mesh(int slot) => _meshes[slot];

    /// <summary>
    /// The loaded zones.
    /// </summary>
    public IEnumerable<ZoneCoordinate> Zones => _slots.Keys;

    /// <summary>
    /// Whether <paramref name="zone"/> is loaded.
    /// </summary>
    public bool Contains(ZoneCoordinate zone) => _slots.ContainsKey(zone);

    /// <summary>
    /// The slot of <paramref name="zone"/>; false when it is not loaded.
    /// </summary>
    public bool TryGetSlot(ZoneCoordinate zone, out int slot) => _slots.TryGetValue(zone, out slot);

    /// <summary>
    /// The mesh of <paramref name="zone"/>, or null when it is not loaded.
    /// </summary>
    public ZoneNavMesh? Find(ZoneCoordinate zone) => _slots.TryGetValue(zone, out var s) ? _meshes[s] : null;

    /// <summary>
    /// The links of a polygon across zone borders (empty for nearly all).
    /// </summary>
    public ReadOnlySpan<NavLink> LinksOf(NavRef p) => _links.TryGetValue(p.Key, out var l) ? l : [];

    /// <summary>
    /// A new world with <paramref name="mesh"/> added (or replacing the zone's), linked to its loaded neighbours where the borders' heights differ by
    /// at most <paramref name="maxStep"/> (engine choice: the builder's <c>MaxClimb</c> 5 plus half a unit, as between tiles).
    /// </summary>
    public NavWorld With(ZoneNavMesh mesh, float maxStep = 5.5f)
    {
        var zone = new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ);
        var list = _meshes.ToList();
        var newSlots = new Dictionary<ZoneCoordinate, int>(_slots);
        int slot;
        if (newSlots.TryGetValue(zone, out slot))
        {
            list[slot] = mesh;
        }
        else
        {
            slot = list.Count;
            list.Add(mesh);
            newSlots[zone] = slot;
        }

        // Links that touch the replaced zone are rebuilt; the rest carry over.
        var newLinks = new Dictionary<long, NavLink[]>();
        foreach (var (key, value) in _links)
        {
            int zoneOfKey = (int)(key >> 32);
            if (zoneOfKey == slot) continue;

            var kept = value.Where(l => l.To.Zone != slot).ToArray();
            if (kept.Length > 0) newLinks[key] = kept;
        }

        var world = new NavWorld([.. list], newSlots, newLinks);
        foreach (var (dx, dz) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
        {
            if (newSlots.TryGetValue(new ZoneCoordinate(zone.X + dx, zone.Y + dz), out int other))
                world.LinkZones(slot, other, dx, dz, maxStep);
        }

        return world;
    }

    /// <summary>
    /// A new world without the zone.
    /// </summary>
    public NavWorld Without(ZoneCoordinate zone)
    {
        if (!_slots.TryGetValue(zone, out int removed)) return this;

        var kept = _slots.Where(kv => kv.Key != zone).OrderBy(kv => kv.Value).ToList();
        var remap = new Dictionary<int, int>();
        var newMeshes = new List<ZoneNavMesh>();
        var newSlots = new Dictionary<ZoneCoordinate, int>();
        foreach (var (z, old) in kept)
        {
            remap[old] = newMeshes.Count;
            newSlots[z] = newMeshes.Count;
            newMeshes.Add(_meshes[old]);
        }

        var newLinks = new Dictionary<long, NavLink[]>();
        foreach (var (key, value) in _links)
        {
            int zoneOfKey = (int)(key >> 32);
            if (zoneOfKey == removed) continue;

            var ls = value
                .Where(l => l.To.Zone != removed)
                .Select(l => l with { To = new NavRef(remap[l.To.Zone], l.To.Polygon) })
                .ToArray();
            if (ls.Length > 0) newLinks[new NavRef(remap[zoneOfKey], (int)(key & 0xffffffff)).Key] = ls;
        }

        return new NavWorld([.. newMeshes], newSlots, newLinks);
    }

    /// <summary>
    /// Links the border edges of two adjacent zones where they overlap. (dx, dz) is the direction from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    void LinkZones(int a, int b, int dx, int dz, float maxStep)
    {
        var ma = _meshes[a];
        var mb = _meshes[b];
        var edgesA = ma.BorderEdges(dx, dz, skipLinked: false);
        var edgesB = mb.BorderEdges(-dx, -dz, skipLinked: false);
        bool alongX = dz != 0; // the shared border line runs along X when the zones are stacked in Z
        foreach (var ea in edgesA)
        {
            foreach (var eb in edgesB)
            {
                var sa = Span(ma, ea, alongX);
                var sb = Span(mb, eb, alongX);
                if (!NavGeometry.SpansMeet(sa, sb, maxStep) && !SurfacesMeet(ma, ea, mb, eb, sa, sb, alongX, maxStep)) continue;

                Add(new NavRef(a, ea.Polygon), new NavLink(ea.Edge, new NavRef(b, eb.Polygon)));
                Add(new NavRef(b, eb.Polygon), new NavLink(eb.Edge, new NavRef(a, ea.Polygon)));
            }
        }
    }

    /// <summary>
    /// Whether the surfaces of the two polygons behind border edges <paramref name="ea"/> and <paramref name="eb"/> (<see cref="ZoneNavMesh.HeightAt"/>)
    /// differ by no more than <paramref name="maxStep"/> all along the edges' overlap. A long simplified edge runs straight in height from a
    /// stair's top to the floor far past its foot, so its own height is well off the floor beside it though both zones have the same stair and
    /// floor there (Flats Lagoon's deck stair on the border of 35.42 and 36.42, #408; docs/game/pathfinding.md "Zone borders").
    /// </summary>
    static bool SurfacesMeet(ZoneNavMesh ma, (int Polygon, int Edge) ea, ZoneNavMesh mb, (int Polygon, int Edge) eb,
        (float From, float To, float YFrom, float YTo) sa, (float From, float To, float YFrom, float YTo) sb, bool alongX, float maxStep)
    {
        float lo = Math.Max(sa.From, sb.From);
        float hi = Math.Min(sa.To, sb.To);
        if (hi - lo < 0.01f) return false;

        // Compared every navmesh cell (2 units) along the overlap.
        const float sampleStep = 2;
        var corner = ma.Vertices[ma.Polygons[ea.Polygon][ea.Edge]];
        int steps = Math.Max(1, (int)MathF.Ceiling((hi - lo) / sampleStep));
        for (int k = 0; k <= steps; k++)
        {
            float t = float.Lerp(lo, hi, k / (float)steps);
            float x = alongX ? t : corner.X;
            float z = alongX ? corner.Z : t;
            if (MathF.Abs(ma.HeightAt(ea.Polygon, x, z) - mb.HeightAt(eb.Polygon, x, z)) > maxStep) return false;
        }

        return true;
    }

    /// <summary>
    /// The extent of polygon edge <paramref name="e"/> along the border line (X when <paramref name="alongX"/>, else Z) and its heights at both ends.
    /// </summary>
    static (float From, float To, float YFrom, float YTo) Span(ZoneNavMesh m, (int Polygon, int Edge) e, bool alongX)
    {
        var poly = m.Polygons[e.Polygon];
        return NavGeometry.Span(m.Vertices[poly[e.Edge]], m.Vertices[poly[(e.Edge + 1) % poly.Length]], alongX);
    }

    /// <summary>
    /// Adds a border link to the polygon <paramref name="from"/>'s links.
    /// </summary>
    void Add(NavRef from, NavLink link)
    {
        var existing = _links.TryGetValue(from.Key, out var l) ? l : [];
        _links[from.Key] = [.. existing, link];
    }

    #region Point queries

    /// <summary>
    /// Walkable surface heights at (x, z) over the loaded zones, highest first.
    /// </summary>
    public bool TryGroundHeight(float x, float z, out float height)
    {
        height = float.MinValue;
        var zone = WorldLayout.ZoneOf(x, z);
        if (!_slots.TryGetValue(zone, out int slot)) return false;

        return _meshes[slot].TryHighestAt(x, z, out height);
    }

    /// <summary>
    /// The walkable collision surface of the zone at (x, z) nearest to <paramref name="y"/> within
    /// <paramref name="range"/> (<see cref="NavSurfaces"/>).
    /// </summary>
    public bool TrySurfaceNear(float x, float z, float y, float range, out float height) => TrySurfaceNear(x, z, y, range, out height, out _);

    /// <inheritdoc cref="TrySurfaceNear(float, float, float, float, out float)"/>
    /// <param name="beside">The height is a surface's edge beside the point
    /// (<see cref="NavSurfaces.TryNear(float, float, float, float, out float, out bool)"/>).</param>
    public bool TrySurfaceNear(float x, float z, float y, float range, out float height, out bool beside)
    {
        height = y;
        beside = false;
        if (!_slots.TryGetValue(WorldLayout.ZoneOf(x, z), out int slot) || _meshes[slot].Surfaces is not { } s)
            return false;

        return s.TryNear(x, z, y, range, out height, out beside);
    }

    /// <summary>
    /// Whether a walkable collision surface of the zone lies under (x, z) itself within <paramref name="range"/> of <paramref name="y"/>
    /// (<see cref="NavSurfaces.Covers"/>).
    /// </summary>
    internal bool HasSurfaceUnder(float x, float z, float y, float range) =>
        _slots.TryGetValue(WorldLayout.ZoneOf(x, z), out int slot) && _meshes[slot].Surfaces is { } s && s.Covers(x, z, y, range);

    /// <summary>
    /// Whether the polygon nearest (x, z) within <paramref name="reach"/>, at most <paramref name="heightSlack"/> from <paramref name="y"/>, is an
    /// interior's (<see cref="ZoneNavMesh.InteriorStart"/>).
    /// </summary>
    internal bool IsInteriorNear(float x, float z, float y, float reach, float heightSlack)
    {
        if (!_slots.TryGetValue(WorldLayout.ZoneOf(x, z), out int slot)) return false;

        var m = _meshes[slot];
        return m.Nearest(x, y, z, reach, out _, null, heightSlack) is var p and >= 0 && p >= m.InteriorStart;
    }

    /// <summary>
    /// Whether (x, z), off the mesh, lies in a gap between two pieces of it: beyond it, away from the polygon nearest it within
    /// <paramref name="reach"/>, another one lies within <paramref name="reach"/> of the point <paramref name="reach"/> further on, both at most
    /// <paramref name="heightSlack"/> from <paramref name="y"/> (a path crosses there).
    /// </summary>
    internal bool InGap(float x, float z, float y, float reach, float heightSlack)
    {
        if (!_slots.TryGetValue(WorldLayout.ZoneOf(x, z), out int slot)) return false;

        var m = _meshes[slot];
        int p = m.Nearest(x, y, z, reach, out _, null, heightSlack);
        if (p < 0) return false;

        var edge = ClosestPoint(m, p, new Vector3(x, y, z));
        var away = new Vector2(x - edge.X, z - edge.Z);
        if (away.LengthSquared() < 1e-8f) return false;

        var beyond = new Vector2(x, z) + Vector2.Normalize(away) * reach;
        return m.Nearest(beyond.X, y, beyond.Y, reach, out _, i => i == p, heightSlack) >= 0;
    }

    /// <summary>
    /// The terrain height at (x, z) from the zone's own heightmap samples (<see cref="ZoneNavMesh.Terrain"/>); false where the zone has none.
    /// </summary>
    public bool TryTerrain(float x, float z, out float height)
    {
        height = 0;
        if (!_slots.TryGetValue(WorldLayout.ZoneOf(x, z), out int slot) || _meshes[slot].Terrain is not { } t)
            return false;

        return t.TryHeightAt(x, z, out height);
    }

    /// <summary>
    /// Appends the mesh heights of every walkable surface at (x, z) (<see cref="ZoneNavMesh.HeightsAt"/>).
    /// </summary>
    /// <param name="nearY">
    /// Off the mesh but within <paramref name="edge"/> of a polygon (a walker brushing a corner of its path), that polygon's height at its nearest
    /// point counts, picked by this height.
    /// </param>
    public void HeightsAt(float x, float z, List<float> heights, float nearY = 0, float edge = 0)
    {
        if (!_slots.TryGetValue(WorldLayout.ZoneOf(x, z), out int slot)) return;

        var m = _meshes[slot];
        m.HeightsAt(x, z, heights);
        if (heights.Count == 0 && edge > 0 && TryEdgeHeight(x, z, nearY, edge, out float h)) heights.Add(h);
    }

    /// <summary>
    /// The height, at its nearest point, of the polygon within <paramref name="edge"/> of (x, z) nearest to it (picked by <paramref name="nearY"/>,
    /// see <see cref="ZoneNavMesh.Nearest"/>).
    /// </summary>
    public bool TryEdgeHeight(float x, float z, float nearY, float edge, out float height)
    {
        bool found = TryEdgePoint(x, z, nearY, edge, out var point);
        height = point.Y;
        return found;
    }

    /// <summary>
    /// The nearest point of the polygon <see cref="TryEdgeHeight"/> picks, with the polygon's height there.
    /// </summary>
    public bool TryEdgePoint(float x, float z, float nearY, float edge, out Vector3 point)
    {
        var own = WorldLayout.ZoneOf(x, z);
        if (TryEdgePoint(own, x, z, nearY, edge, out point)) return true;

        // A polygon of the next zone within reach across the border (#774: a walker in a hole of the mesh that ends at the zone line, its path's first
        // point on the line, found no surface there and stood for good).
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var zone = WorldLayout.ZoneOf(x + dx * edge, z + dz * edge);
                if (zone != own && TryEdgePoint(zone, x, z, nearY, edge, out point)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="TryEdgePoint(float, float, float, float, out Vector3)"/> in one zone's mesh.
    /// </summary>
    bool TryEdgePoint(ZoneCoordinate zone, float x, float z, float nearY, float edge, out Vector3 point)
    {
        point = default;
        if (!_slots.TryGetValue(zone, out int slot)) return false;

        var m = _meshes[slot];
        if (m.Nearest(x, nearY, z, edge, out _) is not (var p and >= 0)) return false;

        point = ClosestPoint(m, p, new Vector3(x, nearY, z));
        return true;
    }

    /// <summary>
    /// The polygon under or nearest to the point (nearest within <paramref name="maxDistance"/> on the XZ plane, height as the tie-break), not one
    /// <paramref name="skip"/> rules out nor one more than <paramref name="heightSlack"/> above or below the point.
    /// </summary>
    public bool TryFindPolygon(Vector3 p, float maxDistance, out NavRef polygon, out Vector3 snapped, Func<NavRef, bool>? skip = null,
        float heightSlack = float.PositiveInfinity)
    {
        polygon = default;
        snapped = p;
        var zone = WorldLayout.ZoneOf(p.X, p.Z);
        float bestScore = float.MaxValue;
        bool found = false;

        // The zone itself, and the neighbours when the point is near a border.
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!_slots.TryGetValue(new ZoneCoordinate(zone.X + dx, zone.Y + dz), out int slot)) continue;

                var m = _meshes[slot];
                int poly = m.Nearest(p.X, p.Y, p.Z, maxDistance, out float d, skip is null ? null : q => skip(new NavRef(slot, q)), heightSlack);
                if (poly < 0) continue;

                float y = m.HeightAt(poly, Math.Clamp(p.X, m.BoundsMin.X, m.BoundsMax.X), Math.Clamp(p.Z, m.BoundsMin.Y, m.BoundsMax.Y));
                float score = d * 4 + Math.Abs(y - p.Y);
                if (score >= bestScore) continue;

                bestScore = score;
                found = true;
                polygon = new NavRef(slot, poly);
                snapped = ClosestPoint(m, poly, p);
            }
        }

        return found;
    }

    /// <summary>
    /// The signature before <c>heightSlack</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public bool TryFindPolygon(Vector3 p, float maxDistance, out NavRef polygon, out Vector3 snapped, Func<NavRef, bool>? skip) =>
        TryFindPolygon(p, maxDistance, out polygon, out snapped, skip, float.PositiveInfinity);

    /// <summary>
    /// The polygon a path to <paramref name="goal"/> ends on: the one <see cref="TryFindPolygon"/> finds within <see cref="NavQuery.GoalSnap"/>,
    /// unless that one is on another floor (more than <see cref="NavQuery.GoalFloorSlack"/> above or below the goal) and a polygon on the goal's own
    /// floor lies nearer the goal in 3D, within <see cref="NavQuery.GoalFloorReach"/> on the XZ plane. The original takes the goal face as the
    /// closest point in 3D (docs/game/pathfinding.md, "Geometry and queries"), so a floor straight overhead loses to the goal's own floor beside it, as
    /// at a row of prisoner cages that cuts the ground floor's mesh under them (#1108). With none within <see cref="NavQuery.GoalSnap"/>, the
    /// nearest within <see cref="NavQuery.GoalFloorReach"/> (the original's goal box, 300 each way): a move order on ground the mesh leaves out (a
    /// steep slope, a rock) walks to its edge instead of being dropped (#1421).
    /// </summary>
    public bool TryFindGoalPolygon(Vector3 goal, out NavRef polygon, out Vector3 snapped)
    {
        if (!TryFindPolygon(goal, NavQuery.GoalSnap, out polygon, out snapped)
                && !TryFindPolygon(goal, NavQuery.GoalFloorReach, out polygon, out snapped, heightSlack: NavQuery.GoalFloorReach))
            return false;
        if (MathF.Abs(snapped.Y - goal.Y) <= NavQuery.GoalFloorSlack) return true;

        // On another floor: a polygon on the goal's own floor wins while it is nearer the goal than the other floor's point.
        float other = Vector3.Distance(snapped, goal);
        if (TryFindPolygon(goal, MathF.Min(other, NavQuery.GoalFloorReach), out var own, out var ownPoint, heightSlack: NavQuery.GoalFloorSlack)
                && Vector3.Distance(ownPoint, goal) < other)
            (polygon, snapped) = (own, ownPoint);
        return true;
    }

    /// <summary>
    /// The point of the polygon (seen from above) nearest to p, with the polygon's height there.
    /// </summary>
    public static Vector3 ClosestPoint(ZoneNavMesh m, int polygon, Vector3 p)
    {
        float x = p.X;
        float z = p.Z;
        if (!m.Contains(polygon, x, z))
        {
            var poly = m.Polygons[polygon];
            float best = float.MaxValue;
            for (int k = 0; k < poly.Length; k++)
            {
                var a = m.Vertices[poly[k]];
                var b = m.Vertices[poly[(k + 1) % poly.Length]];
                float dx = b.X - a.X;
                float dz = b.Z - a.Z;
                float len2 = dx * dx + dz * dz;
                float t = len2 < 1e-9f ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / len2, 0, 1);
                float cx = a.X + t * dx;
                float cz = a.Z + t * dz;
                float d = (cx - p.X) * (cx - p.X) + (cz - p.Z) * (cz - p.Z);
                if (d < best)
                {
                    best = d;
                    x = cx;
                    z = cz;
                }
            }
        }

        return new Vector3(x, m.HeightAt(polygon, x, z), z);
    }

    #endregion
}
