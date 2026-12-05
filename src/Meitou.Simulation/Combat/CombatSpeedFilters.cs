namespace Meitou.Simulation.Combat;

/// <summary>
/// The world's systems asked about attack and block play rates (<see cref="ICombatSpeedFilter"/>). Asked from the parallel phases, so a fault is
/// kept as the first tick it happened in (a lock-free minimum) and the filter is skipped from the next tick, as the experience filters are.
/// </summary>
sealed class CombatSpeedFilters : IHookHolder
{
    /// <summary>
    /// The registered hooks, each with the first tick it failed in: asked by every thread of that tick, by none from the next.
    /// </summary>
    readonly ParallelHooks<ICombatSpeedFilter> _hooks = new(0x53504446, "combat speed filter");

    /// <summary>
    /// Whether any filter is registered; the rate is used as it is without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the faulted filters (with the tick of their first fault) to the world's state hash. Healthy filters add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// The rate after every filter not faulted before this tick, each seeing the one before's answer. Any thread.
    /// </summary>
    internal float Pass(World world, CharacterId character, CombatSpeedKind kind, float rate)
    {
        long tick = world.Tick;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Asked(i, tick)) rate = Ask(world, i, new CombatSpeedAsk(tick, character, kind, rate));
        }

        return rate;
    }

    /// <summary>
    /// One filter's answer; the rate as it came when the filter throws or answers a rate that is not a finite number above 0.
    /// </summary>
    float Ask(World world, int i, in CombatSpeedAsk ask)
    {
        string fault;
        try
        {
            float rate = _hooks[i].Rate(world, ask);
            if (float.IsFinite(rate) && rate > 0) return rate;

            fault = $"rate {rate} is not a finite number above 0";
        }
        catch (Exception e)
        {
            _hooks.Threw(i, ask.Tick, e);
            return ask.Rate;
        }

        _hooks.Fault(i, ask.Tick, fault);
        return ask.Rate;
    }
}
