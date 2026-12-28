namespace Meitou.Simulation;

/// <summary>
/// In-place compaction for lists of indices drawn from overlapping sets.
/// </summary>
internal static class SortedIndices
{
    /// <summary>
    /// Leaves one entry per index in ascending order.
    /// </summary>
    internal static void SortUnique(List<int> indices)
    {
        if (indices.Count < 2) return;

        indices.Sort();
        DeduplicateSorted(indices);
    }

    /// <summary>
    /// Compacts a sorted list in place, removing adjacent duplicate slots.
    /// </summary>
    internal static void DeduplicateSorted(List<int> sorted)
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
