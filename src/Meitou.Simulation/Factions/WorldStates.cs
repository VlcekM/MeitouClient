using System.Collections.Concurrent;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Factions;

/// <summary>
/// The WORLD_EVENT_STATEs answered live, as the original's <c>FUN_1409a7e00</c> (docs/game/factions-squads-towns.md "Unique characters",
/// queries): a state holds when every <c>NPC is</c> unique has its state (and, with <c>player involvement</c>, one other than alive has the player
/// flag), no <c>NPC is NOT</c> unique has its state (with the player flag needed for an alive one), and each <c>player ally</c> / <c>player enemy</c>
/// faction is or is not the player's ally (relation ≥ 50) / hostile to it (≤ -30) as the entry says. A unique with no entry is alive and the player
/// not involved, so a new game answers by the data alone. BFrizz's Extra Extensions variable conditions are ANDed on (<see cref="VariablesHold"/>).
/// Nothing is saved: the unique table, the relations and the variables are. A state a code mod set a value on answers that value instead
/// (<see cref="ModWorldState"/>).
/// <para>The population refreshes the unique states it reads every tick (<see cref="Refresh"/>, serial; a look's own changes to the table are taken
/// again at once); a query reads that copy, so the build threads may ask at any time.</para>
/// </summary>
public sealed class WorldStates(GameDatabase db, FactionRelations relations) : IWorldStates
{
    /// <summary>
    /// The WORLD_EVENT_STATE records by id, read once each (see <see cref="Find"/>).
    /// </summary>
    readonly ConcurrentDictionary<string, WorldEventStateData?> _states = new(StringComparer.Ordinal);
    /// <summary>
    /// The unique states and the player's faction a query reads (see <see cref="Refresh"/>).
    /// </summary>
    volatile Snapshot _current = new(new Dictionary<string, (UniqueState, bool, int)>(StringComparer.Ordinal), -1);
    /// <summary>
    /// The <see cref="UniqueCharacters.Version"/> <see cref="_current"/> was taken at (-1: never).
    /// </summary>
    long _version = -1;
    /// <summary>
    /// The <see cref="ModWorldStates.Version"/> <see cref="_current"/> was taken at (0: none set).
    /// </summary>
    long _modVersion;
    /// <summary>
    /// The world's Extra Extensions variables, read live (null: every variable has its record's value).
    /// </summary>
    volatile WorldVariables? _variables;

    /// <summary>
    /// The unique states and responsible factions, the first player, the player mode and any code mod overrides, as taken by
    /// <see cref="Refresh"/>.
    /// </summary>
    sealed record Snapshot(IReadOnlyDictionary<string, (UniqueState State, bool Player, int Responsible)> Uniques, int Player,
        bool Clans = false, IReadOnlyDictionary<string, bool>? Mods = null);

    /// <summary>
    /// Takes the unique table's states, the player's faction and the code mods' world state values (serial phase), and the world's variables, which
    /// are read live; cheap when nothing changed.
    /// </summary>
    public void Refresh(UniqueCharacters uniques, int playerFaction, ModWorldStates? mods = null, WorldVariables? variables = null) =>
        Refresh(uniques, playerFaction, mods, variables, false);

    /// <summary>
    /// The live population also supplies the player mode, which can change without a unique changing.
    /// </summary>
    internal void Refresh(UniqueCharacters uniques, int playerFaction, ModWorldStates? mods, WorldVariables? variables, bool clans)
    {
        _variables = variables;
        long modVersion = mods?.Version ?? 0;
        var now = _current;
        if (uniques.Version == _version && now.Player == playerFaction && now.Clans == clans && modVersion == _modVersion)
            return;

        _version = uniques.Version;
        _modVersion = modVersion;
        var copy = new Dictionary<string, (UniqueState, bool, int)>(uniques.Count, StringComparer.Ordinal);
        foreach (var (id, e) in uniques.All) copy[id] = (e.State, e.Player, e.ResponsibleFaction);
        _current = new Snapshot(copy, playerFaction, clans, mods is { Count: > 0 } ? mods.Copy() : null);
    }

    /// <summary>
    /// The signature before <c>variables</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Refresh(UniqueCharacters uniques, int playerFaction, ModWorldStates? mods) => Refresh(uniques, playerFaction, mods, null);

