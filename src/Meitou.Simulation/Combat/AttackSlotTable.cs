namespace Meitou.Simulation.Combat;

/// <summary>
/// Who holds each character's attack slots (the original's <c>AttackSlotManager</c>, CombatClass <c>+0x8</c>: five of a hand and a timer;
/// docs/game/combat.md "Attack slots and circling", <b>Verified</b>). The first ones, as many as CONSTANTS <c>max num attack slots</c>, are the timed
/// ones: a swing's last blow, a blow of the owner, the Block order's timer, the start of the owner's next fight and the slots' own timers empty them
/// (every one of those loops runs to that constant). The rest, a race's <c>extra attack slots</c>, are only ever granted
/// (<c>FUN_140666310</c> runs to the sum): their holder keeps them as long as the owner is there, dead or gone too. A free one goes round
/// (<see cref="AsksFirst"/>). Written in serial phases only; Act reads the state the last tick left.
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
    /// The place of the character in whose update a slot of the owner was last given back, by owner slot (-1: none yet).
    /// </summary>
    int[] _givenBackBy = [];

    /// <summary>
    /// Whether <paramref name="other"/> is updated before <paramref name="who"/>, counted from the one after <paramref name="from"/> (places in the
    /// character table, going round). The original's fighters ask in the order they are updated in, so what one of them gives back in its own
    /// update goes to the next one that is ready (<b>Observed</b>, docs/game/combat.md "Whose turn it is").
    /// </summary>
    public static bool AsksFirst(int from, int other, int who) => (uint)(other - from - 1) < (uint)(who - from - 1);

    /// <summary>
    /// Whom the round of <paramref name="owner"/>'s free slot starts after (<see cref="AsksFirst"/>).
    /// </summary>
    public int GivenBackBy(CharacterId owner) => Known(owner) ? _givenBackBy[owner.Slot] : -1;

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
    /// everyone when it is none (<c>FUN_1406658c0</c>), in the update of the character in place <paramref name="by"/>. Serial.
    /// </summary>
    public void Release(CharacterId owner, int timed, CharacterId who, int by)
    {
        if (!Known(owner)) return;

        foreach (ref var slot in _slots.AsSpan(owner.Slot * Size, timed))
        {
            if (slot.Holder.IsNone || !who.IsNone && slot.Holder != who) continue;

            slot = (CharacterId.None, 0);
            _givenBackBy[owner.Slot] = by;
        }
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
    /// Frees slot <paramref name="k"/> of place <paramref name="owner"/>, in that character's own update. Serial.
    /// </summary>
    public void Empty(int owner, int k)
    {
        _slots[owner * Size + k] = (CharacterId.None, 0);
        _givenBackBy[owner] = owner;
    }

    /// <summary>
    /// Frees every slot of place <paramref name="owner"/>, its character gone. Serial.
    /// </summary>
    public void Forget(int owner)
    {
        if (owner >= _generation.Length) return;

        Array.Fill(_slots, (CharacterId.None, 0), owner * Size, Size);
        _givenBackBy[owner] = -1;
    }

    /// <summary>
    /// Adds the owners with a slot held, or given back before, to <paramref name="h"/>.
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        for (int owner = 0; owner < _generation.Length; owner++)
        {
            var slots = _slots.AsSpan(owner * Size, Size);
            if (!AnyHeld(slots) && _givenBackBy[owner] < 0) continue;

            h.Add(owner);
            h.Add(_generation[owner]);
            h.Add(_givenBackBy[owner]);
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
            Array.Resize(ref _givenBackBy, size);
            Array.Fill(_generation, -1, old, size - old);
            Array.Fill(_givenBackBy, -1, old, size - old);
            Array.Fill(_slots, (CharacterId.None, 0), old * Size, (size - old) * Size);
        }

        _generation[owner.Slot] = owner.Generation;
        _givenBackBy[owner.Slot] = -1;
        Array.Fill(_slots, (CharacterId.None, 0), owner.Slot * Size, Size);
    }
}
