using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Construction;

/// <summary>
/// A city offers a positive price with Town zero. A player outpost takes back a plot for free.
/// </summary>
public sealed record HouseReturnTerms(int Recipient, int Town, long Price);

/// <summary>
/// The issuing faction confirms the building, recipient and price shown in Properties.
/// </summary>
public sealed record ReturnHouseCommand(string Building, HouseReturnTerms Expected) : SimCommand;

/// <summary>
/// Voluntary returns to the NPC city or to the current owner of a player outpost.
/// </summary>
internal static class HouseReturns
{
    /// <summary>
    /// Shared by publication and settlement. A listing, pending reclaim or rental must be resolved first.
    /// </summary>
    internal static HouseReturnTerms? Quote(World world, PopulationData data, int seller, string key)
    {
        if (world.Settings.Server is not { } rules || string.IsNullOrEmpty(key)) return null;
        if (world.Players.Locked(key) || world.HouseMarket.Listed(key)) return null;
        if (world.Players.InnRentals.HasActiveLeaseInBuilding(world, key)) return null;

        if (PropertyScope.PlotOf(world, key, seller) is { } plot && plot.Building == key)
        {
            if (world.Buildings.FindTown(plot.Town) is not { Twin: false } town || town.Owner == seller) return null;
            if (world.Players.Of(town.Owner) is not { Exists: true, Dissolved: false }) return null;

            return new HouseReturnTerms(town.Owner, town.Number, 0);
        }

        float buyback = rules.TownHouseBuybackFor(world.Players.Mode);
        if (buyback is not (> 0 and <= 100)) return null;
        if (world.Fixtures.CityPrice(world, data, key, seller) is not { } city) return null;

        long price = (long)decimal.Floor(city.Price * (decimal)buyback / 100m);
        return price > 0 ? new HouseReturnTerms(city.City, 0, price) : null;
    }

    /// <summary>
    /// Reject stale confirmations before giving away any items or paying out any cats.
    /// </summary>
    internal static void Apply(World world, PopulationData data, PlayerSeat seat, ReturnHouseCommand command)
    {
        if (!Leadership.Leads(seat) || seat.Faction is not { Exists: true, Dissolved: false } seller) return;

        string key = command.Building;
        var terms = Quote(world, data, seller.Index, key);
        if (terms is null || terms != command.Expected || seller.Money > long.MaxValue - terms.Price)
        {
            world.Post(command, Loc.Tr("This property can no longer be returned on those terms."));
            return;
        }

        bool city = terms.Town == 0;
        var scope = city
            ? PropertyScope.Of(world, PropertyRef.House(key), seller.Index)
            : PropertyScope.PlotScope(world, PropertyRef.Plot(terms.Town, key), seller.Index);
        if (scope is null) return;

        world.Players.Reclaims.HandBack(world, scope, terms.Recipient, city);
        if (!city)
        {
            world.Post(seller, Loc.Tr("Returned {1} to the outpost owner.", scope.Name));
            return;
        }

        seller.Money += terms.Price;
        world.Players.Upkeep.Ledger.Record(world, seller.Index, PropertyTransactionKind.House, scope.Name, terms.Price);
        world.Economy?.Record(world, EconomyEvent.Cash(world.Tick, EconomyFlowKind.Inflow, EconomySource.CityBuyback, terms.Price, -1, seller.Index));
        world.Post(seller, Loc.Tr("Sold {1} back to the city for c.{2,num}.", scope.Name, terms.Price));
    }
}
