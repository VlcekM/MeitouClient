namespace Meitou.Simulation.Population;

/// <summary>
/// The world's systems that hear of towns changing version (<see cref="ITownSwitchObserver"/>).
/// </summary>
sealed class TownSwitchObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ITownSwitchObserver> _hooks = new(0x544F574E, "town switch observer");

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer hears of changes. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a change to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Observe(World world, in TownSwitch change)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].TownSwitched(world, change);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
