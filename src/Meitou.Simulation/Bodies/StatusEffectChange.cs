namespace Meitou.Simulation.Bodies;

/// <summary>
/// What changed a character's status effect.
/// </summary>
public enum StatusEffectChangeKind
{
    /// <summary>
    /// The character gained an effect it did not hold.
    /// </summary>
    Applied,

    /// <summary>
    /// The effect was applied again, even if its duration and stack count didn't change.
    /// </summary>
    Reapplied,

    /// <summary>
    /// The effect's timer ran out.
    /// </summary>
    Expired,

    /// <summary>
    /// A caller took the effect off with <see cref="StatusEffect.Remove"/> or <see cref="StatusEffects.Forget"/>.
    /// </summary>
    Removed,
}

/// <summary>
/// One change to an effect on a character in the table. Before is null on first application and After is null on removal or expiry.
/// </summary>
/// <param name="Tick">The simulation tick of the change.</param>
/// <param name="Character">The character holding or losing the effect.</param>
/// <param name="Kind">What caused the change.</param>
/// <param name="Before">The previous state, with the remaining clock steps before the final tick on expiry.</param>
/// <param name="After">The state after applying the stacking rule.</param>
public readonly record struct StatusEffectChange(long Tick, CharacterId Character, StatusEffectChangeKind Kind,
    ActiveStatusEffect? Before, ActiveStatusEffect? After)
{
    /// <summary>
    /// The effect id, including an unregistered id removed with <see cref="StatusEffects.Forget"/>.
    /// </summary>
    public string EffectId => (After ?? Before)?.Id ?? "";
}

/// <summary>
/// Receives status effect changes in serial phases, after the effect and its modifier entries have been updated.
/// For suspended characters, computed stats may still reflect the old values until the next active modifier update.
/// Loading and ordinary countdown steps don't trigger callbacks.
/// Observers may read the world and update their own state. Queue world changes for Inputs.
/// Another system may apply an effect during world setup before this observer's own Ready call.
/// </summary>
public interface IStatusEffectObserver : ITickSystem
{
    /// <summary>
    /// Called once per change, in system order. If the observer throws, it's disabled for this world.
    /// </summary>
    void StatusEffectChanged(World world, in StatusEffectChange change);
}

/// <summary>
/// The world's registered status effect observers.
/// </summary>
sealed class StatusEffectObservers
{
    /// <summary>
    /// A listener changing effects would re-enter the list and reorder changes for later listeners.
    /// </summary>
    bool _notifying;

    /// <summary>
    /// Observers in system order, with their faults.
    /// </summary>
    internal SerialHooks<IStatusEffectObserver> Hooks { get; } = new(0x53454658, "status effect observer");

    /// <summary>
    /// Check before writing an effect. Observers run only on the simulation thread and may not change effects themselves.
    /// </summary>
    internal void CheckChange(World world)
    {
        if (!Hooks.Active) return;
        if (world.Characters.Phase == TablePhase.Parallel || _notifying)
            throw new InvalidOperationException("Change status effects in a serial phase outside status effect observers.");
    }

    /// <summary>
    /// Notifies observers after both modifier sets have been updated.
    /// </summary>
    internal void Tell(World world, in StatusEffectChange change)
    {
        _notifying = true;
        try
        {
            Hooks.Notify(world, change, static (observer, w, in value) => observer.StatusEffectChanged(w, value));
        }
        finally
        {
            _notifying = false;
        }
    }
}
