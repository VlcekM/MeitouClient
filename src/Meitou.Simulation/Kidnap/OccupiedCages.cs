using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Candidates for the guards' searches. Occupancy changes can arrive on workers. Only the tick thread rebuilds and reads the list.
/// </summary>
sealed class OccupiedCages
{
    /// <summary>
    /// The registry replaces this list on structural changes, including streaming and reusing a building id.
    /// </summary>
    IReadOnlyList<Fixture> _watched = [];

    /// <summary>
    /// Cages naming an occupant, including stale holds until the caller checks both sides.
    /// </summary>
    readonly List<Fixture> _occupied = [];

    /// <summary>
    /// A transition between empty and occupied since the last read.
    /// </summary>
    volatile bool _changed;

    /// <summary>
    /// One shared notification for all watched cages.
    /// </summary>
    readonly Action _wake;

    /// <summary>
    /// Bind the callback once.
    /// </summary>
    internal OccupiedCages() => _wake = () => _changed = true;

    /// <summary>
    /// A different prisoner in an occupied cage needs no reindexing. The caller reads the current id.
    /// </summary>
    internal List<Fixture> Read(FixtureRegistry fixtures)
    {
        var cages = fixtures.Cages;
        if (!ReferenceEquals(_watched, cages))
        {
            foreach (var cage in _watched) cage.OccupancyChanged -= _wake;
            _watched = cages;
            foreach (var cage in cages) cage.OccupancyChanged += _wake;
            _changed = true;
        }

        if (!_changed) return _occupied;

        _changed = false;
        _occupied.Clear();
        foreach (var cage in cages)
        {
            if (!cage.Occupant.IsNone) _occupied.Add(cage);
        }

        return _occupied;
    }
}
