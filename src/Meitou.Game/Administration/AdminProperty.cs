using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// The players' property on the dashboard map: each player outpost with its buildings, and the houses players own in the static towns, one group per
/// town. Sampled on the frame thread, served from the last published set.
/// </summary>
sealed class AdminProperty(Func<(World World, PopulationData Data)?> scope)
{
    /// <summary>
    /// One group on the map: its header (the outpost's or the town's name), its map point (normalized like the in-game map),
    /// whether it is a player outpost, and its buildings' names, alike ones counted (<c>Wall ×12</c>).
    /// </summary>
    sealed record Group(string Name, float X, float Y, bool Outpost, Holding[] Holdings);

    /// <summary>
    /// Ownership and server presence are per clan, even when several share a town marker.
    /// </summary>
    sealed record Holding(string Owner, bool Abandoned, long LastOnlineUtc, string[] Buildings);

    /// <summary>
    /// The last set published by the frame thread.
    /// </summary>
    volatile Group[] _groups = [];

    /// <summary>
    /// Whether a browser has asked for the property: sampling starts with the first request.
    /// </summary>
    volatile bool _asked;

    /// <summary>
    /// Earliest time to sample the world again.
    /// </summary>
    long _next;

    /// <summary>
    /// Samples the world at most every five seconds once a browser asked (buildings change slowly); call between ticks.
    /// </summary>
    internal void Update()
    {
        if (!_asked || Environment.TickCount64 < _next) return;

        _next = Environment.TickCount64 + 5000;
        if (scope() is not { } current) return;

        var (world, data) = current;
        _groups = [.. Outposts(world, data), .. Houses(world, data)];
    }

    /// <summary>
    /// Serves the latest groups without touching the live world.
    /// </summary>
    internal IResult Groups()
    {
        _asked = true;
        return Results.Json(_groups);
    }

    /// <summary>
    /// The players' outposts, each with its outdoor buildings (those inside another are its furniture).
    /// </summary>
    static IEnumerable<Group> Outposts(World world, PopulationData data)
    {
        foreach (var town in world.Buildings.Towns)
        {
            if (world.Players.Of(town.Owner) is not { } faction) continue;

            var names = world.Buildings.All
                .Where(site => site.Town == town.Number && site.Parent is null)
                .Select(site => PlayerShops.NameOf(world, site.Id));
            var point = WorldMap.MapPoint(town.Position);
            yield return new Group(town.Name, point.X, point.Y, true, [Describe(data, faction, names)]);
        }
    }

    /// <summary>
    /// The houses players own in the static towns, one group per town at its centre, each house named after its owner (<c>Owner: house</c>); the
    /// browser filters owners before combining them into the town's marker.
    /// </summary>
    static IEnumerable<Group> Houses(World world, PopulationData data)
    {
        var towns = new SortedDictionary<int, List<(PlayerFaction Owner, string House)>>();
        foreach (string building in world.Fixtures.TownHouses(world))
        {
            int? owner = world.Fixtures.PropertyOwner(building) ?? world.Buildings.Find(building)?.Owner;
            if (owner is not { } index || world.Players.Of(index) is not { } faction) continue;
            if (world.Fixtures.TownSiteOf(world, building) is not { } site || site < 0 || site >= data.Sites.Count) continue;

            if (!towns.TryGetValue(site, out var houses)) towns[site] = houses = [];
            houses.Add((faction, PlayerShops.NameOf(world, building)));
        }

        foreach (var (site, houses) in towns)
        {
            var town = data.Sites[site];
            var point = WorldMap.MapPoint(town.Position);
            var holdings = houses.GroupBy(h => h.Owner)
                .Select(group => Describe(data, group.Key, group.Select(h => h.House)))
                .ToArray();

            yield return new Group(town.Town.Name, point.X, point.Y, false, holdings);
        }
    }

    /// <summary>
    /// Use faction identity for grouping. A dissolved clan's name may already be in use again.
    /// </summary>
    static Holding Describe(PopulationData data, PlayerFaction faction, IEnumerable<string> names) =>
        new(ClanMembership.FactionLabel(data, faction), faction.Dissolved, faction.LastOnlineUtc, Tally(names));

    /// <summary>
    /// The names in order, each once, alike ones counted (<c>Wall ×12</c>).
    /// </summary>
    static string[] Tally(IEnumerable<string> names) =>
    [
        .. names.GroupBy(name => name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Count() > 1 ? $"{group.Key} ×{group.Count()}" : group.Key),
    ];
}
