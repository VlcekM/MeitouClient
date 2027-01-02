using System.Runtime.InteropServices;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication;

namespace Meitou.Simulation;

/// <summary>
/// Aggregate workload gauges for the live dashboard and benchmark. Only sampled on demand by the frame thread between ticks.
/// The returned values contain no character, squad or zone identifiers.
/// </summary>
internal sealed class WorldActivitySampler
{
    #region Sample

    /// <summary>
    /// Player counts use loaded, unsuspended characters. Jobs count list rows and currently running job tasks respectively.
    /// Machine counts include all registered machines, those with operators, nonempty queues and the entries in those queues.
    /// Combat counts distinct characters linked by current targets and the connected groups those links form.
    /// </summary>
    internal sealed record Reading(int PlayerCharacters, int PlayerSquads, int SoloSquads, int LargestSquad, int PlayerZones,
        int BusiestZone, int AssignedJobs, int ActiveJobs, int Machines, int OperatedMachines, int CraftQueues, int QueuedCrafts,
        int CombatParticipants, int CombatEncounters);

    /// <summary>
    /// Suspended slots share the combat scratch array. Other slots are initially zero, then a negative group size or a one-based parent.
    /// </summary>
    const int Suspended = int.MinValue;

    /// <summary>
    /// Per-slot scratch shared by the player and combat passes. Cleared on each sample, including after a world replacement.
    /// </summary>
    int[] _groups = [];

    /// <summary>
    /// Read only the completed world state. The offline system has already restored its suspended characters to the table.
    /// </summary>
    internal Reading Capture(World world)
    {
        var table = world.Characters;
        if (_groups.Length < table.HighWater) _groups = new int[Math.Max(table.HighWater, _groups.Length * 2)];
        else Array.Clear(_groups, 0, table.HighWater);

        foreach (int slot in world.Offline.SuspendedSlots)
        {
            if ((uint)slot < (uint)table.HighWater) _groups[slot] = Suspended;
        }

        var players = Players(table);
        var machines = Machines(world);
        CountCombat(table, world.SystemOf<CombatSystem>());

        return new Reading(players.Total, _squads.Count, players.Solos, players.Largest, _zones.Count, players.Busiest, players.Assigned,
            players.Running, world.Machines.Count, machines.Operated, machines.Queues, machines.Crafts, _participants, _encounters);
    }

    /// <summary>
    /// Restrict character counts to slots active in the loaded world, including those between steps of a slower cadence.
    /// </summary>
    bool Active(ReadOnlySpan<CharacterHot> state, int slot) =>
        (uint)slot < (uint)state.Length && state[slot].Alive && !state[slot].Dormant && _groups[slot] != Suspended;

    /// <summary>
    /// Count occupied machines and queued work from the registry in one pass. A repeating bill counts as one queue entry.
    /// </summary>
    static (int Operated, int Queues, int Crafts) Machines(World world)
    {
        int operated = 0, queues = 0, crafts = 0;
        var machines = world.Machines.All;
        for (int i = 0; i < machines.Count; i++)
        {
            var machine = machines[i];
            if (machine.Operators > 0) operated++;
            if (machine.Craft is not { Queue.Count: > 0 } craft) continue;

            queues++;
            crafts += craft.Queue.Count;
        }

        return (operated, queues, crafts);
    }

    #endregion

    #region Players

    /// <summary>
    /// Loaded player characters per squad, shared across samples.
    /// </summary>
    readonly Dictionary<int, int> _squads = [];

    /// <summary>
    /// Loaded player characters per zone. Only the number of zones and peak occupancy leave the sampler.
    /// </summary>
    readonly Dictionary<int, int> _zones = [];

    /// <summary>
    /// Count the player column once. Job provenance must still match the active task, including tasks running from an implicit job.
    /// </summary>
    (int Total, int Solos, int Largest, int Busiest, int Assigned, int Running) Players(CharacterTable table)
    {
        _squads.Clear();
        _zones.Clear();
        int total = 0, solos = 0, largest = 0, busiest = 0, assigned = 0, running = 0;
        var state = table.Previous;

        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (!Active(state, slot) || table.Cold(slot) is not { IsPlayer: true, Departed: false } cold) continue;

            total++;
            assigned += cold.Jobs.Count;
            if (cold.Running is { Source: TaskSource.Job } job && job.Runs((CharacterTask)state[slot].Task)) running++;

            var at = state[slot].Position;
            busiest = Math.Max(busiest, Increment(_zones, ZoneKeys.KeyAt(at.X, at.Z)));
            if (cold.SquadId < 0) continue;

            int size = Increment(_squads, cold.SquadId);
            if (size == 1) solos++;
            if (size == 2) solos--;

            largest = Math.Max(largest, size);
        }

        return (total, solos, largest, busiest, assigned, running);
    }

    /// <summary>
    /// Add one character to a group and return the new size.
    /// </summary>
    static int Increment(Dictionary<int, int> counts, int key) => ++CollectionsMarshal.GetValueRefOrAddDefault(counts, key, out _);

    #endregion

    #region Combat

    /// <summary>
    /// Distinct slots in valid attacker-target pairs.
    /// </summary>
    int _participants;

    /// <summary>
    /// Connected components of the current target graph, counting reciprocal and shared targets once.
    /// </summary>
    int _encounters;

    /// <summary>
    /// Read the last tick's character and turret targets, ignoring stale slot generations.
    /// </summary>
    void CountCombat(CharacterTable table, CombatSystem? combat)
    {
        _participants = 0;
        _encounters = 0;
        if (combat is null) return;

        var state = table.Previous;
        foreach (int slot in table.Slots(ColdColumn.InCombat))
        {
            if (!Active(state, slot)) continue;

            var (target, generation) = combat.TargetOf(slot, state[slot].Generation);
            Link(state, slot, target, generation);
        }

        foreach (var turret in combat.TurretStates)
        {
            if (!turret.Manned || !Active(state, turret.Gunner) || state[turret.Gunner].Generation != turret.GunnerGeneration) continue;

            Link(state, turret.Gunner, turret.Target, turret.TargetGeneration);
        }
    }

    /// <summary>
    /// Merge distinct groups by size, attaching the smaller group to the larger one.
    /// </summary>
    void Link(ReadOnlySpan<CharacterHot> state, int attacker, int target, int generation)
    {
        if (attacker == target || !Active(state, target) || state[target].Generation != generation) return;

        int a = Group(attacker);
        int b = Group(target);
        if (a == b) return;

        if (_groups[a] > _groups[b]) (a, b) = (b, a);
        _groups[a] += _groups[b];
        _groups[b] = a + 1;
        _encounters--;
    }

    /// <summary>
    /// A slot's first target link starts a singleton group. Parent links are one-based so slot zero can lead a group.
    /// </summary>
    int Group(int slot)
    {
        if (_groups[slot] == 0)
        {
            _groups[slot] = -1;
            _participants++;
            _encounters++;
        }

        while (_groups[slot] > 0) slot = _groups[slot] - 1;

        return slot;
    }

    #endregion
}
