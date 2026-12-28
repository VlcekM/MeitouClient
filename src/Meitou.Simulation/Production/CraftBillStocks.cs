using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// Groups machines by settlements with bills. Workers refresh totals before the tick thread visits benches in machine order.
/// </summary>
sealed class CraftBillStocks(ProductionSystem production)
{
    /// <summary>
    /// The owner's outpost or level town, falling back to the building housing an isolated bench or the bench itself.
    /// </summary>
    readonly record struct Settlement(int Owner, int Town, string? LevelTown, string? Isolated);

    /// <summary>
    /// The benches with bills, in machine order so a change of recipe binds their sections in the same order as before grouping.
    /// </summary>
    readonly List<(Machine Bench, CraftStock Stock)> _benches = [];

    /// <summary>
    /// Independent jobs, largest machine lists first so one large settlement does not start after the rest.
    /// </summary>
    readonly List<CraftStock> _jobs = [];

    /// <summary>
    /// Cached worker action shared by successive stock checks.
    /// </summary>
    Action<int>? _recount;

    /// <summary>
    /// One count shared by every bench in the same settlement.
    /// </summary>
    Dictionary<Settlement, CraftStock> _groups = [];

    /// <summary>
    /// The last grouping during a rebuild, so a change elsewhere in the world costs no new lists or counters here.
    /// </summary>
    Dictionary<Settlement, CraftStock> _previous = [];

    /// <summary>
    /// Unresolved sites, including worked rocks whose zone is not loaded yet.
    /// </summary>
    readonly List<(Machine, BuildSite?)> _pending = [];

    /// <summary>
    /// The machine set, site sources, registered owners, towns and parents, and changes of ownership of worked rocks outside the registry.
    /// </summary>
    (long Epoch, long Machines, long Sites, long Layout, long Access) _stamp;

    /// <summary>
    /// Counts all the settlements before any bench rebinds its inputs, which can move or drop ingredients.
    /// </summary>
    internal List<(Machine Bench, CraftStock Stock)> Count(World world, long sites)
    {
        var stamp = (world.Epoch, world.Machines.Revision, sites, world.Buildings.LayoutRevision, world.Buildings.AccessRevision);
        if (_stamp != stamp || !SameBenches(world) || !production.PendingSitesUnchanged(world, _pending))
        {
            Group(world);
            _stamp = stamp;
        }

        world.ParallelFor(_jobs.Count, World.ParallelFromJobs, _recount ??= Recount);

        return _benches;
    }

    /// <summary>
    /// Each worker owns a settlement, reads live quantities and touches only that settlement's cache.
    /// </summary>
    void Recount(int index) => _jobs[index].Recount();

    /// <summary>
    /// Queuing or cancelling the last bill can change the set of benches without changing any machine or site.
    /// </summary>
    bool SameBenches(World world)
    {
        int index = 0;
        var stations = world.Machines.CraftStations;
        for (int i = 0; i < stations.Count; i++)
        {
            var machine = stations[i];
            if (!HasBills(machine)) continue;
            if (index >= _benches.Count || _benches[index].Bench != machine) return false;

            index++;
        }

        return index == _benches.Count;
    }

    /// <summary>
    /// Fixed bills also show the settlement's available ingredients.
    /// </summary>
    static bool HasBills(Machine machine) => machine.Craft!.Queue.Exists(static job => job.Bill is not null);

    /// <summary>
    /// Indexes only settlements that need counts. With no bills even a layout change costs only a pass over crafting stations.
    /// </summary>
    void Group(World world)
    {
        _benches.Clear();
        _jobs.Clear();
        (_previous, _groups) = (_groups, _previous);
        _pending.Clear();

        foreach (var machine in world.Machines.CraftStations)
        {
            if (!HasBills(machine)) continue;

            var key = SettlementOf(world, machine);
            if (!_groups.TryGetValue(key, out var stock))
            {
                stock = _previous.GetValueOrDefault(key) ?? new CraftStock(machine.Craft!.BillStock, machine.Craft.GradedBillStock);
                stock.Machines.Clear();
                _groups.Add(key, stock);
                _jobs.Add(stock);
            }

            _benches.Add((machine, stock));
        }

        _previous.Clear();
        if (_benches.Count == 0) return;

        foreach (var machine in world.Machines.All)
        {
            if (!CraftStock.CanHoldStock(machine)) continue;
            if (_groups.TryGetValue(SettlementOf(world, machine), out var stock)) stock.Machines.Add(machine);
        }

        if (_jobs.Count >= World.ParallelFromJobs)
            _jobs.Sort(static (a, b) => b.Machines.Count.CompareTo(a.Machines.Count));
    }

    /// <summary>
    /// The settlement <paramref name="machine"/> counts in: its building's town, wherever in the building it stands. Keeps isolated machines together
    /// only when they share an owner and premises.
    /// </summary>
    Settlement SettlementOf(World world, Machine machine)
    {
        var site = production.TrackedSite(world, machine, _pending);
        if (site is not null)
        {
            // Furniture of a loaded save names no town of its own: it is in its building's.
            if (TownLookup.MemberKey(world.Buildings, site) is > 0 and var town) return new(site.Owner, town, null, null);
            if ((site.LevelTown ?? world.Buildings.TownRoot(site).LevelTown) is { Id: { } level }) return new(site.Owner, 0, level, null);
        }

        return new(site?.Owner ?? -1, 0, null, site?.Parent ?? machine.Site);
    }
}
