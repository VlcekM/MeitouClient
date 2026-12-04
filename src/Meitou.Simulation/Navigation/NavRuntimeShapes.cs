using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The <see cref="NavRuntimeShape"/>s placed now (a parked carrier's open floor): a thread-safe set every <see cref="ZoneGeometryGatherer"/> reads with the
/// buildings, so a zone's building hash and mesh change with it. Readers get a snapshot, writers replace it whole.
/// </summary>
public sealed class NavRuntimeShapes
{
    /// <summary>
    /// Serialises the writers; readers take <see cref="_byZone"/> without it.
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// Every shape by its key, under <see cref="_gate"/>.
    /// </summary>
    readonly Dictionary<string, NavRuntimeShape> _all = new(StringComparer.Ordinal);
    /// <summary>
    /// The shapes by the zone they were placed in: a snapshot replaced whole by each change.
    /// </summary>
    volatile Dictionary<ZoneCoordinate, NavRuntimeShape[]> _byZone = [];

    /// <summary>
    /// Adds or replaces a shape (by key); the one it replaced, or null.
    /// </summary>
    public NavRuntimeShape? Add(NavRuntimeShape shape)
    {
        lock (_gate)
        {
            _all.TryGetValue(shape.Key, out var old);
            _all[shape.Key] = shape;
            Index();
            return old;
        }
    }

    /// <summary>
    /// Removes a shape; returns it, or null when there was none.
    /// </summary>
    public NavRuntimeShape? Remove(string key)
    {
        lock (_gate)
        {
            if (!_all.Remove(key, out var removed)) return null;

            Index();
            return removed;
        }
    }

    /// <summary>
    /// Every shape now.
    /// </summary>
    public List<NavRuntimeShape> All()
    {
        lock (_gate)
            return [.. _all.Values];
    }

    /// <summary>
    /// The shapes placed in <paramref name="zone"/> in the snapshot of now; empty for none.
    /// </summary>
    public IReadOnlyList<NavRuntimeShape> In(ZoneCoordinate zone) => _byZone.TryGetValue(zone, out var list) ? list : [];

    /// <summary>
    /// The zones reached by every shape that differs between the current set and <paramref name="shapes"/>, without changing the set.
    /// </summary>
    internal HashSet<ZoneCoordinate> DiffZones(IEnumerable<NavRuntimeShape> shapes)
    {
        var next = ToMap(shapes);
        var reached = new HashSet<ZoneCoordinate>();
        lock (_gate)
        {
            foreach (var (key, old) in _all)
            {
                if (!next.TryGetValue(key, out var updated) || !SameShape(old, updated))
                    reached.UnionWith(NavRuntimeBuildings.ZonesReached(old.Position));
            }

            foreach (var (key, shape) in next)
            {
                if (!_all.TryGetValue(key, out var old) || !SameShape(old, shape))
                    reached.UnionWith(NavRuntimeBuildings.ZonesReached(shape.Position));
            }
        }

        return reached;
    }

    /// <summary>
    /// Replaces the entire set with <paramref name="shapes"/> in one snapshot swap; returns the zones reached by every added, removed or changed
    /// shape.
    /// </summary>
    internal HashSet<ZoneCoordinate> ReplaceAll(IEnumerable<NavRuntimeShape> shapes)
    {
        var next = ToMap(shapes);
        var reached = new HashSet<ZoneCoordinate>();
        bool changed = false;

        lock (_gate)
        {
            foreach (var (key, old) in _all)
            {
                if (next.TryGetValue(key, out var updated) && SameShape(old, updated)) continue;

                changed = true;
                reached.UnionWith(NavRuntimeBuildings.ZonesReached(old.Position));
            }

            foreach (var (key, shape) in next)
            {
                if (_all.TryGetValue(key, out var old) && SameShape(old, shape)) continue;

                changed = true;
                reached.UnionWith(NavRuntimeBuildings.ZonesReached(shape.Position));
            }

            if (changed)
            {
                _all.Clear();
                foreach (var (key, shape) in next) _all[key] = shape;
                Index();
            }
        }

        return reached;
    }

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> carry the same key, position and boxes.
    /// </summary>
    static bool SameShape(NavRuntimeShape a, NavRuntimeShape b) =>
        a.Key == b.Key && a.Position == b.Position && a.Boxes.SequenceEqual(b.Boxes);

    /// <summary>
    /// Indexes <paramref name="shapes"/> by key (last wins).
    /// </summary>
    static Dictionary<string, NavRuntimeShape> ToMap(IEnumerable<NavRuntimeShape> shapes)
    {
        var map = new Dictionary<string, NavRuntimeShape>(StringComparer.Ordinal);
        foreach (var shape in shapes) map[shape.Key] = shape;
        return map;
    }

    /// <summary>
    /// Replaces the snapshot by zone (under <see cref="_gate"/>), sorted by key so the zone building hash does not depend on insertion order.
    /// </summary>
    void Index() =>
        _byZone = _all.Values
            .GroupBy(s => s.Zone)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Key, StringComparer.Ordinal).ToArray());
}
