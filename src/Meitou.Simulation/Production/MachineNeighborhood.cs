using System.Collections.Concurrent;
using System.Numerics;

namespace Meitou.Simulation.Production;

/// <summary>
/// Candidate machines in registry order for a fixed search radius. A query still checks exact reach, contents, ownership and reservations.
/// </summary>
sealed class MachineNeighborhood(float radius, bool registeredOnly = false)
{
    /// <summary>
    /// Publish complete maps only. Rebuilds serialize under <see cref="_buildGate"/> so parallel workers share one build instead of racing.
    /// </summary>
    volatile Layout? _layout;

    /// <summary>
    /// Serializes <see cref="Build"/> so concurrent worker threads share a single layout rebuild per revision.
    /// </summary>
    readonly Lock _buildGate = new();

    /// <summary>
    /// What <see cref="Within"/> adds to the radius, for the rounding of the caller's own exact test.
    /// </summary>
    const float ReachMargin = 1;

    /// <summary>
    /// This thread's list of <see cref="Within"/> and <see cref="WithinFor"/>.
    /// </summary>
    [ThreadStatic] static List<Machine>? s_within;

    /// <summary>
    /// This thread's scratch indices for merging owner, open-access and non-registered buckets in registry order.
    /// </summary>
    [ThreadStatic] static List<int>? s_indices;

    /// <summary>
    /// A cell with no entries stays empty until a site or machine changes. A machine whose place is not known yet is a candidate everywhere.
    /// </summary>
    public IReadOnlyList<Machine> Near(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at, long? kindRevision = null) =>
        machines.Count < 32 ? machines : LayoutOf(world, sites, machines, kindRevision ?? world.Machines.Revision).Around(Cell(at)).Machines;

