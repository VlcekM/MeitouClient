namespace Meitou.Simulation.Factions;

/// <summary>
/// The world's systems that observe changed faction relations (<see cref="IRelationChangeObserver"/>).
/// </summary>
sealed class RelationObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IRelationChangeObserver> _hooks = new(0x52454C46, "relation observer");
    /// <summary>
    /// A callback is running: the changes it makes are not observed again.
    /// </summary>
    bool _observing;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer receives changes. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a changed relation to every enabled observer; nothing without one or while a callback runs. Serial phases only.
    /// </summary>
    internal void Observe(World world, in RelationChange change)
    {
        if (!_hooks.Active || _observing) return;

        _observing = true;
        try
        {
            Dispatch(world, change);
        }
        finally
        {
            _observing = false;
        }
    }

    /// <summary>
    /// Calls each enabled observer, disabling one that throws.
    /// </summary>
    void Dispatch(World world, in RelationChange change)
    {
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].RelationChanged(world, change);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
