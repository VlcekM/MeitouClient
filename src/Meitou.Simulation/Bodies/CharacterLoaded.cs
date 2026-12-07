namespace Meitou.Simulation.Bodies;

/// <summary>
/// A character ready to read in the committed table. Character is its live slot and generation in this world. Tick is the delivery tick.
/// </summary>
public readonly record struct CharacterLoaded(long Tick, CharacterId Character);

/// <summary>
/// A system told about resident characters after world readiness, and subsequent admissions after their simulation step commits.
/// Read Previous[slot] and Cold(slot) on the simulation owner during the call. Queue commands for changes.
/// Callbacks are serial, in system order. A throwing registration is disabled for this world.
/// </summary>
public interface ICharacterLoadedObserver : ITickSystem
{
    /// <summary>
    /// The live generation is committed and its setup operation has finished.
    /// </summary>
    void Loaded(World world, in CharacterLoaded notice);
}

/// <summary>
/// Records table admissions while observed. Only world-local generational ids wait for their setup to finish.
/// </summary>
sealed class CharacterLoadedObservers
{
    /// <summary>
    /// The enabled registrations and their world-local faults.
    /// </summary>
    internal SerialHooks<ICharacterLoadedObserver> Hooks { get; } = new(0x434C4F44, "character loaded observer");

    /// <summary>
    /// The inserted generation and the nesting depth of the serial operation that owns it.
    /// </summary>
    readonly record struct Admission(CharacterId Id, int SetupDepth);
    /// <summary>
    /// Admissions in insertion order, including those of nested operations which can finish before their caller.
    /// </summary>
    readonly List<Admission> _pending = [];
    /// <summary>
    /// Nesting of the active setup operations on the simulation owner. Only a failed operation inspects its own suffix.
    /// </summary>
    int _depth;
    /// <summary>
    /// A publication is already walking the pending list.
    /// </summary>
    bool _telling;

    /// <summary>
    /// Live ids excluded from the initial resident pass after a pre-activation setup failed. Allocated only on that fault.
    /// </summary>
    HashSet<CharacterId>? _rejectedBeforeReady;

    /// <summary>
    /// Records an insertion in an active setup or an accepted world.
    /// </summary>
    internal void Added(CharacterId id, bool ready)
    {
        if (Hooks.Active && (ready || _depth != 0)) _pending.Add(new(id, _depth));
    }

    /// <summary>
    /// Owns the raw insertions of one serial setup. A completed nested operation owns its own admissions.
    /// </summary>
    internal ref struct Setup
    {
        /// <summary>
        /// The subscribed world-local holder. A default scope needs no bookkeeping.
        /// </summary>
        readonly CharacterLoadedObservers? _loads;
        /// <summary>
        /// The insertion position when this operation began.
        /// </summary>
        readonly int _first;
        /// <summary>
        /// Whether delivery had opened when the operation began.
        /// </summary>
        readonly bool _ready;
        /// <summary>
        /// The owning operation returned successfully.
        /// </summary>
        bool _complete;

        /// <summary>
        /// Starts one serial setup on the observed world.
        /// </summary>
        internal Setup(CharacterLoadedObservers loads, bool ready)
        {
            _loads = loads;
            _ready = ready;
            _first = loads._pending.Count;
            loads._depth++;
        }

        /// <summary>
        /// Called after native setup or the serial handler returns.
        /// </summary>
        internal void Complete() => _complete = true;

        /// <summary>
        /// Closes this scope before its caller continues or handles its exception.
        /// </summary>
        public readonly void Dispose() => _loads?.EndSetup(_first, _ready, _complete);
    }

    /// <summary>
    /// On failure, removes only this operation's raw insertions. Successful inner setups keep their place in the queue.
    /// </summary>
    void EndSetup(int first, bool ready, bool complete)
    {
        int depth = _depth--;
        if (!complete)
        {
            int keep = first;
            for (int i = first; i < _pending.Count; i++)
            {
                var entry = _pending[i];
                if (entry.SetupDepth != depth) _pending[keep++] = entry;
                else if (!ready) (_rejectedBeforeReady ??= []).Add(entry.Id);
            }

            _pending.RemoveRange(keep, _pending.Count - keep);
        }

        // Initial residents come from the accepted table. A tool world may never be activated.
        if (!ready && _depth == 0) _pending.Clear();
    }

    /// <summary>
    /// Takes the initial resident characters once, after all world-ready systems, in slot order.
    /// </summary>
    internal void TellResidentCharacters(World world)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!table.Previous[slot].Alive) continue;
            var id = table.IdOf(slot);
            if (_rejectedBeforeReady?.Contains(id) != true) _pending.Add(new(id, 0));
        }

        _rejectedBeforeReady = null;
        TellPending(world);
    }

    /// <summary>
    /// Delivers at a committed boundary, checking the generation before each registered callback.
    /// </summary>
    internal void TellPending(World world)
    {
        int count = _pending.Count;
        if (count == 0 || _depth != 0 || _telling || !world.ReadyForLifecycleNotices) return;

        _telling = true;
        try
        {
            for (int i = 0; i < count && Hooks.Active; i++)
            {
                var notice = new CharacterLoaded(world.Tick, _pending[i].Id);
                Hooks.Notify(world, notice, static (observer, w, in value) =>
                {
                    if (w.Characters.IsAlive(value.Character)) observer.Loaded(w, value);
                });
            }
        }
        finally
        {
            _pending.RemoveRange(0, count);
            _telling = false;
        }
    }
}
