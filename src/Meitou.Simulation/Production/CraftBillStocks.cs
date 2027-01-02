using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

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
    /// The machines of those benches' settlements by site, each with the settlement's count.
    /// </summary>
    readonly Dictionary<string, (Machine Machine, CraftStock Stock)> _machineAt = new(StringComparer.Ordinal);

    /// <summary>
    /// Stock targets in registry and queue order. Edits can replace jobs directly without bumping a queue revision.
    /// </summary>
    readonly List<(Machine Bench, CraftJob Job)> _targets = [];

    /// <summary>
    /// The records any stock bill makes. Rebuilt on regroup or a change to the targets.
    /// </summary>
    readonly HashSet<string> _stocked = new(StringComparer.Ordinal);

    /// <summary>
    /// Destinations resolved for each character slot. A new occupant may reuse the answer only for identical sites, jobs and reach.
    /// </summary>
    CraftBillWork?[] _work = [];

    /// <summary>
    /// By item record: the stock that character's stacks of it count to, null for none.
    /// </summary>
    readonly Dictionary<string, CraftStock?> _held = new(StringComparer.Ordinal);

    /// <summary>
    /// The answers of <see cref="ProductionSystem.KeepsMade"/> during one count: the same for all of a faction's people at a bench, unless a mod's
    /// storage rule tells them apart.
    /// </summary>
    readonly Dictionary<(Machine Bench, string Record, int Faction, HaulReach? Reach), bool> _kept = [];

    /// <summary>
    /// Trips are stable only until the first bench rebinds. Even a second count in the same tick needs a fresh view.
    /// </summary>
    readonly HaulClaims.Deliveries _trips = new();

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
    /// Stock-bearing rocks and the settlement counting each, null when the rock's settlement has no bills.
    /// </summary>
    readonly List<(Machine Machine, BuildSite Site, CraftStock? Stock)> _rocks = [];

    /// <summary>
    /// The machine set, site sources, registered owners, towns and parents.
    /// </summary>
    readonly SettlementSites _layout = new();

    /// <summary>
    /// Includes claims of worked rocks outside the registry, which can move between settlements without a layout change.
    /// </summary>
    long _access;

    /// <summary>
    /// Counts all the settlements before any bench rebinds its inputs, which can move or drop ingredients.
    /// </summary>
    internal List<(Machine Bench, CraftStock Stock)> Count(World world, long sites)
    {
        var buildings = world.Buildings;
        long access = buildings.AccessRevision;

        // The journal handles the registry part of SiteStamp. A change to a source outside it still needs a fresh grouping.
        long sources = sites - buildings.Revision;
        if (_layout.NeedsIndex(world, world.Machines.StockRevision, sources)
            || !SameBenches(world) || !production.PendingSitesUnchanged(world, _pending)
            || _access != access && !SameRockGroups(world))
        {
            Group(world);
            ListStocked();
        }

        _access = access;
        CountCarried(world);
        world.ParallelFor(_jobs.Count, World.ParallelFromJobs, _recount ??= Recount);

        return _benches;
    }

    /// <summary>
    /// Lists for each settlement what its people hold of the goods its stock bills make (<see cref="StockOf"/>): out of the bench and not yet in a
    /// storage, a bill would make them again (#4316). Every tick, over the player characters; nothing without a stock bill.
    /// </summary>
    void CountCarried(World world)
    {
        foreach (var stock in _jobs) stock.Carried.Clear();
        if (_stocked.Count == 0) return;

        _trips.Reset();

        _kept.Clear();
        var table = world.Characters;
        if (_work.Length < table.HighWater) Array.Resize(ref _work, Math.Max(table.HighWater, _work.Length * 2));

        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { Inventory: { } inv } cold) continue;
            if (cold.HaulSite is null && cold.OperateSite is null && cold.Jobs.Count == 0) continue;

            var work = _work[i] ??= new CraftBillWork();
            if (!work.Contributes(cold, _machineAt)) continue;

            var bag = inv.Backpack?.Contents;
            _held.Clear();
            CountCarried(world, cold, work, inv.Items);
            if (bag is not null) CountCarried(world, cold, work, bag.Items);
        }
    }

    /// <summary>
    /// Rebuild the settlement and world filters after the list of active stock targets changes.
    /// </summary>
    void ListStocked()
    {
        foreach (var stock in _jobs) stock.Stocked.Clear();
        _stocked.Clear();
        _targets.Clear();
        foreach (var (bench, stock) in _benches)
        {
            foreach (var job in bench.Craft!.Queue)
            {
                if (job.Bill?.Settings.StockTarget is null) continue;

                _targets.Add((bench, job));
                stock.Stocked.Add(job.Option.Item);
                _stocked.Add(job.Option.Item);
            }
        }
    }

    /// <summary>
    /// Adds loose stacks to their settlement's stock. Recheck delivery, use and storage availability once per item record across both grids.
    /// </summary>
    void CountCarried(World world, CharacterCold cold, CraftBillWork work, List<ItemInstance> items)
    {
        foreach (var item in items)
        {
            if (!ProductionSystem.IsLoose(item) || !_stocked.Contains(item.Record)) continue;

            if (!_held.TryGetValue(item.Record, out var stock)) _held.Add(item.Record, stock = StockOf(world, cold, work, item));
            stock?.Carried.Add(item);
        }
    }

    /// <summary>
    /// The stock <paramref name="item"/>, a loose stack <paramref name="cold"/> carries, counts to: of the settlement it brings it to
    /// (<see cref="ProductionSystem.Brings"/>), of the machine it works at when that uses it up, or of a bench of its that makes it for a stock bill
    /// while no storage takes it (<see cref="ProductionSystem.KeepsMade"/>). Other goods are the character's own, and what a storage has room for
    /// goes there with the next trip: counted now, it could keep another bench waiting for it.
    /// </summary>
    CraftStock? StockOf(World world, CharacterCold cold, CraftBillWork work, ItemInstance item)
    {
        if (work.Bound is { } bound && bound.Stock.Stocked.Contains(item.Record) && ProductionSystem.Brings(world, cold, bound.Machine, item))
            return bound.Stock;
        if (work.At is { } at && at.Stock.Stocked.Contains(item.Record) && ProductionSystem.UsesUp(at.Machine, item.Record)) return at.Stock;

        foreach (var (bench, stock, reach) in work.Benches)
        {
            if (stock.Stocked.Contains(item.Record) && KeepsMade(world, cold, bench, item, reach)) return stock;
        }

        return null;
    }

    /// <summary>
    /// <see cref="ProductionSystem.KeepsMade"/>, asked once a count for each bench and item kind: it looks at every storage in range.
    /// </summary>
    bool KeepsMade(World world, CharacterCold cold, Machine bench, ItemInstance item, HaulReach? reach)
    {
        if (world.StorageHooks.Active) return production.KeepsMade(world, cold, bench, item, reach);

        var key = (bench, item.Record, cold.Faction, reach);
        if (!_kept.TryGetValue(key, out bool keeps))
        {
            var trips = world.DitchItemFilters.Active ? null : _trips;
            keeps = production.KeepsMade(world, cold, bench, item, reach, trips);
            _kept.Add(key, keeps);
        }

        return keeps;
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
        int target = 0;
        bool sameTargets = true;
        var stations = world.Machines.CraftStations;
        for (int i = 0; i < stations.Count; i++)
        {
            var machine = stations[i];
            if (!HasBills(machine)) continue;
            if (index >= _benches.Count || _benches[index].Bench != machine) return false;

            index++;

            if (!sameTargets) continue;
            foreach (var job in machine.Craft!.Queue)
            {
                if (job.Bill?.Settings.StockTarget is null) continue;
                if (target >= _targets.Count || _targets[target] != (machine, job))
                {
                    sameTargets = false;
                    break;
                }

                target++;
            }
        }

        if (index != _benches.Count) return false;
        if (!sameTargets || target != _targets.Count) ListStocked();
        return true;
    }

    /// <summary>
    /// Fixed bills also show the settlement's available ingredients.
    /// </summary>
    static bool HasBills(Machine machine) => machine.Craft!.Queue.Exists(static job => job.Bill is not null);

    /// <summary>
    /// Several factions can claim the same rock in one operator pass. Only a change of the stock that counts it requires regrouping.
    /// </summary>
    bool SameRockGroups(World world)
    {
        foreach (var (machine, site, stock) in _rocks)
        {
            if (_groups.GetValueOrDefault(SettlementOf(world, machine, site)) != stock) return false;
        }

        return true;
    }

    /// <summary>
    /// Indexes only settlements that need counts. With no bills even a layout change costs only a pass over crafting stations.
    /// </summary>
    void Group(World world)
    {
        _layout.Clear();
        _benches.Clear();
        _machineAt.Clear();
        foreach (var work in _work) work?.Clear();
        _jobs.Clear();
        (_previous, _groups) = (_groups, _previous);
        _pending.Clear();
        _rocks.Clear();

        foreach (var machine in world.Machines.CraftStations)
        {
            if (!HasBills(machine)) continue;

            var key = SettlementOf(world, machine, production.TrackedSite(world, machine, _pending));
            if (!_groups.TryGetValue(key, out var stock))
            {
                stock = _previous.GetValueOrDefault(key) ?? new CraftStock(machine.Craft!.BillStock, machine.Craft.GradedBillStock);
                stock.Machines.Clear();
                _groups.Add(key, stock);
                _jobs.Add(stock);
            }

            _benches.Add((machine, stock));
            _machineAt[machine.Site] = (machine, stock);
        }

        _previous.Clear();
        if (_benches.Count != 0) GroupMachines(world);
    }

    /// <summary>
    /// Adds stock sources in machine order. A rock outside every counted settlement can later be claimed by one of them.
    /// </summary>
    void GroupMachines(World world)
    {
        foreach (var machine in world.Machines.All)
        {
            if (!CraftStock.CanHoldStock(machine)) continue;

            var site = production.TrackedSite(world, machine, _pending);
            _layout.Watch(world.Buildings, machine, site);
            var stock = _groups.GetValueOrDefault(SettlementOf(world, machine, site));
            if (site is not null && ProductionSystem.IsNatural(machine.Site)) _rocks.Add((machine, site, stock));
            if (stock is null) continue;

            stock.Machines.Add(machine);
            _machineAt[machine.Site] = (machine, stock);
        }

        if (_jobs.Count >= World.ParallelFromJobs)
            _jobs.Sort(static (a, b) => b.Machines.Count.CompareTo(a.Machines.Count));
    }

    /// <summary>
    /// The settlement <paramref name="machine"/> counts in: its building's town, wherever in the building it stands. Keeps isolated machines together
    /// only when they share an owner and premises.
    /// </summary>
    static Settlement SettlementOf(World world, Machine machine, BuildSite? site)
    {
        if (site is not null)
        {
            // Furniture of a loaded save names no town of its own: it is in its building's.
            if (TownLookup.MemberKey(world.Buildings, site) is > 0 and var town) return new(site.Owner, town, null, null);
            if ((site.LevelTown ?? world.Buildings.TownRoot(site).LevelTown) is { Id: { } level }) return new(site.Owner, 0, level, null);
        }

        return new(site?.Owner ?? -1, 0, null, site?.Parent ?? machine.Site);
    }
}
