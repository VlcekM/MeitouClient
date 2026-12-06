namespace Meitou.Simulation.Factions;

/// <summary>
/// A WORLD_EVENT_STATE whose answer a code mod sets (docs/modding.md "World states"): while the mod has set a value in a world, every reader of the
/// state (dialogue, squad spawns, town overrides, campaigns, nests) gets that value; until then, and wherever the mod is not running, the record's own
/// conditions answer, as the original answers it. Several mods may claim one state: each sets its own value, and the latest of them in load order
/// that has one set answers (<see cref="Answer"/>).
/// </summary>
public sealed class ModWorldState
{
    /// <summary>
    /// Set once a refused <see cref="Set"/> or <see cref="Clear"/> was logged, so the log gets one line per handle.
    /// </summary>
    bool _refusalLogged;

    /// <summary>
    /// Made for the mod <paramref name="owner"/> (its id) claiming the WORLD_EVENT_STATE <paramref name="record"/>; only the handle
    /// <c>ModContext.AddWorldState</c> returns is the claim (<see cref="ModWorldStates.Claim"/>), and only it sets values.
    /// </summary>
    public ModWorldState(string owner, string record)
    {
        Owner = owner;
        Record = record;
    }

    /// <summary>
    /// The id of the mod that claimed the state.
    /// </summary>
    public string Owner { get; }
    /// <summary>
    /// The WORLD_EVENT_STATE's string id.
    /// </summary>
    public string Record { get; }

    /// <summary>
    /// The value the mod set in <paramref name="world"/>; null while it has set none. Like <see cref="Set"/>, for the tick's serial phases: interface
    /// code (a key press, a menu source) reads a copy the mod's system publishes.
    /// </summary>
    public bool? Value(World world) => world.ModStatesOrNull?.Own(this);

    /// <summary>
    /// What the state's readers get in <paramref name="world"/>: the value of the latest mod in load order that claimed the state and set one (this
    /// mod's <see cref="Value"/> when it is the only one); null while none has, so the record's conditions answer. As <see cref="Value"/>.
    /// </summary>
    public bool? Answer(World world) => world.ModStatesOrNull?.Get(Record);

    /// <summary>
    /// Sets the mod's value of the state in <paramref name="world"/> (the state's answer unless a later mod in load order has one set); from the
    /// mod's system in a serial phase (or <see cref="IWorldReady"/>), never a parallel one. Readers see it from the population's next refresh of the
    /// world states: that tick's slow-world step when the setting system runs before the population's, else the next tick's. A decision already
    /// made (a nest laid, a town replaced, a squad spawned) stays. A handle that is not the record's claim (one made outside
    /// <c>ModContext.AddWorldState</c>) sets nothing, with one log line.
    /// </summary>
    public void Set(World world, bool value)
    {
        if (Refused()) return;
        world.ModStates.Set(this, value);
    }

    /// <summary>
    /// Drops the mod's value in <paramref name="world"/>, so an earlier claimant's value answers again, or with none the record's conditions; as
    /// <see cref="Set"/>.
    /// </summary>
    public void Clear(World world)
    {
        if (Refused()) return;
        world.ModStatesOrNull?.Clear(this);
    }

    /// <summary>
    /// Whether this handle is not its record's claim; logs that once.
    /// </summary>
    bool Refused()
    {
        if (ModWorldStates.IsClaimedBy(this)) return false;

        if (!_refusalLogged)
        {
            _refusalLogged = true;
            string reason = $"world state '{Record}' was not claimed through ModContext.AddWorldState; its value is not set";
            Console.Error.WriteLine($"mod       {Owner}: {reason}");
        }
        return true;
    }
}

/// <summary>
/// The values code mods set on their world states in one world (<see cref="ModWorldState"/>): each claimant's own, and by record id the answer, the
/// latest claimant's in load order that has one set. Made at the first value, so a world without one has none, hashes as before and answers every
/// state from the data. Read-only outside this assembly: values are set through the claimed handles.
/// </summary>
public sealed class ModWorldStates
{
    /// <summary>
    /// The claims by record id, in load order, filled at startup as the mods' registrations are committed and never changed while a world runs.
    /// </summary>
    static readonly Dictionary<string, List<ModWorldState>> Claims = new(StringComparer.Ordinal);

