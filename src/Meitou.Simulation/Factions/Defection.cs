using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A code mod moves NPCs to another NPC faction (engine API, not in the original; docs/modding.md, the population calls): one character into a
/// squad of that faction (<see cref="Defect"/>, the faction change the original's dismissal makes, <see cref="SquadManagement"/>), or a whole
/// loaded squad with its platoon (<see cref="DefectSquad"/>), which keeps its home, shop, purse, town and AI packages. They stay NPCs run by the
/// AI. Serial phases only.
/// </summary>
public static class Defection
{
    #region One character

    /// <summary>
    /// The living NPC <paramref name="character"/> leaves its squad for faction <paramref name="faction"/>: into its squad
    /// <paramref name="squadId"/>, else (-1) a new squad of its own made from its old squad's template, at its place, with its old squad's home
    /// radius. As the original's dismissal changes a faction (<c>FUN_14048fa30</c>): its duties released, its jobs, pending crimes and AI dropped,
    /// its order queue's front planned again; its road preference the new faction's; its uniform marks cleared. False, changing nothing, during the
    /// parallel phase, for a target that is no NPC faction (the player's, or none) or the character's own, a character that is the player's, dead,
    /// caged or a slave, an animal without <paramref name="squadId"/>, and a squad that is not a living NPC squad of <paramref name="faction"/> made
    /// in this session (a save's platoon writes only its saved members).
    /// </summary>
    public static bool Defect(World world, PopulationData data, CharacterId character, int faction, int squadId = -1)
    {
        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel || !IsNpcFaction(world, data, faction)) return false;
        if (!table.TryResolveNext(character, out int slot) || table.Cold(slot) is not { } cold || !CanDefect(cold, faction)) return false;
        if (squadId < 0 && SquadRegistry.IsAnimal(cold)) return false;

        var squad = squadId >= 0 ? JoinableSquad(world, squadId, faction) : null;
        if (squadId >= 0 && squad is null) return false;

        var old = world.Squads.Find(cold.SquadId);

        Release(world, slot, cold);
        DialogueSystem.Leave(world, character, cold);
        squad ??= NewSquad(world, old, table.Next[slot].Position, faction);
        Join(world, data, slot, cold, squad, faction);

        return true;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> may defect to <paramref name="faction"/>: an NPC alive, free (not caged, not a slave) and of another faction.
    /// </summary>
    static bool CanDefect(CharacterCold cold, int faction) =>
        cold is { IsPlayer: false, DiedTick: < 0, IsImprisoned: false, SlaveState: 0 } && cold.Faction != faction;

    /// <summary>
    /// The squad <paramref name="squadId"/> when a defector may join it: a living NPC squad of <paramref name="faction"/> with no save's platoon
    /// behind it; else null.
    /// </summary>
    static Squad? JoinableSquad(World world, int squadId, int faction)
    {
        if (world.Squads.Find(squadId) is not { Dead: false } squad || squad.Faction != faction) return null;
        if (squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId) is { Saved: not null }) return null;

