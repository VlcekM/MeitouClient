using System.Numerics;

namespace Meitou.Simulation.Crime;

/// <summary>
/// Nearby witnesses in slot order. The grid contains each character once, so a bit per slot replaces sorting a dense crowd for every suspect.
/// </summary>
sealed class NearbyLookers
{
    /// <summary>
    /// The slots hit by one grid query, cleared as the list is read out.
    /// </summary>
    ulong[] _hits = [];

    /// <summary>
    /// The result, valid until the next call on this instance.
    /// </summary>
    readonly List<int> _slots = [];

    /// <summary>
    /// Queries the current positions and enumerates each word from its lowest slot up.
    /// </summary>
    public List<int> Find(World world, Vector3 at, float radius)
    {
        int words = (world.Characters.HighWater + ColumnBits.Word - 1) / ColumnBits.Word;
        if (_hits.Length < words) _hits = new ulong[Math.Max(words, _hits.Length * 2)];

        world.NextGrid().QueryWithin(at.X, at.Z, radius, ref _hits, Mark);
        _slots.Clear();
        for (int i = 0; i < words; i++)
        {
            ulong mask = _hits[i];
            if (mask == 0) continue;

            _hits[i] = 0;
            for (; mask != 0; mask &= mask - 1) _slots.Add(i * ColumnBits.Word + BitOperations.TrailingZeroCount(mask));
        }

        return _slots;
    }

    /// <summary>
    /// Marks a candidate at its slot in the table.
    /// </summary>
    static void Mark(int slot, ref ulong[] hits) => hits[slot / ColumnBits.Word] |= 1UL << (slot % ColumnBits.Word);
}
