namespace Meitou.Simulation.Movement;

/// <summary>
/// The code mods' caps on a character's walking speed (Meitou, for code mods; docs/modding.md "Speed caps"): keyed top speeds, the lowest of which
/// holds every walk of the character out of combat (<see cref="MovementSystem"/>: a path walk and a follower's last steps to its aim), the threat
/// run and the group speed included. Keys are shared by every mod, so a mod prefixes its own with its id. State (hashed while any is set) but not
/// saved, so the mod sets it again after a load. Change it outside the parallel phases (docs/simulation.md "Threading"): the movement step reads it.
/// </summary>
public sealed class SpeedCaps
{
    /// <summary>
    /// The caps by key, ordered by key (ordinal), so the state hash does not depend on the order they were set in.
    /// </summary>
    readonly SortedList<string, float> _caps = new(StringComparer.Ordinal);

    /// <summary>
    /// Every cap by key, ordered by key.
    /// </summary>
    public IReadOnlyDictionary<string, float> All => _caps;

    /// <summary>
    /// The lowest cap (units per second); null with none set.
    /// </summary>
    public float? Lowest { get; private set; }

    /// <summary>
    /// Sets <paramref name="key"/>'s cap to <paramref name="speed"/> (units per second), replacing its earlier one. Throws for an empty key or a speed
    /// that is not finite or is below 0.
    /// </summary>
    public void Set(string key, float speed)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (!float.IsFinite(speed) || speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed), speed, "A speed cap must be finite and not below 0.");

        _caps[key] = speed;
        Refresh();
    }

    /// <summary>
    /// Removes <paramref name="key"/>'s cap; false when it had none.
    /// </summary>
    public bool Remove(string key)
    {
        if (!_caps.Remove(key)) return false;

        Refresh();
        return true;
    }

    /// <summary>
    /// <paramref name="desired"/> held at <see cref="Lowest"/> while the character is out of combat (a fight's own steps are the combat system's).
    /// </summary>
    internal float Apply(float desired, bool inCombat) => Lowest is { } cap && !inCombat ? MathF.Min(desired, cap) : desired;

    /// <summary>
    /// Adds the caps to the state hash, in key order.
    /// </summary>
    internal void AddTo(ref StateHasher h)
    {
        h.Add(_caps.Count);
        foreach (var (key, speed) in _caps)
        {
            h.Add(Rng.StableHash(key));
            h.Add(speed);
        }
    }

    /// <summary>
    /// Works <see cref="Lowest"/> out again.
    /// </summary>
    void Refresh() => Lowest = _caps.Count == 0 ? null : _caps.Values.Min();
}
