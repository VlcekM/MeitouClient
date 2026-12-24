using System.Numerics;

namespace Meitou.Simulation.Production;

/// <summary>
/// Candidate machines in registry order for a fixed search radius. A query still checks exact reach, contents, ownership and reservations.
/// </summary>
sealed class MachineNeighborhood(float radius, bool registeredOnly = false)
{
    /// <summary>
    /// Publish complete maps only. Concurrent readers may build the same layout independently.
    /// </summary>
    volatile Layout? _layout;

    /// <summary>
    /// A cell with no entries stays empty until a site or machine changes. A machine whose place is not known yet is a candidate everywhere.
    /// </summary>
    public IReadOnlyList<Machine> Near(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at)
    {
        if (machines.Count < 32) return machines;

        var version = (world, sites, world.Machines.Revision, world.Buildings.Moves);
        var layout = _layout;
        if (layout is null || layout.Version != version)
        {
            layout = Build(version, machines);
            _layout = layout;
        }

        return layout.Cells.TryGetValue(Cell(at), out var local) ? local : layout.Unplaced;
    }

    /// <summary>
    /// Insert each machine into all nine cells whose searches might reach it, one of unknown place into every cell, in the list's order.
    /// </summary>
    Layout Build((World World, long Sites, long, int) version, IReadOnlyList<Machine> machines)
    {
        var places = new (int X, int Z)?[machines.Count];
        var cells = new Dictionary<(int, int), List<Machine>>();
        for (int k = 0; k < places.Length; k++)
        {
            if (PlaceOf(version.World, version.Sites, machines[k]) is not { } position) continue;

            places[k] = Cell(position);
            foreach (var key in Around(places[k]!.Value)) cells.TryAdd(key, []);
        }

        var unplaced = new List<Machine>();
        for (int k = 0; k < places.Length; k++)
        {
            if (places[k] is { } cell)
            {
                foreach (var key in Around(cell)) cells[key].Add(machines[k]);
            }
            else if (!registeredOnly)
            {
                unplaced.Add(machines[k]);
                foreach (var local in cells.Values) local.Add(machines[k]);
            }
        }

        return new Layout(version, cells, unplaced);
    }

    /// <summary>
    /// Where <paramref name="machine"/>'s site stands; null when only a lookup beyond the registry could tell. Never resolve a rock as a side effect
    /// of building the index.
    /// </summary>
    Vector3? PlaceOf(World world, long sites, Machine machine)
    {
        if (!registeredOnly && machine.Resolved is { } known && known.Stamp == sites) return known.Site.Position;

        return world.Buildings.Find(machine.Site)?.Position;
    }

    /// <summary>
    /// The nine cells a machine in <paramref name="cell"/> is listed in.
    /// </summary>
    static IEnumerable<(int, int)> Around((int X, int Z) cell)
    {
        for (int i = cell.X - 1; i <= cell.X + 1; i++)
            for (int j = cell.Z - 1; j <= cell.Z + 1; j++) yield return (i, j);
    }

    /// <summary>
    /// Round down on both sides of the world origin.
    /// </summary>
    (int, int) Cell(Vector3 at) => ((int)Math.Floor(at.X / (double)radius), (int)Math.Floor(at.Z / (double)radius));

    /// <summary>
    /// Immutable after publication, including the lists. <c>Unplaced</c> is what a cell not listed holds: the machines of unknown place.
    /// </summary>
    sealed record Layout((World World, long Sites, long, int) Version, Dictionary<(int, int), List<Machine>> Cells, List<Machine> Unplaced);
}
