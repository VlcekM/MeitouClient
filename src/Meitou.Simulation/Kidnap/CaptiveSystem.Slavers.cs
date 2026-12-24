using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// The owners a save names for its slaves (the original's `slaver` handle, docs/formats/save.md "Slave state").
/// </summary>
public sealed partial class CaptiveSystem
{
    /// <summary>
    /// How often the saved slaves still waiting for their owner are looked at (engine choice, as the carry links).
    /// </summary>
    const int RestoreEveryTicks = 20;

    /// <summary>
    /// The table's spawn count at the last pass: an owner not in the world can only appear through a spawn, so the pass waits for one.
    /// </summary>
    long _slaversSeenSpawns = -1;
    /// <summary>
    /// The <c>slaves</c> list of each squad template looked at for a lost owner, by its string id.
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<RecordLink>> _slavesOf = [];

    /// <summary>
    /// The string ids every squad template's <c>slaves</c> list names (<see cref="MadeAsSlaves"/>).
    /// </summary>
    readonly Lazy<HashSet<string>> _madeAsSlaves = new(() =>
    [
        .. data.Db.OfType(FcsRecordType.SquadTemplate).Concat(data.Db.OfType(FcsRecordType.UniqueSquadTemplate))
            .SelectMany(r => SquadTemplate.From(r).Slaves).Select(l => l.Id),
    ]);

    /// <summary>
    /// A loaded slave whose save names its owner character (<see cref="Saving.SavedCharacterLink.Slaver"/>) takes it once that character is in the
    /// world: the owner's faction when it has none (Meitou's own key wins), and the owner's squad as the squad it obeys
    /// (<see cref="CharacterCold.SlaveMaster"/>). One waits while its owner is not loaded; a free one drops the handle. A slave whose only link is
    /// its Obedient Slave job's saved owner (<see cref="ObedientSlave.PendingOwnerJob"/>: the original's job copies the owner handle, so a save
    /// Meitou wrote names the master there) takes that character the same way, so goal 41's finder and the slave's senses read the master as the
    /// original's owner handle gives it. A handle whose platoon is not in the world can never resolve: it is dropped, so the slave escapes for want of
    /// an owner (<see cref="OwnerGone"/>). Nothing is looked at again until a character has been added since the last pass.
    /// </summary>
    void RestoreSlavers(World world)
    {
        var table = world.Characters;
        if (table.Spawns == _slaversSeenSpawns) return;
        _slaversSeenSpawns = table.Spawns;
        Dictionary<(int C, int I), int>? bySave = null;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { } cold) continue;

