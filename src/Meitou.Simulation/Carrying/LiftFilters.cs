namespace Meitou.Simulation.Carrying;

/// <summary>
/// A code mod's say on whether the character in slot <paramref name="carrier"/> may lift the one in slot <paramref name="body"/> (docs/modding.md
/// "Lifts"): handed <paramref name="liftable"/>, the answer so far (the game's, then each earlier filter's), it returns its own. Asked serially in
/// the tick and by the context menu between ticks, so it must be deterministic and must not change the world.
/// </summary>
public delegate bool LiftFilter(World world, int carrier, int body, bool liftable);

/// <summary>
/// A lift filter and the mod that registered it (named in its fault's log line).
/// </summary>
public sealed record ModLiftFilter(string Owner, LiftFilter Filter);

/// <summary>
/// The code mods' lift filters in one world (<see cref="SimulationExtensions.LiftFilters"/>), asked in load order, each handed the one before's
/// answer. A filter that throws keeps the answer as it came and is logged once; it is not dropped, since the context menu also asks between ticks,
/// so a drop would make the world depend on what the menu asked.
/// </summary>
sealed class LiftFilters(IReadOnlyList<ModLiftFilter> filters)
{
    /// <summary>
    /// Whether each filter's fault was logged already (1), in <c>filters</c>' order.
    /// </summary>
    readonly int[] _logged = new int[filters.Count];

    /// <summary>
    /// <paramref name="liftable"/> as every filter answers it.
    /// </summary>
    internal bool Ask(World world, int carrier, int body, bool liftable)
    {
        for (int i = 0; i < filters.Count; i++) liftable = One(world, i, carrier, body, liftable);

        return liftable;
    }

    /// <summary>
    /// Filter <paramref name="i"/>'s answer; <paramref name="liftable"/> as it came when the filter throws.
    /// </summary>
    bool One(World world, int i, int carrier, int body, bool liftable)
    {
        try
        {
            return filters[i].Filter(world, carrier, body, liftable);
        }
        catch (Exception e)
        {
            Log(i, e);
            return liftable;
        }
    }

    /// <summary>
    /// Logs filter <paramref name="i"/>'s first fault and tells the player when its mod was built for another version of the game.
    /// </summary>
    void Log(int i, Exception e)
    {
        if (Interlocked.Exchange(ref _logged[i], 1) != 0) return;

        Console.Error.WriteLine($"mod       {filters[i].Owner}: lift filter failed, its answer kept as it came: {e}");
        Content.CodeModFaults.Tell(filters[i].Owner, e);
    }
}
