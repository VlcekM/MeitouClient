namespace Meitou.Simulation.Factions;

/// <summary>
/// Leader changes between serial squad refreshes. Only ids are held so a retained squad cannot keep a registry or another squad alive.
/// </summary>
sealed class ClearedLeaders
{
    /// <summary>
    /// A squad may ask for a leader more than once or be given one before the next refresh.
    /// </summary>
    readonly HashSet<int> _pending = [];

    /// <summary>
    /// Detached in registry order so a squad without a successor can request another look during the refresh.
    /// </summary>
    readonly List<int> _ready = [];

    /// <summary>
    /// Event handler shared by all squads of the registry.
    /// </summary>
    internal Action<int> Mark { get; }

    /// <summary>
    /// Allocate the listener once.
    /// </summary>
    internal ClearedLeaders() => Mark = Remember;

    /// <summary>
    /// A full refresh already checks every squad, including any added or replaced since the last one.
    /// </summary>
    internal void Clear() => _pending.Clear();

    /// <summary>
    /// The requests due now. Both this and <see cref="Clear"/> run after the workers have joined.
    /// </summary>
    internal List<int> Take()
    {
        _ready.Clear();
        if (_pending.Count == 0) return _ready;

        _ready.AddRange(_pending);
        _pending.Clear();
        _ready.Sort();
        return _ready;
    }

    /// <summary>
    /// Different squads may lose their leaders on different workers.
    /// </summary>
    void Remember(int id)
    {
        lock (_pending) _pending.Add(id);
    }
}
