using System.Collections.Concurrent;
using System.Numerics;
using TownArea = Meitou.Simulation.Locks.FixtureRegistry.TownArea;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The things of a list that stand in each gatherer's search area asked for (<see cref="FixtureRegistry.TownCandidates"/>), found on an area's first
/// ask: a finder then walks its town's few instead of the world's. Workers may ask for new areas at once; <see cref="Clear"/> is for the serial
/// phases. Derived state, not saved or hashed.
/// </summary>
sealed class TownAreaIndex<T>(Func<T, Vector3> placeOf)
{
    /// <summary>
    /// The things in each area asked for since the last <see cref="Clear"/>.
    /// </summary>
    readonly ConcurrentDictionary<TownArea, T[]> _byArea = new();

    /// <summary>
    /// The things of <paramref name="all"/> in <paramref name="area"/>, in their order there; <paramref name="all"/> itself without a town. The
    /// caller clears the index whenever the list or a place changes.
    /// </summary>
    public IReadOnlyList<T> In(in TownArea area, IReadOnlyList<T> all)
    {
        if (area.Town is null) return all;
        if (_byArea.TryGetValue(area, out var known)) return known;

        var asked = area;
        return _byArea.GetOrAdd(area, [.. all.Where(t => asked.Contains(placeOf(t)))]);
    }

    /// <summary>
    /// Forgets every area.
    /// </summary>
    public void Clear()
    {
        if (!_byArea.IsEmpty) _byArea.Clear();
    }
}
