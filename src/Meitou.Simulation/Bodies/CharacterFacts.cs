using Meitou.Data.Gameplay;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// One member per predicate of the original, named after it and citing the original function, so that a fact the simulation and the UI both need has
/// one definition. Merge by original function, not by English word: "down" is three different originals (<see cref="Down"/>,
/// <see cref="TargetDown"/>, and the capture finders' KO / crawling sense tags, <c>CaptiveSystem</c>). Pure reads; callable from any phase that may
/// read the character. docs/simulation.md "Shared predicates".
/// </summary>
public static class CharacterFacts
{
    /// <summary>
    /// Posture 0 (vfunc <c>0x368</c>, <b>Verified</b> in <c>FUN_14028eca0</c> and <c>FUN_1409c70f0</c>): not knocked out or dead, not staying low,
    /// crawling or playing dead.
    /// </summary>
    public static bool PostureZero(CharacterCold cold) =>
        cold.Medical is not ({ Incapacitated: true } or { StayingLow: true } or { Crawling: true } or { PlayingDead: true });

    /// <summary>
    /// State 118 TARGET_IS_UNARMED (<c>FUN_1405a2290</c>, <b>Verified</b>): the target holds no weapon in hand (vfunc <c>0x3c0</c>) and every
    /// inventory section of category 0 (the weapon sections, <c>hip</c> and <c>back</c>) is empty, locked items included.
    /// </summary>
    public static bool TargetUnarmed(CharacterCold target) =>
        target.DrawnWeapon == WeaponKinds.None && (target.Inventory is not { } inv || !inv.Items.Exists(i => i.Section is "hip" or "back"));

    /// <summary>
    /// State 26 IS_CROUCHING_OR_LYING (<c>FUN_140599e90</c>, <b>Verified</b>), read by the planner and by the slave delivery: false when crippled (a
    /// crawler; an incapacitated one stands in for it), else true staying low (posture 1), playing dead (3) or in a bed. A knocked-out character is
    /// posture 4 and does not count.
    /// </summary>
    public static bool CrouchingOrLying(CharacterCold cold) =>
        cold.Medical is { Crawling: false, Incapacitated: false } m && (m.StayingLow || m.PlayingDead || cold.InSomething == Locks.HeldState.Bed);

    /// <summary>
    /// <c>Character</c> slot 106 (vfunc <c>0x350</c>, <c>FUN_140791d50</c>, <b>Verified</b>), the "Kidnapped" status and the witnesses' innocent
    /// victim: the kidnap victim flag (<see cref="CharacterCold.KidnapVictim"/>) while the character is carried, is no slave, has no bounty and is
    /// not of NPC class 8 (Bandit).
    /// </summary>
    public static bool Kidnapped(CharacterCold cold) =>
        cold.KidnapVictim && !cold.CarriedBy.IsNone && cold.SlaveState == 0 && cold.Bounties is not { Any: true }
        && cold.NpcClass != FundamentalType.Bandit;

    /// <summary>
    /// <c>Character::isDiplomaticStatus(factorInBiome)</c> (<c>FUN_140796240</c>, <b>Verified</b> by disassembly): NPC class 5 Diplomat and, with
    /// <paramref name="factorInBiome"/>, standing in a biome group of its own faction's <c>biomes</c>
    /// (<see cref="Population.PopulationData.InHomeBiome"/>). The war manager lookup of its platoon it also makes is discarded.
    /// </summary>
    public static bool DiplomaticStatus(CharacterCold cold, System.Numerics.Vector3 at, Population.PopulationData? data, bool factorInBiome) =>
        cold.NpcClass == FundamentalType.Diplomat && (!factorInBiome || data?.InHomeBiome(cold.Faction, at) == true);

    /// <summary>
    /// The campaign its faction's war manager holds the character's platoon in (<c>FUN_1409c4b90</c>, <b>Verified</b> by disassembly: none without a
    /// platoon), in any phase.
    /// </summary>
    public static Population.CampaignInstance? Campaign(World world, CharacterCold cold) =>
        cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { PlatoonId: >= 0 } squad ? world.Platoons.Find(squad.PlatoonId)?.Campaign : null;

    /// <summary>
    /// The character's <see cref="Campaign"/> is still in phase 0, marching to its target (the record's <c>+0xc0</c>). Read by the attack-on-sight
    /// finder and the leave-alone test.
    /// </summary>
    public static bool MarchingToCampaign(World world, CharacterCold cold) => Campaign(world, cold) is { Phase: 0 };

