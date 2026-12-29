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
/// A change made while observers are being told takes effect at once and is told next; one made in a parallel phase is told at the commit.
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
/// The world's registered status effect observers. No change is refused for its timing: an exception would reach the mod making the change, which
/// may only be answering another mod's hook.
/// </summary>
sealed class StatusEffectObservers
{
    /// <summary>
    /// The most changes one observer may answer a change with, its answers to those answers included, before it is taken to be answering without
    /// end. An engine choice: several times the characters of a crowded world, and about a millisecond's work.
    /// </summary>
    const int MostAnswers = 10_000;

    /// <summary>
    /// The observer being told of a change now, by its place in <see cref="Hooks"/>; -1 while none is.
    /// </summary>
    int _told = -1;

    /// <summary>
    /// How many changes each observer, by its place in <see cref="Hooks"/>, has made in answer since <see cref="TellWaiting"/> began.
    /// </summary>
    int[] _answers = [];

    /// <summary>
    /// Changes not told yet, oldest first. Empty between calls into the effects, but for the parallel phases'.
    /// </summary>
    readonly Queue<StatusEffectChange> _waiting = new();

    /// <summary>
    /// Changes made in this tick's parallel phases, in the order the threads made them; locked while written.
    /// </summary>
    readonly List<StatusEffectChange> _parallel = [];

    /// <summary>
    /// Observers in system order, with their faults.
    /// </summary>
    internal SerialHooks<IStatusEffectObserver> Hooks { get; } = new(0x53454658, "status effect observer");

    /// <summary>
    /// Notes <paramref name="change"/>, made just now with both modifier sets updated, for <see cref="TellWaiting"/>. The simulation's thread, or
    /// any in a parallel phase.
    /// </summary>
    internal void Add(World world, in StatusEffectChange change)
    {
        if (world.Characters.Phase == TablePhase.Parallel)
        {
            lock (_parallel) _parallel.Add(change);
            return;
        }

        _waiting.Enqueue(change);
        if (_told >= 0 && ++_answers[_told] > MostAnswers) Hooks.Disable(_told, $"it answered one change with over {MostAnswers} of its own");
    }

    /// <summary>
    /// Tells every change waiting, those made in answer included, each to all observers before the next, so all hear them in the order they were
    /// made. Nothing while observers are being told already (the call telling them goes on to it) or in a parallel phase (the commit tells it).
    /// </summary>
    internal void TellWaiting(World world)
    {
        if (_told >= 0 || world.Characters.Phase == TablePhase.Parallel) return;

        if (_parallel.Count > 0) TakeParallel();
        if (_waiting.Count == 0) return;

        if (_answers.Length < Hooks.Count) _answers = new int[Hooks.Count];
        else Array.Clear(_answers);

        while (_waiting.TryDequeue(out var change)) Deliver(world, change);
    }

    /// <summary>
    /// Puts the parallel phases' changes in line by slot, each character's own in the order made: the same on any number of threads while one
    /// thread changes a character's effects, as the effects themselves need.
    /// </summary>
    void TakeParallel()
    {
        foreach (var change in _parallel.OrderBy(c => c.Character.Slot)) _waiting.Enqueue(change);

        _parallel.Clear();
    }

    /// <summary>
    /// Passes one change to every observer still called, disabling one that throws.
    /// </summary>
    void Deliver(World world, in StatusEffectChange change)
    {
        for (int i = 0; i < Hooks.Count; i++)
        {
            if (!Hooks.Enabled(i)) continue;

            _told = i;
            try
            {
                Hooks[i].StatusEffectChanged(world, change);
            }
            catch (Exception e)
            {
                Hooks.Threw(i, e);
            }
            finally
            {
                _told = -1;
            }
        }
    }
}
