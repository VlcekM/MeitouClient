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
    public static readonly NavWorld Empty = new([], [], [], []);

    /// <summary>
    /// The most the heights of two zones' border edges may differ for them to be linked (engine choice: the builder's <c>MaxClimb</c> 5 plus half a
    /// unit, as between tiles).
    /// </summary>
    internal const float BorderStep = 5.5f;

    /// <summary>
    /// The last stamp handed out (<see cref="StampOf"/>), by any world.
    /// </summary>
    static long s_lastStamp;

    /// <summary>
    /// The meshes by slot.
    /// </summary>
    readonly ZoneNavMesh[] _meshes;
    /// <summary>
    /// The slot of each loaded zone.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, int> _slots;
    /// <summary>
    /// The border links by slot of the zone they leave from, then by the polygon they leave from; null for a zone with none. A table is never
    /// changed once the world is made, and a world made from this one shares those of the zones the change did not reach.
    /// </summary>
    readonly Dictionary<int, NavLink[]>?[] _links;

    /// <summary>
    /// Each slot's mesh revision and the revision including its border links (<see cref="StampOf"/>).
    /// </summary>
    readonly (long Mesh, long Links)[] _stamps;

    /// <summary>
    /// A world of <paramref name="meshes"/> with their slots, links and stamps, made by <see cref="Empty"/> and the add and remove snapshots.
    /// </summary>
    NavWorld(ZoneNavMesh[] meshes, Dictionary<ZoneCoordinate, int> slots, Dictionary<int, NavLink[]>?[] links, (long Mesh, long Links)[] stamps)
    {
        _meshes = meshes;
        _slots = slots;
        _links = links;
        _stamps = stamps;
    }

    /// <summary>
    /// Backing flag for <see cref="PlansSquares"/>.
    /// </summary>
    volatile bool _plansSquares;

    /// <summary>
    /// Whether long searches over this world are planned by map square first (<see cref="SquarePlan"/>), and the goal's ground is followed through
    /// every zone (<see cref="NavFrontier.OfGoal"/>). Set by <see cref="NavmeshWalkability.PlansFinely"/>.
    /// </summary>
    internal bool PlansSquares { get => _plansSquares; set => _plansSquares = value; }

    /// <summary>
    /// Whether a map remembered weakly is this one. What only remembers which map it saw last holds it so: a replaced map keeps every mesh it had
    /// alive, the unloaded zones' too.
    /// </summary>
    internal static bool Is(WeakReference<NavWorld>? seen, NavWorld world) =>
        seen is not null && seen.TryGetTarget(out var known) && ReferenceEquals(known, world);

    /// <summary>
    /// Identity of this entire snapshot for road exit checks. Unlike a reference to the snapshot, a stamp keeps no unloaded meshes alive.
    /// Zero is reserved for a missing proof.
    /// </summary>
    internal long Stamp { get; } = NextStamp();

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
    /// The stamp of <paramref name="zone"/> as it is in this world, 0 when it is not loaded: a number no other state of any zone has, new
    /// whenever the zone or one of the four zones next to it is added, replaced or removed. While a zone's stamp holds, its mesh, the meshes
    /// next to it (or their absence) and the links between them are the same, whatever slots they have: all that a search reads while it
    /// expands the zone's polygons (<see cref="GateConnectionMemo"/>). With <paramref name="meshOnly"/>, changes to neighbours alone
    /// leave the stamp intact. Gate searches track the neighbours of reached border polygons separately in that case.
    /// </summary>
    internal long StampOf(ZoneCoordinate zone, bool meshOnly)
    {
        if (!_slots.TryGetValue(zone, out int slot)) return 0;

        return meshOnly ? _stamps[slot].Mesh : StampAt(slot);
    }

    /// <summary>
    /// The globally unique zone stamp by slot. Unloading another zone can renumber a slot without changing its stamp.
    /// </summary>
    internal long StampAt(int slot) => _stamps[slot].Links;

    /// <summary>
    /// A stamp never handed out before.
    /// </summary>
    static long NextStamp() => Interlocked.Increment(ref s_lastStamp);

    /// <summary>
    /// The mesh of <paramref name="zone"/>, or null when it is not loaded.
    /// </summary>
    public ZoneNavMesh? Find(ZoneCoordinate zone) => _slots.TryGetValue(zone, out var s) ? _meshes[s] : null;

    /// <summary>
    /// The links of a polygon across zone borders (empty for nearly all).
    /// </summary>
    public ReadOnlySpan<NavLink> LinksOf(NavRef p) =>
        (uint)p.Zone < (uint)_links.Length && _links[p.Zone] is { } table && table.TryGetValue(p.Polygon, out var l) ? l : [];

    /// <summary>
    /// A component id per zone slot. Every border link joins its two zones, even a narrow exit or one usable in only one direction.
    /// Different ids rule out a path. Equal ids still require a search because a zone can contain several disconnected surfaces.
    /// </summary>
    internal int[] LinkedComponents()
    {
        var parent = new int[ZoneCount];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;

        for (int slot = 0; slot < _links.Length; slot++)
        {
            if (_links[slot] is not { } table) continue;

            int root = LinkedRoot(parent, slot);
            foreach (var (_, links) in table)
            {
                foreach (var link in links)
                {
                    int other = link.To.Zone;
                    if (parent[other] != root) parent[LinkedRoot(parent, other)] = root;
                }
            }
        }

        for (int i = 0; i < parent.Length; i++) parent[i] = LinkedRoot(parent, i);
        return parent;
    }

    /// <summary>
    /// Follows a zone's links to its current representative, shortening the chain for subsequent border edges.
    /// </summary>
    static int LinkedRoot(int[] parent, int slot)
    {
        while (parent[slot] != slot)
        {
            parent[slot] = parent[parent[slot]];
            slot = parent[slot];
        }

        return slot;
    }

    /// <summary>
    /// A new world with <paramref name="mesh"/> added (or replacing the zone's), linked to its loaded neighbours where the borders' heights differ by
    /// at most <paramref name="maxStep"/> (<see cref="BorderStep"/>).
    /// </summary>
    public NavWorld With(ZoneNavMesh mesh, float maxStep = BorderStep)
    {
        var zone = new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ);
        bool replaced = _slots.TryGetValue(zone, out int slot);
        var meshes = replaced ? (ZoneNavMesh[])_meshes.Clone() : [.. _meshes, mesh];
        var slots = replaced ? _slots : new Dictionary<ZoneCoordinate, int>(_slots) { [zone] = meshes.Length - 1 };
        if (replaced) meshes[slot] = mesh; else slot = meshes.Length - 1;

        // Only the replaced zone's links and its neighbours' are made again, and they get new stamps; the other zones' tables and stamps carry
        // over.
        var links = new Dictionary<int, NavLink[]>?[meshes.Length];
        var stamps = new (long Mesh, long Links)[meshes.Length];
        Array.Copy(_links, links, _links.Length);
        Array.Copy(_stamps, stamps, _stamps.Length);
        var world = new NavWorld(meshes, slots, links, stamps);
        var neighbours = world.NeighbourSlots(zone);
        links[slot] = null;
        long stamp = NextStamp();
        stamps[slot] = (stamp, stamp);

        foreach (var (_, other) in neighbours)
        {
            links[other] = WithoutLinksTo(_links[other], slot);
            stamps[other].Links = NextStamp();
        }

        foreach (var ((dx, dz), other) in neighbours)
            world.LinkZones(slot, other, dx, dz, maxStep);

        return world;
    }

    /// <summary>
    /// The slots of the loaded neighbours of <paramref name="zone"/> with the direction (dx, dz) to each.
    /// </summary>
    List<((int Dx, int Dz) Side, int Slot)> NeighbourSlots(ZoneCoordinate zone)
    {
        var found = new List<((int, int), int)>();
        foreach (var (dx, dz) in ZoneKeptClosure.SideOffsets)
        {
            if (_slots.TryGetValue(new ZoneCoordinate(zone.X + dx, zone.Y + dz), out int other)) found.Add(((dx, dz), other));
        }

        return found;
    }

    /// <summary>
    /// A copy of a zone's link table without the links into zone slot <paramref name="slot"/> (null when none is left).
    /// </summary>
    static Dictionary<int, NavLink[]>? WithoutLinksTo(Dictionary<int, NavLink[]>? table, int slot)
    {
        if (table is null) return null;

        var copy = new Dictionary<int, NavLink[]>();
        foreach (var (polygon, value) in table)
        {
            var kept = value.Where(l => l.To.Zone != slot).ToArray();
            if (kept.Length > 0) copy[polygon] = kept;
        }

        return copy.Count > 0 ? copy : null;
    }

    /// <summary>
    /// A new world without the zone.
    /// </summary>
    public NavWorld Without(ZoneCoordinate zone) => Without([zone]);

    /// <summary>
    /// A new world without <paramref name="zones"/>, the same one that removing them one by one gives: the kept zones keep their order, so their
    /// slots close up, and the link tables are renumbered once for the whole batch, not once a zone.
    /// </summary>
    public NavWorld Without(IReadOnlyCollection<ZoneCoordinate> zones)
    {
        var remap = RemapWithout(zones, out int kept);
        if (kept == _meshes.Length) return this;

        var meshes = new ZoneNavMesh[kept];
        var slots = new Dictionary<ZoneCoordinate, int>(kept);
        var links = new Dictionary<int, NavLink[]>?[kept];
        var stamps = new (long Mesh, long Links)[kept];
        for (int old = 0; old < _meshes.Length; old++)
        {
            int slot = remap[old];
            if (slot < 0) continue;

            var mesh = _meshes[old];
            meshes[slot] = mesh;
            slots[new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ)] = slot;
            links[slot] = WithRemappedLinks(_links[old], remap);
            stamps[slot] = _stamps[old];
        }

        var world = new NavWorld(meshes, slots, links, stamps);
        world.StampNeighboursOf(zones.Where(_slots.ContainsKey));
        return world;
    }

    /// <summary>
    /// Gives the loaded zones next to each of <paramref name="removed"/> a new stamp: their links into it are gone. Only while the world is
    /// being made.
    /// </summary>
    void StampNeighboursOf(IEnumerable<ZoneCoordinate> removed)
    {
        foreach (var zone in removed)
        {
            foreach (var (_, neighbour) in NeighbourSlots(zone))
                _stamps[neighbour].Links = NextStamp();
        }
    }

    /// <summary>
    /// The new slot of each slot once <paramref name="zones"/> are gone, in the old order; -1 for a removed one. <paramref name="kept"/> is how
    /// many stay.
    /// </summary>
    int[] RemapWithout(IReadOnlyCollection<ZoneCoordinate> zones, out int kept)
    {
        var remap = new int[_meshes.Length];
        foreach (var zone in zones)
            if (_slots.TryGetValue(zone, out int removed)) remap[removed] = -1;

        kept = 0;
        for (int old = 0; old < remap.Length; old++)
            if (remap[old] == 0) remap[old] = kept++;

        return remap;
    }

    /// <summary>
    /// A copy of a zone's link table without the links into removed slots (<paramref name="remap"/> -1), the others' zone slots renumbered by
    /// <paramref name="remap"/> (null when none is left).
    /// </summary>
    static Dictionary<int, NavLink[]>? WithRemappedLinks(Dictionary<int, NavLink[]>? table, int[] remap)
    {
        if (table is null) return null;

        var copy = new Dictionary<int, NavLink[]>();
        foreach (var (polygon, value) in table)
        {
            var ls = value
                .Where(l => remap[l.To.Zone] >= 0)
                .Select(l => l with { To = new NavRef(remap[l.To.Zone], l.To.Polygon) })
                .ToArray();
            if (ls.Length > 0) copy[polygon] = ls;
        }

        return copy.Count > 0 ? copy : null;
    }

    /// <summary>
    /// Links the border edges of two adjacent zones where they overlap. (dx, dz) is the direction from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    void LinkZones(int a, int b, int dx, int dz, float maxStep)
    {
        var ma = _meshes[a];
        var mb = _meshes[b];
        var edgesA = ma.BorderEdges(dx, dz);
        var edgesB = mb.BorderEdges(-dx, -dz);
        bool alongX = dz != 0; // the shared border line runs along X when the zones are stacked in Z
        foreach (var ea in edgesA)
        {
            if (!ma.Kept[ea.Polygon]) continue;

            foreach (var eb in edgesB)
            {
                if (!mb.Kept[eb.Polygon] || !EdgesMeet(ma, ea, mb, eb, alongX, maxStep)) continue;

                Add(new NavRef(a, ea.Polygon), new NavLink(ea.Edge, new NavRef(b, eb.Polygon)));
                Add(new NavRef(b, eb.Polygon), new NavLink(eb.Edge, new NavRef(a, ea.Polygon)));
            }
        }
    }

    /// <summary>
    /// Whether border edge <paramref name="ea"/> of one zone and <paramref name="eb"/> of the zone next to it are linked: they overlap along the border
    /// line (X when <paramref name="alongX"/>) and their heights, or the surfaces behind them, differ by at most <paramref name="maxStep"/>. Also what
    /// the kept sets grow across a border by (<see cref="ZoneKeptClosure.GrowAcross"/>).
    /// </summary>
    internal static bool EdgesMeet(ZoneNavMesh ma, (int Polygon, int Edge) ea, ZoneNavMesh mb, (int Polygon, int Edge) eb, bool alongX,
        float maxStep = BorderStep)
    {
        var sa = Span(ma, ea, alongX);
        var sb = Span(mb, eb, alongX);
        return NavGeometry.SpansMeet(sa, sb, maxStep) || SurfacesMeet(ma, ea, mb, eb, sa, sb, alongX, maxStep);
    }

    /// <summary>
    /// Whether the surfaces of the two polygons behind border edges <paramref name="ea"/> and <paramref name="eb"/> (<see cref="ZoneNavMesh.HeightAt"/>)
    /// differ by no more than <paramref name="maxStep"/> at every cell of the edges' overlap where the edges themselves do not already meet. A long
    /// simplified edge runs straight in height from a stair's top to the floor far past its foot, so its own height is well off the floor beside it
    /// though both zones have the same stair and floor there (Flats Lagoon's deck stair on the border of 35.42 and 36.42, #408;
    /// docs/game/pathfinding.md "Zone borders").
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
            float edgeA = NavGeometry.Lerp(sa.From, sa.To, sa.YFrom, sa.YTo, t);
            float edgeB = NavGeometry.Lerp(sb.From, sb.To, sb.YFrom, sb.YTo, t);
            if (MathF.Abs(edgeA - edgeB) <= maxStep) continue;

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
        var table = _links[from.Zone] ??= [];
        var existing = table.TryGetValue(from.Polygon, out var l) ? l : [];
        table[from.Polygon] = [.. existing, link];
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
        bool found = TryFindPolygon(p, maxDistance, out polygon, skip, heightSlack);
        snapped = found ? ClosestPoint(_meshes[polygon.Zone], polygon.Polygon, p) : p;
        return found;
    }

    /// <summary>
    /// Finds the winning polygon in zone order. Reachability needs only its key, so snapping is left to callers that need the point.
    /// </summary>
    internal bool TryFindPolygon(Vector3 p, float maxDistance, out NavRef polygon, Func<NavRef, bool>? skip = null,
        float heightSlack = float.PositiveInfinity, bool skipDoors = false, bool in3D = false)
    {
        polygon = default;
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
                int poly = m.Nearest(p.X, p.Y, p.Z, maxDistance, out float d, null, heightSlack, slot, skip, skipDoors, in3D);
                if (poly < 0) continue;

                float y = in3D
                    ? m.HeightBeside(poly, p.X, p.Z, d)
                    : m.HeightAt(poly, Math.Clamp(p.X, m.BoundsMin.X, m.BoundsMax.X), Math.Clamp(p.Z, m.BoundsMin.Y, m.BoundsMax.Y));
                float score = in3D ? ZoneNavMesh.Distance3D(d, y - p.Y) : d * 4 + Math.Abs(y - p.Y);
                if (score >= bestScore) continue;

                bestScore = score;
                found = true;
                polygon = new NavRef(slot, poly);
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
    /// unless that one is more than a step (<see cref="NavQuery.GoalStep"/>) above or below the goal and a polygon on the goal's own floor (within
    /// <see cref="NavQuery.GoalFloorSlack"/>) lies nearer the goal in 3D, within <see cref="NavQuery.GoalFloorReach"/> on the XZ plane. The original
    /// takes the goal face as the closest point in 3D (docs/game/pathfinding.md, "Geometry and queries"), so a floor straight overhead loses to the
    /// goal's own floor beside it, as at a row of prisoner cages that cuts the ground floor's mesh under them (#1108), and a stair under a roof's edge
    /// loses to the roof (#4851). With none within <see cref="NavQuery.GoalSnap"/>, the nearest within <see cref="NavQuery.GoalFloorReach"/> (the
    /// original's goal box, 300 each way): a move order on ground the mesh leaves out (a steep slope, a rock) walks to its edge instead of being
    /// dropped (#1421).
    /// </summary>
    public bool TryFindGoalPolygon(Vector3 goal, out NavRef polygon, out Vector3 snapped)
    {
        if (!TryFindPolygon(goal, NavQuery.GoalSnap, out polygon, out snapped)
                && !TryFindPolygon(goal, NavQuery.GoalFloorReach, out polygon, out snapped, heightSlack: NavQuery.GoalFloorReach))
            return false;

        var found = PointOn(polygon, goal);
        if (MathF.Abs(found.Y - goal.Y) <= NavQuery.GoalStep) return true;

        // On another floor or a stair: a polygon on the goal's own floor wins while it is nearer the goal than that one.
        float other = Vector3.Distance(found, goal);
        float reach = MathF.Min(other, NavQuery.GoalFloorReach);
        if (!TryFindPolygon(goal, reach, out var own, heightSlack: NavQuery.GoalFloorSlack, in3D: true)) return true;

        var ownPoint = PointOn(own, goal);
        if (Vector3.Distance(ownPoint, goal) < other) (polygon, snapped) = (own, ownPoint);

        return true;
    }

    /// <summary>
    /// The point of the polygon (seen from above) nearest to p, beside it at the edge's own height (<see cref="ZoneNavMesh.HeightBeside"/>).
    /// </summary>
    Vector3 PointOn(NavRef polygon, Vector3 p)
    {
        var m = _meshes[polygon.Zone];
        return m.Contains(polygon.Polygon, p.X, p.Z)
            ? new Vector3(p.X, m.HeightAt(polygon.Polygon, p.X, p.Z), p.Z)
            : OutlinePoint(m, polygon.Polygon, p);
    }

    /// <summary>
    /// The point of the polygon (seen from above) nearest to p, with the polygon's height there.
    /// </summary>
    public static Vector3 ClosestPoint(ZoneNavMesh m, int polygon, Vector3 p)
    {
        var at = m.Contains(polygon, p.X, p.Z) ? p : OutlinePoint(m, polygon, p);
        return new Vector3(at.X, m.HeightAt(polygon, at.X, at.Z), at.Z);
    }

    /// <summary>
    /// The point of the polygon's edges (seen from above) nearest to <paramref name="p"/>, at the edge's own height, straight between its corners.
    /// <see cref="ZoneNavMesh.HeightAt"/> on an edge also weighs the samples past it, which hold the surface beside the polygon.
    /// </summary>
    internal static Vector3 OutlinePoint(ZoneNavMesh m, int polygon, Vector3 p)
    {
        var poly = m.Polygons[polygon];
        var nearest = p;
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
            if (d >= best) continue;

            best = d;
            nearest = new Vector3(cx, a.Y + t * (b.Y - a.Y), cz);
        }

        return nearest;
    }

    #endregion
}
