using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Membership stamp shared by town food and crop searches. Item and crop state are read separately on each pass.
/// </summary>
internal readonly record struct TownMachineLayout(long Epoch, long Machines, long Layout)
{
    /// <summary>
    /// Includes machine replacements and direct changes to site completion or membership.
    /// </summary>
    internal static TownMachineLayout Of(World world) => new(world.Epoch, world.Machines.Revision, world.Buildings.LayoutRevision);

    /// <summary>
    /// Release abandoned towns' lists after a layout change. Town numbers are not reused.
    /// </summary>
    internal static void Prune<T>(Dictionary<int, T> groups, Func<T, bool> empty)
    {
        foreach (var (town, group) in groups)
        {
            if (empty(group)) groups.Remove(town);
        }
    }
}

/// <summary>
/// The server's town inventories in machine order. Food finders check contents once per look and stash finders use all storage in their own town.
/// </summary>
internal sealed class TownFoodStores
{
    /// <summary>
    /// A complete machine's registered site and its own or its host's town number.
    /// </summary>
    internal readonly record struct Store(Machine Machine, BuildSite Site, int Town);

    /// <summary>
    /// The world, machine set and building layout represented here.
    /// </summary>
    readonly SettlementSites _layout = new();

    /// <summary>
    /// Complete building inventories in registry order with their own or their host's town number.
    /// </summary>
    readonly List<Store> _eligible = [];

    /// <summary>
    /// A player town's storage buildings for stashing loot or ditching goods, including empty stores.
    /// </summary>
    readonly Dictionary<int, List<Machine>> _storage = [];

    /// <summary>
    /// A search outside a town uses zone distance regardless of membership.
    /// </summary>
    readonly List<Store> _all = [];

    /// <summary>
    /// Buildings whose town is decided by where they stand, including storages in bought houses.
    /// </summary>
    readonly List<Store> _unassigned = [];

    /// <summary>
    /// Inventories explicitly attached to an outpost, even outside its radius.
    /// </summary>
    readonly Dictionary<int, List<Store>> _outposts = [];

    /// <summary>
    /// One bit per eligible machine, overwritten on each look because items can change without a layout edit.
    /// </summary>
    ulong[] _hasFood = [];

    /// <summary>
    /// Each worker flags changes to its own block. The ordered lists survive looks with the same food providers.
    /// </summary>
    bool[] _changed = [];

    /// <summary>
    /// The workers' inventory check, reused across looks.
    /// </summary>
    Action<int>? _scan;

    /// <summary>
    /// Refreshes live contents once for all workers, including raw food for animals and races that eat it. The look moves no items.
    /// </summary>
    internal void Prepare(World world)
    {
        bool changed = _layout.NeedsIndex(world, world.Machines.InventoriesRevision);
        if (changed) Index(world);

        int blocks = (_eligible.Count + ColumnBits.Word - 1) / ColumnBits.Word;
        if (_hasFood.Length < blocks)
        {
            _hasFood = new ulong[Math.Max(blocks, _hasFood.Length * 2)];
            _changed = new bool[_hasFood.Length];
        }

        world.ParallelFor(blocks, World.ParallelFromJobs, _scan ??= ScanBlock);
        if (!changed && !_changed.AsSpan(0, blocks).Contains(true)) return;

        _all.Clear();
        _unassigned.Clear();
        foreach (var list in _outposts.Values) list.Clear();

        // Distance and priority ties go to the earlier machine. Merge hits in registry order regardless of worker completion order.
        for (int block = 0; block < blocks; block++)
        {
            for (ulong bits = _hasFood[block]; bits != 0; bits &= bits - 1)
                Add(_eligible[block * ColumnBits.Word + BitOperations.TrailingZeroCount(bits)]);
        }

        if (changed) TownMachineLayout.Prune(_outposts, static list => list.Count == 0);
    }

    /// <summary>
    /// Tests up to one word of inventories on a worker. No storage hook runs in this pass.
    /// </summary>
    void ScanBlock(int block)
    {
        int start = block * ColumnBits.Word;
        int end = Math.Min(start + ColumnBits.Word, _eligible.Count);
        ulong bits = 0;
        for (int i = start; i < end; i++)
        {
            if (_eligible[i].Machine.Storage is not { } inventory) continue;
            if (TownDutySystem.HasFood(inventory, animal: true, race: null)) bits |= 1UL << (i - start);
        }

        _changed[block] = bits != _hasFood[block];
        _hasFood[block] = bits;
    }

    /// <summary>
    /// Adds one candidate to the global list and the list for searches involving its town.
    /// </summary>
    void Add(Store store)
    {
        _all.Add(store);
        if (store.Town <= 0)
        {
            _unassigned.Add(store);
            return;
        }

        if (!_outposts.TryGetValue(store.Town, out var stores)) _outposts.Add(store.Town, stores = []);

        stores.Add(store);
    }

    /// <summary>
    /// A serial retry after a layout change must use the live machine list.
    /// </summary>
    internal bool Current(World world) => _layout.Current(world, world.Machines.InventoriesRevision);

    /// <summary>
    /// Candidates in registry order. Buildings with no explicit town can belong to any town by position.
    /// </summary>
    internal Search Candidates(CampaignTown town)
    {
        if (town.IsNone) return new Search(_all);
        if (!_outposts.TryGetValue(town.PlayerTown, out var stores) || stores.Count == 0) return new Search(_unassigned);

        return new Search(stores, _unassigned);
    }

    /// <summary>
    /// Storage in one player town. Outside a current layout or with storage hooks the finder walks the live registry as usual.
    /// </summary>
    internal IReadOnlyList<Machine> StorageFor(World world, int town)
    {
        if (!Current(world) || world.StorageHooks.Active) return world.Machines.Stores;

        return _storage.TryGetValue(town, out var machines) ? machines : [];
    }

    /// <summary>
    /// Virtual NPC machines have no registered building and cannot be food targets.
    /// </summary>
    void Index(World world)
    {
        _layout.Clear();
        _eligible.Clear();
        foreach (var list in _storage.Values) list.Clear();

        foreach (var m in world.Machines.Inventories)
        {
            var site = world.Buildings.Find(m.Site);
            _layout.Watch(world.Buildings, m, site);
            if (site is not { Complete: true }) continue;

            int town = TownLookup.MemberKey(world.Buildings, site);
            _eligible.Add(new Store(m, site, town));

            if (town <= 0 || !m.IsStore) continue;
            if (!_storage.TryGetValue(town, out var machines)) _storage.Add(town, machines = []);

            machines.Add(m);
        }

        TownMachineLayout.Prune(_storage, static list => list.Count == 0);
    }

    /// <summary>
    /// A worker's allocation-free scan of one or two ordered lists. Ties keep the earlier machine, even across the two lists.
    /// </summary>
    internal struct Search(List<Store> stores, List<Store>? extra = null)
    {
        /// <summary>
        /// Next store in the main list.
        /// </summary>
        int _next;

        /// <summary>
        /// Next store whose membership depends on its position.
        /// </summary>
        int _other;

        /// <summary>
        /// Takes the earlier remaining machine in registry order.
        /// </summary>
        internal bool TryTake(out Store store)
        {
            if (extra is not null && _other < extra.Count
                && (_next == stores.Count || extra[_other].Machine.ListIndex < stores[_next].Machine.ListIndex))
            {
                store = extra[_other++];
                return true;
            }

            if (_next < stores.Count)
            {
                store = stores[_next++];
                return true;
            }

            store = default;
            return false;
        }
    }
}
