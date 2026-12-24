namespace Meitou.Simulation.Combat;

/// <summary>
/// Who holds each character's attack slots (the original's <c>AttackSlotManager</c>, CombatClass <c>+0x8</c>: five of a hand and a timer;
/// docs/game/combat.md "Attack slots and circling", <b>Verified</b>). The first ones, as many as CONSTANTS <c>max num attack slots</c>, are the timed
/// ones: a swing's last blow, a blow of the owner, the Block order's timer, the start of the owner's next fight and the slots' own timers empty them
/// (every one of those loops runs to that constant). The rest, a race's <c>extra attack slots</c>, are only ever granted
/// (<c>FUN_140666310</c> runs to the sum): their holder keeps them as long as the owner is there, dead or gone too. Written in serial phases only;
/// Act reads the state the last tick left.
/// </summary>
internal sealed class AttackSlotTable
{
    /// <summary>
    /// The most slots a character has (<c>FUN_1406661d0</c> clamps the count to 1 to 5).
    /// </summary>
    public const int Size = CombatSystem.MaxAttackSlots;

    /// <summary>
    /// The owner's generation the holders belong to, by owner slot.
    /// </summary>
    int[] _generation = [];

    /// <summary>
    /// The holders, <see cref="Size"/> to an owner slot (<see cref="CharacterId.None"/>: free), and the tick each was granted.
    /// </summary>
    (CharacterId Holder, int Tick)[] _slots = [];

    /// <summary>
    /// Whether <paramref name="who"/> holds one of the first <paramref name="count"/> slots of <paramref name="owner"/>.
    /// </summary>
    public bool Holds(CharacterId owner, int count, CharacterId who)
    {
        foreach (var (holder, _) in Of(owner, count))
            if (holder == who) return true;

        return false;
    }

    /// <summary>
    /// How many of the first <paramref name="count"/> slots of <paramref name="owner"/> are free.
    /// </summary>
    public int Free(CharacterId owner, int count)
    {
        int taken = 0;
        foreach (var (holder, _) in Of(owner, count))
            if (!holder.IsNone) taken++;

        return count - taken;
    }

    /// <summary>
    /// Grants <paramref name="who"/> the first free one of the first <paramref name="count"/> slots of <paramref name="owner"/>. One it holds
    /// already keeps its timer (<c>FUN_140666310</c>). Serial.
    /// </summary>
    public void Grant(CharacterId owner, int count, CharacterId who, int now)
    {
        Claim(owner);
        if (Holds(owner, count, who)) return;

        foreach (ref var slot in _slots.AsSpan(owner.Slot * Size, count))
        {
            if (!slot.Holder.IsNone) continue;

            slot = (who, now);
            return;
        }
    }

    /// <summary>
    /// Takes the first <paramref name="timed"/> slots of <paramref name="owner"/> from <paramref name="who"/> (<c>FUN_140665910</c>), or from
    /// everyone when it is none (<c>FUN_1406658c0</c>). Serial.
    /// </summary>
    public void Release(CharacterId owner, int timed, CharacterId who)
    {
        if (!Known(owner)) return;

        foreach (ref var slot in _slots.AsSpan(owner.Slot * Size, timed))
            if (who.IsNone || slot.Holder == who) slot = (CharacterId.None, 0);
    }

    /// <summary>
    /// How many owner places the table covers.
    /// </summary>
    public int Owners => _generation.Length;

    /// <summary>
    /// The character in place <paramref name="owner"/> when any of its slots is held, else <see cref="CharacterId.None"/>.
    /// </summary>
    public CharacterId HeldAt(int owner) =>
        AnyHeld(_slots.AsSpan(owner * Size, Size)) ? new CharacterId(owner, _generation[owner]) : CharacterId.None;

    /// <summary>
    /// The holder of slot <paramref name="k"/> of place <paramref name="owner"/> (none: free) and the tick it was granted.
    /// </summary>
    public (CharacterId Holder, int Tick) At(int owner, int k) => _slots[owner * Size + k];

    /// <summary>
    /// Frees slot <paramref name="k"/> of place <paramref name="owner"/>. Serial.
    /// </summary>
    public void Empty(int owner, int k) => _slots[owner * Size + k] = (CharacterId.None, 0);

    /// <summary>
    /// Frees every slot of place <paramref name="owner"/>, its character gone. Serial.
    /// </summary>
    public void Forget(int owner)
    {
        if (owner < _generation.Length) Array.Fill(_slots, (CharacterId.None, 0), owner * Size, Size);
    }

    /// <summary>
    /// Adds the owners with a slot held to <paramref name="h"/>.
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        for (int owner = 0; owner < _generation.Length; owner++)
        {
            var slots = _slots.AsSpan(owner * Size, Size);
            if (!AnyHeld(slots)) continue;

            h.Add(owner);
            h.Add(_generation[owner]);
            foreach (var (holder, tick) in slots)
            {
                h.Add(holder);
                h.Add(tick);
            }
        }
    }

    /// <summary>
    /// Whether any of <paramref name="slots"/> is held.
    /// </summary>
    static bool AnyHeld(ReadOnlySpan<(CharacterId Holder, int Tick)> slots)
    {
        foreach (var (holder, _) in slots)
            if (!holder.IsNone) return true;

        return false;
    }

    /// <summary>
    /// Whether the table holds slots of <paramref name="owner"/> itself, not of an earlier character in its place.
    /// </summary>
    bool Known(CharacterId owner) => (uint)owner.Slot < (uint)_generation.Length && _generation[owner.Slot] == owner.Generation;

    /// <summary>
    /// The first <paramref name="count"/> slots of <paramref name="owner"/>; empty when it was never granted from.
    /// </summary>
    ReadOnlySpan<(CharacterId Holder, int Tick)> Of(CharacterId owner, int count) =>
        Known(owner) ? _slots.AsSpan(owner.Slot * Size, count) : default;

    /// <summary>
    /// Makes room for <paramref name="owner"/>, with every slot free when its place last belonged to another character.
    /// </summary>
    void Claim(CharacterId owner)
    {
        if (Known(owner)) return;

        if (owner.Slot >= _generation.Length)
        {
            int old = _generation.Length, size = Math.Max(owner.Slot + 1, old * 2);
            Array.Resize(ref _generation, size);
            Array.Resize(ref _slots, size * Size);
            Array.Fill(_generation, -1, old, size - old);
            Array.Fill(_slots, (CharacterId.None, 0), old * Size, (size - old) * Size);
        }

        _generation[owner.Slot] = owner.Generation;
        Array.Fill(_slots, (CharacterId.None, 0), owner.Slot * Size, Size);
    }
}
