namespace Meitou.Simulation.Aggro;

/// <summary>
/// Picks the nearest of many slots by squared distance, without sorting them all. One per thread; reused between looks.
/// </summary>
sealed class NearestSlots
{
    /// <summary>
    /// The slots added, with their squared distances.
    /// </summary>
    (float D2, int Slot)[] _items = new (float, int)[256];

    /// <summary>
    /// How many <see cref="_items"/> hold.
    /// </summary>
    int _count;

    /// <summary>
    /// The last answer of <see cref="Nearest"/>.
    /// </summary>
    int[] _picked = new int[128];

    /// <summary>
    /// How many slots the selection is of.
    /// </summary>
    int _take;

    /// <summary>
    /// The squared distance of the farthest slot still in the running: nobody beyond it can be one of the nearest.
    /// </summary>
    public float Limit { get; private set; }

    /// <summary>
    /// Starts a new selection of the <paramref name="take"/> nearest.
    /// </summary>
    public void Begin(int take)
    {
        (_count, _take, Limit) = (0, take, float.PositiveInfinity);
        if (_items.Length < take * 2) _items = new (float, int)[take * 2];
        if (_picked.Length < take) _picked = new int[take];
    }

    /// <summary>
    /// Whether nobody at squared distance <paramref name="d2"/> can be one of the nearest any more.
    /// </summary>
    public bool Beyond(float d2) => d2 > Limit;

    /// <summary>
    /// Adds <paramref name="slot"/> at squared distance <paramref name="d2"/> (below 0: before everyone else).
    /// </summary>
    public void Add(int slot, float d2)
    {
        if (Beyond(d2)) return;

        _items[_count++] = (d2, slot);
        if (_count == _items.Length) Trim();
    }

    /// <summary>
    /// The nearest slots (all, when fewer were added than <see cref="Begin"/> asks for) in slot order; equal distances go to the lower slot, so the
    /// answer does not depend on the order they were added in. Valid until the next selection.
    /// </summary>
    public ReadOnlySpan<int> Nearest()
    {
        if (_count > _take) Trim();

        for (int i = 0; i < _count; i++) _picked[i] = _items[i].Slot;
        Array.Sort(_picked, 0, _count);

        return _picked.AsSpan(0, _count);
    }

    /// <summary>
    /// Drops all but the nearest added so far, whose farthest is the new <see cref="Limit"/>.
    /// </summary>
    void Trim()
    {
        Partition(_take);
        _count = _take;

        float farthest = float.NegativeInfinity;
        for (int i = 0; i < _count; i++) farthest = MathF.Max(farthest, _items[i].D2);
        Limit = farthest;
    }

    /// <summary>
    /// Moves the <paramref name="take"/> smallest items to the front (quickselect, the pivot a median of three).
    /// </summary>
    void Partition(int take)
    {
        var items = _items;
        int lo = 0, hi = _count - 1;

        while (lo < hi)
        {
            var pivot = MedianOfThree(items[lo], items[(lo + hi) >> 1], items[hi]);
            int i = lo, j = hi;

            while (i <= j)
            {
                while (Before(items[i], pivot)) i++;
                while (Before(pivot, items[j])) j--;
                if (i > j) break;

                (items[i], items[j]) = (items[j], items[i]);
                i++;
                j--;
            }

            if (take <= j) hi = j;
            else if (take >= i) lo = i;
            else return;
        }
    }

    /// <summary>
    /// The middle one of three items.
    /// </summary>
    static (float, int) MedianOfThree((float, int) a, (float, int) b, (float, int) c)
    {
        if (Before(b, a)) (a, b) = (b, a);
        if (Before(c, b)) b = Before(c, a) ? a : c;

        return b;
    }

    /// <summary>
    /// Whether <paramref name="a"/> is nearer than <paramref name="b"/>, by slot at the same distance.
    /// </summary>
    static bool Before((float D2, int Slot) a, (float D2, int Slot) b) => a.D2 < b.D2 || a.D2 == b.D2 && a.Slot < b.Slot;
}
