using System.Runtime.InteropServices;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The squads' goal list kept across ticks: an entry (worker, sub-target) is refreshed to <see cref="Seconds"/> by every update of the duty that
/// makes it (<c>FUN_140269ff0</c> from the first aid task's update <c>FUN_14034ef20</c> and <c>FUN_1403346d0</c>) and removed when its timer runs out
/// (<c>Platoon::update</c> <c>FUN_14026a320</c>, Verified), so a claim outlives its duty by up to 3 s. <see cref="World.Claims"/> refreshes it once a
/// tick from the sources (<see cref="SquadGoals.Of"/>). Derived from the duties, not hashed or saved.
/// </summary>
public sealed class GoalClaims
{
    /// <summary>
    /// The timer an entry is given, <c>0x40400000</c>.
    /// </summary>
    public const float Seconds = 3;

    /// <summary>
    /// The entries by (worker, target): the squad and the tick at which the timer runs out.
    /// </summary>
    readonly Dictionary<(CharacterId Worker, GoalTarget Target), (int Squad, long Expires)> _map = [];
    /// <summary>
    /// Earliest possible expiry. Extending a timer can leave this early, which only costs one extra sweep.
    /// </summary>
    long _earliest = long.MaxValue;

    /// <summary>
    /// The live workers by target. Readers retain their snapshot across later refreshes, including changes in the same tick.
    /// </summary>
    GoalWorkers? _workers;

    /// <summary>
    /// A scratch list of the expired keys of <see cref="Live"/>.
    /// </summary>
    readonly List<(CharacterId Worker, GoalTarget Target)> _expired = [];
    /// <summary>
    /// The timer in ticks (<see cref="Seconds"/> at the tick length, set by <see cref="Configure"/>; 90 until then).
    /// </summary>
    long _ticks = 90;

    /// <summary>
    /// Sets the timer in ticks from the tick length in seconds.
    /// </summary>
    internal void Configure(float tickSeconds) => _ticks = (long)MathF.Ceiling(Seconds / tickSeconds);

    /// <summary>
    /// The current tick, set by the world before the sources refresh the entries.
    /// </summary>
    internal long Now { get; set; }

    /// <summary>
    /// Gives the entry a full timer (made when absent).
    /// </summary>
    internal void Refresh(int squad, CharacterId worker, GoalTarget target)
    {
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_map, (worker, target), out bool found);
        if (!found || entry.Squad != squad) _workers = null;

        entry = (squad, Now + _ticks);
        _earliest = Math.Min(_earliest, entry.Expires);
    }

    /// <summary>
    /// Reuse the index for all finders until a pair changes squad, appears or expires. A refreshed timer leaves the answers unchanged.
    /// </summary>
    internal GoalWorkers Live(long tick)
    {
        if (_earliest < tick) Expire(tick);
        if (_workers is not null) return _workers;

        var workers = new GoalWorkers(_map.Count);
        foreach (var (key, value) in _map) workers.Add(value.Squad, key.Worker, key.Target);

        _workers = workers;
        return workers;
    }

    /// <summary>
    /// Drop claims strictly past the deadline and find the next time a sweep might remove anything.
    /// </summary>
    void Expire(long tick)
    {
        _earliest = long.MaxValue;
        foreach (var (key, value) in _map)
        {
            if (value.Expires < tick) _expired.Add(key);
            else _earliest = Math.Min(_earliest, value.Expires);
        }

        if (_expired.Count == 0) return;

        _workers = null;
        foreach (var key in _expired) _map.Remove(key);
        _expired.Clear();
    }

    /// <summary>
    /// The entries kept.
    /// </summary>
    public int Count => _map.Count;
}