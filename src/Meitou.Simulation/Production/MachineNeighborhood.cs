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
    /// A cell with no entries stays empty until a site or machine changes. Fall back to the full list while sites are unresolved.
    /// </summary>
    public IReadOnlyList<Machine> Near(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at)
    {
        if (machines.Count < 32) return machines;

        var version = (world, sites, world.Machines.Revision, world.Buildings.Moves);
        var layout = _layout;
        if (layout is null || layout.Version != version)
        {
            layout = new Layout(version, Build(world, machines, sites));
            _layout = layout;
        }

        if (layout.Cells is null) return machines;

        return layout.Cells.TryGetValue(Cell(at), out var local) ? local : [];
    }

    /// <summary>
    /// Insert each machine into all nine cells whose searches might reach it. Never resolve a rock as a side effect of building the index.
    /// </summary>
    Dictionary<(int, int), List<Machine>>? Build(World world, IReadOnlyList<Machine> machines, long sites)
    {
        var cells = new Dictionary<(int, int), List<Machine>>();
        foreach (var machine in machines)
        {
            Vector3 position;
            if (registeredOnly)
            {
                if (world.Buildings.Find(machine.Site) is not { } site) continue;

                position = site.Position;
            }
            else
            {
                if (machine.Resolved is not { } known || known.Stamp != sites) return null;

                position = known.Site.Position;
            }

            var (x, z) = Cell(position);
            for (int i = x - 1; i <= x + 1; i++)
            {
                for (int j = z - 1; j <= z + 1; j++)
                {
                    if (!cells.TryGetValue((i, j), out var local)) cells[(i, j)] = local = [];

                    local.Add(machine);
                }
            }
        }

        return cells;
    }

    /// <summary>
    /// Round down on both sides of the world origin.
    /// </summary>
    (int, int) Cell(Vector3 at) => ((int)Math.Floor(at.X / (double)radius), (int)Math.Floor(at.Z / (double)radius));

    /// <summary>
    /// Immutable after publication, including the lists.
    /// </summary>
    sealed record Layout((World, long, long, int) Version, Dictionary<(int, int), List<Machine>>? Cells);
}
