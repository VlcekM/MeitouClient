using Meitou.Data.Save;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Prices the net increase in active outposts after wall placement, adoption and merges. No build orders leave the batch until it is paid.
/// </summary>
internal sealed class OutpostFounding(OutpostPrices prices, int before, Action rollback)
{
    /// <summary>
    /// Only a player order containing a potential town founder or a wall needs a reversible placement.
    /// </summary>
    internal static OutpostFounding? Begin(World world, ConstructionSystem construction, PlayerSeat seat, PlaceBuildings order)
    {
        seat.OutpostQuote = null;
        if (world.Players.Mode != PlayerMode.FreeClans || OutpostPrices.For(world) is not { } prices) return null;
        if (!order.Plans.Any(p => construction.Data(p.Record) is { CreatesPlayerTown: true } or { LinksTogether: true })) return null;

        return new(prices, TownLookup.CountOutposts(world, seat.Faction.Index), world.Buildings.PlacementRollback());
    }

    /// <summary>
    /// The same refusal in the price dialog and when another member spends the money before settlement.
    /// </summary>
    internal static string InsufficientFunds(long fee) => Loc.Tr("Not enough money to found outposts. You need c.{1,num}.", fee);

    /// <summary>
    /// Recalculate on every attempt. A stale price needs fresh consent and a short purse leaves the entire queue unplaced.
    /// </summary>
    internal bool Settle(World world, PlayerSeat seat, PlaceBuildings order)
    {
        var faction = seat.Faction;
        int after = TownLookup.CountOutposts(world, faction.Index);
        if (after <= before) return true;

        long fee = 0;
        for (int i = before; i < after; i++) fee += OutpostPrices.Founding(i);

        if (order.QuoteRequest != 0)
        {
            long daily = world.SystemOf<PopulationSystem>() is { } population
                ? prices.Charges(world, population, faction.Index).Sum(c => c.Amount)
                : 0;
            var quote = new OutpostQuote(order.QuoteRequest, after - before, fee, daily);
            if (order.Accepted != quote)
            {
                rollback();
                seat.OutpostQuote = quote;
                return false;
            }
        }

        if (faction.Money < fee)
        {
            rollback();
            world.PostAbout(faction.Index, InsufficientFunds(fee));
            return false;
        }

        faction.Money -= fee;
        world.Players.Upkeep.Ledger.Record(world, faction.Index, PropertyTransactionKind.Founding, "", -fee);
        world.Economy?.Record(world, EconomyEvent.Cash(world.Tick, EconomyFlowKind.Outflow, EconomySource.OutpostFounding, fee, faction.Index, -1));
        return true;
    }
}