    /// <summary>
    /// The character's platoon is a <c>UniquePlatoon</c> (<c>Platoon</c> vfunc <c>0xb0</c> returns the platoon itself only for that class,
    /// <c>FUN_1409b0680</c>, the base <c>FUN_1407f22f0</c> 0; <b>Verified</b>): one made from an UNIQUE_SQUAD_TEMPLATE, or a saved PLATOON with
    /// <c>special</c> (<c>FUN_14057c6f0</c>). Engine reading: a character with no squad is in no such platoon (the original asks its faction's
    /// default platoon, <c>FUN_1406b9c60</c>).
    /// </summary>
    public static bool UniquePlatoon(World world, Meitou.Data.GameDatabase? db, CharacterCold cold)
    {
        if (cold.SquadId < 0 || world.Squads.Find(cold.SquadId) is not { } squad) return false;
        if (db?.Find(squad.TemplateId) is { Type: Meitou.Data.Fcs.FcsRecordType.UniqueSquadTemplate }) return true;

        return world.Platoons.Find(squad.PlatoonId)?.Saved?.Source.Record.Bools.GetValueOrDefault("special") == true;
    }

    /// <summary>
    /// <c>Character</c> slot 6 <c>isDown</c> (vfunc 0x30, <c>FUN_1405c9e10</c>, <b>Verified</b>): dead or out cold, playing dead (which is
    /// unconscious to everyone), ragdolled or carried. A crawler is not down. A ragdoll is only ever whole for an incapacitated character, so
    /// <see cref="Ragdolls.RagdollSystem.IsRagdoll"/> adds nothing the first test lacks, and is kept for the original's reading.
    /// </summary>
    public static bool Down(CharacterCold cold) =>
        cold.Medical is { Incapacitated: true } or { PlayingDead: true } || !cold.CarriedBy.IsNone || Ragdolls.RagdollSystem.IsRagdoll(cold);

    /// <summary>
    /// The step of the arrival reach on a character (<c>DAT_141e3c5d0</c> 7.0, <b>Verified</b>, <c>AI::isWithinChoppingRange</c>), see
    /// <see cref="ReachTo"/>.
    /// </summary>
    internal const float ReachStep = 7;

    /// <summary>
    /// The flat reach of <c>AI::isWithinChoppingRange</c> to a character target (<c>FUN_14059c6d0</c>, <b>Verified</b>,
    /// docs/game/buildings-production.md "Work distance"): its radius (<see cref="CombatSteering.Radius"/>) + <see cref="ReachStep"/> x 3, x 2 for one <see cref="Down"/> (ragdolled or
    /// carried, <c>FUN_1407d1440</c>), doubled when the one reaching it is not moving (<paramref name="stopped"/>).
    /// </summary>
    internal static float ReachTo(CharacterCold target, bool stopped)
    {
        float stride = (Down(target) ? ReachStep * 2 : ReachStep * 3) * (stopped ? 2 : 1);

        return CombatSteering.Radius(target) + stride;
    }

    /// <summary>
    /// <c>isTargetDown</c> (state 7, <c>FUN_14099a5a0</c>, <b>Verified</b>): gone, carried, unconscious or dead, in a bed or cage, or crawling or
    /// playing dead (posture 2 or more; staying low is up).
    /// </summary>
    public static bool TargetDown(CharacterCold? c) =>
        c is null || !c.CarriedBy.IsNone || c.Medical is { Incapacitated: true } or { Crawling: true } or { PlayingDead: true }
            || c.InSomething != Locks.HeldState.None;

    /// <summary>
    /// Set Free's precondition 125 TARGET_IS_CONSCIOUS (<c>FUN_14099a480</c>, <b>Verified</b>; no row provides it): not dead, unconscious or carried.
    /// A ragdolled prisoner also fails in the original (not modelled apart from the knock-out).
    /// </summary>
    public static bool Conscious(CharacterCold c) => c.Medical is not { Incapacitated: true } && c.CarriedBy.IsNone;

    /// <summary>
    /// Awake: not dead or unconscious (a body that can be fought or traded with, whether carried or not).
    /// </summary>
    public static bool Standing(CharacterCold c) => c.Medical is not { Incapacitated: true };

    /// <summary>
    /// Plans with the animal repertoire (<see cref="Repertoire.Animal"/>, <see cref="SquadRegistry.IsAnimal"/>).
    /// </summary>
    public static bool Animal(CharacterCold c) => SquadRegistry.IsAnimal(c);

