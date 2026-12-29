namespace Meitou.Simulation.Bodies;

/// <summary>
/// One character's status effects by id, ordinal order (docs/modding.md "Status effects"). Holds ids no running mod registers too (a save made with
/// a mod that is not loaded now): those keep their time and stacks, are not shown, add no stat amounts, and are saved again unchanged until
/// <see cref="StatusEffects.Forget"/> drops them.
/// </summary>
public sealed class ActiveStatusEffects
{
    #region Effects

    /// <summary>
    /// The effects by id.
    /// </summary>
    readonly SortedList<string, ActiveStatusEffect> _effects = new(StringComparer.Ordinal);

    /// <summary>
    /// Character attached to this store while observed, so Forget(stats, id) can report without searching the table.
    /// </summary>
    internal CharacterCold? Owner { get; set; }

    /// <summary>
    /// The number of effects held.
    /// </summary>
    public int Count => _effects.Count;

    /// <summary>
    /// Whether the held effects' <see cref="StatusEffect.Terms"/> are on the character's modifier set: false when read from a save until
    /// <see cref="SetTerms(World, CharacterId)"/> puts them there (a save keeps only the effects; the set is the world's).
    /// </summary>
    internal bool TermsSet { get; private set; } = true;

    /// <summary>
    /// Every effect held, by id.
    /// </summary>
    public IEnumerable<ActiveStatusEffect> All => _effects.Values;

    /// <summary>
    /// The effect <paramref name="id"/>; null when it is not held.
    /// </summary>
    public ActiveStatusEffect? Get(string id) => _effects.TryGetValue(id, out var a) ? a : null;

    /// <summary>
    /// Applies the stacking rule for <paramref name="ticks"/> (-1 means until removed) and updates both sets of modifiers before notification.
    /// </summary>
    internal void Apply(StatusEffectEntry entry, long ticks, int stacks, CharacterStats stats, World world, CharacterId who)
    {
        var effect = entry.Effect;
        int index = _effects.IndexOfKey(effect.Id);
        ActiveStatusEffect? before = null;
        ActiveStatusEffect next;
        if (index >= 0)
        {
            before = _effects.GetValueAtIndex(index);
            next = Again(effect, before.Value, ticks, stacks);
            _effects.SetValueAtIndex(index, next);
        }
        else
        {
            next = First(effect, ticks, stacks);
            _effects.Add(effect.Id, next);
        }

        SetModifiers(entry, next.Stacks, stats);
        if (entry.Terms.Length > 0) SetTerms(entry, next.Stacks, world.Modifiers.ForCharacter(who));

        if (world.StateObservers.Effects is not { Hooks.Active: true } observers || world.Characters.Watch?.Of(world) != true) return;

        Owner ??= world.Characters.Cold(who.Slot);
        var kind = before.HasValue ? StatusEffectChangeKind.Reapplied : StatusEffectChangeKind.Applied;
        observers.Add(world, new StatusEffectChange(world.Tick, who, kind, before, next));
        observers.TellWaiting(world);
    }

    /// <summary>
    /// Takes effect <paramref name="id"/> off, and its stat amounts off <paramref name="stats"/>; false when it was not held. An expiry's notice
    /// waits for the rest of the tick's (<see cref="Tick"/>).
    /// </summary>
    internal bool Remove(string id, CharacterStats stats, StatusEffectChangeKind kind = StatusEffectChangeKind.Removed)
    {
        var owner = Owner;
        var world = owner?.EffectWorld;

        int index = _effects.IndexOfKey(id);
        if (index < 0) return false;

        var before = world is null ? default : _effects.GetValueAtIndex(index);
        _effects.RemoveAt(index);

        stats.ModifiersOrNull?.RemoveAll(StatusEffects.ModifierPrefix + id);
        stats.TableModifiers?.RemoveAll(StatusEffects.ModifierPrefix + id);

        if (world?.StateObservers.Effects is { Hooks.Active: true } observers && owner?.Stats == stats)
        {
            observers.Add(world, new StatusEffectChange(world.Tick, owner.Id, kind, before, null));
            if (kind != StatusEffectChangeKind.Expired) observers.TellWaiting(world);
        }

        return true;
    }

