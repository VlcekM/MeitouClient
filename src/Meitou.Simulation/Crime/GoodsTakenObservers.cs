namespace Meitou.Simulation.Crime;

/// <summary>
/// The world's systems that hear of goods taken (<see cref="IGoodsTakenObserver"/>).
/// </summary>
sealed class GoodsTakenObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IGoodsTakenObserver> _hooks = new(0x474F4F44, "goods taken observer");

    /// <summary>
    /// Whether any observer receives takes; a take site can skip building the payload without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer receives takes. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Reports goods taken at the world's tick (<see cref="GoodsTaken"/>): only goods with an owner (a faction or a character) other than the
    /// taker itself; nothing, not even the payload, without an observer. Serial phases only.
    /// </summary>
    internal static void Report(World world, CharacterId taker, int ownerFaction, CharacterId owner, string site, string record, int units,
        bool caught)
    {
        if (!world.GoodsTakenObservers.Active || units <= 0 || ownerFaction < 0 && owner.IsNone || owner == taker) return;

        world.GoodsTakenObservers.Observe(world, new GoodsTaken(world.Tick, taker, ownerFaction, owner, site, record, units, caught));
    }

    /// <summary>
    /// Passes goods taken to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Observe(World world, in GoodsTaken take)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].GoodsTaken(world, take);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