    /// <summary>
    /// The faction is hostile to the player's (<c>Relations.IsHostile</c>; another faction counts as hostile when the world has no relation table or
    /// the faction is unknown), or the character <paramref name="fightsPlayer"/>: a neutral squad robbing the player's characters is an enemy. Engine
    /// reading of the original's enemy test (docs/game/ui-input.md "Context menu verbs").
    /// </summary>
    public static bool HostileToPlayer(FactionRelations? relations, int player, int faction, bool fightsPlayer) =>
        fightsPlayer || relations is null || player < 0 || !relations.Knows(faction) || relations.IsHostile(player, faction);

    /// <summary>
    /// The one place the interface's Hostile is answered (<c>FUN_14079cbe0</c>, <b>Verified</b> by decompile, docs/game/ui-input.md "Quick right
    /// click on a character"; the published <c>CharacterSnapshot.HostileToPlayer</c>): never the player's faction; else the faction part
    /// (<see cref="HostileToPlayer(FactionRelations?, int, int, bool)"/>), the character's squad holds <see cref="MemoryTag.TempEnemy"/> on a member
    /// of the player's faction (<see cref="SquadMemory.HasTempEnemyOfFaction"/>), or the character in <paramref name="i"/> senses one of the
    /// player's characters, not tagged ally, neutral or knocked out, that it regards as an enemy (<see cref="RegardsEnemy(World, SquadMemory?,
    /// FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>, disguise flag set). Never test the faction part alone for "hostile to
    /// the player". Cost: the faction part, a <see cref="SquadMemory.HasTempEnemyOfFaction"/> check (fast-path false when the squad holds no
    /// <see cref="MemoryTag.TempEnemy"/> tag), then one walk of the character's sense list asking only its entries of the player's faction. The
    /// player is <paramref name="player"/>, the human faction asked about.
    /// </summary>
    public static bool HostileToPlayer(
        World world, int player, SquadMemory? memory, FactionRelations? relations, SenseBlock? senses, int i, CharacterCold cold, bool fightsPlayer)
    {
        if (cold.Faction == player) return false;
        if (HostileToPlayer(relations, player, cold.Faction, fightsPlayer)) return true;
        if (memory is not null && cold.SquadId >= 0 && memory.HasTempEnemyOfFaction(world, cold.SquadId, player)) return true;

        return SensesPlayerEnemy(world, player, memory, relations, senses, i, cold);
    }

    /// <summary>
    /// <see cref="HostileToPlayer(World, int, SquadMemory?, FactionRelations?, SenseBlock?, int, CharacterCold, bool)"/> for the first seat's
    /// faction, kept for built mods.
    /// </summary>
    public static bool HostileToPlayer(
        World world, SquadMemory? memory, FactionRelations? relations, SenseBlock? senses, int i, CharacterCold cold, bool fightsPlayer) =>
        HostileToPlayer(world, world.Player.Faction, memory, relations, senses, i, cold, fightsPlayer);

    /// <summary>
    /// The senses step of <see cref="HostileToPlayer(World, int, SquadMemory?, FactionRelations?, SenseBlock?, int, CharacterCold, bool)"/>.
    /// </summary>
    static bool SensesPlayerEnemy(
        World world, int player, SquadMemory? memory, FactionRelations? relations, SenseBlock? senses, int i, CharacterCold cold)
    {
        if (player < 0 || senses is null) return false;

        foreach (var e in senses.EntryList)
        {
            if (PossibleEnemy(world, e) is not { } tc || tc.Faction != player) continue;
            if (RegardsEnemy(world, memory, relations, i, cold, e.Target, tc, disguise: true)) return true;
        }

        return false;
    }

    /// <summary>
    /// The factions of the possible enemies among <paramref name="senses"/>, one or more times each: every faction
    /// <see cref="SensesPlayerEnemy"/> can be true for is among them.
    /// </summary>
    internal static IEnumerable<int> SensedFactions(World world, SenseBlock? senses)
    {
        if (senses is null) yield break;

        foreach (var e in senses.EntryList)
        {
            if (PossibleEnemy(world, e) is { } sensed) yield return sensed.Faction;
        }
    }

