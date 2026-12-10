namespace Meitou.Simulation.Replication;

/// <summary>
/// Puts what was read into a collection the record made itself: a member with no setter whose collection can be added to (<see cref="RecordShape"/>).
/// </summary>
internal static class WireFill
{
    /// <summary>
    /// Adds <paramref name="source"/>'s items to <paramref name="target"/>.
    /// </summary>
    public static void Collection<TElem>(ICollection<TElem>? target, IEnumerable<TElem>? source)
    {
        if (target is null || source is null) return;

        foreach (var item in source) target.Add(item);
    }

    /// <summary>
    /// Copies <paramref name="source"/>'s items over the first of <paramref name="target"/>'s (an array cannot grow).
    /// </summary>
    public static void Array<TElem>(TElem[]? target, TElem[]? source)
    {
        if (target is null || source is null) return;

        System.Array.Copy(source, target, Math.Min(source.Length, target.Length));
    }

    /// <summary>
    /// Sets <paramref name="source"/>'s keys in <paramref name="target"/>, in its order.
    /// </summary>
    public static void Dictionary<TKey, TValue>(IDictionary<TKey, TValue>? target, IEnumerable<KeyValuePair<TKey, TValue>>? source)
    {
        if (target is null || source is null) return;

        foreach (var pair in source) target[pair.Key] = pair.Value;
    }
}
