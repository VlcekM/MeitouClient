using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The code mods' modifiers on a world (docs/modding.md "Modifiers"): keyed modifiers on stats (code mods' skills included), body numbers and
/// race traits, for every character of a race group (<see cref="ForRaceGroup"/>), of a race (<see cref="ForRace"/>) or for one character
/// (<see cref="ForCharacter"/>), the three combined as one list in that order. They stack whatever the
/// order mods set them (<see cref="ModifierOp"/>). A character's race numbers and traits are read through a copy of its race with the modifiers
/// applied (<see cref="CharacterCold.Race"/>), its stats through <see cref="CharacterStats"/>, carrying capacity and damage taken where they are
/// worked out. Sets are got and changed only from serial phases (a system's serial step or inputs, <c>IWorldReady</c>); what they give is read
/// from any. Not saved: a new or loaded world starts empty and mods set their modifiers again. Hashed once a modifier has been set. Costs one
/// check per reader until then.
/// </summary>
public sealed class ModifierTable
{
    /// <summary>
    /// The world whose characters the modifiers reach.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// The race group scope's sets by RACE_GROUP string id (ordinal order, for the hash).
    /// </summary>
    readonly SortedDictionary<string, ModifierSet> _groups = new(StringComparer.Ordinal);

    /// <summary>
    /// The race scope's sets by RACE string id (ordinal order, for the hash).
    /// </summary>
    readonly SortedDictionary<string, ModifierSet> _races = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a modifier has ever been set: until then nothing reads the table.
    /// </summary>
    bool _active;

    /// <summary>
    /// Counts the race group and race scopes' changes (<see cref="CharacterCold.ModifierStamp"/>).
    /// </summary>
    int _revision;

    /// <summary>
    /// The table of <paramref name="world"/>.
    /// </summary>
    internal ModifierTable(World world) => _world = world;

    /// <summary>
    /// Whether any mod has set a modifier (every reader's one check).
    /// </summary>
    public bool Active => _active;

    /// <summary>
    /// The modifiers on every character of every race in race group <paramref name="groupId"/> (its RACE_GROUP string id, not its name: the
    /// editor's race, the races a mod adds to it included), made on first use; they reach characters made later too. Serial phases only.
    /// </summary>
    public ModifierSet ForRaceGroup(string groupId)
    {
        ArgumentException.ThrowIfNullOrEmpty(groupId);
        if (_groups.TryGetValue(groupId, out var set)) return set;

        _groups[groupId] = set = new ModifierSet(_ => RaceChanged(race => race.GroupId == groupId));
        return set;
    }

    /// <summary>
    /// The modifiers on every character of race <paramref name="raceId"/> (its RACE string id: the editor's subrace), made on first use; they
    /// reach characters made later too. Serial phases only.
    /// </summary>
    public ModifierSet ForRace(string raceId)
    {
        ArgumentException.ThrowIfNullOrEmpty(raceId);
        if (_races.TryGetValue(raceId, out var set)) return set;

        _races[raceId] = set = new ModifierSet(_ => RaceChanged(race => race.StringId == raceId));
        return set;
    }

