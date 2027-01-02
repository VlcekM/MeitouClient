namespace Meitou.Simulation.Factions;

/// <summary>
/// Leader changes between serial squad refreshes. Only ids and member lists are held so a retained squad cannot pin the registry.
/// </summary>
sealed class ClearedLeaders
{
    /// <summary>
    /// Null for an explicit request. An empty squad waits on its public member list, which mods can edit without changing the roster stamp.
    /// </summary>
    readonly Dictionary<int, List<CharacterId>?> _pending = [];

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
    /// Leave an empty squad pending without sending another election request every refresh.
    /// </summary>
    internal void WaitForMember(Squad squad) => _pending[squad.Id] = squad.Members;

    /// <summary>
    /// The requests due now. The serial refresh takes them before electing anyone, after the workers have joined.
    /// </summary>
    internal List<int> Take()
    {
        _ready.Clear();
        if (_pending.Count == 0) return _ready;

        foreach (var (id, members) in _pending)
            if (members is not { Count: 0 }) _ready.Add(id);

        foreach (int id in _ready) _pending.Remove(id);
        _ready.Sort();
        return _ready;
    }

    /// <summary>
    /// Different squads may lose their leaders on different workers.
    /// </summary>
    void Remember(int id)
    {
        lock (_pending) _pending[id] = null;
    }
}
