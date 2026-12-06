using System.Numerics;

namespace Meitou.Simulation.Items;

/// <summary>
/// One item move for <see cref="GroundItems.Move(ReadOnlySpan{GroundItemMove})"/>: the item's id, its new world position and its new rotation.
/// </summary>
public readonly record struct GroundItemMove(int Id, Vector3 Position, Quaternion Rotation);

/// <summary>
/// A lying world item that was moved in place (<see cref="GroundItems.Move(int, Vector3, Quaternion)"/> or
/// <see cref="GroundItems.Move(ReadOnlySpan{GroundItemMove})"/>).
/// </summary>
public readonly record struct GroundItemMoved(int Id, string Record, Vector3 FromPosition, Quaternion FromRotation, Vector3 Position,
    Quaternion Rotation);

/// <summary>
/// A system that hears whenever a lying world item is moved in place (<see cref="GroundItems.Move(int, Vector3, Quaternion)"/> or
/// <see cref="GroundItems.Move(ReadOnlySpan{GroundItemMove})"/>; docs/modding.md "Ground items"). Called serially in system order, right after a
/// single move or after all moves in a batch have been applied; a throw disables the observer for this world.
/// </summary>
public interface IGroundItemMoveObserver
{
    /// <summary>
    /// Item <paramref name="moved"/> was moved in place.
    /// </summary>
    void GroundItemMoved(World world, in GroundItemMoved moved);
}

/// <summary>
/// The world's systems that hear of in-place ground item moves (<see cref="IGroundItemMoveObserver"/>).
/// </summary>
sealed class GroundItemMoveObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IGroundItemMoveObserver> _hooks = new(0x47494D56, "ground item move observer");

    /// <summary>
    /// Whether any observer receives ground item moves; no event payload is built without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes a ground item move to every enabled observer, disabling one that throws. Serial phases only.
    /// </summary>
    internal void Observe(World world, in GroundItemMoved moved)
    {
        if (!_hooks.Active) return;

        _hooks.Notify(world, moved, static (hook, w, in value) => hook.GroundItemMoved(w, value));
    }
}