    /// <summary>
    /// The character of a sense entry that is not tagged ally, neutral or knocked out; null for one that is or whose slot holds another.
    /// </summary>
    static CharacterCold? PossibleEnemy(World world, in SenseEntry e)
    {
        if ((e.Tags & (SenseTag.Ally | SenseTag.Neutral | SenseTag.Ko)) != 0) return null;

        var table = world.Characters;
        if ((uint)e.Target >= (uint)table.HighWater || table.Previous[e.Target].Generation != e.Generation) return null;

        return table.Cold(e.Target);
    }

    /// <summary>
    /// The "getting up" byte (<c>Character</c> <c>+0x278</c>): set while the character rises from a knock-down
    /// (<see cref="CharacterCold.GettingUpUntil"/>).
    /// </summary>
    public static bool GettingUp(CharacterCold cold, long tick) => cold.GettingUpUntil > tick;

    /// <summary>
    /// Whether a waking character stands through the get-up clip: not one carried, and not one waking in a bed (it lies on; <c>AnimationSystem</c>
    /// plays no clip, so nothing holds it).
    /// </summary>
    public static bool PlaysGetUp(CharacterCold cold) => cold.CarriedBy.IsNone && cold.InSomething != Locks.HeldState.Bed;

    /// <summary>
    /// <c>Character::isInCombatMode(melee, ranged)</c> (<c>FUN_140436610</c>, <see cref="CombatSystem.IsInCombatMode"/>).
    /// </summary>
    internal static bool InCombatMode(CombatSystem combat, CharacterTable table, CharacterId id, CharacterCold cold, bool melee, bool ranged) =>
        combat.IsInCombatMode(table, id, cold, melee, ranged);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> is actively engaged in melee or ranged combat: in a fight
    /// (<see cref="CharacterCold.InCombat"/>), on an attack task, or in combat mode (<see cref="CombatSystem.IsInCombatMode"/>).
    /// </summary>
    internal static bool InCombat(World world, CombatSystem? combat, CharacterId id, int slot, CharacterCold cold) =>
        cold.InCombat
        || world.Characters.Next[slot].Task == (byte)CharacterTask.Attack
        || (combat is not null && combat.IsInCombatMode(world.Characters, id, cold, melee: true, ranged: true));

    /// <summary>
    /// <c>Character::isStealthMode</c> (<c>FUN_1405c9750</c>, <b>Verified</b> disassembly: it calls <c>isInCombatMode(1, 1)</c> first): the Sneak
    /// order, and not in combat mode, melee or ranged.
    /// </summary>
    internal static bool StealthMode(World world, int slot, CharacterCold cold)
    {
        if ((cold.Orders & Player.CharacterOrders.Sneak) == 0) return false;

        var table = world.Characters;
        return world.SystemOf<CombatSystem>() is not { } combat || !combat.IsInCombatMode(table, table.IdOf(slot), cold, melee: true, ranged: true);
    }

    /// <summary>
    /// Slot 126, "A regards B as friendly" (<c>FUN_1407923d0</c>, <see cref="DialogueSystem.RegardsFriendly(World, int, int)"/>), by slot.
    /// </summary>
    internal static bool RegardsFriendly(DialogueSystem dialogue, World world, int a, int b) => dialogue.RegardsFriendly(world, a, b);

    /// <summary>
    /// For a question with no character on the asking side (a shot whose shooter is gone, a cage's faction): whether faction <paramref name="mine"/>
    /// takes <paramref name="theirs"/> for an enemy, hostile and not coexisting in either direction (<see cref="AggroSystem.IsEnemy"/>, engine
    /// choice), another faction when the world has no relation table. With a character on the asking side, ask
    /// <see cref="RegardsEnemy(World, SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/> instead.
    /// </summary>
    public static bool RegardsEnemy(FactionRelations? relations, int mine, int theirs) =>
        relations is not null ? AggroSystem.IsEnemy(relations, mine, theirs) : mine != theirs;

