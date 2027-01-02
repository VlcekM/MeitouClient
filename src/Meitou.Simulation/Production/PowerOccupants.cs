using Meitou.Data.World;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Production;

/// <summary>
/// Machines whose current operators depend on fixtures. Racks restore their busy flag after every power refresh. Empty skeleton beds
/// already have zero operators after the reset, so only a new sleeper or a worker assignment brings them back into the count.
/// </summary>
sealed class PowerOccupants
{
    /// <summary>
    /// Racks and beds to count in machine order. A null rack denotes a skeleton bed.
    /// </summary>
    readonly List<(Machine Machine, Fixture? Rack)> _active = [];

    /// <summary>
    /// Bed fixtures which can change eligibility, including multiple beds in one building.
    /// </summary>
    readonly List<Fixture> _watched = [];

    /// <summary>
    /// Empty machines watching for an operator assignment.
    /// </summary>
    readonly List<Machine> _empty = [];

    /// <summary>
    /// Machine and fixture membership when the list was made.
    /// </summary>
    (long Epoch, long Machines, long Fixtures) _stamp;

    /// <summary>
    /// Parallel workers can release sleepers. Only the serial power phase clears this flag.
    /// </summary>
    volatile bool _changed;

    /// <summary>
    /// One notification shared across the world's bed fixtures and machines.
    /// </summary>
    readonly Action _wake;

    /// <summary>
    /// Stores the callback once, including across membership changes.
    /// </summary>
    internal PowerOccupants() => _wake = () => _changed = true;

    /// <summary>
    /// The current set of candidates. A stale occupant may become valid again, so the caller still checks both ends of a hold each tick.
    /// </summary>
    internal List<(Machine Machine, Fixture? Rack)> Active(World world)
    {
        var stamp = (world.Epoch, world.Machines.Revision, world.Fixtures.IdsRevision);
        if (!_changed && _stamp == stamp) return _active;

        _stamp = stamp;
        _changed = false;

        foreach (var bed in _watched) bed.OccupancyChanged -= _wake;
        foreach (var m in _empty) m.EmptyBedWorked = null;
        _watched.Clear();
        _empty.Clear();
        _active.Clear();

        var machines = world.Machines.Occupied;
        for (int i = 0; i < machines.Count; i++)
        {
            var m = machines[i];
            if (m.Data.Function == TownBuildings.SkeletonBedFunction) WatchBed(world, m);
            else if (world.Fixtures.Find(m.Place) is { Rack: true } rack) _active.Add((m, rack));
        }

        return _active;
    }

    /// <summary>
    /// A machine draws from every bed in the same building. Changes within a nonempty bed need no notification.
    /// </summary>
    void WatchBed(World world, Machine m)
    {
        bool occupied = false;
        var fixtures = world.Fixtures.OfBuilding(m.Place);
        for (int i = 0; i < fixtures.Count; i++)
        {
            var bed = fixtures[i];
            if (bed.Kind != FixtureKind.Bed) continue;

            bed.OccupancyChanged += _wake;
            _watched.Add(bed);
            if (bed.Occupants.Count > 0) occupied = true;
        }

        if (occupied || m.Operators != 0)
        {
            _active.Add((m, null));
            return;
        }

        m.EmptyBedWorked = _wake;
        _empty.Add(m);
    }
}