        return squad;
    }

    /// <summary>
    /// The defector's own new squad (as dialogue's separation makes one, <c>DialogueSystem.Separate</c>): its old squad's template and home radius
    /// (the dismissal's when it had none), no town, its home where it stands.
    /// </summary>
    static Squad NewSquad(World world, Squad? old, Vector3 at, int faction)
    {
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = old?.TemplateId ?? SquadManagement.DismissTemplate,
            Name = old?.Name ?? "",
            Faction = faction,
            Position = at,
            HomeCentre = new(at.X, at.Z),
            HomeRadius = old?.HomeRadius ?? 100,
            SpawnSize = 1,
        };
        world.Squads.Add(squad);

        return squad;
    }

    /// <summary>
    /// Lets the character go of what its old faction gave it: its duties, its order queue's plan, its pending crimes and its flight.
    /// </summary>
    static void Release(World world, int slot, CharacterCold cold)
    {
        // The faction change empties its goal lists (Character slot 20 FUN_1405cbac0 -> FUN_14050a9d0), so the duties those goals stand for go.
        world.ReleaseDuties(slot);
        Player.PlayerOrders.Interrupt(cold);
        CrimeSystem.DropPending(world, slot, cold);
        cold.Fleeing = false;
    }

    /// <summary>
    /// The character joins <paramref name="squad"/> of <paramref name="faction"/>: leading it when it has no leader, its kit no longer a uniform,
    /// written as a new member of its squad at the next save, standing to plan anew.
    /// </summary>
    static void Join(World world, PopulationData data, int slot, CharacterCold cold, Squad squad, int faction)
    {
        var table = world.Characters;
        var id = table.IdOf(slot);

        cold.Faction = faction;
        world.GroundItems.OwnerMoved(cold);
        cold.RoadPreference = data.RoadPreferenceOf(faction);
        cold.SquadId = squad.Id;
        cold.Role = (int)(squad.Leader.IsNone ? SquadRole.Leader : SquadRole.Squad1);
        cold.Ai = null;
        cold.Jobs.Clear();
        cold.Save = null;

        if (cold.Inventory is { } kit)
        {
            foreach (var piece in kit.All()) piece.Uniform = "";
        }

        table.Next[slot].Mode = SpeedMode.Walk;
        TaskStart.Stand(table, slot);

        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;
    }

    #endregion

    #region A whole squad

    /// <summary>
    /// The loaded NPC squad <paramref name="squadId"/> and its platoon move to faction <paramref name="faction"/>, keeping their ids, members, home,
    /// town, purse, AI packages and squad memory, so a town's residents that change sides keep running it. Its shop trades on the new faction's
    /// terms. Each member of its old faction changes with it (its duties released, pending crimes and flight dropped, road preference the new
    /// faction's, its uniform marks the new faction's); its slaves and captives of other factions keep theirs, and those its old faction owned are
    /// the new one's. The buildings it lives in keep their owner. False, changing nothing, during the parallel phase, for a target that is no NPC
    /// faction or the squad's own, a squad of the player's, a dead one or one with no living member, and one whose platoon is not loaded, marches in
    /// a campaign, is declared dead, imprisoned or a nest's.
    /// </summary>
    public static bool DefectSquad(World world, PopulationData data, int squadId, int faction)
    {
        if (world.Characters.Phase == TablePhase.Parallel || !IsNpcFaction(world, data, faction)) return false;
        if (world.Squads.Find(squadId) is not { Dead: false } squad) return false;
        if (squad.Faction == faction || world.Players.IsPlayed(squad.Faction)) return false;
        if (!HasLivingMember(world.Characters, squad)) return false;

        var platoon = squad.PlatoonId >= 0 ? world.Platoons.Find(squad.PlatoonId) : null;
        if (squad.PlatoonId >= 0 && !Movable(platoon)) return false;

        int old = squad.Faction;

        world.Squads.SetFaction(squad, faction);
        platoon?.SetFaction(faction);
        squad.Shop?.SetTerms(squad.Shop.Terms with { Faction = faction });
        foreach (var member in squad.Members) Turn(world, data, member, old, faction);

        return true;
    }

    /// <summary>
    /// Whether <paramref name="squad"/> has at least one living member in the current tick's state (including one spawned earlier this tick before
    /// <see cref="CharacterTable.EndTick"/>, such as during <see cref="Population.IPlatoonObserver.PlatoonChanged"/>).
    /// </summary>
    static bool HasLivingMember(CharacterTable table, Squad squad)
    {
        foreach (var member in squad.Members)
        {
            if (table.TryResolveNext(member, out int slot) && table.Cold(slot) is { DiedTick: < 0, Medical: not { Dead: true } })
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a loaded squad's platoon may change faction: loaded, in no campaign (its war manager holds it), not declared dead, not imprisoned and
    /// not a save's wild one (it counts against its wild site) unless a code mod drafted it.
    /// </summary>
    static bool Movable(Platoon? platoon) =>
        platoon is { State: PlatoonState.Loaded, Campaign: null, Dead: false, Captive: false } && (!platoon.Wild || platoon.ModDrafted);

    /// <summary>
    /// One member of a squad moving from <paramref name="old"/> to <paramref name="faction"/>: one of the old faction changes with it, keeping its
    /// jobs and AI; one the old faction owns as a slave becomes the new one's.
    /// </summary>
    static void Turn(World world, PopulationData data, CharacterId member, int old, int faction)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(member, out int slot) || table.Cold(slot) is not { } cold) return;
        if (cold.SlaveOwner == old) cold.SlaveOwner = faction;
        if (cold.Faction != old) return;

        Release(world, slot, cold);

        cold.Faction = faction;
        world.GroundItems.OwnerMoved(cold);
        cold.RoadPreference = data.RoadPreferenceOf(faction);
        if (cold.Inventory is not { } kit) return;

        string from = data.FactionRecord(old).Id;
        string to = data.FactionRecord(faction).Id;

        foreach (var piece in kit.All())
        {
            if (piece.Uniform == from) piece.Uniform = to;
        }
    }

    #endregion

    #region Unloaded platoon

    /// <summary>
    /// Moves an unloaded NPC platoon <paramref name="platoonId"/> to NPC faction <paramref name="faction"/>, keeping its id, members, home, town,
    /// purse, shop, AI packages and squad memory (engine API, docs/modding.md "World hooks"). Updates stored or saved members of the old faction
    /// (road preference, uniform marks, saved <c>owner faction ID</c> and slaves owned by the old faction) and the shop's terms. False, changing
    /// nothing, during the parallel phase, for a target that is no NPC faction or the platoon's own, a player platoon, a platoon not unloaded, in a
    /// campaign, declared dead, imprisoned, a non-drafted wild platoon, or one with no living member. Serial phases only.
    /// </summary>
    public static bool DefectPlatoon(World world, PopulationData data, int platoonId, int faction)
    {
        if (world.Characters.Phase == TablePhase.Parallel || !IsNpcFaction(world, data, faction)) return false;
        if (world.Platoons.Find(platoonId) is not { State: PlatoonState.Unloaded, Campaign: null, Dead: false, Captive: false } p) return false;
        if (p.Faction == faction || (p.Faction >= 0 && data.IsPlayerFaction(world, p.Faction))) return false;
        if (p.Wild && !p.ModDrafted) return false;
        if (!HasLivingUnloaded(p)) return false;

        int old = p.Faction;
        string fromId = old >= 0 && old < data.Factions.Count ? data.FactionRecord(old).Id : "";
        var toRecord = data.FactionRecord(faction);
        string toId = toRecord.Id;
        float road = data.RoadPreferenceOf(faction);

        p.SetFaction(faction);
        if (p.Stored is { } stored)
        {
            stored.Shop?.SetTerms(stored.Shop.Terms with { Faction = faction });
            foreach (var m in stored.Members) TurnDetached(m.Cold, old, faction, fromId, toId, road);
        }

        if (p.Saved is { } saved)
        {
            saved.Shop?.SetTerms(saved.Shop.Terms with { Faction = faction });
            string origFrom = saved.UnloadedDefection?.FromId ?? fromId;
            saved.UnloadedDefection = (origFrom, toId, toRecord.Name);
            foreach (var m in saved.Members)
            {
                if (m.Gone || m.IsDead) continue;
                if (m.Cold is { } cold) TurnDetached(cold, old, faction, fromId, toId, road);
            }
        }

        return true;
    }

    /// <summary>
    /// Whether an unloaded platoon has at least one living member (or a positive planned size when unmade or never made).
    /// </summary>
    static bool HasLivingUnloaded(Platoon p) =>
        p.Unmade ? p.Size > 0
        : p.Stored is { } stored ? stored.Members.Count > 0
        : p.Saved is { } saved ? saved.Members.Any(m => !m.Gone && !m.IsDead)
        : p.Size > 0;

    /// <summary>
    /// Updates one detached unloaded member moving from faction <paramref name="old"/> to <paramref name="faction"/>. When <paramref name="old"/> is
    /// negative, any faction moves to <paramref name="faction"/>; otherwise only members of <paramref name="old"/> change faction and uniforms.
    /// </summary>
    internal static void TurnDetached(CharacterCold cold, int old, int faction, string fromId, string toId, float road)
    {
        if (old >= 0 && cold.SlaveOwner == old) cold.SlaveOwner = faction;
        if (old >= 0 && cold.Faction != old) return;

        cold.Faction = faction;
        cold.RoadPreference = road;
        if (cold.Inventory is not { } kit || fromId.Length == 0) return;

        foreach (var piece in kit.All())
        {
            if (piece.Uniform == fromId) piece.Uniform = toId;
        }
    }

    #endregion

    /// <summary>
    /// Whether <paramref name="faction"/> is one of the data's factions and no human faction's.
    /// </summary>
    static bool IsNpcFaction(World world, PopulationData data, int faction) =>
        faction >= 0 && faction < data.Factions.Count && !world.Players.IsPlayed(faction) && faction != data.PlayerFaction;
}
