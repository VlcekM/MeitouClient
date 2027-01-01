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
    /// Placed-town residency observers for this world, allocated on first registration.
    /// </summary>
    internal TownLifecycleObservers? Lifecycle { get; private set; }

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex)
    {
        _hooks.Register(system, systemIndex);
        if (system is ITownLifecycleObserver) (Lifecycle ??= new()).Hooks.Register(system, systemIndex);
    }

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer hears of changes. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash)
    {
        _hooks.HashFaults(ref hash);
        Lifecycle?.Hooks.HashFaults(ref hash);
    }

    /// <summary>
    /// Passes a change to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Observe(World world, in TownSwitch change)
    {
        if (!_hooks.Active) return;

        _hooks.Notify(world, change, static (hook, w, in value) => hook.TownSwitched(w, value));
    }

    /// <summary>
    /// Passes a claim's change on the same way.
    /// </summary>
    internal void Observe(World world, in TownClaimChange change)
    {
        if (!_hooks.Active) return;

        _hooks.Notify(world, change, static (hook, w, in value) => hook.TownClaimed(w, value));
    }
}
