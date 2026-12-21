namespace Meitou.Simulation;

/// <summary>
/// Lock-free per-partition slot mailbox: parallel phases post character slots into their own partition's bucket, and the following serial phase drains
/// every posted slot in ascending slot order (deduplicated), matching the exact order of a full table sweep at O(posted) cost.
/// </summary>
sealed class SlotMailbox
{
    /// <summary>
    /// Per-partition buckets (one list per partition index, grown on demand).
    /// </summary>
    List<int>[] _buckets = [];

    /// <summary>
    /// Bucket for serial or non-partitioned callers (always merged and sorted if non-empty).
    /// </summary>
    readonly List<int> _serial = [];

    /// <summary>
    /// Non-zero when any bucket received a slot since the last <see cref="Drain"/>.
    /// </summary>
    int _hasAny;

    /// <summary>
    /// Whether any slot is waiting in the mailbox.
    /// </summary>
    public bool HasAny => Volatile.Read(ref _hasAny) != 0;

    /// <summary>
    /// Ensures at least <paramref name="partitions"/> per-partition buckets exist before a parallel phase starts.
    /// </summary>
    public void Prepare(int partitions)
    {
        if (_buckets.Length >= partitions) return;

        int old = _buckets.Length;
        Array.Resize(ref _buckets, partitions);
        for (int i = old; i < partitions; i++) _buckets[i] = [];
    }

    /// <summary>
    /// Posts <paramref name="slot"/> from partition <paramref name="partitionIndex"/> (owned exclusively by that partition's worker).
    /// </summary>
    public void Post(int partitionIndex, int slot)
    {
        var bucket = _buckets[partitionIndex];
        if (bucket.Count == 0 || bucket[^1] != slot) bucket.Add(slot);
        if (_hasAny == 0) Volatile.Write(ref _hasAny, 1);
    }

    /// <summary>
    /// Posts <paramref name="slot"/> from a serial phase.
    /// </summary>
    public void PostSerial(int slot)
    {
        _serial.Add(slot);
        Volatile.Write(ref _hasAny, 1);
    }

    /// <summary>
    /// Drains all posted slots into <paramref name="into"/> in strictly ascending, deduplicated slot order, and empties the mailbox.
    /// </summary>
    public bool Drain(List<int> into)
    {
        into.Clear();
        if (Interlocked.Exchange(ref _hasAny, 0) == 0) return false;

        int prev = -1;
        bool sorted = true;
        bool hasDuplicates = false;

        for (int b = 0; b < _buckets.Length; b++)
        {
            var bucket = _buckets[b];
            for (int i = 0; i < bucket.Count; i++)
            {
                int slot = bucket[i];
                if (slot < prev) sorted = false;
                else if (slot == prev) hasDuplicates = true;
                prev = slot;
                into.Add(slot);
            }

            bucket.Clear();
        }

        if (_serial.Count > 0)
        {
            for (int i = 0; i < _serial.Count; i++)
            {
                int slot = _serial[i];
                if (slot < prev) sorted = false;
                else if (slot == prev) hasDuplicates = true;
                prev = slot;
                into.Add(slot);
            }

            _serial.Clear();
        }

        if (into.Count == 0) return false;

        if (!sorted)
        {
            into.Sort();
            hasDuplicates = true;
        }

        if (hasDuplicates) DeduplicateSorted(into);
        return true;
    }

    /// <summary>
    /// Compacts a sorted list in place, removing adjacent duplicate slots.
    /// </summary>
    static void DeduplicateSorted(List<int> sorted)
    {
        int write = 1;
        for (int read = 1; read < sorted.Count; read++)
        {
            if (sorted[read] == sorted[write - 1]) continue;

            if (write != read) sorted[write] = sorted[read];
            write++;
        }

        if (write < sorted.Count) sorted.RemoveRange(write, sorted.Count - write);
    }
}