    /// <summary>
    /// The signature before <c>mods</c> and <c>variables</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Refresh(UniqueCharacters uniques, int playerFaction) => Refresh(uniques, playerFaction, null, null);

    /// <summary>
    /// The state's record, read once (null: not a WORLD_EVENT_STATE).
    /// </summary>
    public WorldEventStateData? Find(string id) =>
        _states.GetOrAdd(id, static (key, d) => d.Find(key) is { Type: FcsRecordType.WorldEventState } r ? WorldEventStateData.From(d, r) : null, db);

    /// <summary>
    /// Whether the state holds by the live answers (see the class remarks); false for an id that is no WORLD_EVENT_STATE.
    /// </summary>
    public bool IsTrue(string worldStateId) => IsTrue(worldStateId, -1);

    /// <summary>
    /// A named player supplies relations and, in Clans, the unique outcomes counted for that faction. An unscoped query sees the shared world.
    /// </summary>
    public bool IsTrue(string worldStateId, int playerFaction)
    {
        if (Find(worldStateId) is not { } s) return false;

        var now = _current;

        // A code mod's value, while it has set one, is the answer (docs/modding.md "World states").
        if (now.Mods is { } mods && mods.TryGetValue(worldStateId, out bool set)) return set;

        int clan = now.Clans ? playerFaction : -1;
        int player = playerFaction >= 0 ? playerFaction : now.Player;
        return NpcsHold(now, s, clan) && RelationsHold(s, player) && VariablesHold(s);
    }

    /// <summary>
    /// Apply attribution before the record's comparisons, including a campaign or line requiring the whole state to be false.
    /// </summary>
    static bool NpcsHold(Snapshot now, WorldEventStateData s, int clan)
    {
        foreach (var (character, wanted) in s.NpcIs)
        {
            var (state, player) = UniqueFor(now, character, clan, s.PlayerInvolvement);
            if ((int)state != wanted) return false;
            if (s.PlayerInvolvement && wanted != 1 && !player) return false;
        }

        foreach (var (character, unwanted) in s.NpcIsNot)
        {
            var (state, player) = UniqueFor(now, character, clan, s.PlayerInvolvement);
            if ((int)state == unwanted) return false;
            if (s.PlayerInvolvement && unwanted == 1 && !player) return false;
        }

        return true;
    }

    /// <summary>
    /// Another clan's action leaves the NPC in its initial state for this clan's dialogue and visits. A condition requiring player involvement
    /// also needs a known culprit for an inverted alive check. Ordinary NPC-only events remain global.
    /// </summary>
    static (UniqueState State, bool Player) UniqueFor(Snapshot now, string character, int clan, bool requiresPlayer)
    {
        if (!now.Uniques.TryGetValue(character, out var e)) return (UniqueState.Alive, false);
        if (clan < 0) return (e.State, e.Player);

        bool involved = e.Player && e.Responsible == clan;
        if (!involved && (e.Player || requiresPlayer)) return (UniqueState.Alive, false);

        return (e.State, involved);
    }

    /// <summary>
    /// The human faction's alliances and enemies in the shared relations table.
    /// </summary>
    bool RelationsHold(WorldEventStateData s, int player)
    {
        if (s.PlayerAlly.Count + s.PlayerEnemy.Count > 0 && !relations.Knows(player)) return false;

        foreach (var (faction, ally) in s.PlayerAlly)
            if (relations.IndexOf(faction) is var f and >= 0 && relations.IsAlly(f, player) != ally) return false;

        foreach (var (faction, enemy) in s.PlayerEnemy)
            if (relations.IndexOf(faction) is var f and >= 0 && relations.IsHostile(f, player) != enemy) return false;

        return true;
    }

    /// <summary>
    /// BFrizz's Extra Extensions conditions, ANDed onto the answer by the plugin's <c>isTrue</c> hook (docs/game/factions-squads-towns.md "Relations
    /// and world states"): each list's first variable with a <c>value</c> against its val0, and no list without one.
    /// </summary>
    bool VariablesHold(WorldEventStateData s)
    {
        if (s.VariablesNeverHold) return false;

        var variables = _variables;
        foreach (var test in s.Variables)
        {
            int value = variables?.Value(db, test.Variable) ?? db.Find(test.Variable)!.GetInt("value");
            if (!test.Holds(value)) return false;
        }
        return true;
    }
}