    /// <summary>
    /// Puts every held registered effect's terms on the modifier set of <paramref name="who"/>, this character (<see cref="TermsSet"/>); the set
    /// is made only when an effect has terms. A character not in the world this tick is left for the next step.
    /// </summary>
    internal void SetTerms(World world, CharacterId who)
    {
        if (!world.Characters.TryResolveNext(who, out _)) return;

        TermsSet = true;
        ModifierSet? set = null;
        foreach (var a in _effects.Values)
        {
            if (StatusEffects.EntryOf(a.Id) is not { Terms.Length: > 0 } entry) continue;

            set ??= world.Modifiers.ForCharacter(who);
            SetTerms(entry, a.Stacks, set);
        }
    }

    /// <summary>
    /// Sets <paramref name="entry"/>'s terms for <paramref name="stacks"/> stacks on <paramref name="set"/> under the effect's key.
    /// </summary>
    internal static void SetTerms(StatusEffectEntry entry, int stacks, ModifierSet set)
    {
        foreach (var t in entry.Terms) set.Set(entry.Effect.ModifierKey, t.Target, t.Op, t.At(stacks), t.Priority);
    }

    /// <summary>
    /// One tick: every registered effect with a time loses the tick's steps (<see cref="World.ClockStep"/>); those left with none end (in id order).
    /// The observers are told once all have ended, so an effect one of them puts on again in answer is a new one and stays.
    /// </summary>
    internal void Tick(World world, CharacterStats stats)
    {
        int steps = world.ClockStep;
        List<string>? ended = null;
        for (int k = 0; k < _effects.Count; k++)
        {
            var a = _effects.GetValueAtIndex(k);
            if (a.Forever || StatusEffects.EntryOf(a.Id) is null) continue;

            // Keep TicksLeft intact on expiry so observers can see how much time was left before this tick.
            if (a.TicksLeft <= steps) (ended ??= []).Add(a.Id);
            else _effects.SetValueAtIndex(k, a with { TicksLeft = a.TicksLeft - steps });
        }

        if (ended is null) return;
        foreach (string id in ended) Remove(id, stats, StatusEffectChangeKind.Expired);

        world.StateObservers.Effects?.TellWaiting(world);
    }

    /// <summary>
    /// The effect as first put on: one stack, or <paramref name="stacks"/> up to the most for a stacking effect.
    /// </summary>
    static ActiveStatusEffect First(StatusEffect effect, long ticks, int stacks) => new(effect.Id, ticks, StacksOf(effect, stacks));

    /// <summary>
    /// The effect put on again over <paramref name="had"/>, by its <see cref="StatusEffect.Stacking"/>.
    /// </summary>
    static ActiveStatusEffect Again(StatusEffect effect, ActiveStatusEffect had, long ticks, int stacks) => effect.Stacking switch
    {
        StatusEffectStacking.Extend => had with { TicksLeft = had.Forever || ticks < 0 ? -1 : Sum(had.TicksLeft, ticks), Stacks = 1 },
        StatusEffectStacking.Stack => had with { TicksLeft = ticks, Stacks = StacksOf(effect, (long)had.Stacks + stacks) },
        _ => had with { TicksLeft = ticks, Stacks = 1 },
    };

    /// <summary>
    /// The stacks <paramref name="effect"/> may hold of <paramref name="stacks"/>: up to its most when it stacks, else 1.
    /// </summary>
    static int StacksOf(StatusEffect effect, long stacks) =>
        effect.Stacking == StatusEffectStacking.Stack ? (int)Math.Clamp(stacks, 1, effect.MaxStacks) : 1;

