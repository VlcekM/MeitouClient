namespace Meitou.Simulation.Locks;

/// <summary>
/// A player's animal lying in a bed, asked about by <see cref="IBedRestFilter"/>: the tick, the animal, its bed (<see cref="Fixture.Id"/>) and
/// whether the game keeps it there (it is still wounded).
/// </summary>
public readonly record struct BedRestAsk(long Tick, CharacterId Sleeper, string? Bed, bool Keeps);

/// <summary>
/// A system asked whether a player's animal lying in a bed stays there (docs/modding.md "Bed rest"): with the Fixes setting "Animals get out of
/// bed to fight" on, such an animal gets up by itself for its jobs once healed (docs/optional-fixes.md "Animals never leave a bed"); a filter keeps
/// it lying for a reason of its mod (tired, ill) or lets a wounded one up. An order in its queue or an attack on it gets it up whatever the
/// filters say, and an animal the game holds in its bed anyway (the setting off, an NPC's) is not asked about. Filters run in system order, each
/// seeing the one before's answer, on any thread and concurrently (the planners ask): quick, thread-safe, a pure read of the ask and of world
/// state the tick has settled. A throw keeps the answer as it came; the filter is still asked for the rest of that tick, not from the next, and the
/// fault enters the state hash. Engine API, not in the original.
/// </summary>
public interface IBedRestFilter : ITickSystem
{
    /// <summary>
    /// Whether the animal <paramref name="ask"/> names stays in its bed.
    /// </summary>
    bool Keeps(World world, in BedRestAsk ask);
}

/// <summary>
/// The world's bed rest filters (<see cref="IBedRestFilter"/>); any thread.
/// </summary>
sealed class BedRestFilters : IHookHolder
{
    /// <summary>
    /// The registered filters.
    /// </summary>
    readonly ParallelHooks<IBedRestFilter> _hooks = new(0x42445253, "bed rest filter");

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the faulted filters to the world's state hash.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Whether the animal in <paramref name="cold"/> stays in its bed: <paramref name="keeps"/> (the game's verdict) after every filter not faulted
    /// before this tick. Any thread.
    /// </summary>
    internal bool Keeps(World world, CharacterCold cold, bool keeps)
    {
        if (!_hooks.Active) return keeps;

        long tick = world.Tick;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Asked(i, tick))
                keeps = Ask(world, i, new BedRestAsk(tick, cold.Id, cold.InWhat, keeps));
        }

        return keeps;
    }

    /// <summary>
    /// One filter's answer; the answer as it came (and faulted) when the filter throws.
    /// </summary>
    bool Ask(World world, int i, in BedRestAsk ask)
    {
        try
        {
            return _hooks[i].Keeps(world, ask);
        }
        catch (Exception e)
        {
            _hooks.Threw(i, ask.Tick, e);
        }

        return ask.Keeps;
    }
}
