namespace Meitou.Simulation.Items;

/// <summary>
/// The world's systems that observe items used up (<see cref="IItemUseObserver"/>).
/// </summary>
sealed class ItemUseObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IItemUseObserver> _hooks = new(0x49545546, "item use observer");

    /// <summary>
    /// Whether any observer receives uses; a use site can skip building the payload without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer receives uses. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Reports an item used up at the world's tick (<see cref="ItemUsed"/>); nothing, not even the payload, without an observer. Serial phases only.
    /// </summary>
    internal static void Report(World world, ItemUseKind kind, string record, CharacterId user, string? site, float amount, bool finished)
    {
        if (!world.ItemUseObservers.Active) return;

        world.ItemUseObservers.Observe(world, new ItemUsed(world.Tick, kind, record, user, site, amount, finished));
    }

    /// <summary>
    /// Passes an item used up to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Observe(World world, in ItemUsed use)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].ItemUsedUp(world, use);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
