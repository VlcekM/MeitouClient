namespace Meitou.Simulation.Population;

/// <summary>
/// Pure context for one fresh character spawn asked of <see cref="ISpawnCustomizer"/>: the CHARACTER or ANIMAL_CHARACTER record id, the squad
/// template id (null for direct single-character spawns), the faction record id and index (-1: none), the town site index (-1: wild, player, or
/// sandbox), whether it is a player character, whether it is an animal, and the deterministic look seed.
/// </summary>
public readonly record struct SpawnContext(
    string RecordId,
    string? TemplateId,
    string? FactionId,
    int Faction,
    int Site,
    bool IsPlayer,
    bool IsAnimal,
    int Seed);

/// <summary>
/// A system that customizes fresh character spawns across the world (town residents, bar squads, roaming and mod platoons, wild squads, campaigns,
/// slave squads, vendor and unique respawns, sandbox template spawns, and player-squad spawns; excludes player-configured new-game starts and
/// single-record sandbox debug spawns) before race, gender, appearance, and animal age are rolled (docs/modding.md
/// "Spawn customization"). Called on spawn events only (not per tick), potentially from background population build threads, so implementations must
/// be thread-safe and pure with respect to <see cref="World"/> (read immutable snapshots captured during a serial phase). Multiple customizers stack
/// in registration order; returning null or <paramref name="current"/> leaves the spawn unchanged with zero allocation. A customizer that throws or
/// returns a non-finite or negative <see cref="SpawnOptions.Age"/> is disabled from the next tick and its fault enters the state hash.
/// Engine API, not in the original.
/// </summary>
public interface ISpawnCustomizer : ITickSystem
{
    /// <summary>
    /// Returns updated <see cref="SpawnOptions"/> for the spawn described by <paramref name="context"/>, or null / <paramref name="current"/> to
    /// leave it unchanged.
    /// </summary>
    SpawnOptions? Customize(in SpawnContext context, SpawnOptions current);
}

/// <summary>
/// The world's registered <see cref="ISpawnCustomizer"/> hooks, safe to ask from both tick and background population build threads.
/// </summary>
sealed class SpawnCustomizers : IHookHolder
{
    /// <summary>
    /// The registered customizers, each disabled from the next tick once it faults.
    /// </summary>
    readonly ParallelHooks<ISpawnCustomizer> _hooks = new(0x5350574E, "spawn customizer");

    /// <summary>
    /// Whether any spawn customizer is registered; spawns skip asking when false.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it implements <see cref="ISpawnCustomizer"/>.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds faulted customizers to the world's state hash; working customizers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Runs every enabled customizer at <paramref name="tick"/> in registration order over <paramref name="initial"/>. Returns
    /// <paramref name="initial"/> unchanged with zero allocation when no customizer is active or none changes the options.
    /// </summary>
    internal SpawnOptions? Customize(in SpawnContext context, SpawnOptions? initial, long tick)
    {
        if (!_hooks.Active) return initial;

        var current = initial;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Asked(i, tick)) continue;

            SpawnOptions? next;
            try
            {
                next = _hooks[i].Customize(in context, current ?? SpawnOptions.Default);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, tick, e);
                continue;
            }

            if (next is null || ReferenceEquals(next, current ?? SpawnOptions.Default)) continue;
            if (!float.IsFinite(next.Age) || next.Age < 0)
            {
                _hooks.Fault(i, tick, $"it answered invalid Age {next.Age}");
                continue;
            }

            current = next;
        }

        return current;
    }
}
