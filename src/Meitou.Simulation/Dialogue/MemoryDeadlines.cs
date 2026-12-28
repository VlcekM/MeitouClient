namespace Meitou.Simulation.Dialogue;

/// <summary>
/// One pending memory pass per squad. Writes can advance the pass. A refresh to a later time can leave a harmless early wakeup, where the pass
/// recomputes the earliest remaining time. Storing write times preserves the whole-hour test at floating-point boundaries.
/// </summary>
sealed class MemoryDeadlines(int hours)
{
    /// <summary>
    /// Earliest possible write time for each pending squad.
    /// </summary>
    readonly Dictionary<int, double> _pending = [];

    /// <summary>
    /// The same times in processing order. Rewrites replace the old pair so frequent updates cannot accumulate stale deadlines.
    /// </summary>
    readonly SortedSet<(double Time, int Squad)> _ordered = [];

    /// <summary>
    /// Whether the whole hours from <paramref name="time"/> to <paramref name="now"/> exceed the limit. The cast saturates on .NET 9 and later.
    /// </summary>
    internal bool Due(double now, double time) => (int)(now - time) > hours;

    /// <summary>
    /// Schedule the squad at the earlier of the pending time and the new write time.
    /// </summary>
    internal void Note(int squad, double time)
    {
        if (!(time < double.PositiveInfinity)) return;

        if (_pending.TryGetValue(squad, out double previous))
        {
            if (previous <= time) return;

            _ordered.Remove((previous, squad));
        }

        _pending[squad] = time;
        _ordered.Add((time, squad));
    }

    /// <summary>
    /// Removes a squad that no longer needs a pass.
    /// </summary>
    internal void Cancel(int squad)
    {
        if (_pending.Remove(squad, out double time)) _ordered.Remove((time, squad));
    }

    /// <summary>
    /// Takes the next due squad. The caller schedules the next pass as it visits that squad.
    /// </summary>
    internal bool TryTake(double now, out int squad)
    {
        var next = _ordered.Min;
        squad = next.Squad;
        if (_ordered.Count == 0 || !Due(now, next.Time)) return false;

        Cancel(squad);
        return true;
    }
}
