using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Where ground of the loaded navmesh goes on into a zone that is not loaded: an unlinked edge of one of its polygons on a zone's border line whose
/// neighbour across it is not loaded. A goal the loaded zones do not reach is proven unreachable only when the walker's ground or the goal's is
/// closed inside them; ground open to such a zone may meet the other through it (<see cref="NavmeshWalkability.FindPath(System.Numerics.Vector3,
/// System.Numerics.Vector3, NavAgent)"/>).
/// </summary>
public static class NavFrontier
{
    /// <summary>
    /// Reused only within synchronous goal queries on this thread. Callers keep the open sides, never the visited set.
    /// </summary>
    [ThreadStatic]
    static HashSet<int>? s_reached;

    /// <summary>
    /// Pending polygons of this thread's goal flood.
    /// </summary>
    [ThreadStatic]
    static Queue<int>? s_queue;

    /// <summary>
    /// The four sides of a zone, as (dx, dz) steps to the neighbour across each.
    /// </summary>
    static readonly (int Dx, int Dz)[] Sides = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>
    /// The zones not loaded that the polygons of <paramref name="ground"/> (<see cref="NavRef.Key"/>s, ascending) border.
    /// </summary>
    public static HashSet<ZoneCoordinate> OfGround(NavWorld w, long[] ground)
    {
        var open = new HashSet<ZoneCoordinate>();
        foreach (var zone in w.Zones)
        {
            if (!w.TryGetSlot(zone, out int slot)) continue;

            long slotKey = (long)slot << 32;
            AddOpenSides(w, zone, w.Mesh(slot), p => Array.BinarySearch(ground, slotKey | (uint)p) >= 0, open);
        }

        return open;
    }

    /// <summary>
    /// The zones not loaded that the polygons of <paramref name="ground"/> (sorted <see cref="NavKeyRange"/> runs) border.
    /// </summary>
    internal static HashSet<ZoneCoordinate> OfGround(NavWorld w, NavKeyRange[] ground)
    {
        var open = new HashSet<ZoneCoordinate>();
        foreach (var zone in w.Zones)
        {
            if (!w.TryGetSlot(zone, out int slot)) continue;

            long slotKey = (long)slot << 32;
            AddOpenSides(w, zone, w.Mesh(slot), p => NavKeyRange.Contains(ground, slotKey | (uint)p), open);
        }

        return open;
    }

    /// <summary>
    /// The zones not loaded that the goal polygon's ground within its own zone (the kept polygons its edges and links lead to) borders.
    /// </summary>
    public static HashSet<ZoneCoordinate> OfGoal(NavWorld w, NavRef goal)
    {
        var open = new HashSet<ZoneCoordinate>();
        foreach (var zone in w.Zones)
        {
            if (!w.TryGetSlot(zone, out int slot) || slot != goal.Zone) continue;

            var mesh = w.Mesh(slot);
            var reached = Flood(mesh, goal.Polygon);
            AddOpenSides(w, zone, mesh, reached.Contains, open);
        }

        return open;
    }

    /// <summary>
    /// Whether the ground <paramref name="start"/> lies on goes on into a zone that is not loaded: its kept walkable polygons, followed through their
    /// edges, their links and the links across the loaded zones' borders (water and doors too, whatever a door's state), reach an unlinked edge on a
    /// border line whose neighbour is not loaded. False on ground closed inside the loaded zones, which no way leaves: a pocket among rock arches
    /// (the original's tiles have them too) or a roof. <paramref name="known"/> holds the answer for every polygon walked
    /// (by <see cref="NavRef.Key"/>, valid for <paramref name="w"/> only), so a search asking about many polygons walks each piece of ground once;
    /// the walk goes towards the nearest zone that is not loaded first and stops at the first open edge.
    /// </summary>
    internal static bool LeadsOut(NavWorld w, NavRef start, Dictionary<long, bool> known)
    {
        if (known.TryGetValue(start.Key, out bool answer)) return answer;

        var ahead = new PriorityQueue<NavRef, float>();
        ahead.Enqueue(start, 0);
        var seen = new HashSet<long> { start.Key };
        var goal = NearestOpenZone(w, w.Mesh(start.Zone));
        bool leads = false;
        while (!leads && ahead.TryDequeue(out var at, out _))
        {
            var mesh = w.Mesh(at.Zone);
            leads = (known.TryGetValue(at.Key, out bool was) && was) || OpensOut(w, mesh, at.Polygon);
            var edges = mesh.EdgesOf(at.Polygon);
            while (edges.Next(out _, out int q)) Walk(ahead, seen, goal, mesh, new NavRef(at.Zone, q));

            foreach (var link in w.LinksOf(at))
                Walk(ahead, seen, goal, w.Mesh(link.To.Zone), link.To);
        }

        foreach (long at in seen) known[at] = leads;
        return leads;
    }

