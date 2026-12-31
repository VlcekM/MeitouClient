using Meitou.Data.Fcs;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The condition code mods' damage left on town buildings (<see cref="FixtureRegistry.DamageBuilding"/>, docs/modding.md "Damaging town
/// buildings"), by building key: 0 to 1 of whole, only below 1 kept; and the ruins a code mod stood up
/// (<see cref="FixtureRegistry.SetRuined"/>). Saved as Meitou's float <c>meitou condition</c> and bool <c>meitou stood up</c> on the building's GAMESTATE_BUILDING (docs/formats/save.md
/// "Building condition"), which the original ignores. Engine API, not in the original.
/// </summary>
sealed class BuildingConditions
{
    /// <summary>
    /// The Meitou GAMESTATE_BUILDING key of a kept condition (absent: whole).
    /// </summary>
    internal const string SaveKey = "meitou condition";

    /// <summary>
    /// The Meitou GAMESTATE_BUILDING key of a ruin a code mod stood up (absent: none): its saved <c>destroyed</c> false holds then
    /// (<see cref="FixtureRegistry.SavedDestroyed(Data.World.TownBuilding, FcsRecord, string)"/>).
    /// </summary>
    internal const string StoodKey = "meitou stood up";

    /// <summary>
    /// The kept conditions, each below 1, by building key.
    /// </summary>
    readonly Dictionary<string, float> _kept = new(StringComparer.Ordinal);

    /// <summary>
    /// The ruins a code mod stood up, by building key.
    /// </summary>
    readonly HashSet<string> _stood = new(StringComparer.Ordinal);

    /// <summary>
    /// Counts changes of the kept conditions.
    /// </summary>
    long _revision;

    /// <summary>
    /// The cache of the published conditions and the revision it was made at.
    /// </summary>
    (long Revision, IReadOnlyDictionary<string, float> Map) _published = (0, new Dictionary<string, float>(StringComparer.Ordinal));

    /// <summary>
    /// A building's condition: the kept one, else 1.
    /// </summary>
    internal float Of(string building) => _kept.GetValueOrDefault(building, 1);

    /// <summary>
    /// Whether a code mod set the building's ruin state (a ruin it made, condition 0, or a ruin it stood up): a load keeps it so under a
    /// town override.
    /// </summary>
    internal bool SetByMod(string building) => Of(building) <= 0 || Stood(building);

    /// <summary>
    /// <see cref="SetByMod(string)"/> from a saved state, for a reader that runs before the registry has the save (the navmesh seed).
    /// </summary>
    internal static bool SetByMod(FcsRecord saved) =>
        saved.Floats.GetValueOrDefault(SaveKey, 1) <= 0 || saved.Bools.GetValueOrDefault(StoodKey);

    /// <summary>
    /// Whether the building is a ruin a code mod stood up.
    /// </summary>
    internal bool Stood(string building) => _stood.Contains(building);

    /// <summary>
    /// Marks a ruin a code mod stood up, or (<paramref name="stood"/> false) forgets the mark.
    /// </summary>
    internal void MarkStood(string building, bool stood)
    {
        if (stood) _stood.Add(building);
        else _stood.Remove(building);
    }

    /// <summary>
    /// Forgets the building's condition and mark: whole, as the level or an override has it.
    /// </summary>
    internal void Forget(string building)
    {
        Set(building, 1);
        _stood.Remove(building);
    }

    /// <summary>
    /// Keeps <paramref name="condition"/> for a building, clamped to 0..1; 1 forgets it.
    /// </summary>
    internal void Set(string building, float condition)
    {
        condition = Math.Clamp(condition, 0, 1);
        bool changed = condition >= 1 ? _kept.Remove(building) : !_kept.TryGetValue(building, out float old) || old != condition;
        if (condition < 1) _kept[building] = condition;
        if (changed) _revision++;
    }

    /// <summary>
    /// The kept conditions as a copy made again only when they changed (the snapshot's).
    /// </summary>
    internal IReadOnlyDictionary<string, float> Published()
    {
        if (_published.Revision != _revision) _published = (_revision, new Dictionary<string, float>(_kept, StringComparer.Ordinal));
        return _published.Map;
    }

    /// <summary>
    /// Takes a building's condition and mark from its saved state, when it has them.
    /// </summary>
    internal void Read(string building, FcsRecord saved)
    {
        if (saved.Floats.TryGetValue(SaveKey, out float condition) && float.IsFinite(condition)) Set(building, condition);
        if (saved.Bools.GetValueOrDefault(StoodKey)) _stood.Add(building);
    }

    /// <summary>
    /// Writes each kept condition and mark into its building's saved state and drops the keys from every other state (the records are patched, not
    /// rewritten: a building stood up, ruined again or reset since the load loses them).
    /// </summary>
    internal void Write(IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var (building, state) in states)
        {
            if (_kept.TryGetValue(building, out float condition)) state.Floats[SaveKey] = condition;
            else state.Floats.Remove(SaveKey);

            if (_stood.Contains(building)) state.Bools[StoodKey] = true;
            else state.Bools.Remove(StoodKey);
        }
    }

    /// <summary>
    /// Adds the kept conditions and marks to the world's state hash, in key order; nothing while none is kept.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        if (_kept.Count == 0 && _stood.Count == 0) return;   // only once a mod changed a building, so worlds without one hash as before

        h.Add(0x434F4E44);
        foreach (var (building, condition) in _kept.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            h.Add(Rng.StableHash(building));
            h.Add(condition);
        }

        h.Add(_stood.Count);
        foreach (string building in _stood.Order(StringComparer.Ordinal)) h.Add(Rng.StableHash(building));
    }
}
