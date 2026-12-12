namespace Meitou.Simulation.Replication;

/// <summary>
/// The events of one tick, in the order the collector made them: immutable.
/// </summary>
/// <param name="Index">The entry's number in the log, counting from 0 and never reused.</param>
/// <param name="Tick">The tick the events are stamped with.</param>
/// <param name="Events">The events.</param>
public sealed record WorldEventTick(long Index, long Tick, IReadOnlyList<WorldEvent> Events);

/// <summary>
/// The newest entries of a collector's events, one per tick that had any, for the readers that follow it (the replication send, the host of a
/// listen server): each reads from the entry number it stopped at. Thread-safe; the oldest entries go when it holds too many, so a reader that
/// stops reading costs nothing.
/// </summary>
public sealed class WorldEventLog
{
    /// <summary>
    /// The most entries kept (a little over half a minute of ticks at 30 a second).
    /// </summary>
    public const int Retained = 1024;

    /// <summary>
    /// Guards the list and the numbers.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The kept entries, oldest first.
    /// </summary>
    readonly List<WorldEventTick> _entries = [];

    /// <summary>
    /// The number of the entry at the list's start.
    /// </summary>
    long _first;

    /// <summary>
    /// The number the next entry gets.
    /// </summary>
    public long Next
    {
        get
        {
            lock (_gate) return _first + _entries.Count;
        }
    }

    /// <summary>
    /// Adds the events of tick <paramref name="tick"/> (nothing for an empty list).
    /// </summary>
    internal void Add(long tick, IReadOnlyList<WorldEvent> events)
    {
        if (events.Count == 0) return;

        lock (_gate)
        {
            _entries.Add(new WorldEventTick(_first + _entries.Count, tick, events));
            if (_entries.Count <= Retained) return;

            _entries.RemoveAt(0);
            _first++;
        }
    }

    /// <summary>
    /// The entries numbered <paramref name="from"/> or more (those already gone are skipped), oldest first, and the number to ask from next time.
    /// </summary>
    public IReadOnlyList<WorldEventTick> Since(long from, out long next)
    {
        lock (_gate)
        {
            next = _first + _entries.Count;
            int start = (int)Math.Clamp(from - _first, 0, _entries.Count);
            return start == _entries.Count ? [] : _entries.GetRange(start, _entries.Count - start);
        }
    }
}
