namespace Meitou.Simulation.Combat;

/// <summary>
/// The world's systems that hear of blocked and dodged melee blows (<see cref="ICombatDefenceObserver"/>).
/// </summary>
sealed class CombatDefenceObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ICombatDefenceObserver> _hooks = new(0x44454643, "defence observer");

    /// <summary>
    /// Whether any observer receives defences; combat builds no payload without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer receives defences. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a defence to every enabled observer, disabling one that throws. Serial (Commit).
    /// </summary>
    internal void Observe(World world, in CombatDefence defence)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].Defended(world, defence);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
