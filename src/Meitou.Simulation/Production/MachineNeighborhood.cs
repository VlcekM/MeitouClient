using System.Collections.Concurrent;
using System.Numerics;

namespace Meitou.Simulation.Production;

/// <summary>
/// Candidate machines in registry order for a fixed search radius. A query still checks exact reach, contents, ownership and reservations.
/// </summary>
sealed class MachineNeighborhood(float radius, bool registeredOnly = false)
{
    /// <summary>
    /// Registered access includes structural edits. Sources covers the part of the production site stamp outside the building registry.
    /// </summary>
    readonly record struct Stamp(long Epoch, long Machines, long Rentals, long Sources, long Access, int Moves);

    /// <summary>
    /// Publish the index and its last validated revisions together. A reader can finish with the previous snapshot.
    /// </summary>
    sealed record Snapshot(Stamp Stamp, Layout Layout)
    {
        /// <summary>
        /// A site journal cannot explain a change to the machine list, rental tenants or an unregistered source.
        /// Moved sites may be outside the registry, so always rebuild on a move.
        /// </summary>
        internal bool SameSources(Stamp now) =>
            Stamp.Epoch == now.Epoch && Stamp.Machines == now.Machines && Stamp.Rentals == now.Rentals && Stamp.Moves == now.Moves
            && (Layout.BuildingsOnly || Stamp.Sources == now.Sources);

        /// <summary>
        /// Fast path for the rest of the searches on this revision.
        /// </summary>
        internal bool Current(Stamp now) => Stamp.Access == now.Access && SameSources(now);
    }

    /// <summary>
    /// Publish complete maps only. Rebuilds serialize under <see cref="_buildGate"/> so parallel workers share one build instead of racing.
    /// </summary>
    volatile Snapshot? _snapshot;

    /// <summary>
    /// Read under the build lock. Each index can go several ticks between queries and consumes edits independently.
    /// </summary>
    readonly Construction.SiteChanges _changes = new();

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
    /// Keep a layout across edits to buildings with no machine. Check membership again after a move, tenant change or change of source.
    /// </summary>
    Layout LayoutOf(World world, long sites, IReadOnlyList<Machine> machines, long kindRevision)
    {
        long buildings = world.Buildings.Revision;

        // Different factions can take turns claiming the same rock in a single operator pass. Unregistered rocks are candidates for every
        // faction regardless of owner, so those claims leave every bucket intact.
        var now = new Stamp(world.Epoch, kindRevision, world.Players.InnRentals.TenantRevision, sites - buildings,
            world.Buildings.RegisteredAccessRevision, world.Buildings.Moves);
        var snapshot = _snapshot;
        if (snapshot is not null && snapshot.Current(now)) return snapshot.Layout;

        lock (_buildGate)
        {
            snapshot = _snapshot;
            if (snapshot is not null && snapshot.Current(now)) return snapshot.Layout;

            bool incremental = _changes.ReadIds(world.Buildings);
            var layout = incremental && snapshot is not null && snapshot.SameSources(now) && Unaffected(world)
                ? snapshot.Layout
                : Build(world, buildings, sites, machines);
            _snapshot = new Snapshot(now, layout);
            return layout;
        }
    }

    /// <summary>
    /// Machine removal or replacement advances the kind revision. A site with a surviving machine also matters when its building
    /// was removed, is not yet resolved or now resolves to a different owner. Require a journal entry for the revision change.
    /// </summary>
    bool Unaffected(World world)
    {
        if (_changes.Ids.Count == 0) return false;

        foreach (var id in _changes.Ids)
            if (world.Machines.Find(id) is not null) return false;

        return true;
    }

    /// <summary>
    /// Files each machine by owner (and inn rental tenant) and open-access spatial cell so faction-scoped searches skip other players' private bases.
    /// The full spatial cell map (<see cref="Layout.Around"/>) is built lazily only if an unscoped <see cref="Near"/> or <see cref="Within"/> query
    /// runs.
    /// </summary>
    Layout Build(World world, long buildings, long sites, IReadOnlyList<Machine> machines)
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
        bool buildingsOnly = true;
        var innRentals = world.Players.InnRentals;
        var production = registeredOnly ? null : world.SystemOf<ProductionSystem>();

        for (int k = 0; k < machines.Count; k++)
        {
            var m = machines[k];
            places[k] = new Vector3(float.NaN);
            var site = SiteOf(world, production, buildings, sites, m, out bool isRegistered);
            if (!isRegistered && !registeredOnly) buildingsOnly = false;
            if (site is null)
            {
                if (registeredOnly) continue;

                // Natural rock machines carry their immutable coordinates on Machine.Position even before site resolution.
                if (ProductionSystem.IsNatural(m.Site)) places[k] = m.Position;
                else unplaced.Add(k);

                nonRegistered.Add(k);
                continue;
            }

            places[k] = site.Position;
            if (!isRegistered && !ProductionSystem.IsTownWork(m.Site))
            {
                nonRegistered.Add(k);
                continue;
            }

            int owner = site.Owner;
            owners[k] = owner;
            AddOwner(byOwner, owner, k);

            if (isRegistered)
            {
                int tenant = innRentals.TenantOfSite(site.Id);
                tenants[k] = tenant;
                if (tenant >= 0 && tenant != owner) AddOwner(byOwner, tenant, k);
            }

            if (site.UseAccess == Data.Gameplay.AccessTier.Private) continue;

            var cell = Cell(site.Position);
            if (!openCells.TryGetValue(cell, out var open)) openCells[cell] = open = [];
            open.Add(k);
        }

