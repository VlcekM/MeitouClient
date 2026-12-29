using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// Sorts a list of large items by a small key each: the keys are sorted with the items' places and each item moves once. Sorted in place by a
/// comparison, the thousands of grass patches' records moved at every swap, 6 % of the render thread at Shark.
/// </summary>
sealed class KeySort<TKey, TItem> where TKey : unmanaged, IComparable<TKey>
{
    /// <summary>
    /// Scratch: the items' keys.
    /// </summary>
    TKey[] _keys = [];

    /// <summary>
    /// The keys in input order at the last sort. A snapped camera can give the same keys for many frames, even when the items' other data changes.
    /// </summary>
    TKey[] _previous = [];

    /// <summary>
    /// How many keys <see cref="_places"/> was sorted for.
    /// </summary>
    int _sortedCount;

    /// <summary>
    /// Scratch: the items' places in the list as given.
    /// </summary>
    int[] _places = [];

    /// <summary>
    /// Scratch: the items as given, cleared after each sort (it would keep their objects alive).
    /// </summary>
    TItem[] _items = [];

    /// <summary>
    /// Sorts <paramref name="list"/> by <paramref name="key"/>, ascending (items of equal keys in no set order).
    /// </summary>
    public void Sort(List<TItem> list, Func<TItem, TKey> key)
    {
        int count = list.Count;
        if (count < 2) return;
        if (_keys.Length < count) Grow(count);

        var items = CollectionsMarshal.AsSpan(list);
        var keys = _keys.AsSpan(0, count);
        for (int i = 0; i < count; i++) keys[i] = key(items[i]);

        var previous = _previous.AsSpan(0, count);
        if (count != _sortedCount || !MemoryMarshal.AsBytes(keys).SequenceEqual(MemoryMarshal.AsBytes(previous)))
        {
            keys.CopyTo(previous);
            for (int i = 0; i < count; i++) _places[i] = i;
            keys.Sort(_places.AsSpan(0, count));
            _sortedCount = count;
        }

        // Only the permutation survives. Fetch every item from this frame, including replacements at the same distance.
        items.CopyTo(_items);
        for (int i = 0; i < count; i++) items[i] = _items[_places[i]];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TItem>()) _items.AsSpan(0, count).Clear();
    }

    /// <summary>
    /// Makes the scratch arrays at least <paramref name="count"/> long.
    /// </summary>
    void Grow(int count)
    {
        int length = Math.Max(count, _keys.Length * 2);
        _keys = new TKey[length];
        _previous = new TKey[length];
        _places = new int[length];
        _items = new TItem[length];
    }
}