            if (cold.Save is { } listed && RestoreListedMaster(world, cold, listed)) continue;
            if (cold.Save is { Slaver.IsNull: false } link) RestoreSlaver(world, i, cold, link, ref bySave);
            if (ObedientSlave.PendingOwnerJob(cold) is >= 0 and var k) RestoreJobOwner(world, i, cold, k, ref bySave);
            if (cold.Save is { SlaverLost: true } lost) RestoreLostSlaver(world, i, cold, lost);
        }
    }

    /// <summary>
    /// A slave a saved platoon's slave list names (<see cref="Saving.SavedPopulation.ListedSlaves"/>), which wins over its <c>slaver</c> handle for
    /// the squad: once that platoon's squad is in the world the slave obeys it and takes its faction as owner when it has none; the <c>slaver</c>
    /// handle then names its owner character when that is a member of the squad (<see cref="Adopt"/>). True while the slave is listed and waits for
    /// the squad; a slave no longer waiting (one not in state 1, or with a master) or whose platoon is
    /// gone leaves the list, and the <c>slaver</c> handle decides.
    /// </summary>
    static bool RestoreListedMaster(World world, CharacterCold cold, Saving.SavedCharacterLink link)
    {
        if (world.Saved is not { } saved || !saved.ListedSlaves.TryGetValue((link.Source.Handle.C, link.Source.Handle.I), out var platoon))
            return false;

        Squad? squad = null;
        bool gone = true;
        if (cold.SlaveState == 1 && cold.SlaveMaster < 0) squad = ListedSquad(world, saved, platoon, out gone);
        if (squad is null && !gone) return true;

        saved.ListedSlaves.Remove((link.Source.Handle.C, link.Source.Handle.I));
        if (squad is null) return false;

        cold.SlaveMaster = squad.Id;
        if (cold.SlaveOwner < 0) cold.SlaveOwner = squad.Faction;
        return false;
    }

    /// <summary>
    /// The squad in the world of the saved platoon with handle <paramref name="platoon"/>: a player platoon's, or an NPC platoon's while it is
    /// loaded; null while it is not, and <paramref name="gone"/> when it never can be (no platoon of the world, or one wiped out).
    /// </summary>
    static Squad? ListedSquad(World world, Saving.SavedPopulation saved, (int C, int CS) platoon, out bool gone)
    {
        gone = false;
        if (saved.PlayerSquads.TryGetValue(platoon, out int id))
        {
            var player = world.Squads.Find(id);
            gone = player is null;
            return player;
        }

        if (saved.PlatoonOf(world, platoon) is not { } p)
        {
            gone = true;
            return null;
        }

        if (p.State != PlatoonState.Loaded) return null;

        var squad = world.Squads.Find(p.SquadId);
        gone = squad is null;
        return squad;
    }

    /// <summary>
    /// The save's <c>slaver</c> handle: a free slave drops it, and so does one whose owner is gone; once the owner is in the world it is adopted and
    /// the handle is spent, as it is when the slave already has its master and the owner is not in the world.
    /// </summary>
    static void RestoreSlaver(World world, int i, CharacterCold cold, Saving.SavedCharacterLink link, ref Dictionary<(int C, int I), int>? bySave)
    {
        var table = world.Characters;
        if (cold.SlaveState == 0)
        {
            link.DropSlaver();
            return;
        }

        bySave ??= SavedSlots(table);
        if (!bySave.TryGetValue((link.Slaver.C, link.Slaver.I), out int owner))
        {
            // A slave whose listed master is in the world already obeys it: it does not wait for an owner character missing from it.
            if (OwnerGone(world, link.Slaver)) link.DropSlaver();
            else if (cold.SlaveMaster >= 0) link.Slaver = Data.Save.Hand.Null;

            return;
        }

        if (owner == i) return;

        link.Slaver = Data.Save.Hand.Null;
        Adopt(table, cold, owner);
    }

    /// <summary>
    /// The Obedient Slave job's saved owner handle: once that character is in the world the job names it and the slave adopts it; the job of an owner
    /// that is gone forgets the handle.
    /// </summary>
    static void RestoreJobOwner(World world, int i, CharacterCold cold, int k, ref Dictionary<(int C, int I), int>? bySave)
    {
        var table = world.Characters;
        var job = cold.Jobs[k];
        bySave ??= SavedSlots(table);
        if (!bySave.TryGetValue((job.Saved.C, job.Saved.I), out int owner))
        {
            if (OwnerGone(world, job.Saved)) cold.Jobs[k] = job with { Saved = Data.Save.Hand.Null };
            return;
        }

        if (owner == i) return;

        cold.Jobs[k] = job with { Character = table.IdOf(owner) };
        Adopt(table, cold, owner);
    }

    /// <summary>
    /// Whether a saved owner handle that names no character in the world can never resolve: its platoon (the handle's container and serial) is no
    /// platoon of the world, as when the owner's squad was wiped out before the save. The original then finds neither the character nor its platoon
    /// and, the handle naming no registered object, the slave escapes (docs/game/carry-loot.md "A slave far from its owner escapes"; #1073).
    /// </summary>
    static bool OwnerGone(World world, Data.Save.Hand owner)
    {
        if (world.Saved is not { } saved) return false;

        return saved.PlatoonOf(world, owner) is null;
    }

    /// <summary>
    /// A slave whose Meitou save lost its owner (<see cref="Saving.SavedCharacterLink.SlaverLost"/>) takes as its master the nearest squad in the
    /// world of its owner faction whose template lists the slave's squad template under <c>slaves</c>: the squad the factory made it for
    /// (<see cref="Population.PopulationSystem"/>'s slaves). Engine choice, for saves written before the owner was. One no longer a slave stops
    /// looking. So does one of a squad no template lists (<see cref="MadeAsSlaves"/>: a captured player character), which no squad could ever claim:
    /// it has no owner, so it escapes as in the original (#3535). A player's or clan's slave keeps its owner faction and waits.
    /// </summary>
    void RestoreLostSlaver(World world, int i, CharacterCold cold, Saving.SavedCharacterLink link)
    {
        if (cold.SlaveState != 1 || cold.SlaveMaster >= 0)
        {
            link.SlaverLost = false;
            return;
        }

        if (world.Squads.Find(cold.SquadId) is not { } own) return;

        if (!MadeAsSlaves(own.TemplateId) && !data.IsPlayerFaction(world, cold.SlaveOwner))
        {
            link.SlaverLost = false;
            return;
        }

        if (MasterFor(world, i, cold.SlaveOwner, own.TemplateId) is not { } master) return;

        cold.SlaveMaster = master.Id;
        link.SlaverLost = false;
    }

    /// <summary>
    /// Whether any squad template of the data lists <paramref name="template"/> under <c>slaves</c>: its members are made as another squad's slaves.
    /// </summary>
    bool MadeAsSlaves(string template) => _madeAsSlaves.Value.Contains(template);

    /// <summary>
    /// The squad of <paramref name="faction"/> with a living leader nearest to slot <paramref name="i"/> whose template's <c>slaves</c> name
    /// <paramref name="slaveTemplate"/>; null when there is none.
    /// </summary>
    Squad? MasterFor(World world, int i, int faction, string slaveTemplate)
    {
        var table = world.Characters;
        var at = table.Next[i].Position;
        Squad? best = null;
        float bestDistance = float.MaxValue;
        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != faction || !table.TryResolveNext(squad.Leader, out int leader)) continue;
            if (!SlavesOf(squad.TemplateId).Any(l => l.Id == slaveTemplate)) continue;

            float distance = Vector3.DistanceSquared(at, table.Next[leader].Position);
            if (distance >= bestDistance) continue;
            best = squad;
            bestDistance = distance;
        }

        return best;
    }

    /// <summary>
    /// A squad template's <c>slaves</c> list (empty for a record that is not a squad template).
    /// </summary>
    IReadOnlyList<RecordLink> SlavesOf(string templateId)
    {
        if (_slavesOf.TryGetValue(templateId, out var known)) return known;

        var slaves = data.Db.Find(templateId) is { } r && SquadFactory.IsTemplate(r) ? SquadTemplate.From(r).Slaves : [];
        _slavesOf[templateId] = slaves;
        return slaves;
    }

    /// <summary>
    /// The slot of every character in the world loaded from the save, by its handle's container and slot.
    /// </summary>
    static Dictionary<(int C, int I), int> SavedSlots(CharacterTable table)
    {
        var slots = new Dictionary<(int C, int I), int>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (table.Next[s].Alive && table.Cold(s)?.Save is { } saved)
                slots[(saved.Source.Handle.C, saved.Source.Handle.I)] = s;
        }

        return slots;
    }

    /// <summary>
    /// Makes the saved owner in slot <paramref name="owner"/> the slave's owner: the owner's faction and squad where the slave has none, and the
    /// owner itself as its owner character (<see cref="CharacterCold.SlaveOwnerCharacter"/>, the original's handle) when it is a member of the squad
    /// the slave obeys.
    /// </summary>
    static void Adopt(CharacterTable table, CharacterCold slave, int owner)
    {
        var oc = table.Cold(owner)!;
        if (slave.SlaveOwner < 0) slave.SlaveOwner = oc.Faction;
        if (slave.SlaveMaster < 0 && oc.SquadId >= 0) slave.SlaveMaster = oc.SquadId;
        if (slave.SlaveMaster >= 0 && oc.SquadId == slave.SlaveMaster) slave.SlaveOwnerCharacter = table.IdOf(owner);
    }
}