        return new Layout(buildingsOnly, radius, machines, places, owners, tenants, openCells, byOwner, unplaced, nonRegistered);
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
        if (machine.Resolved is { } known && (known.Registered || !registeredOnly) && known.Current(buildings, sites))
        {
            isRegistered = known.Registered;
            return known.Site;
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
    (int X, int Z) Cell(Vector3 at) => CellOf(at, radius);

    /// <summary>
    /// Cell coordinates for both the open-access index and the full index.
    /// </summary>
    static (int X, int Z) CellOf(Vector3 at, double width) => ((int)Math.Floor(at.X / width), (int)Math.Floor(at.Z / width));

    /// <summary>
    /// The machines by the cell they stand in, as numbers in the list given, and the lists handed out so far. Safe from several threads.
    /// </summary>
    sealed class Layout
    {
        /// <summary>
        /// True when every machine in this layout resolved from <see cref="World.Buildings"/> (so fixture streaming and own-site additions cannot
        /// invalidate it).
        /// </summary>
        internal bool BuildingsOnly { get; }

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
        /// A layout of <paramref name="machines"/> in registry order.
        /// </summary>
        public Layout(bool buildingsOnly, float radius, IReadOnlyList<Machine> machines, Vector3[] places, int[] owners, int[] tenants,
            Dictionary<(int, int), List<int>> openCells, Dictionary<int, List<int>> byOwner, List<int> unplaced, List<int> nonRegistered)
        {
            BuildingsOnly = buildingsOnly;
            _radius = radius;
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
        /// Fills <paramref name="into"/> with machines accessible to <paramref name="owner"/> within horizontal squared distance
        /// <paramref name="reachSq"/> of <paramref name="at"/>, in registry order.
        /// </summary>
        public void CollectFor(int owner, bool includeOpen, Vector3 at, (int X, int Z) cell, float reachSq, List<Machine> into)
        {
            var own = _byOwner.GetValueOrDefault(owner);
            bool needOpen = includeOpen && _openCells.Count > 0;
            bool needNonReg = _nonRegistered.Count > 0;

            if (!needOpen && !needNonReg)
            {
                if (own is null) return;

                for (int i = 0; i < own.Count; i++)
                {
                    int idx = own[i];
                    if (WithinHorizontal(_places[idx], at, reachSq)) into.Add(_machinesList[idx]);
                }

                return;
            }

            var indices = s_indices ??= [];
            indices.Clear();
            int sources = needNonReg ? 1 : 0;
            if (own is not null) AddWithin(own, at, reachSq, indices);
            if (indices.Count > 0) sources++;
            if (needOpen) sources += AddOpen(owner, cell, at, reachSq, indices);
            if (needNonReg) AddWithin(_nonRegistered, at, reachSq, indices);

            if (sources > 1 && indices.Count > 1) indices.Sort();

            for (int i = 0; i < indices.Count; i++) into.Add(_machinesList[indices[i]]);
        }

        /// <summary>
        /// Adds other owners' open machines from the nine neighbouring cells.
        /// </summary>
        int AddOpen(int owner, (int X, int Z) cell, Vector3 at, float reachSq, List<int> indices)
        {
            int sources = 0;
            for (int x = cell.X - 1; x <= cell.X + 1; x++)
            {
                for (int z = cell.Z - 1; z <= cell.Z + 1; z++)
                {
                    if (!_openCells.TryGetValue((x, z), out var open)) continue;

                    AddWithin(open, at, reachSq, indices, owner);
                    sources++;
                }
            }

            return sources;
        }

        /// <summary>
        /// Each source is already in registry order. Open cells omit the machines also filed under the asking owner or tenant.
        /// </summary>
        void AddWithin(List<int> source, Vector3 at, float reachSq, List<int> indices, int omitOwner = -1)
        {
            for (int i = 0; i < source.Count; i++)
            {
                int idx = source[i];
                if (omitOwner >= 0 && (_owners[idx] == omitOwner || _tenants[idx] == omitOwner)) continue;

                if (WithinHorizontal(_places[idx], at, reachSq)) indices.Add(idx);
            }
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

                    var c = CellOf(p, _radius);
                    if (!map.TryGetValue(c, out var here)) map[c] = here = [];
                    here.Add(k);
                }

                Volatile.Write(ref _standing, map);
                return map;
            }
        }
    }
}
