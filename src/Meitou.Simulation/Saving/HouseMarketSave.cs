using System.Numerics;
using Meitou.Data.Save;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Captures and restores <see cref="World.HouseMarket"/> listings in <see cref="SaveGame.HouseListings"/>, and the eminent domain deeds and
/// pending reclaims (<see cref="Player.PlayerRoster.Reclaims"/>) in <see cref="SaveGame.HouseDeeds"/> and <see cref="SaveGame.HouseReclaims"/>, and
/// which outpost each house held by another faction than the outpost's owner belongs to (<see cref="SaveGame.HousePlots"/>), and the houses rented
/// out (<see cref="Player.PlayerRoster.Leases"/>, <see cref="SaveGame.HouseLeases"/>), and the player shop counters' prices and buy orders
/// (<see cref="Player.PlayerRoster.Exchange"/>, <see cref="SaveGame.ShopCounters"/>).
/// </summary>
public static class HouseMarketSave
{
    /// <summary>
    /// Copies the world's open house-market listings, deeds, reclaims, leases and shop counters into <paramref name="game"/>.
    /// </summary>
    public static void Capture(World world, PopulationData data, SaveGame game)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(game);

        game.HouseListings.Clear();
        game.HouseListings.AddRange(world.HouseMarket.Snapshot(data));

        var (deeds, reclaims) = world.Players.Reclaims.Snapshot();
        game.HouseDeeds.Clear();
        game.HouseDeeds.AddRange(deeds);
        game.HouseReclaims.Clear();
        game.HouseReclaims.AddRange(reclaims);
        game.HousePlots.Clear();
        game.HousePlots.AddRange(PlotsOf(world, data));
        game.HouseLeases.Clear();
        game.HouseLeases.AddRange(world.Players.Leases.Snapshot());

        var (innRates, innLinks, innLeases) = world.Players.InnRentals.Snapshot();
        game.InnRates.Clear();
        game.InnRates.AddRange(innRates);
        game.InnLinks.Clear();
        game.InnLinks.AddRange(innLinks);
        game.InnLeases.Clear();
        game.InnLeases.AddRange(innLeases);
        game.ShopCounters.Clear();
        game.ClanProjects = world.Projects.Capture();
        game.ShopCounters.AddRange(world.Players.Exchange.Snapshot(world, data));
        game.PropertyUpkeep = world.Players.Upkeep.Snapshot(world, data);
    }

    /// <summary>
    /// Restores the saved house-market listings, deeds, pending reclaims, leases and shop counters from <paramref name="game"/> into
    /// <paramref name="world"/>.
    /// </summary>
    public static void Load(World world, PopulationData data, SaveGame game)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(game);

        RestorePlots(world, data, game.HousePlots);
        world.Players.Reclaims.Restore(data, game.HouseDeeds, game.HouseReclaims);
        world.Players.Leases.Restore(data, game.HouseLeases);
        world.Players.InnRentals.Restore(data, game.InnRates, game.InnLinks, game.InnLeases);
        world.Projects.Load(game.ClanProjects);
        world.Players.Exchange.Restore(world, data, game.ShopCounters);
        world.Players.Upkeep.Restore(world, data, game.PropertyUpkeep);
        if (game.HouseListings.Count == 0) return;

        world.HouseMarket.Restore(world, data, game.HouseListings);
    }

    /// <summary>
    /// The houses of outposts held by another faction than the outpost's owner (<see cref="PropertyScope.PlotOf"/>, without landlords too), each with
    /// its outpost's owner and centre: the player's save files name no clan's outpost and the clans' sidecar none of the player's, so the membership
    /// is kept here.
    /// </summary>
    static IEnumerable<SavedHousePlot> PlotsOf(World world, PopulationData data)
    {
        foreach (var site in world.Buildings.All)
        {
            if (site.Container is not null || PropertyScope.PlotOf(world, site.Id, site.Owner) is not { } plot) continue;
            if (world.Buildings.FindTown(plot.Town) is not { } town || town.Owner == site.Owner) continue;

            yield return new SavedHousePlot(site.Id, data.FactionRecord(town.Owner).Id, town.Position.X, town.Position.Z);
        }
    }

    /// <summary>
    /// Puts each saved plot back into its outpost: of the outpost owner's outposts, the one whose centre is nearest the saved one (a load keeps the
    /// centres). A plot whose house, owner or outpost the world lacks is skipped.
    /// </summary>
    static void RestorePlots(World world, PopulationData data, IEnumerable<SavedHousePlot> plots)
    {
        foreach (var plot in plots)
        {
            int owner = data.FactionIndex(plot.OutpostOwnerId);
            if (owner < 0 || world.Buildings.Find(plot.Building) is not { } site) continue;

            var at = new Vector2(plot.X, plot.Z);
            var town = world.Buildings.Towns
                .Where(t => t.Owner == owner && !t.Twin)
                .MinBy(t => Vector2.DistanceSquared(at, new Vector2(t.Position.X, t.Position.Z)));
            if (town is not null) site.Town = town.Number;
        }
    }
}
