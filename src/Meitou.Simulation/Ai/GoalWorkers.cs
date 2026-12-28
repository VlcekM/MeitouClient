using System.Runtime.InteropServices;

namespace Meitou.Simulation.Ai;

/// <summary>
/// Workers grouped by their sub-target. A single backing list keeps one-target claims compact even in a world with many active squads.
/// </summary>
sealed class GoalWorkers(int capacity)
{
    /// <summary>
    /// A worker and the previous entry for the same target (-1 for the first).
    /// </summary>
    readonly record struct Entry(int Squad, CharacterId Worker, int Previous);

    /// <summary>
    /// The latest entry for each body or place.
    /// </summary>
    readonly Dictionary<GoalTarget, int> _heads = new(capacity);

    /// <summary>
    /// The entries of every target, linked by <see cref="Entry.Previous"/>.
    /// </summary>
    readonly List<Entry> _entries = new(capacity);

    /// <summary>
    /// Appends a claim while gathering a snapshot or a finder's own additions. A published snapshot stays read-only.
    /// </summary>
    internal void Add(int squad, CharacterId worker, GoalTarget target)
    {
        ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_heads, target, out bool found);
        _entries.Add(new Entry(squad, worker, found ? head : -1));
        head = _entries.Count - 1;
    }

    /// <summary>
    /// Counts workers on this target in the given squad (null for any squad), excluding the asker and the target itself.
    /// </summary>
    internal int Count(int? squad, CharacterId asker, GoalTarget target)
    {
        if (!_heads.TryGetValue(target, out int head)) return 0;

        int count = 0;
        while (head >= 0)
        {
            var entry = _entries[head];
            bool match = !squad.HasValue || entry.Squad == squad.Value;
            if (match && entry.Worker != asker && entry.Worker != target.Body) count++;

            head = entry.Previous;
        }

        return count;
    }

    /// <summary>
    /// Whether this worker has any entry on this target.
    /// </summary>
    internal bool Contains(CharacterId worker, GoalTarget target)
    {
        if (!_heads.TryGetValue(target, out int head)) return false;

        while (head >= 0)
        {
            var entry = _entries[head];
            if (entry.Worker == worker) return true;

            head = entry.Previous;
        }

        return false;
    }
}
