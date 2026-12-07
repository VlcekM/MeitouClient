namespace Meitou.Simulation.Production;

/// <summary>
/// What a production hold is asked (<see cref="IProductionHold"/>): the tick, the machine's site id and the item (a string id) it would make.
/// </summary>
public readonly record struct ProductionHoldAsk(long Tick, string Site, string Item);

/// <summary>
/// A system asked whether production of an item at a machine is paused (docs/modding.md "Production holds"). A paused item is not made, its
/// operator goes on to the next job, an automatic machine's haulers skip it, a bench works its first queued craft whose item is free and a farm
/// harvests but is not replanted; an item is paused when any hold says so. Asked in parallel phases as well as serial ones, on any thread and
/// concurrently: quick, thread-safe, a pure read of the ask and of world state the tick has settled, the same answer for the same ask within a
/// tick. A throw counts as no pause; the hold is still asked for the rest of that tick, not from the next, and the fault enters the state hash.
/// Engine API, not in the original.
/// </summary>
public interface IProductionHold : ITickSystem
{
    /// <summary>
    /// Whether production of the item <paramref name="ask"/> names at its site is paused.
    /// </summary>
    bool Holds(World world, in ProductionHoldAsk ask);
}

/// <summary>
/// The world's production holds (<see cref="IProductionHold"/>); any thread.
/// </summary>
sealed class ProductionHoldHooks : IHookHolder
{
    /// <summary>
    /// The registered holds.
    /// </summary>
    readonly ParallelHooks<IProductionHold> _hooks = new(0x50484C44, "production hold");

    /// <summary>
    /// Whether any hold is registered; without one nothing is paused and nothing is asked.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a hold.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the faulted holds to the world's state hash.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Whether a hold not faulted before this tick pauses production of <paramref name="item"/> at <paramref name="site"/>. Any thread.
    /// </summary>
    internal bool Holds(World world, string site, string item)
    {
        var ask = new ProductionHoldAsk(world.Tick, site, item);
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Asked(i, ask.Tick) && Ask(world, i, ask)) return true;
        }

        return false;
    }

    /// <summary>
    /// One hold's answer; no pause (and a fault) when it throws.
    /// </summary>
    bool Ask(World world, int i, in ProductionHoldAsk ask)
    {
        try
        {
            return _hooks[i].Holds(world, ask);
        }
        catch (Exception e)
        {
            _hooks.Threw(i, ask.Tick, e);
            return false;
        }
    }
}
