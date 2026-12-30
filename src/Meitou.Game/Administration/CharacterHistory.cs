using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;

namespace Meitou.Game.Administration;

/// <summary>
/// Observes human characters at the simulation boundary. Only immutable event data leaves the simulation thread.
/// </summary>
sealed class CharacterHistory : IDisposable
{
    /// <summary>
    /// Last observation of a character in this load of the world.
    /// </summary>
    readonly record struct State(string Name, CharacterTask Task, bool Combat, bool Down, bool Dead);

    /// <summary>
    /// Source shared by the worlds a server loads.
    /// </summary>
    readonly ActionLog _source;

    /// <summary>
    /// Server-local persistent event store.
    /// </summary>
    readonly HistoryStore _store = new();

    /// <summary>
    /// Previous observations keyed by the saved identity, never the reusable character slot.
    /// </summary>
    readonly Dictionary<LastingId, State> _states = [];

    /// <summary>
    /// Reset the comparison baseline on a load, including rollback to an older save.
    /// </summary>
    World? _world;

    /// <summary>
    /// Begin sampling after the database opens.
    /// </summary>
    internal CharacterHistory(ActionLog source)
    {
        _source = source;
        source.History = Observe;
    }

    /// <summary>
    /// Records an operator's cheat or world edit (RCON, the web console) as an <c>Admin</c> event naming no character.
    /// </summary>
    internal void Admin(World world, string line) => Admin(world, "server", "", 0, 0, line);

    /// <summary>
    /// Records an admin action taken in game (for example removing a player's building in the F10 level editor) as an <c>Admin</c> event naming
    /// no character, with the actor's name, the affected faction and the world coordinates.
    /// </summary>
    internal void Admin(World world, string actor, string faction, int x, int z, string detail) =>
        _store.Append(new HistoryEntry(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EventLog.Stamp(world).TrimEnd(), "", actor, faction,
            x, z, "Admin", detail));

    /// <summary>
    /// Most recent matching events before the supplied row, newest first.
    /// </summary>
    internal HistoryEntry[] Search(string? q, string? kind, string? character, long? before) =>
        _store.Search(q, kind, character, before);

    /// <summary>
    /// Stop observing before draining queued records.
    /// </summary>
    public void Dispose()
    {
        _source.History = null;
        _store.Dispose();
    }

    /// <summary>
    /// A save holds the lasting id index read-only until the next tick.
    /// </summary>
    void Observe(World world)
    {
        var table = world.Characters;
        if (table.SaveHold) return;

        if (_world != world)
        {
            _states.Clear();
            _world = world;
        }

        var characters = table.Previous;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (slot >= characters.Length) break;
            ref readonly var hot = ref characters[slot];
            if (!hot.Alive || table.Cold(slot) is not { IsPlayer: true } cold) continue;

            var id = cold.LastingId;
            if (id.IsNone) id = world.LastingIds.GetOrGive(table.IdOf(slot));
            if (id.IsNone) continue;

            var body = cold.Medical;
            var state = new State(cold.Name, (CharacterTask)hot.Task, cold.InCombat, body?.Unconscious == true, body?.Dead == true);
            if (_states.TryGetValue(id, out var previous) && previous == state) continue;

            Record(world, id, cold, hot.Position, state, previous);
            _states[id] = state;
        }
    }

    /// <summary>
    /// A first observation describes current state without inventing a transition at load time.
    /// </summary>
    void Record(World world, LastingId id, CharacterCold cold, System.Numerics.Vector3 point, State now, State old)
    {
        string faction = world.Players.Of(cold.Faction)?.FactionName ?? EventLog.FactionName(world, cold.Faction);
        var entry = new HistoryEntry(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EventLog.Stamp(world).TrimEnd(),
            id.ToString(), now.Name, faction, (int)point.X, (int)point.Z, "", "");

        if (old.Name is null)
        {
            string status = now switch
            {
                { Dead: true } => "Dead",
                { Down: true } => "Unconscious",
                { Combat: true } => "In combat",
                _ => "Conscious",
            };

            Write("Observed", status + " / " + now.Task);
            return;
        }

        if (old.Name != now.Name) Write("Name", "Renamed from " + old.Name);
        if (!old.Dead && now.Dead) Write("Death", "Died");
        if (now.Dead) return;

        if (old.Down != now.Down) Write("Health", now.Down ? "Lost consciousness" : "Regained consciousness");
        if (old.Combat != now.Combat) Write("Combat", now.Combat ? "Entered combat" : "Left combat");
        if (old.Task != now.Task) Write("Task", old.Task + " to " + now.Task);

        void Write(string kind, string detail) => _store.Append(entry with { Kind = kind, Detail = detail });
    }
}