    /// <summary>
    /// The one way to ask whether character A regards character B as an enemy, the original's Character slot 125 (<c>FUN_14079c950</c>,
    /// <b>Verified</b>, docs/game/perception.md "Slot 125" and docs/game/combat.md "Enemy test"); never write a part of it out by hand. In order:
    /// never one of A's own faction; across squads the squad memory decides when it can (<see cref="SquadMemoryEnemy"/>); then the faction part
    /// (<see cref="FactionPartEnemy"/>). <paramref name="disguise"/> is the original's third argument: almost every caller passes it set, so a
    /// working uniform stands in for B's faction. A world with no relation table takes any other faction for an enemy. Cost: a few field reads
    /// and, for a slave or a squad occupying a town, one squad or population lookup; no allocation.
    /// </summary>
    public static bool RegardsEnemy(
        World world, SquadMemory? memory, FactionRelations? relations, int a, CharacterCold ac, int b, CharacterCold bc, bool disguise)
    {
        if (ac.Faction == bc.Faction) return false;
        if (SquadMemoryEnemy(world, memory, a, ac, b, bc) is { } tagged) return tagged;
        if (relations is null) return true;

        return FactionPartEnemy(world, memory, relations, ac, b, bc, disguise);
    }

    /// <summary>
    /// <see cref="RegardsEnemy(World, SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/> with the disguise counted,
    /// as the original's callers almost all ask it (kept for built mods).
    /// </summary>
    public static bool RegardsEnemy(
        World world, SquadMemory? memory, FactionRelations? relations, int a, CharacterCold ac, int b, CharacterCold bc) =>
        RegardsEnemy(world, memory, relations, a, ac, b, bc, disguise: true);

    /// <summary>
    /// Slot 125 after its squad memory test (<c>FUN_14079c950</c>, <b>Verified</b>): with <paramref name="disguise"/> and a working disguise
    /// (<see cref="Crime.ArrestSystem.SeenFaction"/>) the uniform's faction stands in for B's and the slave test is skipped; else a slave B (state
    /// 1) is an enemy only when A's faction is hostile to its owner's, which is never A's own. A slave A whose master squad resolves spares its
    /// master's faction. B of the faction whose town A's squad occupies is an enemy (<see cref="OccupiedTownFaction"/>). An obedient player slave
    /// spares whom its master regards as friendly (<c>FUN_1408569a0</c>). A freed A takes nobody for an enemy, and a freed B only an A of a faction
    /// that is not real or whose default relation is below <see cref="AggroSystem.FreedHostility"/>. Then A's faction is hostile to the faction B
    /// passes for (relation -30 or less, <c>FUN_1406b25d0</c>); the original reads no coexistence here (the attack finders drop coexisting
    /// factions afterwards).
    /// </summary>
    static bool FactionPartEnemy(
        World world, SquadMemory? memory, FactionRelations relations, CharacterCold ac, int b, CharacterCold bc, bool disguise)
    {
        if (!relations.Knows(ac.Faction)) return false;

        int seen = bc.Faction;
        if (disguise && Crime.ArrestSystem.WorkingDisguise(bc)) seen = bc.DisguiseFaction;
        else if (bc.SlaveState == 1 && !(bc.SlaveOwner != ac.Faction && FactionEnemy(relations, ac.Faction, bc.SlaveOwner))) return false;

        var master = ac is { SlaveState: 1, SlaveMaster: >= 0 } ? world.Squads.Find(ac.SlaveMaster) : null;
        if (master is not null && master.Faction == bc.Faction) return false;
        if (OccupiedTownFaction(world, ac) is >= 0 and var occupied && occupied == bc.Faction) return true;
        if (master is not null && ac.IsPlayer && Kidnap.ObedientSlave.HasJob(ac)
            && AggroSystem.MasterRegardsFriendly(world, relations, memory, master, world.Characters.IdOf(b), bc))
        {
            return false;
        }

        if (ac.Freed || bc.Freed && !(relations.FactionOf(ac.Faction) is { } own && (own.NotReal || own.DefaultRelation < AggroSystem.FreedHostility)))
            return false;

        return FactionEnemy(relations, ac.Faction, seen);
    }

    /// <summary>
    /// The original's faction enemy test, <c>FactionRelations::isEnemy</c> (<c>FUN_1406b26d0</c>, and <c>FUN_1406b25d0</c>, which decompiles the
    /// same, as slot 125's last step; <b>Verified</b>): <paramref name="theirs"/> is a known faction other than <paramref name="mine"/> and the
    /// relation from <paramref name="mine"/> to it is -30 or less; no coexistence. The lookerless systems' engine reading, with coexistence both
    /// ways, is <see cref="RegardsEnemy(FactionRelations?, int, int)"/>.
    /// </summary>
    public static bool FactionEnemy(FactionRelations relations, int mine, int theirs) =>
        relations.Knows(mine) && relations.Knows(theirs) && relations.IsHostile(mine, theirs);