    /// <summary>
    /// <see cref="Near"/> without the machines filed farther from <paramref name="at"/> than the radius: about a third of the cells' area. Tells by the
    /// filed places alone, so a machine out of reach costs no look at it or its site. The list is the thread's own, valid until its next call.
    /// </summary>
    public IReadOnlyList<Machine> Within(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at, long? kindRevision = null)
    {
        if (machines.Count < 32) return machines;

        var (near, places) = LayoutOf(world, sites, machines, kindRevision ?? world.Machines.Revision).Around(Cell(at));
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
    /// Candidate machines within horizontal radius of <paramref name="at"/> that <paramref name="ownerFaction"/> may access (its own and rented
    /// registered sites, plus open-access sites in range when <paramref name="includeOpen"/> is true, plus any non-registered machines in range), in
    /// registry order. Falls back to <see cref="Within"/> when <paramref name="ownerFaction"/> is negative. The returned list is thread-local and
    /// valid until the next call on this thread.
    /// </summary>
    public IReadOnlyList<Machine> WithinFor(World world, long sites, IReadOnlyList<Machine> machines, Vector3 at, int ownerFaction,
        bool includeOpen, long? kindRevision = null)
    {
        if (machines.Count < 32) return machines;
        if (ownerFaction < 0) return Within(world, sites, machines, at, kindRevision);

        var layout = LayoutOf(world, sites, machines, kindRevision ?? world.Machines.Revision);
        var within = s_within ??= [];
        within.Clear();
        float reachSq = (radius + ReachMargin) * (radius + ReachMargin);
        layout.CollectFor(ownerFaction, includeOpen, at, Cell(at), reachSq, within);
        return within;
    }

    /// <summary>
    /// The layout of <paramref name="machines"/> as the world stands: the last one while no site or machine has changed.
    /// </summary>
    Layout LayoutOf(World world, long sites, IReadOnlyList<Machine> machines, long kindRevision)
    {
        long buildings = world.Buildings.Revision;
        long access = world.Buildings.AccessRevision;
        long rentals = world.Players.InnRentals.Revision;
        int moves = world.Buildings.Moves;
        var layout = _layout;
        if (layout is not null && layout.Matches(world, buildings, access, rentals, sites, kindRevision, moves)) return layout;

        lock (_buildGate)
        {
            layout = _layout;
            if (layout is not null && layout.Matches(world, buildings, access, rentals, sites, kindRevision, moves)) return layout;

            layout = Build(world, buildings, access, rentals, sites, kindRevision, moves, machines);
            _layout = layout;
            return layout;
        }
    }

    /// <summary>
    /// Files each machine by owner (and inn rental tenant) and open-access spatial cell so faction-scoped searches skip other players' private bases.
    /// The full spatial cell map (<see cref="Layout.Around"/>) is built lazily only if an unscoped <see cref="Near"/> or <see cref="Within"/> query
    /// runs.
    /// </summary>
    Layout Build(World world, long buildings, long access, long rentals, long sites, long kindRevision, int moves, IReadOnlyList<Machine> machines)
    {
        var openCells = new Dictionary<(int, int), List<int>>();
        var byOwner = new Dictionary<int, List<int>>();
        var unplaced = new List<int>();
        var nonRegistered = new List<int>();
        var places = new Vector3[machines.Count];
        var owners = new int[machines.Count];
        var tenants = new int[machines.Count];
        Array.Fill(owners, -1);
        Array.Fill(tenants, -1);
        bool allRegistered = registeredOnly;
        bool anyNonRegistered = false;
        var innRentals = world.Players.InnRentals;
        var production = registeredOnly ? null : world.SystemOf<ProductionSystem>();

        for (int k = 0; k < machines.Count; k++)
        {
            var m = machines[k];
            places[k] = new Vector3(float.NaN);
            if (SiteOf(world, production, buildings, sites, m, out bool isRegistered) is { } site)
            {
                var position = site.Position;
                places[k] = position;

                if (isRegistered)
                {
                    int owner = site.Owner;
                    owners[k] = owner;
                    AddOwner(byOwner, owner, k);

                    int tenant = innRentals.TenantOfSite(site.Id);
                    tenants[k] = tenant;
                    if (tenant >= 0 && tenant != owner) AddOwner(byOwner, tenant, k);

                    if (site.UseAccess != Data.Gameplay.AccessTier.Private)
                    {
                        var cell = Cell(position);
                        if (!openCells.TryGetValue(cell, out var open)) openCells[cell] = open = [];
                        open.Add(k);
                    }
                }
                else if (ProductionSystem.IsTownWork(m.Site))
                {
                    int owner = site.Owner;
                    owners[k] = owner;
                    AddOwner(byOwner, owner, k);

                    if (site.UseAccess != Data.Gameplay.AccessTier.Private)
                    {
                        var cell = Cell(position);
                        if (!openCells.TryGetValue(cell, out var open)) openCells[cell] = open = [];
                        open.Add(k);
                    }

                    anyNonRegistered = true;
                }
                else
                {
                    nonRegistered.Add(k);
                    anyNonRegistered = true;
                }
            }
            else if (!registeredOnly)
            {
                // Natural rock machines carry their immutable coordinates on Machine.Position even before site resolution.
                if (ProductionSystem.IsNatural(m.Site)) places[k] = m.Position;
                else unplaced.Add(k);

                nonRegistered.Add(k);
                anyNonRegistered = true;
            }
        }

        return new Layout(world, buildings, access, rentals, sites, kindRevision, moves, allRegistered || !anyNonRegistered, radius, machines, places,
            owners, tenants, openCells, byOwner, unplaced, nonRegistered);
    }

    /// <summary>
    /// Appends machine index <paramref name="index"/> under <paramref name="owner"/> in <paramref name="byOwner"/>.
    /// </summary>
    static void AddOwner(Dictionary<int, List<int>> byOwner, int owner, int index)
    {
        if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = [];
        list.Add(index);
    }

    /// <summary>
    /// The site of <paramref name="machine"/>; null when only a lookup beyond the registry could tell. Never resolves a rock as a side effect of
    /// building the index.
    /// </summary>
    Construction.BuildSite? SiteOf(World world, ProductionSystem? production, long buildings, long sites, Machine machine, out bool isRegistered)
    {
        if (machine.Resolved is { } known)
        {
            if (known.Registered)
            {
                if (known.Stamp == buildings)
                {
                    isRegistered = true;
                    return known.Site;
                }
            }
            else if (!registeredOnly && known.Stamp == sites)
            {
                isRegistered = false;
                return known.Site;
            }
        }

        if (world.Buildings.Find(machine.Site) is { } site)
        {
            isRegistered = true;
            return site;
        }

        if (production is not null && ProductionSystem.IsTownWork(machine.Site) && production.TownWorkSite(machine.Site) is { } townSite)
        {
            isRegistered = false;
            return townSite;
        }

        isRegistered = false;
        return null;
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
        /// World this layout was built for.
        /// </summary>
        readonly World _world;

        /// <summary>
        /// Building registry revision when built.
        /// </summary>
        readonly long _buildings;

        /// <summary>
        /// Building access-tier revision when built.
        /// </summary>
        readonly long _access;

        /// <summary>
        /// Inn rental revision when built.
        /// </summary>
        readonly long _rentals;

        /// <summary>
        /// Full site stamp when built (checked only when <see cref="_buildingsOnly"/> is false).
        /// </summary>
        readonly long _sites;

        /// <summary>
        /// Per-kind machine revision when built.
        /// </summary>
        readonly long _machines;

        /// <summary>
        /// Building move counter when built.
        /// </summary>
        readonly int _moves;

        /// <summary>
        /// True when every machine in this layout resolved from <see cref="World.Buildings"/> (so fixture streaming and own-site additions cannot
        /// invalidate it).
        /// </summary>
        readonly bool _buildingsOnly;

        /// <summary>
        /// The machines, in registry order. A copy: the registry reuses its list.
        /// </summary>
        readonly Machine[] _machinesList;

        /// <summary>
        /// Where each of <see cref="_machinesList"/> stands; NaN for one of unknown place.
        /// </summary>
        readonly Vector3[] _places;

        /// <summary>
        /// Registered site owner for each machine index (-1 for non-registered).
        /// </summary>
        readonly int[] _owners;

        /// <summary>
        /// Registered inn rental tenant for each machine index (-1 for none).
        /// </summary>
        readonly int[] _tenants;

        /// <summary>
        /// Search radius used to build lazy full spatial cells when an unscoped query runs.
        /// </summary>
        readonly float _radius;

        /// <summary>
        /// The numbers in <see cref="_machinesList"/> of those standing in each cell, built lazily on first unscoped <see cref="Around"/> call.
        /// </summary>
        Dictionary<(int, int), List<int>>? _standing;

        /// <summary>
        /// Serializes lazy construction of <see cref="_standing"/>.
        /// </summary>
        readonly Lock _standingGate = new();

        /// <summary>
        /// Indices of registered open-access (<see cref="Data.Gameplay.AccessTier"/> != Private) machines by spatial cell.
        /// </summary>
        readonly Dictionary<(int, int), List<int>> _openCells;

        /// <summary>
        /// Indices of registered machines grouped by owner or inn rental tenant, each already in registry order.
        /// </summary>
        readonly Dictionary<int, List<int>> _byOwner;

        /// <summary>
        /// The numbers in <see cref="_machinesList"/> of those of unknown place.
        /// </summary>
        readonly List<int> _unplaced;

        /// <summary>
        /// Indices of non-registered or unplaced machines, in registry order.
        /// </summary>
        readonly List<int> _nonRegistered;

        /// <summary>
        /// The lists made so far, by the cell searched from.
        /// </summary>
        readonly ConcurrentDictionary<(int, int), (Machine[] Machines, Vector3[] Places)> _around = new();

        /// <summary>
        /// A layout of <paramref name="machines"/> made for the given stamps.
        /// </summary>
        public Layout(World world, long buildings, long access, long rentals, long sites, long kindRevision, int moves, bool buildingsOnly,
            float radius, IReadOnlyList<Machine> machines, Vector3[] places, int[] owners, int[] tenants,
            Dictionary<(int, int), List<int>> openCells, Dictionary<int, List<int>> byOwner, List<int> unplaced, List<int> nonRegistered)
        {
            (_world, _buildings, _access, _rentals, _sites, _machines, _moves, _buildingsOnly, _radius) =
                (world, buildings, access, rentals, sites, kindRevision, moves, buildingsOnly, radius);
            _machinesList = [.. machines];
            _places = places;
            _owners = owners;
            _tenants = tenants;
            _openCells = openCells;
            _byOwner = byOwner;
            _unplaced = unplaced;
            _nonRegistered = nonRegistered;
        }

        /// <summary>
        /// Whether this layout is still valid for the given world and stamps.
        /// </summary>
        public bool Matches(World world, long buildings, long access, long rentals, long sites, long kindRevision, int moves) =>
            ReferenceEquals(_world, world) && _machines == kindRevision && _moves == moves
            && _access == access && _rentals == rentals
            && (_buildingsOnly ? _buildings == buildings : _sites == sites);

        /// <summary>
        /// Fills <paramref name="into"/> with machines accessible to <paramref name="owner"/> within horizontal squared distance
        /// <paramref name="reachSq"/> of <paramref name="at"/>, in registry order.
        /// </summary>
        public void CollectFor(int owner, bool includeOpen, Vector3 at, (int X, int Z) cell, float reachSq, List<Machine> into)
        {
            bool hasOwn = _byOwner.TryGetValue(owner, out var own);
            bool needOpen = includeOpen && _openCells.Count > 0;
            bool needNonReg = _nonRegistered.Count > 0;

            if (!needOpen && !needNonReg)
            {
                if (!hasOwn) return;

                for (int i = 0; i < own!.Count; i++)
                {
                    int idx = own[i];
                    if (WithinHorizontal(_places[idx], at, reachSq)) into.Add(_machinesList[idx]);
                }

                return;
            }

            var indices = s_indices ??= [];
            indices.Clear();
            int sources = 0;

            if (hasOwn)
            {
                sources++;
                for (int i = 0; i < own!.Count; i++)
                {
                    int idx = own[i];
                    if (WithinHorizontal(_places[idx], at, reachSq)) indices.Add(idx);
                }
            }

            if (needOpen)
            {
                for (int x = cell.X - 1; x <= cell.X + 1; x++)
                {
                    for (int z = cell.Z - 1; z <= cell.Z + 1; z++)
                    {
                        if (!_openCells.TryGetValue((x, z), out var open)) continue;

                        sources++;
                        for (int i = 0; i < open.Count; i++)
                        {
                            int idx = open[i];
                            if (_owners[idx] == owner || _tenants[idx] == owner) continue;
                            if (WithinHorizontal(_places[idx], at, reachSq)) indices.Add(idx);
                        }
                    }
                }
            }

            if (needNonReg)
            {
                sources++;
                for (int i = 0; i < _nonRegistered.Count; i++)
                {
                    int idx = _nonRegistered[i];
                    if (WithinHorizontal(_places[idx], at, reachSq)) indices.Add(idx);
                }
            }

            if (sources > 1 && indices.Count > 1) indices.Sort();
            for (int i = 0; i < indices.Count; i++) into.Add(_machinesList[indices[i]]);
        }

        /// <summary>
        /// Whether <paramref name="place"/> is within horizontal squared distance <paramref name="reachSq"/> of <paramref name="at"/> (NaN unknown
        /// places pass so they are never dropped).
        /// </summary>
        static bool WithinHorizontal(Vector3 place, Vector3 at, float reachSq)
        {
            float dx = place.X - at.X, dz = place.Z - at.Z;
            return !(dx * dx + dz * dz > reachSq);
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
            var standing = StandingCells();
            var found = new List<int>(_unplaced);
            for (int x = cell.X - 1; x <= cell.X + 1; x++)
            {
                for (int z = cell.Z - 1; z <= cell.Z + 1; z++)
                    if (standing.TryGetValue((x, z), out var here)) found.AddRange(here);
            }

            found.Sort();
            var machines = new Machine[found.Count];
            var places = new Vector3[found.Count];
            for (int i = 0; i < found.Count; i++)
            {
                int idx = found[i];
                machines[i] = _machinesList[idx];
                places[i] = _places[idx];
            }

            return (machines, places);
        }

        /// <summary>
        /// Builds <see cref="_standing"/> lazily on the first unscoped query.
        /// </summary>
        Dictionary<(int, int), List<int>> StandingCells()
        {
            var map = Volatile.Read(ref _standing);
            if (map is not null) return map;

            lock (_standingGate)
            {
                if (_standing is not null) return _standing;

                map = new Dictionary<(int, int), List<int>>();
                for (int k = 0; k < _places.Length; k++)
                {
                    var p = _places[k];
                    if (float.IsNaN(p.X)) continue;

                    var c = ((int)Math.Floor(p.X / (double)_radius), (int)Math.Floor(p.Z / (double)_radius));
                    if (!map.TryGetValue(c, out var here)) map[c] = here = [];
                    here.Add(k);
                }

                Volatile.Write(ref _standing, map);
                return map;
            }
        }
    }
}