    /// <summary>
    /// The answers by record id (<see cref="Answer"/>).
    /// </summary>
    readonly SortedDictionary<string, bool> _values = new(StringComparer.Ordinal);
    /// <summary>
    /// Each claimant's own value, by <see cref="KeyOf"/> (record id, then mod id).
    /// </summary>
    readonly SortedDictionary<string, bool> _own = new(StringComparer.Ordinal);

    /// <summary>
    /// Records <paramref name="state"/> as a claim of its record, after the earlier ones (the mod host does, once the mod's registration is
    /// committed, in load order; it checks that a mod claims a record once). A claim the same mod made before (an earlier mod host's) is replaced.
    /// </summary>
    public static void Claim(ModWorldState state)
    {
        if (!Claims.TryGetValue(state.Record, out var claims)) Claims[state.Record] = claims = [];
        claims.RemoveAll(c => c.Owner == state.Owner);
        claims.Add(state);
    }

    /// <summary>
    /// Whether <paramref name="state"/> is a claim of its record (the same handle, so a handle made for another mod's record is not).
    /// </summary>
    internal static bool IsClaimedBy(ModWorldState state) => Claims.TryGetValue(state.Record, out var claims) && claims.Contains(state);

    /// <summary>
    /// How many states have an answer.
    /// </summary>
    public int Count => _values.Count;
    /// <summary>
    /// Raised by every change, so the world states' copy is taken again (<see cref="WorldStates.Refresh"/>).
    /// </summary>
    public long Version { get; private set; }
    /// <summary>
    /// The answers, in record id order.
    /// </summary>
    public IEnumerable<KeyValuePair<string, bool>> All => _values;

    /// <summary>
    /// The answer of <paramref name="record"/>: the latest claimant's value in load order that has one set; null when none is set.
    /// </summary>
    public bool? Get(string record) => _values.TryGetValue(record, out bool value) ? value : null;

    /// <summary>
    /// The value <paramref name="state"/>'s mod set; null when it has set none.
    /// </summary>
    internal bool? Own(ModWorldState state) => _own.TryGetValue(KeyOf(state), out bool value) ? value : null;

    /// <summary>
    /// Sets <paramref name="state"/>'s value; only through its claimed handle (<see cref="ModWorldState.Set"/>), so every value is saved.
    /// </summary>
    internal void Set(ModWorldState state, bool value)
    {
        _own[KeyOf(state)] = value;
        Answer(state.Record);
    }

    /// <summary>
    /// Drops <paramref name="state"/>'s value; only through its claimed handle.
    /// </summary>
    internal void Clear(ModWorldState state)
    {
        if (_own.Remove(KeyOf(state))) Answer(state.Record);
    }

    /// <summary>
    /// A copy of the values for readers on other threads.
    /// </summary>
    internal IReadOnlyDictionary<string, bool> Copy() => new Dictionary<string, bool>(_values, StringComparer.Ordinal);

    /// <summary>
    /// Adds every claimant's value to the world's state hash, in record id then mod id order.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(_own.Count);
        foreach (var (key, value) in _own)
        {
            h.Add(Rng.StableHash(key));
            h.Add(value);
        }
    }

    /// <summary>
    /// Sets <paramref name="record"/>'s answer from its claimants' values, the latest in load order with one first; raises <see cref="Version"/>
    /// when it changed.
    /// </summary>
    void Answer(string record)
    {
        bool? answer = null;
        if (Claims.TryGetValue(record, out var claims))
        {
            for (int i = claims.Count - 1; i >= 0 && answer is null; i--)
                answer = Own(claims[i]);
        }

        bool? old = Get(record);
        if (old == answer) return;

        if (answer is { } value) _values[record] = value;
        else _values.Remove(record);
        Version++;
    }

    /// <summary>
    /// The key of <paramref name="state"/>'s own value: its record id, then its mod id.
    /// </summary>
    static string KeyOf(ModWorldState state) => state.Record + "\n" + state.Owner;
}
