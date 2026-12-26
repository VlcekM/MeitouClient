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
    /// What <see cref="Within"/> adds to the radius, for the rounding of the caller's own exact test.
    /// </summary>
    const float ReachMargin = 1;

    /// <summary>
    /// This thread's list of <see cref="Within"/>.
    /// </summary>
    [ThreadStatic] static List<Machine>? s_within;

    /// <summary>
    /// A cell with no entries stays empty until a site or machine changes. A machine whose place is not known yet is a candidate everywhere.
    /// </summary>
    public IReadOnlyList<Machine> Near(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at) =>
        machines.Count < 32 ? machines : LayoutOf(world, sites, machines).Around(Cell(at)).Machines;

    /// <summary>
    /// <see cref="Near"/> without the machines filed farther from <paramref name="at"/> than the radius: about a third of the cells' area. Tells by the
    /// filed places alone, so a machine out of reach costs no look at it or its site. The list is the thread's own, valid until its next call.
    /// </summary>
    public IReadOnlyList<Machine> Within(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at)
    {
        if (machines.Count < 32) return machines;

        var (near, places) = LayoutOf(world, sites, machines).Around(Cell(at));
        var within = s_within ??= [];
        within.Clear();
        float reach = (radius + ReachMargin) * (radius + ReachMargin);
        for (int k = 0; k < near.Length; k++)
        {
            // One of unknown place is filed at NaN, which is beyond no distance.
            if (!(Vector3.DistanceSquared(places[k], at) > reach)) within.Add(near[k]);
        }

        return within;
    }

    /// <summary>
    /// The layout of <paramref name="machines"/> as the world stands: the last one while no site or machine has changed.
    /// </summary>
    Layout LayoutOf(World world, long sites, IReadOnlyList<Machine> machines)
    {
        var version = (world, sites, world.Machines.Revision, world.Buildings.Moves);
        var layout = _layout;
        if (layout is null || layout.Version != version)
        {
            layout = Build(version, machines);
            _layout = layout;
        }

        return layout;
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
        var places = new Vector3[machines.Count];
        for (int k = 0; k < machines.Count; k++)
        {
            places[k] = new Vector3(float.NaN);
            if (PlaceOf(version.World, version.Sites, machines[k]) is { } position)
            {
                places[k] = position;
                var cell = Cell(position);
                if (!cells.TryGetValue(cell, out var standing)) cells[cell] = standing = [];
                standing.Add(k);
            }
            else if (!registeredOnly) unplaced.Add(k);
        }

        return new Layout(version, machines, places, cells, unplaced);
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
        /// Where each of <see cref="_machines"/> stands; NaN for one of unknown place.
        /// </summary>
        readonly Vector3[] _places;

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
        readonly ConcurrentDictionary<(int, int), (Machine[] Machines, Vector3[] Places)> _around = new();

        /// <summary>
        /// A layout of <paramref name="machines"/> made for <paramref name="version"/>.
        /// </summary>
        public Layout((World, long, long, int) version, IReadOnlyList<Machine> machines, Vector3[] places,
            Dictionary<(int, int), List<int>> standing, List<int> unplaced)
        {
            Version = version;
            _machines = [.. machines];
            _places = places;
            _standing = standing;
            _unplaced = unplaced;
        }

        /// <summary>
        /// The machines standing in <paramref name="cell"/> or one of the eight round it, and those of unknown place, in registry order, with their
        /// places.
        /// </summary>
        public (Machine[] Machines, Vector3[] Places) Around((int X, int Z) cell) =>
            _around.TryGetValue(cell, out var made) ? made : _around.GetOrAdd(cell, Gather);

        /// <summary>
        /// Makes the list of <see cref="Around"/>.
        /// </summary>
        (Machine[] Machines, Vector3[] Places) Gather((int X, int Z) cell)
        {
            var found = new List<int>(_unplaced);
            for (int x = cell.X - 1; x <= cell.X + 1; x++)
            {
                for (int z = cell.Z - 1; z <= cell.Z + 1; z++)
                    if (_standing.TryGetValue((x, z), out var here)) found.AddRange(here);
            }

            found.Sort();
            return ([.. found.Select(k => _machines[k])], [.. found.Select(k => _places[k])]);
        }
    }
}
