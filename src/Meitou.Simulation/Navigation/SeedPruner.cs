using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The original generator keeps only the regions within 4 units of a seed point (regionPruningSettings, minRegionArea 1e8 makes every region "too
/// small" otherwise), and the largest region when none qualifies. This is that pass over the polygon graph: roofs, closed yards and cliff tops
/// without a seed are dropped (docs/game/pathfinding.md, Generator "Seeds" and `regionPruningSettings`).
/// </summary>
internal static class SeedPruner
{
    /// <summary>
    /// How far above a destroyed interior's lowest polygon a region may start and still be its ground floor (engine choice: well under a storey, 60+
    /// in the Hub's houses; docs/game/pathfinding.md "Destroyed interiors").
    /// </summary>
    public const float DestroyedFloorBand = 40;

    /// <summary>
    /// How far (units) a border edge's middle may be from the ground (the terrain, or the water's height over it) to count as ground level
    /// (engine choice).
    /// </summary>
    public const float BorderGroundSlack = 30;

    /// <summary>
    /// The narrowest portal (units) the kept set spreads through between exterior polygons (engine choice; docs/game/pathfinding.md "Narrow
    /// portals"). The original joins faces only over shared edges, so two walkable terrain triangles touching at a corner stay apart; Recast's cells
    /// join them by a neck a cell or two wide, and the region behind it stayed kept though no walker fits through. An edge in a line of portals is as
    /// wide as the line (<see cref="NavPortalRun"/>). Links (tile seams, inner seams, door joins) and interior edges are not tested.
    /// </summary>
    public const float MinPortalWidth = 9;

    /// <summary>
    /// The narrowest opening on a building's floor the kept set spreads through: a radius-4 walker's own width (engine choice). A floor's
    /// triangles share their edges, so the original joins them at any width; under this no walker fits through. A flight of stairs 11 wide comes
    /// out 8 to 10 wide, by its angle to the cells.
    /// </summary>
    const float WalkerWidth = 8;

    /// <summary>
    /// Marks the polygons not connected to any seed as not kept. Returns how many seeds found a polygon.
    /// </summary>
    public static int Prune(ZoneNavMesh mesh, ZoneGeometry g, NavBuildSettings s)
    {
        int n = mesh.PolygonCount;
        if (n == 0) return 0;

        var keep = new bool[n];
        var queue = new Queue<int>();

        // An interior's own pruning does not test portal widths: its doorways and stairs are joined whole (CarryKeep; docs/game/pathfinding.md
        // "Narrow portals").
        int tested = g.InteriorOf is null ? int.MaxValue : 0;
        if (g.InteriorOf is null) mesh.FloorRows = FindFloorRows(mesh, g, s);

        int matched = MatchSeeds(mesh, g, s, keep, queue);
        if (matched == 0 && g.NodeSeeds.Count > 0) matched = Match(mesh, g.NodeSeeds, s, s.SeedHeightSlack, s.SeedHeightSlack, keep, queue);

        // Regions reaching the zone's border at ground level are kept when the zone is published, toward the sides whose neighbour is not loaded
        // (ExtendBorder), and from the neighbours' kept polygons when it is (ZoneKeptClosure): the cached pruning is the zone's own.
        if (g.InteriorDestroyed) return PruneDestroyed(mesh, keep, queue, matched, tested);

        if (matched == 0 && g.ClippedAtBorder)
        {
            // Part of an interior whose doors are across a zone border: the neighbour's kept border edges reach it (ZoneKeptClosure).
            for (int p = 0; p < n; p++)
                mesh.Kept[p] = false;

            return 0;
        }

        if (matched == 0)
        {
            KeepLargestRegion(mesh, keep, tested);
            return 0;
        }

        Spread(mesh, keep, queue, tested);
        for (int p = 0; p < n; p++)
            mesh.Kept[p] = keep[p];

        return matched;
    }

    /// <summary>
    /// The pruning of a destroyed building's interior: the regions its seed reaches (the original's ray onto its floor,
    /// ZoneGeometryGatherer.OriginRaySeed), and its ground floor, every region starting within <see cref="DestroyedFloorBand"/> of the lowest polygon
    /// (engine choice: our mesh can split a ruin's floor that the original keeps whole, the Hub L-House 4645-). Its largest region can be an upper
    /// floor or wall tops under a roof whose intact collision stays.
    /// </summary>
    static int PruneDestroyed(ZoneNavMesh mesh, bool[] keep, Queue<int> queue, int matched, int tested)
    {
        int n = mesh.PolygonCount;
        if (matched > 0) Spread(mesh, keep, queue, tested);

        var component = Components(mesh, tested);
        var bottom = new Dictionary<int, float>();
        for (int p = 0; p < n; p++)
        {
            float y = mesh.Polygons[p].Min(v => mesh.Vertices[v].Y);
            bottom[component[p]] = bottom.TryGetValue(component[p], out float b) ? MathF.Min(b, y) : y;
        }

        float floor = bottom.Values.Min();
        for (int p = 0; p < n; p++)
            mesh.Kept[p] = keep[p] || bottom[component[p]] <= floor + DestroyedFloorBand;

        return matched;
    }

    /// <summary>
    /// Keeps the largest region when no seed matched ("All regions are below the area threshold and too far from a seed point. Keeping the
    /// largest region.").
    /// </summary>
    static void KeepLargestRegion(ZoneNavMesh mesh, bool[] keep, int tested)
    {
        var component = Components(mesh, tested);
        int best = component.GroupBy(c => c).OrderByDescending(c => c.Count()).First().Key;
        for (int p = 0; p < component.Length; p++)
        {
            if (component[p] == best) keep[p] = true;
        }

        for (int p = 0; p < keep.Length; p++)
            mesh.Kept[p] = keep[p];
    }

    /// <summary>
    /// Also marks in <paramref name="keep"/> the regions that <paramref name="seeds"/> (where walkers stand) reach within
    /// <see cref="NavBuildSettings.SeedDistance"/> in plan and in height (the original's minDistanceToSeedPoints 0.4 Havok), without the authored seeds'
    /// height slack: a standing walker claims no balustrade or parapet beside or above it (#1891). True when a polygon was added.
    /// </summary>
    public static bool ExtendAcross(ZoneNavMesh mesh, bool[] keep, IReadOnlyList<Vector3> seeds, NavBuildSettings s)
    {
        if (mesh.PolygonCount == 0 || seeds.Count == 0) return false;

        var queue = new Queue<int>();
        var ix = mesh.Index;
        foreach (var seed in seeds)
            MatchWithin(mesh, ix, seed, s.SeedDistance, s.SeedDistance, s.SeedDistance, keep, queue);

        return SpreadKept(mesh, keep, queue);
    }

    /// <summary>
    /// Keeps what the polygons just marked in <paramref name="keep"/> and queued reach, as a published zone's kept set grows; false when none was.
    /// </summary>
    internal static bool SpreadKept(ZoneNavMesh mesh, bool[] keep, Queue<int> queue)
    {
        if (queue.Count == 0) return false;

        Spread(mesh, keep, queue, mesh.InteriorStart);
        return true;
    }

    /// <summary>
    /// Marks in <paramref name="keep"/> the regions with an open edge on the zone's border line toward (<paramref name="dx"/>, <paramref name="dz"/>)
    /// at ground level (the terrain, or the water's height over it, within <see cref="BorderGroundSlack"/>): the stand-in for the neighbour's seeds
    /// while that zone is not loaded. The original seeds each zone from its built neighbours' open border edges and ships every tile built, so a
    /// region that goes on into the next zone is kept wherever its seed is; pruned by its own seeds alone, a zone with few of them (Fog Islands
    /// 14.26: 1) kept 3 % of the original's area. Roofs and walkways crossing the border stay pruned, and so, once the neighbour is loaded and
    /// reaches nothing there, does ground enclosed by a building that straddles the line (World's End's Ancient Citadel, issue #144;
    /// docs/game/pathfinding.md, "Zone borders"). True when a polygon was added.
    /// </summary>
    public static bool ExtendBorder(ZoneNavMesh mesh, bool[] keep, int dx, int dz)
    {
        if (mesh.Terrain is not { } terrain) return false;

        var queue = new Queue<int>();
        foreach (var (p, k) in mesh.BorderEdges(dx, dz, skipLinked: false, all: true))
        {
            if (keep[p]) continue;

            var poly = mesh.Polygons[p];
            var mid = (mesh.Vertices[poly[k]] + mesh.Vertices[poly[(k + 1) % poly.Length]]) / 2;
            if (!terrain.TryHeightAt(mid.X, mid.Z, out float ground)) continue;

            if (MathF.Abs(mid.Y - MathF.Max(ground, WorldWater.Height)) > BorderGroundSlack) continue;

            keep[p] = true;
            queue.Enqueue(p);
        }

        return SpreadKept(mesh, keep, queue);
    }

    /// <summary>
    /// Marks the polygons the gather's seeds claim, within <see cref="NavBuildSettings.SeedHeightSlack"/> of their height; one standing on a surface
    /// (<see cref="ZoneGeometry.SurfaceSeeds"/>) only within the seed distance below it, as the original's 3D test (minDistanceToSeedPoints 0.4
    /// Havok), since what lies further under the surface it was dropped onto is another layer, while our mesh's top surfaces can sit above the floor.
    /// Observed (#1582, zone 24.18): a door seed on a walkway at 120 claimed the water layer 15..20 under it, enclosed by the walkway's base and
    /// joined to nothing, which the original's tile has not; at 45.33 Old Storm House 606-rebirth-INGAME the seed on its stair foot (907) keeps the
    /// stair's top beside the door only by claiming it (6 above at the seed, behind an 8.9 portal).
    /// </summary>
    static int MatchSeeds(ZoneNavMesh mesh, ZoneGeometry g, NavBuildSettings s, bool[] keep, Queue<int> queue)
    {
        var surface = g.Seeds.Take(g.SurfaceSeeds).ToList();
        var authored = g.Seeds.Skip(g.SurfaceSeeds).ToList();
        int onSurface = Match(mesh, surface, s, s.SeedDistance, s.SeedHeightSlack, keep, queue);
        return onSurface + Match(mesh, authored, s, s.SeedHeightSlack, s.SeedHeightSlack, keep, queue);
    }

    /// <summary>
    /// Marks the polygons each seed claims from <paramref name="below"/> under its height to <paramref name="above"/> over it (queued when newly
    /// kept). Returns how many seeds found a polygon, kept already or not.
    /// </summary>
    static int Match(ZoneNavMesh mesh, IReadOnlyList<Vector3> seeds, NavBuildSettings s, float below, float above, bool[] keep, Queue<int> queue)
    {
        // The mesh's own point index (independent of which polygons are kept).
        var ix = mesh.Index;
        int matched = 0;
        foreach (var seed in seeds)
        {
            bool found = false;

            // Engine choice: a seed that finds nothing within the slack is retried with three times the slack (a seed's Y is where it was authored).
            foreach (float k in new[] { 1f, 3f })
            {
                found = MatchWithin(mesh, ix, seed, s.SeedDistance, k * below, k * above, keep, queue) || found;
                if (found) break;
            }

            if (found) matched++;
        }

        return matched;
    }

    /// <summary>
    /// Marks the polygons whose point nearest a seed lies within <paramref name="reach"/> of it in plan and from <paramref name="below"/> under its
    /// height to <paramref name="above"/> over it; true when it finds one (kept already or not).
    /// </summary>
    static bool MatchWithin(ZoneNavMesh mesh, ZoneNavMesh.PointIndex ix, Vector3 seed, float reach, float below, float above, bool[] keep,
        Queue<int> queue)
    {
        bool found = false;
        int cx0 = ix.Col(seed.X - reach - mesh.BoundsMin.X);
        int cx1 = ix.Col(seed.X + reach - mesh.BoundsMin.X);
        int cz0 = ix.Row(seed.Z - reach - mesh.BoundsMin.Y);
        int cz1 = ix.Row(seed.Z + reach - mesh.BoundsMin.Y);
        for (int z = cz0; z <= cz1; z++)
        {
            for (int x = cx0; x <= cx1; x++)
            {
                foreach (int p in ix.CellAt(z * ix.Columns + x))
                {
                    if (keep[p])
                    {
                        found = true;
                        continue;
                    }

                    if (seed.X < ix.Min[p].X - reach || seed.X > ix.Max[p].X + reach || seed.Z < ix.Min[p].Y - reach || seed.Z > ix.Max[p].Y + reach)
                        continue;

                    if (mesh.DistanceXz(p, seed.X, seed.Z) > reach) continue;

                    // Beside the polygon, its edge's own height: its height samples hold what lies beside it (a roof along a slanted parapet, #3279).
                    float y = mesh.Contains(p, seed.X, seed.Z) ? mesh.HeightAt(p, seed.X, seed.Z) : NavWorld.OutlinePoint(mesh, p, seed).Y;
                    if (y - seed.Y > above || seed.Y - y > below) continue;

                    keep[p] = true;
                    queue.Enqueue(p);
                    found = true;
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Whether the edge from <paramref name="a"/> to <paramref name="b"/> is shorter in plan than <see cref="MinPortalWidth"/>.
    /// </summary>
    static bool Short(Vector3 a, Vector3 b)
    {
        float dx = b.X - a.X;
        float dz = b.Z - a.Z;
        return dx * dx + dz * dz < MinPortalWidth * MinPortalWidth;
    }

    /// <summary>
    /// Whether polygon <paramref name="p"/>'s edge <paramref name="k"/> is a narrow portal: shorter in plan than <see cref="MinPortalWidth"/>,
    /// and the opening it is part of narrower too (<see cref="NavPortalRun"/>: one opening can be several edges in a line).
    /// </summary>
    internal static bool Narrow(IReadOnlyList<Vector3> vertices, IReadOnlyList<int[]> polygons, IReadOnlyList<int[]> neighbours, int p, int k)
    {
        var poly = polygons[p];
        if (!Short(vertices[poly[k]], vertices[poly[(k + 1) % poly.Length]])) return false;

        return new NavPortalRun(vertices, polygons, neighbours).Width(p, k, MinPortalWidth) < MinPortalWidth;
    }

    /// <summary>
    /// Whether polygon <paramref name="p"/>'s edge <paramref name="k"/> stops a spread: a narrow portal of the first <paramref name="tested"/>
    /// polygons (the exterior's) that is not part of an opening on a building's floor (<see cref="ZoneNavMesh.FloorRows"/>).
    /// </summary>
    static bool Narrow(ZoneNavMesh mesh, int p, int k, int tested) =>
        p < tested && Narrow(mesh.Vertices, mesh.Polygons, mesh.Neighbours, p, k) && mesh.FloorRows?.Contains((p, k)) != true;

    /// <summary>
    /// The narrow portals of the exterior <paramref name="mesh"/> on building floors whose opening is <see cref="WalkerWidth"/> wide, a bent row of
    /// portals counting as one (<see cref="NavPortalRun.RowWidth"/>); null for none.
    /// </summary>
    static HashSet<(int Polygon, int Edge)>? FindFloorRows(ZoneNavMesh mesh, ZoneGeometry g, NavBuildSettings s)
    {
        if (BuildingFloors(g) is not { } floors) return null;

        var rows = new HashSet<(int Polygon, int Edge)>();
        var run = new NavPortalRun(mesh.Vertices, mesh.Polygons, mesh.Neighbours);
        for (int p = 0; p < mesh.PolygonCount; p++)
        {
            for (int k = 0; k < mesh.Neighbours[p].Length; k++)
            {
                if (mesh.Neighbours[p][k] < 0 || !Narrow(mesh.Vertices, mesh.Polygons, mesh.Neighbours, p, k)) continue;

                if (run.RowWidth(p, k, WalkerWidth, floors, s.MaxClimb) >= WalkerWidth) rows.Add((p, k));
            }
        }

        return rows.Count > 0 ? rows : null;
    }

    /// <summary>
    /// The walkable triangles of the exterior's floor-0 and floor-1 building parts (<see cref="ZoneGeometry.FloorRanges"/>); null for none.
    /// </summary>
    static NavSurfaces? BuildingFloors(ZoneGeometry g)
    {
        var corners = new List<Vector3>();
        foreach (var (first, last) in g.FloorRanges)
        {
            for (int t = first; t < last; t++)
            {
                if (g.Areas[t] == NavArea.Null) continue;

                for (int i = 0; i < 3; i++)
                {
                    int v = g.Indices[t * 3 + i] * 3;
                    corners.Add(new(g.Vertices[v], g.Vertices[v + 1], g.Vertices[v + 2]));
                }
            }
        }

        return corners.Count > 0 ? new NavSurfaces([.. corners]) : null;
    }

    /// <summary>
    /// The polygons behind <paramref name="p"/>'s edges wide enough to pass, then across its links.
    /// </summary>
    static IEnumerable<int> PassableNeighbours(ZoneNavMesh mesh, int p, int tested)
    {
        var nb = mesh.Neighbours[p];
        for (int k = 0; k < nb.Length; k++)
        {
            if (nb[k] >= 0 && !Narrow(mesh, p, k, tested)) yield return nb[k];
        }

        var links = mesh.Links is { } all && all[p] is { } own ? own : [];
        for (int i = 1; i < links.Length; i += 2)
            yield return links[i];
    }

    /// <summary>
    /// Keeps what the queued polygons reach, not through the narrow portals of the first <paramref name="tested"/>.
    /// </summary>
    static void Spread(ZoneNavMesh mesh, bool[] keep, Queue<int> queue, int tested)
    {
        while (queue.Count > 0)
        {
            foreach (int q in PassableNeighbours(mesh, queue.Dequeue(), tested))
            {
                if (keep[q]) continue;

                keep[q] = true;
                queue.Enqueue(q);
            }
        }
    }

    /// <summary>
    /// Connected-region labels per polygon, regions split at narrow portals as <see cref="Spread"/> splits them.
    /// </summary>
    static int[] Components(ZoneNavMesh mesh, int tested)
    {
        var id = new int[mesh.PolygonCount];
        Array.Fill(id, -1);
        int next = 0;
        var stack = new Stack<int>();
        for (int p = 0; p < id.Length; p++)
        {
            if (id[p] >= 0) continue;

            id[p] = next;
            stack.Push(p);
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                foreach (int q in PassableNeighbours(mesh, c, tested))
                {
                    if (id[q] >= 0) continue;

                    id[q] = next;
                    stack.Push(q);
                }
            }

            next++;
        }

        return id;
    }
}
