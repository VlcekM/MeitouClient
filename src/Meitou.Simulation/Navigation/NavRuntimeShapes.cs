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
    /// The shapes placed in <paramref name="zone"/> in the snapshot of now; empty for none.
    /// </summary>
    public IReadOnlyList<NavRuntimeShape> In(ZoneCoordinate zone) => _byZone.TryGetValue(zone, out var list) ? list : [];

    /// <summary>
    /// Replaces the snapshot by zone (under <see cref="_gate"/>).
    /// </summary>
    void Index() => _byZone = _all.Values.GroupBy(s => s.Zone).ToDictionary(g => g.Key, g => g.ToArray());
}
