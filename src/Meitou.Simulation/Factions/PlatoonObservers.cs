namespace Meitou.Simulation.Factions;

/// <summary>
/// The world's systems told of the platoons' changes (<see cref="IPlatoonObserver"/>). The registry notes its additions and removals as they
/// happen (<see cref="PlatoonRegistry.Note"/>, only while an observer is registered) and the population its held platoons' arrivals; once a tick,
/// after the slow world, <see cref="Tell"/> adds the loads and unloads since the last tick and passes them all on.
/// </summary>
sealed class PlatoonObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IPlatoonObserver> _hooks = new(0x504C544E, "platoon observer");
    /// <summary>
    /// The changes being told this tick (reused).
    /// </summary>
    readonly List<PlatoonChange> _telling = [];

    /// <summary>
    /// Whether any observer is told.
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
    /// Tells the observers the tick's changes: the registry's noted ones in the order they happened, then every platoon whose loaded state differs
    /// from the last one told, in id order. Nothing without an observer. Serial, once a tick after the slow world.
    /// </summary>
    internal void Tell(World world)
    {
        if (!_hooks.Active) return;

        world.Platoons.TakeNotices(_telling);
        AddLoadChanges(world);
        foreach (var change in _telling)
        {
            Observe(world, new PlatoonNotice(world.Tick, change.Kind, change.Platoon, change.Gone, change.By));
            if (!_hooks.Active) break;
        }

        _telling.Clear();
        if (!_hooks.Active) world.Platoons.SetNoting(false);
    }

    /// <summary>
    /// Adds a <see cref="PlatoonEvent.Loaded"/> or <see cref="PlatoonEvent.Unloaded"/> change for each platoon whose characters came into or left
    /// the world since it was last told, marking it told.
    /// </summary>
    void AddLoadChanges(World world)
    {
        foreach (var p in world.Platoons.All)
        {
            bool loaded = p.State == PlatoonState.Loaded;
            if (loaded == p.ToldLoaded) continue;

            p.ToldLoaded = loaded;
            _telling.Add(new PlatoonChange(loaded ? PlatoonEvent.Loaded : PlatoonEvent.Unloaded, p, PlatoonGone.None, -1));
        }
    }

    /// <summary>
    /// Passes a notice to every enabled observer, disabling one that throws. Serial phases only.
    /// </summary>
    void Observe(World world, in PlatoonNotice notice)
    {
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].PlatoonChanged(world, notice);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
