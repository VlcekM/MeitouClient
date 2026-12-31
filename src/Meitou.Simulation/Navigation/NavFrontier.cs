using System.Numerics;
using Meitou.Data.World;
using Meitou.Threading;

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
    /// The four sides of a zone, as (dx, dz) steps to the neighbour across each.
    /// </summary>
    static readonly (int Dx, int Dz)[] Sides = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>
    /// The zones not loaded that the polygons of <paramref name="ground"/> (<see cref="NavRef.Key"/>s, ascending) border.
    /// </summary>
    public static HashSet<ZoneCoordinate> OfGround(NavWorld w, long[] ground)
    {
        var open = new HashSet<ZoneCoordinate>();
        VisitGround(w, ground, static key => key, static (keys, p) => Array.BinarySearch(keys, p.Key) >= 0, open);

        return open;
    }

    /// <summary>
    /// The zones not loaded that the polygons of <paramref name="ground"/> (sorted <see cref="NavKeyRange"/> runs) border.
    /// </summary>
    internal static HashSet<ZoneCoordinate> OfGround(NavWorld w, NavKeyRange[] ground)
    {
        var open = new HashSet<ZoneCoordinate>();
        VisitGround(w, ground, open);

        return open;
    }

    /// <summary>
    /// Whether a polygon in <paramref name="ground"/> borders an unloaded zone inside the world grid.
    /// </summary>
    internal static bool BordersUnloadedZone(NavWorld w, NavKeyRange[] ground) => VisitGround(w, ground, open: null);

    /// <summary>
    /// Visits the frontier of sorted runs. No run spans slots because polygon indices fit in the low 31 bits of a key.
    /// </summary>
    static bool VisitGround(NavWorld w, NavKeyRange[] ground, HashSet<ZoneCoordinate>? open) =>
        VisitGround(w, ground, static run => run.Start, static (runs, p) => NavKeyRange.Contains(runs, p.Key), open);

    /// <summary>
    /// Visits only the slots in the sorted keys or runs, in the same order as <see cref="NavWorld.Zones"/>. Stops at the first open side
    /// inside the grid when no set was requested.
    /// </summary>
    static bool VisitGround<T>(NavWorld w, T[] ground, Func<T, long> firstKey, Func<T[], NavRef, bool> contains, HashSet<ZoneCoordinate>? open)
    {
        int last = -1;
        foreach (var run in ground)
        {
            int slot = (int)(firstKey(run) >> 32);
            if (slot == last || (uint)slot >= (uint)w.ZoneCount) continue;

            last = slot;
            if (VisitSides(w, slot, ground, contains, open)) return true;
        }

        return false;
    }

    /// <summary>
    /// The zones not loaded that the goal polygon's ground within its own zone (the kept polygons its edges and links lead to) borders.
    /// </summary>
    public static HashSet<ZoneCoordinate> OfGoal(NavWorld w, NavRef goal)
    {
        var open = new HashSet<ZoneCoordinate>();
        if ((uint)goal.Zone >= (uint)w.ZoneCount) return open;

        // Through every loaded zone the goal's ground goes on into, not its own alone, where long searches are planned.
        var flood = s_flood ??= new GoalFlood();
        // The same ground as the last time, on the same map: the answer is the same for every goal on it.
        if (flood.World is { } last && last.TryGetTarget(out var before) && ReferenceEquals(before, w) && flood.Has(goal)) return [.. flood.Answer];
        flood.World = null;
        flood.Begin(w.ZoneCount);
        Add(w.Mesh(goal.Zone), goal);
        int looked = 0;
        while (flood.Ahead.TryDequeue(out var at))
        {
            SafePoint.Every(++looked);
            var mesh = w.Mesh(at.Zone);
            var edges = mesh.EdgesOf(at.Polygon);
            while (edges.Next(out _, out int q)) Add(mesh, new NavRef(at.Zone, q));
            if (w.PlansSquares) foreach (var link in w.LinksOf(at)) Add(w.Mesh(link.To.Zone), link.To);
        }

        foreach (int zone in flood.Zones) VisitSides(w, zone, flood, static (f, p) => f.Has(p), open);
        if (flood.Has(goal)) (flood.World, flood.Answer) = (new(w), [.. open]);
        return open;

        void Add(ZoneNavMesh mesh, NavRef to)
        {
            if (mesh.Kept[to.Polygon] && flood.Mark(to, mesh.Polygons.Length)) flood.Ahead.Enqueue(to);
        }
    }

    /// <summary>
    /// This thread's flood of a goal's ground, kept between searches.
    /// </summary>
    [ThreadStatic]
    static GoalFlood? s_flood;

    /// <summary>
    /// The polygons a flood has come to: a stamp for each of a zone's.
    /// </summary>
    sealed class GoalFlood
    {
        int[]?[] _stamps = [];
        int _stamp;
        public int Marked;

        /// <summary>
        /// The map it went over and the zones it found, kept for the next goal on the same ground.
        /// </summary>
        public WeakReference<NavWorld>? World { get; set; }
        public ZoneCoordinate[] Answer { get; set; } = [];

        /// <summary>
        /// The polygons to go on from.
        /// </summary>
        public Queue<NavRef> Ahead { get; } = new();

        /// <summary>
        /// The slots of the zones it has come to.
        /// </summary>
        public List<int> Zones { get; } = [];

        public void Begin(int zones)
        {
            Marked = 0;
            Ahead.Clear();
            Zones.Clear();
            if (_stamps.Length < zones) Array.Resize(ref _stamps, zones);
            if (_stamp++ < int.MaxValue - 1) return;

            Array.Clear(_stamps);
            _stamp = 1;
        }

        public bool Has(NavRef p) => _stamps[p.Zone] is { } of && p.Polygon < of.Length && of[p.Polygon] == _stamp;

        /// <summary>
        /// Marks a polygon of a zone with <paramref name="polygons"/> of them; false: it was already.
        /// </summary>
        public bool Mark(NavRef p, int polygons)
        {
            if (Has(p)) return false;

            ref var of = ref _stamps[p.Zone];
            if (of is null || of.Length < polygons) Array.Resize(ref of, polygons);
            if ((Zones.Count == 0 || Zones[^1] != p.Zone) && !Zones.Contains(p.Zone)) Zones.Add(p.Zone);
            of[p.Polygon] = _stamp;
            Marked++;
            return true;
        }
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
        int looked = 0;
        while (!leads && ahead.TryDequeue(out var at, out _))
        {
            SafePoint.Every(++looked);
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
    /// Adds every unloaded neighbour bordering the ground in this slot to <paramref name="open"/>. With no set, returns true at the first
    /// such neighbour inside the grid.
    /// </summary>
    static bool VisitSides<T>(NavWorld w, int slot, T ground, Func<T, NavRef, bool> contains, HashSet<ZoneCoordinate>? open)
    {
        var mesh = w.Mesh(slot);
        foreach (var (dx, dz) in Sides)
        {
            var next = new ZoneCoordinate(mesh.ZoneX + dx, mesh.ZoneZ + dz);
            if (w.Contains(next) || (open is null ? !next.IsInsideGrid : open.Contains(next))) continue;

            foreach (int polygon in mesh.UnlinkedBorderPolygons(dx, dz))
            {
                if (!mesh.Kept[polygon] || !contains(ground, new NavRef(slot, polygon))) continue;
                if (open is null) return true;

                open.Add(next);
                break;
            }
        }

        return false;
    }
}
