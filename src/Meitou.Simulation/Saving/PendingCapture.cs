using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A capture whose first part has run on the tick thread (<see cref="SaveCapture.BeginState"/>) and whose last part has not: <see cref="Finish"/>
/// writes what the capture holds back until every character has a handle (the squads' memories, the carry links, the slaves' owners, the orders'
/// targets, the items' owners), the variables and the clans' sidecar. Everything that part reads of the world was read when the capture began and
/// is held here as values, so <see cref="Finish"/> may run on a worker while the world ticks on; it touches only the save being built and these
/// values (docs/simulation.md "Saves").
/// </summary>
public sealed class PendingCapture
{
    #region Frozen reads

    /// <summary>
    /// What the capture noted while it wrote the characters (handles, links to write once all have a handle).
    /// </summary>
    readonly SaveCapture.MemoryPass _pass;

    /// <summary>
    /// The faction ids of the world's clans when the capture began.
    /// </summary>
    readonly IReadOnlySet<string> _clanIds;

    /// <summary>
    /// What the capture learns about the clans (the clan-owned slaves are known from the start, the rest is added by <see cref="Finish"/>).
    /// </summary>
    readonly ClanCaptureExtras _extras;

    /// <summary>
    /// The clans' sidecar as the world has it when the capture began; <see cref="Finish"/> adds the rows that depend on the save.
    /// </summary>
    readonly ClanSave.Frozen _clans;

    /// <summary>
    /// The variables' values when the capture began.
    /// </summary>
    readonly VariableValues _variables;

    /// <summary>
    /// The game data, for the variables' records.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// For each character written, whether a slave-list entry naming it needs no master of this capture's knowing (free or escaped, or a slave
    /// with a master, whose own list takes it); null when no platoon has a slave list to write.
    /// </summary>
    readonly Dictionary<(int C, int I), bool>? _settled;

    /// <summary>
    /// Whether <see cref="Finish"/> has run.
    /// </summary>
    bool _finished;

    #endregion

    #region Capture

    /// <summary>
    /// The save being built: complete once <see cref="Finish"/> has returned.
    /// </summary>
    public SaveGame Game { get; }

    /// <summary>
    /// Whether <see cref="Finish"/> has run.
    /// </summary>
    public bool IsFinished => _finished;

    /// <summary>
    /// Freezes what the last part reads of <paramref name="world"/> and <paramref name="data"/> (called by <see cref="SaveCapture.BeginState"/>, on
    /// the tick thread, once every character has its handle).
    /// </summary>
    internal PendingCapture(SaveGame game, World world, PopulationData data, SaveCapture.MemoryPass pass)
    {
        Game = game;
        _pass = pass;
        _db = data.Db;
        _clanIds = ClanSave.ClanIds(data);
        _variables = world.Variables.Snapshot();
        _clans = ClanSave.Freeze(world, data, game.Clans);
        if (_clans.Model is { } clans) CaptureJoinedWith(world, clans);

        _extras = new ClanCaptureExtras();
        _extras.NoteSlaves(pass.ClanSlaves, pass.ColdHandles, pass.Handles, data);
        _extras.NoteDialogueLocks(pass.ClanDialogueLocks, pass.ColdHandles, _clans.RosterIds);
        _settled = pass.SlaveLists.Count == 0 ? null : SettledSlaves(pass);
    }

    /// <summary>
    /// Only stable player ids and the host's key travel across a restart. Another seat number might belong to somebody else when the save loads.
    /// </summary>
    void CaptureJoinedWith(World world, SaveClans clans)
    {
        foreach (var (cold, hand) in _pass.ColdHandles)
        {
            if (!cold.IsPlayer || cold.JoinedWith is not { } member) continue;
            if (Factions.ClanMembership.FactionOfSavedMember(world, member)?.Index == cold.Faction) clans.JoinedWith[hand] = member;
        }
    }

