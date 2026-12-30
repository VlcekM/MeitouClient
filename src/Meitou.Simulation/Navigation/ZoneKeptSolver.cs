using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The kept sets of the loaded zones, kept up to date by working out only what a change reaches (<see cref="ZoneKeptClosure.Resolve"/> works every
/// loaded zone out again, which on a server with the whole continent loaded is every publish). <b>Engine</b> (docs/simulation.md "Server scaling"):
/// the result is the one <see cref="ZoneKeptClosure.Resolve"/> gives for the same zones.
/// <para>A kept set is the least fixpoint of: the zone's base set (<see cref="ZoneKeptClosure.BaseKept"/>), grown by what its loaded neighbours' kept
/// border edges are linked to. A change to a zone (added, replaced, removed, a standing point) changes its base set and its neighbours', and may take
/// away what other zones grew from it. So the cluster of the zones round the change, and every zone that grew from a zone in the cluster
/// (<see cref="_fedBy"/>: whom each zone's growth was claimed from, chained), start again from their base sets, and the growth is run from those
/// and from the zones that feed them, spreading on to a further zone only when its set grows. A zone outside the cluster owes nothing to the
/// change, its set only can grow, and a zone outside that fed one in it feeds it as before.</para>
/// </summary>
internal sealed class ZoneKeptSolver(NavBuildSettings settings)
{
    /// <summary>
    /// The kept set of each loaded zone as last worked out.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, bool[]> _keep = [];

    /// <summary>
    /// For each zone whose kept set grew past its base set, the neighbours whose kept border edges claimed the growth (the first to reach a
    /// polygon claims it). Each set is replaced when it changes, never changed in place.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, HashSet<ZoneCoordinate>> _fedBy = [];

    /// <summary>
    /// The kept set of each loaded zone as of the last <see cref="Update"/>.
    /// </summary>
    public IReadOnlyDictionary<ZoneCoordinate, bool[]> Keep => _keep;

    /// <summary>
    /// A solver in this one's state that <see cref="Update"/> leaves this one alone for (the sets are replaced, never changed in place): to try a
    /// change and drop it.
    /// </summary>
    public ZoneKeptSolver Fork()
    {
        var fork = new ZoneKeptSolver(settings);
        foreach (var (zone, keep) in _keep) fork._keep[zone] = keep;
        foreach (var (zone, feeders) in _fedBy) fork._fedBy[zone] = feeders;
        return fork;
    }

    /// <summary>
    /// Works the kept sets out again after <paramref name="touched"/> changed in <paramref name="full"/> (a zone added, replaced or removed, or a
    /// point of <paramref name="standing"/> added in it). Returns the zones whose set was worked out again: every other zone's set is as before.
    /// </summary>
    public HashSet<ZoneCoordinate> Update(
        IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full,
        IReadOnlyDictionary<ZoneCoordinate, List<Vector3>> standing,
        IEnumerable<ZoneCoordinate> touched)
    {
        var cluster = Cluster(full, touched);
        ForgetUnloaded(full);
        foreach (var zone in cluster)
            Restart(full, standing, zone);

        var changed = new HashSet<ZoneCoordinate>(cluster);
        Grow(full, cluster, changed);
        return changed;
    }

    /// <summary>
    /// Works the kept sets out again after <paramref name="zone"/>'s own set only grew, to <paramref name="grown"/> (a standing point added,
    /// <see cref="SeedPruner.ExtendAcross"/>): nothing any zone kept is taken away, so the growth goes on from the sets as they are, and only what is
    /// new is matched across the borders. The sets are the ones <see cref="Update"/> gives for the same point. Returns the zones whose set grew.
    /// </summary>
    public HashSet<ZoneCoordinate> Extend(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, ZoneCoordinate zone, bool[] grown)
    {
        var before = new Dictionary<ZoneCoordinate, bool[]> { [zone] = _keep[zone] };
        _keep[zone] = grown;

        var queue = new Queue<ZoneCoordinate>([zone]);
        while (queue.TryDequeue(out var source))
        {
            var known = Neighbours(source).Where(full.ContainsKey).ToDictionary(n => n, n => _keep[n]);
            foreach (var target in PushFrom(full, source, Added(before[source], _keep[source]), null))
            {
                before.TryAdd(target, known[target]);
                if (!queue.Contains(target)) queue.Enqueue(target);
            }
        }

        return [.. before.Keys];
    }

    /// <summary>
    /// The polygons kept in <paramref name="after"/> and not in <paramref name="before"/>.
    /// </summary>
    static bool[] Added(bool[] before, bool[] after)
    {
        var added = new bool[after.Length];
        for (int p = 0; p < added.Length; p++)
            added[p] = after[p] && !before[p];

        return added;
    }

    /// <summary>
    /// The touched zones and their loaded neighbours, and, past them, each loaded neighbour that grew from a zone in it.
    /// </summary>
    HashSet<ZoneCoordinate> Cluster(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, IEnumerable<ZoneCoordinate> touched)
    {
        var cluster = new HashSet<ZoneCoordinate>();
        var queue = new Queue<ZoneCoordinate>();
        foreach (var zone in touched)
        {
            Add(zone, full, cluster, queue);
            foreach (var neighbour in Neighbours(zone))
                Add(neighbour, full, cluster, queue);
        }

        while (queue.TryDequeue(out var zone))
        {
            foreach (var neighbour in Neighbours(zone).Where(n => _fedBy.TryGetValue(n, out var feeders) && feeders.Contains(zone)))
                Add(neighbour, full, cluster, queue);
        }

        return cluster;
    }

    /// <summary>
    /// The four zones next to <paramref name="zone"/>, loaded or not.
    /// </summary>
    static IEnumerable<ZoneCoordinate> Neighbours(ZoneCoordinate zone) =>
        ZoneKeptClosure.SideOffsets.Select(side => new ZoneCoordinate(zone.X + side.Dx, zone.Y + side.Dz));

    /// <summary>
    /// Adds <paramref name="zone"/> to the cluster when it is loaded.
    /// </summary>
    static void Add(ZoneCoordinate zone, IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, HashSet<ZoneCoordinate> cluster,
        Queue<ZoneCoordinate> queue)
    {
        if (full.ContainsKey(zone) && cluster.Add(zone)) queue.Enqueue(zone);
    }

    /// <summary>
    /// Drops the sets of the zones no longer in <paramref name="full"/>.
    /// </summary>
    void ForgetUnloaded(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full)
    {
        foreach (var zone in _keep.Keys.Where(z => !full.ContainsKey(z)).ToList())
        {
            _keep.Remove(zone);
            _fedBy.Remove(zone);
        }
    }

    /// <summary>
    /// Sets <paramref name="zone"/>'s kept set back to its base set.
    /// </summary>
    void Restart(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, IReadOnlyDictionary<ZoneCoordinate, List<Vector3>> standing, ZoneCoordinate zone)
    {
        _keep[zone] = ZoneKeptClosure.BaseKept(full, zone, full[zone], settings, standing);
        _fedBy.Remove(zone);
    }

    /// <summary>
    /// Grows the sets from the cluster and from the zones that feed it, then from each zone whose set grew, until nothing does. Zones whose set
    /// grew are added to <paramref name="changed"/>.
    /// </summary>
    void Grow(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, HashSet<ZoneCoordinate> cluster, HashSet<ZoneCoordinate> changed)
    {
        // A zone outside the cluster pushes only into the cluster until its own set grows; its other neighbours were worked out against it.
        var pushesToAll = new HashSet<ZoneCoordinate>(cluster);
        var queue = new Queue<ZoneCoordinate>(cluster.SelectMany(z => Feeders(full, z)).Concat(cluster).Distinct());
        var queued = new HashSet<ZoneCoordinate>(queue);
        while (queue.TryDequeue(out var source))
        {
            queued.Remove(source);
            foreach (var target in PushFrom(full, source, _keep[source], pushesToAll.Contains(source) ? null : cluster))
            {
                changed.Add(target);
                pushesToAll.Add(target);
                if (queued.Add(target)) queue.Enqueue(target);
            }
        }
    }

    /// <summary>
    /// The loaded neighbours of <paramref name="zone"/>.
    /// </summary>
    static IEnumerable<ZoneCoordinate> Feeders(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, ZoneCoordinate zone) =>
        Neighbours(zone).Where(full.ContainsKey);

    /// <summary>
    /// Grows each loaded neighbour of <paramref name="source"/> (only those in <paramref name="only"/>, when it is given) from the border edges
    /// of its polygons in <paramref name="from"/>; returns the neighbours that grew.
    /// </summary>
    List<ZoneCoordinate> PushFrom(IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full, ZoneCoordinate source, bool[] from,
        HashSet<ZoneCoordinate>? only)
    {
        var grew = new List<ZoneCoordinate>();
        foreach (var (dx, dz) in ZoneKeptClosure.SideOffsets)
        {
            var target = new ZoneCoordinate(source.X + dx, source.Y + dz);
            if (!full.TryGetValue(target, out var targetMesh) || only?.Contains(target) == false) continue;

            var grown = ZoneKeptClosure.GrowBorder(full[source], from, targetMesh, _keep[target], dx, dz, copy: true);
            if (grown is null) continue;

            _keep[target] = grown;
            _fedBy[target] = _fedBy.TryGetValue(target, out var feeders) ? [.. feeders, source] : [source];
            grew.Add(target);
        }

        return grew;
    }
}
