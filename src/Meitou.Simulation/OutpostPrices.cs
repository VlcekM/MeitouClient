using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation;

/// <summary>
/// Daily cats per active player outpost, indexed by its current tier.
/// </summary>
public sealed record OutpostPrices(int Tier0, int Tier1, int Tier2, int Tier3)
{
    /// <summary>
    /// Defaults for a Clans server without an explicit schedule.
    /// </summary>
    internal static readonly OutpostPrices Clans = new(500, 1000, 2000, 4000);

    /// <summary>
    /// Each additional active outpost costs this much more than the previous one, before tier prices.
    /// </summary>
    internal const int ExpansionStep = 500;

    /// <summary>
    /// Price of founding another outpost given the number the clan already has.
    /// </summary>
    internal static int Founding(int existing) => existing switch
    {
        0 => 2500,
        1 => 10000,
        2 => 25000,
        _ => 50000,
    };

    /// <summary>
    /// Explicit schedules override the game mode. Null means no outpost charges.
    /// </summary>
    internal static OutpostPrices? For(World world)
    {
        if (world.Settings.Server is not { } server) return null;

        var prices = server.OutpostUpkeep ?? (world.Players.Mode == PlayerMode.FreeClans ? Clans : null);
        return prices is { Tier0: 0, Tier1: 0, Tier2: 0, Tier3: 0 } ? null : prices;
    }

    /// <summary>
    /// The schedule as <c>--outpost-upkeep</c> takes it.
    /// </summary>
    internal string Option => FormattableString.Invariant($"{Tier0},{Tier1},{Tier2},{Tier3}");

    /// <summary>
    /// Price for one day, shared by settlement and the Plots estimate.
    /// </summary>
    internal long Daily(int tier, int preceding, PlayerMode mode) =>
        BasePrice(tier) + (mode == PlayerMode.FreeClans ? (long)preceding * ExpansionStep : 0);

    /// <summary>
    /// Current charges in town number order, shared by a founding quote and midnight settlement.
    /// </summary>
    internal IEnumerable<(int Town, long Amount)> Charges(World world, PopulationSystem population, int owner)
    {
        int preceding = 0;
        foreach (var town in world.Buildings.Towns)
        {
            if (!TownLookup.IsOwnedOutpost(world, town, owner)) continue;

            int tier = population.TownLevel(world, town.Number);
            yield return (town.Number, Daily(tier, preceding++, world.Players.Mode));
        }
    }

    /// <summary>
    /// Base price before the Clans surcharge.
    /// </summary>
    int BasePrice(int tier) => tier switch
    {
        0 => Tier0,
        1 => Tier1,
        2 => Tier2,
        3 => Tier3,
        _ => 0,
    };
}