    /// <summary>
    /// Writes the rest of the save. Reads no live world state, so it may run on any thread, at any time after the capture began and not twice;
    /// <see cref="SaveGame.UpdateDerived"/> still has to run before the save is written.
    /// </summary>
    public SaveGame Finish()
    {
        if (_finished) throw new InvalidOperationException("The capture is finished already.");

        _finished = true;
        _pass.FinishCharacterFields();
        WriteMemories();

        // Last, as the variables keep their data string ids, whose numbers no later record may count from.
        VariableSave.Write(Game, _variables, _db);

        // After every writer has run: the clans' platoons leave the original's files.
        ClanSave.Finish(Game, _clans, _extras);
        return Game;
    }

    #endregion

    #region Frozen values

    /// <summary>
    /// Each written character's handle (container and slot), with whether a slave-list entry naming it is settled: free or escaped, or a slave with
    /// a master.
    /// </summary>
    static Dictionary<(int C, int I), bool> SettledSlaves(SaveCapture.MemoryPass pass)
    {
        var settled = new Dictionary<(int C, int I), bool>();
        foreach (var (cold, hand) in pass.ColdHandles) settled[(hand.C, hand.I)] = !(cold.SlaveState == 1 && cold.SlaveMaster < 0);

        return settled;
    }

    #endregion

    #region Held-back writes

    /// <summary>
    /// Writes what the capture held back once every character has a handle: the squads' memories, the carry links, the slaves' owners, the orders'
    /// targets and the items' owners.
    /// </summary>
    void WriteMemories()
    {
        var pass = _pass;
        var sides = new ClanSides(Game, _clanIds);
        var played = PlayedContainers();
        foreach (var (record, data) in pass.Targets)
        {
            MemorySave.Write(record, data, id => pass.Handles.TryGetValue(id, out var hand) ? sides.Visible(record, hand) : null,
                hand => played.Contains(hand.C));
            _extras.NoteMemory(record, data);
        }

        _extras.NoteWritten(pass.ColdHandles.Values);

        // The carry links (FUN_1406280a0 writes the partner's handle under `carrying`, the null one when it is not saved).
        foreach (var (state, character, partner) in pass.Carries)
            WriteCarryPartner(sides, state, character, pass.Handles.GetValueOrDefault(partner, Hand.Null));
        foreach (var (state, character, partner) in pass.KeptCarries)
            WriteCarryPartner(sides, state, character, pass.ColdHandles.GetValueOrDefault(partner, Hand.Null));
        WritePendingCarries(pass, sides);

        // The slaves' owners (FUN_1406280a0 writes the owner handle, character +0x328, under `slaver`); one not saved leaves the keys as written.
        foreach (var (state, owner) in pass.Slavers)
        {
            if (pass.Handles.TryGetValue(owner, out var slaver)) (sides.Visible(state, slaver) ?? Hand.Null).Write(state, SlaveSave.SlaverKey);
        }

        WriteSlaveLists(pass, sides);

        // The queued orders name their target character the same way (`tjobT<i>`); one not saved leaves the null handle.
        foreach (var (record, prefix, who) in pass.OrderTargets)
            (pass.Handles.TryGetValue(who, out var hand2) ? sides.Visible(record, hand2) ?? Hand.Null : Hand.Null).Write(record, prefix);
        foreach (var (record, prefix, who) in pass.JobTargets)
        {
            if (!pass.Handles.TryGetValue(who, out var hand3)) continue;

            var visible = sides.Visible(record, hand3);
            (visible ?? Hand.Null).Write(record, prefix);
            if (visible is null) _extras.NoteContract(record, prefix, hand3);
        }

        WriteItemOwners(pass, sides);
    }

    /// <summary>
    /// The containers of the player's and the clans' platoons, which their characters' handles name.
    /// </summary>
    HashSet<int> PlayedContainers()
    {
        string? player = Game.PlayerFaction?.Id;
        return [.. Game.Platoons.Where(p => p.FactionId == player || _clanIds.Contains(p.FactionId)).Select(p => p.Handle.C)];
    }

