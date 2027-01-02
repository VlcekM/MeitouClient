using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Beds, cages, sentences and building locks in a save (docs/formats/save.md "Locks, cages and sentences"; the key facts in docs/game/locks.md "Save
/// keys" and economy.md 11.5). Character keys of GAMESTATE_CHARACTER: <c>in something</c> (int, <see cref="HeldState"/>), <c>in what</c> (a building
/// handle), <c>sentence</c> (int, the sentence's start in game hours, day x 24 + hour, truncated) and <c>psts</c> (float, its length in hours);
/// Meitou's own <c>meitou in something</c> / <c>meitou in what</c> (the <see cref="Fixture.Id"/>) carry what the original's handle cannot name (an
/// interior bed, a cage whose entry the save does not hold). Building locks are read from and written into the zones' existing
/// GAMESTATE_BUILDING records only.
/// </summary>
public static class HeldSave
{
    /// <summary>
    /// Meitou's GAMESTATE_CHARACTER keys of the held state and the fixture id.
    /// </summary>
    public const string MeitouState = "meitou in something", MeitouWhat = "meitou in what";

    /// <summary>
    /// The zones' building state records by <see cref="Meitou.Data.World.BuildingKey"/> (the building lists' instances and their
    /// GAMESTATE_BUILDING state).
    /// </summary>
    public static Dictionary<string, FcsRecord> BuildingStates(SaveGame save) => BuildingStates(save, new(StringComparer.Ordinal));

    /// <summary>
    /// Rebuilds the index after writing player sites, reusing the table that held the buildings before the write.
    /// </summary>
    internal static Dictionary<string, FcsRecord> BuildingStates(SaveGame save, Dictionary<string, FcsRecord> map)
    {
        map.Clear();
        foreach (var (zone, instance, state, _) in BuildingEntries(save))
            if (state is not null) map[Data.World.BuildingKey.Of(zone.Coordinate, instance.Id)] = state;

        return map;
    }

    /// <summary>
    /// Building-list entries in file order with their first GAMESTATE_BUILDING and the zone's fresh-load flag. The state ids are local to
    /// the zone, so all zones can share a single scratch index.
    /// </summary>
    internal static IEnumerable<(SaveZone Zone, FcsInstance Instance, FcsRecord? State, bool Fresh)> BuildingEntries(SaveGame save)
    {
        var states = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var zone in save.Zones.Values)
        {
            if (zone.BuildingList is not { } list) continue;

            states.Clear();
            foreach (var r in zone.BuildingStates) states[r.StringId] = r;

            bool fresh = list.Bools.ContainsKey("imported");
            foreach (var instance in list.Instances)
                yield return (zone, instance, FirstListed(instance, states), fresh);
        }
    }

    /// <summary>
    /// The first state of the kinds indexed in <paramref name="states"/>. An inventory state can come first (docs/formats/save.md "Zone files").
    /// </summary>
    internal static FcsRecord? FirstListed(FcsInstance instance, Dictionary<string, FcsRecord> states)
    {
        foreach (string id in instance.States)
            if (states.TryGetValue(id, out var state)) return state;

        return null;
    }

    /// <summary>
    /// The record and position of every placement in the zones' building lists, by <see cref="Meitou.Data.World.BuildingKey"/>: an <c>in what</c>
    /// naming a generated interior building (its save id is not mapped) is matched by them to Meitou's interior fixture
    /// (<see cref="FixtureRegistry.SavedSpots"/>).
    /// </summary>
    public static Dictionary<string, SavedSpot> BuildingSpots(SaveGame save)
    {
        var map = new Dictionary<string, SavedSpot>(StringComparer.Ordinal);
        foreach (var zone in save.Zones.Values)
        {
            if (zone.BuildingList is not { } list) continue;

            foreach (var i in list.Instances)
                if (i.Target.Length > 0) map[Data.World.BuildingKey.Of(zone.Coordinate, i.Id)] = new SavedSpot(i.Target, i.Position);
        }

        return map;
    }

    /// <summary>
    /// The held state a saved character's GAMESTATE_CHARACTER records, as <see cref="Read"/> takes it: Meitou's key when <c>meitou in what</c>
    /// names a fixture, else the original's <c>in something</c>, clamped to 0..2.
    /// </summary>
    public static HeldState StateOf(FcsRecord? state)
    {
        if (state is null) return HeldState.None;

        string key = MeitouNamed(state) ? MeitouState : "in something";
        return (HeldState)Math.Clamp(state.Ints.GetValueOrDefault(key), 0, 2);
    }

    /// <summary>
    /// Whether Meitou's keys hold the character's held state: <c>meitou in what</c> is set.
    /// </summary>
    static bool MeitouNamed(FcsRecord state) => state.Strings.TryGetValue(MeitouWhat, out var what) && what.Length > 0;

    /// <summary>
    /// Reads a character's held state and sentence (the Meitou keys first; else <c>in what</c> resolved through <paramref name="handles"/> to a
    /// building key).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold, SaveHandles handles, IReadOnlyDictionary<FcsRecord, string> instanceOf)
    {
        if (state is null) return;

        cold.InSomething = StateOf(state);
        if (MeitouNamed(state))
        {
            cold.InWhat = state.Strings[MeitouWhat];
        }
        else
        {
            cold.InWhat = cold.InSomething != HeldState.None && handles.Building(Hand.Read(state, "in what")) is { } b
                ? instanceOf.GetValueOrDefault(b)
                : null;
        }

        if (cold.InSomething == HeldState.None) cold.InWhat = null;

        cold.SentenceStart = state.Ints.GetValueOrDefault("sentence");
        cold.SentenceLength = state.Floats.GetValueOrDefault("psts");
    }

    /// <summary>
    /// Writes them back. The original's keys are left as read while the held state and fixture did not change since loading
    /// (<paramref name="loaded"/>) and those keys name it; otherwise <c>in what</c> is the handle of the fixture's own state in
    /// <paramref name="buildings"/>: its building's when the fixture is the building's own (a placed cage or standalone bed), a layout cage's
    /// or a nest cage's entry under the cage's id (<see cref="InteriorSave"/>), also while the nest is out of the world. With no such state it is the
    /// null handle with <c>in something</c> 0 (the original would hold a prisoner with no prison; Meitou's keys keep the truth).
    /// </summary>
    public static void Write(
        FcsRecord state, CharacterCold cold, SavedCharacterLink? loaded, FixtureRegistry fixtures, IReadOnlyDictionary<string, FcsRecord> buildings)
    {
        if (cold.SentenceStart > 0 || cold.SentenceLength > 0 || state.Floats.ContainsKey("psts"))
        {
            state.Ints["sentence"] = (int)cold.SentenceStart;
            state.Floats["psts"] = cold.SentenceLength;
        }

        // A held state read from Meitou's keys alone (the original's said free), or a free state over a pre-cloned record that still holds an old
        // fixture, is written again.
        bool named = cold.InSomething == HeldState.None
            ? StateOf(state) == HeldState.None && state.Ints.GetValueOrDefault("in something") == 0 && Hand.Read(state, "in what").IsNull
            : state.Ints.GetValueOrDefault("in something") != 0;
        if (loaded is not null && named && loaded.InSomething == cold.InSomething && loaded.InWhat == cold.InWhat) return;

        if (cold.InSomething != HeldState.None && cold.InWhat is { } what)
        {
            state.Ints[MeitouState] = (int)cold.InSomething;
            state.Strings[MeitouWhat] = what;
        }
        else
        {
            state.Ints.Remove(MeitouState);
            state.Strings.Remove(MeitouWhat);
        }

        var hand = Hand.Null;
        if (cold.InSomething != HeldState.None && cold.InWhat is { } id
            && buildings.TryGetValue(fixtures.Find(id) is { } f ? StateKey(f) : id, out var b) && Hand.IsComplete(b, "handle"))
            hand = Hand.Read(b, "handle");

        state.Ints["in something"] = hand.IsNull ? 0 : (int)cold.InSomething;
        hand.Write(state, "in what");
    }

    /// <summary>
    /// Clears bed/cage occupancy and sentence keys on a saved character's GAMESTATE_CHARACTER (used when rehoming an unloaded platoon out of its
    /// old town so it does not rebind to fixtures left behind).
    /// </summary>
    public static void Clear(FcsRecord? state)
    {
        if (state is null) return;

        state.Ints.Remove(MeitouState);
        state.Strings.Remove(MeitouWhat);
        if (state.Ints.GetValueOrDefault("in something") != 0) state.Ints["in something"] = 0;
        if (!Hand.Read(state, "in what").IsNull) Hand.Null.Write(state, "in what");
        if (state.Ints.ContainsKey("sentence")) state.Ints["sentence"] = 0;
        if (state.Floats.ContainsKey("psts")) state.Floats["psts"] = 0;
    }

    /// <summary>
    /// The key of the state that stands for a fixture in the building states: its building's when it is the building's own or an outdoor bed,
    /// else its own id, which only a layout cage with a saved entry has a state under.
    /// </summary>
    static string StateKey(Fixture f) => f.Id == f.Building || f is { Kind: FixtureKind.Bed, Indoors: false } ? f.Building : f.Id;
}
