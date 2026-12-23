using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The server's daily restock (<see cref="World.DailyRestock"/>). NPC shops follow world midnight, independent of trade and simulation rate.
/// </summary>
internal static class DailyRestock
{
    /// <summary>
    /// Whether the shop has reached its scheduled midnight or its ordinary template deadline.
    /// </summary>
    public static bool Due(World world, Shop shop) =>
        shop.RestockMidnight is { } midnight ? world.GameHours >= midnight : world.Tick >= shop.NextRestockTick;

    /// <summary>
    /// Schedules from the completed fill. A deferred daily fill still targets the next midnight.
    /// </summary>
    public static void Schedule(World world, Shop shop, SquadTemplate template, bool playersShop)
    {
        if (world.DailyRestock && !playersShop)
        {
            ScheduleMidnight(world, shop);
            return;
        }

        shop.RestockMidnight = null;
        shop.NextRestockTick = world.Tick + (long)(template.VendorsRefreshTime / BodySystem.HoursPerTick);
    }

    /// <summary>
    /// Records a world-clock deadline and projects it onto the current tick rate for readers of <see cref="Shop.NextRestockTick"/>.
    /// On load a missed midnight remains due, including a restock deferred because a player was inside.
    /// </summary>
    public static void ScheduleMidnight(World world, Shop shop, double? saved = null)
    {
        const double day = ServerScaling.DailyRestockHours;
        double next = (Math.Floor(world.GameHours / day) + 1) * day;
        if (saved is { } hour && hour <= world.GameHours && hour % day == 0) next = hour;

        shop.RestockMidnight = next;
        double seconds = Math.Max(0, next - world.GameHours) * World.SecondsPerGameHour;
        shop.NextRestockTick = world.Tick + (long)Math.Ceiling(seconds / world.TickSeconds);
    }

    /// <summary>
    /// The game hours until the shop restocks, as the trader window shows them: in whole game minutes (all the window prints, so the view changes
    /// once a minute), never below 0 (a building shop's restock waits while its interior is shown); null with the daily restock off, or for a shop
    /// that never restocks or restocks as without it (<paramref name="restocks"/> false).
    /// </summary>
    public static float? HoursLeft(World world, Shop shop, bool restocks)
    {
        if (!world.DailyRestock || !restocks) return null;

        double hours = (shop.RestockMidnight ?? world.GameHours) - world.GameHours;
        double minutes = Math.Max(0, Math.Floor(hours * 60));

        // Half a minute into the minute, so that the window's floor gives the minute back through the float.
        return (float)((minutes + 0.5) / 60);
    }
}
