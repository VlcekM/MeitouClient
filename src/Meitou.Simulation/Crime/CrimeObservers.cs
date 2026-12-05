namespace Meitou.Simulation.Crime;

/// <summary>
/// The world's systems told of crimes (<see cref="ICrimeObserver"/>).
/// </summary>
sealed class CrimeObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ICrimeObserver> _hooks = new(0x4352494D, "crime observer");

    /// <summary>
    /// Whether any observer is told; the crime system builds no event for it without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer is no longer told. Working observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a crime event to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Observe(World world, in CrimeEvent crime)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].CrimeNoted(world, crime);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
