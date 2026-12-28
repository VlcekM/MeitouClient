using Meitou.Simulation.Player;

namespace Meitou.Simulation;

/// <summary>
/// Daily cats per active player outpost, indexed by its current tier.
/// </summary>
public sealed record OutpostPrices(int Tier0, int Tier1, int Tier2, int Tier3)
{
    /// <summary>
    /// Defaults for a Clans server without an explicit schedule.
    /// </summary>
    internal static readonly OutpostPrices Clans = new(250, 500, 1000, 2000);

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
    internal int Daily(int tier) => tier switch
    {
        0 => Tier0,
        1 => Tier1,
        2 => Tier2,
        3 => Tier3,
        _ => 0,
    };
}
