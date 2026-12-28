using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// The complete building inventories the server's town food finders can visit, filtered once per look for any food.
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
    (long World, long Machines, long Layout) _stamp;

    /// <summary>
    /// Complete building inventories in registry order with their own or their host's town number.
    /// </summary>
    readonly List<Store> _eligible = [];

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
    /// Refreshes live contents once for all workers, including raw food for animals and races that eat it. The look moves no items.
    /// </summary>
    internal void Prepare(World world)
    {
        if (!Current(world)) Index(world);

        _all.Clear();
        _unassigned.Clear();
        foreach (var list in _outposts.Values) list.Clear();

        foreach (var store in _eligible)
        {
            if (store.Machine.Storage is not { } inventory) continue;
            if (!TownDutySystem.HasFood(inventory, animal: true, race: null)) continue;

            _all.Add(store);
            if (store.Town <= 0)
            {
                _unassigned.Add(store);
                continue;
            }

            if (!_outposts.TryGetValue(store.Town, out var stores)) _outposts.Add(store.Town, stores = []);

            stores.Add(store);
        }
    }

    /// <summary>
    /// A serial retry after a layout change must use the live machine list.
    /// </summary>
    internal bool Current(World world) => _stamp == (world.Epoch, world.Machines.Revision, world.Buildings.LayoutRevision);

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
    /// Virtual NPC machines have no registered building and cannot be food targets.
    /// </summary>
    void Index(World world)
    {
        _eligible.Clear();
        _outposts.Clear();
        foreach (var m in world.Machines.Inventories)
        {
            if (world.Buildings.Find(m.Site) is not { Complete: true } site) continue;

            _eligible.Add(new Store(m, site, TownLookup.MemberKey(world.Buildings, site)));
        }

        _stamp = (world.Epoch, world.Machines.Revision, world.Buildings.LayoutRevision);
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
