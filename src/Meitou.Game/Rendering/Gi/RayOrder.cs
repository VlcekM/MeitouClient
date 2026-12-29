namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// A candidate for the traced scene, ordered by a distance key.
/// </summary>
internal readonly struct RayOrder(float key, int index) : IComparable<RayOrder>
{
    /// <summary>
    /// The sort key (distance, or distance over radius when angled).
    /// </summary>
    public readonly float Key = key;

    /// <summary>
    /// The candidate's index in the source list.
    /// </summary>
    public readonly int Index = index;

    /// <summary>
    /// Orders ascending by <see cref="Key"/>, breaking ties by <see cref="Index"/>.
    /// </summary>
    public int CompareTo(RayOrder other)
    {
        int c = Key.CompareTo(other.Key);
        return c != 0 ? c : Index.CompareTo(other.Index);
    }

    /// <summary>
    /// Partitions the candidates in place and returns the best <paramref name="limit"/>, optionally sorted.
    /// </summary>
    public static Span<RayOrder> SelectTop(Span<RayOrder> orders, int limit, bool sort)
    {
        if (orders.Length > limit) Partition(orders, limit);

        var top = orders[..Math.Min(orders.Length, limit)];
        if (sort) top.Sort();

        return top;
    }

    /// <summary>
    /// Partitions <paramref name="span"/> in linear time so its first <paramref name="count"/> elements hold the smallest keys (3-way median-of-three
    /// quickselect, immune to duplicate-key degradation).
    /// </summary>
    static void Partition(Span<RayOrder> span, int count)
    {
        int lo = 0, hi = span.Length - 1;
        while (hi > lo)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (span[mid].Key < span[lo].Key) (span[lo], span[mid]) = (span[mid], span[lo]);
            if (span[hi].Key < span[lo].Key) (span[lo], span[hi]) = (span[hi], span[lo]);
            if (span[hi].Key < span[mid].Key) (span[mid], span[hi]) = (span[hi], span[mid]);
            float pivot = span[mid].Key;

            int lt = lo, i = lo, gt = hi;
            while (i <= gt)
            {
                float k = span[i].Key;
                if (k < pivot)
                {
                    (span[lt], span[i]) = (span[i], span[lt]);
                    lt++;
                    i++;
                }
                else if (k > pivot)
                {
                    (span[i], span[gt]) = (span[gt], span[i]);
                    gt--;
                }
                else i++;
            }

            if (count <= lt) hi = lt - 1;
            else if (count > gt + 1) lo = gt + 1;
            else break;
        }
    }
}