    /// <summary>
    /// The one way to ask "A regards B as friendly" (Character slot 126, <c>FUN_1407923d0</c>, <b>Verified</b>): the same faction; never when A's
    /// squad holds TEMP_ENEMY on B (or, for a player-faction A, B's squad on A); always when B's squad holds TEMP_ALLY on a player-faction A, A's
    /// squad TEMP_ALLY on B, or A loves B (DC 52); else A's faction is allied to B's, with <paramref name="disguise"/> the faction B's working
    /// disguise passes for (the third argument, <c>FUN_1407c0520</c>, <see cref="Crime.ArrestSystem.SeenFaction"/>). The same-faction test reads
    /// the real factions. Never test <c>c.Faction == s.Faction || IsAlly</c> in place of this when a character's senses or dialogue ask whether
    /// another is an ally.
    /// </summary>
    public static bool RegardsFriendly(
        World world, SquadMemory? memory, FactionRelations? relations,
        CharacterId a, CharacterCold ac, CharacterId b, CharacterCold bc, bool disguise = false)
    {
        if (ac.Faction == bc.Faction) return true;

        // One memory lookup each way (A's squad on B, B's on A) for all the tag tests.
        if (memory is not null)
        {
            var (ab, abEntry) = memory.Read(world, ac.SquadId, b);
            if ((ab >> MemoryTag.TempEnemy & 1) != 0) return false;

            if (world.Players.IsHumanSide(ac))
            {
                var (ba, _) = memory.Read(world, bc.SquadId, a);
                if ((ba >> MemoryTag.TempEnemy & 1) != 0) return false;
                if ((ba >> MemoryTag.TempAlly & 1) != 0) return true;
            }

            if ((ab >> MemoryTag.TempAlly & 1) != 0 || (abEntry?.Long & MemoryTag.LoveMask) is > 0) return true;
        }

        if (relations is null) return false;

        int seen = disguise ? Crime.ArrestSystem.SeenFaction(bc) : bc.Faction;
        return relations.Knows(ac.Faction) && relations.Knows(seen) && relations.IsAlly(ac.Faction, seen);
    }

    /// <summary>
    /// The faction of the town <paramref name="cold"/>'s squad occupies (<c>FUN_1407956a0</c> then <c>FUN_140621390</c>, <b>Verified</b>: the
    /// Ownerships' occupied town <c>+0x80</c> when set, not its home and not of its own faction), -1 for none. Meitou's occupied town is the
    /// running occupation's destination (<see cref="OccupiedTown"/>).
    /// </summary>
    public static int OccupiedTownFaction(World world, CharacterCold cold)
    {
        if (cold.Ai?.Squad is not { } squad || OccupiedTown(squad) is not { IsNone: false } town) return -1;
        if (town.Nest == 0 && town.PlayerTown <= 0 && town.Site == squad.Town) return -1;
        if (world.SystemOf<Population.PopulationSystem>()?.Data is not { } data) return -1;

        int owner = town.Owner(world, data);
        return owner == squad.Faction ? -1 : owner;
    }

    /// <summary>
    /// The one way to read the town a squad's occupation holds (the original's Ownerships <c>+0x80</c>, which the occupation's start declares): its
    /// destination while its running package is an occupation (<see cref="PackageClass.OccupyTown"/>); <see cref="CampaignTown.None"/> otherwise.
    /// Never test <c>CurrentClass == OccupyTown</c> and read <c>Destination</c> by hand.
    /// </summary>
    public static CampaignTown OccupiedTown(Squad squad) =>
        squad.Ai is { CurrentClass: PackageClass.OccupyTown } board ? board.Destination : CampaignTown.None;

    /// <summary>
    /// The squad memory part of slot 125 (<c>FUN_14079c950</c> through <c>FUN_140678960</c> and <c>FUN_140678830</c>, <b>Verified</b>), for
    /// characters of different squads: an enemy when A's squad remembers B as a temporary enemy, or A is the player's and B's squad remembers A as one
    /// (the bandits that picked the fight, the people the player attacked); not one when A's squad remembers B as a temporary ally; null when the
    /// memory says neither and the factions decide.
    /// </summary>
    public static bool? SquadMemoryEnemy(World world, SquadMemory? memory, int a, CharacterCold ac, int b, CharacterCold bc)
    {
        if (memory is null || ac.SquadId == bc.SquadId) return null;

        var table = world.Characters;
        var aId = table.IdOf(a);
        var bId = table.IdOf(b);
        if (memory.AnyTempEnemy(ac.SquadId) && memory.HasShort(world, ac.SquadId, bId, MemoryTag.TempEnemy)) return true;
        if (world.Players.IsPlayed(ac.Faction) && memory.AnyTempEnemy(bc.SquadId) && memory.HasShort(world, bc.SquadId, aId, MemoryTag.TempEnemy))
            return true;

        if (ac.SquadId >= 0 && memory.HasShort(world, ac.SquadId, bId, MemoryTag.TempAlly)) return false;

        return null;
    }

