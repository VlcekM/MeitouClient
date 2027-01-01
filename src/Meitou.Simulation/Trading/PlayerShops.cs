using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Shop counter sites shared by the listings and signs in building order. A counter may be installed after its site was registered.
/// </summary>
internal sealed class ShopCounterSites
{
    /// <summary>
    /// Reused selection of the counters, regardless of owner or current state.
    /// </summary>
    readonly OrderedSites _counters = new();

    /// <summary>
    /// Structural revisions of the two registries at the last selection.
    /// </summary>
    (long Buildings, long Machines) _stamp = (-1, -1);

    /// <summary>
    /// The distinct sites in this world now. Serial readers check eligibility live with <see cref="PlayerShops.CounterOf"/>.
    /// </summary>
    internal ReadOnlySpan<BuildSite> Of(World world)
    {
        var stamp = (world.Buildings.Revision, world.Machines.Revision);
        if (stamp != _stamp)
        {
            _counters.Clear();
            var machines = world.Machines.Counters;
            for (int i = 0; i < machines.Count; i++) _counters.Ids.Add(machines[i].Site);

            _counters.Collect(world.Buildings);
            _stamp = stamp;
        }

        return CollectionsMarshal.AsSpan(_counters.Sites);
    }
}

/// <summary>
/// A building of a town that the player owns, as a shop for the town's shoppers (docs/game/ai-tasks.md "Town goals", 118 Shopping): the original's
/// shop test (<c>Building::isAShop</c>) has a branch for a building of the player's faction (<b>Observed</b>, disassembly): one with an interior,
/// holding a shop counter (function 9), and public is a shop with no residents needed. The goods for sale are what the shop counters the player
/// built inside it hold, plus any complete storages the player marked as shop stock (<see cref="Machine.ShopStock"/>) in the same building or, for
/// an outpost shop, the same player outpost. Confirmed in the original (1.0.68): a townsperson of Squin bought from a Shop Counter the player built
/// in a house bought there and set public. A building the player built in an outpost is a shop of that outpost the same way, for shoppers standing
/// in it.
/// </summary>
static class PlayerShops
{
    /// <summary>
    /// The storages of the complete, standing shop counters <paramref name="player"/> (a faction) built inside buildings, together with any
    /// shop-stock storages (<see cref="Machine.ShopStock"/>) inside those same buildings, by the building's key, in the order of the player's
    /// buildings: from the counters and storages a refresh found in one pass over the buildings (<paramref name="sites"/>).
    /// </summary>
    public static Dictionary<string, List<Inventory>> ByBuilding(World world, PlayerShopSites sites, int player)
    {
        var counters = new Dictionary<string, List<Inventory>>(StringComparer.Ordinal);

        foreach (var (site, storage) in sites.CountersOf(player))
        {
            if (!world.Players.Exchange.SellsToTownsfolk(world, site)) continue;

            string key = BuildingOf(world, site);
            (counters.TryGetValue(key, out var list) ? list : counters[key] = []).Add(storage);
        }

        if (counters.Count == 0) return counters;

        foreach (var (site, storage) in sites.StockOf(player))
        {
            if (site.Parent is null) continue;

            if (counters.TryGetValue(BuildingOf(world, site), out var list)) list.Add(storage);
        }

        return counters;
    }

    /// <summary>
    /// The storages of the complete, standing shop counters <paramref name="player"/> built inside buildings it also built (an outpost's) with
    /// townsfolk sales enabled, together with any shop-stock storages (<see cref="Machine.ShopStock"/>) in the same building or the same player
    /// outpost, by the site id of the building each counter stands in, in the order of the player's buildings: from the counters and storages a
    /// refresh found in one pass over the buildings (<paramref name="sites"/>).
    /// </summary>
    public static Dictionary<string, List<Inventory>> InBuiltBuildings(World world, PlayerShopSites sites, int player)
    {
        var counters = new Dictionary<string, List<Inventory>>(StringComparer.Ordinal);
        var hostTowns = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (site, storage) in sites.CountersOf(player))
        {
            if (!world.Players.Exchange.SellsToTownsfolk(world, site)) continue;
            if (world.Buildings.Find(site.Parent!) is not { } host) continue;

            string hostId = site.Parent!;
            if (!counters.TryGetValue(hostId, out var list))
            {
                counters[hostId] = list = [];
                hostTowns[hostId] = TownLookup.MemberKey(world.Buildings, host);
            }

            list.Add(storage);
        }

