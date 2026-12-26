using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// What a player-faction slave's goals of its master's Slave list (job 187, <see cref="ObeyedRoles"/>) need beyond an NPC's: the town its worker goals
/// (189 / 190) work in and their operator slots, and row 35's player-faction desire.
/// </summary>
public sealed partial class AiSystem
{
    #region Work town

    /// <summary>
    /// The town whose workplaces the worker goals 189 / 190 find for <paramref name="mind"/>: its stamped town (<see cref="AiMind.WorkTown"/>).
    /// </summary>
    static CampaignTown WorkTownOf(AiMind mind) => mind.WorkTown;

    /// <summary>
    /// The worker's own status town (<c>FUN_1408cac60</c> / <c>FUN_1408cadb0</c> ask the town of the character's status, AI <c>+0x18</c>
    /// <c>+0x88</c>, the same field 135's desire and the 173 and 276 finders read, <b>Verified</b>; not its platoon's blackboard, whose town is
    /// <c>+0x138</c>): <see cref="StatusTownAt"/> from where it stands and its last status town. None outside every town (the original then searches
    /// every town's workplaces in the 3 x 3 zone cells round it: not modelled, Meitou finds none).
    /// </summary>
    CampaignTown WorkTownAt(World world, int slot, CharacterCold cold) =>
        StatusTownNow(data, world, slot, cold);

    /// <summary>
    /// The worker goals' finder factor (<c>FUN_1408cac60</c> / <c>FUN_1408cadb0</c>): a workplace of <paramref name="town"/> the character may work at,
    /// the one whose slot it holds or a pick with a free slot.
    /// </summary>
    bool WorkWanted(World world, CharacterId self, AiMind mind, CampaignTown town, TaskType type) =>
        WorkAllowed(world, self.Slot, town) && (HoldsWork(world, mind, town, type) || PickWork(world, self, town, mind.WorkEpoch, type) is not null);

    /// <summary>
    /// Stamps the work town of every member of a player's squad (<see cref="StampWorkTown"/>), at every turn of the squad (each tick, on a
    /// server one in <see cref="ServerSquadTurns"/>): a member enslaved, freed or walked into another town works by the town it is in now.
    /// </summary>
    void StampWorkTowns(World world, Squad squad)
    {
        for (int k = 0; k < squad.Members.Count; k++) StampWorkTown(world, squad, k);
    }

    /// <summary>
    /// Stamps member <paramref name="k"/>'s work town (<see cref="WorkTownAt"/>) when it has a player-faction mind that may evaluate AI worker goals
    /// (obeying slave, autonomous squad, fallback package, or active work post). Serial.
    /// </summary>
    void StampWorkTown(World world, Squad squad, int k)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(squad.Members[k], out int s) || table.Cold(s) is not { Ai: { PlayerSide: true } mind } cold) return;

        if (cold.SlaveState != 1 && !squad.Autonomous && squad.FallbackAi is null
            && mind.WorkPost is null && mind.Behaviour != AiBehaviour.Work)
        {
            mind.WorkTown = CampaignTown.None;
            return;
        }

        mind.WorkTown = WorkTownAt(world, s, cold);
    }

    /// <summary>
    /// The operator slots of a player's squad without a board (<see cref="ClaimWork"/> over its members' work towns): a slave on 189 / 190 holds one
    /// as an NPC worker does, the original's Task_OperateMachine adding it to the building's operators (<c>FUN_14035b430</c>, <b>Verified</b>).
    /// Serial, on the package cadence.
    /// </summary>
    void ClaimSlaveWork(World world, Squad squad)
    {
        if (IsPlayers(world, squad)) ClaimWork(world, squad);
    }

    #endregion

    #region Running away

    /// <summary>
    /// The skill categories of a hip weapon that leave a player-faction character's row 35 wanted (<c>FUN_1405a34e0</c>): Heavy (3), crossbow (6),
    /// polearm (8).
    /// </summary>
    static readonly int[] RunningWeapons = [3, 6, 8];

    /// <summary>
    /// Goal 35 Running away of a player-faction mind (its master's Slave list): done (0) while its list A holds (<c>!39</c> no immediate threat and
    /// <c>6</c> no enemy sensed); else row 35's desire (AI slot 55 <c>FUN_1405a34e0</c>, <b>Verified</b>), whose player-faction branch gives 0 while
    /// either arm works (<c>FUN_140644150</c>), while it shoots at a target that is not down (<c>FUN_1404366b0</c>: the crossbow controller's combat
    /// mode, <see cref="CharacterCold.RangedCombatMode"/>) or while a weapon in its <c>hip</c> section has another <c>skill category</c> than
    /// <see cref="RunningWeapons"/>; then the body's desire (<see cref="SelfPreservation.BodyRunDesire"/>). Reads the last tick's state.
    /// </summary>
    internal float PlayerSideRunDesire(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { Medical: { } medical } cold) return 0;

        bool threatened = _combat is { } combat && Bodies.CharacterFacts.ImmediateThreat(combat, world, slot);
        if (!threatened && _aggro?.SensesOf(slot) is not { Enemies: > 0 }) return 0;

        return PlayerSideRowRunDesire(world, slot, cold, medical);
    }

    /// <summary>
    /// Row 35's desire for a player-faction character (<c>FUN_1405a34e0</c>'s player-faction branch, <b>Verified</b>): 0 while either arm works, while
    /// it shoots (<see cref="Shoots"/>) or while a hip weapon is not one of <see cref="RunningWeapons"/>; else the body's desire
    /// (<see cref="SelfPreservation.BodyRunDesire"/>). The value of a 35 node of any plan, Self preservation's among them.
    /// </summary>
    float PlayerSideRowRunDesire(World world, int slot, CharacterCold cold, Bodies.MedicalState medical)
    {
        if (medical.ArmWorks(left: true) || medical.ArmWorks(left: false) || Shoots(world, slot, cold) || FightsFromHip(cold)) return 0;

        return SelfPreservation.BodyRunDesire(cold, SelfPreservation.Walled(world, slot));
    }

    /// <summary>
    /// <c>FUN_1404366b0</c>: the crossbow controller is in combat mode and its target is there and not down.
    /// </summary>
    bool Shoots(World world, int slot, CharacterCold cold)
    {
        if (!cold.RangedCombatMode || _combat is not { } combat) return false;

        var table = world.Characters;
        var (target, generation) = combat.TargetOf(slot, table.Previous[slot].Generation);
        var id = new CharacterId(target, generation);
        return target >= 0 && table.IsAlive(id) && table.Cold(target) is { } tc && !Bodies.CharacterFacts.Down(tc);
    }

    /// <summary>
    /// A weapon in the <c>hip</c> section whose <c>skill category</c> is not one of <see cref="RunningWeapons"/> (the loop of
    /// <c>FUN_1405a34e0</c>).
    /// </summary>
    bool FightsFromHip(CharacterCold cold)
    {
        if (cold.Inventory is not { } inventory) return false;

        foreach (var item in inventory.Items)
        {
            if (item.Section != "hip" || data.Combat.Weapon(item.Record) is not { } weapon) continue;
            if (Array.IndexOf(RunningWeapons, weapon.SkillCategory) < 0) return true;
        }

        return false;
    }

    #endregion
}
