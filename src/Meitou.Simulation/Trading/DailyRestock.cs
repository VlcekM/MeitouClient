using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The server's daily restock (<see cref="World.DailyRestock"/>, <c>--daily-restock</c>; docs/simulation.md "Daily restock"; Meitou, not in the
/// original): a filled shop not of a human faction waits for the first trade a player opens with it, and restocks
/// <see cref="ServerScaling.DailyRestockHours"/> after that trade. Off, a shop restocks the template's <c>vendors refresh time</c> after each fill.
/// </summary>
internal static class DailyRestock
{
    /// <summary>
    /// Whether the shop's restock is due: its time has come and, with the daily restock on, its countdown is not waiting for a first trade.
    /// </summary>
    public static bool Due(World world, Shop shop) => world.Tick >= shop.NextRestockTick && !(world.DailyRestock && shop.RestockWaits);

    /// <summary>
    /// Sets the next restock after a fill: the template's refresh time from now; with the daily restock on, a shop not of a human faction
    /// (<paramref name="playersShop"/> false) waits for its first trade, and starts counting at once while a trade shows it (<paramref name="shown"/>).
    /// </summary>
    public static void Schedule(World world, Shop shop, SquadTemplate template, bool playersShop, bool shown)
    {
        shop.NextRestockTick = world.Tick + (long)(template.VendorsRefreshTime / BodySystem.HoursPerTick);
        shop.RestockWaits = world.DailyRestock && !playersShop;

        if (shown) Start(world, shop);
    }

    /// <summary>
    /// A trade a player opened with the shop: with the daily restock on and the shop waiting, its restock comes a game day from now.
    /// </summary>
    public static void Start(World world, Shop shop)
    {
        if (!world.DailyRestock || !shop.RestockWaits) return;

        shop.RestockWaits = false;
        shop.NextRestockTick = world.Tick + (long)Math.Ceiling(ServerScaling.DailyRestockHours / BodySystem.HoursPerTick);
    }

    /// <summary>
    /// The game hours until the shop restocks, as the trader window shows them, never below 0 (a building shop's restock waits while its interior
    /// is shown); null with the daily restock off.
    /// </summary>
    public static double? HoursLeft(World world, Shop shop) =>
        world.DailyRestock ? Math.Max(0, (shop.NextRestockTick - world.Tick) * BodySystem.HoursPerTick) : null;

    /// <summary>
    /// The longest time to a restock a save may hold for a shop of <paramref name="template"/>: its refresh time, or a game day when the daily
    /// restock is on and that is longer.
    /// </summary>
    public static double MaxHours(World world, SquadTemplate template) =>
        world.DailyRestock ? Math.Max(template.VendorsRefreshTime, ServerScaling.DailyRestockHours) : template.VendorsRefreshTime;
}