    /// <summary>
    /// Two tick counts added, held at <see cref="long.MaxValue"/>.
    /// </summary>
    static long Sum(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    /// <summary>
    /// Sets <paramref name="entry"/>'s stat amounts for <paramref name="stacks"/> stacks on <paramref name="stats"/>.
    /// </summary>
    static void SetModifiers(StatusEffectEntry entry, int stacks, CharacterStats stats)
    {
        foreach (var m in entry.Modifiers) stats.Modifiers.Set(entry.Effect.ModifierKey, m.Stat, m.Amount * stacks);
    }

    #endregion

    #region Saving

    /// <summary>
    /// The STATS key prefix of an effect's ticks left (-1: until removed): <c>meitou effect &lt;id&gt;</c>.
    /// </summary>
    public const string SaveKeyPrefix = "meitou effect ";

    /// <summary>
    /// The STATS key prefix of an effect's stacks, written only above 1: <c>meitou effect stacks &lt;id&gt;</c> (an id has no space, so it never
    /// reads as an effect named "stacks ...").
    /// </summary>
    public const string StacksKeyPrefix = "meitou effect stacks ";

    /// <summary>
    /// Writes the effects into a STATS record's floats, first removing every key the record holds under <see cref="SaveKeyPrefix"/> (a record copied
    /// from a loaded save keeps the keys it was read with): the ticks left under <see cref="SaveKeyPrefix"/> (whole ticks; a float holds them exactly
    /// up to 16,777,216, about 5,100 game hours), the stacks above 1 under <see cref="StacksKeyPrefix"/>.
    /// </summary>
    internal void WriteSave(IDictionary<string, float> floats)
    {
        ClearSave(floats);
        foreach (var (id, a) in _effects)
        {
            floats[SaveKeyPrefix + id] = a.Forever ? -1 : a.TicksLeft;
            if (a.Stacks > 1) floats[StacksKeyPrefix + id] = a.Stacks;
        }
    }

    /// <summary>
    /// The effects saved in a STATS record's floats, with the registered ones' stacks held to their rule and their stat amounts set on
    /// <paramref name="stats"/>; null when the record has no key under <see cref="SaveKeyPrefix"/> (any such key makes a store, so the next save
    /// clears it). A time of 0 or less but -1 reads as one tick left, stacks below 1 as 1.
    /// </summary>
    internal static ActiveStatusEffects? ReadSave(IReadOnlyDictionary<string, float> floats, CharacterStats stats)
    {
        ActiveStatusEffects? effects = null;
        foreach (var (key, value) in floats)
        {
            if (!key.StartsWith(SaveKeyPrefix, StringComparison.Ordinal)) continue;

            effects ??= new();
            if (key.StartsWith(StacksKeyPrefix, StringComparison.Ordinal) || key.Length == SaveKeyPrefix.Length) continue;

            string id = key[SaveKeyPrefix.Length..];
            effects._effects[id] = new ActiveStatusEffect(id, SavedTicks(value), SavedStacks(floats, id));
        }

        effects?.Settle(stats);
        return effects;
    }

    /// <summary>
    /// The ticks a saved time stands for: -1 kept, a time not finite or below 1 as 1, else whole ticks.
    /// </summary>
    static long SavedTicks(float value)
    {
        if (value == -1) return -1;

        return float.IsFinite(value) && value >= 1 ? (long)value : 1;
    }

    /// <summary>
    /// The saved stacks of effect <paramref name="id"/>: 1 without the key or for a value not finite or below 1.
    /// </summary>
    static int SavedStacks(IReadOnlyDictionary<string, float> floats, string id)
    {
        if (!floats.TryGetValue(StacksKeyPrefix + id, out float s) || !float.IsFinite(s) || s < 1) return 1;

        return (int)Math.Min(s, int.MaxValue);
    }

    /// <summary>
    /// After a load: holds each registered effect's stacks to its rule and sets its stat amounts on <paramref name="stats"/>; its terms wait for the
    /// world (<see cref="TermsSet"/>).
    /// </summary>
    void Settle(CharacterStats stats)
    {
        TermsSet = false;
        for (int k = 0; k < _effects.Count; k++)
        {
            var a = _effects.GetValueAtIndex(k);
            if (StatusEffects.EntryOf(a.Id) is not { } entry) continue;

            var held = a with { Stacks = StacksOf(entry.Effect, a.Stacks) };
            _effects.SetValueAtIndex(k, held);
            SetModifiers(entry, held.Stacks, stats);
        }
    }

    /// <summary>
    /// Removes every key under <see cref="SaveKeyPrefix"/> from <paramref name="floats"/>, without allocating when there is none.
    /// </summary>
    static void ClearSave(IDictionary<string, float> floats)
    {
        List<string>? old = null;
        foreach (string key in floats.Keys)
            if (key.StartsWith(SaveKeyPrefix, StringComparison.Ordinal)) (old ??= []).Add(key);

        if (old is null) return;
        foreach (string key in old) floats.Remove(key);
    }

    #endregion

    #region State hash

    /// <summary>
    /// Adds the effects to the state hash, in id order.
    /// </summary>
    internal void AddTo(ref StateHasher h)
    {
        h.Add(_effects.Count);
        foreach (var (id, a) in _effects)
        {
            h.Add(Rng.StableHash(id));
            h.Add(a.TicksLeft);
            h.Add(a.Stacks);
        }
    }

    #endregion
}
