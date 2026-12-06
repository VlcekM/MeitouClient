using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The world's systems that filter experience gains (<see cref="IExperienceFilter"/>). Gains happen in the parallel phases too, so a fault is kept
/// as the tick it happened: the filter is still asked for the rest of that tick and not from the next, and the cut falls on a tick boundary
/// whatever the threads did. A character's stats are bound to the world and its id while it is in the world's table (bound as it enters, cleared as
/// it leaves, <see cref="CharacterWatch"/>), so a gain knows whose it is.
/// </summary>
sealed class ExperienceFilters : IHookHolder
{
    /// <summary>
    /// The registered hooks, each with the first tick it failed in: asked by every thread of that tick, by none from the next.
    /// </summary>
    readonly ParallelHooks<IExperienceFilter> _hooks = new(0x58504649, "experience filter");

    /// <summary>
    /// Whether any filter is registered; without one no stats are bound and no gain is filtered.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the faulted filters and their fault ticks to the world's state hash; nothing while none has faulted.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Binds the stats of every character already in the world's table (<see cref="CharacterStats.BindExperience"/>), when the first filter is
    /// registered; the ones entering later are bound as they enter. Serial, before the first tick.
    /// </summary>
    internal static void BindAll(World world)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot)?.Stats is { } stats)
                stats.BindExperience(world, new CharacterId(slot, table.Next[slot].Generation));
        }
    }

    /// <summary>
    /// Clears the binding of every character's stats in the world's table (the world is discarded), so no stats object keeps it alive.
    /// </summary>
    internal static void UnbindAll(World world)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++) table.Cold(slot)?.Stats?.UnbindExperience();
    }

    /// <summary>
    /// <paramref name="gain"/> after every filter not faulted before this tick, in system order, until one answers an amount of 0. Any thread.
    /// </summary>
    internal ExperienceGain Pass(World world, ExperienceGain gain)
    {
        for (int i = 0; i < _hooks.Count && gain.Amount > 0; i++)
        {
            if (_hooks.Asked(i, gain.Tick)) gain = Ask(world, i, gain);
        }

        return gain;
    }

    /// <summary>
    /// One filter's gain; the gain as it came when the filter throws or answers an amount that is negative or not finite, or a cap that is not above
    /// 0, which faults it.
    /// </summary>
    ExperienceGain Ask(World world, int i, in ExperienceGain gain)
    {
        string fault;
        try
        {
            var answer = _hooks[i].Adjust(world, gain);
            bool valid = float.IsFinite(answer.Amount) && answer.Amount >= 0 && answer.Cap > 0;
            if (valid) return gain with { Amount = answer.Amount, Cap = answer.Cap };

            fault = $"amount {answer.Amount} or cap {answer.Cap} is out of range";
        }
        catch (Exception e)
        {
            _hooks.Threw(i, gain.Tick, e);
            return gain;
        }

        _hooks.Fault(i, gain.Tick, fault);
        return gain;
    }
}
