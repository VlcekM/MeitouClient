using System.Collections.Concurrent;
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

        return layout.Around(Cell(at));
    }

    /// <summary>
    /// Files each machine under the cell it stands in, by its place in the list; those of unknown place apart. The searches' own lists are made when
    /// first asked for (<see cref="Layout.Around"/>): the set changes several times a second on a busy server, and few cells are searched before the
    /// next change.
    /// </summary>
    Layout Build((World World, long Sites, long, int) version, IReadOnlyList<Machine> machines)
    {
        var cells = new Dictionary<(int, int), List<int>>();
        var unplaced = new List<int>();
        for (int k = 0; k < machines.Count; k++)
        {
            if (PlaceOf(version.World, version.Sites, machines[k]) is { } position)
            {
                var cell = Cell(position);
                if (!cells.TryGetValue(cell, out var standing)) cells[cell] = standing = [];
                standing.Add(k);
            }
            else if (!registeredOnly) unplaced.Add(k);
        }

        return new Layout(version, machines, cells, unplaced);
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
    /// Round down on both sides of the world origin.
    /// </summary>
    (int X, int Z) Cell(Vector3 at) => ((int)Math.Floor(at.X / (double)radius), (int)Math.Floor(at.Z / (double)radius));

    /// <summary>
    /// The machines by the cell they stand in, as numbers in the list given, and the lists handed out so far. Safe from several threads.
    /// </summary>
    sealed class Layout
    {
        /// <summary>
        /// The state of the world the layout was made for.
        /// </summary>
        public readonly (World World, long Sites, long, int) Version;

        /// <summary>
        /// The machines, in registry order. A copy: the registry reuses its list.
        /// </summary>
        readonly Machine[] _machines;

        /// <summary>
        /// The numbers in <see cref="_machines"/> of those standing in each cell.
        /// </summary>
        readonly Dictionary<(int, int), List<int>> _standing;

        /// <summary>
        /// The numbers in <see cref="_machines"/> of those of unknown place.
        /// </summary>
        readonly List<int> _unplaced;

        /// <summary>
        /// The lists made so far, by the cell searched from.
        /// </summary>
        readonly ConcurrentDictionary<(int, int), Machine[]> _around = new();

        /// <summary>
        /// A layout of <paramref name="machines"/> made for <paramref name="version"/>.
        /// </summary>
        public Layout((World, long, long, int) version, IReadOnlyList<Machine> machines, Dictionary<(int, int), List<int>> standing,
            List<int> unplaced)
        {
            Version = version;
            _machines = [.. machines];
            _standing = standing;
            _unplaced = unplaced;
        }

        /// <summary>
        /// The machines standing in <paramref name="cell"/> or one of the eight round it, and those of unknown place, in registry order.
        /// </summary>
        public Machine[] Around((int X, int Z) cell) => _around.TryGetValue(cell, out var made) ? made : _around.GetOrAdd(cell, Gather);

        /// <summary>
        /// Makes the list of <see cref="Around"/>.
        /// </summary>
        Machine[] Gather((int X, int Z) cell)
        {
            var found = new List<int>(_unplaced);
            for (int x = cell.X - 1; x <= cell.X + 1; x++)
            {
                for (int z = cell.Z - 1; z <= cell.Z + 1; z++)
                    if (_standing.TryGetValue((x, z), out var here)) found.AddRange(here);
            }

            found.Sort();
            return [.. found.Select(k => _machines[k])];
        }
    }
}