    /// <summary>
    /// A fight is on in the squad: a member in combat or with an attack order (engine reading of the squad's "in combat" test).
    /// </summary>
    public static bool SquadFighting(CharacterTable table, Squad squad)
    {
        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int s) && (table.Cold(s)!.InCombat || table.Next[s].Task == (byte)CharacterTask.Attack)) return true;
        return false;
    }

    /// <summary>
    /// The character's senses (<c>SensoryData</c>, Character vfunc 0x68; docs/game/perception.md "Senses"), as of its last look
    /// (<see cref="AggroSystem"/>); null before its first look or in a world without the look.
    /// </summary>
    public static SenseBlock? Senses(World world, int slot) => world.SystemOf<AggroSystem>()?.SensesOf(slot);

    /// <summary>
    /// <c>FUN_140855960</c> with its flag clear (docs/game/ai-tasks.md "Combat goals"): <paramref name="looker"/> knows <paramref name="who"/>:
    /// itself, or an entry of its senses (a world without senses knows everyone).
    /// </summary>
    public static bool Knows(World world, int looker, CharacterId who) =>
        who.Slot == looker || Senses(world, looker) is not { } b || b.Knows(who) || world.SystemOf<AggroSystem>() is null;

    /// <summary>
    /// Whether <paramref name="target"/> is on the looker's sensed list, as the original's finders that walk it (<c>FUN_140853960</c>) take their
    /// candidates: an entry of its senses, with <paramref name="now"/> only one seen or heard at the last look. The capped block
    /// (<see cref="SenseBlock.Cap"/>) may lack a character the original's unbounded map holds, so one it lacks is judged by the shared sight test
    /// (<see cref="SightRay.Sees"/>: same building or outdoors, unless either stands on top, and the sight ray; engine choice), except a sneaker on its feet, which only
    /// the look senses (its spot meter, #649). True in a world without the look; false for a looker that has not looked yet (#759: a guard's first
    /// think after load took a sneaking escaped slave 480 away).
    /// </summary>
    public static bool Perceives(World world, int looker, int target, bool now = false)
    {
        var table = world.Characters;
        if (Senses(world, looker) is not { } block) return world.SystemOf<AggroSystem>() is null;
        if (block.TryGet(table.IdOf(target), out var entry)) return !now || entry.Now;
        if (table.Cold(looker) is not { } cold || table.Cold(target) is not { } seen) return false;
        if ((seen.Orders & Player.CharacterOrders.Sneak) != 0 && seen.Medical is not { Incapacitated: true }) return false;

        float outdoor = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight);
        return SightRay.Sees(world, looker, target, table.Next[looker].Position, table.Next[target].Position, outdoor) > 0;
    }

    /// <summary>
    /// The planner's <c>iAmBeingMeleeAttacked immediate</c> (<c>+0x2b0</c>, <c>FUN_1404378f0</c>, <see cref="CombatSystem.ImmediateThreat"/>).
    /// </summary>
    internal static bool ImmediateThreat(CombatSystem combat, World world, int self) => combat.ImmediateThreat(world, self);

    /// <summary>
    /// <c>Character::isLiterallyUnderMeleeAttackRightNowForSure</c> (Character <c>+0x2b0</c>, <c>FUN_140333cd0</c> reads the byte, <b>Verified</b>
    /// decompile): a sensed threat or a pusher of the character in <paramref name="slot"/> stands as an immediate threat (alive, not down, free, not
    /// getting up, within 40, no closed gate between; <see cref="CombatSystem.ImmediateThreat"/>), the same read the AI's state 16, 39 and 158
    /// use. False without a combat system. Last tick's positions; a pure read, any thread (docs/modding.md "Combat reads").
    /// </summary>
    public static bool UnderMeleeAttack(World world, int slot) =>
        world.SystemOf<CombatSystem>() is { } combat && world.Characters.Cold(slot) is not null && combat.ImmediateThreat(world, slot);
}
