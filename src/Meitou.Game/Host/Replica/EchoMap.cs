namespace Meitou.Game.Host.Replica;

/// <summary>
/// What the replica's echoes share over their maps of pending overrides.
/// </summary>
static class EchoMap
{
    /// <summary>
    /// The one way to drop an echo's settled overrides: removes the entries of <paramref name="map"/> matching <paramref name="settled"/> and says
    /// whether there were any; never write the loop in an echo itself.
    /// </summary>
    public static bool Settle<TKey, TVal>(Dictionary<TKey, TVal> map, Func<TVal, bool> settled) where TKey : notnull
    {
        if (map.Count == 0) return false;

        List<TKey>? done = null;
        foreach (var (key, val) in map)
        {
            if (!settled(val)) continue;

            done ??= [];
            done.Add(key);
        }

        if (done is null) return false;

        foreach (var key in done) map.Remove(key);
        return true;
    }
}
