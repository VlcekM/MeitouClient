namespace Meitou.Simulation.Replication;

/// <summary>
/// Zone lists borrowed by one parallel encode. Each send keeps its own encoded sets after the workers finish.
/// </summary>
internal sealed class ZoneCharacters : IDisposable
{
    /// <summary>
    /// One idle grouping per encoding thread, unavailable while its workers read it.
    /// </summary>
    [ThreadStatic]
    static ZoneCharacters? s_idle;

    /// <summary>
    /// Cleared lists in the order zones were encountered in the last send.
    /// </summary>
    readonly Queue<List<CharacterSnapshot>> _spare = new();

    /// <summary>
    /// The public characters by zone in slot order.
    /// </summary>
    internal Dictionary<int, List<CharacterSnapshot>> Lists { get; } = [];

    /// <summary>
    /// Scratch union of character, spatial and departing zones for the parallel encode.
    /// </summary>
    internal HashSet<int> Keys { get; } = [];

    /// <summary>
    /// Groups the public characters in one pass, leaving out the masked ones.
    /// </summary>
    internal static ZoneCharacters Group(ReplicationParts parts, StealthMasks masks)
    {
        var groups = s_idle ?? new ZoneCharacters();
        s_idle = null;

        bool filterMasked = masks.Sneakers.Count != 0;
        var characters = parts.Characters;
        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            if (filterMasked && masks.IsMasked(c)) continue;

            int key = ZoneKeys.KeyAt(c.Position.X, c.Position.Z);
            if (!groups.Lists.TryGetValue(key, out var list))
            {
                list = groups._spare.TryDequeue(out var free) ? free : [];
                groups.Lists.Add(key, list);
            }

            list.Add(c);
        }

        return groups;
    }

    /// <summary>
    /// Drops every snapshot reference and bounds retained list capacity after a crowded send.
    /// </summary>
    public void Dispose()
    {
        _spare.Clear();
        foreach (var list in Lists.Values)
        {
            if (list.Capacity > 2048 || _spare.Count >= 512) continue;

            list.Clear();
            _spare.Enqueue(list);
        }

        Lists.Clear();
        Keys.Clear();
        if (Keys.Capacity <= 8192) s_idle = this;
    }
}
