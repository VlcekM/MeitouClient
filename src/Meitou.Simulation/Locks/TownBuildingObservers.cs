namespace Meitou.Simulation.Locks;

/// <summary>
/// The world's systems that hear of town buildings damaged and ruined (<see cref="ITownBuildingObserver"/>).
/// </summary>
sealed class TownBuildingObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails (both callbacks).
    /// </summary>
    readonly SerialHooks<ITownBuildingObserver> _hooks = new(0x5442444D, "town building observer");

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer hears of buildings. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a damage to every enabled observer, disabling one that throws; nothing without one. Serial phases only.
    /// </summary>
    internal void Damaged(World world, in TownBuildingDamage damage)
    {
        if (!_hooks.Active) return;

        _hooks.Notify(world, damage, static (hook, w, in value) => hook.BuildingDamaged(w, value));
    }

    /// <summary>
    /// Passes a ruin change to every enabled observer once the world is ready (a load's restored state is no change), disabling one that throws;
    /// nothing without one. Serial phases only.
    /// </summary>
    internal void RuinChanged(World world, string building, bool destroyed)
    {
        if (!_hooks.Active || !world.ReadyForLifecycleNotices) return;

        _hooks.Notify(world, new TownBuildingRuin(world.Tick, building, destroyed), static (hook, w, in value) => hook.BuildingRuinChanged(w, value));
    }
}
