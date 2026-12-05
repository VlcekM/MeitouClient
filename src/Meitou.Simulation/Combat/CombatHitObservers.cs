namespace Meitou.Simulation.Combat;

/// <summary>
/// The world's systems that observe resolved hits (<see cref="ICombatHitObserver"/>).
/// </summary>
sealed class CombatHitObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ICombatHitObserver> _hooks = new(0x43484F46, "combat observer");

    /// <summary>
    /// Whether any observer still receives hits.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer receives hits. Working observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a resolved hit to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Observe(World world, in CombatHit hit)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].HitResolved(world, hit);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
