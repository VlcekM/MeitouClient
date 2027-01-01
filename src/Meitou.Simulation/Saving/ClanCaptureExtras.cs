using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// What a capture learns about the clans while it writes the original's files, which cannot hold it (docs/formats/save.md "Clans"): the slaves a
/// clan owns and what squads remember of the clans, by platoon record. <see cref="ClanSave.Finish"/> turns it into the sidecar's rows.
/// </summary>
sealed class ClanCaptureExtras
{
    /// <summary>
    /// Container and slot pairs in the detached platoons, indexed at most once while the writer resolves links.
    /// </summary>
    HashSet<(int C, int I)>? _slots;

    /// <summary>
    /// The clan-owned slaves written, by handle.
    /// </summary>
    public List<SaveClanSlave> SlaveOwners { get; } = [];

    /// <summary>
    /// The per-clan dialogue locks written on characters, by handle.
    /// </summary>
    public List<SaveClanDialogueLock> DialogueLocks { get; } = [];

    /// <summary>
    /// The contracts' mission targets and employers that are clans' characters, by platoon record id.
    /// </summary>
    public List<SaveClanContract> Contracts { get; } = [];

    /// <summary>
    /// The handles (container and slot) of the characters written this capture, which the slave rows of the loaded save do not outlive.
    /// </summary>
    public HashSet<(int C, int I)> WrittenCharacters { get; } = [];

    /// <summary>
    /// The platoon records written this capture (their clan memory is these rows or none), by record id.
    /// </summary>
    public HashSet<string> NotedPlatoons { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// What the platoons written remember for each human faction after the first, by platoon record id.
    /// </summary>
    public List<(string Platoon, IReadOnlyList<SquadMemoryData.FactionItem> Others)> Memory { get; } = [];

    /// <summary>
    /// Character slots after all characters have been written and before the clans' platoons are shelved.
    /// </summary>
    public HashSet<(int C, int I)> SavedSlots(SaveGame game)
    {
        if (_slots is not null) return _slots;

        int count = 0;
        foreach (var platoon in game.Platoons) count += platoon.Characters.Count;

        var slots = new HashSet<(int C, int I)>(count);
        foreach (var platoon in game.Platoons)
        {
            foreach (var character in platoon.Characters)
            {
                var hand = character.Handle;
                slots.Add((hand.C, hand.I));
            }
        }

        return _slots = slots;
    }

    /// <summary>
    /// Notes the memory a platoon record was written with (null: none, which clears the record's).
    /// </summary>
    public void NoteMemory(FcsRecord record, SquadMemoryData? data)
    {
        NotedPlatoons.Add(record.StringId);
        if (data is { Others.Count: > 0 }) Memory.Add((record.StringId, data.Others));
    }

    /// <summary>
    /// Notes a contract's mission target or employer (<paramref name="key"/>) that the platoon record could not name, a character of the other side
    /// (a clan's, hiring a squad of the original's files); the handle of another held-back key (a job's target) is not a contract's and is skipped.
    /// </summary>
    public void NoteContract(FcsRecord record, string key, Hand character)
    {
        if (key is not (AiSave.TargetKey or AiSave.EmployerKey) || character.IsNull) return;

        Contracts.RemoveAll(c => c.Platoon == record.StringId && c.Key == key);
        Contracts.Add(new SaveClanContract(record.StringId, key, character));
    }

    /// <summary>
    /// Notes the handles of the characters written this capture.
    /// </summary>
    public void NoteWritten(IEnumerable<Hand> handles)
    {
        if (handles.TryGetNonEnumeratedCount(out int count)) WrittenCharacters.EnsureCapacity(count);

        foreach (var hand in handles) WrittenCharacters.Add((hand.C, hand.I));
    }

    /// <summary>
    /// Notes the clan-owned slaves written: each slave's handle, its clan's id and its owner character's handle when that was written.
    /// </summary>
    public void NoteSlaves(IEnumerable<(CharacterCold Slave, CharacterId Owner)> slaves, IReadOnlyDictionary<CharacterCold, Hand> coldHandles,
        IReadOnlyDictionary<CharacterId, Hand> handles, PopulationData data)
    {
        foreach (var (slave, owner) in slaves)
        {
            if (!coldHandles.TryGetValue(slave, out var hand)) continue;

            var slaver = !owner.IsNone && handles.TryGetValue(owner, out var ownerHand) ? ownerHand : Hand.Null;
            SlaveOwners.Add(new SaveClanSlave(hand, data.FactionRecord(slave.SlaveOwner).Id, slaver));
        }
    }

    /// <summary>
    /// Notes the per-clan dialogue locks written on characters: each character's handle, the clan's faction id, the dialogue id and the lock flag.
    /// </summary>
    public void NoteDialogueLocks(IEnumerable<CharacterCold> locked, IReadOnlyDictionary<CharacterCold, Hand> coldHandles, string[] rosterIds)
    {
        foreach (var cold in locked)
        {
            if (cold.ClanDialogueLocks is not { Count: > 0 } locks || !coldHandles.TryGetValue(cold, out var hand)) continue;

            foreach (var ((ordinal, dialogue), flag) in locks)
            {
                if (ordinal > 0 && ordinal < rosterIds.Length && rosterIds[ordinal].Length > 0)
                    DialogueLocks.Add(new SaveClanDialogueLock(hand, rosterIds[ordinal], dialogue, flag));
            }
        }
    }
}
