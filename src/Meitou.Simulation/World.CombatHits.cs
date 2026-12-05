using Meitou.Simulation.Combat;

namespace Meitou.Simulation;

/// <summary>
/// The world's combat hits: the systems that observe them and the host's feed.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// The host's hit feed (see <see cref="CombatHitFeed"/>).
    /// </summary>
    volatile System.Collections.Concurrent.ConcurrentQueue<CombatHit>? _combatHitFeed;

    /// <summary>
    /// The systems observing resolved hits (<see cref="ICombatHitObserver"/>).
    /// </summary>
    internal CombatHitObservers CombatHitObservers { get; } = new();

    /// <summary>
    /// Whether a system observes the hits.
    /// </summary>
    internal bool HasCombatHitObservers => CombatHitObservers.Active;

    /// <summary>
    /// A resolved hit has somewhere to go (an observer or <see cref="CombatHitFeed"/>); the combat paths build no payload otherwise.
    /// </summary>
    internal bool WantsCombatHits => CombatHitObservers.Active || _combatHitFeed is not null;

    /// <summary>
    /// A copy of every resolved hit for the host (the mods' hit feeds, docs/modding.md); null (the default) records none. The host sets it and
    /// empties it every frame. Display only like <see cref="BloodMarks"/>: nothing in the simulation reads it, so it cannot change a run.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentQueue<CombatHit>? CombatHitFeed
    {
        get => _combatHitFeed;
        set => _combatHitFeed = value;
    }

    /// <summary>
    /// Serial, after the contact's ordinary consequences; no public emitter lets mods fabricate ordinary combat deliveries.
    /// </summary>
    internal void ObserveCombatHit(in CombatHit hit)
    {
        _combatHitFeed?.Enqueue(hit);
        CombatHitObservers.Observe(this, hit);
    }
}