        if (counters.Count == 0) return counters;

        foreach (var (site, storage) in sites.StockOf(player))
        {
            if (site.Parent is not null && counters.TryGetValue(site.Parent, out var direct)) direct.Add(storage);

            int storageTown = TownLookup.MemberKey(world.Buildings, site);
            if (storageTown <= 0) continue;

            foreach (var (hostId, town) in hostTowns)
                if (town == storageTown && hostId != site.Parent) counters[hostId].Add(storage);
        }

        return counters;
    }

    /// <summary>
    /// The shop counters <paramref name="player"/> built inside <paramref name="building"/> that allow selling to townsfolk, followed by any
    /// shop-stock storages (<see cref="Machine.ShopStock"/>) linked to such a counter, each its site id, storage, and the counter supplying custom
    /// prices. None when the building is not owned by <paramref name="player"/> or has no counter enabled for townsfolk sales.
    /// </summary>
    internal static IEnumerable<(string Site, Inventory Storage, Counter PriceCounter)> TownsfolkSellers(World world, TownBuilding building,
        int player)
    {
        if (building.RuntimeKey is { } id && world.Buildings.Find(id) is { } built)
            return built.Owner == player ? TownsfolkInBuilt(world, built, player) : [];

        return world.Fixtures.OwnsBuilding(building.Key, player) ? TownsfolkInTownBuilding(world, building, player) : [];
    }

    /// <summary>
    /// The shop counters <paramref name="player"/> built inside <paramref name="building"/>, followed by any shop-stock storages
    /// (<see cref="Machine.ShopStock"/>) linked to it, each its site id and storage, in the order of the player's buildings; none for a building
    /// the player does not own. A building the player built stands in for itself by its site id (<see cref="TownBuilding.RuntimeKey"/>).
    /// </summary>
    public static IEnumerable<(string Site, Inventory Storage)> Counters(World world, TownBuilding building, int player) =>
        TownsfolkSellers(world, building, player).Select(static s => (s.Site, s.Storage));

    /// <summary>
    /// Groups complete standing shop-stock storages by building and outpost, once per owner with an open counter in <see cref="MarketListings.All"/>.
    /// </summary>
    internal sealed class ShopStockIndex
    {
        /// <summary>
        /// Owners whose buildings this market refresh has already checked, including those with no shop stock.
        /// </summary>
        readonly HashSet<int> _indexed = [];

        /// <summary>
        /// Shop-stock storages indexed by (owner, building key).
        /// </summary>
        readonly Dictionary<(int Owner, string Building), List<(BuildSite Site, Machine Machine)>> _byBuilding = [];

        /// <summary>
        /// Shop-stock storages indexed by (owner, outpost number).
        /// </summary>
        readonly Dictionary<(int Owner, int Town), List<(BuildSite Site, Machine Machine)>> _byTown = [];

        /// <summary>
        /// Visits only this owner's buildings, in registry order so each counter draws on storages in the same order as before.
        /// </summary>
        void IndexOwner(World world, int owner)
        {
            foreach (var site in world.Buildings.OwnedBy(owner))
            {
                if (ShopStorageMachineOf(world, site, owner) is not { } machine) continue;

                if (site.Parent is not null)
                {
                    var key = (site.Owner, BuildingOf(world, site));
                    if (!_byBuilding.TryGetValue(key, out var list)) _byBuilding[key] = list = [];
                    list.Add((site, machine));
                }

                int town = TownLookup.MemberKey(world.Buildings, site);
                if (town > 0)
                {
                    var key = (site.Owner, town);
                    if (!_byTown.TryGetValue(key, out var list)) _byTown[key] = list = [];
                    list.Add((site, machine));
                }
            }
        }

        /// <summary>
        /// Returns all inventories available to <paramref name="counter"/> using the prebuilt index.
        /// </summary>
        internal List<(Inventory Grid, Machine? Storage)> StockOf(World world, BuildSite counter, Inventory counterStock)
        {
            if (_indexed.Add(counter.Owner)) IndexOwner(world, counter.Owner);

            var list = new List<(Inventory, Machine?)> { (counterStock, null) };
            string building = BuildingOf(world, counter);
            int shopTown = TownLookup.MemberKey(world.Buildings, counter);

            HashSet<BuildSite>? seen = null;
            if (_byBuilding.TryGetValue((counter.Owner, building), out var inBuilding))
            {
                for (int i = 0; i < inBuilding.Count; i++)
                {
                    var (site, machine) = inBuilding[i];
                    if (site == counter) continue;

                    list.Add((machine.Storage!, machine));
                    if (shopTown > 0) (seen ??= []).Add(site);
                }
            }

            if (shopTown > 0 && _byTown.TryGetValue((counter.Owner, shopTown), out var inTown))
            {
                for (int i = 0; i < inTown.Count; i++)
                {
                    var (site, machine) = inTown[i];
                    if (site == counter || (seen is not null && seen.Contains(site))) continue;

                    list.Add((machine.Storage!, machine));
                }
            }

            return list;
        }
    }

    /// <summary>
    /// All inventories available to a player shop counter <paramref name="counter"/>: its own storage <paramref name="counterStock"/> first,
    /// followed by every complete, standing shop-stock storage (<see cref="Machine.ShopStock"/>) of the same owner in the same building or, for an
    /// outpost shop, in the same player outpost.
    /// </summary>
    internal static List<(Inventory Grid, Machine? Storage)> StockOf(World world, BuildSite counter, Inventory counterStock)
    {
        var list = new List<(Inventory, Machine?)> { (counterStock, null) };
        string building = BuildingOf(world, counter);
        int shopTown = TownLookup.MemberKey(world.Buildings, counter);

        foreach (var site in world.Buildings.OwnedBy(counter.Owner))
        {
            if (site == counter || ShopStorageMachineOf(world, site, counter.Owner) is not { } machine) continue;

            bool sameBuilding = site.Parent is not null && BuildingOf(world, site) == building;
            bool sameOutpost = shopTown > 0 && TownLookup.MemberKey(world.Buildings, site) == shopTown;
            if (sameBuilding || sameOutpost) list.Add((machine.Storage!, machine));
        }

        return list;
    }

    /// <summary>
    /// The townsfolk-enabled shop counters <paramref name="player"/> built inside <paramref name="host"/>, followed by any shop-stock storages in
    /// <paramref name="host"/> or its player outpost when at least one counter allows townsfolk sales: site id, storage, and price counter.
    /// </summary>
    static IEnumerable<(string Site, Inventory Storage, Counter PriceCounter)> TownsfolkInBuilt(World world, BuildSite host, int player)
    {
        string id = host.Id;
        Counter? primary = null;
        foreach (var site in world.Buildings.All)
        {
            if (site.Parent != id || CounterOf(world, site, player) is not { } storage) continue;
            if (world.Players.Exchange.TownsfolkCounterOf(world, site) is not { } counter) continue;

            primary ??= counter;
            yield return (site.Id, storage, counter);
        }

        if (primary is null) yield break;

        int shopTown = TownLookup.MemberKey(world.Buildings, host);
        foreach (var site in world.Buildings.All)
        {
            if (ShopStorageOf(world, site, player) is not { } storage) continue;
            if (site.Parent == id || shopTown > 0 && TownLookup.MemberKey(world.Buildings, site) == shopTown)
                yield return (site.Id, storage, primary);
        }
    }

    /// <summary>
    /// The townsfolk-enabled shop counters <paramref name="player"/> built inside the town building <paramref name="building"/>, followed by any
    /// shop-stock storages inside it when at least one counter allows townsfolk sales: site id, storage, and price counter.
    /// </summary>
    static IEnumerable<(string Site, Inventory Storage, Counter PriceCounter)> TownsfolkInTownBuilding(World world, TownBuilding building, int player)
    {
        string key = building.Key;
        Counter? primary = null;
        foreach (var site in world.Buildings.All)
        {
            if (CounterOf(world, site, player) is not { } storage || TownLookup.ParentKeyOf(world, site) != key) continue;
            if (world.Players.Exchange.TownsfolkCounterOf(world, site) is not { } counter) continue;

            primary ??= counter;
            yield return (site.Id, storage, counter);
        }

        if (primary is null) yield break;

        foreach (var site in world.Buildings.All)
        {
            if (ShopStorageOf(world, site, player) is { } storage && TownLookup.ParentKeyOf(world, site) == key)
                yield return (site.Id, storage, primary);
        }
    }

    /// <summary>
    /// The key of the building shop counter <paramref name="counter"/> stands in: a building a player built by its site id, a town building by its
    /// full key (the parent is the town building's instance id, or, from the original's save, its full key).
    /// </summary>
    internal static string BuildingOf(World world, BuildSite counter) => TownLookup.ParentKeyOf(world, counter) ?? counter.Parent!;

    /// <summary>
    /// The shown name of building <paramref name="building"/> (a shop's <see cref="BuildingOf"/> key, a town house, a built site's id): a town
    /// building's custom name, else its name; a built building's custom name, else its record's shown name.
    /// </summary>
    internal static string NameOf(World world, string building)
    {
        if (world.Fixtures.PropertyName(building) is { } house) return house;

        return world.Buildings.Find(building) is { } site ? site.CustomName ?? world.ShownName("place", site.Record, site.Name) : building;
    }

    /// <summary>
    /// Where shop building <paramref name="building"/> stands; null when it is neither a town property nor a site.
    /// </summary>
    internal static Vector3? PositionOf(World world, string building) =>
        world.Fixtures.PropertyPosition(building) ?? world.Buildings.Find(building)?.Position;

    /// <summary>
    /// The storage of <paramref name="site"/> when it is a complete, standing shop counter <paramref name="player"/> built inside a building.
    /// </summary>
    internal static Inventory? CounterOf(World world, BuildSite site, int player)
    {
        if (player < 0 || !site.Complete || site.Destroyed || site.Hibernated || site.Owner != player || site.Parent is null) return null;

        return world.Machines.Find(site.Id) is { Data.Function: TownBuildings.ShopFunction, Storage: { } storage } ? storage : null;
    }

    /// <summary>
    /// The storage of <paramref name="site"/> when it is a complete, standing storage <paramref name="player"/> marked as shop stock
    /// (<see cref="Machine.ShopStock"/>).
    /// </summary>
    internal static Inventory? ShopStorageOf(World world, BuildSite site, int player) =>
        ShopStorageMachineOf(world, site, player)?.Storage;

    /// <summary>
    /// The machine of <paramref name="site"/> when it is a complete, standing storage <paramref name="player"/> marked as shop stock
    /// (<see cref="Machine.ShopStock"/>) and does not rent out: what a tenant keeps there is not the shop's to sell.
    /// </summary>
    static Machine? ShopStorageMachineOf(World world, BuildSite site, int player)
    {
        if (player < 0 || !site.Complete || site.Destroyed || site.Hibernated || site.Owner != player) return null;
        if (world.Players.InnRentals.IsBlockedFor(site.Id, player)) return null;

        return world.Machines.Find(site.Id) is { Data.IsStorage: true, ShopStock: true, Storage: not null } machine ? machine : null;
    }
}
