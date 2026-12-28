using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// One player shop (docs/simulation.md "Player shops in town"): a building a human faction holds with a shop counter of its own inside, published to
/// every viewer for the town notice.
/// </summary>
/// <param name="Building">The building's outline key: a town building's key, or the site id of a building a player built.</param>
/// <param name="Name">The building's shown name, its custom name first (<see cref="PlayerShops.NameOf"/>).</param>
/// <param name="OwnerFaction">The owning human faction's index.</param>
/// <param name="OwnerName">The owning faction's shown name.</param>
/// <param name="Position">Where the building stands; its height is the floor its outline stops at.</param>
/// <param name="Town">The town it stands in: an outpost's positive number, <c>-(site + 1)</c> for a placed town, 0 for none.</param>
/// <param name="TownName">The town's name.</param>
/// <param name="TownPosition">The town's centre.</param>
/// <param name="TownRadius">The town's radius.</param>
public sealed record PlayerShopListing(string Building, string Name, int OwnerFaction, string OwnerName, Vector3 Position, int Town,
    string TownName, Vector3 TownPosition, float TownRadius)
{
    /// <summary>
    /// The faction that owns the town (<see cref="MarketListings.ResolvePlace"/>): an outpost's owner, a placed town's faction; -1 for none.
    /// </summary>
    public int TownOwner { get; init; } = -1;
}

/// <summary>
/// The world's player shops (<see cref="WorldSnapshot.PlayerShops"/>): every building with a complete, standing shop counter its human owner built
/// inside, with or without anything priced; none while the server turns player shops off. Made again only when the buildings, the custom names of
/// town buildings or the roster changed.
/// </summary>
internal sealed class PlayerShopListings
{
    /// <summary>
    /// The building registry version, custom name revision, roster version and (when abandoned-shop suspension is enabled) exchange version the list
    /// was made at.
    /// </summary>
    (long Buildings, long Names, int Roster, int Shops) _madeAt = (-1, -1, -1, -1);

    /// <summary>
    /// The list as last made.
    /// </summary>
    IReadOnlyList<PlayerShopListing> _list = [];

    /// <summary>
    /// The player shops now, the same list while nothing they depend on changed.
    /// </summary>
    internal IReadOnlyList<PlayerShopListing> Published(World world, PopulationData? data)
    {
        if (data is null || world.Settings.Server is null || world.Players.Mode != Player.PlayerMode.FreeClans
            || world.Players.Exchange.Disabled) return [];

        int shops = world.Settings.Server is { SuspendAbandonedShops: true } ? world.Players.Exchange.ShopVersion : 0;
        var stamp = (world.Buildings.Version, world.Fixtures.CustomNamesRevision, world.Players.Version, shops);
        if (stamp == _madeAt) return _list;

        _madeAt = stamp;
        _list = Make(world, data);
        return _list;
    }

    /// <summary>
    /// One listing per building holding a shop counter of a human faction, in the order of the buildings' counters.
    /// </summary>
    static List<PlayerShopListing> Make(World world, PopulationData data)
    {
        var list = new List<PlayerShopListing>();
        var counters = PlayerShops.CounterSites(world);
        if (counters.Count == 0) return list;

        long now = world.Settings.Server is { SuspendAbandonedShops: true } ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var site in world.Buildings.All)
        {
            if (!counters.Contains(site)) continue;
            if (world.Players.Of(site.Owner) is not { Exists: true, Dissolved: false } owner) continue;
            if (Exchange.IsAbandoned(world, owner, now)) continue;
            if (PlayerShops.CounterOf(world, site, site.Owner) is null) continue;

            string building = PlayerShops.BuildingOf(world, site);
            if (!seen.Add(building)) continue;

            var place = MarketListings.ResolvePlace(world, data, site);
            var at = PlayerShops.PositionOf(world, building) ?? site.Position;
            string ownerName = ClanMembership.FactionLabel(data, owner);
            list.Add(new(building, PlayerShops.NameOf(world, building), owner.Index, ownerName, at, place.Number, place.Name, place.Position,
                place.Radius) { TownOwner = place.Owner });
        }

        return list;
    }
}