    /// <summary>
    /// The centre of a zone that is not loaded, of those nearest to the zone of <paramref name="from"/> (in whole zones).
    /// </summary>
    static Vector2 NearestOpenZone(NavWorld w, ZoneNavMesh from)
    {
        for (int ring = 1; ; ring++)
        {
            for (int dz = -ring; dz <= ring; dz++)
            {
                int step = Math.Abs(dz) == ring ? 1 : 2 * ring;
                for (int dx = -ring; dx <= ring; dx += step)
                {
                    var zone = new ZoneCoordinate(from.ZoneX + dx, from.ZoneZ + dz);
                    if (!w.Contains(zone)) return (from.BoundsMin + from.BoundsMax) / 2 + new Vector2(dx, dz) * (from.BoundsMax - from.BoundsMin);
                }
            }
        }
    }

    /// <summary>
    /// Queues <paramref name="to"/> for <see cref="LeadsOut"/>, the nearest to <paramref name="goal"/> first, when it is kept, walkable (no
    /// <see cref="NavArea.Null"/> ground: paths never cross it) and not yet seen.
    /// </summary>
    static void Walk(PriorityQueue<NavRef, float> ahead, HashSet<long> seen, Vector2 goal, ZoneNavMesh mesh, NavRef to)
    {
        if (!mesh.Kept[to.Polygon] || !NavArea.IsWalkable(mesh.Areas[to.Polygon]) || !seen.Add(to.Key)) return;

        var centre = mesh.Centre(to.Polygon);
        ahead.Enqueue(to, Vector2.DistanceSquared(new Vector2(centre.X, centre.Z), goal));
    }

    /// <summary>
    /// Whether an unlinked edge of <paramref name="polygon"/> lies on a border line of its zone whose neighbour is not loaded.
    /// </summary>
    static bool OpensOut(NavWorld w, ZoneNavMesh mesh, int polygon)
    {
        var nb = mesh.Neighbours[polygon];
        for (int k = 0; k < nb.Length; k++)
        {
            if (nb[k] >= 0 || mesh.HasLink(polygon, k)) continue;

            foreach (var (dx, dz) in Sides)
            {
                if (mesh.OnBorderLine(polygon, k, dx, dz) && !w.Contains(new ZoneCoordinate(mesh.ZoneX + dx, mesh.ZoneZ + dz))) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The kept polygons of <paramref name="mesh"/> that <paramref name="start"/> reaches through its edges and links.
    /// </summary>
    static HashSet<int> Flood(ZoneNavMesh mesh, int start)
    {
        var reached = s_reached ??= [];
        reached.Clear();
        reached.Add(start);

        var queue = s_queue ??= new Queue<int>();
        queue.Clear();
        queue.Enqueue(start);
        while (queue.TryDequeue(out int p))
        {
            var edges = mesh.EdgesOf(p);
            while (edges.Next(out _, out int q))
            {
                if (mesh.Kept[q] && reached.Add(q)) queue.Enqueue(q);
            }
        }

        return reached;
    }

    /// <summary>
    /// Adds to <paramref name="open"/> each neighbour of <paramref name="zone"/> that is not loaded and that a polygon <paramref name="inGround"/>
    /// holds has an unlinked edge on the border line to.
    /// </summary>
    static void AddOpenSides(NavWorld w, ZoneCoordinate zone, ZoneNavMesh mesh, Func<int, bool> inGround, HashSet<ZoneCoordinate> open)
    {
        foreach (var (dx, dz) in Sides)
        {
            var next = new ZoneCoordinate(zone.X + dx, zone.Y + dz);
            if (w.Contains(next) || open.Contains(next)) continue;

            foreach (var (polygon, _) in mesh.BorderEdges(dx, dz, skipLinked: true))
            {
                if (!inGround(polygon)) continue;

                open.Add(next);
                break;
            }
        }
    }
}