    /// <summary>
    /// The modifiers on character <paramref name="id"/> alone, made on first use and kept with its body, on and off the map (a new body starts
    /// without them). Throws for a character not in the world or without a body. Serial phases only.
    /// </summary>
    public ModifierSet ForCharacter(CharacterId id)
    {
        var table = _world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot)?.Stats is not { } stats)
            throw new ArgumentException("Not a character with a body in this world.", nameof(id));
        if (stats.TableModifiers is { } set) return set;

        stats.TableModifiers = set = new ModifierSet(CharacterChanged);
        return set;
    }

    /// <summary>
    /// Gives the characters whose modifiers are behind the table their modifiers: new characters, a changed race, and characters back on the map
    /// after their race's or their own modifiers changed (serial, each tick after the inputs while active).
    /// </summary>
    internal void Step()
    {
        if (!_active) return;

        var table = _world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
            if (table.Next[slot].Alive && table.Cold(slot) is { } cold && Behind(cold)) Refresh(table, slot, cold);
    }

    /// <summary>
    /// Adds the race group and race sets to <paramref name="h"/> (state hash; the character sets are hashed with their bodies). Nothing until a
    /// modifier is set.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        if (!_active) return;

        h.Add(0x4D6F6454);
        Hash(ref h, _groups);
        Hash(ref h, _races);
    }

    /// <summary>
    /// Adds one scope's sets to <paramref name="h"/>, by id.
    /// </summary>
    static void Hash(ref StateHasher h, SortedDictionary<string, ModifierSet> scope)
    {
        h.Add(scope.Count);
        foreach (var (id, set) in scope)
        {
            h.Add(Rng.StableHash(id));
            set.AddTo(ref h);
        }
    }

    /// <summary>
    /// Body number <paramref name="number"/> of character <paramref name="cold"/> modified from <paramref name="value"/>, for the numbers that are
    /// not a race's (carrying capacity, damage taken); the value itself while no modifier reaches it.
    /// </summary>
    internal static float Apply(CharacterCold? cold, BodyNumber number, float value, float extraScale = 0, float extraAdd = 0)
    {
        if (cold?.Stats?.Terms is not { } terms || !terms.Has(number)) return value + extraAdd + value * extraScale;
        return terms.Body(number).Apply(value, extraScale, extraAdd);
    }

    /// <summary>
    /// <paramref name="race"/> as the race group and race scopes and the character's own set (<paramref name="own"/>, its
    /// <see cref="CharacterStats.TableModifiers"/>) modify it, for a character not in the world (a saved platoon's member healing before it is
    /// made); the race itself while no such modifier reaches its body numbers or traits.
    /// </summary>
    internal RaceData RaceOf(RaceData race, ModifierSet? own = null)
    {
        if (!_active) return race;
        return ModifierTerms.Of(GroupSet(race), RaceSet(race), own) is { ChangesRace: true } terms ? RaceModifiers.Modified(race, terms) : race;
    }

    /// <summary>
    /// The race of <paramref name="cold"/>, a character kept off the map (a stored platoon's member healing before it is made again), with its
    /// modifiers caught up first.
    /// </summary>
    internal RaceData? RaceOf(CharacterCold cold)
    {
        if (_active && Behind(cold)) Update(cold);
        return cold.Race;
    }

    /// <summary>
    /// Whether <paramref name="cold"/>'s modifiers are behind the table: a race change since they were worked out, or its own set changed.
    /// </summary>
    bool Behind(CharacterCold cold) => cold.ModifierStamp != _revision || cold.Stats?.TableModifiers is { Stale: true };

    /// <summary>
    /// A race group or race set changed: refreshes every character on the map whose race as loaded <paramref name="reaches"/>; the others catch
    /// up in <see cref="Step"/> or <see cref="RaceOf(CharacterCold)"/>.
    /// </summary>
    void RaceChanged(Func<RaceData, bool> reaches)
    {
        _active = true;
        _revision++;
        var table = _world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
            if (table.Next[slot].Alive && table.Cold(slot) is { BaseRace: { } race } cold && reaches(race)) Refresh(table, slot, cold);
    }

    /// <summary>
    /// The set of <paramref name="race"/>'s group, or null.
    /// </summary>
    ModifierSet? GroupSet(RaceData? race) => race is { GroupId.Length: > 0 } ? _groups.GetValueOrDefault(race.GroupId) : null;

    /// <summary>
    /// The set of <paramref name="race"/>, or null.
    /// </summary>
    ModifierSet? RaceSet(RaceData? race) => race is null ? null : _races.GetValueOrDefault(race.StringId);

    /// <summary>
    /// A character set changed: marks it stale and refreshes the character on the map whose body holds it (found by its stats, since a
    /// character back on the map has a new id); one off the map catches up when it comes back.
    /// </summary>
    void CharacterChanged(ModifierSet set)
    {
        _active = true;
        set.Stale = true;
        var table = _world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!table.Next[slot].Alive || table.Cold(slot) is not { Stats.TableModifiers: { } own } cold || own != set) continue;

            Refresh(table, slot, cold);
            return;
        }
    }

    /// <summary>
    /// Brings the character at <paramref name="slot"/> up to date (<see cref="Update"/>), and rewrites the walking speed copied from its race
    /// when a modifier changes it or did.
    /// </summary>
    void Refresh(CharacterTable table, int slot, CharacterCold cold)
    {
        if (Update(cold) && cold.Race is { } now) table.Next[slot].WalkSpeed = now.WalkSpeed;
    }

    /// <summary>
    /// Works out the terms reaching <paramref name="cold"/> and its race as modified, and sets its body parts' self healing when a modifier
    /// changes it or did; returns whether a modifier changes its walking speed or did.
    /// </summary>
    bool Update(CharacterCold cold)
    {
        cold.ModifierStamp = _revision;
        if (cold.Stats?.TableModifiers is { } own) own.Stale = false;

        var race = cold.BaseRace;
        var terms = ModifierTerms.Of(GroupSet(race), RaceSet(race), cold.Stats?.TableModifiers);
        var was = cold.Stats?.Terms;

        if (cold.Stats is { } stats) stats.Terms = terms;
        cold.SetModifiedRace(race is not null && terms is { ChangesRace: true } ? RaceModifiers.Modified(race, terms) : null);
        if (cold.Race is not { } now) return false;

        if (was?.Switch(RaceSwitch.SelfHealing) is not null || terms?.Switch(RaceSwitch.SelfHealing) is not null) SelfHealing(cold, now.SelfHealing);
        return was?.Has(BodyNumber.WalkSpeed) == true || terms?.Has(BodyNumber.WalkSpeed) == true;
    }

    /// <summary>
    /// Sets every body part's self healing (<see cref="HealthPart.SelfHealing"/>, copied from the race when the body is made) to
    /// <paramref name="on"/>.
    /// </summary>
    static void SelfHealing(CharacterCold cold, bool on)
    {
        if (cold.Medical is not { } medical) return;
        foreach (var part in medical.Parts) part.SelfHealing = on;
    }
}
