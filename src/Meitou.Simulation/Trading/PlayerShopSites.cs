using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The complete, standing shop counters (<see cref="PlayerShops.CounterOf"/>) and shop-stock storages (<see cref="PlayerShops.ShopStorageOf"/>) of
/// the human factions <see cref="Players"/>, each faction's in the order of its buildings. The town and outpost shops share this selection
/// (<see cref="PlayerShops.ByBuilding"/>, <see cref="PlayerShops.InBuiltBuildings"/>).
/// Derived, not saved or hashed.
/// </summary>
sealed class PlayerShopSites
{
    /// <summary>
    /// Empty lists shared by factions without shop sites.
    /// </summary>
    static readonly Sites NoSites = new();

    /// <summary>
    /// Each faction's shop counters and shop-stock storages, by faction.
    /// </summary>
    readonly Dictionary<int, Sites> _of = [];

    /// <summary>
    /// Finds the shop counters and shop-stock storages of <paramref name="players"/> in <paramref name="world"/>'s buildings.
    /// </summary>
    public PlayerShopSites(World world, int[] players)
    {
        Players = players;
        foreach (int player in players) _of.TryAdd(player, NoSites);

        foreach (var site in world.ShopCounters.Of(world)) NoteCounter(world, site);
        NoteStock(world);
    }

    /// <summary>
    /// The human factions looked at, in the order they were given.
    /// </summary>
    public int[] Players { get; }

    /// <summary>
    /// Only factions with counters can contribute shops. Keep the order of <see cref="Players"/> when merging their inventories.
    /// </summary>
    public IEnumerable<int> Sellers()
    {
        foreach (int player in Players)
            if (CountersOf(player).Count > 0) yield return player;
    }

    /// <summary>
    /// The site ids of every human faction's shop counters that sell to townsfolk (<see cref="Exchange.SellsToTownsfolk"/>), by the key of the
    /// building each stands in (<see cref="PlayerShops.BuildingOf(World, BuildSite)"/>), in the order of the buildings: where a shopper of that
    /// building may go.
    /// </summary>
    public Dictionary<string, List<string>> CounterIds { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The shop counters of <paramref name="player"/> (site and storage), in the order of its buildings.
    /// </summary>
    public List<(BuildSite Site, Inventory Storage)> CountersOf(int player) => _of.GetValueOrDefault(player, NoSites).Counters;

    /// <summary>
    /// The shop-stock storages of <paramref name="player"/> (site and storage), in the order of its buildings.
    /// </summary>
    public List<(BuildSite Site, Inventory Storage)> StockOf(int player) => _of.GetValueOrDefault(player, NoSites).Stock;

    /// <summary>
    /// Only human owners of candidate machines need their own lists.
    /// </summary>
    Sites? ForOwner(int owner)
    {
        if (!_of.TryGetValue(owner, out var of)) return null;
        if (!ReferenceEquals(of, NoSites)) return of;

        return _of[owner] = new Sites();
    }

    /// <summary>
    /// Record a counter under its current owner and, when selling to townsfolk, under its building.
    /// </summary>
    void NoteCounter(World world, BuildSite site)
    {
        if (ForOwner(site.Owner) is not { } of) return;
        if (PlayerShops.CounterOf(world, site, site.Owner) is not { } counter) return;

        of.Counters.Add((site, counter));
        if (!world.Players.Exchange.SellsToTownsfolk(world, site)) return;

        string key = PlayerShops.BuildingOf(world, site);
        (CounterIds.TryGetValue(key, out var ids) ? ids : CounterIds[key] = []).Add(site.Id);
    }

    /// <summary>
    /// The stock toggle can change without a new machine. Resolve marked stores in building order before checking live access and ownership.
    /// </summary>
    void NoteStock(World world)
    {
        OrderedSites? marked = null;
        var stores = world.Machines.Stores;
        for (int i = 0; i < stores.Count; i++)
            if (stores[i].ShopStock) (marked ??= new()).Ids.Add(stores[i].Site);

        if (marked is null) return;

        marked.Collect(world.Buildings);
        foreach (var site in marked.Sites)
        {
            if (ForOwner(site.Owner) is not { } of) continue;
            if (PlayerShops.ShopStorageOf(world, site, site.Owner) is { } stock) of.Stock.Add((site, stock));
        }
    }

    /// <summary>
    /// One faction's shop counters and shop-stock storages, each in the order of its buildings.
    /// </summary>
    sealed class Sites
    {
        /// <summary>
        /// The shop counters: site and storage.
        /// </summary>
        public List<(BuildSite Site, Inventory Storage)> Counters { get; } = [];

        /// <summary>
        /// The shop-stock storages: site and storage.
        /// </summary>
        public List<(BuildSite Site, Inventory Storage)> Stock { get; } = [];
    }
}
