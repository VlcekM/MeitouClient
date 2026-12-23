using System.Runtime.InteropServices;

namespace Meitou.Simulation.Aggro;

/// <summary>
/// A listener's hearing memory of one target: the tick of its last full check (-1: none), its answer, and the tick its alarm runs out.
/// </summary>
struct HeardPair
{
    /// <summary>
    /// The heard character's slot and generation.
    /// </summary>
    public int Target, Generation;

    /// <summary>
    /// The tick of the last full check (-1: none) and the tick the alarm runs out.
    /// </summary>
    public long Checked, AlarmUntil;

    /// <summary>
    /// The last full check's answer.
    /// </summary>
    public bool Heard;
}

/// <summary>
/// A listener's hearing memory, one <see cref="HeardPair"/> per target slot: the pairs in slot order, found by binary search, then a few new ones
/// (<see cref="MostNew"/>) in the order they came, put in place together. In a crowded town a look adds hundreds, and putting each in place alone
/// moved half the list every time.
/// </summary>
sealed class HeardPairs
{
    #region State

    /// <summary>
    /// The new pairs kept at the end before they are put in place (<see cref="Settle"/>).
    /// </summary>
    const int MostNew = 32;

    /// <summary>
    /// The pairs: the first <see cref="_ordered"/> in slot order, the rest new.
    /// </summary>
    readonly List<HeardPair> _pairs = [];

    /// <summary>
    /// How many of <see cref="_pairs"/> are in slot order.
    /// </summary>
    int _ordered;

    /// <summary>
    /// How many targets are remembered.
    /// </summary>
    public int Count => _pairs.Count;

    /// <summary>
    /// How many pairs the memory holds room for.
    /// </summary>
    public int Capacity => _pairs.Capacity;

    /// <summary>
    /// The pair at <paramref name="index"/> (<see cref="Find"/>), until the next <see cref="Add"/> or <see cref="Prune"/>.
    /// </summary>
    public HeardPair this[int index]
    {
        get => _pairs[index];
        set => _pairs[index] = value;
    }

    #endregion

    #region Pairs

    /// <summary>
    /// The index of the pair of <paramref name="target"/> (its generation); -1 when none.
    /// </summary>
    public int Find(int target, int generation)
    {
        int k = PlaceOf(target);
        return k >= 0 && _pairs[k].Generation == generation ? k : -1;
    }

    /// <summary>
    /// Adds a pair, over a stale one of the same slot.
    /// </summary>
    public void Add(in HeardPair pair)
    {
        int k = PlaceOf(pair.Target);
        if (k >= 0)
        {
            _pairs[k] = pair;
            return;
        }

        _pairs.Add(pair);
        if (_pairs.Count - _ordered >= MostNew) Settle();
    }

    /// <summary>
    /// Drops the pairs whose target is gone, and those checked at least <paramref name="cooldown"/> ticks ago with no alarm running.
    /// </summary>
    public void Prune(World world, long cooldown)
    {
        Settle();
        var prev = world.Characters.Previous;

        // The kept pairs move down in order, so many expired ones cost one pass.
        int kept = 0;
        for (int k = 0; k < _pairs.Count; k++)
        {
            var x = _pairs[k];
            bool expired = !prev[x.Target].Alive || prev[x.Target].Generation != x.Generation
                || (x.Checked < 0 || world.Tick - x.Checked >= cooldown) && world.Tick >= x.AlarmUntil;
            if (expired) continue;

            if (kept != k) _pairs[kept] = x;
            kept++;
        }

        _pairs.RemoveRange(kept, _pairs.Count - kept);
        _ordered = kept;
    }

    /// <summary>
    /// The pairs in slot order.
    /// </summary>
    public IReadOnlyList<HeardPair> InOrder()
    {
        Settle();
        return _pairs;
    }

    #endregion

    #region Order

    /// <summary>
    /// The index of the pair of slot <paramref name="target"/>, whatever its generation; -1 when none.
    /// </summary>
    int PlaceOf(int target)
    {
        var pairs = CollectionsMarshal.AsSpan(_pairs);
        int lo = 0, hi = _ordered;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (pairs[mid].Target < target) lo = mid + 1;
            else hi = mid;
        }

        if (lo < _ordered && pairs[lo].Target == target) return lo;

        for (int k = _ordered; k < pairs.Length; k++)
            if (pairs[k].Target == target) return k;

        return -1;
    }

    /// <summary>
    /// Puts the new pairs in slot order among the others: one merge from the end, each pair moved once.
    /// </summary>
    void Settle()
    {
        int count = _pairs.Count - _ordered;
        if (count == 0) return;

        Span<HeardPair> added = stackalloc HeardPair[count];
        var pairs = CollectionsMarshal.AsSpan(_pairs);
        pairs[_ordered..].CopyTo(added);
        added.Sort(static (a, b) => a.Target.CompareTo(b.Target));

        int left = _ordered - 1;
        for (int k = count - 1, at = pairs.Length - 1; k >= 0; at--)
        {
            if (left >= 0 && pairs[left].Target > added[k].Target) pairs[at] = pairs[left--];
            else pairs[at] = added[k--];
        }

        _ordered = _pairs.Count;
    }

    #endregion
}
