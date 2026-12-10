using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// What a capture learns about the clans while it writes the original's files, which cannot hold it (docs/formats/save.md "Clans"): the slaves a
/// clan owns and what squads remember of the clans, by platoon record. <see cref="ClanSave.Capture"/> turns it into the sidecar's rows.
/// </summary>
sealed class ClanCaptureExtras
{
    /// <summary>
    /// The clan-owned slaves written, by handle.
    /// </summary>
    public List<SaveClanSlave> SlaveOwners { get; } = [];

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
    /// Notes the memory a platoon record was written with (null: none, which clears the record's).
    /// </summary>
    public void NoteMemory(FcsRecord record, SquadMemoryData? data)
    {
        NotedPlatoons.Add(record.StringId);
        if (data is { Others.Count: > 0 }) Memory.Add((record.StringId, data.Others));
    }

    /// <summary>
    /// Notes the handles of the characters written this capture.
    /// </summary>
    public void NoteWritten(IEnumerable<Hand> handles)
    {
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
}
