namespace Meitou.Simulation.Factions;

/// <summary>
/// Implemented by a tick system that wants to be notified whenever active coalitions change.
/// </summary>
public interface ICoalitionObserver
{
    /// <summary>
    /// Called on the serial phase immediately after coalitions are created, updated, or disbanded.
    /// </summary>
    void OnCoalitionChanged(World world);
}

/// <summary>
/// Implemented by a tick system that wants to be notified whenever active N-to-N wars change.
/// </summary>
public interface IWarObserver
{
    /// <summary>
    /// Called on the serial phase immediately after wars start, gain reinforcements, or end.
    /// </summary>
    void OnWarChanged(World world);
}

/// <summary>
/// Shared serial hook holder for <see cref="ICoalitionObserver"/> implementations.
/// </summary>
internal sealed class CoalitionObservers : IHookHolder
{
    /// <summary>
    /// Registered coalition observer hooks.
    /// </summary>
    readonly SerialHooks<ICoalitionObserver> _hooks = new(0x436F6148u, "coalition observer");

    /// <summary>
    /// Whether any coalition observer is registered.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <inheritdoc />
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <inheritdoc />
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Notifies all enabled coalition observers in registration order.
    /// </summary>
    internal void Notify(World world) => _hooks.Notify(world, 0, static (h, w, in _) => h.OnCoalitionChanged(w));
}

/// <summary>
/// Shared serial hook holder for <see cref="IWarObserver"/> implementations.
/// </summary>
internal sealed class WarObservers : IHookHolder
{
    /// <summary>
    /// Registered war observer hooks.
    /// </summary>
    readonly SerialHooks<IWarObserver> _hooks = new(0x57617248u, "war observer");

    /// <summary>
    /// Whether any war observer is registered.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <inheritdoc />
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <inheritdoc />
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Notifies all enabled war observers in registration order.
    /// </summary>
    internal void Notify(World world) => _hooks.Notify(world, 0, static (h, w, in _) => h.OnWarChanged(w));
}