    /// <summary>
    /// Stolen items name the robbed character (`ownedby`); one not saved leaves the null handle the item was written with.
    /// </summary>
    static void WriteItemOwners(SaveCapture.MemoryPass pass, ClanSides sides)
    {
        foreach (var (item, mark) in pass.Owners)
        {
            if (item.Written is not { } record || OwnerHandle(pass, mark) is not { } owner) continue;

            if (sides.Visible(record, owner) is { } own) own.Write(record, "ownedby");
        }
    }

    /// <summary>
    /// The handle of the character a stolen mark names: by its state when the mark has it (a stored member has no id), else by its id; null when
    /// that character was not written.
    /// </summary>
    static Hand? OwnerHandle(SaveCapture.MemoryPass pass, StolenMark mark)
    {
        if (mark.Robbed is { } robbed) return pass.ColdHandles.TryGetValue(robbed, out var kept) ? kept : null;

        return pass.Handles.TryGetValue(mark.Owner, out var hand) ? hand : null;
    }

    /// <summary>
    /// Each marked platoon's slave list: the slaves written that obey its squad, and the entries it was read with that name a character the save
    /// still holds whose master this capture does not know: one it did not write (in a platoon never made), or a slave still waiting for the master
    /// its loaded list names (<see cref="SavedPopulation.ListedSlaves"/>).
    /// </summary>
    void WriteSlaveLists(SaveCapture.MemoryPass pass, ClanSides sides)
    {
        if (_settled is not { } settled) return;

        var inSave = Game.Characters.Select(sc => (sc.Handle.C, sc.Handle.I)).ToHashSet();
        var byMaster = pass.Slaves.ToLookup(s => s.Master, s => s.Slave);
        foreach (var (record, squad) in pass.SlaveLists)
        {
            var kept = SlaveListSave.Read(record).Where(h => inSave.Contains((h.C, h.I)) && !Settled(settled, h) && sides.SameSide(record, h));
            var obeying = byMaster[squad]
                .Select(c => pass.ColdHandles.GetValueOrDefault(c, Hand.Null))
                .Where(h => !h.IsNull && sides.SameSide(record, h));
            SlaveListSave.Write(record, kept.Concat(obeying));
        }
    }

    /// <summary>
    /// Whether the capture wrote the character a read slave-list entry names and knows whether it belongs on a list: free or escaped, or a slave with
    /// a master (whose own list takes it).
    /// </summary>
    static bool Settled(Dictionary<(int C, int I), bool> settled, Hand entry) =>
        settled.TryGetValue((entry.C, entry.I), out bool known) && known;

    /// <summary>
    /// The saved carry links not yet relinked: each keeps its partner's handle while that character is in the save, else is cleared.
    /// </summary>
    void WritePendingCarries(SaveCapture.MemoryPass pass, ClanSides sides)
    {
        if (pass.PendingCarries.Count == 0) return;

        var present = new HashSet<(int C, int Cs, int I, int S)>();
        foreach (var platoon in Game.Platoons)
        {
            foreach (var character in platoon.Characters)
                present.Add((character.Handle.C, character.Handle.Cs, character.Handle.I, character.Handle.S));
        }

        foreach (var (state, character, partner) in pass.PendingCarries)
        {
            bool held = present.Contains((partner.C, partner.Cs, partner.I, partner.S));
            WriteCarryPartner(sides, state, character, held ? partner : Hand.Null);
        }
    }

    /// <summary>
    /// Writes a character's <c>carrying</c> partner handle, clearing its <c>carrying</c> bool when the partner was not written to the save so no
    /// record is left claiming to carry a null handle.
    /// </summary>
    void WriteCarryPartner(ClanSides sides, FcsRecord state, Hand character, Hand hand)
    {
        if (!hand.IsNull && !sides.SameSide(state, hand))
        {
            if (_clans.Model is { } clans) clans.Carries[character] = (hand, state.Bools.GetValueOrDefault("carrying"));

            hand = Hand.Null;
        }

        if (hand.IsNull) state.Bools["carrying"] = false;
        hand.Write(state, "carrying");
    }

    #endregion
}
