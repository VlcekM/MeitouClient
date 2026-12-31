using System.Collections.Frozen;

namespace Meitou.Data.Gameplay;

/// <summary>
/// Where an item may be kept (docs/modding.md "Where an item may be kept"): a code mod names an item record and the bags, containers and
/// buildings (by record id) that may hold it; every other bag, container and building storage then refuses it, by hand or by the game's own
/// choice, while a character's own grid, worn slots and the ground stay open to it. An item no mod names goes anywhere, as in the original.
/// Several mods naming one item add up: any holder one of them names takes it. Claimed while mods load, before any world runs, and read on any
/// thread. Engine API, not in the original.
/// </summary>
public static class ItemKeeping
{
    /// <summary>
    /// Synchronizes mutations to <see cref="Claims"/> and rebuilds of <see cref="s_holders"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// The holders each named item may be kept in, by the item's record id, while mods load.
    /// </summary>
    static readonly Dictionary<string, HashSet<string>> Claims = new(StringComparer.Ordinal);

    /// <summary>
    /// The claims as the readers see them, made again after each claim.
    /// </summary>
    static volatile FrozenDictionary<string, FrozenSet<string>> s_holders = FrozenDictionary<string, FrozenSet<string>>.Empty;

    /// <summary>
    /// Lets <paramref name="item"/> be kept only in <paramref name="holders"/> (bag, container and building record ids) besides a character's own
    /// grid and slots and the ground; holders an earlier claim named stay.
    /// </summary>
    public static void Claim(string item, IEnumerable<string> holders)
    {
        ArgumentException.ThrowIfNullOrEmpty(item);
        ArgumentNullException.ThrowIfNull(holders);

        lock (Gate)
        {
            if (!Claims.TryGetValue(item, out var set)) Claims[item] = set = new(StringComparer.Ordinal);
            foreach (string holder in holders)
            {
                ArgumentException.ThrowIfNullOrEmpty(holder, nameof(holders));
                set.Add(holder);
            }

            s_holders = Claims.ToFrozenDictionary(c => c.Key, c => c.Value.ToFrozenSet(StringComparer.Ordinal), StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Forgets every claim (the mods unloaded, a test's end).
    /// </summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Claims.Clear();
            s_holders = FrozenDictionary<string, FrozenSet<string>>.Empty;
        }
    }

    /// <summary>
    /// Whether any mod limits where <paramref name="item"/> may be kept.
    /// </summary>
    public static bool Limited(string item) => s_holders.ContainsKey(item);

    /// <summary>
    /// Whether the bag, container or building <paramref name="holder"/> (its record id) may hold <paramref name="item"/>: always, unless a mod
    /// limits the item to holders that leave it out.
    /// </summary>
    public static bool Holds(string holder, string item) => !s_holders.TryGetValue(item, out var holders) || holders.Contains(holder);
}
