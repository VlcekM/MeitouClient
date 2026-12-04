namespace Meitou.Simulation.Bodies;

/// <summary>
/// One scope's modifiers (a race's or a character's, <see cref="ModifierTable"/>), keyed by key, target and operation and kept in that order
/// (ordinal keys), so their combination never depends on the order mods set them. Changed only from serial phases; read from any.
/// </summary>
public sealed class ModifierSet
{
    /// <summary>
    /// The modifiers, sorted by key (ordinal), target and operation.
    /// </summary>
    readonly List<Modifier> _list = [];

    /// <summary>
    /// The table told of every change, so it refreshes the characters this set reaches.
    /// </summary>
    readonly Action<ModifierSet> _changed;

    /// <summary>
    /// A set that tells <paramref name="changed"/> of each change.
    /// </summary>
    internal ModifierSet(Action<ModifierSet> changed) => _changed = changed;

    /// <summary>
    /// The modifiers in key order.
    /// </summary>
    public IReadOnlyList<Modifier> All => _list;

    /// <summary>
    /// Set when a character's set changed and cleared when the character's modifiers are worked out again (<see cref="ModifierTable"/>).
    /// </summary>
    internal bool Stale { get; set; }

    /// <summary>
    /// Sets the modifier under <paramref name="key"/> for <paramref name="target"/> and <paramref name="op"/> to <paramref name="amount"/>
    /// (<paramref name="priority"/> for <see cref="ModifierOp.Set"/>), replacing one already there. Throws on an empty key, an unknown operation,
    /// an amount that is not finite, no target, or a race trait with an operation other than <see cref="ModifierOp.Set"/>.
    /// </summary>
    public void Set(string key, ModifierTarget target, ModifierOp op, float amount, int priority = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (!Enum.IsDefined(op)) throw new ArgumentOutOfRangeException(nameof(op), op, "Not a modifier operation.");
        if (!float.IsFinite(amount)) throw new ArgumentOutOfRangeException(nameof(amount), amount, "A modifier must be finite.");
        if (!target.IsValid) throw new ArgumentException("No target: make one with ModifierTarget.Of.", nameof(target));
        if (target.IsTrait && op != ModifierOp.Set) throw new ArgumentException("A race trait takes ModifierOp.Set only.", nameof(op));

        var modifier = new Modifier(key, target, op, amount, op == ModifierOp.Set ? priority : 0);
        int at = Find(key, target, op);
        if (at >= 0 && _list[at] == modifier) return;

        if (at >= 0) _list[at] = modifier;
        else _list.Insert(~at, modifier);
        _changed(this);
    }

    /// <summary>
    /// Sets race trait <paramref name="trait"/> (a switch, an immunity or a special food: <see cref="ModifierTarget.IsTrait"/>) on or off under
    /// <paramref name="key"/>; of several, the highest <paramref name="priority"/> wins, ties going to the greater key (ordinal).
    /// </summary>
    public void SetTrait(string key, ModifierTarget trait, bool on, int priority = 0)
    {
        if (!trait.IsTrait) throw new ArgumentException("Not a race trait.", nameof(trait));
        Set(key, trait, ModifierOp.Set, on ? 1 : 0, priority);
    }

    /// <summary>
    /// Removes the modifier under <paramref name="key"/> for <paramref name="target"/> and <paramref name="op"/>; returns whether there was one.
    /// </summary>
    public bool Remove(string key, ModifierTarget target, ModifierOp op)
    {
        int at = Find(key, target, op);
        if (at < 0) return false;

        _list.RemoveAt(at);
        _changed(this);
        return true;
    }

    /// <summary>
    /// Removes every modifier under <paramref name="key"/>; returns how many.
    /// </summary>
    public int RemoveAll(string key)
    {
        int removed = _list.RemoveAll(m => m.Key == key);
        if (removed > 0) _changed(this);
        return removed;
    }

    /// <summary>
    /// Adds the modifiers to <paramref name="h"/> (state hash).
    /// </summary>
    internal void AddTo(ref StateHasher h)
    {
        h.Add(_list.Count);
        foreach (var m in _list)
        {
            h.Add(Rng.StableHash(m.Key));
            h.Add(m.Target.Order);
            if (m.Target.Food is { } food) h.Add(Rng.StableHash(food));
            h.Add((int)m.Op);
            h.Add(m.Amount);
            h.Add(m.Priority);
        }
    }

    /// <summary>
    /// The index of the modifier under <paramref name="key"/>, <paramref name="target"/> and <paramref name="op"/>, or the complement of where
    /// it would go.
    /// </summary>
    int Find(string key, ModifierTarget target, ModifierOp op)
    {
        int lo = 0, hi = _list.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            int c = Compare(_list[mid], key, target, op);
            if (c == 0) return mid;
            if (c < 0) lo = mid + 1;
            else hi = mid - 1;
        }

        return ~lo;
    }

    /// <summary>
    /// The order of <paramref name="m"/> against a key, target and operation.
    /// </summary>
    static int Compare(in Modifier m, string key, ModifierTarget target, ModifierOp op)
    {
        int c = string.CompareOrdinal(m.Key, key);
        if (c != 0) return c;

        c = ModifierTarget.Compare(m.Target, target);
        return c != 0 ? c : ((int)m.Op).CompareTo((int)op);
    }
}
